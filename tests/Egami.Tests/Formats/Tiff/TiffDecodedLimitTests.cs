using System.Buffers.Binary;
using System.IO.Compression;

using Egami.Formats;
using Egami.Pixels;

namespace Egami.Tests.Formats.Tiff;

/// <summary>SafetyLimits.MaxPixels against the pixels a read decodes: a window or an overview of a huge tiled TIFF loads with the defaults.</summary>
public class TiffDecodedLimitTests
{
    private const int Side = 20_000;
    private const int Tile = 512;

    /// <summary>
    /// Builds a 20000 × 20000 tiled 8-bit gray TIFF with overviews of 10000, 5000, 2500 and 1250 pixels, as a COG has, every tile
    /// one shared Deflate stream of the value <paramref name="gray"/>, so the file is small.
    /// </summary>
    private static byte[] HugeTiled(byte gray)
    {
        using MemoryStream file = new();
        BinaryWriter writer = new(file);
        writer.Write("II"u8);
        writer.Write((ushort)42);
        writer.Write(8u);
        byte[] tile = Compressed(gray);
        int[] sides = [Side, Side / 2, Side / 4, Side / 8, Side / 16];
        for (int level = 0; level < sides.Length; level++)
        {
            int side = sides[level];
            int across = (side + Tile - 1) / Tile;
            int count = across * across;
            long start = file.Position;
            const int Entries = 11;
            long offsetsAt = start + 2 + (Entries * 12) + 4;
            long countsAt = offsetsAt + (4L * count);
            long tileAt = countsAt + (4L * count);
            long next = level == sides.Length - 1 ? 0 : tileAt + tile.Length;
            writer.Write((ushort)Entries);
            Entry(writer, 254, 4, 1, level == 0 ? 0u : 1u);
            Entry(writer, 256, 4, 1, (uint)side);
            Entry(writer, 257, 4, 1, (uint)side);
            Entry(writer, 258, 3, 1, 8);
            Entry(writer, 259, 3, 1, 8);
            Entry(writer, 262, 3, 1, 1);
            Entry(writer, 277, 3, 1, 1);
            Entry(writer, 322, 3, 1, Tile);
            Entry(writer, 323, 3, 1, Tile);
            Entry(writer, 324, 4, (uint)count, (uint)offsetsAt);
            Entry(writer, 325, 4, (uint)count, (uint)countsAt);
            writer.Write((uint)next);
            for (int i = 0; i < count; i++)
            {
                writer.Write((uint)tileAt);
            }

            for (int i = 0; i < count; i++)
            {
                writer.Write((uint)tile.Length);
            }

            writer.Write(tile);
        }

        writer.Flush();
        return file.ToArray();
    }

    /// <summary>Builds an uncompressed 8-bit gray TIFF in strips of <paramref name="rows"/> rows, its pixels 9.</summary>
    private static byte[] Striped(int width, int height, int rows)
    {
        using MemoryStream file = new();
        BinaryWriter writer = new(file);
        writer.Write("II"u8);
        writer.Write((ushort)42);
        writer.Write(8u);
        int strips = (height + rows - 1) / rows;
        const int Entries = 9;
        long offsetsAt = 8 + 2 + (Entries * 12) + 4;
        long countsAt = offsetsAt + (4L * strips);
        long dataAt = countsAt + (4L * strips);
        writer.Write((ushort)Entries);
        Entry(writer, 256, 4, 1, (uint)width);
        Entry(writer, 257, 4, 1, (uint)height);
        Entry(writer, 258, 3, 1, 8);
        Entry(writer, 259, 3, 1, 1);
        Entry(writer, 262, 3, 1, 1);
        Entry(writer, 273, 4, (uint)strips, (uint)offsetsAt);
        Entry(writer, 277, 3, 1, 1);
        Entry(writer, 278, 3, 1, (uint)rows);
        Entry(writer, 279, 4, (uint)strips, (uint)countsAt);
        writer.Write(0u);
        for (int i = 0; i < strips; i++)
        {
            writer.Write((uint)(dataAt + ((long)i * width * rows)));
        }

        for (int i = 0; i < strips; i++)
        {
            writer.Write((uint)(width * Math.Min(rows, height - (i * rows))));
        }

        writer.Write(Enumerable.Repeat((byte)9, width * height).ToArray());
        writer.Flush();
        return file.ToArray();
    }

    private static void Entry(BinaryWriter writer, ushort tag, ushort type, uint count, uint value)
    {
        writer.Write(tag);
        writer.Write(type);
        writer.Write(count);
        writer.Write(value);
    }

    private static byte[] Compressed(byte gray)
    {
        using MemoryStream packed = new();
        using (ZLibStream zlib = new(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            zlib.Write(Enumerable.Repeat(gray, Tile * Tile).ToArray());
        }

        return packed.ToArray();
    }

    [Fact]
    public void AWindowOfAHugeTiledTiffLoadsWithTheDefaultLimits()
    {
        byte[] file = HugeTiled(77);
        using Raster<Gray8> window = Raster.Load<Gray8>(file, options: new ReaderOptions { Region = new Rect(10_000, 10_100, 512, 512) });
        Assert.Equal((512, 512), (window.Width, window.Height));
        Assert.Equal(77, window.Row(300)[200].L);
    }

    [Fact]
    public void AnOverviewOfAHugeTiledTiffLoadsWithTheDefaultLimits()
    {
        byte[] file = HugeTiled(77);
        using Raster<Gray8> overview = Raster.Load<Gray8>(file, options: new ReaderOptions { MinimumSize = new Size(1250, 1250) });
        Assert.Equal((1250, 1250), (overview.Width, overview.Height));
        Assert.Equal(77, overview.Row(1249)[1249].L);
    }

    [Fact]
    public void AProbeOfAHugeTiledTiffSaysItsSize()
    {
        RasterInfo info = Raster.Probe(HugeTiled(77));
        Assert.Equal((Side, Side), (info.Width, info.Height));
    }

    [Fact]
    public void AWholeLoadOfAHugeTiledTiffBreaksMaxPixels()
    {
        byte[] file = HugeTiled(77);
        LimitExceededException whole = Assert.Throws<LimitExceededException>(() => Raster.Load<Gray8>(file));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), whole.LimitName);

        // A region that touches more tiles than MaxPixels allows is limited too, as is one under a smaller limit.
        Assert.Throws<LimitExceededException>(() => Raster.Load<Gray8>(file, options: new ReaderOptions { Region = new Rect(0, 0, Side, 15_000) }));
        EgamiContext tight = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = 512 * 512 } };
        Assert.Throws<LimitExceededException>(() => Raster.Load<Gray8>(file, tight, new ReaderOptions { Region = new Rect(100, 100, 512, 512) }));
        using Raster<Gray8> aligned = Raster.Load<Gray8>(file, tight, new ReaderOptions { Region = new Rect(512, 1024, 512, 512) });
        Assert.Equal(77, aligned.Row(0)[0].L);
    }

    [Fact]
    public void AStripedTiffCountsWholeRowsOfStrips()
    {
        // 20000 wide, 16-row strips: a window decodes whole rows of strips.
        byte[] file = Striped(20_000, 64, 16);
        EgamiContext tight = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = 20_000L * 31 } };
        using Raster<Gray8> part = Raster.Load<Gray8>(file, tight, new ReaderOptions { Region = new Rect(5000, 0, 100, 16) });
        Assert.Equal(16, part.Height);
        Assert.Throws<LimitExceededException>(() => Raster.Load<Gray8>(file, tight, new ReaderOptions { Region = new Rect(5000, 8, 100, 16) }));
    }

    [Fact]
    public void AFormatThatDecodesWholeChecksItsWholeSizeForARegion()
    {
        // QOI decodes from the first pixel on, so a region read of a 20000 × 20000 header still breaks MaxPixels.
        byte[] qoi = new byte[14 + 8];
        "qoif"u8.CopyTo(qoi);
        BinaryPrimitives.WriteUInt32BigEndian(qoi.AsSpan(4), Side);
        BinaryPrimitives.WriteUInt32BigEndian(qoi.AsSpan(8), Side);
        qoi[12] = 3;
        qoi[^1] = 1;
        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load<Rgb8>(qoi, options: new ReaderOptions { Region = new Rect(0, 0, 64, 64) }));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), e.LimitName);
    }
}
