using System.Reflection;

using Egami.Compression.Lzma;
using Egami.Compression.Zstd;

namespace Egami.Tests.Compression;

/// <summary>Output bounds, cut data and memory kept by the LZMA and Zstandard codecs.</summary>
public class CompressionBoundsTests
{
    private static byte[] Noise(int length, int seed)
    {
        byte[] data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static byte[] Words(int length, int seed)
    {
        string[] words = ["raster", "pixel", "frame", "stream", "codec", "layer", "band", "tile"];
        Random random = new(seed);
        System.Text.StringBuilder text = new(length + 16);
        while (text.Length < length)
        {
            text.Append(words[random.Next(words.Length)]).Append(random.Next(100)).Append(' ');
        }

        return System.Text.Encoding.ASCII.GetBytes(text.ToString(0, length));
    }

    private static byte[] Xz(byte[] data, int preset)
    {
        byte[] output = new byte[XzEncoder.MaxEncodedLength(data.Length)];
        int written = XzEncoder.Encode(data, output, preset);
        return output[..written];
    }

    [Fact]
    public void PartialDecodeOfCutDataGivesOnlyBytesThatAreRight()
    {
        byte[] data = Words(4000, 1);
        byte[] packed = Xz(data, 6);
        byte[] output = new byte[data.Length];
        for (int length = 30; length < packed.Length; length++)
        {
            int count = XzDecoder.DecodePartial(packed.AsSpan(0, length), output);
            Assert.True(output.AsSpan(0, count).SequenceEqual(data.AsSpan(0, count)), $"cut to {length} bytes");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void IncompressibleDataGoesOutInFullChunks(int preset)
    {
        byte[] data = Noise(400_000, 2);
        byte[] packed = Xz(data, preset);

        // The LZMA2 chunks follow the 12-byte stream header and the block header.
        int at = 12 + ((packed[12] + 1) * 4);
        List<int> sizes = [];
        while (packed[at] != 0)
        {
            Assert.True(packed[at] is 1 or 2, "noise goes out uncompressed");
            int size = ((packed[at + 1] << 8) | packed[at + 2]) + 1;
            sizes.Add(size);
            at += 3 + size;
        }

        Assert.All(sizes[..^1], size => Assert.Equal(1 << 16, size));
        byte[] back = new byte[data.Length];
        Assert.Equal(data.Length, XzDecoder.Decode(packed, back));
        Assert.Equal(data, back);
    }

    [Fact]
    public void AFreshStateLeavesThePriceCounterRoomToCountOn()
    {
        // The counter goes up by one a symbol, also for symbols coded before prices are next worked out.
        Lzma2Encoder encoder = new();
        typeof(Lzma2Encoder).GetMethod("ResetState", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(encoder, null);
        int since = (int)typeof(Lzma2Encoder).GetField("_sincePrices", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(encoder)!;

        Assert.InRange(since, 256, int.MaxValue - (1 << 21));
    }

    [Theory]
    [InlineData(new byte[] { 0x00 })]
    [InlineData(new byte[] { 0x80, 0x00 })]
    public void ACountOfNoSequencesMayTakeTwoBytes(byte[] count)
    {
        // A frame with a 1 KB window: one compressed block of raw literals and the count.
        int block = 6 + count.Length;
        byte[] frame = [0x28, 0xB5, 0x2F, 0xFD, 0x00, 0x00, (byte)((block << 3) | 4 | 1), 0, 0, 5 << 3, .. "hello"u8, .. count];
        byte[] output = new byte[5];
        Assert.Equal(5, ZstdDecoder.Decode(frame, output));
        Assert.Equal("hello"u8.ToArray(), output);
    }

    [Fact]
    public void LargeMatchTablesAreNotKeptBetweenCalls()
    {
        byte[] data = new byte[32 << 20];
        byte[] output = new byte[ZstdEncoder.MaxEncodedLength(data.Length)];
        ZstdEncoder.Encode(data, output, ZstdEncoder.MaxLevel);

        object kept = typeof(ZstdEncoder).GetField("cached", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        long entries = 0;
        foreach (string name in new[] { "_hashTable", "_chainTable" })
        {
            entries += ((int[])typeof(ZstdEncoder).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(kept)!).Length;
        }

        Assert.True(entries <= 1 << 24, $"{entries} table entries kept");
    }
}
