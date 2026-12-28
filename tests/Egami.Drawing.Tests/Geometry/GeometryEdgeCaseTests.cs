using System.Numerics;

namespace Egami.Drawing.Tests.Geometry;

/// <summary>Paths, strokes, effects and booleans at the edges of their input ranges.</summary>
public class GeometryEdgeCaseTests
{
    [Fact]
    public void BooleansKeepShapesWithHugeCoordinates()
    {
        Path everything = Path.Rect(new RectF(-1e20f, -1e20f, 2e20f, 2e20f));
        Path small = Path.Rect(new RectF(10, 10, 5, 5));
        // Contains measures "on the outline" by the path's size, so at this size contours are counted instead.
        Assert.Equal(everything.Bounds, everything.Simplify().Bounds);
        Assert.Equal(everything.Bounds, everything.Union(small).Bounds);
        Assert.Equal(2, everything.Difference(small).Contours.Count);
    }

    [Fact]
    public void BooleansKeepShapesWithATinyTolerance()
    {
        Path square = Path.Rect(new RectF(1000, 1000, 10, 10));
        Assert.True(square.Simplify(1e-17f).Contains(new Vector2(1005, 1005)));
    }

    [Fact]
    public void BooleansEndAtTheLargestCellNumbers()
    {
        // The width over the tolerance's cell is exactly 2^63.
        Path wide = Path.Rect(new RectF(0, 0, 9.223372e18f, 10));
        Assert.NotNull(wide.Simplify(2.5f));
    }

    [Fact]
    public void AClosedContourOfTwoPointsReturnsToItsFirstWidth()
    {
        Path line = new PathBuilder().MoveTo(0, 0).LineTo(100, 0).Close().ToPath();
        Path outline = new Stroke(20) { Widths = WidthProfile.PerPoint(0.2f, 1f) }.ToPath(line);
        Assert.False(outline.Contains(new Vector2(2, 8)));
        Assert.True(outline.Contains(new Vector2(97, 8)));
    }

    [Theory]
    [InlineData(LineCap.Butt)]
    [InlineData(LineCap.Square)]
    public void AClosedContourCoveredByOneDiscIsThatDisc(LineCap cap)
    {
        WidthProfile widths = WidthProfile.Create(new WidthStop(0, 1f), new WidthStop(0.5f, 0.1f), new WidthStop(1, 1f));
        Path outline = new Stroke(100) { Cap = cap, Widths = widths }.ToPath(Path.Rect(new RectF(0, 0, 10, 10)));
        Assert.True(outline.Contains(new Vector2(-45, 0)));
        Assert.False(outline.Contains(new Vector2(-45, -45)));
    }

    [Fact]
    public void ARoundCapOnALineLongerThanAFloatHoldsDoesNotThrow()
    {
        Path line = Path.Line(new Vector2(-3e38f, 0), new Vector2(3e38f, 0));
        Path outline = new Stroke(4) { Cap = LineCap.Round }.ToPath(line);
        Assert.False(outline.IsEmpty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APointOnAFlatCurvedEdgeIsInside(bool quadratic)
    {
        PathBuilder builder = new PathBuilder().MoveTo(0, 0).LineTo(10, 0).LineTo(10, 10);
        builder = quadratic ? builder.QuadTo(5, 10, 0, 10) : builder.CubicTo(7, 10, 3, 10, 0, 10);
        Path path = builder.Close().ToPath();
        Assert.True(path.Contains(new Vector2(5, 10)));
        Assert.True(path.Contains(new Vector2(0.5f, 10)));
        Assert.False(path.Contains(new Vector2(5, 10.01f)));
    }

    [Theory]
    [InlineData(100, 0, 0, 0, 100, 0.01f, 1)]
    [InlineData(289, 337, 58, 200, -635, -211.00002f, 10)]
    public void ArcToBetweenNearlyParallelLinesStaysFinite(float x, float y, float cx, float cy, float ex, float ey, float radius)
    {
        Path path = new PathBuilder().MoveTo(x, y).ArcTo(new Vector2(cx, cy), new Vector2(ex, ey), radius).ToPath();
        Assert.All(path.Points.ToArray(), p => Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y)));
    }

    [Fact]
    public void StampsOnAClosedContourDoNotDoubleAtTheStart()
    {
        Path dot = Path.Rect(new RectF(-1, -1, 2, 2));
        Path stamped = Path.Rect(new RectF(0, 0, 100, 100)).Apply(PathEffect.Stamp(dot, 10));
        Assert.Equal(40, stamped.Contours.Count);
    }

    [Fact]
    public void AMorphStampBendsTheClosingEdge()
    {
        Path square = new PathBuilder().MoveTo(0, -5).LineTo(20, -5).LineTo(20, 5).LineTo(0, 5).Close().ToPath();
        Path circle = Path.Circle(Vector2.Zero, 30);
        Path stamped = circle.Apply(PathEffect.Stamp(square, 1000, 0, StampStyle.Morph));

        // The closing edge runs across the circle's start, from 5 outside to 5 inside; the edges along the circle bend. Its points
        // are sent through the bend, so the contour has as many pieces for it as for the others.
        Assert.Equal(4 * 4, stamped.Verbs.ToArray().Count(v => v is PathVerb.Line or PathVerb.Quad or PathVerb.Cubic));
    }

    [Fact]
    public void TheWholeSegmentOfAClosedContourComesBackClosed()
    {
        Path triangle = Path.Polygon([new(0, 0), new(10, 0), new(0, 10)]);
        ContourMeasure contour = new PathMeasure(triangle).Contours[0];
        Path whole = contour.GetSegment(0, contour.Length);
        Assert.Equal(PathVerb.Close, whole.Verbs[^1]);
        Assert.Equal(PathVerb.Close, triangle.Verbs[^1]);
    }

    [Fact]
    public void InflateJoinsTheCornerOfAOneCurveContour()
    {
        Path teardrop = new PathBuilder().MoveTo(0, 0).CubicTo(30, -30, 30, 30, 0, 0).Close().ToPath();
        Path grown = teardrop.Inflate(4);
        Assert.True(grown.Contains(new Vector2(-2.5f, 0)));
    }

    [Fact]
    public void InflateJoinsTheCornerAfterAZeroLengthSegment()
    {
        Path square = new PathBuilder().MoveTo(0, 0).LineTo(0, 0).LineTo(10, 0).LineTo(10, 10).LineTo(0, 10).Close().ToPath();
        Path grown = square.Inflate(2);
        Assert.True(grown.Contains(new Vector2(-1, -1)));
    }

    [Fact]
    public void EdgesFromFarAwayKeepTheNearEdge()
    {
        RectF r = RectF.FromEdges(-1e8f, -1e9f, 99, 100);
        Assert.True(r.Right >= 99);
        Assert.True(r.Bottom >= 100);
    }

    [Fact]
    public void ARoundRectShrunkPastItsSizeIsEmpty()
    {
        RoundRect shrunk = new RoundRect(new RectF(0, 0, 10, 10), new CornerRadii(2)).Inflate(-8);
        Assert.True(shrunk.Bounds.IsEmpty);
        Assert.True(new RoundRect(new RectF(0, 0, 10, 10), new CornerRadii(2)).Inflate(-5).Bounds.IsEmpty);
    }

    [Fact]
    public void TightBoundsIsRightFromTwoThreads()
    {
        var paths = new Path[200_000];
        for (int i = 0; i < paths.Length; i++)
        {
            paths[i] = new PathBuilder().MoveTo(1, 2).LineTo(50, 6).LineTo(10, 40).ToPath();
        }

        // Both threads walk the same paths together, so one reads a path's bounds while the other is storing them.
        int wrong = 0;
        void Read()
        {
            foreach (Path path in paths)
            {
                if (path.TightBounds != new RectF(1, 2, 49, 38))
                {
                    Interlocked.Increment(ref wrong);
                }
            }
        }

        var other = new Thread(Read);
        other.Start();
        Read();
        other.Join();
        Assert.Equal(0, wrong);
    }
}
