using System.Buffers.Binary;

using Egami.Colors;
using Egami.Formats;
using Egami.Formats.Icns;
using Egami.Pixels;

namespace Egami.Tests.Formats.Icns;

/// <summary>A JPEG 2000 entry's own size, and the profile of a gray source.</summary>
public class IcnsEntrySizeTests
{
    [Fact]
    public void AJpeg2000EntryHasItsHeadersSize()
    {
        byte[] codestream = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "jpeg2000", "gray-lossy.jp2"));
        byte[] data = new byte[16 + codestream.Length];
        "icns"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), data.Length);
        "ic08"u8.CopyTo(data.AsSpan(8));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12), 8 + codestream.Length);
        codestream.CopyTo(data, 16);
        RasterInfo own = Raster.Probe(codestream);

        RasterInfo info = Raster.Probe(data);
        using Raster loaded = Raster.Load(data);

        Assert.Equal((own.Width, own.Height), (info.Width, info.Height));
        Assert.Equal((own.Width, own.Height), (loaded.Width, loaded.Height));
    }

    [Fact]
    public void AGrayProfileIsNotWrittenIntoTheColorEntries()
    {
        using Raster<Gray8> source = Raster.Create<Gray8>(16, 16, new Gray8(90));
        source.Metadata.IccProfile = ColorProfile.GraySrgb.ToIcc();
        using MemoryStream stream = new();

        source.Save(stream, IcnsFormat.Info);

        using Raster loaded = Raster.Load(stream.ToArray());
        Assert.True(loaded.Metadata.IccProfile.IsEmpty || loaded.Metadata.GetColorProfile().Model == ColorModel.Rgb);
    }
}
