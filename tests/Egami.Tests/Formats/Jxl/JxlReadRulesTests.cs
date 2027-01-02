using System.Buffers.Binary;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Jpeg;
using Egami.Formats.Jxl;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jxl;

/// <summary>What the JPEG XL reader takes, refuses and gives back.</summary>
public class JxlReadRulesTests
{
    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.3, -0.1)]
    public void AGrayWhitePointThatIsNoColorIsCorrupt(double x, double y)
    {
        JxlColorEncoding encoding = new() { ColorSpace = JxlColorSpace.Gray, WhitePoint = 2, WhiteXy = (x, y) };
        Assert.Throws<CorruptDataException>(() => JxlColor.Profile(encoding, null));
    }

    [Fact]
    public void ACancelledLoadDoesNotDecodeTheGainMap()
    {
        using Raster<RgbaF32> hdr = Raster.Create<RgbaF32>(32, 32, new RgbaF32(2, 1, 0.5f, 1));
        hdr.Metadata.ColorSpace = ColorSpaceHint.Linear;
        using MemoryStream stream = new();
        hdr.Save(stream, JxlFormat.Info, new JxlWriterOptions { GainMap = new GainMapOptions() });
        byte[] file = stream.ToArray();
        int at = file.AsSpan().IndexOf("jhgm"u8);
        byte[] bundle = file[(at + 4)..(at - 4 + (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at - 4)))];

        Assert.ThrowsAny<OperationCanceledException>(() => JxlGainMap.Read(EgamiContext.Default, bundle, new RasterMetadata(), new CancellationToken(canceled: true)));
    }

    [Fact]
    public void OneThreadStopsBetweenPieces()
    {
        using CancellationTokenSource source = new();
        int ran = 0;
        JxlParallel parallel = new(1, source.Token);

        Assert.Throws<OperationCanceledException>(() => parallel.For(10, _ =>
        {
            ran++;
            source.Cancel();
        }));
        Assert.Equal(1, ran);
    }

    [Fact]
    public void AJpegWithAFifthQuantizationTableIsUnsupported()
    {
        using Raster<Rgb8> image = Raster.Create<Rgb8>(16, 16, new Rgb8(30, 60, 90));
        using MemoryStream stream = new();
        image.Save(stream, JpegFormat.Info);
        byte[] jpeg = stream.ToArray();

        // The tables again, twice over, before the scan.
        int dqt = jpeg.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xDB]);
        int sos = jpeg.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xDA]);
        byte[] segment = jpeg[dqt..(dqt + 2 + BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(dqt + 2)))];
        byte[] many = [.. jpeg[..sos], .. segment, .. segment, .. segment, .. segment, .. jpeg[sos..]];

        Assert.Throws<UnsupportedFormatException>(() => JxlImage.RecompressJpeg(new MemoryStream(many), Stream.Null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(12)]
    [InlineData(16)]
    public void StoredSamplesGiveTheAlphaChannelAtItsOwnDepth(int bits)
    {
        int max = (1 << bits) - 1;
        using Raster<Rgb8> image = Raster.Create<Rgb8>(16, 8, new Rgb8(1, 2, 3));
        using Raster<GrayF32> alpha = Raster.Create<GrayF32>(16, 8);
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                alpha.Row(y)[x] = new GrayF32((float)((x + (16 * y)) * 37 % (max + 1)) / max);
            }
        }

        using MemoryStream stream = new();
        image.Save(stream, JxlFormat.Info, new JxlWriterOptions { Lossless = true, ExtraChannels = [new JxlExtraChannelImage(new JxlExtraChannel { Kind = JxlExtraChannelKind.Alpha, BitsPerSample = bits }, alpha)] });
        stream.Position = 0;

        SampleImage samples = SampleImage.Load(stream);

        Assert.Equal(bits, samples.Components[3].Precision);
        Assert.Equal(8, samples.Components[0].Precision);
        for (int y = 0; y < 8; y++)
        {
            ReadOnlySpan<int> row = samples.Row(y);
            for (int x = 0; x < 16; x++)
            {
                Assert.Equal((x + (16 * y)) * 37 % (max + 1), row[(x * 4) + 3]);
                Assert.Equal(3, row[(x * 4) + 2]);
            }
        }
    }

    [Theory]
    [InlineData(10, 16)]
    [InlineData(12, 16)]
    [InlineData(10, 12)]
    [InlineData(4, 8)]
    [InlineData(1, 8)]
    [InlineData(1, 2)]
    [InlineData(8, 12)]
    [InlineData(12, 10)]
    [InlineData(16, 8)]
    public void StoredSamplesKeepColorAndAlphaAtDifferentDepths(int colorBits, int alphaBits)
    {
        Random random = new(7);
        int[] Plane(int bits) => [.. Enumerable.Range(0, 64 * 64).Select(_ => random.Next(1 << bits))];
        int[][] planes = [Plane(colorBits), Plane(colorBits), Plane(colorBits), Plane(alphaBits)];
        byte[] file = JxlLosslessEncoder.Encode(new JxlEncodeInput
        {
            Width = 64,
            Height = 64,
            Color = [.. planes[..3].Select(p => (int[])p.Clone())],
            Alpha = (int[])planes[3].Clone(),
            BitDepth = new JxlBitDepth(colorBits, 0),
            AlphaBitDepth = new JxlBitDepth(alphaBits, 0),
        });

        SampleImage samples = SampleImage.Load(new MemoryStream(file));

        Assert.Equal(colorBits, samples.Components[0].Precision);
        Assert.Equal(alphaBits, samples.Components[3].Precision);
        for (int y = 0; y < 64; y++)
        {
            ReadOnlySpan<int> row = samples.Row(y);
            for (int x = 0; x < 64 * 4; x++)
            {
                Assert.Equal(planes[x % 4][(y * 64) + (x / 4)], row[x]);
            }
        }
    }

    [Fact]
    public void AVarDctFrameSkippedWhileProgressiveCountsAsVarDct()
    {
        using Raster<Rgb8> image = Raster.Create<Rgb8>(64, 64, new Rgb8(200, 30, 60));
        using MemoryStream stream = new();
        image.Save(stream, JxlFormat.Info, new JxlWriterOptions { Lossless = false, LossyMode = JxlLossyMode.Rgb });
        byte[] file = stream.ToArray();

        // The frame header starts after the image header: all_default (one bit), then the frame type (two bits) set to 3.
        JxlBitReader reader = new(file, 0, file.Length);
        JxlImageHeader.Read(reader, SafetyLimits.Default);
        reader.ZeroPadToByte();
        int at = (int)(reader.BitPosition / 8);
        Assert.Equal(0, file[at] & 7);
        file[at] |= 6;

        using Raster loaded = Raster.Load(file);

        Assert.True(((JxlDetails)loaded.Metadata.FormatDetails!).IsVarDct);
    }

    [Fact]
    public void FloatAlphaHasNoStoredSamples()
    {
        using Raster<Rgb8> image = Raster.Create<Rgb8>(8, 8);
        using Raster<GrayF32> alpha = Raster.Create<GrayF32>(8, 8, new GrayF32(0.5f));
        using MemoryStream stream = new();
        image.Save(stream, JxlFormat.Info, new JxlWriterOptions { Lossless = true, ExtraChannels = [new JxlExtraChannelImage(new JxlExtraChannel { Kind = JxlExtraChannelKind.Alpha, BitsPerSample = 16, ExponentBits = 5 }, alpha)] });
        stream.Position = 0;

        Assert.Throws<NotSupportedException>(() => SampleImage.Load(stream));
    }
}
