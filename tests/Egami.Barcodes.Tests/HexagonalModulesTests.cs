using Egami.Drawing;
using Egami.Pixels;

namespace Egami.Barcodes.Tests;

public class HexagonalModulesTests
{
    private const float Tall = 1.1547005f, Pitch = 0.8660254f;

    [Fact]
    public void HexagonsSitOnOffsetRows()
    {
        bool[] dark = new bool[30 * 33];
        dark[0] = true; // row 0, column 0
        dark[30 + 3] = true; // row 1, column 3: half a module to the right
        BarcodeModules modules = BarcodeModules.CreateHexagonal(30, 33, dark);
        Assert.True(modules.IsHexagonal);
        Assert.False(modules.IsLinear);
        Barcode barcode = Barcode.FromModules(BarcodeFormat.MaxiCode, modules);
        Assert.Equal(1, barcode.QuietZone);

        using Raster<Gray8> image = barcode.ToRaster(20);
        Assert.Equal(32 * 20, image.Width);
        Assert.Equal((int)MathF.Ceiling(((32 * Pitch) + Tall + 2) * 20), image.Height);
        Assert.Equal(0, Pixel(image, 1 + 0.5f, 1 + (Tall / 2)));
        Assert.Equal(0, Pixel(image, 1 + 4f, 1 + Pitch + (Tall / 2)));
        Assert.Equal(255, Pixel(image, 1 + 3f, 1 + Pitch + (Tall / 2)));
        Assert.Equal(255, Pixel(image, 1 + 1.5f, 1 + (Tall / 2)));
    }

    [Fact]
    public void MaxiCodeHasABullseye()
    {
        Barcode barcode = Barcode.FromModules(BarcodeFormat.MaxiCode, BarcodeModules.CreateHexagonal(30, 33, new bool[30 * 33]));
        using Raster<Gray8> image = barcode.ToRaster(20);
        float cx = 1 + 14.5f, cy = 1 + (((32 * Pitch) + Tall) / 2);
        float step = (9 - Tall) / 5;

        // Light centre, then dark, light, dark, light, dark rings, each a step wide, out to 9 modules across.
        for (int ring = 0; ring < 6; ring++)
        {
            float radius = (Tall + (step * ring) + (step / 2)) / 2;
            byte expected = ring % 2 == 0 ? (byte)0 : (byte)255;
            Assert.Equal(expected, Pixel(image, cx + radius, cy));
            Assert.Equal(expected, Pixel(image, cx, cy - radius));
        }

        Assert.Equal(255, Pixel(image, cx, cy));
        Assert.Equal(255, Pixel(image, cx + 4.7f, cy));
    }

    [Fact]
    public void PathMatchesTheRaster()
    {
        Barcode barcode = Sample();
        Egami.Drawing.Path path = barcode.ToPath(2);
        RectF bounds = path.Bounds;
        Assert.InRange(bounds.Left, 2f, 2.6f);
        Assert.InRange(bounds.Right, 61.4f, 62f);
        Assert.InRange(bounds.Bottom, (((32 * Pitch) + Tall + 1) * 2) - 0.6f, ((32 * Pitch) + Tall + 1) * 2);
    }

    [Fact]
    public void DrawsOnACanvas()
    {
        Barcode barcode = Sample();
        using Raster<Gray8> expected = barcode.ToRaster(10);
        using Raster<Gray8> image = Raster.Create(expected.Width, expected.Height, new Gray8(255));
        using (RasterCanvas<Gray8> canvas = image.CreateCanvas())
        {
            canvas.DrawBarcode(barcode, System.Numerics.Vector2.Zero, 10, Rgba8.Black);
        }

        for (int y = 0; y < image.Height; y++)
        {
            Assert.True(image.Row(y).SequenceEqual(expected.Row(y)));
        }
    }

    [Fact]
    public void FormatsAndModulesMustAgree()
    {
        BarcodeModules hexagons = BarcodeModules.CreateHexagonal(30, 33, new bool[30 * 33]);
        Assert.Throws<ArgumentException>(() => Barcode.FromModules(BarcodeFormat.Qr, hexagons));
        Assert.Throws<ArgumentException>(() => Barcode.FromModules(BarcodeFormat.MaxiCode, BarcodeModules.Create(30, 33, new bool[30 * 33])));
        Assert.Throws<ArgumentException>(() => BarcodeModules.CreateHexagonal(30, 33, new bool[10]));
        Assert.False(Barcode.Qr("A").Modules.IsHexagonal);
    }

    /// <summary>A MaxiCode grid with every other module of every row dark, and every even row's last.</summary>
    private static Barcode Sample()
    {
        bool[] dark = new bool[30 * 33];
        for (int i = 0; i < dark.Length; i++)
        {
            dark[i] = (i % 30) % 2 == (i / 30) % 2 || (i % 30 == 29 && (i / 30) % 2 == 0);
        }

        return Barcode.FromModules(BarcodeFormat.MaxiCode, BarcodeModules.CreateHexagonal(30, 33, dark));
    }

    /// <summary>The pixel at a point given in modules from the image's top-left corner.</summary>
    private static byte Pixel(Raster<Gray8> image, float x, float y) => image.Row((int)(y * 20))[(int)(x * 20)].L;
}
