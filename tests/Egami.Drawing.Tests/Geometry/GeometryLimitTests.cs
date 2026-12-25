using System.Numerics;

using Egami.Pixels;

namespace Egami.Drawing.Tests.Geometry;

/// <summary>Geometry over large or far-away inputs: memory and time stay in proportion to the input.</summary>
public class GeometryLimitTests
{
    [Fact]
    public void CombineOfManyPathsUsesMemoryInProportionToThem()
    {
        Path[] squares = [.. Enumerable.Range(0, 3000).Select(i => Path.Rect(new RectF(10 * (i % 60), 10 * (i / 60), 6, 6)))];
        (Path union, long bytes) = OnNewThread(() => Path.Combine(squares, PathOp.Union));

        Assert.Equal(3000, union.Contours.Count);
        Assert.InRange(bytes, 0, 40_000_000);
    }

    [Theory]
    [InlineData(PathOp.Union)]
    [InlineData(PathOp.Intersect)]
    [InlineData(PathOp.Difference)]
    [InlineData(PathOp.ReverseDifference)]
    [InlineData(PathOp.Xor)]
    public void CombineOfManyOverlappingPathsFoldsLeftToRight(PathOp op)
    {
        // Above 64 inputs the membership of a face comes from running counts: compare it with the fold itself.
        Path[] inputs = [.. Enumerable.Range(0, 90).Select(i => Path.Rect(new RectF(i, i % 3, 40, 10 - (i % 3))))];
        Path result = Path.Combine(inputs, op);
        for (float x = 0.5f; x < 130; x++)
        {
            for (float y = 0.5f; y < 10; y++)
            {
                bool expected = inputs[0].Contains(new Vector2(x, y));
                foreach (Path input in inputs.Skip(1))
                {
                    bool b = input.Contains(new Vector2(x, y));
                    expected = op switch
                    {
                        PathOp.Union => expected || b,
                        PathOp.Intersect => expected && b,
                        PathOp.Difference => expected && !b,
                        PathOp.ReverseDifference => b && !expected,
                        _ => expected ^ b,
                    };
                }

                Assert.Equal(expected, result.Contains(new Vector2(x, y)));
            }
        }
    }

    [Theory]
    [InlineData(14)]
    [InlineData(19)]
    public void WideStrokeOfASmallSquareHasNoHole(float width)
    {
        using Raster<Rgba8> image = Raster.Create(40, 40, Rgba8.Transparent);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.StrokeRect(new RectF(15, 15, 10, 10), new Stroke(width), new SolidPaint(new Rgba8(255, 0, 0, 255)));
        }

        // Every point here is within half the width of the outline.
        for (int y = 17; y < 23; y++)
        {
            for (int x = 17; x < 23; x++)
            {
                Assert.Equal(255, image.GetPixel(x, y).A);
            }
        }
    }

    [Fact]
    public void WideStrokeOfASmallTriangleHasNoHole()
    {
        Path triangle = new PathBuilder().MoveTo(20, 15).LineTo(25, 23.66f).LineTo(15, 23.66f).Close().ToPath();
        using Raster<Rgba8> image = Raster.Create(40, 40, Rgba8.Transparent);
        using (RasterCanvas<Rgba8> canvas = image.CreateCanvas())
        {
            canvas.StrokePath(triangle, new Stroke(8), new SolidPaint(new Rgba8(255, 0, 0, 255)));
        }

        Assert.Equal(255, image.GetPixel(20, 20).A);
        Assert.Equal(255, image.GetPixel(19, 21).A);
    }

    [Fact]
    public void HatchFarFromTheOriginEnds()
    {
        // A thin triangle: no cell center of the far lattice needs to be inside it, so the answer may be empty.
        const float Far = 33_554_432;
        Path triangle = new PathBuilder().MoveTo(Far, 0).LineTo(Far + 8, 8).LineTo(Far + 8, 7.9f).Close().ToPath();
        Path hatched = triangle.Apply(PathEffect.HatchPath(Matrix3x2.Identity, Path.Circle(Vector2.Zero, 1)));

        Assert.InRange(hatched.Verbs.Length, 0, 64 * Path.Circle(Vector2.Zero, 1).Verbs.Length);
    }

    [Theory]
    [InlineData(1e12f)]
    [InlineData(1e18f)]
    public void LengthOfAFarCubicThatTurnsBackUsesLittleMemory(float scale)
    {
        Path path = new PathBuilder().MoveTo(0, 0).CubicTo(scale, 0, -0.2f * scale, 0, 0.7f * scale, 0).ToPath();
        (PathMeasure measure, long bytes) = OnNewThread(() => new PathMeasure(path));

        Assert.InRange(measure.Contours[0].Length, 0.6 * scale, 3 * scale);
        Assert.InRange(bytes, 0, 2_000_000);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.5f)]
    [InlineData(20f)]
    public void CurvesFlatteningToMoreThanTheByteLimitAllowsAreRefused(float strokeWidth)
    {
        // A hundred and fifty small commands, each a curve far larger than the canvas, against a limit of 65,536 lines.
        PathBuilder builder = new PathBuilder().MoveTo(0, 0);
        for (int i = 0; i < 150; i++)
        {
            builder.RelativeCubicTo(new Vector2(1e9f, 0), new Vector2(0, 1e9f), Vector2.Zero);
        }

        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 1 << 20 } };
        using Raster<Rgba8> image = Raster.Create<Rgba8>(32, 32, context);
        using RasterCanvas<Rgba8> canvas = image.CreateCanvas();
        SolidPaint paint = new(new Rgba8(255, 0, 0, 255));

        Assert.Throws<LimitExceededException>(() =>
        {
            if (strokeWidth == 0)
            {
                canvas.FillPath(builder.ToPath(), paint);
            }
            else
            {
                canvas.StrokePath(builder.ToPath(), new Stroke(strokeWidth), paint);
            }
        });
    }

    /// <summary>Runs on a thread of its own, so engines kept by the thread start empty, and counts what it allocates.</summary>
    private static (T Result, long Bytes) OnNewThread<T>(Func<T> work)
    {
        T result = default!;
        long bytes = 0;
        Exception? error = null;
        Thread thread = new(() =>
        {
            try
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                result = work();
                bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            catch (Exception e)
            {
                error = e;
            }
        });
        thread.Start();
        thread.Join();
        Assert.Null(error);
        return (result, bytes);
    }
}
