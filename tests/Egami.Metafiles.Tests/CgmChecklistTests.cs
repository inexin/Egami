using System.Text;

using Egami.Fonts;
using Egami.Pixels;

namespace Egami.Metafiles.Tests;

/// <summary>
/// What the closing of the CGM checklist (docs/research/cgm/checklist.md) found no test for: elements no test read in the
/// binary encoding, and EDGE COLOUR, which none read in either.
/// </summary>
public class CgmChecklistTests
{
    private static readonly Rgba8 s_red = new(255, 0, 0, 255);
    private static readonly Rgba8 s_blue = new(0, 0, 255, 255);
    private static readonly Rgba8 s_white = new(255, 255, 255, 255);

    private static byte[] Text(string body) => Encoding.Latin1.GetBytes(
        $"BEGMF 'test'; mfversion 3; BEGPIC 'picture'; colrmode direct; vdcext (0,0) (200,200); BEGPICBODY; {body} ENDPIC; ENDMF;");

    private static byte[] Binary(Action<CgmBytes> body, Action<CgmBytes>? descriptor = null, Action<CgmBytes>? metafile = null)
    {
        CgmBytes b = new();
        b.Begin();
        metafile?.Invoke(b);
        b.BeginPicture(descriptor: descriptor);
        body(b);
        return b.EndPicture().End();
    }

    private static Raster<Rgba8> Render(byte[] file, out Metafile metafile)
    {
        metafile = Metafile.Load(file);
        FontCollection fonts = new();
        fonts.Add(EmfImageTextTests.Noto);
        return metafile.Rasterize<Rgba8>(new MetafileRenderOptions { Background = new RgbaF32(1, 1, 1, 1), Fonts = fonts });
    }

    private static void AssertSame(Raster<Rgba8> expected, Raster<Rgba8> actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.True(expected.Row(y).SequenceEqual(actual.Row(y)), $"Row {y} differs.");
        }
    }

    /// <summary>The pixel at VDC (x, y) of the 200 unit picture.</summary>
    private static Rgba8 At(Raster<Rgba8> raster, int x, int y) => raster.GetPixel(x, 199 - y);

    private static void Fill(CgmBytes b, int red, int green, int blue)
    {
        b.E(1).Command(5, 22);
        b.Rgb(red, green, blue).Command(5, 23);
    }

    private static void Square(CgmBytes b, int x, int y, int side) => b.P(x, y).P(x + side, y + side).Command(4, 11);

    [Fact]
    public void TheDescriptorElementsAreReadFromBinary()
    {
        byte[] file = Binary(
            b =>
            {
                b.R(4).Command(3, 19); // MITRE LIMIT
                Fill(b, 100, 0, 0);
                Square(b, 0, 0, 100);
            },
            d =>
            {
                d.E(0).Float(1).Command(2, 9); // DEVICE VIEWPORT SPECIFICATION MODE
                d.R(0).R(0).R(1).R(1).Command(2, 8); // DEVICE VIEWPORT
                d.E(0).E(0).E(0).Command(2, 10); // DEVICE VIEWPORT MAPPING
                d.E(0).Command(2, 16); // INTERIOR STYLE SPECIFICATION MODE
            },
            m =>
            {
                m.Rgb(0, 0, 0).Rgb(100, 100, 100).Command(1, 10); // COLOUR VALUE EXTENT: 100 is full
                m.I(1).Ix(-1).Ix(1).Command(1, 11); // METAFILE ELEMENT LIST
                m.E(0).S("B").Command(1, 14); // CHARACTER SET LIST
                m.E(1).Command(1, 15); // CHARACTER CODING ANNOUNCER
                m.I(16).Command(1, 16); // NAME PRECISION
                m.P(0, 0).P(300, 300).Command(1, 17); // MAXIMUM VDC EXTENT
                m.I(0).I(255).Command(1, 18); // SEGMENT PRIORITY EXTENT
            });

        using Raster<Rgba8> raster = Render(file, out Metafile metafile);

        Assert.Equal(
            ["DEVICE VIEWPORT SPECIFICATION MODE", "DEVICE VIEWPORT", "DEVICE VIEWPORT MAPPING"],
            metafile.Warnings.Select(w => w.Message[..w.Message.IndexOf(" is not", StringComparison.Ordinal)]));
        Assert.Equal(s_red, At(raster, 50, 50));
        Assert.Equal(s_white, At(raster, 150, 150));
    }

    [Fact]
    public void TheColourModelIsReadFromBinary()
    {
        byte[] file = Binary(
            b =>
            {
                b.E(1).Command(5, 22);
                b.Signed(0, 8).Signed(255, 8).Signed(255, 8).Signed(0, 8).Command(5, 23); // cyan, magenta, yellow, black
                Square(b, 0, 0, 100);
            },
            metafile: m => m.Ix(4).Command(1, 19));

        using Raster<Rgba8> raster = Render(file, out Metafile metafile);

        Assert.Empty(metafile.Warnings);
        Assert.Equal(s_red, At(raster, 50, 50));
    }

    [Theory]
    [InlineData(20)] // COLOUR CALIBRATION
    [InlineData(21)] // FONT PROPERTIES
    [InlineData(22)] // GLYPH MAPPING
    public void WhatTheDescriptorHoldsAndIsNotAppliedIsNamed(int id)
    {
        byte[] file = Binary(
            b =>
            {
                Fill(b, 255, 0, 0);
                Square(b, 0, 0, 100);
            },
            metafile: m => m.Ix(1).Command(1, id));

        using Raster<Rgba8> raster = Render(file, out Metafile metafile);

        Assert.Equal("Metafile.CgmElementNotDrawn", Assert.Single(metafile.Warnings).Id);
        Assert.Equal(s_red, At(raster, 50, 50));
    }

    [Fact]
    public void APolysymbolIsNamed()
    {
        byte[] file = Binary(b =>
        {
            b.Ix(1).P(150, 150).Command(4, 27);
            Fill(b, 255, 0, 0);
            Square(b, 0, 0, 100);
        });

        using Raster<Rgba8> raster = Render(file, out Metafile metafile);

        Assert.Equal("Metafile.CgmElementNotDrawn", Assert.Single(metafile.Warnings).Id);
        Assert.Equal(s_red, At(raster, 50, 50));
    }

    [Fact]
    public void AnEdgeHasTheEdgeColour()
    {
        byte[] binary = Binary(b =>
        {
            Fill(b, 255, 0, 0);
            b.Rgb(0, 0, 255).Command(5, 29);
            b.R(50).Command(5, 28);
            b.E(1).Command(5, 30);
            Square(b, 50, 50, 100);
        });
        byte[] text = Text("intstyle solid; fillcolr 255 0 0; edgecolr 0 0 255; edgewidth 50; edgevis on; rect (50,50) (150,150);");

        using Raster<Rgba8> raster = Render(binary, out Metafile first);
        using Raster<Rgba8> other = Render(text, out Metafile second);

        Assert.Empty(first.Warnings);
        Assert.Empty(second.Warnings);
        AssertSame(raster, other);
        Assert.Equal(s_blue, At(raster, 50, 100));
        Assert.Equal(s_red, At(raster, 100, 100));
    }

    [Fact]
    public void TheMitreLimitIsReadFromBinary()
    {
        byte[] binary = Binary(b =>
        {
            b.R(1).Command(3, 19);
            b.R(20).Command(5, 3);
            b.Ix(2).Command(5, 38);
            b.P(40, 40).P(100, 160).P(160, 40).Command(4, 1);
        });
        byte[] text = Text("linecolr 0 0 0; mitrelimit 1; linewidth 20; linejoin 2; line (40,40) (100,160) (160,40);");

        using Raster<Rgba8> raster = Render(binary, out Metafile first);
        using Raster<Rgba8> other = Render(text, out Metafile second);

        Assert.Empty(first.Warnings);
        Assert.Empty(second.Warnings);

        // A mitre would reach well above the corner; at this limit the corner is bevelled.
        Assert.Equal(s_white, At(raster, 100, 176));
        Assert.Equal(s_white, At(other, 100, 176));
    }

    [Theory]
    [InlineData(0, true)] // state list
    [InlineData(1, false)] // intersection
    public void ClipInheritanceIsReadFromBinary(int mode, bool whole)
    {
        byte[] file = Binary(b =>
        {
            Fill(b, 255, 0, 0);
            b.Signed(1, 16).Command(0, 6);
            b.P(0, 0).P(10, 200).Command(3, 5);
            Square(b, 0, 0, 20);
            b.Command(0, 7);
            b.P(0, 0).P(200, 200).Command(3, 5);
            b.E(mode).Command(8, 3);
            b.Signed(1, 16).R(1).R(0).R(0).R(1).V(100).V(100).E(0).Command(8, 1);
        });

        using Raster<Rgba8> raster = Render(file, out Metafile metafile);

        Assert.Empty(metafile.Warnings);
        Assert.Equal(s_red, At(raster, 105, 110));
        Assert.Equal(whole ? s_red : s_white, At(raster, 115, 110));
    }

    [Fact]
    public void HighlightingAndPickPriorityAreReadFromBinary()
    {
        byte[] file = Binary(b =>
        {
            Fill(b, 255, 0, 0);
            b.Signed(1, 16).Command(0, 6);
            b.Signed(1, 16).E(1).Command(8, 5);
            b.Signed(1, 16).I(2).Command(8, 7);
            Square(b, 0, 0, 100);
            b.Command(0, 7);
        });

        using Raster<Rgba8> raster = Render(file, out Metafile metafile);

        Assert.Equal("Metafile.CgmValueNotApplied", Assert.Single(metafile.Warnings).Id);
        Assert.Equal(s_red, At(raster, 50, 50));
    }
}
