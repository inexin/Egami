using System.Numerics;

using Egami.Colors;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Paints;

/// <summary>Paints at the edges of their input ranges.</summary>
public class PaintEdgeCaseTests
{
    private static readonly RgbaF32 Red = new(1, 0, 0, 1);
    private static readonly RgbaF32 Green = new(0, 1, 0, 1);
    private static readonly RgbaF32 Blue = new(0, 0, 1, 1);

    [Theory]
    [InlineData(-90, 270, 75, 25, 0.128f)]
    [InlineData(-90, 270, 25, 25, 0.872f)]
    [InlineData(270, 450, 75, 75, 0.753f)]
    [InlineData(350, 370, 75, 50, 0.556f)]
    public void ASweepRunsFromItsStartAngleToItsEndAngle(float start, float end, int x, int y, float t)
    {
        var sweep = new SweepGradient(new Vector2(50, 50), start, end, new GradientStop(0, Red), new GradientStop(1, Blue));
        GradientTests.Close(new RgbaF32(1 - t, 0, t, 1), GradientTests.Pixels(sweep, 100, 100)[(y * 100) + x], 0.01f);
    }

    [Theory]
    [InlineData(450, 810, 90, 450)]
    [InlineData(-450, -90, -90, 270)]
    [InlineData(720, 1080, 0, 360)]
    [InlineData(-630, -540, 90, 180)]
    public void ASweepSeveralTurnsAwayDrawsAsTheOneNearer(float start, float end, float nearStart, float nearEnd)
    {
        RgbaF32[] far = Draw(start, end), near = Draw(nearStart, nearEnd);
        // Where both ranges take a direction in, they agree.
        for (int y = 0; y < 100; y++)
        {
            for (int x = 0; x < 100; x++)
            {
                float degrees = ((MathF.Atan2(y + 0.5f - 50, x + 0.5f - 50) * (180 / MathF.PI)) + 360) % 360;
                if ((((degrees - nearStart) % 360) + 360) % 360 <= nearEnd - nearStart)
                {
                    GradientTests.Close(near[(y * 100) + x], far[(y * 100) + x], 0.01f);
                }
            }
        }

        static RgbaF32[] Draw(float from, float to) =>
            GradientTests.Pixels(new SweepGradient(new Vector2(50, 50), from, to, new GradientStop(0, Red), new GradientStop(0.5f, Green), new GradientStop(1, Blue)), 100, 100);
    }

    [Theory]
    [InlineData(-450, 270)]
    [InlineData(90, 810)]
    [InlineData(-400, 300)]
    public void ASweepLongerThanOneTurnRunsOnAcrossTheXAxis(float start, float end)
    {
        var sweep = new SweepGradient(new Vector2(50, 50), start, end, new GradientStop(0, Red), new GradientStop(1, Blue));
        RgbaF32[] pixels = GradientTests.Pixels(sweep, 100, 100);

        // Just above and just below the positive x axis.
        GradientTests.Close(pixels[(50 * 100) + 95], pixels[(49 * 100) + 95], 0.01f);
    }

    [Fact]
    public void ASweepLeavesAnglesOutsideItsRangeAtTheNearerEndOfTheCircle()
    {
        // 135 degrees is not between -90 and 0, turned either way, so it keeps the end color.
        var sweep = new SweepGradient(new Vector2(50, 50), -90, 0, new GradientStop(0, Red), new GradientStop(1, Blue));
        GradientTests.Close(Blue, GradientTests.Pixels(sweep, 100, 100)[(75 * 100) + 25]);
    }

    [Fact]
    public void ManyOctavesAddOnlyTheirSmallShare()
    {
        RgbaF32[] few = GradientTests.Pixels(NoisePaint.Fractal(0.05f, 0.05f, 20), 200, 200);
        RgbaF32[] many = GradientTests.Pixels(NoisePaint.Fractal(0.05f, 0.05f, NoisePaint.MaxOctaves), 200, 200);
        for (int i = 0; i < few.Length; i++)
        {
            GradientTests.Close(few[i], many[i], 0.02f);
        }
    }

    [Fact]
    public void NoiseRepeatsOverTheLatticeAtNegativePositions()
    {
        // The lattice has 256 cells, so at half a cycle per unit the noise repeats every 512 units, on either side of zero.
        NoisePaint noise = NoisePaint.Fractal(0.5f, 0.5f, 7, 3);
        RgbaF32[] here = GradientTests.Pixels(noise, 64, 4);
        RgbaF32[] farBefore = Transformed(noise, 64, 4, c => c.Translate(512 * 20, 0));
        for (int i = 0; i < here.Length; i++)
        {
            GradientTests.Close(here[i], farBefore[i], 1e-4f);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StitchedNoiseHasNoSeamAtTheTileEdge(bool across)
    {
        // Samples a hundredth of a unit apart from 31 to 33, over the edge of a 32 unit tile.
        NoisePaint noise = NoisePaint.Fractal(0.07f, 0.07f, 1, 9, new Size(32, 32));
        RgbaF32[] p = Transformed(noise, across ? 200 : 1, across ? 1 : 200, c =>
        {
            c.Scale(100);
            c.Translate(across ? -31 : -5, across ? -5 : -31);
        });
        for (int i = 1; i < p.Length; i++)
        {
            GradientTests.Close(p[i - 1], p[i], 0.03f);
        }
    }

    [Theory]
    [InlineData(514)]
    [InlineData(1155)]
    [InlineData(346)]
    public void EverySeedGivesFiniteNoise(int seed)
    {
        RgbaF32[] p = GradientTests.Pixels(NoisePaint.Turbulence(0.97f, 0.97f, 1, seed), 256, 256);
        Assert.All(p, c => Assert.True(float.IsFinite(c.R) && float.IsFinite(c.G) && float.IsFinite(c.B) && float.IsFinite(c.A)));
    }

    [Fact]
    public void AnotherColorReplacesAnInkPaintsInks()
    {
        SolidPaint ink = new(InkColor.Cmyk(0, 1, 1, 0));
        Assert.Null((ink with { Color = Blue }).Ink);
        Assert.Null(Assert.IsType<SolidPaint>(ink.WithColorMatrix(ColorMatrix.Invert())).Ink);

        // A change of alpha alone keeps them.
        Assert.Same(ink.Ink, (ink with { Color = ink.Color with { A = 0.5f } }).Ink);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHardEdgeAtTheStartKeepsTheFirstColorBeforeIt(bool eightBit)
    {
        var gradient = new LinearGradient(
            new Vector2(10, 0), new Vector2(20, 0), new GradientStop(0, Red), new GradientStop(0, Blue), new GradientStop(1, Green));
        RgbaF32[] row;
        if (eightBit)
        {
            using Raster<Rgba8> image = Raster.Create<Rgba8>(30, 1);
            using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
            {
                canvas.DrawPaint(gradient);
            }

            row = [.. Enumerable.Range(0, 30).Select(x => RgbaF32.FromRgba8(image.Row(0)[x]))];
        }
        else
        {
            row = GradientTests.Row(gradient, 30);
        }

        GradientTests.Close(Red, row[5], 0.01f);
        GradientTests.Close(new RgbaF32(0, 0.05f, 0.95f, 1), row[10], 0.01f);
        GradientTests.Close(Green, row[25], 0.01f);
    }

    [Fact]
    public void CirclesThatTouchFromInsideLeaveTheFarSideEmpty()
    {
        // Centers 40.199997 apart and radii 40.2 apart: tangent but for rounding.
        var gradient = new ConicalGradient(new Vector2(10.1f, 50), 0, new Vector2(50.3f, 50), 40.2f, new GradientStop(0, Red), new GradientStop(1, Blue));
        RgbaF32[] p = GradientTests.Pixels(gradient, 100, 100);
        Assert.Equal(0, p[(50 * 100) + 2].A);
        Assert.Equal(0, p[(5 * 100) + 2].A);
        Assert.Equal(1, p[(50 * 100) + 50].A);
    }

    [Fact]
    public void GdiPlusHighQualitySamplingKeepsABoundedNumberOfRuns()
    {
        // A slanted or curved edge starts its runs at a new column on each row.
        using Raster<Rgba8> source = Raster.Create(64, 64, Rgba8.White);
        var paint = new ImagePaint(source, sampling: new SamplingOptions { Filter = ResampleFilter.GdiPlusHighQualityBicubic });
        var shader = Assert.IsType<Egami.Drawing.Shading.ImageShader>(paint.CreateShader(Matrix3x2.CreateScale(0.25f), ColorSpace.Encoded));
        PremulRgbaF32[] row = new PremulRgbaF32[8];
        for (int x = 0; x < 1000; x++)
        {
            shader.Shade(0, x, row);
        }

        Assert.InRange(shader.BoxedChunkCount, 1, Egami.Drawing.Shading.ImageShader.MaxBoxedChunks);
    }

    private static RgbaF32[] Transformed(Paint paint, int width, int height, Action<RasterCanvas<RgbaF32>> transform)
    {
        using Raster<RgbaF32> raster = Raster.Create<RgbaF32>(width, height);
        using (RasterCanvas<RgbaF32> canvas = raster.CreateCanvas())
        {
            transform(canvas);
            canvas.DrawPaint(paint);
        }

        return [.. Enumerable.Range(0, width * height).Select(i => raster.Row(i / width)[i % width])];
    }
}
