using System.Numerics;

using Egami.Drawing.Geometry;
using Egami.Drawing.Tracing;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Geometry;

/// <summary>Profiles by distance, point and taper, uneven sides, dashes, backends that take no profile, files and tracing.</summary>
public class VariableStrokeProfileTests
{
    private static readonly Path Line = Path.Line(new Vector2(10, 40), new Vector2(110, 40));

    [Fact]
    public void DistancesAreFractionsOfTheContoursLength()
    {
        Stroke pen = new(10) { Cap = LineCap.Round };
        WidthProfile distances = WidthProfile.AtDistances(new(0, 0.2f), new(25, 1), new(-50, 1), new(-0f, 0.4f));
        WidthProfile fractions = WidthProfile.Create(new(0, 0.2f), new(0.25f, 1), new(0.5f, 1), new(1, 0.4f));
        Assert.Equal((pen with { Widths = fractions }).ToPath(Line).Points.ToArray(), (pen with { Widths = distances }).ToPath(Line).Points.ToArray());
        Assert.NotEqual(WidthProfile.AtDistances(new WidthStop(0, 1)), WidthProfile.AtDistances(new WidthStop(-0f, 1)));
        Assert.Throws<ArgumentException>(() => WidthProfile.AtDistances(new(-5, 1), new(5, 1)));
        Assert.Throws<ArgumentException>(() => WidthProfile.AtDistances(new(8, 1), new(5, 1)));
        Assert.Throws<ArgumentException>(() => WidthProfile.AtDistances(new(-2, 1), new(-5, 1)));
    }

    [Fact]
    public void ATaperEndsInPointsAndSharesAShortContour()
    {
        Stroke pen = new(10) { Cap = LineCap.Round, Widths = WidthProfile.Taper(20, 40, WidthInterpolation.Linear) };
        Path outline = pen.ToPath(Line, 10);
        Assert.Equal(10, outline.TightBounds.Left, 3);
        Assert.Equal(110, outline.TightBounds.Right, 3);
        Assert.Equal(45, HalfWidthAt(outline, 60) + 40, 1);
        Assert.Equal(2.58f, HalfWidthAt(outline, 20), 2);
        Assert.Equal(2.52f, HalfWidthAt(outline, 90), 2);

        // 30 units long: the tapers meet at a third, 10 units in.
        Path shorter = pen.ToPath(Path.Line(new Vector2(10, 40), new Vector2(40, 40)), 10);
        Assert.Equal(5, HalfWidthAt(shorter, 20), 1);
        Assert.Equal(2.58f, HalfWidthAt(shorter, 30), 2);

        Assert.Equal(pen.ToPath(Line).Points.ToArray(), (pen with { Widths = WidthProfile.Taper(20, 40, WidthInterpolation.Linear) }).ToPath(Line).Points.ToArray());
        Assert.Equal((pen with { Widths = null }).ToPath(Line).Points.ToArray(), (pen with { Widths = WidthProfile.Taper(0, 0) }).ToPath(Line).Points.ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => WidthProfile.Taper(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => WidthProfile.Taper(0, float.NaN));
    }

    [Fact]
    public void WidthsPerPointGoWithThePointsThroughEveryContour()
    {
        Path path = new PathBuilder().MoveTo(10, 20).LineTo(50, 20).LineTo(110, 20).MoveTo(10, 60).QuadTo(60, 60, 110, 60).ToPath();
        Stroke pen = new(10) { Widths = WidthProfile.PerPoint(0.4f, 1.6f, 0.8f, 2, 0.2f) with { Interpolation = WidthInterpolation.Linear } };
        Path outline = pen.ToPath(path, 10);
        Assert.Equal(2.02f, HalfWidthAt(outline, 10, 20), 2);
        Assert.Equal(8, HalfWidthAt(outline, 50, 20), 1);
        Assert.Equal(4.01f, HalfWidthAt(outline, 110, 20), 2);
        Assert.Equal(10, HalfWidthAt(outline, 10, 60), 2);
        Assert.Equal(1, HalfWidthAt(outline, 110, 60), 2);

        // Too few widths: the last goes on. A closed contour comes back to its first.
        Path closed = Path.Polygon([new(20, 20), new(100, 20), new(100, 90), new(20, 90)]);
        Path round = new Stroke(10) { Widths = WidthProfile.PerPoint(0.4f, 2) }.ToPath(closed, 10);
        Assert.Equal(2, HalfWidthAt(round, 20, 20, along: Vector2.UnitY, side: -1), 0);
        Assert.Throws<ArgumentException>(() => WidthProfile.PerPoint());
        Assert.Throws<ArgumentOutOfRangeException>(() => WidthProfile.PerPoint(-1));
    }

    [Fact]
    public void PairsOfAListOfPointsTakeTheirOwnWidths()
    {
        Vector2[] points = [new(10, 10), new(50, 10), new(10, 40), new(50, 40)];
        Stroke pen = new(10) { Widths = WidthProfile.PerPoint(0.2f, 0.6f, 1.2f, 2) };
        Assert.Equal(
            Draw(c => c.DrawPoints(PointMode.Lines, points, pen, Rgba8.Black)),
            Draw(c =>
            {
                c.DrawLine(points[0], points[1], pen with { Widths = WidthProfile.PerPoint(0.2f, 0.6f) }, Rgba8.Black);
                c.DrawLine(points[2], points[3], pen with { Widths = WidthProfile.PerPoint(1.2f, 2) }, Rgba8.Black);
            }));
    }

    [Theory]
    [InlineData(LineCap.Butt)]
    [InlineData(LineCap.Round)]
    [InlineData(LineCap.Square)]
    public void EachSideHasItsOwnWidth(LineCap cap)
    {
        // Left of travel along +x is up (−y): 2 up, 8 down.
        Stroke pen = new(10) { Cap = cap, Widths = WidthProfile.Create(new WidthStop(0, 0.2f, 0.8f), new WidthStop(1, 0.2f, 0.8f)) };
        RectF bounds = pen.ToPath(Line, 100).TightBounds;
        Assert.Equal(38, bounds.Top, 3);
        Assert.Equal(48, bounds.Bottom, 3);

        // Both caps reach half the whole width past the ends.
        float reach = cap == LineCap.Butt ? 0 : 5;
        Assert.Equal(10 - reach, bounds.Left, 2);
        Assert.Equal(110 + reach, bounds.Right, 2);
        WidthStop stop = new(0, 0.2f, 0.8f);
        Assert.Equal(1, stop.Width, 6);
        Assert.Equal(new WidthStop(0, 1), new WidthStop(0, 0.5f, 0.5f));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WidthStop(0, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WidthStop(0, float.MaxValue, float.MaxValue));
    }

    [Fact]
    public void ASideOfNoWidthStaysOnThePath()
    {
        Path wave = new PathBuilder().MoveTo(10, 40).CubicTo(40, 0, 80, 80, 110, 40).ToPath();
        Stroke pen = new(10) { Widths = WidthProfile.Create(new WidthStop(0, 0, 1), new WidthStop(1, 0, 1)) };
        Path outline = pen.ToPath(Line, 10);
        Assert.Equal(40, outline.TightBounds.Top, 3);
        Assert.Equal(50, outline.TightBounds.Bottom, 3);
        Assert.False(pen.ToPath(wave).IsEmpty);
    }

    [Fact]
    public void DashesTakeTheWidthsOfTheStretchTheyComeFrom()
    {
        Stroke pen = new(10)
        {
            Dash = new DashPattern([20, 20]),
            Widths = WidthProfile.Create(new(0, 0.4f), new(1, 2)) with { Interpolation = WidthInterpolation.Linear },
        };
        Path outline = pen.ToPath(Line, 10);

        // The envelope of the discs stands a little outside the radius where the width changes.
        // Dashes from 0 to 20, 40 to 60 and 80 to 100 of a line that goes from 4 to 20 wide.
        Assert.Equal(2.01f, HalfWidthAt(outline, 10), 2);
        Assert.Equal(5.2f, HalfWidthAt(outline, 50), 1);
        Assert.Equal(6.8f, HalfWidthAt(outline, 70), 1);
        Assert.False(outline.Contains(new Vector2(40, 40)));
        Assert.Equal(Draw(c => c.StrokePath(Line, pen, Rgba8.Black)), Draw(c => c.FillPath(outline, Rgba8.Black)));

        // Dashes of no length are dots as wide as the line there; a pattern too long for dashes draws solid.
        Path dots = (pen with { Cap = LineCap.Round, Dash = new DashPattern([0, 50]) }).ToPath(Line, 10);
        Assert.Equal(3, dots.Contours.Count);
        Stroke solid = pen with { Dash = new DashPattern([1e-6f, 1e-6f]) };
        Assert.Equal((pen with { Dash = null }).ToPath(Line).Points.ToArray(), solid.ToPath(Line).Points.ToArray());
    }

    [Fact]
    public void DashesCountPointsThroughEveryContour()
    {
        Path path = new PathBuilder().MoveTo(10, 20).LineTo(50, 20).MoveTo(10, 60).LineTo(50, 60).ToPath();
        Stroke pen = new(10) { Dash = new DashPattern([100, 1]), Widths = WidthProfile.PerPoint(0.4f, 0.4f, 2, 2) };
        Path outline = pen.ToPath(path, 10);
        Assert.Equal(2, HalfWidthAt(outline, 30, 20), 2);
        Assert.Equal(10, HalfWidthAt(outline, 30, 60), 2);
    }

    [Theory]
    [InlineData(LineCap.Round, LineJoin.Miter)]
    [InlineData(LineCap.Butt, LineJoin.Round)]
    [InlineData(LineCap.Square, LineJoin.Bevel)]
    public void OtherBackendsFillTheOutlineAsCurves(LineCap cap, LineJoin join)
    {
        Path path = new PathBuilder().MoveTo(10, 90).CubicTo(20, -10, 80, 140, 100, 40).LineTo(115, 100).ToPath();
        Stroke pen = new(14) { Cap = cap, Join = join, Widths = WidthProfile.Create(new(0, 0.3f), new(0.5f, 1), new(1, 0.1f)) };
        FillCanvas canvas = new();
        canvas.StrokePath(path, pen, Rgba8.Black);
        Path fill = Assert.Single(canvas.Fills);
        Assert.Contains(PathVerb.Cubic, fill.Verbs.ToArray());
        Assert.True(fill.Points.Length * 4 <= pen.ToPath(path, 40).Points.Length, $"{fill.Points.Length} points");

        byte[] direct = Draw(c => c.StrokePath(path, pen, Rgba8.Black), 0.005f);
        byte[] filled = Draw(c => c.FillPath(fill, Rgba8.Black), 0.005f);
        Assert.InRange(direct.Zip(filled).Count(p => Math.Abs(p.First - p.Second) > 2), 0, direct.Length / 1000);
    }

    [Fact]
    public void OtherBackendsGetEveryStrokedShapeAsAFill()
    {
        Stroke pen = new(6) { Widths = WidthProfile.Taper(10, 10) };
        FillCanvas canvas = new();
        canvas.StrokeRect(new RectF(10, 10, 40, 30), pen, Rgba8.Black);
        canvas.StrokeRoundRect(new RoundRect(new RectF(10, 10, 40, 30), 5), pen, Rgba8.Black);
        canvas.StrokeOval(new RectF(10, 10, 40, 30), pen, Rgba8.Black);
        canvas.StrokeCircle(new Vector2(40, 40), 20, pen, Rgba8.Black);
        canvas.StrokeArc(new RectF(10, 10, 40, 30), 0, 200, pen, Rgba8.Black);
        canvas.DrawLine(Vector2.Zero, new Vector2(50, 50), pen, Rgba8.Black);
        canvas.DrawPoints(PointMode.Polygon, [new(0, 0), new(20, 30), new(40, 0)], pen, Rgba8.Black);
        Assert.Equal(7, canvas.Fills.Count);
        Assert.Equal(0, canvas.Strokes);

        canvas.DrawPoints(PointMode.Points, [new(5, 5)], pen, Rgba8.Black);
        canvas.StrokePath(Line, pen with { Widths = null }, Rgba8.Black);
        Assert.Equal(2, canvas.Strokes);
    }

    [Fact]
    public void PictureFilesKeepTheProfileAndOlderReadersFillTheOutline()
    {
        Stroke pen = new(8) { Cap = LineCap.Round, Dash = new DashPattern([30, 6]) };
        PictureRecorder recorder = new(new RectF(0, 0, 128, 128));
        recorder.StrokeRect(new RectF(10, 10, 50, 40), pen with { Widths = WidthProfile.Create(new(0, 0.2f, 0.9f), new(1, 1, 0)) }, Rgba8.Black);
        recorder.StrokeRoundRect(new RoundRect(new RectF(70, 10, 50, 40), 8), pen with { Widths = WidthProfile.AtDistances(new(0, 0), new(20, 1)) }, Rgba8.Black);
        recorder.StrokeOval(new RectF(10, 60, 50, 40), pen with { Widths = WidthProfile.PerPoint(0.2f, 1, 0.2f, 1, 0.2f) }, Rgba8.Black);
        recorder.StrokePath(Line, pen with { Widths = WidthProfile.Taper(30, 40) }, Rgba8.Black);
        recorder.DrawPoints(PointMode.Lines, [new(70, 70), new(120, 80), new(70, 90), new(120, 100)], pen with { Widths = WidthProfile.PerPoint(1, 0.2f, 0.2f, 1) }, Rgba8.Black);
        recorder.DrawPoints(PointMode.Polygon, [new(10, 120), new(60, 105), new(120, 120)], pen with { Widths = WidthProfile.Taper(20, 20) }, Rgba8.Black);
        Picture picture = recorder.Finish();

        using MemoryStream file = new();
        picture.Save(file);
        byte[] bytes = file.ToArray();
        file.Position = 0;
        Picture loaded = Picture.Load(file);
        Assert.Equal(Draw(c => c.DrawPicture(picture)), Draw(c => c.DrawPicture(loaded)));
        using MemoryStream again = new();
        loaded.Save(again);
        Assert.Equal(bytes, again.ToArray());

        // What a 1.1 reader sees: the WDTH chunk skipped.
        byte[] older = Without(bytes, "WDTH"u8);
        Assert.True(older.Length < bytes.Length);
        byte[] outlines = Draw(c => c.DrawPicture(Picture.Load(new MemoryStream(older))));
        byte[] strokes = Draw(c => c.DrawPicture(picture));
        Assert.InRange(strokes.Zip(outlines).Count(p => Math.Abs(p.First - p.Second) > 40), 0, strokes.Length / 200);
    }

    [Fact]
    public void DamagedStrokeEntriesAreRejected()
    {
        PictureRecorder recorder = new(new RectF(0, 0, 128, 128));
        recorder.StrokePath(Line, new Stroke(8) { Widths = WidthProfile.Taper(30, 40) }, Rgba8.Black);
        using MemoryStream file = new();
        recorder.Finish().Save(file);
        byte[] bytes = file.ToArray();
        Random random = new(19);
        for (int i = 0; i < 3000; i++)
        {
            byte[] damaged = [.. bytes];
            for (int k = random.Next(1, 4); k > 0; k--)
            {
                damaged[random.Next(12, damaged.Length)] = (byte)random.Next(256);
            }

            try
            {
                Picture.Load(new MemoryStream(damaged));
            }
            catch (EgamiException)
            {
            }
        }
    }

    [Fact]
    public void RandomProfilesOfEveryKindGiveFiniteOutlinesNearThePath()
    {
        Random random = new(1912);
        float Any(float most) => random.Next(5) == 0 ? 0 : (float)random.NextDouble() * most;
        for (int i = 0; i < 1500; i++)
        {
            float spread = i % 5 == 0 ? 1e-3f : i % 7 == 0 ? 1e4f : 100;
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
            WidthStop Stop(float position) => new(position, Any(1.5f), Any(1.5f));
            WidthProfile profile = random.Next(4) switch
            {
                0 => WidthProfile.Create(Stop(0), Stop(Any(1)), Stop(1)),
                1 => WidthProfile.AtDistances(Stop(0), Stop(Any(spread)), Stop(-Any(spread)), Stop(-0f)),
                2 => WidthProfile.PerPoint([.. Enumerable.Range(0, random.Next(1, 9)).Select(_ => Any(3))]),
                _ => WidthProfile.Taper(Any(spread), Any(spread)),
            };
            float[] dashes = [spread * (0.01f + Any(0.3f)), spread * (0.01f + Any(0.3f))];
            Stroke stroke = new((float)random.NextDouble() * spread / 3)
            {
                Cap = (LineCap)random.Next(3),
                Join = (LineJoin)random.Next(3),
                Widths = profile with { Interpolation = (WidthInterpolation)random.Next(2) },
                Dash = random.Next(3) == 0 ? new DashPattern(dashes, Any(spread)) : null,
            };
            float widest = stroke.Width / 2 * MathF.Max(1, 2 * profile.Stops.Max(s => MathF.Max(s.Left, s.Right)));
            float grown = (widest * MathF.Max(stroke.MiterLimit, 1.5f) * 1.001f) + (spread * 1e-3f);
            RectF bounds = path.TightBounds;
            bool Near(Vector2 p) => p.X >= bounds.X - grown && p.X <= bounds.Right + grown && p.Y >= bounds.Y - grown && p.Y <= bounds.Bottom + grown;

            Path outline = stroke.ToPath(path, 4 / spread * 100);
            Assert.All(outline.Points.ToArray(), p => Assert.True(Near(p), $"{i}: {p} is outside {bounds} by more than {grown}"));

            // The curves other backends get: their control points may stand a little further out than the curve itself.
            if (i % 3 == 0)
            {
                FillCanvas canvas = new();
                canvas.StrokePath(path, stroke, Rgba8.Black);
                foreach (Path fill in canvas.Fills)
                {
                    Assert.All(fill.Points.ToArray(), p => Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y), $"{i}: {p}"));
                    RectF tight = fill.TightBounds;
                    Assert.True(fill.IsEmpty || (Near(new Vector2(tight.X, tight.Y)) && Near(new Vector2(tight.Right, tight.Bottom))), $"{i}: fitted {tight} is outside {bounds} by more than {grown}");
                }
            }
        }
    }

    [Fact]
    public void ATracedCentreLineKeepsAWidthThatChanges()
    {
        using Raster<Rgba8> raster = Raster.Create(200, 80, Rgba8.White);
        using (RasterCanvas<Rgba8> canvas = raster.CreateCanvas())
        {
            canvas.DrawLine(new Vector2(20, 25), new Vector2(180, 25), new Stroke(16) { Cap = LineCap.Round, Widths = WidthProfile.Create(new(0, 0.3f), new(1, 1)) }, Rgba8.Black);
            canvas.DrawLine(new Vector2(20, 60), new Vector2(180, 60), new Stroke(8) { Cap = LineCap.Round }, Rgba8.Black);
        }

        TraceResult result = raster.Trace(new TraceOptions { Mode = TraceMode.Centerline, IgnoreWhite = true });
        TracedShape tapered = Assert.Single(result.Shapes, s => s.Path.TightBounds.Y < 40);
        TracedShape even = Assert.Single(result.Shapes, s => s.Path.TightBounds.Y > 40);
        Assert.Null(even.Widths);
        Assert.NotNull(tapered.Widths);
        float[] widths = [.. tapered.Widths!.Stops.Select(s => s.Width * tapered.StrokeWidth)];
        Assert.InRange(widths.Min(), 3.5f, 7);
        Assert.InRange(widths.Max(), 14, 17.5f);
        Assert.All(raster.Trace(new TraceOptions { Mode = TraceMode.Centerline, IgnoreWhite = true, StrokeWidth = 5 }).Shapes, s => Assert.Null(s.Widths));
    }

    /// <summary>The distance from a horizontal line at <paramref name="y"/> to the outline's edge below it at <paramref name="x"/>.</summary>
    private static float HalfWidthAt(Path outline, float x, float y = 40, Vector2? along = null, int side = 1)
    {
        Vector2 step = (along ?? Vector2.UnitY) * side, at = new Vector2(x, y);
        float low = 0, high = 40;

        // Just inside the ends, where an outline's own edge is not a tie.
        at.X += x <= 10 ? 1e-3f : x >= 110 ? -1e-3f : 0;
        for (int i = 0; i < 24; i++)
        {
            float middle = (low + high) / 2;
            (low, high) = outline.Contains(at + (middle * step)) ? (middle, high) : (low, middle);
        }

        return low;
    }

    private static byte[] Draw(Action<Drawing.Canvas> draw, float tolerance = 0.1f)
    {
        using Raster<Rgba8> raster = Raster.Create(128, 128, default(Rgba8));
        using (RasterCanvas<Rgba8> canvas = raster.CreateCanvas(new CanvasOptions { Tolerance = tolerance }))
        {
            draw(canvas);
        }

        Rgba8[] pixels = new Rgba8[128 * 128];
        raster.CopyPixelsTo(pixels);
        return [.. pixels.Select(p => p.A)];
    }

    // The file without its chunks of one type.
    private static byte[] Without(byte[] file, ReadOnlySpan<byte> type)
    {
        List<byte> kept = [.. file.AsSpan(0, 12)];
        for (int at = 12; at < file.Length;)
        {
            int length = 8 + BitConverter.ToInt32(file, at + 4);
            if (!file.AsSpan(at, 4).SequenceEqual(type))
            {
                kept.AddRange(file.AsSpan(at, length));
            }

            at += length;
        }

        return [.. kept];
    }

    /// <summary>A backend like a PDF or SVG writer: it takes no width profile.</summary>
    private sealed class FillCanvas() : Drawing.Canvas(128, 128)
    {
        public List<Path> Fills { get; } = [];

        public int Strokes { get; private set; }

        protected override void OnClipPath(Path path, ClipOp op, bool antialias)
        {
        }

        protected override void OnDrawPath(Path path, Stroke? stroke, Paint paint)
        {
            if (stroke is null)
            {
                Fills.Add(path);
            }
            else
            {
                Strokes++;
            }
        }

        protected override void OnDrawImage(Raster image, RectF source, RectF destination, SamplingOptions sampling, Paint? paint)
        {
        }
    }
}
