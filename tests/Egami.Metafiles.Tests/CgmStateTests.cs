using System.Text;

using Egami.Fonts;
using Egami.Pixels;

namespace Egami.Metafiles.Tests;

/// <summary>What a CGM picture draws after its attributes or colours change.</summary>
public class CgmStateTests
{
    private static readonly Rgba8 Red = new(255, 0, 0, 255);
    private static readonly Rgba8 Blue = new(0, 0, 255, 255);
    private static readonly Rgba8 White = new(255, 255, 255, 255);

    private static Raster<Rgba8> Render(string body, string descriptor = "", string metafile = "", string colours = "direct")
    {
        byte[] file = Encoding.Latin1.GetBytes(
            $"BEGMF 'test'; mfversion 3; {metafile}BEGPIC 'picture'; colrmode {colours}; vdcext (0,0) (200,200); {descriptor}" +
            $"BEGPICBODY; {body} ENDPIC; ENDMF;");
        Metafile loaded = Metafile.Load(file);
        FontCollection fonts = new();
        fonts.Add(EmfImageTextTests.Noto);
        Raster<Rgba8> raster = loaded.Rasterize<Rgba8>(new MetafileRenderOptions { Background = new RgbaF32(1, 1, 1, 1), Fonts = fonts });
        Assert.Empty(loaded.Warnings);
        return raster;
    }

    /// <summary>The pixel at VDC (x, y) of the 200 unit picture.</summary>
    private static Rgba8 At(Raster<Rgba8> raster, int x, int y) => raster.GetPixel(x, 199 - y);

    [Fact]
    public void APatternFollowsTheTransparentCellColour()
    {
        using Raster<Rgba8> raster = Render(
            "pattable 1 2 1 0 (255 0 0 0 0 255); patsize 0 40 40 0; fillrefpt 0 0; intstyle pat; rect 0 0 80 40; " +
            "transpcellcolr on 255 0 0; rect 0 100 80 140;");

        Assert.Equal(Red, At(raster, 10, 20));
        Assert.Equal(White, At(raster, 10, 120));
        Assert.Equal(Blue, At(raster, 30, 120));
    }

    [Fact]
    public void AnInheritedSizeIsReadInTheModeItWasSetIn()
    {
        using Raster<Rgba8> raster = Render(
            "linecolr 255 0 0; linewidth 30; inhfilter linewidth stlist; copyseg 1 1 0 0 1 0 0 no;",
            descriptor: "linewidthmode abs; ",
            metafile: "begseg 1; line (20,100) (180,100); endseg; ");

        Assert.NotEqual(White, At(raster, 100, 110));
        Assert.NotEqual(White, At(raster, 100, 90));
    }

    [Fact]
    public void AGeometricPatternFollowsTheColourTable()
    {
        using Raster<Rgba8> raster = Render(
            "begseg 1; intstyle solid; fillcolr 5; rect 0 0 10 10; endseg; geopatdef 1 1 0 0 10 10; patsize 0 20 20 0; " +
            "colrtable 5 255 0 0; intstyle geopat; rect 0 0 40 40; colrtable 5 0 0 255; rect 100 100 140 140;",
            colours: "indexed");

        Assert.Equal(Red, At(raster, 10, 10));
        Assert.Equal(Blue, At(raster, 110, 110));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(0.5)]
    public void TheSpacingOfTextGoingDownDoesNotDependOnTheExpansion(double expansion)
    {
        static (int Top, int Bottom) Ink(double expansion)
        {
            using Raster<Rgba8> raster = Render(FormattableString.Invariant(
                $"charheight 20; charexpan {expansion}; charspace 1; textpath down; text (100,180) final 'II';"));
            int top = int.MaxValue, bottom = -1;
            for (int y = 0; y < raster.Height; y++)
            {
                if (raster.Row(y).ToArray().Any(p => p.G < 128))
                {
                    (top, bottom) = (Math.Min(top, y), y);
                }
            }

            return (top, bottom);
        }

        Assert.Equal(Ink(1), Ink(expansion));
    }
}
