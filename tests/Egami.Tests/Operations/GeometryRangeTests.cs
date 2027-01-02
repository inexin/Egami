using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations;

/// <summary>Offsets and rectangles at the ends of the int range, and geometry corner cases.</summary>
public class GeometryRangeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Raster<Gray8> Columns(int width, int height)
    {
        Raster<Gray8> raster = Raster.Create<Gray8>(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                raster.SetPixel(x, y, new Gray8((byte)x));
            }
        }

        return raster;
    }

    [Theory]
    [InlineData(EdgeMode.Clamp)]
    [InlineData(EdgeMode.Wrap)]
    [InlineData(EdgeMode.Mirror)]
    public void OffsetReadsTheRightPixelsForTheLargestOffsets(EdgeMode edges)
    {
        foreach (int dx in (int[])[int.MinValue, int.MaxValue])
        {
            using Raster<Gray8> raster = Columns(100, 2);
            raster.Apply(o => o.Offset(dx, 0, edges), Ct);
            for (int x = 0; x < 100; x++)
            {
                long at = x - (long)dx;
                long period = edges == EdgeMode.Mirror ? 200 : 100;
                long folded = ((at % period) + period) % period;
                long expected = edges switch
                {
                    EdgeMode.Clamp => Math.Clamp(at, 0, 99),
                    EdgeMode.Mirror => folded < 100 ? folded : 199 - folded,
                    _ => folded,
                };
                Assert.Equal(expected, raster.GetPixel(x, 0).L);
            }
        }
    }

    [Theory]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void TileTakesTheLargestOrigins(int origin)
    {
        using Raster<Gray8> raster = Columns(100, 2);
        raster.Apply(o => o.Tile(300, 2, new Point(origin, 0)), Ct);
        for (int x = 0; x < 300; x++)
        {
            Assert.Equal((((x - (long)origin) % 100) + 100) % 100, raster.GetPixel(x, 0).L);
        }
    }

    [Fact]
    public void AReachPastTheIntRangeIsUnknown()
    {
        Assert.Null(RasterOps.Reach(o => o.Offset(int.MinValue, 0, EdgeMode.Transparent)));
        Assert.Null(RasterOps.Reach(o => o.Offset(int.MaxValue, 0, EdgeMode.Transparent).Blur(2)));
    }

    [Fact]
    public void ARectangleRunningPastTheImageIsRefusedOrClipped()
    {
        Rect past = new(5, 0, int.MaxValue, 10);
        using Raster<Gray8> raster = Columns(100, 20);
        Assert.Throws<ArgumentOutOfRangeException>(() => raster.Apply(o => o.Crop(past), Ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => raster.Apply(o => o.Crop(past).Resize(10, 10), Ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => raster.Apply(o => o.FillColor(Rgba8.White, past), Ct));

        raster.Apply(o => o.Within(new Rect(10, 10, int.MaxValue, int.MaxValue), s => s.Invert()), Ct);
        Assert.Equal(255 - 50, raster.GetPixel(50, 15).L);
        using Raster<Gray8> other = Columns(100, 20);
        raster.Apply(o => o.DrawImage(other, new Rect(10, 10, int.MaxValue, int.MaxValue), new Point(0, 0)), Ct);
        Assert.Equal(10, raster.GetPixel(0, 0).L);
    }

    [Theory]
    [InlineData(14, 9, 4, 7)]
    [InlineData(28, 9, 4, 14)]
    [InlineData(28, 18, 4, 7)]
    [InlineData(36, 22, 5, 9)]
    public void NearestTakesThePixelRightOfAnExactEdge(int from, int to, int output, int source)
    {
        using Raster<Gray8> raster = Columns(from, 1);
        raster.Apply(o => o.Resize(to, 1, ResampleFilter.Nearest), Ct);
        Assert.Equal(source, raster.GetPixel(output, 0).L);
    }

    [Fact]
    public void AnArcWiderAtTheBottomKeepsTheWholePicture()
    {
        using Raster<Gray8> raster = Raster.Create(200, 100, new Gray8(255));
        raster.Apply(o => o.Warp(Warps.Arc(180, 0, topRadius: 50, bottomRadius: 100)), Ct);
        Assert.InRange(raster.Height, 100, 104);
        Assert.InRange(raster.Width, 200, 204);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(20, true)]
    public void AnArcOfNoThicknessStillShowsThePicture(int height, bool equalRadii)
    {
        using Raster<Gray8> raster = Raster.Create(100, height, new Gray8(255));
        float? radius = equalRadii ? 100 : null;
        raster.Apply(o => o.Warp(Warps.Arc(60, 0, radius, radius)), Ct);
        int lit = 0;
        for (int y = 0; y < raster.Height; y++)
        {
            for (int x = 0; x < raster.Width; x++)
            {
                lit += raster.GetPixel(x, y).L > 100 ? 1 : 0;
            }
        }

        Assert.True(lit > 40, $"{lit} lit pixels");
    }

    [Theory]
    [InlineData(0.2f)]
    [InlineData(-0.2f)]
    public void ASmallTiltIsFoundWithinASmallMaxAngle(float tilt)
    {
        using Raster<Gray8> page = Raster.Create(1200, 800, new Gray8(255));
        double slope = Math.Tan(tilt * Math.PI / 180);
        for (int line = 60; line < 740; line += 40)
        {
            for (int x = 100; x < 1100; x++)
            {
                int top = (int)Math.Round(line + ((x - 600) * slope));
                for (int y = top; y < top + 6; y++)
                {
                    page.SetPixel(x, y, new Gray8(0));
                }
            }
        }

        Assert.Equal(tilt, page.DetectSkew(0.2f), 0.051);
    }

    [Fact]
    public void PadDropsTheThumbnailOfTheUnpaddedPicture()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(40, 30);
        ExifData exif = new();
        using Raster<Rgb8> small = Raster.Create<Rgb8>(8, 6);
        MemoryStream thumbnail = new();
        small.Save(thumbnail, "jpg");
        exif.SetThumbnail(thumbnail.ToArray());
        raster.Metadata.Exif = exif;

        using Raster<Rgb8> same = raster.Derive(o => o.Pad(40, 30), Ct);
        Assert.False(same.Metadata.Exif!.Thumbnail.IsEmpty);
        using Raster<Rgb8> padded = raster.Derive(o => o.Pad(50, 50), Ct);
        Assert.True(padded.Metadata.Exif!.Thumbnail.IsEmpty);
    }

    [Fact]
    public void DeskewThenAutoOrientInOneChainIsAsInTwo()
    {
        using Raster<Gray8> one = Raster.Create(300, 200, new Gray8(255));
        for (int line = 30; line < 180; line += 20)
        {
            for (int x = 40; x < 260; x++)
            {
                int top = line + ((x - 150) / 20);
                one.SetPixel(x, top, new Gray8(0));
                one.SetPixel(x, top + 1, new Gray8(0));
            }
        }

        one.Metadata.Exif = new ExifData { Orientation = ImageOrientation.Rotate90 };
        using Raster<Gray8> two = one.Copy();
        one.Apply(o => o.Deskew().AutoOrient(), Ct);
        two.Apply(o => o.Deskew(), Ct);
        two.Apply(o => o.AutoOrient(), Ct);
        Assert.Equal((two.Width, two.Height), (one.Width, one.Height));
        Assert.Equal((300, 200), (one.Width, one.Height));
    }
}
