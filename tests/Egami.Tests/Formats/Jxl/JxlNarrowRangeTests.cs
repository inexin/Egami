using Egami.Colors;
using Egami.Formats.Jxl;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jxl;

/// <summary>A narrow-range raster saved every way shows the same tones when the file is loaded.</summary>
public class JxlNarrowRangeTests
{
    /// <summary>What says the raster's samples are narrow range.</summary>
    public enum Tag
    {
        /// <summary>Code points alone.</summary>
        CodePoints,

        /// <summary>An ICC profile alone.</summary>
        Icc,

        /// <summary>Both.</summary>
        Both,
    }

    private const float Signal = 44f / 219;
    private const float Sample = 60f / 255;

    [Theory]
    [InlineData(null)]
    [InlineData(JxlLossyMode.Perceptual)]
    [InlineData(JxlLossyMode.Rgb)]
    [InlineData(JxlLossyMode.Modular)]
    public void GrayShowsItsTonesHoweverItIsSaved(JxlLossyMode? lossy)
    {
        List<string> wrong = [];
        Run<Gray8>(lossy, wrong);
        Run<GrayAlpha8>(lossy, wrong);
        Run<Gray16>(lossy, wrong);
        Run<GrayAlpha16>(lossy, wrong);
        Run<GrayF32>(lossy, wrong);
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong:\n{string.Join('\n', wrong)}");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(JxlLossyMode.Perceptual)]
    [InlineData(JxlLossyMode.Rgb)]
    [InlineData(JxlLossyMode.Modular)]
    public void ColorShowsItsTonesHoweverItIsSaved(JxlLossyMode? lossy)
    {
        List<string> wrong = [];
        Run<Rgb8>(lossy, wrong);
        Run<Rgba16>(lossy, wrong);
        Run<RgbaF32>(lossy, wrong);
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong:\n{string.Join('\n', wrong)}");
    }

    private static void Run<TPixel>(JxlLossyMode? lossy, List<string> wrong)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        foreach (byte transfer in (ReadOnlySpan<byte>)[13, 16])
        {
            foreach (Tag tag in Enum.GetValues<Tag>())
            {
                foreach (bool strip in (ReadOnlySpan<bool>)[false, true])
                {
                    foreach (string shape in (ReadOnlySpan<string>)["still", "layers", "animation"])
                    {
                        bool floating = TPixel.Layout.ChannelType == PixelChannelType.Float32;
                        if ((lossy == JxlLossyMode.Modular && floating) || (lossy is JxlLossyMode.Modular or JxlLossyMode.Rgb && shape == "animation") || (lossy == JxlLossyMode.Modular && shape == "layers"))
                        {
                            continue;
                        }

                        // Nothing left in the file says what color samples, or a PQ curve, meant once their profile is stripped.
                        if (strip && tag == Tag.Icc && (transfer == 16 || (lossy is not null && TPixel.Layout.ChannelOrder is not (PixelChannelOrder.Gray or PixelChannelOrder.GrayAlpha))))
                        {
                            continue;
                        }

                        string cell = $"{typeof(TPixel).Name} {transfer} {tag} strip={strip} {shape} {(lossy is null ? "lossless" : lossy.ToString())}";
                        try
                        {
                            Check<TPixel>(lossy, transfer, tag, strip, shape, cell, wrong);
                        }
                        catch (Exception e) when (e is not OutOfMemoryException)
                        {
                            wrong.Add($"{cell}: {e.GetType().Name} {e.Message}");
                        }
                    }
                }
            }
        }
    }

    private static void Check<TPixel>(JxlLossyMode? lossy, byte transfer, Tag tag, bool strip, string shape, string cell, List<string> wrong)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        ColorCodePoints codes = new(transfer == 16 ? (byte)9 : (byte)1, transfer, 0, false);
        using Raster<RgbaF32> pattern = Raster.Create(16, 16, new RgbaF32(Sample, Sample, Sample, 1));
        using Raster<TPixel> raster = pattern.As<TPixel>();
        if (tag != Tag.Icc)
        {
            raster.Metadata.CodePoints = codes;
        }

        if (tag != Tag.CodePoints)
        {
            raster.Metadata.IccProfile = ColorProfile.FromCodePoints(codes)!.ToIcc();
        }

        JxlWriterOptions options = new() { Lossless = lossy is null, LossyMode = lossy ?? JxlLossyMode.Perceptual, Distance = lossy is null ? null : 0.1f, StripMetadata = strip, Effort = 3 };
        using MemoryStream file = new();
        switch (shape)
        {
            case "still":
                raster.Save(file, JxlFormat.Info, options);
                break;
            case "layers":
                using (Raster<TPixel> top = raster.As<TPixel>())
                {
                    JxlImage.WriteLayers(file, 16, 16, [new JxlLayer(raster.As<TPixel>()), new JxlLayer(top)], options);
                }

                break;
            default:
                raster.Frames.Add(raster.Frames[0]).Row(0)[0] = default;
                raster.Save(file, JxlFormat.Info, options);
                break;
        }

        using Raster back = Raster.Load(file.ToArray());
        ColorProfile profile = back.Metadata.GetColorProfile();
        using Raster<RgbaF32> pixels = back.As<RgbaF32>();
        RgbaF32 p = pixels.Frames[^1].Row(8)[8];

        // A stripped ICC profile takes the range and the curve with it: lossy gray is expanded first, lossless keeps the samples.
        bool stripped = strip && tag == Tag.Icc;
        float shown = profile.IsNarrowRange ? (p.R - (16f / 255)) * (255f / 219) : p.R;
        float expected = stripped && lossy is null ? Sample : Signal;
        bool curve = stripped || Math.Abs(profile.Transfer!.ToLinear(0.5) - ColorProfile.FromCodePoints(codes)!.Transfer!.ToLinear(0.5)) < 0.002;
        if (!curve || MathF.Abs(shown - expected) > 0.012f || MathF.Abs(p.G - p.R) > 0.012f)
        {
            wrong.Add($"{cell}: {p.R:F3},{p.G:F3} shown {shown:F3} not {expected:F3} narrow={profile.IsNarrowRange} model={profile.Model} transfer={profile.Transfer}");
        }
    }
}
