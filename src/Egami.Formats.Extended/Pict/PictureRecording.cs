using System;
using System.Collections.Generic;
using System.Linq;

using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.QuickDraw;

namespace Egami.Formats.Extended.Pict;

/// <summary>
/// The recording behind <see cref="PictureRecorder"/>: a picture recorded from a port's drawing (<c>OpenPicture</c>, <c>OpenCPicture</c> … <c>ClosePicture</c>; pict.md §3.3):
/// the calls made on the <see cref="QuickDrawEngine"/> while it is open become version 2 opcodes, as the chosen QuickDraw
/// records them. The pen is hidden while it is open, so nothing is drawn unless <see cref="QuickDrawEngine.ShowPen"/> is
/// called; a pen hidden once more (an open region or polygon) records nothing but comments.
/// </summary>
internal sealed class PictureRecording : IPictureRecording
{
    // StdBits' transfer-mode table for a BitMap in a picture: the arithmetic modes as Boolean ones.
    private static readonly int[] ArithmeticToBoolean = [0, 3, 2, 1, 1, 3, 2, 1];

    private readonly QuickDrawEngine port;
    private readonly bool macOS9;
    private readonly BigEndianWriter w = new();
    private readonly HashSet<int> fonts = [0];
    private readonly long limit;                                                    // the most the picture may grow to

    // picSave: the state the picture last recorded.
    private RgbColor op = RgbColor.Black, hilite = RgbColor.Black, fore = RgbColor.Black, back = RgbColor.White;
    private (int h, int v) origin;
    private Region clip = Region.Empty;
    private (int h, int v) pnLoc, txLoc, pnSize = (1, 1), ovSize, numer = (1, 1), denom = (1, 1);
    private int pnMode = TransferModes.PatCopy, txFont, txFace, txMode = TransferModes.SrcOr, txSize, spExtra, chExtra;
    private uint glyphState = 0x80808080;
    private QuickDrawPattern pnPat = QuickDrawPattern.Black, bkPat = QuickDrawPattern.White, fillPat = QuickDrawPattern.Black;
    private MacRect theRect;

    private PictureRecording(QuickDrawEngine port, MacRect frame)
    {
        this.port = port;
        limit = port.Canvas.Budget.MaxBytes;
        macOS9 = port.Options.Version == QuickDrawVersion.MacOS9;
        origin = (port.OriginH, port.OriginV);
        w.WriteUInt16(0);                                                           // picSize, set by Close
        frame.Write(w);
        w.WriteUInt16(0x0011);                                                      // VersionOp
        w.WriteUInt16(0x02FF);
    }

    /// <summary>
    /// Opens a picture of <paramref name="frame"/> on <paramref name="port"/> (<c>OpenPicture</c>): in a colour port, a
    /// version 2 picture with the version −1 header.
    /// </summary>
    /// <exception cref="InvalidOperationException">A picture is already open on the port.</exception>
    public static PictureRecording OpenPicture(QuickDrawEngine port, MacRect frame)
    {
        var recorder = Start(port, frame);
        recorder.Op(0x0C00);                                                        // HeaderOp
        recorder.w.WriteInt32(-1);                                                  // version −1, reserved
        foreach (var value in new[] { frame.Left, frame.Top, frame.Right, frame.Bottom })
        {
            recorder.w.WriteInt32(value << 16);                                     // the frame as Fixed: l, t, r, b
        }

        recorder.w.WriteUInt32(0);
        return recorder.Begin();
    }

    /// <summary>
    /// Opens a picture of <paramref name="sourceRect"/> at <paramref name="horizontalResolution"/> ×
    /// <paramref name="verticalResolution"/> dpi on <paramref name="port"/> (<c>OpenCPicture</c>): the extended version 2
    /// header; the frame is the rect at 72 dpi from (0, 0).
    /// </summary>
    /// <exception cref="InvalidOperationException">A picture is already open on the port.</exception>
    public static PictureRecording OpenCPicture(QuickDrawEngine port, MacRect sourceRect, double horizontalResolution = 72, double verticalResolution = 72)
    {
        ArgumentNullException.ThrowIfNull(port);
        uint hRes = (uint)Math.Round(horizontalResolution * 65536), vRes = (uint)Math.Round(verticalResolution * 65536);
        // The ROM scales only when both resolutions are set, else keeps srcRect; Mac OS 9 always scales (by zero not
        // traced: ClassicMac keeps srcRect then). The scale truncates.
        var frame = hRes != 0 && vRes != 0
            ? new MacRect(0, 0, Points(sourceRect.Bottom - sourceRect.Top, vRes), Points(sourceRect.Right - sourceRect.Left, hRes))
            : sourceRect;
        var recorder = Start(port, frame);
        recorder.Op(0x0C00);
        recorder.w.WriteInt16(-2);                                                  // version −2
        recorder.w.WriteUInt16(0);
        recorder.w.WriteUInt32(hRes);
        recorder.w.WriteUInt32(vRes);
        sourceRect.Write(recorder.w);
        recorder.w.WriteUInt32(0);
        return recorder.Begin();
    }

    // A length in pixels at a 16.16 resolution, in points, held to 16 bits.
    private static short Points(int pixels, uint resolution) =>
        (short)Math.Clamp((long)pixels * 72 * 65536 / resolution, short.MinValue, short.MaxValue);

    private static PictureRecording Start(QuickDrawEngine port, MacRect frame)
    {
        ArgumentNullException.ThrowIfNull(port);
        if (port.Picture != null)
        {
            throw new InvalidOperationException("A picture is already open on this port.");
        }

        return new PictureRecording(port, frame);
    }

    private PictureRecording Begin()
    {
        port.Picture = this;
        port.HidePen();
        return this;
    }

    /// <summary>
    /// Ends the recording (<c>ClosePicture</c>): writes OpEndPic and picSize (the low word of the length), shows the pen
    /// and returns the picture's bytes.
    /// </summary>
    public byte[] ClosePicture()
    {
        if (port.Picture != this)
        {
            throw new InvalidOperationException("The picture is not open.");
        }

        Op(0x00FF);
        w.WriteUInt16At(0, (ushort)w.WrittenSpan.Length);
        port.Picture = null;
        port.ShowPen();
        return w.ToArray();
    }

    /// <summary>Gives up the recording: the port stops recording and shows its pen.</summary>
    public void Abandon()
    {
        if (port.Picture == this)
        {
            port.Picture = null;
            port.ShowPen();
        }
    }

    // PutPicOp: every opcode starts on an even offset, a zero byte padding it.
    private void Op(int opcode)
    {
        Guard();
        if (w.WrittenSpan.Length % 2 == 1)
        {
            w.WriteByte(0);
        }

        w.WriteUInt16(opcode);
    }

    private static void Rgb(BigEndianWriter writer, RgbColor color)
    {
        writer.WriteUInt16(color.Red);
        writer.WriteUInt16(color.Green);
        writer.WriteUInt16(color.Blue);
    }

    // A picture is held in memory while it is recorded: past the canvas's budget it is refused.
    private void Guard()
    {
        if (w.WrittenSpan.Length > limit)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limit, w.WrittenSpan.Length);
        }
    }

    private void Point(int h, int v)
    {
        w.WriteInt16(v);
        w.WriteInt16(h);
    }

    // CheckPic: nothing when the pen is hidden twice; else the port's colours, origin and clip where they changed.
    private bool CheckPic()
    {
        if (port.PenVisibility < -1)
        {
            return false;
        }

        if (port.OpColor != op)
        {
            Op(0x001F);
            Rgb(w, op = port.OpColor);
        }

        if (port.HiliteRgb != hilite)
        {
            hilite = port.HiliteRgb;
            if (hilite == port.SystemHilite)
            {
                Op(0x001E);                                                         // DefHilite
            }
            else
            {
                Op(0x001D);
                Rgb(w, hilite);
            }
        }

        if (port.HilitePending)
        {
            Op(0x001C);
        }

        if (port.ForeColor != fore)
        {
            Op(0x001A);
            Rgb(w, fore = port.ForeColor);
        }

        if (port.BackColor != back)
        {
            Op(0x001B);
            Rgb(w, back = port.BackColor);
        }

        if ((port.OriginH, port.OriginV) != origin)
        {
            Op(0x000C);
            w.WriteInt16(port.OriginH - origin.h);
            w.WriteInt16(port.OriginV - origin.v);
            origin = (port.OriginH, port.OriginV);
        }

        var portClip = port.Clip ?? Region.FromRect(new MacRect(-32767, -32767, 32767, 32767));
        if (clip.IsEmpty != portClip.IsEmpty || !clip.Xor(portClip).IsEmpty || clip.BoundingBox != portClip.BoundingBox)
        {
            Op(0x0001);
            w.WriteBytes(portClip.ToRgnData());
            clip = portClip;
        }

        return true;
    }

    // PutPicVerb: the pen for frames and paints, the background for erases, the fill pattern for fills.
    private void Verb(int verb)
    {
        if (verb == 0 && (port.PenSize.H, port.PenSize.V) != pnSize)
        {
            Op(0x0007);
            pnSize = (port.PenSize.H, port.PenSize.V);
            Point(pnSize.h, pnSize.v);
        }

        if (verb is 0 or 1)
        {
            if ((int)port.PenMode != pnMode)
            {
                Op(0x0008);
                w.WriteUInt16(pnMode = (int)port.PenMode);
            }

            pnPat = Pattern(port.PenPattern, pnPat, 0x0009, 0x0013);
        }
        else if (verb == 2)
        {
            bkPat = Pattern(port.BackPattern, bkPat, 0x0002, 0x0012);
        }
        else if (verb == 4)
        {
            fillPat = Pattern(port.FillPattern, fillPat, 0x000A, 0x0014);
        }
    }

    // UpdatePat: an old (1-bit) pattern as its 8 bytes; a pixel or RGB pattern as a PixPat.
    private QuickDrawPattern Pattern(QuickDrawPattern current, QuickDrawPattern saved, int oldOp, int pixPatOp)
    {
        if (ReferenceEquals(current, saved) || SamePattern(current, saved))
        {
            return saved;
        }

        if (current.Pixels is null && current.Rgb is null)
        {
            Op(oldOp);
            w.WriteBytes(current.Bits);
            return current;
        }

        Op(pixPatOp);
        if (current.Rgb is not null)
        {
            w.WriteUInt16(2);                                                       // ditherPat: an RGB colour
            w.WriteBytes(current.Bits);
            w.WriteUInt16(current.Rgb16.r);
            w.WriteUInt16(current.Rgb16.g);
            w.WriteUInt16(current.Rgb16.b);
        }
        else
        {
            w.WriteUInt16(1);                                                       // a full PixPat
            w.WriteBytes(current.Bits);
            // PutPicPixPat: the pixel map (a direct one packed as packType 3 or 4), its colour table only when it has one
            // (no minimal table, unlike CopyBits), and its rows.
            var pixels = current.Pixels!;
            int packType = pixels.RowBytes < 8 ? 1 : !pixels.IsDirect ? 0 : pixels.PixelSize == 16 ? 3 : 4;
            PixMapRecord(pixels, pixels.Bounds, pixels.RowBytes, packType);
            if (pixels.Palette16.Length > 0)
            {
                ColorTable(pixels);
            }

            Rows(pixels, pixels.Bounds, pixels.RowBytes, pixels.IsDirect && pixels.RowBytes >= 8 ? packType : 0);
        }

        return current;
    }

    private static bool SamePattern(QuickDrawPattern a, QuickDrawPattern b) =>
        a.Pixels is null && b.Pixels is null && a.Rgb == b.Rgb && a.Rgb16 == b.Rgb16 && a.Bits.SequenceEqual(b.Bits);

    void IPictureRecording.Line(int h1, int v1, int h2, int v2)
    {
        if (!CheckPic())
        {
            return;
        }

        Verb(0);
        int dh = h2 - h1, dv = v2 - v1;
        bool from = pnLoc == (h1, v1);
        if (dh is >= -128 and <= 127 && dv is >= -128 and <= 127)
        {
            Op(from ? 0x0023 : 0x0022);
            if (!from)
            {
                Point(h1, v1);
            }

            w.WriteByte((byte)(sbyte)dh);
            w.WriteByte((byte)(sbyte)dv);
        }
        else
        {
            Op(from ? 0x0021 : 0x0020);
            if (!from)
            {
                Point(h1, v1);
            }

            Point(h2, v2);
        }

        pnLoc = (h2, v2);
    }

    void IPictureRecording.Shape(PictureNoun noun, int verb, MacRect rect, int ovalWidth, int ovalHeight, int startAngle, int arcAngle)
    {
        if (!CheckPic())
        {
            return;
        }

        Verb(verb);
        if (noun == PictureNoun.RoundRect && (ovalWidth, ovalHeight) != ovSize)
        {
            Op(0x000B);
            ovSize = (ovalWidth, ovalHeight);
            Point(ovalWidth, ovalHeight);
        }

        // picTheRect, shared by every noun: the same rect again is the opcode + 8 with no rect.
        if (rect == theRect)
        {
            Op((int)noun + 8 + verb);
        }
        else
        {
            Op((int)noun + verb);
            rect.Write(w);
            theRect = rect;
        }

        if (noun == PictureNoun.Arc)
        {
            w.WriteInt16(startAngle);
            w.WriteInt16(arcAngle);
        }
    }

    void IPictureRecording.Polygon(int verb, IReadOnlyList<MacPoint> points)
    {
        if (!CheckPic())
        {
            return;
        }

        if (10 + 4L * points.Count > ushort.MaxValue)
        {
            throw new NotSupportedException("A polygon in a picture holds at most 16,381 points.");
        }

        Verb(verb);
        Op(0x0070 + verb);
        w.WriteUInt16(10 + 4 * points.Count);
        var box = points.Count == 0 ? default
            : new MacRect(points.Min(p => p.V), points.Min(p => p.H), points.Max(p => p.V), points.Max(p => p.H));
        box.Write(w);
        foreach (var p in points)
        {
            Point(p.H, p.V);
        }
    }

    void IPictureRecording.Region(int verb, Region region)
    {
        if (!CheckPic())
        {
            return;
        }

        Verb(verb);
        Op(0x0080 + verb);
        w.WriteBytes(region.ToRgnData());
    }

    void IPictureRecording.Text(ReadOnlySpan<byte> text, string? fontName)
    {
        if (!CheckPic())
        {
            return;
        }

        TextState(fontName);
        int h = port.PenLocation.H, v = port.PenLocation.V, dh = h - txLoc.h, dv = v - txLoc.v;
        if (dh is >= 0 and <= 255 && dv is >= 0 and <= 255)
        {
            if (dv == 0)
            {
                Op(0x0029);
                w.WriteByte((byte)dh);
            }
            else if (dh == 0)
            {
                Op(0x002A);
                w.WriteByte((byte)dv);
            }
            else
            {
                Op(0x002B);
                w.WriteByte((byte)dh);
                w.WriteByte((byte)dv);
            }
        }
        else
        {
            Op(0x0028);
            Point(h, v);
        }

        w.WriteByte((byte)text.Length);
        w.WriteBytes(text);
        txLoc = (h, v);
    }

    // The text state, in StdText's order.
    private void TextState(string? fontName)
    {
        if (port.FontId != txFont)
        {
            txFont = port.FontId;
            if (fonts.Add(txFont) && (port.Options.Fonts?.FamilyName(txFont) ?? fontName) is { Length: > 0 } name)
            {
                var bytes = MacRoman.TryEncode(name, out var encoded) ? encoded : [];
                if (bytes.Length > 250)
                {
                    bytes = bytes[..250];                                           // the name's length is one byte
                }

                Op(0x002C);                                                         // FontName
                w.WriteUInt16(bytes.Length + 3);
                w.WriteUInt16(txFont);
                w.WriteByte((byte)bytes.Length);
                w.WriteBytes(bytes);
            }

            Op(0x0003);
            w.WriteUInt16(txFont);
        }

        if (port.Face != txFace)
        {
            Op(0x0004);
            w.WriteByte((byte)(txFace = port.Face));
        }

        if (port.TxMode != txMode)
        {
            Op(0x0005);
            w.WriteUInt16(txMode = port.TxMode);
        }

        if (port.Size != txSize)
        {
            Op(0x000D);
            w.WriteUInt16(txSize = port.Size);
        }

        if (port.SpaceExtraFixed != spExtra)
        {
            Op(0x0006);
            w.WriteInt32(spExtra = port.SpaceExtraFixed);
        }

        // The glyph state, high byte first: outline preferred, preserve glyph, FractEnable, FScaleDisable.
        uint glyph = (port.FractEnable ? 0xFFu << 8 : 0) | (port.FScaleDisable ? 0xFFu : 0);
        if (glyph != glyphState)
        {
            Op(0x002E);
            w.WriteUInt16(4);
            w.WriteUInt32(glyphState = glyph);
        }

        if (port.TextNumer != numer || port.TextDenom != denom)
        {
            Op(0x0010);
            (numer, denom) = (port.TextNumer, port.TextDenom);
            Point(numer.h, numer.v);
            Point(denom.h, denom.v);
        }

        if ((port.PenFrac & 0xFFFF) != 0x8000)
        {
            Op(0x0015);
            w.WriteUInt16(port.PenFrac & 0xFFFF);
        }

        if (port.ChExtra != chExtra)
        {
            Op(0x0016);
            w.WriteInt16(chExtra = port.ChExtra);
        }
    }

    void IPictureRecording.Bits(PixMap source, MacRect sourceRect, MacRect destinationRect, int mode, Region? mask)
    {
        if (!CheckPic())
        {
            return;
        }

        // The source trimmed to the rows of srcRect and to whole bytes around its columns; rowBytes even.
        var bounds = source.Bounds;
        int pixelsPerByte = Math.Max(1, 8 / source.PixelSize);
        int top = Math.Max(bounds.Top, (int)sourceRect.Top), bottom = Math.Min(bounds.Bottom, (int)sourceRect.Bottom);
        int left = bounds.Left + (Math.Max(0, sourceRect.Left - bounds.Left) / pixelsPerByte * pixelsPerByte);
        int right = Math.Min(bounds.Right, bounds.Left + ((Math.Max(0, sourceRect.Right - bounds.Left) + pixelsPerByte - 1) / pixelsPerByte * pixelsPerByte));
        if (right <= left || bottom <= top)
        {
            if (!macOS9)
            {
                return;                                                             // the ROM records nothing
            }

            right = Math.Max(right, left);
            bottom = Math.Max(bottom, top);
        }

        var trimmed = new PictRect(top, left, bottom, right);
        int rowBytes = ((right - left) * source.PixelSize + 15) / 16 * 2;
        if (rowBytes > 0x3FFE)
        {
            throw new NotSupportedException("A picture holds pixel rows of at most 16,382 bytes: copy a narrower part of the image.");
        }

        bool bitMap = !source.IsPixMap;
        bool direct = !bitMap && source.IsDirect;
        int packed = rowBytes >= 8 ? 8 : 0;
        if (direct)
        {
            Op(0x009A + (mask is null ? 0 : 1));
            w.WriteUInt32(0x000000FF);
        }
        else
        {
            Op(0x0090 + packed + (mask is null ? 0 : 1));
        }

        if (bitMap)
        {
            w.WriteUInt16(rowBytes);
            trimmed.ToMacRect().Write(w);
        }
        else
        {
            int packType = rowBytes < 8 ? 1 : !direct ? 0 : source.PixelSize == 16 ? 3 : 4;
            PixMapRecord(source, trimmed, rowBytes, packType);
            if (!direct)
            {
                ColorTable(source);
            }
        }

        sourceRect.Write(w);
        destinationRect.Write(w);
        // Mac OS 9 records a BitMap's mode as Boolean and without ditherCopy; the ROM records it as given.
        if (bitMap && macOS9)
        {
            mode &= ~TransferModes.DitherCopy;
            if (mode is >= 32 and <= 39)
            {
                mode = ArithmeticToBoolean[(mode - 32) & 3];
            }
        }

        w.WriteUInt16(mode);
        if (mask is not null)
        {
            w.WriteBytes(mask.ToRgnData());
        }

        Rows(source, trimmed, rowBytes, direct && rowBytes >= 8 ? (source.PixelSize == 16 ? 3 : 4) : 0);
    }

    // A PixMap record without its baseAddr: rowBytes with the PixMap flag, bounds, version, packing, resolution, pixel
    // type and size, components, planeBytes, pmTable and pmReserved.
    private void PixMapRecord(PixMap pixMap, PictRect bounds, int rowBytes, int packType)
    {
        w.WriteUInt16(rowBytes | 0x8000);
        bounds.ToMacRect().Write(w);
        w.WriteUInt16(0);                                                           // pmVersion
        w.WriteUInt16(packType);
        w.WriteUInt32(0);                                                           // packSize
        w.WriteUInt32(72 << 16);
        w.WriteUInt32(72 << 16);
        bool direct = pixMap.IsDirect;
        w.WriteUInt16(direct ? 16 : 0);
        w.WriteUInt16(pixMap.PixelSize);
        w.WriteUInt16(direct ? 3 : 1);
        w.WriteUInt16(direct ? (pixMap.PixelSize == 16 ? 5 : 8) : pixMap.PixelSize);
        w.WriteUInt32(0);                                                           // planeBytes
        w.WriteUInt32(0);                                                           // pmTable
        w.WriteUInt32(0);                                                           // pmReserved
    }

    // The colour table; none gives the minimal 16-byte table.
    private void ColorTable(PixMap pixMap)
    {
        w.WriteUInt32(0);                                                           // ctSeed
        w.WriteUInt16(0);                                                           // ctFlags
        if (pixMap.Palette16.Length == 0)
        {
            w.WriteBytes([0x00, 0x00, 0x4B, 0x4F, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
            return;
        }

        w.WriteUInt16(pixMap.Palette16.Length - 1);
        for (int i = 0; i < pixMap.Palette16.Length; i++)
        {
            w.WriteUInt16(i);
            w.WriteUInt16(pixMap.Palette16[i].r);
            w.WriteUInt16(pixMap.Palette16[i].g);
            w.WriteUInt16(pixMap.Palette16[i].b);
        }
    }

    // The rows of the trimmed area: under 8 bytes raw; else each packed (PackBits; 16-bit pixels by words; 32-bit as
    // its red, green and blue planes), its length a byte when rowBytes ≤ 250, else a word.
    private void Rows(PixMap pixMap, PictRect area, int rowBytes, int packType = 0)
    {
        for (int y = area.Top; y < area.Bottom; y++)
        {
            Guard();
            var row = Row(pixMap, area, y, rowBytes);
            if (rowBytes < 8)
            {
                w.WriteBytes(row);
                continue;
            }

            var packed = packType switch
            {
                3 => MacPackBits.Pack(row, 2),
                4 => MacPackBits.Pack(Planes(row), 1),
                _ => QuickDrawPackBits.Pack(row, Following(pixMap, area, y, rowBytes), rom: !macOS9),
            };
            if (rowBytes > 250)
            {
                w.WriteUInt16(packed.Length);
            }
            else
            {
                w.WriteByte((byte)packed.Length);
            }

            w.WriteBytes(packed);
        }
    }

    // The two bytes in the source's memory after a trimmed row (the rest of its row, or the next row), which the ROM's
    // _PackBits reads past the row's end.
    private static ReadOnlySpan<byte> Following(PixMap pixMap, PictRect area, int y, int rowBytes)
    {
        int start = (y - pixMap.Bounds.Top) * pixMap.RowBytes + (area.Left - pixMap.Bounds.Left) * pixMap.PixelSize / 8 + rowBytes;
        return start >= 0 && start < pixMap.Data.Length ? pixMap.Data.AsSpan(start, Math.Min(2, pixMap.Data.Length - start)) : [];
    }

    // One row of the trimmed area, rowBytes long, its pixels shifted to start at the area's left.
    private static byte[] Row(PixMap pixMap, PictRect area, int y, int rowBytes)
    {
        var row = new byte[rowBytes];
        int bits = pixMap.PixelSize, start = (area.Left - pixMap.Bounds.Left) * bits, sourceRow = (y - pixMap.Bounds.Top) * pixMap.RowBytes;
        for (int bit = 0; bit < (area.Right - area.Left) * bits; bit++)
        {
            int from = start + bit;
            if (sourceRow + from / 8 < pixMap.Data.Length && (pixMap.Data[sourceRow + from / 8] & (0x80 >> (from % 8))) != 0)
            {
                row[bit / 8] |= (byte)(0x80 >> (bit % 8));
            }
        }

        return row;
    }

    // A 32-bit row (x, R, G, B per pixel) as its red, green and blue planes.
    private static byte[] Planes(byte[] row)
    {
        int pixels = row.Length / 4;
        var planes = new byte[pixels * 3];
        for (int i = 0; i < pixels; i++)
        {
            planes[i] = row[4 * i + 1];
            planes[pixels + i] = row[4 * i + 2];
            planes[2 * pixels + i] = row[4 * i + 3];
        }

        return planes;
    }

    void IPictureRecording.Comment(int kind, ReadOnlySpan<byte> data)
    {
        if (data.Length > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(data), data.Length, "A picture comment holds at most 65,535 bytes.");
        }

        if (data.Length == 0)
        {
            Op(0x00A0);
            w.WriteUInt16(kind);
            return;
        }

        Op(0x00A1);
        w.WriteUInt16(kind);
        w.WriteUInt16(data.Length);
        w.WriteBytes(data);
    }
}
