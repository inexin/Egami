using Egami.Colors;
using Egami.Formats.Jxl;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jxl;

/// <summary>What the JPEG XL writer keeps exact, and what it accepts at the edges of its inputs.</summary>
public class JxlWritingCheckTests
{
    [Fact]
    public void KeptPlanesStayWithinTheirBytes()
    {
        // A type of its own, so no encode running beside this shares the list.
        JxlBuffers<Kept>.MaxKeptBytes = 1 << 20;

        for (int i = 0; i < 12; i++)
        {
            JxlBuffers<Kept>.Return(new Kept[(1 << 14) + i]);
        }

        Assert.InRange(JxlBuffers<Kept>.KeptBytes, 1, 1 << 20);
        Kept[] again = JxlBuffers<Kept>.Rent((1 << 14) + 11);
        Assert.Equal((1 << 14) + 11, again.Length);
    }

    [Theory]
    [InlineData(245, 144, 5, false)]
    [InlineData(216, 67, 216, true)]
    public void BlackStaysBlackBesideAColorThatSharesItsSlot(byte r, byte g, byte b, bool alpha)
    {
        if (alpha)
        {
            using Raster<Rgba8> source = Raster.Create<Rgba8>(32, 32, new Rgba8(r, g, b, 255));
            source.Row(0)[0] = new Rgba8(0, 0, 0, 0);
            using Raster<Rgba8> back = Raster.Load<Rgba8>(Save(source, new JxlWriterOptions { Lossless = true, Effort = 1 }));
            Assert.Equal(source.GetPixel(0, 0), back.GetPixel(0, 0));
        }
        else
        {
            using Raster<Rgb8> source = Raster.Create<Rgb8>(32, 32, new Rgb8(r, g, b));
            source.Row(0)[0] = new Rgb8(0, 0, 0);
            using Raster<Rgb8> back = Raster.Load<Rgb8>(Save(source, new JxlWriterOptions { Lossless = true, Effort = 1 }));
            Assert.Equal(source.GetPixel(0, 0), back.GetPixel(0, 0));
        }
    }

    [Fact]
    public void ARunOfZerosLongerThanTheWindowLeavesTheNextOnesCounted()
    {
        // Past the 2^20 window: a long run of zeros, one other value, then more zeros.
        // Noise with no repeats first, so that the zeros cost enough literals for the parse to be taken.
        Random random = new(1);
        List<JxlToken> tokens = [.. Enumerable.Range(0, 600_000).Select(_ => new JxlToken(0, (uint)random.Next(10, 200)))];
        tokens.AddRange(Enumerable.Repeat(new JxlToken(0, 0), (1 << 20) + 10));
        tokens.Add(new JxlToken(0, 9));
        tokens.AddRange(Enumerable.Repeat(new JxlToken(0, 0), 40));

        List<List<JxlToken>>? parsed = JxlLz77.Optimal(new JxlHistogramParams(), 1, [tokens]);

        Assert.NotNull(parsed);
        List<uint> values = [];
        for (int i = 0; i < parsed[0].Count; i++)
        {
            JxlToken t = parsed[0][i];
            if (!t.IsLz77Length)
            {
                values.Add(t.Value);
                continue;
            }

            int length = (int)t.Value + 3;
            int distance = (int)parsed[0][++i].Value + 1;
            for (int k = 0; k < length; k++)
            {
                values.Add(values[^distance]);
            }
        }

        Assert.Equal(tokens.Count, values.Count);
        Assert.Equal(tokens.FindIndex(t => t.Value == 9), values.IndexOf(9));
    }

    [Fact]
    public void LossyModularKeepsExtraChannelsAndBlackExact()
    {
        using Raster<Cmyk8> source = Raster.Create<Cmyk8>(64, 48);
        using Raster<GrayF32> depth = Ramp(64, 48, 1);
        for (int y = 0; y < 48; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                source.Row(y)[x] = new Cmyk8((byte)(x * 3), (byte)(y * 4), 40, (byte)((x * 7) + (y * 11)));
            }
        }

        source.Metadata.IccProfile = ColorProfile.Fogra39.ToIcc();
        JxlWriterOptions options = new() { Lossless = false, LossyMode = JxlLossyMode.Modular, Distance = 4, AlphaDistance = 4, ExtraChannels = [Extra(depth, 16, 0, 0)] };

        byte[] file = Save(source, options);

        using Raster<Cmyk8> back = Raster.Load<Cmyk8>(file);
        for (int y = 0; y < 48; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                Assert.Equal(source.GetPixel(x, y).K, back.GetPixel(x, y).K);
            }
        }

        AssertExtra(depth, file, 1, 1f / 65535);
    }

    [Theory]
    [InlineData(JxlLossyMode.Modular)]
    [InlineData(JxlLossyMode.Perceptual)]
    public void FloatExtraChannelsStayExactBesideASqueeze(JxlLossyMode mode)
    {
        using Raster<Rgba8> source = Raster.Create<Rgba8>(96, 80);
        using Raster<GrayF32> depth = Raster.Create<GrayF32>(96, 80);
        for (int y = 0; y < 80; y++)
        {
            for (int x = 0; x < 96; x++)
            {
                source.Row(y)[x] = new Rgba8((byte)(x * 2), (byte)(y * 3), 90, (byte)(128 + x));
                depth.Row(y)[x] = new GrayF32(((x / 8) % 3) switch { 0 => 2f, 1 => 3.5f, _ => -1f });
            }
        }

        byte[] file = Save(source, new JxlWriterOptions { Lossless = false, LossyMode = mode, AlphaDistance = 2, ExtraChannels = [Extra(depth, 32, 8, 0)] });

        AssertExtra(depth, file, 1, 0);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void ProgressiveFilesKeepSubsampledExtraChannels(int subsampling)
    {
        using Raster<Rgb8> source = Raster.Create<Rgb8>(1024, 1024, new Rgb8(30, 60, 90));
        using Raster<GrayF32> depth = Ramp(1024 >> subsampling, 1024 >> subsampling, 1);

        byte[] file = Save(source, new JxlWriterOptions { Lossless = false, Progressive = true, Effort = 3, ExtraChannels = [Extra(depth, 16, 0, subsampling)] });

        AssertExtra(depth, file, 0, 1f / 65535);
    }

    [Fact]
    public void AChannelWithMoreColorsThanAPaletteHoldsStillSaves()
    {
        using Raster<Gray8> source = Raster.Create<Gray8>(1200, 1024);
        using Raster<GrayF32> depth = Raster.Create<GrayF32>(1200, 1024);
        for (int y = 0; y < 1024; y++)
        {
            for (int x = 0; x < 1200; x++)
            {
                // 72,283 different values, spread out so a palette pays.
                depth.Row(y)[x] = new GrayF32((((y * 1200) + x) / 17 * 200) / 16777215f);
            }
        }

        byte[] file = Save(source, new JxlWriterOptions { Lossless = true, Effort = 3, ExtraChannels = [Extra(depth, 24, 0, 0)] });

        AssertExtra(depth, file, 0, 1f / 16777215);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void LossySixteenBitTextKeepsItsShades(int effort)
    {
        using Raster<Rgb16> source = Text();

        using Raster<Rgb16> back = Raster.Load<Rgb16>(Save(source, new JxlWriterOptions { Lossless = false, Effort = effort }));

        int worst = 0;
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                worst = Math.Max(worst, Math.Abs(source.GetPixel(x, y).G - back.GetPixel(x, y).G));
            }
        }

        Assert.True(worst < 8000, $"worst error {worst}");
    }

    [Fact]
    public void ALossySaveDoesNotApplyReaderLimitsToItsOwnDraft()
    {
        using Raster<Rgb8> source = Raster.Create<Rgb8>(66000, 16, new Rgb8(10, 200, 90));

        byte[] file = Save(source, new JxlWriterOptions { Lossless = false, Effort = 7, Distance = 3 });

        Assert.NotEmpty(file);
    }

    [Theory]
    [InlineData(7, 64)]
    [InlineData(64, 6)]
    public void HighEffortKeepsDetailInImagesUnder8Pixels(int width, int height)
    {
        using Raster<Rgb8> source = Raster.Create<Rgb8>(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte v = (byte)((x * 53) + (y * 97) + (x * y * 29));
                source.Row(y)[x] = new Rgb8(v, v, (byte)(255 - v));
            }
        }

        double seven = Psnr(source, Save(source, new JxlWriterOptions { Lossless = false, Effort = 7 }));
        double eight = Psnr(source, Save(source, new JxlWriterOptions { Lossless = false, Effort = 8 }));

        Assert.True(eight > seven - 3, $"effort 7 {seven:F1} dB, effort 8 {eight:F1} dB");
    }

    [Theory]
    [InlineData(7, float.PositiveInfinity)]
    [InlineData(8, float.PositiveInfinity)]
    [InlineData(7, float.NaN)]
    [InlineData(8, float.NaN)]
    public void ASampleThatIsNoNumberLeavesTheRestOfTheImage(int effort, float bad)
    {
        using Raster<RgbF32> source = Raster.Create<RgbF32>(8, 8, new RgbF32(0.5f, 0.5f, 0.5f));
        source.Metadata.ColorSpace = ColorSpaceHint.Linear;
        source.Row(1)[1] = new RgbF32(bad, 0.5f, 0.5f);

        using Raster<RgbF32> back = Raster.Load<RgbF32>(Save(source, new JxlWriterOptions { Lossless = false, Effort = effort }));

        RgbF32 far = back.GetPixel(7, 7);
        Assert.True(float.IsFinite(far.G) && far.G > 0.2f, $"{far}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALosslessAnimationKeepsTheColorOfTransparentPixels(bool floats)
    {
        if (floats)
        {
            AssertSecondFrameKept(new RgbaF32(0.3f, 0.6f, 0.9f, 0.7f), new RgbaF32(1, 0, 0, 1));
        }
        else
        {
            AssertSecondFrameKept(new Rgba8(255, 255, 255, 0), new Rgba8(255, 0, 0, 255));
        }
    }

    [Fact]
    public void ACmykAnimationCarriesNoInkProfileOnItsRgbSamples()
    {
        using Raster<Cmyk8> source = Raster.Create<Cmyk8>(16, 16, new Cmyk8(0, 0, 0, 0));
        source.Frames.Add(source.Frames[0]);
        source.Frames[1].Row(3)[3] = new Cmyk8(200, 0, 0, 0);
        source.Metadata.IccProfile = ColorProfile.Fogra39.ToIcc();

        using Raster back = Raster.Load(Save(source, new JxlWriterOptions { Lossless = true }));

        Assert.NotEqual(ColorModel.Cmyk, back.Metadata.GetColorProfile().Model);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALayerInAnotherColorSpaceIsConvertedToTheFirsts(bool lossless)
    {
        using Raster<Rgb8> bottom = Raster.Create<Rgb8>(32, 32, new Rgb8(10, 10, 10));
        using Raster<Rgb8> top = Raster.Create<Rgb8>(16, 16, new Rgb8(200, 40, 40));
        top.Metadata.IccProfile = ColorProfile.DisplayP3.ToIcc();
        using Raster<Rgb8> expected = top.ConvertColor<Rgb8>(ColorProfile.Srgb);
        using MemoryStream file = new();

        JxlImage.WriteLayers(file, 32, 32, [new JxlLayer(bottom.As<Rgb8>()), new JxlLayer(top.As<Rgb8>())], new JxlWriterOptions { Lossless = lossless });

        using Raster<Rgb8> back = Raster.Load<Rgb8>(file.ToArray());
        Assert.InRange(back.GetPixel(8, 8).R, expected.GetPixel(8, 8).R - 3, expected.GetPixel(8, 8).R + 3);
        Assert.InRange(back.GetPixel(8, 8).G, expected.GetPixel(8, 8).G - 3, expected.GetPixel(8, 8).G + 3);
    }

    [Theory]
    [InlineData(true, JxlLossyMode.Perceptual)]
    [InlineData(false, JxlLossyMode.Perceptual)]
    [InlineData(true, JxlLossyMode.Rgb)]
    [InlineData(false, JxlLossyMode.Rgb)]
    [InlineData(true, JxlLossyMode.Modular)]
    [InlineData(false, JxlLossyMode.Modular)]
    public void LossyNarrowRangeGrayHdrKeepsItsBlackAndWhite(bool pq, JxlLossyMode mode)
    {
        ColorCodePoints codes = (pq ? ColorCodePoints.Rec2100Pq : ColorCodePoints.Rec2100Hlg) with { FullRange = false };
        foreach ((byte stored, int expected) in new[] { ((byte)16, 0), ((byte)126, 128) })
        {
            using Raster<Gray8> source = Raster.Create<Gray8>(64, 64, new Gray8(stored));
            source.Metadata.CodePoints = codes;

            using Raster<Gray8> back = Raster.Load<Gray8>(Save(source, new JxlWriterOptions { Lossless = false, LossyMode = mode }));

            Assert.InRange((int)back.GetPixel(32, 32).L, Math.Max(0, expected - 3), expected + 3);

            // The same with alpha, which keeps its samples, and from a raster large enough to be written in bands.
            using Raster<GrayAlpha8> alpha = Raster.Create<GrayAlpha8>(600, 600, new GrayAlpha8(stored, 100));
            alpha.Metadata.CodePoints = codes;

            using Raster<RgbaF32> both = Raster.Load<RgbaF32>(Save(alpha, new JxlWriterOptions { Lossless = false, LossyMode = mode }));

            RgbaF32 pixel = both.GetPixel(300, 300);
            Assert.InRange(pixel.G * 255, expected - 3, expected + 3);
            Assert.InRange(pixel.A * 255, 97, 103);
        }
    }

    [Fact]
    public async Task LosslessNarrowRangeGrayKeepsItsSamplesAndRangeAsColor()
    {
        ColorCodePoints codes = ColorCodePoints.Rec2100Pq with { FullRange = false };
        JxlWriterOptions lossless = new() { Lossless = true };
        using Raster<Gray8> gray = Narrow(new Gray8(16), codes);
        Check(Save(gray, lossless), new Rgba16(16 * 257, 16 * 257, 16 * 257, 65535), codes);

        using MemoryStream later = new();
        await gray.SaveAsync(later, JxlFormat.Info, lossless, TestContext.Current.CancellationToken);
        Check(later.ToArray(), new Rgba16(16 * 257, 16 * 257, 16 * 257, 65535), codes);

        using Raster<GrayAlpha16> alpha = Narrow(new GrayAlpha16(30000, 20000), codes);
        Check(Save(alpha, lossless), new Rgba16(30000, 30000, 30000, 20000), codes);

        // Large enough to be written in bands.
        using Raster<Gray8> large = Raster.Create<Gray8>(600, 600, new Gray8(126));
        large.Metadata.CodePoints = codes;
        Check(Save(large, lossless), new Rgba16(126 * 257, 126 * 257, 126 * 257, 65535), codes);

        using Raster<Gray8> animation = Narrow(new Gray8(40), codes);
        animation.Frames.Add(animation.Frames[0]).Row(3)[3] = new Gray8(200);
        using Raster frames = Raster.Load(Save(animation, lossless));
        Assert.Equal(2, frames.FrameCount);
        Assert.Equal(ColorModel.Rgb, frames.Metadata.GetColorProfile().Model);
        Assert.True(frames.Metadata.GetColorProfile().IsNarrowRange);
        using Raster<Rgb8> second = frames.As<Rgb8>();
        Assert.Equal(new Rgb8(40, 40, 40), second.GetPixel(2, 2));

        using Raster<Gray8> bottom = Narrow(new Gray8(16), codes);
        using Raster<Gray8> top = Narrow(new Gray8(235), codes);
        using MemoryStream layered = new();
        JxlImage.WriteLayers(layered, 32, 32, [new JxlLayer(bottom.As<Gray8>()), new JxlLayer(top.As<Gray8>())], lossless);
        Check(layered.ToArray(), new Rgba16(235 * 257, 235 * 257, 235 * 257, 65535), codes);

        static Raster<TPixel> Narrow<TPixel>(TPixel color, ColorCodePoints codes)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            Raster<TPixel> raster = Raster.Create(32, 32, color);
            raster.Metadata.CodePoints = codes;
            return raster;
        }

        // The samples as they went in, under a profile that says they are narrow range.
        static void Check(byte[] file, Rgba16 expected, ColorCodePoints codes)
        {
            using Raster back = Raster.Load(file);
            ColorProfile profile = back.Metadata.GetColorProfile();
            Assert.Equal(ColorModel.Rgb, profile.Model);
            Assert.True(profile.IsNarrowRange);
            Assert.Equal(ColorProfile.FromCodePoints(codes)!.Transfer, profile.Transfer);
            using Raster<Rgba16> pixels = back.As<Rgba16>();
            Assert.Equal(expected, pixels.GetPixel(8, 8));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LossyGrayHdrKeepsItsHighlights(bool pq)
    {
        using Raster<Gray16> source = Raster.Create<Gray16>(64, 64, new Gray16(49000));
        source.Metadata.CodePoints = pq ? ColorCodePoints.Rec2100Pq : ColorCodePoints.Rec2100Hlg;

        using Raster<Gray16> back = Raster.Load<Gray16>(Save(source, new JxlWriterOptions { Lossless = false }));

        Assert.InRange(back.GetPixel(32, 32).L, 48000, 50000);
    }

    [Fact]
    public void AGrayRasterWithAnInkProfileIsSavedAsGray()
    {
        using Raster<Gray8> source = Raster.Create<Gray8>(128, 128, new Gray8(90));
        source.Metadata.IccProfile = ColorProfile.Fogra39.ToIcc();

        using Raster back = Raster.Load(Save(source, new JxlWriterOptions { Lossless = false }));

        Assert.Equal(Gray8.Layout, back.Layout);
        Assert.InRange(((Raster<Gray8>)back).GetPixel(5, 5).L, 87, 93);
    }

    private static void AssertSecondFrameKept<TPixel>(TPixel background, TPixel mark)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using Raster<TPixel> source = Raster.Create<TPixel>(16, 16, background);
        source.Frames.Add(source.Frames[0]);
        source.Frames[1].Row(2)[2] = mark;
        source.Frames[1].Row(5)[5] = mark;

        using Raster<TPixel> back = Raster.Load<TPixel>(Save(source, new JxlWriterOptions { Lossless = true }));

        for (int y = 0; y < 16; y++)
        {
            Assert.Equal(source.Frames[1].Row(y).ToArray(), back.Frames[1].Row(y).ToArray());
        }
    }

    // Antialiased gray strokes on white, the same shapes many times over, so they are coded once and placed.
    // White glyphs on black, each with two dots of one dim shade: the patches' reference then holds a color that a palette
    // could take as one of its implicit ones.
    private static Raster<Rgb16> Text()
    {
        Raster<Rgb16> image = Raster.Create<Rgb16>(256, 192, new Rgb16(0, 0, 0));
        for (int top = 8; top + 12 < 192; top += 20)
        {
            for (int left = 8; left + 8 < 256; left += 12)
            {
                for (int y = 0; y < 11; y++)
                {
                    Span<Rgb16> row = image.Row(top + y);
                    for (int x = 0; x < 7; x++)
                    {
                        ushort v = x is 1 or 2 || y is 0 or 5 ? (ushort)65535 : x is 0 or 3 && y is 2 ? (ushort)16896 : (ushort)0;
                        row[left + x] = new Rgb16(v, v, v);
                    }
                }
            }
        }

        return image;
    }

    private static double Psnr(Raster<Rgb8> source, byte[] file)
    {
        using Raster<Rgb8> back = Raster.Load<Rgb8>(file);
        return Raster.Compare(source, back).Overall.Psnr;
    }

    private static Raster<GrayF32> Ramp(int width, int height, float scale)
    {
        Raster<GrayF32> ramp = Raster.Create<GrayF32>(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                ramp.Row(y)[x] = new GrayF32(scale * (x + y) / (width + height));
            }
        }

        return ramp;
    }

    private static JxlExtraChannelImage Extra(Raster<GrayF32> samples, int bits, int exponent, int subsampling)
        => new(new JxlExtraChannel { Kind = JxlExtraChannelKind.Depth, BitsPerSample = bits, ExponentBits = exponent, Subsampling = subsampling }, samples);

    // The file's extra channel at the given index, against the samples at their stored size.
    private static void AssertExtra(Raster<GrayF32> samples, byte[] file, int index, float tolerance)
    {
        using Raster<GrayF32> back = JxlImage.ReadExtraChannel(new MemoryStream(file), index);
        int step = back.Width / samples.Width;
        for (int y = 0; y < samples.Height; y++)
        {
            for (int x = 0; x < samples.Width; x++)
            {
                float expected = samples.GetPixel(x, y).L;
                float actual = back.GetPixel(x * step, y * step).L;
                Assert.True(Math.Abs(expected - actual) <= (step > 1 ? 0.05f : tolerance), $"({x}, {y}): {expected} came back {actual}");
            }
        }
    }

    private static byte[] Save(Raster raster, JxlWriterOptions options)
    {
        using MemoryStream stream = new();
        raster.Save(stream, JxlFormat.Info, options);
        return stream.ToArray();
    }

    // Sixteen bytes, used by this class alone.
    private readonly record struct Kept(long A, long B);
}
