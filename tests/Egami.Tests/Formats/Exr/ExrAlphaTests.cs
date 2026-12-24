using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Exr;
using Egami.Pixels;

using Builder = Egami.Tests.Formats.Exr.ExrLimitTests.Builder;

namespace Egami.Tests.Formats.Exr;

/// <summary>OpenEXR's premultiplied color and a raster's straight color.</summary>
public class ExrAlphaTests
{
    private const int Half16 = 1, Float32 = 2;

    [Theory]
    [InlineData(ExrPixelType.Half)]
    [InlineData(ExrPixelType.Float)]
    public void SavesColorPremultipliedAndLoadsItStraight(ExrPixelType type)
    {
        using Raster<RgbaF32> source = Raster.Create<RgbaF32>(2, 1);
        source.Metadata.ColorSpace = Egami.Metadata.ColorSpaceHint.Linear;
        source.Row(0)[0] = new RgbaF32(1, 0.5f, 0.25f, 0.5f);
        source.Row(0)[1] = new RgbaF32(1, 1, 1, 0);
        using MemoryStream file = new();
        source.Save(file, ExrFormat.Info, new ExrWriterOptions { PixelType = type });

        using Raster<GrayF32> red = ExrImage.ReadChannel(new MemoryStream(file.ToArray()), "R");
        Assert.Equal(0.5f, red.Row(0)[0].L);
        Assert.Equal(0f, red.Row(0)[1].L);
        using Raster<RgbaF32> loaded = Raster.Load<RgbaF32>(file.ToArray());
        Assert.Equal(source.Row(0)[0], loaded.Row(0)[0]);
    }

    [Theory]
    [InlineData(Half16)]
    [InlineData(Float32)]
    public void LoadsColorDividedByAlphaAndKeepsColorWithoutCoverage(int type)
    {
        // Two pixels: half covered, and light with no coverage. Channels A, B, G, R.
        Builder file = new() { MaxX = 1, Channels = [("A", type, 1, 1), ("B", type, 1, 1), ("G", type, 1, 1), ("R", type, 1, 1)] };
        file.Chunks.Add(Builder.Line(0, Samples(type, 0.5f, 0, 0.125f, 0.75f, 0.25f, 0.75f, 0.5f, 0.75f)));

        using Raster<RgbaF32> raster = Raster.Load<RgbaF32>(file.Build());

        Assert.Equal(new RgbaF32(1, 0.5f, 0.25f, 0.5f), raster.Row(0)[0]);
        Assert.Equal(new RgbaF32(0.75f, 0.75f, 0.75f, 0), raster.Row(0)[1]);
    }

    [Fact]
    public void LoadsLuminanceWithAlphaStraight()
    {
        Builder file = new() { Channels = [("A", Half16, 1, 1), ("Y", Half16, 1, 1)] };
        file.Chunks.Add(Builder.Line(0, Samples(Half16, 0.5f, 0.25f)));

        using Raster<RgbaF32> raster = Raster.Load<RgbaF32>(file.Build());

        Assert.Equal(new RgbaF32(0.5f, 0.5f, 0.5f, 0.5f), raster.Row(0)[0]);
    }

    [Fact]
    public void LoadsLuminanceAndChromaWithAlphaStraight()
    {
        // Zero chroma on a 2 × 2 picture: gray.
        Builder file = new()
        {
            MaxX = 1,
            MaxY = 1,
            Channels = [("A", Half16, 1, 1), ("BY", Half16, 2, 2), ("RY", Half16, 2, 2), ("Y", Half16, 1, 1)],
        };
        file.Chunks.Add(Builder.Line(0, Samples(Half16, 0.5f, 0.5f, 0, 0, 0.25f, 0.25f)));
        file.Chunks.Add(Builder.Line(1, Samples(Half16, 0.5f, 0.5f, 0.25f, 0.25f)));

        using Raster<RgbaF32> raster = Raster.Load<RgbaF32>(file.Build());

        Assert.Equal(new RgbaF32(0.5f, 0.5f, 0.5f, 0.5f), raster.Row(0)[0]);
        Assert.Equal(new RgbaF32(0.5f, 0.5f, 0.5f, 0.5f), raster.Row(1)[1]);
    }

    private static byte[] Samples(int type, params float[] values)
    {
        int size = type == Half16 ? 2 : 4;
        byte[] bytes = new byte[values.Length * size];
        for (int i = 0; i < values.Length; i++)
        {
            if (type == Half16)
            {
                BinaryPrimitives.WriteHalfLittleEndian(bytes.AsSpan(i * size), (Half)values[i]);
            }
            else
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * size), values[i]);
            }
        }

        return bytes;
    }
}
