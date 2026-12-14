using System.Text;

using Egami.Fonts.TeX;

namespace Egami.Fonts.Tests.TeX;

/// <summary>Encoding files and map lines, as the dvips, pdfTeX and dvipdfm forms write them.</summary>
public class TexFontMapTests
{
    private static TexFontMapEntry Line(string line)
    {
        TexFontMap map = TexFontMap.Load(Encoding.Latin1.GetBytes(line), new FontLoadOptions { Strict = true });
        return Assert.Single(map.Entries);
    }

    private static void Damaged(string line, string problem)
    {
        var seen = new List<EgamiDiagnostic>();
        var options = new FontLoadOptions { Context = EgamiContext.Default with { Diagnostics = seen.Add } };
        TexFontMap.Load(Encoding.Latin1.GetBytes(line), options);
        EgamiDiagnostic diagnostic = Assert.Single(seen);
        Assert.Equal("Font.BadTexMap", diagnostic.Id);
        Assert.Contains(problem, diagnostic.Message, StringComparison.Ordinal);
        Assert.Throws<CorruptDataException>(() => TexFontMap.Load(Encoding.Latin1.GetBytes(line), new FontLoadOptions { Strict = true }));
    }

    [Fact]
    public void ADvipsLineGivesNameEncodingAndFont()
    {
        TexFontMapEntry entry = Line("ptmr8y NimbusRomNo9L-Regu \" TeXnANSIEncoding ReEncodeFont \" <texnansi.enc <utmr8a.pfb");
        Assert.Equal("ptmr8y", entry.TfmName);
        Assert.Equal("NimbusRomNo9L-Regu", entry.PostScriptName);
        Assert.Equal("texnansi.enc", entry.EncodingFile);
        Assert.Equal("utmr8a.pfb", entry.FontFile);
        Assert.Equal(TexFontEmbedding.Subset, entry.Embedding);
        Assert.Equal("TeXnANSIEncoding ReEncodeFont", entry.Special);
        Assert.Null(entry.Flags);
        Assert.Equal(0, entry.Slant);
        Assert.Equal(1, entry.Extend);
    }

    [Theory]
    [InlineData("psyro StandardSymL \".167 SlantFont\"          <usyr.pfb", 0.167, 1)]
    [InlineData("pcrr8rn Courier  \".85 ExtendFont\" <8r.enc <pcrr8a.pfb", 0, 0.85)]
    [InlineData("x Y <y.pfb \" -.2 SlantFont 1.2 ExtendFont \"", -0.2, 1.2)]
    public void SlantAndExtensionComeFromTheQuotes(string line, double slant, double extend)
    {
        TexFontMapEntry entry = Line(line);
        Assert.Equal(slant, entry.Slant);
        Assert.Equal(extend, entry.Extend);
    }

    [Theory]
    [InlineData("a B <<c.pfb", "c.pfb", null, TexFontEmbedding.Full)]
    [InlineData("a B <[vector <c.pfa", "c.pfa", "vector", TexFontEmbedding.Subset)]
    [InlineData("a B < c.pfb < d.enc", "c.pfb", "d.enc", TexFontEmbedding.Subset)]
    [InlineData("a B <8r.enc", null, "8r.enc", TexFontEmbedding.None)]
    [InlineData("a B <8r.enc <c.ttf", "c.ttf", "8r.enc", TexFontEmbedding.Subset)]
    public void TheAnglesSayWhatAFileIs(string line, string? font, string? encoding, TexFontEmbedding embedding)
    {
        TexFontMapEntry entry = Line(line);
        Assert.Equal(font, entry.FontFile);
        Assert.Equal(encoding, entry.EncodingFile);
        Assert.Equal(embedding, entry.Embedding);
    }

    [Fact]
    public void FlagsAndNamesStandWhereTheyMayStand()
    {
        TexFontMapEntry flagged = Line("pgsr8r GillSans 32");
        Assert.Equal(("GillSans", 32, null), (flagged.PostScriptName, flagged.Flags, flagged.FontFile));
        TexFontMapEntry bare = Line("psyr Symbol");
        Assert.Equal(("Symbol", null), (bare.PostScriptName, bare.Flags));
        TexFontMapEntry unnamed = Line("cmr10 4 <cmr10.pfb <extra.pro");
        Assert.Equal((null, 4), (unnamed.PostScriptName, unnamed.Flags));
        Assert.Equal(["extra.pro"], unnamed.HeaderFiles);
    }

    [Theory]
    [InlineData("ec-lmb10 lm-ec lmb10", "lm-ec.enc", "lmb10", 0, 1)]
    [InlineData("rpxpplbo    tx8r.enc    uplb8a  -s 0.167", "tx8r.enc", "uplb8a", 0.167, 1)]
    [InlineData("a default b -e .9 -r", null, "b", 0, 0.9)]
    [InlineData("rml  H Ryumin-Light", null, "Ryumin-Light", 0, 1)]
    [InlineData("omrml  UniJIS-UCS2-H Ryumin-Light -s .167", null, "Ryumin-Light", 0.167, 1)]
    public void ADvipdfmLineGivesEncodingFontAndOptions(string line, string? encoding, string font, double slant, double extend)
    {
        TexFontMapEntry entry = Line(line);
        Assert.Equal(encoding, entry.EncodingFile);
        Assert.Equal(font, entry.FontFile);
        Assert.Equal(slant, entry.Slant);
        Assert.Equal(extend, entry.Extend);
        Assert.Equal(TexFontEmbedding.Subset, entry.Embedding);
    }

    [Fact]
    public void CommentsAreSkippedAndTheFirstLineForANameCounts()
    {
        byte[] data = "% a\r\n\r\n  % b\n*c\n;d\n#e\nx One <one.pfb\r\nx Two <two.pfb\ny Why"u8.ToArray();
        TexFontMap map = TexFontMap.Load(new MemoryStream(data));
        Assert.Equal(["x", "y"], map.Entries.Select(e => e.TfmName));
        Assert.True(map.TryGetEntry("x", out TexFontMapEntry? x));
        Assert.Equal("One", x.PostScriptName);
        Assert.False(map.TryGetEntry("z", out _));

        TexFontMap joined = TexFontMap.Combine(TexFontMap.Load("y First\nz Zed"u8), map, TexFontMap.Empty);
        Assert.Equal(["y", "z", "x"], joined.Entries.Select(e => e.TfmName));
        Assert.True(joined.TryGetEntry("y", out TexFontMapEntry? y));
        Assert.Equal("First", y.PostScriptName);
    }

    [Theory]
    [InlineData("a B \"2 SlantFont\" <b.pfb", "slant")]
    [InlineData("a B \"0 ExtendFont\" <b.pfb", "extension")]
    [InlineData("a B C D <b.pfb", "a word too many")]
    [InlineData("<b.pfb", "names no font")]
    public void ABadLineIsReported(string line, string problem) => Damaged(line, problem);

    [Fact]
    public void ALineLongerThanTheLimitIsReported() => Damaged("a " + new string('b', 5000), "longer than");

    [Fact]
    public void AnEncodingFileGivesItsNameAndGlyphs()
    {
        byte[] data = EncodingFile("% LIGKERN f i =: fi ;\n/TestEncoding [", 256, "] def");
        TexEncoding encoding = TexEncoding.Load(data, new FontLoadOptions { Strict = true });
        Assert.Equal("TestEncoding", encoding.Name);
        Assert.Equal(256, encoding.Glyphs.Count);
        Assert.Equal("g0", encoding.Glyphs[0]);
        Assert.Equal("g255", encoding.Glyphs[255]);
        Assert.Equal("TestEncoding", TexEncoding.Load(new MemoryStream(data)).Name);
    }

    [Theory]
    [InlineData(10, "]", "10 names")]
    [InlineData(300, "]", "300 names")]
    [InlineData(256, "", "does not end")]
    public void AVectorOfAnotherLengthIsFilledOrCut(int count, string close, string problem)
    {
        byte[] data = EncodingFile("/E [", count, close);
        var seen = new List<EgamiDiagnostic>();
        TexEncoding encoding = TexEncoding.Load(data, new FontLoadOptions { Context = EgamiContext.Default with { Diagnostics = seen.Add } });
        EgamiDiagnostic diagnostic = Assert.Single(seen);
        Assert.Equal("Font.BadTexEncoding", diagnostic.Id);
        Assert.Contains(problem, diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(256, encoding.Glyphs.Count);
        Assert.Equal(count < 256 ? ".notdef" : "g200", encoding.Glyphs[200]);
        Assert.Throws<CorruptDataException>(() => TexEncoding.Load(data, new FontLoadOptions { Strict = true }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("name [ /a ]")]
    [InlineData("/E { /a }")]
    public void WhatIsNotAVectorIsRefused(string text) =>
        Assert.Throws<CorruptDataException>(() => TexEncoding.Load(Encoding.Latin1.GetBytes(text)));

    private static byte[] EncodingFile(string open, int count, string close) =>
        Encoding.Latin1.GetBytes(open + string.Concat(Enumerable.Range(0, count).Select(i => $" /g{i}")) + "\n" + close);
}
