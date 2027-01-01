using System.Buffers.Binary;

using Egami.Formats.Extended.Tests.Krita;
using Egami.Formats.Extended.Tests.OpenRaster;
using Egami.Formats.Extended.Layers;
using Egami.Formats.Layers;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Layered;

/// <summary>What one load of a layered ZIP file may decompress, however often its layers and masks name an entry.</summary>
public sealed class LayeredZipLimitTests
{
    private static readonly EgamiContext Context = EgamiContext.Default.WithExtendedFormats();

    // 4 MiB of memory lets one load decompress 128 MiB.
    private static readonly EgamiContext Small = Context with { Limits = new SafetyLimits { MaxTotalBytes = 4 << 20 } };

    /// <summary>Tile data of no tiles, followed by <paramref name="padding"/> bytes.</summary>
    private static byte[] Padded(int pixelSize, int padding) => [.. KraFile.Tiles(pixelSize, []), .. new byte[padding]];

    [Theory]
    [InlineData("transparencymask")]
    [InlineData("filtermask")]
    public void MasksThatNameOneFileCountItEachTime(string type)
    {
        string masks = KraFile.Masks([.. Enumerable.Repeat(KraFile.Mask("m", type, "filtername=\"invert\""), 60)]);
        byte[] file = KraFile.Create(1, 1, KraFile.Layer("a", content: masks),
            [.. KraFile.Paint("a", 1, 1, 4, static (_, _) => [0, 0, 255, 255]), (KraFile.Path("m.pixelselection"), Padded(1, 3 << 20))]);

        Assert.Throws<LimitExceededException>(() => Raster.Load(file, Small));
        Assert.Throws<LimitExceededException>(() => LayeredImage.ReadLayers(new MemoryStream(file), context: Small).Dispose());
    }

    [Fact]
    public void LayersThatNameOneFileCountItEachTime()
    {
        string layers = string.Concat(Enumerable.Repeat(KraFile.Layer("a"), 60));
        byte[] file = KraFile.Create(1, 1, layers, [(KraFile.Path("a"), Padded(4, 3 << 20))]);

        Assert.Throws<LimitExceededException>(() => Raster.Load(file, Small));
    }

    [Fact]
    public void TilesDecompressedAgainAndAgainCount()
    {
        // 6,000 tiles of 16 KiB at one place, each a few hundred bytes compressed.
        byte[] tiles = KraFile.Tiles(4, [.. Enumerable.Repeat((0, 0, new byte[64 * 64 * 4]), 6000)]);
        string layers = string.Concat(Enumerable.Repeat(KraFile.Layer("a"), 2));
        byte[] file = KraFile.Create(64, 64, layers, [(KraFile.Path("a"), tiles)]);

        Assert.Throws<LimitExceededException>(() => Raster.Load(file, Small));
    }

    [Fact]
    public void AFileThatNamesEachEntryOnceLoadsUnderTheSameLimit()
    {
        string layers = string.Concat(Enumerable.Range(0, 30).Select(i => KraFile.Layer("l" + i)));
        byte[] file = KraFile.Create(256, 256, layers, [.. Enumerable.Range(0, 30).SelectMany(i => KraFile.Paint("l" + i, 256, 256, 4, static (_, _) => [0, 0, 255, 255]))]);

        using Raster<Rgba8> flat = Raster.Load<Rgba8>(new MemoryStream(file), Small);

        Assert.Equal(new Rgba8(255, 0, 0, 255), flat.Row(255)[255]);
        Assert.Empty(flat.Metadata.Warnings);
    }

    [Fact]
    public void OpenRasterLayersThatNameOnePictureCountItEachTime()
    {
        byte[] png = WithPrivateChunk(OraFile.Png(1, 1, new Rgba8(255, 0, 0, 255)), 3 << 20);
        string layers = string.Concat(Enumerable.Repeat("<layer src=\"data/a.png\"/>", 60));
        byte[] file = OraFile.Create(1, 1, layers, [("data/a.png", png)]);

        Assert.Throws<LimitExceededException>(() => Raster.Load(file, Small));
    }

    /// <summary>Puts a private chunk of zeros, which a reader skips, before the PNG's end.</summary>
    private static byte[] WithPrivateChunk(byte[] png, int length)
    {
        byte[] chunk = new byte[12 + length];
        BinaryPrimitives.WriteInt32BigEndian(chunk, length);
        "prVt"u8.CopyTo(chunk.AsSpan(4));
        uint crc = uint.MaxValue;
        foreach (byte b in chunk.AsSpan(4, 4 + length))
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + length), ~crc);
        return [.. png.AsSpan(0, png.Length - 12), .. chunk, .. png.AsSpan(png.Length - 12)];
    }
}
