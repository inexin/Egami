using System.Buffers.Binary;
using System.Text;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Jpeg;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Tests.Formats.Jpeg;

/// <summary>Damaged data, unusual layouts and option combinations of the JPEG reader, writer and lossless transform.</summary>
public class JpegRobustnessTests
{
    private const string Dc = "http://purl.org/dc/elements/1.1/";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void CancellingAParallelDecodeThatMetDamageReportsCancellation()
    {
        using CancellationTokenSource source = new();
        source.Cancel();
        AggregateException failures = new(new JpegDecoder<Gray8>.SpeculationFailedException(), new OperationCanceledException(source.Token));
        Assert.Throws<OperationCanceledException>(() => JpegDecoder<Gray8>.ThrowUnlessSpeculationFailed(failures, source.Token));

        AggregateException damaged = new(new JpegDecoder<Gray8>.SpeculationFailedException());
        JpegDecoder<Gray8>.ThrowUnlessSpeculationFailed(damaged, CancellationToken.None);
        AggregateException other = new(new JpegDecoder<Gray8>.SpeculationFailedException(), new IOException("read"));
        Assert.Throws<IOException>(() => JpegDecoder<Gray8>.ThrowUnlessSpeculationFailed(other, CancellationToken.None));
    }

    [Trait("Category", "Timing")]
    [Fact]
    public async Task ReadingOnAfterAFailedReadAheadFailsAgain()
    {
        using Raster<Gray8> picture = Noise(1024, 1088);
        byte[] file = Encode(picture, new JpegWriterOptions { Quality = 75 });
        byte[] cut = file[..(file.Length / 2)];
        EgamiContext context = EgamiContext.Default with { MaxParallelism = 2 };
        Task reading = Task.Run(
            () =>
            {
                using RasterDecoder decoder = RasterDecoder.Open(cut, context, new ReaderOptions { Recovery = RecoveryMode.Strict });
                using Raster<Gray8> band = Raster.Create<Gray8>(1024, 16);
                Assert.Throws<CorruptDataException>(() =>
                {
                    while (decoder.ReadRows(band) > 0)
                    {
                    }
                });
                for (int i = 0; i < 16; i++)
                {
                    Assert.Throws<CorruptDataException>(() => decoder.ReadRows(band));
                }
            },
            Ct);
        await reading.WaitAsync(TimeSpan.FromSeconds(20), Ct);
    }

    [Theory]
    [InlineData(false, 4)]
    [InlineData(true, 4)]
    [InlineData(false, 0)]
    public void DataThatRunsOutAtARestartMarkerIsReported(bool lossless, int restart)
    {
        using Raster<Gray8> picture = Noise(64, 64);
        byte[] file = Encode(picture, new JpegWriterOptions { RestartInterval = restart, Lossless = lossless ? new JpegLosslessOptions() : null });
        int scan = ScanStart(file);
        byte[] damaged;
        if (restart > 0)
        {
            // Bytes leave the middle of the first interval, its markers untouched.
            int marker = Find(file, scan, 0xD0);
            int from = scan + ((marker - scan) / 3);
            while (file[from - 1] == 0xFF || file[from] == 0xFF)
            {
                from++;
            }

            int to = from + ((marker - scan) / 3);
            while (file[to - 1] == 0xFF || file[to] == 0xFF)
            {
                to++;
            }

            damaged = [.. file[..from], .. file[to..]];
        }
        else
        {
            int at = scan + ((file.Length - scan) / 2);
            while (file[at - 1] == 0xFF)
            {
                at++;
            }

            damaged = [.. file[..at], 0xFF, 0xD0, .. file[at..]];
        }

        Assert.Throws<CorruptDataException>(() => Raster.Load(damaged, options: new ReaderOptions { Recovery = RecoveryMode.Strict }).Dispose());
        using Raster lenient = Raster.Load(damaged);
        Assert.Contains(lenient.Metadata.Warnings, w => w.Id == "Jpeg.DataEnded");
    }

    [Fact]
    public void TheGainMapIsDecodedUnderTheLoadsLimits()
    {
        byte[] file = WithGainMap(16, 16, 512, 512, new GainMapInfo { HdrCapacityMax = 2, GainMapMax = new(2) });
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 64 * 1024 } };
        using Raster raster = Raster.Load(file, context);
        GainMap map = Assert.IsType<GainMap>(raster.Metadata.GainMap);
        Assert.Throws<LimitExceededException>(() => map.Pixels);
    }

    [Fact]
    public void AGainMapOnAnHdrBaseIsWrittenByItsHeadroomsAndReadBack()
    {
        GainMapInfo info = new() { BaseRenditionIsHdr = true, HdrCapacityMin = 0, HdrCapacityMax = 3, GainMapMax = new(3) };
        byte[] file = WithGainMap(16, 16, 16, 16, info);

        // The full metadata is the gain map image's: the second ISO 21496-1 segment in the file.
        int at = file.AsSpan().LastIndexOf("urn:iso:std:iso:ts:21496:-1\0"u8);
        Assert.True(at > 0);
        int length = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at - 2)) - 2 - 28;
        GainMapInfo stored = JpegGainMap.ParseIso(file.AsSpan(at + 28, length).ToArray(), out _)!;
        Assert.False(stored.BaseRenditionIsHdr);
        Assert.Equal((3.0, 0.0), (stored.HdrCapacityMin, stored.HdrCapacityMax));

        using Raster back = Raster.Load(file);
        GainMapInfo read = back.Metadata.GainMap!.Info;
        Assert.True(read.BaseRenditionIsHdr);
        Assert.Equal((0.0, 3.0), (read.HdrCapacityMin, read.HdrCapacityMax));
        Assert.Equal(0, read.Weight(8), 6);
    }

    [Theory]
    [InlineData(4000, 2250, 500, 281, true)]
    [InlineData(2250, 4000, 281, 500, true)]
    [InlineData(4000, 2250, 500, 300, false)]
    [InlineData(1000, 563, 4000, 2250, true)]
    [InlineData(1000, 600, 4000, 2250, false)]
    public void AGainMapFitsAPictureResizedToWholePixels(int mapWidth, int mapHeight, int width, int height, bool fits)
    {
        GainMap map = new(new GainMapInfo(), mapWidth, mapHeight, 1, default, () => []);
        Assert.Equal(fits, JpegGainMapWriter.Fits(map, width, height));
    }

    [Fact]
    public void OptimalCodesExistForFrequenciesThatGrowLikeFibonacci()
    {
        long[] frequencies = new long[256];
        (long previous, long next) = (1, 1);
        for (int i = 0; i < 45; i++)
        {
            frequencies[i] = next;
            (previous, next) = (next, previous + next);
        }

        JpegHuffmanCodes codes = JpegHuffmanCodes.Optimal(frequencies);
        Assert.Equal(45, codes.Symbols.Length);
        Assert.Equal(45, codes.Counts.ToArray().Sum(c => c));
    }

    [Theory]
    [InlineData(false, 8)]
    [InlineData(true, 8)]
    [InlineData(false, 12)]
    public void ABackgroundLeavesCmykInksAlone(bool lossless, int precision)
    {
        using Raster<Cmyk8> picture = Raster.Create<Cmyk8>(16, 16);
        for (int y = 0; y < 16; y++)
        {
            picture.Row(y).Fill(new Cmyk8(100, 100, 100, 0));
        }

        JpegWriterOptions plain = new() { Quality = 100, Precision = precision, Lossless = lossless ? new JpegLosslessOptions() : null };
        JpegWriterOptions backed = new() { Quality = 100, Precision = precision, Lossless = lossless ? new JpegLosslessOptions() : null, Background = new Rgba8(255, 255, 255, 255) };
        Assert.Equal(Encode(picture, plain), Encode(picture, backed));
    }

    [Fact]
    public void LoadedRastersShowExtendedXmpAndCopiesKeepIt()
    {
        byte[] file = WithExtendedXmp();
        using Raster raster = Raster.Load(file);
        Assert.Equal(70_000, raster.Metadata.XmpData?.Title?.Length);
        using Raster copy = raster.Derive(ops => ops.Rotate(90), Ct);
        Assert.Equal(70_000, copy.Metadata.XmpData?.Title?.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemovedExtendedXmpIsNotSavedAgain(bool replace)
    {
        using Raster raster = Raster.Load(WithExtendedXmp());
        if (replace)
        {
            XmpData packet = new() { Title = "new" };
            raster.Metadata.Xmp = packet.ToBytes();
        }
        else
        {
            Assert.True(raster.Metadata.XmpData!.Remove(new XmpName(Dc, "title")));
        }

        byte[] saved = Encode(raster, new JpegWriterOptions());
        Assert.Equal(-1, saved.AsSpan().IndexOf("ns.adobe.com/xmp/extension/"u8));
        Assert.Equal(-1, saved.AsSpan().IndexOf("TTTTTTTT"u8));
    }

    [Fact]
    public void UnchangedExtendedXmpIsSavedAgain()
    {
        using Raster raster = Raster.Load(WithExtendedXmp());
        byte[] saved = Encode(raster, new JpegWriterOptions());
        using Raster back = Raster.Load(saved);
        Assert.Equal(70_000, back.Metadata.XmpData?.Title?.Length);
    }

    [Fact]
    public void GrayNeedsLumaAtFullSize()
    {
        using JpegBuilder builder = JpegBuilder.Baseline(16, 16, (1, 1, 1), (2, 2, 2), (3, 1, 1));
        byte[] file = builder.Scan(1, 2, 3);
        Assert.Throws<NotSupportedException>(() => Transform(file, new JpegTransformOptions { Grayscale = true }, out _));
    }

    [Fact]
    public void ADcOfMinus1024SurvivesATransform()
    {
        using Raster<Gray8> black = Raster.Create<Gray8>(16, 16);
        byte[] file = Encode(black, new JpegWriterOptions { Quality = 100 });
        Assert.Equal(-1024, FirstDc(file));
        byte[] turned = Transform(file, new JpegTransformOptions { Operation = JpegTransformOperation.Rotate180 }, out _);
        Assert.Equal(-1024, FirstDc(turned));
    }

    [Fact]
    public void AutoOrientWithNoWholeMcuToMirrorKeepsTheOrientation()
    {
        using Raster<Rgb8> picture = JpegLosslessWriteTests.Noisy(100, 12, 3);
        picture.Metadata.SetOrientation(ImageOrientation.Rotate180);
        byte[] file = Encode(picture, new JpegWriterOptions { Subsampling = ChromaSubsampling.Subsample420 });
        byte[] result = Transform(file, new JpegTransformOptions { Operation = JpegTransformOperation.AutoOrient }, out JpegTransformResult info);
        Assert.Contains(info.Warnings, w => w.Id == "Jpeg.TransformSkipped");
        Assert.Equal((100, 12), (info.Width, info.Height));
        using Raster<Rgb8> before = Raster.Load<Rgb8>(file);
        using Raster<Rgb8> after = Raster.Load<Rgb8>(result);
        Assert.Equal(ImageOrientation.Rotate180, after.Metadata.Exif?.Orientation);
        for (int y = 0; y < 12; y++)
        {
            Assert.True(before.Row(y).SequenceEqual(after.Row(y)), $"row {y}");
        }
    }

    [Fact]
    public void ATransformKeepsTheTableEachComponentWasCodedWith()
    {
        using JpegBuilder builder = new();
        builder.Quant(0, 90).Frame(0xC0, 8, 8, 8, (1, 1, 1), (2, 1, 1), (3, 1, 1)).Huffman(0, 0).Huffman(1, 0);
        ScanOfOneFlatBlock(builder, 1);
        builder.Quant(0, 20);
        ScanOfOneFlatBlock(builder, 2);
        ScanOfOneFlatBlock(builder, 3);
        byte[] file = builder.Raw(0xFF, 0xD9).ToArray();

        byte[] result = Transform(file, new JpegTransformOptions(), out _);
        JpegHeader header = Header(result);
        using JpegBuilder first = new();
        ushort[] luma = Header(first.Quant(0, 90).Frame(0xC0, 8, 8, 8, (1, 1, 1)).Scan(1)).QuantTables[0]!;
        using JpegBuilder second = new();
        ushort[] chroma = Header(second.Quant(0, 20).Frame(0xC0, 8, 8, 8, (1, 1, 1)).Scan(1)).QuantTables[0]!;
        Assert.Equal(luma, header.QuantTables[header.Components[0].QuantTable]);
        Assert.Equal(chroma, header.QuantTables[header.Components[1].QuantTable]);
        Assert.Equal(chroma, header.QuantTables[header.Components[2].QuantTable]);
    }

    [Fact]
    public void UltraHdrPutsTheBackgroundUnderTransparentPixels()
    {
        using Raster<RgbaF32> hdr = Raster.Create<RgbaF32>(16, 16);
        byte[] file = Encode(hdr, new JpegWriterOptions { GainMap = new GainMapOptions(), Background = new Rgba8(255, 255, 255, 255) });
        using Raster<Rgb8> sdr = Raster.Load<Rgb8>(file);
        // Black would be the hidden color of the transparent pixels.
        Assert.True(sdr.Row(8)[8].R > 150, $"{sdr.Row(8)[8]}");
    }

    [Theory]
    [InlineData(255, false)]
    [InlineData(128, false)]
    [InlineData(255, true)]
    [InlineData(128, true)]
    public void UltraHdrShowsTheBackgroundInItsSrgbColor(byte level, bool pq)
    {
        // The sRGB level as linear light, and as PQ with SDR white at 203 cd/m2.
        double light = level == 255 ? 1 : Math.Pow(((level / 255.0) + 0.055) / 1.055, 2.4);
        double y = Math.Pow(light * 203 / 10000, 2610.0 / 16384);
        float stored = (float)(pq ? Math.Pow(((3424.0 / 4096) + (2413.0 / 128 * y)) / (1 + (2392.0 / 128 * y)), 2523.0 / 32) : light);

        JpegWriterOptions options = new() { Quality = 100, GainMap = new GainMapOptions(), Background = new Rgba8(level, level, level, 255) };
        (Rgb8 Base, double Capacity) Save(RgbaF32 fill)
        {
            using Raster<RgbaF32> hdr = Raster.Create(16, 16, fill);
            hdr.Metadata.SetColorProfile(pq ? ColorProfile.Create(ColorPrimaries.Rec709, TransferFunction.Pq) : ColorProfile.LinearSrgb);
            using Raster<Rgb8> sdr = Raster.Load<Rgb8>(Encode(hdr, options));
            return (sdr.Row(8)[8], Assert.IsType<GainMap>(sdr.Metadata.GainMap).Info.HdrCapacityMax);
        }

        // A transparent picture over the background is the picture filled with that color.
        (Rgb8 opaque, double opaqueCapacity) = Save(new RgbaF32(stored, stored, stored, 1));
        (Rgb8 under, double underCapacity) = Save(default);
        Assert.InRange(under.G, opaque.G - 1, opaque.G + 1);
        Assert.InRange(underCapacity, opaqueCapacity - 0.02, opaqueCapacity + 0.02);
    }

    [Fact]
    public void UltraHdrLeavesTheMapOutWhenAskedAndReportsOptionsItCannotApply()
    {
        List<EgamiDiagnostic> diagnostics = [];
        EgamiContext context = EgamiContext.Default with { Diagnostics = diagnostics.Add };
        using Raster<RgbaF32> bound = Raster.Create(16, 16, new RgbaF32(0.5f, 0.25f, 0.125f, 1), context);
        byte[] file = Encode(bound, new JpegWriterOptions { GainMap = new GainMapOptions(), KeepGainMap = false, ColorType = JpegColorType.Gray });
        using Raster back = Raster.Load(file);
        Assert.Null(back.Metadata.GainMap);
        Assert.Contains(diagnostics, d => d.Id == "Save.OptionIgnored");
    }

    private static byte[] Encode(Raster raster, JpegWriterOptions options)
    {
        using MemoryStream stream = new();
        raster.Save(stream, JpegFormat.Info, options);
        return stream.ToArray();
    }

    private static byte[] Transform(byte[] file, JpegTransformOptions options, out JpegTransformResult result)
    {
        using MemoryStream source = new(file);
        using MemoryStream destination = new();
        result = JpegTransform.Apply(source, destination, options);
        return destination.ToArray();
    }

    private static Raster<Gray8> Noise(int width, int height)
    {
        Raster<Gray8> raster = Raster.Create<Gray8>(width, height);
        Random random = new(7);
        for (int y = 0; y < height; y++)
        {
            random.NextBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(raster.Row(y)));
        }

        return raster;
    }

    private static int ScanStart(byte[] file)
    {
        int at = Find(file, 2, 0xDA);
        return at + 2 + BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at + 2));
    }

    private static int Find(byte[] file, int from, byte marker)
    {
        int at = file.AsSpan(from).IndexOf([(byte)0xFF, marker]);
        Assert.True(at >= 0, $"no FF {marker:X2}");
        return from + at;
    }

    private static byte[] WithGainMap(int width, int height, int mapWidth, int mapHeight, GainMapInfo info)
    {
        using Raster<Rgb8> picture = Raster.Create<Rgb8>(width, height);
        byte[] pixels = new byte[mapWidth * mapHeight];
        pixels.AsSpan().Fill(128);
        picture.Metadata.GainMap = new GainMap(info, mapWidth, mapHeight, 1, pixels);
        return Encode(picture, new JpegWriterOptions());
    }

    private static byte[] WithExtendedXmp()
    {
        using Raster<Gray8> picture = Raster.Create<Gray8>(8, 8);
        XmpData xmp = new() { Title = new string('T', 70_000) };
        picture.Metadata.Xmp = xmp.ToBytes();
        byte[] file = Encode(picture, new JpegWriterOptions());
        Assert.True(file.AsSpan().IndexOf("ns.adobe.com/xmp/extension/"u8) >= 0);
        return file;
    }

    private static JpegHeader Header(byte[] file)
    {
        using MemoryStream stream = new(file, writable: false);
        using EgamiInput input = new(stream, EgamiContext.Default, CancellationToken.None);
        return JpegSegmentReader.ReadHeader(input, ReaderOptions.Default);
    }

    private static short FirstDc(byte[] file)
    {
        using MemoryStream stream = new(file, writable: false);
        using EgamiInput input = new(stream, EgamiContext.Default, CancellationToken.None);
        JpegHeader header = JpegSegmentReader.ReadHeader(input, ReaderOptions.Default);
        using JpegDecoder<Gray8> decoder = new(header, ReaderOptions.Default, new WarningList(), fastUpsampling: false, scale: 1);
        decoder.DecodeCoefficients(input);
        return decoder.CoefficientBlock(0, 0, 0)[0];
    }

    // One code per table, for symbol 0: a DC difference of 0 and an end of block are two 0 bits, padded with ones.
    private static void ScanOfOneFlatBlock(JpegBuilder builder, byte id)
    {
        builder.Segment(0xDA, [1, id, 0x00, 0, 63, 0]).Raw(0x3F);
    }
}
