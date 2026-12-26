using Egami.Formats.Avif;
using Egami.Pixels;

namespace Egami.Tests.Yuv;

/// <summary>YUV planes of any matrix, range and size save as AVIF.</summary>
public class YuvAvifSaveTests
{
    private static YuvRaster<byte> Identity(ChromaFormat chroma, YuvRange range)
    {
        YuvRaster<byte> yuv = YuvRaster.Create(32, 24, chroma, new YuvColor(YuvMatrix.Identity, range, ChromaSiting.Center));
        foreach (YuvPlane<byte> plane in new[] { yuv.Y, yuv.U!, yuv.V! })
        {
            for (int y = 0; y < plane.Height; y++)
            {
                for (int x = 0; x < plane.Width; x++)
                {
                    plane.Row(y)[x] = (byte)(60 + (3 * x) + (2 * y) + plane.Width);
                }
            }
        }

        return yuv;
    }

    [Theory]
    [InlineData(ChromaFormat.Yuv420)]
    [InlineData(ChromaFormat.Yuv422)]
    public void SubsampledIdentityPlanesAreConverted(ChromaFormat chroma)
    {
        using YuvRaster<byte> yuv = Identity(chroma, YuvRange.Full);
        using MemoryStream file = new();
        yuv.Save(file, AvifFormat.Info, new AvifWriterOptions { Lossless = true });

        using Raster<Rgb8> back = Raster.Load<Rgb8>(file.ToArray());
        using Raster<Rgb8> expected = yuv.ToRaster<Rgb8>();
        for (int y = 0; y < 24; y++)
        {
            Assert.True(expected.Frames[0].Row(y).SequenceEqual(back.Frames[0].Row(y)), $"Row {y} differs.");
        }
    }

    [Fact]
    public void LimitedRangeIdentityPlanesStayLimited()
    {
        using YuvRaster<byte> yuv = Identity(ChromaFormat.Yuv444, YuvRange.Limited);
        using MemoryStream file = new();
        yuv.Save(file, AvifFormat.Info, new AvifWriterOptions { Lossless = true });

        using YuvRaster back = YuvRaster.Load(file.ToArray());
        Assert.Equal(YuvMatrix.Identity, back.Color.Matrix);
        Assert.Equal(YuvRange.Limited, back.Color.Range);
        YuvRaster<byte> planes = Assert.IsType<YuvRaster<byte>>(back);
        for (int y = 0; y < 24; y++)
        {
            Assert.True(yuv.Y.Row(y).SequenceEqual(planes.Y.Row(y)));
            Assert.True(yuv.U!.Row(y).SequenceEqual(planes.U!.Row(y)));
            Assert.True(yuv.V!.Row(y).SequenceEqual(planes.V!.Row(y)));
        }
    }

    [Fact]
    public void PlanesWiderThanAnAv1FrameAreWrittenAsAGrid()
    {
        // AV1 codes at most 65536 samples a side in one frame.
        const int Width = 65540, Height = 64;
        EgamiContext context = EgamiContext.Default with { Limits = EgamiContext.Default.Limits with { MaxWidth = 70000 } };
        using YuvRaster<byte> yuv = YuvRaster.Create(Width, Height, ChromaFormat.Yuv400, YuvColor.Jpeg, context: context);
        for (int y = 0; y < Height; y++)
        {
            Span<byte> row = yuv.Y.Row(y);
            for (int x = 0; x < Width; x++)
            {
                row[x] = (byte)(x >> 9);
            }
        }

        using MemoryStream file = new();
        yuv.Save(file, AvifFormat.Info, new AvifWriterOptions { Effort = 0 });

        using Raster<Gray8> back = Raster.Load<Gray8>(file.ToArray(), context: context);
        Assert.Equal((Width, Height), (back.Width, back.Height));
        Assert.InRange(back.Frames[0].Row(10)[Width - 1].L, 126, 130);
    }
}
