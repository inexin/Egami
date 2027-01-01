using System.Diagnostics;
using System.Numerics;

namespace Egami.Drawing.Tests.Geometry;

/// <summary>What a boolean operation costs where its input lies on itself or is crowded into a small part of its extent.</summary>
public class BooleanBoundsTests
{
    // The square GDI+ regions stand the infinite region in for, a hundred thousand times as wide as what is cut out of it.
    private static readonly Path Huge = Path.Rect(new RectF(-1e6f, -1e6f, 2e6f, 2e6f));

    [Fact]
    [Trait("Category", "Timing")]
    public void CurvesRunningAlongEachOtherForPartOfTheirLengthAreNotCutApart()
    {
        // Two hundred stretches of one curve, each lying along every other for part of its length.
        Stopwatch watch = Stopwatch.StartNew();
        Path result = Stretches(200).Simplify();
        watch.Stop();
        Assert.False(result.IsEmpty);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
    }

    [Fact]
    public void TwoStretchesOfOneCurveStillMerge()
    {
        // Between them the whole of a parabola, and the chord that closes each.
        Path both = Stretch(0, 0.75f).Union(Stretch(0.25f, 1));
        Assert.Single(both.Contours);
        Assert.False(both.IsEmpty);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void PointsCrowdedInALargeExtentAreSearchedByPlace()
    {
        // A spiral of 80,000 points some 300 wide, two of which all but meet, cut out of the huge square.
        Path spiral = Spiral(80_000);
        Stopwatch watch = Stopwatch.StartNew();
        Path result = spiral.Xor(Huge);
        watch.Stop();
        Assert.False(result.IsEmpty);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
    }

    [Fact]
    public void CrowdedPointsGiveTheSameShapesAsSpreadOnes()
    {
        // Rows of squares whose sides all but meet, so that points merge, alone and inside a far larger extent.
        PathBuilder builder = new();
        for (int y = 0; y < 20; y++)
        {
            for (int x = 0; x < 20; x++)
            {
                builder.AddRect(new RectF(x * 2, y * 3, 2.001f, 2));
                builder.AddRect(new RectF((x * 2) + 0.5f, (y * 3) + 2.001f, 1, 0.999f));
            }
        }

        Path squares = builder.ToPath();
        Path alone = squares.Simplify();
        Path outside = squares.Xor(Huge);
        Assert.Equal(alone.Contours.Count + 1, outside.Contours.Count);
        Assert.Equal(alone.Verbs.Length + 6, outside.Verbs.Length);
    }

    [Fact]
    public void ManyCrossingCirclesAreFilledByParity()
    {
        // 150 circles of radius 100 about points of a square of 100: every two cross, many thousand crossings in all.
        (Path circles, Vector2[] centres) = CrossingCircles(150, Vector2.Zero);
        AssertParity(circles.Simplify(), centres);
    }

    [Fact]
    public void CirclesStillCrossAfterCurvesRunningTogether()
    {
        // Sixty copies of a circle, each a thousandth of a unit along from the last, then 150 crossing circles beside them.
        PathBuilder builder = new();
        for (int i = 0; i < 60; i++)
        {
            builder.AddCircle(new Vector2(500 + (i * 0.002f), 500), 400);
        }

        (Path circles, Vector2[] centres) = CrossingCircles(150, new Vector2(2000, 0));
        builder.AddPath(circles);
        AssertParity(builder.ToPath(FillRule.EvenOdd).Simplify(), centres);
    }

    private static (Path Path, Vector2[] Centres) CrossingCircles(int count, Vector2 at)
    {
        Random random = new(1);
        Vector2[] centres = [.. Enumerable.Range(0, count).Select(_ => at + new Vector2(random.NextSingle() * 100, random.NextSingle() * 100))];
        PathBuilder builder = new();
        foreach (Vector2 centre in centres)
        {
            builder.AddCircle(centre, 100);
        }

        return (builder.ToPath(FillRule.EvenOdd), centres);
    }

    // A point clear of every circle is filled when it lies in an odd number of them.
    private static void AssertParity(Path result, Vector2[] centres)
    {
        int looked = 0;
        for (int y = 0; y < 40; y++)
        {
            for (int x = 0; x < 40; x++)
            {
                Vector2 point = centres[0] + new Vector2((x * 6.13f) - 120, (y * 6.07f) - 120);
                if (centres.Any(c => Math.Abs(Vector2.Distance(c, point) - 100) < 0.1f))
                {
                    continue;
                }

                looked++;
                Assert.Equal(centres.Count(c => Vector2.Distance(c, point) < 100) % 2 == 1, result.Contains(point));
            }
        }

        Assert.True(looked > 400, $"{looked}");
    }

    private static Path Stretches(int count)
    {
        PathBuilder builder = new();
        for (int i = 0; i < count; i++)
        {
            float from = i * 0.5f / count;
            builder.AddPath(Stretch(from, from + 0.5f));
        }

        return builder.ToPath();
    }

    // The part of the parabola (0, 0), (500, 800), (1000, 0) between two parameters, as a curve of its own.
    private static Path Stretch(float from, float to)
    {
        Vector2 p0 = new(0, 0), p1 = new(500, 800), p2 = new(1000, 0);
        Vector2 At(float a, float b) => Vector2.Lerp(Vector2.Lerp(p0, p1, a), Vector2.Lerp(p1, p2, a), b);
        return new PathBuilder().MoveTo(At(from, from)).QuadTo(At(from, to), At(to, to)).ToPath();
    }

    private static Path Spiral(int points)
    {
        PathBuilder builder = new();
        builder.MoveTo(Vector2.Zero);
        for (int i = 1; i < points; i++)
        {
            float angle = MathF.Sqrt(i) * 0.5f, radius = angle * 1.0f;
            builder.LineTo(radius * MathF.Cos(angle), radius * MathF.Sin(angle));
        }

        // A point all but on the last one, so that ends merge and edges are searched for points near them.
        Vector2 last = builder.ToPath().Points[^1];
        builder.LineTo(last.X + 0.001f, last.Y);
        return builder.ToPath();
    }
}
