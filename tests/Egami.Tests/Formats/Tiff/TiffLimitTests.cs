using System.Buffers.Binary;
using System.Text;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Ccitt;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Tiff;

/// <summary>Values, layouts and sizes a TIFF page may hold that reading, checking, editing and writing keep to.</summary>
public class TiffLimitTests
{
    private const int Short = 3;
    private const int Long = 4;

    [Fact]
    public void InkNamesOutsideLatin1RoundTrip()
    {
        InkSet inks = InkSet.FromProfile(ColorProfile.Fogra39).WithSpot("金", null).WithSpot("銀", null);
        using InkRaster source = new(inks, 4, 4);
        source.Plate("Cyan")!.Row8(0)[0] = 200;
        source.Plate("銀")!.Row8(0)[0] = 100;
        using MemoryStream file = new();
        source.Save(file);
        file.Position = 0;
        using InkRaster loaded = InkRaster.Load(file);
        Assert.Equal(source.Plates.Select(p => p.Name), loaded.Plates.Select(p => p.Name));
        Assert.Equal(200, loaded.Plate("Cyan")!.Row8(0)[0]);
        Assert.Equal(100, loaded.Plate("銀")!.Row8(0)[0]);
    }

    [Fact]
    public void TranslucentCmykInkKeepsItsColor()
    {
        using InkRaster source = new(InkSet.FromProfile(ColorProfile.Fogra39), 2, 2);
        for (int y = 0; y < 2; y++)
        {
            source.Plate("Cyan")!.Row8(y).Fill(128);
            source.Alpha.Row8(y).Fill(128);
        }

        using MemoryStream file = new();
        source.Save(file, new InkTiffOptions { IncludeAlpha = true });
        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(file.ToArray());
        Rgba8 pixel = loaded.Row(0)[0];
        Assert.InRange(pixel.R, 0, 3);
        Assert.Equal(255, pixel.G);
        Assert.Equal(128, pixel.A);
    }

    [Fact]
    public void SixteenBitYCbCrGrayLoadsAsGray()
    {
        byte[] pixels = new byte[2 * 2 * 3 * 2];
        for (int i = 0; i < pixels.Length; i += 2)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(i), 32768);
        }

        byte[] file = TiffJxlTests.Build(2, 2, tiled: false, 2, 16, 3, 2, fl: false, 1, [pixels]);
        Patch(file, 262, 6);
        AddSubSampling(ref file, 1, 1);
        using Raster<Rgb16> loaded = Raster.Load<Rgb16>(file);
        Assert.InRange(loaded.Row(0)[0].R, 32000, 33500);
        Assert.InRange(loaded.Row(0)[0].G, 32000, 33500);
        Assert.InRange(loaded.Row(0)[0].B, 32000, 33500);
    }

    [Fact]
    public void AStreamThatCannotSeekPastTheLimitIsRefused()
    {
        using Raster<Gray8> source = Raster.Create<Gray8>(8, 8);
        byte[] tiff = Encode(source, new TiffWriterOptions { Compression = TiffCompression.None });
        byte[] file = [.. tiff, .. new byte[200_000 - tiff.Length]];
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 100_000 } };
        Assert.Throws<LimitExceededException>(() => Raster.Load(new Forward(file), context: context).Dispose());
    }

    [Fact]
    public void APlanarPageOfManySamplesIsHeldToTheTotalLimit()
    {
        // Ten million samples in a page of one row a strip, of which the file holds the first.
        byte[] file = ManySamples(100, 100, samples: 1000, compression: 1, photometric: 1, planar: 2, bits: 8, format: 1, rowsPerStrip: 1);
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 1_000_000 } };

        Assert.Throws<LimitExceededException>(() => Raster.Load(file, context: context).Dispose());
    }

    [Fact]
    public void ARegionOfAPlanarPageCountsTheStripsItTouches()
    {
        // The same page: a row is 100,000 samples, within the limit, though the whole page is past it.
        byte[] file = ManySamples(100, 100, samples: 1000, compression: 1, photometric: 1, planar: 2, bits: 8, format: 1, rowsPerStrip: 1);
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 1_000_000 } };

        using Raster region = Raster.Load(file, context: context, options: new ReaderOptions { Region = new Rect(0, 0, 100, 1) });
        Assert.Equal((100, 1), (region.Width, region.Height));
        Assert.Throws<LimitExceededException>(() => Raster.Load(file, context: context, options: new ReaderOptions { Region = new Rect(0, 0, 1, 11) }).Dispose());
    }

    [Fact]
    public void AStripTooTallForOneBufferIsALimit()
    {
        // One strip of 16384 x 16384 float pixels is more than an array holds.
        byte[] file = ManySamples(16384, 16384, samples: 4, compression: 50002, photometric: 2, planar: 1, bits: 32, format: 3, rowsPerStrip: 16384);

        Assert.Throws<LimitExceededException>(() => Raster.Load(file).Dispose());
    }

    // A page with one strip of data, every sample alike in size and kind, two bytes long.
    private static byte[] ManySamples(int width, int height, int samples, int compression, int photometric, int planar, int bits, int format, int rowsPerStrip)
    {
        const int Data = 8;
        (int Tag, int Type, int Value)[] entries =
        [
            (256, Long, width), (257, Long, height), (258, Short, bits), (259, Short, compression), (262, Short, photometric),
            (273, Long, Data), (277, Short, samples), (278, Long, rowsPerStrip), (279, Long, 2), (284, Short, planar), (339, Short, format),
        ];
        using MemoryStream file = new();
        BinaryWriter writer = new(file);
        writer.Write("II*\0"u8);
        writer.Write(Data + 2);
        writer.Write((ushort)0x0AFF);
        writer.Write((ushort)entries.Length);
        foreach ((int tag, int type, int value) in entries)
        {
            writer.Write((ushort)tag);
            writer.Write((ushort)type);
            writer.Write(1);
            writer.Write(value);
        }

        writer.Write(0);
        writer.Flush();
        return file.ToArray();
    }

    [Fact]
    public void GdalItemsWithoutSpaceBetweenThemAreAllRead()
    {
        byte[] xml = Encoding.UTF8.GetBytes("<GDALMetadata><Item name=\"A\">1</Item><Item name=\"B\">2</Item><Item name=\"E\"/><Item name=\"C\">3</Item></GDALMetadata>\0");
        byte[] file = OnePixel([(42112, 2, (uint)xml.Length, 0)], xml);
        using Raster raster = Raster.Load(file);
        Dictionary<string, string> items = raster.Metadata.GeoReference!.GdalMetadata.ToDictionary(i => i.Name, i => i.Value);
        Assert.Equal(("1", "2", "3"), (items["A"], items["B"], items["C"]));
    }

    [Fact]
    public void TheLzwBoundOfAHugeBlockStaysPositive() => Assert.True(TiffLzwEncoder.MaxEncodedLength(200_000_000) >= 200_000_000);

    [Fact]
    public void LoadAllCountsAValueSharedByPagesOnce()
    {
        byte[] shared = SharedProfilePages(pages: 20, profile: 4096, distinct: false);
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxMetadataBytes = 10_000 } };
        using RasterList pages = Raster.LoadAll(shared, context: context);
        Assert.Equal(20, pages.Count);
        Assert.All(pages, p => Assert.True(p.Metadata.IccProfile.Span.SequenceEqual(pages[0].Metadata.IccProfile.Span)));
        Assert.True(pages[1].Metadata.IccProfile.Equals(pages[0].Metadata.IccProfile));
    }

    [Fact]
    public void LoadAllLimitsTheMetadataOfAllPagesTogether()
    {
        byte[] file = SharedProfilePages(pages: 20, profile: 4096, distinct: true);
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxMetadataBytes = 10_000 } };
        Assert.Throws<LimitExceededException>(() => Raster.LoadAll(file, context: context).Dispose());
    }

    [Fact]
    public void ASaveWritesNoContentCredentialsStore()
    {
        byte[] file = OnePixel([(0xCD41, 7, 16, 0)], new byte[16]);
        using Raster raster = Raster.Load(file);
        byte[] saved = Encode(raster);
        for (int i = 0, at = (int)BinaryPrimitives.ReadUInt32LittleEndian(saved.AsSpan(4)) + 2; i < BinaryPrimitives.ReadUInt16LittleEndian(saved.AsSpan(at - 2)); i++)
        {
            Assert.NotEqual(0xCD41, BinaryPrimitives.ReadUInt16LittleEndian(saved.AsSpan(at + (12 * i))));
        }
    }

    [Fact]
    public void OverviewsKeepValidPixelsApartFromNoData()
    {
        using Raster<Gray8> source = Raster.Create<Gray8>(1024, 1024);
        for (int y = 0; y < source.Height; y++)
        {
            Span<Gray8> row = source.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = new Gray8((byte)((x / 3) % 2 == 0 ? 1 : 255));
            }
        }

        source.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(0, 0, 1, -1), GeoCrs.FromEpsg(32633));
        source.Metadata.GeoReference.NoData = 0;
        byte[] file = Encode(source, new TiffWriterOptions { CloudOptimized = true });
        using Raster<Gray8> overview = Raster.Load<Gray8>(file, options: new TiffReaderOptions { MinimumSize = new Size(400, 400) });
        Assert.True(overview.Width < source.Width);
        for (int y = 0; y < overview.Height; y++)
        {
            Assert.False(MemoryMarshalBytes(overview, y).Contains((byte)0));
        }
    }

    [Fact]
    public void FortyBandsReadBack()
    {
        Raster<GrayF32>[] bands = [.. Enumerable.Range(0, 70).Select(b => Raster.Create<GrayF32>(4, 4, new GrayF32(b)))];
        using MemoryStream file = new();
        TiffImage.WriteBands(file, bands);
        file.Position = 0;
        using Raster<GrayF32> last = TiffImage.ReadBand(file, 69);
        Assert.Equal(69, last.Row(0)[0].L);
        foreach (Raster<GrayF32> band in bands)
        {
            band.Dispose();
        }
    }

    [Fact]
    public void ThePageOfManySamplesDecodesNoMoreThanMaxTotalBytes()
    {
        List<byte[]> strips = [.. Enumerable.Range(0, 16).Select(_ => new byte[16 * 100])];
        byte[] file = TiffJxlTests.Build(16, 16, tiled: false, 1, 8, 100, 1, fl: false, 1, strips);
        EgamiContext context = new() { Limits = SafetyLimits.Default with { MaxTotalBytes = 10_000 } };
        Assert.Throws<LimitExceededException>(() => Raster.Load(file, context).Dispose());
        Assert.Throws<LimitExceededException>(() => TiffImage.ReadBand(new MemoryStream(file), 0, context: context).Dispose());
        using Raster whole = Raster.Load(file);
        Assert.Equal(16, whole.Width);
    }

    [Theory]
    [InlineData(32768, TiffLayout.Classic)]
    [InlineData(40000 * 16, TiffLayout.Big)]
    [InlineData(int.MaxValue - 15, TiffLayout.Auto)]
    public void ATileTooLargeToBufferIsAnArgumentError(int size, TiffLayout layout)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(100, 100);
        TiffWriterOptions options = new() { TileSize = size, Layout = layout };
        Assert.Throws<ArgumentException>(() => raster.Save(new MemoryStream(), TiffFormat.Info, options));
        Assert.Throws<ArgumentException>(() => raster.Save(new MemoryStream(), TiffFormat.Info, new TiffWriterOptions { TileSize = size, Layout = layout, CloudOptimized = true }));
        Assert.Throws<ArgumentException>(() => Raster.SaveAll([raster, raster], new MemoryStream(), TiffFormat.Info, options));
        Assert.Throws<ArgumentException>(() =>
        {
            using RasterEncoder<Rgb8> encoder = RasterEncoder.Create<Rgb8>(new MemoryStream(), TiffFormat.Info, 100, 100, options);
        });
        using Raster<GrayF32> band = Raster.Create<GrayF32>(100, 100);
        Assert.Throws<ArgumentException>(() => TiffImage.WriteBands(new MemoryStream(), [band, band], options: options));
    }

    [Fact]
    public void PlanarJpegKeepsItsColors()
    {
        List<byte[]> planes = [.. new byte[] { 200, 100, 30 }.Select(v => GrayJpeg(16, 16, v))];
        byte[] file = TiffJxlTests.Build(16, 16, tiled: false, 16, 8, 3, 2, fl: false, 7, planes, planar: true);
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(file);
        Rgb8 pixel = loaded.Row(8)[8];
        Assert.InRange(pixel.R, 198, 202);
        Assert.InRange(pixel.G, 98, 102);
        Assert.InRange(pixel.B, 28, 32);
    }

    [Theory]
    [InlineData(8, false, 2)]
    [InlineData(8, true, 3)]
    [InlineData(16, false, 3)]
    [InlineData(16, true, 2)]
    public void PlanarJpegWithInksThatAreNotCmykReadsTheFirstAsGray(int bits, bool tiled, int inks)
    {
        // Tiles of 16 leave a partial one at the right; every ink's plane has its own value.
        int width = tiled ? 24 : 16;
        List<byte[]> planes = [];
        for (int ink = 0; ink < inks; ink++)
        {
            byte value = (byte)(40 + (60 * ink));
            planes.AddRange(Enumerable.Repeat(bits == 8 ? GrayJpeg(16, 16, value) : GrayJpeg16(16, 16, (ushort)(value * 257)), tiled ? 2 : 1));
        }

        byte[] file = TiffJxlTests.Build(width, 16, tiled, 16, bits, inks, 5, fl: false, 7, planes, planar: true, tileWidth: 16, inkSet: 2);
        foreach (RecoveryMode recovery in (RecoveryMode[])[RecoveryMode.Lenient, RecoveryMode.Strict])
        {
            using Raster<Gray8> loaded = Raster.Load<Gray8>(new MemoryStream(file), options: new ReaderOptions { Recovery = recovery });
            Assert.Contains(loaded.Metadata.Warnings, w => w.Id == "Tiff.InksNotCmyk");
            for (int y = 0; y < loaded.Height; y++)
            {
                foreach (Gray8 pixel in loaded.Row(y))
                {
                    // Separated samples are ink amounts: more ink is darker.
                    Assert.InRange(pixel.L, 213, 217);
                }
            }
        }
    }

    [Fact]
    public void WhiteIsZeroJpegIsNoNegative()
    {
        byte[] file = TiffJxlTests.Build(16, 16, tiled: false, 16, 8, 1, 0, fl: false, 7, [GrayJpeg(16, 16, 40)]);
        using Raster<Gray8> loaded = Raster.Load<Gray8>(file);
        Assert.InRange(loaded.Row(8)[8].L, 213, 217);
    }

    [Fact]
    public void JpegWithLabIsNotReadAsAnotherColorSpace()
    {
        byte[] file = TiffJxlTests.Build(16, 16, tiled: false, 16, 8, 3, 8, fl: false, 7, [GrayJpeg(16, 16, 40)]);
        Assert.ThrowsAny<NotSupportedException>(() => Raster.Load(file).Dispose());
    }

    [Fact]
    public void ADamagedJpegStripReadsAsZeros()
    {
        byte[] strip = GrayJpeg(16, 16, 200);
        byte[] file = TiffJxlTests.Build(16, 32, tiled: false, 16, 8, 1, 1, fl: false, 7, [strip, [1, 2, 3, 4]]);
        using Raster<Gray8> loaded = Raster.Load<Gray8>(file);
        Assert.InRange(loaded.Row(8)[8].L, 198, 202);
        Assert.Equal(0, loaded.Row(24)[8].L);
        Assert.Equal(0, loaded.Row(31)[15].L);
    }

    [Theory]
    [InlineData(TiffCompression.Webp, false)]
    [InlineData(TiffCompression.Deflate, true)]
    [InlineData(TiffCompression.Webp, true)]
    public void AnAlphaRasterIsWrittenAsItsGrayValues(TiffCompression compression, bool reduce)
    {
        using Raster<Alpha8> source = Raster.Create<Alpha8>(64, 8);
        for (int y = 0; y < source.Height; y++)
        {
            Span<Alpha8> row = source.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = new Alpha8((byte)((x % 4) * 85));
            }
        }

        byte[] file = Encode(source, new TiffWriterOptions { Compression = compression, Reduce = reduce, Quality = 100 });
        using Raster<Gray8> loaded = Raster.Load<Gray8>(file);
        for (int x = 0; x < loaded.Width; x++)
        {
            Assert.Equal((x % 4) * 85, loaded.Row(7)[x].L);
        }
    }

    [Fact]
    public void AFullAlphaRasterReducedToOneBitStaysWhite()
    {
        using Raster<Alpha8> source = Raster.Create<Alpha8>(16, 8, new Alpha8(255));
        byte[] file = Encode(source, new TiffWriterOptions { Reduce = true });
        using Raster<Gray8> loaded = Raster.Load<Gray8>(file);
        Assert.Equal(255, loaded.Row(3)[3].L);
    }

    [Theory]
    [InlineData(100, 16)]
    [InlineData(20, 8)]
    public void AShortLastStripOfSubsampledRowsIsWhole(int height, int perStrip)
    {
        List<byte[]> strips = [];
        for (int y = 0; y < height; y += perStrip)
        {
            int rows = Math.Min(perStrip, height - y);
            byte[] strip = new byte[8 * ((rows + 1) / 2) * 6];
            strip.AsSpan().Fill(128);
            strips.Add(strip);
        }

        byte[] file = TiffJxlTests.Build(16, height, tiled: false, perStrip, 8, 3, 6, fl: false, 1, strips);
        using Raster raster = Raster.Load(file, options: new TiffReaderOptions { Recovery = RecoveryMode.Strict });
        Assert.Empty(raster.Metadata.Warnings);
    }

    [Fact]
    public void ResavingAOneBitPalettePageKeepsItsColors()
    {
        // Eight pixels of index 0, which the color map gives a dark red.
        byte[] map = new byte[12];
        BinaryPrimitives.WriteUInt16LittleEndian(map, 0x8080);
        BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(2), 0xFFFF);
        BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(6), 0xFFFF);
        byte[] rows = CcittFax.Encode([0], new CcittFaxParameters { K = -1, Columns = 8, BlackIs1 = true });
        byte[] file = OnePixel(
            [(256, Long, 1, 8), (258, Short, 1, 1), (259, Short, 1, 4), (262, Short, 1, 3), (273, Long, 1, 22), (279, Long, 1, (uint)rows.Length), (320, Short, 6, 0)],
            [.. map, .. rows], replace: true);
        using Raster<Rgb8> raster = Raster.Load<Rgb8>(file);
        using MemoryStream output = new();
        using (RasterEncoder<Rgb8> encoder = RasterEncoder.Create<Rgb8>(output, TiffFormat.Info, 8, 1, metadata: raster.Metadata))
        {
            encoder.WriteRows(raster);
            encoder.Complete();
        }

        using Raster<Rgb8> saved = Raster.Load<Rgb8>(output.ToArray());
        Rgb8 pixel = saved.Row(0)[0];
        Assert.Equal((128, 0, 0), (pixel.R, pixel.G, pixel.B));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReducedBlackAndWhiteIsWrittenAsJpeg(bool lossless)
    {
        using Raster<Rgb8> source = Raster.Create<Rgb8>(16, 16, new Rgb8(255, 255, 255));
        byte[] file = Encode(source, new TiffWriterOptions { Reduce = true, Compression = TiffCompression.Jpeg, Quality = lossless ? 100 : 90 });
        using Raster<Gray8> loaded = Raster.Load<Gray8>(file);
        Assert.InRange(loaded.Row(5)[5].L, 253, 255);
    }

    [Fact]
    public void ResavingAHugeTiledSmallImageWritesSmallTiles()
    {
        byte[] file = TiffJxlTests.Build(16, 16, tiled: true, 16384, 8, 1, 1, fl: false, 1, [new byte[256]], tileWidth: 16384);
        using Raster raster = Raster.Load(file);
        byte[] saved = Encode(raster);
        Assert.True(saved.Length < 100_000);
        using Raster again = Raster.Load(saved);
        Assert.Equal(16, again.Width);
    }

    [Fact]
    public void AClassicFileTooLargeForItsStoredPixelsIsRefusedBeforeItIsStarted()
    {
        using MemoryStream output = new();
        TiffWriterOptions options = new() { Compression = TiffCompression.None, Layout = TiffLayout.Classic };
        Assert.Throws<NotSupportedException>(() => RasterEncoder.Create<Rgb10A2>(output, TiffFormat.Info, 30000, 30000, options).Dispose());
        Assert.Equal(0, output.Length);
    }

    [Theory]
    [InlineData(1_000_000, 16)]
    [InlineData(2, 1_000_000)]
    public void CheckCloudOptimizedReadsAsManyTilesAsALevelHas(uint declared, int size)
    {
        byte[] file = OnePixel([(256, Long, 1, (uint)size), (257, Long, 1, (uint)size), (322, Short, 1, 16), (323, Short, 1, 16), (324, 1, declared, 0), (325, 1, declared, 0)], new byte[declared], replace: true);
        using MemoryStream stream = new(file);
        CloudOptimizedCheck check = TiffImage.CheckCloudOptimized(stream);
        Assert.Contains(check.Errors, e => e.Contains("its size needs", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void RemovingCredentialsInDirectoriesOfTheirOwnKeepsTheEditedPage(int stores)
    {
        byte[] file = ThumbnailCredentialsAndPage(stores);
        using MemoryStream output = new();
        MetadataEditResult result = Raster.EditMetadata(new MemoryStream(file, false), output, m => m.XmpData = new XmpData { Rights = "Ada" },
            new MetadataEditOptions { ContentCredentials = ContentCredentialsEdit.Remove });
        Assert.True(result.RemovedContentCredentials);
        using Raster<Gray8> page = Raster.Load<Gray8>(output.ToArray());
        Assert.Equal(200, page.Row(0)[0].L);
        Assert.Equal("Ada", page.Metadata.XmpData!.Rights);
    }

    // A one-pixel thumbnail, IFDs that hold a store and nothing else, and the one-pixel page.
    private static byte[] ThumbnailCredentialsAndPage(int stores)
    {
        using MemoryStream file = new();
        BinaryWriter writer = new(file);
        writer.Write("II*\0"u8);
        writer.Write(0);
        writer.Write((byte)100);
        writer.Write((byte)200);
        writer.Write(new byte[16]);
        int link = 4;
        Directory([(254, Long, 1, 1), .. Gray(8)]);
        for (int i = 0; i < stores; i++)
        {
            Directory([(0xCD41, 7, 16, 10)]);
        }

        Directory(Gray(9));
        writer.Flush();
        return file.ToArray();

        static (int Tag, int Type, int Count, int Value)[] Gray(int at) =>
            [(256, Long, 1, 1), (257, Long, 1, 1), (258, Short, 1, 8), (259, Short, 1, 1), (262, Short, 1, 1), (273, Long, 1, at), (278, Long, 1, 1), (279, Long, 1, 1)];

        void Directory((int Tag, int Type, int Count, int Value)[] entries)
        {
            int ifd = (int)file.Position;
            file.Position = link;
            writer.Write(ifd);
            file.Position = ifd;
            writer.Write((ushort)entries.Length);
            foreach ((int tag, int type, int count, int value) in entries)
            {
                writer.Write((ushort)tag);
                writer.Write((ushort)type);
                writer.Write(count);
                writer.Write(value);
            }

            link = (int)file.Position;
            writer.Write(0);
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task EditingBesideManyStripsInsideAReplacedValueIsQuick()
    {
        byte[] file = StripsInsideXmp(strips: 400_000);
        Task edit = Task.Run(() =>
        {
            using MemoryStream output = new();
            Raster.EditMetadata(new MemoryStream(file, false), output, m => m.XmpData = new XmpData { Rights = "Ada" });
        }, TestContext.Current.CancellationToken);
        await edit.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    // Two pages: the first with a large XMP value, the second with one-byte strips at every other byte of it.
    private static byte[] StripsInsideXmp(int strips)
    {
        using MemoryStream file = new();
        BinaryWriter writer = new(file);
        writer.Write("II*\0"u8);
        int xmp = 10;
        int length = 2 * strips;
        int offsets = xmp + length;
        int counts = offsets + (4 * strips);
        int first = counts + (4 * strips);
        const int Entries = 9;
        int second = first + 2 + (12 * Entries) + 4;
        writer.Write(first);
        writer.Write((short)0);
        byte[] packet = new byte[length];
        packet.AsSpan().Fill((byte)' ');
        writer.Write(packet);
        for (int i = 0; i < strips; i++)
        {
            writer.Write(xmp + (2 * i));
        }

        for (int i = 0; i < strips; i++)
        {
            writer.Write(1);
        }

        Directory([(256, Long, 1, 1), (257, Long, 1, 1), (258, Short, 1, 8), (259, Short, 1, 1), (262, Short, 1, 1), (273, Long, 1, 8), (278, Long, 1, 1), (279, Long, 1, 1), (700, 1, length, xmp)], second);
        Directory([(256, Long, 1, 1), (257, Long, 1, strips), (258, Short, 1, 8), (259, Short, 1, 1), (262, Short, 1, 1), (273, Long, strips, offsets), (277, Short, 1, 1), (278, Long, 1, 1), (279, Long, strips, counts)], 0);
        writer.Flush();
        return file.ToArray();

        void Directory((int Tag, int Type, int Count, int Value)[] entries, int next)
        {
            writer.Write((ushort)entries.Length);
            foreach ((int tag, int type, int count, int value) in entries)
            {
                writer.Write((ushort)tag);
                writer.Write((ushort)type);
                writer.Write(count);
                writer.Write(value);
            }

            writer.Write(next);
        }
    }

    private static ReadOnlySpan<byte> MemoryMarshalBytes(Raster<Gray8> raster, int y) =>
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(raster.Row(y));

    private static byte[] GrayJpeg(int width, int height, byte value)
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(width, height, new Gray8(value));
        using MemoryStream file = new();
        raster.Save(file, Egami.Formats.Jpeg.JpegFormat.Info, new Egami.Formats.Jpeg.JpegWriterOptions { Quality = 100 });
        return file.ToArray();
    }

    private static byte[] GrayJpeg16(int width, int height, ushort value)
    {
        using Raster<Gray16> raster = Raster.Create<Gray16>(width, height, new Gray16(value));
        using MemoryStream file = new();
        raster.Save(file, Egami.Formats.Jpeg.JpegFormat.Info, new Egami.Formats.Jpeg.JpegWriterOptions { Lossless = new Egami.Formats.Jpeg.JpegLosslessOptions() });
        return file.ToArray();
    }

    private static byte[] Encode(Raster raster, TiffWriterOptions? options = null)
    {
        using MemoryStream file = new();
        raster.Save(file, TiffFormat.Info, options);
        return file.ToArray();
    }

    // Writes value over the first value of a short tag of the first IFD.
    private static void Patch(byte[] file, int tag, ushort value)
    {
        int ifd = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4));
        for (int i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(ifd)); i++)
        {
            Span<byte> entry = file.AsSpan(ifd + 2 + (12 * i), 12);
            if (BinaryPrimitives.ReadUInt16LittleEndian(entry) == tag)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(entry[8..], value);
            }
        }
    }

    // Appends the IFD anew with YCbCrSubSampling, which is the last tag of the ones here.
    private static void AddSubSampling(ref byte[] file, ushort horizontal, ushort vertical)
    {
        int ifd = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(ifd));
        byte[] table = new byte[2 + (12 * (count + 1)) + 4];
        BinaryPrimitives.WriteUInt16LittleEndian(table, (ushort)(count + 1));
        file.AsSpan(ifd + 2, 12 * count).CopyTo(table.AsSpan(2));
        Span<byte> added = table.AsSpan(2 + (12 * count), 12);
        BinaryPrimitives.WriteUInt16LittleEndian(added, 530);
        BinaryPrimitives.WriteUInt16LittleEndian(added[2..], Short);
        BinaryPrimitives.WriteUInt32LittleEndian(added[4..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(added[8..], horizontal);
        BinaryPrimitives.WriteUInt16LittleEndian(added[10..], vertical);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)file.Length);
        file = [.. file, .. table];
    }

    // A one-pixel gray page with more entries. An entry of value 0 and more than 4 bytes points at extra. With replace, the
    // entries take the place of the ones of the same tag.
    private static byte[] OnePixel((int Tag, int Type, uint Count, uint Value)[] more, byte[] extra, bool replace = false)
    {
        const int Extra = 10;
        List<(int Tag, int Type, uint Count, uint Value)> entries =
        [
            (256, Long, 1, 1), (257, Long, 1, 1), (258, Short, 1, 8), (259, Short, 1, 1), (262, Short, 1, 1),
            (273, Long, 1, 8), (278, Long, 1, 1), (279, Long, 1, 1),
        ];
        if (replace)
        {
            entries.RemoveAll(e => more.Any(m => m.Tag == e.Tag));
        }

        entries.AddRange(more.Select(m => m.Value == 0 ? (m.Tag, m.Type, m.Count, (uint)Extra) : m));
        using MemoryStream file = new();
        BinaryWriter writer = new(file);
        writer.Write("II*\0"u8);
        writer.Write(Extra + extra.Length + (extra.Length & 1));
        writer.Write((short)0);
        writer.Write(extra);
        writer.Write(new byte[extra.Length & 1]);
        writer.Write((ushort)entries.Count);
        foreach ((int tag, int type, uint count, uint value) in entries.OrderBy(e => e.Tag))
        {
            writer.Write((ushort)tag);
            writer.Write((ushort)type);
            writer.Write(count);
            writer.Write(value);
        }

        writer.Write(0);
        writer.Flush();
        return file.ToArray();
    }

    // Pages of one pixel with an ICC tag: all at one value, or each at a value of its own.
    private static byte[] SharedProfilePages(int pages, int profile, bool distinct)
    {
        using MemoryStream file = new();
        BinaryWriter writer = new(file);
        writer.Write("II*\0"u8);
        writer.Write(0);
        writer.Write(0);
        List<int> profiles = [];
        for (int i = 0; i < (distinct ? pages : 1); i++)
        {
            profiles.Add((int)file.Position);
            byte[] icc = new byte[profile];
            icc[^1] = (byte)i;
            writer.Write(icc);
        }

        int link = 4;
        for (int i = 0; i < pages; i++)
        {
            int ifd = (int)file.Position;
            file.Position = link;
            writer.Write(ifd);
            file.Position = ifd;
            (int Tag, int Type, int Count, int Value)[] entries =
            [
                (256, Long, 1, 1), (257, Long, 1, 1), (258, Short, 1, 8), (259, Short, 1, 1), (262, Short, 1, 1),
                (273, Long, 1, 8), (278, Long, 1, 1), (279, Long, 1, 1), (34675, 7, profile, profiles[distinct ? i : 0]),
            ];
            writer.Write((ushort)entries.Length);
            foreach ((int tag, int type, int count, int value) in entries)
            {
                writer.Write((ushort)tag);
                writer.Write((ushort)type);
                writer.Write(count);
                writer.Write(value);
            }

            link = (int)file.Position;
            writer.Write(0);
        }

        writer.Flush();
        return file.ToArray();
    }

    private sealed class Forward(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }
}
