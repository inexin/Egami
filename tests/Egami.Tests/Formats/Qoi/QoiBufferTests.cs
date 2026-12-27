using Egami.Formats.Qoi;
using Egami.Pixels;

namespace Egami.Tests.Formats.Qoi;

/// <summary>The longest last row a QOI file can have.</summary>
public class QoiBufferTests
{
    [Fact]
    public void ALastRowOfFivePixelBytesAfterAPendingRunIsWritten()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(13060, 2, new Rgba8(100, 50, 200, 255));
        Span<Rgba8> last = raster.Row(1);
        for (int x = 0; x < last.Length; x++)
        {
            last[x] = new Rgba8((byte)x, (byte)(x >> 8), 1, (byte)(x & 1));
        }

        using MemoryStream stream = new();
        raster.Save(stream, QoiFormat.Info);

        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(stream.ToArray());
        Assert.Equal(raster.Row(1).ToArray(), loaded.Row(1).ToArray());
    }
}
