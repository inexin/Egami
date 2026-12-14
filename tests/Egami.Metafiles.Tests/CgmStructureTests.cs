using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Pixels;

namespace Egami.Metafiles.Tests;

/// <summary>
/// CGM application structures and the attributes WebCGM gives them: the list of objects, visibility and the values a
/// structure draws with, on hand-built files in both encodings.
/// </summary>
public class CgmStructureTests
{
    private static readonly Rgba8 s_red = new(255, 0, 0, 255);
    private static readonly Rgba8 s_blue = new(0, 0, 255, 255);
    private static readonly Rgba8 s_white = new(255, 255, 255, 255);

    private static byte[] Text(string body, string descriptor = "") => Encoding.Latin1.GetBytes(
        $"BEGMF 'test'; mfversion 4; BEGPIC 'picture'; colrmode direct; vdcext (0,0) (200,200); {descriptor}" +
        $"BEGPICBODY; intstyle solid; {body} ENDPIC; ENDMF;");

    private static byte[] Binary(Action<CgmBytes> body)
    {
        CgmBytes b = new();
        b.Begin();
        b.BeginPicture();
        b.E(1).Command(5, 22);
        body(b);
        return b.EndPicture().End();
    }

    private static CgmBytes Open(CgmBytes b, string id, string type, int inheritance = 0) => b.S(id).S(type).E(inheritance).Command(0, 21);

    private static CgmBytes Body(CgmBytes b) => b.Command(0, 22);

    private static CgmBytes Close(CgmBytes b) => b.Command(0, 23);

    /// <summary>An attribute whose record is the given members: a type index, a count and the values.</summary>
    private static CgmBytes Attribute(CgmBytes b, string name, params byte[][] members) =>
        b.S(name).S([.. members.SelectMany(m => m)]).Command(9, 1);

    private static byte[] Strings(params string[] values) =>
    [
        0, 14, 0, (byte)values.Length, .. values.SelectMany(v => (byte[])[(byte)v.Length, .. Encoding.Latin1.GetBytes(v)]),
    ];

    private static byte[] Vdcs(params short[] values)
    {
        byte[] bytes = new byte[4 + (values.Length * 2)];
        bytes[1] = 16;
        bytes[3] = (byte)values.Length;
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(4 + (i * 2)), values[i]);
        }

        return bytes;
    }

    private static byte[] Shape(int shape) => [0, 11, 0, 1, 0, (byte)shape];

    private static void Red(CgmBytes b) => b.Rgb(255, 0, 0).Command(5, 23);

    private static void Blue(CgmBytes b) => b.Rgb(0, 0, 255).Command(5, 23);

    /// <summary>A rectangle from VDC (x, y), 20 units square.</summary>
    private static void Square(CgmBytes b, int x, int y) => b.P(x, y).P(x + 20, y + 20).Command(4, 11);

    private static Raster<Rgba8> Render(Metafile metafile) =>
        metafile.Rasterize<Rgba8>(new MetafileRenderOptions { Background = new RgbaF32(1, 1, 1, 1) });

    /// <summary>The colour at VDC (x, y): the picture is 150 points, 200 pixels at 96 DPI, so a pixel is a unit.</summary>
    private static Rgba8 At(Raster<Rgba8> raster, int x, int y) => raster.GetPixel(x, 199 - y);

    private static Metafile Clean(byte[] file)
    {
        Metafile metafile = Metafile.Load(file);
        Assert.Empty(metafile.Warnings);
        return metafile;
    }

    [Fact]
    public void ObjectsAreListedWithTheirAttributes()
    {
        byte[] binary = Binary(b =>
        {
            Body(Attribute(Attribute(Open(b, "l1", "layer"), "layername", Strings("Wiring")), "layerdesc", Strings("All wires")));
            Open(b, "part7", "grobject");
            Attribute(b, "name", Strings("Pump"));
            Attribute(b, "name", Strings("P-7"));
            Attribute(b, "linkuri", Strings("parts.cgm#id(p7)", "Pump", "_blank"));
            Attribute(b, "screentip", Strings("Fuel pump"));
            Attribute(b, "region", Shape(1), Vdcs(20, 20, 60, 80));
            Attribute(b, "viewcontext", Vdcs(0, 0, 100, 100));
            Body(b);
            Body(Attribute(Open(b, "t", "para"), "content", Strings("See sheet 2")));
            Close(Close(Close(b)));
        });
        byte[] text = Text(
            """
            BEGAPS 'l1' 'layer' STLIST; APSATTR 'layername' "14 1 'Wiring'"; APSATTR 'layerdesc' "14 1 'All wires'"; BEGAPSBODY;
            BEGAPS 'part7' 'grobject' STLIST; APSATTR 'name' "14 1 'Pump'"; APSATTR 'name' "14 1 'P-7'";
            APSATTR 'linkuri' "14 3 'parts.cgm#id(p7)' 'Pump' '_blank'"; APSATTR 'screentip' "14 1 'Fuel pump'";
            APSATTR 'region' "11 1 1 16 4 20 20 60 80"; APSATTR 'viewcontext' "16 4 0 0 100 100"; BEGAPSBODY;
            BEGAPS 't' 'para' STLIST; APSATTR 'content' "14 1 'See sheet 2'"; BEGAPSBODY; ENDAPS; ENDAPS; ENDAPS;
            """);

        foreach (byte[] file in (byte[][])[binary, text])
        {
            IReadOnlyList<MetafileObject> objects = Clean(file).Objects;

            Assert.Equal(["l1", "part7", "t"], objects.Select(o => o.Id));
            (MetafileObject layer, MetafileObject part, MetafileObject para) = (objects[0], objects[1], objects[2]);
            Assert.Equal(("layer", "Wiring", "All wires", null), (layer.Type, layer.LayerName, layer.LayerDescription, layer.Parent));
            Assert.Same(layer, part.Parent);
            Assert.Same(part, para.Parent);
            Assert.Equal(["Pump", "P-7"], part.Names);
            Assert.Equal(new MetafileLink("parts.cgm#id(p7)", "Pump", "_blank"), Assert.Single(part.Links));
            Assert.Equal("Fuel pump", part.ScreenTip);
            Assert.Equal("Wiring", para.LayerName);
            Assert.Equal("See sheet 2", para.Content);
            Assert.Null(para.Region);

            // VDC 20..60 by 20..80 of 200 units on 150 points, the y axis turned.
            Assert.Equal(new RectF(15, 90, 30, 45), part.Region!.Bounds);
            Assert.Equal(new RectF(0, 75, 75, 75), part.ViewContext);
            Assert.True(part.IsVisible && part.IsInteractive);
        }
    }

    [Fact]
    public void RegionsOfSeveralShapesFillEvenOdd()
    {
        Metafile metafile = Clean(Binary(b =>
        {
            Open(b, "a", "grobject");
            Attribute(b, "region", Shape(1), Vdcs(0, 0, 100, 100), Shape(2), Vdcs(50, 50, 70, 50, 50, 70));
            Body(b);
            Close(b);
            Open(b, "c", "grobject");
            Attribute(
                b, "region", Shape(3), Vdcs(100, 100, 200, 100, 200, 200), Shape(4), Vdcs(0, 160, 0, 200, 40, 200, 40, 160));
            Body(b);
            Close(b);
        }));

        Drawing.Path holed = metafile.Objects[0].Region!;
        Assert.True(holed.Contains(new Vector2(5, 140)));
        Assert.False(holed.Contains(new Vector2(37.5f, 112.5f)));
        Drawing.Path two = metafile.Objects[1].Region!;
        Assert.True(two.Contains(new Vector2(140, 60)));
        Assert.True(two.Contains(new Vector2(15, 15)));
        Assert.False(two.Contains(new Vector2(90, 90)));
    }

    [Fact]
    public void LinksAndRegionsOfAnotherFormAreReported()
    {
        Metafile metafile = Metafile.Load(Text(
            """
            BEGAPS 'a' 'grobject' STLIST; APSATTR 'linkuri' "6 1 4"; APSATTR 'region' "11 1 9 16 2 0 0";
            APSATTR 'partno' "14 1 'x'"; APSATTR 'viewcontext' "16 3 0 0 1"; BEGAPSBODY; ENDAPS; ENDAPS;
            APSATTR 'name' "14 1 'loose'";
            """));

        MetafileObject a = Assert.Single(metafile.Objects);
        Assert.Empty(a.Links);
        Assert.Null(a.Region);
        Assert.Null(a.ViewContext);
        foreach (string what in (string[])["another form", "unknown shape", "'partno'", "outside an application structure"])
        {
            Assert.Contains(metafile.Warnings, w => w.Message.Contains(what, StringComparison.Ordinal));
        }

        Assert.All(metafile.Warnings, w => Assert.Equal("Metafile.CgmValueNotApplied", w.Id));
    }

    [Fact]
    public void WhatIsNotVisibleIsNotDrawn()
    {
        byte[] binary = Binary(b =>
        {
            Red(b);
            Body(Attribute(Attribute(Open(b, "l", "layer"), "layername", Strings("hidden")), "visibility", Strings("off")));
            Square(b, 10, 10);
            Blue(b);

            // Its own "on" overrides the layer's "off"; a grnode has no say and takes the layer's.
            Body(Attribute(Open(b, "on", "grobject"), "visibility", Strings("on")));
            Square(b, 50, 10);
            Close(b);
            Body(Attribute(Open(b, "node", "grnode"), "visibility", Strings("on")));
            Square(b, 90, 10);
            Close(b);
            Body(Attribute(Open(b, "inherit", "grobject"), "visibility", Strings("inherit")));
            Square(b, 130, 10);
            Close(b);
            Close(b);
            Square(b, 170, 10);
        });
        byte[] text = Text(
            """
            fillcolr 255 0 0; BEGAPS 'l' 'layer' STLIST; APSATTR 'layername' "14 1 'hidden'"; APSATTR 'visibility' "14 1 'off'";
            BEGAPSBODY; rect (10,10) (30,30); fillcolr 0 0 255;
            BEGAPS 'on' 'grobject' STLIST; APSATTR 'visibility' "14 1 'on'"; BEGAPSBODY; rect (50,10) (70,30); ENDAPS;
            BEGAPS 'node' 'grnode' STLIST; APSATTR 'visibility' "14 1 'on'"; BEGAPSBODY; rect (90,10) (110,30); ENDAPS;
            BEGAPS 'inherit' 'grobject' STLIST; APSATTR 'visibility' "14 1 'inherit'"; BEGAPSBODY; rect (130,10) (150,30); ENDAPS;
            ENDAPS; rect (170,10) (190,30);
            """);

        foreach (byte[] file in (byte[][])[binary, text])
        {
            Metafile metafile = Clean(file);
            using Raster<Rgba8> raster = Render(metafile);

            Assert.Equal([false, true, false, false], metafile.Objects.Select(o => o.IsVisible));
            Assert.Equal([false, true, false, false], metafile.Objects.Select(o => o.IsInteractive));
            Assert.Equal(s_white, At(raster, 20, 20));
            Assert.Equal(s_blue, At(raster, 60, 20));
            Assert.Equal(s_white, At(raster, 100, 20));
            Assert.Equal(s_white, At(raster, 140, 20));

            // What the hidden layer set still holds after it, under the state list inheritance.
            Assert.Equal(s_blue, At(raster, 180, 20));
        }
    }

    [Fact]
    public void AStructureLeftOpenHidesOnlyItsOwnPicture()
    {
        using Raster<Rgba8> raster = Render(Clean(Text(
            """
            fillcolr 255 0 0; BEGSEG 1; SEGDISPPRI 1 5; rect (50,50) (70,70); ENDSEG;
            BEGAPS 'a' 'grobject' STLIST; APSATTR 'visibility' "14 1 'off'"; BEGAPSBODY; rect (10,10) (30,30);
            BEGSEG 2; SEGDISPPRI 2 5; rect (90,90) (110,110); ENDSEG;
            """)));

        Assert.Equal(s_white, At(raster, 20, 20));
        Assert.Equal(s_white, At(raster, 100, 100));
        Assert.Equal(s_red, At(raster, 60, 60));
    }

    [Theory]
    [InlineData("STLIST")]
    [InlineData("APS")]
    public void AStructureDrawsWithTheValuesItsInheritanceSays(string inheritance)
    {
        bool own = inheritance == "APS";
        byte[] text = Text(
            $"""
            fillcolr 255 0 0;
            BEGAPS 'a' 'grobject' {inheritance}; BEGAPSBODY; rect (10,10) (30,30); fillcolr 0 0 255; ENDAPS;
            rect (50,10) (70,30); fillcolr 0 255 0;
            BEGAPS 'a' 'grobject' {inheritance}; BEGAPSBODY; rect (90,10) (110,30); ENDAPS;
            """);
        byte[] binary = Binary(b =>
        {
            Red(b);
            Body(Open(b, "a", "grobject", own ? 1 : 0));
            Square(b, 10, 10);
            Blue(b);
            Close(b);
            Square(b, 50, 10);
            b.Rgb(0, 255, 0).Command(5, 23);
            Body(Open(b, "a", "grobject", own ? 1 : 0));
            Square(b, 90, 10);
            Close(b);
        });

        foreach (byte[] file in (byte[][])[binary, text])
        {
            Metafile metafile = Clean(file);
            using Raster<Rgba8> raster = Render(metafile);
            Assert.Single(metafile.Objects);

            // An own context starts from the body's values (hollow black), goes on where it left off, and gives back.
            Rgba8 green = new(0, 255, 0, 255);
            Assert.Equal(own ? s_white : s_red, At(raster, 20, 20));
            Assert.Equal(own ? s_red : s_blue, At(raster, 60, 20));
            Assert.Equal(own ? s_white : green, At(raster, 100, 20));
        }
    }

    [Fact]
    public void AHiddenPartOfAStringIsLeftOutOfIt()
    {
        const string Start = "charheight 40; textcolr 0 0 0; restrtext 190 40 (5,100) notfinal 'MMMM';";
        const string Hidden = "BEGAPS 's' 'subpara' STLIST; APSATTR 'visibility' \"14 1 'off'\"; BEGAPSBODY;";
        using Raster<Rgba8> whole = Render(Clean(Text($"{Start} apndtext final 'MMMM';")));
        using Raster<Rgba8> part = Render(Clean(Text($"{Start} {Hidden} apndtext final 'MMMM'; ENDAPS;")));

        Assert.True(Inked(part, 0, 90) > 0);
        Assert.Equal(Inked(whole, 0, 90), Inked(part, 0, 90));
        Assert.True(Inked(whole, 110, 200) > 0);
        Assert.Equal(0, Inked(part, 110, 200));

        static int Inked(Raster<Rgba8> raster, int from, int to)
        {
            int count = 0;
            for (int y = 0; y < raster.Height; y++)
            {
                foreach (Rgba8 p in raster.Row(y)[from..to])
                {
                    count += p.R < 128 ? 1 : 0;
                }
            }

            return count;
        }
    }

    [Fact]
    public void StructuresDeeperThanTheLimitAreReportedAndStayBalanced()
    {
        StringBuilder body = new("fillcolr 255 0 0; ");
        for (int i = 0; i < 300; i++)
        {
            body.Append(CultureInfo.InvariantCulture, $"BEGAPS 'n{i}' 'grnode' STLIST; BEGAPSBODY; ");
        }

        body.Insert(body.Length, "ENDAPS; ", 300);
        body.Append("rect (10,10) (30,30);");
        Metafile metafile = Metafile.Load(Text(body.ToString()));

        Assert.Equal(256, metafile.Objects.Count);
        Assert.Equal("Metafile.CgmValueNotApplied", Assert.Single(metafile.Warnings).Id);
        using Raster<Rgba8> raster = Render(metafile);
        Assert.Equal(s_red, At(raster, 20, 20));
    }

    [Fact]
    public void AStructureInASegmentIsReportedAndItsContentsDrawn()
    {
        Metafile metafile = Metafile.Load(Text(
            """
            fillcolr 255 0 0; BEGSEG 1; BEGAPS 'a' 'grobject' STLIST; APSATTR 'visibility' "14 1 'off'"; BEGAPSBODY;
            rect (10,10) (30,30); ENDAPS; ENDSEG;
            """));
        using Raster<Rgba8> raster = Render(metafile);

        Assert.Empty(metafile.Objects);
        Assert.NotEmpty(metafile.Warnings);
        Assert.Equal(s_red, At(raster, 20, 20));
    }

    [Fact]
    public void DirectoriesSymbolElementsAndNoOpsAreReadWithoutWarnings()
    {
        CgmBytes b = new();
        b.Begin().Command(0, 0);
        b.S("symbols").Command(1, 23);
        b.E(0).S("picture").Signed(0, 8).Signed(0, 8).Command(1, 24);
        b.BeginPicture(descriptor: d => d.E(0).S("a").Signed(0, 8).Command(2, 20));
        b.Ix(1).Command(5, 48);
        b.Rgb(255, 0, 0).Command(5, 49);
        b.E(0).V(10).V(10).Command(5, 50);
        b.V(0).V(1).V(1).V(0).Command(5, 51);
        byte[] binary = b.EndPicture().End();
        byte[] text = Encoding.Latin1.GetBytes(
            """
            BEGMF 'test'; mfversion 4; symbolliblist 'symbols'; picdir UI8 'picture' 0 0; BEGPIC 'picture'; apsdir UI8 'a' 0;
            BEGPICBODY; symbollibindex 1; colrmode indexed; symbolcolr 1; symbolsize HEIGHT 10 10; symbolori 0 1 1 0;
            ENDPIC; ENDMF;
            """);

        Clean(binary);
        Clean(text);
    }

    [Theory]
    [InlineData("colrcalib 1 2 3;", "Metafile.CgmElementNotDrawn")]
    [InlineData("fontprop 1 2 3;", "Metafile.CgmElementNotDrawn")]
    [InlineData("glyphmap 1 2 3;", "Metafile.CgmElementNotDrawn")]
    [InlineData("gdp 1 (0,0) 'x';", "Metafile.CgmElementNotDrawn")]
    [InlineData("begseg 1; seghighl 1 highl; rect (10,10) (30,30); endseg;", "Metafile.CgmValueNotApplied")]
    [InlineData("begseg 1; segpickpri 1 2; rect (10,10) (30,30); endseg;", null)]
    public void WhatIsNotDrawnIsNamed(string body, string? warning)
    {
        Metafile metafile = Metafile.Load(Text(body));

        Assert.Equal(warning is null ? [] : new[] { warning }, metafile.Warnings.Select(w => w.Id));
    }

    // Found by fuzzing: a group opened before the first picture and closed in or after it took the canvas's saved state.
    [Theory]
    [InlineData("BEGSEG 1;", "")]
    [InlineData("BEGSEG 1;", "ENDSEG;")]
    [InlineData("BEGAPS 'a' 'layer' STLIST; APSATTR 'visibility' \"14 1 'off'\"; BEGAPSBODY;", "")]
    [InlineData("BEGAPS 'a' 'layer' STLIST; APSATTR 'visibility' \"14 1 'off'\"; BEGAPSBODY;", "ENDAPS;")]
    public void AGroupLeftOpenBeforeThePictureDoesNotBreakDrawing(string open, string close)
    {
        Metafile metafile = Metafile.Load(Encoding.Latin1.GetBytes(
            $"BEGMF 'test'; mfversion 4; {open} BEGPIC 'picture'; colrmode direct; vdcext (0,0) (200,200); BEGPICBODY; intstyle solid; fillcolr 255 0 0; {close} " +
            "rect (10,10) (30,30); ENDPIC; ENDMF;"));

        using Raster<Rgba8> raster = Render(metafile);
        Assert.Equal(s_red, At(raster, 20, 20));
    }

    [Fact]
    public void ABodyStartedInsideAHeldBackSegmentDoesNotBreakDrawing()
    {
        // No BEGIN PICTURE BODY: the tile array starts the body while the segment, to be drawn later, holds the canvas.
        Metafile metafile = Metafile.Load(Encoding.Latin1.GetBytes(
            "BEGMF 'test'; mfversion 4; BEGPIC 'picture'; colrmode direct; vdcext (0,0) (200,200); BEGSEG 1; segdisppri 1 9; ENDSEG; " +
            "BEGSEG 2; segdisppri 2 9; begtilearray 20 180 0 270 1 1 8 8 0.125 0.125 0 0 0 0; endtilearray; ENDSEG; " +
            "intstyle solid; fillcolr 255 0 0; begtilearray 20 180 0 270 1 1 8 8 0.125 0.125 0 0 0 0; endtilearray; ENDPIC; ENDMF;"));

        Render(metafile).Dispose();
    }

    [Fact]
    public void WhatStandsBeforeThePictureIsNotDrawn()
    {
        Metafile metafile = Metafile.Load(Encoding.Latin1.GetBytes(
            "BEGMF 'test'; mfversion 4; cliprect 0 0 100 100; clip on; begtilearray 20 180 0 270 1 1 8 8 0.125 0.125 0 0 0 0; " +
            "rect (10,10) (30,30); BEGPIC 'picture'; colrmode direct; vdcext (0,0) (200,200); BEGPICBODY; ENDPIC; ENDMF;"));

        using Raster<Rgba8> raster = Render(metafile);
        Assert.Equal(s_white, At(raster, 20, 20));
    }

    [Fact]
    public void WmfAndAPlainCgmHaveNoObjects() => Assert.Empty(Clean(Text("rect (10,10) (30,30);")).Objects);

    /// <summary>A technical illustration: a tiled raster under 500 linked parts of six primitives each, in ten layers.</summary>
    private static byte[] Illustration() => Binary(b =>
    {
        b.P(0, 200).E(0).E(1).I(8).I(8).I(64).I(64);
        b.R(2.5625).R(2.5625).I(0).I(0).I(0).I(0).Command(0, 19);
        for (int i = 0; i < 64; i++)
        {
            b.Ix(5).I(0).Rgb(255, 255, 255).Rgb(0, 0, 0).S([]);
            for (int at = 0; at < 512; at++)
            {
                b.Signed((at / 8) % 2 == 0 ? 0xAA : 0x55, 8);
            }

            b.Command(4, 28);
        }

        b.Command(0, 20);
        for (int layer = 0; layer < 10; layer++)
        {
            Body(Attribute(Open(b, $"layer{layer}", "layer"), "layername", Strings($"Layer {layer}")));
            for (int part = 0; part < 50; part++)
            {
                int i = (layer * 50) + part;
                Open(b, $"part{i}", "grobject");
                Attribute(b, "name", Strings($"Part {i}"));
                Attribute(b, "linkuri", Strings($"parts.cgm#id(part{i})", "Part", "_blank"));
                Body(Attribute(b, "region", Shape(1), Vdcs(20, 20, 60, 80)));
                for (int line = 0; line < 3; line++)
                {
                    b.P(i % 190, (i * 7) % 190).P((i * 3) % 190, line * 60).Command(4, 1);
                    b.P((i * 11) % 190, line * 60).V(3).Command(4, 12);
                }

                Close(b);
            }

            Close(b);
        }
    });

    [Fact]
    public void ALargeIllustrationWithStructuresLoadsAndRasterizesWithinItsAllocationBudget()
    {
        byte[] file = Illustration();
        Render(Clean(file)).Dispose();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Metafile metafile = Metafile.Load(file);
        Render(metafile).Dispose();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(510, metafile.Objects.Count);
        // 6.9 MB when written: a picture of 200 pixels square.
        Assert.True(bytes < 10_000_000, $"{bytes:N0} bytes");
    }

    [Theory]
    [Trait("Category", "Timing")]
    [InlineData("nested")]
    [InlineData("siblings")]
    [InlineData("continued")]
    [InlineData("attributes")]
    [InlineData("unclosed")]
    public async Task HostileStructuresEndSoon(string kind)
    {
        string body = kind switch
        {
            "nested" => string.Concat(Enumerable.Repeat("BEGAPS 'a' 'grnode' STLIST; BEGAPSBODY; ", 200_000)),
            "siblings" => string.Concat(Enumerable.Range(0, 200_000).Select(i => $"BEGAPS 'n{i}' 'grobject' STLIST; BEGAPSBODY; ENDAPS; ")),
            "continued" => string.Concat(Enumerable.Repeat(
                "BEGAPS 'a' 'grobject' APS; APSATTR 'name' \"14 1 'x'\"; BEGAPSBODY; rect (0,0) (9,9); ENDAPS; ", 20_000)),
            "attributes" => "BEGAPS 'a' 'grobject' STLIST; " +
                string.Concat(Enumerable.Repeat("APSATTR 'linkuri' \"14 3 'u' 't' 'b'\"; ", 200_000)),
            _ => string.Concat(Enumerable.Range(0, 100_000).Select(i => $"BEGSEG {i}; BEGAPS 'n{i}' 'layer' STLIST; ")),
        };
        byte[] file = Text(body);
        await Task.Run(
            () =>
            {
                try
                {
                    Render(Metafile.Load(file)).Dispose();
                }
                catch (EgamiException)
                {
                }
            },
            TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
