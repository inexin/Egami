using System.Globalization;

namespace Egami.Fonts.Tests.Type1;

/// <summary>Type 1 loading against the Adobe Type 1 Font Format; the citations are checked by <see cref="Type1CheckTableTests"/>.</summary>
public class Type1FontTests
{
    private static readonly string[] s_square =
        ["M 50 0", "L 750 0", "L 750 100", "L 150 100", "L 150 600", "L 750 600", "L 750 700", "L 50 700", "Z"];

    private sealed class Sink : IGlyphOutlineSink
    {
        public List<string> Path { get; } = [];

        private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

        public void MoveTo(float x, float y) => Path.Add(Text($"M {x:0.##} {y:0.##}"));

        public void LineTo(float x, float y) => Path.Add(Text($"L {x:0.##} {y:0.##}"));

        public void QuadTo(float cx, float cy, float x, float y) => Path.Add(Text($"Q {cx:0.##} {cy:0.##} {x:0.##} {y:0.##}"));

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y) =>
            Path.Add(Text($"C {c1x:0.##} {c1y:0.##} {c2x:0.##} {c2y:0.##} {x:0.##} {y:0.##}"));

        public void Close() => Path.Add("Z");
    }

    private static string[] Outline(Typeface face, string glyph)
    {
        Assert.True(face.TryGetGlyphByName(glyph, out ushort id), glyph);
        var sink = new Sink();
        Assert.True(face.GetGlyphOutline(id, sink));
        return [.. sink.Path];
    }

    // The block letter C of section 6.6.
    private static object[] LetterC() =>
    [
        50, 800, "hsbw", 0, 100, "vstem", 0, 100, "hstem", 600, 100, "hstem", 0, "hmoveto", 700, "hlineto", 100, "vlineto", -600,
        "hlineto", 500, "vlineto", 600, "hlineto", 100, "vlineto", -700, "hlineto", "closepath", "endchar",
    ];

    private static Type1Font LoadWith(Type1Builder builder, List<EgamiDiagnostic> seen) =>
        Type1Font.Load(builder.ToPfb(), new FontLoadOptions { Context = EgamiContext.Default with { Diagnostics = seen.Add } });

    private static void Damaged(Type1Builder builder, string problem)
    {
        var seen = new List<EgamiDiagnostic>();
        LoadWith(builder, seen);
        Assert.All(seen, d => Assert.Equal("Font.BadType1", d.Id));
        Assert.Contains(seen, d => d.Message.Contains(problem, StringComparison.Ordinal));
        Assert.Throws<CorruptDataException>(() => Type1Font.Load(builder.ToPfb(), new FontLoadOptions { Strict = true }));
    }

    // type1: 2.2, 2.3, 2.4, 7.2
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void ThePfbBinaryAndHexFormsAreOneFont(int form)
    {
        var builder = new Type1Builder { Hex = form == 2 }.Glyph("C", LetterC());
        byte[] file = form == 0 ? builder.ToPfb() : builder.ToPfa();

        FontProbe probe = FontLoader.Probe(file);
        Assert.Equal(new FontProbe(FontFileKind.Type1, 1, FontOutlines.Cff), probe);
        Typeface face = Assert.Single(FontLoader.LoadAll(file));

        Assert.Equal(FontFileKind.Type1, face.Container);
        Assert.Equal("Test", face.FamilyName);
        Assert.Equal("Test Roman", face.FullName);
        Assert.Equal("Test-Roman", face.PostScriptName);
        Assert.Equal("Regular", face.SubfamilyName);
        Assert.Equal(500, face.Style.Weight);
        Assert.False(face.IsFixedPitch);
        Assert.Equal(1000, face.UnitsPerEm);
        Assert.Equal(2, face.GlyphCount);
        Assert.Equal(s_square, Outline(face, "C"));
        Assert.True(face.TryGetGlyphByName("C", out ushort c));
        Assert.Equal(800, face.GetAdvance(c));
        Assert.Equal("C", face.GetGlyphName(c));
        Assert.Equal(c, face.BuiltInEncoding!.GetGlyph('C'));

        using var stream = new MemoryStream(file);
        Type1Font font = Type1Font.Load(stream);
        Assert.True(font.UsesStandardEncoding);
        Assert.Equal("space", font.Encoding[32]);
        Assert.True(font.TryGetMetrics("C", out Type1GlyphMetrics metrics));
        Assert.Equal(new Type1GlyphMetrics(50, 800), metrics);
        Assert.False(font.TryGetMetrics("D", out _));
        Assert.False(font.IsTruncated);
        Assert.True(font.Operations > 20);
        Assert.Equal([".notdef", "C"], font.GlyphNames);
        Assert.Equal([0, -200, 1000, 900], font.FontBox);
    }

    // A zero byte is not white space to eexec, though it is to the language.
    // type1: 7.2
    [Fact]
    public void BinaryCiphertextMayStartWithAZeroByte()
    {
        var builder = new Type1Builder { FirstCipherByte = 0 }.Glyph("C", LetterC());
        Assert.Equal(s_square, Outline(Typeface.FromMemory(builder.ToPfb()), "C"));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("01234")]
    [InlineData("0123456789abcde")]
    public void AnOddHexDigitAtTheEndIsNotAByte(string digits) =>
        Assert.Throws<CorruptDataException>(() => Type1Font.Load(System.Text.Encoding.ASCII.GetBytes("%!PS-AdobeFont-1.0\ncurrentfile eexec\n" + digits)));

    // The example's ciphertext: the letter C encrypted with four zero bytes before it.
    // type1: 6.6, 7.1, 7.3
    [Fact]
    public void TheSpecificationsEncryptedCharStringDecrypts()
    {
        byte[] cipher = Convert.FromHexString(
            "10BF31704FAB5B1F03F9B68B1F39A66521B1841F1481697F8E12B7F7DDD6E3D7248D965B1CD45E2114");
        byte[] plain = Type1Builder.CharString(LetterC()[..^1].Append("endchar").ToArray());
        Assert.Equal(cipher, Type1Builder.Encrypt(plain, 4330, 4));

        var builder = new Type1Builder();
        builder.Glyphs.Add(("C", plain));
        Assert.Equal(s_square, Outline(Typeface.FromMemory(builder.ToPfb()), "C"));
    }

    // type1: 5, 7.3
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(9)]
    public void LenIVCountsTheBytesBeforeACharString(int lenIV)
    {
        var builder = new Type1Builder { LenIV = lenIV }.Glyph("C", LetterC());
        Assert.Equal(s_square, Outline(Typeface.FromMemory(builder.ToPfa()), "C"));
    }

    // type1: 6.2, 6.4
    [Theory]
    [InlineData(0)]
    [InlineData(107)]
    [InlineData(108)]
    [InlineData(363)]
    [InlineData(1131)]
    [InlineData(1132)]
    [InlineData(-107)]
    [InlineData(-108)]
    [InlineData(-1131)]
    [InlineData(-1132)]
    [InlineData(20000)]
    public void NumbersOfEveryRangeAreRead(int width)
    {
        var builder = new Type1Builder().Glyph("a", 0, width, "hsbw", "endchar");
        Type1Font font = Type1Font.Load(builder.ToPfb());
        Assert.True(font.TryGetMetrics("a", out Type1GlyphMetrics metrics));
        Assert.Equal(width, metrics.Width);
        Typeface face = font.CreateTypeface();
        Assert.True(face.TryGetGlyphByName("a", out ushort a));
        Assert.Equal(Math.Max(width, 0), Math.Max(face.GetAdvance(a), 0));
    }

    // type1: 6.2, 6.4
    [Fact]
    public void DivGivesFractions()
    {
        var builder = new Type1Builder().Glyph("a", 0, 100001, 200, "div", "hsbw", 1, 2, "div", 0, "rmoveto", 10, "hlineto", "endchar");
        Type1Font font = Type1Font.Load(builder.ToPfb());
        Assert.True(font.TryGetMetrics("a", out Type1GlyphMetrics metrics));
        Assert.Equal(500.005, metrics.Width);
        Assert.Equal(["M 0.5 0", "L 10.5 0", "Z"], Outline(font.CreateTypeface(), "a"));
    }

    // type1: 6.4
    [Fact]
    public void EveryPathCommandDraws()
    {
        var builder = new Type1Builder().Glyph("a",
            10, 20, 500, 0, "sbw",
            1, 2, "rmoveto", 3, 4, "rlineto", 5, "hlineto", 6, "vlineto",
            1, 2, 3, 4, 5, 6, "rrcurveto",
            1, 2, 3, 4, "hvcurveto",
            1, 2, 3, 4, "vhcurveto",
            "closepath",
            7, "hmoveto", 1, 1, "rlineto", "closepath", 8, "vmoveto", 1, 1, "rlineto", "closepath",
            "endchar");
        Assert.Equal(
            [
                "M 11 22", "L 14 26", "L 19 26", "L 19 32", "C 20 34 23 38 28 44", "C 29 44 31 47 31 51", "C 31 52 33 55 37 55", "Z",
                "M 44 55", "L 45 56", "Z", "M 45 64", "L 46 65", "Z",
            ],
            Outline(Typeface.FromMemory(builder.ToPfb()), "a"));
    }

    // type1: 6.4, 6.5, 8.2
    [Fact]
    public void HintsAreDropped()
    {
        var builder = new Type1Builder().Glyph("a",
            0, 500, "hsbw", 0, 10, 100, 10, 200, 10, "hstem3", 0, 10, 100, 10, 200, 10, "vstem3", "dotsection", 0, 0, "rmoveto",
            100, "hlineto", "dotsection", "closepath", "endchar");
        Assert.Equal(["M 0 0", "L 100 0", "Z"], Outline(Typeface.FromMemory(builder.ToPfb()), "a"));
    }

    // type1: 6.4
    [Fact]
    public void SubroutinesNestTenDeep()
    {
        var builder = new Type1Builder();
        for (int i = 0; i < 9; i++)
        {
            builder.Subrs.Add(Type1Builder.CharString(i + 1, "callsubr", "return"));
        }

        builder.Subrs.Add(Type1Builder.CharString(10, "hlineto", "return"));
        builder.Glyph("a", 0, 500, "hsbw", 0, 0, "rmoveto", 0, "callsubr", "endchar");
        Assert.Equal(["M 0 0", "L 10 0", "Z"], Outline(Typeface.FromMemory(builder.ToPfb()), "a"));

        builder.Subrs.Add(Type1Builder.CharString("return"));
        builder.Subrs[9] = Type1Builder.CharString(10, "callsubr", "return");
        Damaged(builder, "nest more than 10 deep");
    }

    // The example of section 8.3: two curves that join at (150, 0), in flex form.
    // type1: 8.3, 8.4
    [Fact]
    public void FlexBecomesItsTwoCurves()
    {
        var builder = new Type1Builder().WithStandardSubrs();
        builder.Glyph("a",
            0, 500, "hsbw", 100, -10, "rmoveto",
            1, "callsubr",
            50, 0, "rmoveto", 2, "callsubr",
            -35, 0, "rmoveto", 2, "callsubr",
            10, 10, "rmoveto", 2, "callsubr",
            25, 0, "rmoveto", 2, "callsubr",
            25, 0, "rmoveto", 2, "callsubr",
            10, -10, "rmoveto", 2, "callsubr",
            15, 0, "rmoveto", 2, "callsubr",
            50, 200, -10, 0, "callsubr",
            5, "vlineto", "closepath", "endchar");
        Assert.Equal(
            ["M 100 -10", "C 115 -10 125 0 150 0", "C 175 0 185 -10 200 -10", "L 200 -5", "Z"],
            Outline(Typeface.FromMemory(builder.ToPfb()), "a"));
    }

    // type1: 8.1
    [Fact]
    public void HintReplacementRunsOn()
    {
        var builder = new Type1Builder().WithStandardSubrs();
        builder.Subrs.Add(Type1Builder.CharString(0, 10, "hstem", "return"));
        builder.Glyph("a", 0, 500, "hsbw", 0, 0, "rmoveto", 10, "hlineto", 4, 1, 3, "callothersubr", "pop", "callsubr", 10, "vlineto", "endchar");
        Assert.Equal(["M 0 0", "L 10 0", "L 10 10", "Z"], Outline(Typeface.FromMemory(builder.ToPfb()), "a"));
    }

    // type1: 6.4, 8.1
    [Fact]
    public void AnUnknownOtherSubrsArgumentsArePopped()
    {
        // pop takes arg1 first: 30 then 40.
        var builder = new Type1Builder().Glyph("a",
            0, 500, "hsbw", 0, 0, "rmoveto", 30, 40, 2, 9, "callothersubr", "pop", "pop", "rlineto", "endchar");
        Assert.Equal(["M 0 0", "L 30 40", "Z"], Outline(Typeface.FromMemory(builder.ToPfb()), "a"));
    }

    // type1: 6.4
    [Fact]
    public void SeacPutsTheAccentOnTheBase()
    {
        var builder = new Type1Builder()
            .Glyph("A", 20, 600, "hsbw", 0, 0, "rmoveto", 100, "hlineto", "endchar")
            .Glyph("acute", 30, 200, "hsbw", 0, 0, "rmoveto", 10, 10, "rlineto", "endchar")
            .Glyph("Aacute", 20, 600, "hsbw", 30, 100, 500, 65, 194, "seac");
        Typeface face = Typeface.FromMemory(builder.ToPfb());

        // The accent's side bearing point goes 100 right of the accented character's, 500 up.
        Assert.Equal(["M 20 0", "L 120 0", "Z", "M 120 500", "L 130 510", "Z"], Outline(face, "Aacute"));
        Assert.True(face.TryGetGlyphByName("Aacute", out ushort id));
        Assert.Equal(600, face.GetAdvance(id));

        builder.Glyph("bad", 0, 600, "hsbw", 0, 0, 0, 66, 194, "seac");
        Damaged(builder, "parts the font does not have");
    }

    // type1: 2.2, 2.3, 10.3
    [Fact]
    public void ACustomEncodingIsKept()
    {
        var builder = new Type1Builder
        {
            Encoding = "/Encoding 256 array 0 1 255 {1 index exch /.notdef put} for dup 3 /alpha put dup 65 /A put dup 200 /alpha put readonly def",
        }.Glyph("A", 0, 500, "hsbw", "endchar").Glyph("alpha", 0, 500, "hsbw", "endchar");

        Type1Font font = Type1Font.Load(builder.ToPfb());
        Assert.False(font.UsesStandardEncoding);
        Assert.Equal("alpha", font.Encoding[3]);
        Assert.Equal(".notdef", font.Encoding[66]);
        Typeface face = font.CreateTypeface();
        Assert.True(face.TryGetGlyphByName("A", out ushort a));
        Assert.True(face.TryGetGlyphByName("alpha", out ushort alpha));
        CharacterMap map = face.BuiltInEncoding!;
        Assert.Equal(a, map.GetGlyph(65));
        Assert.Equal(alpha, map.GetGlyph(3));
        Assert.Equal(alpha, map.GetGlyph(200));
        Assert.Equal(0, map.GetGlyph(66));
    }

    // Glyph 1 has no code: its supplements alone give the codes.
    // type1: 2.3
    [Fact]
    public void AnEncodingMayLeaveTheFirstGlyphOut()
    {
        var builder = new Type1Builder { Encoding = "/Encoding 256 array dup 65 /B put readonly def" }
            .Glyph("A", 0, 500, "hsbw", "endchar").Glyph("B", 0, 500, "hsbw", "endchar");
        Typeface face = Typeface.FromMemory(builder.ToPfb());
        Assert.True(face.TryGetGlyphByName("B", out ushort b));
        Assert.Equal(b, face.BuiltInEncoding!.GetGlyph(65));
    }

    // type1: 2.2, 2.3
    [Fact]
    public void FontInfoNamesTheStyle()
    {
        var builder = new Type1Builder
        {
            FontName = "Sample-BoldItalic",
            FontInfo = "/FamilyName (Sample) def /Weight (Demi Bold) def /ItalicAngle -12 def /isFixedPitch true def",
        };
        Typeface face = Typeface.FromMemory(builder.ToPfb());
        Assert.Equal("Sample", face.FamilyName);
        Assert.Equal("Bold Italic", face.SubfamilyName);
        Assert.Equal("Sample Bold Italic", face.FullName);
        Assert.Equal(new FontStyle(600, 5, FontSlant.Italic), face.Style);
        Assert.True(face.IsFixedPitch);

        Typeface plain = Typeface.FromMemory(new Type1Builder { FontInfo = string.Empty }.ToPfb());
        Assert.Equal("Test-Roman", plain.FamilyName);
        Assert.Equal(400, plain.Style.Weight);
    }

    // type1: 2.3, 3.1
    [Fact]
    public void TheFontMatrixScalesAndSlants()
    {
        var builder = new Type1Builder { ClearExtra = "/FontMatrix [0.00048828125 0 0.000244140625 0.00048828125 0 0] readonly def" }
            .Glyph("a", 0, 1024, "hsbw", 0, 100, "rmoveto", 200, "hlineto", "endchar");
        Type1Font font = Type1Font.Load(builder.ToPfb());
        Assert.Equal(0.00048828125, font.FontMatrix[0]);
        Typeface face = font.CreateTypeface();
        Assert.Equal(2048, face.UnitsPerEm);
        Assert.Equal(["M 50 100", "L 250 100", "Z"], Outline(face, "a"));
    }

    // type1: 2.3
    [Fact]
    public void AnUnusableMatrixIsRepaired() =>
        Damaged(new Type1Builder { ClearExtra = "/FontMatrix [0 0 0 0 0 0] def" }, "FontMatrix");

    // type1: 6.4
    [Theory]
    [InlineData("callsubr", "A call names a subroutine")]
    [InlineData("rlineto", "too few operands")]
    [InlineData("pop", "no result")]
    public void ADamagedCharStringKeepsWhatItDrew(string command, string problem)
    {
        var builder = new Type1Builder().Glyph("a", 0, 500, "hsbw", 0, 0, "rmoveto", 10, "hlineto", "closepath", command, "endchar");
        if (command == "callsubr")
        {
            builder.Glyphs[^1] = ("a", Type1Builder.CharString(0, 500, "hsbw", 0, 0, "rmoveto", 10, "hlineto", "closepath", 7, "callsubr"));
        }

        Damaged(builder, problem);
        Assert.Equal(["M 0 0", "L 10 0", "Z"], Outline(Typeface.FromMemory(builder.ToPfb()), "a"));
    }

    // type1: 2.4
    [Fact]
    public void AFontWithoutNotdefGetsOne()
    {
        var builder = new Type1Builder();
        builder.Glyphs.Clear();
        builder.Glyph("a", 0, 500, "hsbw", "endchar");
        Damaged(builder, ".notdef");
        Assert.Equal([".notdef", "a"], Type1Font.Load(builder.ToPfb()).GlyphNames);
    }

    // type1: 2.3, 2.4
    [Fact]
    public void WhatIsNotAType1FontIsRefused()
    {
        Assert.Throws<CorruptDataException>(() => Type1Font.Load("%!PS-AdobeFont-1.0\n/FontName /X def\n"u8));
        var empty = new Type1Builder();
        empty.Glyphs.Clear();
        Assert.Throws<CorruptDataException>(() => Type1Font.Load(empty.ToPfb()));
        var other = new Type1Builder { ClearExtra = "/FontType 42 def" };
        Assert.Throws<UnsupportedFormatException>(() => Type1Font.Load(other.ToPfb()));
        Assert.Throws<ArgumentOutOfRangeException>(() => Typeface.FromMemory(new Type1Builder().ToPfb(), 1));
        Assert.Throws<LimitExceededException>(() => Type1Font.Load(
            new Type1Builder().ToPfb(),
            new FontLoadOptions { Context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxTotalBytes = 10 } } }));
    }

    // type1: 2.3
    [Fact]
    public void ACutFileLoadsOrIsRefused()
    {
        byte[] file = new Type1Builder().Glyph("C", LetterC()).ToPfb();
        for (int length = 0; length < file.Length; length += 7)
        {
            try
            {
                Type1Font.Load(file.AsSpan(0, length));
            }
            catch (CorruptDataException)
            {
            }
        }
    }

    // type1: 6.4
    [Fact]
    public void TheWorkIsBounded()
    {
        var builder = new Type1Builder();
        builder.Subrs.Add(Type1Builder.CharString(1, "callsubr", 1, "callsubr", "return"));
        for (int i = 1; i < 10; i++)
        {
            builder.Subrs.Add(Type1Builder.CharString(i + 1, "callsubr", i + 1, "callsubr", i + 1, "callsubr", i + 1, "callsubr", "return"));
        }

        builder.Subrs.Add(Type1Builder.CharString(1, 1, "rlineto", 1, 1, "rlineto", 1, 1, "rlineto", 1, 1, "rlineto", "return"));
        builder.Glyph("a", 0, 500, "hsbw", 0, "callsubr", "endchar").Glyph("b", 0, 500, "hsbw", 0, "callsubr", "endchar");

        Type1Font font = Type1Font.Load(builder.ToPfb(), new FontLoadOptions { Context = EgamiContext.Default with { Diagnostics = _ => { } } });
        Assert.True(font.Operations <= 32_000_001);
        Assert.All(Enumerable.Range(0, font.GlyphNames.Count), g => Assert.True(font.GetType2CharString(g).Length <= 65535));
    }

    // type1: 2.4, 6.4
    [Fact]
    public void CharStringsOfAnInterpreterConvert()
    {
        ReadOnlyMemory<byte>[] subrs = [Type1Builder.CharString(10, "hlineto", "return")];
        Type1CharString[] glyphs =
        [
            new("a", Type1Builder.CharString(0, 500, "hsbw", 0, 0, "rmoveto", 0, "callsubr", "endchar"), subrs),
            new("b", Type1Builder.CharString(0, 300, "hsbw", "endchar"), []),
            new("a", Type1Builder.CharString(0, 900, "hsbw", "endchar"), []),
        ];
        Type1Font font = Type1Font.FromCharStrings("Made", [0, 0, 500, 700], glyphs);
        Assert.Equal([".notdef", "a", "b"], font.GlyphNames);
        Assert.True(font.TryGetMetrics("a", out Type1GlyphMetrics a));
        Assert.Equal(500, a.Width);
        Assert.Equal("Made", font.FontName);
        Assert.Equal([0, 0, 500, 700], font.FontBox);
        Assert.Equal(["M 0 0", "L 10 0", "Z"], Outline(font.CreateTypeface(), "a"));
        Assert.False(font.IsTruncated);

        Type1Font cut = Type1Font.FromCharStrings(string.Empty, [], glyphs, maxOperations: 2);
        Assert.True(cut.IsTruncated);
        Assert.Equal("Type1", cut.FontName);
    }

    // type1: 2.3
    [Fact]
    public void PfbSegmentsAreJoined()
    {
        var builder = new Type1Builder();
        (byte[] clear, byte[] cipher, byte[] tail) = builder.Parts();
        Assert.Equal([.. clear, .. cipher, .. tail], Type1Font.JoinPfbSegments(builder.ToPfb()));
        Assert.Equal("%!"u8.ToArray(), Type1Font.JoinPfbSegments("%!"u8));
    }

    [Fact]
    public void NamesEndWhereCffsStringIdsDo()
    {
        // 65,534 names of their own, more than the string ids left after the standard strings.
        byte[] charString = Type1Builder.CharString(0, 250, "hsbw", "endchar");
        Type1CharString[] glyphs = [.. Enumerable.Range(0, 65534).Select(i => new Type1CharString($"g{i}", charString, []))];
        Typeface face = Type1Font.FromCharStrings("Many", [0, 0, 1000, 1000], glyphs).CreateTypeface();
        Assert.True(face.TryGetGlyphByName("g64000", out ushort named));
        Assert.Equal("g64000", face.GetGlyphName(named));
        Assert.False(face.TryGetGlyphByName("space", out _));
        Assert.False(face.TryGetGlyphByName("exclam", out _));
    }

    [Fact]
    public void AllTwoHundredAndFiftySixCodesKeepTheirGlyphs()
    {
        // Every code has a glyph, and the first glyph in the font has no code.
        var builder = new Type1Builder().Glyph("extra", 0, 250, "hsbw", "endchar");
        var encoding = new System.Text.StringBuilder("/Encoding 256 array");
        for (int code = 0; code < 256; code++)
        {
            builder.Glyph($"g{code}", 0, 250, "hsbw", "endchar");
            encoding.Append(FormattableString.Invariant($" dup {code} /g{code} put"));
        }

        builder.Encoding = encoding.Append(" readonly def").ToString();
        Typeface face = Typeface.FromMemory(builder.ToPfb());
        for (int code = 0; code < 256; code++)
        {
            Assert.Equal($"g{code}", face.GetGlyphName(face.BuiltInEncoding!.GetGlyph(code)));
        }
    }

    [Fact]
    public void AnEncodingInRadixNumbersIsRead()
    {
        var builder = new Type1Builder { Encoding = "/Encoding 256 array 0 1 255 {1 index exch /.notdef put} for dup 8#101 /a put dup 16#42 /b put readonly def" }
            .Glyph("a", 0, 250, "hsbw", "endchar").Glyph("b", 0, 260, "hsbw", "endchar");
        Type1Font font = Type1Font.Load(builder.ToPfb(), new FontLoadOptions { Strict = true });
        Typeface face = font.CreateTypeface();
        Assert.Equal("a", face.GetGlyphName(face.BuiltInEncoding!.GetGlyph(65)));
        Assert.Equal("b", face.GetGlyphName(face.BuiltInEncoding!.GetGlyph(66)));
    }
}
