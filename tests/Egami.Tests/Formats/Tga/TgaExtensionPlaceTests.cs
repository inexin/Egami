using System.Buffers.Binary;

using Egami.Formats;
using Egami.Pixels;

namespace Egami.Tests.Formats.Tga;

/// <summary>An extension offset that points into the pixels is not followed.</summary>
public class TgaExtensionPlaceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PixelsAreNotReadAsAnExtensionArea(bool seekable)
    {
        byte[] data = new byte[18 + (32 * 16 * 4) + 26];
        data[2] = 2;
        data[12] = 32;
        data[14] = 16;
        data[16] = 32;
        data[17] = 8;
        Span<byte> pixels = data.AsSpan(18, 32 * 16 * 4);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            new byte[] { 10, 20, 30, 77 }.CopyTo(pixels[i..]);
        }

        BinaryPrimitives.WriteUInt16LittleEndian(pixels, 495);
        pixels[494] = 0;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(data.Length - 26), 18);
        "TRUEVISION-XFILE."u8.CopyTo(data.AsSpan(data.Length - 18));
        using Stream stream = seekable ? new MemoryStream(data) : new ForwardOnly(data);

        using Raster<Rgba8> raster = Raster.Load<Rgba8>(stream);

        Assert.Equal(new Rgba8(30, 20, 10, 77), raster.Row(15)[5]);
        Assert.Empty(raster.Metadata.Text);
        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Tga.ExtensionInPixels");
    }

    private sealed class ForwardOnly(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }
}
