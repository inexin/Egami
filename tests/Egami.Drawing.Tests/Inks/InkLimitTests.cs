using System.Numerics;

using Egami.Colors;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Inks;

/// <summary>Shadows, and images inside groups of another color space, on an ink canvas.</summary>
public class InkLimitTests
{
    private static readonly InkSet Fogra = InkSet.FromProfile(ColorProfile.Fogra39);

    [Theory]
    [InlineData(InkDepth.Unorm8)]
    [InlineData(InkDepth.Unorm16)]
    public void ShadowsDrawOnInkPlates(InkDepth depth)
    {
        Path square = Path.Rect(new RectF(16, 8, 32, 24));
        using InkRaster direct = new(Fogra, 64, 64, depth);
        using (InkCanvas canvas = new(direct))
        {
            canvas.DrawShadow(square, new ShadowOptions { Elevation = 8 });
        }

        using InkRaster replayed = new(Fogra, 64, 64, depth);
        var recorder = new PictureRecorder(new RectF(0, 0, 64, 64));
        recorder.DrawShadow(square, new ShadowOptions { Elevation = 8, LightPosition = new Vector3(32, 0, 600) });
        using (InkCanvas canvas = new(replayed))
        {
            canvas.DrawPicture(recorder.Finish());
        }

        foreach (InkRaster plates in new[] { direct, replayed })
        {
            Assert.InRange(Alpha(plates, 32, 35), 1, 254);
            Assert.Equal(0, Alpha(plates, 32, 20));
            Assert.Equal(0, Alpha(plates, 2, 62));
        }

        Assert.Equal(Alpha(direct, 32, 35), Alpha(replayed, 32, 35));
    }

    private static int Alpha(InkRaster plates, int x, int y)
        => plates.Depth == InkDepth.Unorm8 ? plates.Alpha.Row8(y)[x] : plates.Alpha.Row16(y)[x] >> 8;

    [Theory]
    [InlineData("rgb")]
    [InlineData("gray")]
    public void AnImageInAGroupOfAnotherSpaceDrawsAsAFillOfItsColorDoes(string space)
    {
        ColorProfile profile = space == "rgb" ? ColorProfile.Srgb : ColorProfile.GraySrgb;
        var color = new Rgba8(90, 90, 90, 255);
        using Raster<Rgba8> image = Raster.Create(4, 4, color);
        AssertSame(
            Group(profile, c => c.DrawImage(image, new RectF(0, 0, 16, 16))),
            Group(profile, c => c.FillRect(new RectF(0, 0, 16, 16), new SolidPaint(color))));
    }

    [Fact]
    public void AnInkImageInAGroupOfAnotherSpaceKeepsItsInks()
    {
        using InkRaster black = new(Fogra, 4, 4);
        using (InkCanvas canvas = new(black))
        {
            canvas.FillRect(new RectF(0, 0, 4, 4), new SolidPaint(InkColor.Cmyk(0, 0, 0, 1)));
        }

        AssertSame(
            Group(ColorProfile.Srgb, c => ((InkCanvas)c).DrawImage(black, new RectF(0, 0, 16, 16))),
            Group(ColorProfile.Srgb, c => c.FillRect(new RectF(0, 0, 16, 16), new SolidPaint(InkColor.Cmyk(0, 0, 0, 1)))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AColorImageWithAnotherModelsProfileDraws(bool grayProfile)
    {
        using Raster<Rgb8> image = Raster.Create(4, 4, new Rgb8(60, 60, 60));
        image.Metadata.IccProfile = (grayProfile ? ColorProfile.GraySrgb : ColorProfile.Fogra39).ToIcc();
        // Read as the gray it is by its own profile, or as untagged color.
        using Raster<Gray8> gray = Raster.Create(4, 4, new Gray8(60));
        using Raster<Rgb8> untagged = Raster.Create(4, 4, new Rgb8(60, 60, 60));
        using InkRaster plates = Draw(image);
        using InkRaster expected = Draw(grayProfile ? gray : untagged);

        for (int p = 0; p < 4; p++)
        {
            Assert.Equal(expected.Plates[p].Row8(8)[8], plates.Plates[p].Row8(8)[8]);
        }
    }

    private static InkRaster Draw(Raster image)
    {
        InkRaster plates = new(Fogra, 16, 16);
        using InkCanvas canvas = new(plates);
        canvas.DrawImage(image, new RectF(0, 0, 16, 16));
        return plates;
    }

    private static InkRaster Group(ColorProfile space, Action<Drawing.Canvas> draw)
    {
        InkRaster plates = new(Fogra, 16, 16);
        using InkCanvas canvas = new(plates);
        canvas.SaveLayer(new LayerOptions { ColorSpace = space });
        draw(canvas);
        canvas.Restore();
        return plates;
    }

    private static void AssertSame(InkRaster actual, InkRaster expected)
    {
        using (actual)
        using (expected)
        {
            for (int p = 0; p < 4; p++)
            {
                Assert.InRange(actual.Plates[p].Row8(8)[8], expected.Plates[p].Row8(8)[8] - 1, expected.Plates[p].Row8(8)[8] + 1);
            }

            Assert.Equal(255, actual.Alpha.Row8(8)[8]);
        }
    }
}
