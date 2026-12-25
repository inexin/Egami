using System.Diagnostics;

using Egami.Fonts.Subsetting;

using static Egami.Fonts.Tests.SubsetTestFonts;

namespace Egami.Fonts.Tests;

/// <summary>The subsetter's buffer growth and coverage reading.</summary>
public sealed class SubsetBufferTests
{
    [Fact]
    public void ABufferPastAGigabyteGrowsToWhatAnArrayHolds()
    {
        Assert.Equal(Array.MaxLength, ByteWriter.GrownSize((1 << 30) + 8, (1 << 30) + 8, 2));
        Assert.Equal(64, ByteWriter.GrownSize(32, 32, 1));
        Assert.Equal(1000, ByteWriter.GrownSize(32, 32, 968));
        Assert.Throws<CorruptDataException>(() => ByteWriter.GrownSize(Array.MaxLength, Array.MaxLength, 1));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void OverlappingCoverageRangesAreReadInTime()
    {
        byte[] coverage = Join(U16(0), Ranges(20_000, 0, 0xFFFF));
        var glyphs = new GlyphRemap(Glyphs(4000).ToDictionary(g => g, g => g));
        var watch = Stopwatch.StartNew();
        Assert.Equal(4000, LayoutCommon.Covered(coverage, 2, glyphs).Count);
        Assert.True(watch.Elapsed.TotalSeconds < 1, $"{watch.Elapsed.TotalSeconds} s");
    }
}
