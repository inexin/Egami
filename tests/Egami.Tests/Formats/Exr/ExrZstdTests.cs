using System.Buffers.Binary;

using Egami.Compression;
using Egami.Formats;
using Egami.Formats.Exr;
using Egami.Pixels;

namespace Egami.Tests.Formats.Exr;

/// <summary>
/// ZSTD blocks built from an uncompressed file Egami wrote: both block versions, and damage. ExrDecodeTests checks files
/// OpenEXR wrote.
/// </summary>
public class ExrZstdTests
{
    private const int Width = 45;
    private const int Height = 7;

    [Theory]
    [InlineData(ExrPixelType.Half, 1u, 0u)]
    [InlineData(ExrPixelType.Half, 2u, 0u)]
    [InlineData(ExrPixelType.Half, 2u, 1u)]
    [InlineData(ExrPixelType.Float, 1u, 0u)]
    [InlineData(ExrPixelType.Float, 2u, 1u)]
    public void DecodesBothBlockVersions(ExrPixelType type, uint version, uint flags)
    {
        byte[] plain = Write(type);
        byte[] packed = Pack(plain, type, version, flags, damage: null);
        Assert.True(packed.Length < plain.Length, "No block was compressed.");

        using Raster<RgbaF32> want = Raster.Load<RgbaF32>(plain);
        using Raster<RgbaF32> got = Raster.Load<RgbaF32>(packed);
        for (int y = 0; y < Height; y++)
        {
            Assert.True(want.Row(y).SequenceEqual(got.Row(y)), $"Line {y}");
        }
    }

    [Theory]
    [InlineData("magic")]
    [InlineData("version")]
    [InlineData("flags")]
    [InlineData("size")]
    [InlineData("frame")]
    [InlineData("truncated")]
    [InlineData("segment")]
    [InlineData("long")]
    [InlineData("short")]
    public void RefusesDamagedBlocks(string damage)
    {
        byte[] packed = Pack(Write(ExrPixelType.Half), ExrPixelType.Half, 2, 1, damage);
        Assert.Throws<CorruptDataException>(() => Raster.Load(packed, options: new ExrReaderOptions { Recovery = RecoveryMode.Strict }).Dispose());
    }

    /// <summary>A smooth picture, so its lines compress.</summary>
    private static byte[] Write(ExrPixelType type)
    {
        using Raster<RgbaF32> source = Raster.Create<RgbaF32>(Width, Height);
        for (int y = 0; y < Height; y++)
        {
            Span<RgbaF32> row = source.Row(y);
            for (int x = 0; x < Width; x++)
            {
                row[x] = new RgbaF32(x / 8 * 0.25f, y * 0.5f, 1, 1);
            }
        }

        using MemoryStream file = new();
        source.Save(file, ExrFormat.Info, new ExrWriterOptions { Compression = ExrCompression.None, PixelType = type });
        return file.ToArray();
    }

    /// <summary>Turns an uncompressed scanline file, one line a block, into a ZSTD one.</summary>
    private static byte[] Pack(byte[] plain, ExrPixelType type, uint version, uint flags, string? damage)
    {
        int attribute = plain.AsSpan().IndexOf("compression\0compression\0"u8);
        int value = attribute + 24 + 4;
        int size = type == ExrPixelType.Half ? 2 : 4;
        int lineBytes = Width * 4 * size;
        int chunk = 8 + lineBytes;
        int table = plain.Length - (Height * chunk) - (Height * 8);

        using MemoryStream file = new();
        file.Write(plain.AsSpan(0, table));
        file.Write(new byte[Height * 8]);
        long[] offsets = new long[Height];
        Span<byte> head = stackalloc byte[8];
        for (int y = 0; y < Height; y++)
        {
            ReadOnlySpan<byte> line = plain.AsSpan((int)BinaryPrimitives.ReadInt64LittleEndian(plain.AsSpan(table + (y * 8))) + 8, lineBytes);
            byte[] block = Block(line, size, version, flags, damage);
            if (block.Length >= lineBytes)
            {
                block = line.ToArray();
            }

            offsets[y] = file.Position;
            BinaryPrimitives.WriteInt32LittleEndian(head, y);
            BinaryPrimitives.WriteInt32LittleEndian(head[4..], block.Length);
            file.Write(head);
            file.Write(block);
        }

        byte[] packed = file.ToArray();
        packed[value] = (byte)ExrCompression.Zstd;
        for (int y = 0; y < Height; y++)
        {
            BinaryPrimitives.WriteInt64LittleEndian(packed.AsSpan(table + (y * 8)), offsets[y]);
        }

        return packed;
    }

    /// <summary>One block: the 24-byte header, then a frame of the segment's length and the samples' byte planes.</summary>
    private static byte[] Block(ReadOnlySpan<byte> line, int size, uint version, uint flags, string? damage)
    {
        int extra = damage == "long" ? 2 : damage == "short" ? -2 : 0;
        byte[] inner = new byte[8 + line.Length + extra];
        BinaryPrimitives.WriteUInt64LittleEndian(inner, (ulong)(damage == "segment" ? line.Length - size : line.Length));
        int count = line.Length / size, samples = line.Length / size / 4;
        uint previous = 0;
        for (int i = 0; i < count; i++)
        {
            uint v = size == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(line[(i * 2)..]) : BinaryPrimitives.ReadUInt32LittleEndian(line[(i * 4)..]);
            uint stored = flags == 0 || i % samples == 0 ? v : v - previous;
            previous = v;
            for (int k = 0; k < size; k++)
            {
                int at = 8 + (k * count) + i;
                if (at < inner.Length)
                {
                    inner[at] = (byte)(stored >> (8 * k));
                }
            }
        }

        byte[] frame = new byte[Zstandard.MaxCompressedLength(inner.Length)];
        int length = Zstandard.Compress(inner, frame);
        byte[] block = new byte[24 + (damage == "truncated" ? length - 1 : length)];
        "zstd-exr"u8.CopyTo(block);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(8), damage == "version" ? 3u : version);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(12), damage == "flags" ? 2u : flags);
        BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(16), (ulong)(block.Length - 24 + (damage == "size" ? 1 : 0)));
        frame.AsSpan(0, block.Length - 24).CopyTo(block.AsSpan(24));
        if (damage == "magic")
        {
            block[0] ^= 1;
        }

        if (damage == "frame")
        {
            block[24] ^= 1;
        }

        return block;
    }
}
