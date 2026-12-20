using System.Text;

using Egami.Cli.Host;
using Egami.Formats;
using Egami.Formats.Extended;
using Egami.Formats.Extended.Sixel;
using Egami.Pixels;

namespace Egami.Cli.Tests;

/// <summary><c>egami show</c> against a fake terminal: what it asks, how it sizes, and the bytes it draws.</summary>
public sealed class ShowCommandTests : IDisposable
{
    private static readonly Rgba8 Red = new(255, 0, 0, 255), Green = new(0, 255, 0, 255), Blue = new(0, 0, 255, 255), White = new(255, 255, 255, 255);

    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void DrawsSixelWhereTheTerminalSaysItCan()
    {
        Halves("halves.png", 40, 20);
        FakeTerminal terminal = Use(FakeTerminal.SixelReply());

        ToolRun run = _tool.Run("show", "halves.png");

        Assert.Equal(0, run.Code);
        Assert.Equal("\x1b[16t\x1b[14t\x1b[18t\x1b]11;?\x1b\\\x1b[c", terminal.Sent.ToString());
        Assert.StartsWith("halves.png\n\x1bP", Latin(run.Bytes), StringComparison.Ordinal);
        Assert.EndsWith("\x1b\\\n", Latin(run.Bytes), StringComparison.Ordinal);
        using Raster<Rgba8> drawn = Decode(run.Bytes);
        Assert.Equal((40, 20), (drawn.Width, drawn.Height));
        Assert.Equal(Red, drawn.Row(10)[5]);
        Assert.Equal(Blue, drawn.Row(10)[35]);
    }

    [Theory]
    [InlineData(null)] // No reply: the wait ends.
    [InlineData("\x1b[?62;6c")] // No attribute 4.
    public void FallsBackToHalfBlocks(string? reply)
    {
        Halves("halves.png", 4, 2);
        Use(reply);

        ToolRun run = _tool.Run("show", "halves.png");

        Assert.Equal(0, run.Code);
        string text = Encoding.UTF8.GetString(run.Bytes);
        Assert.DoesNotContain("\x1bP", text, StringComparison.Ordinal);
        Assert.Equal("halves.png\n\x1b[48;2;255;0;0m\x1b[38;2;255;0;0m▀▀\x1b[48;2;0;0;255m\x1b[38;2;0;0;255m▀▀\x1b[0m\n", text);
    }

    [Fact]
    public void HalfBlocksHaveTheColorsOfTheirPixels()
    {
        // Red over blue; green over nothing; white, the third row, over nothing.
        using (Raster<Rgba8> picture = Raster.Create<Rgba8>(2, 3))
        {
            picture.Row(0)[0] = Red;
            picture.Row(0)[1] = Green;
            picture.Row(1)[0] = Blue;
            picture.Row(2)[0] = White;
            picture.Row(2)[1] = White;
            picture.Save(_tool.PathOf("p.png"));
        }

        Use(null);
        ToolRun run = _tool.Run("show", "p.png", "--protocol", "blocks");

        Assert.Equal(0, run.Code);
        Assert.Equal(
            "p.png\n\x1b[48;2;0;0;255m\x1b[38;2;255;0;0m▀\x1b[49m\x1b[38;2;0;255;0m▀\x1b[0m\n\x1b[38;2;255;255;255m▀▀\x1b[0m\n",
            Encoding.UTF8.GetString(run.Bytes));
    }

    [Theory]
    [InlineData(10, 20, "--width", "20", 200, 200, 20, 10)]
    [InlineData(10, 30, "--width", "20", 200, 200, 20, 7)] // Tall cells: fewer half blocks down.
    [InlineData(10, 20, "--height", "5", 100, 100, 10, 5)]
    public void FitsTheCellsAsked(int cellWidth, int cellHeight, string option, string cells, int pixelsWide, int pixelsHigh, int columns, int lines)
    {
        Halves("square.png", 100, 100);
        Use(FakeTerminal.SixelReply(cellWidth, cellHeight));

        using (Raster<Rgba8> sixel = Decode(_tool.Run("show", "square.png", option, cells).Bytes))
        {
            Assert.Equal((pixelsWide, pixelsHigh), (sixel.Width, sixel.Height));
        }

        string[] blocks = Lines(_tool.Run("show", "square.png", option, cells, "--protocol", "blocks").Bytes);
        Assert.Equal(lines, blocks.Length);
        Assert.All(blocks, line => Assert.Equal(columns, line.Count(c => c == '▀')));
    }

    [Fact]
    public void ShrinksToTheWindow()
    {
        Halves("wide.png", 1000, 500);
        FakeTerminal terminal = Use(null);
        terminal.Size = (40, 12);

        string[] lines = Lines(_tool.Run("show", "wide.png").Bytes);

        Assert.Equal(10, lines.Length);
        Assert.All(lines, line => Assert.Equal(40, line.Count(c => c == '▀')));
    }

    [Fact]
    public void TakesTheCellSizeFromTheWindowInPixels()
    {
        TerminalReport report = TerminalReport.Parse("[4;480;720t[8;24;80t[?64;4c", null, out bool complete);

        Assert.True(complete);
        Assert.Equal(new TerminalReport(true, 9, 20, 80, 24, null), report);
        Assert.Equal(TerminalReport.Silent, TerminalReport.Parse("typed[", null, out complete));
        Assert.False(complete);
    }

    [Theory]
    [InlineData("]11;rgb:0c0c/0c0c/0c0c\u001b\\", 0x0C0C0C)]
    [InlineData("]11;rgb:ff/80/00\a", 0xFF8000)]
    [InlineData("]11;rgb:f/0/0\a", 0xFF0000)]
    [InlineData("]11;rgb:ff/80\a", null)]
    [InlineData("]11;?", null)]
    public void ReadsTheBackgroundColor(string reply, int? color)
    {
        TerminalReport report = TerminalReport.Parse(reply + "[?62;4c", null, out bool complete);

        Assert.True(complete);
        Assert.True(report.Sixel);
        Assert.Equal(color, report.Background);
    }

    [Theory]
    [InlineData(null, 128, 0, 0)] // No answer: over black.
    [InlineData("\x1b]11;rgb:0000/0000/ffff\x1b\\", 128, 0, 127)]
    public void BlendsSoftPixelsOntoTheBackground(string? background, int red, int green, int blue)
    {
        using (Raster<Rgba8> picture = Raster.Create<Rgba8>(4, 2))
        {
            for (int y = 0; y < 2; y++)
            {
                picture.Row(y)[0] = new Rgba8(255, 0, 0, 128);
                picture.Row(y)[1] = new Rgba8(255, 0, 0, 0);
                picture.Row(y)[2] = Green;
                picture.Row(y)[3] = new Rgba8(255, 0, 0, 1); // Too faint to differ from the background: not drawn.
            }

            picture.Save(_tool.PathOf("soft.png"));
        }

        Use(background + "\x1b[?62;4c");

        using Raster<Rgba8> drawn = Decode(_tool.Run("show", "soft.png").Bytes);
        string blocks = Encoding.UTF8.GetString(_tool.Run("show", "soft.png", "--protocol", "blocks").Bytes);

        // Sixel's colors are whole percents.
        Assert.InRange(drawn.Row(0)[0].R, red - 2, red + 2);
        Assert.InRange(drawn.Row(0)[0].G, green, green + 2);
        Assert.InRange(drawn.Row(0)[0].B, Math.Max(0, blue - 2), blue + 2);
        Assert.Equal(0, drawn.Row(0)[1].A);
        Assert.Equal(0, drawn.Row(0)[3].A);
        Assert.Contains(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"38;2;{red};{green};{blue}m▀"), blocks, StringComparison.Ordinal);
        Assert.Contains("\u001b[49m ", blocks, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(20, 20)] // Fewer pixels than 40: a half block a pixel.
    [InlineData(160, 40)] // As on a Sixel screen it would be 16 columns: 40 at least.
    [InlineData(600, 60)] // As on a Sixel screen.
    public void SizesSmallPicturesInHalfBlocks(int pixels, int columns)
    {
        Halves("p.png", pixels, 20);
        Use(null);

        string[] lines = Lines(_tool.Run("show", "p.png").Bytes);

        Assert.All(lines, line => Assert.Equal(columns, line.Count(c => c == '▀')));
    }

    [Fact]
    public void KeepsTheShapeOnTheFontsOwnCell()
    {
        Halves("square.png", 90, 90);
        Use(FakeTerminal.SixelReply());

        using Raster<Rgba8> drawn = Decode(_tool.Run("show", "square.png", "--font-cell", "9x19").Bytes);

        // 90 screen pixels each way are 100 by 95 on the terminal's 10 x 20 cells.
        Assert.Equal((100, 95), (drawn.Width, drawn.Height));
    }

    [Fact]
    public void UprightsTheOrientation()
    {
        _tool.Copy("metadata/synthetic/phone-orientation6.jpg", "turned.jpg");
        RasterInfo stored = Raster.Probe(_tool.PathOf("turned.jpg"));
        Use(null);

        ToolRun run = _tool.Run("show", "turned.jpg", "--protocol", "sixel", "--width", "20", "--height", "20");

        Assert.Empty(run.Error);
        using Raster<Rgba8> drawn = Decode(run.Bytes);
        Assert.Equal(stored.Width > stored.Height, drawn.Height > drawn.Width);
    }

    [Theory]
    [InlineData(0, 255, 0, 0)]
    [InlineData(2, 0, 0, 255)]
    public void ShowsTheFrameAsked(int frame, int red, int green, int blue)
    {
        Animation("three.gif", loops: 0);
        Use(FakeTerminal.SixelReply());

        using Raster<Rgba8> drawn = Decode(_tool.Run("show", "three.gif", "--frame", frame.ToString(System.Globalization.CultureInfo.InvariantCulture)).Bytes);

        Assert.Equal(new Rgba8((byte)red, (byte)green, (byte)blue, 255), drawn.Row(0)[0]);
    }

    [Fact]
    public void RefusesAFrameThatIsNotThere()
    {
        Animation("three.gif", loops: 0);

        ToolRun run = _tool.Run("show", "three.gif", "--frame", "3");

        Assert.Equal(1, run.Code);
        Assert.Contains("no frame 3", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Bytes);
    }

    [Fact]
    public void PlaysTheLoopsTheFileSays()
    {
        Animation("three.gif", loops: 2);
        Use(FakeTerminal.SixelReply());

        ToolRun run = _tool.Run("show", "three.gif", "--play");

        string drawn = Latin(run.Bytes);
        Assert.Equal(0, run.Code);
        Assert.Contains("\x1b[?25l\n\x1b[1A\r\u001b7", drawn, StringComparison.Ordinal);
        Assert.Equal(6, Count(drawn, "\x1bP"));
        Assert.EndsWith("\u001b8\x1b[1B\r\x1b[0m\x1b[?25h", drawn, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(40, 0)]
    [InlineData(0, 40)]
    public void PlaysForeverUntilAKeyOrCtrlC(int key, int interrupt)
    {
        Animation("three.gif", loops: 0);
        FakeTerminal terminal = Use(null);
        terminal.KeyAfter = key;
        terminal.InterruptAfter = interrupt;

        ToolRun run = _tool.Run("show", "three.gif", "--play");

        Assert.Equal(0, run.Code);
        Assert.EndsWith("\x1b[?25h", Encoding.UTF8.GetString(run.Bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void PlaysOnceWhereNoKeyCanBeRead()
    {
        Animation("three.gif", loops: 0);
        Use(null).CanRead = false;

        ToolRun run = _tool.Run("show", "three.gif", "--play");

        // Three frames drawn from the saved place, and a last return to it.
        Assert.Equal(4, Count(Encoding.UTF8.GetString(run.Bytes), "\u001b8\x1b["));
    }

    [Fact]
    public void AsksNothingWhenRedirected()
    {
        Halves("halves.png", 4, 2);
        Animation("three.gif", loops: 0);

        Assert.Contains('▀', Encoding.UTF8.GetString(_tool.Run("show", "halves.png").Bytes));
        using (Raster<Rgba8> drawn = Decode(_tool.Run("show", "halves.png", "--protocol", "sixel").Bytes))
        {
            Assert.Equal((4, 2), (drawn.Width, drawn.Height));
        }

        // One picture to a file or a pipe is a Sixel file of its own: no name above it.
        byte[] file = _tool.Run("show", "halves.png", "--protocol", "sixel").Bytes;
        Assert.StartsWith("\x1bP", Latin(file), StringComparison.Ordinal);
        Assert.StartsWith("halves.png\n", Latin(_tool.Run("show", "halves.png", "three.gif", "--protocol", "sixel").Bytes), StringComparison.Ordinal);

        ToolRun played = _tool.Run("show", "three.gif", "--play");
        Assert.Contains("--play needs a terminal", played.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("\x1b[?25l", Encoding.UTF8.GetString(played.Bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void UsesTheConsolesColorsWhereEscapesArePrinted()
    {
        Halves("halves.png", 4, 2);
        FakeTerminal terminal = Use(FakeTerminal.SixelReply());
        terminal.Ansi = false;

        ToolRun run = _tool.Run("show", "halves.png");

        Assert.Equal(0, run.Code);
        Assert.Empty(run.Bytes);
        Assert.Empty(terminal.Sent.ToString());
        Assert.Equal(
            [("halves.png\n", null, null), ("▀▀", ConsoleColor.Red, ConsoleColor.Red), ("▀▀", ConsoleColor.Blue, ConsoleColor.Blue), ("\n", null, null)],
            terminal.Runs.Select(r => (r.Text, r.Foreground, r.Background)).Select(r => r.Text == "▀▀" ? (r.Text, Primary(r.Foreground), Primary(r.Background)) : r));
        Assert.Equal(2, _tool.Run("show", "halves.png", "--protocol", "sixel").Code);
    }

    [Fact]
    public void ReadsStandardInput()
    {
        Halves("halves.png", 4, 2);

        ToolRun run = _tool.Run(["show", "-"], File.ReadAllBytes(_tool.PathOf("halves.png")));

        Assert.Equal(0, run.Code);
        Assert.Contains('▀', Encoding.UTF8.GetString(run.Bytes));
    }

    [Fact]
    public void CarriesOnPastABadFile()
    {
        Halves("good.png", 4, 2);
        File.WriteAllText(_tool.PathOf("bad.png"), "not a picture");

        ToolRun run = _tool.Run("show", "bad.png", "good.png");

        Assert.Equal(1, run.Code);
        Assert.Contains("bad.png", run.Error, StringComparison.Ordinal);
        Assert.StartsWith("good.png\n", Encoding.UTF8.GetString(run.Bytes), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--protocol", "kitty")]
    [InlineData("--width", "0")]
    [InlineData("--frame", "-1")]
    [InlineData("--play", "--frame=1")]
    [InlineData("--font-cell", "9")]
    [InlineData("--font-cell", "1x19")]
    public void RefusesBadOptions(string option, string value)
    {
        Halves("halves.png", 4, 2);

        ToolRun run = _tool.Run("show", "halves.png", option, value);

        Assert.Equal(2, run.Code);
        Assert.Empty(run.Bytes);
        Assert.DoesNotContain('\x1b', run.Error);
    }

    [Fact]
    public void RefusesAMissingFile()
    {
        ToolRun run = _tool.Run("show", "nothing.png");

        Assert.Equal(1, run.Code);
        Assert.Contains("nothing.png", run.Error, StringComparison.Ordinal);
        Assert.Empty(run.Bytes);
    }

    private FakeTerminal Use(string? reply)
    {
        FakeTerminal terminal = new() { Reply = reply };
        _tool.Terminal = terminal;
        return terminal;
    }

    /// <summary>A picture red on its left half and blue on its right.</summary>
    private void Halves(string name, int width, int height)
    {
        using Raster<Rgba8> picture = Raster.Create<Rgba8>(width, height);
        for (int y = 0; y < height; y++)
        {
            picture.Row(y)[..(width / 2)].Fill(Red);
            picture.Row(y)[(width / 2)..].Fill(Blue);
        }

        picture.Save(_tool.PathOf(name));
    }

    /// <summary>A GIF of three frames, red, green and blue, ten milliseconds each.</summary>
    private void Animation(string name, int loops)
    {
        using Raster<Rgba8> animation = Raster.Create<Rgba8>(8, 4);
        foreach (Rgba8 color in (Rgba8[])[Green, Blue])
        {
            using Raster<Rgba8> still = Raster.Create<Rgba8>(8, 4, color);
            animation.Frames.Add(still.Frames[0]);
        }

        for (int y = 0; y < 4; y++)
        {
            animation.Row(y).Fill(Red);
        }

        foreach (Frame<Rgba8> frame in animation.Frames)
        {
            frame.Metadata.Delay = TimeSpan.FromMilliseconds(10);
        }

        animation.Metadata.LoopCount = loops;
        animation.Save(_tool.PathOf(name));
    }

    // The name line above a picture keeps detection from seeing the Sixel, so the format is named.
    private static Raster<Rgba8> Decode(byte[] drawn) => Raster.Load<Rgba8>(drawn, SixelFormat.Info, EgamiContext.Default);

    private static string Latin(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    // The lines below the name.
    private static string[] Lines(byte[] drawn) => Encoding.UTF8.GetString(drawn).Split('\n', StringSplitOptions.RemoveEmptyEntries)[1..];

    private static int Count(string text, string part) => (text.Length - text.Replace(part, string.Empty, StringComparison.Ordinal).Length) / part.Length;

    // The dithering may take either of a color's two console shades.
    private static ConsoleColor? Primary(ConsoleColor? color) => color switch
    {
        ConsoleColor.DarkRed => ConsoleColor.Red,
        ConsoleColor.DarkBlue => ConsoleColor.Blue,
        _ => color,
    };
}
