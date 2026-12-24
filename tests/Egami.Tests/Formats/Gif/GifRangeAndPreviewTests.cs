using Egami.Formats;
using Egami.Formats.Gif;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Tests.Formats.Gif;

/// <summary>Frame ranges read by streaming, and the preview of a frame larger than the limits.</summary>
public class GifRangeAndPreviewTests
{
    [Theory]
    [InlineData(1, false, 2)]
    [InlineData(2, false, 1)]
    [InlineData(0, false, 3)]
    public void AStreamedOpenEndedRangeStartsWhereItSays(int start, bool fromEnd, int count)
    {
        Rgba8[] colors = [new(255, 0, 0, 255), new(0, 255, 0, 255), new(0, 0, 255, 255)];
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4);
        for (int i = 1; i < colors.Length; i++)
        {
            raster.Frames.Add(raster.Frames[0]);
        }

        for (int i = 0; i < colors.Length; i++)
        {
            for (int y = 0; y < 4; y++)
            {
                raster.Frames[i].Plane.Row(y).Fill(colors[i]);
            }
        }

        MemoryStream stream = new();
        raster.Save(stream, GifFormat.Info);
        ReaderOptions options = new() { Frames = new Index(start, fromEnd).. };

        using RasterDecoder decoder = RasterDecoder.Open(stream.ToArray(), options: options);
        using Raster<Rgba8> target = Raster.Create<Rgba8>(4, 4);
        List<Rgba8> read = [];
        while (decoder.ReadFrame(target) is not null)
        {
            read.Add(target.GetPixel(0, 0));
        }

        Assert.Equal(count, read.Count);
        Assert.Equal(colors[start..], read);
    }

    [Fact]
    public void APreviewOfAFrameBeyondTheLimitsIsRefused()
    {
        // A 10×10 screen with a two-color table, then a 4000×4000 image descriptor with part of its data.
        byte[] data =
        [
            .. "GIF89a"u8, 10, 0, 10, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255,
            0x2C, 0, 0, 0, 0, 0xA0, 0x0F, 0xA0, 0x0F, 0, 8, 255,
            .. new byte[200], // part of the first data sub-block
        ];
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = 1_000_000 } };
        using RasterDecoder decoder = RasterDecoder.OpenIncremental(context);
        decoder.Append(data);

        // The first frame is awaited: its data has not all arrived.
        Assert.False(decoder.NextFrame());
        using Raster<Rgba8> preview = Raster.Create<Rgba8>(10, 10);

        Assert.True(decoder.HeaderRead);
        Assert.Throws<LimitExceededException>(() => decoder.RenderPreview(preview));
    }
}
