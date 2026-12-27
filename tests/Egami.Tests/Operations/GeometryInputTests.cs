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
    public void ARowFarOutsideThePictureSamplesBackground()
    {
        using Raster<Rgba8> source = Raster.Create(100, 100, Red);
        // Output pixel x reads source position 16384 x + 16744446.5: every one read here is far outside the picture.
        Matrix3x2 matrix = Matrix3x2.CreateTranslation(-16736255, 0) * Matrix3x2.CreateScale(1 / 16384f, 1);
        TransformOptions options = new() { Filter = ResampleFilter.GdiPlusBicubic, Viewport = new Rect(0, 0, 130060, 4) };
        using Raster<Rgba8> result = source.Derive(o => o.Transform(matrix, options), Ct);
        Assert.Equal(default, result.Row(2)[130050]);
    }

    [Theory]
    [InlineData(EdgeMode.Wrap)]
    [InlineData(EdgeMode.Mirror)]
    public async Task AFarCoordinateUnderAShrinkFoldsBackIntoThePicture(EdgeMode edges)
    {
        using Raster<Rgba8> source = Raster.Create(101, 100, Red);
        IWarp warp = Warp.FromFunction(p => new Vector2(1e31f, p.Y * 2));
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stop.CancelAfter(TimeSpan.FromSeconds(60));
        using Raster<Rgba8> result = await Task.Run(() => source.Derive(o => o.Warp(warp, new SamplingOptions { Edges = edges }), stop.Token), Ct)
            .WaitAsync(TimeSpan.FromSeconds(60), Ct);
        Assert.Equal(Red, result.Row(10)[50]);
    }

    [Theory]
    [InlineData(396, 1017, 339f, 132f)]
    [InlineData(1584, 1017, 528f, 339f)]
    public void AShrinkingTurnWhoseScalesDifferByRoundingStillDrawsThePicture(int width, int height, float right, float bottom)
    {
        using Raster<Rgba8> source = Raster.Create(width, height, Red);
        Vector2[] quad = height > width && width < 1000
            ? [new(right, 0), new(right, bottom), new(0, bottom), new(0, 0)]
            : [new(right, bottom), new(0, bottom), new(0, 0), new(right, 0)];
        using Raster<Rgba8> result = source.Derive(o => o.Transform(Homography.FromQuad(new Rect(0, 0, width, height), quad)), Ct);
        Assert.Equal(Red, result.Row(result.Height / 2)[result.Width / 2]);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task AnArcOfVeryManyTurnsIsLaidOutAtOnce()
    {
        using Raster<Rgba8> source = Raster.Create(16, 16, Red);
        using Raster<Rgba8> result = await Task.Run(() => source.Derive(o => o.Warp(Warps.Arc(1e20f)), Ct), Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        using Raster<Rgba8> few = source.Derive(o => o.Warp(Warps.Arc(1800)), Ct);
        Assert.Equal(few.Width, few.Height);
        Assert.True(result.Width > 1);
    }

    [Fact]
    public void UnwrappingWithReversedAnglesMirrorsTheFullCircle()
    {
        using Raster<Rgba8> source = Raster.Create(100, 100, Red);
        source.Row(20)[50] = new Rgba8(0, 255, 0, 255);
        using Raster<Rgba8> forward = source.Derive(o => o.Warp(Warps.DePolar(fromDegrees: -180, toDegrees: 180)), Ct);
        using Raster<Rgba8> backward = source.Derive(o => o.Warp(Warps.DePolar(fromDegrees: 180, toDegrees: -180)), Ct);
        Assert.Equal(forward.Width, backward.Width);
        for (int y = 0; y < forward.Height; y++)
        {
            for (int x = 0; x < forward.Width; x++)
            {
                Assert.InRange(Math.Abs(forward.Row(y)[x].G - backward.Row(y)[forward.Width - 1 - x].G), 0, 1);
            }
        }
    }

    [Fact]
    public void WithinTakesARectangleThatReachesPastTheLastColumn()
    {
        using Raster<Rgba8> raster = Raster.Create(20, 20, Red);
        raster.Apply(o => o.Within(new Rect(10, 0, int.MaxValue, int.MaxValue), s => s.Invert()), Ct);
        Assert.Equal(Red, raster.Row(5)[9]);
        Assert.Equal(new Rgba8(0, 255, 255, 255), raster.Row(5)[10]);
        Assert.Equal(new Rgba8(0, 255, 255, 255), raster.Row(19)[19]);
    }

    [Theory]
    [InlineData(EdgeMode.Wrap, 300)]
    [InlineData(EdgeMode.Wrap, 101)]
    [InlineData(EdgeMode.Mirror, 300)]
    public void AFarCoordinateFoldsBackIntoThePicture(EdgeMode edges, int width)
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
    public void AVeryTallPictureResizes()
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

    private sealed class Shift : IWarp
    {
        public Size OutputSize(Size input) => input;

        public void Map(int y, Size input, Span<Vector2> source)
        {
            for (int x = 0; x < source.Length; x++)
            {
                source[x] = new Vector2(x + 0.8f, y + 0.8f);
            }
        }
    }

    public static TheoryData<string> Resampling => new() { "rotate", "bilinear", "affine", "shrink", "perspective", "warp", "mirrored warp" };

    private static void Resample(RasterOps ops, string how)
    {
        _ = how switch
        {
            "rotate" => ops.Rotate(10),
            "bilinear" => ops.Rotate(10, ResampleFilter.Bilinear),
            "affine" => ops.Transform(Matrix3x2.CreateSkew(0.2f, 0)),
            "shrink" => ops.Transform(Matrix3x2.CreateRotation(0.1f) * Matrix3x2.CreateScale(0.5f)),
            "perspective" => ops.QuadDistort(new(0, 0), new(60, 4), new(64, 64), new(2, 60)),
            "warp" => ops.Warp(new Shift()),
            _ => ops.Warp(new Shift(), new SamplingOptions { Edges = EdgeMode.Mirror }),
        };
    }

    [Theory]
    [MemberData(nameof(Resampling))]
    public void ResamplingKeepsValuesOutsideZeroToOneInFloatRasters(string how)
    {
        using Raster<RgbaF32> source = Raster.Create(64, 64, new RgbaF32(4, -0.5f, 0.5f, 1));
        using Raster<RgbaF32> result = source.Derive(o => Resample(o, how), TestContext.Current.CancellationToken);
        RgbaF32 middle = result.GetPixel(result.Width / 2, result.Height / 2);
        Assert.Equal(4f, middle.R, 0.01f);
        Assert.Equal(-0.5f, middle.G, 0.01f);
        Assert.Equal(0.5f, middle.B, 0.01f);
    }

    [Theory]
    [MemberData(nameof(Resampling))]
    public void ResamplingHoldsTheOvershootToTheValuesRead(string how)
    {
        using Raster<RgbaF32> source = Raster.Create(64, 64, new RgbaF32(0, 0, 0, 1));
        for (int y = 0; y < 64; y++)
        {
            source.Row(y)[32..].Fill(new RgbaF32(4, 4, 4, 1));
        }

        using Raster<RgbaF32> result = source.Derive(o => Resample(o, how), TestContext.Current.CancellationToken);
        float most = 0, least = 0;
        for (int y = 0; y < result.Height; y++)
        {
            foreach (RgbaF32 pixel in result.Row(y))
            {
                most = Math.Max(most, pixel.R);
                least = Math.Min(least, pixel.R);
            }
        }

        Assert.Equal(4f, most, 0.01f);
        Assert.Equal(0f, least);
    }
}
