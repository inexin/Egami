using System.Buffers.Binary;

using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;

namespace Egami.Fonts.Tests;

/// <summary>
/// SubsetOptions.LayoutClosure with GDEF, GSUB and GPOS cut down to the kept glyphs: text shapes with the subset exactly as with
/// the full face (glyph ids through the glyph map, positions and clusters), in many scripts, with dense and retained ids.
/// </summary>
public sealed class SubsetLayoutShapingTests
{
    public static TheoryData<string, string, bool> Texts()
    {
        var data = new TheoryData<string, string, bool>();
        (string Font, string Text)[] cases =
        [
            ("NotoSans-Regular.ttf", "office fjord Wave AVATAR Tiếng Việt ǅemal ﬁ 1/2 Ǻ́ q̃"),
            ("NotoSerif-Regular.ttf", "Typography ffl, To Yo P. Ŧ"),
            ("DejaVuSans.ttf", "ạ́ b̈ ffi ŋ́ Ω"),
            ("Roboto-Regular.ttf", "Kerning AWAY 0123 office"),
            ("SourceSans3-Regular.otf", "office fjord Typography 0123 TeX"),
            ("SourceSerif4-Regular.otf", "ὶ é Th ffi"),
            ("shaping/NotoSansArabic-Regular.ttf", "بِسْمِ اللّهِ لا كتاب"),
            ("shaping/Amiri-Regular.ttf", "بِسْمِ اللّهِ الرَّحْمَنِ لا محمد"),
            ("shaping/ScheherazadeNew-Regular.ttf", "كتاب لله في هذا"),
            ("shaping/NotoSansHebrew-Regular.ttf", "שָׁלוֹם בְּ"),
            ("shaping/NotoSansDevanagari-Regular.ttf", "नमस्ते क्षत्रिय हिन्दी र्क"),
            ("shaping/Mukta-Regular.ttf", "श्री द्वार कि"),
            ("shaping/NotoSansBengali-Regular.ttf", "বাংলা ক্ষ র্ক"),
            ("shaping/NotoSansTamil-Regular.ttf", "தமிழ் கொ"),
            ("shaping/NotoSansSinhala-Regular.ttf", "සිංහල ක්‍ර"),
            ("shaping/NotoSansThai-Regular.ttf", "ภาษาไทย ปู่ กำ"),
            ("shaping/NotoSansLao-Regular.ttf", "ພາສາລາວ ກຳ"),
            ("shaping/NotoSansKhmer-Regular.ttf", "ភាសាខ្មែរ ក្រ"),
            ("shaping/NotoSansMyanmar-Regular.ttf", "မြန်မာ ကျော်"),
        ];
        foreach ((string font, string text) in cases)
        {
            data.Add(font, text, false);
            data.Add(font, text, true);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void TheSubsetShapesAsTheFullFace(string file, string text, bool retain)
    {
        Typeface face = TestFonts.Load(file);
        AssertShapesAlike(face, text, new SubsetOptions { LayoutClosure = true, RetainGlyphIds = retain });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CjkAndEmojiSubsetsShapeAsTheFullFace(bool retain)
    {
        foreach (string file in (string[])["derived/NotoSansCJK-layout-subset.otf", "derived/Twemoji-COLRv0-subset.ttf"])
        {
            Typeface face = TestFonts.Load(file);
            List<int> codes = [];
            face.Cmap.Enumerate((cp, glyph) =>
            {
                if (glyph != 0 && cp > 0x2000 && codes.Count < 40)
                {
                    codes.Add(cp);
                }
            });
            Assert.NotEmpty(codes);
            string text = string.Concat(codes.Select(char.ConvertFromUtf32));
            AssertShapesAlike(face, text, new SubsetOptions { LayoutClosure = true, RetainGlyphIds = retain });
        }
    }

    [Fact]
    public void DenseIdsCutTheTablesDown()
    {
        Typeface face = TestFonts.Load("NotoSans-Regular.ttf");
        FontSubset subset = Subset(face, "office", new SubsetOptions { LayoutClosure = true });
        Typeface written = subset.ToTypeface();

        Assert.True(subset.Glyphs.Count < 20, $"Dense ids: {subset.Glyphs.Count} glyphs.");
        foreach (FontTag tag in (FontTag[])[new("GSUB"), new("GPOS"), new("GDEF")])
        {
            Assert.True(face.TryGetTable(tag, out ReadOnlyMemory<byte> full));
            Assert.True(written.TryGetTable(tag, out ReadOnlyMemory<byte> cut));
            Assert.True(cut.Length * 4 < full.Length, $"{tag}: {cut.Length} of {full.Length} bytes.");
        }

        Assert.Equal(face.Layout.Scripts, written.Layout.Scripts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MathIsCutAndRenumbered(bool retain)
    {
        Typeface face = TestFonts.Load("DejaVuSans.ttf");
        FontSubset subset = Subset(face, "(office\u2211\u221A)[]{}|", new SubsetOptions { LayoutClosure = true, RetainGlyphIds = retain });
        Typeface written = subset.ToTypeface();

        Assert.True(face.TryGetTable(new FontTag("GPOS"), out ReadOnlyMemory<byte> full));
        Assert.True(written.TryGetTable(new FontTag("GPOS"), out ReadOnlyMemory<byte> cut));
        Assert.True(cut.Length < full.Length);
        Assert.True(face.TryGetTable(new FontTag("MATH"), out ReadOnlyMemory<byte> fullMath));
        Assert.True(written.TryGetTable(new FontTag("MATH"), out ReadOnlyMemory<byte> cutMath));
        Assert.True(cutMath.Length * 2 < fullMath.Length, $"MATH: {cutMath.Length} of {fullMath.Length} bytes.");

        TypefaceMath before = face.Math!;
        TypefaceMath after = written.Math!;
        Assert.Equal(before.Constants, after.Constants);
        Assert.Equal(before.MinConnectorOverlap, after.MinConnectorOverlap);
        int constructions = 0;
        foreach ((ushort old, ushort now) in subset.GlyphMap)
        {
            Assert.Equal(before.GetItalicsCorrection(old), after.GetItalicsCorrection(now));
            Assert.Equal(before.GetTopAccentAttachment(old), after.GetTopAccentAttachment(now));
            Assert.Equal(before.IsExtendedShape(old), after.IsExtendedShape(now));
            foreach (MathKernCorner corner in Enum.GetValues<MathKernCorner>())
            {
                Assert.Equal(before.GetKerning(old, corner, 300), after.GetKerning(now, corner, 300));
            }

            foreach (MathDirection direction in Enum.GetValues<MathDirection>())
            {
                MathGlyphVariant[] kept = [.. before.GetVariants(old, direction).Where(v => subset.GlyphMap.ContainsKey(v.Glyph)).Select(v => v with { Glyph = subset.GlyphMap[v.Glyph] })];
                Assert.Equal(kept, after.GetVariants(now, direction));
                MathGlyphAssembly? a = before.GetAssembly(old, direction);
                MathGlyphAssembly? b = after.GetAssembly(now, direction);
                if (a is not null && a.Parts.All(part => subset.GlyphMap.ContainsKey(part.Glyph)))
                {
                    Assert.NotNull(b);
                    Assert.Equal(a.ItalicsCorrection, b.ItalicsCorrection);
                    Assert.Equal(a.Parts.Select(part => part with { Glyph = subset.GlyphMap[part.Glyph] }), b.Parts);
                }
                else
                {
                    Assert.Null(b);
                }

                constructions += kept.Length + (b is null ? 0 : 1);
            }
        }

        Assert.True(constructions > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyKernIsCutAndRenumbered(bool retain)
    {
        Typeface face = TestFonts.Load("derived/NotoSans-kern.ttf");
        Assert.True(face.TryGetTable(new FontTag("kern"), out ReadOnlyMemory<byte> full));
        const string text = "AVATAR Wave To. LT";
        FontSubset subset = Subset(face, text, new SubsetOptions { LayoutClosure = true, RetainGlyphIds = retain });
        Typeface written = subset.ToTypeface();
        Assert.True(written.TryGetTable(new FontTag("kern"), out ReadOnlyMemory<byte> cut));
        Assert.True(cut.Length * 4 < full.Length, $"kern: {cut.Length} of {full.Length} bytes.");
        AssertSame(Shape(face, text), Shape(written, text), subset);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VerticalMetricsAreKept(bool retain)
    {
        Typeface face = TestFonts.Load("derived/NotoSansCJK-layout-subset.otf");
        Assert.True(face.TryGetTable(new FontTag("vmtx"), out _));
        string text = Text(face, 0x3000, 30);
        FontSubset subset = Subset(face, text, new SubsetOptions { LayoutClosure = true, RetainGlyphIds = retain });
        Typeface written = subset.ToTypeface();
        foreach (string tag in (string[])["vhea", "vmtx"])
        {
            Assert.True(written.TryGetTable(new FontTag(tag), out _), tag);
        }

        AssertSame(Shape(face, text, direction: TextDirection.TopToBottom), Shape(written, text, direction: TextDirection.TopToBottom), subset);
    }

    [Theory]
    [InlineData("derived/NotoSans-VF-subset.ttf", false)]
    [InlineData("derived/NotoSans-VF-subset.ttf", true)]
    [InlineData("derived/SourceSans3-VF-subset.otf", false)]
    [InlineData("derived/NotoSerif-VF-subset.ttf", false)]
    public void AVariableFaceSubsetShapesAsTheFaceAtItsPosition(string file, bool retain)
    {
        Typeface face = TestFonts.Load(file).WithVariations(new FontVariation("wght", 730));
        string text = Text(face, 0x20, 80);
        FontSubset subset = Subset(face, text, new SubsetOptions { LayoutClosure = true, RetainGlyphIds = retain });
        Typeface written = subset.ToTypeface();
        Assert.False(written.IsVariable);
        if (written.TryGetTable(new FontTag("GDEF"), out ReadOnlyMemory<byte> gdef))
        {
            Assert.True(BinaryPrimitives.ReadUInt16BigEndian(gdef.Span[2..]) <= 2, "GDEF keeps no variation store.");
        }

        AssertSame(Shape(face, text), Shape(written, text), subset);
    }

    [Fact]
    public void VariationSequencesAreKept()
    {
        Typeface face = TestFonts.Load("harfbuzz/in-house/fonts/6991b13ce889466be6de3f66e891de2bc0f117ee.ttf");
        Assert.NotNull(face.Cmap.Variations);
        (int code, int selector, int glyph) = face.Cmap.Variations.Records
            .SelectMany(r => r.Mappings.Select(m => (m.Code, r.Selector, m.Glyph)))
            .First(m => m.Glyph != face.GetGlyph(m.Code));
        FontSubset subset = FontSubsetter.Subset(face, FontSubsetter.GlyphsFor(face, [code, selector]), new SubsetOptions { LayoutClosure = true });
        Typeface written = subset.ToTypeface();
        Assert.Equal(subset.GlyphMap[(ushort)glyph], written.GetGlyph(code, selector));
        Assert.Equal(subset.GlyphMap.GetValueOrDefault(face.GetGlyph(code)), written.GetGlyph(code));
    }

    [Fact]
    public void FeaturesAndLanguageSystemsLeftEmptyAreLeftOut()
    {
        Typeface face = TestFonts.Load("NotoSans-Regular.ttf");
        FontSubset subset = Subset(face, "Hello", new SubsetOptions { LayoutClosure = true });
        Typeface written = subset.ToTypeface();

        // Each feature left keeps a lookup, or is one a shaper asks for by name.
        string[] presence = ["frac", "numr", "dnom", "rtlm", "vert", "kern", "vkrn", "mark", "isol", "fina", "fin2", "fin3", "medi", "med2", "init", "rlig", "rclt", "stch", "pref"];
        foreach (FontTag tag in (ReadOnlySpan<FontTag>)[new("GSUB"), new("GPOS")])
        {
            Assert.True(written.TryGetTable(tag, out ReadOnlyMemory<byte> data));
            var table = new LayoutTable(data, tag == new FontTag("GPOS"));
            for (int i = 0; i < table.FeatureCount; i++)
            {
                string feature = new FontTag(table.GetFeatureTag(i)).ToString();
                Assert.True(table.GetFeatureLookups(i, -1).Length > 0 || presence.Contains(feature), $"{tag} {feature}");
            }
        }

        // A language system the same as its script's default after the cut is left out: the shaper falls back to the default.
        Assert.True(written.Layout.Features.Count < face.Layout.Features.Count);
        int Languages(OpenTypeLayout layout) => layout.Scripts.Sum(s => layout.GetLanguageSystems(s).Count);
        Assert.True(Languages(written.Layout) < Languages(face.Layout));
        AssertSame(Shape(face, "Hello"), Shape(written, "Hello"), subset);
    }

    [Fact]
    public void ArabicPresentationFormsAreAddedOnlyForFallbackShaping()
    {
        // The face shapes Arabic through GSUB (it has init, medi and fina but no isol), so the shaper never draws a presentation
        // form in place of lam and alef.
        Typeface face = TestFonts.Load("shaping/NotoSansArabic-Regular.ttf");
        Assert.True(face.TryGetGlyph(0xFEFB, out ushort ligature) && ligature != 0);
        IReadOnlyList<ushort> glyphs = FontSubsetter.GlyphsFor(face, [0x0644, 0x0627]);
        Assert.Equal([.. new[] { face.GetGlyph(0x0644), face.GetGlyph(0x0627) }.Order()], glyphs);
    }

    [Fact]
    public void CharactersLimitTheCharacterMap()
    {
        Typeface face = TestFonts.Load("NotoSans-Regular.ttf");
        int[] text = [.. "(office)".Select(c => (int)c)];
        var options = new SubsetOptions { LayoutClosure = true, Characters = text };
        FontSubset subset = FontSubsetter.Subset(face, FontSubsetter.GlyphsFor(face, text), options);
        Typeface written = subset.ToTypeface();
        Typeface everything = FontSubsetter.Subset(face, FontSubsetter.GlyphsFor(face, text), options with { Characters = null }).ToTypeface();

        // The fi and ffi ligature characters are left out, though their glyphs are kept; the text's characters stay.
        Assert.True(everything.TryGetGlyph(0xFB01, out ushort fi) && fi != 0);
        Assert.False(written.TryGetGlyph(0xFB01, out fi) && fi != 0);
        Assert.All(text, c => Assert.True(written.TryGetGlyph(c, out ushort g) && g != 0));
        AssertSame(Shape(face, "(office)"), Shape(written, "(office)"), subset);
        AssertSame(Shape(face, "(office)", direction: TextDirection.RightToLeft), Shape(written, "(office)", direction: TextDirection.RightToLeft), subset);
    }

    [Fact]
    public void LayoutFeaturesKeepsMoreFeatures()
    {
        Typeface face = TestFonts.Load("SourceSans3-Regular.otf");
        const string text = "Small 0123";
        FontFeature[] features = [FontFeature.SmallCaps, new FontFeature(new FontTag("onum"))];

        // By default the closure and the tables leave smcp and onum out, and liga too, as no ligature of the text is left.
        Typeface plain = Subset(face, text, new SubsetOptions { LayoutClosure = true }).ToTypeface();
        Assert.DoesNotContain(new FontTag("smcp"), plain.Layout.Features);
        Assert.DoesNotContain(new FontTag("liga"), plain.Layout.Features);
        Assert.Contains(new FontTag("kern"), plain.Layout.Features);

        var options = new SubsetOptions
        {
            LayoutClosure = true,
            LayoutFeatures = [.. OpenTypeLayout.DefaultClosureFeatures, new FontTag("smcp"), new FontTag("onum")],
        };
        FontSubset subset = Subset(face, text, options);
        Typeface written = subset.ToTypeface();
        Assert.Contains(new FontTag("smcp"), written.Layout.Features);
        Assert.Contains(new FontTag("onum"), written.Layout.Features);
        AssertSame(Shape(face, text, features), Shape(written, text, features), subset);
    }

    [Theory]
    [InlineData("SourceSans3-Regular.otf", "office fjord AVATAR Typography 0123 Tiếng Việt")]
    [InlineData("shaping/Amiri-Regular.ttf", "بِسْمِ اللّهِ في كتاب")]
    public void EveryGlyphKeptShapesAsTheFullFace(string file, string text)
    {
        Typeface face = TestFonts.Load(file);
        FontSubset subset = FontSubsetter.Subset(face, Enumerable.Range(0, face.GlyphCount).Select(g => (ushort)g), new SubsetOptions { LayoutClosure = true });
        AssertSame(Shape(face, text), Shape(subset.ToTypeface(), text), subset);
    }

    [Theory]
    [InlineData("SourceSans3-Regular.otf", "office fjord AVATAR Typography 0123")]
    [InlineData("shaping/Amiri-Regular.ttf", "بِسْمِ اللّهِ في كتاب")]
    [InlineData("shaping/NotoSansDevanagari-Regular.ttf", "नमस्ते क्षत्रिय")]
    public void ExtensionLookupsShapeAlike(string file, string text)
    {
        // What the writer falls back to when 16-bit offsets overflow: every lookup an extension lookup, each subtable packed alone.
        Typeface face = TestFonts.Load(file);
        FontSubset subset = Subset(face, text, new SubsetOptions { LayoutClosure = true, ExtensionLookups = true });
        Typeface written = subset.ToTypeface();
        foreach ((string tag, int type) in (ReadOnlySpan<(string, int)>)[("GSUB", 7), ("GPOS", 9)])
        {
            Assert.True(written.TryGetTable(new FontTag(tag), out ReadOnlyMemory<byte> table));
            ReadOnlySpan<byte> d = table.Span;
            int lookupList = BinaryPrimitives.ReadUInt16BigEndian(d[8..]);
            int count = BinaryPrimitives.ReadUInt16BigEndian(d[lookupList..]);
            Assert.True(count > 0);
            for (int i = 0; i < count; i++)
            {
                int lookup = lookupList + BinaryPrimitives.ReadUInt16BigEndian(d[(lookupList + 2 + (i * 2))..]);
                Assert.Equal(type, BinaryPrimitives.ReadUInt16BigEndian(d[lookup..]));
            }
        }

        AssertSame(Shape(face, text), Shape(written, text), subset);
    }

    [Fact]
    public void ADamagedLayoutTableThrows()
    {
        byte[] data = TestFonts.Bytes("NotoSans-Regular.ttf");
        Typeface face = Typeface.FromMemory(data);
        Assert.True(face.TryGetTable(new FontTag("GSUB"), out _));
        face.GetTableSpan(new FontTag("GSUB"), out int gsub);

        // The script list claims 65535 scripts.
        int scriptList = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(gsub + 4));
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(gsub + scriptList), 0xFFFF);
        Typeface damaged = Typeface.FromMemory(data);
        ushort[] glyphs = [damaged.GetGlyph('o')];

        Assert.Throws<CorruptDataException>(() => FontSubsetter.Subset(damaged, glyphs, new SubsetOptions { LayoutClosure = true }));
        Assert.NotNull(FontSubsetter.Subset(damaged, glyphs));
    }

    [Fact]
    public void ATableOfAnotherMajorVersionIsLeftOut()
    {
        // The shaper reads a GDEF of major version 2 as empty, so the subset has none.
        byte[] data = TestFonts.Bytes("NotoSans-Regular.ttf");
        Typeface.FromMemory(data).GetTableSpan(new FontTag("GDEF"), out int gdef);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(gdef), 2);
        Typeface face = Typeface.FromMemory(data);
        FontSubset subset = Subset(face, "office", new SubsetOptions { LayoutClosure = true });
        Assert.False(subset.ToTypeface().TryGetTable(new FontTag("GDEF"), out _));
        AssertSame(Shape(face, "office"), Shape(subset.ToTypeface(), "office"), subset);
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void TheSubsetForItsCharactersShapesAsTheFullFace(string file, string text, bool retain)
    {
        // With the characters given, the subset drops the kern table beside a GPOS that kerns every script and the dotted
        // circle where none of them can need it.
        Typeface face = TestFonts.Load(file);
        int[] characters = [.. text.EnumerateRunes().Select(r => r.Value)];
        AssertShapesAlike(face, text, new SubsetOptions { LayoutClosure = true, RetainGlyphIds = retain, Characters = characters });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyKernFormat2IsCutAndRenumbered(bool retain)
    {
        byte[] data = TestFonts.Bytes("derived/NotoSans-kern.ttf");
        Typeface plain = Typeface.FromMemory(data);
        ushort G(char c) => plain.GetGlyph(c);

        // Rows: A; T and V; K (not kept). Columns from 1: V; o and a; A; period; x (not kept).
        (ushort Glyph, int Row)[] left = [(G('A'), 0), (G('T'), 1), (G('V'), 1), (G('K'), 2)];
        (ushort Glyph, int Column)[] right = [(G('V'), 1), (G('o'), 2), (G('a'), 2), (G('A'), 3), (G('.'), 4), (G('x'), 5)];
        byte[] kern = Format2Kern(left, right, rows: 3, columns: 6, (r, c) => (short)(-((r + 1) * 10) - (c * 7)));
        Typeface face = Typeface.FromMemory(WithTable(data, "kern", kern));
        const string text = "AVATAR To Va V. Ta";
        Assert.NotEqual(Shape(plain, text).Positions.ToArray(), Shape(face, text).Positions.ToArray());

        FontSubset subset = Subset(face, text, new SubsetOptions { LayoutClosure = true, RetainGlyphIds = retain });
        Typeface written = subset.ToTypeface();
        Assert.True(written.TryGetTable(new FontTag("kern"), out ReadOnlyMemory<byte> cut));
        Assert.Equal(2, cut.Span[8]);
        // With retained ids the subtable stays as it is.
        Assert.True(retain ? cut.Length == kern.Length : cut.Length < kern.Length, $"kern: {cut.Length} of {kern.Length} bytes.");
        AssertSame(Shape(face, text), Shape(written, text), subset);
    }

    [Fact]
    public void ACutKernFormat2KeepsNothingForGlyphsWithoutAClass()
    {
        byte[] data = TestFonts.Bytes("derived/NotoSans-kern.ttf");
        Typeface plain = Typeface.FromMemory(data);
        ushort G(char c) => plain.GetGlyph(c);
        (ushort Glyph, int Row)[] left = [(G('A'), 0), (G('T'), 1), (G('K'), 2)];
        (ushort Glyph, int Column)[] right = [(G('V'), 1), (G('o'), 2), (G('x'), 3)];
        byte[] kern = Format2Kern(left, right, rows: 3, columns: 4, (r, c) => (short)(-((r + 1) * 10) - (c * 7)));
        Typeface face = Typeface.FromMemory(WithTable(data, "kern", kern));

        FontSubset subset = Subset(face, "ATVoz", new SubsetOptions { LayoutClosure = true });
        Assert.True(subset.ToTypeface().TryGetTable(new FontTag("kern"), out ReadOnlyMemory<byte> cut));
        ReadOnlyMemory<byte> subtable = cut[4..];
        int Word(int at) => BinaryPrimitives.ReadUInt16BigEndian(subtable.Span[at..]);
        int Class(int table, int glyph)
        {
            int index = glyph - Word(table);
            return index >= 0 && index < Word(table + 2) ? Word(table + 4 + (2 * index)) : 0;
        }

        // A reader adds the two classes' offsets and reads the value there; a right glyph without a class adds nothing.
        foreach (char c in "AT")
        {
            int row = Class(Word(8), subset.GlyphMap[G(c)]);
            Assert.True(row >= Word(12), $"{c} has no row");
            Assert.Equal(0, Word(row));
            Assert.NotEqual(0, Word(row + Class(Word(10), subset.GlyphMap[G('V')])));
        }
    }

    [Fact]
    public void LegacyKernGoesBesideAGposThatKernsEveryScript()
    {
        Typeface face = TestFonts.Load("DejaVuSans.ttf");
        Assert.True(face.TryGetTable(new FontTag("kern"), out _));
        const string text = "AVATAR To. Wave";
        int[] characters = [.. text.Select(c => (int)c)];
        FontSubset subset = Subset(face, text, new SubsetOptions { LayoutClosure = true, Characters = characters });
        Assert.False(subset.ToTypeface().TryGetTable(new FontTag("kern"), out _));
        AssertSame(Shape(face, text), Shape(subset.ToTypeface(), text), subset);

        // Asked for by name, it stays.
        FontSubset kept = Subset(face, text, new SubsetOptions { LayoutClosure = true, Characters = characters, KeepTables = [new FontTag("kern")] });
        Assert.True(kept.ToTypeface().TryGetTable(new FontTag("kern"), out _));
    }

    [Theory]
    [InlineData("NotoSans-Regular.ttf", "office fjord", false)]
    [InlineData("NotoSans-Regular.ttf", "q̃", false)]
    [InlineData("shaping/NotoSansThai-Regular.ttf", "ปู่", false)]
    [InlineData("shaping/NotoSansDevanagari-Regular.ttf", "नम", true)]
    [InlineData("shaping/NotoSansKhmer-Regular.ttf", "ក្រ", true)]
    public void TheDottedCircleStaysForScriptsWithBrokenClusters(string file, string text, bool kept)
    {
        Typeface face = TestFonts.Load(file);
        Assert.True(face.TryGetGlyph(0x25CC, out ushort dottedCircle));
        int[] characters = [.. text.EnumerateRunes().Select(r => r.Value)];
        FontSubset subset = Subset(face, text, new SubsetOptions { LayoutClosure = true, Characters = characters });
        Assert.Equal(kept, subset.GlyphMap.ContainsKey(dottedCircle));

        // Without characters, and with KeepDottedCircle, it always stays.
        Assert.True(Subset(face, text, new SubsetOptions { LayoutClosure = true }).GlyphMap.ContainsKey(dottedCircle));
        FontSubset always = Subset(face, text, new SubsetOptions { LayoutClosure = true, Characters = characters, KeepDottedCircle = true });
        Assert.True(always.GlyphMap.ContainsKey(dottedCircle));
    }

    [Theory]
    [InlineData("NotoSans-Regular.ttf", "̃q")]
    [InlineData("shaping/NotoSansThai-Regular.ttf", "่ป")]
    public void KeepDottedCircleShapesALeadingMarkAsTheFullFace(string file, string text)
    {
        Typeface face = TestFonts.Load(file);
        int[] characters = [.. text.EnumerateRunes().Select(r => r.Value)];
        FontSubset subset = Subset(face, text, new SubsetOptions { LayoutClosure = true, Characters = characters, KeepDottedCircle = true });
        AssertSame(Shape(face, text), Shape(subset.ToTypeface(), text), subset);

        // Without it the full face's dotted circle has no glyph in the subset.
        FontSubset bare = Subset(face, text, new SubsetOptions { LayoutClosure = true, Characters = characters });
        Assert.False(bare.GlyphMap.ContainsKey(face.GetGlyph(0x25CC)));
        Assert.Contains(face.GetGlyph(0x25CC), Shape(face, text).GlyphIds.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrailingAdvancesAreShared(bool retain)
    {
        Typeface face = TestFonts.Load("derived/NotoSansCJK-layout-subset.otf");
        string text = Text(face, 0x3000, 30);
        FontSubset subset = Subset(face, text, new SubsetOptions { LayoutClosure = true, RetainGlyphIds = retain });
        Typeface written = subset.ToTypeface();
        Assert.True(written.TryGetTable(new FontTag("hhea"), out ReadOnlyMemory<byte> hhea));
        Assert.True(written.TryGetTable(new FontTag("vhea"), out ReadOnlyMemory<byte> vhea));
        Assert.True(BinaryPrimitives.ReadUInt16BigEndian(hhea.Span[34..]) < written.GlyphCount);
        Assert.True(BinaryPrimitives.ReadUInt16BigEndian(vhea.Span[34..]) < written.GlyphCount);
        foreach ((ushort old, ushort now) in subset.GlyphMap)
        {
            Assert.Equal(Math.Round(face.GetAdvance(old)), written.GetAdvance(now));
            Assert.Equal(Math.Round(face.GetLeftSideBearing(old)), written.GetLeftSideBearing(now));
        }

        AssertSame(Shape(face, text, direction: TextDirection.TopToBottom), Shape(written, text, direction: TextDirection.TopToBottom), subset);
    }

    [Fact]
    public void FeaturesTheSubsetWritesAlikeAreWrittenOnce()
    {
        Typeface face = TestFonts.Load("SourceSans3-Regular.otf");
        const string text = "office fjord Typography 0123 TeX";
        FontSubset subset = Subset(face, text, new SubsetOptions { LayoutClosure = true });
        Typeface written = subset.ToTypeface();
        foreach (string tag in (string[])["GSUB", "GPOS"])
        {
            Assert.True(face.TryGetTable(new FontTag(tag), out ReadOnlyMemory<byte> full));
            Assert.True(written.TryGetTable(new FontTag(tag), out ReadOnlyMemory<byte> cut));
            var before = new LayoutTable(full, tag == "GPOS");
            var after = new LayoutTable(cut, tag == "GPOS");
            Assert.True(after.FeatureCount * 4 < before.FeatureCount, $"{tag}: {after.FeatureCount} of {before.FeatureCount} features.");
            var seen = new HashSet<string>();
            for (int i = 0; i < after.FeatureCount; i++)
            {
                Assert.True(seen.Add($"{after.GetFeatureTag(i)}:{string.Join(",", after.GetFeatureLookups(i, -1))}"), $"{tag} feature {i} is written twice.");
            }
        }

        AssertSame(Shape(face, text), Shape(written, text), subset);
    }

    // A kern table version 0 with one horizontal format 2 subtable: class values are byte offsets (rows from the array, columns
    // from 2), value(row, column) at array + row * rowWidth + column * 2.
    private static byte[] Format2Kern((ushort Glyph, int Row)[] left, (ushort Glyph, int Column)[] right, int rows, int columns, Func<int, int, short> value)
    {
        static byte[] ClassTable((ushort Glyph, int Value)[] classes)
        {
            int first = classes.Min(c => c.Glyph), last = classes.Max(c => c.Glyph);
            byte[] t = new byte[4 + ((last - first + 1) * 2)];
            BinaryPrimitives.WriteUInt16BigEndian(t, (ushort)first);
            BinaryPrimitives.WriteUInt16BigEndian(t.AsSpan(2), (ushort)(last - first + 1));
            foreach ((ushort glyph, int v) in classes)
            {
                BinaryPrimitives.WriteUInt16BigEndian(t.AsSpan(4 + ((glyph - first) * 2)), (ushort)v);
            }

            return t;
        }

        int rowWidth = columns * 2;
        byte[] rightTable = ClassTable([.. right.Select(r => (r.Glyph, r.Column * 2))]);
        int leftAt = 6 + 8;
        int leftSize = 4 + ((left.Max(l => l.Glyph) - left.Min(l => l.Glyph) + 1) * 2);
        int rightAt = leftAt + leftSize, arrayAt = rightAt + rightTable.Length;
        byte[] leftTable = ClassTable([.. left.Select(l => (l.Glyph, arrayAt + (l.Row * rowWidth)))]);
        int length = arrayAt + (rows * rowWidth);
        byte[] t = new byte[4 + length];
        BinaryPrimitives.WriteUInt16BigEndian(t.AsSpan(2), 1);
        Span<byte> s = t.AsSpan(4);
        BinaryPrimitives.WriteUInt16BigEndian(s[2..], (ushort)length);
        s[4] = 2;
        s[5] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(s[6..], (ushort)rowWidth);
        BinaryPrimitives.WriteUInt16BigEndian(s[8..], (ushort)leftAt);
        BinaryPrimitives.WriteUInt16BigEndian(s[10..], (ushort)rightAt);
        BinaryPrimitives.WriteUInt16BigEndian(s[12..], (ushort)arrayAt);
        leftTable.CopyTo(s[leftAt..]);
        rightTable.CopyTo(s[rightAt..]);
        for (int r = 0; r < rows; r++)
        {
            for (int c = 1; c < columns; c++)
            {
                BinaryPrimitives.WriteInt16BigEndian(s[(arrayAt + (r * rowWidth) + (c * 2))..], value(r, c));
            }
        }

        return t;
    }

    // Replaces one table of an sfnt, appending the new bytes at the end.
    private static byte[] WithTable(byte[] font, string tag, byte[] table)
    {
        int count = (font[4] << 8) | font[5];
        int start = font.Length + ((4 - (font.Length % 4)) % 4);
        byte[] result = [.. font, .. new byte[start - font.Length], .. table];
        for (int i = 0; i < count; i++)
        {
            int record = 12 + (16 * i);
            if (System.Text.Encoding.ASCII.GetString(font, record, 4) == tag)
            {
                BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(record + 8), start);
                BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(record + 12), table.Length);
                return result;
            }
        }

        throw new InvalidOperationException($"The font has no {tag} table.");
    }

    private static void AssertShapesAlike(Typeface face, string text, SubsetOptions options)
    {
        FontSubset subset = Subset(face, text, options);
        AssertSame(Shape(face, text), Shape(subset.ToTypeface(), text), subset);
    }

    private static FontSubset Subset(Typeface face, string text, SubsetOptions options) =>
        FontSubsetter.Subset(face, FontSubsetter.GlyphsFor(face, text.EnumerateRunes().Select(r => r.Value)), options);

    private static GlyphBuffer Shape(Typeface face, string text, IReadOnlyList<FontFeature>? features = null, TextDirection direction = TextDirection.Auto)
    {
        GlyphBuffer buffer = new();
        TextShaper.ShapeRun(text, 0, text.Length, new Font(face, face.UnitsPerEm), new RunProperties { Features = features, Direction = direction }, buffer);
        return buffer;
    }

    /// <summary>Up to <paramref name="count"/> characters the face maps, from <paramref name="first"/> on.</summary>
    private static string Text(Typeface face, int first, int count)
    {
        List<int> codes = [];
        face.Cmap.Enumerate((cp, glyph) =>
        {
            if (glyph != 0 && cp >= first && codes.Count < count)
            {
                codes.Add(cp);
            }
        });
        Assert.NotEmpty(codes);
        return string.Concat(codes.Select(char.ConvertFromUtf32));
    }

    private static void AssertSame(GlyphBuffer full, GlyphBuffer cut, FontSubset subset)
    {
        ushort[] expected = [.. full.GlyphIds.ToArray().Select(g => subset.GlyphMap.TryGetValue(g, out ushort now) ? now : (ushort)0xFFFF)];
        Assert.DoesNotContain((ushort)0xFFFF, expected);
        Assert.Equal(expected, cut.GlyphIds.ToArray());
        Assert.Equal(full.Positions.ToArray(), cut.Positions.ToArray());
        Assert.Equal(full.Clusters.ToArray(), cut.Clusters.ToArray());
    }
}
