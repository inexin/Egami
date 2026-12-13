using Egami.Fonts.TeX;

using static Egami.Fonts.Tests.TeX.TexSamples;

namespace Egami.Fonts.Tests.TeX;

/// <summary>What TFtoPL reports and repairs: a diagnostic when lenient, an exception when strict.</summary>
public class TexRepairTests
{
    private const string Changed = "(COMMENT THE TFM FILE WAS BAD, SO THE DATA HAS BEEN CHANGED!)\n";

    private static TexFontMetrics Repaired(byte[] file, string problem)
    {
        var seen = new List<EgamiDiagnostic>();
        var options = new FontLoadOptions { Context = EgamiContext.Default with { Diagnostics = seen.Add } };
        TexFontMetrics font = TexFontMetrics.Load(file, options);
        Assert.All(seen, d => Assert.Equal("Font.BadTfm", d.Id));
        Assert.Contains(seen, d => d.Message.Contains(problem, StringComparison.Ordinal));
        var strict = Assert.Throws<CorruptDataException>(() => TexFontMetrics.Load(file, new FontLoadOptions { Strict = true }));
        Assert.NotNull(strict.Message);
        return font;
    }

    // tftopl.web: 50, 51, 99
    [Theory]
    [InlineData(-TexSamples.One, "negative")]
    [InlineData(TexSamples.One - 1, "too small")]
    public void ABadDesignSizeBecomesTenPoints(int size, string problem)
    {
        var builder = new TfmBuilder { DesignSize = size };
        TexFontMetrics font = Repaired(builder.Characters("a").Build(), problem);
        Assert.Equal(10.0, font.DesignSize.Value);
        Assert.Contains("(DESIGNSIZE D 10)\n", font.ToPropertyList(), StringComparison.Ordinal);
        Assert.EndsWith(Changed, font.ToPropertyList(), StringComparison.Ordinal);
    }

    // tftopl.web: 52
    [Fact]
    public void HeaderStringsAreCleaned()
    {
        var builder = new TfmBuilder { Scheme = "a(b)\u0001", Family = "xé" };
        TexFontMetrics font = Repaired(builder.Characters("a").Build(), "parenthesis");
        Assert.Equal("a/b/?", font.CodingScheme);
        Assert.Equal("x?", font.FamilyName);
        Assert.Contains("(CODINGSCHEME A/B/?)", font.ToPropertyList(), StringComparison.Ordinal);
        Assert.Contains("(FAMILY X?)", font.ToPropertyList(), StringComparison.Ordinal);
    }

    // tftopl.web: 52
    [Fact]
    public void ATooLongHeaderStringIsCut()
    {
        byte[] file = new TfmBuilder().Characters("a").Build();
        file[24 + 48] = 20; // the family's length byte: it must be below 20
        Assert.Equal("T", Repaired(file, "too long").FamilyName);
    }

    // tftopl.web: 60, 62
    [Fact]
    public void OversizedNumbersBecomeZero()
    {
        var builder = new TfmBuilder();
        builder.Widths.Add(17 * One);
        builder.Character('a', width: 2);
        builder.Parameters.AddRange([17 * One, 16 * One]);
        TexFontMetrics font = Repaired(builder.Build(), "Width 2 is too big");
        Assert.True(font.TryGetCharacter((byte)'a', out TexCharacterMetrics a));
        Assert.Equal(0, a.Width.Raw);
        Assert.Equal(17 * One, font.Slant.Raw); // the slant is not checked
        Assert.Equal(0, font.Space.Raw);
    }

    // tftopl.web: 62
    [Fact]
    public void ANonzeroFirstWidthIsReported()
    {
        var builder = new TfmBuilder();
        builder.Widths[0] = 5;
        Repaired(builder.Characters("a").Build(), "Width 0 should be zero");
    }

    // tftopl.web: 79, 80, 81, 82
    [Theory]
    [InlineData(9, 0, 0, 0, "Width")]
    [InlineData(1, 9, 0, 0, "Height")]
    [InlineData(1, 0, 9, 0, "Depth")]
    [InlineData(1, 0, 0, 9, "Italic correction")]
    public void AnIndexPastItsTableReadsAsZero(int width, int height, int depth, int italic, string name)
    {
        var builder = new TfmBuilder().Character('a', width, height, depth, italic);
        TexFontMetrics font = Repaired(builder.Build(), name + " index");
        Assert.True(font.TryGetCharacter((byte)'a', out TexCharacterMetrics a));
        Assert.Equal(0, name == "Width" ? a.Width.Raw : a.Height.Raw + a.Depth.Raw + a.ItalicCorrection.Raw);
    }

    // tftopl.web: 84
    [Fact]
    public void AListToAMissingCharacterIsCut()
    {
        var builder = new TfmBuilder().Character('a', tag: 2, remainder: 'z');
        TexFontMetrics font = Repaired(builder.Build(), "links to character");
        font.TryGetCharacter((byte)'a', out TexCharacterMetrics a);
        Assert.Null(a.NextLarger);
    }

    // tftopl.web: 84
    [Fact]
    public void ACycleInAListIsCutAtItsLargestCode()
    {
        var builder = new TfmBuilder().Character('a', tag: 2, remainder: 'b').Character('b', tag: 2, remainder: 'c').Character('c', tag: 2, remainder: 'a');
        TexFontMetrics font = Repaired(builder.Build(), "cycles");
        font.TryGetCharacter((byte)'a', out TexCharacterMetrics a);
        font.TryGetCharacter((byte)'c', out TexCharacterMetrics c);
        Assert.Equal((byte)'b', a.NextLarger);
        Assert.Null(c.NextLarger);
    }

    // tftopl.web: 85
    [Fact]
    public void ARecipeIndexPastTheRecipesIsDropped()
    {
        var builder = new TfmBuilder().Character('a', tag: 3, remainder: 1);
        TexFontMetrics font = Repaired(builder.Build(), "recipe index");
        font.TryGetCharacter((byte)'a', out TexCharacterMetrics a);
        Assert.Null(a.Extensible);
    }

    // tftopl.web: 86, 87
    [Fact]
    public void ARecipeOfMissingPiecesLosesThem()
    {
        var builder = new TfmBuilder().Character('a', tag: 3, remainder: 0);
        builder.Recipes.Add([(byte)'q', (byte)'r', (byte)'a', (byte)'s']);
        TexFontMetrics font = Repaired(builder.Build(), "Extensible recipe");
        font.TryGetCharacter((byte)'a', out TexCharacterMetrics a);
        Assert.Equal(new TexExtensibleRecipe(null, null, (byte)'a', (byte)'a'), a.Extensible);
        Assert.Contains("(REP C a)", font.ToPropertyList(), StringComparison.Ordinal);
    }

    // tftopl.web: 67
    [Fact]
    public void AProgramStartingOutsideTheTableIsRemoved()
    {
        var builder = new TfmBuilder().Character('a', tag: 1, remainder: 3);
        TexFontMetrics font = Repaired(builder.Ligature('a', 0, 'a', skip: 128).Build(), "starts outside");
        Assert.Equal("aa", Describe(font.Shape("aa"u8)));
    }

    // tftopl.web: 67
    [Fact]
    public void ARestartOutsideTheTableRemovesTheProgram()
    {
        var builder = new TfmBuilder().Characters("a");
        builder.Label('a').Step(254, 0, 1, 0);
        Repaired(builder.Build(), "starts outside");
    }

    // tftopl.web: 69
    [Fact]
    public void ALeftBoundaryProgramOutsideTheTableIsRemoved()
    {
        var builder = new TfmBuilder().Characters("a");
        builder.Step(255, 0, 1, 0);
        TexFontMetrics font = Repaired(builder.Build(), "left boundary");
        Assert.Equal("a", Describe(font.Shape("a"u8)));
    }

    // tftopl.web: 70
    [Fact]
    public void ASkipPastTheEndStops()
    {
        var builder = new TfmBuilder().Characters("ab");
        builder.Label('a').Ligature('a', 0, 'b', skip: 9);
        TexFontMetrics font = Repaired(builder.Build(), "skips too far");
        Assert.Equal("b", Describe(font.Shape("aa"u8)));
        Assert.Contains("(STOP)", font.ToPropertyList(), StringComparison.Ordinal);
    }

    // tftopl.web: 74
    [Fact]
    public void AStopCommandPastTheTableIsReported()
    {
        var builder = new TfmBuilder().Characters("a");
        builder.Label('a').Ligature('a', 0, 'a').Step(200, 0, 9, 9);
        Repaired(builder.Build(), "stop command");
    }

    // tftopl.web: 76, 77
    [Theory]
    [InlineData('q', 0, 'a', "names character")]
    [InlineData('b', 0, 'q', "produces character")]
    public void ALigatureOfMissingCharactersUsesTheFirst(char next, int op, char result, string problem)
    {
        var builder = new TfmBuilder().Characters("ab");
        builder.Label('a').Ligature(next, op, result, skip: 128);
        TexFontMetrics font = Repaired(builder.Build(), problem);
        Assert.Contains(next == 'q' ? "(LIG C a C a)" : "(LIG C b C a)", font.ToPropertyList(), StringComparison.Ordinal);
    }

    // tftopl.web: 76
    [Fact]
    public void AKernPastTheKernsIsZero()
    {
        var builder = new TfmBuilder().Characters("a");
        builder.Label('a').Step(128, 'a', 128, 5);
        TexFontMetrics font = Repaired(builder.Build(), "too large; the kern is zero");
        Assert.Equal("aa", Describe(font.Shape("aa"u8)));
        Assert.Contains("(KRN C a R 0.0)", font.ToPropertyList(), StringComparison.Ordinal);
    }

    // tftopl.web: 77
    [Theory]
    [InlineData(4)]
    [InlineData(8)]
    [InlineData(127)]
    public void ANonstandardCodeIsAPlainLigature(int op)
    {
        var builder = new TfmBuilder().Characters("ab");
        builder.Label('a').Ligature('a', op, 'b', skip: 128);
        TexFontMetrics font = Repaired(builder.Build(), "nonstandard code");
        Assert.Equal("b", Describe(font.Shape("aa"u8)));

        // TFtoPL changes it without calling the file bad.
        Assert.DoesNotContain("THE TFM FILE WAS BAD", font.ToPropertyList(), StringComparison.Ordinal);
    }

    public static TheoryData<string> Loops => new() { "swap", "itself", "three", "boundary" };

    // tftopl.web: 88, 89, 90, 91, 92, 93
    [Theory]
    [MemberData(nameof(Loops))]
    public void ALigatureLoopIsRefused(string kind)
    {
        var builder = new TfmBuilder();
        builder.Characters("wxyz");
        switch (kind)
        {
            case "swap": // tftopl.web section 88: (/LIG x y)(/LIG y x), each replacing the next character
                builder.Label('x').Ligature('x', 2, 'y').Ligature('y', 2, 'x', skip: 128);
                break;
            case "itself":
                builder.Label('x').Ligature('y', 3, 'x', skip: 128);
                break;
            case "three": // the longer example of section 88
                builder.Label('x').Ligature('z', 3, 'w').Ligature('w', 7, 'y', skip: 128);
                builder.Label('y').Ligature('w', 0, 'x', skip: 128);
                break;
            default:
                int left = builder.Program.Count;
                builder.Ligature('x', 2, 'y').Ligature('y', 2, 'x', skip: 128);
                builder.Step(255, 0, left >> 8, left & 255);
                break;
        }

        var error = Assert.Throws<CorruptDataException>(() => TexFontMetrics.Load(builder.Build()));
        Assert.Contains("Infinite ligature loop", error.Message, StringComparison.Ordinal);
    }

    // tftopl.web: 94
    [Fact]
    public void ALongChainOfPairsIsCheckedWithoutRecursion()
    {
        // 100 characters with a step for every next one, each pair's f needing the next pair's: 25,600 deep. Even characters
        // walk y up with /LIG, odd ones down, and LIG/ hands over to the next character at the end.
        const int Characters = 100;
        var builder = new TfmBuilder();
        for (int c = 0; c < 256; c++)
        {
            builder.Character(c);
        }

        for (int x = 0; x < Characters; x++)
        {
            builder.Label(x); // the restart instruction at index x
            int start = Characters + (256 * x);
            builder.Step(254, 0, start >> 8, start & 255);
        }

        for (int x = 0; x < Characters; x++)
        {
            for (int y = 0; y < 256; y++)
            {
                bool end = x % 2 == 0 ? y == 255 : y == 0;
                int skip = y == 255 ? 128 : 0;
                if (!end)
                {
                    builder.Ligature(y, 2, x % 2 == 0 ? y + 1 : y - 1, skip);
                }
                else if (x < Characters - 1)
                {
                    builder.Ligature(y, 1, x + 1, skip);
                }
                else
                {
                    builder.Kern(y, 1, skip);
                }
            }
        }

        Assert.NotNull(TexFontMetrics.Load(builder.Build()));
    }
}
