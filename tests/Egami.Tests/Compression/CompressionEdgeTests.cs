using Egami.Compression;
using Egami.Compression.Lzma;
using Egami.Compression.Zstd;
using Egami.Formats;

namespace Egami.Tests.Compression;

/// <summary>Repeatability, limits and partial decoding in the compression code.</summary>
public class CompressionEdgeTests
{
    [Theory]
    [InlineData(10)]
    [InlineData(12)]
    public void AParallelBandDependsOnlyOnItsDataAndTheHistoryBeforeIt(int level)
    {
        // Two first bands with the same last 32 KiB, compressed differently, then the same second band.
        byte[] text = Text(100_000, seed: 1);
        byte[] other = new byte[100_000];
        new Random(5).NextBytes(other);
        text.AsSpan(100_000 - 32_768).CopyTo(other.AsSpan(100_000 - 32_768));
        byte[] second = Text(20_000, seed: 3);

        byte[] after = Bands([.. text, .. second], level);
        byte[] afterOther = Bands([.. other, .. second], level);

        // The second band's compressed bytes end the stream, before the 4-byte checksum.
        Assert.Equal(after[^3004..^4], afterOther[^3004..^4]);
    }

    [Fact]
    public void AWholeStreamChunkFitsItsCompressedBound()
    {
        using DeflateWriteStream stream = new(new MemoryStream(), 1, DeflateFormat.ZLib, DeflateWriteStream.WholeStream);
        Assert.InRange(DeflateCompressor.GetMaxChunkLength(stream.ChunkSize), stream.ChunkSize, Array.MaxLength);
    }

    [Theory]
    [InlineData(DeflateFormat.ZLib)]
    [InlineData(DeflateFormat.Raw)]
    public void DisposingAgainAfterAFailedWriteDoesNothing(DeflateFormat format)
    {
        DeflateWriteStream stream = new(new FailingStream(), 9, format);
        stream.Write(Text(1000, seed: 2));
        Assert.Throws<IOException>(stream.Dispose);
        stream.Dispose();
        Assert.False(stream.CanWrite);
        Assert.Throws<ObjectDisposedException>(() => stream.Write([1]));
    }

    [Fact]
    public void XzPartialDecodingFillsAShorterOutput()
    {
        byte[] data = Text(10_000, seed: 3);
        byte[] packed = new byte[XzEncoder.MaxEncodedLength(data.Length)];
        int length = XzEncoder.Encode(data, packed, 6);
        byte[] output = new byte[5_000];
        Assert.Equal(output.Length, XzDecoder.DecodePartial(packed.AsSpan(0, length), output));
        Assert.Equal(data[..output.Length], output);
        Assert.Throws<CorruptDataException>(() => XzDecoder.Decode(packed.AsSpan(0, length), new byte[5_000]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void XzPartialDecodingKeepsTheStartOfACutBlock(int delta)
    {
        byte[] data = Text(10_000, seed: 4);
        byte[] packed = new byte[XzEncoder.MaxEncodedLength(data.Length)];
        int length = XzEncoder.Encode(data, packed, 6, delta);
        byte[] output = new byte[data.Length];
        int written = XzDecoder.DecodePartial(packed.AsSpan(0, length / 2), output);
        Assert.InRange(written, data.Length / 5, data.Length - 1);
        Assert.Equal(data[..(written - 16)], output[..(written - 16)]);
    }

    [Theory]
    [InlineData(1000, 500, 3)]
    [InlineData(400_000, 200_000, 3)]
    [InlineData(400_000, 390_000, 1)]
    public void ZstdPartialDecodingFillsAShorterOutput(int size, int room, int level)
    {
        byte[] data = Text(size, seed: 5);
        byte[] packed = new byte[ZstdEncoder.MaxEncodedLength(data.Length)];
        int length = ZstdEncoder.Encode(data, packed, level);
        byte[] output = new byte[room];
        Assert.Equal(room, ZstdDecoder.DecodePartial(packed.AsSpan(0, length), output));
        Assert.Equal(data[..room], output);
        Assert.Throws<CorruptDataException>(() => ZstdDecoder.Decode(packed.AsSpan(0, length), new byte[room]));
    }

    [Fact]
    public void ABlockMayStateAnyUncompressedSize()
    {
        // Two blocks of one uncompressed LZMA2 chunk each; the second states 2^63 - 1 bytes.
        byte[] stream =
        [
            0xFD, (byte)'7', (byte)'z', (byte)'X', (byte)'Z', 0, 0, 0, .. Crc([0, 0]),
            .. Block(0, [], 10),
            .. Block(0x80, [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F], 100),
        ];
        byte[] output = new byte[256];

        int written = XzDecoder.DecodePartial(stream, output);

        Assert.InRange(written, 10, 110);
        Assert.All(output[..10], b => Assert.Equal(77, b));
        Assert.Throws<CorruptDataException>(() => XzDecoder.Decode(stream, new byte[256]));

        static byte[] Crc(ReadOnlySpan<byte> data) => BitConverter.GetBytes(Egami.Formats.Crc32.Compute(data));

        static byte[] Block(byte flags, byte[] size, int length)
        {
            List<byte> header = [0, flags, .. size, 0x21, 1, 0];
            while (header.Count % 4 != 0)
            {
                header.Add(0);
            }

            header[0] = (byte)(header.Count / 4);
            List<byte> block = [.. header, .. Crc([.. header]), 1, 0, (byte)(length - 1), .. Enumerable.Repeat((byte)77, length), 0];
            while (block.Count % 4 != 0)
            {
                block.Add(0);
            }

            return [.. block];
        }
    }

    private static byte[] Bands(byte[] data, int level)
    {
        using MemoryStream output = new();
        using (ParallelDeflateWriter writer = new(output, level, DeflateStrategy.Standard, maxParallelism: 1))
        {
            for (int at = 0; at < data.Length; at += 100_000)
            {
                int start = at;
                int length = Math.Min(100_000, data.Length - at);
                writer.Add(length, buffer =>
                {
                    data.AsSpan(start, length).CopyTo(buffer);
                    return length;
                });
            }

            writer.Finish();
        }

        return output.ToArray();
    }

    private static byte[] Text(int length, int seed)
    {
        string[] words = ["raster", "pixel", "row", "codec", "chunk", "stream", "the", "of", "a", "and", "block", "match"];
        Random random = new(seed);
        byte[] data = new byte[length];
        int at = 0;
        while (at < length)
        {
            string word = words[random.Next(words.Length)];
            for (int i = 0; i < word.Length && at < length; i++)
            {
                data[at++] = (byte)word[i];
            }

            if (at < length)
            {
                data[at++] = (byte)(random.Next(8) == 0 ? '\n' : ' ');
            }
        }

        return data;
    }

    private sealed class FailingStream : MemoryStream
    {
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("No room.");

        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("No room.");
    }
}
