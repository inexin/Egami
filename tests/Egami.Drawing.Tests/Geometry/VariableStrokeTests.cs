using System.Numerics;

using Egami.Pixels;

namespace Egami.Drawing.Tests.Geometry;

public class VariableStrokeTests
{
    private static readonly Path Wave = new PathBuilder().MoveTo(8, 30).CubicTo(20, 0, 40, 60, 56, 20).LineTo(40, 50).QuadTo(20, 60, 10, 40).ToPath();

    private static readonly WidthProfile Swell = WidthProfile.Create(new(0, 0.2f), new(0.4f, 1), new(1, 0));

    [Theory]
    [InlineData(LineCap.Butt)]
    [InlineData(LineCap.Round)]
    [InlineData(LineCap.Square)]
    public void AProfileOfOnesIsTheSameOutline(LineCap cap)
    {
        Stroke stroke = new(7) { Cap = cap };
        Stroke ones = stroke with { Widths = WidthProfile.Create(new(0, 1), new(1, 1)) };
        Assert.Equal(stroke.ToPath(Wave).Points.ToArray(), ones.ToPath(Wave).Points.ToArray());
    }

    [Theory]
    [InlineData(2, 9)]
    [InlineData(9, 2)]
    [InlineData(0, 8)]
    public void ATaperedLineCoversTheTwoEndCirclesAndTheLinesTouchingThem(float start, float end)
    {
        Stroke stroke = new(1) { Cap = LineCap.Round, Widths = WidthProfile.Create(new(0, 2 * start), new(1, 2 * end)) };
        stroke = stroke with { Widths = stroke.Widths! with { Interpolation = WidthInterpolation.Linear } };
        Path outline = stroke.ToPath(Path.Line(new Vector2(10, 20), new Vector2(50, 20)), 100);

        // The touching lines are L cos φ long, sin φ = Δr / L; the circles keep π ∓ 2φ of their edge.
        double sine = (end - start) / 40.0, tilt = Math.Asin(sine), line = 40 * Math.Sqrt(1 - (sine * sine));
        double area = ((start + end) * line) + (start * start * ((Math.PI / 2) - tilt)) + (end * end * ((Math.PI / 2) + tilt));
        Assert.Equal(area, Math.Abs(PathEffectTests.Area(outline)), 0.05);
    }

    [Theory]
    [InlineData(LineCap.Butt, 50)]
    [InlineData(LineCap.Square, 54)]
    public void FlatCapsEndAtTheEndsOwnWidth(LineCap cap, float right)
    {
        foreach ((float from, float to) in new[] { (2f, 8f), (8f, 8f), (20f, 8f) })
        {
            Stroke stroke = new(1) { Cap = cap, Widths = WidthProfile.Create(new(0, from), new(1, to)) };
            Path outline = stroke.ToPath(Path.Line(new Vector2(10, 20), new Vector2(50, 20)));
            Assert.Equal(right, outline.Points.ToArray().Max(p => p.X), 1e-4f);
            Assert.Equal(cap == LineCap.Butt ? 10 : 10 - (from / 2), outline.Points.ToArray().Min(p => p.X), 1e-4f);

            // A narrowing end is cut where the line touching its circle crosses the end line, a little further out than r.
            double sine = Math.Min(0, (to - from) / 2 / 40.0);
            double half = to / 2 / Math.Sqrt(1 - (sine * sine));
            Assert.Contains(outline.Points.ToArray(), p => Vector2.Distance(p, new Vector2(right, 20 + (float)(cap == LineCap.Butt ? half : to / 2))) < 1e-3f);
        }
    }

    [Theory]
    [InlineData(LineCap.Butt)]
    [InlineData(LineCap.Round)]
    [InlineData(LineCap.Square)]
    public void AWidthOfZeroEndsInAPoint(LineCap cap)
    {
        Stroke stroke = new(10) { Cap = cap, Widths = WidthProfile.Create(new(0, 1), new(1, 0)) };
        Path outline = stroke.ToPath(Path.Line(new Vector2(10, 20), new Vector2(50, 20)));
        Assert.Equal(50, outline.Points.ToArray().Max(p => p.X), 1e-4f);
        Assert.All(outline.Points.ToArray().Where(p => p.X > 49.999f), p => Assert.Equal(20, p.Y, 1e-3f));
    }

    [Fact]
    public void ACornerTakesTheJoinAtTheWidthThere()
    {
        Path corner = Path.Polygon([new(10, 50), new(50, 50), new(50, 10)], close: false);
        WidthProfile wide = WidthProfile.Create(new(0, 2), new(1, 2));
        Vector2 miter = new(58, 58);
        Assert.Contains((new Stroke(8) { Widths = wide }).ToPath(corner).Points.ToArray(), p => Vector2.Distance(p, miter) < 1e-3f);
        Assert.DoesNotContain((new Stroke(8) { Widths = wide, Join = LineJoin.Bevel }).ToPath(corner).Points.ToArray(), p => Vector2.Distance(p, miter) < 1);
        Assert.DoesNotContain((new Stroke(8) { Widths = wide, MiterLimit = 1.2f }).ToPath(corner).Points.ToArray(), p => Vector2.Distance(p, miter) < 1);
    }

    [Fact]
    public void AStepWidensAtOnceAndASmallerDiscAddsNothing()
    {
        Stroke step = new(4) { Widths = WidthProfile.Create(new(0, 1), new(0.5f, 1), new(0.5f, 5), new(1, 5)) };
        Path line = Path.Line(new Vector2(0, 0), new Vector2(100, 0));
        Vector2[] points = step.ToPath(line).Points.ToArray();

        // The wide disc at the step reaches back its radius.
        Assert.Equal(10, points.Max(p => p.Y), 1e-3f);
        Assert.Contains(points, p => p.X is > 40 and < 48 && p.Y > 3);
        Assert.DoesNotContain(points, p => p.X < 39 && p.Y > 2.001f);
    }

    [Theory]
    [InlineData(LineJoin.Miter)]
    [InlineData(LineJoin.Bevel)]
    [InlineData(LineJoin.Round)]
    public void AStopOnACornerLeavesItTheStrokesJoin(LineJoin join)
    {
        Path corner = new PathBuilder().MoveTo(0, 0).LineTo(100, 0).LineTo(100, 100).ToPath();
        WidthProfile profile = WidthProfile.Create(new(0, 1), new(0.5f, 2), new(1, 1)) with { Interpolation = WidthInterpolation.Linear };
        Path outline = new Stroke(10) { Join = join, Widths = profile }.ToPath(corner);

        // The radius at the corner is 10: the bevel passes 7 from it, the round join 10, the miter 14.
        Assert.Equal(join != LineJoin.Bevel, outline.Contains(new Vector2(106, -6)));
        Assert.Equal(join == LineJoin.Miter, outline.Contains(new Vector2(109, -9)));
    }

    [Theory]
    [InlineData(LineJoin.Miter, 1, 3)]
    [InlineData(LineJoin.Miter, 3, 1)]
    [InlineData(LineJoin.Bevel, 1, 3)]
    [InlineData(LineJoin.Bevel, 3, 1)]
    public void AStepOnACornerTakesTheJoinAtTheWiderWidth(LineJoin join, float before, float after)
    {
        Path corner = new PathBuilder().MoveTo(0, 0).LineTo(100, 0).LineTo(100, 100).ToPath();
        WidthProfile profile = WidthProfile.Create(new(0, before), new(0.5f, before), new(0.5f, after), new(1, after));
        Path outline = new Stroke(10) { Join = join, Widths = profile }.ToPath(corner);

        // The join has the radius 15 of the wider side; that side's disc rounds its own quarter.
        Assert.Equal(join == LineJoin.Miter, outline.Contains(new Vector2(113, -13)));
        Assert.True(outline.Contains(new Vector2(104, -4)));
        Assert.True(outline.Contains(before > after ? new Vector2(110, 9) : new Vector2(91, -10)));
    }

    [Fact]
    public void AClosedContourStepsAtItsStartWhenItsEndsDiffer()
    {
        Path circle = Path.Circle(new Vector2(50, 50), 30);
        Vector2 start = circle.Points[0];
        Stroke stroke = new(10) { Widths = WidthProfile.Create(new(0, 1), new(1, 0.2f)) };
        Path outline = stroke.ToPath(circle, 10);
        Assert.Equal(2, outline.Contours.Count);
        Assert.Contains(outline.Points.ToArray(), p => Vector2.Distance(p, start + ((start - new Vector2(50, 50)) / 30 * 5)) < 0.4f);
        Assert.Contains(outline.Points.ToArray(), p => Vector2.Distance(p, start + ((start - new Vector2(50, 50)) / 30 * 1)) < 0.4f);
    }

    [Theory]
    [InlineData(LineJoin.Miter, LineCap.Butt, 1f)]
    [InlineData(LineJoin.Round, LineCap.Round, 1f)]
    [InlineData(LineJoin.Bevel, LineCap.Square, 2.5f)]
    public void FilledOutlinesDrawTheStrokePixels(LineJoin join, LineCap cap, float scale)
    {
        Stroke stroke = new(9) { Join = join, Cap = cap, Widths = Swell };
        foreach (Path path in new[] { Wave, Path.Star(new Vector2(32, 32), 25, 10, 5), Path.Circle(new Vector2(30, 30), 18) })
        {
            byte[] stroked = Draw(c => c.StrokePath(path, stroke, Rgba8.Black), scale);
            byte[] filled = Draw(c => c.FillPath(stroke.ToPath(path, scale), Rgba8.Black), scale);
            Assert.Equal(stroked, filled);
        }
    }

    [Fact]
    public void ThinStrokesStillFollowTheProfile()
    {
        // 0.5 units at most: a constant pen this thin would draw as a hairline.
        Stroke stroke = new(0.5f) { Widths = WidthProfile.Create(new(0, 1), new(1, 0)) };
        byte[] pixels = Draw(c => c.DrawLine(new Vector2(4, 10.5f), new Vector2(60, 10.5f), stroke, Rgba8.Black), 1);
        Assert.InRange(255 - pixels[(10 * 64) + 8], 100, 135);
        Assert.InRange(255 - pixels[(10 * 64) + 56], 2, 20);
    }

    [Fact]
    public void DotsAndHairlinesIgnoreTheProfile()
    {
        Vector2[] points = [new(10, 10), new(30, 30)];
        Stroke pen = new(9) { Cap = LineCap.Round };
        Assert.Equal(
            Draw(c => c.DrawPoints(PointMode.Points, points, pen, Rgba8.Black), 1),
            Draw(c => c.DrawPoints(PointMode.Points, points, pen with { Widths = Swell }, Rgba8.Black), 1));
        Assert.Equal(
            Draw(c => c.StrokePath(Wave, Stroke.Hairline, Rgba8.Black), 1),
            Draw(c => c.StrokePath(Wave, Stroke.Hairline with { Widths = Swell }, Rgba8.Black), 1));
        Assert.True((Stroke.Hairline with { Widths = Swell }).ToPath(Wave).IsEmpty);
    }

    [Fact]
    public void AnEmptyContourIsADotOfTheStartsWidth()
    {
        Path dot = new PathBuilder().MoveTo(20, 20).LineTo(20, 20).ToPath();
        Stroke stroke = new(10) { Cap = LineCap.Round, Widths = WidthProfile.Create(new(0, 0.6f), new(1, 1)) };
        Assert.Equal(Math.PI * 9, Math.Abs(PathEffectTests.Area(stroke.ToPath(dot, 100))), 0.05);
        Assert.True((stroke with { Widths = WidthProfile.Create(new WidthStop(0, 0), new WidthStop(1, 1)) }).ToPath(dot).IsEmpty);
    }

    [Fact]
    public void SmoothWidthsStayBetweenTheirStops()
    {
        WidthProfile smooth = WidthProfile.Create(new(0, 2), new(0.3f, 10), new(0.35f, 10), new(0.4f, 2), new(1, 3));
        Path line = Path.Line(Vector2.Zero, new Vector2(200, 0));
        Vector2[] points = new Stroke(1) { Widths = smooth }.ToPath(line, 10).Points.ToArray();
        Assert.InRange(points.Max(p => p.Y), 4.99f, 5.001f);
        Assert.All(points.Where(p => p.X is > 2 and < 198), p => Assert.True(MathF.Abs(p.Y) > 0.9f, p.ToString()));
        Assert.NotEqual(points, new Stroke(1) { Widths = smooth with { Interpolation = WidthInterpolation.Linear } }.ToPath(line, 10).Points.ToArray());
    }

    [Fact]
    public void RandomPathsAndProfilesGiveFiniteOutlinesNearThePath()
    {
        Random random = new(19);
        for (int i = 0; i < 3000; i++)
        {
            float spread = i % 5 == 0 ? 1e-3f : i % 7 == 0 ? 1e5f : 100;
            Vector2 Next() => new((float)random.NextDouble() * spread, (float)random.NextDouble() * spread);
            PathBuilder builder = new PathBuilder().MoveTo(Next());
            for (int k = random.Next(1, 5); k > 0; k--)
            {
                _ = random.Next(5) switch
                {
                    0 => builder.LineTo(Next()),
                    1 => builder.QuadTo(Next(), Next()),
                    2 => builder.CubicTo(Next(), Next(), Next()),
                    3 => builder.Close(),
                    _ => builder.MoveTo(Next()).LineTo(Next()),
                };
            }

            Path path = builder.ToPath();
            float position = 0;
            WidthStop[] stops = new WidthStop[random.Next(1, 7)];
            for (int k = 0; k < stops.Length; k++)
            {
                position = random.Next(4) == 0 ? position : position + ((1 - position) * (float)random.NextDouble());
                stops[k] = new WidthStop(position, random.Next(4) == 0 ? 0 : (float)(random.NextDouble() * 3));
            }

            Stroke stroke = new((float)random.NextDouble() * spread / 3)
            {
                Cap = (LineCap)random.Next(3),
                Join = (LineJoin)random.Next(3),
                Widths = WidthProfile.Create(stops) with { Interpolation = (WidthInterpolation)random.Next(2) },
            };
            Path outline = stroke.ToPath(path, 4 / spread * 100);
            float widest = stroke.Width / 2 * stops.Max(s => s.Width) * (stroke.Join == LineJoin.Miter ? stroke.MiterLimit : 1.5f);
            float grown = (widest * 1.001f) + (spread * 1e-4f);
            RectF bounds = path.TightBounds;
            foreach (Vector2 p in outline.Points)
            {
                Assert.True(p.X >= bounds.X - grown && p.X <= bounds.Right + grown && p.Y >= bounds.Y - grown && p.Y <= bounds.Bottom + grown, $"{i}: {p} is outside {bounds} by more than {grown}");
            }
        }
    }

    [Fact]
    public void ProfilesCheckTheirStopsAndCompareByValue()
    {
        Assert.Throws<ArgumentException>(() => WidthProfile.Create());
        Assert.Throws<ArgumentException>(() => WidthProfile.Create(new WidthStop(-0.1f, 1)));
        Assert.Throws<ArgumentException>(() => WidthProfile.Create(new WidthStop(1.1f, 1)));
        Assert.Throws<ArgumentException>(() => WidthProfile.Create(new(0.5f, 1), new(0.4f, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WidthStop(float.NaN, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WidthStop(0, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WidthStop(0, float.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => Swell with { Interpolation = (WidthInterpolation)2 });
        WidthProfile same = WidthProfile.Create(new(0, 0.2f), new(0.4f, 1), new(1, 0));
        Assert.Equal(Swell, same);
        Assert.Equal(Swell.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(Swell, same with { Interpolation = WidthInterpolation.Linear });
        Assert.Equal(new Stroke(3) { Widths = Swell }, new Stroke(3) { Widths = same });
        Assert.Equal(3, Swell.Stops.Count);
    }

    private static byte[] Draw(Action<Drawing.Canvas> draw, float scale)
    {
        using Raster<Gray8> raster = Raster.Create(64, 64, new Gray8(255));
        using (RasterCanvas<Gray8> canvas = raster.CreateCanvas())
        {
            canvas.Scale(scale);
            draw(canvas);
        }

        byte[] pixels = new byte[64 * 64];
        raster.CopyPixelsTo(pixels);
        return pixels;
    }
}
