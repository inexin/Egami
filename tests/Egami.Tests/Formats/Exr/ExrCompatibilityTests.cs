using Egami.Formats;
using Egami.Formats.Exr;
using Egami.Pixels;

namespace Egami.Tests.Formats.Exr;

/// <summary>What the OpenEXR reader and writer refuse.</summary>
public class ExrCompatibilityTests
{
    [Fact]
    public void AChannelNameThatDoesNotEndInItsAttributeIsDamageNotATruncation()
    {
        byte[] header = [0x76, 0x2F, 0x31, 0x01, 2, 0, 0, 0, .. "channels\0chlist\0"u8, 1, 0, 0, 0, (byte)'R'];
        byte[] file = [.. header, .. new byte[1 << 20]];

        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Probe(new MemoryStream(file, 0, file.Length, writable: false, publiclyVisible: false)));

        Assert.False(e.IsTruncation);
    }

    [Fact]
    public void APixelTypeOtherThanHalfOrFloatIsRefused()
    {
        using Raster<RgbaF32> raster = Raster.Create<RgbaF32>(2, 2);

        Assert.Throws<NotSupportedException>(() => raster.Save(new MemoryStream(), ExrFormat.Info, new ExrWriterOptions { PixelType = (ExrPixelType)7 }));
    }
}
