using Egami.Pixels;
using Egami.SystemDrawing.Drawing2D;

namespace Egami.SystemDrawing.Tests;

/// <summary>A pen's start and end caps each shape their own end of a line.</summary>
public class LineCapEndTests
{
    // A horizontal 20-wide black line from (30, 30) to (70, 30) on white.
    private static Bitmap Draw(LineCap start, LineCap end, SmoothingMode smoothing = SmoothingMode.None)
    {
        var bitmap = new Bitmap(100, 60);
        using Graphics g = Graphics.FromImage(bitmap);
        g.Clear(Color.White);
        g.SmoothingMode = smoothing;
        using var pen = new Pen(Color.Black, 20) { StartCap = start, EndCap = end };
        g.DrawLine(pen, 30, 30, 70, 30);
        return bitmap;
    }

    private static bool Inked(Bitmap bitmap, int x, int y) => bitmap.GetPixel(x, y).R < 128;

    // Whether the line has ink past its end at (75, 30) and near that end's outer corner (78, 22).
    [Theory]
    [InlineData(LineCap.Flat, false, false)]
    [InlineData(LineCap.Square, true, true)]
    [InlineData(LineCap.Round, true, false)]
    [InlineData(LineCap.Triangle, true, false)]
    public void EachEndTakesItsOwnCap(LineCap cap, bool past, bool corner)
    {
        using Bitmap atEnd = Draw(LineCap.Flat, cap);
        Assert.Equal(past, Inked(atEnd, 75, 30));
        Assert.Equal(corner, Inked(atEnd, 78, 22));
        Assert.False(Inked(atEnd, 25, 30));

        using Bitmap atStart = Draw(cap, LineCap.Flat);
        Assert.Equal(past, Inked(atStart, 24, 30));
        Assert.Equal(corner, Inked(atStart, 21, 22));
        Assert.False(Inked(atStart, 75, 30));
    }

    [Fact]
    public void ACapMeetsTheLineWithoutASeam()
    {
        using Bitmap bitmap = Draw(LineCap.Flat, LineCap.Round, SmoothingMode.AntiAlias);
        for (int x = 66; x <= 74; x++)
        {
            Assert.Equal(0, bitmap.GetPixel(x, 30).R);
        }
    }

    [Fact]
    public void EveryFigureOfAPathHasBothCaps()
    {
        using var bitmap = new Bitmap(100, 100);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White);
            using var path = new GraphicsPath();
            path.AddLine(30, 30, 70, 30);
            path.StartFigure();
            path.AddLine(30, 70, 70, 70);
            using var pen = new Pen(Color.Black, 20) { StartCap = LineCap.Flat, EndCap = LineCap.Triangle };
            g.DrawPath(pen, path);
        }

        Assert.True(Inked(bitmap, 75, 30));
        Assert.True(Inked(bitmap, 75, 70));
        Assert.False(Inked(bitmap, 25, 70));
    }

    [Fact]
    public void AStrokedCustomCapsCurvesAreCutForTheWidthItIsDrawnAt()
    {
        using GraphicsPath circle = new();
        circle.AddEllipse(-1, -1, 2, 2);
        using CustomLineCap cap = new(null, circle);
        using Pen pen = new(Color.Black, 40) { CustomEndCap = cap };

        // One unit of the cap is the pen's width, 40 pixels: the ring one unit wide around a circle of radius 1 stays within
        // a fifth of a pixel of its two edges.
        Egami.Drawing.Path shape = pen.Geometry(1).CustomEndCap!.Shape!;
        Egami.Drawing.PathMeasure measure = new(shape);
        foreach (Egami.Drawing.ContourMeasure contour in measure.Contours)
        {
            for (float at = 0; at < contour.Length; at += 0.01f)
            {
                float radius = contour.GetPosition(at).Length();
                Assert.InRange(MathF.Min(MathF.Abs(radius - 0.5f), MathF.Abs(radius - 1.5f)) * 40, 0, 0.2f);
            }
        }
    }

    [Fact]
    public void ThePathCapsOfOneOutlineAreBoundedTogether()
    {
        using GraphicsPath polygon = new();
        polygon.AddLines([.. Enumerable.Range(0, 2000).Select(i => new PointF(MathF.Cos(i * 0.00314f), MathF.Sin(i * 0.00314f)))]);
        using CustomLineCap cap = new(null, polygon);
        using Pen pen = new(Color.Black, 2) { CustomStartCap = cap, CustomEndCap = cap };
        Egami.Drawing.PathBuilder lines = new();
        for (int i = 0; i < 600; i++)
        {
            lines.MoveTo(new System.Numerics.Vector2(0, i)).LineTo(new System.Numerics.Vector2(10, i));
        }

        var outline = Egami.SystemDrawing.Internal.PenOutlines.Outline(lines.ToPath(), pen.Geometry(), 2, 1);

        Assert.InRange(outline.Caps.Sum(c => c.Verbs.Length), 1 << 19, 1 << 20);
    }
}
