using Egami.Formats.Extended.MacGraphics;
using Egami.Formats.Extended.Pict;
using Egami.Formats.Extended.QuickDraw;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>A dithered copy counts the pixels it looks at, and takes its mask a row at a time.</summary>
public class DitherLimitTests
{
    // The ROM converts the destination's full width, here 64,000 pixels a row of which the canvas shows 4.
    [Fact]
    public void ADitheredCopyFarWiderThanTheCanvasObservesCancellation()
    {
        var b = PictBuilder.V2(0, 0, 40, 4).Align().U16(0x009A).U16(0).U16(0xFF).U16(0x8000 | 4).Rect(0, 0, 1, 1)
            .U16(0).U16(1).U16(0).U16(0).U16(0x48).U16(0).U16(0x48).U16(0)
            .U16(16).U16(32).U16(3).U16(8).U16(0).U16(0).U16(0).U16(0).U16(0).U16(0)
            .Rect(0, 0, 1, 1).Rect(0, -32000, 40, 32000).U16(64).U8(0).U8(10).U8(20).U8(30).Align().U16(0x00FF);
        byte[] picture = b.ToArray();
        var options = new PictDecodeOptions { ScreenDepth = 8, QuickDraw = QuickDrawVersion.MacRom };
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        using var work = PictureWork.Enter(160, picture.Length, cancel.Token);

        Assert.Throws<OperationCanceledException>(() => PictReader.Decode(picture, options));
    }

    // A mask of 1,000 bands, the depth of which each pixel must not be searched through.
    [Fact]
    [Trait("Category", "Timing")]
    public void ADitheredCopyThroughAMaskOfManyRowsIsQuick()
    {
        var mask = QuickDrawRegion.Empty;
        for (int y = 0; y < 2000; y += 2)
        {
            mask = mask.Union(QuickDrawRegion.FromRect(new Rect(0, y, 2000, 1)));
        }

        var port = new QuickDrawPort(2000, 2000, new QuickDrawOptions { ScreenDepth = 8 });
        using Raster<Rgba8> source = Raster.Create<Rgba8>(1, 1);
        source.Row(0)[0] = new Rgba8(255, 0, 0, 255);
        var clock = System.Diagnostics.Stopwatch.StartNew();

        port.CopyBits(source, new Rect(0, 0, 1, 1), new Rect(0, 0, 2000, 2000), TransferMode.DitherCopy, mask);

        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 1);
        using Raster<Rgba8> drawn = port.ToRaster<Rgba8>();
        Assert.Equal(new Rgba8(255, 0, 0, 255), drawn.Row(0)[1999]);
        Assert.NotEqual(new Rgba8(255, 0, 0, 255), drawn.Row(1)[1999]);
    }
}
