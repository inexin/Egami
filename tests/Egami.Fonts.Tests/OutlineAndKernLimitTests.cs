using Egami.Fonts.Parsing;
using Egami.Fonts.Shaping;

namespace Egami.Fonts.Tests;

/// <summary>Large outlines and kern tables with lengths past their end.</summary>
public class OutlineAndKernLimitTests
{
    [Fact]
    public void BoundsOfAnOutlineWithManyCurvesUseAFixedStack()
    {
        var recorder = new OutlineRecorder();
        for (int i = 0; i < 200_000; i++)
        {
            recorder.CubicTo(0, 100, 100, 100, 100, 0);
        }

        GlyphExtents bounds = default;
        var thread = new Thread(() => bounds = recorder.ComputeBounds(), 256 * 1024);
        thread.Start();
        thread.Join();

        Assert.Equal(new GlyphExtents(0, 0, 100, 75), bounds);
    }

    [Fact]
    public void AnAppleKernSubtableLongerThanTheTableEndsTheList()
    {
        byte[] kern = new Be().U32(0x00010000).U32(2).U32(0x7FFFFFFF).U32(0).ToArray();

        Assert.True(new KernTable(kern).HasData);
    }
}
