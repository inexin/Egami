using System.Globalization;
using System.Text;

using Egami.Formats.Extended.Sixel;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Extended.Tests.Sixel;

/// <summary>Reading Sixel: each rule of the format, the options, indices and damaged input.</summary>
public class SixelReaderTests
{
    private static EgamiContext Context => TestImages.Context;

    public static TheoryData<string> CaseNames => [.. SixelCases.All.Select(c => c.Name)];

    private static byte[] Bytes(string text) => Encoding.Latin1.GetBytes(text);

    private static Raster<Rgba8> Load(string text, ReaderOptions? options = null) =>
        Raster.Load<Rgba8>(Bytes(text), SixelFormat.Info, Context, options);

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void ReadsEachRuleToItsPixels(string name)
    {
        SixelCases.Case c = SixelCases.All.Single(x => x.Name == name);
        using Raster<Rgba8> raster = Load(c.Input);
        Assert.Equal(c.Images.Length, raster.Frames.Count);
        for (int i = 0; i < c.Images.Length; i++)
        {
            string[] rows = c.Images[i].Rows.Split('/');
            Dictionary<char, Rgb8> colors = c.Images[i].Colors.Split(' ').ToDictionary(e => e[0], e =>
            {
                int v = int.Parse(e.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                return new Rgb8((byte)(v >> 16), (byte)(v >> 8), (byte)v);
            });
            Assert.Equal((rows[0].Length, rows.Length), (raster.Width, raster.Height));
            for (int y = 0; y < rows.Length; y++)
            {
                for (int x = 0; x < rows[0].Length; x++)
                {
                    Rgba8 actual = raster.Frames[i].Row(y)[x];
                    if (rows[y][x] == '.')
                    {
                        Assert.True(actual.A == 0, $"({x}, {y}): {actual}, want transparent");
                        continue;
                    }

                    Rgb8 want = colors[rows[y][x]];
                    int off = Math.Max(Math.Abs(actual.R - want.R), Math.Max(Math.Abs(actual.G - want.G), Math.Abs(actual.B - want.B)));
                    Assert.True(actual.A == 255 && off <= c.Tolerance, $"({x}, {y}) of image {i}: {actual}, want {want}");
                }
            }
        }

        Assert.Equal(c.Warns, raster.Metadata.Warnings.Count > 0);
        SixelDetails details = Assert.IsType<SixelDetails>(raster.Metadata.FormatDetails);
        Assert.Equal((double)c.Pad / c.Pan, details.PixelAspectRatio!.Value, 1e-9);

        RasterInfo info = Raster.Probe(Bytes(c.Input), SixelFormat.Info, Context);
        Assert.Equal((raster.Width, raster.Height, c.Images.Length), (info.Width, info.Height, info.FrameCount));
    }

    [Fact]
    public void ReportsTheAttributes()
    {
        using Raster<Rgba8> raster = Load("\u001bP9;1;7q\"3;2;4;8#2;2;0;100;0#300;2;100;0;0#2~#300~\u001b\\");
        SixelDetails details = Assert.IsType<SixelDetails>(raster.Metadata.FormatDetails);
        Assert.Equal((1, 7, 4, 8, 2), (details.BackgroundMode, details.GridSize, details.DeclaredWidth, details.DeclaredHeight, details.ColorRegistersUsed));
        Assert.Equal(2.0 / 3, details.PixelAspectRatio!.Value, 1e-9);
        Assert.Equal([new Rgb8(0, 255, 0), new Rgb8(255, 0, 0)], details.Palette.ToArray());
        SixelDetails copy = Assert.IsType<SixelDetails>(details.Copy());
        Assert.Equal(details.Palette.ToArray(), copy.Palette.ToArray());
    }

    [Fact]
    public void KeepsColorRegistersFromOneImageToTheNext()
    {
        using Raster<Rgba8> raster = Load("\u001bPq#20;2;0;0;100#20~\u001b\\\u001bPq#20~\u001b\\");
        Assert.Equal(new Rgba8(0, 0, 255, 255), raster.Frames[1].Row(0)[0]);
    }

    [Fact]
    public void PutsSmallerImagesAtTheTopLeftOfTheLargest()
    {
        using Raster<Rgba8> raster = Load("\u001bPq#2~\u001b\\\u001bPq#2~~-~\u001b\\");
        Assert.Equal((2, 12, 2), (raster.Width, raster.Height, raster.Frames.Count));
        Assert.Equal(255, raster.Frames[0].Row(0)[0].A);
        Assert.Equal(0, raster.Frames[0].Row(0)[1].A);
        Assert.Equal(0, raster.Frames[0].Row(6)[0].A);
    }

    [Fact]
    public void LoadsTheFramesAskedFor()
    {
        const string two = "\u001bPq#1;2;100;0;0#1~\u001b\\\u001bPq#2;2;0;100;0#2~\u001b\\";
        using Raster<Rgba8> last = Load(two, new ReaderOptions { Frames = 1.. });
        Assert.Single(last.Frames);
        Assert.Equal(new Rgba8(0, 255, 0, 255), last.Row(0)[0]);
    }

    [Fact]
    public void StretchesTallPixelsOnRequest()
    {
        const string text = "\u001bPq#1;2;100;0;0#2;2;0;100;0#1@$#2A\u001b\\";
        using Raster<Rgba8> raw = Load(text);
        using Raster<Rgba8> square = Load(text, new SixelReaderOptions { ApplyAspectRatio = true });
        Assert.Equal((raw.Width, raw.Height * 2), (square.Width, square.Height));
        for (int y = 0; y < square.Height; y++)
        {
            Assert.Equal(raw.Row(y / 2)[0], square.Row(y)[0]);
        }

        Assert.Equal(1.0, ((SixelDetails)square.Metadata.FormatDetails!).PixelAspectRatio);
        RasterInfo info = Raster.Probe(Bytes(text), SixelFormat.Info, Context, new SixelReaderOptions { ApplyAspectRatio = true });
        Assert.Equal(12, info.Height);
    }

    [Fact]
    public void FillsTheBackgroundWithTheColorAsked()
    {
        using Raster<Rgba8> filled = Load("\u001bPq#1~?~\u001b\\", new SixelReaderOptions { Background = new Rgba8(1, 2, 3, 255) });
        Assert.Equal(new Rgba8(1, 2, 3, 255), filled.Row(0)[1]);
        using Raster<Rgba8> clear = Load("\u001bP0;1q#1~?~\u001b\\", new SixelReaderOptions { Background = new Rgba8(1, 2, 3, 255) });
        Assert.Equal(default, clear.Row(0)[1]);
    }

    [Theory]
    [InlineData("\u001bPq~\u001b\\", true)]
    [InlineData("\u0090q~\u009c", true)]
    [InlineData("\u001bP0;1;0q~\u001b\\", true)]
    [InlineData("\r\n \u001b[?80h\u001b]0;a q title\u0007\u001b]2;t\u001b\\\u001b[10;5H\u001b7\u001b(B\u001bPq~\u001b\\", true)]
    [InlineData("\u001bP$qm\u001b\\\u001bPq~\u001b\\", true)]
    [InlineData("\u001bP$qm\u001b\\", false)]
    [InlineData("text \u001bPq~\u001b\\", false)]
    [InlineData("\u001bPr~\u001b\\", false)]
    [InlineData("\u001b[1m", false)]
    public void DetectsSixel(string text, bool sixel)
    {
        Assert.Equal(sixel, SixelFormat.Info.Matches(Bytes(text)));
    }

    [Fact]
    public void DetectsUpToFourKilobytesIn()
    {
        Assert.True(SixelFormat.Info.Matches(Bytes(new string(' ', 4096) + "\u001bPq~\u001b\\")));
        Assert.False(SixelFormat.Info.Matches(Bytes(new string(' ', 4097) + "\u001bPq~\u001b\\")));
        using Raster raster = Raster.Load(Bytes(new string('\n', 4000) + "\u001bPq~\u001b\\"), Context);
        Assert.Equal("Sixel", raster.Metadata.FormatName);
    }

    [Fact]
    public void SkipsTextAndOtherStringsBetweenImages()
    {
        using Raster<Rgba8> raster = Load("$ cat\r\n\u001b]0;\u001bPq~\u001b\\ plain \u001bP$qm\u001b\\\u001bPq#2~\u001b\\ done\u001b[0m");
        Assert.Equal(2, raster.Frames.Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no sixels here")]
    [InlineData("\u001bPq\u001b\\")]
    [InlineData("\u001bPq#1;2;1;1;1\u001b\\")]
    public void RejectsAFileWithoutPixels(string text)
    {
        Assert.Throws<CorruptDataException>(() => Load(text));
        Assert.Throws<CorruptDataException>(() => Raster.Probe(Bytes(text), SixelFormat.Info, Context));
    }

    [Fact]
    public void ReadsRasterAttributesAloneAsBackground()
    {
        using Raster<Rgba8> raster = Load("\u001bPq\"1;1;3;2\u001b\\");
        Assert.Equal((3, 2), (raster.Width, raster.Height));
        Assert.Equal(new Rgba8(0, 0, 0, 255), raster.Row(1)[2]);
    }

    [Fact]
    public void RefusesACutOffImageWhenStrict()
    {
        const string cut = "\u001bPq#1~~";
        Assert.Throws<CorruptDataException>(() => Load(cut, new ReaderOptions { Recovery = RecoveryMode.Strict }));
        using Raster<Rgba8> lenient = Load(cut);
        Assert.Equal("Sixel.CutOff", Assert.Single(lenient.Metadata.Warnings).Id);
        RasterMetadata metadata = Raster.ReadMetadata(new MemoryStream(Bytes(cut)), Context);
        Assert.Single(metadata.Warnings);
    }

    [Theory]
    [InlineData("\u001bPq#1!2000000000~\u001b\\")]
    [InlineData("\u001bPq#1!2000000000?\u001b\\")]
    [InlineData("\u001bPq#1!999999999999999999999~\u001b\\")]
    [InlineData("\u001bPq\"1;1;2000000000;2000000000#1~\u001b\\")]
    [InlineData("\u001bPq\"1;1;1;100000000#1~\u001b\\")]
    [InlineData("\u001bPq\"1;1;70000;1\u001b\\")]
    public void StopsAtTheLimits(string text)
    {
        LimitExceededException refused = Assert.Throws<LimitExceededException>(() => Load(text));
        Assert.StartsWith("Max", refused.LimitName, StringComparison.Ordinal);
        Assert.Throws<LimitExceededException>(() => Raster.Probe(Bytes(text), SixelFormat.Info, Context));
    }

    [Fact]
    public void StopsNewLinesAndRepeatedOverprintingAtTheLimits()
    {
        Assert.Throws<LimitExceededException>(() => Load("\u001bPq" + new string('-', 20000) + "~\u001b\\"));
        EgamiContext small = Context with { Limits = new SafetyLimits { MaxPixels = 100_000 } };
        string overprint = "\u001bPq#1" + string.Concat(Enumerable.Repeat("!60000~$", 20)) + "\u001b\\";
        Assert.Throws<LimitExceededException>(() => Raster.Load<Rgba8>(Bytes(overprint), SixelFormat.Info, small));
    }

    [Fact]
    public void ReadsSeventyThousandRegisters()
    {
        StringBuilder text = new("\u001bPq");
        for (int i = 0; i < 70000; i++)
        {
            text.Append(CultureInfo.InvariantCulture, $"#{i};2;{i % 101};0;0#{i}@");
        }

        text.Append("\u001b\\");
        EgamiContext wide = Context with { Limits = new SafetyLimits { MaxWidth = 100_000 } };
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(Bytes(text.ToString()), SixelFormat.Info, wide);
        Assert.Equal((70000, 6), (raster.Width, raster.Height));
        Assert.Equal((byte)(((69999 % 101 * 255) + 50) / 100), raster.Row(0)[69999].R);
        Assert.Equal(70000, ((SixelDetails)raster.Metadata.FormatDetails!).ColorRegistersUsed);
        Assert.Throws<NotSupportedException>(() => IndexedImage.Load(new MemoryStream(Bytes(text.ToString())), wide));
    }

    [Fact]
    public void SurvivesDamage()
    {
        byte[] file = Bytes("\u001bP0;1q\"1;1;20;12#0;2;0;0;0#1;2;100;50;0#300;1;120;50;100#1!5~#300@ACGO_$#0~-#1!12?~\u001b\\");
        Random random = new(7919);
        EgamiContext context = Context with { Limits = new SafetyLimits { MaxPixels = 1 << 20, MaxTotalBytes = 64 << 20 } };
        for (int i = 0; i < 3000; i++)
        {
            byte[] damaged = (byte[])file.Clone();
            for (int e = random.Next(8); e >= 0; e--)
            {
                damaged[random.Next(damaged.Length)] = i % 2 == 0 ? (byte)random.Next(256) : "0123456789;!\"#$-?~\u001b"u8[random.Next(19)];
            }

            if (i % 5 == 0)
            {
                Array.Resize(ref damaged, random.Next(damaged.Length));
            }

            foreach (RecoveryMode recovery in (RecoveryMode[])[RecoveryMode.Lenient, RecoveryMode.Strict])
            {
                ReaderOptions options = new() { Recovery = recovery };
                try
                {
                    RasterInfo info = Raster.Probe(damaged, SixelFormat.Info, context, options);
                    using Raster raster = Raster.Load(damaged, SixelFormat.Info, context, options);
                    Assert.Equal((info.Width, info.Height), (raster.Width, raster.Height));
                }
                catch (EgamiException)
                {
                }

                try
                {
                    using IndexedImage indexed = IndexedImage.Load(new MemoryStream(damaged), context, options);
                }
                catch (Exception e) when (e is EgamiException or NotSupportedException)
                {
                }
            }
        }
    }

    [Fact]
    public void LoadsIndicesAsTheRegisterNumbers()
    {
        using IndexedImage image = IndexedImage.Load(new MemoryStream(Bytes("\u001bPq#7;2;100;0;0#200;2;0;100;0#7~#200~\u001b\\")), Context);
        Assert.Equal((2, 6, 201), (image.Width, image.Height, image.Palette.Count));
        Assert.Equal([7, 200], image.Indices[..2].ToArray());
        Assert.Equal(new Rgba8(255, 0, 0, 255), image.Palette.Colors[7]);
    }

    [Theory]
    [InlineData("\u001bP0;1q#1;2;100;0;0#1~?~\u001b\\")]
    [InlineData("\u001bPq#1;2;100;0;0#1~?~\u001b\\")]
    [InlineData("\u001bPq#0;2;100;0;0#0~#1;2;0;100;0#1?~\u001b\\")]
    [InlineData("\u001bPq#1000;2;100;0;0#2000;2;0;100;0#1000~#2000@\u001b\\")]
    public void IndicesShowWhatLoadShows(string text)
    {
        using Raster<Rgba8> loaded = Load(text);
        using IndexedImage image = IndexedImage.Load(new MemoryStream(Bytes(text)), Context);
        using Raster<Rgba8> shown = image.ToRaster();
        TestImages.AssertEqual(loaded, shown);
    }

    [Fact]
    public void HasNoIndicesOnceAColorIsRedefined()
    {
        Assert.Throws<NotSupportedException>(() => IndexedImage.Load(new MemoryStream(Bytes("\u001bPq#1;2;100;0;0#1~#1;2;0;100;0~\u001b\\")), Context));
    }
}
