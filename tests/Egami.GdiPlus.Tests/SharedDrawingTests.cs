using System.Numerics;

using Egami.Drawing;
using Egami.Pixels;

namespace Egami.GdiPlus.Tests;

/// <summary>Relative points, path gradient blends, compound pens and caps on paths of several figures.</summary>
public class SharedDrawingTests
{
    private static readonly Rgba8 Red = new(255, 0, 0, 255);
    private static readonly Rgba8 Blue = new(0, 0, 255, 255);

    [Fact]
    public void ThePointTypesFollowRelativePointsAtOnce()
    {
        // Version, three points, the relative flag, six bytes of points, three types, then the padding.
        byte[] data = [0x02, 0x10, 0xC0, 0xDB, 3, 0, 0, 0, 0, 8, 0, 0, 1, 1, 10, 0, 0, 10, 0, 1, 0x81, 0, 0, 0];
        int at = 0;

        Path path = GdiPlusData.PathData(data, ref at);

        Assert.Equal([new Vector2(1, 1), new Vector2(11, 1), new Vector2(11, 11)], path.Points.ToArray());
        Assert.Equal([PathVerb.Move, PathVerb.Line, PathVerb.Line, PathVerb.Close], path.Verbs.ToArray());
        Assert.Equal(data.Length, at);
    }

    [Fact]
    public void ABlendKeepsEverySurroundColorWhereOneEqualsTheCenter()
    {
        Vector2[] square = [new(0, 0), new(10, 0), new(10, 10), new(0, 10)];

        Mesh mesh = GdiPlusBrushes.PathGradient(square, new Vector2(5, 5), Red, [Red, Blue, Blue, Blue], null, Matrix3x2.Identity, blend: [(0, 0), (0.5f, 0.5f), (1, 1)])!;

        Assert.Equal(RgbaF32.FromRgba8(Blue), mesh.Colors.Span[1]);
        Assert.Equal(RgbaF32.FromRgba8(new Rgba8(128, 0, 128, 255)), mesh.Colors.Span[5]);
    }

    private static Raster<Rgba8> Draw(Path path, GdiPlusPen pen)
    {
        Raster<Rgba8> raster = Raster.Create<Rgba8>(200, 100);
        using RasterCanvas<Rgba8> canvas = raster.CreateCanvas();
        GdiPlusPenOutline outline = GdiPlusPens.Outline(path, pen, pen.Width);
        canvas.FillPath(outline.Outline, Red);
        foreach (Path cap in outline.Caps)
        {
            canvas.FillPath(cap, Red);
        }

        return raster;
    }

    [Fact]
    public void ADashedCompoundPenIsDashed()
    {
        GdiPlusPen pen = new() { Width = 16, DashStyle = 1, Compound = [0, 0.3f, 0.7f, 1] };

        using Raster<Rgba8> raster = Draw(Path.Polygon([new(10, 30), new(190, 30)], close: false), pen);

        // Dashes of three widths and gaps of one: both strips stop in the gap.
        Assert.Equal(255, raster.Row(24)[30].A);
        Assert.Equal(0, raster.Row(24)[66].A);
        Assert.Equal(0, raster.Row(36)[66].A);
        Assert.Equal(0, raster.Row(30)[30].A);
    }

    [Fact]
    public void ACompoundPenOfVeryManyStripsIsDrawnWhole()
    {
        float[] compound = [.. Enumerable.Range(0, 20000).Select(i => i / 19999f)];
        GdiPlusPen pen = new() { Width = 8, Compound = compound };

        using Raster<Rgba8> raster = Draw(Path.Polygon([new(10, 30), new(190, 30)], close: false), pen);

        Assert.Equal(255, raster.Row(30)[100].A);
    }

    [Fact]
    public void AnchorCapsAreDrawnAtTheEndsOfEachOpenFigure()
    {
        Path path = new PathBuilder()
            .MoveTo(new(20, 20)).LineTo(new(100, 20))
            .MoveTo(new(20, 60)).LineTo(new(100, 60))
            .MoveTo(new(140, 20)).LineTo(new(160, 20)).LineTo(new(160, 40)).Close()
            .ToPath();
        GdiPlusPen pen = new() { Width = 4, StartCap = GdiPlusPen.CapSquareAnchor, EndCap = GdiPlusPen.CapSquareAnchor };

        GdiPlusPenOutline outline = GdiPlusPens.Outline(path, pen, 4);

        Assert.Equal(4, outline.Caps.Count);
    }
}
