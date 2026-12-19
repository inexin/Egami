using System.Text;

using Egami.Formats.Extended.Sixel;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Extended.Tests.Sixel;

/// <summary>Writing Sixel: the layout, what reads back, options, indices and streaming.</summary>
public class SixelWriterTests
{
    private static EgamiContext Context => TestImages.Context;

    /// <summary>A color with whole-percent channels, one of 1,331.</summary>
    private static Rgba8 Step(int i)
    {
        static byte Level(int percent) => (byte)(((percent * 255) + 50) / 100);
        return new Rgba8(Level(i % 11 * 10), Level(i / 11 % 11 * 10), Level(i / 121 % 11 * 10), 255);
    }

    private static Raster<Rgba8> Picture(int width, int height, int colors, bool holes)
    {
        Raster<Rgba8> raster = Raster.Create<Rgba8>(width, height);
        Random random = new((width * 31) + height + colors);
        for (int y = 0; y < height; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                // Runs and single pixels both.
                row[x] = x % 40 < 20 ? Step((y / 3) % colors * 5) : Step(random.Next(colors) * 5);
                if (holes && random.Next(5) == 0)
                {
                    row[x] = default;
                }
            }
        }

        return raster;
    }

    private static byte[] Save(Raster raster, WriterOptions? options = null)
    {
        using MemoryStream output = new();
        raster.Save(output, SixelFormat.Info, options);
        return output.ToArray();
    }

    private static Raster<Rgba8> Load(byte[] file) => Raster.Load<Rgba8>(file, Context, new ReaderOptions { Recovery = RecoveryMode.Strict });

    [Fact]
    public void WritesTheLayout()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(6, 7);
        for (int y = 0; y < 7; y++)
        {
            for (int x = 0; x < 6; x++)
            {
                raster.Row(y)[x] = x < 5 ? new Rgba8(255, 0, 0, 255) : new Rgba8(0, 0, 255, 255);
            }
        }

        raster.Row(6)[5] = default;
        Assert.Equal("\u001bP0;1;0q\"1;1;6;7#0;2;100;0;0#1;2;0;0;100#0!5~$#1!5?~-#0!5@\u001b\\", Encoding.Latin1.GetString(Save(raster)));
        byte[] eight = Save(raster, new SixelWriterOptions { EightBitControls = true });
        Assert.Equal((0x90, 0x9C), (eight[0], eight[^1]));
        using Raster<Rgba8> back = Load(eight);
        TestImages.AssertEqual(raster, back);
    }

    public static TheoryData<int, int> Sizes
    {
        get
        {
            TheoryData<int, int> sizes = [];
            foreach (int width in (int[])[1, 5, 6, 7, 1001])
            {
                foreach (int height in (int[])[1, 5, 6, 7, 13])
                {
                    sizes.Add(width, height);
                }
            }

            return sizes;
        }
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void RoundTripsEveryPartialBand(int width, int height)
    {
        foreach (bool holes in (bool[])[false, true])
        {
            foreach (int colors in (int[])[2, 16, 255])
            {
                using Raster<Rgba8> raster = Picture(width, height, colors, holes);
                using Raster<Rgba8> back = Load(Save(raster));
                TestImages.AssertEqual(raster, back);
            }
        }
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(16, false)]
    [InlineData(256, false)]
    [InlineData(2, true)]
    [InlineData(16, true)]
    [InlineData(256, true)]
    public void ReadsBackTheQuantizedImage(int colors, bool holes)
    {
        using Raster<Rgba8> raster = TestImages.Colors(300, 97);
        if (!holes)
        {
            for (int y = 0; y < raster.Height; y++)
            {
                foreach (ref Rgba8 p in raster.Row(y))
                {
                    p.A = 255;
                }
            }
        }

        foreach (DitherMode dither in (DitherMode[])[DitherMode.FloydSteinberg, DitherMode.None, DitherMode.Ordered])
        {
            byte[] file = Save(raster, new SixelWriterOptions { Palette = new PaletteOptions { MaxColors = colors, Dither = dither } });
            using Raster<Rgba8> back = Load(file);
            HashSet<Rgba8> seen = [];
            for (int y = 0; y < raster.Height; y++)
            {
                for (int x = 0; x < raster.Width; x++)
                {
                    Rgba8 p = back.Row(y)[x];
                    Assert.Equal(raster.Row(y)[x].A < 128, p.A == 0);
                    if (p.A != 0)
                    {
                        seen.Add(p);
                    }
                }
            }

            Assert.InRange(seen.Count, 1, colors);

            // What was read is what Egami made: it writes and reads again unchanged.
            using Raster<Rgba8> again = Load(Save(back));
            TestImages.AssertEqual(back, again);
        }
    }

    [Fact]
    public void RoundsColorsToPercentSteps()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(256, 1);
        for (int x = 0; x < 256; x++)
        {
            raster.Row(0)[x] = new Rgb8((byte)x, (byte)x, (byte)x);
        }

        using Raster<Rgba8> back = Load(Save(raster));
        for (int x = 0; x < 256; x++)
        {
            Assert.InRange(back.Row(0)[x].R, x - 2, x + 2);
        }
    }

    [Fact]
    public void WritesTheSameBytesInParallel()
    {
        using Raster<Rgba8> raster = Picture(640, 481, 100, holes: true);
        byte[] one = Save(Raster.Load<Rgba8>(Save(raster), Context with { MaxParallelism = 1 }));
        byte[] many = Save(Raster.Load<Rgba8>(Save(raster), Context with { MaxParallelism = 8 }));
        Assert.Equal(one, many);
        Assert.Equal(Save(raster), one);
    }

    [Fact]
    public void KeepsTheAspectRatio()
    {
        using Raster<Rgba8> tall = Raster.Load<Rgba8>("\u001bPq~\u001b\\"u8.ToArray(), Context);
        Assert.Contains("\"2;1;1;6", Encoding.Latin1.GetString(Save(tall)), StringComparison.Ordinal);
        ((SixelDetails)tall.Metadata.FormatDetails!).PixelAspectRatio = 2.0 / 5;
        Assert.Contains("\"5;2;1;6", Encoding.Latin1.GetString(Save(tall)), StringComparison.Ordinal);
    }

    [Fact]
    public void WritesEveryFrame()
    {
        using Raster<Rgba8> two = Raster.Load<Rgba8>("\u001bPq#1~\u001b\\\u001bPq#2~\u001b\\"u8.ToArray(), Context);
        using Raster<Rgba8> back = Load(Save(two));
        Assert.Equal(2, back.Frames.Count);
        Assert.True(two.Frames[1].Row(0).SequenceEqual(back.Frames[1].Row(0)));
    }

    [Fact]
    public void StreamsTheSameBytes()
    {
        using Raster<Rgba8> raster = Picture(91, 50, 40, holes: true);
        byte[] saved = Save(raster);
        using MemoryStream png = new();
        raster.Save(png, "png");
        using MemoryStream transcoded = new();
        png.Position = 0;
        Raster.Transcode(png, transcoded, SixelFormat.Info, context: Context);
        Assert.Equal(saved, transcoded.ToArray());
        using MemoryStream written = new();
        SixelFormat.Info.Writer!.Write(raster, written, WriterOptions.Default);
        Assert.Equal(saved, written.ToArray());
    }

    [Fact]
    public async Task SavesAsynchronouslyTheSameBytes()
    {
        using Raster<Rgba8> raster = Picture(300, 400, 64, holes: false);
        using MemoryStream output = new();
        await raster.SaveAsync(output, SixelFormat.Info, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(Save(raster), output.ToArray());
    }

    [Fact]
    public void KeepsIndices()
    {
        byte[] indices = [3, 0, 1, 2, 3, 1];
        Palette palette = Palette.FromColors([new Rgba8(255, 0, 0, 255), new Rgba8(0, 255, 0, 255), default, new Rgba8(0, 0, 255, 255), new Rgba8(255, 255, 255, 255)], 2);
        using IndexedImage image = IndexedImage.Create(3, 2, palette, indices);
        using MemoryStream output = new();
        image.Save(output, SixelFormat.Info);
        output.Position = 0;
        using IndexedImage back = IndexedImage.Load(output, Context);
        Assert.Equal(indices, back.Indices.ToArray());
        Assert.Equal(palette.Colors, back.Palette.Colors);
    }
}
