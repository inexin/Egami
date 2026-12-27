using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;

using static Egami.Metafiles.Tests.MetafileBytes;

namespace Egami.Metafiles.Tests;

/// <summary>How WMF and EMF records play: bitmaps, brushes, clips, path brackets and text, as GDI draws them.</summary>
public class GdiPlaybackTests
{
    private const uint SrcCopy = 0x00CC0020, SrcAnd = 0x008800C6, SrcInvert = 0x00660046, PatInvert = 0x005A0049;
    private const int NullBrush = unchecked((int)0x80000005), BlackPen = unchecked((int)0x80000007), NullPen = unchecked((int)0x80000008);

    private static readonly Typeface DejaVu = Typeface.FromFile(System.IO.Path.Combine(TestFiles.Root, "tests", "fonts", "DejaVuSans.ttf"));

    private static Raster<Rgba8> Render(byte[] file, int size = 200)
    {
        FontCollection fonts = new();
        fonts.Add(EmfImageTextTests.Noto);
        fonts.Add(DejaVu);
        using MemoryStream stream = new(file);
        return Metafile.Load(stream).Rasterize<Rgba8>(new MetafileRenderOptions
        {
            Width = size,
            Height = size,
            Antialias = false,
            Fonts = fonts,
            Background = new RgbaF32(1, 1, 1, 1),
        });
    }

    private static Rgba8 At(Raster<Rgba8> raster, int x, int y) => raster.Row(y)[x];

    private static bool Dark(Raster<Rgba8> raster, int x, int y) => At(raster, x, y).G < 128;

    private static int Count(Raster<Rgba8> raster, Func<Rgba8, bool> matches)
    {
        int n = 0;
        for (int y = 0; y < raster.Height; y++)
        {
            foreach (Rgba8 p in raster.Row(y))
            {
                n += matches(p) ? 1 : 0;
            }
        }

        return n;
    }

    // ---- Record builders ----

    private static byte[] Rect(int l, int t, int r, int b) => Record(43, l, t, r, b);

    private static byte[] Brush(int index, uint color) => Record(39, index, 0, color, 0);

    private static byte[] Select(int index) => Record(37, index);

    private static byte[] Move(int x, int y) => Record(27, x, y);

    private static byte[] Line(int x, int y) => Record(54, x, y);

    private static byte[] BeginPath() => Record(59);

    private static byte[] EndPath() => Record(60);

    private static byte[] Bounds(int type) => Record(type, 0, 0, 199, 199);

    /// <summary>A BITMAPINFOHEADER of a bottom-up bitmap.</summary>
    private static byte[] Header(int width, int height, int bits) => Values(40, width, height, 1 | (bits << 16), 0, 0, 0, 0, 0, 0);

    /// <summary>A 32-bit bitmap whose pixel at (x, y), y counted from the top, has the color.</summary>
    private static byte[] Pixels(int width, int height, Func<int, int, Rgba8> color)
    {
        byte[] bits = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                Rgba8 c = color(x, height - 1 - y);
                int at = ((y * width) + x) * 4;
                (bits[at], bits[at + 1], bits[at + 2]) = (c.B, c.G, c.R);
            }
        }

        return bits;
    }

    /// <summary>EMR_STRETCHBLT of an 8 by 8 bitmap.</summary>
    private static byte[] StretchBlt(byte[] bits, uint rop, (int X, int Y, int W, int H) dest, (int X, int Y, int W, int H) source) => Record(
        77, 0, 0, 199, 199, dest.X, dest.Y, dest.W, dest.H, rop, source.X, source.Y, 1f, 0f, 0f, 1f, 0f, 0f, 0, 0,
        108, 40, 148, bits.Length, source.W, source.H, Header(8, 8, 32), bits);

    /// <summary>EMR_STRETCHDIBITS of an 8 by 8 bitmap.</summary>
    private static byte[] StretchDiBits(byte[] bits, (int X, int Y, int W, int H) dest, (int X, int Y, int W, int H) source) => Record(
        81, 0, 0, 199, 199, dest.X, dest.Y, source.X, source.Y, source.W, source.H, 80, 40, 120, bits.Length, 0, SrcCopy, dest.W, dest.H,
        Header(8, 8, 32), bits);

    private static byte[] Ramp() => Pixels(8, 8, (x, y) => new Rgba8((byte)(x * 30), (byte)(y * 30), 0, 255));

    private static byte[] Flat(Rgba8 color) => Pixels(8, 8, (_, _) => color);

    private static byte[] Font(int height, int width = 0, string face = "Noto Sans", int charSet = 0)
    {
        byte[] name = new byte[64];
        Encoding.Unicode.GetBytes(face, name);
        return Record(82, 1, height, width, 0, 0, 400, (uint)(charSet << 24), 0, name);
    }

    /// <summary>EMR_EXTTEXTOUTW or, with bytes, EMR_EXTTEXTOUTA.</summary>
    private static byte[] TextOut(int x, int y, byte[] text, int chars, bool wide, uint options = 0, int[]? dx = null)
    {
        int padded = (text.Length + 3) & ~3;
        byte[] string_ = new byte[padded];
        text.CopyTo(string_, 0);
        return Record(
            wide ? 84 : 83, 0, 0, 199, 199, 1, 1f, 1f, x, y, chars, 76, options, 0, 0, 0, 0,
            dx is null ? 0 : 76 + padded, string_, dx is null ? [] : Values([.. dx.Select(d => (object)d)]));
    }

    private static byte[] TextOutW(int x, int y, string text, uint options = 0, int[]? dx = null) =>
        TextOut(x, y, Encoding.Unicode.GetBytes(text), text.Length, wide: true, options, dx);

    private static (int Left, int Right, int Top, int Bottom) Ink(Raster<Rgba8> raster, int fromX = 0, int toX = 200)
    {
        (int left, int right, int top, int bottom) = (int.MaxValue, -1, int.MaxValue, -1);
        for (int y = 0; y < raster.Height; y++)
        {
            for (int x = fromX; x < toX; x++)
            {
                if (Dark(raster, x, y))
                {
                    (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), Math.Max(bottom, y));
                }
            }
        }

        return (left, right, top, bottom);
    }

    private static void Same(Raster<Rgba8> expected, Raster<Rgba8> actual)
    {
        for (int y = 0; y < expected.Height; y++)
        {
            Assert.True(expected.Row(y).SequenceEqual(actual.Row(y)), $"Row {y} differs.");
        }
    }

    // ---- Bitmaps ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANegativeSourceWidthMirrorsTheBitmap(bool stretchDiBits)
    {
        byte[] record = stretchDiBits
            ? StretchDiBits(Ramp(), (0, 0, 80, 80), (7, 0, -8, 8))
            : StretchBlt(Ramp(), SrcCopy, (0, 0, 80, 80), (7, 0, -8, 8));
        using Raster<Rgba8> raster = Render(Emf(record));
        Assert.Equal(210, At(raster, 5, 5).R);
        Assert.Equal(0, At(raster, 75, 5).R);
    }

    [Theory]
    [InlineData(false, 7)]
    [InlineData(true, 15)]
    public void ANegativeSourceHeightMirrorsTheBitmap(bool stretchDiBits, int ySrc)
    {
        // GDI draws these flipped: the source rows of a StretchDIBits count from the bitmap's bottom.
        byte[] record = stretchDiBits
            ? StretchDiBits(Ramp(), (0, 0, 80, 80), (0, 9, 8, -8))
            : StretchBlt(Ramp(), SrcCopy, (0, 0, 80, 80), (0, ySrc, 8, -8));
        using Raster<Rgba8> raster = Render(Emf(record));
        Assert.Equal(210, At(raster, 5, 5).G);
        Assert.Equal(0, At(raster, 5, 75).G);
    }

    [Fact]
    public void ABlitThatDoesNotFinishAnIdiomKeepsBothHeldBlits()
    {
        byte[] white = Flat(new Rgba8(255, 255, 255, 255));
        using Raster<Rgba8> raster = Render(Emf(
            StretchBlt(white, SrcInvert, (0, 0, 80, 80), (0, 0, 8, 8)),
            StretchBlt(white, SrcAnd, (0, 0, 80, 80), (0, 0, 8, 8)),
            StretchBlt(white, SrcCopy, (100, 100, 80, 80), (0, 0, 8, 8))));
        Assert.True(Dark(raster, 40, 40));
    }

    [Fact]
    public void AHeldInversionIsDrawnBeforeTheBitmapThatFollows()
    {
        using Raster<Rgba8> raster = Render(Emf(
            Brush(1, 0x0000FF),
            Select(1),
            Record(76, 0, 0, 199, 199, 0, 0, 80, 80, PatInvert, 0, 0, 1f, 0f, 0f, 1f, 0f, 0f, 0, 0, 0, 0, 0, 0),
            StretchBlt(Flat(new Rgba8(0, 0, 255, 255)), SrcCopy, (0, 0, 80, 80), (0, 0, 8, 8))));
        Assert.Equal(new Rgba8(0, 0, 255, 255), At(raster, 40, 40));
    }

    [Theory]
    [InlineData(2, 40)] // DIB_PAL_INDICES: no color table
    [InlineData(1, 44)] // DIB_PAL_COLORS: two indices
    public void AMonochromeBrushWithoutRgbColorsTakesTheTextAndBackgroundColors(int usage, int cbBmi)
    {
        byte[] bits = new byte[32];
        for (int y = 0; y < 8; y++)
        {
            bits[y * 4] = 0x0F; // the right half set
        }

        byte[] info = [.. Header(8, 8, 1), .. new byte[] { 0, 0, 1, 0 }];
        using Raster<Rgba8> raster = Render(Emf(
            Record(93, 1, usage, 32, cbBmi, 32 + cbBmi, 32, info.AsSpan(0, cbBmi).ToArray(), bits),
            Record(24, 0x0000FFu),
            Record(25, 0x00FFFFu),
            Select(1),
            Select(NullPen),
            Rect(0, 0, 100, 100)));
        Assert.Equal(new Rgba8(255, 0, 0, 255), At(raster, 1, 1));
        Assert.Equal(new Rgba8(255, 255, 0, 255), At(raster, 5, 1));
    }

    [Fact]
    public void APaletteIndexColorTakesThePalettesEntry()
    {
        byte[] palette = new byte[4 + (16 * 4)];
        palette[1] = 3;
        palette[2] = 16;
        palette[4 + (5 * 4)] = 255;
        using Raster<Rgba8> raster = Render(Emf(
            Record(49, 1, palette),
            Record(48, 1),
            Brush(2, 0x01000005),
            Record(38, 3, 0, 4, 0, 0x01000005),
            Select(2),
            Select(3),
            Rect(20, 20, 100, 100)));
        Assert.Equal(new Rgba8(255, 0, 0, 255), At(raster, 60, 60));
        Assert.Equal(new Rgba8(255, 0, 0, 255), At(raster, 20, 60));
    }

    // ---- Clips and regions ----

    private static byte[] Region(int mode, params (int L, int T, int R, int B)[] rects) =>
        Record(75, 32 + (rects.Length * 16), mode, Values([32, 1, rects.Length, rects.Length * 16, 0, 0, 0, 0, .. rects.SelectMany(r => new object[] { r.L, r.T, r.R, r.B })]));

    [Fact]
    public void AClipRegionReachingVeryFarStillReplacesTheClip()
    {
        using Raster<Rgba8> raster = Render(Emf(
            Record(30, 0, 0, 10, 10),
            Region(5, (-134217728, -134217728, 134217727, 134217727)),
            Select(BlackPen),
            Brush(1, 0),
            Select(1),
            Rect(50, 50, 80, 80)));
        Assert.True(Dark(raster, 65, 65));
    }

    [Fact]
    public void AClipRegionReachingVeryFarStillClips()
    {
        using Raster<Rgba8> raster = Render(Emf(
            Region(1, (20, 20, 50, 2000000)),
            Brush(1, 0),
            Select(1),
            Rect(0, 0, 199, 199)));
        Assert.True(Dark(raster, 30, 100));
        Assert.False(Dark(raster, 100, 100));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void AnEmptyClipRegionHidesEverything(int mode)
    {
        using Raster<Rgba8> raster = Render(Emf(
            Record(30, 0, 0, 150, 150),
            Region(mode),
            Brush(1, 0),
            Select(1),
            Rect(20, 20, 100, 100)));
        Assert.Equal(0, Count(raster, p => p.G < 128));
    }

    [Fact]
    public void FrameRgnFramesEdgesThatFaceANarrowGap()
    {
        byte[] data = Values(32, 1, 2, 32, 0, 0, 200, 100, 0, 0, 100, 100, 102, 0, 200, 100);
        using Raster<Rgba8> raster = Render(Emf(
            Brush(1, 0),
            Record(72, 0, 0, 199, 199, data.Length, 1, 5, 5, data)));
        Assert.True(Dark(raster, 97, 50));
        Assert.True(Dark(raster, 104, 50));
        Assert.False(Dark(raster, 90, 50));
    }

    // ---- Path brackets ----

    [Fact]
    public void AShapeInAPathStartsAFigureOfItsOwn()
    {
        using Raster<Rgba8> raster = Render(Emf(
            BeginPath(),
            Move(20, 20),
            Line(60, 20),
            Rect(60, 20, 120, 120),
            EndPath(),
            Bounds(64)));
        Assert.False(Dark(raster, 40, 70));
        Assert.True(Dark(raster, 40, 20));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LineToInAPathStartsAtTheCurrentPosition(bool polyline)
    {
        byte[] shape = polyline ? Record(4, 0, 0, 199, 199, 2, 60, 20, 90, 30) : Rect(60, 20, 90, 40);
        using Raster<Rgba8> raster = Render(Emf(BeginPath(), Move(10, 100), shape, Line(110, 180), EndPath(), Bounds(64)));
        Assert.True(Dark(raster, 60, 140));
    }

    [Fact]
    public void StrokeAndFillPathClosesOpenFigures()
    {
        using Raster<Rgba8> raster = Render(Emf(
            Select(NullBrush),
            BeginPath(),
            Move(20, 20),
            Line(180, 20),
            Line(180, 180),
            EndPath(),
            Bounds(63)));
        Assert.True(Dark(raster, 100, 100));
    }

    [Fact]
    public void AliasedCurvesContinueTheFigureOfTheLinesBeforeThem()
    {
        using Raster<Rgba8> raster = Render(
            Emf(
                Record(35, 0.1f, 0f, 0f, 0.1f, 0f, 0f),
                Brush(1, 0),
                Select(1),
                BeginPath(),
                Move(105, 105),
                Line(1005, 105),
                Record(5, 0, 0, 199, 199, 3, 1005, 405, 1005, 705, 1005, 1005),
                Record(61),
                EndPath(),
                Bounds(62)),
            800);
        Assert.True(Dark(raster, 320, 120));
    }

    // ---- Text ----

    [Fact]
    public void SmallTextOutsBytesAreUnicodeCharacters()
    {
        using Raster<Rgba8> expected = Render(Emf(Font(-60, charSet: 204), Select(1), TextOutW(20, 20, "é")));
        using Raster<Rgba8> actual = Render(Emf(
            Font(-60, charSet: 204),
            Select(1),
            Record(108, 20, 20, 1, 0x300u, 1, 1f, 1f, new byte[] { 0xE9 })));
        Assert.True(Count(expected, p => p.G < 128) > 0);
        Same(expected, actual);
    }

    [Fact]
    public void TextInAPathJoinsThePath()
    {
        using Raster<Rgba8> raster = Render(Emf(
            Font(-150),
            Select(1),
            Record(18, 1),
            Record(38, 2, 0, 1, 0, 0x0000FFu),
            Select(2),
            BeginPath(),
            TextOutW(40, 20, "H"),
            EndPath(),
            Bounds(64)));
        Assert.Equal(0, Count(raster, p => p is { R: < 128, G: < 128, B: < 128 }));
        Assert.True(Count(raster, p => p is { R: > 128, G: < 128 }) > 100);
    }

    [Fact]
    public void ClippingToTextInAPathShowsWhatIsInsideTheGlyphs()
    {
        using Raster<Rgba8> raster = Render(Emf(
            Font(-150),
            Select(1),
            Record(18, 1),
            BeginPath(),
            TextOutW(40, 20, "H"),
            EndPath(),
            Record(67, 5),
            Brush(2, 0x0000FFu),
            Select(2),
            Rect(0, 0, 199, 199)));
        Assert.InRange(Count(raster, p => p is { R: > 128, G: < 128 }), 100, 15000);
    }

    [Fact]
    public void ACharacterOutsideTheBasicPlaneIsDrawnAsOneGlyph()
    {
        const int Smile = 0x1F600;
        ushort glyph = DejaVu.GetGlyph(Smile);
        Assert.NotEqual(0, glyph);
        using Raster<Rgba8> expected = Render(Emf(Font(-60, face: "DejaVu Sans"), Select(1), TextOut(20, 20, Values((uint)glyph).AsSpan(0, 2).ToArray(), 1, wide: true, 0x10)));
        using Raster<Rgba8> actual = Render(Emf(Font(-60, face: "DejaVu Sans"), Select(1), TextOutW(20, 20, char.ConvertFromUtf32(Smile))));
        Same(expected, actual);
    }

    [Fact]
    public void TheDxOfBothBytesOfADoubleByteCharacterAdvanceIt()
    {
        byte[] bytes = [0x93, 0xFA, 0x96, 0x7B];
        using Raster<Rgba8> expected = Render(Emf(Font(-40, charSet: 128), Select(1), TextOutW(20, 20, "日本", dx: [60, 60])));
        using Raster<Rgba8> actual = Render(Emf(Font(-40, charSet: 128), Select(1), TextOut(20, 20, bytes, 4, wide: false, dx: [30, 30, 30, 30])));
        Assert.True(Count(expected, p => p.G < 128) > 0);
        Same(expected, actual);
    }

    [Fact]
    public void TheSecondValueOfAPairedAdvanceMovesTheNextCharacterUp()
    {
        using Raster<Rgba8> raster = Render(Emf(Font(-40), Select(1), Record(18, 1), TextOutW(20, 100, "II", 0x2000, [40, 20, 40, 0])));
        (_, _, int first, _) = Ink(raster, 0, 58);
        (_, _, int second, _) = Ink(raster, 58, 200);
        Assert.InRange(first - second, 19, 21);
    }

    [Fact]
    public void AFontsWidthStretchesItsCharacters()
    {
        using Raster<Rgba8> normal = Render(Emf(Font(-80), Select(1), Record(18, 1), TextOutW(10, 20, "o")));
        using Raster<Rgba8> wide = Render(Emf(Font(-80, width: 90), Select(1), Record(18, 1), TextOutW(10, 20, "o")));
        (int l, int r, int t, int b) = Ink(normal);
        (int wl, int wr, int wt, int wb) = Ink(wide);
        Assert.InRange((wr - wl) / (float)(r - l), 1.6f, 2.4f);
        Assert.InRange((wb - wt) - (b - t), -1, 1);
    }
}
