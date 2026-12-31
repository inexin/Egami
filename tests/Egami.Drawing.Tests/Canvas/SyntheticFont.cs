using System.Buffers.Binary;
using System.Runtime.InteropServices;

using Egami.Fonts;

namespace Egami.Drawing.Tests.Canvas;

/// <summary>A minimal TrueType font built in memory: straight-edged glyphs, and optionally one COLR version 1 glyph.</summary>
internal static class SyntheticFont
{
    /// <summary>A rectangle as one glyph contour.</summary>
    public static (short X, short Y)[] Box(int x0, int y0, int x1, int y1)
        => [((short)x0, (short)y0), ((short)x0, (short)y1), ((short)x1, (short)y1), ((short)x1, (short)y0)];

    /// <summary>
    /// A face whose glyph 1 draws <paramref name="contours"/> and is mapped from each of <paramref name="chars"/>. With
    /// <paramref name="transforms"/>, glyph 2, mapped from 'C', is a color glyph: that many nested scales by
    /// <paramref name="scale"/> around glyph 1 filled red, or filled with the COLR paint table <paramref name="fill"/>. The
    /// palette is red, then blue. With <paramref name="clip"/> the color glyph has a clip box from minus that to that
    /// both ways: one with no area for 0. With
    /// <paramref name="header"/> glyph 1's header box is wrong: from 0 to that both ways, whatever its points are.
    /// </summary>
    public static Typeface Build(int unitsPerEm, (short X, short Y)[][] contours, string chars = "A", int? transforms = null, double scale = 1, byte[]? fill = null, int? clip = null, int? header = null)
    {
        byte[] glyph = Glyph(contours, header);
        int glyphs = transforms is null ? 2 : 3;
        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["cmap"] = Cmap(chars, transforms is not null),
            ["glyf"] = glyph,
            ["head"] = Head(unitsPerEm, contours),
            ["hhea"] = Join([0x00010000], U16(unitsPerEm), U16(-unitsPerEm / 4), new byte[26], U16(glyphs)),
            ["hmtx"] = Join([], [.. Enumerable.Range(0, glyphs).SelectMany(_ => Join([], U16(unitsPerEm), U16(0)))]),
            ["loca"] = Join([0, 0, glyph.Length, .. glyphs > 2 ? [glyph.Length] : Array.Empty<int>()]),
            ["maxp"] = Join([0x00005000], U16(glyphs)),
        };
        if (transforms is int n)
        {
            tables["COLR"] = Colr(n, scale, fill ?? Solid(0), clip);
            tables["CPAL"] = Join([], U16(0), U16(2), U16(1), U16(2), U32(14), U16(0), [0, 0, 255, 255, 255, 0, 0, 255]);
        }

        var font = new List<byte>(Join([0x00010000], U16(tables.Count), new byte[6]));
        int offset = 12 + (16 * tables.Count);
        foreach ((string tag, byte[] data) in tables)
        {
            font.AddRange([.. tag.Select(c => (byte)c), .. U32(0), .. U32(offset), .. U32(data.Length)]);
            offset += (data.Length + 3) & ~3;
        }

        foreach (byte[] data in tables.Values)
        {
            font.AddRange(data);
            font.AddRange(new byte[(4 - (data.Length % 4)) % 4]);
        }

        return Typeface.FromMemory(font.ToArray());
    }

    /// <summary>A PaintSolid of a palette entry; 0xFFFF is the text's color.</summary>
    public static byte[] Solid(int entry) => [2, .. U16(entry), .. U16(0x4000)];

    /// <summary>A PaintRadialGradient between two circles, its color line's extend and (offset, palette entry) stops.</summary>
    public static byte[] Radial(int x0, int y0, int r0, int x1, int y1, int r1, int extend, params (float Offset, int Entry)[] stops)
        => [6, 0, 0, 16, .. U16(x0), .. U16(y0), .. U16(r0), .. U16(x1), .. U16(y1), .. U16(r1), .. ColorLine(extend, stops)];

    /// <summary>A PaintSweepGradient around a center between two angles in degrees, padded.</summary>
    public static byte[] Sweep(int x, int y, float startAngle, float endAngle, params (float Offset, int Entry)[] stops)
        => [8, 0, 0, 12, .. U16(x), .. U16(y), .. F2Dot14((startAngle / 180) - 1), .. F2Dot14((endAngle / 180) - 1), .. ColorLine(0, stops)];

    private static byte[] ColorLine(int extend, (float Offset, int Entry)[] stops)
        => [(byte)extend, .. U16(stops.Length), .. stops.SelectMany(s => (byte[])[.. F2Dot14(s.Offset), .. U16(s.Entry), .. U16(0x4000)])];

    private static byte[] F2Dot14(float value) => U16((int)MathF.Round(value * 16384));

    private static byte[] Glyph((short X, short Y)[][] contours, int? header)
    {
        var bytes = new List<byte>(U16(contours.Length));
        if (header is int to)
        {
            bytes.AddRange([.. U16(0), .. U16(0), .. U16(to), .. U16(to)]);
        }
        else
        {
            AddBounds(bytes, contours);
        }

        int end = -1;
        foreach ((short X, short Y)[] contour in contours)
        {
            end += contour.Length;
            bytes.AddRange(U16(end));
        }

        bytes.AddRange(U16(0));
        bytes.AddRange(Enumerable.Repeat((byte)1, end + 1));
        (short X, short Y)[] points = [.. contours.SelectMany(c => c)];
        for (int i = 0; i < points.Length; i++)
        {
            bytes.AddRange(U16(points[i].X - (i == 0 ? 0 : points[i - 1].X)));
        }

        for (int i = 0; i < points.Length; i++)
        {
            bytes.AddRange(U16(points[i].Y - (i == 0 ? 0 : points[i - 1].Y)));
        }

        bytes.AddRange(new byte[(4 - (bytes.Count % 4)) % 4]);
        return [.. bytes];
    }

    private static void AddBounds(List<byte> bytes, (short X, short Y)[][] contours)
    {
        (short X, short Y)[] all = [.. contours.SelectMany(c => c)];
        bytes.AddRange([.. U16(all.Min(p => p.X)), .. U16(all.Min(p => p.Y)), .. U16(all.Max(p => p.X)), .. U16(all.Max(p => p.Y))]);
    }

    private static byte[] Head(int unitsPerEm, (short X, short Y)[][] contours)
    {
        var bytes = new List<byte>(Join([0x00010000, 0x00010000, 0, 0x5F0F3CF5], U16(0), U16(unitsPerEm), new byte[16]));
        AddBounds(bytes, contours);
        bytes.AddRange([.. U16(0), .. U16(8), .. U16(2), .. U16(1), .. U16(0)]);
        return [.. bytes];
    }

    // Format 4: one segment per character, then the closing one.
    private static byte[] Cmap(string chars, bool color)
    {
        List<(int Code, int Glyph)> map = [.. chars.Select(c => ((int)c, 1))];
        if (color)
        {
            map.Add(('C', 2));
        }

        map.Sort();
        map.Add((0xFFFF, 0));
        int count = map.Count;
        byte[] table = Join(
            [],
            U16(4), U16(16 + (8 * count)), U16(0), U16(2 * count), new byte[6],
            [.. map.SelectMany(m => U16(m.Code))], U16(0),
            [.. map.SelectMany(m => U16(m.Code))],
            [.. map.SelectMany(m => U16(m.Glyph - m.Code))],
            new byte[2 * count]);
        return Join([], U16(0), U16(1), U16(3), U16(1), U32(12), table);
    }

    private static byte[] Colr(int transforms, double scale, byte[] fill, int? clip)
    {
        // Header, then a base glyph list of one record whose paint follows it.
        var bytes = new List<byte>(Join([], U16(1), U16(0), U32(0), U32(0), U16(0), U32(34), U32(0), U32(0), U32(0), U32(0)));
        bytes.AddRange([.. U32(1), .. U16(2), .. U32(10)]);
        for (int i = 0; i < transforms; i++)
        {
            // PaintTransform: the child after its Affine2x3, which is right after this header.
            bytes.AddRange([12, 0, 0, 31, 0, 0, 7, .. U32((long)(scale * 65536)), .. U32(0), .. U32(0), .. U32((long)(scale * 65536)), .. U32(0), .. U32(0)]);
        }

        bytes.AddRange([10, 0, 0, 6, .. U16(1)]);
        bytes.AddRange(fill);
        if (clip is int half)
        {
            // A ClipList of one record, glyph 2, its ClipBox right after it.
            U32(bytes.Count).CopyTo(CollectionsMarshal.AsSpan(bytes)[22..]);
            bytes.AddRange([1, .. U32(1), .. U16(2), .. U16(2), 0, 0, 12, 1, .. U16(-half), .. U16(-half), .. U16(half), .. U16(half)]);
        }

        return [.. bytes];
    }

    private static byte[] U16(int value)
    {
        byte[] bytes = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, unchecked((ushort)value));
        return bytes;
    }

    private static byte[] U32(long value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, unchecked((uint)value));
        return bytes;
    }

    private static byte[] Join(int[] longs, params byte[][] parts) => [.. longs.SelectMany(l => U32(l)), .. parts.SelectMany(p => p)];
}
