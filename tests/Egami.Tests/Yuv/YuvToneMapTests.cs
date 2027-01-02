using Egami.Colors;
using Egami.Pixels;

namespace Egami.Tests.Yuv;

/// <summary>
/// <see cref="YuvRaster.ToneMap"/> against the RGB path it replaces: <see cref="YuvRaster.ToRaster{TPixel}(YuvConvertOptions?)"/>,
/// <see cref="Raster.ConvertColor{TTo}(ColorProfile, ColorTransformOptions?)"/> to sRGB and <see cref="YuvRaster.FromRaster(Raster, ChromaFormat, YuvColor, bool, YuvConvertOptions?)"/>
/// back to BT.709.
/// </summary>
public class YuvToneMapTests
{
    private const byte Pq = 16, Hlg = 18;

    public static TheoryData<ChromaFormat, byte> Cases() => new()
    {
        { ChromaFormat.Yuv444, Pq }, { ChromaFormat.Yuv444, Hlg },
        { ChromaFormat.Yuv422, Pq }, { ChromaFormat.Yuv422, Hlg },
        { ChromaFormat.Yuv420, Pq }, { ChromaFormat.Yuv420, Hlg },
    };

    /// <summary>
    /// The gate: a picture through every level and many hues, most out of the BT.709 gamut, matches the RGB path within one level,
    /// at every chroma format: chroma is upsampled and filtered back as the RGB path does.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesTheRgbPath(ChromaFormat format, byte transfer)
    {
        using YuvRaster<ushort> source = Smooth(203, 101, format, transfer);
        using YuvRaster<byte> fast = source.ToneMap();
        using YuvRaster<byte> slow = ThroughRgb(source, format);
        (int Max, double Mean)[] errors = [Error(fast.Y, slow.Y), Error(fast.U!, slow.U!), Error(fast.V!, slow.V!)];
        TestContext.Current.TestOutputHelper?.WriteLine($"{format} {(transfer == Pq ? "PQ" : "HLG")}: Y {errors[0]}, U {errors[1]}, V {errors[2]}");
        foreach ((int max, double mean) in errors)
        {
            Assert.InRange(max, 0, 1);
            Assert.InRange(mean, 0, 0.2);
        }
    }

    [Fact]
    public void AnSdrSourceIsConvertedWithoutToneMapping()
    {
        using YuvRaster<byte> source = YuvRaster.Create(64, 32, ChromaFormat.Yuv444, YuvColor.Bt709Limited);
        Fill(source, 1);
        source.Metadata.CodePoints = new ColorCodePoints(1, 1, 1, false);
        using YuvRaster<byte> fast = source.ToneMap();
        using YuvRaster<byte> slow = ThroughRgb(source, ChromaFormat.Yuv444);
        Assert.InRange(Error(fast.Y, slow.Y).Max, 0, 1);
        Assert.InRange(Error(fast.U!, slow.U!).Max, 0, 1);
        Assert.InRange(Error(fast.V!, slow.V!).Max, 0, 1);
    }

    [Fact]
    public void TheResultIsSdrBt709AtTheSameChromaFormat()
    {
        using YuvRaster<ushort> source = Smooth(66, 34, ChromaFormat.Yuv420, Pq);
        source.Metadata.Hdr = new HdrMetadata { MaxContentLightLevel = 1000 };
        using YuvRaster<byte> result = source.ToneMap();
        Assert.Equal((66, 34, ChromaFormat.Yuv420, 8), (result.Width, result.Height, result.ChromaFormat, result.BitDepth));
        Assert.Equal(YuvColor.Bt709Limited, result.Color);
        Assert.Equal(new ColorCodePoints(1, 13, 1, false), result.Metadata.CodePoints);
        Assert.Null(result.Metadata.Hdr);
        Assert.NotNull(source.Metadata.Hdr);
    }

    [Fact]
    public void TheSourcePeakChangesTheResult()
    {
        using YuvRaster<ushort> source = Smooth(64, 32, ChromaFormat.Yuv420, Pq);
        using YuvRaster<byte> dim = source.ToneMap(hdr: new HdrMetadata { MaxContentLightLevel = 1000 });
        using YuvRaster<byte> bright = source.ToneMap(hdr: new HdrMetadata { MaxContentLightLevel = 4000 });
        using YuvRaster<byte> options = source.ToneMap(options: ColorTransformOptions.Default with { SourcePeakNits = 4000 });
        Assert.NotEqual(0, Error(dim.Y, bright.Y).Max);
        Assert.Equal(0, Error(bright.Y, options.Y).Max);
    }

    [Fact]
    public void TheCodePointsArgumentWinsOverTheMetadata()
    {
        using YuvRaster<ushort> source = Smooth(64, 32, ChromaFormat.Yuv420, Pq);
        using YuvRaster<byte> pq = source.ToneMap();
        using YuvRaster<byte> hlg = source.ToneMap(new ColorCodePoints(9, Hlg, 9, false));
        source.Metadata.CodePoints = new ColorCodePoints(9, Hlg, 9, false);
        using YuvRaster<byte> fromMetadata = source.ToneMap();
        Assert.NotEqual(0, Error(pq.Y, hlg.Y).Max);
        Assert.Equal(0, Error(hlg.Y, fromMetadata.Y).Max);
    }

    [Fact]
    public void TheResultIsTheSameAtAnyThreadCount()
    {
        using YuvRaster<ushort> source = Smooth(203, 101, ChromaFormat.Yuv420, Hlg);
        using YuvRaster<ushort> one = Smooth(203, 101, ChromaFormat.Yuv420, Hlg, EgamiContext.Default with { MaxParallelism = 1 });
        using YuvRaster<byte> a = source.ToneMap(), b = one.ToneMap();
        Assert.Equal(0, Error(a.Y, b.Y).Max);
        Assert.Equal(0, Error(a.U!, b.U!).Max);
        Assert.Equal(0, Error(a.V!, b.V!).Max);
    }

    [Fact]
    public void UnknownColorThrows()
    {
        using YuvRaster<ushort> source = YuvRaster.Create(16, 16, ChromaFormat.Yuv420, 10, YuvColor.Bt2020Limited);
        Assert.Throws<ArgumentException>(() => source.ToneMap());
        Assert.Throws<ArgumentException>(() => source.ToneMap(new ColorCodePoints(2, 2, 2, false)));
    }

    [Theory]
    [InlineData(ChromaFormat.Yuv411)]
    [InlineData(ChromaFormat.Yuv400)]
    public void OtherChromaFormatsThrow(ChromaFormat format)
    {
        using YuvRaster<byte> source = YuvRaster.Create(16, 16, format, YuvColor.Bt709Limited);
        Assert.Throws<NotSupportedException>(() => source.ToneMap(new ColorCodePoints(1, 1, 1, false)));
    }

    [Fact]
    public void ADisposedRasterThrows()
    {
        YuvRaster<byte> source = YuvRaster.Create(16, 16, ChromaFormat.Yuv420, YuvColor.Bt709Limited);
        source.Dispose();
        Assert.Throws<ObjectDisposedException>(() => source.ToneMap(new ColorCodePoints(1, 1, 1, false)));
    }

    /// <summary>A 10-bit BT.2020 picture whose luma and chroma change slowly, from black past the PQ and HLG peaks.</summary>
    private static YuvRaster<ushort> Smooth(int width, int height, ChromaFormat format, byte transfer, EgamiContext? context = null)
    {
        YuvRaster<ushort> raster = YuvRaster.Create(width, height, format, 10, YuvColor.Bt2020Limited, context: context);
        Fill(raster, 4);
        raster.Metadata.CodePoints = new ColorCodePoints(9, transfer, 9, false);
        return raster;
    }

    private static void Fill<T>(YuvRaster<T> raster, int scale)
        where T : unmanaged
    {
        int top = 219 * scale, mid = 128 * scale, low = 16 * scale;
        for (int y = 0; y < raster.Height; y++)
        {
            Span<T> row = raster.Y.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = Sample<T>(low + (top * ((x * 2) + y) / ((raster.Width * 2) + raster.Height)));
            }
        }

        for (int y = 0; y < raster.U!.Height; y++)
        {
            Span<T> u = raster.U.Row(y), v = raster.V!.Row(y);
            for (int x = 0; x < u.Length; x++)
            {
                u[x] = Sample<T>(mid + (int)(100 * scale * Math.Sin((x / 9.0) + (y / 7.0))));
                v[x] = Sample<T>(mid + (int)(100 * scale * Math.Cos((x / 8.0) - (y / 6.0))));
            }
        }
    }

    private static T Sample<T>(int value) => typeof(T) == typeof(byte) ? (T)(object)(byte)value : (T)(object)(ushort)value;

    private static YuvRaster<byte> ThroughRgb<T>(YuvRaster<T> source, ChromaFormat format)
        where T : unmanaged
    {
        using Raster<Rgba16> rgb = source.ToRaster<Rgba16>();
        rgb.Metadata.CodePoints = source.Metadata.CodePoints!.Value with { MatrixCoefficients = 0, FullRange = true };
        using Raster<Rgb8> sdr = rgb.ConvertColor<Rgb8>(ColorProfile.Srgb);
        return YuvRaster.FromRaster(sdr, format, YuvColor.Bt709Limited);
    }

    private static (int Max, double Mean) Error(YuvPlane<byte> a, YuvPlane<byte> b)
    {
        int max = 0;
        long sum = 0, n = 0;
        for (int y = 0; y < a.Height; y++)
        {
            Span<byte> ra = a.Row(y), rb = b.Row(y);
            for (int x = 0; x < ra.Length; x++)
            {
                int d = Math.Abs(ra[x] - rb[x]);
                (max, sum, n) = (Math.Max(max, d), sum + d, n + 1);
            }
        }

        return (max, (double)sum / n);
    }
}
