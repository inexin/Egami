using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.QuickDraw;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>Shapes past the canvas: only the rows that show are converted, and no edge wraps at 16 bits.</summary>
public class ScanConversionTests
{
    public static TheoryData<string> Shapes => ["oval", "framed oval", "round rect", "framed round rect", "arc", "framed arc"];

    private static readonly Rgba8 Black = new(0, 0, 0, 255);

    private static void Draw(QuickDrawPort port, string shape, Rect rect)
    {
        QuickDrawVerb verb = shape.StartsWith("framed", StringComparison.Ordinal) ? QuickDrawVerb.Frame : QuickDrawVerb.Paint;
        port.PenSize = new Size(3, 3);
        if (shape.EndsWith("oval", StringComparison.Ordinal))
        {
            port.DrawOval(verb, rect);
        }
        else if (shape.EndsWith("rect", StringComparison.Ordinal))
        {
            port.DrawRoundRect(verb, rect, rect.Width / 2, rect.Height / 2);
        }
        else
        {
            port.DrawArc(verb, rect, 30, 290);
        }
    }

    // A canvas looking at a window of a shape shows what a canvas holding all of the shape shows there.
    [Theory]
    [MemberData(nameof(Shapes))]
    public void AWindowOntoAShapeShowsWhatTheWholeShapeShows(string shape)
    {
        var rect = new Rect(10, 10, 180, 160);
        var whole = new QuickDrawPort(200, 200);
        Draw(whole, shape, rect);
        using Raster<Rgba8> all = whole.ToRaster<Rgba8>();

        foreach (int top in (int[])[0, 10, 60, 95, 165])
        {
            var part = new QuickDrawPort(200, 20);
            part.SetOrigin(0, top);
            Draw(part, shape, rect);
            using Raster<Rgba8> window = part.ToRaster<Rgba8>();
            for (int y = 0; y < window.Height; y++)
            {
                Assert.True(all.Row(top + y).SequenceEqual(window.Row(y)), $"Row {top + y}.");
            }
        }
    }

    // The bound is far under what the 32,000 rows of the shape would take.
    [Theory]
    [MemberData(nameof(Shapes))]
    public void AShapeFarTallerThanTheCanvasIsConvertedOnlyWhereItShows(string shape)
    {
        var port = new QuickDrawPort(8, 8);
        var rect = new Rect(-16000, -16000, 32000, 32000);
        Draw(port, shape, rect);
        long before = GC.GetAllocatedBytesForCurrentThread();

        Draw(port, shape, rect);

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 64 * 1024);
    }

    // With the origin at -1000, column 32000 is canvas column 33000: past the last 16-bit coordinate.
    [Theory]
    [InlineData("oval")]
    [InlineData("round rect")]
    [InlineData("arc")]
    public void AShapeReachingPastColumn32767IsDrawnWhole(string shape)
    {
        var port = new QuickDrawPort(1000, 100);
        port.SetOrigin(-1000, 0);
        Draw(port, shape, new Rect(-500, 0, 32500, 100));

        using Raster<Rgba8> raster = port.ToRaster<Rgba8>();
        Assert.Contains(Black, raster.Row(50)[500..].ToArray());
        Assert.DoesNotContain(Black, raster.Row(50)[..500].ToArray());
    }

    [Fact]
    public void ALineFromPastColumn32767IsDrawn()
    {
        var port = new QuickDrawPort(1000, 100);
        port.SetOrigin(-1000, 0);
        port.MoveTo(32000, 0);
        port.LineTo(-500, 99);

        using Raster<Rgba8> raster = port.ToRaster<Rgba8>();
        Assert.Contains(Black, raster.Row(99).ToArray());
    }

    [Fact]
    public void APolygonReachingPastColumn32767IsFilled()
    {
        var port = new QuickDrawPort(1000, 100);
        port.SetOrigin(-1000, 0);
        port.DrawPolygon(QuickDrawVerb.Paint, [new Point(-500, 0), new Point(32000, 0), new Point(32000, 100), new Point(-500, 100)]);

        using Raster<Rgba8> raster = port.ToRaster<Rgba8>();
        Assert.Equal(Black, raster.Row(50)[999]);
        Assert.Equal(Black, raster.Row(50)[500]);
        Assert.NotEqual(Black, raster.Row(50)[499]);
    }

    // The inner corner oval, 10 wide, has no height: the sides are the pen's width.
    [Theory]
    [InlineData(QuickDrawVersion.MacOS9)]
    [InlineData(QuickDrawVersion.MacRom)]
    public void ARoundRectFramedWithAPenHalfItsCornersHeightHasSidesAPenWide(QuickDrawVersion version)
    {
        var port = new QuickDrawPort(100, 100, new QuickDrawOptions { Version = version });
        port.PenSize = new Size(5, 5);
        port.DrawRoundRect(QuickDrawVerb.Frame, new Rect(0, 0, 100, 100), 20, 10);

        using Raster<Rgba8> raster = port.ToRaster<Rgba8>();
        Rgba8[] middle = raster.Row(50).ToArray();
        Assert.All(middle[..5], p => Assert.Equal(Black, p));
        Assert.All(middle[95..], p => Assert.Equal(Black, p));
        Assert.DoesNotContain(Black, middle[5..95]);
    }
}
