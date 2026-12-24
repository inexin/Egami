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
}
