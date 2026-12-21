using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Egami.Formats.Extended.MacGraphics;

/// <summary>
/// A QuickDraw <c>BitMap</c> or <c>PixMap</c>: pixels in QuickDraw's in-memory layout, the source of a CopyBits. Rows
/// are <c>rowBytes</c> long; indexed pixels (1, 2, 4 or 8 bits) are packed most significant first and index a colour
/// table; 16-bit pixels are big-endian x-5-5-5; 32-bit pixels are (unused, red, green, blue).
/// </summary>
// A BitMap or PixMap read from a picture, with its pixel data unpacked into QuickDraw's in-memory layout:
// rows of RowBytes bytes; indexed pixels MSB-first; 16-bit big-endian xRRRRRGGGGGBBBBB; 32-bit chunky
// (alpha/pad, R, G, B). Layout rules follow Inside Macintosh: Imaging With QuickDraw, Appendix A (PixData
// pseudocode, packing types) and Executor's eatpixdata/eatbitdata (qPicstuff.cpp, MIT).
internal sealed class PixMap
{
    /// <summary>The pixel map's bounds: its coordinate system (<c>bounds</c>).</summary>
    public MacRect BoundsRect => Bounds.ToMacRect();

    /// <summary>Bits per pixel: 1, 2, 4, 8, 16 or 32.</summary>
    public int Depth => PixelSize;

    /// <summary>
    /// A 1-bit <c>BitMap</c>: CopyBits draws its 1 bits in the port's foreground colour and its 0 bits in the
    /// background colour.
    /// </summary>
    /// <exception cref="ArgumentException">The data is shorter than <paramref name="rowBytes"/> × the height.</exception>
    public static PixMap FromBitMap(ReadOnlySpan<byte> bits, int rowBytes, MacRect bounds)
    {
        Check(bits, rowBytes, bounds, 1);
        return new PixMap
        {
            Bounds = PictRect.From(bounds),
            RowBytes = rowBytes,
            PixelSize = 1,
            IsPixMap = false,
            Palette = [new RgbaColor(255, 255, 255), new RgbaColor(0, 0, 0)],
            Data = bits.ToArray(),
        };
    }

    /// <summary>An indexed <c>PixMap</c> (1, 2, 4 or 8 bits per pixel) with its colour table.</summary>
    /// <exception cref="ArgumentException">A bad depth, or data shorter than <paramref name="rowBytes"/> × the height.</exception>
    public static PixMap Indexed(ReadOnlySpan<byte> pixels, int rowBytes, MacRect bounds, int depth, IReadOnlyList<RgbColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (depth is not (1 or 2 or 4 or 8))
        {
            throw new ArgumentException("An indexed pixel map has 1, 2, 4 or 8 bits per pixel.", nameof(depth));
        }

        Check(pixels, rowBytes, bounds, depth);
        return new PixMap
        {
            Bounds = PictRect.From(bounds),
            RowBytes = rowBytes,
            PixelSize = depth,
            IsPixMap = true,
            Palette = colors.Select(c => c.ToRgba()).ToArray(),
            Palette16 = colors.Select(c => c.Tuple).ToArray(),
            Data = pixels.ToArray(),
        };
    }

    /// <summary>A direct <c>PixMap</c> (16 bits x-5-5-5, or 32 bits unused-red-green-blue).</summary>
    /// <exception cref="ArgumentException">A bad depth, or data shorter than <paramref name="rowBytes"/> × the height.</exception>
    public static PixMap Direct(ReadOnlySpan<byte> pixels, int rowBytes, MacRect bounds, int depth)
    {
        if (depth is not (16 or 32))
        {
            throw new ArgumentException("A direct pixel map has 16 or 32 bits per pixel.", nameof(depth));
        }

        Check(pixels, rowBytes, bounds, depth);
        return new PixMap
        {
            Bounds = PictRect.From(bounds),
            RowBytes = rowBytes,
            PixelSize = depth,
            CmpCount = 3,
            PixelType = 16,
            IsPixMap = true,
            Data = pixels.ToArray(),
        };
    }

    /// <summary>A 32-bit <c>PixMap</c> of an RGBA image, bounds (0, 0, height, width); its alpha rides in the unused byte.</summary>
    public static PixMap FromBitmap(RgbaBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        bitmap.Budget.Charge((long)bitmap.Width * bitmap.Height * 4);
        var data = new byte[bitmap.Width * bitmap.Height * 4];
        var px = bitmap.Pixels;
        for (int i = 0; i < bitmap.Width * bitmap.Height; i++)
        {
            data[4 * i] = px[4 * i + 3];
            data[4 * i + 1] = px[4 * i];
            data[4 * i + 2] = px[4 * i + 1];
            data[4 * i + 3] = px[4 * i + 2];
        }
        return new PixMap
        {
            Bounds = new PictRect(0, 0, bitmap.Height, bitmap.Width),
            RowBytes = bitmap.Width * 4,
            PixelSize = 32,
            CmpCount = 4,
            IsPixMap = true,
            Data = data,
        };
    }

    private static void Check(ReadOnlySpan<byte> data, int rowBytes, MacRect bounds, int depth)
    {
        if (rowBytes < 0 || (long)rowBytes * 8 < (long)Math.Max(0, bounds.Width) * depth)
        {
            throw new ArgumentException($"{rowBytes} bytes per row cannot hold {bounds.Width} pixels of {depth} bits.", nameof(rowBytes));
        }

        if ((long)rowBytes * Math.Max(0, bounds.Height) > data.Length)
        {
            throw new ArgumentException($"{bounds.Height} rows of {rowBytes} bytes need {rowBytes * bounds.Height} bytes; there are {data.Length}.", nameof(data));
        }
    }

    private const int RowBytesMask = 0x3FFF;     // high bits of rowBytes are flags (Executor ROWBYTES_VALUE_BITS)

    internal PictRect Bounds;
    internal int RowBytes;
    internal int PixelSize = 1;
    internal int CmpCount = 1;
    internal int PackType;
    internal int PixelType;                        // 0 indexed, 16 direct (RGBDirect)
    internal bool IsPixMap;
    internal bool MacOS9;                          // read the pixel data as Mac OS 9's QuickDraw does
    internal RgbaColor[] Palette = Array.Empty<RgbaColor>();
    // The color table's exact 16-bit components, when read from one (else empty: the palette's bytes replicated).
    internal (ushort r, ushort g, ushort b)[] Palette16 = Array.Empty<(ushort, ushort, ushort)>();

    // A palette entry's 16-bit components.
    // A colour-table entry; black past the table (a pixel map the direct opcodes left without one, in the ROM), as
    // GetPixel draws an index the table does not list (pict.md §5, damaged pictures) [ClassicMac].
    internal RgbaColor PaletteColor(int index) => index < Palette.Length ? Palette[index] : new RgbaColor(0, 0, 0);

    internal (int r, int g, int b) Exact(int index)
    {
        if (index < Palette16.Length)
        {
            return Palette16[index];
        }

        var c = index < Palette.Length ? Palette[index] : new RgbaColor(0, 0, 0);
        return (c.R * 257, c.G * 257, c.B * 257);
    }
    internal byte[] Data = Array.Empty<byte>();

    internal int Width => Bounds.Width;
    internal int Height => Bounds.Height;
    internal bool IsDirect => PixelSize == 16 || PixelSize == 32;

    // The color of pixel (x, y), relative to Bounds' top-left. Alpha is always opaque (QuickDraw ignores it).
    internal RgbaColor GetPixel(int x, int y)
    {
        int row = y * RowBytes;
        switch (PixelSize)
        {
            case 16:
                {
                    int p = (Data[row + 2 * x] << 8) | Data[row + 2 * x + 1];
                    int r5 = (p >> 10) & 0x1F, g5 = (p >> 5) & 0x1F, b5 = p & 0x1F;
                    return new RgbaColor((byte)((r5 << 3) | (r5 >> 2)), (byte)((g5 << 3) | (g5 >> 2)), (byte)((b5 << 3) | (b5 >> 2)));
                }
            case 32:
                {
                    int i = row + 4 * x;
                    return new RgbaColor(Data[i + 1], Data[i + 2], Data[i + 3]);
                }
            default:
                {
                    int bitPos = x * PixelSize;
                    int value = 0;
                    for (int i = 0; i < PixelSize; i++)
                    {
                        int bit = bitPos + i;
                        value = (value << 1) | ((Data[row + (bit >> 3)] >> (7 - (bit & 7))) & 1);
                    }
                    return value < Palette.Length ? Palette[value] : new RgbaColor(0, 0, 0);
                }
        }
    }

    // The raw index of a pixel of an indexed map (1-8 bits).
    internal int GetIndex(int x, int y)
    {
        int bit = x * PixelSize, value = 0, row = y * RowBytes;
        for (int i = 0; i < PixelSize; i++, bit++)
        {
            value = (value << 1) | ((Data[row + (bit >> 3)] >> (7 - (bit & 7))) & 1);
        }

        return value;
    }

    // The components of a direct pixel at its own depth: 5-bit fields for 16-bit, 8-bit bytes for 32-bit.
    internal (int r, int g, int b) GetComponents(int x, int y)
    {
        int row = y * RowBytes;
        if (PixelSize == 16)
        {
            int p = (Data[row + 2 * x] << 8) | Data[row + 2 * x + 1];
            return ((p >> 10) & 0x1F, (p >> 5) & 0x1F, p & 0x1F);
        }
        int i = row + 4 * x;
        return (Data[i + 1], Data[i + 2], Data[i + 3]);
    }

    // The alpha byte of a 32-bit pixel (the first of its four; meaningful only when CmpCount is 4).
    internal byte GetAlpha(int x, int y) => PixelSize == 32 ? Data[y * RowBytes + 4 * x] : (byte)255;

    // BitsRect/BitsRgn/PackBitsRect/PackBitsRgn operands up to (not including) srcRect: a 1-bit BitMap, or a
    // PixMap + ColorTable when rowBytes has its high bit set.
    // Mac OS 9 reads a color table whenever pixelSize < 9, whatever the opcode; the ROM by the opcode.
    internal static PixMap ReadIndexedHeader(Egami.Formats.Extended.MacGraphics.BigEndianReader b, bool macOS9)
    {
        int rawRowBytes = b.ReadUInt16();
        var pm = new PixMap { RowBytes = rawRowBytes & RowBytesMask, IsPixMap = (rawRowBytes & 0x8000) != 0, MacOS9 = macOS9 };
        pm.Bounds = PictRect.Read(b);
        if (pm.IsPixMap)
        {
            pm.ReadPixMapFields(b);
            if (!macOS9 || pm.PixelSize < 9)
            {
                (pm.Palette, pm.Palette16) = ReadColorTableExact(b, pm.PixelSize);
            }
        }
        else
        {
            pm.Palette = new[] { new RgbaColor(255, 255, 255), new RgbaColor(0, 0, 0) };
        }
        return pm;
    }

    // DirectBitsRect/DirectBitsRgn operands up to srcRect: baseAddr (always $000000FF), then a PixMap.
    internal static PixMap ReadDirectHeader(Egami.Formats.Extended.MacGraphics.BigEndianReader b, bool macOS9)
    {
        b.ReadUInt32();                                           // baseAddr
        int rawRowBytes = b.ReadUInt16();
        var pm = new PixMap { RowBytes = rawRowBytes & RowBytesMask, IsPixMap = true, MacOS9 = macOS9 };
        pm.Bounds = PictRect.Read(b);
        pm.ReadPixMapFields(b);
        if (macOS9 && pm.PixelSize < 9)
        {
            (pm.Palette, pm.Palette16) = ReadColorTableExact(b, pm.PixelSize);
        }

        return pm;
    }

    // BkPixPat/PnPixPat/FillPixPat full pattern (type 1): PixMap (rowBytes first, no baseAddr) + ColorTable + PixData.
    internal static PixMap ReadPatternPixMap(Egami.Formats.Extended.MacGraphics.BigEndianReader b, bool macOS9)
    {
        int rawRowBytes = b.ReadUInt16();
        var pm = new PixMap { RowBytes = rawRowBytes & RowBytesMask, IsPixMap = true, MacOS9 = macOS9 };
        pm.Bounds = PictRect.Read(b);
        pm.ReadPixMapFields(b);
        if (!macOS9 || pm.PixelSize < 9)
        {
            (pm.Palette, pm.Palette16) = ReadColorTableExact(b, pm.PixelSize);
        }

        pm.ReadPixData(b);

        // Empty bounds: no pixel data, but the pattern still tiles one pixel from its base address, which QuickDraw reads
        // from whatever memory follows; here that is zeros (pict.md §5, damaged pictures) [ClassicMac].
        if (pm.Data.Length < (pm.PixelSize + 7) / 8)
        {
            pm.Data = new byte[(pm.PixelSize + 7) / 8];
        }

        return pm;
    }

    // PixMap fields after rowBytes + bounds (Executor eatPixMap): pmVersion, packType, packSize, hRes, vRes,
    // pixelType, pixelSize, cmpCount, cmpSize, planeBytes, pmTable, pmReserved.
    private void ReadPixMapFields(Egami.Formats.Extended.MacGraphics.BigEndianReader b)
    {
        b.ReadUInt16();                  // pmVersion
        PackType = b.ReadUInt16();
        b.ReadUInt32();                  // packSize
        b.ReadUInt32();                  // hRes
        b.ReadUInt32();                  // vRes
        PixelType = b.ReadUInt16();
        PixelSize = b.ReadUInt16();
        CmpCount = b.ReadUInt16();
        b.ReadUInt16();                  // cmpSize
        b.ReadUInt32();                  // planeBytes
        b.ReadUInt32();                  // pmTable
        b.ReadUInt32();                  // pmReserved
        if (PixelSize != 1 && PixelSize != 2 && PixelSize != 4 && PixelSize != 8 && PixelSize != 16 && PixelSize != 32)
        {
            throw new NotSupportedException($"PixMap pixelSize {PixelSize} is not a QuickDraw depth");
        }
    }

    // ColorTable: ctSeed, ctFlags, ctSize (entries - 1, signed, so -1 is no entries), then (value, RGB) entries. A device table (ctFlags bit 15)
    // is indexed by position; otherwise each entry's value is its pixel index. Unlisted indices are black.
    internal static RgbaColor[] ReadColorTable(Egami.Formats.Extended.MacGraphics.BigEndianReader b, int pixelSize) => ReadColorTableExact(b, pixelSize).palette;

    internal static (RgbaColor[] palette, (ushort r, ushort g, ushort b)[] exact) ReadColorTableExact(Egami.Formats.Extended.MacGraphics.BigEndianReader b, int pixelSize)
    {
        b.ReadUInt32();                                           // ctSeed
        int ctFlags = b.ReadUInt16();
        int ctSize = b.ReadInt16();                               // signed: -1 is an empty table (ResEdit's ppats)
        bool positional = (ctFlags & 0x8000) != 0;
        var palette = new RgbaColor[1 << Math.Min(pixelSize, 8)];
        var exact = new (ushort r, ushort g, ushort b)[palette.Length];
        for (int i = 0; i < palette.Length; i++)
        {
            palette[i] = new RgbaColor(0, 0, 0);
        }

        for (int i = 0; i <= ctSize; i++)
        {
            int value = b.ReadUInt16();
            int r = b.ReadUInt16(), g = b.ReadUInt16(), bl = b.ReadUInt16();
            int index = positional ? i : value;
            if (index >= 0 && index < palette.Length)
            {
                palette[index] = new RgbaColor((byte)(r >> 8), (byte)(g >> 8), (byte)(bl >> 8));
                exact[index] = ((ushort)r, (ushort)g, (ushort)bl);
            }
        }
        return (palette, exact);
    }

    // PixData into the in-memory layout, as the ROM's pixel-data readers (GetPMData / GetDirectPMData) do: rows
    // under 8 bytes are unpacked; a direct PixMap (pixelType 16) is unpacked for packType 1 and otherwise
    // dispatched on packType whatever its pixel size (ReadDirect); everything else - BitMaps and indexed PixMaps,
    // with any packType and under any bitmap opcode - is one PackBits scan line per row, preceded by a byte count
    // (a word when rowBytes > 250).
    internal void ReadPixData(Egami.Formats.Extended.MacGraphics.BigEndianReader b)
    {
        ReadPixDataRows(b);

        // A rowBytes too small for the width (Inside Macintosh requires rowBytes × 8 ≥ width × pixelSize): QuickDraw reads
        // the rows overlapping, and the last row past the data into whatever memory follows; here that is zeros
        // [ClassicMac].
        long needed = Height <= 0 || Width <= 0 ? 0 : (long)(Height - 1) * RowBytes + ((long)Width * PixelSize + 7) / 8;
        if (needed > Data.Length)
        {
            b.Budget.Charge(needed);
            var data = Data;
            Array.Resize(ref data, checked((int)needed));
            Data = data;
        }
    }

    private void ReadPixDataRows(Egami.Formats.Extended.MacGraphics.BigEndianReader b)
    {
        int height = Math.Max(0, Height);
        long size = (long)RowBytes * height;
        bool direct = IsPixMap && PixelType == 16;
        bool unpacked = RowBytes < 8 || (direct && PackType == 1);

        // The header sizes the rows before any of them is read: unpacked rows must be in the data, and no rows may be larger
        // than the budget lets one buffer be.
        if (unpacked && size > b.Remaining)
        {
            throw new EndOfStreamException();
        }

        // Packed rows are at least a count and one run of 128 bytes (256 for word chunks) per 2 bytes each, however
        // repetitive: a header cannot ask for more rows than the data has bytes for (rows skipped by packType 5 and up
        // are bounded by their counts alone).
        if (!unpacked && height > 0)
        {
            bool skipped = direct && PackType >= 5;
            long perRow = (RowBytes > 250 ? 2 : 1) + (skipped ? 0 : 2L * ((RowBytes + 255) / 256));
            if (perRow * height > b.Remaining)
            {
                throw new EndOfStreamException();
            }
        }

        b.Budget.Charge(size);
        Data = new byte[size];

        if (unpacked)
        {
            var raw = b.ReadBytes(Data.Length).ToArray();
            Buffer.BlockCopy(raw, 0, Data, 0, raw.Length);
            return;
        }
        if (direct)
        {
            ReadDirect(b, height);
            return;
        }

        bool sizesAreWords = RowBytes > 250;
        var line = new byte[RowBytes];
        for (int y = 0; y < height; y++)
        {
            UnpackRow(b, line, sizesAreWords, wordChunks: false, MacOS9);
            Buffer.BlockCopy(line, 0, Data, y * RowBytes, RowBytes);
        }
    }

    // Packed direct pixel data, dispatched on packType as the ROM's GetDirectPMData does (pixelSize is never checked,
    // so a 16-bit map with packType 0, 2 or 4 decodes as wrongly as on a Macintosh):
    // 0 or 2: rows of 3 bytes per pixel (R, G, B) without row counts, expanded to 0RGB; 3: word-chunk PackBits
    // rows; 4: component-plane PackBits rows, cmpCount planes rowBytes/4 wide landing on pixel bytes
    // 4 - cmpCount .. 3 (alpha stays 0 with three planes); 5 and up: the rows are read and discarded, leaving the
    // pixels zero.
    // Mac OS 9 fixes the ROM's 16-bit packType 0: word PackBits, like packType 3.
    private void ReadDirect(Egami.Formats.Extended.MacGraphics.BigEndianReader b, int height)
    {
        bool sizesAreWords = RowBytes > 250;
        int pixels = RowBytes / 4;
        int packType = MacOS9 && PixelSize == 16 && PackType == 0 ? 3 : PackType;
        switch (packType)
        {
            case 3:
                {
                    var line = new byte[RowBytes];
                    for (int y = 0; y < height; y++)
                    {
                        UnpackRow(b, line, sizesAreWords, wordChunks: true, MacOS9);
                        Buffer.BlockCopy(line, 0, Data, y * RowBytes, RowBytes);
                    }
                    return;
                }
            case 4 when MacOS9:
                ReadPlanesMacOS9(b, height, sizesAreWords, pixels);
                return;
            case 4:
                {
                    int planes = Math.Clamp(CmpCount, 1, 4), first = 4 - planes;
                    var packed = new byte[pixels * planes];
                    for (int y = 0; y < height; y++)
                    {
                        UnpackRow(b, packed, sizesAreWords, wordChunks: false, MacOS9);
                        int row = y * RowBytes;
                        for (int k = 0; k < planes; k++)
                        {
                            for (int x = 0; x < pixels; x++)
                            {
                                Data[row + 4 * x + first + k] = packed[k * pixels + x];
                            }
                        }
                    }
                    return;
                }
            default:
                if (packType >= 5)
                {
                    for (int y = 0; y < height; y++)
                    {
                        b.Skip(sizesAreWords ? b.ReadUInt16() : b.ReadByte());
                    }

                    return;
                }
                var raw = b.ReadBytes(pixels * height * 3).ToArray();
                for (int i = 0, s = 0; i < pixels * height; i++, s += 3)
                {
                    Data[4 * i + 1] = raw[s];
                    Data[4 * i + 2] = raw[s + 1];
                    Data[4 * i + 3] = raw[s + 2];
                }
                return;
        }
    }

    // Mac OS 9's component-plane reader (native GetPMData): three planes (bytes 1-3, alpha 0) unless cmpCount is
    // 4, unpacking n = rowBytes - rowBytes/4 bytes (rowBytes with 4 planes) per row. Its packed-row buffer holds
    // only (n + (n >> 7) + 3) & ~3 bytes and the unpack buffer follows it directly, both kept for the whole
    // image: a row packed into more bytes than that spills into the unpack buffer, and the lazy unpacker, reading
    // those bytes after it has overwritten them, repeats early output there (a real Mac OS 9 artifact).
    private void ReadPlanesMacOS9(Egami.Formats.Extended.MacGraphics.BigEndianReader b, int height, bool sizesAreWords, int pixels)
    {
        int planes = CmpCount == 4 ? 4 : 3, first = 4 - planes;
        int n = CmpCount == 4 ? RowBytes : RowBytes - RowBytes / 4;
        int packSize = (n + (n >> 7) + 3) & ~3;
        var memory = new byte[packSize + n];
        for (int y = 0; y < height; y++)
        {
            int count = sizesAreWords ? b.ReadUInt16() : b.ReadByte();
            var packed = b.ReadBytes(count).ToArray();
            Array.Copy(packed, 0, memory, 0, Math.Min(count, memory.Length));
            int src = 0, dst = 0;
            while (dst < n && src < memory.Length)
            {
                sbyte flag = (sbyte)memory[src++];
                if (flag >= 0)
                {
                    for (int i = 0; i <= flag && dst < n && src < memory.Length; i++)
                    {
                        memory[packSize + dst++] = memory[src++];
                    }
                }
                else
                {
                    if (src >= memory.Length)
                    {
                        break;
                    }

                    byte v = memory[src++];
                    for (int i = 0; i < 1 - flag && dst < n; i++)
                    {
                        memory[packSize + dst++] = v;
                    }
                }
            }
            int row = y * RowBytes;
            for (int k = 0; k < planes; k++)
            {
                for (int x = 0; x < pixels; x++)
                {
                    int at = k * pixels + x;
                    if (at < n)
                    {
                        Data[row + 4 * x + first + k] = memory[packSize + at];
                    }
                }
            }
        }
    }

    // One PackBits scan line: [byteCount] then flag-counted runs until byteCount is consumed. flag < 0 repeats the
    // next unit 1 - flag times; flag >= 0 copies flag + 1 units; -128 is a no-op in the ROM (Apple TN1023) and a
    // run of 129 in Mac OS 9. A unit is a byte, or a word for 16-bit pixels.
    private static void UnpackRow(Egami.Formats.Extended.MacGraphics.BigEndianReader b, byte[] outRow, bool sizesAreWords, bool wordChunks, bool macOS9)
    {
        int packedBytes = sizesAreWords ? b.ReadUInt16() : b.ReadByte();
        var src = b.ReadBytes(packedBytes);
        Array.Clear(outRow);
        MacPackBits.Unpack(src, outRow, new PackBitsOptions { UnitSize = wordChunks ? 2 : 1, Flag80IsRun = macOS9 });
    }
}
