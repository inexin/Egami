using System.Diagnostics;
using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;

namespace Egami.Metafiles.Tests;

/// <summary>
/// CGM stage B: the clear text encoding, lines, interiors, closed figures, segments and clipping, each on hand-built files in
/// both encodings, which must draw alike.
/// </summary>
public class CgmStageBTests
{
    private const string Red = "intstyle solid; fillcolr 255 0 0;";

    private static byte[] Text(string body, string descriptor = "", string metafile = "") => Encoding.Latin1.GetBytes(
        $"BEGMF 'test'; mfversion 3; {metafile}BEGPIC 'picture'; colrmode direct; vdcext (0,0) (200,200); {descriptor}" +
        $"BEGPICBODY; {body} ENDPIC; ENDMF;");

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

    /// <summary>Renders both encodings of one picture, which must give the same pixels and no warnings.</summary>
    private static Raster<Rgba8> Alike(byte[] binary, byte[] text)
    {
        Raster<Rgba8> expected = Render(binary, out Metafile first);
        using Raster<Rgba8> actual = Render(text, out Metafile second);
        Assert.Empty(first.Warnings);
        Assert.Empty(second.Warnings);
        AssertSame(expected, actual);
        return expected;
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

    private static readonly Rgba8 s_red = new(255, 0, 0, 255);
    private static readonly Rgba8 s_blue = new(0, 0, 255, 255);
    private static readonly Rgba8 s_white = new(255, 255, 255, 255);
    private static readonly Rgba8 s_black = new(0, 0, 0, 255);

    private static void Solid(CgmBytes b, int red, int green, int blue)
    {
        b.E(1).Command(5, 22);
        b.Rgb(red, green, blue).Command(5, 23);
    }

    private static void Square(CgmBytes b, int x, int y, int side) => b.P(x, y).P(x + side, y + side).Command(4, 11);

    // ---- Clear text ----

    [Fact]
    public void ClearTextDrawsAsBinaryDoes()
    {
        byte[] binary = Binary(b =>
        {
            Solid(b, 255, 0, 0);
            Square(b, 0, 0, 100);
            b.P(10, 190).P(190, 190).P(190, 110).Command(4, 1);
            b.P(100, 0).P(200, 0).P(150, 80).Command(4, 7);
            b.P(150, 150).V(30).Command(4, 12);
            b.P(50, 150).P(80, 150).P(50, 170).Command(4, 17);
            b.P(20, 120).E(1).P(60, 120).E(1).P(40, 140).E(3).Command(4, 8);
            b.P(10, 195).P(20, 195).Command(4, 3);
        });
        byte[] text = Text(
            $"{Red} RECT (0,0) (100,100); Line 10,190 190 , 190 (190 110); polygon 100 0 200 0 150 80 / " +
            "CIRCLE (150,150) 30; ellipse 50 150, 80 150, 50 170; polygonset 20 120 vis 60 120 VIS 40 140 closevis; marker 10 195 20 195;");
        using Raster<Rgba8> raster = Alike(binary, text);
        Assert.Equal(s_red, At(raster, 50, 50));
    }

    [Fact]
    public void ClearTextIncrementalFormsChainTheirSteps()
    {
        byte[] absolute = Text(
            $"{Red} line 10 10 50 10 50 50; disjtline 60 60 70 70 80 60 90 70; polygon 100 100 150 100 150 150; " +
            "polygonset 20 120 vis 60 120 vis 40 140 closevis;");
        byte[] steps = Text(
            $"{Red} incrline 10 10 (40 0) (0 40); incrdisjtline 60 60 10 10 10 -10 10 10; incrpolygon 100 100 50 0 0 50; " +
            "incrpolygonset 20 120 vis 40 0 vis -20 20 closevis;");
        using Raster<Rgba8> raster = Alike(absolute, steps);
        Assert.Equal(s_red, At(raster, 140, 110));
    }

    [Fact]
    public void ClearTextCommentsNullCharactersBasedNumbersAndStrings()
    {
        byte[] plain = Text("textcolr 0 0 0; charheight 20; text 10 10 final 'it''s \"q\"; 1/2';");
        byte[] fancy = Encoding.Latin1.GetBytes(
            "\u001b%F% a comment; with / terminators % beg_mf 'test' / MF_Version 16#3;beg$pic \"picture\";" +
            "COLR_MODE Direct; vdc_ext 0.0 0 2e2 200.; %c% begpicbody; textcolr 2#0 0 0 ; char_height +2_0;" +
            "TEXT %here% 1_0 10 FINAL \"it's \"\"q\"\"; 1/2\"; endpic; endmf");
        using Raster<Rgba8> raster = Alike(plain, fancy);
        Assert.NotEqual(s_white, raster.GetPixel(12, 185));
    }

    [Fact]
    public void ClearTextTextAttributesAndAppendedText()
    {
        byte[] binary = Binary(b =>
        {
            b.Rgb(0, 0, 0).Command(5, 14);
            b.V(16).Command(5, 15);
            b.V(0).V(1).V(1).V(0).Command(5, 16);
            b.E(2).E(3).R(0).R(0).Command(5, 18);
            b.P(100, 100).E(0).S("Ab").Command(4, 4);
            b.Ix(3).E(1).Command(5, 41);
            b.E(1).S("cd").Command(4, 6);
        });
        byte[] text = Text(
            "textcolr 0 0 0; charheight 16; charori 0 1 1 0; textalign ctr half 0 0; text 100 100 notfinal 'Ab'; " +
            "textscoretype 3 on; apndtext final 'cd';");
        using Raster<Rgba8> raster = Alike(binary, text);
    }

    [Fact]
    public void ClearTextMetafileDefaultsAndSeveralPictures()
    {
        byte[] file = Encoding.Latin1.GetBytes(
            "BEGMF 'x'; BEGMFDEFAULTS; colrmode direct; intstyle solid; fillcolr 0 0 255; vdcext 0 0 200 200; ENDMFDEFAULTS;" +
            "BEGPIC 'a'; BEGPICBODY; rect 0 0 100 100; ENDPIC; BEGPIC 'b'; BEGPICBODY; rect 100 100 200 200; ENDPIC; ENDMF;");
        IReadOnlyList<Metafile> pictures = Metafile.LoadAll(file);
        Assert.Equal(2, pictures.Count);
        using Raster<Rgba8> second = pictures[1].Rasterize<Rgba8>();
        Assert.Equal(s_blue, At(second, 150, 150));
        Assert.All(pictures, p => Assert.Empty(p.Warnings));
    }

    [Fact]
    public void ClearTextUnknownNamesAndBrokenElementsAreNamedAndLeftOut()
    {
        byte[] file = Text($"{Red} frobnicate 1 2; rect 0 0 ,, 100; rect 0 0; fillcolr 'no'; rect 0 0 100 100;");
        using Raster<Rgba8> raster = Render(file, out Metafile metafile);
        Assert.Equal(s_red, At(raster, 50, 50));
        Assert.Equal(
            ["Metafile.CgmUnknownElement", "Metafile.CgmCorruptElement", "Metafile.CgmCorruptElement"],
            metafile.Warnings.Select(w => w.Id));
        Assert.Contains("FROBNICATE", metafile.Warnings[0].Message, StringComparison.Ordinal);
    }

    private static readonly Dictionary<string, string> s_clearPrimitives = new()
    {
        ["polyline"] = "line 20 20 100 180 180 20;",
        ["disjoint"] = "disjtline 20 20 100 180 180 20 40 40;",
        ["markers"] = "marker 20 20 100 180;",
        ["polygon"] = "polygon 20 20 100 180 180 20;",
        ["polygon set"] = "polygonset 20 20 vis 100 180 vis 180 20 closevis 50 50 vis 90 90 invis 150 60 closeinvis;",
        ["rectangle"] = "rect 20 20 180 100;",
        ["circle"] = "circle 100 100 70;",
        ["arc 3 point"] = "arc3pt 20 100 100 180 180 100;",
        ["arc 3 point close"] = "arc3ptclose 20 100 100 180 180 100 chord;",
        ["arc centre"] = "arcctr 100 100 80 0 0 80 80;",
        ["arc centre close"] = "arcctrclose 100 100 80 0 0 80 80 pie;",
        ["arc centre reversed"] = "arcctrrev 100 100 80 0 0 80 80;",
        ["ellipse"] = "ellipse 100 100 180 100 100 140;",
        ["elliptical arc"] = "elliparc 100 100 180 100 100 140 1 0 0 1;",
        ["elliptical arc close"] = "elliparcclose 100 100 180 100 100 140 1 0 0 1 pie;",
        ["text"] = "charheight 30; text 20 100 final 'Egami';",
        ["restricted text"] = "restrtext 150 40 20 100 final 'Egami';",
        ["appended text"] = "charheight 30; text 20 100 notfinal 'Ega'; apndtext final 'mi';",
    };

    public static TheoryData<string> Primitives => [.. CgmTests.s_primitives.Keys];

    [Theory]
    [MemberData(nameof(Primitives))]
    public void EveryPrimitiveDrawsAlikeInBothEncodings(string name)
    {
        byte[] binary = Binary(b =>
        {
            b.R(3).Command(5, 7);
            b.E(0).Command(2, 2);
            CgmTests.s_primitives[name](b);
        }, metafile: m => m.S("Noto Sans").Command(1, 13));
        byte[] text = Text($"markersize 3; colrmode indexed; {s_clearPrimitives[name]}", metafile: "fontlist 'Noto Sans'; ");
        using Raster<Rgba8> raster = Alike(binary, text);
    }

    [Fact]
    public void BundlesRepresentationsTablesAndFlagsDrawAlike()
    {
        byte[] binary = Binary(
            b =>
            {
                b.Ci(2).Rgb(0, 128, 0).Rgb(200, 0, 200).Command(5, 34);
                b.E(0).E(1).E(1).E(1).E(2).E(1).Command(5, 35);
                b.Ix(2).Command(5, 1);
                b.P(10, 190).P(190, 190).Command(4, 1);
                b.Ix(2).Command(5, 5);
                b.P(100, 150).Command(4, 3);
                b.Ix(2).Command(5, 21);
                b.Ix(2).Command(5, 26);
                Square(b, 20, 20, 60);
                for (int i = 0; i < 18; i++)
                {
                    b.E(i).E(0);
                }

                b.Command(5, 35);
                b.Ix(3).Command(5, 6);
                b.V(12).Command(5, 7);
                b.Ci(3).Command(5, 8);
                b.P(150, 150).Command(4, 3);
                b.Ci(2).Command(3, 3);
                b.E(0).Command(3, 4);
                b.Ix(2).Command(5, 2);
                b.V(6).Command(5, 3);
                b.P(10, 120).P(190, 120).Command(4, 1);
                b.Ix(2).Command(5, 9);
                b.Ix(1).Command(5, 10);
                b.E(2).Command(5, 11);
                b.R(1.5).Command(5, 12);
                b.R(0.25).Command(5, 13);
                b.Ci(3).Command(5, 14);
                b.V(16).Command(5, 15);
                b.E(1).Command(5, 17);
                b.Ix(1).Command(5, 19);
                b.Ix(1).Command(5, 20);
                b.Ix(1).Command(5, 25);
                b.I(7).Command(5, 36);
                b.Ix(2).Command(5, 42);
                b.P(150, 60).E(1).S("Eg").Command(4, 4);
                b.P(100, 0).P(200, 100).Command(3, 5);
                b.E(1).Command(3, 6);
                Square(b, 90, 10, 60);
            },
            d =>
            {
                d.E(0).Command(2, 2);
                d.E(0).Command(2, 3);
                d.E(0).Command(2, 4);
                d.E(0).Command(2, 5);
                d.Ci(0).Command(2, 7);
                d.Ix(2).Ix(1).V(5).Ci(2).Command(2, 11);
                d.Ix(2).Ix(4).V(20).Ci(3).Command(2, 12);
                d.Ix(2).Ix(1).E(2).R(1).R(0).Ci(2).Command(2, 13);
                d.Ix(2).E(1).Ci(3).Ix(1).Ix(1).Command(2, 14);
                d.Ix(2).Ix(1).V(3).Ci(2).E(1).Command(2, 15);
            },
            m =>
            {
                m.Ci(63).Command(1, 9);
                m.S("Noto Sans").Command(1, 13);
            });
        byte[] text = Text(
            "colrtable 2 0 128 0 200 0 200; asf allline bundled; lineindex 2; line 10 190 190 190; markerindex 2; marker 100 150; " +
            "fillindex 2; edgeindex 2; rect 20 20 80 80; asf all indiv; markertype 3; markersize 12; markercolr 3; marker 150 150; " +
            "auxcolr 2; transparency off; linetype 2; linewidth 6; line 10 120 190 120; textindex 2; textfontindex 1; " +
            "textprec stroke; charexpan 1.5; charspace 0.25; textcolr 3; charheight 16; textpath left; charsetindex 1; " +
            "altcharsetindex 1; patindex 1; pickid 7; restrtexttype 2; text 150 60 final 'Eg'; cliprect 100 0 200 100; clip on; " +
            "rect 90 10 150 70;",
            "colrmode indexed; linewidthmode abs; markersizemode abs; edgewidthmode abs; backcolr 255 255 255; " +
            "linerep 2 1 5 2; markerrep 2 4 20 3; textrep 2 1 stroke 1 0 2; fillrep 2 solid 3 1 1; edgerep 2 1 3 2 on; ",
            "maxcolrindex 63; fontlist 'Noto Sans'; ");

        // BACKGROUND COLOUR is a direct colour in the binary file whatever the colour selection mode.
        using Raster<Rgba8> raster = Render(text, out Metafile metafile);
        Assert.Empty(metafile.Warnings);
        using Raster<Rgba8> other = Render(binary, out _);
        AssertSame(other, raster);
    }

    [Fact]
    public void EveryDescriptorElementIsReadFromClearText()
    {
        byte[] file = Encoding.Latin1.GetBytes(
            "BEGMF 'all'; MFVERSION 4; MFDESC 'made by hand'; VDCTYPE real; INTEGERPREC -32768, 32767; REALPREC -511.0, 511.0, 7; " +
            "INDEXPREC 0, 127; NAMEPREC -32768 32767; COLRPREC 1023; COLRINDEXPREC 255; MAXCOLRINDEX 63; " +
            "COLRVALUEEXT 0 0 0, 1023 1023 1023; MFELEMLIST 'DRAWINGPLUS'; FONTLIST 'Noto Sans', 'other'; " +
            "CHARSETLIST std94 'B', std96 'A'; CHARCODING basic8bit; MAXVDCEXT 0 0 300 300; SEGPRIEXT 0 255; COLRMODEL 1; " +
            "BEGPIC 'p'; SCALEMODE metric 0.5; COLRMODE direct; LINEWIDTHMODE scaled; MARKERSIZEMODE fractional; " +
            "EDGEWIDTHMODE mm; INTSTYLEMODE abs; VDCEXT (0.0,0.0) (100.0,50.0); BACKCOLR 1023 1023 0; DEVVP 0 0 1 1; " +
            "DEVVPMODE fraction 1.0; DEVVPMAP notforced left bottom; BEGPICBODY; VDCREALPREC -511.0 511.0 7; " +
            "VDCINTEGERPREC -32768 32767; MITRELIMIT 4.0; TRANSPCELLCOLR off 0 0 0; GENTEXTPATHMODE off; " +
            "intstyle solid; fillcolr 0 0 1023; rect 0 0 50 50; ENDPIC; ENDMF;");
        using Raster<Rgba8> raster = Render(file, out Metafile metafile);
        Assert.Equal(
            ["DEVICE VIEWPORT", "DEVICE VIEWPORT SPECIFICATION MODE", "DEVICE VIEWPORT MAPPING"],
            metafile.Warnings.Select(w => w.Message[..w.Message.IndexOf(" is not", StringComparison.Ordinal)]));
        Assert.Equal("made by hand", metafile.Description);

        // 100 by 50 units of half a millimetre.
        Assert.Equal((189, 95), (raster.Width, raster.Height));
        Assert.Equal(s_blue, raster.GetPixel(10, 80));
        Assert.Equal(new Rgba8(255, 255, 0, 255), raster.GetPixel(180, 10));
    }

    // ---- Lines ----

    [Fact]
    public void LineTypesCapsJoinsAndOffsets()
    {
        byte[] binary = Binary(
            b =>
            {
                b.V(8).Command(5, 3);
                b.Ix(-1).Command(5, 2);
                b.P(10, 180).P(190, 180).Command(4, 1);
                b.R(0.5).Command(5, 40);
                b.P(10, 160).P(190, 160).Command(4, 1);
                b.Ix(1).Command(5, 2);
                b.Ix(3).Ix(3).Command(5, 37);
                b.Ix(4).Command(5, 38);
                b.P(30, 30).P(100, 130).P(170, 30).Command(4, 1);
                b.Ix(5).Ix(2).Command(5, 37);
                b.P(50, 20).P(150, 20).Command(4, 1);
            },
            d =>
            {
                d.E(0).Command(2, 3);
                d.Ix(-1).V(40).I(3).I(1).Command(2, 17);
            });
        byte[] text = Text(
            "linewidth 8; linetype -1; line 10 180 190 180; linetypeinitoffset 0.5; line 10 160 190 160; linetype 1; " +
            "linecap 3 3; linejoin 4; line 30 30 100 130 170 30; linecap 5 2; line 50 20 150 20;",
            "linewidthmode abs; lineedgetypedef -1 40 3 1;");
        using Raster<Rgba8> raster = Alike(binary, text);

        // Three quarters on, one quarter off; half a cycle of offset moves the gap.
        Assert.Equal(s_black, At(raster, 25, 180));
        Assert.Equal(s_white, At(raster, 45, 180));
        Assert.Equal(s_white, At(raster, 25, 160));

        // The triangle cap reaches past the end of the line, at its middle only.
        Assert.Equal(s_black, At(raster, 153, 20));
        Assert.Equal(s_white, At(raster, 155, 23));
    }

    [Fact]
    public void EdgeTypeCapAndContinuationApply()
    {
        byte[] binary = Binary(
            b =>
            {
                b.E(1).Command(5, 30);
                b.V(6).Command(5, 28);
                b.Ix(2).Command(5, 27);
                b.Ix(1).Ix(3).Command(5, 44);
                b.Ix(2).Command(5, 45);
                b.Ix(3).Command(5, 46);
                b.R(0.25).Command(5, 47);
                Square(b, 20, 20, 160);
            },
            d => d.E(0).Command(2, 5));
        byte[] text = Text(
            "edgevis on; edgewidth 6; edgetype 2; edgecap 1 3; edgejoin 2; edgetypecont 3; edgetypeinitoffset 0.25; rect 20 20 180 180;",
            "edgewidthmode abs;");
        using Raster<Rgba8> raster = Alike(binary, text);
        Assert.Equal(s_black, At(raster, 30, 20));
    }

    // ---- Interiors ----

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void EveryStandardHatchDrawsInTheFillColourInsideTheArea(int index)
    {
        byte[] binary = Binary(b =>
        {
            b.E(3).Command(5, 22);
            b.Rgb(255, 0, 0).Command(5, 23);
            b.Ix(index).Command(5, 24);
            Square(b, 50, 50, 100);
        });
        byte[] text = Text($"intstyle hatch; fillcolr 255 0 0; hatchindex {index}; rect 50 50 150 150;");
        using Raster<Rgba8> raster = Alike(binary, text);
        int inside = 0, outside = 0;
        for (int y = 0; y < 200; y++)
        {
            for (int x = 0; x < 200; x++)
            {
                if (At(raster, x, y) != s_white)
                {
                    _ = x is >= 49 and <= 150 && y is >= 49 and <= 150 ? inside++ : outside++;
                }
            }
        }

        Assert.InRange(inside, 500, 9000);
        Assert.Equal(0, outside);
    }

    [Fact]
    public void ADefinedHatchHasItsDutyCycleAndGaps()
    {
        byte[] binary = Binary(
            b =>
            {
                b.E(3).Command(5, 22);
                b.Rgb(255, 0, 0).Command(5, 23);
                b.Ix(-1).Command(5, 24);
                Square(b, 0, 0, 200);
            },
            d => d.Ix(-1).E(0).V(1).V(0).V(0).V(1).V(40).I(1).I(4).Ix(1).Command(2, 18));
        byte[] text = Text(
            "intstyle hatch; fillcolr 255 0 0; hatchindex -1; rect 0 0 200 200;",
            "hatchstyledef -1 parallel 1 0 0 1 40 1 4 1;");
        using Raster<Rgba8> raster = Alike(binary, text);

        // Horizontal lines a quarter of the cycle of 40 wide, the first centred on the fill reference point.
        Assert.Equal(s_red, At(raster, 100, 41));
        Assert.Equal(s_red, At(raster, 100, 37));
        Assert.Equal(s_white, At(raster, 100, 60));
    }

    [Fact]
    public void APatternTableTilesFromTheFillReferencePoint()
    {
        byte[] binary = Binary(b =>
        {
            b.Ix(1).I(2).I(2).I(0).Rgb(255, 0, 0).Rgb(0, 0, 255).Rgb(0, 0, 0).Rgb(255, 255, 255).Command(5, 32);
            b.V(40).V(0).V(0).V(40).Command(5, 33).P(0, 0).Command(5, 31);
            b.E(2).Command(5, 22);
            Square(b, 0, 0, 120);
        }, d => { });
        byte[] text = Text(
            "pattable 1 2 2 0 (255 0 0 0 0 255) (0 0 0 255 255 255); patsize 0 40 40 0; fillrefpt 0 0; intstyle pat; rect 0 0 120 120;");

        // PATSIZE gives the height vector first: (0,40), then the width vector (40,0).
        byte[] swapped = Binary(b =>
        {
            b.Ix(1).I(2).I(2).I(0).Rgb(255, 0, 0).Rgb(0, 0, 255).Rgb(0, 0, 0).Rgb(255, 255, 255).Command(5, 32);
            b.V(0).V(40).V(40).V(0).Command(5, 33);
            b.E(2).Command(5, 22);
            Square(b, 0, 0, 120);
        });
        using Raster<Rgba8> raster = Alike(swapped, text);

        // The first row of the table is the upper one.
        Assert.Equal(s_red, At(raster, 10, 30));
        Assert.Equal(s_blue, At(raster, 30, 30));
        Assert.Equal(s_black, At(raster, 10, 10));
        Assert.Equal(s_white, At(raster, 30, 10));
        Assert.Equal(s_red, At(raster, 90, 70));
        Assert.Equal(s_white, At(raster, 150, 150));
        using Raster<Rgba8> turned = Render(binary, out _);
    }

    [Theory]
    [InlineData(1, "1 200 0")]
    [InlineData(2, "2 100 0 0 100")]
    public void AGradientRunsAlongItsGeometry(int style, string geometry)
    {
        byte[] binary = Binary(b =>
        {
            b.P(style == 1 ? 0 : 100, style == 1 ? 0 : 100).Command(5, 31);
            b.Ix(style);
            foreach (string value in geometry.Split(' ')[1..])
            {
                b.V(double.Parse(value, System.Globalization.CultureInfo.InvariantCulture));
            }

            b.I(1).R(1).Rgb(255, 0, 0).Rgb(0, 0, 255).Command(5, 43);
            b.E(6).Command(5, 22);
            Square(b, 0, 0, 200);
        });
        string reference = style == 1 ? "0 0" : "100 100";
        byte[] text = Text($"fillrefpt {reference}; interpint {geometry} 1 1.0 255 0 0 0 0 255; intstyle interp; rect 0 0 200 200;");
        using Raster<Rgba8> raster = Alike(binary, text);
        Rgba8 start = style == 1 ? At(raster, 2, 100) : At(raster, 100, 100);
        Rgba8 end = At(raster, 197, 100);
        Assert.True(start.R > 240 && start.B < 15, $"{start}");
        Assert.True(end.B > 240 && end.R < 15, $"{end}");
    }

    [Fact]
    public void ATriangularGradientGivesEachCornerItsColour()
    {
        byte[] binary = Binary(b =>
        {
            b.P(0, 0).Command(5, 31);
            b.Ix(3).V(200).V(0).V(0).V(200).I(0).Rgb(255, 0, 0).Rgb(0, 255, 0).Rgb(0, 0, 255).Command(5, 43);
            b.E(6).Command(5, 22);
            Square(b, 0, 0, 200);
        });
        byte[] text = Text("fillrefpt 0 0; interpint 3 200 0 0 200 0 255 0 0 0 255 0 0 0 255; intstyle interp; rect 0 0 200 200;");
        using Raster<Rgba8> raster = Alike(binary, text);
        Assert.True(At(raster, 2, 2).R > 240);
        Assert.True(At(raster, 196, 2).G > 240);
        Assert.True(At(raster, 2, 196).B > 240);
    }

    [Fact]
    public void AGeometricPatternRepeatsItsSegment()
    {
        byte[] binary = Binary(
            b =>
            {
                b.E(5).Command(5, 22);
                Square(b, 0, 0, 200);
            },
            d =>
            {
                d.Signed(7, 16).Command(0, 6);
                Solid(d, 0, 0, 255);
                Square(d, 0, 0, 5);
                d.Command(0, 7);
                d.Ix(1).Signed(7, 16).P(0, 0).P(10, 10).Command(2, 19);
                d.V(0).V(20).V(20).V(0).Command(5, 33);
            });
        byte[] text = Text(
            "intstyle geopat; rect 0 0 200 200;",
            "begseg 7; intstyle solid; fillcolr 0 0 255; rect 0 0 5 5; endseg; geopatdef 1 7 0 0 10 10; patsize 0 20 20 0;");
        using Raster<Rgba8> raster = Alike(binary, text);
        Assert.Equal(s_blue, At(raster, 5, 5));
        Assert.Equal(s_white, At(raster, 15, 5));
        Assert.Equal(s_blue, At(raster, 105, 165));
        Assert.Equal(s_white, At(raster, 115, 175));
    }

    // ---- Figures, compound lines, clipping ----

    [Fact]
    public void AClosedFigureIsOneAreaWithEdgesWhereLinesWere()
    {
        byte[] binary = Binary(b =>
        {
            Solid(b, 255, 0, 0);
            b.E(1).Command(5, 30);
            b.V(4).Command(5, 28);
            b.Command(0, 8);
            b.P(20, 20).P(180, 20).Command(4, 1);
            b.P(180, 100).P(100, 180).Command(4, 1);
            b.Command(4, 21);
            b.P(20, 100).P(20, 90).Command(4, 1);
            b.Command(3, 10);
            b.P(80, 60).V(20).Command(4, 12);
            b.Command(0, 9);
        }, d => d.E(0).Command(2, 5));
        byte[] text = Text(
            "intstyle solid; fillcolr 255 0 0; edgevis on; edgewidth 4; BEGFIGURE; line 20 20 180 20; line 180 100 100 180; connedge; " +
            "line 20 100 20 90; newregion; circle 80 60 20; ENDFIGURE;",
            "edgewidthmode abs;");
        using Raster<Rgba8> raster = Alike(binary, text);

        // The circle is a hole (even-odd), the drawn lines and the connecting edge are edges, the closing lines are not.
        Assert.Equal(s_white, At(raster, 80, 60));
        Assert.Equal(s_red, At(raster, 100, 100));
        Assert.Equal(s_black, At(raster, 100, 20));
        Assert.Equal(s_black, At(raster, 60, 140));
        Assert.NotEqual(s_black, At(raster, 180, 60));
        Assert.NotEqual(s_black, At(raster, 20, 50));
    }

    [Fact]
    public void ACompoundLineIsOnePathWithItsGapsBridged()
    {
        byte[] binary = Binary(b =>
        {
            b.V(10).Command(5, 3);
            b.Command(0, 15);
            b.P(20, 20).P(100, 20).Command(4, 1);
            b.P(120, 60).P(120, 180).Command(4, 1);
            b.Command(0, 16);
        }, d => d.E(0).Command(2, 3));
        byte[] text = Text("linewidth 10; BEGCOMPOLINE; line 20 20 100 20; line 120 60 120 180; ENDCOMPOLINE;", "linewidthmode abs;");
        using Raster<Rgba8> raster = Alike(binary, text);
        Assert.Equal(s_black, At(raster, 110, 40));
    }

    [Theory]
    [InlineData(2, true, false)]
    [InlineData(3, false, true)]
    [InlineData(1, true, true)]
    public void AProtectionRegionClipsOrShields(int indicator, bool inside, bool outside)
    {
        byte[] binary = Binary(b =>
        {
            b.Ix(1).Command(0, 13);
            Square(b, 50, 50, 100);
            b.Command(0, 14);
            b.Ix(1).I(indicator).Command(3, 17);
            Solid(b, 255, 0, 0);
            Square(b, 0, 0, 200);
        });
        byte[] text = Text(
            $"BEGPROTREGION 1; rect 50 50 150 150; ENDPROTREGION; protregion 1 {indicator}; {Red} rect 0 0 200 200;");
        using Raster<Rgba8> raster = Alike(binary, text);
        Assert.Equal(inside ? s_red : s_white, At(raster, 100, 100));
        Assert.Equal(outside ? s_red : s_white, At(raster, 20, 20));
    }

    [Fact]
    public void ClippingModesContextsAndTheClipIndicator()
    {
        byte[] binary = Binary(b =>
        {
            b.P(0, 0).P(100, 200).Command(3, 5);
            b.E(0).Command(3, 8);
            b.E(0).Command(3, 7);
            b.E(2).Command(3, 9);
            b.V(20).Command(5, 7);
            b.P(95, 100).P(105, 150).Command(4, 3);
            b.Signed(5, 16).Command(3, 11);
            b.E(0).Command(3, 6);
            Solid(b, 0, 0, 255);
            Square(b, 150, 150, 20);
            b.Signed(5, 16).Command(3, 12);
            Square(b, 150, 20, 20);
        }, d => d.E(0).Command(2, 4));
        byte[] text = Text(
            "cliprect 0 0 100 200; markerclipmode locus; lineclipmode locus; edgeclipmode locusthenshape; markersize 20; " +
            "marker 95 100 105 150; saveprimcont 5; clip off; intstyle solid; fillcolr 0 0 255; rect 150 150 170 170; " +
            "resprimcont 5; rect 150 20 170 40;",
            "markersizemode abs;");
        using Raster<Rgba8> raster = Alike(binary, text);

        // By locus the marker at 95 is whole, past the clip rectangle, and the one at 105 is not there.
        Assert.NotEqual(s_white, At(raster, 103, 100));
        Assert.Equal(s_white, At(raster, 105, 150));
        Assert.Equal(s_blue, At(raster, 160, 160));
        Assert.Equal(s_white, At(raster, 160, 30));
    }

    // ---- Segments ----

    private static void Segment(CgmBytes b, int name, Action<CgmBytes> content)
    {
        b.Signed(name, 16).Command(0, 6);
        content(b);
        b.Command(0, 7);
    }

    private static void Copy(CgmBytes b, int name, double a11, double a12, double a21, double a22, double x, double y, int own = 0) =>
        b.Signed(name, 16).R(a11).R(a12).R(a21).R(a22).V(x).V(y).E(own).Command(8, 1);

    [Fact]
    public void GlobalAndLocalSegmentsAreDrawnWhereCopied()
    {
        static void Box(CgmBytes b) => Square(b, 0, 0, 20);
        byte[] binary = Binary(
            b =>
            {
                Solid(b, 255, 0, 0);
                Segment(b, 2, s => Square(s, 0, 100, 20));
                Copy(b, 1, 1, 0, 0, 1, 50, 50);
                Copy(b, 2, 2, 0, 0, 1, 100, 0);
            },
            metafile: m => Segment(m, 1, Box));
        byte[] text = Text(
            $"{Red} begseg 2; rect 0 100 20 120; endseg; copyseg 1 1 0 0 1 50 50 no; copyseg 2 2 0 0 1 100 0 no;",
            metafile: "begseg 1; rect 0 0 20 20; endseg; ");
        using Raster<Rgba8> raster = Render(binary, out Metafile metafile);
        using Raster<Rgba8> other = Render(text, out Metafile second);
        Assert.Empty(metafile.Warnings);
        Assert.Empty(second.Warnings);
        AssertSame(raster, other);

        // The global segment kept the hollow interior it was defined with; the local one is drawn where it stands too.
        Assert.Equal(s_white, At(raster, 60, 60));
        Assert.NotEqual(s_white, At(raster, 50, 60));
        Assert.Equal(s_red, At(raster, 10, 110));
        Assert.Equal(s_red, At(raster, 120, 110));
        Assert.Equal(s_white, At(raster, 10, 10));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("inhfilter fillcolr intstyle stlist; ", true)]
    [InlineData("inhfilter fillattr stlist; ", true)]
    [InlineData("inhfilter allinh stlist; ", true)]
    [InlineData("inhfilter fillattr stlist; inhfilter fillcolr seg; ", false)]
    public void TheInheritanceFilterChoosesWhereACopysAttributesComeFrom(string filter, bool current)
    {
        byte[] text = Text(
            "begseg 1; intstyle solid; fillcolr 255 0 0; rect 0 0 20 20; endseg; " +
            $"intstyle solid; fillcolr 0 0 255; {filter}copyseg 1 1 0 0 1 100 100 no;");
        using Raster<Rgba8> raster = Render(text, out Metafile metafile);
        Assert.Empty(metafile.Warnings);
        Assert.Equal(current && !filter.Contains("fillcolr seg", StringComparison.Ordinal) ? s_blue : s_red, At(raster, 110, 110));
    }

    [Fact]
    public void TheBinaryInheritanceFilterNamesItsDesignators()
    {
        static byte[] File(Action<CgmBytes> filter) => Binary(b =>
        {
            Segment(b, 1, s =>
            {
                Solid(s, 255, 0, 0);
                Square(s, 0, 0, 20);
            });
            Solid(b, 0, 0, 255);
            filter(b);
            Copy(b, 1, 1, 0, 0, 1, 100, 100);
        });

        // Designators 21 and 22 are interior style and fill colour, 39 the fill group; 0 is the state list.
        using Raster<Rgba8> one = Render(File(b => b.E(21).E(22).E(0).Command(8, 2)), out _);
        using Raster<Rgba8> group = Render(File(b => b.E(39).E(0).Command(8, 2)), out _);
        AssertSame(one, group);
        Assert.Equal(s_blue, At(one, 110, 110));
    }

    [Fact]
    public void ASegmentsTransformationAndTheCopysCompose()
    {
        byte[] binary = Binary(b =>
        {
            Solid(b, 255, 0, 0);
            b.Signed(1, 16).Command(0, 6);
            b.Signed(1, 16).R(1).R(0).R(0).R(1).V(60).V(0).Command(8, 4);
            Square(b, 0, 0, 20);
            b.Command(0, 7);
            Copy(b, 1, 1, 0, 0, 1, 0, 100);
            Copy(b, 1, 0, -1, 1, 0, 100, 100, own: 1);
        });
        byte[] text = Text(
            $"{Red} begseg 1; segtran 1 1 0 0 1 60 0; rect 0 0 20 20; endseg; copyseg 1 1 0 0 1 0 100 no; copyseg 1 0 -1 1 0 100 100 yes;");
        using Raster<Rgba8> raster = Alike(binary, text);
        Assert.Equal(s_red, At(raster, 70, 10));
        Assert.Equal(s_red, At(raster, 10, 110));
        Assert.Equal(s_red, At(raster, 90, 170));
    }

    [Fact]
    public void DisplayPriorityDrawsOverWhatComesLater()
    {
        byte[] binary = Binary(b =>
        {
            b.Signed(1, 16).Command(0, 6);
            b.Signed(1, 16).I(9).Command(8, 6);
            Solid(b, 255, 0, 0);
            Square(b, 0, 0, 100);
            b.Command(0, 7);
            Solid(b, 0, 0, 255);
            Square(b, 50, 50, 100);
        });
        byte[] text = Text(
            "begseg 1; segdisppri 1 9; intstyle solid; fillcolr 255 0 0; rect 0 0 100 100; endseg; fillcolr 0 0 255; rect 50 50 150 150;");
        using Raster<Rgba8> raster = Alike(binary, text);
        Assert.Equal(s_red, At(raster, 75, 75));
        Assert.Equal(s_blue, At(raster, 125, 125));
    }

    [Theory]
    [InlineData("stlist", true)]
    [InlineData("intersection", false)]
    public void ClipInheritanceAddsTheSegmentsOwnClipping(string mode, bool whole)
    {
        byte[] text = Text(
            $"{Red} begseg 1; cliprect 0 0 10 200; rect 0 0 20 20; endseg; cliprect 0 0 200 200; clipinh {mode}; copyseg 1 1 0 0 1 100 100 no;");
        using Raster<Rgba8> raster = Render(text, out Metafile metafile);
        Assert.Empty(metafile.Warnings);
        Assert.Equal(s_red, At(raster, 105, 110));
        Assert.Equal(whole ? s_red : s_white, At(raster, 115, 110));
    }

    [Fact]
    public void TextAndArcsFollowACopysTransformation()
    {
        byte[] copied = Text(
            "begseg 1; textcolr 0 0 0; charheight 10; linewidth 1; text 10 10 final 'Hi'; arcctr 30 30 1 0 0 1 10; endseg; " +
            "textcolr 0 0 0; copyseg 1 2 0 0 2 0 80 no;");
        byte[] direct = Text(
            "textcolr 0 0 0; charheight 10; text 10 10 final 'Hi'; arcctr 30 30 1 0 0 1 10; " +
            "charheight 20; text 20 100 final 'Hi'; arcctr 60 140 1 0 0 1 20;");
        using Raster<Rgba8> expected = Render(direct, out _);
        using Raster<Rgba8> actual = Render(copied, out Metafile metafile);
        Assert.Empty(metafile.Warnings);
        AssertSame(expected, actual);
    }

    [Fact]
    public void SegmentsThatCopyThemselvesEndAndSaySo()
    {
        byte[] text = Text(
            $"{Red} begseg 1; rect 0 0 20 20; copyseg 1 1 0 0 1 5 5 no; endseg; copyseg 1 1 0 0 1 100 100 no; copyseg 9 1 0 0 1 0 0 no;");
        using Raster<Rgba8> raster = Render(text, out Metafile metafile);
        Assert.Equal(s_red, At(raster, 110, 110));
        Assert.All(metafile.Warnings, w => Assert.Equal("Metafile.CgmValueNotApplied", w.Id));
    }

    // The first and second segment's display priorities: both held back, or one of them.
    [Theory]
    [InlineData(5, 5)]
    [InlineData(5, 0)]
    [InlineData(0, 5)]
    public void ASegmentBegunInsideAnotherEndsItAndThePictureGoesOn(int first, int second)
    {
        // Segment 1 is never closed; the copy of it reads again up to where segment 2 begins.
        byte[] binary = Binary(b =>
        {
            Solid(b, 255, 0, 0);
            b.Signed(1, 16).Command(0, 6);
            b.Signed(1, 16).I(first).Command(8, 6);
            Square(b, 0, 0, 20);
            b.Signed(2, 16).Command(0, 6);
            b.Signed(2, 16).I(second).Command(8, 6);
            Square(b, 50, 0, 20);
            b.Command(0, 7);
            Square(b, 100, 0, 20);
            Copy(b, 1, 1, 0, 0, 1, 0, 100);
            Square(b, 150, 0, 20);
        });
        byte[] text = Text(
            $"{Red} begseg 1; segdisppri 1 {first}; rect 0 0 20 20; begseg 2; segdisppri 2 {second}; rect 50 0 70 20; endseg; " +
            "rect 100 0 120 20; copyseg 1 1 0 0 1 0 100 no; rect 150 0 170 20;");
        foreach (byte[] file in new[] { binary, text })
        {
            using Raster<Rgba8> raster = Render(file, out Metafile metafile);
            Assert.Equal("Metafile.CgmValueNotApplied", Assert.Single(metafile.Warnings).Id);
            foreach (int x in (int[])[10, 60, 110, 160])
            {
                Assert.Equal(s_red, At(raster, x, 10));
            }

            Assert.Equal(s_red, At(raster, 10, 110));
            Assert.Equal(s_white, At(raster, 60, 110));

            using Raster<Rgba8> target = Raster.Create<Rgba8>(200, 200);
            using RasterCanvas<Rgba8> canvas = target.CreateCanvas();
            int saves = canvas.SaveCount;
            metafile.Draw(canvas);
            Assert.Equal(saves, canvas.SaveCount);
        }
    }

    // ---- Escapes and externals ----

    [Fact]
    public void EscapesMessagesAndApplicationDataAreReported()
    {
        byte[] binary = Binary(b =>
        {
            b.I(42).S("data").Command(6, 1);
            b.E(1).S("Change the pen").Command(7, 1);
            b.I(7).S("private").Command(7, 2);
        });
        byte[] text = Text("escape 42 'data'; message action 'Change the pen'; appldata 7 'private';");
        foreach (byte[] file in new[] { binary, text })
        {
            Metafile metafile = Metafile.Load(file);
            Assert.Equal(
                ["Metafile.CgmEscape", "Metafile.CgmMessage", "Metafile.CgmApplicationData"],
                metafile.Warnings.Select(w => w.Id));
            Assert.Contains("Change the pen", metafile.Warnings[1].Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheAlphaEscapeMakesWhatFollowsSeeThrough()
    {
        byte[] binary = Binary(b =>
        {
            Solid(b, 0, 0, 255);
            Square(b, 0, 0, 100);

            // The record: data type 12, real; one of them; 0.5 as a fixed point real.
            b.I(45).S([0, 12, 0, 1, 0, 0, 0x80, 0]).Command(6, 1);
            b.Rgb(255, 0, 0).Command(5, 23);
            Square(b, 50, 50, 100);
        });
        byte[] text = Text(
            "intstyle solid; fillcolr 0 0 255; rect 0 0 100 100; escape 45 '12 1 0.5'; fillcolr 255 0 0; rect 50 50 150 150;");
        using Raster<Rgba8> raster = Alike(binary, text);
        Rgba8 both = At(raster, 75, 75), over = At(raster, 125, 125);
        Assert.InRange(both.R, 126, 130);
        Assert.InRange(both.B, 126, 130);
        Assert.InRange(over.G, 126, 130);
        Assert.Equal(s_blue, At(raster, 25, 25));
    }

    // ---- Hostile files ----

    [Fact]
    public void EveryCutAndEveryChangedByteLoadsOrThrowsAnEgamiException()
    {
        byte[] file = Text(
            "intstyle hatch; begseg 1; rect 0 0 20 20; endseg; copyseg 1 1 0 0 1 9 9 no; BEGFIGURE; line 1 1 9 9; ENDFIGURE; " +
            "pattable 1 2 2 0 (1 2 3) (4 5 6); intstyle pat; rect 0 0 50 50; text 1 1 final 'a''b'; %c% incrline 1 1 16#A 2;",
            metafile: "BEGMFDEFAULTS; linecolr 0 0 0; ENDMFDEFAULTS; ");
        for (int length = 0; length < file.Length; length++)
        {
            Load(file[..length]);
        }

        foreach (byte value in "\0 '\"%;/,#-9xÿ"u8)
        {
            for (int i = 0; i < file.Length; i++)
            {
                byte[] changed = [.. file];
                changed[i] = value;
                Load(changed);
            }
        }

        static void Load(byte[] data)
        {
            try
            {
                using Raster<Rgba8> raster = Metafile.Load(data).Rasterize<Rgba8>();
            }
            catch (EgamiException)
            {
            }
        }
    }

    [Fact]
    public void LoadingClearTextDoesNotAllocatePerElement()
    {
        static byte[] Lines(int count) => Text(string.Concat(Enumerable.Repeat("linewidth 1; line 1 1 2 2 3 3; ", count)));
        byte[] small = Lines(100), large = Lines(10_100);
        Metafile.Load(small);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Metafile.Load(small);
        long first = GC.GetAllocatedBytesForCurrentThread() - before;
        Metafile.Load(large);
        before = GC.GetAllocatedBytesForCurrentThread();
        Metafile.Load(large);
        long second = GC.GetAllocatedBytesForCurrentThread() - before;

        // The copy of the file, and nothing for each element.
        long grown = large.Length - small.Length;
        Assert.True(second - first < grown + 16_384, $"{first:N0} then {second:N0} bytes, the file {grown:N0} longer");
    }

    [Theory]
    [Trait("Category", "Timing")]
    [InlineData("string")]
    [InlineData("comment")]
    [InlineData("endless")]
    [InlineData("names")]
    [InlineData("defaults")]
    [InlineData("figures")]
    [InlineData("copies")]
    [InlineData("hatches")]
    [InlineData("tiles")]
    public void HostileClearTextEndsSoon(string kind)
    {
        string body = kind switch
        {
            "string" => "text 1 1 final '" + new string('\'', 4_000_000),
            "comment" => new string('%', 1) + new string('x', 4_000_000),
            "endless" => "line " + string.Concat(Enumerable.Repeat("1 1 ", 1_000_000)),
            "names" => string.Concat(Enumerable.Range(0, 200_000).Select(i => $"x{i}; ")),
            "defaults" => string.Concat(Enumerable.Repeat("BEGMFDEFAULTS; ", 200_000)),
            "figures" => string.Concat(Enumerable.Repeat("BEGFIGURE; BEGPROTREGION 1; begseg 1; ", 100_000)),
            "copies" => "begseg 1; rect 0 0 9 9; endseg; " + string.Concat(Enumerable.Range(2, 40).Select(
                i => $"begseg {i}; " + string.Concat(Enumerable.Repeat($"copyseg {i - 1} 1 0 0 1 0 0 no; ", 30)) + "endseg; ")) +
                "copyseg 40 1 0 0 1 0 0 no;",
            "hatches" => "intstyle hatch; " + string.Concat(Enumerable.Repeat("rect -1e9 -1e9 1e9 1e9; ", 20_000)),
            _ => "pattable 1 1 1 0 (1 1 1); patsize 0 1e-9 1e-9 0; intstyle pat; " + string.Concat(Enumerable.Repeat("rect 0 0 200 200; ", 2000)),
        };
        byte[] file = Text(body);
        Stopwatch watch = Stopwatch.StartNew();
        try
        {
            using Raster<Rgba8> raster = Metafile.Load(file).Rasterize<Rgba8>();
        }
        catch (EgamiException)
        {
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"{watch.Elapsed}");
    }
}
