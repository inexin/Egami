using System.Text;

using Egami.Fonts.TeX;

namespace Egami.Fonts.Tests.TeX;

/// <summary>PK and GF files: what PKtype and GFtype read and check.</summary>
public class TexBitmapFontTests
{
    private static readonly FontLoadOptions Strict = new() { Strict = true };

    private static string Picture(TexBitmapGlyph glyph)
    {
        using var mask = glyph.CreateMask();
        if (mask is null)
        {
            return "";
        }

        var picture = new StringBuilder();
        for (int y = 0; y < mask.Height; y++)
        {
            foreach (var pixel in mask.Row(y))
            {
                picture.Append(pixel.L switch { 255 => '*', 0 => '.', _ => '?' });
            }

            picture.Append('/');
        }

        return picture.ToString();
    }

    private static TexBitmapGlyph Glyph(byte[] file, int code, FontLoadOptions? options = null)
    {
        Assert.True(TexBitmapFont.Load(file, options ?? Strict).TryGetGlyph(code, out TexBitmapGlyph? glyph));
        return glyph;
    }

    // Loads leniently, expecting a warning that holds the text, and checks that Strict throws.
    private static TexBitmapFont Reported(byte[] file, string problem)
    {
        var seen = new List<EgamiDiagnostic>();
        var options = new FontLoadOptions { Context = EgamiContext.Default with { Diagnostics = seen.Add } };
        TexBitmapFont font = TexBitmapFont.Load(file, options);
        Assert.Contains(seen, d => d.Message.Contains(problem, StringComparison.Ordinal));
        Assert.All(seen, d => Assert.Equal(font.Format == TexBitmapFontFormat.Pk ? "Font.BadPk" : "Font.BadGf", d.Id));
        Assert.Throws<CorruptDataException>(() => TexBitmapFont.Load(file, Strict));
        return font;
    }

    private static void Refused(byte[] file, string problem)
    {
        var error = Assert.Throws<CorruptDataException>(() => TexBitmapFont.Load(file));
        Assert.Contains(problem, error.Message, StringComparison.Ordinal);
    }

    // pktype.web: 16, 17, 38
    [Fact]
    public void APkFileIsItsPreambleSpecialsAndCharacters()
    {
        byte[] file = new PkBuilder().Special("title").Byte(244).Number(-65536, 4).Byte(246)
            .Short(7, 14 << 4, 2, 2, -1, 3, 0b1001_0000).Build();
        TexBitmapFont font = TexBitmapFont.Load(file, Strict);

        Assert.Equal(TexBitmapFontFormat.Pk, font.Format);
        Assert.Equal("made here", font.Comment);
        Assert.Equal(0x1234ABCDu, font.Checksum);
        Assert.Equal(10.0, font.DesignSize.Value);
        Assert.Equal(300, font.HorizontalDpi, 0);
        Assert.Equal(font.HorizontalPixelsPerPoint, font.VerticalPixelsPerPoint);
        Assert.Equal(font.HorizontalDpi, font.VerticalDpi);
        Assert.Equal("title", Encoding.Latin1.GetString(font.Specials[0].Text.Span));
        Assert.Null(font.Specials[0].Number);
        Assert.Equal(-65536, font.Specials[1].Number);
        Assert.Equal([7], font.CharacterCodes);
        Assert.False(font.TryGetGlyph(8, out _));

        TexBitmapGlyph glyph = Glyph(file, 7);
        Assert.Equal((2, 2, -1, 3), (glyph.MaskWidth, glyph.MaskHeight, glyph.XOffset, glyph.YOffset));
        Assert.Equal((0.5, 12.0, 0.0), (glyph.Width.Value, glyph.EscapementX, glyph.EscapementY));
        Assert.Equal("*./.*/", Picture(glyph));
    }

    // pktype.web: 24, 49
    [Fact]
    public void BitsArePackedAcrossRows()
    {
        byte[] file = new PkBuilder().Short(1, 14 << 4, 3, 3, 0, 0, 0b101_010_11, 0b1000_0000).Build();
        Assert.Equal("*.*/.*./***/", Picture(Glyph(file, 1)));
    }

    // pktype.web: 18, 19, 21, 45, 50
    [Theory]
    // Black first: 3, then 2 white, 1 black.
    [InlineData(8 | (13 << 4), new[] { 3, 2, 1 }, "***/..*/")]
    // White first.
    [InlineData(13 << 4, new[] { 1, 4, 1 }, ".**/**./")]
    // A repeat count of one (15) doubles the row the run starts in.
    [InlineData(8 | (13 << 4), new[] { 15, 1, 2 }, "*../*../")]
    public void RunLengthsFillTheRows(int flag, int[] nybbles, string picture)
    {
        byte[] file = new PkBuilder().Short(1, flag, 3, 2, 0, 0, PkBuilder.Nybbles(nybbles)).Build();
        Assert.Equal(picture, Picture(Glyph(file, 1)));
    }

    // pktype.web: 20, 22, 23, 48
    [Fact]
    public void LongRunsAndRepeatCountsAreDecoded()
    {
        // dyn_f 1: 1 is one nybble, 2 to 193 are two, more take zeros and hexadecimal. A row of 30 black repeated twice
        // (14, then 2 as two nybbles), 193 white, 194 black the long way and 3 white: 30 x 16 = 480 pixels.
        byte[] runs = PkBuilder.Nybbles(14, 2, 0, 3, 12, 13, 15, 0, 1, 0, 2, 1);
        TexBitmapGlyph glyph = Glyph(new PkBuilder().Short(1, 8 | (1 << 4), 30, 16, 0, 0, runs).Build(), 1);
        using var mask = glyph.CreateMask()!;
        int ink = 0;
        for (int y = 0; y < mask.Height; y++)
        {
            foreach (var pixel in mask.Row(y))
            {
                ink += pixel.L / 255;
            }
        }

        Assert.Equal((3 * 30) + 194, ink);
    }

    // pktype.web: 25, 40, 42, 43, 44
    [Fact]
    public void TheThreeFormsOfACharacterAgree()
    {
        byte[] raster = PkBuilder.Nybbles(3, 2, 1);
        const int Flag = 8 | (13 << 4);
        byte[] file = new PkBuilder().Short(1, Flag, 3, 2, -2, 5, raster).Extended(2, Flag, 3, 2, 65534, 5, raster)
            .Long(100000, Flag, 3, 2, -2, 5, raster).Build();
        foreach (int code in (int[])[1, 2, 100000])
        {
            TexBitmapGlyph glyph = Glyph(file, code);
            Assert.Equal((-2, 5, 12.0, 0.5), (glyph.XOffset, glyph.YOffset, glyph.EscapementX, glyph.Width.Value));
            Assert.Equal("***/..*/", Picture(glyph));
        }

        Assert.Equal(3.0, Glyph(file, 100000).EscapementY);
    }

    // pktype.web: 23, 50
    [Theory]
    [InlineData(new[] { 3, 7 }, "more pixels")]
    [InlineData(new[] { 3, 2 }, "end early")]
    [InlineData(new[] { 3, 2, 1, 1, 1 }, "does not end")]
    [InlineData(new[] { 15, 15, 3 }, "two repeat counts")]
    [InlineData(new[] { 14, 5, 3 }, "more rows")]
    [InlineData(new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 1 }, "too large")]
    public void RunLengthsThatDoNotFitAreRefused(int[] nybbles, string problem) =>
        Refused(new PkBuilder().Short(1, 8 | (13 << 4), 3, 2, 0, 0, PkBuilder.Nybbles(nybbles)).Build(), problem);

    // pktype.web: 16, 38, 52, 55
    [Fact]
    public void DamagedPkFilesAreRefused()
    {
        Refused([247, 90, 0], "neither");
        Refused([247, 89, 200], "inside its preamble");
        Refused([247, 89, 0, 0], "inside a command");
        Refused(new PkBuilder().Byte(248).Build(), "Unexpected");
        Refused(new PkBuilder().Byte(247).Build(), "Unexpected");
        Refused(new PkBuilder().Byte(243, 255, 255, 255, 255).Build(), "does not fit");
        Refused(new PkBuilder().Byte(0, 200, 1).Build(), "inside a command");
        Refused(new PkBuilder().Short(1, 14 << 4, 9, 9, 0, 0, 0).Build(), "wrong length");
        Refused(new PkBuilder().Short(1, 14 << 4, 0, 9, 0, 0, 0).Build(), "blank character");
        Refused(new PkBuilder().Long(1, 14 << 4, -1, 1, 0, 0, 0).Build(), "negative size");
    }

    // pktype.web: 16, 55
    [Fact]
    public void ADamagedEndOfAPkFileIsReported()
    {
        byte[] file = new PkBuilder().Short(1, 14 << 4, 1, 1, 0, 0, 128).Build();
        Reported([.. file, 1], "after its postamble");
        Reported(file[..file.AsSpan().LastIndexOf((byte)245)], "without a postamble");
    }

    // gftype.web: 13, 14, 15, 68, 69, 70
    [Fact]
    public void AGfFileIsReadCommandByCommand()
    {
        // From row 3: two black at column 1, one white, one black (paint1); after one blank row (skip1) two black at column 0
        // (paint2) and one white (paint3); then a new_row at column 3.
        byte[] file = new GfBuilder().Special("title").NumSpecial(5)
            .Character(65, -1, 6, 0, 3, 1, 2, 1, 64, 1, 71, 1, 0, 65, 0, 2, 66, 0, 0, 1, 239, 1, (byte)'x', 243, 0, 0, 0, 0, 244, 74 + 3, 1)
            .Build();
        TexBitmapFont font = TexBitmapFont.Load(file, Strict);

        Assert.Equal(TexBitmapFontFormat.Gf, font.Format);
        Assert.Equal("made here", font.Comment);
        Assert.Equal(0x1234ABCDu, font.Checksum);
        Assert.Equal(10.0, font.DesignSize.Value);
        Assert.Equal(300, font.HorizontalDpi, 0);
        Assert.Equal(2, font.Specials.Count);
        TexBitmapGlyph glyph = Glyph(file, 65);
        Assert.Equal((0.5, 12.0), (glyph.Width.Value, glyph.EscapementX));
        // The mask is the box of the black pixels: columns -1 to 3, rows 3 down to 0.
        Assert.Equal((5, 4, 1, 3), (glyph.MaskWidth, glyph.MaskHeight, glyph.XOffset, glyph.YOffset));
        Assert.Equal(".**.*/...../**.../...*./", Picture(glyph));
    }

    // gftype.web: 56, 57, 59, 60
    [Fact]
    public void AGfCharacterAndItsPkFormAreTheSame()
    {
        byte[] gf = new GfBuilder().Character(1, 2, 5, -1, 0, 0, 3, 74 + 2, 1).Build();
        byte[] pk = new PkBuilder().Short(1, 8 | (13 << 4), 3, 2, -2, 0, PkBuilder.Nybbles(3, 2, 1)).Build();
        Assert.Equal(Picture(Glyph(pk, 1)), Picture(Glyph(gf, 1)));
        Assert.Equal((Glyph(pk, 1).XOffset, Glyph(pk, 1).YOffset), (Glyph(gf, 1).XOffset, Glyph(gf, 1).YOffset));
    }

    // gftype.web: 15, 71
    [Fact]
    public void ABlankCharacterHasNoMask()
    {
        TexBitmapGlyph glyph = Glyph(new GfBuilder().ShortCharacter(32, 0, 0, 0, 0).Build(), 32);
        Assert.Equal((0, 0), (glyph.MaskWidth, glyph.MaskHeight));
        Assert.Null(glyph.CreateMask());
    }

    // gftype.web: 46, 47, 71
    [Fact]
    public void CodesThatShareAResidueShareALocator()
    {
        byte[] file = new GfBuilder().ShortCharacter(1, 1, 1, 0, 0, 0, 1).Character(257, 0, 2, 0, 0, 0, 2).Build();
        TexBitmapFont font = TexBitmapFont.Load(file, Strict);
        Assert.Equal([1, 257], font.CharacterCodes);
        Assert.Equal(Glyph(file, 1).Width, Glyph(file, 257).Width);
        Assert.Equal("**/", Picture(Glyph(file, 257)));
    }

    // gftype.web: 70, 71, 72
    [Fact]
    public void WrongBoundsAndPointersAreReported()
    {
        byte[] file = new GfBuilder().Character(1, 0, 3, 0, 0, 3).Build();
        byte[] narrow = [.. file];
        int boc = Array.IndexOf(file, (byte)67);
        narrow[boc + 16] = 1; // max_m
        Reported(narrow, "greatest column");
        byte[] back = [.. file];
        back[boc + 8] = 0; // the back pointer's first byte
        Reported(back, "points back");
        Reported(new GfBuilder().Character(1, 0, 3, 0, 0, 70, 70, 1).Build(), "least row");
    }

    // gftype.web: 17, 18, 19, 61, 64, 65
    [Fact]
    public void ADamagedPostambleIsReported()
    {
        byte[] file = new GfBuilder().Character(1, 0, 3, 0, 0, 3).Build();
        int post = Array.LastIndexOf(file, (byte)248);
        int locator = post + 37;
        int end = locator + 11;
        Assert.Equal((246, 249), (file[locator], file[end]));

        byte[] Changed(int at, byte value)
        {
            byte[] copy = [.. file];
            copy[at] = value;
            return copy;
        }

        Reported(Changed(post + 4, 9), "end of the last character");
        Reported(Changed(post + 24, 1), "bounds"); // min_m
        Reported(Changed(locator + 1, 2), "locator points");
        Reported(Changed(locator + 10, 9), "locator points");
        Reported(Changed(end + 4, 9), "pointer to the postamble");
        Reported(Changed(end + 5, 1), "identification byte");
        Reported(Changed(file.Length - 1, 1), "not all 223");
        Reported(file[..(end + 8)], "fewer than four");
        byte[] twice = [.. file[..end], .. file[locator..end], .. file[end..]];
        Reported(twice, "two locators");
        byte[] none = [.. file[..locator], .. file[end..]];
        Reported(none, "no locator");
    }

    // gftype.web: 49, 52, 61
    [Fact]
    public void DamagedGfFilesAreRefused()
    {
        Refused([.. new GfBuilder().Build()[..12], 5], "should begin");
        Refused(new GfBuilder().Character(1, 0, 1, 0, 0, 247).Build(), "inside a character");
        Refused(new GfBuilder().Character(1, 0, 1, 0, 0, 67).Build(), "inside a character");
        Refused(new GfBuilder().Character(1, 0, 1, 0, 0, 250).Build(), "inside a character");
        Refused(new GfBuilder().Build()[..20], "inside a command");
        // skip3 of 16 million rows, 200 times over.
        byte[] far = [.. Enumerable.Repeat<byte[]>([73, 255, 255, 255], 200).SelectMany(s => s)];
        Refused(new GfBuilder().Character(1, 0, 1, 0, 0, far).Build(), "beyond");
    }

    [Fact]
    public void AMaskOverTheLimitsIsNotMade()
    {
        byte[] small = new PkBuilder().Short(1, 14 << 4, 8, 2, 0, 0, 255, 255).Build();
        TexBitmapGlyph glyph = Glyph(small, 1);
        static EgamiContext Limited(SafetyLimits limits) => EgamiContext.Default with { Limits = limits };
        Assert.Throws<LimitExceededException>(() => glyph.CreateMask(Limited(new SafetyLimits { MaxWidth = 7 })));
        Assert.Throws<LimitExceededException>(() => glyph.CreateMask(Limited(new SafetyLimits { MaxHeight = 1 })));
        Assert.Throws<LimitExceededException>(() => glyph.CreateMask(Limited(new SafetyLimits { MaxPixels = 15 })));
        var options = new FontLoadOptions { Context = Limited(new SafetyLimits { MaxTotalBytes = 8 }) };
        Assert.Throws<LimitExceededException>(() => TexBitmapFont.Load(small, options));
    }

    [Fact]
    public void AStreamLoadsAsTheBytesDo()
    {
        using var stream = new MemoryStream(new GfBuilder().ShortCharacter(1, 1, 1, 0, 0, 1).Build());
        Assert.Equal([1], TexBitmapFont.Load(stream).CharacterCodes);
    }

    [Fact]
    public void RandomDamageIsRefusedOrRead()
    {
        byte[][] files =
        [
            new PkBuilder().Special("s").Short(1, 8 | (13 << 4), 3, 2, 0, 0, PkBuilder.Nybbles(3, 2, 1))
                .Long(2, 8 | (1 << 4), 30, 16, 0, 0, PkBuilder.Nybbles(14, 2, 0, 3, 12, 13, 15, 0, 1, 0, 2, 1)).Build(),
            new GfBuilder().Special("s").Character(1, 0, 6, 0, 3, 1, 2, 1, 64, 1, 71, 0, 1, 77, 1).Build(),
        ];
        var random = new Random(1);
        var context = EgamiContext.Default with { Limits = new SafetyLimits { MaxPixels = 1 << 20 } };
        for (int i = 0; i < 40000; i++)
        {
            byte[] damaged = [.. files[i % files.Length]];
            for (int k = random.Next(1, 4); k > 0; k--)
            {
                damaged[random.Next(3, damaged.Length)] = (byte)random.Next(256);
            }

            try
            {
                TexBitmapFont font = TexBitmapFont.Load(damaged.AsSpan(0, random.Next(damaged.Length / 2, damaged.Length + 1)));
                foreach (int code in font.CharacterCodes)
                {
                    font.TryGetGlyph(code, out TexBitmapGlyph? glyph);
                    glyph!.CreateMask(context)?.Dispose();
                }
            }
            catch (CorruptDataException)
            {
            }
            catch (LimitExceededException)
            {
            }
        }
    }
}
