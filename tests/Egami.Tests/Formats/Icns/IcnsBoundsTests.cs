using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

using Egami.Formats;
using Egami.Formats.Icns;

namespace Egami.Tests.Formats.Icns;

/// <summary>A family of very many elements.</summary>
public class IcnsBoundsTests
{
    [Fact]
    public void LoadAllSharesOneListOfEntries()
    {
        byte[] data = Family(2000);

        using RasterList rasters = Raster.LoadAll(data);

        IcnsDetails first = Assert.IsType<IcnsDetails>(rasters[0].Metadata.FormatDetails);
        IcnsDetails last = Assert.IsType<IcnsDetails>(rasters[^1].Metadata.FormatDetails);
        Assert.Equal(1999, last.Index);
        Assert.Equal(2000, last.Entries.Count);
        Assert.Same(first.Entries, last.Entries);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ProbingVeryManyElementsIsQuick()
    {
        byte[] data = Family(60_000);

        Stopwatch watch = Stopwatch.StartNew();
        RasterInfo info = Raster.Probe(data);

        Assert.Equal(60_000, info.ImageCount);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"{watch.Elapsed}");
    }

    private static byte[] Family(int count)
    {
        const int Element = 8 + 128;
        byte[] data = new byte[8 + (count * Element)];
        "icns"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), data.Length);
        for (int i = 0; i < count; i++)
        {
            Span<byte> element = data.AsSpan(8 + (i * Element), Element);
            Encoding.ASCII.GetBytes("ICON", element);
            BinaryPrimitives.WriteInt32BigEndian(element[4..], Element);
        }

        return data;
    }
}
