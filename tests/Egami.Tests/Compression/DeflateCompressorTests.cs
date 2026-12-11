using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

using Egami.Compression;
using Egami.Tests.Memory;

namespace Egami.Tests.Compression;

/// <summary>
/// The managed DEFLATE encoder, a port of libdeflate 1.27: its output is byte for byte libdeflate's at every level
/// (the sizes and SHA-256s in tests/reference/deflate/libdeflate-1.27.json, made by tools/make-deflate-references.py), passes the strict RFC 1951/1950/1952 checker and
/// decodes with .NET's own decoders.
/// </summary>
public class DeflateCompressorTests
{
    private static readonly string Inputs = Path.Combine(AppContext.BaseDirectory, "images", "deflate");
    private static readonly Dictionary<string, Reference> References = JsonSerializer.Deserialize<Dictionary<string, Reference>>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "reference", "deflate", "libdeflate-1.27.json")))!;

    private static readonly string[] InputNames =
    [
        "empty.bin", "one-byte.bin", "hello.txt", "constant-0.bin", "constant-5.bin", "constant-128.bin", "constant-254.bin",
        "random-2k.bin", "random-100k.bin", "zeros-200k.bin", "runs.bin", "distance-32k.bin", "litrunlen-overflow.bin",
        "text.txt", "png-photo.bin", "png-graphics.bin", "tiff-float.bin", "mixed.bin",
    ];

    public static TheoryData<string, int> Cases()
    {
        TheoryData<string, int> data = [];
        foreach (string input in InputNames)
        {
            for (int level = DeflateCompressor.MinLevel; level <= DeflateCompressor.MaxLevel; level++)
            {
                data.Add(input, level);
            }
        }

        return data;
    }

    public static TheoryData<string, int, DeflateFormat> WrappedCases()
    {
        TheoryData<string, int, DeflateFormat> data = [];
        foreach (string input in new[] { "empty.bin", "text.txt" })
        {
            for (int level = DeflateCompressor.MinLevel; level <= DeflateCompressor.MaxLevel; level++)
            {
                data.Add(input, level, DeflateFormat.ZLib);
                data.Add(input, level, DeflateFormat.Gzip);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void MatchesLibdeflate(string input, int level)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Inputs, input));
        byte[] actual = Compress(data, level, DeflateFormat.Raw);
        AssertMatches($"{input}.{level}.raw", actual);
        Assert.Equal(data, DeflateStreamChecker.CheckRaw(actual).Data);
    }

    [Theory]
    [MemberData(nameof(WrappedCases))]
    public void MatchesLibdeflateWrapped(string input, int level, DeflateFormat format)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Inputs, input));
        string ext = format == DeflateFormat.ZLib ? "zlib" : "gzip";
        byte[] actual = Compress(data, level, format);
        AssertMatches($"{input}.{level}.{ext}", actual);
        DeflateStreamChecker.Result r = format == DeflateFormat.ZLib
            ? DeflateStreamChecker.CheckZLib(actual)
            : DeflateStreamChecker.CheckGzip(actual);
        Assert.Equal(data, r.Data);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void RoundTripsThroughDotNet(string input, int level)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Inputs, input));
        Assert.Equal(data, Inflate(Compress(data, level, DeflateFormat.Raw), DeflateFormat.Raw));
        Assert.Equal(data, Inflate(Compress(data, level, DeflateFormat.ZLib), DeflateFormat.ZLib));
        Assert.Equal(data, Inflate(Compress(data, level, DeflateFormat.Gzip), DeflateFormat.Gzip));
    }

    [Theory]
    [MemberData(nameof(InputNamesData))]
    public void RunLengthParserIsValid(string input)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(Inputs, input));
        DeflateCompressor c = DeflateCompressor.CreateRunLength();
        byte[] output = new byte[DeflateCompressor.GetMaxCompressedLength(data.Length, DeflateFormat.ZLib)];
        int n = c.Compress(data, output, DeflateFormat.ZLib);
        Assert.Equal(data, DeflateStreamChecker.CheckZLib(output.AsSpan(0, n)).Data);
        Assert.Equal(data, Inflate(output.AsSpan(0, n).ToArray(), DeflateFormat.ZLib));
    }

    public static TheoryData<string> InputNamesData() => [.. InputNames];

    [Fact]
    public void RunLengthParserFindsRuns()
    {
        // 10 000 zeros between two literals: a handful of bytes, as matches of distance 1.
        byte[] data = new byte[10_002];
        data[0] = 7;
        data[^1] = 9;
        DeflateCompressor c = DeflateCompressor.CreateRunLength();
        byte[] output = new byte[DeflateCompressor.GetMaxCompressedLength(data.Length, DeflateFormat.Raw)];
        int n = c.Compress(data, output, DeflateFormat.Raw);
        Assert.True(n < 100, $"{n} bytes");
        Assert.Equal(data, DeflateStreamChecker.CheckRaw(output.AsSpan(0, n)).Data);
    }

    [Fact]
    public void CompressorIsReusable()
    {
        byte[] text = File.ReadAllBytes(Path.Combine(Inputs, "text.txt"));
        byte[] random = File.ReadAllBytes(Path.Combine(Inputs, "random-2k.bin"));
        for (int level = DeflateCompressor.MinLevel; level <= DeflateCompressor.MaxLevel; level++)
        {
            var c = new DeflateCompressor(level);
            byte[] first = Compress(c, text, DeflateFormat.ZLib);
            Compress(c, random, DeflateFormat.Raw);
            Assert.Equal(first, Compress(c, text, DeflateFormat.ZLib));
        }
    }

    [Fact]
    [Trait("Category", AllocationMeter.Category)]
    public void WarmCallsAllocateNothing()
    {
        AllocationMeter.SkipUnlessOnDemand();
        byte[] text = File.ReadAllBytes(Path.Combine(Inputs, "mixed.bin"));
        foreach (DeflateCompressor c in Enumerable.Range(0, 13).Select(l => new DeflateCompressor(l)).Append(DeflateCompressor.CreateRunLength()))
        {
            byte[] output = new byte[DeflateCompressor.GetMaxCompressedLength(text.Length, DeflateFormat.Gzip)];
            c.Compress(text, output, DeflateFormat.Gzip);
            long before = GC.GetAllocatedBytesForCurrentThread();
            c.Compress(text, output, DeflateFormat.Gzip);
            c.Compress(text, output, DeflateFormat.ZLib);
            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }

    [Fact]
    public void TooSmallDestination()
    {
        byte[] text = File.ReadAllBytes(Path.Combine(Inputs, "text.txt"));
        var c = new DeflateCompressor(6);
        int size = Compress(c, text, DeflateFormat.ZLib).Length;
        byte[] small = new byte[size - 1];
        Assert.False(c.TryCompress(text, small, out int written, DeflateFormat.ZLib));
        Assert.Equal(0, written);
        Assert.Throws<ArgumentException>(() => c.Compress(text, small, DeflateFormat.ZLib));
        Assert.True(c.TryCompress(text, new byte[size], out written, DeflateFormat.ZLib));
        Assert.Equal(size, written);
    }

    [Fact]
    public void EveryShortLengthAndExactDestination()
    {
        // Every input length from 0 to 600 at every level and the run-length parser: the ends of the input (fewer than
        // MaxMatchLen or the matchfinders' minimum bytes left) and level 1's switch from its fast loop to its general one.
        // Each stream passes the checker, and fits a destination of its exact size but not one byte less.
        // Random bytes, a copy of them, a run and text, so every length ends in literals, a match or a run.
        var rng = new Random(7);
        byte[] all = new byte[600];
        rng.NextBytes(all.AsSpan(0, 120));
        all.AsSpan(0, 120).CopyTo(all.AsSpan(120));
        all.AsSpan(240, 200).Fill((byte)'a');
        for (int i = 440; i < all.Length; i++)
        {
            all[i] = (byte)"abcdefgh"[rng.Next(8)];
        }
        foreach (DeflateCompressor c in Enumerable.Range(0, 13).Select(l => new DeflateCompressor(l)).Append(DeflateCompressor.CreateRunLength()))
        {
            for (int length = 0; length <= all.Length; length++)
            {
                byte[] data = all[..length];
                byte[] output = Compress(c, data, DeflateFormat.Raw);
                Assert.Equal(data, DeflateStreamChecker.CheckRaw(output).Data);
                Assert.True(c.TryCompress(data, new byte[output.Length], out int written, DeflateFormat.Raw));
                Assert.Equal(output.Length, written);
                Assert.False(c.TryCompress(data, new byte[output.Length - 1], out _, DeflateFormat.Raw), $"level {c.Level}, {length} bytes");
            }
        }
    }

    [Fact]
    public void EmptyDestination()
    {
        var c = new DeflateCompressor(6);
        Assert.False(c.TryCompress([0x42], [], out _, DeflateFormat.Raw));
        Assert.False(c.TryCompress([], [], out _, DeflateFormat.Raw));
        Assert.False(c.TryCompress([], [], out _, DeflateFormat.ZLib));
    }

    [Fact]
    public void LevelOutOfRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeflateCompressor(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DeflateCompressor(13));
        Assert.Throws<ArgumentOutOfRangeException>(() => DeflateCompressor.GetMaxCompressedLength(-1));
    }

    [Fact]
    public void MaxCompressedLengthHolds()
    {
        // Incompressible input at every size up to past one stored block, and at every level.
        var rng = new Random(5);
        for (int level = DeflateCompressor.MinLevel; level <= DeflateCompressor.MaxLevel; level++)
        {
            var c = new DeflateCompressor(level);
            foreach (int length in new[] { 0, 1, 2, 63, 64, 65, 1000, 65534, 65535, 65536, 70000, 140000 })
            {
                byte[] data = new byte[length];
                rng.NextBytes(data);
                foreach (DeflateFormat format in new[] { DeflateFormat.Raw, DeflateFormat.ZLib, DeflateFormat.Gzip })
                {
                    byte[] output = new byte[DeflateCompressor.GetMaxCompressedLength(length, format)];
                    Assert.True(c.TryCompress(data, output, out int n, format), $"level {level}, {length} bytes, {format}");
                    Assert.Equal(data, Inflate(output.AsSpan(0, n).ToArray(), format));
                }
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(12)]
    public void RandomDataStaysValid(int level)
    {
        // Mixed random, repeated and run data of many sizes, through the checker and .NET.
        var rng = new Random(level);
        var c = new DeflateCompressor(level);
        for (int i = 0; i < 40; i++)
        {
            byte[] data = MakeMixed(rng, rng.Next(0, 70_000));
            byte[] output = Compress(c, data, DeflateFormat.Raw);
            Assert.Equal(data, DeflateStreamChecker.CheckRaw(output).Data);
            Assert.Equal(data, Inflate(output, DeflateFormat.Raw));
        }
    }

    [Fact]
    public void CheckerRejectsBadStreams()
    {
        // BTYPE 11, a stored block with a wrong NLEN, and a stream that ends early.
        Assert.Throws<InvalidDataException>(() => DeflateStreamChecker.CheckRaw([0x07]));
        Assert.Throws<InvalidDataException>(() => DeflateStreamChecker.CheckRaw([0x01, 0x01, 0x00, 0xFF, 0xFF, 0x41]));
        Assert.Throws<InvalidDataException>(() => DeflateStreamChecker.CheckRaw([0x01, 0x01, 0x00, 0xFE, 0xFF]));

        // Nonzero padding after the final block.
        Assert.Throws<InvalidDataException>(() => DeflateStreamChecker.CheckRaw([0x03, 0x80]));

        // A zlib stream with FDICT set or a wrong Adler-32.
        byte[] good = Compress([1, 2, 3], 6, DeflateFormat.ZLib);
        DeflateStreamChecker.CheckZLib(good);
        byte[] bad = (byte[])good.Clone();
        bad[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => DeflateStreamChecker.CheckZLib(bad));
        bad = (byte[])good.Clone();
        bad[1] |= 0x20;
        Assert.Throws<InvalidDataException>(() => DeflateStreamChecker.CheckZLib(bad));
    }

    internal static byte[] MakeMixed(Random rng, int length)
    {
        byte[] data = new byte[length];
        int i = 0;
        while (i < length)
        {
            int n = Math.Min(length - i, rng.Next(1, 3000));
            switch (rng.Next(4))
            {
                case 0:
                    rng.NextBytes(data.AsSpan(i, n));
                    break;
                case 1:
                    data.AsSpan(i, n).Fill((byte)rng.Next(256));
                    break;
                case 2:
                    for (int k = 0; k < n; k++)
                    {
                        data[i + k] = (byte)"abcdefgh"[rng.Next(8)];
                    }

                    break;
                default:
                    if (i > 0)
                    {
                        int from = rng.Next(Math.Max(0, i - 40_000), i);
                        for (int k = 0; k < n; k++)
                        {
                            data[i + k] = data[from + k];
                        }
                    }

                    break;
            }

            i += n;
        }

        return data;
    }

    private static byte[] Compress(byte[] data, int level, DeflateFormat format) => Compress(new DeflateCompressor(level), data, format);

    private static byte[] Compress(DeflateCompressor c, byte[] data, DeflateFormat format)
    {
        byte[] output = new byte[DeflateCompressor.GetMaxCompressedLength(data.Length, format)];
        int n = c.Compress(data, output, format);
        return output.AsSpan(0, n).ToArray();
    }

    private static byte[] Inflate(byte[] stream, DeflateFormat format)
    {
        using var input = new MemoryStream(stream);
        using Stream decoder = format switch
        {
            DeflateFormat.Raw => new DeflateStream(input, CompressionMode.Decompress),
            DeflateFormat.ZLib => new ZLibStream(input, CompressionMode.Decompress),
            _ => new GZipStream(input, CompressionMode.Decompress),
        };
        using var output = new MemoryStream();
        decoder.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>
    /// Compares an output with libdeflate's by size and SHA-256. With EGAMI_DEFLATE_REFERENCES set to the folder
    /// tools/make-deflate-references.py leaves its outputs in, a mismatch also tells the first byte that differs.
    /// </summary>
    private static void AssertMatches(string name, byte[] actual)
    {
        Reference expected = References[name];
        string hash = Convert.ToHexStringLower(SHA256.HashData(actual));
        if (actual.Length == expected.Size && hash == expected.Sha256)
        {
            return;
        }

        string message = $"{name}: {actual.Length} bytes, libdeflate {expected.Size}";
        string? folder = Environment.GetEnvironmentVariable("EGAMI_DEFLATE_REFERENCES");
        if (folder != null && File.Exists(Path.Combine(folder, name)))
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(folder, name));
            message += $"; first difference at byte {bytes.AsSpan().CommonPrefixLength(actual)}";
        }

        Assert.Fail(message + ".");
    }

    private sealed record Reference(
        [property: System.Text.Json.Serialization.JsonPropertyName("size")] int Size,
        [property: System.Text.Json.Serialization.JsonPropertyName("sha256")] string Sha256);
}
