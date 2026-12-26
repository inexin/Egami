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
        uint[] colors = [.. Enumerable.Range(0, 16).Select(i => 0xFF000000u | (uint)(i * 0x0F1F2F))];
        uint[] tile = [.. Enumerable.Range(0, 64).Select(_ => colors[random.Next(colors.Length)])];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = i < pixels.Length / 2 ? colors[random.Next(colors.Length)] : tile[(i % 8) + (8 * (i / Width % 8))];
        }

        Vp8lBackwardRefs.Settings settings = Vp8lBackwardRefs.ForEffort(5);
        ulong[] plain = new ulong[pixels.Length], large = new ulong[pixels.Length];

        int first = Vp8lBackwardRefs.Build(pixels, Width, settings, 0, plain, out _);
        int second = Vp8lBackwardRefs.Build(pixels, Width, settings, 0, large, out _, costStart: 1 << 28);

        Assert.Equal(first, second);
    }
}
