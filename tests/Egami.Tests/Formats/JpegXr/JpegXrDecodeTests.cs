using System.Buffers.Binary;
using System.Runtime.InteropServices;

using Egami.Formats;
using Egami.Formats.JpegXr;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.JpegXr;

/// <summary>Decodes of the small files tools/make-jpegxr-references.py makes, against JxrDecApp's.</summary>
public class JpegXrDecodeTests
{
    private const string Frequency = "rgb24-frequency";

    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images", "jpegxr");
    private static readonly string References = Path.Combine(AppContext.BaseDirectory, "reference", "jpegxr");

    public static TheoryData<string> Decodable() =>
        [.. Directory.EnumerateFiles(Images, "*.jxr").Select(f => Path.GetFileNameWithoutExtension(f)).Where(n => n != Frequency).Order()];

    [Theory]
    [MemberData(nameof(Decodable))]
    public void MatchesJxrDecApp(string name)
    {
        byte[] data = Read(name);
        using Raster loaded = Raster.Load(data);
        using Raster expected = Reference(name, loaded.Layout);
        using RasterDecoder decoder = RasterDecoder.Open(data);
        using Raster rows = decoder.ReadAll();

        AssertSamePixels(expected, loaded);
        AssertSamePixels(expected, rows);
        Assert.Empty(loaded.Metadata.Warnings);
    }

    [Theory]
    [MemberData(nameof(Decodable))]
    public void ProbeGivesTheSizeAndLayout(string name)
    {
        RasterInfo info = Raster.Probe(Read(name));
        using Raster expected = Reference(name, info.Layout);

        Assert.Same(JpegXrFormat.Info, info.Format);
        Assert.Equal((expected.Width, expected.Height), (info.Width, info.Height));
        Assert.Equal(expected.Layout, info.Layout);
    }

    [Fact]
    public void LoadsIntoAnotherPixelType()
    {
        using Raster<Rgba8> expected = Raster.Load<Rgba8>(Path.Combine(References, "rgb24-444-tiles.png"));
        using Raster<Rgba8> actual = Raster.Load<Rgba8>(Read("rgb24-444-tiles"));

        AssertSamePixels(expected, actual);
    }

    [Fact]
    public void DetailsDescribeTheCoding()
    {
        using Raster tiles = Raster.Load(Read("rgb24-444-tiles"));
        using Raster alpha = Raster.Load(Read("bgra32-planar"));

        JpegXrDetails details = Assert.IsType<JpegXrDetails>(tiles.Metadata.FormatDetails);
        Assert.Equal("24bppRGB", details.PixelFormat);
        Assert.Equal((8, 2, 2, 2), (details.BitDepth, details.Overlap, details.TileColumns, details.TileRows));
        Assert.Equal((JpegXrInternalColor.Yuv444, JpegXrBands.All, JpegXrAlphaStorage.None), (details.ColorCoding, details.Bands, details.AlphaStorage));
        Assert.Equal(JpegXrAlphaStorage.Separate, Assert.IsType<JpegXrDetails>(alpha.Metadata.FormatDetails).AlphaStorage);
    }

    [Fact]
    public void ReadsTheContainersMetadata()
    {
        byte[] xmp = "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"u8.ToArray();
        float resolution = 300;
        byte[] data = WithTags(
            Read("rgb24-444-tiles"),
            (0x02BC, 1, xmp.Length, xmp),
            (0x8773, 7, 6, [1, 2, 3, 4, 5, 6]),
            (0xBC02, 4, 1, BitConverter.GetBytes(4)),
            (0xBC82, 11, 1, BitConverter.GetBytes(resolution)),
            (0xBC83, 11, 1, BitConverter.GetBytes(resolution)));

        using Raster raster = Raster.Load(data);

        Assert.Equal(xmp, raster.Metadata.Xmp.ToArray());
        Assert.Equal([1, 2, 3, 4, 5, 6], raster.Metadata.IccProfile.ToArray());
        Assert.Equal(ImageOrientation.Rotate90, raster.Metadata.Exif!.Orientation);
        Assert.Equal(300, raster.Metadata.Resolution?.X);
        Assert.Equal(ImageOrientation.Rotate90, Raster.Probe(data).Orientation);
        Assert.Equal(xmp, Raster.ReadMetadata(data).Xmp.ToArray());
    }

    [Fact]
    public void FrequencyOrderIsRefusedByNameButProbes()
    {
        byte[] data = Read(Frequency);

        Assert.Equal(16, Raster.Probe(data).Width);
        UnsupportedFormatException error = Assert.Throws<UnsupportedFormatException>(() => Raster.Load(data));
        Assert.Contains("24bppRGB", error.Message);
    }

    [Theory]
    [InlineData("rgb24-444-tiles")]
    [InlineData("bgra32-planar")]
    public void ACutFileFailsStrictly(string name)
    {
        byte[] data = Read(name);

        CorruptDataException error = Assert.Throws<CorruptDataException>(() => Raster.Load(data.AsMemory(0, data.Length * 2 / 3), options: new ReaderOptions { Recovery = RecoveryMode.Strict }));

        Assert.True(error.IsTruncation);
    }

    [Fact]
    public void ACutFileKeepsWhatWasDecodedWhenLenient()
    {
        byte[] data = Read("rgb24-444-tiles");

        using Raster raster = Raster.Load(data.AsMemory(0, data.Length * 2 / 3), options: new ReaderOptions { Recovery = RecoveryMode.Lenient });

        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "JpegXr.Truncated");
    }

    [Theory]
    [MemberData(nameof(Decodable))]
    public void EveryCutAndChangedFileLoadsOrFailsCleanly(string name)
    {
        byte[] data = Read(name);
        int step = Math.Max(1, data.Length / 64);
        for (int length = 0; length < data.Length; length += step)
        {
            LoadOrFail(data.AsSpan(0, length).ToArray());
        }

        Random random = new(data.Length);
        for (int i = 0; i < 200; i++)
        {
            byte[] changed = [.. data];
            for (int j = random.Next(1, 4); j > 0; j--)
            {
                changed[random.Next(changed.Length)] ^= (byte)(1 << random.Next(8));
            }

            LoadOrFail(changed);
        }
    }

    [Fact]
    [Trait("Category", "Allocation")]
    public void AWarmLoadAllocatesNothingThatGrowsWithTheImage()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        long small = Allocated(Read("rgb24-no-highpass"));
        long large = Allocated(Read("rgb24-budget"));
        TestContext.Current.TestOutputHelper?.WriteLine($"32 x 32: {small:N0} bytes; 384 x 256: {large:N0} bytes");

        // 96 times the pixels: the planes, lines and raster are pooled, so only the headers and objects are left.
        Assert.True(large < small + 1_000, $"{large:N0} bytes for the large image, {small:N0} for the small one.");
        Assert.True(large < 12_000, $"{large:N0} bytes, over the budget of 12,000.");
    }

    private static long Allocated(byte[] data)
    {
        Raster.Load<Rgb8>(data).Dispose();
        long fewest = long.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Raster.Load<Rgb8>(data).Dispose();
            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return fewest;
    }

    private static void LoadOrFail(byte[] data)
    {
        foreach (RecoveryMode recovery in (RecoveryMode[])[RecoveryMode.Lenient, RecoveryMode.Strict])
        {
            try
            {
                using Raster raster = Raster.Load(data, options: new ReaderOptions { Recovery = recovery });
            }
            catch (EgamiException)
            {
            }
        }
    }

    // The file with its directory rewritten at the end, the given tags added or replaced.
    private static byte[] WithTags(byte[] file, params (ushort Tag, ushort Type, int Count, byte[] Value)[] tags)
    {
        int at = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4));
        SortedDictionary<ushort, byte[]> entries = [];
        for (int i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at)); i++)
        {
            byte[] entry = file.AsSpan(at + 2 + (12 * i), 12).ToArray();
            entries[BinaryPrimitives.ReadUInt16LittleEndian(entry)] = entry;
        }

        List<byte> result = [.. file];
        foreach ((ushort tag, ushort type, int count, byte[] value) in tags)
        {
            byte[] entry = new byte[12];
            BinaryPrimitives.WriteUInt16LittleEndian(entry, tag);
            BinaryPrimitives.WriteUInt16LittleEndian(entry.AsSpan(2), type);
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(4), count);
            if (value.Length <= 4)
            {
                value.CopyTo(entry.AsSpan(8));
            }
            else
            {
                BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(8), result.Count);
                result.AddRange(value);
            }

            entries[tag] = entry;
        }

        byte[] directory = new byte[2 + (12 * entries.Count) + 4];
        BinaryPrimitives.WriteUInt16LittleEndian(directory, (ushort)entries.Count);
        int offset = 2;
        foreach (byte[] entry in entries.Values)
        {
            entry.CopyTo(directory.AsSpan(offset));
            offset += 12;
        }

        int moved = result.Count;
        result.AddRange(directory);
        byte[] bytes = [.. result];
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), moved);
        return bytes;
    }

    // Egami loads a 16-bit color PNG as Rgba16, so a reference without alpha is asked for as Rgb16.
    private static Raster Reference(string name, PixelLayoutInfo layout)
    {
        string path = Path.Combine(References, name + ".png");
        return layout == Rgb16.Layout ? Raster.Load<Rgb16>(path) : Raster.Load(path);
    }

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Images, name + ".jxr"));

    private static void AssertSamePixels(Raster expected, Raster actual)
    {
        Assert.Equal((expected.Width, expected.Height, expected.Layout), (actual.Width, actual.Height, actual.Layout));
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.True(RowBytes(expected, y).SequenceEqual(RowBytes(actual, y)), $"Row {y} differs.");
        }
    }

    private static ReadOnlySpan<byte> RowBytes(Raster raster, int y) => raster switch
    {
        Raster<Gray8> r => MemoryMarshal.AsBytes(r.Row(y)),
        Raster<Gray16> r => MemoryMarshal.AsBytes(r.Row(y)),
        Raster<Rgb8> r => MemoryMarshal.AsBytes(r.Row(y)),
        Raster<Rgba8> r => MemoryMarshal.AsBytes(r.Row(y)),
        Raster<Rgb16> r => MemoryMarshal.AsBytes(r.Row(y)),
        Raster<Rgba16> r => MemoryMarshal.AsBytes(r.Row(y)),
        _ => throw new InvalidOperationException(raster.GetType().Name),
    };
}
