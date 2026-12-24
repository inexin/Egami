using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Jpeg;
using Egami.Formats.Tiff;
using Egami.Formats.Webp;
using Egami.Pixels;

namespace Egami.Tests.Formats.Tiff;

/// <summary>What a page's strips, tiles and keys may cost, and JPEG pages with alpha.</summary>
public class TiffUnitBoundsTests
{
    [Fact]
    public void GeoKeyValuesCountAgainstTheMetadataLimit()
    {
        const int Keys = 100, Values = 1000;
        List<(int, int, int, int)> keys = [.. Enumerable.Range(0, Keys).Select(i => (4000 + i, 34736, Values, 0))];
        byte[] data = GeoTiffFiles.Build(
        [
            GeoTag.Shorts(34735, GeoTiffFiles.Directory(1, 0, [.. keys])),
            GeoTag.Doubles(34736, new double[Values]),
        ]);
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 100_000 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(data, context));
        Assert.Equal(nameof(SafetyLimits.MaxMetadataBytes), e.LimitName);
    }

    [Fact]
    public void AStreamLargerThanItsTileIsNotDecoded()
    {
        using Raster<Rgb8> large = Raster.Create<Rgb8>(1024, 1024);
        MemoryStream stream = new();
        large.Save(stream, WebpFormat.Info, new WebpWriterOptions { Lossless = true });
        byte[] unit = stream.ToArray();
        byte[] data = Tiff(
            [unit],
            offsets => [Long(256, 32), Long(257, 32), Short(258, 8, 8, 8), Short(259, 50001), Short(262, 2), Short(277, 3),
                Long(322, 16), Long(323, 16), Long(324, offsets[0], offsets[0], offsets[0], offsets[0]),
                Long(325, (uint)unit.Length, (uint)unit.Length, (uint)unit.Length, (uint)unit.Length)]);

        Assert.Throws<CorruptDataException>(() => Raster.Load(data, options: new ReaderOptions { Recovery = RecoveryMode.Strict }));
        using Raster lenient = Raster.Load(data);
        Assert.NotEmpty(lenient.Metadata.Warnings);
    }

    [Fact]
    public void AnOldStyleStreamThatFailsIsTriedOnce()
    {
        byte[] junk = new byte[1 << 20];
        junk[0] = 0xFF;
        junk[1] = 0xD8;
        byte[] data = Tiff(
            [junk],
            offsets => [Long(256, 1), Long(257, 500), Short(258, 8), Short(259, 6), Short(262, 1), Short(277, 1), Long(278, 1),
                Long(513, offsets[0]), Long(514, (uint)junk.Length)]);
        EgamiContext context = EgamiContext.Default with { MaxParallelism = 1 };

        long before = GC.GetAllocatedBytesForCurrentThread();
        using Raster raster = Raster.Load(data, context);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(500, raster.Height);
        Assert.True(allocated < 50_000_000, $"{allocated:N0} bytes allocated");
    }

    [Fact]
    public void TilesTooLargeForABufferAreRefused()
    {
        byte[] data = Tiff(
            [[0x80, 0x40, 0x40]],
            offsets => [Long(256, 16), Long(257, 16), Short(258, 8), Short(259, 5), Short(262, 1), Short(277, 1),
                Long(322, 65536), Long(323, 65536), Long(324, offsets[0]), Long(325, 3)]);

        Assert.Throws<LimitExceededException>(() => Raster.Load(new MemoryStream(data)));
        Assert.Throws<LimitExceededException>(() => TiffImage.ReadBand(new MemoryStream(data), 0));
    }

    [Fact]
    public void StripsWithoutByteCountsEndAtTheNextStripInTheFile()
    {
        // Three PackBits strips of one row each, stored in the order last, first, middle, with no byte counts.
        byte[] data = Tiff(
            [[1, 5, 6], [1, 1, 2], [1, 3, 4]],
            offsets => [Long(256, 2), Long(257, 3), Short(258, 8), Short(259, 32773), Short(262, 1),
                Long(273, offsets[1], offsets[2], offsets[0]), Short(277, 1), Long(278, 1)]);

        using Raster<Gray8> raster = Raster.Load<Gray8>(data);

        Assert.Equal([1, 2, 3, 4, 5, 6], Enumerable.Range(0, 6).Select(i => (int)raster.GetPixel(i % 2, i / 2).L));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void StripsWithoutByteCountsAreNotScannedForEveryStrip()
    {
        const int Strips = 65_535;
        byte[] data = Tiff(
            [[0, 9]],
            offsets => [Long(256, 1), Long(257, Strips), Short(258, 8), Short(259, 32773), Short(262, 1),
                Long(273, [.. Enumerable.Repeat(offsets[0], Strips)]), Short(277, 1), Long(278, 1)]);

        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        using Raster raster = Raster.Load(data);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void AJpegPageWithAFourthSampleKeepsItsColors(int extra)
    {
        // A four-component JPEG with no Adobe segment holding R = 200, G = 100, B = 50 and a fourth sample of 128, as GDAL
        // writes RGBA. The CMYK writer stores inks inverted, so the inks given here are the complements.
        using Raster<Cmyk8> inks = Raster.Create<Cmyk8>(16, 16);
        for (int y = 0; y < 16; y++)
        {
            inks.Row(y).Fill(new Cmyk8(55, 155, 205, 127));
        }

        MemoryStream stream = new();
        inks.Save(stream, JpegFormat.Info, new JpegWriterOptions { Quality = 100 });
        byte[] unit = WithoutAdobe(stream.ToArray());
        byte[] data = Tiff(
            [unit],
            offsets => [Long(256, 16), Long(257, 16), Short(258, 8, 8, 8, 8), Short(259, 7), Short(262, 2), Long(273, offsets[0]),
                Short(277, 4), Long(278, 16), Long(279, (uint)unit.Length), Short(338, (ushort)extra)]);

        using Raster<Rgba8> raster = Raster.Load<Rgba8>(data);

        Rgba8 p = raster.GetPixel(8, 8);
        Rgba8 expected = extra switch
        {
            0 => new Rgba8(200, 100, 50, 255),
            1 => new Rgba8(255, 199, 100, 128),
            _ => new Rgba8(200, 100, 50, 128),
        };
        Assert.InRange(p.R, expected.R - 3, Math.Min(255, expected.R + 3));
        Assert.InRange(p.G, expected.G - 3, expected.G + 3);
        Assert.InRange(p.B, expected.B - 3, expected.B + 3);
        Assert.InRange(p.A, expected.A - 2, Math.Min(255, expected.A + 2));
    }

    private static byte[] WithoutAdobe(byte[] jpeg)
    {
        for (int at = 2; at + 4 <= jpeg.Length && jpeg[at] == 0xFF;)
        {
            int length = BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(at + 2)) + 2;
            if (jpeg[at + 1] == 0xEE)
            {
                return [.. jpeg[..at], .. jpeg[(at + length)..]];
            }

            at += length;
        }

        return jpeg;
    }

    private static (int Tag, int Type, uint[] Values) Short(int tag, params ushort[] values) => (tag, 3, [.. values.Select(v => (uint)v)]);

    private static (int Tag, int Type, uint[] Values) Long(int tag, params uint[] values) => (tag, 4, values);

    // A classic little-endian TIFF: the data blocks, then one IFD of the tags made from the blocks' offsets.
    private static byte[] Tiff(byte[][] blocks, Func<uint[], (int Tag, int Type, uint[] Values)[]> tags)
    {
        MemoryStream file = new();
        BinaryWriter writer = new(file);
        writer.Write("II*\0"u8);
        writer.Write(0u);
        uint[] offsets = new uint[blocks.Length];
        for (int i = 0; i < blocks.Length; i++)
        {
            offsets[i] = (uint)file.Position;
            writer.Write(blocks[i]);
            writer.Write(new byte[blocks[i].Length & 1]);
        }

        (int Tag, int Type, uint[] Values)[] entries = [.. tags(offsets).OrderBy(e => e.Tag)];
        uint[] outside = new uint[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            if (entries[i].Values.Length * (entries[i].Type == 3 ? 2 : 4) > 4)
            {
                outside[i] = (uint)file.Position;
                Values(writer, entries[i].Type, entries[i].Values);
            }
        }

        uint ifd = (uint)file.Position;
        writer.Write((ushort)entries.Length);
        for (int i = 0; i < entries.Length; i++)
        {
            writer.Write((ushort)entries[i].Tag);
            writer.Write((ushort)entries[i].Type);
            writer.Write(entries[i].Values.Length);
            if (outside[i] != 0)
            {
                writer.Write(outside[i]);
            }
            else
            {
                long end = file.Position + 4;
                Values(writer, entries[i].Type, entries[i].Values);
                writer.Write(new byte[end - file.Position]);
            }
        }

        writer.Write(0u);
        byte[] bytes = file.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), ifd);
        return bytes;
    }

    private static void Values(BinaryWriter writer, int type, uint[] values)
    {
        foreach (uint value in values)
        {
            if (type == 3)
            {
                writer.Write((ushort)value);
            }
            else
            {
                writer.Write(value);
            }
        }
    }
}
