using System.IO.Compression;

using Egami.Compression;

namespace Egami.Tests.Compression;

/// <summary>
/// DeflateWriteStream: a stream of at most one chunk is byte for byte what DeflateCompressor writes (libdeflate's output), a
/// longer one is a valid stream whose chunks join with no padding, and the bytes depend on the data and the settings only.
/// </summary>
public class DeflateWriteStreamTests
{
    private static readonly string Inputs = Path.Combine(AppContext.BaseDirectory, "images", "deflate");

    private static readonly string[] InputNames =
    [
        "empty.bin", "one-byte.bin", "hello.txt", "constant-0.bin", "random-2k.bin", "random-100k.bin", "zeros-200k.bin",
        "runs.bin", "distance-32k.bin", "text.txt", "png-photo.bin", "png-graphics.bin", "tiff-float.bin", "mixed.bin",
    ];

    public static TheoryData<string, int, DeflateFormat> SingleChunkCases()
    {
        TheoryData<string, int, DeflateFormat> data = [];
        foreach (string input in InputNames)
        {
            for (int level = DeflateCompressor.MinLevel; level <= DeflateCompressor.MaxLevel; level++)
            {
                data.Add(input, level, level % 3 == 0 ? DeflateFormat.Gzip : level % 3 == 1 ? DeflateFormat.ZLib : DeflateFormat.Raw);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SingleChunkCases))]
    public void OneChunkIsLibdeflatesOutput(string input, int level, DeflateFormat format)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Inputs, input));
        byte[] expected = OneShot(data, level, format);

        // Written whole, and in pieces of odd sizes.
        Assert.Equal(expected, Stream(data, level, format, DeflateWriteStream.DefaultChunkSize, data.Length));
        Assert.Equal(expected, Stream(data, level, format, DeflateWriteStream.DefaultChunkSize, 997));
        Assert.Equal(expected, Stream(data, level, format, DeflateWriteStream.WholeStream, 1 << 16));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(9)]
    [InlineData(12)]
    public void WholeStreamIsLibdeflatesOutputAtAnySize(int level)
    {
        byte[] data = MixedData(5 << 20, 1);
        Assert.Equal(OneShot(data, level, DeflateFormat.ZLib), Stream(data, level, DeflateFormat.ZLib, DeflateWriteStream.WholeStream, 1 << 17));
    }

    [Fact]
    public void ExactlyOneChunkIsLibdeflatesOutput()
    {
        byte[] data = MixedData(DeflateWriteStream.MinChunkSize, 2);
        Assert.Equal(OneShot(data, 6, DeflateFormat.ZLib), Stream(data, 6, DeflateFormat.ZLib, DeflateWriteStream.MinChunkSize, 5000));

        // One byte more starts a second chunk, whose history is the first.
        data = MixedData(DeflateWriteStream.MinChunkSize + 1, 2);
        byte[] chunked = Stream(data, 6, DeflateFormat.ZLib, DeflateWriteStream.MinChunkSize, 5000);
        Assert.Equal(data, DeflateStreamChecker.CheckZLib(chunked).Data);
    }

    public static TheoryData<int, DeflateFormat> ChunkedCases()
    {
        TheoryData<int, DeflateFormat> data = [];
        for (int level = DeflateCompressor.MinLevel; level <= DeflateCompressor.MaxLevel; level++)
        {
            data.Add(level, (DeflateFormat)(level % 3));
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ChunkedCases))]
    public void ChunkedStreamsAreValidAndDecode(int level, DeflateFormat format)
    {
        // Mixed data so blocks of every kind and matches back across the chunk edges occur; 64 KiB chunks make many edges.
        byte[] data = MixedData(level >= 10 ? 400_000 : 1_000_003, level);
        byte[] stream = Stream(data, level, format, DeflateWriteStream.MinChunkSize, 12_345);
        DeflateStreamChecker.Result result = format switch
        {
            DeflateFormat.Raw => DeflateStreamChecker.CheckRaw(stream),
            DeflateFormat.ZLib => DeflateStreamChecker.CheckZLib(stream),
            _ => DeflateStreamChecker.CheckGzip(stream),
        };
        Assert.Equal(data, result.Data);
        Assert.Equal(data, Inflate(stream, format));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(12)]
    public void BytesDoNotDependOnWriteSizes(int level)
    {
        byte[] data = MixedData(300_000, 3);
        byte[] reference = Stream(data, level, DeflateFormat.ZLib, DeflateWriteStream.MinChunkSize, data.Length);
        foreach (int piece in new[] { 1, 3, 255, 4096, 65535, 65536, 65537, 100_001 })
        {
            Assert.Equal(reference, Stream(data, level, DeflateFormat.ZLib, DeflateWriteStream.MinChunkSize, piece));
        }

        // Writing byte by byte through WriteByte.
        using MemoryStream output = new();
        using (DeflateWriteStream stream = new(output, level, DeflateFormat.ZLib, DeflateWriteStream.MinChunkSize, leaveOpen: true))
        {
            foreach (byte b in data.AsSpan(0, 5000))
            {
                stream.WriteByte(b);
            }

            stream.Write(data.AsSpan(5000));
        }

        Assert.Equal(reference, output.ToArray());
    }

    [Fact]
    public void HistoryKeepsChunkedOutputNearWholeStreamSize()
    {
        // Text and graphics repeat across chunk edges, so the history matters: without it each 64 KiB chunk starts empty.
        foreach (string input in new[] { "text.txt", "png-graphics.bin", "png-photo.bin" })
        {
            byte[] one = File.ReadAllBytes(Path.Combine(Inputs, input));
            byte[] data = new byte[one.Length * Math.Max(1, 600_000 / one.Length)];
            for (int at = 0; at < data.Length; at += one.Length)
            {
                one.AsSpan(0, Math.Min(one.Length, data.Length - at)).CopyTo(data.AsSpan(at));
            }

            int whole = Stream(data, 6, DeflateFormat.ZLib, DeflateWriteStream.WholeStream, 1 << 16).Length;
            int chunked = Stream(data, 6, DeflateFormat.ZLib, DeflateWriteStream.MinChunkSize, 1 << 16).Length;
            Assert.True(chunked <= whole * 1.03 + 64, $"{input}: {chunked} bytes in 64 KiB chunks, {whole} whole");
        }
    }

    [Fact]
    public void TinyFinalChunksAreValid()
    {
        // The last chunk too short to load history, and an empty tail after full chunks.
        for (int extra = 0; extra <= 12; extra++)
        {
            byte[] data = MixedData((2 * DeflateWriteStream.MinChunkSize) + extra, extra);
            foreach (int level in new[] { 0, 1, 3, 6, 11 })
            {
                byte[] stream = Stream(data, level, DeflateFormat.ZLib, DeflateWriteStream.MinChunkSize, 30_000);
                Assert.Equal(data, DeflateStreamChecker.CheckZLib(stream).Data);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StrategiesWriteValidStreams(bool huffmanOnly)
    {
        DeflateStrategy strategy = huffmanOnly ? DeflateStrategy.HuffmanOnly : DeflateStrategy.RunLength;
        foreach (string input in InputNames)
        {
            byte[] data = File.ReadAllBytes(Path.Combine(Inputs, input));
            using MemoryStream output = new();
            using (DeflateWriteStream stream = new(output, 1, strategy, DeflateFormat.ZLib, DeflateWriteStream.MinChunkSize, leaveOpen: true))
            {
                stream.Write(data);
            }

            Assert.Equal(data, DeflateStreamChecker.CheckZLib(output.ToArray()).Data);
        }

        // Long data in several chunks.
        byte[] big = MixedData(500_000, 9);
        using MemoryStream chunked = new();
        using (DeflateWriteStream stream = new(chunked, 1, strategy, DeflateFormat.ZLib, DeflateWriteStream.MinChunkSize, leaveOpen: true))
        {
            stream.Write(big);
        }

        Assert.Equal(big, DeflateStreamChecker.CheckZLib(chunked.ToArray()).Data);
    }

    [Fact]
    public void HuffmanOnlyFindsNoMatchesAndRunLengthFindsRuns()
    {
        byte[] zeros = new byte[100_000];
        using MemoryStream huffman = new();
        using (DeflateWriteStream stream = new(huffman, 1, DeflateStrategy.HuffmanOnly, DeflateFormat.Raw, DeflateWriteStream.MinChunkSize, leaveOpen: true))
        {
            stream.Write(zeros);
        }

        using MemoryStream runs = new();
        using (DeflateWriteStream stream = new(runs, 1, DeflateStrategy.RunLength, DeflateFormat.Raw, DeflateWriteStream.MinChunkSize, leaveOpen: true))
        {
            stream.Write(zeros);
        }

        Assert.True(huffman.Length > 10_000, $"{huffman.Length}");
        Assert.True(runs.Length < 200, $"{runs.Length}");
    }

    [Fact]
    public async Task AsyncWritesMatchSyncWrites()
    {
        byte[] data = MixedData(400_000, 5);
        byte[] expected = Stream(data, 6, DeflateFormat.Gzip, DeflateWriteStream.MinChunkSize, 20_000);
        using MemoryStream output = new();
        await using (DeflateWriteStream stream = new(output, 6, DeflateFormat.Gzip, DeflateWriteStream.MinChunkSize, leaveOpen: true))
        {
            for (int at = 0; at < data.Length; at += 20_000)
            {
                await stream.WriteAsync(data.AsMemory(at, Math.Min(20_000, data.Length - at)), TestContext.Current.CancellationToken);
            }
        }

        Assert.Equal(expected, output.ToArray());
    }

    [Fact]
    public void ArgumentsAreChecked()
    {
        using MemoryStream output = new();
        Assert.Throws<ArgumentNullException>(() => new DeflateWriteStream(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeflateWriteStream(output, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeflateWriteStream(output, 13));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeflateWriteStream(output, 6, DeflateFormat.ZLib, DeflateWriteStream.MinChunkSize - 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeflateWriteStream(output, 6, (DeflateFormat)7));
        Assert.Throws<ArgumentException>(() => new DeflateWriteStream(new MemoryStream([], writable: false)));

        DeflateWriteStream stream = new(output, leaveOpen: true);
        Assert.False(stream.CanRead);
        Assert.False(stream.CanSeek);
        Assert.True(stream.CanWrite);
        Assert.Throws<NotSupportedException>(() => stream.Length);
        Assert.Throws<NotSupportedException>(() => stream.Position);
        Assert.Throws<NotSupportedException>(() => stream.Read(new byte[1], 0, 1));
        stream.Dispose();
        Assert.Throws<ObjectDisposedException>(() => stream.Write([1]));
        stream.Dispose();
    }

    [Fact]
    public void DisposeClosesTheOutputUnlessLeftOpen()
    {
        MemoryStream closed = new();
        new DeflateWriteStream(closed).Dispose();
        Assert.False(closed.CanWrite);

        MemoryStream open = new();
        new DeflateWriteStream(open, leaveOpen: true).Dispose();
        Assert.True(open.CanWrite);
        Assert.Equal([0x78, 0x9C, 0x01, 0x00, 0x00, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x01], open.ToArray());
    }

    private static byte[] Stream(byte[] data, int level, DeflateFormat format, int chunkSize, int piece)
    {
        using MemoryStream output = new();
        using (DeflateWriteStream stream = new(output, level, format, chunkSize, leaveOpen: true))
        {
            for (int at = 0; at < data.Length; at += piece)
            {
                stream.Write(data, at, Math.Min(piece, data.Length - at));
            }
        }

        return output.ToArray();
    }

    private static byte[] OneShot(byte[] data, int level, DeflateFormat format)
    {
        DeflateCompressor c = new(level);
        byte[] output = new byte[DeflateCompressor.GetMaxCompressedLength(data.Length, format)];
        return output.AsSpan(0, c.Compress(data, output, format)).ToArray();
    }

    private static byte[] Inflate(byte[] stream, DeflateFormat format)
    {
        using MemoryStream input = new(stream);
        using Stream decoder = format switch
        {
            DeflateFormat.Raw => new DeflateStream(input, CompressionMode.Decompress),
            DeflateFormat.ZLib => new ZLibStream(input, CompressionMode.Decompress),
            _ => new GZipStream(input, CompressionMode.Decompress),
        };
        using MemoryStream output = new();
        decoder.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] MixedData(int length, int seed)
    {
        return DeflateCompressorTests.MakeMixed(new Random(seed), length);
    }
}
