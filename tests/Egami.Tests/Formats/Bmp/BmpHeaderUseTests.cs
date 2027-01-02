using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Bmp;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Bmp;

/// <summary>A data offset inside the headers when streaming, and stripped resolution.</summary>
public class BmpHeaderUseTests
{
    [Fact]
    public void ACutFileWhoseDataOffsetIsInTheHeadersStillStreams()
    {
        using Raster<Rgb8> source = Raster.Create<Rgb8>(10, 10, new Rgb8(1, 2, 3));
        using MemoryStream stream = new();
        source.Save(stream, BmpFormat.Info);
        byte[] data = stream.ToArray()[..340];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(10), 0);

        using Raster loaded = Raster.Load(data, options: new ReaderOptions { Region = new Rect(0, 0, 10, 10) });

        Assert.Equal((10, 10), (loaded.Width, loaded.Height));
    }

    [Fact]
    public void StrippingMetadataLeavesOutTheResolution()
    {
        using Raster<Rgb8> source = Raster.Create<Rgb8>(2, 2);
        source.Metadata.Resolution = new Resolution(300, 300, ResolutionUnit.PerInch);
        using MemoryStream stream = new();

        source.Save(stream, BmpFormat.Info, new BmpWriterOptions { StripMetadata = true });

        Assert.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(stream.ToArray().AsSpan(38)));
    }
}
