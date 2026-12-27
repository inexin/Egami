using System.Numerics;

using Egami.Colors;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Canvas;

/// <summary>Ink fills at the edges of their input ranges.</summary>
public class InkCanvasEdgeCaseTests
{
    private static readonly InkSet Cmyk = InkSet.FromProfile(ColorProfile.Fogra39);

    [Theory]
    [InlineData("gradient", InkDepth.Unorm8)]
    [InlineData("image", InkDepth.Unorm16)]
    public void ARowLongerThanAThreadsStackHoldsIsFilled(string kind, InkDepth depth)
    {
        const int Width = 65000;
        using InkRaster page = new(Cmyk, Width, 2, depth);
        using InkRaster source = new(Cmyk, 1, 1, depth);
        using (InkCanvas canvas = new(source))
        {
            canvas.FillRect(new RectF(0, 0, 1, 1), new SolidPaint(InkColor.Cmyk(0, 0, 0, 1)));
        }

        Exception? failed = null;
        Thread thread = new(
            () =>
            {
                try
                {
                    using InkCanvas canvas = new(page);
                    if (kind == "image")
                    {
                        canvas.DrawImage(source, new RectF(0, 0, Width, 2));
                    }
                    else
                    {
                        var gradient = new LinearGradient(
                            Vector2.Zero, new Vector2(Width, 0), new GradientStop(0, InkColor.Cmyk(0, 0, 0, 1)), new GradientStop(1, InkColor.Cmyk(0, 0, 0, 1)));
                        canvas.FillRect(new RectF(0, 0, Width, 2), gradient);
                    }
                }
                catch (Exception e)
                {
                    failed = e;
                }
            },
            maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();

        Assert.Null(failed);
        Assert.Equal(1, Tint(page, 3, Width - 1), 0.01);
    }

    [Theory]
    [InlineData(TileMode.Clamp, 1.0)]
    [InlineData(TileMode.Repeat, 0.625)]
    [InlineData(TileMode.Mirror, 0.625)]
    [InlineData(TileMode.Decal, 0.0)]
    public void AGradientWithNoExtentPrintsItsStopsInks(TileMode tile, double black)
    {
        using InkRaster page = new(Cmyk, 4, 4);
        using (InkCanvas canvas = new(page))
        {
            var gradient = new LinearGradient(
                Vector2.One,
                Vector2.One,
                new GradientStop(0.25f, InkColor.Cmyk(0, 0, 0, 0)),
                new GradientStop(0.5f, InkColor.Cmyk(0, 0, 0, 1)))
            { Tile = tile };
            canvas.FillRect(new RectF(0, 0, 4, 4), gradient);
        }

        // The mean: nothing up to 0.25, half black up to 0.5, black after.
        Assert.Equal(black, Tint(page, 3, 2), 0.01);
        Assert.Equal(0, Tint(page, 0, 2), 0.01);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ATransparentPaintKnocksOutInAKnockoutLayer(bool nested)
    {
        using InkRaster page = new(Cmyk, 10, 10);
        using (InkCanvas canvas = new(page))
        {
            canvas.SaveLayer(new LayerOptions { Knockout = true });
            canvas.FillRect(new RectF(0, 0, 10, 10), new SolidPaint(InkColor.Cmyk(0, 0, 0, 1)));
            if (nested)
            {
                canvas.SaveLayer(1f);
            }

            canvas.FillRect(new RectF(0, 0, 5, 10), new SolidPaint(new RgbaF32(0, 0, 0, 0)));
            canvas.RestoreToCount(1);
        }

        Assert.Equal(0, Tint(page, 3, 2), 0.01);
        Assert.Equal(1, Tint(page, 3, 7), 0.01);
    }

    private static double Tint(InkRaster page, int plate, int x) => page.Plates[plate].Depth == InkDepth.Unorm8
        ? page.Plates[plate].Row8(1)[x] / 255.0
        : page.Plates[plate].Row16(1)[x] / 65535.0;
}
