using System.Numerics;
using System.Text;

using Egami.Pixels;
using Egami.VectorFormats.Cdr;
using Egami.VectorFormats.Odg;

using static Egami.VectorFormats.Tests.CdrFiles;
using static Egami.VectorFormats.Tests.CdrTextFiles;

namespace Egami.VectorFormats.Tests;

/// <summary>
/// What CorelDRAW content reads to: image colours, open and closed curves, one-byte and double-byte text in the charset its
/// styles give, fitted text's places, and the fields an X6 run style changes.
/// </summary>
public class CdrContentTests
{
    private const int V = 1300;

    private static (List<OdgShape> Texts, IReadOnlyList<EgamiDiagnostic> Warnings) Texts(byte[] file)
    {
        OdgReport report = new();
        OdgDocument document = CdrReader.Read(file, EgamiContext.Default, report);
        List<OdgShape> texts = [];
        void Walk(OdgItem item)
        {
            if (item is OdgGroup group)
            {
                group.Items.ForEach(Walk);
            }
            else if (item is OdgShape { Text: not null } shape)
            {
                texts.Add(shape);
            }
        }

        document.Pages[0].Items.ForEach(Walk);
        return (texts, report.Warnings);
    }

    private static byte[] File(CdrFiles w, byte[][] resources, params byte[][] objects) =>
        w.Document(10, 5, resources, [Page([Layer(objects)])]);

    private static string Characters(OdgShape shape) => string.Concat(shape.Text!.Paragraphs.SelectMany(p => p.Runs).Select(r => r.Text));

    [Fact]
    public void AnImagesColoursAreNotKeptWithTheDrawings()
    {
        const int Side = 32;
        byte[] pixels = [.. Enumerable.Range(0, Side * Side).SelectMany(i => U32((uint)i))];
        byte[] block = [(byte)'R', (byte)'I', .. Zeros(12), .. U32(3), .. Zeros(4), .. U32(Side), .. U32(Side), .. Zeros(4), .. U32(32), .. Zeros(4), .. U32((uint)pixels.Length), .. Zeros(32), .. pixels];
        CdrColors colors = new(new OdgReport(), EgamiContext.Default);
        CdrData data = new(block, V);

        CdrImage image = CdrImage.ReadBlock(ref data, colors, EgamiContext.Default, new CdrBudget(EgamiContext.Default.Limits.MaxTotalBytes));

        using Raster<Rgba8>? raster = image.Raster;
        Assert.NotNull(raster);
        Assert.Equal(0, colors.CachedCount);
    }

    [Theory]
    [InlineData(new byte[] { 0x00, 0x40, 0x40, 0x00 }, false)]
    [InlineData(new byte[] { 0x00, 0x00, 0x40, 0x40 }, false)]
    [InlineData(new byte[] { 0x00, 0x40, 0x40, 0x48 }, true)]
    public void ANodeWithoutASegmentClosesNothing(byte[] types, bool closed)
    {
        // An open line and a lone node; a lone node and then an open line; a closed triangle.
        Vector2[] points = closed || types[1] != 0 ? [new(0, 0), new(1, 0), new(1, 1), closed ? new(0, 0) : new(5, 5)] : [new(5, 5), new(0, 0), new(1, 0), new(1, 1)];

        CdrPaths.FromPoints(points, types, out bool result);

        Assert.Equal(closed, result);
    }

    private static byte[] StyleTable(ushort charset) =>
        Stlt([new Style(100, 0, "text", Font: 20)], fonts: [(20, 1, charset, 12, 0x40)]);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneByteTextTakesTheCharsetOfItsParagraphOrObjectStyle(bool paragraphStyle)
    {
        CdrFiles w = new(V);
        byte[] body = Txsm(V, [5], [Paragraph(V, paragraphStyle ? 100u : 0, [Run(V)], "", bytes: [0xCF, 0xF0, 0xE8])]);

        // The style table comes after the text it styles, as a file may have it.
        (List<OdgShape> texts, _) = Texts(File(w, [Font(V, 1, "Arial"), body, StyleTable(0xCC)], TextObject(w, 5, w.Trfd(), style: paragraphStyle ? null : 100)));

        Assert.Equal("При", Characters(Assert.Single(texts)));
    }

    [Fact]
    public void DoubleByteTextIsDecodedTwoBytesAtATime()
    {
        CdrFiles w = new(V);
        byte[] body = Txsm(V, [5], [Paragraph(V, 0, [Run(V, font: 1, charset: 0x80)], "", bytes: [0x93, 0xFA, 0x96, 0x7B, 0x41])]);

        (List<OdgShape> texts, _) = Texts(File(w, [Font(V, 1, "MS Mincho"), body], TextObject(w, 5, w.Trfd())));

        Assert.Equal("日本A", Characters(Assert.Single(texts)));
    }

    [Fact]
    public void ADoubleByteCharacterOfFittedTextTakesItsFirstBytesPlace()
    {
        CdrFiles w = new(V);
        byte[] body = Txsm(V, [5], [Paragraph(V, 0, [Run(V, font: 1, charset: 0x80, points: 10)], "", bytes: [0x93, 0xFA, 0x41], places: [(100, 0, 0), (200, 0, 0), (300, 0, 0)])], fitted: true);

        (List<OdgShape> texts, _) = Texts(File(w, [Font(V, 1, "MS Mincho"), body], TextObject(w, 5, w.Trfd())));

        OdgText text = Assert.Single(texts).Text!;
        Assert.Equal([10f, 30f], text.Places!.Select(p => MathF.Round(p.X)));
    }

    [Fact]
    public void AnEmptyParagraphOfFittedTextKeepsTheLaterPlacesInStep()
    {
        CdrFiles w = new(V);
        byte[][] paragraphs =
        [
            Paragraph(V, 0, [Run(V, points: 10)], ""),
            Paragraph(V, 0, [Run(V, points: 10)], "ABC", places: [(100, 0, 0), (200, 0, 0), (300, 0, 0)]),
        ];
        byte[] body = Txsm(V, [5], paragraphs, fitted: true);

        (List<OdgShape> texts, _) = Texts(File(w, [body], TextObject(w, 5, w.Trfd())));

        OdgText text = Assert.Single(texts).Text!;
        Assert.Equal([0f, 10f, 20f, 30f], text.Places!.Select(p => MathF.Round(p.X)));
    }

    [Theory]
    [InlineData("""{"character":{"latin":{"weight":4096}}}""", """{"character":{"latin":{"italic":1}}}""")]
    [InlineData("""{"character":{"latin":{"italic":1}}}""", """{"character":{"latin":{"weight":4096}}}""")]
    public void ARunThatSetsOnlyTheWeightOrSlantKeepsTheOther(string run, string paragraph)
    {
        CdrRunStyle style = CdrText.JsonStyle(run, CdrText.JsonStyle(paragraph, CdrRunStyle.None));

        Assert.True(style.Bold ?? style.StyleWord is 0x1000 or 0x2000);
        Assert.True(style.Italic ?? style.StyleWord is 0x80 or 0x2000);
    }

    [Fact]
    public void ARunThatSetsOnlyTheSlantKeepsTheStylesWeight()
    {
        CdrRunStyle run = CdrText.JsonStyle("""{"character":{"latin":{"italic":1}}}""", CdrRunStyle.None);

        CdrRunStyle style = new CdrRunStyle { StyleWord = 0x1000 }.Over(run);

        Assert.True(style.Bold ?? style.StyleWord is 0x1000 or 0x2000);
        Assert.True(style.Italic);
    }

    /// <summary>A text body of X7 (9.5): one paragraph of UTF-16 characters whose one style string is <paramref name="json"/>.</summary>
    private static byte[] X7Text(uint frame, string json, string characters)
    {
        byte[] style = Encoding.UTF8.GetBytes(json);
        byte[] utf16 = Encoding.Unicode.GetBytes(characters);
        byte[] descriptors = [.. characters.SelectMany(_ => BitConverter.GetBytes(1UL))];
        return Chunk("txsm",
        [
            .. U32(1), .. Zeros(37), .. U32(1), .. U32(frame), .. Zeros(48), .. U32(0), .. Zeros(8),
            .. U32(1), .. U32(0), 0, 0, .. U32((uint)style.Length), .. style, .. U32(0),
            .. U32((uint)characters.Length), .. descriptors, .. U32((uint)utf16.Length), .. utf16, 0,
        ]);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(2, 1)]
    public void AnX7TextFillOfNoneIsNotPaintedAndAnotherKindUsesItsFirstColour(int type, int warnings)
    {
        CdrFiles w = new(1700);
        string json = "{\"character\":{\"fill\":{\"type\":" + type + ",\"primaryColor\":\"RGB255,USER,255,0,0,100,00000000-0000-0000-0000-000000000000\"}}}";

        (List<OdgShape> texts, IReadOnlyList<EgamiDiagnostic> reported) = Texts(File(w, [X7Text(5, json, "Hi")], TextObject(w, 5, w.Trfd())));

        RgbaF32 color = Assert.Single(texts).Text!.Paragraphs[0].Runs[0].Style.Color;
        Assert.Equal(type == 0 ? 0 : 1, color.A);
        Assert.Equal(type == 0 ? 0 : 1, color.R, 0.01);
        Assert.Equal(warnings, reported.Count(d => d.Id == "Cdr.TextFill"));
    }
}
