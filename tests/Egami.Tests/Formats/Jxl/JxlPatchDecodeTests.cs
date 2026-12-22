using Egami.Formats.Jxl;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jxl;

/// <summary>
/// Lossless frames whose patches are only added keep whole numbers: they decode to the samples the float path gives, and
/// the samples that were written.
/// </summary>
public class JxlPatchDecodeTests
{
    private const int Width = 768, Height = 512;

    [Fact]
    public void EightBitSamplesComeBack() => AssertExact(Screen(new Rgb8(250, 250, 250), new Rgb8(20, 30, 40)));

    [Fact]
    public void SixteenBitSamplesComeBack() => AssertExact(Screen(new Rgb16(64001, 64002, 64003), new Rgb16(5001, 7003, 9005)));

    [Fact]
    public void AlphaComesBack()
    {
        Raster<Rgba8> screen = Screen(new Rgba8(250, 250, 250, 255), new Rgba8(20, 30, 40, 255));
        for (int y = 100; y < 300; y++)
        {
            screen.Row(y)[200..600].Fill(new Rgba8(250, 250, 250, 128));
        }

        AssertExact(screen);
    }

    [Fact]
    public void AddedPatchesMatchTheFloatPath()
    {
        JxlImageHeader image = new();
        JxlFrameChannels source = Channels(16, 12, 1), frame = Channels(40, 30, 2);
        JxlPlanes reference = Floats(source), expected = Floats(frame);

        // Inside, over each edge, outside, and at the ends of the positions a damaged stream can name.
        JxlPatchBlending[] add = [new(JxlPatchBlendMode.Add, 0, false)];
        JxlPatch[] patches =
        [
            new(0, 2, 1, 7, 9, [.. new[] { (3, 4), (-3, 5), (5, -4), (36, 25), (40, 0), (0, -9), (int.MinValue, 0), (0, int.MinValue), (int.MaxValue, int.MaxValue) }
                .Select(p => new JxlPatchTarget(p.Item1, p.Item2, add))]),
        ];

        JxlFeatures.ApplyPatches(expected, patches, [new JxlReference(reference, true, 0, 0), null, null, null], image);
        JxlFrameChannels added = new(frame.Width, frame.Height, frame.Channels, 3, 3) { Patches = patches };
        Assert.True(JxlImageDecoder.TryAddPatches(added, [(new JxlFrameHeader(), source), null, null, null], image));

        for (int c = 0; c < 3; c++)
        {
            // The float path's sums round to these whole numbers.
            Assert.Equal(expected.Planes[c].Select(v => (int)MathF.Round(v * 255)), added.Channels[c].Data);
        }
    }

    [Theory]
    [InlineData((int)JxlPatchBlendMode.Replace)]
    [InlineData((int)JxlPatchBlendMode.Mul)]
    public void OtherBlendModesKeepTheFloatPath(int mode)
    {
        JxlFrameChannels source = Channels(16, 12, 1), frame = Channels(40, 30, 2);
        int[][] before = [.. frame.Channels.Select(c => (int[])c.Data.Clone())];

        // One patch that only adds comes first: nothing may change once any patch needs the float path.
        JxlPatch[] patches =
        [
            new(0, 0, 0, 4, 4, [new(1, 1, [new(JxlPatchBlendMode.Add, 0, false)])]),
            new(0, 0, 0, 4, 4, [new(9, 9, [new((JxlPatchBlendMode)mode, 0, false)])]),
        ];

        JxlFrameChannels patched = new(frame.Width, frame.Height, frame.Channels, 3, 3) { Patches = patches };
        Assert.False(JxlImageDecoder.TryAddPatches(patched, [(new JxlFrameHeader(), source), null, null, null], new JxlImageHeader()));
        Assert.Equal(before, patched.Channels.Select(c => c.Data));
    }

    private static JxlFrameChannels Channels(int width, int height, int seed)
    {
        Random random = new(seed);
        List<JxlChannel> channels = [.. Enumerable.Range(0, 3).Select(_ => new JxlChannel(width, height, 0, 0,
            [.. Enumerable.Range(0, width * height).Select(_ => random.Next(-128, 128))]))];
        return new(width, height, channels, 3, 3);
    }

    private static JxlPlanes Floats(JxlFrameChannels frame) =>
        new(frame.Width, frame.Height, [.. frame.Channels.Select(c => c.Data.Select(v => v / 255f).ToArray())]);

    private static void AssertExact<TPixel>(Raster<TPixel> screen)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        using (screen)
        {
            using MemoryStream plain = new(), file = new();
            screen.Save(plain, JxlFormat.Info, new JxlWriterOptions { Lossless = true, Effort = 4 });
            screen.Save(file, JxlFormat.Info, new JxlWriterOptions { Lossless = true, Effort = 7 });

            // Below 40% of effort 4 only with the glyphs stored once, as patches.
            Assert.True(file.Length < plain.Length * 0.4, $"effort 7 {file.Length} bytes, effort 4 {plain.Length}");
            using Raster<TPixel> back = Raster.Load<TPixel>(file.ToArray());
            for (int y = 0; y < screen.Height; y++)
            {
                Assert.True(screen.Row(y).SequenceEqual(back.Row(y)), $"Row {y} differs.");
            }
        }
    }

    // Lines of text in eight 10 by 14 glyphs of random dots.
    private static Raster<TPixel> Screen<TPixel>(TPixel paper, TPixel ink)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Raster<TPixel> screen = Raster.Create<TPixel>(Width, Height);
        for (int y = 0; y < Height; y++)
        {
            screen.Row(y).Fill(paper);
        }

        Random random = new(5);
        bool[][] glyphs = [.. Enumerable.Range(0, 8).Select(_ => Enumerable.Range(0, 10 * 14).Select(_ => random.Next(2) == 0).ToArray())];
        for (int line = 0; line < 16; line++)
        {
            for (int col = 0; col < 52; col++)
            {
                bool[] glyph = glyphs[random.Next(glyphs.Length)];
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
