using System.Buffers;
using System.Numerics;

using Egami.Colors;
using Egami.Drawing.Tests.Canvas;
using Egami.Fonts;
using Egami.Fonts.Layout;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing.Tests;

/// <summary>Smaller things the canvas, paths, paints and saved pictures promise.</summary>
public class DrawingBehaviorTests
{
    private static readonly RgbaF32 Red = new(1, 0, 0, 1);
    private static readonly RgbaF32 Blue = new(0, 0, 1, 1);
    private static readonly RgbaF32 White = new(1, 1, 1, 1);

    [Theory]
    [InlineData(PixelOffset.Half)]
    [InlineData(PixelOffset.None)]
    public void ABevelLiesWhereTheShapeIsFilled(PixelOffset offset)
    {
        CanvasOptions options = new() { PixelOffset = offset };
        Path square = Path.Rect(new RectF(10, 10, 20, 20));
        using Raster<Rgba8> filled = Draw(40, 40, c => c.FillPath(square, White), options);
        using Raster<Rgba8> flat = Draw(40, 40, c => c.FillBevel(square, new SolidPaint(White), new Bevel()), options);
        using Raster<Rgba8> drawn = Draw(40, 40, c => c.DrawBevel(square, new Bevel()), options);

        for (int y = 0; y < 40; y++)
        {
            for (int x = 0; x < 40; x++)
            {
                Assert.Equal(filled.Row(y)[x].A, flat.Row(y)[x].A);
                if (filled.Row(y)[x].A == 0)
                {
                    Assert.Equal(0, drawn.Row(y)[x].A);
                }
            }
        }
    }

    [Fact]
    public void ABevelOnAnInkCanvasLiesWhereTheShapeIsFilled()
    {
        InkCanvasOptions options = new() { Drawing = new() { PixelOffset = PixelOffset.None } };
        Path square = Path.Rect(new RectF(10, 10, 20, 20));
        using InkRaster filled = Fill(c => c.FillPath(square, White));
        using InkRaster bevelled = Fill(c => c.FillBevel(square, new SolidPaint(White), new Bevel()));

        for (int y = 0; y < 40; y++)
        {
            Assert.Equal(filled.Alpha.Row8(y).ToArray(), bevelled.Alpha.Row8(y).ToArray());
        }

        InkRaster Fill(Action<InkCanvas> draw)
        {
            InkRaster raster = new(InkSet.FromProfile(ColorProfile.Fogra39), 40, 40);
            using InkCanvas canvas = new(raster, options);
            draw(canvas);
            return raster;
        }
    }

    [Theory]
    [InlineData(1002)]
    [InlineData(1020)]
    public void ACornerArcOfAHugeRadiusLeavesAndMeetsItsLines(float rise)
    {
        Vector2 corner = new(1000, 1000), end = corner + new Vector2(1000, rise);

        Path path = new PathBuilder().MoveTo(0, 0).ArcTo(corner, end, 1e7f).ToPath();

        // The start, the line's end, then one cubic: its handles lie along the two lines.
        ReadOnlySpan<Vector2> points = path.Points;
        Assert.Equal(5, points.Length);
        Assert.InRange(points[2].Y - points[2].X, -0.05f, 0.05f);
        Vector2 along = Vector2.Normalize(end - corner), off = points[3] - corner;
        Assert.InRange((off.X * along.Y) - (off.Y * along.X), -0.05f, 0.05f);
    }

    [Fact]
    public void AThinGdiPlusPenDrawsNoDotsWithSquareCaps()
    {
        CanvasOptions options = new() { Antialiasing = Antialiasing.GdiPlus };
        Path line = new PathBuilder().MoveTo(2, 2).LineTo(18, 18).ToPath();
        using Raster<Rgba8> square = Dots(LineCap.Square);
        using Raster<Rgba8> round = Dots(LineCap.Round);

        AssertClose(round, square, 0);

        Raster<Rgba8> Dots(LineCap cap)
            => Draw(20, 20, c => c.StrokePath(line, new Stroke(1) { Cap = cap, Dash = new DashPattern([0, 4]) }, new SolidPaint(White)), options);
    }

    [Fact]
    public void AMeshDrawnThroughAnImageReturnsItsMemory()
    {
        Backend backend = new();
        backend.DrawMesh(new Mesh(MeshMode.Triangles, [new(1, 1), new(30, 1), new(1, 30)], [Red, Red, Red]), new SolidPaint(White));

        Raster image = Assert.Single(backend.Images);
        Assert.Throws<ObjectDisposedException>(() =>
        {
            _ = ((Raster<RgbaF32>)image).Row(0).Length;
        });
    }

    [Fact]
    public void ADisposedCanvasDrawsNoTextLayout()
    {
        FontCollection fonts = new();
        fonts.Add(SyntheticFont.Build(1000, [SyntheticFont.Box(0, 0, 500, 500)]));
        TextStyle style = new() { FontFamilies = [fonts.Families[0]], Size = 10 };
        TextLayout layout = Paragraph.Create("A", new ParagraphStyle { DefaultStyle = style }).Layout(100);
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(20, 20);
        RasterCanvas<Rgba8> canvas = raster.CreateCanvas();
        canvas.Dispose();

        Assert.Throws<ObjectDisposedException>(() => canvas.DrawTextLayout(layout, Vector2.Zero));
    }

    [Fact]
    public void AClipFarPastTheCanvasKeepsEverything()
    {
        using Raster<Rgba8> drawn = Draw(20, 20, c =>
        {
            c.Scale(4);
            RectF everywhere = new(-1e38f, -1e38f, 2e38f, 2e38f);
            Assert.False(c.QuickReject(new RectF(0, 0, 4, 4)));
            c.ClipRect(everywhere);
            Assert.False(c.QuickReject(everywhere));
            Assert.False(c.QuickReject(new RectF(0, 0, 4, 4)));
            c.FillRect(new RectF(0, 0, 4, 4), White);
        });

        Assert.Equal(255, drawn.Row(8)[8].A);
    }

    [Fact]
    public void AVeryWideRectangleRoundsOutToOneThatIsNotEmpty()
    {
        Rect rounded = new RectF(-2e9f, 0, 4e9f, 10).RoundOut();

        Assert.False(rounded.IsEmpty);
        Assert.True(rounded.Width > 1_000_000_000);
        Assert.Equal(10, rounded.Height);
    }

    [Fact]
    public void ABitmapGlyphIsSampledForTheSizeItCoversOnTheCanvas()
    {
        using Raster<Rgba8> stripes = Raster.Create(64, 64, new Rgba8(255, 255, 255, 255));
        for (int y = 0; y < 64; y++)
        {
            for (int x = 0; x < 64; x += 3)
            {
                stripes.Row(y)[x] = new Rgba8(0, 0, 0, 255);
            }
        }

        using MemoryStream png = new();
        stripes.Save(png, "png");
        BitmapColorGlyph glyph = new(1, ColorGlyphFormats.Sbix, png.ToArray(), BitmapGlyphEncoding.Png, 64, 64, 64, new GlyphExtents(0, 0, 1000, 1000));
        Typeface face = SyntheticFont.Build(1000, [SyntheticFont.Box(0, 0, 1000, 1000)]);

        // Both cover 16 pixels: one by its font size, one by its size and the canvas's scale together.
        using Raster<Rgba8> small = Draw(16, 16, c => ColorGlyphDrawing.Draw(c, new Font(face, 16), face, glyph, new Vector2(0, 16), new SolidPaint(White)));
        using Raster<Rgba8> scaled = Draw(16, 16, c =>
        {
            c.Scale(0.125f);
            ColorGlyphDrawing.Draw(c, new Font(face, 128), face, glyph, new Vector2(0, 128), new SolidPaint(White));
        });

        AssertClose(small, scaled, 2);
    }

    [Theory]
    [InlineData(0, 0, 500, 0, 0, 0)]
    [InlineData(0, 0, 0, 0, 100, 500)]
    [InlineData(0, 0, 3, 1, 9, 3)]
    public void AnIllFormedColorGradientDrawsNothing(int x0, int y0, int x1, int y1, int x2, int y2)
    {
        byte[] fill = Linear(x0, y0, x1, y1, x2, y2);
        Typeface face = SyntheticFont.Build(1000, [SyntheticFont.Box(0, 0, 1000, 1000)], "A", transforms: 0, fill: fill);
        Assert.True(face.TryGetColorGlyph(face.GetGlyph('C'), null, out ColorGlyph? color));

        using Raster<Rgba8> drawn = Draw(100, 100, c => ColorGlyphDrawing.Draw(c, new Font(face, 100), face, color, new Vector2(0, 100), new SolidPaint(White)));

        Assert.Equal(0, drawn.Row(50)[50].A);
    }

    [Fact]
    public void AForegroundGradientWithABlurIsBlurredOnce()
    {
        Typeface face = SyntheticFont.Build(1000, [SyntheticFont.Box(200, 200, 800, 800)], "A", transforms: 0, fill: SyntheticFont.Solid(0xFFFF), clip: 1000);
        Assert.True(face.TryGetColorGlyph(face.GetGlyph('C'), null, out ColorGlyph? color));
        LinearGradient gradient = new(Vector2.Zero, new Vector2(100, 0), new GradientStop(0, Red), new GradientStop(1, Blue)) { Blur = new MaskBlur(4) };
        Backend backend = new();

        ColorGlyphDrawing.Draw(backend, new Font(face, 100), face, color, new Vector2(0, 100), gradient);

        // The glyph's layer blurs; the fill inside it does not blur again.
        Assert.Null(Assert.Single(backend.Paints).Blur);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADashOfNoLengthTurnsItsSquareCapsWithTheLine(bool profiled)
    {
        Stroke stroke = new(10) { Cap = LineCap.Square, Dash = new DashPattern([0, 20]) };
        if (profiled)
        {
            stroke = stroke with { Widths = WidthProfile.Create(new WidthStop(0, 1), new WidthStop(1, 0.999f)) };
        }

        using Raster<Rgba8> drawn = Draw(60, 60, c => c.StrokePath(new PathBuilder().MoveTo(0, 0).LineTo(60, 60).ToPath(), stroke, new SolidPaint(White)));

        // The dot 20 along the diagonal, at 14.14: turned, its square reaches along x and not into its axis-aligned corner.
        Assert.True(drawn.Row(14)[20].A > 150);
        Assert.Equal(0, drawn.Row(18)[18].A);
    }

    [Fact]
    public void ADashOfNoLengthFarFromTheOriginStaysASmallSquare()
    {
        const float Far = 6_600_000;
        Stroke stroke = new(2) { Cap = LineCap.Square, Dash = new DashPattern([0, 10]) };

        Path outline = stroke.ToPath(new PathBuilder().MoveTo(Far, Far).LineTo(Far + 20, Far).ToPath());

        Assert.All(outline.Contours, dot => Assert.True(dot.TightBounds.Width <= 3, $"{dot.TightBounds.Width}"));
    }

    [Fact]
    public void AProfiledDashedContourOfNoLengthIsADot()
    {
        Stroke stroke = new(8)
        {
            Cap = LineCap.Round,
            Dash = new DashPattern([4, 4]),
            Widths = WidthProfile.Create(new WidthStop(0, 1), new WidthStop(1, 0.5f)),
        };

        using Raster<Rgba8> drawn = Draw(20, 20, c => c.StrokePath(new PathBuilder().MoveTo(10, 10).LineTo(10, 10).ToPath(), stroke, new SolidPaint(White)));

        Assert.Equal(255, drawn.Row(10)[10].A);
    }

    [Theory]
    [InlineData("M5.5,5.5 L5.5,5.5 L15.5,5.5", "M5.5,5.5 L15.5,5.5")]
    [InlineData("M5.5,5.5 L15.5,5.5 L15.5,5.5", "M5.5,5.5 L15.5,5.5")]
    [InlineData("M5.5,5.5 L5.5,5.5 L5.5,5.5", "M5.5,5.5 L5.5,5.5")]
    public void ARepeatedPointDoesNotChangeAHairline(string repeated, string plain)
    {
        Stroke hairline = new(0) { Cap = LineCap.Square };
        using Raster<Rgba8> first = Draw(20, 12, c => c.StrokePath(Path.ParseSvg(repeated), hairline, new SolidPaint(White)));
        using Raster<Rgba8> second = Draw(20, 12, c => c.StrokePath(Path.ParseSvg(plain), hairline, new SolidPaint(White)));

        Assert.NotEqual(0, second.Row(5)[5].A);
        AssertClose(first, second, 0);
    }

    [Fact]
    public void AnAndroidNinePatchMayMarkItsLayoutBounds()
    {
        Rgba8 black = new(0, 0, 0, 255), red = new(255, 0, 0, 255);
        using Raster<Rgba8> file = Raster.Create<Rgba8>(8, 8);
        file.Row(0)[3] = black;
        file.Row(3)[0] = black;
        file.Row(7)[1] = red;
        file.Row(1)[7] = red;

        (Raster inner, Lattice lattice, _) = NinePatch.FromAndroid(file);
        using (inner)
        {
            Assert.Equal([2, 3], lattice.XDivs);
            Assert.Equal([2, 3], lattice.YDivs);
        }
    }

    [Fact]
    public void AMeshRefusesAnEmptyListOfInks()
    {
        Mesh mesh = new(MeshMode.Triangles, [new(0, 0), new(9, 0), new(0, 9)], [Red, Red, Red]);

        Assert.Throws<ArgumentException>(() => mesh.WithInks([]));
    }

    [Fact]
    public void FractalNoiseOfNoOctavesIsTransparent()
    {
        using Raster<Rgba8> drawn = Draw(8, 8, c => c.DrawPaint(NoisePaint.Fractal(0.1f, 0.1f, octaves: 0)));

        Assert.Equal(default, drawn.Row(4)[4]);
    }

    [Fact]
    public void AColorMatrixKeepsTheOverprintSetting()
    {
        Paint gradient = new LinearGradient(Vector2.Zero, new Vector2(8, 0), new GradientStop(0, Red), new GradientStop(1, Blue)) { Overprint = Overprint.On };

        Assert.Equal(Overprint.On, gradient.WithColorMatrix(ColorMatrix.Sepia()).Overprint);
    }

    [Fact]
    public void ACoonsPatchLiesWithinItsBounds()
    {
        Patch patch = Patch.Coons(
        [
            new(0, 0), new(1, 0), new(1, 0), new(1, 0), new(1, 1 / 3f), new(1, 2 / 3f),
            new(1, 1), new(1, 1), new(1, 1), new(0, 1), new(1, 2 / 3f), new(1, 1 / 3f),
        ]);

        Assert.True(patch.Bounds.Right >= patch.Evaluate(0.5f, 0.5f).X);
    }

    [Fact]
    public void APointOnTheFarEdgeIsInside()
    {
        Path box = Path.Polygon([new(0.3f, 0), new(1.4f, 0), new(1.4f, 1), new(0.3f, 1)]);

        Assert.True(box.Contains(new Vector2(1.4f, 0.5f)));
    }

    [Fact]
    public void ALoneMoveDoesNotMakeARectangleConcave()
        => Assert.True(new PathBuilder().AddRect(new RectF(0, 0, 10, 10)).MoveTo(5, 5).ToPath().IsConvex);

    [Theory]
    [InlineData("1e8")]
    [InlineData("1e9")]
    public void AnArcOfAHugeRadiusRunsStraight(string radius)
    {
        Path path = Path.ParseSvg($"M0 0 A{radius} {radius} 0 0 1 100 70");

        foreach (Vector2 point in path.Points.ToArray())
        {
            Assert.InRange((point.X * 0.7f) - point.Y, -0.01f, 0.01f);
        }

        Assert.Equal(100f / 3, path.Points[1].X, 0.01f);
        Assert.Equal(200f / 3, path.Points[2].X, 0.01f);
    }

    [Fact]
    public void AStampThatComesRoundOnItsStartIsPlacedOnce()
    {
        Path shape = Path.Rect(new RectF(-0.5f, -0.5f, 1, 1));
        for (int radius = 5; radius <= 40; radius++)
        {
            Path circle = Path.Circle(Vector2.Zero, radius);
            float advance = new PathMeasure(circle).TotalLength / 8;

            Assert.Equal(8, PathEffect.Stamp(shape, advance).Apply(circle).Contours.Count);
        }
    }

    [Fact]
    public void AHatchOfTooManyPointsLeavesThePathAsItWas()
    {
        PathBuilder many = new PathBuilder().MoveTo(0, 0);
        for (int i = 0; i < 2000; i++)
        {
            many.LineTo(i % 2, i % 3);
        }

        Path area = Path.Rect(new RectF(0, 0, 100, 100));

        Assert.Same(area, PathEffect.HatchPath(Matrix3x2.Identity, many.ToPath()).Apply(area));
    }

    [Fact]
    public void ThePieceFromTheEndToTheEndIsEmpty()
    {
        ContourMeasure circle = new PathMeasure(Path.Circle(Vector2.Zero, 15)).Contours[0];

        Assert.True(circle.GetSegment(circle.Length, circle.Length).IsEmpty);
    }

    [Fact]
    public void AGradientWithNoExtentMixesItsInksAsItsStopsSay()
    {
        InkColor magenta = InkColor.Cmyk(0, 1, 0, 0), yellow = InkColor.Cmyk(0, 0, 1, 0), cyan = InkColor.Cmyk(1, 0, 0, 0);

        // The last stop's offset is below the one before it, so it counts as equal to it: half magenta, half yellow.
        using InkRaster plates = Fill([new(0, magenta), new(1, yellow), new(0, cyan)]);
        Assert.InRange(Value(plates, "Magenta"), 126, 129);
        Assert.InRange(Value(plates, "Yellow"), 126, 129);
        Assert.Equal(0, Value(plates, "Cyan"));

        // Premultiplied, a transparent stop lowers the alpha and gives no colour.
        using InkRaster faded = Fill([new(0, magenta), new(1, new RgbaF32(0, 0, 0, 0))]);
        Assert.InRange(Value(faded, "Magenta"), 126, 129);
        Assert.Equal(0, Value(faded, "Black"));

        static InkRaster Fill(GradientStop[] stops)
        {
            InkRaster raster = new(InkSet.FromProfile(ColorProfile.Fogra39), 4, 4);
            using InkCanvas canvas = new(raster);
            canvas.FillRect(new RectF(0, 0, 4, 4), new LinearGradient(Vector2.Zero, Vector2.Zero, stops) { Tile = TileMode.Repeat });
            return raster;
        }

        static int Value(InkRaster raster, string ink) => raster.Plate(ink)!.Row8(1)[1];
    }

    [Theory]
    [InlineData(1e17f)]
    [InlineData(1e30f)]
    public void ABlurredRectangleReachingVeryFarCoversTheCanvas(float far)
    {
        using Raster<Rgba8> drawn = Draw(40, 40, c => c.FillRect(RectF.FromEdges(-far, -far, far, far), new SolidPaint(White) { Blur = new MaskBlur(2) }));

        Assert.Equal(255, drawn.Row(0)[0].A);
        Assert.Equal(255, drawn.Row(20)[20].A);
    }

    [Fact]
    public void APictureFileLargerThanTheLimitsIsRefused()
    {
        MemoryStream file = new();
        Record(c => c.FillRect(new RectF(0, 0, 1, 1), White)).Save(file);
        file.Write(new byte[2 << 20]);
        file.Position = 0;
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 1 << 20 } };

        Assert.Throws<LimitExceededException>(() => Picture.Load(file, context));
    }

    [Fact]
    public void ADamagedPictureReturnsTheImagesItHadDecoded()
    {
        using Raster<Rgba8> image = Raster.Create(32, 32, new Rgba8(255, 0, 0, 255));
        using MemoryStream file = new();
        Record(c => c.DrawImage(image, new RectF(0, 0, 8, 8))).Save(file);
        Counting memory = new();
        EgamiContext context = EgamiContext.Default with { Memory = memory };

        // Cut short inside the drawing, which comes after the image.
        byte[] cut = file.ToArray()[..^12];

        Assert.Throws<CorruptDataException>(() => Picture.Load(new MemoryStream(cut), context));
        Assert.Equal(0, memory.Live);
    }

    [Fact]
    public void APictureRectangleTooWideForAFloatIsRefusedOnLoad()
    {
        using MemoryStream file = new();
        Record(c => c.FillRect(new RectF(1.25f, 2.25f, 3.25f, 4.25f), White)).Save(file);
        byte[] data = file.ToArray();
        Span<byte> stored = stackalloc byte[16];
        BitConverter.TryWriteBytes(stored, 1.25f);
        BitConverter.TryWriteBytes(stored[4..], 2.25f);
        BitConverter.TryWriteBytes(stored[8..], 3.25f);
        BitConverter.TryWriteBytes(stored[12..], 4.25f);
        int at = data.AsSpan().IndexOf(stored);
        Assert.True(at >= 0);
        BitConverter.TryWriteBytes(data.AsSpan(at), 3e38f);
        BitConverter.TryWriteBytes(data.AsSpan(at + 8), 3e38f);

        Assert.Throws<CorruptDataException>(() => Picture.Load(new MemoryStream(data)));
    }

    private static Picture Record(Action<Egami.Drawing.Canvas> draw)
    {
        PictureRecorder recorder = new(new RectF(0, 0, 8, 8));
        draw(recorder);
        return recorder.Finish();
    }

    private static Raster<Rgba8> Draw(int width, int height, Action<Egami.Drawing.Canvas> draw, CanvasOptions? options = null)
    {
        Raster<Rgba8> raster = Raster.Create<Rgba8>(width, height);
        using RasterCanvas<Rgba8> canvas = raster.CreateCanvas(options);
        draw(canvas);
        return raster;
    }

    private static void AssertClose(Raster<Rgba8> expected, Raster<Rgba8> actual, int within)
    {
        for (int y = 0; y < expected.Height; y++)
        {
            for (int x = 0; x < expected.Width; x++)
            {
                Rgba8 a = expected.Row(y)[x], b = actual.Row(y)[x];
                Assert.True(
                    Math.Abs(a.R - b.R) <= within && Math.Abs(a.G - b.G) <= within && Math.Abs(a.B - b.B) <= within && Math.Abs(a.A - b.A) <= within,
                    $"({x}, {y}): {a} and {b}");
            }
        }
    }

    // A PaintLinearGradient from red to blue along P0 to P1, its rotation given by P2.
    private static byte[] Linear(int x0, int y0, int x1, int y1, int x2, int y2)
        =>
        [
            4, 0, 0, 16,
            .. new[] { x0, y0, x1, y1, x2, y2 }.SelectMany(v => new[] { (byte)(v >> 8), (byte)v }),
            0, 0, 2, 0, 0, 0, 0, 0x40, 0, 0x40, 0, 0, 1, 0x40, 0,
        ];

    // A backend that keeps what it is asked to draw as images.
    private sealed class Backend : Egami.Drawing.Canvas
    {
        public Backend()
            : base(new RectF(0, 0, 40, 40))
        {
        }

        public List<Raster> Images { get; } = [];

        public List<Paint> Paints { get; } = [];

        protected override void OnDrawPaint(Paint paint) => Paints.Add(paint);

        protected override void OnClipPath(Path path, ClipOp op, bool antialias)
        {
        }

        protected override void OnDrawPath(Path path, Stroke? stroke, Paint paint)
        {
        }

        protected override void OnDrawImage(Raster image, RectF source, RectF destination, SamplingOptions sampling, Paint? paint) => Images.Add(image);
    }

    private sealed class Counting : IPixelMemorySource
    {
        private long _live;

        public long Live => Interlocked.Read(ref _live);

        public int MaxBlockBytes => PooledPixelMemorySource.Shared.MaxBlockBytes;

        public IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
        {
            Interlocked.Add(ref _live, byteLength);
            return new Block(this, PooledPixelMemorySource.Shared.Allocate(byteLength, clear), byteLength);
        }

        private sealed class Block(Counting owner, IMemoryOwner<byte> inner, int length) : IMemoryOwner<byte>
        {
            private int _disposed;

            public Memory<byte> Memory => inner.Memory;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    inner.Dispose();
                    Interlocked.Add(ref owner._live, -length);
                }
            }
        }
    }
}
