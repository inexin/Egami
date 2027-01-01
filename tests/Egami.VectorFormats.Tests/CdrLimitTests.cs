using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

using Egami.Pixels;
using Egami.VectorFormats.Cdr;
using Egami.VectorFormats.Odg;

using static Egami.VectorFormats.Tests.CdrFiles;
using static Egami.VectorFormats.Tests.CdrTextFiles;

namespace Egami.VectorFormats.Tests;

/// <summary>
/// What a CorelDRAW or CMX load may take: memory counted over the whole load, nesting and sizes kept in range, and time and
/// allocations in proportion to the file.
/// </summary>
public class CdrLimitTests
{
    private const int V = 1300;

    private static readonly byte[] s_red = Rgb(255, 0, 0);

    private static VectorLoadOptions Within(long bytes) =>
        new() { Context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = bytes } } };

    private static void AssertPastTotalBytes(byte[] file, long limit)
    {
        LimitExceededException thrown = Assert.Throws<LimitExceededException>(() => VectorDrawing.Load(file, Within(limit)));
        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), thrown.LimitName);
    }

    private static long Allocated(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static byte[] OnePage(CdrFiles w, byte[][] resources, params byte[][] objects) =>
        w.Document(10, 5, resources, [Page([Layer(objects)])]);

    private static OdgDocument Read(byte[] file, OdgReport report) => CdrReader.Read(file, EgamiContext.Default, report);

    private static List<OdgShape> Shapes(IEnumerable<OdgItem> items) =>
        [.. items.SelectMany(i => i is OdgGroup g ? Shapes(g.Items) : i is OdgShape s ? [s] : [])];

    /// <summary>A 1-bit image (<c>bmp </c> of colour model 6), every pixel black.</summary>
    private static byte[] Bilevel(uint id, int width, int height)
    {
        int stride = ((width + 31) / 32) * 4;
        return Chunk("bmp ", [.. U32(id), .. Zeros(36), (byte)'R', (byte)'I', .. Zeros(12), .. U32(6), .. Zeros(4), .. U32((uint)width), .. U32((uint)height), .. Zeros(4), .. U32(1), .. Zeros(4), .. U32((uint)(stride * height)), .. Zeros(32), .. new byte[stride * height]]);
    }

    [Fact]
    public void ALongChainOfColourFallbacksTakesLittleMemory()
    {
        string text = string.Concat(Enumerable.Repeat("~,,,", 1000));
        Assert.True(Allocated(() => CdrColor.Parse(text)) < 2_000_000);
    }

    [Fact]
    public void CompressedListsCountAgainstTheLimitTogether()
    {
        CdrFiles w = new(V);
        byte[] list = Compressed(Chunk("free", Zeros(500_000)));
        byte[] file = w.Document(10, 5, [list, list, list, list], [Page([Layer([])])]);
        AssertPastTotalBytes(file, 1_000_000);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AShapeOfASizeOutOfRangeIsLeftOut(bool rectangle)
    {
        CdrFiles w = new(1500);
        byte[] loda = rectangle
            ? Loda(1, w.Rect(1e295, 1), fill: 1)
            : Loda(0x14, Curve((0, 1, 0), (0.95, 0.31, 0x40)), fill: 1, extra: (0x2AF8, w.PolygonArguments(5, 1, 1e38, 1)));
        VectorDrawing drawing = VectorDrawing.Load(OnePage(w, [w.Uniform(1, s_red)], Object(loda, w.Trfd())));
        Assert.Contains(drawing.Warnings, d => d.Id == "Cdr.RecordSkipped");
        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(CdrDrawTests.Tenth);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void APolygonOfPointsThatMergeEndsSoon()
    {
        CdrFiles w = new(V);
        byte[] curve = [.. U16(65535), .. U16(0), .. Zeros(65535 * 9)];
        byte[] polygon = Object(Loda(0x14, curve, fill: 1, extra: (0x2AF8, w.PolygonArguments(16384, 3))), w.Trfd());
        byte[] file = OnePage(w, [w.Uniform(1, s_red)], polygon);
        Stopwatch watch = Stopwatch.StartNew();
        VectorDrawing.Load(file);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2.5), $"{watch.Elapsed}");
    }

    [Fact]
    public void ALongSplineTakesMemoryInProportionToItsPoints()
    {
        const int count = 3000;
        CdrFiles w = new(V);
        byte[] spline = [.. U16(count), .. Zeros(4), .. Enumerable.Range(0, count).SelectMany(i => Coord(i % 7 * 0.1).Concat(Coord(i % 5 * 0.1))), .. Zeros(4 * count)];
        byte[] file = OnePage(w, [w.Outline(10, 0.02, s_red)], Object(Loda(0x26, [], outline: 10), Chunk("ppdt", spline), w.Trfd()));
        VectorDrawing.Load(OnePage(w, [], []));
        VectorDrawing? drawing = null;
        Assert.True(Allocated(() => drawing = VectorDrawing.Load(file)) < 8_000_000);
        Assert.Empty(drawing!.Warnings);
    }

    [Fact]
    public void ColouredCopiesOfAnImageCountAgainstTheLimit()
    {
        CdrFiles w = new(V);
        byte[][] resources = [Bilevel(50, 1000, 500), .. Enumerable.Range(1, 4).Select(i => w.Outline((uint)i, 0.02, Rgb(i, 0, 0)))];
        byte[][] objects = [.. Enumerable.Range(1, 4).Select(i => Object(Loda(5, w.ImageObject(50, 0, 0, 2, 1, (0, 0, 0), (2, 0, 0x40), (1, 1, 0x48)), outline: (uint)i), w.Trfd()))];
        AssertPastTotalBytes(OnePage(w, resources, objects), 5_000_000);
    }

    [Fact]
    public void ImagesCountAgainstTheLimitTogether()
    {
        CdrFiles w = new(V);
        byte[] file = OnePage(w, [.. Enumerable.Range(1, 4).Select(i => Bilevel((uint)i, 1000, 500))]);
        AssertPastTotalBytes(file, 1_000_000);
    }

    [Theory]
    [InlineData(0, 25)]
    [InlineData(1, -25)]
    public void AnArrowheadLiesAlongItsLine(int clear, int along)
    {
        CdrFiles w = new(V);
        byte[] file = OnePage(
            w,
            [w.Outline(10, 0.1, Rgb(0, 0, 0), start: 100), Arrow(100, (0, 0, 0), (-3, 1, 0x40), (-3, -1, 0x48))],
            Object(Loda(3, Curve((0, 0, 0), (4, 0, 0x40)), outline: 10), w.Trfd(tx: -2)));
        using Raster<Rgba8> raster = VectorDrawing.Load(file).Pages[0].Rasterize<Rgba8>(new VectorRenderOptions { Dpi = 100 });

        // The line starts at (300, 250); the arrowhead reaches 30 pixels along it and 10 to each side.
        Assert.Equal(clear == 0, raster.GetPixel(300 + along, 242).R < 128);
    }

    [Fact]
    public void ObjectsWithOnePatternFillShareItsPicture()
    {
        CdrFiles w = new(V);
        byte[][] resources = [Pattern(60, [[true, false], [false, true]]), w.TwoColor(3, 60, 0.2, 0.2, s_red, Rgb(255, 255, 0))];
        byte[] square = Object(Loda(1, w.Rect(1, 1), fill: 3), w.Trfd());
        OdgDocument document = Read(OnePage(w, resources, square, square), new OdgReport());
        List<OdgShape> shapes = Shapes(document.Pages[0].Items);
        Assert.Equal(2, shapes.Count);
        Assert.Same(((OdgBitmapFill)shapes[0].Fill!.Fill).Picture, ((OdgBitmapFill)shapes[1].Fill!.Fill).Picture);
    }

    /// <summary>Vector patterns 1 to <paramref name="levels"/>, each of squares filled with the next, and a square of the first.</summary>
    private static byte[] NestedPatterns(int levels, int squares)
    {
        CdrFiles w = new(V);
        List<byte[]> resources = [];
        for (uint i = 1; i <= levels; i++)
        {
            resources.Add(w.VectorFill(100 + i, i));
            byte[] tile = Object(Loda(1, w.Rect(1, 1), fill: 101 + i), w.Trfd());
            resources.Add(List("vect", Chunk("spnd", U32(i)), Chunk("bbox", [.. Coord(0), .. Coord(1), .. Coord(1), .. Coord(0)]), Group(Enumerable.Repeat(tile, squares).ToArray())));
        }

        return OnePage(w, [.. resources], Object(Loda(1, w.Rect(1, 1), fill: 101), w.Trfd()));
    }

    [Theory]
    [InlineData(100, 1)]
    [InlineData(4, 30)]
    public void VectorPatternsMayNestOnlySoFar(int levels, int squares)
    {
        VectorDrawing drawing = VectorDrawing.Load(NestedPatterns(levels, squares));
        Assert.Contains(drawing.Warnings, d => d.Id == "Cdr.PatternSkipped");
        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(CdrDrawTests.Tenth);
    }

    [Fact]
    public void AStyleStringThatIsNotTextIsPassedOver()
    {
        const string json = """{"character":{"latin":{"font":"\ud800"}}}""";
        Assert.Same(CdrRunStyle.None, CdrText.JsonStyle(json, CdrRunStyle.None));
    }

    [Fact]
    public void ATextSizeOutOfRangeStillDraws()
    {
        // Version 17: one frame, one paragraph of style 1 whose default style string gives the size.
        CdrFiles w = new(1700);
        byte[] json = Encoding.UTF8.GetBytes("""{"character":{"latin":{"size":1e300}}}""");
        List<byte> b = [.. U32(0), .. Zeros(37), .. U32(1), .. U32(8), .. Zeros(48), .. U32(0), .. Zeros(8), .. Zeros(16), .. U32(0)];
        b.AddRange([.. U32(1), .. U32(1), 0, .. U32((uint)json.Length), .. json, .. U32(1), .. U16(0), .. U16(0), .. U16(0)]);
        b.AddRange([.. U32(2), .. BitConverter.GetBytes(1UL), .. BitConverter.GetBytes(1UL), .. U32(4), .. Encoding.Unicode.GetBytes("ok"), 0]);
        byte[] styles = Stlt([new Style(1, 0, "", Spacing: 5)], spacings: [(5, 1_000_000, 1_000_000, 0, 0)]);
        VectorDrawing drawing = VectorDrawing.Load(OnePage(w, [styles, Chunk("txsm", [.. b])], TextObject(w, 8, w.Trfd())));
        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(CdrDrawTests.Tenth);
    }

    [Fact]
    public void AStyleChainIsWalkedOnce()
    {
        const int count = 2000;
        CdrStyles styles = new();
        for (uint i = 1; i <= count; i++)
        {
            styles.Styles[i] = new CdrStyle(i, i < count ? i + 1 : 0, "", 0, 0, 0, 0, 0, 0);
        }

        Assert.True(Allocated(() =>
        {
            for (int i = 0; i < count; i++)
            {
                styles.FillOf(1);
            }
        }) < 2_000_000);
    }

    [Fact]
    public void AMasterLayerIsDrawnOnceOnAPage()
    {
        CdrFiles w = new(V);
        byte[] square = Object(Loda(1, w.Rect(1, 1), fill: 1), w.Trfd());
        byte[] file = w.Document(10, 5, [w.Uniform(1, s_red)], [Page([Layer([], 0x00010040), Layer([], 0x00010040), Layer([], 0x00010040)])], [Layer([square], 0x00010040)]);
        Assert.Single(Shapes(Read(file, new OdgReport()).Pages[0].Items));
    }

    [Fact]
    public void ASizeThePackedBodyCannotGiveIsRefused()
    {
        byte[] pack = Chunk("pack", [.. U32(200_000_000), .. "CPng"u8, .. U16(1), .. U16(4), .. Zeros(8)]);
        byte[] file = Chunk("RIFF", [.. "CDRX"u8, .. pack]);
        Assert.True(Allocated(() => Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(file))) < 20_000_000);
    }

    [Fact]
    public void APackedBodyAskingForADictionaryIsCorrupt()
    {
        byte[] pack = Chunk("pack", [.. U32(100), .. "CPng"u8, .. U16(1), .. U16(4), 0x78, 0xBB, 0, 0, 0, 1, 0, 0]);
        byte[] file = Chunk("RIFF", [.. "CDRX"u8, .. pack]);
        Assert.Throws<CorruptDataException>(() => VectorDrawing.Load(file));
    }

    [Fact]
    public void ObjectsWithOneOutlineShareItsArrowheadAndDashes()
    {
        CdrFiles w = new(V);
        byte[][] resources =
        [
            w.Outline(10, 0.1, Rgb(0, 0, 0), flags: 6, dashes: [2, 1], start: 100),
            Arrow(100, (0, 0, 0), (-3, 1, 0x40), (-3, -1, 0x48)),
        ];
        byte[] line = Object(Loda(3, Curve((0, 0, 0), (4, 0, 0x40)), outline: 10), w.Trfd());
        List<OdgShape> shapes = Shapes(Read(OnePage(w, resources, line, line), new OdgReport()).Pages[0].Items);
        Assert.Equal(2, shapes.Count);
        Assert.NotNull(shapes[0].Stroke!.Start);
        Assert.NotNull(shapes[0].Stroke!.Dash);
        Assert.Same(shapes[0].Stroke!.Start, shapes[1].Stroke!.Start);
        Assert.Same(shapes[0].Stroke!.Dash, shapes[1].Stroke!.Dash);
    }

    [Fact]
    public void ObjectsWithOneFountainShareItsStops()
    {
        CdrFiles w = new(V);
        byte[][] resources = [w.Fountain(3, 1, 0, [(0, s_red), (100, Rgb(0, 0, 255))])];
        byte[] square = Object(Loda(1, w.Rect(1, 1), fill: 3), w.Trfd());
        List<OdgShape> shapes = Shapes(Read(OnePage(w, resources, square, square), new OdgReport()).Pages[0].Items);
        Assert.Equal(2, shapes.Count);
        Assert.Same(((OdgGradientFill)shapes[0].Fill!.Fill).Gradient.Stops, ((OdgGradientFill)shapes[1].Fill!.Fill).Gradient.Stops);
    }

    [Fact]
    public void ShapesWithOneCmxOutlineShareItsDashes()
    {
        CmxFiles c = new();
        byte[] rectangle = c.Rectangle(c.Attributes(outline: 1), 2, 2, 1, 1);
        byte[] file = c.Document(
            [c.Rgb(0, 0, 0)],
            [[c.BeginPage(0, 0, 10, 5), rectangle, rectangle, c.EndPage()]],
            pens: [c.Pen(0.02)],
            lineStyles: [c.LineStyle(0x04)],
            outlines: [c.Outline(1, 1, 1, dash: 1)],
            dashes: [c.Record([.. c.U16(2), .. c.U16(4), .. c.U16(2)])]);
        List<OdgShape> shapes = Shapes(CmxReader.Read(file, EgamiContext.Default, new OdgReport()).Pages[0].Items);
        Assert.Equal(2, shapes.Count);
        Assert.NotNull(shapes[0].Stroke!.Dash);
        Assert.Same(shapes[0].Stroke!.Dash, shapes[1].Stroke!.Dash);
    }

    [Fact]
    public void APatternReadBeforeCountsTheLevelsItNests()
    {
        // Pattern 1 is a square filled with a colour, each later one a square of the one before, and the page uses them in order.
        CdrFiles w = new(V);
        const int levels = 20;
        List<byte[]> resources = [w.Uniform(1, s_red)];
        List<byte[]> objects = [];
        for (uint i = 1; i <= levels; i++)
        {
            resources.Add(w.VectorFill(100 + i, i));
            byte[] tile = Object(Loda(1, w.Rect(1, 1), fill: i == 1 ? 1 : 99 + i), w.Trfd());
            resources.Add(List("vect", Chunk("spnd", U32(i)), Chunk("bbox", [.. Coord(0), .. Coord(1), .. Coord(1), .. Coord(0)]), Group(tile)));
            objects.Add(Object(Loda(1, w.Rect(1, 1), fill: 100 + i), w.Trfd()));
        }

        VectorDrawing drawing = VectorDrawing.Load(OnePage(w, [.. resources], [.. objects]));
        Assert.Contains(drawing.Warnings, d => d.Id == "Cdr.PatternSkipped");
        using Raster<Rgba8> raster = drawing.Pages[0].Rasterize<Rgba8>(CdrDrawTests.Tenth);
    }

    [Fact]
    public void TextCountsWhatIsKeptOfItAgainstTheLimit()
    {
        // 100,000 characters, each in another run than the one before.
        CdrFiles w = new(V);
        string text = new('a', 100_000);
        int[] runs = [.. Enumerable.Range(0, text.Length).Select(i => i % 2)];
        byte[] body = Txsm(V, [1], [Paragraph(V, 0, [Run(V), Run(V)], text, runs)]);
        // No object shows the text: it is kept all the same.
        AssertPastTotalBytes(OnePage(w, [body]), 6_000_000);
    }

    [Fact]
    public void PatternListsThatRunOnAreReadWithoutCopyingTheFile()
    {
        // 200 lists that each claim to run to the end of a file of 2 MB.
        CmxFiles c = new();
        byte[][] patterns = [.. Enumerable.Range(0, 200).Select(_ => new byte[4])];
        byte[] drawing = c.Document([c.Rgb(255, 0, 0)], [[c.BeginPage(0, 0, 10, 5), c.EndPage()]], patterns: patterns);
        byte[] file = [.. drawing, .. new byte[2_000_000]];
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)(file.Length - 8));
        int lists = 0;
        for (int at = 0; at + 20 <= drawing.Length; at++)
        {
            if (file.AsSpan(at, 4).SequenceEqual("LIST"u8) && file.AsSpan(at + 8, 4).SequenceEqual("imag"u8))
            {
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 4), int.MaxValue);
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 16), int.MaxValue);
                lists++;
            }
        }

        Assert.Equal(200, lists);
        VectorDrawing.Load(file);
        Assert.True(Allocated(() => VectorDrawing.Load(file)) < 20_000_000);
    }

    [Fact]
    public void EntriesNamingOnePictureShareIt()
    {
        CmxFiles c = new();
        byte[] bmp = CmxFiles.Bmp(256, true);
        byte[] file = c.Document([c.Rgb(255, 0, 0)], [[c.BeginPage(0, 0, 10, 5), c.EndPage()]], patterns: [.. Enumerable.Repeat(bmp, 200)]);
        VectorDrawing.Load(file);
        Assert.True(Allocated(() => VectorDrawing.Load(file)) < 4_000_000);
    }

    [Fact]
    public void APageThatJumpsBackEndsThere()
    {
        CmxFiles c = new(wide: false);
        byte[] mark = c.Command(9999, [0x5A, 0x5A, 0x5A, 0x5A]);
        byte[] File(uint target) => c.Document([c.Rgb(255, 0, 0)], [[c.BeginPage(0, 0, 10, 5), mark, c.Command(111, c.U32(target)), c.EndPage()]]);
        int at = File(0).AsSpan().IndexOf(mark);
        VectorDrawing drawing = VectorDrawing.Load(File((uint)at));
        Assert.Contains(drawing.Warnings, d => d.Id == "Cdr.RecordSkipped");
    }
}
