using Egami.Formats.Webp;

namespace Egami.Tests.Formats.Webp;

/// <summary>The lossless encoder's shortest-path parse.</summary>
public class Vp8lCostParseTests
{
    [Fact]
    public void ChoosesCopiesHoweverLargeTheRunningCostHasGrown()
    {
        // Noise, then a tile repeated: the running cost after a large picture is what a large start gives a small one.
        const int Width = 64;
        uint[] pixels = new uint[Width * 64];
        Random random = new(1);
        uint[] tile = [.. Enumerable.Range(0, 64).Select(_ => 0xFF000000u | (uint)random.Next(1 << 24))];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = i < pixels.Length / 2 ? 0xFF000000u | (uint)random.Next(1 << 24) : tile[(i % 8) + (8 * (i / Width % 8))];
        }

        Vp8lBackwardRefs.Settings settings = Vp8lBackwardRefs.ForEffort(5);
        ulong[] plain = new ulong[pixels.Length], large = new ulong[pixels.Length];

        int first = Vp8lBackwardRefs.Build(pixels, Width, settings, 0, plain, out _);
        int second = Vp8lBackwardRefs.Build(pixels, Width, settings, 0, large, out _, costStart: 1 << 29);

        Assert.InRange(second, 1, first + (first / 50));
    }
}
