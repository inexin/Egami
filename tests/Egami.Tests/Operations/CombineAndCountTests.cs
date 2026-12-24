using System.Numerics;
using System.Runtime.InteropServices;

using Egami.Colors;
using Egami.Formats.Png;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Tests.Operations;

/// <summary>Combining across color models, counting colors of wide pixel types, and transparent pixels in a fixed palette.</summary>
public class CombineAndCountTests
{
    [Fact]
    public void AppendTakesImagesOfAnotherColorModel()
    {
        using Raster<Gray8> gray = Raster.Create(4, 4, new Gray8(100));
        gray.Metadata.SetColorProfile(ColorProfile.CreateGray(TransferFunction.Gamma(2.2)));
        using Raster<Rgba8> white = Raster.Create(4, 4, Rgba8.White);

        using Raster combined = Raster.Append([gray, white]);
        Raster<Gray8> canvas = Assert.IsType<Raster<Gray8>>(combined);
        Assert.Equal(100, canvas.GetPixel(0, 0).L);
        Assert.Equal(255, canvas.GetPixel(4, 0).L);
    }

    [Fact]
    public void AppendTakesAnInkImageWithoutAProfileBesideAnRgbOne()
    {
        using Raster<Rgba8> first = Raster.Create(4, 4, Rgba8.White);
        first.Metadata.SetColorProfile(ColorProfile.DisplayP3);
        using Raster<Cmyk8> inks = Raster.Create(4, 4, new Cmyk8(0, 0, 0, 0));

        using Raster combined = Raster.Append([first, inks]);
        Assert.Equal(8, combined.Width);
    }

    [Fact]
    public void CountColorsTellsWidePixelsApartByAllTheirBytes()
    {
        using Raster<Wide> raster = Raster.Create<Wide>(4, 4);
        for (int i = 0; i < 16; i++)
        {
            raster.SetPixel(i % 4, i / 4, new Wide(1, 1, i / 2, 1));
        }

        Assert.Equal(8, raster.CountColors());
    }

    [Theory]
    [InlineData(DitherMode.None)]
    [InlineData(DitherMode.FloydSteinberg)]
    public void TransparentPixelsTakeTheTransparentEntryOfAFixedPalette(DitherMode dither)
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(8, 8);
        raster.SetPixel(0, 0, new Rgba8(255, 0, 0, 255));
        PaletteOptions palette = new()
        {
            FixedPalette = Palette.FromColors([Rgba8.Black, Rgba8.White, Rgba8.Transparent], transparentIndex: 2),
            Dither = dither,
        };
        using MemoryStream file = new();
        raster.Save(file, "png", new PngWriterOptions { ColorType = PngColorType.Palette, Palette = palette });
        using Raster<Rgba8> back = Raster.Load<Rgba8>(file.ToArray());
        Assert.Equal(0, back.GetPixel(5, 5).A);
        Assert.Equal(255, back.GetPixel(0, 0).A);
    }

    // A pixel twice as wide as the widest number.
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Wide(double r, double g, double b, double a) : IPixelType<Wide>
    {
        private readonly double _r = r;
        private readonly double _g = g;
        private readonly double _b = b;
        private readonly double _a = a;

        public static PixelLayoutInfo Layout => new(PixelChannelOrder.Other, PixelChannelType.Other, AlphaKind.None);

        public static Wide FromScaled(Vector4 rgba) => new(rgba.X, rgba.Y, rgba.Z, rgba.W);

        public static Wide FromRgba8(Rgba8 value) => FromScaled(value.ToScaled());

        public Vector4 ToScaled() => new((float)_r, (float)_g, (float)_b, (float)_a);

        public Rgba8 ToRgba8() => Rgba8.FromScaled(ToScaled());

        public bool Equals(Wide other) => _r == other._r && _g == other._g && _b == other._b && _a == other._a;

        public override bool Equals(object? obj) => obj is Wide other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(_r, _g, _b, _a);
    }
}
