using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Fonts.Layout;
using Egami.Pixels;
using Egami.VectorFormats.Cdr;
using Egami.VectorFormats.Odg;

using static Egami.VectorFormats.Tests.CdrFiles;
using static Egami.VectorFormats.Tests.CdrTextFiles;

namespace Egami.VectorFormats.Tests;

/// <summary>
/// CorelDRAW text (cdr-format-note.md, 9): artistic text from its first baseline, paragraph text in its frame, the style table's
/// formatting under the runs', code pages, linked frames, fitted text and character outlines. A test page is 10 by 5 inches.
/// </summary>
public class CdrTextTests
{
    private const int V = 1300;

    private static readonly byte[] s_red = Rgb(255, 0, 0), s_blue = Rgb(0, 0, 255);

    /// <summary>Reads a file's first page's text shapes, and the warnings.</summary>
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

    [Fact]
    public void ArtisticTextStartsAtItsOriginWithItsRunsFormatting()
    {
        CdrFiles w = new(V);
        byte[] body = Txsm(V, [7], [Paragraph(V, 0, [Run(V, font: 2, points: 30, word: 0x2000, fill: 1)], "Hi")]);
        (List<OdgShape> texts, _) = Texts(File(w, [w.Uniform(1, s_red), Font(V, 2, "Times New Roman"), body], TextObject(w, 7, w.Trfd(tx: -2, ty: 1))));

        OdgShape shape = Assert.Single(texts);
        OdgText text = shape.Text!;
        Assert.Equal("baseline", text.VerticalAlign);
        Assert.Equal("left", text.HorizontalAlign);
        Assert.False(text.Wrap);
        OdgRun run = Assert.Single(Assert.Single(text.Paragraphs).Runs);
        Assert.Equal("Hi", run.Text);
        Assert.Equal("Times New Roman", run.Style.Family);
        Assert.Equal(30, run.Style.Size, 0.01);
        Assert.Equal(700, run.Style.Weight);
        Assert.True(run.Style.Italic);
        Assert.Equal(1, run.Style.Color.R, 0.01);

        // The origin is the first baseline: 2 inches left of the page's centre and 1 above it, in points from the top left.
        Vector2 origin = Vector2.Transform(Vector2.Zero, shape.Transform);
        Assert.Equal(new Vector2(3 * 72, 1.5f * 72), origin, new Near(0.01f));
    }

    [Fact]
    public void ParagraphTextWrapsInItsFrameAndBreaksLinesAtCarriageReturns()
    {
        CdrFiles w = new(V);
        byte[] body = Txsm(V, [9], [Paragraph(V, 0, [Run(V, points: 12)], "\rOne\rTwo")]);
        (List<OdgShape> texts, _) = Texts(File(w, [Font(V, 1, "Arial"), body], TextObject(w, 9, w.Trfd(tx: -4, ty: 2), paragraph: (3, 1.5))));

        OdgShape shape = Assert.Single(texts);
        Assert.Equal(new RectF(0, 0, 3 * 72, 1.5f * 72), shape.Box);
        Assert.True(shape.Text!.Wrap);
        Assert.Equal("top", shape.Text.VerticalAlign);
        Assert.Equal("One\nTwo", Assert.Single(Assert.Single(shape.Text.Paragraphs).Runs).Text);
        Assert.Equal(new Vector2(72, 0.5f * 72), Vector2.Transform(Vector2.Zero, shape.Transform), new Near(0.01f));
    }

    [Fact]
    public void AParagraphFramesTransformSizesTheFrameNotTheText()
    {
        CdrFiles w = new(V);
        byte[] body = Txsm(V, [9], [Paragraph(V, 0, [Run(V, points: 12)], "Text")]);
        (List<OdgShape> texts, _) = Texts(File(w, [body], TextObject(w, 9, w.Trfd(a: 2, d: 0.5), paragraph: (1, 1))));

        OdgShape shape = Assert.Single(texts);
        Assert.Equal(new RectF(0, 0, 144, 36), shape.Box);
        Assert.Equal(1, shape.Transform.M11, 1e-5);
        Assert.Equal(1, shape.Transform.M22, 1e-5);
        Assert.Equal(12, shape.Text!.Paragraphs[0].Runs[0].Style.Size, 0.01);
    }

    [Fact]
    public void TheStyleTableFormatsWhatTheRunsLeave()
    {
        CdrFiles w = new(V);
        byte[] stlt = Stlt(
            [new Style(100, 0, "base", Fill: 10, Font: 20, Align: 30, Spacing: 40, Indent: 50), new Style(101, 100, "child", Font: 21, Align: 31)],
            fills: [(10, 2)],
            fonts: [(20, 1, 0, 24, 0x40), (21, 3, 0, 36, 0x1000)],
            aligns: [(30, 1), (31, 2)],
            spacings: [(40, 1_500_000, 2_000_000, 250_000, 0)],
            indents: [(50, 0.25, 0.5, 0.125)]);
        byte[] body = Txsm(V, [5], [Paragraph(V, 101, [Run(V), Run(V, points: 18)], "ab", runs: [0, 1])]);
        (List<OdgShape> texts, _) = Texts(File(w, [w.Uniform(2, s_blue), Font(V, 1, "Arial"), Font(V, 3, "Courier New"), stlt, body], TextObject(w, 5, w.Trfd(), paragraph: (4, 2))));

        OdgParagraph paragraph = Assert.Single(Assert.Single(texts).Text!.Paragraphs);
        Assert.Equal(TextAlign.Center, paragraph.Align);

        // The child's font and size; its parent's fill, spacing and indents. Line spacing in percent is a share of the font's
        // own line height; the space before is the distance from the last line's baseline, past the line spacing, in shares
        // of the 36-point size (200 % - 150 % = 18 points); the space after is a share of the size.
        Assert.Equal("Courier New", paragraph.Runs[0].Style.Family);
        Assert.Equal(36, paragraph.Runs[0].Style.Size, 0.01);
        Assert.Equal(700, paragraph.Runs[0].Style.Weight);
        Assert.Equal(1, paragraph.Runs[0].Style.Color.B, 0.01);
        Assert.Equal(18, paragraph.Runs[1].Style.Size, 0.01);
        Assert.Null(paragraph.LineFixed);
        Assert.Equal(1.5, paragraph.LineProportional!.Value, 0.001);
        Assert.Equal(18, paragraph.SpaceBefore, 0.01);
        Assert.Equal(9, paragraph.SpaceAfter, 0.01);
        Assert.Equal(9, paragraph.MarginLeft, 0.01);
        Assert.Equal(18, paragraph.MarginRight, 0.01);
        Assert.Equal(27, paragraph.Indent, 0.01);
    }

    [Fact]
    public void AFirstLineIndentIsDrawn()
    {
        // The same paragraph text with and without half an inch of first-line indent: its ink starts 50 pixels further in.
        static int FirstInk(double first)
        {
            CdrFiles w = new(V);
            byte[] stlt = Stlt([new Style(100, 0, "base", Indent: 50)], indents: [(50, 0, first, 0)]);
            byte[] body = Txsm(V, [5], [Paragraph(V, 100, [Run(V, 1, points: 36)], "HHH")]);
            byte[] file = File(w, [Font(V, 1, "Arial"), stlt, body], TextObject(w, 5, w.Trfd(), paragraph: (4, 2)));
            using Raster<Rgba8> raster = VectorDrawing.Load(file).Pages[0].Rasterize<Rgba8>(new VectorRenderOptions { Dpi = 100 });
            for (int x = 0; x < raster.Width; x++)
            {
                for (int y = 0; y < raster.Height; y++)
                {
                    if (raster.GetPixel(x, y) is { R: < 128, G: < 128, B: < 128, A: > 128 })
                    {
                        return x;
                    }
                }
            }

            return -1;
        }

        int plain = FirstInk(0);
        Assert.True(plain >= 0);
        Assert.InRange(FirstInk(0.5) - plain, 49, 51);
    }

    [Fact]
    public void AnEmptyParagraphTakesALineAndTabsAreKept()
    {
        CdrFiles w = new(V);
        byte[] body = Txsm(V, [9], [Paragraph(V, 0, [Run(V, points: 12)], "One"), Paragraph(V, 0, [Run(V, points: 12)], ""), Paragraph(V, 0, [Run(V, points: 12)], "	Two")]);
        (List<OdgShape> texts, _) = Texts(File(w, [Font(V, 1, "Arial"), body], TextObject(w, 9, w.Trfd(), paragraph: (3, 1.5))));

        List<OdgParagraph> paragraphs = Assert.Single(texts).Text!.Paragraphs;
        Assert.Equal(3, paragraphs.Count);
        Assert.Equal(" ", Assert.Single(paragraphs[1].Runs).Text);
        Assert.Equal(18, paragraphs[1].Style.Size, 0.01);
        Assert.Equal("	Two", Assert.Single(paragraphs[2].Runs).Text);
        Assert.Equal(36, paragraphs[2].TabInterval);
    }

    [Fact]
    public void ALineIsAsTallAsItsOwnRunsNotTheLargestOne()
    {
        CdrFiles w = new(V);
        byte[] body = Txsm(V, [9], [Paragraph(V, 0, [Run(V, points: 30), Run(V, points: 10)], "Big\rsmall", runs: [0, 0, 0, 0, 1])]);
        (List<OdgShape> texts, _) = Texts(File(w, [Font(V, 1, "Arial"), body], TextObject(w, 9, w.Trfd(), paragraph: (3, 1.5))));

        OdgParagraph paragraph = Assert.Single(Assert.Single(texts).Text!.Paragraphs);
        Assert.Equal(10, paragraph.Style.Size, 0.01);
    }

    [Fact]
    public void TheObjectsStyleFormatsAParagraphWithoutOne()
    {
        CdrFiles w = new(V);
        byte[] stlt = Stlt([new Style(100, 0, "object", Font: 20)], fonts: [(20, 1, 0, 20, 0x80)]);
        byte[] body = Txsm(V, [5], [Paragraph(V, 0, [Run(V)], "x")]);
        (List<OdgShape> texts, _) = Texts(File(w, [Font(V, 1, "Arial"), stlt, body], TextObject(w, 5, w.Trfd(), style: 100)));

        OdgRunStyle style = Assert.Single(texts).Text!.Paragraphs[0].Runs[0].Style;
        Assert.Equal("Arial", style.Family);
        Assert.Equal(20, style.Size, 0.01);
        Assert.True(style.Italic);
    }

    [Fact]
    public void LinkedFramesPutTheWholeTextInTheLast()
    {
        CdrFiles w = new(V);
        byte[] body = Txsm(V, [1, 2], [Paragraph(V, 0, [Run(V)], "linked")]);
        (List<OdgShape> texts, _) = Texts(File(w, [body], TextObject(w, 1, w.Trfd(tx: -3), paragraph: (1, 1)), TextObject(w, 2, w.Trfd(tx: 1), paragraph: (1, 1))));

        OdgShape shape = Assert.Single(texts);
        Assert.Equal("linked", shape.Text!.Paragraphs[0].Runs[0].Text);
        Assert.Equal(6 * 72, shape.Transform.M31, 0.01);
    }

    [Theory]
    [InlineData(1100)]
    [InlineData(800)]
    public void EightBitTextIsReadInItsCharsetsCodePage(int version)
    {
        CdrFiles w = new(version);
        Encoding cyrillic = CodePagesEncodingProvider.Instance.GetEncoding(1251)!;
        byte[] body = Txsm(version, [3], [Paragraph(version, 0, [Run(version, font: 4, points: 12)], "", bytes: cyrillic.GetBytes("Привет"))]);
        (List<OdgShape> texts, _) = Texts(File(w, [Font(version, 4, "Arial Cyr"), body], TextObject(w, 3, w.Trfd())));

        OdgRun run = Assert.Single(texts).Text!.Paragraphs[0].Runs[0];
        Assert.Equal("Привет", run.Text);
        Assert.Equal("Arial", run.Style.Family);
    }

    [Fact]
    public void TheSymbolFontReadsAsGreekAndSigns()
    {
        CdrFiles w = new(1100);
        byte[] body = Txsm(1100, [3], [Paragraph(1100, 0, [Run(1100, font: 6)], "", bytes: [0x61, 0x57, 0xA5, 0xB9])]);
        (List<OdgShape> texts, _) = Texts(File(w, [Font(1100, 6, "Symbol", 2), body], TextObject(w, 3, w.Trfd())));

        Assert.Equal("αΩ∞≠", Assert.Single(texts).Text!.Paragraphs[0].Runs[0].Text);
    }

    [Fact]
    public void FittedTextPlacesEachCharacter()
    {
        CdrFiles w = new(V);
        byte[] body = Txsm(V, [4], [Paragraph(V, 0, [Run(V, points: 20)], "AB", places: [(0, 0, 0), (50, 100, 30)])], fitted: true);
        (List<OdgShape> texts, _) = Texts(File(w, [body], TextObject(w, 4, w.Trfd())));

        List<OdgCharacterPlace> places = Assert.Single(texts).Text!.Places!;
        Assert.Equal(2, places.Count);
        Assert.Equal(new OdgCharacterPlace(0, 0, 0), places[0]);
        Assert.Equal(10, places[1].X, 0.01);
        Assert.Equal(20, places[1].Y, 0.01);
        Assert.Equal(MathF.PI / 6, places[1].Rotation, 1e-4);
    }

    [Fact]
    public void ACharacterOutlineStrokesTheText()
    {
        CdrFiles w = new(V);
        byte[] body = Txsm(V, [4], [Paragraph(V, 0, [Run(V, points: 40, outline: 9)], "O")]);
        (List<OdgShape> texts, _) = Texts(File(w, [w.Outline(9, 0.02, s_blue), body], TextObject(w, 4, w.Trfd())));

        OdgStroke outline = Assert.Single(texts).Text!.Paragraphs[0].Runs[0].Style.Outline!;
        Assert.Equal(1.44f, outline.Width, 0.01);
        Assert.Equal(1, outline.Color.B, 0.01);
    }

    [Fact]
    public void AShiftedRunIsRaised()
    {
        CdrFiles w = new(V);
        byte[] body = Txsm(V, [4], [Paragraph(V, 0, [Run(V, points: 20, y: 50), Run(V, points: 20)], "ab", runs: [0, 1])]);
        (List<OdgShape> texts, _) = Texts(File(w, [body], TextObject(w, 4, w.Trfd())));

        Assert.Equal(10, Assert.Single(texts).Text!.Paragraphs[0].Runs[0].Style.Rise, 0.01);
    }

    [Fact]
    public void TextIsDrawnInItsColour()
    {
        CdrFiles w = new(V);
        byte[] body = Txsm(V, [4], [Paragraph(V, 0, [Run(V, font: 1, points: 60, fill: 1)], "HHHH")]);
        using Raster<Rgba8> raster = CdrDrawTests.Draw(File(w, [w.Uniform(1, s_red), Font(V, 1, "Arial"), body], TextObject(w, 4, w.Trfd(tx: -4, ty: -1))));

        // At 10 DPI the baseline is on row 35 and the 60-point letters reach about 6 rows above it, from column 10.
        int red = 0;
        for (int y = 25; y < 36; y++)
        {
            for (int x = 10; x < 60; x++)
            {
                Rgba8 p = raster.GetPixel(x, y);
                red += p.R > 200 && p.G < p.R - 60 && Math.Abs(p.G - p.B) < 10 ? 1 : 0;
            }
        }

        Assert.True(red > 20, $"{red} red pixels");
    }

    [Fact]
    public void ATextWithoutABodyDrawsNothing()
    {
        CdrFiles w = new(V);
        (List<OdgShape> texts, _) = Texts(File(w, [], TextObject(w, 99, w.Trfd())));
        Assert.Empty(texts);
    }

    [Fact]
    public void ABrokenBodyIsSkippedWithAWarning()
    {
        CdrFiles w = new(V);
        // One paragraph whose one run style has a size but ends 2 bytes into it.
        byte[] body = Chunk("txsm", [.. U32(1), .. Zeros(32), .. U32(0), .. U32(1), .. U32(0), 0, 0, .. U32(1), .. U16(0), 0x04, 0, 0, 0]);
        (List<OdgShape> texts, IReadOnlyList<EgamiDiagnostic> warnings) = Texts(File(w, [body], TextObject(w, 4, w.Trfd())));
        Assert.Empty(texts);
        Assert.Contains(warnings, d => d.Id == "Cdr.RecordSkipped");
    }

    [Fact]
    public void X6StyleStringsGiveFontSizeWeightColourAndAlignment()
    {
        const string json = """{"character":{"latin":{"font":"Verdana CE","size":304800,"weight":4096,"italic":1},"v_shift":"25","fill":{"type":1,"primaryColor":"RGB255,USER,0,128,255,100,00000000-0000-0000-0000-000000000000"}},"paragraph":{"justify":3}}""";
        CdrRunStyle style = CdrText.JsonStyle(json, CdrRunStyle.None);

        Assert.Equal("Verdana", style.FontName);
        Assert.Equal((ushort)0xEE, style.Charset);
        Assert.Equal(1.2, style.Size!.Value, 1e-9);
        Assert.Equal(0x2000u, style.StyleWord);
        Assert.Equal(25, style.YShift);
        Assert.Equal(3u, style.Align);
        Assert.Equal(new CdrColor(5, 5, (0u << 16) | (128u << 8) | 255u), style.Color);
        Assert.Same(CdrRunStyle.None, CdrText.JsonStyle("not json", CdrRunStyle.None));
    }

    [Theory]
    [InlineData("CMYK,USER,0,100,100,0,100,00000000-0000-0000-0000-000000000000", 2, 0x00646400u)]
    [InlineData("GRAY255,USER,128,100,00000000-0000-0000-0000-000000000000", 9, 128u)]
    [InlineData("SPOT,FOCTONE,12,100,00000000-0000-0000-0000-000000000000,~,Name,7,RGB255,USER,1,2,3,100,00000000-0000-0000-0000-000000000000,~,", 5, 0x010203u)]
    public void X6ColourStringsAreRead(string text, int model, uint value)
    {
        CdrColor color = CdrColor.Parse(text)!.Value;
        Assert.Equal(model, color.Model);
        Assert.Equal(value, color.Value);
    }

    [Fact]
    public void ABodyOfX6IsReadWithItsStyleStrings()
    {
        // Version 17: a frame flag of 0, one frame, one paragraph whose default style string sets the font and size.
        string style = """{"character":{"latin":{"font":"Arial","size":254000}}}""";
        byte[] json = Encoding.UTF8.GetBytes(style);
        List<byte> b = [.. U32(0), .. Zeros(37), .. U32(1), .. U32(8), .. Zeros(48), .. U32(0), .. Zeros(8), .. Zeros(16), .. U32(0)];
        b.AddRange([.. U32(1), .. U32(0), 0, .. U32((uint)json.Length), .. json, .. U32(1), .. U16(0), .. U16(0), .. U16(0)]);
        b.AddRange([.. U32(2), .. BitConverter.GetBytes(1UL), .. BitConverter.GetBytes(1UL), .. U32(4), .. Encoding.Unicode.GetBytes("ok"), 0]);
        (List<uint> frames, List<CdrTextParagraph> paragraphs) = CdrText.Read([.. b], 1700, _ => null);

        Assert.Equal([8u], frames);
        CdrTextParagraph paragraph = Assert.Single(paragraphs);
        Assert.Equal("ok", string.Concat(paragraph.Runs.Select(r => r.Text)));
        Assert.Equal("Arial", paragraph.Default.FontName);
        Assert.Equal(1, paragraph.Default.Size!.Value, 1e-9);
    }

    private sealed class Near(float tolerance) : IEqualityComparer<Vector2>
    {
        public bool Equals(Vector2 x, Vector2 y) => Vector2.Distance(x, y) <= tolerance;

        public int GetHashCode(Vector2 obj) => 0;
    }
}
