using Egami.Colors;
using Egami.Formats.Jpeg;
using Egami.Pixels;

namespace Egami.Tests.Yuv;

/// <summary>What YUV rasters keep between calls and carry into saved files.</summary>
public class YuvStateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void AlternatingConversionsReuseTheirBuffers()
    {
        using YuvRaster<byte> planes = YuvRaster.Create(512, 16, ChromaFormat.Yuv420, YuvColor.Jpeg, context: new EgamiContext { MaxParallelism = 1 });
        using Raster<Rgba8> narrow = Raster.Create(512, 16, Rgba8.White);
        using Raster<Rgba16> wide = Raster.Create<Rgba16>(512, 16);
        void Round()
        {
            planes.CopyFrom(narrow);
            planes.CopyTo(narrow);
            planes.CopyTo(wide);
        }

        for (int i = 0; i < 4; i++)
        {
            Round();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 8; i++)
        {
            Round();
        }

        long each = (GC.GetAllocatedBytesForCurrentThread() - before) / 8;
        Assert.True(each < 4096, $"{each} bytes a round");
    }

    [Fact]
    public void SavingPlanesAsJpegKeepsTheGainMap()
    {
        using Raster<Rgb8> raster = Raster.Create(32, 16, new Rgb8(100, 120, 140));
        using Raster<Gray8> map = Raster.Create(16, 8, new Gray8(128));
        raster.Metadata.GainMap = new GainMap(new GainMapInfo { GainMapMax = new(2), HdrCapacityMax = 2 }, map);
        using YuvRaster<byte> planes = YuvRaster.FromRaster(raster, ChromaFormat.Yuv420, YuvColor.Jpeg);

        MemoryStream kept = new();
        planes.Save(kept, "jpg");
        kept.Position = 0;
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(kept);
        Assert.NotNull(loaded.Metadata.GainMap);

        MemoryStream without = new();
        planes.Save(without, "jpg", new JpegWriterOptions { KeepGainMap = false });
        without.Position = 0;
        using Raster<Rgb8> plain = Raster.Load<Rgb8>(without);
        Assert.Null(plain.Metadata.GainMap);
    }

    [Fact]
    public void SavingPlanesWithAlphaOnABackgroundKeepsTheGainMap()
    {
        using Raster<Rgba8> raster = Raster.Create(32, 16, new Rgba8(100, 120, 140, 128));
        using Raster<Gray8> map = Raster.Create(16, 8, new Gray8(128));
        raster.Metadata.GainMap = new GainMap(new GainMapInfo { GainMapMax = new(2), HdrCapacityMax = 2 }, map);
        using YuvRaster<byte> planes = YuvRaster.FromRaster(raster, ChromaFormat.Yuv420, YuvColor.Jpeg, alpha: true);

        MemoryStream file = new();
        planes.Save(file, "jpg", new JpegWriterOptions { Background = Rgba8.White });
        file.Position = 0;
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(file);
        Assert.NotNull(loaded.Metadata.GainMap);
        Assert.NotNull(planes.Metadata.GainMap);
    }

    [Fact]
    public void SavingPlanesAsJpegMakesTheGainMapAskedFor()
    {
        using YuvRaster<ushort> planes = YuvRaster.Create(32, 16, ChromaFormat.Yuv420, 10, YuvColor.Bt2020Limited);
        planes.Metadata.CodePoints = new ColorCodePoints(9, 16, 9, false);
        for (int y = 0; y < planes.Height; y++)
        {
            planes.Y.Row(y).Fill(700);
        }

        for (int y = 0; y < planes.U!.Height; y++)
        {
            planes.U.Row(y).Fill(512);
            planes.V!.Row(y).Fill(512);
        }

        MemoryStream file = new();
        planes.Save(file, "jpg", new JpegWriterOptions { GainMap = new GainMapOptions() });
        file.Position = 0;
        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(file);
        Assert.NotNull(loaded.Metadata.GainMap);
    }

    [Fact]
    public void ToneMappedPlanesAreLabeledLimitedRange()
    {
        using YuvRaster<byte> source = YuvRaster.Create(16, 16, ChromaFormat.Yuv420, YuvColor.Bt709Limited);
        source.Metadata.CodePoints = new ColorCodePoints(1, 1, 1, false);
        using YuvRaster<byte> result = source.ToneMap();
        Assert.Equal(new ColorCodePoints(1, 13, 1, false), result.Metadata.CodePoints);
    }

    [Theory]
    [InlineData(12, 16)]
    [InlineData(1, 1)]
    public void ToneMapReusesItsTablesForColorsWithNoBuiltInProfile(byte primaries, byte transfer)
    {
        using YuvRaster<byte> source = YuvRaster.Create(16, 16, ChromaFormat.Yuv420, YuvColor.Bt709Limited, context: new EgamiContext { MaxParallelism = 1 });
        source.Metadata.CodePoints = new ColorCodePoints(primaries, transfer, 1, false);
        source.ToneMap().Dispose();
        long before = GC.GetAllocatedBytesForCurrentThread();
        source.ToneMap().Dispose();
        long used = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(used < 400_000, $"{used} bytes");
    }

    [Theory]
    [InlineData(0, "alpha")]
    [InlineData(3, "alphaStride")]
    [InlineData(16, "alpha")]
    public void WrapNamesTheAlphaParameters(int stride, string name)
    {
        byte[] luma = new byte[256], chroma = new byte[64];
        ArgumentException error = Assert.ThrowsAny<ArgumentException>(() => YuvRaster.Wrap<byte>(
            luma, 16, chroma, 8, chroma, 8, alpha: new byte[1], alphaStride: stride, 16, 16, ChromaFormat.Yuv420, 8, YuvColor.Jpeg));
        Assert.Equal(name, error.ParamName);
    }
}
