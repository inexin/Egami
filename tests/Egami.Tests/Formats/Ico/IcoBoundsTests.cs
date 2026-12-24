using System.Buffers.Binary;
using System.Diagnostics;

using Egami.Formats.Ico;

namespace Egami.Tests.Formats.Ico;

/// <summary>A directory of very many small entries.</summary>
public class IcoBoundsTests
{
    [Fact]
    public void LoadAllSharesOneListOfEntries()
    {
        byte[] data = Icon(500);

        using RasterList rasters = Raster.LoadAll(data);

        IcoDetails first = Assert.IsType<IcoDetails>(rasters[0].Metadata.FormatDetails);
        IcoDetails last = Assert.IsType<IcoDetails>(rasters[^1].Metadata.FormatDetails);
        Assert.Equal(499, last.Index);
        Assert.Equal(500, last.Entries.Count);
        Assert.Same(first.Entries, last.Entries);
    }

    [Fact]
    public void AnEntryThatOverlapsAnyEarlierOneIsSkipped()
    {
        byte[] data = Icon(4);

        // The last entry points into the second's data.
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(6 + (3 * 16) + 12), 6 + (4 * 16) + 16);

        using Raster raster = Raster.Load(data);

        Assert.Equal(3, Assert.IsType<IcoDetails>(raster.Metadata.FormatDetails).Entries.Count);
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Ico.EntrySkipped" && w.Message.Contains("entry 1's", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void LoadAllOfThousandsOfEntriesIsQuick()
    {
        byte[] data = Icon(2000);

        Stopwatch watch = Stopwatch.StartNew();
        using RasterList rasters = Raster.LoadAll(data);

        Assert.Equal(2000, rasters.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{watch.Elapsed}");
    }

    /// <summary>An icon of 1×1 entries, each a 16-byte core-header bitmap at its own place.</summary>
    private static byte[] Icon(int count)
    {
        byte[] data = new byte[6 + (count * 32)];
        data[2] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)count);
        for (int i = 0; i < count; i++)
        {
            int offset = 6 + (count * 16) + (i * 16);
            Span<byte> entry = data.AsSpan(6 + (i * 16), 16);
            entry[0] = entry[1] = 1;
            entry[6] = 24;
            BinaryPrimitives.WriteInt32LittleEndian(entry[8..], 16);
            BinaryPrimitives.WriteInt32LittleEndian(entry[12..], offset);
            Span<byte> bitmap = data.AsSpan(offset, 16);
            bitmap[0] = 12;
            bitmap[4] = 1;
            bitmap[6] = 2;
            bitmap[8] = 1;
            bitmap[10] = 24;
        }

        return data;
    }
}
