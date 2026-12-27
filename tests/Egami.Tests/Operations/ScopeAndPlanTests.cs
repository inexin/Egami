using Egami.Colors;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations;

/// <summary>Chains whose steps depend on what earlier steps left: measured steps that keep the picture, orientation and masks.</summary>
public class ScopeAndPlanTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void ATrimWithNothingToTrimKeepsTheGainMap()
    {
        using Raster<Rgb8> picture = Raster.Create<Rgb8>(8, 8);
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                picture.Row(y)[x] = new Rgb8((byte)((x + y) % 2 * 255), 0, 0);
            }
        }

        using Raster<Gray8> map = Raster.Create(8, 8, new Gray8(128));
        picture.Metadata.GainMap = new GainMap(new GainMapInfo(), map);
        picture.Apply(o => o.Trim().Deskew(), Ct);
        Assert.NotNull(picture.Metadata.GainMap);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AutoOrientAfterATurnInTheSameChainTurnsNothingMore(bool flip)
    {
        using Raster<Rgba8> raster = Raster.Create(3, 2, new Rgba8(0, 0, 0, 255));
        raster.Row(0)[0] = new Rgba8(255, 0, 0, 255);
        raster.Metadata.Exif = new ExifData { Orientation = ImageOrientation.Rotate90 };
        using Raster<Rgba8> together = raster.Derive(o => _ = (flip ? o.FlipHorizontal() : o.Rotate(90)).AutoOrient(), Ct);
        using Raster<Rgba8> first = raster.Derive(o => _ = flip ? o.FlipHorizontal() : o.Rotate(90), Ct);
        using Raster<Rgba8> apart = first.Derive(o => o.AutoOrient(), Ct);
        Assert.Equal((apart.Width, apart.Height), (together.Width, together.Height));
        for (int y = 0; y < apart.Height; y++)
        {
            Assert.Equal(apart.Row(y).ToArray(), together.Row(y).ToArray());
        }
    }

    [Fact]
    public void ASelfMaskAfterAnInPlaceStepCoversWhatIsThereThen()
    {
        using Raster<Gray8> raster = Raster.Create(10, 1, new Gray8(0));
        raster.Row(0)[5..].Fill(new Gray8(255));
        raster.Apply(o => o.Invert().Within(new Mask(raster), s => s.FillColor(new Rgba8(128, 128, 128, 255))), Ct);
        Assert.All(raster.Row(0)[..5].ToArray(), p => Assert.Equal(new Gray8(128), p));
        Assert.All(raster.Row(0)[5..].ToArray(), p => Assert.Equal(new Gray8(0), p));
    }

    [Fact]
    public void ASelfMaskUsesTheFirstFrameAsItWasForEveryFrame()
    {
        using Raster<Gray8> raster = Raster.Create(4, 4, new Gray8(100));
        using (Raster<Gray8> second = Raster.Create(4, 4, new Gray8(100)))
        {
            raster.Frames.Add(second.Frames[0]);
        }

        raster.Apply(o => o.Within(new Mask(raster), s => s.FillColor(Rgba8.White)), Ct);
        Assert.Equal(raster.Frames[0].Row(0)[0], raster.Frames[1].Row(0)[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DissolveInsideAScopeGoesByImageCoordinates(bool masked)
    {
        using Raster<Rgba8> whole = Raster.Create(1024, 64, new Rgba8(0, 0, 255, 255));
        using Raster<Rgba8> scoped = whole.Copy();
        using Raster<Gray8> mask = Raster.Create(1024, 64, new Gray8(255));
        whole.Apply(o => o.BlendColor(Rgba8.Red, BlendMode.Dissolve, 0.5f), Ct);
        scoped.Apply(
            o => _ = masked
                ? o.Within(new Mask(mask), s => s.BlendColor(Rgba8.Red, BlendMode.Dissolve, 0.5f))
                : o.Within(new Rect(3, 5, 1024, 64), s => s.BlendColor(Rgba8.Red, BlendMode.Dissolve, 0.5f)),
            Ct);
        for (int y = masked ? 0 : 5; y < 64; y++)
        {
            Assert.Equal(whole.Row(y)[(masked ? 0 : 3)..].ToArray(), scoped.Row(y)[(masked ? 0 : 3)..].ToArray());
        }
    }

    [Fact]
    public void ASoftMaskKeepsValuesAboveOneInAFloatRaster()
    {
        using Raster<RgbaF32> source = Raster.Create(1, 1, new RgbaF32(4, 4, 4, 1));
        using Raster<GrayF32> mask = Raster.Create(1, 1, new GrayF32(0.5f));
        using Raster<RgbaF32> mixed = source.Derive(o => o.Within(new Mask(mask), s => s.FillColor(Rgba8.White)), Ct);
        Assert.Equal(2.5f, mixed.Row(0)[0].R, 3);
    }
}
