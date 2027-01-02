using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Tiff;

/// <summary>Files other writers make, and writer options, that TIFF reading and writing take as TIFF 6.0 has them.</summary>
public class TiffCompatibilityTests
{
    private const int Short = 3;
    private const int Long = 4;
    private const int Undefined = 7;
    private const int Long8 = 16;

    [Fact]
    public void InksTheFileDoesNotNameTakeTheNamesOfItsOwnProfile()
    {
        ColorProfile seven = ColorProfile.FromIcc(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "icc", "ncolor", "7clr-mab-v4.icc")));
        InkSet inks = InkSet.FromProfile(seven);
        using InkRaster source = new(inks, 4, 4);
        using MemoryStream saved = new();
        source.Save(saved);
        byte[] file = saved.ToArray();

        // Rename InkNames (333) to a private tag.
        int ifd = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4));
        for (int i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(ifd)); i++)
        {
            Span<byte> tag = file.AsSpan(ifd + 2 + (i * 12), 2);
            if (BinaryPrimitives.ReadUInt16LittleEndian(tag) == 333)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(tag, 65000);
            }
        }

        using InkRaster loaded = InkRaster.Load(new MemoryStream(file));

        Assert.Equal(source.Plates.Select(p => p.Name), loaded.Plates.Select(p => p.Name));
    }

    [Fact]
    public void ACmykFileWithoutAnInkSetLoadsAsCmykWhateverItNamesItsInks()
    {
        byte[] profile = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "icc", "synthetic", "cmyk-mab-v4.icc"));
        byte[] names = "C\0M\0Y\0K\0"u8.ToArray();
        using Builder builder = new();
        uint data = builder.Data([10, 20, 30, 40]);
        uint bits = builder.Data([8, 0, 8, 0, 8, 0, 8, 0]);
        uint inkNames = builder.Data(names);
        uint icc = builder.Data(profile);
        uint page = builder.Table(0, [(256, Long, 1, 1), (257, Long, 1, 1), (258, Short, 4, bits), (259, Short, 1, 1), (262, Short, 1, 5),
            (273, Long, 1, data), (277, Short, 1, 4), (278, Long, 1, 1), (279, Long, 1, 4), (333, 2, (uint)names.Length, inkNames),
            (34675, Undefined, (uint)profile.Length, icc)]);

        using InkRaster loaded = InkRaster.Load(new MemoryStream(builder.ToArray(page)));

        Assert.Equal(["Cyan", "Magenta", "Yellow", "Black"], loaded.Plates.Select(p => p.Name));
    }

    [Fact]
    public void BandsDoNotKeepASourceTileLargerThanASaveKeeps()
    {
        using Raster<GrayF32> band = Raster.Create<GrayF32>(8, 8);
        band.Metadata.FormatDetails = new TiffDetails { TileWidth = 4112, TileHeight = 4112 };
        using MemoryStream file = new();

        TiffImage.WriteBands(file, [band, band]);

        using Raster loaded = Raster.Load(file.ToArray());
        Assert.Null(((TiffDetails)loaded.Metadata.FormatDetails!).TileWidth);
    }

    [Fact]
    public void SubIfdImagesCountAgainstTheFrameLimit()
    {
        using Builder builder = new();
        uint sub = builder.Page(4, 4, 1, 10);
        uint next = 0;
        for (int i = 0; i < 3; i++)
        {
            next = builder.Page(8, 8, 0, 20, next, (330, Long, [sub, sub, sub, sub, sub]));
        }

        byte[] file = builder.ToArray(next);
        ReaderOptions options = new TiffReaderOptions { IncludeReducedPages = true };
        EgamiContext context = new() { Limits = new SafetyLimits { MaxFrames = 10 } };

        Assert.Throws<LimitExceededException>(() => Raster.Probe(file, context: context, options: options));
    }

    [Fact]
    public void AReducedTransparencyMaskIsNotTakenForTheReducedPicture()
    {
        using Builder builder = new();
        uint mask = builder.Page(4, 4, 5, 255, 0, photometric: 4);
        uint page = builder.Page(8, 8, 0, 100, mask);
        byte[] file = builder.ToArray(page);

        using Raster<Gray8> loaded = Raster.Load<Gray8>(file, options: new ReaderOptions { MinimumSize = new Size(4, 4) });

        Assert.Equal(100, loaded.Row(0)[0].L);
    }

    [Fact]
    public void DamagedDeflateDataKeepsWhatCameBeforeTheDamage()
    {
        // A stored Deflate block of 4000 bytes, not the last, then a block of the reserved type.
        byte[] data = new byte[4000];
        new Random(1).NextBytes(data);
        byte[] damaged = [0x78, 0x01, 0x00, 0xA0, 0x0F, 0x5F, 0xF0, .. data, 0x07];
        byte[] output = new byte[data.Length];

        int written = TiffDecoder.Inflate(damaged, output);

        Assert.InRange(written, data.Length - 256, data.Length);
        Assert.Equal(data.AsSpan(0, written), output.AsSpan(0, written));
    }

    [Fact]
    public void AStreamExactlyAsLongAsTheLimitIsRead()
    {
        using Builder builder = new();
        uint page = builder.Page(8, 8, 0, 100);
        byte[] file = builder.ToArray(page);
        Array.Resize(ref file, 1 << 16);
        EgamiContext context = new() { Limits = new SafetyLimits { MaxTotalBytes = file.Length } };

        using Raster loaded = Raster.Load(new Unseekable(file), context: context);

        Assert.Equal(8, loaded.Width);
    }

    [Fact]
    public void GdalMetadataKeepsTabsAndLineBreaks()
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(2, 2);
        GdalMetadataItem item = new("a\tb", "one\r\ntwo\rthree \U0001F600", Role: "r\ns", Domain: "d\te");
        raster.Metadata.GeoReference = new GeoReference();
        raster.Metadata.GeoReference.GdalMetadata.Add(item);
        using MemoryStream file = new();
        raster.Save(file, TiffFormat.Info);

        using Raster loaded = Raster.Load(file.ToArray());

        Assert.Equal(item, Assert.Single(loaded.Metadata.GeoReference!.GdalMetadata));
    }

    [Fact]
    public void GeoKeyPoolsPastOneKeysReachReadBack()
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(2, 2);
        GeoReference geo = new();
        geo.Keys.Add(GeoKey.FromDoubles(40000, [.. Enumerable.Repeat(1.5, 40000)]));
        geo.Keys.Add(GeoKey.FromDoubles(40001, [.. Enumerable.Repeat(2.5, 40000)]));
        geo.Keys.Add(GeoKey.FromShorts(40002, [.. Enumerable.Repeat((ushort)3, 45000)]));
        geo.Keys.Add(GeoKey.FromShorts(40003, [.. Enumerable.Repeat((ushort)4, 45000)]));
        raster.Metadata.GeoReference = geo;
        using MemoryStream file = new();
        raster.Save(file, TiffFormat.Info);

        using Raster loaded = Raster.Load(file.ToArray(), options: new ReaderOptions { Recovery = RecoveryMode.Strict });

        Assert.Equal(4, loaded.Metadata.GeoReference!.Keys.Count);
        Assert.Equal(40000, loaded.Metadata.GeoReference.Keys[1].Doubles.Count);
        Assert.Equal(45000, loaded.Metadata.GeoReference.Keys[3].Shorts.Count);
    }

    [Fact]
    public void AColorMapOfEightBitValuesIsReadAsEightBitColors()
    {
        using Builder builder = new();
        uint[] map = new uint[768];
        map[1] = map[257] = map[513] = 255;
        uint page = builder.Page(4, 4, 0, 1, 0, photometric: 3, (320, Short, map));

        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(builder.ToArray(page));

        Assert.Equal(new Rgb8(255, 255, 255), loaded.Row(0)[0]);
        Assert.Contains(loaded.Metadata.Warnings, w => w.Id == "Tiff.ColorMap8Bit");
    }

    [Fact]
    public void SubsampledDataWithoutByteCountsIsReadByWholeDataUnits()
    {
        using Builder builder = new();
        uint data = builder.Data([128, 128, 128, 128, 128, 128]);
        uint page = builder.Directory(0, (256, Long, [1]), (257, Long, [1]), (258, Short, [8, 8, 8]), (259, Short, [1]), (262, Short, [6]),
            (273, Long, [data]), (277, Short, [3]), (278, Long, [1]), (530, Short, [2, 2]));

        using Raster loaded = Raster.Load(builder.ToArray(page), options: new ReaderOptions { Recovery = RecoveryMode.Strict });

        Assert.Equal(1, loaded.Width);
    }

    [Fact]
    public void LosslessJpegUnitsAreWrittenAsTheyComeWithoutParallelCompression()
    {
        using MemoryStream file = new();
        using Raster<Rgb8> rows = Raster.Create<Rgb8>(64, 1024, new Rgb8(1, 2, 3));
        TiffWriterOptions options = new() { Compression = TiffCompression.Jpeg, Quality = 100, TileSize = 16 };
        EgamiContext context = new() { MaxParallelism = 8 };
        using RowEncoder<Rgb8> encoder = ((IRowFormatWriter)TiffFormat.Info.Writer!).Start<Rgb8>(
            file, new EncodeStart<Rgb8>(64, 1024, new RasterMetadata(), options, context, rows, seekable: true));

        for (int y = 0; y < 16; y++)
        {
            encoder.WriteRow(rows.Row(y));
        }

        // One row of tiles is in: its four units are written, not held for a batch of sixteen.
        Assert.True(file.Length > 200, $"Only {file.Length} bytes were written.");
    }

    [Fact]
    public void DisposingARowEncoderTwiceReturnsItsBuffersOnce()
    {
        using MemoryStream file = new();
        using Raster<Gray8> rows = Raster.Create<Gray8>(100, 100);
        RasterMetadata metadata = new();
        RowEncoder<Gray8> encoder = ((IRowFormatWriter)TiffFormat.Info.Writer!).Start<Gray8>(file, new EncodeStart<Gray8>(100, 100, metadata, new TiffWriterOptions(), EgamiContext.Default, rows, seekable: true));
        encoder.Dispose();
        encoder.Dispose();

        byte[][] rented = [.. Enumerable.Range(0, 12).Select(_ => ArrayPool<byte>.Shared.Rent(10_000))];

        Assert.Equal(rented.Length, rented.Distinct().Count());
    }

    [Fact]
    public void AnExifPointerOfEightBytesInAClassicTiffCanBeEdited()
    {
        using Builder builder = new();
        uint exif = builder.Directory(0, (36864, Undefined, [0x32333230]));
        uint pointer = builder.Data([.. BitConverter.GetBytes((ulong)exif)]);
        uint page = builder.Table(0, [.. builder.PageEntries(2, 2, 0, 9, 1), (34665, Long8, 1, pointer)]);
        using MemoryStream edited = new();

        Raster.EditMetadata(new MemoryStream(builder.ToArray(page)), edited, m => (m.Exif ??= new ExifData()).Set(ExifKey.UserComment, "Kept"));

        using Raster loaded = Raster.Load(edited.ToArray());
        Assert.True(loaded.Metadata.Exif!.TryGet(ExifKey.UserComment, out _));
    }

    [Fact]
    public void SamplesPastTheColorsAreNotPartOfThePixel()
    {
        const int Samples = 40;
        using Builder builder = new();
        byte[] pixel = new byte[Samples];
        (pixel[0], pixel[1], pixel[2], pixel[35], pixel[39]) = (10, 20, 30, 128, 99);
        uint data = builder.Data(pixel);
        uint[] extra = new uint[Samples - 3];
        extra[35 - 3] = 2;
        uint page = builder.Directory(0, (256, Long, [1]), (257, Long, [1]), (258, Short, [.. Enumerable.Repeat(8u, Samples)]), (259, Short, [1]),
            (262, Short, [2]), (273, Long, [data]), (277, Short, [Samples]), (278, Long, [1]), (279, Long, [Samples]), (338, Short, [2, .. extra.Skip(1)]));

        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(builder.ToArray(page));

        Assert.Equal((10, 20, 30), (loaded.Row(0)[0].R, loaded.Row(0)[0].G, loaded.Row(0)[0].B));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void APageOfVeryManySamplesIsReadInTheTimeItsColorsTake()
    {
        const int Samples = 59_393;
        using Builder builder = new();
        uint data = builder.Data([0, 0]);
        uint page = builder.Directory(0, (256, Long, [128]), (257, Long, [96]), (258, Short, [1]), (259, Short, [1]), (262, Short, [1]),
            (273, Long, [data]), (277, Short, [Samples]), (278, Long, [96]), (279, Long, [2]));
        byte[] file = builder.ToArray(page);
        System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

        using Raster loaded = Raster.Load(file);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"{clock.Elapsed}");
    }

    [Theory]
    [InlineData(65_552)]
    [InlineData(1 << 20)]
    public void ATileSizeNoReaderTakesIsRefusedWhenItIsSet(int size)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TiffWriterOptions { TileSize = size });
        Assert.Equal(65_536, new TiffWriterOptions { TileSize = 65_536 }.TileSize);
    }

    [Theory]
    [InlineData("a\u0001b", "value")]
    [InlineData("name", "a\u001Fb")]
    [InlineData("name", "a\uFFFEb")]
    [InlineData("a\uFFFFb", "value")]
    public void SavingGdalMetadataThatXmlCannotHoldNamesTheItem(string name, string value)
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(2, 2);
        raster.Metadata.GeoReference = new GeoReference();
        raster.Metadata.GeoReference.GdalMetadata.Add(new GdalMetadataItem(name, value));

        ArgumentException e = Assert.Throws<ArgumentException>(() => raster.Save(new MemoryStream(), TiffFormat.Info));

        Assert.Contains("GDAL metadata item", e.Message);
    }

    // Theory data cannot carry a lone surrogate: xUnit passes it on as U+FFFD.
    [Theory]
    [InlineData(0xD800)]
    [InlineData(0xDC00)]
    public void SavingGdalMetadataWithAnUnpairedSurrogateNamesTheItem(int surrogate) =>
        SavingGdalMetadataThatXmlCannotHoldNamesTheItem("name", $"a{(char)surrogate}b");

    /// <summary>A stream that cannot seek, over bytes in memory.</summary>
    private sealed class Unseekable(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }

    /// <summary>A little-endian classic TIFF written front to back: data and directories, then the header's link.</summary>
    private sealed class Builder : IDisposable
    {
        private readonly MemoryStream _stream = new();

        public Builder() => _stream.Write([(byte)'I', (byte)'I', 42, 0, 0, 0, 0, 0]);

        public void Dispose() => _stream.Dispose();

        public uint Data(byte[] data)
        {
            if ((_stream.Length & 1) != 0)
            {
                _stream.WriteByte(0);
            }

            uint at = (uint)_stream.Length;
            _stream.Write(data);
            return at;
        }

        /// <summary>The entries of an 8-bit page whose samples all hold one value.</summary>
        public (int Tag, int Type, uint Count, uint Field)[] PageEntries(int width, int height, uint subfile, byte value, uint photometric)
        {
            uint data = Data([.. Enumerable.Repeat(value, width * height)]);
            return [(254, Long, 1, subfile), (256, Long, 1, (uint)width), (257, Long, 1, (uint)height), (258, Short, 1, 8), (259, Short, 1, 1),
                (262, Short, 1, photometric), (273, Long, 1, data), (277, Short, 1, 1), (278, Long, 1, (uint)height), (279, Long, 1, (uint)(width * height))];
        }

        public uint Page(int width, int height, uint subfile, byte value, uint next = 0, params (int Tag, int Type, uint[] Values)[] more) =>
            Page(width, height, subfile, value, next, 1, more);

        public uint Page(int width, int height, uint subfile, byte value, uint next, uint photometric, params (int Tag, int Type, uint[] Values)[] more) =>
            Table(next, [.. PageEntries(width, height, subfile, value, photometric), .. more.Select(Entry)]);

        public uint Directory(uint next, params (int Tag, int Type, uint[] Values)[] tags) => Table(next, [.. tags.Select(Entry)]);

        public uint Table(uint next, (int Tag, int Type, uint Count, uint Field)[] entries)
        {
            entries = [.. entries.OrderBy(e => e.Tag)];
            byte[] table = new byte[2 + (entries.Length * 12) + 4];
            BinaryPrimitives.WriteUInt16LittleEndian(table, (ushort)entries.Length);
            for (int i = 0; i < entries.Length; i++)
            {
                Span<byte> entry = table.AsSpan(2 + (i * 12), 12);
                BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)entries[i].Tag);
                BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], (ushort)entries[i].Type);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[4..], entries[i].Count);
                BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], entries[i].Field);
            }

            BinaryPrimitives.WriteUInt32LittleEndian(table.AsSpan(table.Length - 4), next);
            return Data(table);
        }

        public byte[] ToArray(uint first)
        {
            byte[] data = _stream.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), first);
            return data;
        }

        private (int, int, uint, uint) Entry((int Tag, int Type, uint[] Values) tag)
        {
            int size = tag.Type == Short ? 2 : 4;
            byte[] bytes = new byte[Math.Max(4, tag.Values.Length * size)];
            for (int i = 0; i < tag.Values.Length; i++)
            {
                if (size == 2)
                {
                    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), (ushort)tag.Values[i]);
                }
                else
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), tag.Values[i]);
                }
            }

            uint count = tag.Type == Undefined ? 4 : (uint)tag.Values.Length;
            bool inline = tag.Values.Length * size <= 4;
            return (tag.Tag, tag.Type, count, inline ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : Data(bytes));
        }
    }
}
