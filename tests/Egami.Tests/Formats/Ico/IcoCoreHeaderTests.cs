using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Ico;
using Egami.Metadata;

namespace Egami.Tests.Formats.Ico;

/// <summary>A 12-byte bitmap header holds no resolution.</summary>
public class IcoCoreHeaderTests
{
    [Fact]
    public void MetadataComesFromTheEntryALoadGives()
    {
        // A version 5 entry whose bit masks overlap, before a smaller sound one.
        byte[] damaged = new byte[124 + (16 * 16 * 4) + 64];
        BinaryPrimitives.WriteUInt32LittleEndian(damaged, 124);
        BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(4), 16);
        BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(8), 32);
        damaged[12] = 1;
        damaged[14] = 32;
        damaged[16] = 3;
        damaged.AsSpan(40, 12).Fill(0xFF);
        byte[] sound = new byte[40 + (8 * 8 * 4) + 32];
        BinaryPrimitives.WriteUInt32LittleEndian(sound, 40);
        BinaryPrimitives.WriteInt32LittleEndian(sound.AsSpan(4), 8);
        BinaryPrimitives.WriteInt32LittleEndian(sound.AsSpan(8), 16);
        sound[12] = 1;
        sound[14] = 32;
        byte[] data = [0, 0, 1, 0, 2, 0, .. Entry(16, damaged.Length, 38), .. Entry(8, sound.Length, 38 + damaged.Length), .. damaged, .. sound];

        RasterMetadata metadata = Raster.ReadMetadata(data);

        Assert.Contains(metadata.Warnings, w => w.Id == "Ico.EntryDamaged");
        Assert.Equal(1, Assert.IsType<IcoDetails>(metadata.FormatDetails).Index);
        Assert.Throws<CorruptDataException>(() => Raster.ReadMetadata(data, options: new ReaderOptions { Recovery = RecoveryMode.Strict }));
        Assert.Throws<CorruptDataException>(() => Raster.ReadMetadata(data, options: new IcoReaderOptions { Entry = 0 }));
    }

    private static byte[] Entry(int side, int length, int offset)
    {
        byte[] entry = [(byte)side, (byte)side, 0, 0, 1, 0, 32, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(8), length);
        BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(12), offset);
        return entry;
    }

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
