using Egami.Formats.Extended.Raw;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>
/// JPEG XL raw data in DNGs Egami writes, laid out as Adobe DNG Converter lays it out: a colour filter array in fields (DNG
/// 1.7.1's RowInterleaveFactor and ColumnInterleaveFactor), lossless or lossy behind a curve an OpcodeList2 MapPolynomial
/// undoes, with the JXLDistance and JXLEffort tags.
/// </summary>
public class DngJxlWriterTests
{
    private static readonly RawReaderOptions Mosaic = new() { Output = RawOutput.Mosaic };

    private static EgamiContext Context => TestImages.Context;

    /// <summary>A smooth Bayer scene with noise, a black pattern, an active area and a crop, like a camera's.</summary>
    private static DngFile Bayer(int width = 96, int height = 72, int seed = 1)
    {
        Random random = new(seed);
        return new DngFile
        {
            Width = width,
            Height = height,
            Black = [512, 514, 516, 518],
            BlackRepeat = [2, 2],
            White = 16383,
            ActiveArea = [2, 4, height - 2, width - 4],
            Crop = [2, 2, width - 12, height - 8],
            Neutral = [0.5, 1, 0.7],
        }.Fill((x, y, _) => Math.Clamp(700 + (int)(6000 * (0.5 + (0.5 * Math.Sin(x / 9.0) * Math.Cos(y / 7.0)))) + ((x & 1) * 900) + ((y & 1) * 400) + random.Next(-30, 31), 0, 16383));
    }

    private static byte[] Convert(byte[] raw, DngWriterOptions options, EgamiContext? context = null)
    {
        using MemoryStream input = new(raw);
        using MemoryStream output = new();
        RawFormat.ConvertToDng(input, output, options, context ?? Context);
        return output.ToArray();
    }

    private static RawDetails Details(byte[] dng)
    {
        using Raster mosaic = Raster.Load(dng, Context, Mosaic);
        return Assert.IsType<RawDetails>(mosaic.Metadata.FormatDetails);
    }

    private static void SameMosaic(byte[] a, byte[] b)
    {
        using Raster<Gray16> first = Raster.Load<Gray16>(a, Context, Mosaic);
        using Raster<Gray16> second = Raster.Load<Gray16>(b, Context, Mosaic);
        Assert.Equal((first.Width, first.Height), (second.Width, second.Height));
        for (int y = 0; y < first.Height; y++)
        {
            Assert.True(first.Row(y).SequenceEqual(second.Row(y)), $"Row {y} differs.");
        }
    }

    private static double DevelopPsnr(byte[] a, byte[] b)
    {
        using Raster<Rgb16> first = Raster.Load<Rgb16>(a, Context);
        using Raster<Rgb16> second = Raster.Load<Rgb16>(b, Context);
        Assert.Equal((first.Width, first.Height), (second.Width, second.Height));
        Assert.Empty(second.Metadata.Warnings);
        return Raster.Compare(first, second).Overall.Psnr;
    }

    [Fact]
    public void LosslessStoresABayerInTwoByTwoFields()
    {
        byte[] raw = Bayer().Build();
        byte[] dng = Convert(raw, new DngWriterOptions { Compression = DngCompression.JpegXl, Preview = DngPreview.None });
        SameMosaic(raw, dng);
        RawDetails details = Details(dng);
        Assert.Equal(52546, details.Compression);
        Assert.Equal(new Version(1, 7, 1, 0), details.DngVersion);
        foreach (int tag in new[] { 50975, 52547, 52553, 52554 })
        {
            Assert.True(DngInterleaveTests.HasTag(dng, tag), $"Tag {tag} is missing.");
        }

        // The decode speed is not a setting of Egami's encoder, so the file does not claim one.
        Assert.False(DngInterleaveTests.HasTag(dng, 52555));
    }

    [Fact]
    public void LosslessStoresASixBySixPatternInSixFields()
    {
        // An X-Trans-like 6 × 6 pattern: six fields each way, as Adobe stores X-Trans.
        DngFile dng = new DngFile
        {
            Width = 50,
            Height = 38,
            Cfa = [1, 1, 0, 1, 1, 2, 1, 1, 2, 1, 1, 0, 2, 0, 1, 0, 2, 1, 1, 1, 2, 1, 1, 0, 1, 1, 0, 1, 1, 2, 0, 2, 1, 2, 0, 1],
        }.Fill((x, y, _) => ((x * 977) + (y * 331) + ((x % 3) * 4000)) % 65536);
        byte[] raw = dng.Build();
        foreach (float distance in new[] { 0f, 0.5f })
        {
            // Lossy leaves a pattern other than 2 × 2 lossless, as Adobe does.
            byte[] converted = Convert(raw, new DngWriterOptions { Compression = DngCompression.JpegXl, JxlDistance = distance, Preview = DngPreview.None });
            SameMosaic(raw, converted);
            Assert.True(DngInterleaveTests.HasTag(converted, 52547));
        }
    }

    [Fact]
    public void LosslessLinearRawIsNotInterleaved()
    {
        DngFile linear = new DngFile { Width = 40, Height = 30, LinearRaw = true }.Fill((x, y, s) => ((x * 1500) + (y * 900) + (s * 7000)) % 65536);
        byte[] raw = linear.Build();
        byte[] dng = Convert(raw, new DngWriterOptions { Compression = DngCompression.JpegXl, Preview = DngPreview.None });
        using Raster<Rgb16> a = Raster.Load<Rgb16>(raw, Context, Mosaic);
        using Raster<Rgb16> b = Raster.Load<Rgb16>(dng, Context, Mosaic);
        Assert.True(double.IsPositiveInfinity(Raster.Compare(a, b).Overall.Psnr));
        Assert.Equal(new Version(1, 7, 0, 0), Details(dng).DngVersion);
        Assert.False(DngInterleaveTests.HasTag(dng, 50975));
        Assert.False(DngInterleaveTests.HasTag(dng, 52547));
    }

    [Fact]
    public void LossyBayerIsPaddedToWholeTilesOfOneColour()
    {
        DngFile source = Bayer(300, 220);
        source.Opcodes2 = new OpcodeList().Add(12, p => p.Area(0, 0, 4, 4).U32(0, 1, 1, 1).U32(4).F32(1, 1, 1, 1)).Build();
        byte[] raw = source.Build();
        byte[] lossless = Convert(raw, new DngWriterOptions { Compression = DngCompression.JpegXl, Preview = DngPreview.None });
        byte[] lossy = Convert(raw, new DngWriterOptions { Compression = DngCompression.JpegXl, JxlDistance = 0.5f, TileSize = 64, Preview = DngPreview.None });
        Assert.True(lossy.Length < lossless.Length, $"Lossy {lossy.Length} B, lossless {lossless.Length} B.");

        // The active area (292 × 216) in two fields of whole 64-pixel tiles: 2 × 3 × 64 by 2 × 2 × 64, centred.
        RawDetails a = Details(raw), b = Details(lossy);
        Assert.Equal(new Rect(46, 20, 292, 216), b.ActiveArea);
        Assert.Equal(a.CropArea with { X = a.CropArea.X - a.ActiveArea.X, Y = a.CropArea.Y - a.ActiveArea.Y }, b.CropArea with { X = b.CropArea.X - 46, Y = b.CropArea.Y - 20 });
        Assert.Equal(a.CfaPattern, b.CfaPattern);
        Assert.Equal([0.0], b.BlackLevels);
        Assert.Equal([65535.0], b.WhiteLevels);

        // The curve's MapPolynomial comes first in OpcodeList2, ahead of the source's own opcode.
        Assert.Equal((2, 8), b.Opcodes[0]);
        Assert.Contains((2, 12), b.Opcodes);
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(lossy, Context, Mosaic);
        Assert.Equal((384, 256), (mosaic.Width, mosaic.Height));
        double psnr = DevelopPsnr(raw, lossy);
        Assert.True(psnr > 40, $"PSNR {psnr:F1} dB");
    }

    [Fact]
    public void LossyKeepsSamplesBelowBlack()
    {
        // Noise below the black level: the stored black rises above 0 so the curve can hold it, as Adobe writes some cameras.
        DngFile source = Bayer(128, 96, seed: 3);
        source.Black = [600];
        source.BlackRepeat = [1, 1];
        for (int i = 0; i < 200; i++)
        {
            source.Samples[(i * 37) % source.Samples.Length] = 560;
        }

        byte[] raw = source.Build();
        byte[] lossy = Convert(raw, new DngWriterOptions { Compression = DngCompression.JpegXl, JxlDistance = 0.3f, Preview = DngPreview.None });
        RawDetails details = Details(lossy);
        Assert.True(details.BlackLevels[0] > 0, $"Black {details.BlackLevels[0]}");
        double psnr = DevelopPsnr(raw, lossy);
        Assert.True(psnr > 40, $"PSNR {psnr:F1} dB");
    }

    [Fact]
    public void LossyLinearRawHasACurvePerPlane()
    {
        DngFile linear = new DngFile { Width = 120, Height = 90, LinearRaw = true, White = 16383 }
            .Fill((x, y, s) => 200 + (int)(5000 * (1 + Math.Sin((x + (s * 20)) / 11.0) * Math.Cos(y / 13.0))));
        byte[] raw = linear.Build();
        byte[] lossy = Convert(raw, new DngWriterOptions { Compression = DngCompression.JpegXl, JxlDistance = 0.5f, Preview = DngPreview.None });
        RawDetails details = Details(lossy);
        Assert.Equal(new Version(1, 7, 0, 0), details.DngVersion);
        Assert.Equal(3, details.Opcodes.Count(o => o == (2, 8)));
        Assert.False(DngInterleaveTests.HasTag(lossy, 50975));
        double psnr = DevelopPsnr(raw, lossy);
        Assert.True(psnr > 40, $"PSNR {psnr:F1} dB");
    }

    [Fact]
    public void OneThreadWritesTheSameFileAsMany()
    {
        byte[] raw = Bayer(200, 150).Build();
        foreach (float distance in new[] { 0f, 0.5f })
        {
            DngWriterOptions options = new() { Compression = DngCompression.JpegXl, JxlDistance = distance, TileSize = 32, Preview = DngPreview.None };
            byte[] serial = Convert(raw, options, Context with { MaxParallelism = 1 });
            byte[] parallel = Convert(raw, options, Context with { MaxParallelism = 8 });
            Assert.Equal(serial, parallel);
        }
    }

    [Theory]
    [InlineData(1793, 464)]
    [InlineData(1920, 480)]
    [InlineData(1984, 496)]
    [InlineData(1792, 896)]
    [InlineData(4224, 704)]
    public void LossyPaddingFindsATileForEveryAxis(int length, int tile)
    {
        // A field of 897 to 992 pixels fits no tile from 512 to 896, so it takes two smaller ones.
        Assert.Equal(tile, DngWriter.Pad(length, null).Tile);
        for (int n = 32; n <= 20000; n++)
        {
            (int size, int offset, int t) = DngWriter.Pad(n, null);
            Assert.True(size >= n && size < int.MaxValue && t > 0 && size % (2 * t) == 0 && offset >= 0, $"Length {n}: size {size}, tile {t}.");
        }
    }

    [Theory]
    [InlineData(0.05f)]
    [InlineData(-1f)]
    [InlineData(25.5f)]
    [InlineData(float.NaN)]
    public void DistancesOutsideTheRangeAreRefused(float distance) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new DngWriterOptions { JxlDistance = distance });

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void EffortsOutsideTheTagsRangeAreRefused(int effort) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new DngWriterOptions { JxlEffort = effort });
}
