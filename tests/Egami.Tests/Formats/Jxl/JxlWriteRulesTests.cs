using Egami.Colors;
using Egami.Formats.Jxl;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jxl;

/// <summary>What JPEG XL files say about their colors, channels and coding.</summary>
public class JxlWriteRulesTests
{
    [Theory]
    [InlineData(600_000_000, 0)]
    [InlineData(-600_000_000, 0)]
    [InlineData(0, 536_880_256)]
    [InlineData(0, int.MinValue)]
    public void ALayerTooFarOutIsRefusedByName(int x, int y)
    {
        using JxlLayer layer = new(Raster.Create<Rgb8>(4, 4), x, y);
        ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(() => JxlImage.WriteLayers(Stream.Null, 16, 16, [layer]));
        Assert.Equal("layers", thrown.ParamName);
    }

    [Fact]
    public void TheFarthestLayerPositionsAreWritten()
    {
        using JxlLayer near = new(Raster.Create<Rgb8>(4, 4));
        using JxlLayer far = new(Raster.Create<Rgb8>(4, 4), 536_880_255, -536_880_256);
        using MemoryStream file = new();
        JxlImage.WriteLayers(file, 16, 16, [near, far]);
        file.Position = 0;
        IReadOnlyList<JxlLayer> read = JxlImage.ReadLayers(file);
        Assert.Equal((536_880_255, -536_880_256), (read[1].X, read[1].Y));
        foreach (JxlLayer layer in read)
        {
            layer.Dispose();
        }
    }

    [Fact]
    public void ASubsampledChannelKeepsSamplesInEveryGroup()
    {
        using Raster<Gray8> image = Raster.Create<Gray8>(40000, 8);
        using Raster<GrayF32> extra = Raster.Create<GrayF32>(10000, 2, new GrayF32(0.5f));
        JxlWriterOptions options = new()
        {
            Lossless = false,
            LossyMode = JxlLossyMode.Modular,
            Effort = 2,
            ExtraChannels = [new JxlExtraChannelImage(new JxlExtraChannel { Kind = JxlExtraChannelKind.Depth, BitsPerSample = 8, Subsampling = 2 }, extra)],
        };
        byte[] file = Save(image, options);
        using Raster back = Raster.Load(new MemoryStream(file));
        Assert.Equal((40000, 8), (back.Width, back.Height));
    }

    [Fact]
    public void AWideExtraChannelLeavesTheColorSqueezeAlone()
    {
        using Raster<Rgb8> image = Photo(256, 256);
        using Raster<GrayF32> depth = Raster.Create<GrayF32>(256, 256, new GrayF32(1.5f));
        JxlWriterOptions plain = new() { Lossless = false, LossyMode = JxlLossyMode.Modular, Effort = 3 };
        JxlWriterOptions wide = new()
        {
            Lossless = false,
            LossyMode = JxlLossyMode.Modular,
            Effort = 3,
            ExtraChannels = [new JxlExtraChannelImage(new JxlExtraChannel { Kind = JxlExtraChannelKind.Depth, BitsPerSample = 32, ExponentBits = 8 }, depth)],
        };

        int without = Save(image, plain).Length;
        byte[] file = Save(image, wide);

        // A flat channel costs little: the color is coded as it is without one.
        Assert.InRange(file.Length, without, without + (without / 50) + 1500);
    }

    [Fact]
    public void LossyModularContextsAreSplitOnTheSamplesAsCoded()
    {
        // Noisy and flat squares, so that the tree has something to split on.
        using Raster<Rgb8> image = Raster.Create<Rgb8>(512, 512);
        Random random = new(11);
        for (int y = 0; y < 512; y++)
        {
            for (int x = 0; x < 512; x++)
            {
                int n = random.Next((((x / 64) + (y / 64)) & 1) == 0 ? 100 : 2);
                image.Row(y)[x] = new Rgb8((byte)((x * 120 / 512) + n), (byte)((y * 120 / 512) + n), (byte)(((x + y) * 60 / 512) + n));
            }
        }

        int length = Save(image, new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Modular, Effort = 9, Distance = 2 }).Length;
        Assert.InRange(length, 1, 52_430);
    }

    [Fact]
    public void LossyModularLayersAreRefused()
    {
        using Raster<Rgb8> image = Photo(32, 32);
        JxlWriterOptions options = new() { Lossless = false, LossyMode = JxlLossyMode.Modular };
        using MemoryStream stream = new();

        Assert.Throws<NotSupportedException>(() => JxlImage.WriteLayers(stream, 32, 32, [new JxlLayer(image)], options));
        Assert.Equal(0, stream.Length);
    }

    [Theory]
    [InlineData(true, false, 256, true)]
    [InlineData(true, false, 257, false)]
    [InlineData(false, false, 257, false)]
    [InlineData(true, true, 255, true)]
    [InlineData(true, true, 256, false)]
    [InlineData(false, true, 256, false)]
    public void AFileHoldsAtMost256ExtraChannels(bool lossless, bool alpha, int count, bool saves)
    {
        using Raster<Rgba8> image = Raster.Create<Rgba8>(8, 8, new Rgba8(10, 20, 30, alpha ? (byte)128 : (byte)255));
        using Raster<GrayF32> samples = Raster.Create<GrayF32>(8, 8, new GrayF32(0.5f));
        JxlExtraChannel depth = new() { Kind = JxlExtraChannelKind.Depth, BitsPerSample = 8 };
        JxlWriterOptions options = new()
        {
            Lossless = lossless,
            Effort = 2,
            ExtraChannels = [.. Enumerable.Range(0, count).Select(_ => new JxlExtraChannelImage(depth, samples))],
        };

        if (saves)
        {
            using Raster back = Raster.Load(new MemoryStream(Save(image, options)));
            Assert.Equal((8, 8), (back.Width, back.Height));
        }
        else
        {
            Assert.Throws<ArgumentException>(() => Save(image, options));
        }
    }

    [Fact]
    public void ManyChannelPalettesStayWithinWhatAHeaderCounts()
    {
        const int Channels = 300;
        List<JxlChannel> channels = [];
        Random random = new(3);
        for (int c = 0; c < Channels; c++)
        {
            // Few values in each channel, too many combinations of them for one palette of all.
            JxlChannel channel = new(64, 64, 0, 0);
            for (int i = 0; i < channel.Data.Length; i++)
            {
                channel.Data[i] = random.Next(16) * 4000;
            }

            channels.Add(channel);
        }

        (JxlEncodeImage[] streams, _) = JxlModularEncoder.PrepareExtraChannels(channels, [.. Enumerable.Repeat(16, Channels)], 16, new float[Channels], 5, 64, 64, 1);

        Assert.InRange(streams.Max(s => s.Transforms.Count), 2, 272);
    }

    [Fact]
    public void ChannelPalettesAreKeptAtTheHighEffortsToo()
    {
        using Raster<Gray16> image = Raster.Create<Gray16>(128, 128);
        Random random = new(5);
        for (int y = 0; y < image.Height; y++)
        {
            foreach (ref Gray16 p in image.Row(y))
            {
                p = new Gray16((ushort)(random.Next(16) * 257 * 16));
            }
        }

        int seven = Save(image, new JxlWriterOptions { Lossless = true, Effort = 7 }).Length;
        int eight = Save(image, new JxlWriterOptions { Lossless = true, Effort = 8 }).Length;

        Assert.InRange(eight, 1, seven + (seven / 20));
    }

    [Fact]
    public void AFloatAnimationKeepsAlphaJustOffOpaque()
    {
        using Raster<RgbaF32> image = Raster.Create<RgbaF32>(8, 8, new RgbaF32(0.25f, 0.5f, 0.75f, 1));
        image.Frames.Add(image.Frames[0]);
        image.Frames[1].Row(3)[3] = new RgbaF32(0.25f, 0.5f, 0.75f, 0.999999f);
        using Raster<RgbaF32> back = Raster.Load<RgbaF32>(new MemoryStream(Save(image, new JxlWriterOptions { Lossless = true })));
        Assert.Equal(0.999999f, back.Frames[1].Row(3)[3].A);
    }

    [Fact]
    public void ACmykLayerIsConvertedToTheFilesSpace()
    {
        using Raster<Rgb8> bottom = Raster.Create<Rgb8>(8, 8);
        bottom.Metadata.IccProfile = ColorProfile.DisplayP3.ToIcc();
        using Raster<Cmyk8> top = Raster.Create<Cmyk8>(8, 8, new Cmyk8(0, 255, 255, 0));
        top.Metadata.IccProfile = ColorProfile.Fogra39.ToIcc();
        using JxlLayer first = new(bottom.As<Rgb8>());
        first.Raster.Metadata.IccProfile = bottom.Metadata.IccProfile;
        using JxlLayer second = new(top.As<Cmyk8>());
        second.Raster.Metadata.IccProfile = top.Metadata.IccProfile;
        using MemoryStream file = new();
        JxlImage.WriteLayers(file, 8, 8, [first, second]);
        file.Position = 0;
        using Raster<Rgb8> back = Raster.Load<Rgb8>(file);

        // sRGB's red, in Display P3.
        Rgb8 p = back.Row(4)[4];
        Assert.InRange(p.R, 232, 236);
        Assert.InRange(p.G, 49, 53);
        Assert.InRange(p.B, 33, 37);
    }

    [Theory]
    [InlineData(JxlLossyMode.Perceptual)]
    [InlineData(JxlLossyMode.Rgb)]
    public void StrippedLossyCmykKeepsItsProfile(JxlLossyMode mode)
    {
        using Raster<Cmyk8> image = Raster.Create<Cmyk8>(32, 32, new Cmyk8(0, 255, 255, 0));
        image.Metadata.IccProfile = ColorProfile.Fogra39.ToIcc();
        byte[] file = Save(image, new JxlWriterOptions { Lossless = false, LossyMode = mode, StripMetadata = true });
        using Raster back = Raster.Load(new MemoryStream(file));
        Assert.Equal(Cmyk8.Layout, back.Layout);
        Assert.Equal(ColorModel.Cmyk, back.Metadata.GetColorProfile().Model);
        Cmyk8 p = ((Raster<Cmyk8>)back).Row(16)[16];
        Assert.True(p.C < 16 && p.M > 240 && p.Y > 240 && p.K < 16, $"{p}");
    }

    [Fact]
    public void AGrayCurveWithoutAnEnumeratedFormIsAGrayProfile()
    {
        using Raster<Gray8> image = Raster.Create<Gray8>(16, 16, new Gray8(90));
        image.Metadata.ColorSpace = ColorSpaceHint.Gamma;
        image.Metadata.Gamma = 0.8;
        using Raster back = Raster.Load(new MemoryStream(Save(image, new JxlWriterOptions { Lossless = true })));
        Assert.Equal(Gray8.Layout, back.Layout);
        Assert.Equal(ColorModel.Gray, back.Metadata.GetColorProfile().Model);
        Assert.Equal(new Gray8(90), ((Raster<Gray8>)back).Row(3)[3]);
    }

    [Fact]
    public void ALargeOpaqueLossyImageHasNoAlphaChannel()
    {
        using Raster<Rgba8> image = Raster.Create<Rgba8>(1024, 768, new Rgba8(100, 120, 140, 255));
        using Raster back = Raster.Load(new MemoryStream(Save(image, new JxlWriterOptions { Lossless = false, Effort = 3 })));
        Assert.Equal(Rgb8.Layout, back.Layout);
    }

    [Fact]
    public void AVarDctFileWithoutXybIsSavedLossyAgain()
    {
        using Raster<Rgb8> image = Photo(64, 64);
        byte[] first = Save(image, new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Rgb });
        using Raster loaded = Raster.Load(new MemoryStream(first));
        using Raster again = Raster.Load(new MemoryStream(Save(loaded, new JxlWriterOptions())));
        Assert.True(((JxlDetails)again.Metadata.FormatDetails!).IsXybEncoded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InfiniteHighlightsAreSavedBright(bool pq)
    {
        using Raster<RgbaF32> image = Raster.Create<RgbaF32>(16, 16, new RgbaF32(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity, 1));
        if (pq)
        {
            image.Metadata.CodePoints = ColorCodePoints.Rec2100Pq;
        }
        else
        {
            image.Metadata.IccProfile = ColorProfile.Create(ColorPrimaries.DisplayP3, TransferFunction.Linear).ToIcc();
        }

        using Raster<RgbaF32> back = Raster.Load<RgbaF32>(new MemoryStream(Save(image, new JxlWriterOptions { Lossless = false })));

        Assert.True(back.Row(8)[8].G >= 0.9f, $"{back.Row(8)[8]}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InfinitePremultipliedHighlightsAreSavedBright(bool pq)
    {
        using Raster<PremulRgbaF32> image = Raster.Create<PremulRgbaF32>(16, 16, new PremulRgbaF32(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity, 0.3f));
        if (pq)
        {
            image.Metadata.CodePoints = ColorCodePoints.Rec2100Pq;
        }
        else
        {
            image.Metadata.IccProfile = ColorProfile.Create(ColorPrimaries.DisplayP3, TransferFunction.Linear).ToIcc();
        }

        using Raster<RgbaF32> back = Raster.Load<RgbaF32>(new MemoryStream(Save(image, new JxlWriterOptions { Lossless = false })));

        Assert.True(back.Row(8)[8].G >= 0.9f, $"{back.Row(8)[8]}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AStrippedPqProfileIsStillNamedPq(bool lossless)
    {
        using Raster<Rgb16> image = Raster.Create<Rgb16>(32, 32, new Rgb16(36000, 36000, 36000));
        image.Metadata.IccProfile = ColorProfile.Rec2100Pq.ToIcc();
        using Raster<Rgb16> back = Raster.Load<Rgb16>(new MemoryStream(Save(image, new JxlWriterOptions { Lossless = lossless, StripMetadata = true })));
        Assert.True(back.Metadata.GetColorProfile().IsEquivalentTo(ColorProfile.Rec2100Pq));
        Assert.InRange(back.Row(16)[16].G, 35000, 37000);
    }

    [Theory]
    [InlineData(true, null, 10000)]
    [InlineData(true, 1200.0, 1200)]
    [InlineData(false, null, 1000)]
    [InlineData(true, 1e-9, 10000)]
    public void ALosslessHdrFileNamesItsPeak(bool pq, double? light, double expected)
    {
        using Raster<Rgb16> image = Raster.Create<Rgb16>(16, 16, new Rgb16(36000, 36000, 36000));
        image.Metadata.CodePoints = pq ? ColorCodePoints.Rec2100Pq : ColorCodePoints.Rec2100Hlg;
        if (light is double level)
        {
            image.Metadata.Hdr = new HdrMetadata { MaxContentLightLevel = level };
        }

        using Raster back = Raster.Load(new MemoryStream(Save(image, new JxlWriterOptions { Lossless = true })));

        Assert.Equal(expected, back.Metadata.Hdr!.MaxContentLightLevel);
    }

    [Theory]
    [InlineData(true, 10000)]
    [InlineData(false, 1000)]
    public void ALossyModularHdrFileNamesItsPeak(bool pq, double expected)
    {
        using Raster<Rgb16> image = Raster.Create<Rgb16>(16, 16, new Rgb16(36000, 36000, 36000));
        image.Metadata.CodePoints = pq ? ColorCodePoints.Rec2100Pq : ColorCodePoints.Rec2100Hlg;

        using Raster back = Raster.Load(new MemoryStream(Save(image, new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Modular })));

        Assert.Equal(expected, back.Metadata.Hdr!.MaxContentLightLevel);
    }

    private static Raster<Rgb8> Photo(int width, int height)
    {
        Raster<Rgb8> image = Raster.Create<Rgb8>(width, height);
        Random random = new(11);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int n = random.Next(24);
                image.Row(y)[x] = new Rgb8((byte)((x / 2) + n), (byte)((y / 2) + n), (byte)(((x + y) / 4) + n));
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
