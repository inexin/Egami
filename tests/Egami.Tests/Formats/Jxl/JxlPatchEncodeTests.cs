using Egami.Formats.Jxl;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jxl;

/// <summary>
/// Patches in lossless files of more than eight groups (256-pixel squares): a screenshot's repeated glyphs are coded once,
/// whatever its depth, alpha or frame count, and every sample comes back.
/// </summary>
public class JxlPatchEncodeTests
{
    // 4 × 3 groups.
    private const int Width = 1024, Height = 640;

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(8)]
    public void LargeScreenshotsAreSearched(int effort)
    {
        using Raster<Rgb8> screen = Screen(new Rgb8(250, 250, 250), new Rgb8(20, 30, 40), 5);
        AssertExactAndSmall(screen, effort);
    }

    [Fact]
    public void SixteenBitSamplesComeBack()
    {
        using Raster<Rgb16> screen = Screen(new Rgb16(64001, 64002, 64003), new Rgb16(5001, 7003, 9005), 5);
        AssertExactAndSmall(screen, 7);
    }

    [Fact]
    public void AlphaComesBack()
    {
        using Raster<Rgba8> screen = Screen(new Rgba8(250, 250, 250, 255), new Rgba8(20, 30, 40, 255), 5);
        for (int y = 100; y < 300; y++)
        {
            screen.Row(y)[200..600].Fill(new Rgba8(250, 250, 250, 128));
        }

        AssertExactAndSmall(screen, 7);
    }

    [Fact]
    public void EveryFrameOfAnAnimationIsSearched()
    {
        using Raster<Rgb8> screen = Screen(new Rgb8(250, 250, 250), new Rgb8(20, 30, 40), 5);
        using Raster<Rgb8> second = Screen(new Rgb8(250, 250, 250), new Rgb8(20, 30, 40), 6);
        screen.Frames.Add(second.Frames[0]);
        using MemoryStream file = new(), smaller = new();
        screen.Save(file, JxlFormat.Info, new JxlWriterOptions { Lossless = true, Effort = 4 });
        screen.Save(smaller, JxlFormat.Info, new JxlWriterOptions { Lossless = true, Effort = 5 });
        Assert.True(smaller.Length < file.Length * 0.4, $"effort 5 {smaller.Length} bytes, effort 4 {file.Length}");
        using Raster<Rgb8> back = Raster.Load<Rgb8>(smaller.ToArray());
        Assert.Equal(2, back.FrameCount);
        for (int i = 0; i < 2; i++)
        {
            for (int y = 0; y < screen.Height; y++)
            {
                Assert.True(screen.Frames[i].Row(y).SequenceEqual(back.Frames[i].Row(y)), $"Frame {i}, row {y} differs.");
            }
        }
    }

    [Fact]
    public void PhotosAreLeftAsTheyAre()
    {
        // Noise over a gradient has no flat blocks: the search ends after its first pass and the planes stay.
        Random random = new(3);
        List<JxlChannel> channels = [.. Enumerable.Range(0, 3).Select(c => new JxlChannel(Width, Height, 0, 0,
            [.. Enumerable.Range(0, Width * Height).Select(i => Math.Min(255, (i % Width / 8) + random.Next(64) + (c * 20)))]))];
        int[][] before = [.. channels.Select(c => (int[])c.Data.Clone())];
        JxlEncodeInput input = new() { Width = Width, Height = Height, Color = [.. channels.Select(c => c.Data)] };

        Assert.True(JxlLosslessPatches.Apply(input, 7));
        Assert.Null(JxlLosslessPatches.Find(channels, input, 7, Width, Height, []));
        for (int c = 0; c < 3; c++)
        {
            Assert.Equal(before[c], channels[c].Data);
        }
    }

    private static void AssertExactAndSmall<TPixel>(Raster<TPixel> screen, int effort)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using MemoryStream plain = new(), file = new();
        screen.Save(plain, JxlFormat.Info, new JxlWriterOptions { Lossless = true, Effort = 4 });
        screen.Save(file, JxlFormat.Info, new JxlWriterOptions { Lossless = true, Effort = effort });

        // Effort 4 searches for no patches; storing the glyphs once is what takes the file below 40% (without patches it stays above 60%).
        Assert.True(file.Length < plain.Length * 0.4, $"effort {effort} {file.Length} bytes, effort 4 {plain.Length}");
        using Raster<TPixel> back = Raster.Load<TPixel>(file.ToArray());
        for (int y = 0; y < screen.Height; y++)
        {
            Assert.True(screen.Row(y).SequenceEqual(back.Row(y)), $"Row {y} differs.");
        }
    }

    // Lines of text in eight 10 by 14 glyphs of random dots, which cost far more coded where they stand than stored once.
    private static Raster<TPixel> Screen<TPixel>(TPixel paper, TPixel ink, int seed)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> screen = Raster.Create<TPixel>(Width, Height);
        for (int y = 0; y < Height; y++)
        {
            screen.Row(y).Fill(paper);
        }

        Random shapes = new(5), text = new(seed);
        bool[][] glyphs = [.. Enumerable.Range(0, 8).Select(_ => Enumerable.Range(0, 10 * 14).Select(_ => shapes.Next(2) == 0).ToArray())];
        for (int line = 0; line < 20; line++)
        {
            for (int col = 0; col < 70; col++)
            {
                bool[] glyph = glyphs[text.Next(glyphs.Length)];
                for (int i = 0; i < glyph.Length; i++)
                {
                    if (glyph[i])
                    {
                        screen.Row(8 + (line * 30) + (i / 10))[2 + (col * 14) + (i % 10)] = ink;
                    }
                }
            }
        }

        return screen;
    }
}
