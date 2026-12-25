using System.Numerics;

using Egami.Colors;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations;

/// <summary>Resampling, warps and perspective at sizes and coordinates far from usual.</summary>
public class GeometryInputTests
{
    private static readonly Rgba8 Red = new(255, 0, 0, 255);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void ARowRunningPastTheIntegerRangeSamplesBackground()
    {
        using Raster<Rgba8> source = Raster.Create(100, 100, Red);
        // Output pixel x reads source position 16384 x + 16744446.5, which reaches the last int values at x = 130050.
        Matrix3x2 matrix = Matrix3x2.CreateTranslation(-16736255, 0) * Matrix3x2.CreateScale(1 / 16384f, 1);
        TransformOptions options = new() { Filter = ResampleFilter.GdiPlusBicubic, Viewport = new Rect(0, 0, 130060, 4) };
        using Raster<Rgba8> result = source.Derive(o => o.Transform(matrix, options), Ct);
        Assert.Equal(default, result.Row(2)[130050]);
    }

    [Theory]
    [InlineData(EdgeMode.Wrap, 300)]
    [InlineData(EdgeMode.Wrap, 101)]
    [InlineData(EdgeMode.Mirror, 300)]
    public void AHugeCoordinateFoldsBackIntoThePicture(EdgeMode edges, int width)
    {
        using Raster<Rgba8> source = Raster.Create(width, 100, Red);
        IWarp warp = Warp.FromFunction(p => new Vector2(1e31f, p.Y));
        using Raster<Rgba8> result = source.Derive(o => o.Warp(warp, new SamplingOptions { Edges = edges }), Ct);
        Assert.Equal(width, result.Width);
    }

    [Fact]
    public void PaddingAShrunkPictureKeepsTheGainMapWithinTheOutput()
    {
        using Raster<Rgb8> picture = Raster.Create(400, 300, new Rgb8(100, 100, 100));
        using Raster<Gray8> map = Raster.Create(400, 300, new Gray8(128));
        picture.Metadata.GainMap = new GainMap(new GainMapInfo(), map);
        picture.Apply(o => o.Resize(50, 38).Pad(500, 500), Ct);
        GainMap padded = picture.Metadata.GainMap!;
        Assert.InRange(padded.Width, 1, 500);
        Assert.InRange(padded.Height, 1, 500);
    }

    [Fact]
    public void StraighteningAQuadWithTheCornerPastTheHorizonShowsIt()
    {
        using Raster<Rgba8> photo = Raster.Create(1280, 720, Red);
        Homography straighten = Homography.FromQuad(
            [new Vector2(500, 400), new Vector2(780, 400), new Vector2(1200, 700), new Vector2(80, 700)], new Rect(0, 0, 400, 600));
        photo.Apply(o => o.Transform(straighten, new TransformOptions { Viewport = new Rect(0, 0, 400, 600) }), Ct);
        Assert.Equal(Red, photo.Row(300)[200]);
    }

    [Fact]
    public void AVeryTallPictureResizesWithoutUsingUpTheStack()
    {
        using Raster<Gray8> tall = Raster.Create(1, 3_000_000, new Gray8(77));
        tall.Apply(o => o.Resize(1, 1), Ct);
        Assert.Equal(new Gray8(77), tall.Row(0)[0]);
    }

    public static TheoryData<bool, string> HighlightCases()
    {
        TheoryData<bool, string> cases = [];
        foreach (string operation in new[] { "resize", "blur", "fast-blur", "wide-fast-blur", "grayscale" })
        {
            cases.Add(false, operation);
            cases.Add(true, operation);
        }

        return cases;
    }

    [Theory]
    [MemberData(nameof(HighlightCases))]
    public void LinearLightKeepsHdrHighlights(bool hlg, string operation)
    {
        using Raster<Rgba16> flat = Raster.Create(32, 32, new Rgba16(58982, 58982, 58982, 65535));
        flat.Metadata.CodePoints = hlg ? ColorCodePoints.Rec2100Hlg : ColorCodePoints.Rec2100Pq;
        flat.Apply(
            o => _ = operation switch
            {
                "resize" => o.Resize(16, 16, ResampleFilter.Bicubic, ColorSpace.Linear),
                "blur" => o.Blur(2, ColorSpace.Linear),
                "fast-blur" => o.Blur(2, ColorSpace.Linear, BlurMethod.Fast),
                "wide-fast-blur" => o.Blur(9, ColorSpace.Linear, BlurMethod.Fast),
                _ => o.Grayscale(colorSpace: ColorSpace.Linear),
            },
            Ct);
        Assert.InRange(flat.Row(flat.Height / 2)[flat.Width / 2].R, 58700, 59200);
    }
}
