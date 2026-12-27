using Egami.Formats.Extended.QuickDraw;
using Egami.Pixels;

using static Egami.Formats.Extended.Tests.Pict.TestFont;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>Text drawn through its own glyphs as a mask, scaled far past the canvas.</summary>
public class TextMaskTests
{
    private static QuickDrawPort Port(int width, int height)
    {
        var library = new FontLibrary();
        library.AddFont((400 * 128) + 9, Build(3, 2, 0, 1, [new Glyph('A', 3, 0, "#.", ".#", "##")],
            missing: new Glyph('\0', 2, 0, "#", "#", "#")));
        var port = new QuickDrawPort(width, height, new QuickDrawOptions { Version = QuickDrawVersion.MacRom, Fonts = library });
        port.TextFont = 400;
        port.TextMode = TransferMode.DitherCopy;
        return port;
    }

    private static void Draw(QuickDrawPort port, int size)
    {
        port.TextSize = size;
        port.MoveTo(2, 2 * size / 3);
        port.DrawString("AAA");
    }

    [Fact]
    public void AWindowOntoTheTextShowsWhatTheWholeTextShows()
    {
        QuickDrawPort whole = Port(120, 90);
        Draw(whole, 90);
        using Raster<Rgba8> all = whole.ToRaster<Rgba8>();
        QuickDrawPort part = Port(30, 20);
        part.SetOrigin(40, 25);
        Draw(part, 90);
        using Raster<Rgba8> window = part.ToRaster<Rgba8>();

        bool drew = false;
        for (int y = 0; y < window.Height; y++)
        {
            Assert.True(all.Row(25 + y).Slice(40, 30).SequenceEqual(window.Row(y)), $"Row {y}.");
            drew |= window.Row(y).ContainsAnyExcept(default(Rgba8));
        }

        Assert.True(drew);
    }

    [Fact]
    public void TextFarLargerThanTheCanvasIsMaskedOnlyWhereItShows()
    {
        QuickDrawPort port = Port(8, 8);
        Draw(port, 4000);
        long before = GC.GetAllocatedBytesForCurrentThread();

        Draw(port, 4000);

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1 << 20);
    }
}
