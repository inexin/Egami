using Egami.Fonts.Hinting;
using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;

namespace Egami.Fonts.Tests;

/// <summary>What one composite glyph may expand to, and what its programs may run.</summary>
public class CompositeLimitTests
{
    private static readonly FontLoadOptions s_strict = new() { Strict = true };

    [Fact]
    public void ACompositeExpandsToABoundedNumberOfComponents()
    {
        // Three levels of 100 components each: a million, none with a point.
        Typeface face = Typeface.FromMemory(Nested(), 0, s_strict);

        Assert.Throws<CorruptDataException>(() => face.GetGlyphOutline(1, new TextSink()));
    }

    [Fact]
    public void AHintedCompositeExpandsToABoundedNumberOfComponents()
    {
        Typeface face = Typeface.FromMemory(Nested(("prep", [0x00])), 0, s_strict);

        Assert.Null(face.GetHintedGlyph(1, 16, TrueTypeTarget.Gdi));
    }

    [Fact]
    public void AVariedCompositeExpandsToABoundedNumberOfComponents()
    {
        Typeface face = Typeface.FromMemory(Nested(("fvar", Fvar()), ("gvar", Gvar(5))), 0, s_strict)
            .WithVariations(new FontVariation(new FontTag("wght"), 700));

        Assert.Throws<CorruptDataException>(() => face.GetGlyphOutline(1, new TextSink()));
    }

    [Fact]
    public void ACompositeHoldsABoundedNumberOfContours()
    {
        var empty = new Be().U16(32767).U16(0).U16(0).U16(0).U16(0).Zeros(2 * 32767).U16(0).U8(0x31);
        Typeface face = Typeface.FromMemory(MadeFonts.TrueType([[], MadeFonts.Composite([.. Enumerable.Repeat(2, 100)]), empty.ToArray()]), 0, s_strict);

        Assert.Throws<CorruptDataException>(() => face.GetGlyphOutline(1, new TextSink()));
    }

    [Fact]
    public void LentMetricsAreFollowedThroughOneComponentAtEachLevel()
    {
        const int UseMyMetrics = 0x0200;
        byte[][] glyphs =
        [
            [],
            .. Enumerable.Range(2, 3).Select(next => MadeFonts.Composite([.. Enumerable.Repeat(next, 100)], UseMyMetrics)),
            [],
        ];
        byte[] vhea = MadeFonts.Hhea(glyphs.Length);
        byte[] font = MadeFonts.TrueType(glyphs, ("vhea", vhea), ("vmtx", MadeFonts.Hmtx(glyphs.Length)));
        var shaping = new Font(Typeface.FromMemory(font), 100);
        var options = new ShapingOptions { Direction = TextDirection.TopToBottom };

        long before = GC.GetAllocatedBytesForCurrentThread();
        TextShaper.Shape("A", shaping, options);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(allocated, 0, 1_000_000);
    }

    [Fact]
    public void SkippedCodeCountsAgainstTheProgramBudget()
    {
        // 2,000 times over an IF that skips 10,000 bytes.
        byte[] prep = Be.Join(
            [0xB8, 0x07, 0xD0, 0xB0, 0x00, 0x58],
            [.. Enumerable.Repeat((byte)0x4D, 10_000)],
            [0x59, 0xB0, 0x01, 0x61, 0x20, 0xB8],
            new Be().U16(-10_012).ToArray(),
            [0x23, 0x78, 0x21]);
        var interpreter = new TrueTypeInterpreter(new HintingData { MaxStackElements = 64, Prep = prep }, InterpreterTarget.Monochrome);

        Assert.False(interpreter.SetSize(16, 0x10000));
    }

    [Fact]
    public void InterpolatingManyPointsCountsAgainstTheGlyphBudget()
    {
        var interpreter = new TrueTypeInterpreter(new HintingData { MaxStackElements = 64 }, InterpreterTarget.Monochrome);
        Assert.True(interpreter.SetSize(16, 0x10000));
        var zone = new Zone(4004, twilight: false) { ContourEnds = [3999], OutlineCount = 4000 };

        // IUP 6,000 times.
        byte[] program = [0xB8, 0x17, 0x70, 0x30, 0xB0, 0x01, 0x61, 0x20, 0xB8, 0xFF, 0xF7, 0x23, 0x78, 0x21];

        Assert.False(interpreter.RunGlyph(zone, program));
    }

    // Glyph 1 is 100 components of glyph 2, which is 100 of glyph 3, which is 100 of the empty glyph 4.
    private static byte[] Nested(params (string Tag, byte[] Data)[] extra)
        => MadeFonts.TrueType([[], .. Enumerable.Range(2, 3).Select(next => MadeFonts.Composite([.. Enumerable.Repeat(next, 100)])), []], extra);

    private static byte[] Fvar()
        => new Be().U16(1).U16(0).U16(16).U16(2).U16(1).U16(20).U16(0).U16(8).Tag("wght").U32(100 << 16).U32(400 << 16).U32(900 << 16).U16(0).U16(256).ToArray();

    // No glyph varies.
    private static byte[] Gvar(int glyphs)
    {
        int length = 20 + (2 * (glyphs + 1));
        return new Be().U16(1).U16(0).U16(1).U16(0).U32(length).U16(glyphs).U16(0).U32(length).Zeros(2 * (glyphs + 1)).ToArray();
    }
}
