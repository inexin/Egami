using System.Buffers.Binary;

using Egami.Formats;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Tests.Formats.Bmp;

/// <summary>Runs far past the end of a row, and an embedded profile nobody asked for.</summary>
public class BmpBoundsTests
{
    /// <summary>Delta escapes of 255 pixels each, whose sum is just past what an int holds.</summary>
    private const int Deltas = 8_421_506;

    [Fact]
    public void RunsAfterAVeryLongRowSkipAreClipped()
    {
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(LongSkip());

        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Bmp.RunPastRow");
    }

    [Fact]
    public void RunsAfterAVeryLongRowSkipAreClippedInIndexedImages()
    {
        using IndexedImage image = IndexedImage.Load(new MemoryStream(LongSkip()));

        Assert.Contains(image.Metadata.Warnings, w => w.Id == "Bmp.RunPastRow");
    }

    [Theory]
    [InlineData(int.MaxValue)]
    [InlineData(32 << 20)]
    public void AProfileIsNotReadWhenMetadataIsNot(int size)
    {
        byte[] data = new byte[14 + 124 + 4];
        "BM"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(10), uint.MaxValue);
        Span<byte> header = data.AsSpan(14);
        BinaryPrimitives.WriteUInt32LittleEndian(header, 124);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[12..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[14..], 24);
        BinaryPrimitives.WriteUInt32LittleEndian(header[56..], 0x4D424544);
        BinaryPrimitives.WriteUInt32LittleEndian(header[112..], 124);
        BinaryPrimitives.WriteUInt32LittleEndian(header[116..], (uint)size);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Exception? e = Record.Exception(() => Raster.Load(data, options: new ReaderOptions { ReadMetadata = false }).Dispose());
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(e is null or CorruptDataException, e?.ToString());
        Assert.True(allocated < 8 << 20, $"{allocated:N0} bytes allocated");
    }

    /// <summary>A 1×1 RLE8 bitmap that skips right past the row many times, then draws a run.</summary>
    private static byte[] LongSkip()
    {
        const int Pixels = 14 + 40 + 8;
        byte[] data = new byte[Pixels + (Deltas * 4) + 4];
        "BM"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(10), Pixels);
        Span<byte> header = data.AsSpan(14);
        BinaryPrimitives.WriteUInt32LittleEndian(header, 40);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[12..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[14..], 8);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[32..], 2);
        Span<byte> runs = data.AsSpan(Pixels);
        for (int i = 0; i < Deltas; i++)
        {
            runs[(i * 4) + 1] = 2;
            runs[(i * 4) + 2] = 255;
        }

        Span<byte> tail = runs[(Deltas * 4)..];
        tail[0] = 1;
        tail[1] = 1;
        tail[3] = 1;
        return data;
    }
}
