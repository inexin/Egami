using System.Buffers.Binary;

using Egami.Pixels;

namespace Egami.Video.Subtitles.Dvd;

/// <summary>What a DVD subpicture unit shows during one stretch of its time, with what is needed to draw it.</summary>
/// <param name="Start">When it shows, in the unit's clock: 1024 ticks of 90 kHz each, after the unit's time.</param>
/// <param name="End">When it goes, or <see langword="null"/> when the unit does not say.</param>
/// <param name="Forced">Whether it shows even when subtitles are off.</param>
/// <param name="Look">The colours, the place and the pixel data.</param>
internal readonly record struct DvdState(int Start, int? End, bool Forced, DvdLook Look);

/// <summary>The colours, contrasts, display area and pixel data offsets in force at one time.</summary>
/// <param name="Colors">Four palette indices, four bits each: background in the lowest.</param>
/// <param name="Contrasts">Four contrasts from 0 (clear) to 15 (opaque), in the same order.</param>
/// <param name="Left">The first column.</param>
/// <param name="Right">The last column.</param>
/// <param name="Top">The first line.</param>
/// <param name="Bottom">The last line.</param>
/// <param name="TopField">The offset of the pixel data of the first, third, fifth line and so on.</param>
/// <param name="BottomField">The offset of the pixel data of the other lines.</param>
/// <param name="Changes">The offset of the colour and contrast changes, or 0 for none.</param>
/// <param name="ChangesLength">Their length in bytes.</param>
internal readonly record struct DvdLook(
    ushort Colors, ushort Contrasts, int Left, int Right, int Top, int Bottom, int TopField, int BottomField, int Changes, int ChangesLength);

/// <summary>
/// A DVD subpicture unit: two interlaced fields of run-length coded two-bit pixels, and a chain of control sequences that say
/// where and in which colours they show, and when.
/// </summary>
internal static class DvdSubtitleUnit
{
    private const int ForcedStart = 0;
    private const int Start = 1;
    private const int Stop = 2;
    private const int SetColor = 3;
    private const int SetContrast = 4;
    private const int SetArea = 5;
    private const int SetPixelData = 6;
    private const int ChangeColorContrast = 7;
    private const int End = 0xFF;

    /// <summary>Gets the size a unit says it has, or 0 when the bytes are too few to say.</summary>
    public static int DeclaredSize(ReadOnlySpan<byte> unit) => unit.Length < 2 ? 0 : BinaryPrimitives.ReadUInt16BigEndian(unit);

    /// <summary>
    /// Reads a unit's control sequences into the stretches during which it shows. Returns <see langword="false"/> when they
    /// break the format's rules; the stretches read before that are kept.
    /// </summary>
    public static bool ReadStates(ReadOnlySpan<byte> unit, List<DvdState> states)
    {
        if (unit.Length < 4)
        {
            return false;
        }

        int offset = BinaryPrimitives.ReadUInt16BigEndian(unit[2..]);
        DvdLook look = new(0x3210, 0xFFF0, 0, -1, 0, -1, 0, 0, 0, 0);
        DvdState? open = null;
        bool visible = false, forced = false, valid = true;
        int time = 0;
        while (true)
        {
            if (offset < 4 || offset + 4 > unit.Length)
            {
                valid = false;
                break;
            }

            int date = BinaryPrimitives.ReadUInt16BigEndian(unit[offset..]);
            int next = BinaryPrimitives.ReadUInt16BigEndian(unit[(offset + 2)..]);
            time = Math.Max(time, date);
            bool stop = false;
            if (!ReadCommands(unit, offset + 4, ref look, ref visible, ref forced, ref stop))
            {
                valid = false;
            }

            if (stop)
            {
                visible = false;
            }

            if (open is DvdState shown && (!visible || shown.Look != look || shown.Forced != forced))
            {
                if (time > shown.Start)
                {
                    states.Add(shown with { End = time });
                }

                open = null;
            }

            if (visible && open is null)
            {
                open = new DvdState(time, null, forced, look);
            }

            // The last sequence points to itself; one pointing backwards would loop.
            if (next == offset || !valid)
            {
                break;
            }

            if (next < offset)
            {
                valid = false;
                break;
            }

            offset = next;
        }

        if (open is DvdState last)
        {
            states.Add(last);
        }

        return valid;
    }

    private static bool ReadCommands(ReadOnlySpan<byte> unit, int at, ref DvdLook look, ref bool visible, ref bool forced, ref bool stop)
    {
        while (at < unit.Length)
        {
            int command = unit[at++];
            int length = command switch
            {
                ForcedStart or Start or Stop or End => 0,
                SetColor or SetContrast => 2,
                SetArea => 6,
                SetPixelData => 4,
                ChangeColorContrast => at + 2 <= unit.Length ? Math.Max(2, (int)BinaryPrimitives.ReadUInt16BigEndian(unit[at..])) : -1,
                _ => -1,
            };
            if (length < 0 || at + length > unit.Length)
            {
                return false;
            }

            ReadOnlySpan<byte> data = unit.Slice(at, length);
            switch (command)
            {
                case ForcedStart:
                    visible = forced = true;
                    break;
                case Start:
                    visible = true;
                    break;
                case Stop:
                    stop = true;
                    break;
                case SetColor:
                    look = look with { Colors = BinaryPrimitives.ReadUInt16BigEndian(data) };
                    break;
                case SetContrast:
                    look = look with { Contrasts = BinaryPrimitives.ReadUInt16BigEndian(data) };
                    break;
                case SetArea:
                    look = look with
                    {
                        Left = data[0] << 4 | data[1] >> 4,
                        Right = (data[1] & 15) << 8 | data[2],
                        Top = data[3] << 4 | data[4] >> 4,
                        Bottom = (data[4] & 15) << 8 | data[5],
                    };
                    break;
                case SetPixelData:
                    look = look with { TopField = BinaryPrimitives.ReadUInt16BigEndian(data), BottomField = BinaryPrimitives.ReadUInt16BigEndian(data[2..]) };
                    break;
                case ChangeColorContrast:
                    look = look with { Changes = at + 2, ChangesLength = length - 2 };
                    break;
                default:
                    return true; // End.
            }

            at += length;
        }

        return false;
    }

    /// <summary>
    /// Draws the pixels of a stretch into <paramref name="target"/>, whose first pixel is the display area's first. Columns and
    /// lines past the target are dropped, and pixels the data does not reach stay as they are. Returns <see langword="false"/>
    /// when the pixel data ends early.
    /// </summary>
    /// <param name="unit">The unit.</param>
    /// <param name="look">The stretch's colours and pixel data.</param>
    /// <param name="palette">The sixteen colours of the disc.</param>
    /// <param name="custom">Four colours that replace the palette's, or an empty span.</param>
    /// <param name="target">The raster, no larger than the display area.</param>
    public static bool Draw(ReadOnlySpan<byte> unit, in DvdLook look, ReadOnlySpan<Rgba8> palette, ReadOnlySpan<Rgba8> custom, Raster<Rgba8> target)
    {
        int width = look.Right - look.Left + 1, height = look.Bottom - look.Top + 1;
        Span<byte> codes = width <= 4096 ? stackalloc byte[width] : new byte[width];
        Span<Rgba8> colors = stackalloc Rgba8[4];
        Span<Rgba8> changed = stackalloc Rgba8[4];
        Colors(look.Colors, look.Contrasts, palette, custom, colors);
        ReadOnlySpan<byte> changes = look.Changes > 0 && look.Changes + look.ChangesLength <= unit.Length
            ? unit.Slice(look.Changes, look.ChangesLength)
            : [];

        bool complete = true;
        int columns = Math.Min(width, target.Width);
        for (int field = 0; field < 2; field++)
        {
            int nibble = (field == 0 ? look.TopField : look.BottomField) * 2;
            for (int line = field; line < height && line < target.Height; line += 2)
            {
                codes.Clear();
                complete &= ReadLine(unit, ref nibble, codes);
                Span<Rgba8> row = target.Row(line)[..columns];
                for (int x = 0; x < row.Length; x++)
                {
                    row[x] = colors[codes[x]];
                }

                Change(changes, look.Top + line, look.Left, codes, palette, custom, changed, row);
            }
        }

        return complete;
    }

    /// <summary>Reads one line of runs, leaving the position on the byte after it.</summary>
    private static bool ReadLine(ReadOnlySpan<byte> unit, ref int nibble, Span<byte> codes)
    {
        int x = 0;
        bool complete = true;
        while (x < codes.Length)
        {
            // A code is one to four nibbles: it goes on while its value is too small to be that short.
            int value = 0, limit = 1;
            do
            {
                if (nibble >= unit.Length * 2)
                {
                    return false;
                }

                value = value << 4 | (unit[nibble >> 1] >> ((nibble & 1) == 0 ? 4 : 0) & 15);
                nibble++;
                limit <<= 2;
            }
            while (value < limit && limit <= 64);

            int run = value >> 2;
            if (run == 0 || run > codes.Length - x)
            {
                run = codes.Length - x;
            }

            codes.Slice(x, run).Fill((byte)(value & 3));
            x += run;
        }

        nibble += nibble & 1;
        return complete;
    }

    /// <summary>Applies the colour and contrast changes of a line, each from its column to the right.</summary>
    private static void Change(
        ReadOnlySpan<byte> changes, int line, int left, ReadOnlySpan<byte> codes, ReadOnlySpan<Rgba8> palette, ReadOnlySpan<Rgba8> custom,
        Span<Rgba8> colors, Span<Rgba8> row)
    {
        while (changes.Length >= 4)
        {
            uint control = BinaryPrimitives.ReadUInt32BigEndian(changes);
            if (control == 0x0FFFFFFF)
            {
                return;
            }

            int first = (int)(control >> 16 & 0xFFF), count = (int)(control >> 12 & 15), last = (int)(control & 0xFFF);
            changes = changes[4..];
            if (changes.Length < count * 6)
            {
                return;
            }

            if (line >= first && line <= last)
            {
                for (int i = 0; i < count; i++)
                {
                    ReadOnlySpan<byte> change = changes.Slice(i * 6, 6);
                    int column = Math.Max(0, BinaryPrimitives.ReadUInt16BigEndian(change) - left);
                    Colors(BinaryPrimitives.ReadUInt16BigEndian(change[2..]), BinaryPrimitives.ReadUInt16BigEndian(change[4..]), palette, custom, colors);
                    for (int x = column; x < row.Length; x++)
                    {
                        row[x] = colors[codes[x]];
                    }
                }

                return;
            }

            changes = changes[(count * 6)..];
        }
    }

    private static void Colors(ushort indices, ushort contrasts, ReadOnlySpan<Rgba8> palette, ReadOnlySpan<Rgba8> custom, Span<Rgba8> colors)
    {
        for (int code = 0; code < 4; code++)
        {
            Rgba8 color;
            if (custom.Length == 4)
            {
                color = custom[code];
            }
            else
            {
                color = palette[indices >> (4 * code) & 15];
                color.A = (byte)((contrasts >> (4 * code) & 15) * 17);
            }

            // Clear pixels are all zero, so that equal pictures are equal bytes.
            colors[code] = color.A == 0 ? default : color;
        }
    }
}
