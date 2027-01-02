using System.Buffers.Binary;

namespace Egami.Tests.Formats.Ico;

/// <summary>A 12-byte bitmap header holds no resolution.</summary>
public class IcoCoreHeaderTests
{
    [Fact]
    public void ACoreHeaderEntryHasNoResolution()
    {
        byte[] data = new byte[6 + 16 + 12 + (16 * 16 * 3) + 64];
        data[2] = 1;
        data[4] = 1;
        data[6] = 16;
        data[7] = 16;
        data[12] = 24;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), data.Length - 22);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), 22);
        Span<byte> dib = data.AsSpan(22);
        BinaryPrimitives.WriteUInt32LittleEndian(dib, 12);
        BinaryPrimitives.WriteUInt16LittleEndian(dib[4..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(dib[6..], 32);
        BinaryPrimitives.WriteUInt16LittleEndian(dib[8..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(dib[10..], 24);
        dib.Slice(12, 16 * 16 * 3).Fill(0x40);

        using Raster loaded = Raster.Load(data);

        Assert.Null(loaded.Metadata.Resolution);
        Assert.Null(Raster.ReadMetadata(data).Resolution);
    }
}
