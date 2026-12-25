using System.Buffers.Binary;
using System.Text.Json;

using Egami.Cli.Host;
using Egami.Fonts;

namespace Egami.Cli.Tests;

/// <summary><c>egami font convert|subset|info</c> (2.7.8): formats, options, outputs, reports and exit codes.</summary>
public sealed class FontCommandTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void ConvertWritesWoff2ByDefaultAndEachFormatByExtension()
    {
        Font("NotoSans-Regular.ttf");
        Expect(0, _tool.Run("font", "convert", "NotoSans-Regular.ttf", "-o", "out/"));
        Assert.Equal(FontFileKind.Woff2, Probe("out/NotoSans-Regular.woff2").Kind);

        Expect(0, _tool.Run("font", "convert", "NotoSans-Regular.ttf", "-o", "a.woff"));
        Assert.Equal(FontFileKind.Woff, Probe("a.woff").Kind);
        Expect(0, _tool.Run("font", "convert", "NotoSans-Regular.ttf", "-o", "b.bin", "--format", "woff"));
        Assert.Equal(FontFileKind.Woff, Probe("b.bin").Kind);

        // Back to TTF from either: the same tables as the source (glyf glyph by glyph after WOFF2's transform).
        Expect(0, _tool.Run("font", "convert", "out/NotoSans-Regular.woff2", "-o", "back.ttf"));
        Expect(0, _tool.Run("font", "convert", "a.woff", "-o", "back-woff.ttf"));
        Typeface source = Typeface.FromFile(_tool.PathOf("NotoSans-Regular.ttf")), back = Typeface.FromFile(_tool.PathOf("back.ttf"));
        Typeface backWoff = Typeface.FromFile(_tool.PathOf("back-woff.ttf"));
        foreach (string tag in (string[])["GDEF", "GPOS", "GSUB", "OS/2", "cmap", "cvt ", "fpgm", "gasp", "glyf", "head", "hhea", "hmtx", "loca", "maxp", "name", "post", "prep"])
        {
            Assert.True(source.TryGetTable(new FontTag(tag), out ReadOnlyMemory<byte> a) && backWoff.TryGetTable(new FontTag(tag), out ReadOnlyMemory<byte> b) && a.Span.SequenceEqual(b.Span), tag);
        }

        Assert.Equal(FontFileKind.Sfnt, back.Container);
        Assert.Equal(source.GlyphCount, back.GlyphCount);
        foreach (string tag in (string[])["cmap", "GSUB", "GPOS", "hmtx", "name", "post", "OS/2"])
        {
            Assert.True(source.TryGetTable(new FontTag(tag), out ReadOnlyMemory<byte> a) && back.TryGetTable(new FontTag(tag), out ReadOnlyMemory<byte> b) && a.Span.SequenceEqual(b.Span), tag);
        }

        // To standard output, and with a template.
        ToolRun stdout = _tool.Run("font", "convert", "NotoSans-Regular.ttf", "-o", "-");
        Expect(0, stdout);
        Assert.Equal(FontFileKind.Woff2, FontLoader.Probe(stdout.Bytes).Kind);
        Expect(0, _tool.Run("font", "convert", "NotoSans-Regular.ttf", "-o", "t/{name}-web.{format}", "-f", "woff"));
        Assert.Equal(FontFileKind.Woff, Probe("t/NotoSans-Regular-web.woff").Kind);
    }

    [Fact]
    public void ConvertOptions()
    {
        Font("NotoSans-Regular.ttf");
        Expect(0, _tool.Run("font", "convert", "NotoSans-Regular.ttf", "-o", "t.woff2"));
        Expect(0, _tool.Run("font", "convert", "NotoSans-Regular.ttf", "-o", "plain.woff2", "--no-transform"));
        Assert.True(new FileInfo(_tool.PathOf("plain.woff2")).Length > new FileInfo(_tool.PathOf("t.woff2")).Length);

        File.WriteAllText(_tool.PathOf("meta.xml"), """<?xml version="1.0" encoding="UTF-8"?><metadata version="1.0"><vendor name="Test"/></metadata>""");
        Expect(0, _tool.Run("font", "convert", "NotoSans-Regular.ttf", "-o", "m.woff", "--metadata", "meta.xml"));
        Assert.Contains("vendor name=\"Test\"", Typeface.FromFile(_tool.PathOf("m.woff")).GetWoffMetadata(), StringComparison.Ordinal);

        Expect(ExitCodes.Usage, _tool.Run("font", "convert", "NotoSans-Regular.ttf", "-o", "m.ttf", "--metadata", "meta.xml"));
        Expect(ExitCodes.Usage, _tool.Run("font", "convert", "NotoSans-Regular.ttf", "-o", "m.woff2", "--metadata", "missing.xml"));
        Expect(ExitCodes.Usage, _tool.Run("font", "convert", "NotoSans-Regular.ttf", "-o", "x.woff2", "--format", "png"));
        Expect(ExitCodes.Usage, _tool.Run("font", "convert", "NotoSans-Regular.ttf"));
    }

    [Fact]
    public void CollectionsConvertToWoff2OrTtcOnly()
    {
        Font("derived/NotoSansSerif.ttc");
        Expect(0, _tool.Run("font", "convert", "NotoSansSerif.ttc", "-o", "c.woff2"));
        FontProbe web = Probe("c.woff2");
        Assert.Equal((FontFileKind.Woff2, 2), (web.Kind, web.FaceCount));
        Expect(0, _tool.Run("font", "convert", "c.woff2", "-o", "c.ttc"));
        FontProbe ttc = Probe("c.ttc");
        Assert.Equal((FontFileKind.Collection, 2), (ttc.Kind, ttc.FaceCount));

        Expect(ExitCodes.Usage, _tool.Run("font", "convert", "NotoSansSerif.ttc", "-o", "c.woff"));
        Expect(ExitCodes.Usage, _tool.Run("font", "convert", "c.woff2", "-o", "c.ttf"));
        Font("NotoSans-Regular.ttf");
        Expect(ExitCodes.Usage, _tool.Run("font", "convert", "NotoSans-Regular.ttf", "-o", "one.ttc"));
    }

    [Fact]
    public void BatchesFoldersAndFailures()
    {
        Font("NotoSans-Regular.ttf", "in/a.ttf");
        Font("Roboto-Regular.ttf", "in/sub/b.ttf");
        Font("SourceSans3-Regular.otf", "in/c.otf");
        File.WriteAllText(_tool.PathOf("in/readme.txt"), "not a font");
        Expect(0, _tool.Run("font", "convert", "in", "--recursive", "-o", "web/{dir}/{name}.woff2", "--jobs", "2"));
        Assert.True(File.Exists(_tool.PathOf("web/a.woff2")));
        Assert.True(File.Exists(_tool.PathOf("web/sub/b.woff2")));
        Assert.True(File.Exists(_tool.PathOf("web/c.woff2")));

        Expect(ExitCodes.Usage, _tool.Run("font", "convert", "in"));
        Expect(ExitCodes.Usage, _tool.Run("font", "convert", "in/a.ttf", "in/c.otf", "-o", "one.woff2"));

        // A file that is no font fails alone; the rest are written.
        File.WriteAllText(_tool.PathOf("bad.ttf"), "not a font at all");
        ToolRun run = _tool.Run("font", "convert", "bad.ttf", "in/a.ttf", "-o", "mixed/");
        Expect(ExitCodes.Failed, run);
        Assert.Contains("not a TrueType", run.Error, StringComparison.Ordinal);
        Assert.True(File.Exists(_tool.PathOf("mixed/a.woff2")));

        // In place: each input written over in its own format; never without --in-place.
        Expect(ExitCodes.Usage, _tool.Run("font", "convert", "in/a.ttf", "-o", "in/a.ttf"));
        Expect(0, _tool.Run("font", "convert", "web/a.woff2", "--in-place", "--no-transform"));
        Assert.Equal(FontFileKind.Woff2, Probe("web/a.woff2").Kind);

        // Limits apply to the font as it unpacks.
        Expect(ExitCodes.Limit, _tool.Run("font", "convert", "web/c.woff2", "-o", "c.otf", "--limit", "memory=100KB"));
    }

    [Fact]
    public void SubsetKeepsTheAskedCharactersAndReportsTheRest()
    {
        Font("NotoSans-Regular.ttf");
        ToolRun run = _tool.Run("font", "subset", "NotoSans-Regular.ttf", "--text", "Hello, office", "--text", "Å一", "-o", "out/");
        Expect(0, run);
        Assert.Matches(@"NotoSans-Regular\.ttf: \d+ of 3,884 glyphs kept; 1 of 11 characters missing: U\+4E00 一; 621,572 -> [\d,]+ bytes \(woff2\)", run.Text);
        Typeface full = Typeface.FromFile(_tool.PathOf("NotoSans-Regular.ttf"));
        Typeface subset = Typeface.FromFile(_tool.PathOf("out/NotoSans-Regular.woff2"));
        Assert.Equal(FontFileKind.Woff2, subset.Container);
        foreach (char c in "Hello, officeÅ")
        {
            Assert.True(subset.TryGetGlyph(c, out _), c.ToString());
        }

        // Layout is kept by default, cut down and renumbered, so the subset shapes as the full font does (the fi ligature included).
        Assert.True(subset.TryGetTable(new FontTag("GSUB"), out _));
        Assert.True(subset.GlyphCount < 40, $"{subset.GlyphCount} glyphs.");
        GlyphRun before = new Egami.Fonts.Font(full, 20).Shape("office"), after = new Egami.Fonts.Font(subset, 20).Shape("office");
        Assert.Equal(before.Count, after.Count);
        Assert.Equal(before.Positions.ToArray(), after.Positions.ToArray());
        Assert.True(after.Count < "office".Length, "A ligature forms.");

        // The cmap maps the asked characters only: not U+FB01, though the fi ligature glyph is kept.
        Assert.False(subset.TryGetGlyph(0xFB01, out ushort fi) && fi != 0);

        // --no-layout: no layout tables, dense ids, a smaller file.
        Expect(0, _tool.Run("font", "subset", "NotoSans-Regular.ttf", "--text", "Hello, office", "--no-layout", "-o", "small.woff2"));
        Typeface small = Typeface.FromFile(_tool.PathOf("small.woff2"));
        Assert.False(small.TryGetTable(new FontTag("GSUB"), out _));
        Assert.True(small.GlyphCount < 20);
        Assert.True(new FileInfo(_tool.PathOf("small.woff2")).Length < new FileInfo(_tool.PathOf("out/NotoSans-Regular.woff2")).Length);

        // --retain-gids keeps the ids, with layout or without.
        foreach (string[] extra in (string[][])[[], ["--no-layout"]])
        {
            Expect(0, _tool.Run(["font", "subset", "NotoSans-Regular.ttf", "--text", "office", .. extra, "--retain-gids", "-o", "ids.ttf"]));
            Typeface ids = Typeface.FromFile(_tool.PathOf("ids.ttf"));
            Assert.Equal(full.GetGlyph('e'), ids.GetGlyph('e'));
            Assert.Equal(FontFileKind.Sfnt, ids.Container);
            Assert.Equal(extra.Length == 0, ids.TryGetTable(new FontTag("GSUB"), out _));
            if (extra.Length == 0)
            {
                Assert.Equal(new Egami.Fonts.Font(full, 20).Shape("office").Glyphs.ToArray(), new Egami.Fonts.Font(ids, 20).Shape("office").Glyphs.ToArray());
            }
        }
    }

    [Fact]
    public void SubsetTakesTextFilesAndUnicodeRanges()
    {
        Font("NotoSans-Regular.ttf");
        Directory.CreateDirectory(_tool.PathOf("pages"));
        File.WriteAllText(_tool.PathOf("pages/a.html"), "<p>Grüße</p>\n");
        File.WriteAllText(_tool.PathOf("pages/b.html"), "<p>Привет</p>\r\n");
        ToolRun run = _tool.Run("font", "subset", "NotoSans-Regular.ttf", "--text-file", "pages/*.html", "--unicodes", "U+0030-0039, U+00A9", "-o", "s.ttf");
        Expect(0, run);
        Assert.Contains("all ", run.Text, StringComparison.Ordinal);
        Assert.Contains("10 characters in the ranges", run.Text, StringComparison.Ordinal);
        Typeface subset = Typeface.FromFile(_tool.PathOf("s.ttf"));
        foreach (char c in "<p>/GrüßeПривет0123456789©")
        {
            Assert.True(subset.TryGetGlyph(c, out _), c.ToString());
        }

        Assert.False(subset.TryGetGlyph('A', out _));

        // Wildcards, and a text file from standard input.
        ToolRun wild = _tool.Run(["font", "subset", "NotoSans-Regular.ttf", "--unicodes", "U+4?", "--text-file", "-", "-o", "w.otf", "-f", "ttf"], "ż"u8.ToArray());
        Expect(0, wild);
        Typeface w = Typeface.FromFile(_tool.PathOf("w.otf"));
        Assert.True(w.TryGetGlyph('A', out _), wild.Text);
        Assert.True(w.TryGetGlyph('O', out _), wild.Text);
        Assert.True(w.TryGetGlyph('ż', out _), wild.Text);
        Assert.False(w.TryGetGlyph('P', out _));
    }

    [Theory]
    [InlineData("--unicodes", "0041")]
    [InlineData("--unicodes", "U+")]
    [InlineData("--unicodes", "U+0041-0030")]
    [InlineData("--unicodes", "U+110000")]
    [InlineData("--unicodes", "U+4?1")]
    [InlineData("--variation", "wght")]
    [InlineData("--variation", "wght=heavy")]
    [InlineData("--format", "ttc")]
    [InlineData("--face", "-1")]
    [InlineData("--text-file", "missing.txt")]
    public void BadSubsetValuesAreUsageErrors(string option, string value)
    {
        Font("NotoSans-Regular.ttf");
        Expect(ExitCodes.Usage, _tool.Run("font", "subset", "NotoSans-Regular.ttf", "--text", "a", option, value, "-o", "x.woff2"));
    }

    [Fact]
    public void SubsetNeedsSomethingToKeep()
    {
        Font("NotoSans-Regular.ttf");
        ToolRun run = _tool.Run("font", "subset", "NotoSans-Regular.ttf", "-o", "x.woff2");
        Expect(ExitCodes.Usage, run);
        Assert.Contains("--text, --text-file or --unicodes", run.Error, StringComparison.Ordinal);

        // A text of controls only keeps nothing either.
        Expect(ExitCodes.Usage, _tool.Run("font", "subset", "NotoSans-Regular.ttf", "--text", "\n\t", "-o", "x.woff2"));
    }

    [Fact]
    public void VariableFontsSubsetToAStaticInstance()
    {
        Font("derived/NotoSans-VF-subset.ttf");
        ToolRun plain = _tool.Run("font", "subset", "NotoSans-VF-subset.ttf", "--text", "Hello", "-o", "default.ttf");
        Expect(0, plain);
        Assert.Contains("variable font; the subset drops its axes", plain.Error, StringComparison.Ordinal);
        Assert.Contains("static at wght=400 wdth=100", plain.Text, StringComparison.Ordinal);

        ToolRun bold = _tool.Run("font", "subset", "NotoSans-VF-subset.ttf", "--text", "Hello", "--variation", "wght=700", "-o", "bold.ttf");
        Expect(0, bold);
        Assert.DoesNotContain("drops its axes", bold.Error, StringComparison.Ordinal);
        Assert.Contains("static at wght=700 wdth=100", bold.Text, StringComparison.Ordinal);
        Typeface a = Typeface.FromFile(_tool.PathOf("default.ttf")), b = Typeface.FromFile(_tool.PathOf("bold.ttf"));
        Assert.False(a.IsVariable);
        Assert.False(b.IsVariable);
        Assert.True(b.GetGlyphExtents(b.GetGlyph('H')).Width > a.GetGlyphExtents(a.GetGlyph('H')).Width);

        Expect(ExitCodes.Usage, _tool.Run("font", "subset", "NotoSans-VF-subset.ttf", "--text", "Hello", "--variation", "slnt=-10", "-o", "x.ttf"));
        Font("NotoSans-Regular.ttf");
        ToolRun ignored = _tool.Run("font", "subset", "NotoSans-Regular.ttf", "--text", "Hello", "--variation", "wght=700", "-o", "y.ttf");
        Expect(0, ignored);
        Assert.Contains("not a variable font", ignored.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void KeepVariationsWritesAVariableSubset()
    {
        Font("derived/NotoSans-VF-subset.ttf");
        ToolRun kept = _tool.Run("font", "subset", "NotoSans-VF-subset.ttf", "--text", "Hello", "--keep-variations", "-o", "variable.woff2");
        Expect(0, kept);
        Assert.DoesNotContain("drops its axes", kept.Error, StringComparison.Ordinal);
        Assert.Contains("variable: wght 100-900, wdth 62.5-100", kept.Text, StringComparison.Ordinal);
        Typeface variable = Typeface.FromFile(_tool.PathOf("variable.woff2"));
        Assert.True(variable.IsVariable);
        Assert.Equal(["wght", "wdth"], variable.VariationAxes.Select(a => a.Tag.ToString()));

        ToolRun pinned = _tool.Run("font", "subset", "NotoSans-VF-subset.ttf", "--text", "Hello", "--keep-variations", "--variation", "wght=700", "-o", "pinned.ttf");
        Expect(0, pinned);
        Assert.Contains("variable: wdth 62.5-100, pinned at wght=700", pinned.Text, StringComparison.Ordinal);
        Assert.Equal(["wdth"], Typeface.FromFile(_tool.PathOf("pinned.ttf")).VariationAxes.Select(a => a.Tag.ToString()));
        ToolRun all = _tool.Run("font", "subset", "NotoSans-VF-subset.ttf", "--text", "Hello", "--keep-variations", "--variation", "wght=700,wdth=80", "-o", "all.ttf");
        Expect(0, all);
        Assert.Contains("static at wght=700 wdth=80", all.Text, StringComparison.Ordinal);
        Assert.False(Typeface.FromFile(_tool.PathOf("all.ttf")).IsVariable);
        Font("derived/SourceSans3-VF-subset.otf");
        ToolRun cff2 = _tool.Run("font", "subset", "SourceSans3-VF-subset.otf", "--text", "Hello", "--keep-variations", "-o", "cff2.woff2");
        Expect(0, cff2);
        Typeface cff2Variable = Typeface.FromFile(_tool.PathOf("cff2.woff2"));
        Assert.True(cff2Variable.IsVariable);
        Assert.Equal(FontOutlines.Cff, cff2Variable.Outlines);
        Font("NotoSans-Regular.ttf");
        ToolRun ignored = _tool.Run("font", "subset", "NotoSans-Regular.ttf", "--text", "Hello", "--keep-variations", "-o", "y.ttf");
        Expect(0, ignored);
        Assert.Contains("not a variable font; --keep-variations is ignored", ignored.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void SubsetOptionsForHintingNamesFacesAndFormats()
    {
        Font("NotoSans-Regular.ttf");
        Expect(0, _tool.Run("font", "subset", "NotoSans-Regular.ttf", "--text", "Hinting", "-o", "hinted.ttf"));
        Expect(0, _tool.Run("font", "subset", "NotoSans-Regular.ttf", "--text", "Hinting", "--no-hinting", "--name-prefix", "ABCDEF+", "-o", "bare.ttf"));
        Typeface hinted = Typeface.FromFile(_tool.PathOf("hinted.ttf")), bare = Typeface.FromFile(_tool.PathOf("bare.ttf"));
        Assert.True(hinted.TryGetTable(new FontTag("fpgm"), out _));
        Assert.False(bare.TryGetTable(new FontTag("fpgm"), out _));
        Assert.False(bare.TryGetTable(new FontTag("prep"), out _));
        Assert.StartsWith("ABCDEF+", bare.PostScriptName, StringComparison.Ordinal);
        Assert.True(new FileInfo(_tool.PathOf("bare.ttf")).Length < new FileInfo(_tool.PathOf("hinted.ttf")).Length);

        // The dotted circle: left out for Latin text with a combining mark, kept with --keep-dotted-circle.
        Expect(0, _tool.Run("font", "subset", "NotoSans-Regular.ttf", "--text", "q̃", "-o", "marks.ttf"));
        Expect(0, _tool.Run("font", "subset", "NotoSans-Regular.ttf", "--text", "q̃", "--keep-dotted-circle", "-o", "circle.ttf"));
        Assert.Equal(Typeface.FromFile(_tool.PathOf("marks.ttf")).GlyphCount + 1, Typeface.FromFile(_tool.PathOf("circle.ttf")).GlyphCount);

        Expect(0, _tool.Run("font", "subset", "NotoSans-Regular.ttf", "--text", "Hinting", "-o", "w1.woff"));
        Assert.Equal(FontFileKind.Woff, Probe("w1.woff").Kind);

        Font("derived/NotoSansSerif.ttc");
        Expect(0, _tool.Run("font", "subset", "NotoSansSerif.ttc", "--text", "Serif", "--face", "1", "-o", "serif.ttf"));
        Assert.Contains("Serif", Typeface.FromFile(_tool.PathOf("serif.ttf")).FamilyName, StringComparison.Ordinal);
        Expect(ExitCodes.Usage, _tool.Run("font", "subset", "NotoSansSerif.ttc", "--text", "Serif", "--face", "2", "-o", "serif.ttf"));

        // Through standard output the report goes to standard error.
        ToolRun stdout = _tool.Run("font", "subset", "NotoSans-Regular.ttf", "--text", "Hi", "-o", "-");
        Expect(0, stdout);
        Assert.Equal(FontFileKind.Woff2, FontLoader.Probe(stdout.Bytes).Kind);
        Assert.Empty(stdout.Text);
        Assert.Contains("glyphs kept", stdout.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void SubsetWarnsAboutTablesItLeavesOut()
    {
        Font("derived/NotoColorEmoji-COLRv1-subset.ttf");
        ToolRun run = _tool.Run("font", "subset", "NotoColorEmoji-COLRv1-subset.ttf", "--unicodes", "U+1F600-1F64F", "-o", "e.ttf");
        Expect(0, run);
        Assert.Contains("leaves out COLR, CPAL", run.Error, StringComparison.Ordinal);
        Assert.Contains("(color glyphs)", run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DejaVuSans.ttf", "(x+y)", "MATH (math layout)")]
    [InlineData("derived/NotoSans-kern.ttf", "Hi", "kern (legacy kerning)")]
    public void SubsetWarnsAboutLayoutTablesOnlyWithoutLayout(string file, string text, string warning)
    {
        // With the layout closure the subset keeps MATH, kern and vertical metrics, cut down (a kern table with no pair of the
        // kept glyphs goes, losing nothing); --no-layout leaves them out and says so.
        Font(file);
        string name = Path.GetFileName(file);
        ToolRun run = _tool.Run("font", "subset", name, "--text", text, "-o", "a.ttf");
        Expect(0, run);
        Assert.DoesNotContain("leaves out", run.Error, StringComparison.Ordinal);
        run = _tool.Run("font", "subset", name, "--text", text, "--no-layout", "-o", "b.ttf");
        Expect(0, run);
        Assert.Contains("leaves out " + warning, run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void InfoDescribesFontsAsTextAndJson()
    {
        Font("NotoSans-Regular.ttf");
        Font("derived/NotoSans-VF-subset.ttf");
        Font("derived/NotoSansSerif.woff2");
        ToolRun text = _tool.Run("font", "info", "NotoSans-Regular.ttf", "NotoSans-VF-subset.ttf", "NotoSansSerif.woff2");
        Expect(0, text);
        Assert.Contains("NotoSans-Regular.ttf: TrueType font, 621,572 bytes", text.Text, StringComparison.Ordinal);
        Assert.Contains("name: Noto Sans Regular (NotoSans-Regular)", text.Text, StringComparison.Ordinal);
        Assert.Contains("outlines: TrueType; 3,884 glyphs; 1000 units per em", text.Text, StringComparison.Ordinal);
        Assert.Contains("embedding: installable", text.Text, StringComparison.Ordinal);
        Assert.Contains("tables (17): GDEF GPOS GSUB OS/2 cmap cvt fpgm", text.Text, StringComparison.Ordinal);
        Assert.Contains("Basic Latin (U+0000-007F): 97 of 128", text.Text, StringComparison.Ordinal);
        Assert.Contains("axes: wght 100-900 (default 400), wdth 62.5-100 (default 100)", text.Text, StringComparison.Ordinal);
        Assert.Contains("NotoSansSerif.woff2: WOFF2 collection of 2 fonts", text.Text, StringComparison.Ordinal);
        Assert.Contains("  font 1:", text.Text, StringComparison.Ordinal);

        ToolRun json = _tool.Run("font", "info", "NotoSans-Regular.ttf", "NotoSansSerif.woff2", "--json");
        Expect(0, json);
        using JsonDocument document = JsonDocument.Parse(json.Text);
        JsonElement files = document.RootElement.GetProperty("files");
        Assert.Equal(2, files.GetArrayLength());
        JsonElement face = files[0].GetProperty("faces")[0];
        Assert.Equal("sfnt", files[0].GetProperty("container").GetString());
        Assert.Equal("Noto Sans", face.GetProperty("family").GetString());
        Assert.Equal(3884, face.GetProperty("glyphs").GetInt32());
        Assert.Equal(1000, face.GetProperty("unitsPerEm").GetInt32());
        Assert.Equal("installable", face.GetProperty("embedding").GetProperty("usage").GetString());
        Assert.Equal(17, face.GetProperty("tables").GetArrayLength());
        Assert.Contains("U+0020-007E, U+00A0-", face.GetProperty("unicodeRange").GetString(), StringComparison.Ordinal);
        Assert.Contains("SIL Open Font License", face.GetProperty("names").GetProperty("license").GetString(), StringComparison.Ordinal);
        Assert.Equal(2965, face.GetProperty("characters").GetInt32());
        Assert.Equal("woff2", files[1].GetProperty("container").GetString());
        Assert.Equal(2, files[1].GetProperty("faces").GetArrayLength());

        // A bare CFF font has no tables to list, but is described.
        Font("derived/SourceSans3.cff");
        Expect(0, _tool.Run("font", "info", "SourceSans3.cff"));
        File.WriteAllText(_tool.PathOf("bad.woff2"), "wOF2 but not really");
        Expect(ExitCodes.Failed, _tool.Run("font", "info", "bad.woff2"));
    }

    [Fact]
    public void ReadsWhatTheOtherCommandsWrite()
    {
        Font("SourceSans3-Regular.otf");
        Expect(0, _tool.Run("font", "subset", "SourceSans3-Regular.otf", "--text", "CFF outlines", "-o", "s.otf"));
        ToolRun info = _tool.Run("font", "info", "s.otf");
        Expect(0, info);
        Assert.Contains("OpenType font", info.Text, StringComparison.Ordinal);
        Assert.Contains("outlines: CFF;", info.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void InfoReadsAMacintoshResourceForkAndTheOtherCommandsRefuseIt()
    {
        _tool.Copy(Path.Combine("..", "images", "fuzz", "dfont-seeds", "suitcase.dfont"), "suitcase.dfont");
        ToolRun info = _tool.Run("font", "info", "suitcase.dfont");
        Expect(0, info);
        Assert.Contains("Macintosh resource fork with 2 fonts", info.Text, StringComparison.Ordinal);
        Assert.Contains("  font 1:", info.Text, StringComparison.Ordinal);

        ToolRun convert = _tool.Run("font", "convert", "suitcase.dfont", "-o", "out.woff2");
        Assert.NotEqual(0, convert.Code);
        Assert.Contains("Macintosh resource fork", convert.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadableConvertWritesOneFontOfAResourceForkAsPlainTrueType()
    {
        _tool.Copy(Path.Combine("..", "images", "fuzz", "dfont-seeds", "suitcase.dfont"), "suitcase.dfont");

        // The suitcase holds two fonts: one is picked, and TrueType is the default.
        ToolRun both = _tool.Run("font", "convert", "suitcase.dfont", "--loadable", "-o", "x.ttf");
        Assert.NotEqual(0, both.Code);
        Assert.Contains("2 fonts; --face picks one", both.Error, StringComparison.Ordinal);

        Expect(0, _tool.Run("font", "convert", "suitcase.dfont", "--loadable", "--face", "1", "-o", "out/"));
        Assert.Equal(FontFileKind.Sfnt, Probe("out/suitcase.ttf").Kind);
        Assert.True(Typeface.FromFile(_tool.PathOf("out/suitcase.ttf")).GlyphCount > 5);

        Expect(0, _tool.Run("font", "convert", "suitcase.dfont", "--loadable", "--face", "0", "-o", "w.woff2"));
        Assert.Equal(FontFileKind.Woff2, Probe("w.woff2").Kind);

        Assert.NotEqual(0, _tool.Run("font", "convert", "suitcase.dfont", "--loadable", "--face", "5", "-o", "y.ttf").Code);
        Assert.NotEqual(0, _tool.Run("font", "convert", "suitcase.dfont", "--loadable", "--face", "0", "-o", "z.otf").Code);
        Assert.NotEqual(0, _tool.Run("font", "convert", "suitcase.dfont", "--face", "0", "-o", "z.woff2").Code);
    }

    [Fact]
    public void LoadableConvertTakesAPlainFontToo()
    {
        Font("NotoSans-Regular.ttf");
        Expect(0, _tool.Run("font", "convert", "NotoSans-Regular.ttf", "--loadable", "-o", "out/"));
        Assert.Equal(FontFileKind.Sfnt, Probe("out/NotoSans-Regular.ttf").Kind);
    }

    [Fact]
    public void InfoDescribesTexAndType1Files()
    {
        Seed("tfm", "text.tfm");
        Seed("vf", "sample.vf");
        Seed("pk", "sample.pk", "sample.600pk");
        Seed("type1", "binary.pfb");
        File.WriteAllText(_tool.PathOf("my.enc"), "/MyEncoding [ /A /B 254 { /.notdef } repeat ] def\n");
        File.WriteAllText(_tool.PathOf("my.map"), "ptmr8r Times-Roman \"TeXBase1Encoding ReEncodeFont\" <8r.enc <utmr8a.pfb\n");

        ToolRun run = _tool.Run("font", "info", "--json", "text.tfm", "sample.vf", "sample.600pk", "binary.pfb", "my.enc", "my.map");
        Expect(0, run);
        using JsonDocument json = JsonDocument.Parse(run.Text);
        JsonElement[] files = [.. json.RootElement.GetProperty("files").EnumerateArray()];
        Assert.Equal(["tfm", "vf", "pk", "type1", "enc", "map"], files.Select(f => f.GetProperty("container").GetString()!));
        Assert.True(files[0].GetProperty("tex").GetProperty("characters").GetInt32() > 0);
        Assert.Equal("TeX text", files[0].GetProperty("tex").GetProperty("codingScheme").GetString());
        Assert.Equal(JsonValueKind.Array, files[1].GetProperty("tex").GetProperty("fonts").ValueKind);
        Assert.True(files[2].GetProperty("tex").GetProperty("glyphs").GetInt32() > 0);
        Assert.True(files[3].GetProperty("tex").GetProperty("glyphs").GetInt32() > 0);
        Assert.Equal("MyEncoding", files[4].GetProperty("tex").GetProperty("encodingName").GetString());
        Assert.Equal("Times-Roman", files[5].GetProperty("tex").GetProperty("fonts")[0].GetProperty("postScriptName").GetString());

        ToolRun text = _tool.Run("font", "info", "text.tfm", "my.map");
        Expect(0, text);
        Assert.Contains("text.tfm: TeX font metrics", text.Text, StringComparison.Ordinal);
        Assert.Contains("ligature pairs:", text.Text, StringComparison.Ordinal);
        Assert.Contains("TFM ptmr8r", text.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Type1AndTexFontsConvertToOpenType()
    {
        Seed("type1", "binary.pfb");
        Expect(0, _tool.Run("font", "convert", "binary.pfb", "-o", "out.otf"));
        Typeface source = Typeface.FromFile(_tool.PathOf("binary.pfb")), made = Typeface.FromFile(_tool.PathOf("out.otf"));
        Assert.Equal(FontFileKind.Sfnt, made.Container);
        Assert.Equal(source.GlyphCount, made.GlyphCount);
        for (ushort g = 0; g < source.GlyphCount; g++)
        {
            Assert.Equal(source.GetAdvance(g), made.GetAdvance(g));
        }

        Expect(0, _tool.Run("font", "convert", "binary.pfb", "-o", "out.woff2"));
        Assert.Equal(FontFileKind.Woff2, Probe("out.woff2").Kind);
        Expect(ExitCodes.Usage, _tool.Run("font", "convert", "binary.pfb", "-o", "out.ttf"));
        Expect(ExitCodes.Usage, _tool.Run("font", "convert", "binary.pfb", "--in-place"));

        // A metrics file takes its glyphs from the bitmap font beside it.
        Seed("tfm", "text.tfm", "pair/sample.tfm");
        Seed("pk", "sample.pk", "pair/sample.600pk");
        Expect(0, _tool.Run("font", "convert", "pair/sample.tfm", "-o", "tex.otf"));
        Assert.True(Typeface.FromFile(_tool.PathOf("tex.otf")).GlyphCount > 1);

        Seed("tfm", "text.tfm", "lone/egami-no-such-font.tfm");
        ToolRun lone = _tool.Run("font", "convert", "lone/egami-no-such-font.tfm", "-o", "none.otf");
        Assert.NotEqual(0, lone.Code);
        Assert.Contains("only metrics were found", lone.Error, StringComparison.Ordinal);
        Expect(ExitCodes.Usage, _tool.Run("font", "convert", "--tex", "egami-no-such-font", "-o", "none.otf"));
    }

    [Fact]
    public void InfoReadsAFontOfManyWideCharacterMaps()
    {
        File.WriteAllBytes(_tool.PathOf("wide.ttf"), WithMaps(File.ReadAllBytes(Path.Combine(Tool.Images, "..", "fonts", "NotoSans-Regular.ttf")), 32));

        long before = GC.GetAllocatedBytesForCurrentThread();
        ToolRun run = _tool.Run("font", "info", "wide.ttf", "--json");
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Expect(0, run);
        using JsonDocument json = JsonDocument.Parse(run.Text);
        Assert.Equal(0x110000, json.RootElement.GetProperty("files")[0].GetProperty("faces")[0].GetProperty("characters").GetInt32());
        Assert.True(allocated < 100_000_000, $"{allocated:N0} bytes allocated");
    }

    // The font with a cmap of many records that all point at one format 13 subtable mapping every code point to glyph 1.
    private static byte[] WithMaps(byte[] font, int records)
    {
        byte[] cmap = new byte[4 + (records * 8) + 28];
        BinaryPrimitives.WriteUInt16BigEndian(cmap.AsSpan(2), (ushort)records);
        int subtable = 4 + (records * 8);
        for (int i = 0; i < records; i++)
        {
            Span<byte> record = cmap.AsSpan(4 + (i * 8));
            BinaryPrimitives.WriteUInt16BigEndian(record, 3);
            BinaryPrimitives.WriteUInt16BigEndian(record[2..], 10);
            BinaryPrimitives.WriteInt32BigEndian(record[4..], subtable);
        }

        Span<byte> map = cmap.AsSpan(subtable);
        BinaryPrimitives.WriteUInt16BigEndian(map, 13);
        BinaryPrimitives.WriteInt32BigEndian(map[4..], 28);
        BinaryPrimitives.WriteInt32BigEndian(map[12..], 1);
        BinaryPrimitives.WriteInt32BigEndian(map[20..], 0x10FFFF);
        BinaryPrimitives.WriteInt32BigEndian(map[24..], 1);

        int tables = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (int i = 0; i < tables; i++)
        {
            Span<byte> entry = font.AsSpan(12 + (i * 16), 16);
            if (entry[..4].SequenceEqual("cmap"u8))
            {
                BinaryPrimitives.WriteInt32BigEndian(entry[8..], font.Length);
                BinaryPrimitives.WriteInt32BigEndian(entry[12..], cmap.Length);
            }
        }

        return [.. font, .. cmap];
    }

    private void Seed(string kind, string file, string? name = null) => _tool.Copy(Path.Combine("fuzz", kind + "-seeds", file), name ?? file);

    private void Font(string file, string? name = null) => _tool.Copy(Path.Combine("..", "fonts", file), name ?? Path.GetFileName(file));

    private FontProbe Probe(string name) => FontLoader.Probe(File.ReadAllBytes(_tool.PathOf(name)));

    private static void Expect(int code, ToolRun run) => Assert.True(run.Code == code, $"exit {run.Code}, expected {code}: {run.Error}");
}
