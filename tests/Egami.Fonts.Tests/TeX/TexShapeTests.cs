using Egami.Fonts.TeX;

using static Egami.Fonts.Tests.TeX.TexSamples;

namespace Egami.Fonts.Tests.TeX;

/// <summary>
/// The ligature and kern program. The expected lists are what TeX itself shows with <c>\showbox</c> for the same font.
/// </summary>
public class TexShapeTests
{
    private static string Shape(TfmBuilder font, string word, TexBoundaries boundaries = TexBoundaries.Both) =>
        Describe(TexFontMetrics.Load(font.Build()).Shape(System.Text.Encoding.ASCII.GetBytes(word), boundaries));

    // In AllKinds each first letter's ligature with y inserts z. The kerns tell which pairs the cursor visited afterwards:
    // z before y is 'z' * 16 = 1952, z before z is 2, y before y is 'y' * 16 = 1936, a letter x before z is x * 16 and before
    // itself 1.
    // tftopl.web: 13
    [Theory]
    [InlineData("Ay", "z")] // =:     A y -> z
    [InlineData("By", "z<1952>y")] // =:|    A y -> z y, cursor before z
    [InlineData("Cy", "C<1072>z")] // |=:    x y -> x z, cursor before x
    [InlineData("Dy", "D<1088>z<1952>y")] // |=:|   x y -> x z y, cursor before x
    [InlineData("Ey", "zy")] // =:|>   cursor past z
    [InlineData("Fy", "Fz")] // |=:>   cursor past x
    [InlineData("Gy", "Gz<1952>y")] // |=:|>  cursor past x
    [InlineData("Hy", "Hzy")] // |=:|>> cursor past z
    public void EachLigatureKindMovesTheCursorAsItSays(string word, string expected) =>
        Assert.Equal(expected, Shape(AllKinds(), word));

    [Theory]
    [InlineData("Ayy", "z<1952>y")]
    [InlineData("Eyy", "zy<1936>y")]
    [InlineData("ByAy", "z<1952>yz")]
    public void TheCursorGoesOnIntoTheRestOfTheWord(string word, string expected) =>
        Assert.Equal(expected, Shape(AllKinds(), word));

    [Fact]
    public void LigaturesTellWhichCodesTheyStandFor()
    {
        TexShapedRun run = TexFontMetrics.Load(Text().Build()).Shape("affiab"u8);
        Assert.Equal(["a:0+1", "b:1+3", "a:4+1", "b:5+1"], run.Characters.ToArray().Select(Write));
        Assert.Equal(-One / 10, run.Characters[2].Kern.Raw); // a before b

        run = TexFontMetrics.Load(AllKinds().Build()).Shape("DyAy"u8);
        Assert.Equal(["D:0+1", "z:1+0", "y:1+1", "z:2+2"], run.Characters.ToArray().Select(Write));

        static string Write(TexShapedCharacter c) => $"{(char)c.Code}:{c.InputStart}+{c.InputLength}";
    }

    // tftopl.web: 13, 69
    [Theory]
    [InlineData("a", "h")] // the ligature takes the right boundary's place
    [InlineData("ab", "ab<100>")] // a kern against the right boundary only at the end
    [InlineData("b", "b<100>")]
    [InlineData("c", "ch")] // |=: turns the boundary into a character
    [InlineData("d", "dh")] // |=:| keeps the boundary after it
    public void TheRightBoundaryActsLikeACharacter(string word, string expected) =>
        Assert.Equal(expected, Shape(Boundaries(), word));

    // tftopl.web: 13, 69
    [Theory]
    [InlineData("e", "<7>e")] // a kern before the first character
    [InlineData("f", "g")] // =: replaces the boundary and the first character
    [InlineData("g", "hg")] // =:| replaces the boundary only
    [InlineData("ee", "<7>ee")] // and only at the start
    public void TheLeftBoundaryHasItsOwnProgram(string word, string expected) =>
        Assert.Equal(expected, Shape(Boundaries(), word));

    [Fact]
    public void BoundariesCanBeLeftOut()
    {
        TfmBuilder font = Boundaries();
        Assert.Equal("h", Shape(font, "a", TexBoundaries.Right));
        Assert.Equal("a", Shape(font, "a", TexBoundaries.Left));
        Assert.Equal("b", Shape(font, "b", TexBoundaries.None));
        Assert.Equal("e", Shape(font, "e", TexBoundaries.Right));
        Assert.Equal("<7>e", Shape(font, "e", TexBoundaries.Left));
        Assert.Equal("f", Shape(font, "f", TexBoundaries.None));
    }

    [Fact]
    public void ABoundaryCharacterTheFontHasIsStillAnInputCharacter()
    {
        // g is the boundary and in the font: typed, it ligates as the boundary would.
        Assert.Equal("h", Shape(Boundaries('g'), "ag"));
        Assert.Equal((byte)'g', TexFontMetrics.Load(Boundaries('g').Build()).BoundaryCharacter);
    }

    [Fact]
    public void ABoundaryCharacterTheFontLacksNeverLigatesAsInput()
    {
        // '|' is not in the font: typed, it is missing, and a does not ligate with it.
        TexShapedRun run = TexFontMetrics.Load(Boundaries().Build()).Shape("a|"u8);
        Assert.Equal("a", Describe(run));
        Assert.Equal(1, run.MissingCount);
    }

    [Fact]
    public void AMissingCharacterSplitsTheRun()
    {
        // a has no right boundary before the missing x, and e starts anew with the left boundary.
        TexShapedRun run = TexFontMetrics.Load(Boundaries().Build()).Shape("axexb"u8);
        Assert.Equal("a<7>eb<100>", Describe(run));
        Assert.Equal(2, run.MissingCount);
        Assert.Equal([0, 2, 4], run.Characters.ToArray().Select(c => c.InputStart));
    }

    // tftopl.web: 13, 70
    [Fact]
    public void SkipStepsOverOtherPrograms()
    {
        var font = new TfmBuilder().Characters("abxy");
        font.Label('a').Ligature('a', 0, 'x', skip: 1);
        font.Label('b').Ligature('b', 0, 'y', skip: 128).Ligature('b', 0, 'x', skip: 128);
        Assert.Equal("x", Shape(font, "aa"));
        Assert.Equal("x", Shape(font, "ab")); // a's program skips b's
        Assert.Equal("y", Shape(font, "bb"));
    }

    // tftopl.web: 13, 67
    [Fact]
    public void ARestartReachesAProgramPastStep255()
    {
        var font = new TfmBuilder().Characters("ab");
        font.Label('a').Step(254, 0, 1, 44); // at 300
        for (int i = 1; i < 300; i++)
        {
            font.Ligature('a', 0, 'a', skip: 128);
        }

        font.Ligature('b', 0, 'a', skip: 128);
        Assert.Equal("a", Shape(font, "ab"));
        Assert.Equal("aa", Shape(font, "aa"));
    }

    // tftopl.web: 13, 74
    [Fact]
    public void AStopCommandEndsTheProgram()
    {
        var font = new TfmBuilder().Characters("ab");
        font.Label('a').Ligature('a', 0, 'b', skip: 0).Step(200, 'b', 0, 0).Ligature('b', 0, 'a', skip: 128);
        Assert.Equal("ab", Shape(font, "ab"));
        Assert.Equal("b", Shape(font, "aa"));
    }

    [Fact]
    public void TheFirstStepForAPairWins()
    {
        var font = new TfmBuilder().Characters("abc");
        font.Label('a').Ligature('a', 0, 'b').Ligature('a', 0, 'c', skip: 128);
        Assert.Equal("b", Shape(font, "aa"));
    }

    [Fact]
    public void LongRunsNeedNoMoreThanTheResult()
    {
        TexFontMetrics font = TexFontMetrics.Load(AllKinds().Build());
        byte[] word = [.. Enumerable.Repeat("Dy"u8.ToArray(), 500).SelectMany(w => w)];
        Assert.Equal(1500, font.Shape(word).Characters.Length);
        Assert.Equal(0, font.Shape([]).Characters.Length);
    }

    [Fact]
    public void AProgramThatDoublesWithoutLoopingIsGivenUp()
    {
        // Between a and b goes a character one above the higher of them: 2^19 characters from two, without a loop.
        const int Levels = 20;
        var font = new TfmBuilder();
        for (int c = 0; c <= Levels; c++)
        {
            font.Character(c);
        }

        // A restart step per character: the programs themselves start past step 255.
        for (int a = 0; a < Levels; a++)
        {
            font.Label(a);
            int start = Levels + (Levels * a);
            font.Step(254, 0, start >> 8, start & 255);
        }

        for (int a = 0; a < Levels; a++)
        {
            for (int b = 0; b < Levels; b++)
            {
                font.Ligature(b, 3, Math.Max(a, b) + 1, skip: b == Levels - 1 ? 128 : 0);
            }
        }

        TexFontMetrics loaded = TexFontMetrics.Load(font.Build());
        Assert.Throws<CorruptDataException>(() => loaded.Shape([0, 0]));
    }

    [Fact]
    [Trait("Category", "Allocation")]
    public void ShapeAllocatesOnlyItsResult()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        TexFontMetrics font = TexFontMetrics.Load(AllKinds().Build());

        // Short runs stay on the stack; long ones go through pooled arrays.
        foreach (int words in new[] { 1, 500 })
        {
            byte[] codes = [.. Enumerable.Repeat("Dy"u8.ToArray(), words).SelectMany(w => w)];
            int characters = font.Shape(codes).Characters.Length;
            long fewest = long.MaxValue;
            for (int i = 0; i < 20; i++)
            {
                long before = GC.GetAllocatedBytesForCurrentThread();
                font.Shape(codes);
                fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
            }

            // The run object (32 bytes) and its array of 16-byte characters (24 bytes of header).
            Assert.Equal(32 + 24 + (16L * characters), fewest);
        }
    }
}
