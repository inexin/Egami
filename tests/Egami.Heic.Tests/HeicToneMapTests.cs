using Egami.Colors;
using Egami.Formats.Heic;
using Egami.Pixels;

namespace Egami.Heic.Tests;

/// <summary>ST 2094-50 curves in HEIC files, in the HAGC tag of the ICC profile.</summary>
public class HeicToneMapTests
{
    private static readonly EgamiContext Context = new EgamiContext().WithHeic();

    [Theory]
    [InlineData(0, 0)]
    [InlineData(12, 13)] // Display P3
    [InlineData(9, 16)] // BT.2100 PQ
    public void SavesReadsAndRemovesACurve(byte primaries, byte transfer)
    {
        Assert.True(AdaptiveToneMap.TryParse(Convert.FromHexString("008003E8"), out AdaptiveToneMap? curve));
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(32, 24, new Rgb8(200, 100, 50), Context);
        if (primaries != 0)
        {
            raster.Metadata.CodePoints = new ColorCodePoints(primaries, transfer, 0, true);
        }

        raster.Metadata.Hdr = new HdrMetadata { AdaptiveToneMap = curve };
        using Raster back = Load(raster);
        Assert.Equal(curve, back.Metadata.Hdr?.AdaptiveToneMap);
        if (primaries != 0)
        {
            ColorProfile expected = ColorProfile.FromCodePoints(new ColorCodePoints(primaries, transfer, 0, true))!;
            Assert.True(back.Metadata.GetColorProfile().IsEquivalentTo(expected), back.Metadata.GetColorProfile().Name);
            Assert.Equal(expected.IsHdr, back.Metadata.GetColorProfile().IsHdr);
        }

        back.Metadata.Hdr = null;
        using Raster removed = Load(back);
        Assert.Null(removed.Metadata.Hdr?.AdaptiveToneMap);
    }

    private static Raster Load(Raster raster)
    {
        MemoryStream stream = new();
        raster.Save(stream, "heic", new HeicWriterOptions());
        stream.Position = 0;
        return Raster.Load(stream, Context);
    }
}
