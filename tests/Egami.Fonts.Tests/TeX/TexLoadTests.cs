using Egami.Fonts.TeX;

using static Egami.Fonts.Tests.TeX.TexSamples;

namespace Egami.Fonts.Tests.TeX;

/// <summary>Reading TFM files. The rows of <c>TexCheckTable.md</c> name the tests here and in the other TeX test classes.</summary>
public class TexLoadTests
{
    // tftopl.web: 10, 48, 49, 51, 54, 55, 56, 57
    [Fact]
    public void TheHeaderIsRead()
    {
        TexFontMetrics font = TexFontMetrics.Load(Text().Build());
        Assert.Equal(0x1234ABCDu, font.Checksum);
        Assert.Equal(10.0, font.DesignSize.Value);
        Assert.Equal("TeX text", font.CodingScheme);
        Assert.Equal("Test", font.FamilyName);
        Assert.Equal((byte)2, font.Face);
        Assert.True(font.SevenBitSafe);
        Assert.Equal(TexFontType.Text, font.FontType);
        Assert.Equal('(', font.FirstCode);
        Assert.Equal('x', font.LastCode);
        Assert.Null(font.BoundaryCharacter);
    }

    // tftopl.web: 10, 48
    [Fact]
    public void AShortHeaderLeavesTheLaterFieldsOut()
    {
        TexFontMetrics font = TexFontMetrics.Load(new TfmBuilder { HeaderWords = 2 }.Characters("a").Build());
        Assert.Null(font.CodingScheme);
        Assert.Null(font.FamilyName);
        Assert.Null(font.Face);
        Assert.False(font.SevenBitSafe);
    }

    // tftopl.web: 9, 11, 79, 80, 81, 82
    [Fact]
    public void CharactersHaveExactSizes()
    {
        TexFontMetrics font = TexFontMetrics.Load(Text().Build());
        Assert.True(font.TryGetCharacter((byte)'b', out TexCharacterMetrics b));
        Assert.Equal(-One / 8, b.Width.Raw);
        Assert.Equal(One * 2 / 3, b.Height.Raw);
        Assert.Equal(One / 5, b.Depth.Raw);
        Assert.Equal(One / 100, b.ItalicCorrection.Raw);
        Assert.Equal(-1.25, font.ToPoints(b.Width));
        Assert.True(font.TryGetCharacter((byte)'a', out TexCharacterMetrics a));
        Assert.Equal(0, a.Height.Raw);
        Assert.False(font.HasCharacter((byte)'c'));
        Assert.False(font.TryGetCharacter((byte)'c', out _));
        Assert.False(font.HasCharacter(0));
        Assert.False(font.HasCharacter(255));
    }

    // tftopl.web: 12, 14, 84, 85, 86
    [Fact]
    public void ListsAndRecipesAreRead()
    {
        TexFontMetrics font = TexFontMetrics.Load(Text().Build());
        Assert.True(font.TryGetCharacter((byte)'(', out TexCharacterMetrics open));
        Assert.Equal((byte)')', open.NextLarger);
        Assert.Null(open.Extensible);
        Assert.True(font.TryGetCharacter((byte)'[', out TexCharacterMetrics bracket));
        Assert.Equal(new TexExtensibleRecipe((byte)'[', null, (byte)'[', (byte)'x'), bracket.Extensible);
        Assert.Null(bracket.NextLarger);
    }

    // tftopl.web: 15, 58, 60
    [Fact]
    public void TextParametersAreRead()
    {
        TexFontMetrics font = TexFontMetrics.Load(Text().Build());
        Assert.Equal(7, font.ParameterCount);
        Assert.Equal(One / 4, font.Slant.Raw);
        Assert.Equal(One / 3, font.Space.Raw);
        Assert.Equal(One / 6, font.SpaceStretch.Raw);
        Assert.Equal(One / 9, font.SpaceShrink.Raw);
        Assert.Equal(One * 43 / 100, font.XHeight.Raw);
        Assert.Equal(One, font.Quad.Raw);
        Assert.Equal(One / 9, font.ExtraSpace.Raw);
        Assert.Equal(0, font.GetParameter(8).Raw);
        Assert.Null(font.MathSymbols);
        Assert.Null(font.MathExtension);
        Assert.Throws<ArgumentOutOfRangeException>(() => font.GetParameter(0));
    }

    // tftopl.web: 15, 53, 59, 61
    [Theory]
    [InlineData("TeX math symbols", TexFontType.MathSymbols, 22)]
    [InlineData("tex MATH syMBOLS", TexFontType.MathSymbols, 22)]
    [InlineData("TeX math extension", TexFontType.MathExtension, 13)]
    public void MathParametersAreRead(string scheme, TexFontType type, int count)
    {
        var builder = new TfmBuilder { Scheme = scheme };
        builder.Characters("a");
        builder.Parameters.AddRange(Enumerable.Range(1, count).Select(i => i * 1000));
        TexFontMetrics font = TexFontMetrics.Load(builder.Build());
        Assert.Equal(type, font.FontType);
        Assert.Equal(scheme, font.CodingScheme);
        if (type == TexFontType.MathSymbols)
        {
            Assert.Null(font.MathExtension);
            Assert.Equal(8000, font.MathSymbols!.Num1.Raw);
            Assert.Equal(18000, font.MathSymbols.SupDrop.Raw);
            Assert.Equal(22000, font.MathSymbols.AxisHeight.Raw);
        }
        else
        {
            Assert.Null(font.MathSymbols);
            Assert.Equal(8000, font.MathExtension!.DefaultRuleThickness.Raw);
            Assert.Equal(13000, font.MathExtension.BigOpSpacing5.Raw);
        }
    }

    // tftopl.web: 8, 21
    [Fact]
    public void AFontMayHaveNoCharacters()
    {
        TexFontMetrics font = TexFontMetrics.Load(new TfmBuilder().Build());
        Assert.True(font.FirstCode > font.LastCode);
        Assert.False(font.HasCharacter(1));
        Assert.Equal(2, font.Shape([1, 1]).MissingCount);
    }

    // tftopl.web: 8, 21
    [Fact]
    public void AllCodesMayBeUsed()
    {
        var builder = new TfmBuilder();
        for (int c = 0; c < 256; c++)
        {
            builder.Character(c);
        }

        TexFontMetrics font = TexFontMetrics.Load(builder.Build());
        Assert.Equal(0, font.FirstCode);
        Assert.Equal(255, font.LastCode);
        Assert.True(font.HasCharacter(255));
    }

    // tftopl.web: 20
    [Fact]
    public void OnlyTheStatedLengthIsRead()
    {
        byte[] file = Text().Build();
        byte[] longer = [.. file, 1, 2, 3];
        using var stream = new MemoryStream(longer);
        Assert.Equal(0x1234ABCDu, TexFontMetrics.Load(stream).Checksum);
        Assert.Equal(file.Length, stream.Position);
        Assert.Equal(0x1234ABCDu, TexFontMetrics.Load(longer, new FontLoadOptions { Strict = true }).Checksum);
    }

    [Fact]
    public void TheDataIsCopied()
    {
        byte[] file = Text().Build();
        TexFontMetrics font = TexFontMetrics.Load(file);
        Array.Clear(file);
        Assert.Equal(0x1234ABCDu, font.Checksum);
        Assert.True(font.HasCharacter((byte)'a'));
    }

    // tftopl.web: 20
    [Fact]
    public void EveryTruncationIsRefused()
    {
        byte[] file = Text().Build();
        for (int length = 0; length < file.Length; length++)
        {
            byte[] cut = file[..length];
            Assert.Throws<CorruptDataException>(() => TexFontMetrics.Load(cut));
            Assert.Throws<CorruptDataException>(() => TexFontMetrics.Load(new MemoryStream(cut)));
        }
    }

    // Offsets of the twelve sizes: lf 0, lh 2, bc 4, ec 6, nw 8, nh 10, nd 12, ni 14, nl 16, nk 18, ne 20, np 22.
    // tftopl.web: 8, 20, 21
    [Theory]
    [InlineData(0, 0x8000)] // first byte exceeds 127
    [InlineData(0, 0)] // length zero
    [InlineData(0, 5)] // shorter than the sizes
    [InlineData(2, 0x8000)] // negative size
    [InlineData(22, 0xFFFF)]
    [InlineData(2, 1)] // header shorter than two words
    [InlineData(4, 300)] // bc > ec + 1
    [InlineData(6, 256)] // ec > 255
    [InlineData(8, 0)] // no width table
    [InlineData(10, 0)]
    [InlineData(12, 0)]
    [InlineData(14, 0)]
    [InlineData(20, 257)] // too many recipes
    [InlineData(16, 100)] // sizes don't add up
    public void BadSizesAreRefused(int offset, int value)
    {
        byte[] file = Text().Build();
        file[offset] = (byte)(value >> 8);
        file[offset + 1] = (byte)value;
        var error = Assert.Throws<CorruptDataException>(() => TexFontMetrics.Load(file));
        Assert.Equal("font", error.FormatName);
    }

    [Fact]
    public void TheContextLimitsTheSize()
    {
        var context = EgamiContext.Default with { Limits = EgamiContext.Default.Limits with { MaxTotalBytes = 16 } };
        var options = new FontLoadOptions { Context = context };
        Assert.Throws<LimitExceededException>(() => TexFontMetrics.Load(Text().Build(), options));
    }

    [Fact]
    public void RandomDamageLoadsOrThrowsAnEgamiException()
    {
        byte[][] seeds = [Text().Build(), AllKinds().Build(), Boundaries().Build()];
        var random = new Random(1);
        byte[] word = [(byte)'f', (byte)'f', (byte)'i', (byte)'a', (byte)'b', (byte)'A', (byte)'y', (byte)'c', (byte)'e'];
        int loaded = 0;
        for (int n = 0; n < 4000; n++)
        {
            byte[] file = (byte[])seeds[n % seeds.Length].Clone();
            for (int k = random.Next(1, 8); k > 0; k--)
            {
                // The sizes are damaged less often, so that most files get past them.
                int at = random.Next(50) == 0 ? random.Next(24) : random.Next(24, file.Length);
                file[at] = (byte)random.Next(256);
            }

            try
            {
                TexFontMetrics font = TexFontMetrics.Load(file);
                loaded++;
                for (int c = 0; c < 256; c++)
                {
                    font.TryGetCharacter((byte)c, out _);
                }

                _ = (font.CodingScheme, font.FamilyName, font.MathSymbols, font.MathExtension, font.Quad);
                font.Shape(word);
                font.ToPropertyList();
            }
            catch (EgamiException)
            {
            }
        }

        Assert.InRange(loaded, 1000, 4000);
    }
}
