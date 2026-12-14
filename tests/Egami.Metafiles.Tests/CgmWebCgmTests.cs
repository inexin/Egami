using System.Text;

using Egami.Fonts;
using Egami.Pixels;

namespace Egami.Metafiles.Tests;

/// <summary>What the WebCGM test suite showed: its profile's defaults and the rules its drawings rely on.</summary>
public class CgmWebCgmTests
{
    private const string WebCgm = "mfdesc '\"ProfileId:WebCGM\" \"ProfileEd:1.0\"'; ";

    private static readonly Rgba8 s_red = new(255, 0, 0, 255);
    private static readonly Rgba8 s_green = new(0, 255, 0, 255);
    private static readonly Rgba8 s_blue = new(0, 0, 255, 255);
    private static readonly Rgba8 s_white = new(255, 255, 255, 255);

    private static byte[] Text(string body, int version = 3, string metafile = "") => Encoding.Latin1.GetBytes(
        $"BEGMF 'test'; mfversion {version}; {metafile}BEGPIC 'picture'; colrmode direct; vdcext (0,0) (200,200); " +
        $"BEGPICBODY; {body} ENDPIC; ENDMF;");

    private static Raster<Rgba8> Render(byte[] file)
    {
        Metafile metafile = Metafile.Load(file);
        Assert.Equal("", string.Join("; ", metafile.Warnings.Select(w => w.Message)));
        FontCollection fonts = new();
        fonts.Add(EmfImageTextTests.Noto);
        return metafile.Rasterize<Rgba8>(new MetafileRenderOptions { Background = new RgbaF32(1, 1, 1, 1), Fonts = fonts });
    }

    /// <summary>The pixel at VDC (x, y) of the 200 unit picture.</summary>
    private static Rgba8 At(Raster<Rgba8> raster, int x, int y) => raster.GetPixel(x, 199 - y);

    private static bool Same(Raster<Rgba8> one, Raster<Rgba8> other)
    {
        for (int y = 0; y < one.Height; y++)
        {
            if (!one.Row(y).SequenceEqual(other.Row(y)))
            {
                return false;
            }
        }

        return true;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void WebCgmVersions1And2RestrictTextBetweenBaselineAndCapitals(int version)
    {
        const string Body = "textcolr 0 0 0; charheight 40; restrtext 150 80 (20,20) final 'HH';";
        using Raster<Rgba8> webCgm = Render(Text(Body, version, WebCgm));
        using Raster<Rgba8> boxedCap = Render(Text("restrtexttype 2; " + Body));
        using Raster<Rgba8> basic = Render(Text(Body, version));
        Assert.True(Same(boxedCap, webCgm));
        Assert.False(Same(basic, webCgm));
    }

    [Fact]
    public void TheTransparentCellColourEscapeLetsWhatIsUnderShow()
    {
        // The record: an enumerated indicator (data type 5), then a direct colour (data type 3).
        byte[] file = Text(
            "intstyle solid; fillcolr 0 0 255; rect 0 0 200 200; escape 22 '5 1 on 3 1 255 0 0'; " +
            "cellarray (0,0) (200,200) (200,0) 2 1 0 (255 0 0, 0 255 0);");
        using Raster<Rgba8> raster = Render(file);
        Assert.Equal(s_blue, At(raster, 50, 100));
        Assert.Equal(s_green, At(raster, 150, 100));
    }

    [Fact]
    public void ALineThinnerThanAPixelIsDrawnAPixelWideInPixels()
    {
        using Raster<Rgba8> raster = Render(Text("linewidthmode abs; linecolr 0 0 0; linewidth 0.01; line (10,100.5) (190,100.5);"));
        Assert.InRange(At(raster, 100, 100).R, 0, 32);
    }

    [Fact]
    public void AJoinTheFileDoesNotChooseMakesNoSpikeWhereALineTurnsBack()
    {
        using Raster<Rgba8> raster = Render(Text("linewidthmode abs; linecolr 0 0 0; linewidth 8; line (10,100) (150,100) (10,102);"));
        Assert.NotEqual(s_white, At(raster, 140, 101));
        Assert.Equal(s_white, At(raster, 190, 101));
    }

    [Fact]
    public void ACrossMarkerIsAsWideAndHighAsItsSize()
    {
        using Raster<Rgba8> raster = Render(Text("markersizemode abs; markercolr 0 0 0; markertype 5; markersize 80; marker (100,100);"));
        Assert.NotEqual(s_white, At(raster, 137, 137));
        Assert.Equal(s_white, At(raster, 143, 143));
    }

    [Fact]
    public void EachColourSelectionModeKeepsItsOwnColours()
    {
        using Raster<Rgba8> raster = Render(Text(
            "intstyle solid; fillcolr 255 0 0; colrmode indexed; colrtable 2 0 255 0; fillcolr 2; rect 0 0 50 50; " +
            "colrmode direct; rect 100 0 150 50; fillcolr 0 0 255; colrmode indexed; rect 0 100 50 150;"));
        Assert.Equal(s_green, At(raster, 25, 25));
        Assert.Equal(s_red, At(raster, 125, 25));
        Assert.Equal(s_green, At(raster, 25, 125));
    }
}
