using System.Globalization;
using System.Text;

using Egami.Drawing;
using Egami.Formats;
using Egami.Formats.Png;
using Egami.Svg;
using Egami.Pixels;

namespace Egami.Metafiles.Tests;

/// <summary>What a CGM may ask of the interpreter is bounded, and numbers past what drawing takes leave their element out.</summary>
public class CgmBoundsTests
{
    private const string NotApplied = "Metafile.CgmValueNotApplied";

    private static byte[] Text(string body, string descriptor = "", string mode = "direct") => Encoding.Latin1.GetBytes(
        $"BEGMF 'test'; mfversion 3; BEGPIC 'picture'; colrmode {mode}; vdcext (0,0) (200,200); {descriptor}" +
        $"BEGPICBODY; {body} ENDPIC; ENDMF;");

    private static byte[] Binary(Action<CgmBytes> body)
    {
        CgmBytes b = new();
        b.Begin();
        b.BeginPicture();
        body(b);
        return b.EndPicture().End();
    }

    /// <summary>Draws the file and returns what drawing it reports.</summary>
    private static List<EgamiDiagnostic> Drawn(byte[] file)
    {
        List<EgamiDiagnostic> drawn = [];
        MetafileRenderOptions options = new() { Width = 200, Height = 200, Context = EgamiContext.Default with { Diagnostics = drawn.Add } };
        Metafile.Load(file).Rasterize<Rgba8>(options).Dispose();
        return drawn;
    }

    private static string Exported(byte[] file)
    {
        Metafile metafile = Metafile.Load(file);
        using MemoryStream stream = new();
        using (SvgCanvas canvas = new(stream, 200, 200))
        {
            metafile.Draw(canvas, new RectF(0, 0, 200, 200));
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static int Occurrences(string text, string part) => text.Split(part).Length - 1;

    [Fact]
    public void CopiesWhoseTransformationOverflowsAreLeftOut()
    {
        StringBuilder body = new("begseg 1; linewidth 5; line (0,0) (10,10); endseg; ");
        for (int i = 2; i <= 7; i++)
        {
            body.Append(CultureInfo.InvariantCulture, $"begseg {i}; copyseg {i - 1} 1e30 1e30 1e30 1e30 0 0 no; endseg; ");
        }

        Assert.Contains(Drawn(Text(body.ToString(), "linewidthmode abs; ")), w => w.Id == NotApplied);
    }

    [Theory]
    [InlineData("1 1e10 0 1 1e30 255 0 0 0 0 255")]
    [InlineData("2 1e10 0 0 1e10 1 1e30 255 0 0 0 0 255")]
    [InlineData("3 1e30 0 0 1e30 0 255 0 0 0 255 0 0 0 255")]
    public void InterpolatedInteriorsPastEveryNumberAreDrawnHollow(string geometry)
    {
        List<EgamiDiagnostic> drawn = Drawn(Text($"interpint {geometry}; intstyle interp; rect 0 0 200 200;"));
        Assert.Contains(drawn, w => w.Id == NotApplied && w.Message.Contains("hollow", StringComparison.Ordinal));
    }

    [Fact]
    public void AGeometricPatternOfATinyExtentIsDrawnHollow()
    {
        byte[] file = Encoding.Latin1.GetBytes(
            "BEGMF 'test'; mfversion 3; vdctype real; BEGPIC 'picture'; colrmode direct; vdcext (0,0) (100,100); BEGPICBODY; " +
            "begseg 1; rect 0 0 10 10; endseg; geopatdef 1 1 0 0 1e-38 100; intstyle geopat; patindex 1; patsize 0 100 100 0; " +
            "rect 0 0 100 100; ENDPIC; ENDMF;");
        Assert.Contains(Drawn(file), w => w.Id == NotApplied && w.Message.Contains("hollow", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("scalemode metric 1e15; ", "restrtext 1e25 1 (0,0) final 'abc';")]
    [InlineData("", "charheight 1e-10; transparency off; restrtext 1e40 1 (0,0) final 'abc';")]
    public void RestrictedTextInABoxPastEveryNumberDraws(string descriptor, string text)
    {
        string body = "restrtexttype boxed_cap; begcompotextpath; line 100 20 100 180; endcompotextpath; gentextpathmode axis; " + text;
        foreach (string type in (string[])["boxed_cap", "justified"])
        {
            Drawn(Text(body.Replace("boxed_cap", type, StringComparison.Ordinal), descriptor));
            Drawn(Text($"restrtexttype {type}; textscoretype under on; {text}", descriptor));
        }
    }

    [Fact]
    public void PatternTablesThatEndEarlyAreNotAllocatedAgain()
    {
        byte[] file = Binary(b =>
        {
            for (int i = 0; i < 20; i++)
            {
                b.Ix(1).I(512).I(512).I(0).Command(5, 32);
            }
        });
        long before = GC.GetAllocatedBytesForCurrentThread();
        Metafile.Load(file);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 30_000_000);
    }

    private static byte[] Recoloured(int times, bool change)
    {
        string table = string.Concat(Enumerable.Repeat("(1) ", 512));
        StringBuilder body = new($"pattable 1 512 512 0 {table}; intstyle pat; patindex 1; ");
        for (int i = 0; i < times; i++)
        {
            int red = change && i % 2 == 0 ? 0 : 255;
            body.Append(CultureInfo.InvariantCulture, $"colrtable 1 {red} 0 0; rect 0 0 1 1; ");
        }

        return Text(body.ToString(), mode: "indexed");
    }

    [Fact]
    public void PatternsAreMadeAgainForNewColoursOnlySoOften()
    {
        Assert.Contains(Drawn(Recoloured(20, change: true)), w => w.Id == NotApplied && w.Message.Contains("colours", StringComparison.Ordinal));
        Assert.Empty(Drawn(Recoloured(60, change: false)));
    }

    private static string Protected(int regions, string body)
    {
        StringBuilder text = new();
        for (int i = 1; i <= regions; i++)
        {
            text.Append(CultureInfo.InvariantCulture, $"BEGPROTREGION {i}; rect 0 0 200 200; ENDPROTREGION; protregion {i} 2; ");
        }

        return text.Append("intstyle solid; fillcolr 255 0 0; cliprect 0 0 100 100; ").Append(body).ToString();
    }

    [Fact]
    public void ProtectionRegionsStayClippedWhileOnlyTheClipRectangleChanges()
    {
        string body = string.Concat(Enumerable.Repeat("clip off; rect 10 10 20 20; clip on; rect 10 10 20 20; ", 20));
        Assert.InRange(Occurrences(Exported(Text(Protected(8, body))), "<clipPath"), 1, 100);
    }

    [Fact]
    public void ProtectionRegionsChangedTooOftenLeaveOutWhatTheyProtect()
    {
        string body = string.Concat(Enumerable.Repeat("protregion 16 1; rect 0 0 1 1; protregion 16 2; rect 0 0 1 1; ", 200));
        Assert.Contains(Drawn(Text(Protected(16, body))), w => w.Id == NotApplied && w.Message.Contains("protection", StringComparison.Ordinal));
    }

    [Fact]
    public void TilesNotGivenAreFilledAsOneArea()
    {
        byte[] file = Text("begtilearray 0 200 0 270 64 64 1 1 1 1 0 0 0 0; endtilearray;");
        Assert.InRange(Occurrences(Exported(file), "<path"), 1, 4);
    }

    [Fact]
    public void TilesNotGivenAreBackground()
    {
        // Three by three tiles of 8 by 8 cells, a cell a unit, one tile given.
        byte[] file = Text(
            "begtilearray 0 200 0 270 3 3 8 8 1 1 0 0 0 0; bitonaltile 0 0 (0 0 0) (0 0 0) '' 00; endtilearray;",
            "backcolr 0 255 0; ");
        using Raster<Rgba8> raster = Metafile.Load(file).Rasterize<Rgba8>(new MetafileRenderOptions { Width = 200 });
        Rgba8 green = new(0, 255, 0, 255);
        Assert.Equal(new Rgba8(0, 0, 0, 255), raster.GetPixel(4, 4));
        Assert.Equal(green, raster.GetPixel(12, 4));
        Assert.Equal(green, raster.GetPixel(20, 4));
        Assert.Equal(green, raster.GetPixel(4, 12));
        Assert.Equal(green, raster.GetPixel(20, 20));
    }

    [Fact]
    public void AnImageTileIsNoLargerThanItsImage()
    {
        using Raster<Rgba8> pixel = Raster.Create<Rgba8>(1, 1);
        using MemoryStream stream = new();
        pixel.Save(stream, PngFormat.Info);
        byte[] png = stream.ToArray();

        // Six hundred million cells a line: no row of pixels that long can be made.
        byte[] file = Binary(b =>
        {
            b.P(0, 200).E(0).E(1).I(1).I(1).I(30000).I(30000).R(1).R(1).I(0).I(0).I(0).I(0).Command(0, 19);
            b.Ix(9).I(0).I(8).S([]);
            foreach (byte o in png)
            {
                b.Signed(o, 8);
            }

            b.Command(4, 29).Command(0, 20);
        });
        long before = GC.GetAllocatedBytesForCurrentThread();
        List<EgamiDiagnostic> drawn = Drawn(file);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000_000);
    }

    [Fact]
    public void CopiesAreBoundedBySizeAsWellAsByCount()
    {
        StringBuilder body = new("begseg 1; polygon");
        for (int i = 0; i < 1200; i++)
        {
            body.Append(CultureInfo.InvariantCulture, $" {i % 200} {i % 7}");
        }

        body.Append("; endseg; begseg 2; ").Insert(body.Length, "copyseg 1 1 0 0 1 0 0 no; ", 100).Append("endseg; ")
            .Insert(body.Length, "copyseg 2 1 0 0 1 0 0 no; ", 100);
        Metafile metafile = Metafile.Load(Text(body.ToString()));
        Assert.Contains(metafile.Warnings, w => w.Id == NotApplied && w.Message.Contains("copied", StringComparison.Ordinal));
    }

    [Fact]
    public void GeometricPatternsAreRenderedAtOnlySoManySizes()
    {
        StringBuilder body = new("begseg 1; rect 0 0 5 5; endseg; geopatdef 1 1 0 0 10 10; intstyle geopat; patindex 1; ");
        for (int i = 0; i < 600; i++)
        {
            body.Append(CultureInfo.InvariantCulture, $"patsize 0 {20 + (i % 300)} {20 + (i / 300)} 0; rect 0 0 2 2; ");
        }

        Assert.Contains(Drawn(Text(body.ToString())), w => w.Id == NotApplied && w.Message.Contains("sizes", StringComparison.Ordinal));
    }
}
