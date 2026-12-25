using Egami.Pixels;

namespace Egami.Cli.Tests;

/// <summary>What the pictures written hold: their size after a percentage, their transparency and where text lands.</summary>
public sealed class OutputPictureTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Theory]
    [InlineData(false, 100, 75, "resize", "in.jpg", "--size", "25%", "--strip", "-o", "out.jpg")]
    [InlineData(false, 100, 75, "run", "in.jpg", "resize", "25%", "+", "blur", "1", "+", "save", "out.jpg")]
    [InlineData(true, 75, 100, "resize", "in.jpg", "--size", "25%", "--auto-orient", "--strip", "-o", "out.jpg")]
    [InlineData(true, 30, 40, "thumbnail", "in.jpg", "--size", "10%", "--keep-metadata", "-o", "out.jpg")]
    public void APercentageIsOfTheStoredSize(bool turned, int width, int height, params string[] args)
    {
        using (Raster<Rgb8> image = Raster.Create(400, 300, new Rgb8(40, 90, 160)))
        {
            image.Save(_tool.PathOf("in.jpg"));
        }

        if (turned)
        {
            ToolRun set = _tool.Run("metadata", "set", "in.jpg", "--orientation", "rotate90", "--in-place");
            Assert.True(set.Code == 0, set.Error);
        }

        ToolRun run = _tool.Run(args);
        Assert.True(run.Code == 0, run.Error);

        Formats.RasterInfo info = Raster.Probe(_tool.PathOf("out.jpg"));
        Assert.Equal((width, height), (info.Width, info.Height));
    }

    [Theory]
    [InlineData("png")]
    [InlineData("gif")]
    public void AnIconsMaskedPixelsStayTransparent(string extension)
    {
        File.WriteAllBytes(_tool.PathOf("in.ico"), Icon());

        AssertFirstPixelClear("in.ico", $"out.{extension}");
    }

    [Theory]
    [InlineData("png")]
    [InlineData("bmp")]
    public void AGifsUncoveredCanvasStaysTransparent(string extension)
    {
        // A 4x4 canvas whose only frame is 2x2 at (2, 2).
        File.WriteAllBytes(_tool.PathOf("in.gif"), [
            .. "GIF89a"u8, 4, 0, 4, 0, 0x80, 0, 0, 200, 0, 0, 0, 200, 0,
            0x2C, 2, 0, 2, 0, 2, 0, 2, 0, 0, 2, 3, 0x44, 0x02, 0x05, 0, 0x3B]);
        using (Raster<Rgba8> source = Raster.Load<Rgba8>(_tool.PathOf("in.gif")))
        {
            Assert.Equal(0, source.Row(0)[0].A);
        }

        ToolRun run = _tool.Run("convert", "in.gif", "-o", $"out.{extension}");
        Assert.True(run.Code == 0, run.Error);
        using Raster<Rgba8> written = Raster.Load<Rgba8>(_tool.PathOf($"out.{extension}"));
        Assert.Equal(0, written.Row(0)[0].A);
    }

    [Theory]
    [InlineData(90, "bottom-right")]
    [InlineData(-90, "top-left")]
    [InlineData(45, "right")]
    public void TurnedTextStaysByItsAnchor(float degrees, string anchor)
    {
        using (Raster<Rgb8> image = Raster.Create(1000, 800, new Rgb8(0, 0, 0)))
        {
            image.Save(_tool.PathOf("in.png"));
        }

        ToolRun run = _tool.Run("text", "in.png", "A caption", "--color", "white", "--font-size", "40", "--anchor", anchor, "--rotate", degrees.ToString(System.Globalization.CultureInfo.InvariantCulture), "-o", "out.png");
        Assert.True(run.Code == 0, run.Error);

        using Raster<Rgb8> written = Raster.Load<Rgb8>(_tool.PathOf("out.png"));
        int left = 1000, top = 800, right = -1, bottom = -1;
        for (int y = 0; y < 800; y++)
        {
            for (int x = 0; x < 1000; x++)
            {
                if (written.Row(y)[x].R > 128)
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        Assert.True(right >= 0, "no text in the picture");
        (int gapX, int gapY) = anchor switch
        {
            "bottom-right" => (999 - right, 799 - bottom),
            "top-left" => (left, top),
            _ => (999 - right, Math.Abs(((top + bottom) / 2) - 400)),
        };
        Assert.InRange(gapX, 10, 50);
        Assert.InRange(gapY, 0, 50);
    }

    private void AssertFirstPixelClear(string input, string output)
    {
        ToolRun run = _tool.Run("convert", input, "-o", output);
        Assert.True(run.Code == 0, run.Error);
        using Raster<Rgba8> written = Raster.Load<Rgba8>(_tool.PathOf(output));
        Assert.Equal(0, written.Row(0)[0].A);
        Assert.Equal(255, written.Row(7)[7].A);
    }

    // An 8x8 icon of 4 bits whose AND mask hides the left half.
    private static byte[] Icon()
    {
        using MemoryStream bytes = new();
        using BinaryWriter writer = new(bytes);
        int image = 40 + (16 * 4) + (4 * 8) + (4 * 8);
        writer.Write([0, 0, 1, 0, 1, 0, 8, 8, 16, 0, 1, 0, 4, 0]);
        writer.Write(image);
        writer.Write(22);
        writer.Write(40);
        writer.Write(8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)4);
        writer.Write(new byte[24]);
        for (int i = 0; i < 16; i++)
        {
            writer.Write([(byte)(i * 16), 80, 80, 0]);
        }

        for (int i = 0; i < 4 * 8; i++)
        {
            writer.Write((byte)0x11);
        }

        for (int y = 0; y < 8; y++)
        {
            writer.Write([0xF0, 0, 0, 0]);
        }

        writer.Flush();
        return bytes.ToArray();
    }
}
