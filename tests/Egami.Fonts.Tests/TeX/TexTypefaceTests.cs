using System.Text;

using Egami.Fonts.Color;
using Egami.Fonts.Shaping;
using Egami.Fonts.Tests.Type1;
using Egami.Fonts.TeX;

namespace Egami.Fonts.Tests.TeX;

/// <summary>TeX fonts made into OpenType fonts, from small texmf trees made here.</summary>
public sealed class TexTypefaceTests : IDisposable
{
    // One font unit is 1/4000 of the size, so a font at size 4000 measures in units.
    private const float Size = 4000;

    private readonly string _root = Directory.CreateTempSubdirectory("egami-textype").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Put(string relative, byte[] data)
    {
        string path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
    }

    // A to D, of widths 0.5, 0.25, 0.75 and 1 em, with a 0.3 em space.
    private static TfmBuilder Metrics()
    {
        var builder = new TfmBuilder { Scheme = "unknown" };
        builder.Widths.AddRange([TfmBuilder.One / 4, 3 * TfmBuilder.One / 4, TfmBuilder.One]);
        builder.Heights.Add(7 * TfmBuilder.One / 10);
        builder.Depths.Add(TfmBuilder.One / 5);
        builder.Character('A', 1, height: 1).Character('B', 2, depth: 1).Character('C', 3).Character('D', 4);
        builder.Parameters.AddRange([0, 3 * TfmBuilder.One / 10, 0, 0, 2 * TfmBuilder.One / 5, TfmBuilder.One]);
        return builder;
    }

    private static byte[] Outline()
    {
        var builder = new Type1Builder
        {
            Encoding = "/Encoding 256 array dup 65 /A put dup 66 /B put dup 67 /fi put dup 68 /D put readonly def",
        };
        foreach (string name in (string[])["A", "B", "fi", "D"])
        {
            builder.Glyph(name, 0, 500, "hsbw", 100, 0, "rmoveto", 200, 0, "rlineto", 0, 300, "rlineto", "closepath", "endchar");
        }

        return builder.ToPfb();
    }

    private TexFontLibrary Library(int resolution = 600) => new(new TexFontLibraryOptions
    {
        Folders = [_root],
        SearchInstalledTrees = false,
        Resolution = resolution,
    });

    private TexFont Font(TfmBuilder metrics, bool slanted = false)
    {
        Put("fonts/tfm/x/t.tfm", metrics.Build());
        Put("fonts/type1/x/outl.pfb", Outline());
        Put("fonts/map/pdftex/updmap/pdftex.map", Encoding.Latin1.GetBytes(slanted ? "t Test \".25 SlantFont 2 ExtendFont\" <outl.pfb\n" : "t Test <outl.pfb\n"));
        Assert.True(Library().TryGetFont("t", out TexFont? font));
        return font;
    }

    // Each letter at its code's own character, whatever the outline calls the glyph.
    private static string Codes(string word) => string.Concat(word.Select(c => (char)(0xF000 + c)));

    private static (ushort[] Glyphs, float Advance) Set(Typeface face, string text)
    {
        ShapedText shaped = TextShaper.Shape(text, new Font(face, Size));
        ShapedRun[] runs = [.. shaped.Lines.SelectMany(l => l.Runs)];
        return ([.. runs.SelectMany(r => r.Glyphs.GlyphIds.ToArray())], shaped.Advance);
    }

    [Fact]
    public void AnOutlineFontHasTheTfmWidthsAndItsCharactersByNameAndByCode()
    {
        TexFont font = Font(Metrics());
        Typeface face = font.ToTypeface();
        Assert.Same(face, font.ToTypeface());
        Assert.Equal(TexTypefaceLimits.None, font.TypefaceLimits);
        Assert.Equal(("t", 4000), (face.FamilyName, face.UnitsPerEm));
        Assert.True(face.TryGetTable(new FontTag("CFF "), out _));
        Assert.False(face.TryGetTable(new FontTag("GSUB"), out _));
        Assert.False(face.TryGetTable(new FontTag("GPOS"), out _));

        // .notdef, A to D and the space.
        Assert.Equal(6, face.GlyphCount);
        ushort a = face.GetGlyph('A');
        Assert.Equal(a, face.GetGlyph(0xF041));
        Assert.Equal("A", face.GetGlyphName(a));
        Assert.Equal((2000, 1000, 3000, 4000), (face.GetAdvance(a), face.GetAdvance(face.GetGlyph('B')), face.GetAdvance(face.GetGlyph(0xF043)), face.GetAdvance(face.GetGlyph('D'))));
        Assert.Equal(1200, face.GetAdvance(face.GetGlyph(' ')));
        Assert.Equal(face.GetGlyph(' '), face.GetGlyph(0xA0));

        // The glyph named fi is the fi ligature of Unicode.
        Assert.Equal(face.GetGlyph(0xF043), face.GetGlyph(0xFB01));
        Assert.Equal((2800, -800), (face.HheaMetrics.Ascent, face.HheaMetrics.Descent));

        // The outline of 1000 units per em, four times as fine.
        GlyphExtents box = face.GetGlyphExtents(a);
        Assert.Equal((400f, 0f, 1200f, 1200f), (box.XMin, box.YMin, box.XMax, box.YMax));
    }

    [Fact]
    public void TheMapsSlantAndExtendShapeTheOutlines()
    {
        Typeface face = Font(Metrics(), slanted: true).ToTypeface();
        GlyphExtents box = face.GetGlyphExtents(face.GetGlyph('A'));
        Assert.Equal((800f, 2700f), (box.XMin, box.XMax));
    }

    [Fact]
    public void LigaturesAndKernsAreTheTfmProgramsOnes()
    {
        TfmBuilder metrics = Metrics();
        metrics.Label('A').Ligature('B', 0, 'C').Kern('A', -TfmBuilder.One / 10, skip: 128);
        metrics.Label('C').Ligature('B', 0, 'D', skip: 128);
        TexFont font = Font(metrics);
        Typeface face = font.ToTypeface();
        Assert.Equal(TexTypefaceLimits.None, font.TypefaceLimits);
        ushort a = face.GetGlyph(0xF041);

        // A C made of A and B is kerned before as an A, so it has a glyph of its own.
        (ushort[] made, float width) = Set(face, "AB");
        ushort c = Assert.Single(made);
        Assert.Equal((3000f, "fi.l41"), (width, face.GetGlyphName(c)));
        (ushort[] run, float runWidth) = Set(face, "ABB");
        Assert.Equal((4000f, "D.l41"), (runWidth, face.GetGlyphName(Assert.Single(run))));
        (ushort[] three, float threeWidth) = Set(face, "AAA");
        Assert.Equal([a, a, a], three);
        Assert.Equal(6000 - 800, threeWidth);
        (ushort[] mixed, float mixedWidth) = Set(face, "AAB");
        Assert.Equal([a, c], mixed);
        Assert.Equal(5000 - 400, mixedWidth);
    }

    [Fact]
    public void ALigatureKernedByItsFirstPartHasAGlyphOfItsOwn()
    {
        // TeX kerns D before A, not before C: a C made of A and B keeps the kern.
        TfmBuilder metrics = Metrics();
        metrics.Label('A').Ligature('B', 0, 'C', skip: 128);
        metrics.Label('D').Kern('A', -TfmBuilder.One / 10, skip: 128);
        Typeface face = Font(metrics).ToTypeface();

        (ushort[] glyphs, float advance) = Set(face, "DAB");
        Assert.Equal(7000 - 400, advance);
        Assert.NotEqual(face.GetGlyph(0xF043), glyphs[1]);
        Assert.Equal(3000, face.GetAdvance(glyphs[1]));
        (ushort[] plain, float plainWidth) = Set(face, Codes("DC"));
        Assert.Equal([face.GetGlyph(0xF044), face.GetGlyph(0xF043)], plain);
        Assert.Equal(7000, plainWidth);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(11)]
    public void LigaturesThatKeepACharacterGiveWhatTeXGives(int op)
    {
        TfmBuilder metrics = Metrics();
        metrics.Label('A').Ligature('B', op, 'D', skip: 128);
        TexFont font = Font(metrics);
        Typeface face = font.ToTypeface();
        Assert.Equal(TexTypefaceLimits.None, font.TypefaceLimits);

        foreach (string word in (string[])["AB", "CABC", "AABB", "ABAB", "BA"])
        {
            TexShapedRun tex = font.Metrics.Shape(Encoding.Latin1.GetBytes(word), TexBoundaries.None);
            ushort[] expected = [.. tex.Characters.ToArray().Select(c => face.GetGlyph(0xF000 + c.Code))];
            Assert.Equal(expected, Set(face, Codes(word)).Glyphs);
        }
    }

    [Fact]
    public void ProgramsAtWordBoundariesAreNamedAsLimits()
    {
        TfmBuilder metrics = Metrics();
        metrics.Step(255, 'D', 0, 0); // The boundary character.
        metrics.Label('A').Kern('D', -TfmBuilder.One / 10, skip: 128);
        TexFont font = Font(metrics);
        Assert.Equal(TexTypefaceLimits.RightBoundary, font.TypefaceLimits);
    }

    [Fact]
    public void AFontWithMetricsOnlyHasNoTypeface()
    {
        Put("fonts/tfm/x/none.tfm", Metrics().Build());
        Assert.True(Library().TryGetFont("none", out TexFont? font));
        Assert.Throws<InvalidOperationException>(font.ToTypeface);
        Assert.Throws<InvalidOperationException>(() => font.TypefaceLimits);
    }

    [Fact]
    public void AVirtualCharactersPartsMakeOneGlyph()
    {
        Font(Metrics());
        Put("fonts/tfm/x/virt.tfm", Metrics().Build());

        // A is the base font's B; B is A twice over, half an em apart, and a rule of 0.1 by 0.2 em; C uses no font there is.
        const int Tenth = TfmBuilder.One / 10;
        var vf = new VfBuilder();
        vf.Font(name: "t").Font(number: 1, name: "gone")
            .Character('A', TfmBuilder.One / 2, [(byte)'B'])
            .Character('B', TfmBuilder.One / 4, [(byte)'A', 137, .. Word(Tenth), .. Word(2 * Tenth)])
            .Character('C', TfmBuilder.One, [172, (byte)'A']);
        Put("fonts/vf/x/virt.vf", vf.Build());
        Assert.True(Library().TryGetFont("virt", out TexFont? font));
        Assert.Equal(TexFontKind.Virtual, font.Kind);

        Typeface face = font.ToTypeface();
        Assert.Equal(TexTypefaceLimits.MissingGlyphs, font.TypefaceLimits);
        Assert.Equal("B", face.GetGlyphName(face.GetGlyph(0xF041)));
        Assert.Equal(2000, face.GetAdvance(face.GetGlyph(0xF041)));
        GlyphExtents box = face.GetGlyphExtents(face.GetGlyph(0xF042));
        Assert.Equal((400f, 0f, 1200f), (box.XMin, box.YMin, box.YMax));
        Assert.Equal(2800, box.XMax, 0.01f);

        static byte[] Word(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
    }

    [Fact]
    public void ABitmapFontHasItsPixelsAsOutlinesAndAsAStrike()
    {
        // A 3 by 3 character: a full top row, the middle of the second, the last pixel of the third.
        Put("fonts/tfm/x/bits.tfm", Metrics().Build());
        Put("fonts/pk/ljfour/public/x/bits.600pk", new PkBuilder().Short(65, 14 << 4, 3, 3, 0, 2, 0b111_010_00, 0b1000_0000).Build());
        Assert.True(Library().TryGetFont("bits", out TexFont? font));
        Assert.Equal(TexFontKind.Bitmap, font.Kind);

        Typeface face = font.ToTypeface();
        Assert.Equal(TexTypefaceLimits.MissingGlyphs, font.TypefaceLimits);
        ushort a = face.GetGlyph(0xF041);
        double pixelsPerEm = font.BitmapFont!.HorizontalPixelsPerPoint * font.BitmapFont.DesignSize.Value;
        float unit = (float)(4000 / pixelsPerEm);
        GlyphExtents box = face.GetGlyphExtents(a);
        Assert.Equal(0, box.XMin);
        Assert.Equal(3 * unit, box.XMax, 1f);
        Assert.Equal(3 * unit, box.YMax, 1f);

        EmbeddedBitmap? strike = face.GetEmbeddedBitmap(a, (float)Math.Round(pixelsPerEm));
        Assert.NotNull(strike);
        Assert.Equal((3, 3, 0, 3), (strike.Width, strike.Height, strike.BearingX, strike.BearingY));
    }

    [Fact]
    public void ABitmapFontOfUnlikeResolutionsKeepsItsShape()
    {
        // 600 pixels an inch across and 540 down.
        const int Across = 544091, Down = 489682;
        Put("fonts/tfm/x/bits.tfm", Metrics().Build());
        Put("fonts/pk/ljfour/public/x/bits.600pk", new PkBuilder(resolution: Across, verticalResolution: Down).Short(65, 14 << 4, 3, 3, 0, 2, 0b111_010_00, 0b1000_0000).Build());
        Assert.True(Library().TryGetFont("bits", out TexFont? font));

        Typeface face = font.ToTypeface();
        double across = font.BitmapFont!.HorizontalPixelsPerPoint * 10, down = font.BitmapFont.VerticalPixelsPerPoint * 10;
        GlyphExtents box = face.GetGlyphExtents(face.GetGlyph(0xF041));
        Assert.Equal((float)(3 * 4000 / across), box.XMax, 1f);
        Assert.Equal((float)(3 * 4000 / down), box.YMax, 1f);

        // EBLC's one strike: ppemX and ppemY follow its two line metrics and glyph range.
        Assert.True(face.TryGetTable(new FontTag("EBLC"), out ReadOnlyMemory<byte> eblc));
        Assert.Equal(((byte)Math.Round(across), (byte)Math.Round(down)), (eblc.Span[8 + 44], eblc.Span[8 + 45]));
    }

    [Fact]
    public void ManyKernPairsFitTheTable()
    {
        // 240 characters, each kerning with 120 others by amounts of its own: more pair sets than 16-bit offsets reach.
        const int Count = 240, Pairs = 120;
        var metrics = new TfmBuilder { Scheme = "unknown" };
        metrics.Widths.Add(TfmBuilder.One / 2);
        var bitmaps = new PkBuilder();
        for (int c = 0; c < Count; c++)
        {
            metrics.Character(c, 1);
            bitmaps.Short(c, 14 << 4, 3, 3, 0, 2, 0b111_010_00, 0b1000_0000);
        }

        metrics.Kerns.AddRange(Enumerable.Range(1, Count).Select(k => -k * 1000));

        // Programs begin past the first 256 steps, so each character's label is a restart step.
        for (int c = 0; c < Count; c++)
        {
            int start = Count + (c * Pairs);
            metrics.Label(c).Step(255, 0, start >> 8, start & 255);
        }

        for (int c = 0; c < Count; c++)
        {
            for (int p = 0; p < Pairs; p++)
            {
                metrics.Step(p == Pairs - 1 ? 128 : 0, p, 128, (c + p) % Count);
            }
        }

        metrics.Parameters.AddRange([0, 3 * TfmBuilder.One / 10, 0, 0, 2 * TfmBuilder.One / 5, TfmBuilder.One]);
        Put("fonts/tfm/x/pairs.tfm", metrics.Build());
        Put("fonts/pk/ljfour/public/x/pairs.600pk", bitmaps.Build());
        Assert.True(Library().TryGetFont("pairs", out TexFont? font));

        Typeface face = font.ToTypeface();
        (_, float apart) = Set(face, Codes("\u00C8"));
        (_, float kerned) = Set(face, Codes("\u00C8\u0005"));
        Assert.True(kerned < 2 * apart, $"{kerned} and {apart}");
    }

    [Fact]
    public void ASubsetKeepsTheGlyphsForEmbedding()
    {
        Typeface face = Font(Metrics()).ToTypeface();
        ushort a = face.GetGlyph('A');
        FontSubset subset = FontSubsetter.Subset(face, [a]);
        Typeface reloaded = Typeface.FromMemory(subset.Data.ToArray());
        ushort mapped = subset.GlyphMap[a];
        Assert.Equal(2000, reloaded.GetAdvance(mapped));
        Assert.Equal(face.GetGlyphExtents(a), reloaded.GetGlyphExtents(mapped));

        // The CFF table alone, as a PDF embeds it (FontFile3).
        FontSubset bare = FontSubsetter.Subset(face, [a], new SubsetOptions { Format = SubsetFormat.BareCff });
        Typeface embedded = Typeface.FromCff(bare.Data.ToArray(), new CffOptions { UnitsPerEm = 4000 });
        Assert.Equal(face.GetGlyphExtents(a), embedded.GetGlyphExtents(bare.GlyphMap[a]));
        Assert.Equal(2000, embedded.GetAdvance(bare.GlyphMap[a]));
    }
}
