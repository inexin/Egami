using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Jxl;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Tests.Formats.Jxl;

/// <summary>What the JPEG XL reader and JPEG recompression do with values at the edges of what a file may hold.</summary>
public class JxlReadingCheckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void HlgLeavesBlackWithNegativeLuminanceFinite()
    {
        float[] r = [-1e-6f, 0, 0.5f], g = [-1e-6f, 0, 0.5f], b = [-1e-6f, 0, 0.5f];

        JxlColor.HlgToSceneLight(r, g, b, [0.2126f, 0.7152f, 0.0722f], 1000);

        Assert.All(r.Concat(g).Concat(b), v => Assert.True(float.IsFinite(v)));
        Assert.Equal(0, r[0]);
    }

    [Fact]
    public void LossyGrayHlgComesBackAsItWas()
    {
        using Raster<Gray16> source = Raster.Create<Gray16>(64, 64, new Gray16(20000));
        source.Metadata.CodePoints = ColorCodePoints.Rec2100Hlg;

        using Raster<Gray16> back = Raster.Load<Gray16>(Save(source, new JxlWriterOptions { Lossless = false }));

        Assert.InRange(back.GetPixel(32, 32).L, 19000, 21000);
    }

    [Theory]
    [InlineData(1, 3, new[] { 280f, 3160f, 3160f })]
    [InlineData(2, 6, new[] { 3840f, 2560f, 1280f })]
    public void CodedHornussAndDct2ParametersAreScaled(int matrix, int count, float[] values)
    {
        // Every matrix the default but one, whose parameters are stored over 64.
        JxlBitWriter w = new();
        w.WriteBool(false);
        for (int i = 0; i < 17; i++)
        {
            w.Write(i == matrix ? (ulong)matrix : 0, 3);
            if (i == matrix)
            {
                for (int c = 0; c < 3; c++)
                {
                    for (int k = 0; k < count; k++)
                    {
                        w.WriteF16(values[c] / 64);
                    }
                }
            }
        }

        byte[] data = w.ToArray();

        JxlDequantMatrices read = JxlDequantMatrices.Read(new JxlBitReader(data, 0, data.Length), null, 8, 0, SafetyLimits.Default);
        JxlTransformType type = matrix == 1 ? JxlTransformType.Hornuss : JxlTransformType.Dct2;

        // The greatest weight is one over the smallest parameter, so it stays well under 1; unscaled parameters give 64 times that.
        Assert.All(Enumerable.Range(0, 3), c => Assert.True(read.GetWide(c, type).Skip(1).Max() < 1.5f / values.Min(), $"channel {c}: {read.GetWide(c, type).Skip(1).Max()}"));
    }

    [Fact]
    public void ASplineOfOnePointDrawsADot()
    {
        int[][] color = [new int[32], new int[32], new int[32]];
        int[] sigma = new int[32];
        color[1][0] = 400;
        sigma[0] = 30;
        JxlSplines splines = new([new JxlQuantSpline([(16, 16)], 0, color, sigma)], 0);
        JxlPlanes frame = new(32, 32, [new float[1024], new float[1024], new float[1024]]);

        JxlFeatures.RenderSplines(frame, splines, 0, 1, JxlParallel.Single);

        Assert.True(frame.Planes[1][(16 * 32) + 16] > 0);
        Assert.All(frame.Planes[1], v => Assert.True(float.IsFinite(v)));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-100, 0)]
    [InlineData(0, 100)]
    public void ARegionReachingToIntMaxValueLoadsThePixels(int x, int y)
    {
        using Raster<Rgb8> source = Pattern(320, 200);
        byte[] file = Save(source, new JxlWriterOptions { Lossless = false });
        using Raster<Rgb8> whole = Raster.Load<Rgb8>(file);

        using Raster<Rgb8> part = Raster.Load<Rgb8>(file, options: ReaderOptions.Default with { Region = new Rect(x, y, int.MaxValue, int.MaxValue) });

        Assert.Equal(whole.GetPixel(250, 150), part.GetPixel(part.Width - (320 - 250), part.Height - (200 - 150)));
    }

    [Fact]
    public void APartialReadStopsAtTheFrameLimitWithItsListsOneLength()
    {
        using Raster<Rgb8> source = Pattern(32, 32);
        using MemoryStream file = new();
        using (Raster<Rgb8> top = Pattern(16, 16))
        {
            JxlImage.WriteLayers(file, 32, 32, [new JxlLayer(source.As<Rgb8>()), new JxlLayer(top.As<Rgb8>())]);
        }

        byte[] bytes = file.ToArray();
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxFrames = 1 } };
        using EgamiInput input = new(new MemoryStream(bytes), context, Ct);

        JxlFile read = JxlFile.ReadPartial(input);

        Assert.Single(read.Frames);
        Assert.Single(read.Tocs);
        Assert.Single(read.SectionOffsets);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(62)]
    public void AProfileComesBackWhateverItsGbdTagsLength(int payload)
    {
        byte[] profile = Profile("gbd ", [.. Encoding("gbd "), 0, 0, 0, 0, .. Enumerable.Range(1, payload).Select(i => (byte)(i * 37))]);

        using Raster<Rgb8> back = Load<Rgb8>(WithProfile(profile));

        Assert.Equal(profile, back.Metadata.IccProfile.ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AProfileWithADamagedTagTableStillSavesAFileThatOpens(bool tooMany)
    {
        byte[] profile = Profile("desc", [.. Encoding("desc"), 0, 0, 0, 0, .. new byte[60]]);
        if (tooMany)
        {
            profile[131] = 200;
        }
        else
        {
            profile[143] = 250; // the tag's size, past the end
        }

        using Raster<Rgb8> back = Load<Rgb8>(WithProfile(profile));

        Assert.Equal(profile, back.Metadata.IccProfile.ToArray());
        Assert.Equal(new Rgb8(200, 100, 50), back.GetPixel(3, 3));
    }

    [Fact]
    public void AProfileThatCannotConvertStaysOnPixelsThatNeedNoConversion()
    {
        byte[] profile = ColorProfile.DisplayP3.ToIcc();
        int at = profile.AsSpan().IndexOf("rXYZ"u8);
        "zzzz"u8.CopyTo(profile.AsSpan(at));

        using Raster<Rgb8> back = Load<Rgb8>(WithProfile(profile));

        Assert.Equal(profile, back.Metadata.IccProfile.ToArray());
        Assert.Null(Assert.Single(back.Metadata.Warnings, w => w.Id == "Jxl.IccProfileUnusable").Offset);
        Assert.Equal(new Rgb8(200, 100, 50), back.GetPixel(3, 3));
    }

    [Theory]
    [InlineData(JxlLayerBlend.MulAdd)]
    [InlineData(JxlLayerBlend.Multiply)]
    public void ASingleLayerBlendsOntoTheEmptyCanvas(JxlLayerBlend blend)
    {
        using MemoryStream file = new();
        using (Raster<Rgba8> layer = Raster.Create<Rgba8>(8, 8, new Rgba8(200, 100, 50, 128)))
        {
            JxlImage.WriteLayers(file, 8, 8, [new JxlLayer(layer.As<Rgba8>(), 0, 0, blend)], new JxlWriterOptions { Lossless = true });
        }

        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(file.ToArray());

        Assert.Equal(0, loaded.GetPixel(3, 3).A);
    }

    [Fact]
    public void AJpegWithTooManyHuffmanTablesIsRefusedBeforeItsTablesAreBuilt()
    {
        // 3,000 empty tables of 17 bytes in one marker: each table built would take about 200 KB.
        byte[] tables = [.. Enumerable.Range(0, 3000).SelectMany(_ => new byte[17])];
        byte[] jpeg = [0xFF, 0xD8, .. Segment(0xC4, tables), 0xFF, 0xD9];

        long before = GC.GetAllocatedBytesForCurrentThread();
        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Recompress(jpeg));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Contains("or more", e.Message, StringComparison.Ordinal);
        Assert.True(allocated < 200_000_000, $"{allocated:N0} bytes allocated");
    }

    [Fact]
    public void AJpegWithMoreScansThanTheDecoderTakesIsNotRecompressed()
    {
        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Recompress(ManyScans()));

        Assert.Contains("more than 1000 scans", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFourComponentJpegIsRefusedAtItsFrameHeader()
    {
        byte[] sof = [8, 0, 8, 0, 8, 4, 1, 0x11, 0, 2, 0x11, 0, 3, 0x11, 0, 4, 0x11, 0];

        Assert.Throws<UnsupportedFormatException>(() => Recompress([0xFF, 0xD8, .. Segment(0xC2, sof), 0xFF, 0xD9]));
    }

    [Theory]
    [InlineData(6)]
    public void AnOrientedFileFedInPiecesReportsItsOrientation(int orientation)
    {
        using Raster<Rgb8> source = Pattern(40, 24);
        source.Metadata.Exif = new ExifData { Orientation = (ImageOrientation)orientation };
        byte[] file = Save(source, new JxlWriterOptions { Lossless = true });
        using RasterDecoder decoder = RasterDecoder.OpenIncremental();

        decoder.Append(file.AsSpan(0, file.Length - 1));

        Assert.Equal((ImageOrientation)orientation, decoder.Info.Orientation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStillFedInPiecesHasOneFrame(bool readFirst)
    {
        using Raster<Rgb8> source = Pattern(40, 24);
        byte[] file = Save(source, new JxlWriterOptions { Lossless = true });
        using RasterDecoder decoder = RasterDecoder.OpenIncremental();
        decoder.Append(file.AsSpan(0, 20));
        decoder.Append(file.AsSpan(20));
        decoder.EndOfInput();
        if (readFirst)
        {
            using Raster<Rgb8> band = Raster.Create<Rgb8>(40, 24);
            Assert.Equal(24, decoder.ReadRows(band));
            Assert.Equal(source.GetPixel(9, 9), band.GetPixel(9, 9));
        }

        Assert.False(decoder.NextFrame());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GrayWithAlphaKeepsItsAlphaInFloat(bool linear)
    {
        using MemoryStream file = new();
        if (linear)
        {
            using Raster<GrayAlpha8> small = Raster.Create<GrayAlpha8>(16, 16, new GrayAlpha8(100, 64));
            small.Save(file, JxlFormat.Info, new JxlWriterOptions { Lossless = true });
        }
        else
        {
            using Raster<GrayF32> gray = Raster.Create<GrayF32>(16, 16, new GrayF32(0.5f));
            using Raster<GrayF32> alpha = Raster.Create<GrayF32>(16, 16, new GrayF32(64 / 255f));
            JxlExtraChannel info = new() { Kind = JxlExtraChannelKind.Alpha, BitsPerSample = 32, ExponentBits = 8 };
            gray.Save(file, JxlFormat.Info, new JxlWriterOptions { Lossless = true, ExtraChannels = [new JxlExtraChannelImage(info, alpha)] });
        }

        using Raster<RgbaF32> back = Raster.Load<RgbaF32>(file.ToArray(), options: new JxlReaderOptions { LinearOutput = linear });

        Assert.Equal(64 / 255f, back.GetPixel(2, 2).A, 2);
        back.Save(new MemoryStream(), Egami.Formats.Png.PngFormat.Info);
    }

    [Theory]
    [InlineData(32)]
    [InlineData(30)]
    public void ImplicitPaletteColorsStopAt24Bits(int bitDepth)
    {
        JxlChannel palette = new(1, 3, -1, -1, [7, 8, 9]);
        JxlChannel index = new(1, 1, 0, 0, [1 + 64 + 1 + (5 * 2) + (25 * 4)]);
        List<JxlChannel> channels = [palette, index];

        JxlTransforms.InversePalette(new JxlPalette(0, 3, 1, 0, 0, new JxlWpParams()), channels, bitDepth);

        Assert.Equal([(1 << 24) - 1 >> 2, ((1 << 24) - 1) / 2, (1 << 24) - 1], channels.Select(c => c.Data[0]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnsqueezingFloatBitPatternsStaysExactAtAStrongEdge(bool horizontal)
    {
        // 1.0f, then nothing: the tendency's 4a is past 32 bits.
        int one = BitConverter.SingleToInt32Bits(1f);
        List<JxlChannel> channels = [Line([one, 0], horizontal), Line([-1, 0], horizontal)];

        JxlTransforms.InverseSqueeze(new JxlSqueeze([new JxlSqueezeStep(horizontal, true, 0, 1)]), channels, new JxlBitReader(new byte[1], 0, 1));

        Assert.Equal([one, one, 0, 0], channels[0].Data);

        static JxlChannel Line(int[] data, bool horizontal) => horizontal ? new(2, 1, 1, 0, data) : new(1, 2, 0, 1, data);
    }

    [Fact]
    public void ALossyFileLoadsWithTheMemoryLimitLifted()
    {
        using Raster<Rgb8> source = Pattern(8, 8);
        byte[] file = Save(source, new JxlWriterOptions { Lossless = false });
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = long.MaxValue } };

        using Raster loaded = Raster.Load(file, context);

        Assert.Equal(8, loaded.Width);
    }

    [Fact]
    public void LossyCoefficientsAreHeldToTheMemoryLimit()
    {
        // Two progressive passes keep every coefficient: 12 bytes a pixel, past a limit of 4 MB at 640 x 640.
        using Raster<Rgb8> source = Pattern(640, 640);
        byte[] file = Save(source, new JxlWriterOptions { Lossless = false, Progressive = true });
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 4_000_000 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(file, context).Dispose());

        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);
        Assert.True(e.Found >= 640 * 640 * 12, $"{e.Found:N0}");
    }

    [Fact]
    public void MoreThan64BlockContextCombinationsAreRefused()
    {
        JxlBitWriter w = new();
        w.Write(0, 2);
        w.Write(0, 11); // global scale 1
        w.Write(0, 2); // quant LF 16
        w.WriteBool(false); // no default block context map
        for (int c = 0; c < 3; c++)
        {
            w.Write(4, 4); // four thresholds a channel: 125 combinations
            for (int i = 0; i < 4; i++)
            {
                w.Write(0, 2);
                w.Write(0, 4);
            }
        }

        w.Write(0, 4);
        byte[] data = [.. w.ToArray(), .. new byte[16]];

        CorruptDataException e = Assert.Throws<CorruptDataException>(() => JxlVarDctGlobal.Read(new JxlBitReader(data, 0, data.Length)));

        Assert.Contains("at most 64", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TooManyChannelsStopTheTransformsAtOnce()
    {
        // 40 squeezes of 296 steps, each adding 19 channels: the 65,536 limit is passed after a quarter of them.
        JxlBitWriter w = StreamHeader(40);
        for (int t = 0; t < 40; t++)
        {
            w.Write(2, 2);
            w.WriteU32(new JxlU32(0, 0, 1, 4, 9, 6, 41, 8), 296);
            for (int step = 0; step < 296; step++)
            {
                w.WriteBool(true); // horizontal
                w.WriteBool(true); // in place
                w.WriteU32(BeginField, 0);
                w.WriteU32(new JxlU32(1, 0, 2, 0, 3, 0, 4, 4), 19);
            }
        }

        byte[] data = w.ToArray();
        List<JxlChannel> original = [.. Enumerable.Range(0, 19).Select(_ => new JxlChannel(1, 1, -1, -1))];

        long before = GC.GetAllocatedBytesForCurrentThread();
        CorruptDataException e = Assert.Throws<CorruptDataException>(() => JxlModularImage.Read(new JxlBitReader(data, 0, data.Length), original, null, 8, SafetyLimits.Default));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Contains("channels", e.Message, StringComparison.Ordinal);
        Assert.True(allocated < 16_000_000, $"{allocated:N0} bytes allocated");
    }

    [Fact]
    public void PalettesOfTheIndexChannelShareItsPlane()
    {
        // 60 one-channel palettes, each of the index channel the one before left.
        JxlBitWriter w = StreamHeader(60);
        for (int t = 0; t < 60; t++)
        {
            w.Write(1, 2);
            w.WriteU32(BeginField, (uint)t);
            w.WriteU32(new JxlU32(1, 0, 3, 0, 4, 0, 1, 13), 1);
            w.WriteU32(new JxlU32(0, 8, 256, 10, 1280, 12, 5376, 16), 1);
            w.WriteU32(new JxlU32(0, 0, 1, 8, 257, 10, 1281, 16), 0);
            w.Write(0, 4);
        }

        byte[] data = w.ToArray();
        List<JxlChannel> original = [new(256, 256, 0, 0)];

        long before = GC.GetAllocatedBytesForCurrentThread();
        CorruptDataException e = Assert.Throws<CorruptDataException>(() => JxlModularImage.Read(new JxlBitReader(data, 0, data.Length), original, null, 8, SafetyLimits.Default));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // The transforms were taken; only then is the missing tree found.
        Assert.Contains("global tree", e.Message, StringComparison.Ordinal);
        Assert.True(allocated < 2_000_000, $"{allocated:N0} bytes allocated");
    }

    private static JxlU32 BeginField => new(0, 3, 8, 6, 72, 10, 1096, 13);

    // A Modular stream header up to its transforms: the global tree, the default weighted predictor and their number.
    private static JxlBitWriter StreamHeader(int transforms)
    {
        JxlBitWriter w = new();
        w.WriteBool(true);
        w.WriteBool(true);
        w.WriteU32(new JxlU32(0, 0, 1, 0, 2, 4, 18, 8), (uint)transforms);
        return w;
    }

    private static void Recompress(byte[] jpeg) => JxlImage.RecompressJpeg(new MemoryStream(jpeg), Stream.Null);

    private static byte[] Segment(byte marker, byte[] payload) => [0xFF, marker, (byte)((payload.Length + 2) >> 8), (byte)(payload.Length + 2), .. payload];

    // A progressive 8 x 8 JPEG of three components with a scan for every coefficient and bit, all zeros: 2,112 scans.
    private static byte[] ManyScans()
    {
        List<byte> jpeg = [0xFF, 0xD8, .. Segment(0xDB, [0, .. Enumerable.Repeat((byte)1, 64)])];
        jpeg.AddRange(Segment(0xC2, [8, 0, 8, 0, 8, 3, 1, 0x11, 0, 2, 0x11, 0, 3, 0x11, 0]));

        // One code each, "0": DC category 0 and the AC end of block.
        byte[] counts = [1, .. new byte[15]];
        jpeg.AddRange(Segment(0xC4, [0x00, .. counts, 0]));
        jpeg.AddRange(Segment(0xC4, [0x10, .. counts, 0]));
        for (byte id = 1; id <= 3; id++)
        {
            for (int k = 0; k < 64; k++)
            {
                for (int al = 10; al >= 0; al--)
                {
                    int ah = al == 10 ? 0 : al + 1;
                    jpeg.AddRange(Segment(0xDA, [1, id, 0, (byte)k, (byte)k, (byte)((ah << 4) | al)]));
                    jpeg.Add(0x7F); // one 0 bit, then ones to the byte's end
                }
            }
        }

        jpeg.AddRange([0xFF, 0xD9]);
        return [.. jpeg];
    }

    private static byte[] Encoding(string tag) => System.Text.Encoding.ASCII.GetBytes(tag);

    // A display RGB profile header with one tag.
    private static byte[] Profile(string tag, byte[] body)
    {
        byte[] icc = new byte[144 + body.Length];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(icc, icc.Length);
        Encoding("mntrRGB XYZ ").CopyTo(icc, 12);
        Encoding("acsp").CopyTo(icc, 36);
        icc[131] = 1;
        Encoding(tag).CopyTo(icc, 132);
        icc[139] = 144;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(icc.AsSpan(140), body.Length);
        body.CopyTo(icc, 144);
        return icc;
    }

    // A lossless file of 8 x 8 orange pixels that carries the profile's bytes as they are.
    private static byte[] WithProfile(byte[] profile)
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(8, 8, new Rgb8(200, 100, 50));
        raster.Metadata.IccProfile = profile;
        return Save(raster, new JxlWriterOptions { Lossless = true });
    }

    private static Raster<TPixel> Load<TPixel>(byte[] file)
        where TPixel : unmanaged, IPixelType<TPixel>
        => Raster.Load<TPixel>(file);

    private static Raster<Rgb8> Pattern(int width, int height)
    {
        Raster<Rgb8> image = Raster.Create<Rgb8>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Rgb8> row = image.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = new Rgb8((byte)(x * 3), (byte)(y * 5), (byte)(x + y));
            }
        }

        return image;
    }

    private static byte[] Save(Raster raster, JxlWriterOptions options)
    {
        using MemoryStream stream = new();
        raster.Save(stream, JxlFormat.Info, options);
        return stream.ToArray();
    }
}
