using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;

using Egami.Drawing;
using Egami.Fonts;
using Egami.GdiPlus;
using Egami.Metafiles.Reading;
using Egami.Operations;
using Egami.Pixels;

using Path = Egami.Drawing.Path;

namespace Egami.Metafiles.Tests;

/// <summary>Paths with many overlapping parts, which EMF+ takes without overlaps only up to a budget of work.</summary>
public class EmfOverlapTests(ITestOutputHelper output)
{
    private const int W = EmfCanvasTests.W, H = EmfCanvasTests.H;

    private static readonly Rgba8 Ink = new(20, 30, 120, 255);

    [Theory]
    [InlineData(MetafileKind.EmfPlusDual)]
    [InlineData(MetafileKind.EmfPlusOnly)]
    [InlineData(MetafileKind.Emf)]
    public void AClipUnderAFlatTransformClipsEverything(MetafileKind kind)
    {
        byte[] file = EmfCanvasTests.Write(
            c =>
            {
                c.Save();
                c.Scale(0, 1);
                c.ClipRect(new RectF(0, 0, 10, 10));
                c.Restore();
                c.Save();
                c.Scale(1, 0);
                c.ClipPath(Path.Circle(new Vector2(20, 20), 10));
                c.Scale(1, 0);
                c.Restore();
                c.Scale(0, 0);
                c.ClipRect(new RectF(0, 0, 10, 10), ClipOp.Difference);
            },
            new() { Kind = kind });
        Metafile.Load(file);
    }

    [Fact]
    public void CopiesOfAGlyphRunAreDropped()
    {
        Path once = new Font(EmfImageTextTests.Noto, 40).GetTextPath("Figure", new Vector2(10, 60));
        Path many = Copies(once, 2001);
        Assert.False(PathOverlaps.Fits(many));

        // Both parts hold one copy: the file is the single copy's.
        foreach (MetafileKind kind in (MetafileKind[])[MetafileKind.EmfPlusDual, MetafileKind.Emf])
        {
            EmfWriteOptions options = new() { Kind = kind };
            Assert.Equal(EmfCanvasTests.Write(c => c.FillPath(once, Ink), options), EmfCanvasTests.Write(c => c.FillPath(many, Ink), options));
        }

        using Raster<Rgba8> direct = EmfCanvasTests.Direct(c => c.FillPath(once, Ink)), played = EmfCanvasTests.Play(EmfCanvasTests.Write(c => c.FillPath(many, Ink)));
        Assert.True(EmfCanvasTests.Difference(direct, played).Mean < 0.3);
    }

    [Fact]
    public void CopiesStillPastTheBudgetAreAnImageAndOneCopyInGdi()
    {
        Path once = Squares(2000, 40);
        byte[] single = EmfCanvasTests.Write(c => c.FillPath(once, Ink));
        byte[] file = EmfCanvasTests.Write(c => c.FillPath(Copies(once, 5), Ink));
        Assert.Single(Metafile.Load(file).Content.PlusRecords, r => r.Type == 0x401A);
        Assert.InRange(file.Length, single.Length / 2, single.Length * 11 / 10); // the images' edges differ a little
    }

    [Fact]
    public void CopiesThatCancelKeepTheHole()
    {
        Path resolved = PathOverlaps.Resolve(Rings(outer: 1001, hole: 1001), 0.05f, out _)!;
        Assert.True(resolved.Contains(new Vector2(20, 20)));
        Assert.False(resolved.Contains(new Vector2(50, 50)));
    }

    [Fact]
    public void UnequalCopiesAreNotDropped()
    {
        // A square twice with its hole once winds once inside the hole: filled. Dropping copies would leave it empty.
        Path apart = Clusters(24);
        PathBuilder b = new();
        b.AddPath(Rings(outer: 2, hole: 1)).AddPath(apart);
        Path path = b.ToPath();
        Assert.False(PathOverlaps.Fits(path));

        Path resolved = PathOverlaps.Resolve(path, 0.05f, out _)!;
        Assert.True(resolved.Contains(new Vector2(50, 50)));
        Assert.True(resolved.Contains(new Vector2(20, 20)));
    }

    [Fact]
    public void GroupsApartResolveOneByOne()
    {
        Path clusters = Clusters(24);
        Assert.False(PathOverlaps.Fits(clusters));
        Assert.True(PathOverlaps.Fits(Clusters(1)));

        Path resolved = PathOverlaps.Resolve(clusters, 0.05f, out _)!;
        using Raster<Rgba8> whole = EmfCanvasTests.Direct(c => c.FillPath(clusters.Simplify(), Ink), 500, 500);
        using Raster<Rgba8> grouped = EmfCanvasTests.Direct(c => c.FillPath(resolved.WithFillRule(FillRule.EvenOdd), Ink), 500, 500);
        Assert.Equal(0, EmfCanvasTests.Difference(whole, grouped).Max);
    }

    [Fact]
    public void APathWithinTheBudgetIsSimplifiedAsAWhole()
    {
        Path squares = Squares(60, 60);
        Assert.True(PathOverlaps.Fits(squares));
        byte[] file = EmfCanvasTests.Write(c => c.FillPath(squares, Ink));
        Assert.Equal(GdiPlusData.WritePath(squares.Simplify()), PathObject(Metafile.Load(file)));
    }

    [Fact]
    public void APathPastTheBudgetIsAnImageInEmfPlusAndVectorsInGdi()
    {
        Path squares = Squares(2000, 40);
        using MemoryStream stream = new();
        IReadOnlyList<EgamiDiagnostic> warnings;
        using (EmfCanvas canvas = new(stream, W, H))
        {
            canvas.FillPath(squares, Ink);
            warnings = canvas.Warnings;
        }

        EgamiDiagnostic warning = Assert.Single(warnings);
        Assert.Equal("Metafile.FallbackImage", warning.Id);
        Assert.Contains("too many overlapping parts", warning.Message, StringComparison.Ordinal);

        Metafile m = Metafile.Load(stream.ToArray());
        Assert.Empty(m.Warnings);
        Assert.Single(m.Content.PlusRecords, r => r.Type == 0x401A);
        Assert.DoesNotContain(m.Content.PlusRecords, r => r.Type == 0x4014);
        Assert.Single(m.Content.Records, r => r.Type == 62); // EMR_FILLPATH
        Assert.DoesNotContain(m.Content.Records, r => r.Type == 114); // no image in GDI
        MetaRecord mode = m.Content.Records.Single(r => r.Type == 19); // EMR_SETPOLYFILLMODE
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(m.Content.Data.AsSpan(mode.Offset + 8))); // WINDING

        Action<Canvas> draw = c => c.FillPath(squares, Ink);
        using Raster<Rgba8> direct = EmfCanvasTests.Direct(draw), plus = EmfCanvasTests.Play(stream.ToArray()), gdi = EmfCanvasTests.Play(stream.ToArray(), MetafilePlayback.Gdi);
        (double mean, int max, int over) = EmfCanvasTests.Difference(direct, plus);
        (double gmean, int gmax, int gover) = EmfCanvasTests.Difference(direct, gdi);
        output.WriteLine($"EMF+: mean {mean:F3}, max {max}, over {over}; GDI: mean {gmean:F3}, max {gmax}, over {gover}");
        Assert.True(mean < 1 && gmean < 3);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APaintPastTheBudgetIsAnImage(bool stroked)
    {
        Path squares = Squares(2000, 40);
        LinearGradient paint = new(new Vector2(0, 0), new Vector2(60, 0), new RgbaF32(1, 0, 0, 1), new RgbaF32(0, 0, 1, 1));
        Action<Canvas> draw = stroked ? c => c.StrokePath(squares, new Stroke(1), paint) : c => c.FillPath(squares, paint);
        byte[] file = EmfCanvasTests.Write(draw);
        Metafile m = Metafile.Load(file);
        Assert.Empty(m.Warnings);
        Assert.Single(m.Content.PlusRecords, r => r.Type == 0x401A);
        Assert.Single(m.Content.Records, r => r.Type == 118); // EMR_GRADIENTFILL, through the path as it is
        using Raster<Rgba8> direct = EmfCanvasTests.Direct(draw), plus = EmfCanvasTests.Play(file);
        Assert.True(EmfCanvasTests.Difference(direct, plus).Mean < 1);
    }

    [Fact]
    public void AClipPastTheBudgetKeepsItsOutlineAndWindingFlag()
    {
        Path squares = Squares(2000, 40);
        Action<Canvas> draw = c =>
        {
            c.ClipPath(squares);
            c.FillRect(new RectF(0, 0, W, H), Ink);
        };
        byte[] file = EmfCanvasTests.Write(draw);
        Metafile m = Metafile.Load(file);
        Assert.Empty(m.Warnings);
        Assert.Equal(GdiPlusData.WritePath(squares), PathObject(m));
        Assert.DoesNotContain(m.Content.PlusRecords, r => r.Type == 0x401A);
        using Raster<Rgba8> direct = EmfCanvasTests.Direct(draw), plus = EmfCanvasTests.Play(file);
        Assert.True(EmfCanvasTests.Difference(direct, plus).Mean < 1);
    }

    [Fact]
    public void TheEstimateStopsCoincidingCurves()
    {
        Assert.True(PathOverlaps.Fits(Copies(Path.Circle(new Vector2(50, 50), 40), 2)));
        Assert.False(PathOverlaps.Fits(Copies(Path.Circle(new Vector2(50, 50), 40), 20)));
        Assert.True(PathOverlaps.Fits(new Font(EmfImageTextTests.Noto, 12).GetTextPath("The quick brown fox jumps over the lazy dog, twice over.", new Vector2(2, 20))));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void TangledPathsAreWrittenQuickly()
    {
        Path glyphs = Copies(new Font(EmfImageTextTests.Noto, 40).GetTextPath("Figure", new Vector2(10, 60)), 2001);
        Path squares = Squares(2000, 20), circles = Copies(Path.Circle(new Vector2(50, 50), 40), 500);
        foreach (Path path in (Path[])[glyphs, squares, circles])
        {
            Stopwatch watch = Stopwatch.StartNew();
            EmfCanvasTests.Write(c => c.FillPath(path, Ink));
            output.WriteLine($"{watch.Elapsed.TotalMilliseconds:F0} ms");
            Assert.True(watch.Elapsed.TotalSeconds < 5);
        }
    }

    private static Path Copies(Path path, int count)
    {
        PathBuilder b = new();
        for (int i = 0; i < count; i++)
        {
            b.AddPath(path);
        }

        return b.ToPath();
    }

    /// <summary>Random squares of side 5 in a square area, all winding the same way.</summary>
    private static Path Squares(int count, float area)
    {
        Random random = new(3);
        PathBuilder b = new();
        for (int i = 0; i < count; i++)
        {
            b.AddRect(new RectF(random.NextSingle() * area, random.NextSingle() * area, 5, 5));
        }

        return b.ToPath();
    }

    /// <summary>A square drawn some times around a hole drawn the other way.</summary>
    private static Path Rings(int outer, int hole)
    {
        PathBuilder b = new();
        for (int i = 0; i < outer; i++)
        {
            b.AddRect(new RectF(10, 10, 80, 80));
        }

        for (int i = 0; i < hole; i++)
        {
            b.AddRect(new RectF(30, 30, 40, 40), PathDirection.CounterClockwise);
        }

        return b.ToPath();
    }

    /// <summary>Clusters of 100 overlapping squares, 8 to a row from (0, 100), no two clusters touching.</summary>
    private static Path Clusters(int count)
    {
        Path cluster = Squares(100, 20);
        PathBuilder b = new();
        for (int i = 0; i < count; i++)
        {
            b.AddPath(cluster, Matrix3x2.CreateTranslation(i % 8 * 40, 100 + (i / 8 * 40)));
        }

        return b.ToPath();
    }

    /// <summary>The data of the file's one EMF+ path object.</summary>
    private static byte[] PathObject(Metafile m)
        => m.Content.PlusRecords.Single(r => r.Type == 0x4008 && ((r.Flags >> 8) & 0x7F) == 3).Data.ToArray();
}
