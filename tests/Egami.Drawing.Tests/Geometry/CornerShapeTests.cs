using System.Numerics;

using Egami.Drawing.Tests.Advanced;
using Egami.Drawing.Tests.Canvas;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Geometry;

public class CornerShapeTests
{
    private static readonly RectF Square100 = new(0, 0, 100, 100);

    [Fact]
    public void KeywordsAreTheCssParameters()
    {
        Assert.Equal(CornerShape.Round, default);
        Assert.Equal(1, default(CornerShape).K);
        Assert.Equal(2, CornerShape.Squircle.K);
        Assert.Equal(float.PositiveInfinity, CornerShape.Square.K);
        Assert.Equal(0, CornerShape.Bevel.K);
        Assert.Equal(-1, CornerShape.Scoop.K);
        Assert.Equal(float.NegativeInfinity, CornerShape.Notch.K);
        Assert.Equal(CornerShape.Scoop, CornerShape.Superellipse(-1));
        Assert.Equal(CornerShape.Bevel, CornerShape.Superellipse(-0f));
        Assert.Equal(1e-8f, CornerShape.Superellipse(1e-8f).K);
        Assert.True(CornerShape.Superellipse(-0.5f).IsConcave);
        Assert.False(CornerShape.Bevel.IsConcave);
        Assert.Equal("squircle", CornerShape.Squircle.ToString());
        Assert.Equal("superellipse(1.5)", CornerShape.Superellipse(1.5f).ToString());
        Assert.Equal(default, CornerShapes.Round);
        Assert.Equal(CornerShape.Notch, new CornerShapes(CornerShape.Notch).BottomLeft);
        Assert.Throws<ArgumentException>(() => CornerShape.Superellipse(float.NaN));
    }

    [Fact]
    public void LerpIsEvenAlongTheDiagonal()
    {
        // CSS "superellipse interpolation": half way from bevel to square the curve crosses the diagonal half way.
        CornerShape half = CornerShape.Lerp(CornerShape.Bevel, CornerShape.Square, 0.5f);
        Assert.Equal(Math.Log2(Math.Log(0.5) / Math.Log(0.75)), half.K, 1e-6);
        Assert.Equal(CornerShape.Bevel, CornerShape.Lerp(CornerShape.Notch, CornerShape.Square, 0.5f));
        Assert.Equal(-half.K, CornerShape.Lerp(CornerShape.Bevel, CornerShape.Notch, 0.5f).K, 1e-6);
        Assert.Equal(CornerShape.Scoop, CornerShape.Lerp(CornerShape.Scoop, CornerShape.Round, 0));
        Assert.Equal(CornerShape.Round, CornerShape.Lerp(CornerShape.Scoop, CornerShape.Round, 1));
        Assert.Equal(CornerShape.Square, CornerShape.Lerp(CornerShape.Bevel, CornerShape.Square, 2));
        Assert.Equal(CornerShape.Notch, CornerShape.Lerp(CornerShape.Bevel, CornerShape.Square, -2));
        Assert.Throws<ArgumentException>(() => CornerShape.Lerp(CornerShape.Bevel, CornerShape.Square, float.NaN));
    }

    [Fact]
    public void RoundShapesChangeNothing()
    {
        var radii = new CornerRadii(10, 20, 30, 40);
        var plain = new RoundRect(Square100, radii);
        var round = new RoundRect(Square100, radii, CornerShapes.Round);
        Assert.Equal(plain, round);
        Assert.False(round.HasShapedCorners);
        Assert.Equal(plain.ToString(), round.ToString());
        Assert.Equal(Path.RoundRect(plain).Points.ToArray(), Path.RoundRect(round).Points.ToArray());

        // A shape on a corner with no radius shows nowhere.
        var square = new RoundRect(Square100, new CornerRadii(0, 20, 20, 20), new CornerShapes(CornerShape.Scoop, default, default, default));
        Assert.False(square.HasShapedCorners);
    }

    [Fact]
    public void ShapesStayThroughOffsetAndInflate()
    {
        var shaped = new RoundRect(Square100, new CornerRadii(20), new CornerShapes(CornerShape.Bevel));
        Assert.True(shaped.HasShapedCorners);
        Assert.Equal(shaped.Shapes, shaped.Offset(new Vector2(5, 5)).Shapes);
        RoundRect grown = shaped.Inflate(5);
        Assert.Equal(shaped.Shapes, grown.Shapes);
        Assert.Equal(new CornerRadii(25), grown.Radii);
        Assert.Contains("Shapes", shaped.ToString());
    }

    [Fact]
    public void ConcaveCornersDoNotCrossTheOppositeOne()
    {
        // Two scoops of radius r around opposite corners touch when 2r is the diagonal: r = 50·√2.
        var rect = new RoundRect(Square100, new CornerRadii(80, 0, 80, 0), new CornerShapes(CornerShape.Scoop));
        Assert.InRange(rect.Radii.TopLeft.X, 66f, 70.72f);
        Assert.Equal(rect.Radii.TopLeft, rect.Radii.BottomRight);

        // The other diagonal behaves the same, and convex corners are not scaled.
        var other = new RoundRect(Square100, new CornerRadii(0, 80, 0, 80), new CornerShapes(CornerShape.Scoop));
        Assert.Equal(rect.Radii.TopLeft, other.Radii.TopRight);
        Assert.Equal(new Vector2(80), new RoundRect(Square100, new CornerRadii(80, 0, 80, 0), new CornerShapes(CornerShape.Squircle)).Radii.TopLeft);

        // CSS's example: scoops of 80% on opposite corners.
        var css = new RoundRect(new RectF(0, 0, 200, 100), new CornerRadii(new Vector2(160, 80), default, new Vector2(160, 80), default), new CornerShapes(CornerShape.Scoop));
        Assert.True(css.Radii.TopLeft.X < 160);
        Assert.Equal(2, css.Radii.TopLeft.X / css.Radii.TopLeft.Y, 1e-4);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(float.NegativeInfinity)]
    [InlineData(-0.5f)]
    [InlineData(3f)]
    [InlineData(-3f)]
    public void ContainsFollowsThePath(float k)
    {
        var rect = new RoundRect(new RectF(10, 20, 100, 80), new CornerRadii(new Vector2(40, 30), new Vector2(20), new Vector2(30, 50), new Vector2(25)), new CornerShapes(CornerShape.Superellipse(k)));
        Path path = Path.RoundRect(rect);
        int differ = 0, inside = 0;
        for (float y = 20.25f; y < 100; y += 1)
        {
            for (float x = 10.25f; x < 110; x += 1)
            {
                bool contains = rect.Contains(new Vector2(x, y));
                differ += contains != path.Contains(new Vector2(x, y)) ? 1 : 0;
                inside += contains ? 1 : 0;
            }
        }

        Assert.InRange(differ, 0, 2);
        Assert.True(inside > 4000);
    }

    [Theory]
    [InlineData(0.1f)]
    [InlineData(0.5f)]
    [InlineData(1f)]
    [InlineData(1.1f)]
    [InlineData(1.133f)]
    [InlineData(2f)]
    [InlineData(4f)]
    [InlineData(10f)]
    [InlineData(30f)]
    [InlineData(-1f)]
    [InlineData(-2f)]
    [InlineData(-10f)]
    public void CurvesStayWithinATenthOfAPercentOfTheSuperellipse(float k)
    {
        // The exact curve of the top-left corner, finely sampled by angle.
        double n = Math.Pow(2, Math.Abs(k));
        var exact = new Vector2[40001];
        for (float radius = 100; radius <= 400; radius += 300)
        {
            for (int i = 0; i < exact.Length; i++)
            {
                (double s, double c) = Math.SinCos(Math.PI / 2 * i / (exact.Length - 1));
                double m = Math.Max(s, c);
                double f = 1 / (m * Math.Pow(Math.Pow(s / m, n) + Math.Pow(c / m, n), 1 / n));
                var unit = new Vector2((float)(c * f), (float)(s * f));
                exact[i] = k > 0 ? (Vector2.One - unit) * radius : unit * radius;
            }

            var rect = new RoundRect(new RectF(0, 0, 1000, 1000), new CornerRadii(radius), new CornerShapes(CornerShape.Superellipse(k), default, default, default));
            float limit = radius > 250 ? 0.25f : radius * 0.001f;
            foreach (Vector2 p in Samples(Path.RoundRect(rect), curvesOnly: true))
            {
                if (p.X <= radius + 0.01f && p.Y <= radius + 0.01f)
                {
                    float nearest = float.MaxValue;
                    foreach (Vector2 e in exact)
                    {
                        nearest = MathF.Min(nearest, Vector2.DistanceSquared(p, e));
                    }

                    Assert.True(MathF.Sqrt(nearest) <= limit, $"K {k}, radius {radius}: {p} is {MathF.Sqrt(nearest)} from the curve.");
                }
            }
        }
    }

    [Fact]
    public void SharpShapesAreLines()
    {
        static Path One(CornerShape shape) => Path.RoundRect(new RoundRect(Square100, new CornerRadii(30), new CornerShapes(shape)));

        Assert.DoesNotContain(PathVerb.Cubic, One(CornerShape.Square).Verbs.ToArray());
        Assert.Equal(10000, Area(One(CornerShape.Square)), 1e-2);
        Assert.DoesNotContain(PathVerb.Cubic, One(CornerShape.Bevel).Verbs.ToArray());
        Assert.Equal(10000 - (4 * 450), Area(One(CornerShape.Bevel)), 1e-2);
        Assert.DoesNotContain(PathVerb.Cubic, One(CornerShape.Notch).Verbs.ToArray());
        Assert.Equal(10000 - (4 * 900), Area(One(CornerShape.Notch)), 1e-2);
        Assert.Equal(10000 - (4 * Math.PI * 900 / 4), Area(One(CornerShape.Scoop)), 2.0);

        // K between −1 and 0 ends in the bevel and in the scoop.
        Assert.Equal(Area(One(CornerShape.Bevel)), Area(One(CornerShape.Superellipse(-1e-4f))), 1.0);
        Assert.Equal(Area(One(CornerShape.Scoop)), Area(One(CornerShape.Superellipse(-0.9999f))), 2.0);
    }

    [Fact]
    public void AnOvalWithSquircleCornersIsNotAnOval()
    {
        RoundRect oval = RoundRect.Oval(Square100);
        var squircle = new RoundRect(Square100, oval.Radii, new CornerShapes(CornerShape.Squircle));
        Assert.Equal(RoundRectKind.Oval, squircle.Kind);
        Assert.True(Area(Path.RoundRect(squircle)) > Area(Path.RoundRect(oval)) + 500);
    }

    [Fact]
    public void CounterClockwiseRunsTheSameOutlineBackwards()
    {
        var rect = new RoundRect(Square100, new CornerRadii(10, 20, 30, 40), new CornerShapes(CornerShape.Squircle, CornerShape.Scoop, CornerShape.Notch, CornerShape.Superellipse(-0.5f)));
        Path forward = Path.RoundRect(rect);
        Path back = new PathBuilder().AddRoundRect(rect, PathDirection.CounterClockwise).ToPath();
        Assert.Equal(Area(forward), -Area(back), 1e-2);
        Assert.Equal(forward.Points.ToArray().Order(Comparer<Vector2>.Create((a, b) => (a.X, a.Y).CompareTo((b.X, b.Y)))).Count(), back.Points.Length);
    }

    [Fact]
    public void AContourOfRoundCornersIsTheCssInnerEdge()
    {
        var rect = new RoundRect(new RectF(0, 0, 200, 100), 30);
        Assert.Equal(Path.RoundRect(rect).Points.ToArray(), Path.RoundRectContour(rect, 0).Points.ToArray());
        var inner = new RoundRect(RectF.FromEdges(5, 10, 190, 95), new CornerRadii(new Vector2(25, 20), new Vector2(20, 20), new Vector2(20, 25), new Vector2(25, 25)));
        Assert.Equal(Path.RoundRect(inner).Points.ToArray(), Path.RoundRectContour(rect, top: 10, right: 10, bottom: 5, left: 5).Points.ToArray());

        // CSS's outset-adjusted radius: a radius smaller than the outset grows by less.
        var small = new RoundRect(new RectF(0, 0, 200, 100), 5);
        Path spread = Path.RoundRectContour(small, -10);
        Assert.Equal(new RectF(-10, -10, 220, 120), spread.TightBounds);
        double r = 5 + (10 * (1 - (0.125 * (1 - Math.Pow(0.2, 3)))));
        Assert.Equal((220 * 120) - ((4 - Math.PI) * r * r), Area(spread), 2.0);

        Assert.True(Path.RoundRectContour(rect, 50).IsEmpty);
        Assert.Throws<ArgumentException>(() => Path.RoundRectContour(rect, float.NaN));
    }

    [Fact]
    public void AContourKeepsItsDistanceFromShapedCorners()
    {
        static RoundRect Shaped(CornerShape shape) => new(Square100, new CornerRadii(30), new CornerShapes(shape));

        // Bevel: the inner edge is the diagonal moved 10 along its normal.
        double leg = 30 + (10 * Math.Sqrt(2)) - 20;
        Assert.Equal((80 * 80) - (4 * leg * leg / 2), Area(Path.RoundRectContour(Shaped(CornerShape.Bevel), 10)), 0.5);

        // Notch: the notch moves in with the sides.
        Assert.Equal((80 * 80) - (4 * 30 * 30), Area(Path.RoundRectContour(Shaped(CornerShape.Notch), 10)), 0.5);

        // Scoop: a circle of radius 40 around the outer corner, inside the inset square.
        double cut = 0;
        for (int i = 0; i < 100000; i++)
        {
            double x = 10 + (30.0 * (i + 0.5) / 100000);
            cut += Math.Max(Math.Sqrt(Math.Max(1600 - (x * x), 0)) - 10, 0) * (30.0 / 100000);
        }

        Assert.Equal((80 * 80) - (4 * cut), Area(Path.RoundRectContour(Shaped(CornerShape.Scoop), 10)), 3.0);

        // A square corner is a plain inset rectangle.
        Assert.Equal(6400, Area(Path.RoundRectContour(Shaped(CornerShape.Square), 10)), 0.5);
    }

    [Theory]
    [InlineData(2f)]
    [InlineData(0.5f)]
    [InlineData(0f)]
    [InlineData(-0.5f)]
    [InlineData(-1f)]
    [InlineData(-2f)]
    [InlineData(float.NegativeInfinity)]
    public void ContoursNestAtEveryShape(float k)
    {
        var rect = new RoundRect(new RectF(0, 0, 200, 120), new CornerRadii(new Vector2(60, 40), new Vector2(30), new Vector2(20, 50), new Vector2(45)), new CornerShapes(CornerShape.Superellipse(k)));
        double previous = double.MaxValue;
        foreach (float inset in (float[])[-20, -8, 0, 6, 15, 35])
        {
            Path contour = Path.RoundRectContour(rect, inset);
            double area = Area(contour);
            Assert.InRange(area, 1, previous);
            previous = area;

            // It reaches the inset rectangle on every side, until thick insets let inward corners meet along a side.
            if (inset > 6 && k < 0)
            {
                continue;
            }

            RectF box = contour.TightBounds;
            Assert.Equal(inset, box.Left, 0.05);
            Assert.Equal(inset, box.Top, 0.05);
            Assert.Equal(200 - inset, box.Right, 0.05);
            Assert.Equal(120 - inset, box.Bottom, 0.05);
        }

        // Uneven and very thick borders stay inside the border box.
        Path thick = Path.RoundRectContour(rect, top: 2, right: 90, bottom: 40, left: 1);
        Assert.InRange(thick.TightBounds.Right, 0, 110.05f);
        Assert.InRange(thick.TightBounds.Bottom, 0, 80.05f);
    }

    [Fact]
    public void ShapedCornersReachBackendsAsPaths()
    {
        var shaped = new RoundRect(new RectF(4, 4, 56, 40), new CornerRadii(16), new CornerShapes(CornerShape.Scoop));
        var trace = new TraceCanvas(64, 64);
        trace.FillRoundRect(shaped, Rgba8.Black);
        trace.StrokeRoundRect(shaped, new Stroke(2), Rgba8.Black);
        trace.ClipRoundRect(shaped);
        Assert.DoesNotContain(trace.Calls, c => c.Contains("RoundRect", StringComparison.Ordinal));
        Assert.Contains(trace.Calls, c => c.StartsWith("ClipPath", StringComparison.Ordinal));

        // The raster canvas, and a recording saved as .egdr and played back, draw the path's pixels.
        static void Scene(Drawing.Canvas c, RoundRect r)
        {
            c.ClipRoundRect(r);
            c.FillRoundRect(r, Rgba8.Red);
            c.StrokeRoundRect(r, new Stroke(3), Rgba8.Black);
        }

        static void AsPaths(Drawing.Canvas c, RoundRect r)
        {
            c.ClipPath(Path.RoundRect(r));
            c.FillPath(Path.RoundRect(r), Rgba8.Red);
            c.StrokePath(Path.RoundRect(r), new Stroke(3), Rgba8.Black);
        }

        using Raster<Rgba8> direct = Advanced.Pixels.Draw(64, 64, c => Scene(c, shaped));
        using Raster<Rgba8> paths = Advanced.Pixels.Draw(64, 64, c => AsPaths(c, shaped));
        var recorder = new PictureRecorder(new RectF(0, 0, 64, 64));
        Scene(recorder, shaped);
        using var stream = new MemoryStream();
        recorder.Finish().Save(stream);
        stream.Position = 0;
        using Raster<Rgba8> replayed = Advanced.Pixels.Draw(64, 64, Picture.Load(stream).Playback);
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                Assert.Equal(paths.GetPixel(x, y), direct.GetPixel(x, y));
                Assert.Equal(paths.GetPixel(x, y), replayed.GetPixel(x, y));
            }
        }
    }

    private static IEnumerable<Vector2> Samples(Path path, bool curvesOnly = false)
    {
        Vector2[] points = path.Points.ToArray();
        PathVerb[] verbs = path.Verbs.ToArray();
        int p = 0;
        Vector2 current = default, first = default;
        foreach (PathVerb verb in verbs)
        {
            switch (verb)
            {
                case PathVerb.Move:
                    current = first = points[p++];
                    yield return current;
                    break;
                case PathVerb.Line:
                    current = points[p++];
                    if (!curvesOnly)
                    {
                        yield return current;
                    }

                    break;
                case PathVerb.Quad:
                    for (int i = 1; i <= 64; i++)
                    {
                        float t = i / 64f, u = 1 - t;
                        yield return (u * u * current) + (2 * u * t * points[p]) + (t * t * points[p + 1]);
                    }

                    current = points[p + 1];
                    p += 2;
                    break;
                case PathVerb.Cubic:
                    for (int i = 1; i <= 64; i++)
                    {
                        float t = i / 64f, u = 1 - t;
                        yield return (u * u * u * current) + (3 * u * u * t * points[p]) + (3 * u * t * t * points[p + 1]) + (t * t * t * points[p + 2]);
                    }

                    current = points[p + 2];
                    p += 3;
                    break;
                default:
                    current = first;
                    break;
            }
        }
    }

    // The shoelace area of the flattened contours, positive for clockwise on screen.
    private static double Area(Path path)
    {
        double area = 0;
        foreach (Path contour in path.Contours)
        {
            Vector2[] points = [.. Samples(contour)];
            for (int i = 0; i < points.Length; i++)
            {
                Vector2 a = points[i], b = points[(i + 1) % points.Length];
                area += (((double)a.X * b.Y) - ((double)a.Y * b.X)) / 2;
            }
        }

        return area;
    }
}
