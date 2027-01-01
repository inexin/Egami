using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Jxl;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jxl;

/// <summary>
/// JPEG XL extras round 2, stage A: the lossy modes without XYB. <see cref="JxlLossyMode.Rgb"/> writes VarDCT in the raster's
/// own color space and <see cref="JxlLossyMode.Modular"/> lossy Modular (squeeze), both keeping the original colors, gray, ink
/// and alpha; <see cref="JxlLossyMode.Perceptual"/> stays the default and writes what it wrote before. djxl's and jxl-oxide's
/// decodes of these files, and the sizes against cjxl, are checked in egami-compare (JxlNonXybGateTests).
/// </summary>
public class JxlLossyModeTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images");

    [Theory]
    [InlineData(JxlLossyMode.Rgb, 1, 40)]
    [InlineData(JxlLossyMode.Rgb, 4, 31)]
    [InlineData(JxlLossyMode.Modular, 1, 37)]
    [InlineData(JxlLossyMode.Modular, 4, 30)]
    public void ColorsComeBackCloseWithoutXyb(JxlLossyMode mode, float distance, double minimum)
    {
        using Raster<Rgb8> source = Raster.Load<Rgb8>(Path.Combine(Images, "ops", "duck.png"));
        byte[] file = Save(source, new JxlWriterOptions { Lossless = false, LossyMode = mode, Distance = distance });
        byte[] lossless = Save(source, new JxlWriterOptions { Lossless = true });
        using Raster<Rgb8> back = Raster.Load<Rgb8>(file);
        Assert.False(((JxlDetails)back.Metadata.FormatDetails!).IsXybEncoded);
        double psnr = Psnr(source, back, 3);
        Assert.True(psnr > minimum, $"PSNR {psnr:F2} dB");
        Assert.True(file.Length * 3 < lossless.Length * 2, $"{file.Length} bytes, lossless {lossless.Length}");
    }

    [Theory]
    [InlineData(JxlLossyMode.Rgb)]
    [InlineData(JxlLossyMode.Modular)]
    public void SmallerDistancesGiveBiggerCloserFiles(JxlLossyMode mode)
    {
        using Raster<Rgb8> source = Raster.Load<Rgb8>(Path.Combine(Images, "ops", "duck.png"));
        double last = 0;
        long size = long.MaxValue;
        foreach (float d in new[] { 0.25f, 1, 4 })
        {
            byte[] file = Save(source, new JxlWriterOptions { Lossless = false, LossyMode = mode, Distance = d });
            using Raster<Rgb8> back = Raster.Load<Rgb8>(file);
            double psnr = Psnr(source, back, 3);
            Assert.True(file.Length < size, $"d{d}: {file.Length} bytes");
            Assert.True(last == 0 || psnr < last, $"d{d}: {psnr:F2} dB");
            (last, size) = (psnr, file.Length);
        }
    }

    [Theory]
    [InlineData(JxlLossyMode.Rgb)]
    [InlineData(JxlLossyMode.Modular)]
    public void SixteenBitsStaySixteenBitsAndClose(JxlLossyMode mode)
    {
        using Raster<Rgb16> source = Raster.Load<Rgb16>(Path.Combine(Images, "filters", "duck16.png"));
        byte[] file = Save(source, new JxlWriterOptions { Lossless = false, LossyMode = mode, Distance = 0.25f });
        Assert.Equal(PixelChannelType.Unorm16, Raster.Probe(file).Layout.ChannelType);
        using Raster<Rgb16> back = Raster.Load<Rgb16>(file);
        double psnr = Psnr(source, back, 3);
        Assert.True(psnr > 45, $"PSNR {psnr:F2} dB");
    }

    [Theory]
    [InlineData(JxlLossyMode.Rgb)]
    [InlineData(JxlLossyMode.Modular)]
    public void GrayStaysGray(JxlLossyMode mode)
    {
        using Raster<Rgb16> color = Raster.Load<Rgb16>(Path.Combine(Images, "filters", "duck16.png"));
        using Raster<Gray16> source = color.As<Gray16>();
        byte[] file = Save(source, new JxlWriterOptions { Lossless = false, LossyMode = mode });
        Assert.Equal(PixelChannelOrder.Gray, Raster.Probe(file).Layout.ChannelOrder);
        using Raster<Gray16> back = Raster.Load<Gray16>(file);
        double psnr = Psnr(source, back, 1);
        Assert.True(psnr > 38, $"PSNR {psnr:F2} dB");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RgbPixelsUnderACmykProfileAreWrittenAsSrgbWithoutXyb(bool asLayer)
    {
        using Raster<Rgb8> source = Raster.Create<Rgb8>(64, 64, new Rgb8(105, 105, 105));
        source.Metadata.IccProfile = ColorProfile.Fogra39.ToIcc();
        JxlWriterOptions options = new() { Lossless = false, LossyMode = JxlLossyMode.Rgb };
        byte[] file;
        if (asLayer)
        {
            using Raster<Cmyk8> first = Raster.Create<Cmyk8>(64, 64, new Cmyk8(0, 0, 0, 0));
            first.Metadata.IccProfile = source.Metadata.IccProfile;
            using MemoryStream output = new();

            // An RGB file type, so the CMYK first layer is written by the plain formula.
            JxlImage.WriteLayers(output, 64, 64, [new JxlLayer(first.As<Rgb8>()), new JxlLayer(source.As<Rgb8>())], options);
            file = output.ToArray();
        }
        else
        {
            file = Save(source, options);
        }

        using Raster back = Raster.Load(file);

        Assert.NotEqual(ColorModel.Cmyk, back.Metadata.GetColorProfile().Model);
        using Raster<Rgb8> rgb = back.As<Rgb8>();
        Assert.InRange((int)rgb.GetPixel(32, 32).G, 102, 108);
    }

    [Theory]
    [InlineData(JxlLossyMode.Rgb, float.NaN)]
    [InlineData(JxlLossyMode.Rgb, float.PositiveInfinity)]
    public void ASampleThatIsNotFiniteSpoilsOnlyItsPixelWithoutXyb(JxlLossyMode mode, float value)
    {
        using Raster<RgbF32> color = Raster.Create<RgbF32>(64, 64, new RgbF32(0.5f, 0.5f, 0.5f));
        using Raster<GrayF32> gray = Raster.Create<GrayF32>(64, 64, new GrayF32(0.5f));
        color.Row(1)[1] = new RgbF32(value, 0.5f, 0.5f);
        gray.Row(1)[1] = new GrayF32(value);

        foreach (Raster source in new Raster[] { color, gray })
        {
            using MemoryStream output = new();
            source.Save(output, JxlFormat.Info, new JxlWriterOptions { Lossless = false, LossyMode = mode });
            using Raster<RgbF32> back = Raster.Load<RgbF32>(output.ToArray());
            Assert.InRange(back.GetPixel(40, 40).G, 0.4f, 0.6f);
            Assert.InRange(back.GetPixel(4, 4).G, 0.4f, 0.6f);
        }
    }

    [Theory]
    [InlineData(JxlLossyMode.Rgb)]
    [InlineData(JxlLossyMode.Modular)]
    [InlineData(JxlLossyMode.Perceptual)]
    public void CmykKeepsItsInksAndProfile(JxlLossyMode mode)
    {
        using Raster<Cmyk8> source = Raster.Create<Cmyk8>(96, 64);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                source.Row(y)[x] = new Cmyk8((byte)(x * 2), (byte)(y * 3), 40, (byte)(x < 48 ? 0 : 200));
            }
        }

        byte[] icc = ColorProfile.Fogra39.ToIcc();
        source.Metadata.IccProfile = icc;
        using Raster loaded = Raster.Load(new MemoryStream(Save(source, new JxlWriterOptions { Lossless = false, LossyMode = mode })));
        Assert.Equal(Cmyk8.Layout, loaded.Layout);
        Assert.Equal(icc, loaded.Metadata.IccProfile);
        Raster<Cmyk8> back = (Raster<Cmyk8>)loaded;
        int worst = 0;
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                (Cmyk8 a, Cmyk8 b) = (source.Row(y)[x], back.Row(y)[x]);
                worst = Math.Max(worst, Math.Max(Math.Max(Math.Abs(a.C - b.C), Math.Abs(a.M - b.M)), Math.Max(Math.Abs(a.Y - b.Y), Math.Abs(a.K - b.K))));
            }
        }

        Assert.InRange(worst, 0, 12);
    }

    [Theory]
    [InlineData(96, false, false, false)]
    [InlineData(96, true, false, false)]
    [InlineData(96, false, true, false)]
    [InlineData(96, false, false, true)]
    [InlineData(2200, false, false, false)]
    public void APerceptualCmykSaveKeepsTheInks(int width, bool progressive, bool animated, bool stripped)
    {
        using Raster<Cmyk8> source = Inks(width);
        if (animated)
        {
            using Raster<Cmyk8> second = Inks(width);
            source.Frames.Add(second.Frames[0]);
        }

        using Raster loaded = Raster.Load(new MemoryStream(Save(source, new JxlWriterOptions { Progressive = progressive, StripMetadata = stripped })));
        Assert.Equal(source.Frames.Count, loaded.FrameCount);
        Raster<Cmyk8> back = Assert.IsType<Raster<Cmyk8>>(loaded);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                (Cmyk8 a, Cmyk8 b) = (source.Row(y)[x], back.Row(y)[x]);
                Assert.InRange(b.C - a.C, -16, 16);
                Assert.InRange(b.M - a.M, -16, 16);
                Assert.InRange(b.Y - a.Y, -16, 16);
                Assert.InRange(b.K - a.K, -16, 16);
            }
        }
    }

    // RGB pixels converted from CMYK keep no CMYK color tag, lossy or lossless.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CmykLayersLoadAsTheRgbTheyAreWrittenAs(bool lossless)
    {
        using Raster<Cmyk8> source = Inks(96);
        using Raster<Rgb8> expected = source.As<Rgb8>();
        using MemoryStream file = new();
        JxlImage.WriteLayers(file, source.Width, source.Height, [new JxlLayer(source.As<Cmyk8>())], new JxlWriterOptions { Lossless = lossless });

        using Raster loaded = Raster.Load(new MemoryStream(file.ToArray()));
        Assert.True(loaded.Metadata.IccProfile.IsEmpty);
        using Raster<Rgb8> back = loaded.As<Rgb8>();
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                (Rgb8 a, Rgb8 b) = (expected.Row(y)[x], back.Row(y)[x]);
                Assert.InRange(b.R - a.R, -24, 24);
                Assert.InRange(b.G - a.G, -24, 24);
                Assert.InRange(b.B - a.B, -24, 24);
            }
        }
    }

    private static Raster<Cmyk8> Inks(int width)
    {
        Raster<Cmyk8> source = Raster.Create<Cmyk8>(width, 64);
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                source.Row(y)[x] = new Cmyk8((byte)(x * 192 / width), (byte)(y * 3), 40, (byte)(x < width / 2 ? 0 : 200));
            }
        }

        source.Metadata.IccProfile = ColorProfile.Fogra39.ToIcc();
        return source;
    }

    [Theory]
    [InlineData(JxlLossyMode.Rgb)]
    [InlineData(JxlLossyMode.Modular)]
    public void AlphaComesBack(JxlLossyMode mode)
    {
        using Raster<Rgb8> color = Raster.Load<Rgb8>(Path.Combine(Images, "ops", "duck.png"));
        using Raster<Rgba8> source = color.As<Rgba8>();
        for (int y = 0; y < source.Height; y++)
        {
            Span<Rgba8> row = source.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                row[x].A = (byte)(x * 255 / (row.Length - 1));
            }
        }

        using Raster<Rgba8> back = Raster.Load<Rgba8>(Save(source, new JxlWriterOptions { Lossless = false, LossyMode = mode }));
        int worst = 0;
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                worst = Math.Max(worst, Math.Abs(source.Row(y)[x].A - back.Row(y)[x].A));
            }
        }

        Assert.InRange(worst, 0, 4);
    }

    [Fact]
    public void AnIccProfileIsKeptAsItIs()
    {
        using Raster<Rgb8> source = Raster.Load<Rgb8>(Path.Combine(Images, "ops", "duck.png"));
        byte[] icc = ColorProfile.AdobeRgb.ToIcc();
        source.Metadata.IccProfile = icc;
        using Raster<Rgb8> back = Raster.Load<Rgb8>(Save(source, new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Rgb }));
        Assert.True(back.Metadata.GetColorProfile().IsEquivalentTo(ColorProfile.AdobeRgb));
        Assert.True(Psnr(source, back, 3) > 40);
    }

    [Fact]
    public void PerceptualIsTheDefaultAndUnchanged()
    {
        using Raster<Rgb8> source = Raster.Load<Rgb8>(Path.Combine(Images, "ops", "duck.png"));
        Assert.Equal(JxlLossyMode.Perceptual, new JxlWriterOptions().LossyMode);
        byte[] plain = Save(source, new JxlWriterOptions { Lossless = false });
        byte[] named = Save(source, new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Perceptual });
        Assert.Equal(plain, named);
        using Raster<Rgb8> back = Raster.Load<Rgb8>(plain);
        Assert.True(((JxlDetails)back.Metadata.FormatDetails!).IsXybEncoded);
    }

    [Fact]
    public void LosslessIgnoresTheMode()
    {
        using Raster<Rgb8> source = Raster.Load<Rgb8>(Path.Combine(Images, "ops", "duck.png"));
        Assert.Equal(Save(source, new JxlWriterOptions { Lossless = true }), Save(source, new JxlWriterOptions { Lossless = true, LossyMode = JxlLossyMode.Rgb }));
    }

    [Fact]
    public void WhatTheModesDoNotWriteIsRefused()
    {
        using Raster<Rgb8> source = Raster.Load<Rgb8>(Path.Combine(Images, "ops", "duck.png"));
        using Raster<RgbF32> floats = source.As<RgbF32>();
        Assert.Throws<NotSupportedException>(() => Save(source, new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Rgb, Progressive = true }));
        Assert.Throws<NotSupportedException>(() => Save(floats, new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Modular }));
        using Raster<Rgba8> animation = Raster.Load<Rgba8>(Path.Combine(Images, "apng", "sprite-over-none.png"));
        Assert.True(animation.FrameCount > 1);
        Assert.Throws<NotSupportedException>(() => Save(animation, new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Rgb }));
        Assert.Throws<NotSupportedException>(() => Save(animation, new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Modular }));
    }

    [Fact]
    public void FloatsAreWrittenInRgbMode()
    {
        using Raster<Rgb8> source = Raster.Load<Rgb8>(Path.Combine(Images, "ops", "duck.png"));
        using Raster<RgbF32> floats = source.As<RgbF32>();
        byte[] file = Save(floats, new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Rgb });
        using Raster<Rgb8> back = Raster.Load<Rgb8>(file);
        Assert.True(Psnr(source, back, 3) > 40);
    }

    private static byte[] Save<T>(Raster<T> raster, JxlWriterOptions options)
        where T : unmanaged, IPixelType<T>
    {
        using MemoryStream file = new();
        raster.Save(file, JxlFormat.Info, options);
        return file.ToArray();
    }

    private static double Psnr<T>(Raster<T> a, Raster<T> b, int channels)
        where T : unmanaged, IPixelType<T>
    {
        using Raster<RgbaF32> x = a.As<RgbaF32>();
        using Raster<RgbaF32> y = b.As<RgbaF32>();
        double se = 0;
        long n = 0;
        for (int row = 0; row < x.Height; row++)
        {
            ReadOnlySpan<RgbaF32> p = x.Row(row), q = y.Row(row);
            for (int i = 0; i < p.Length; i++)
            {
                double dr = p[i].R - q[i].R, dg = p[i].G - q[i].G, db = p[i].B - q[i].B;
                se += channels == 1 ? dr * dr : (dr * dr) + (dg * dg) + (db * db);
                n += channels;
            }
        }

        return 10 * Math.Log10(n / se);
    }
}
