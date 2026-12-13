using System.Globalization;
using System.Text;

using Egami.Fonts;
using Egami.Formats;
using Egami.Formats.Ccitt;
using Egami.Formats.Jpeg;
using Egami.Formats.Png;
using Egami.Pixels;

namespace Egami.Metafiles.Tests;

/// <summary>
/// CGM stage C, first part: the curves, symbols, compound text paths, adaptive dashes, cell arrays and tile arrays, each on
/// hand-built files, in both encodings where both can say it.
/// </summary>
public class CgmStageCTests
{
    private const string Pen = "linewidth 5; linecolr 255 0 0;";

    private static readonly Rgba8 s_red = new(255, 0, 0, 255);
    private static readonly Rgba8 s_blue = new(0, 0, 255, 255);
    private static readonly Rgba8 s_green = new(0, 255, 0, 255);
    private static readonly Rgba8 s_white = new(255, 255, 255, 255);
    private static readonly Rgba8 s_black = new(0, 0, 0, 255);

    private static byte[] Text(string body, string descriptor = "") => Encoding.Latin1.GetBytes(
        $"BEGMF 'test'; mfversion 3; BEGPIC 'picture'; colrmode direct; vdcext (0,0) (200,200); {descriptor}" +
        $"BEGPICBODY; {body} ENDPIC; ENDMF;");

    private static byte[] Binary(Action<CgmBytes> body, Action<CgmBytes>? descriptor = null)
    {
        CgmBytes b = new();
        b.Begin();
        b.BeginPicture(descriptor: descriptor);
        body(b);
        return b.EndPicture().End();
    }

    private static Raster<Rgba8> Render(byte[] file, out Metafile metafile, EgamiContext? context = null)
    {
        metafile = Metafile.Load(file);
        FontCollection fonts = new();
        fonts.Add(EmfImageTextTests.Noto);
        return metafile.Rasterize<Rgba8>(new MetafileRenderOptions { Background = new RgbaF32(1, 1, 1, 1), Fonts = fonts, Context = context });
    }

    /// <summary>Renders both encodings of one picture, which must give the same pixels and no warnings.</summary>
    private static Raster<Rgba8> Alike(byte[] binary, byte[] text)
    {
        Raster<Rgba8> expected = Clean(binary);
        using Raster<Rgba8> actual = Clean(text);
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.True(expected.Row(y).SequenceEqual(actual.Row(y)), $"Row {y} differs.");
        }

        return expected;
    }

    /// <summary>What drawing the file reports: the faults in cells and images show only then.</summary>
    private static List<EgamiDiagnostic> Drawn(byte[] file)
    {
        List<EgamiDiagnostic> drawn = [];
        Render(file, out _, EgamiContext.Default with { Diagnostics = drawn.Add }).Dispose();
        return drawn;
    }

    private static Raster<Rgba8> Clean(byte[] file)
    {
        Raster<Rgba8> raster = Render(file, out Metafile metafile);
        Assert.Empty(metafile.Warnings);
        return raster;
    }

    /// <summary>The pixel at VDC (x, y) of the 200 unit picture.</summary>
    private static Rgba8 At(Raster<Rgba8> raster, int x, int y) => raster.GetPixel(x, 199 - y);

    private static void RedPen(CgmBytes b)
    {
        b.R(5).Command(5, 3);
        b.Rgb(255, 0, 0).Command(5, 4);
    }

    private static CgmBytes Points(CgmBytes b, params int[] coordinates)
    {
        foreach (int c in coordinates)
        {
            b.V(c);
        }

        return b;
    }

    private static CgmBytes Reals(CgmBytes b, params double[] values)
    {
        foreach (double v in values)
        {
            b.R(v);
        }

        return b;
    }

    // ---- Curves ----

    [Fact]
    public void ParabolicArcTouchesItsTangents()
    {
        using Raster<Rgba8> raster = Alike(
            Binary(b =>
            {
                RedPen(b);
                Points(b, 100, 190, 20, 20, 180, 20).Command(4, 23);
            }),
            Text($"{Pen} parabarc 100 190 20 20 180 20;"));
        Assert.Equal(s_red, At(raster, 100, 104));
        Assert.Equal(s_white, At(raster, 100, 150));
    }

    [Fact]
    public void PolyBeziersJoinedOrSeparate()
    {
        using Raster<Rgba8> raster = Alike(
            Binary(b =>
            {
                RedPen(b);
                Points(b.Ix(2), 20, 100, 20, 180, 100, 180, 100, 100, 100, 20, 180, 20, 180, 100).Command(4, 26);
                Points(b.Ix(1), 10, 10, 10, 40, 40, 40, 40, 10, 60, 10, 60, 40, 90, 40, 90, 10).Command(4, 26);
            }),
            Text($"{Pen} polybezier 2 20 100 20 180 100 180 100 100 100 20 180 20 180 100; " +
                "polybezier 1 10 10 10 40 40 40 40 10 60 10 60 40 90 40 90 10;"));
        Assert.Equal(s_red, At(raster, 60, 160));
        Assert.Equal(s_red, At(raster, 140, 40));
        Assert.Equal(s_red, At(raster, 25, 32));
        Assert.Equal(s_red, At(raster, 75, 32));
        Assert.Equal(s_white, At(raster, 50, 10));
    }

    [Fact]
    public void SplinesFollowTheirKnotsAndWeights()
    {
        using Raster<Rgba8> raster = Alike(
            Binary(b =>
            {
                RedPen(b);
                Points(b.I(4).I(4), 20, 20, 20, 140, 180, 140, 180, 20);
                Reals(b, 0, 0, 0, 0, 1, 1, 1, 1, 0, 1).Command(4, 24);
                Points(b.I(3).I(3), 180, 100, 180, 180, 100, 180);
                Reals(b, 0, 0, 0, 1, 1, 1, 0, 1, 1, 0.5, 1).Command(4, 25);
            }),
            Text($"{Pen} nub 4 4 20 20 20 140 180 140 180 20 0 0 0 0 1 1 1 1 0 1; " +
                "nurb 3 3 180 100 180 180 100 180 0 0 0 1 1 1 0 1 1 0.5 1;"));
        Assert.Equal(s_red, At(raster, 100, 110));
        Assert.Equal(s_red, At(raster, 153, 153));
    }

    [Fact]
    public void HyperbolicArcPassesItsVertex()
    {
        using Raster<Rgba8> raster = Alike(
            Binary(b =>
            {
                RedPen(b);
                Points(b, 100, 100, 130, 100, 100, 120, 3, -1, 3, 1).Command(4, 22);
            }),
            Text($"{Pen} hyperbarc 100 100 130 100 100 120 3 -1 3 1;"));
        Assert.Equal(s_red, At(raster, 130, 100));
        Assert.Equal(s_white, At(raster, 100, 100));
        Assert.Equal(s_white, At(raster, 70, 100));
    }

    [Theory]
    [InlineData("hyperbarc 100 100 130 100 100 120 3 -1 -3 1;", "Metafile.CgmValueNotApplied")]
    [InlineData("hyperbarc 100 100 130 100 160 100 3 -1 3 1;", "Metafile.CgmValueNotApplied")]
    [InlineData("polybezier 3 0 0 1 1 2 2 3 3;", "Metafile.CgmValueNotApplied")]
    [InlineData("polybezier 2 0 0 1 1 2 2 3 3 4 4;", "Metafile.CgmValueNotApplied")]
    [InlineData("nub 99 2 0 0 1 1;", "Metafile.CgmValueNotApplied")]
    [InlineData("nub 2 2 0 0 1 1 1 0 0 0 0 1;", "Metafile.CgmValueNotApplied")]
    [InlineData("nub 2 2 0 0 1 1;", "Metafile.CgmCorruptElement")]
    [InlineData("symbol 4 10 10;", "Metafile.CgmElementNotDrawn")]
    [InlineData("tile 6 0 0 '' 00;", "Metafile.CgmValueNotApplied")]
    public void WhatCannotBeDrawnIsNamed(string element, string id)
    {
        using Raster<Rgba8> raster = Render(Text(element), out Metafile metafile);
        Assert.Contains(metafile.Warnings, w => w.Id == id);
    }

    [Fact]
    public void AdaptiveDashesEndAsTheyBeginOnEveryPiece()
    {
        using Raster<Rgba8> raster = Alike(
            Binary(b =>
            {
                RedPen(b);
                b.Ix(2).Command(5, 2);
                b.I(4).Command(5, 39);
                Points(b, 10, 100, 100, 100, 190, 30).Command(4, 1);
            }),
            Text($"{Pen} linetype 2; linetypecont 4; line 10 100 100 100 190 30;"));
        Assert.Equal(s_red, At(raster, 11, 100));
        Assert.Equal(s_red, At(raster, 98, 100));
    }

    // ---- Compound text paths ----

    [Theory]
    [InlineData("axis", 2)]
    [InlineData("nonaxis", 1)]
    public void TextFollowsACompoundTextPath(string mode, int value)
    {
        const string Look = "textcolr 0 0 0; charheight 20;";
        using Raster<Rgba8> raster = Alike(
            Binary(b =>
            {
                b.Rgb(0, 0, 0).Command(5, 14);
                b.V(20).Command(5, 15);
                b.Command(0, 17);
                Points(b, 100, 20, 100, 180).Command(4, 1);
                b.Command(0, 18);
                b.E(value).Command(3, 18);
                b.P(150, 150).E(1).S("HHHH").Command(4, 4);
            }),
            Text($"{Look} begcompotextpath; line 100 20 100 180; endcompotextpath; gentextpathmode {mode}; text 150 150 final 'HHHH';"));

        // Turned with a path going up, the capitals lie to its left; upright ones start on it and reach to its right.
        Assert.Equal(value == 2, Inked(raster, 76, 99));
        Assert.Equal(value == 1, Inked(raster, 101, 124));

        // Nothing stands at the TEXT position, and the path itself is not drawn.
        Assert.False(Inked(raster, 150, 199));
        Assert.Equal(s_white, At(raster, 100, 178));

        static bool Inked(Raster<Rgba8> raster, int left, int right)
        {
            for (int y = 0; y < raster.Height; y++)
            {
                for (int x = left; x <= right; x++)
                {
                    if (raster.GetPixel(x, y).R < 128)
                    {
                        return true;
                    }
                }
            }

            return false;
        }
    }

    // ---- Cell arrays ----

    private static CgmBytes CellHeader(CgmBytes b, int columns, int rows, int precision, bool packed)
    {
        Points(b, 20, 180, 180, 20, 180, 180);
        return b.I(columns).I(rows).I(precision).E(packed ? 1 : 0);
    }

    [Fact]
    public void CellArraysPackedRunLengthAndClearTextDrawAlike()
    {
        byte[] packed = Binary(b =>
        {
            // Rows of nine octets, so the second starts a word further on.
            CellHeader(b, 3, 2, 0, packed: true).Rgb(255, 0, 0).Rgb(255, 0, 0).Rgb(0, 0, 255).Signed(0, 8)
                .Rgb(0, 0, 0).Rgb(0, 0, 0).Rgb(0, 0, 0).Command(4, 9);
        });
        byte[] runs = Binary(b =>
        {
            CellHeader(b, 3, 2, 0, packed: false).I(2).Rgb(255, 0, 0).I(1).Rgb(0, 0, 255).I(3).Rgb(0, 0, 0).Command(4, 9);
        });
        byte[] text = Text("cellarray 20 180 180 20 180 180 3 2 0 (255 0 0, 255 0 0, 0 0 255) (0 0 0);");
        using Raster<Rgba8> raster = Alike(packed, text);
        using Raster<Rgba8> other = Alike(runs, text);
        Assert.Equal(s_red, At(raster, 40, 140));
        Assert.Equal(s_red, At(raster, 90, 140));
        Assert.Equal(s_blue, At(raster, 150, 140));
        Assert.Equal(s_black, At(raster, 40, 60));
        Assert.Equal(s_black, At(raster, 150, 60));
        Assert.Equal(s_white, At(raster, 10, 100));
    }

    [Fact]
    public void CellsOfOneBitArePackedAndRunsStandMidOctet()
    {
        static void Indexed(CgmBytes b) => b.E(0).Command(2, 2);
        byte[] packed = Binary(b => CellHeader(b, 4, 1, 1, packed: true).Signed(0b1100_0000, 8).Signed(0, 8).Command(4, 9), Indexed);

        // Two cells of 1, then two of 0: a count, a bit, a count, a bit.
        byte[] runs = Binary(b => CellHeader(b, 4, 1, 1, packed: false).Signed(0x000280010000, 48).Command(4, 9), Indexed);
        byte[] text = Text("cellarray 20 180 180 20 180 180 4 1 1 (1 1 0 0);", "colrmode indexed;");
        using Raster<Rgba8> raster = Alike(packed, text);
        using Raster<Rgba8> other = Alike(runs, text);
        Assert.Equal(s_black, At(raster, 80, 100));
        Assert.Equal(s_white, At(raster, 120, 100));
    }

    [Fact]
    public void TransparentCellsShowWhatLiesUnder()
    {
        using Raster<Rgba8> raster = Alike(
            Binary(b =>
            {
                b.E(1).Command(5, 22);
                b.Rgb(0, 255, 0).Command(5, 23);
                Points(b, 0, 0, 200, 200).Command(4, 11);
                b.E(1).Rgb(255, 0, 0).Command(3, 20);
                CellHeader(b, 2, 1, 0, packed: true).Rgb(255, 0, 0).Rgb(0, 0, 255).Command(4, 9);
            }),
            Text("intstyle solid; fillcolr 0 255 0; rect 0 0 200 200; transpcellcolr on 255 0 0; " +
                "cellarray 20 180 180 20 180 180 2 1 0 (255 0 0, 0 0 255);"));
        Assert.Equal(s_green, At(raster, 60, 100));
        Assert.Equal(s_blue, At(raster, 140, 100));
    }

    [Fact]
    public void CellArraysBeyondThePixelLimitThrow()
    {
        EgamiContext small = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = 100_000 } };
        byte[] file = Text("cellarray 20 180 180 20 180 180 1000 1000 0 (0 0 0);");
        LimitExceededException limit = Assert.Throws<LimitExceededException>(() => Render(file, out _, small));
        Assert.Equal(nameof(SafetyLimits.MaxPixels), limit.LimitName);
    }

    [Theory]
    [InlineData(2_000_000_000, 2_000_000_000)]
    [InlineData(int.MaxValue / 2, 1)]
    public void HugeTilesThrow(int across, int down)
    {
        byte[] file = Text(
            $"begtilearray 0 200 0 270 1 1 {across} {down} 1 1 0 0 0 0; bitonaltile 5 0 (255 255 255) (0 0 0) '' 00; endtilearray;");
        Assert.Throws<LimitExceededException>(() => Render(file, out _));
    }

    [Fact]
    public void ARunOfNoCellsIsCorrupt()
    {
        byte[] file = Binary(b => CellHeader(b, 3, 1, 0, packed: false).I(0).Rgb(0, 0, 0).Command(4, 9));
        Assert.Contains(Drawn(file), w => w.Id == "Metafile.CgmCorruptElement");
    }

    // ---- Tile arrays ----

    /// <summary>Two tiles of 8 by 8 cells side by side, a cell 8 units, from the top left corner (20, 180).</summary>
    private static void TileArray(CgmBytes b, int skip = 0, int image = 0)
    {
        Points(b, 20, 180).E(0).E(1).I(2).I(1).I(8).I(8);
        Reals(b, 0.125, 0.125).I(skip).I(0).I(image).I(0).Command(0, 19);
    }

    private static string TileArrayText(string tiles, int skip = 0, int image = 0) =>
        $"begtilearray 20 180 0 270 2 1 8 8 0.125 0.125 {skip} 0 {image} 0; {tiles} endtilearray;";

    /// <summary>A checkerboard of 2 by 2 cell squares, 8 by 8 cells, one bit a cell, 1 for foreground.</summary>
    private static readonly byte[] s_checks = [0xCC, 0xCC, 0x33, 0x33, 0xCC, 0xCC, 0x33, 0x33];

    private static void AssertChecks(Raster<Rgba8> raster)
    {
        Assert.Equal(s_black, At(raster, 28, 172));
        Assert.Equal(s_white, At(raster, 44, 172));
        Assert.Equal(s_white, At(raster, 28, 156));
        Assert.Equal(s_black, At(raster, 44, 156));
        Assert.Equal(s_black, At(raster, 92, 172));
        Assert.Equal(s_white, At(raster, 108, 172));
    }

    private static byte[] Bitonal(int method, byte[] data, byte[]? record = null) => Binary(b =>
    {
        TileArray(b);
        for (int i = 0; i < 2; i++)
        {
            b.Ix(method).I(0).Rgb(255, 255, 255).Rgb(0, 0, 0).S(record ?? []);
            foreach (byte o in data)
            {
                b.Signed(o, 8);
            }

            b.Command(4, 28);
        }

        b.Command(0, 20);
    });

    private static byte[] BitonalText(int method, byte[] data, string record = "") => Text(TileArrayText(string.Concat(Enumerable.Repeat(
        $"bitonaltile {method} 0 (255 255 255) (0 0 0) '{record}' {Convert.ToHexString(data)}; ", 2))));

    [Theory]
    [InlineData(5, 0)]
    [InlineData(2, -1)]
    [InlineData(3, 0)]
    public void BitmapAndCcittTilesDrawAlike(int method, int k)
    {
        byte[] data = method == 5
            ? s_checks
            : CcittFax.Encode(s_checks, new CcittFaxParameters { K = k, Columns = 8, Rows = 8, BlackIs1 = true });
        using Raster<Rgba8> raster = Alike(Bitonal(method, data), BitonalText(method, data));
        AssertChecks(raster);
    }

    [Fact]
    public void RunLengthTilesGoOnAcrossRows()
    {
        // Runs of 4 bits and a cell of 1: the checkerboard row by row.
        List<(int Run, int Cell)> runs = [];
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                int cell = ((x / 2) + (y / 2)) % 2 == 0 ? 1 : 0;
                if (runs.Count > 0 && runs[^1].Cell == cell && runs[^1].Run < 15)
                {
                    runs[^1] = (runs[^1].Run + 1, cell);
                }
                else
                {
                    runs.Add((1, cell));
                }
            }
        }

        string bits = string.Concat(runs.Select(r => Convert.ToString(r.Run, 2).PadLeft(4, '0') + r.Cell.ToString(CultureInfo.InvariantCulture)));
        byte[] data = [.. bits.PadRight((bits.Length + 7) / 8 * 8, '0').Chunk(8).Select(c => Convert.ToByte(new string(c), 2))];

        // The record: one member of type integer (6 in the registry of data types), the run count precision.
        byte[] record = [0, 6, 0, 1, 0, 4];
        using Raster<Rgba8> raster = Alike(Bitonal(6, data, record), BitonalText(6, data, "6 1 4"));
        AssertChecks(raster);
    }

    [Fact]
    public void NullTilesAndMissingTilesAreSolid()
    {
        using Raster<Rgba8> raster = Render(Text(TileArrayText("bitonaltile 1 0 (255 255 255) (0 0 0) '';")), out Metafile metafile);
        Assert.Contains(metafile.Warnings, w => w.Id == "Metafile.CgmValueNotApplied");
        Assert.Equal(s_black, At(raster, 50, 150));
        Assert.Equal(s_white, At(raster, 120, 150));
    }

    [Fact]
    public void CellsOutsideTheImageAreNotDrawn()
    {
        string tiles = string.Concat(Enumerable.Repeat("bitonaltile 1 0 (255 255 255) (0 0 0) ''; ", 2));
        using Raster<Rgba8> raster = Clean(Text(TileArrayText(tiles, skip: 4, image: 6)));

        // Four cells skipped, so the image starts at the array's position and is six cells wide: 48 units.
        Assert.Equal(s_black, At(raster, 22, 150));
        Assert.Equal(s_black, At(raster, 66, 150));
        Assert.Equal(s_white, At(raster, 70, 150));
    }

    [Fact]
    public void DirectColourTilesWithRowPadding()
    {
        // 8 cells padded to 12 in the data, each cell three octets.
        byte[] cells = new byte[12 * 8 * 3];
        for (int y = 0; y < 8; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                cells[(((y * 12) + x) * 3) + (x < 4 ? 0 : 2)] = 255;
            }
        }

        byte[] binary = Binary(b =>
        {
            TileArray(b);
            for (int i = 0; i < 2; i++)
            {
                b.Ix(5).I(6).I(8).S([]);
                foreach (byte o in cells)
                {
                    b.Signed(o, 8);
                }

                b.Command(4, 29);
            }

            b.Command(0, 20);
        });
        byte[] text = Text(TileArrayText(string.Concat(Enumerable.Repeat($"tile 5 6 255 '' {Convert.ToHexString(cells)}; ", 2))));
        using Raster<Rgba8> raster = Alike(binary, text);
        Assert.Equal(s_red, At(raster, 40, 150));
        Assert.Equal(s_blue, At(raster, 70, 150));
        Assert.Equal(s_red, At(raster, 90, 150));
    }

    [Fact]
    public void PngAndJpegTilesAreDecoded()
    {
        using Raster<Rgba8> tile = Raster.Create<Rgba8>(8, 8);
        for (int y = 0; y < 8; y++)
        {
            tile.Row(y).Fill(s_green);
        }

        byte[] png = Encode(tile, PngFormat.Info);
        byte[] jpeg = Encode(tile, JpegFormat.Info);
        byte[] binary = Binary(b =>
        {
            TileArray(b);

            // The PNG's header chunk goes in the record, as a bit stream (type 20); the chunks after it are the tile's.
            b.Ix(9).I(0).I(8).S([0, 20, 0, 1, .. png[8..33], 0]);
            foreach (byte o in png[33..])
            {
                b.Signed(o, 8);
            }

            b.Command(4, 29);
            b.Ix(7).I(0).I(8).S([0, 11, 0, 1, 0, 0]);
            foreach (byte o in jpeg)
            {
                b.Signed(o, 8);
            }

            b.Command(4, 29);
            b.Command(0, 20);
        });
        Assert.Empty(Drawn(binary));
        using Raster<Rgba8> raster = Clean(binary);
        Assert.Equal(s_green, At(raster, 50, 150));
        Rgba8 lossy = At(raster, 110, 150);
        Assert.True(lossy.G > 240 && lossy.R < 16 && lossy.B < 16, lossy.ToString());

        static byte[] Encode(Raster<Rgba8> raster, FormatInfo format)
        {
            using MemoryStream stream = new();
            raster.Save(stream, format);
            return stream.ToArray();
        }
    }

    [Fact]
    public void ABrokenImageTileIsLeftOut()
    {
        byte[] file = Binary(b =>
        {
            TileArray(b);
            b.Ix(7).I(0).I(8).S([]).Signed(0xFFD8FFD9, 32).Command(4, 29);
            b.Command(0, 20);
        });
        Assert.Contains(Drawn(file), w => w.Id == "Metafile.CgmCorruptElement");
    }

    /// <summary>A technical illustration: thousands of lines, curves and circles over a raster of 64 tiles.</summary>
    private static byte[] Illustration() => Binary(b =>
    {
        TileRaster(b);
        for (int i = 0; i < 1000; i++)
        {
            Points(b, i % 190, (i * 7) % 190, (i * 3) % 190, i % 190).Command(4, 1);
            Points(b, i % 190, 0, (i * 3) % 190, 10, i % 190, 20).Command(4, 23);
            Points(b, i % 190, (i * 11) % 190, 3).Command(4, 12);
        }

        static void TileRaster(CgmBytes b)
        {
            Points(b, 0, 200).E(0).E(1).I(8).I(8).I(64).I(64);
            Reals(b, 2.5625, 2.5625).I(0).I(0).I(0).I(0).Command(0, 19);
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
        }
    });

    [Fact]
    public void ALargeIllustrationRasterizesWithinItsAllocationBudget()
    {
        byte[] file = Illustration();
        Render(file, out _).Dispose();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Render(file, out Metafile metafile).Dispose();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Empty(metafile.Warnings);
        // 12.7 MB when written: a picture of 200 pixels square, mostly the canvas's strokes.
        Assert.True(bytes < 18_000_000, $"{bytes:N0} bytes");
    }

    [Theory]
    [Trait("Category", "Timing")]
    [InlineData("polybezier 2", 200_000)]
    [InlineData("linetype 2; linetypecont 4; line", 200_000)]
    public async Task HostileCurvesEndSoon(string element, int points)
    {
        StringBuilder body = new(element);
        for (int i = 0; i < points; i++)
        {
            body.Append(CultureInfo.InvariantCulture, $" {i % 200} {(i * 7) % 200}");
        }

        byte[] file = Text(body.Append(';').ToString());
        await Task.Run(() => Render(file, out _).Dispose(), TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
