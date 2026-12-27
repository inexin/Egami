using System.Numerics;

using Egami.Fonts;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Canvas;

/// <summary>COLR gradients and foreground fills, on a glyph that covers a 100 pixel square.</summary>
public class ColorGradientTests
{
    private const int Red = 0;
    private const int Blue = 1;
    private const int Foreground = 0xFFFF;

    private static readonly RgbaF32 RedColor = new(1, 0, 0, 1);
    private static readonly RgbaF32 BlueColor = new(0, 0, 1, 1);

    [Theory]
    [InlineData(0, 50, 0.514f)]
    [InlineData(1, 50, 0.514f)]
    [InlineData(1, 70, 0.91f)]
    public void ARadialColorLineMayStartBeforeTheCircleOfRadiusZero(int extend, int x, float blue)
    {
        byte[] fill = SyntheticFont.Radial(500, 500, 0, 500, 500, 500, extend, (-0.5f, Red), (0.5f, Blue));
        Expect(blue, Draw(fill, Rgba8.Black)[(50 * 100) + x]);
    }

    [Fact]
    public void ARadialColorLineMayEndPastTheCircleOfRadiusZero()
    {
        byte[] fill = SyntheticFont.Radial(500, 500, 500, 500, 500, 0, 0, (0, Red), (1.999f, Blue));
        Expect(0.493f, Draw(fill, Rgba8.Black)[(50 * 100) + 50]);
    }

    [Fact]
    public void ARadialColorLineWhollyBeforeItsCirclesPadsWithItsEndColor()
    {
        byte[] fill = SyntheticFont.Radial(500, 500, 0, 500, 500, 100, 0, (-2, Red), (-1, Blue));
        RgbaF32[] pixels = Draw(fill, Rgba8.Black);
        Expect(1, pixels[(50 * 100) + 50]);
        Expect(1, pixels[(5 * 100) + 5]);
    }

    [Theory]
    [InlineData(-90, 270, 75, 25, 0.375f)]
    [InlineData(-90, 270, 75, 75, 1)]
    [InlineData(270, 450, 75, 25, 0)]
    public void ASweepIsSampledFromZeroToAFullTurnOnly(float start, float end, int x, int y, float blue)
    {
        // Below 0 and from 360 up, a COLR sweep is not sampled: those angles show the nearer end of the color line.
        byte[] fill = SyntheticFont.Sweep(500, 500, start, end, (0, Red), (1, Blue));
        Expect(blue, Draw(fill, Rgba8.Black)[(y * 100) + x]);
    }

    [Fact]
    public void AForegroundPaintKeepsItsPlaceOnTheCanvas()
    {
        var gradient = new LinearGradient(Vector2.Zero, new Vector2(100, 0), new GradientStop(0, RedColor), new GradientStop(1, BlueColor));
        Expect(0.905f, Draw(SyntheticFont.Solid(Foreground), gradient)[(50 * 100) + 90]);
    }

    // Red and blue mixed, by how much of it is blue.
    private static void Expect(float blue, RgbaF32 pixel)
        => Assert.True(
            Math.Abs(pixel.R - (1 - blue)) < 0.03f && Math.Abs(pixel.B - blue) < 0.03f && pixel.A > 0.99f,
            $"expected blue {blue}, got {pixel}");

    private static RgbaF32[] Draw(byte[] fill, Paint paint)
    {
        Typeface face = SyntheticFont.Build(1000, [SyntheticFont.Box(0, 0, 1000, 1000)], "A", transforms: 0, fill: fill);
        var font = new Font(face, 100);
        Assert.True(face.TryGetColorGlyph(face.GetGlyph('C'), null, out ColorGlyph? color));
        using Raster<RgbaF32> raster = Raster.Create<RgbaF32>(100, 100);
        using (RasterCanvas<RgbaF32> canvas = raster.CreateCanvas())
        {
            ColorGlyphDrawing.Draw(canvas, font, face, color, new Vector2(0, 100), paint);
        }

        return [.. Enumerable.Range(0, 100 * 100).Select(i => raster.Row(i / 100)[i % 100])];
    }

    private static RgbaF32[] Draw(byte[] fill, Rgba8 color) => Draw(fill, (Paint)color);
}
