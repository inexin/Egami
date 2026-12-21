using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.Pict;
using Egami.Formats.Extended.QuickDraw;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>
/// Emulator goldens, for a machine that has them. Each screenshot in <c>$EGAMI_PICT_GOLDEN/screens/&lt;name&gt;.png</c> shows
/// <c>tests/images/pict/golden/&lt;name&gt;.pict</c> drawn by a Macintosh at 100%. The picture's 1-pixel black frame is located in
/// the screenshot and everything inside it must match the rendering exactly (at the picture frame, over white). The text picture
/// takes its bitmap fonts from the resource forks in <c>$EGAMI_PICT_GOLDEN/fonts</c>. Neither the screenshots nor the fonts are
/// committed (Apple's rendering and Apple's fonts), so without the variable these tests skip. Capturing them is in
/// docs/articles/guides/pict.md.
/// </summary>
public class GoldenTests
{
    private static readonly string? Root = Environment.GetEnvironmentVariable("EGAMI_PICT_GOLDEN");

    private static readonly string[] Names = ["color", "copybits1", "copybitsColor", "highres", "lines", "modes", "originClip", "shapes", "text"];

    public static TheoryData<string> Pictures() => [.. Names];

    [Theory]
    [MemberData(nameof(Pictures))]
    public void Screenshot_matches_the_rendering(string name)
    {
        Assert.SkipWhen(string.IsNullOrEmpty(Root), "Set EGAMI_PICT_GOLDEN to a folder with screens/<name>.png and fonts/ to compare with a Macintosh.");
        string screenPath = Path.Combine(Root!, "screens", name + ".png");
        Assert.SkipUnless(File.Exists(screenPath), $"No screenshot {screenPath}.");

        byte[] picture = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "pict", "golden", name + ".pict"));
        RgbaBitmap expected = PictReader.Decode(picture, new PictDecodeOptions { Resolution = PictResolution.PictureFrame, Fonts = Fonts() });
        using Raster<Rgb8> screen = Raster.Load<Rgb8>(screenPath);

        (int x, int y)? origin = Locate(screen, expected.Width, expected.Height);
        Assert.True(origin.HasValue, $"{name}: no {expected.Width}x{expected.Height} black frame found in the screenshot.");
        (int ox, int oy) = origin!.Value;

        int wrong = 0;
        using Raster<Rgb8> diff = Raster.Create<Rgb8>(expected.Width, expected.Height);
        for (int y = 0; y < expected.Height; y++)
        {
            for (int x = 0; x < expected.Width; x++)
            {
                RgbaColor e = expected[x, y];
                Rgb8 ours = e.A == 0 ? new Rgb8(255, 255, 255) : new Rgb8(e.R, e.G, e.B);
                Rgb8 mac = screen.Row(oy + y)[ox + x];
                bool same = ours == mac;
                if (!same)
                {
                    wrong++;
                }

                diff.Row(y)[x] = same ? new Rgb8((byte)((ours.R / 4) + 190), (byte)((ours.G / 4) + 190), (byte)((ours.B / 4) + 190)) : new Rgb8(255, 0, 255);
            }
        }

        if (wrong > 0)
        {
            diff.Save(Path.Combine(AppContext.BaseDirectory, $"golden-diff-{name}.png"));
        }

        Assert.True(wrong == 0, $"{name}: {wrong} pixels differ from the Macintosh (diff: golden-diff-{name}.png in the test output).");
    }

    /// <summary>Returns the top-left of a width × height rectangle whose 1-pixel border is entirely black.</summary>
    internal static (int X, int Y)? Locate(Raster<Rgb8> screen, int width, int height)
    {
        Rgb8 black = new(0, 0, 0);
        for (int y = 0; y + height <= screen.Height; y++)
        {
            for (int x = 0; x + width <= screen.Width; x++)
            {
                if (screen.Row(y)[x] != black || screen.Row(y)[x + width - 1] != black || screen.Row(y + height - 1)[x] != black)
                {
                    continue;
                }

                bool frame = true;
                for (int i = 0; i < width && frame; i++)
                {
                    frame = screen.Row(y)[x + i] == black && screen.Row(y + height - 1)[x + i] == black;
                }

                for (int i = 0; i < height && frame; i++)
                {
                    frame = screen.Row(y + i)[x] == black && screen.Row(y + i)[x + width - 1] == black;
                }

                if (frame)
                {
                    return (x, y);
                }
            }
        }

        return null;
    }

    private static FontLibrary? Fonts()
    {
        string dir = Path.Combine(Root!, "fonts");
        if (!Directory.Exists(dir))
        {
            return null;
        }

        FontLibrary library = new();
        foreach (string file in Directory.GetFiles(dir))
        {
            try
            {
                library.AddResourceFork(File.ReadAllBytes(file));
            }
            catch (ArgumentException)
            {
                // Not a resource fork: skip it.
            }
        }

        return library;
    }

    [Fact]
    public void Locate_finds_the_frame_inside_a_larger_screenshot()
    {
        using Raster<Rgb8> screen = Raster.Create(40, 30, new Rgb8(200, 200, 200));
        for (int i = 0; i < 12; i++)
        {
            screen.Row(5)[7 + i] = default;
            screen.Row(14)[7 + i] = default;
        }

        for (int i = 0; i < 10; i++)
        {
            screen.Row(5 + i)[7] = default;
            screen.Row(5 + i)[18] = default;
        }

        Assert.Equal((7, 5), Locate(screen, 12, 10));
        Assert.Null(Locate(screen, 13, 10));
    }

    [Fact]
    public void The_golden_pictures_decode()
    {
        foreach (string name in Names)
        {
            byte[] picture = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "pict", "golden", name + ".pict"));
            RgbaBitmap bitmap = PictReader.Decode(picture, new PictDecodeOptions { Resolution = PictResolution.PictureFrame });
            Assert.Equal((240, 160), (bitmap.Width, bitmap.Height));
        }
    }
}
