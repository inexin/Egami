using System.Runtime.InteropServices;

using Egami.Formats.Jxl;

namespace Egami.Tests.Formats.Jxl;

/// <summary>A tile of the group pipeline's chroma upsampling is bit for bit the same as that part of the whole plane upsampled.</summary>
public class JxlChromaUpsamplerTests
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 3)]
    [InlineData(17, 9)]
    [InlineData(33, 40)]
    [InlineData(256, 131)]
    [InlineData(299, 270)]
    public void TilesAreTheSameAsTheWholePlane(int width, int height)
    {
        Random random = new(5);
        foreach ((int hs, int vs) in (ReadOnlySpan<(int, int)>)[(1, 1), (1, 0), (0, 1), (0, 0)])
        {
            int w = (width + hs) >> hs;
            int h = (height + vs) >> vs;
            int stride = w + 8;
            float[] plane = new float[stride * h];
            for (int i = 0; i < plane.Length; i++)
            {
                plane[i] = random.NextSingle() - 0.5f;
            }

            float[] whole = JxlImageDecoder.ChromaUpsample(plane, stride, hs, vs, width, height);
            // The whole plane comes back cropped to the image.
            foreach ((int tileWidth, int tileHeight) in (ReadOnlySpan<(int, int)>)[(256, 128), (16, 2), (48, 6)])
            {
                float[] tile = new float[tileWidth * tileHeight];
                float[] scratch = new float[JxlChromaUpsampler.Scratch(tileWidth)];
                for (int y0 = 0; y0 < height; y0 += tileHeight)
                {
                    for (int x0 = 0; x0 < width; x0 += tileWidth)
                    {
                        int x1 = Math.Min(x0 + tileWidth, width);
                        int y1 = Math.Min(y0 + tileHeight, height);
                        JxlChromaUpsampler.Tile(plane, stride, w, h, hs, vs, x0, y0, x1, y1, tile, scratch);
                        for (int y = y0; y < y1; y++)
                        {
                            Assert.True(
                                MemoryMarshal.AsBytes(whole.AsSpan((y * width) + x0, x1 - x0)).SequenceEqual(MemoryMarshal.AsBytes(tile.AsSpan((y - y0) * (x1 - x0), x1 - x0))),
                                $"{width}×{height} {hs}{vs}, tile {tileWidth}×{tileHeight} at {x0}, {y}");
                        }
                    }
                }
            }
        }
    }
}
