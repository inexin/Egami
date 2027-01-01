using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Png;
using Egami.Pixels;

namespace Egami.Tests.Streaming;

/// <summary>A frame ReadFrame&lt;TPixel&gt;() makes holds the file's pixels or clear ones, however much was read before.</summary>
public class ReadNewFrameTests
{
    [Fact]
    public void RowsReadBeforeAreLeftClear()
    {
        byte[] data = Png();
        using (Raster<Rgba8> used = Raster.Create(64, 64, new Rgba8(99, 88, 77, 255)))
        {
        }

        using RasterDecoder decoder = RasterDecoder.Open(new MemoryStream(data));
        decoder.SkipRows(10);
        using Raster<Rgba8> frame = decoder.ReadFrame<Rgba8>()!;
        for (int y = 0; y < 64; y++)
        {
            Assert.Equal(y < 10 ? default : new Rgba8(1, 2, (byte)y, 255), frame.GetPixel(5, y));
        }
    }

    [Fact]
    public void AnIncrementalFrameKeepsTheRowsOfEarlierCalls()
    {
        byte[] data = Png();
        using RasterDecoder decoder = RasterDecoder.OpenIncremental();
        decoder.Append(data.AsSpan(0, data.Length / 2));
        Assert.Null(decoder.ReadFrame<Rgba8>());
        using (Raster<Rgba8> used = Raster.Create(64, 64, new Rgba8(99, 88, 77, 255)))
        {
        }

        decoder.Append(data.AsSpan(data.Length / 2));
        decoder.EndOfInput();
        using Raster<Rgba8> frame = decoder.ReadFrame<Rgba8>()!;
        for (int y = 0; y < 64; y++)
        {
            Assert.Equal(new Rgba8(1, 2, (byte)y, 255), frame.GetPixel(5, y));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AGrayFrameConvertedToAnotherSpaceCarriesItsGrayProfile(bool incremental)
    {
        using MemoryStream file = new();
        using (Raster<Gray8> gray = Raster.Create(8, 8, new Gray8(100)))
        {
            gray.Save(file, PngFormat.Info);
        }

        ReaderOptions options = new() { ConvertColorTo = ColorProfile.DisplayP3 };
        using RasterDecoder decoder = incremental ? RasterDecoder.OpenIncremental(options: options) : RasterDecoder.Open(new MemoryStream(file.ToArray()), options: options);
        if (incremental)
        {
            decoder.Append(file.ToArray());
            decoder.EndOfInput();
        }

        using Raster<Gray8> frame = decoder.ReadFrame<Gray8>()!;

        Assert.Equal(ColorModel.Gray, ColorProfile.FromIcc(frame.Metadata.IccProfile.Span).Model);
    }

    private static byte[] Png()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(64, 64);
        for (int y = 0; y < 64; y++)
        {
            raster.Row(y).Fill(new Rgba8(1, 2, (byte)y, 255));
        }

        using MemoryStream file = new();
        raster.Save(file, "png", new PngWriterOptions { CompressionLevel = 0 });
        return file.ToArray();
    }
}
