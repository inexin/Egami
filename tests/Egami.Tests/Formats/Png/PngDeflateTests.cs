using Egami.Compression;
using Egami.Formats;
using Egami.Formats.Png;
using Egami.Pixels;
using Egami.Tests.Compression;

namespace Egami.Tests.Formats.Png;

/// <summary>
/// The PNG writer's own Deflate: the image data is a valid zlib stream at every level and strategy, a whole-stream save is
/// byte for byte libdeflate's output for the filtered rows, and chunked saves stay close to it in size.
/// </summary>
public class PngDeflateTests
{
    private static readonly ReaderOptions Strict = new() { Recovery = RecoveryMode.Strict };

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(12)]
    public void ImageDataIsAValidZlibStreamAtEveryLevel(int level)
    {
        using Raster<Rgba8> raster = Photo(300, 200, 1);
        foreach (PngCompressionStrategy strategy in Enum.GetValues<PngCompressionStrategy>())
        {
            byte[] file = PngWriterTests.Save(raster, new PngWriterOptions { CompressionLevel = level, CompressionStrategy = strategy });
            DeflateStreamChecker.Result result = DeflateStreamChecker.CheckZLib(Idat(file));
            Assert.Equal(200 * ((300 * 4) + 1), result.Data.Length);
            using Raster<Rgba8> loaded = Raster.Load<Rgba8>(file, options: Strict);
            for (int y = 0; y < raster.Height; y++)
            {
                Assert.True(raster.Row(y).SequenceEqual(loaded.Row(y)), $"level {level} {strategy} row {y}");
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(9)]
    [InlineData(12)]
    public void WholeStreamSaveIsLibdeflatesOutput(int level)
    {
        // 1.2 MP of RGBA, more than the default chunk, so only the whole-stream setting gives one libdeflate call.
        using Raster<Rgba8> raster = Photo(1100, 1100, 1);
        byte[] file = PngWriterTests.Save(raster, new PngWriterOptions { CompressionLevel = level, CompressionChunkSize = DeflateWriteStream.WholeStream });
        byte[] idat = Idat(file);
        byte[] filtered = DeflateStreamChecker.CheckZLib(idat).Data;
        Assert.True(filtered.Length > DeflateWriteStream.DefaultChunkSize);
        DeflateCompressor compressor = new(level);
        byte[] expected = new byte[DeflateCompressor.GetMaxCompressedLength(filtered.Length)];
        Assert.Equal(expected.AsSpan(0, compressor.Compress(filtered, expected)).ToArray(), idat);
    }

    [Fact]
    public void SmallImagesAreLibdeflatesOutputAtTheDefaultChunkSize()
    {
        using Raster<Rgba8> raster = Photo(120, 90, 1);
        byte[] idat = Idat(PngWriterTests.Save(raster));
        byte[] filtered = DeflateStreamChecker.CheckZLib(idat).Data;
        DeflateCompressor compressor = new(6);
        byte[] expected = new byte[DeflateCompressor.GetMaxCompressedLength(filtered.Length)];
        Assert.Equal(expected.AsSpan(0, compressor.Compress(filtered, expected)).ToArray(), idat);
    }

    [Fact]
    public void ChunkedSavesAreValidAndStayCloseToTheWholeStreamSize()
    {
        using Raster<Rgba8> raster = Photo(1100, 1100, 1);
        byte[] whole = PngWriterTests.Save(raster, new PngWriterOptions { CompressionChunkSize = DeflateWriteStream.WholeStream });
        foreach (int chunk in new[] { DeflateWriteStream.MinChunkSize, 200_000, DeflateWriteStream.DefaultChunkSize })
        {
            byte[] file = PngWriterTests.Save(raster, new PngWriterOptions { CompressionChunkSize = chunk });
            Assert.Equal(DeflateStreamChecker.CheckZLib(Idat(whole)).Data, DeflateStreamChecker.CheckZLib(Idat(file)).Data);
            Assert.True(file.Length <= whole.Length * 1.01, $"{chunk}: {file.Length} against {whole.Length}");
            using Raster<Rgba8> loaded = Raster.Load<Rgba8>(file, options: Strict);
            Assert.True(raster.Row(1099).SequenceEqual(loaded.Row(1099)));
        }
    }

    [Fact]
    public void RunLengthAndHuffmanOnlyKeepTheirStrategies()
    {
        using Raster<Rgba8> flat = Raster.Create(400, 400, new Rgba8(10, 20, 30, 255));
        byte[] standard = PngWriterTests.Save(flat, new PngWriterOptions { CompressionStrategy = PngCompressionStrategy.Standard });
        byte[] runs = PngWriterTests.Save(flat, new PngWriterOptions { CompressionStrategy = PngCompressionStrategy.RunLengthEncoding });
        byte[] huffman = PngWriterTests.Save(flat, new PngWriterOptions { CompressionStrategy = PngCompressionStrategy.HuffmanOnly });
        byte[] auto = PngWriterTests.Save(flat, new PngWriterOptions { CompressionStrategy = PngCompressionStrategy.Auto });
        byte[] filtered = PngWriterTests.Save(flat, new PngWriterOptions { CompressionStrategy = PngCompressionStrategy.Filtered });

        // Auto, Standard and Filtered are the level's parser; run-length finds the runs; literals only cannot.
        Assert.Equal(standard, auto);
        Assert.Equal(standard, filtered);
        Assert.True(runs.Length < 3_000, $"{runs.Length}"); // runs stop at each row's filter byte
        Assert.True(huffman.Length > 50_000, $"{huffman.Length}"); // at least a bit a byte
        Assert.True(standard.Length < 3_000, $"{standard.Length}");
    }

    [Fact]
    public void ParallelBandsGiveTheSameBytesAtEveryThreadCountAndRoundTrip()
    {
        using Raster<Rgba8> raster = Photo(700, 700, 1);
        byte[]? first = null;
        foreach (int threads in new[] { 1, 2, 3, 8 })
        {
            using Raster<Rgba8> source = Raster.Create<Rgba8>(700, 700, EgamiContext.Default with { MaxParallelism = threads });
            for (int y = 0; y < 700; y++)
            {
                raster.Row(y).CopyTo(source.Row(y));
            }

            byte[] file = PngWriterTests.Save(source, new PngWriterOptions { ParallelCompression = true, ParallelThreshold = 0, ParallelBandSize = 150_000 });
            first ??= file;
            Assert.Equal(first, file);
        }

        Assert.Equal(700 * ((700 * 4) + 1), DeflateStreamChecker.CheckZLib(Idat(first!)).Data.Length);
        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(first!, options: Strict);
        for (int y = 0; y < raster.Height; y++)
        {
            Assert.True(raster.Row(y).SequenceEqual(loaded.Row(y)), $"row {y}");
        }
    }

    /// <summary>The image data of a file: its IDAT chunks joined.</summary>
    private static byte[] Idat(byte[] png)
    {
        using MemoryStream joined = new();
        int at = 8;
        while (at < png.Length)
        {
            int length = (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
            if (png[at + 4] == (byte)'I' && png[at + 5] == (byte)'D' && png[at + 6] == (byte)'A' && png[at + 7] == (byte)'T')
            {
                joined.Write(png, at + 8, length);
            }

            at += 12 + length;
        }

        return joined.ToArray();
    }

    /// <summary>A smooth image with noise, so filters and matches both matter.</summary>
    private static Raster<Rgba8> Photo(int width, int height, int threads)
    {
        Random random = new(42);
        Raster<Rgba8> raster = Raster.Create<Rgba8>(width, height, EgamiContext.Default with { MaxParallelism = threads });
        for (int y = 0; y < height; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = new Rgba8((byte)(x + random.Next(4)), (byte)(y * 2), (byte)((x + y) / 2), (byte)(255 - random.Next(2)));
            }
        }

        return raster;
    }
}
