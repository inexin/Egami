using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Metafiles.Playback;
using Egami.Pixels;

using static Egami.Metafiles.Tests.MetafileBytes;

namespace Egami.Metafiles.Tests;

/// <summary>What one playback makes, keeps and repeats is bounded, and where its records' contents go.</summary>
public class PlaybackBoundsTests
{
    private static Metafile Load(byte[] file, EgamiContext? context = null) =>
        Metafile.Load(new MemoryStream(file), new MetafileLoadOptions { Context = context });

    /// <summary>Plays the file onto a counting canvas and returns it with what the playback warned about.</summary>
    private static (CountingCanvas Canvas, List<string> Warnings) Count(byte[] file, long? maxTotalBytes = null)
    {
        List<string> warnings = [];
        EgamiContext context = new() { Diagnostics = d => warnings.Add(d.Id) };
        if (maxTotalBytes is long max)
        {
            context = context with { Limits = context.Limits with { MaxTotalBytes = max } };
        }

        CountingCanvas canvas = new();
        // Only these fonts, so that no installed ones are searched and none is synthesized.
        FontCollection fonts = new();
        fonts.Add(EmfImageTextTests.Noto);
        fonts.Add(Typeface.FromFile(System.IO.Path.Combine(TestFiles.Root, "tests", "fonts", "NotoSans-Bold.ttf")));
        Load(file).Draw(canvas, new RectF(0, 0, 200, 200), new MetafileRenderOptions { Context = context, Fonts = fonts });
        return (canvas, warnings);
    }

    private static Raster<Rgba8> Render(byte[] file, MetafileRenderOptions? options = null) =>
        Load(file).Rasterize<Rgba8>((options ?? new()) with { Width = 200, Height = 200, Background = new RgbaF32(1, 1, 1, 1) });

    private static bool Dark(Raster<Rgba8> raster, int x, int y) => raster.Row(y)[x].G < 128;

    [Theory]
    [InlineData(1)]
    [InlineData(3999)]
    public void ARawBitmapNarrowerThanItsWidthIsNotMade(int stride)
    {
        byte[] file = EmfPlus(
            MetafileBytes.Object(5, 0, 1, 2000, 2000, stride, 0x0026200A, 0, new byte[stride * 2000]),
            DrawImage(0, 100));
        Assert.Empty(Count(file).Canvas.Images);
    }

    [Fact]
    public void MetafilesInsideMetafilesAreDrawnABoundedNumberOfTimes()
    {
        // 100 draws of a file that draws a 64 KB file 100 times.
        byte[] leaf = Emf(Record(70, 65536, new byte[65536]), Record(43, 10, 10, 50, 50));
        byte[] file = leaf;
        for (int level = 0; level < 2; level++)
        {
            byte[] image = MetafileBytes.Object(5, 0, 2, 3, file.Length, file);
            file = EmfPlus([image, .. Enumerable.Repeat(DrawImage(0, 100), 100)]);
        }

        (CountingCanvas canvas, List<string> warnings) = Count(file);
        Assert.Contains("Metafile.TooDeep", warnings);
        Assert.InRange(canvas.Paths, 100, 10000);
    }

    [Fact]
    public void BitmapsOfOnePlaybackShareTheMemoryLimit()
    {
        // Each pattern brush decodes to 16 MB from a few bytes: a run-length bitmap that ends at once.
        byte[][] brushes =
        [
            .. Enumerable.Range(1, 10).Select(i => Record(
                94, i, 0, 32, 44, 76, 2,
                40, 2048, 2048, 1 | (8 << 16), 1, 2, 0, 0, 1, 0, 0,
                new byte[] { 0, 1 })),
        ];
        Assert.DoesNotContain("Metafile.BadBitmap", Count(Emf(brushes)).Warnings);
        Assert.Contains("Metafile.BadBitmap", Count(Emf(brushes), maxTotalBytes: 64 << 20).Warnings);
    }

    [Theory]
    [InlineData(1, 0, 40, 160)] // centred on x
    [InlineData(2, 0, 0, 101)] // ending at x
    [InlineData(1, 0x1000, 40, 160)] // unwrapped, centred in a box
    public void AlignedStringsStayWhereTheyAreAnchored(int alignment, int flags, int left, int right)
    {
        const string Text = "anchored";
        float x = flags != 0 ? 80 : 100, width = flags != 0 ? 40 : 0;
        byte[] file = EmfPlus(
            MetafileBytes.Object(6, 0, 20f, 2, 0, 0, 9, Encoding.Unicode.GetBytes("Noto Sans")),
            MetafileBytes.Object(7, 1, 0x4000 | flags, 0, alignment, 0, 0, 0, 0f, 0, 0f, 0f, 1f, 0, 0, 0),
            Plus(0x401C, 0x8000, 0xFF000000u, 1, Text.Length, x, 50f, width, 0f, Encoding.Unicode.GetBytes(Text)));
        FontCollection fonts = new();
        fonts.Add(EmfImageTextTests.Noto);
        using Raster<Rgba8> raster = Render(file, new MetafileRenderOptions { Fonts = fonts });
        List<int> ink = [.. Enumerable.Range(0, 200).Where(column => Enumerable.Range(0, 200).Any(y => Dark(raster, column, y)))];
        Assert.NotEmpty(ink);
        Assert.InRange(ink[0], left, right);
        Assert.InRange(ink[^1], ink[0], right);
        Assert.InRange(ink[^1], alignment == 1 ? 100 : 80, right);
    }

    [Fact]
    public void TheWorldTransformInsideAContainerAppliesFirst()
    {
        byte[] file = EmfPlus(
            Plus(0x402E, 0, 2f, 2f),
            Plus(0x4028, 0, 1),
            Plus(0x402D, 0, 10f, 0f),
            Plus(0x400A, 0x8000, 0xFF000000u, 1, 0f, 0f, 5f, 5f),
            Plus(0x4029, 0, 1));
        using Raster<Rgba8> raster = Render(file);
        Assert.True(Dark(raster, 24, 4));
        Assert.False(Dark(raster, 14, 4));
    }

    /// <summary>A path of lines between random points on opposite sides of a box, which cross one another all over.</summary>
    private static byte[][] CrossingClip()
    {
        Random random = new(1);
        const int Points = 600;
        byte[] points = new byte[Points * 4];
        for (int i = 0; i < Points; i++)
        {
            BitConverter.GetBytes((short)(i % 2 == 0 ? 10 : 150)).CopyTo(points, i * 4);
            BitConverter.GetBytes((short)random.Next(10, 150)).CopyTo(points, (i * 4) + 2);
        }

        return [Record(59), Record(86, 0, 0, 199, 199, Points, points), Record(60), Record(67, 1)];
    }

    [Fact]
    public void AClipTooCostlyToCombineStillClips()
    {
        // A black brush over the whole picture after the clip.
        byte[] file = Emf([.. CrossingClip(), Record(37, 0x80000004u), Record(43, 0, 0, 199, 199)]);
        Assert.Contains("Metafile.BadRecord", Count(file).Warnings);
        using Raster<Rgba8> raster = Render(file);
        Assert.InRange(Enumerable.Range(20, 120).Count(x => Dark(raster, x, 80)), 60, 120);
        Assert.False(Dark(raster, 180, 180));
    }

    [Fact]
    public void APolyDrawThatStartsWithAMoveStartsAFigureOfItsOwnInAPath()
    {
        byte[] file = Emf(
            Record(59), Record(27, 20, 20), Record(54, 60, 20),
            Record(56, 0, 0, 199, 199, 2, 100, 100, 140, 100, BitConverter.GetBytes(0x0206)),
            Record(54, 140, 140), Record(60), Record(64, 0, 0, 199, 199));
        using Raster<Rgba8> raster = Render(file);
        Assert.True(Dark(raster, 40, 20));
        Assert.False(Dark(raster, 80, 60));
        Assert.True(Dark(raster, 120, 100));
        Assert.True(Dark(raster, 140, 120));
    }

    [Fact]
    public void AnArcDrawsNoMoreThanTwoTurns()
    {
        byte[] file = Emf(Record(41, 100, 100, 50, 0f, 1e7f));
        long before = GC.GetAllocatedBytesForCurrentThread();
        Count(file);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1 << 20);
    }

    [Fact]
    public void StringsThatShareTheirCharactersAreNotAllDrawn()
    {
        // 100 entries that all point at the same 1,000 characters.
        const int Entries = 3, Chars = 1000, At = 8 + 32 + (Entries * 40);
        object[] entry = [10, 10, Chars, At, 0, 0, 0, 0, 0, 0];
        byte[] file = Emf(Record(
            97, [0, 0, 199, 199, 1, 1f, 1f, Entries, .. Enumerable.Repeat(entry, Entries).SelectMany(e => e), Encoding.Unicode.GetBytes(new string('a', Chars))]));
        Assert.Contains("Metafile.BadRecord", Count(file).Warnings);
    }

    [Theory]
    [InlineData(0xAB, 0x2605)]
    [InlineData(0xFB, 0x1F5F6)]
    [InlineData(0xFC, 0x2714)]
    [InlineData(0xE0, 0x1F86A)]
    public void WingdingsCodesHaveTheirSymbols(int code, int symbol) => Assert.Equal(symbol, MetafileFonts.SymbolToUnicode("Wingdings", code));

    [Fact]
    public void InterruptedObjectsDoNotEachTakeTheFilesLength()
    {
        // 100 first pieces of an object as long as the file, each under another id than the one before.
        byte[] filler = new byte[1 << 20];
        byte[][] pieces = [.. Enumerable.Range(0, 100).Select(i => Plus(0x4008, 0x8000 | (5 << 8) | (i % 2), 1 << 20, 0))];
        byte[] file = EmfPlus([Plus(0x4003, 0, filler), .. pieces]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Metafile metafile = Load(file);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 16 << 20);
        Assert.InRange(metafile.Warnings.Count, 1, 5);
    }
}
