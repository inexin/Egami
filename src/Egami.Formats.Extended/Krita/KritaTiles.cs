using System.Buffers;
using System.Buffers.Text;
using System.Runtime.InteropServices;

using Egami.Pixels;

namespace Egami.Formats.Extended.Krita;

/// <summary>
/// A layer's tile data (KDE's "Tile Data Format" page, version 2): a text header, then tiles of <c>x,y,compression,size</c>
/// and their bytes. The bytes of an <c>LZF</c> tile start with a flag: 1 for LZF of the tile with all pixels' first bytes
/// first, then their second bytes and so on; 0 for the tile as it is.
/// </summary>
internal sealed class KritaTiles
{
    private const int MaxTileSide = 1024, MaxCoordinate = 1 << 24;
    private readonly byte[] _data;
    private readonly int _length;
    private readonly List<(int X, int Y, int Offset, int Size, bool Lzf)> _tiles = [];

    private KritaTiles(byte[] data, int length) => (_data, _length) = (data, length);

    public int TileWidth { get; private set; }

    public int TileHeight { get; private set; }

    public int PixelSize { get; private set; }

    public bool IsEmpty => _tiles.Count == 0;

    /// <summary>Reads the header and where each tile is; nothing is decompressed.</summary>
    public static KritaTiles Parse(byte[] data, int length, int pixelSize)
    {
        KritaTiles tiles = new(data, length);
        int at = 0;
        if (tiles.Field(ref at, "VERSION "u8) != 2)
        {
            throw new UnsupportedFormatException("Only version 2 of Krita's tile data is read.");
        }

        tiles.TileWidth = tiles.Field(ref at, "TILEWIDTH "u8);
        tiles.TileHeight = tiles.Field(ref at, "TILEHEIGHT "u8);
        tiles.PixelSize = tiles.Field(ref at, "PIXELSIZE "u8);
        if (tiles.TileWidth is < 1 or > MaxTileSide || tiles.TileHeight is < 1 or > MaxTileSide || tiles.PixelSize != pixelSize)
        {
            throw KritaDocument.Corrupt($"the tile data is for tiles of {tiles.TileWidth}×{tiles.TileHeight} pixels of {tiles.PixelSize} bytes.");
        }

        int count = tiles.Field(ref at, "DATA "u8);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> line = tiles.Line(ref at);
            int x = Number(ref line), y = Number(ref line);
            int comma = line.IndexOf((byte)',');
            bool lzf = comma > 0 && line[..comma].SequenceEqual("LZF"u8);
            if (comma < 0 || !(lzf || line[..comma].SequenceEqual("NONE"u8)))
            {
                throw KritaDocument.Corrupt("a tile has an unknown compression.");
            }

            line = line[(comma + 1)..];
            int size = Number(ref line);
            if (size < 0 || size > length - at || x is < -MaxCoordinate or > MaxCoordinate || y is < -MaxCoordinate or > MaxCoordinate)
            {
                throw KritaDocument.Corrupt("a tile's place or size is out of range.");
            }

            tiles._tiles.Add((x, y, at, size, lzf));
            at += size;
        }

        return tiles;
    }

    /// <summary>Returns the smallest rectangle holding the tiles, in the layer's own coordinates.</summary>
    public (long X0, long Y0, long X1, long Y1) Bounds()
    {
        long x0 = long.MaxValue, y0 = long.MaxValue, x1 = long.MinValue, y1 = long.MinValue;
        foreach ((int x, int y, _, _, _) in _tiles)
        {
            (x0, y0) = (Math.Min(x0, x), Math.Min(y0, y));
            (x1, y1) = (Math.Max(x1, (long)x + TileWidth), Math.Max(y1, (long)y + TileHeight));
        }

        return IsEmpty ? default : (x0, y0, x1, y1);
    }

    /// <summary>
    /// Decompresses the tiles that reach the <paramref name="width"/>×<paramref name="height"/> area and hands <paramref name="row"/> each of their rows within
    /// it: the row and first column there, and the stored pixels, channels in the file's order. <paramref name="decompressed"/>
    /// is told each tile's size before it is decompressed.
    /// </summary>
    public void Read(int offsetX, int offsetY, int width, int height, Action<long> decompressed, Action<int, int, ReadOnlySpan<byte>> row)
    {
        int bytes = TileWidth * TileHeight * PixelSize;
        byte[] planar = ArrayPool<byte>.Shared.Rent(bytes);
        byte[] pixels = ArrayPool<byte>.Shared.Rent(bytes);
        try
        {
            foreach ((int x, int y, int offset, int size, bool lzf) in _tiles)
            {
                long left = (long)x + offsetX, top = (long)y + offsetY;
                int x0 = (int)Math.Clamp(-left, 0, TileWidth), x1 = (int)Math.Clamp(width - left, 0, TileWidth);
                int y0 = (int)Math.Clamp(-top, 0, TileHeight), y1 = (int)Math.Clamp(height - top, 0, TileHeight);
                if (x0 >= x1 || y0 >= y1)
                {
                    continue;
                }

                decompressed(bytes);
                ReadOnlySpan<byte> tile = Tile(_data.AsSpan(offset, size), lzf, planar.AsSpan(0, bytes), pixels.AsSpan(0, bytes));
                for (int ty = y0; ty < y1; ty++)
                {
                    row((int)(top + ty), (int)(left + x0), tile.Slice(((ty * TileWidth) + x0) * PixelSize, (x1 - x0) * PixelSize));
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(planar);
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    /// <summary>
    /// Decompresses LZF (liblzf's block format): literal runs of 1 to 32 bytes and references of 3 to 264 bytes up to 8 KiB
    /// back. Returns false unless it fills <paramref name="output"/> exactly.
    /// </summary>
    internal static bool Decompress(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int from = 0, to = 0;
        while (from < input.Length)
        {
            int control = input[from++];
            if (control < 32)
            {
                int run = control + 1;
                if (run > input.Length - from || run > output.Length - to)
                {
                    return false;
                }

                input.Slice(from, run).CopyTo(output[to..]);
                (from, to) = (from + run, to + run);
                continue;
            }

            int length = control >> 5;
            if (length == 7)
            {
                if (from >= input.Length)
                {
                    return false;
                }

                length += input[from++];
            }

            length += 2;
            if (from >= input.Length)
            {
                return false;
            }

            int back = (((control & 31) << 8) | input[from++]) + 1;
            if (back > to || length > output.Length - to)
            {
                return false;
            }

            if (back >= length)
            {
                output.Slice(to - back, length).CopyTo(output[to..]);
                to += length;
            }
            else
            {
                // The reference overlaps what it writes: the bytes repeat.
                for (int i = 0; i < length; i++, to++)
                {
                    output[to] = output[to - back];
                }
            }
        }

        return to == output.Length;
    }

    /// <summary>Returns a tile's pixels, decompressed into <paramref name="pixels"/> when they were compressed.</summary>
    private ReadOnlySpan<byte> Tile(ReadOnlySpan<byte> stored, bool lzf, Span<byte> planar, Span<byte> pixels)
    {
        if (lzf && stored.Length > 0 && stored[0] == 1)
        {
            if (!Decompress(stored[1..], planar))
            {
                throw KritaDocument.Corrupt("a tile's LZF data is damaged.");
            }

            int count = planar.Length / PixelSize;
            for (int b = 0; b < PixelSize; b++)
            {
                ReadOnlySpan<byte> plane = planar.Slice(b * count, count);
                for (int i = 0, at = b; i < plane.Length; i++, at += PixelSize)
                {
                    pixels[at] = plane[i];
                }
            }

            return pixels;
        }

        ReadOnlySpan<byte> raw = !lzf ? stored : stored.Length > 0 && stored[0] == 0 ? stored[1..] : default;
        return raw.Length == planar.Length ? raw : throw KritaDocument.Corrupt("a tile is not the size of a tile.");
    }

    private static int Number(ref ReadOnlySpan<byte> line)
    {
        if (!Utf8Parser.TryParse(line, out int value, out int used))
        {
            throw KritaDocument.Corrupt("the tile data has a number it cannot read.");
        }

        line = line[used..];
        if (line.StartsWith(","u8))
        {
            line = line[1..];
        }

        return value;
    }

    private ReadOnlySpan<byte> Line(ref int at)
    {
        ReadOnlySpan<byte> rest = _data.AsSpan(at, _length - at);
        int end = rest[..Math.Min(rest.Length, 128)].IndexOf((byte)'\n');
        if (end < 0)
        {
            throw KritaDocument.Corrupt("the tile data ends early.");
        }

        at += end + 1;
        return rest[..end];
    }

    private int Field(ref int at, ReadOnlySpan<byte> name)
    {
        ReadOnlySpan<byte> line = Line(ref at);
        if (!line.StartsWith(name))
        {
            throw KritaDocument.Corrupt("the tile data's header is not as expected.");
        }

        line = line[name.Length..];
        int value = Number(ref line);
        return value >= 0 ? value : throw KritaDocument.Corrupt("the tile data's header has a negative value.");
    }
}

/// <summary>Writes stored pixels (BGRA or gray and alpha for integers, RGBA or gray and alpha for floats) as Egami's.</summary>
internal static class KritaPixels
{
    public static PixelLayoutInfo Layout(KritaColorSpace space) => (space.OutputDepth, space.IsGray) switch
    {
        (8, false) => Rgba8.Layout,
        (8, true) => GrayAlpha8.Layout,
        (16, false) => Rgba16.Layout,
        (16, true) => GrayAlpha16.Layout,
        _ => RgbaF32.Layout,
    };

    public static Raster Create(KritaColorSpace space, int width, int height, EgamiContext context) => (space.OutputDepth, space.IsGray) switch
    {
        (8, false) => Raster.Create<Rgba8>(width, height, context),
        (8, true) => Raster.Create<GrayAlpha8>(width, height, context),
        (16, false) => Raster.Create<Rgba16>(width, height, context),
        (16, true) => Raster.Create<GrayAlpha16>(width, height, context),
        _ => Raster.Create<RgbaF32>(width, height, context),
    };

    /// <summary>Writes <paramref name="stored"/> pixels to row <paramref name="y"/> from column <paramref name="x"/>.</summary>
    public static void Write(Raster target, KritaColorSpace space, int y, int x, ReadOnlySpan<byte> stored)
    {
        int count = stored.Length / space.PixelSize;
        switch (target)
        {
            case Raster<Rgba8> rgba8:
                Span<Rgba8> bytes = rgba8.Row(y).Slice(x, count);
                for (int i = 0; i < bytes.Length; i++)
                {
                    bytes[i] = new Rgba8(stored[(4 * i) + 2], stored[(4 * i) + 1], stored[4 * i], stored[(4 * i) + 3]);
                }

                break;
            case Raster<Rgba16> rgba16:
                ReadOnlySpan<ushort> words = MemoryMarshal.Cast<byte, ushort>(stored);
                Span<Rgba16> deep = rgba16.Row(y).Slice(x, count);
                for (int i = 0; i < deep.Length; i++)
                {
                    deep[i] = new Rgba16(words[(4 * i) + 2], words[(4 * i) + 1], words[4 * i], words[(4 * i) + 3]);
                }

                break;
            case Raster<GrayAlpha8> or Raster<GrayAlpha16>:
                stored.CopyTo(target is Raster<GrayAlpha8> gray
                    ? MemoryMarshal.AsBytes(gray.Row(y).Slice(x, count))
                    : MemoryMarshal.AsBytes(((Raster<GrayAlpha16>)target).Row(y).Slice(x, count)));
                break;
            case Raster<RgbaF32> floats:
                Floats(floats.Row(y).Slice(x, count), space, stored);
                break;
        }
    }

    private static void Floats(Span<RgbaF32> target, KritaColorSpace space, ReadOnlySpan<byte> stored)
    {
        ReadOnlySpan<Half> halves = MemoryMarshal.Cast<byte, Half>(stored);
        ReadOnlySpan<float> singles = MemoryMarshal.Cast<byte, float>(stored);
        bool half = space.Depth == KritaDepth.F16;
        for (int i = 0; i < target.Length; i++)
        {
            if (space.IsGray)
            {
                float l = half ? (float)halves[2 * i] : singles[2 * i];
                float a = half ? (float)halves[(2 * i) + 1] : singles[(2 * i) + 1];
                target[i] = new RgbaF32(l, l, l, a);
            }
            else
            {
                int at = 4 * i;
                target[i] = half
                    ? new RgbaF32((float)halves[at], (float)halves[at + 1], (float)halves[at + 2], (float)halves[at + 3])
                    : new RgbaF32(singles[at], singles[at + 1], singles[at + 2], singles[at + 3]);
            }
        }
    }
}
