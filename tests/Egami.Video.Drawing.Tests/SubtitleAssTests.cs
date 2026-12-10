using Egami.Drawing;
using Egami.Pixels;
using Egami.Video.Subtitles;
using Egami.Video.Subtitles.Rendering;

using Path = Egami.Drawing.Path;

namespace Egami.Video.Drawing.Tests;

/// <summary>Full ASS: the override tags libass draws beyond B1/B2's (animation, karaoke, clips, 3D turns, shears, drawings, blur).</summary>
public class SubtitleAssTests
{
    private const string NoBorder = "Default,DejaVu Sans,48,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,7,0,0,0,1";

    [Fact]
    public void DrawingsReadEveryCommand()
    {
        Path square = AssDrawing.Parse("m 0 0 l 100 0 100 50 0 50", 1, 1)!;
        Assert.Equal(new RectF(0, 0, 100, 50), square.Bounds);
        Path scaled = AssDrawing.Parse("m 0 0 l 100 0 100 50 0 50", 0.5f, 2)!;
        Assert.Equal(new RectF(0, 0, 50, 100), scaled.Bounds);
        Path curves = AssDrawing.Parse("m 0 0 b 10 -10 20 10 30 0 s 40 10 50 0 60 10 p 70 0 c n 100 100 l 110 110 120 100", 1, 1)!;
        Assert.False(curves.IsEmpty);
        Assert.Null(AssDrawing.Parse("garbage {}; m", 1, 1));
        Assert.Null(AssDrawing.Parse(string.Empty, 1, 1));
        Assert.NotNull(AssDrawing.Parse("m 1e999 -1e999 l 5 5 6 7 x 8 9", 1, 1));
    }

    [Fact]
    public void DrawingsStandAtTheirPosition()
    {
        // The drawing's own origin goes at the alignment box's corner: the gap from 0 to 50 stays.
        (int L, int T, int R, int B) ink = Ink(Draw("{\\pos(100,100)\\p1}m 50 30 l 400 30 400 400 50 400{\\p0}", 0.5));
        Assert.Equal((150, 130, 500, 500), ink);
    }

    [Fact]
    public void RectangleClipsCutAndInverseClipsKeepTheOutside()
    {
        (int L, int T, int R, int B) whole = Ink(Draw("{\\pos(100,100)\\p1}m 0 0 l 400 0 400 400 0 400", 0.5));
        (int L, int T, int R, int B) cut = Ink(Draw("{\\pos(100,100)\\clip(150,120,300,250)\\p1}m 0 0 l 400 0 400 400 0 400", 0.5));
        Assert.Equal((100, 100, 500, 500), whole);
        Assert.Equal((150, 120, 300, 250), cut);
        using Raster<Rgba8> inverse = Draw("{\\pos(100,100)\\iclip(150,120,300,250)\\p1}m 0 0 l 400 0 400 400 0 400", 0.5);
        Assert.Equal(0, inverse.Row(200)[200].R);
        Assert.Equal(255, inverse.Row(110)[110].R);
        using Raster<Rgba8> vector = Draw("{\\pos(100,100)\\clip(m 100 100 l 500 100 100 500)\\p1}m 0 0 l 400 0 400 400 0 400", 0.5);
        Assert.Equal(255, vector.Row(120)[120].R);
        Assert.Equal(0, vector.Row(480)[480].R);
    }

    [Fact]
    public void TurnsAndShearsMoveTheText()
    {
        (int L, int T, int R, int B) flat = Ink(Draw("{\\an5\\pos(960,540)}Turned text", 0.5));
        (int L, int T, int R, int B) turned = Ink(Draw("{\\an5\\pos(960,540)\\frz30}Turned text", 0.5));
        (int L, int T, int R, int B) sheared = Ink(Draw("{\\an5\\pos(960,540)\\fay0.2}Turned text", 0.5));
        (int L, int T, int R, int B) away = Ink(Draw("{\\an5\\pos(960,540)\\fry60}Turned text", 0.5));
        Assert.True(turned.B - turned.T > 2 * (flat.B - flat.T));
        Assert.True(sheared.B - sheared.T > (flat.B - flat.T) + (0.15 * (flat.R - flat.L)));
        Assert.True(away.R - away.L < 0.7 * (flat.R - flat.L));
    }

    [Trait("Category", "Timing")]
    [Fact]
    public void LongSyntheticBoldLinesLayOutQuickly()
    {
        // DejaVu Sans has no bold face here, so \b1 emboldens: per glyph, once per face, not as one outline boolean per line,
        // which took seconds for a few dozen glyphs (a fuzz hang).
        string words = string.Concat(Enumerable.Repeat("Bold docs go here ", 20));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        (int L, int T, int R, int B) bold = Ink(Draw("{\\an7\\pos(10,100)\\fs20\\q2\\b1}" + words, 0.5));
        (int L, int T, int R, int B) grown = Ink(Draw("{\\an7\\pos(10,100)\\q2\\b1\\t(\\fs40)}" + words, 0.5));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"{watch.Elapsed}");
        Assert.True(grown.B - grown.T > bold.B - bold.T);
        Assert.True(Coverage(Draw("{\\an7\\pos(10,100)\\fs20\\q2\\b1}" + words, 0.5)) > 1.1 * Coverage(Draw("{\\an7\\pos(10,100)\\fs20\\q2}" + words, 0.5)));
    }

    /// <summary>The sum of the red channel over a raster, which grows with how much is inked.</summary>
    private static long Coverage(Raster<Rgba8> raster)
    {
        long sum = 0;
        for (int y = 0; y < raster.Height; y++)
        {
            foreach (Rgba8 pixel in raster.Row(y))
            {
                sum += pixel.R;
            }
        }

        raster.Dispose();
        return sum;
    }

    [Fact]
    public void BlurSpreadsTheInk()
    {
        (int L, int T, int R, int B) sharp = Ink(Draw("{\\pos(100,100)\\p1}m 0 0 l 400 0 400 400 0 400", 0.5));
        (int L, int T, int R, int B) blurred = Ink(Draw("{\\pos(100,100)\\blur4\\p1}m 0 0 l 400 0 400 400 0 400", 0.5));
        (int L, int T, int R, int B) edge = Ink(Draw("{\\pos(100,100)\\be5\\p1}m 0 0 l 400 0 400 400 0 400", 0.5));
        Assert.True(blurred.L < sharp.L - 2 && blurred.R > sharp.R + 2);
        Assert.True(edge.L < sharp.L && edge.R > sharp.R);
    }

    [Fact]
    public void TransformsAnimate()
    {
        string text = "{\\an7\\pos(100,100)\\t(0,1000,\\fscx200\\1c&HFF0000&)}Grow";
        (int L, int T, int R, int B) start = Ink(Draw(text, 0));
        (int L, int T, int R, int B) middle = Ink(Draw(text, 0.5));
        (int L, int T, int R, int B) end = Ink(Draw(text, 1.5));
        Assert.True(middle.R - middle.L > start.R - start.L);
        Assert.True(end.R - end.L > 1.8 * (start.R - start.L));
        using Raster<Rgba8> blue = Draw(text, 1.5);
        Assert.True(Brightest(blue).B > 200 && Brightest(blue).R < 50);
    }

    [Fact]
    public void KaraokeColorsSyllablesAsTheyAreSung()
    {
        // Before its time a syllable is in the secondary color (red here), after it in the primary (white).
        string text = "{\\an7\\pos(100,100)\\k100}AAA{\\k100}BBB";
        using Raster<Rgba8> early = Draw(text, 0.5);
        using Raster<Rgba8> late = Draw(text, 1.5);
        (int L, int T, int R, int B) ink = Ink(Draw(text, 0.5));
        int right = ink.R - 10;
        Assert.True(Column(early, right, ink.T, ink.B).R > 200 && Column(early, right, ink.T, ink.B).G < 50);
        Assert.True(Column(late, right, ink.T, ink.B).G > 200);

        // \kf sweeps across the syllable: halfway through, its left is sung and its right is not.
        string sweep = "{\\an7\\pos(100,100)\\kf200}WWWWWWWW";
        using Raster<Rgba8> half = Draw(sweep, 1);
        (int L, int T, int R, int B) box = Ink(Draw(sweep, 1));
        Assert.True(Column(half, box.L + 20, box.T, box.B).G > 200);
        Assert.True(Column(half, box.R - 20, box.T, box.B).G < 50);
    }

    [Fact]
    public void KaraokeAfterAPlainKStartsWhenItEnds()
    {
        // \k50 lasts 500 ms, so the \kf100 after it sweeps from 500 to 1500 ms, as libass times it, not after the event's end.
        string text = "{\\an7\\pos(100,100)\\k50}AA{\\kf100}WWWWWWWW";
        (int L, int T, int R, int B) box = Ink(Draw(text, 1));
        using Raster<Rgba8> before = Draw(text, 0.3);
        using Raster<Rgba8> half = Draw(text, 1);
        int sung = box.L + ((box.R - box.L) * 2 / 5);
        Assert.True(Column(before, sung, box.T, box.B).G < 50);
        Assert.True(Column(half, sung, box.T, box.B).G > 200);
        Assert.True(Column(half, box.R - 20, box.T, box.B).G < 50);
    }

    [Fact]
    public void ResetsKeepTheEventsTagsBeforeThem()
    {
        // \r resets the look only: a clip, \org, \q and karaoke before it in the block still hold.
        (int L, int T, int R, int B) clipped = Ink(Draw("{\\an7\\pos(100,100)\\clip(0,0,300,1080)\\frz10\\r}Clipped text that is long", 0.5));
        Assert.True(clipped.R <= 300, $"{clipped}");
        (int L, int T, int R, int B) flat = Ink(Draw("{\\an7\\pos(100,100)\\clip(0,0,300,1080)\\frz10\\r}Clipped", 0.5));
        Assert.True(flat.B - flat.T < 70, $"{flat}");
        string sweep = "{\\an7\\pos(100,100)\\kf200\\r}WWWWWWWW";
        (int L, int T, int R, int B) box = Ink(Draw(sweep, 1));
        using Raster<Rgba8> half = Draw(sweep, 1);
        Assert.True(Column(half, box.L + 20, box.T, box.B).G > 200);
        Assert.True(Column(half, box.R - 20, box.T, box.B).G < 50);
    }

    [Trait("Category", "Timing")]
    [Fact]
    public void DrawingsBetweenItalicAndUprightTextAndHugeScalesDraw()
    {
        // A drawing in italic text before upright text (a fuzz crash), and scales of 1e26 %, drawn as 100 times and quickly (a fuzz hang).
        (int L, int T, int R, int B) mixed = Ink(Draw("{\\an7\\pos(100,100)\\i1}Slanted {\\p1}m 0 0 l 50 0 50 50{\\p0}{\\i0} upright", 0.5));
        Assert.True(mixed.R > mixed.L);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        (int L, int T, int R, int B) huge = Ink(Draw("{\\an7\\pos(10,10)\\fscx1e26\\fscy1e26}Huge", 0.5));
        Assert.True(huge.R > huge.L);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"{watch.Elapsed}");
    }

    [Trait("Category", "Timing")]
    [Fact]
    public void NestedTransformsLoadQuickly()
    {
        // A \t inside a \t animates nothing and is skipped, not read level by level, which overflowed the stack.
        const int Levels = 100_000;
        string text = "{" + string.Concat(Enumerable.Repeat("\\t(", Levels)) + "\\fs80" + new string(')', Levels) + "}Nested";
        var watch = System.Diagnostics.Stopwatch.StartNew();
        (int L, int T, int R, int B) ink = Ink(Draw(text, 0.5));
        Assert.True(ink.R > ink.L);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"{watch.Elapsed}");
    }

    [Fact]
    public void ResetsReturnToTheStyle()
    {
        using Raster<Rgba8> raster = Draw("{\\an7\\pos(100,100)\\1c&HFF0000&\\fscx200}Blue{\\r}White", 0.5);
        (int L, int T, int R, int B) ink = Ink(Draw("{\\an7\\pos(100,100)\\1c&HFF0000&\\fscx200}Blue{\\r}White", 0.5));
        Assert.True(Column(raster, ink.L + 10, ink.T, ink.B).B > 200 && Column(raster, ink.L + 10, ink.T, ink.B).G < 50);
        Assert.True(Column(raster, ink.R - 5, ink.T, ink.B).G > 200);
    }

    [Fact]
    public void FullAssTagsAreNotReportedAsMissing()
    {
        var warnings = new List<MediaWarning>();
        SubtitleDocument document = SubtitleRendererTests.Ass(
            "Dialogue: 0,0:00:01.00,0:00:03.00,Default,,0,0,0,,{\\t(\\frz10)\\kf10\\clip(0,0,5,5)\\org(1,1)\\fax1\\be1\\q2\\p1}m 0 0 l 1 1{\\p0}{\\r}x",
            NoBorder);
        using var renderer = new SubtitleRenderer(document, SubtitleRendererTests.Options, MediaContext.Default with { Warnings = warnings.Add });
        Assert.Empty(warnings);
    }

    [Fact]
    public void HostileTagsDoNotThrow()
    {
        string[] texts =
        [
            "{\\frx90\\fry90}Edge on", "{\\frx180\\fry-720\\org(-99999,99999)}Behind", "{\\fax1e30\\fay-1e30}Shear",
            "{\\blur1e9\\be1e9}Blur", "{\\clip(1e30,-1e30,nan,5)}Clip", "{\\clip(9999,m 0 0 l 1e38 1e38)}Vector",
            "{\\p99}m 0 0 l 1 1 1 0", "{\\p1}m", "{\\t(5,1,-3,\\fs1e9)}Tiny", "{\\kf-5}{\\k1e12}Karaoke", "{\\fscx0}Flat",
            "{\\fscy-50\\fsp1e9}Odd", "{\\pbo1e9\\p1}m 0 0 l 10 0 10 10",
        ];
        foreach (string text in texts)
        {
            using Raster<Rgba8> raster = Draw(text, 0.5);
        }
    }

    private static Raster<Rgba8> Draw(string text, double seconds)
    {
        SubtitleDocument document = SubtitleRendererTests.Ass($"Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,,{text}", NoBorder);
        using var renderer = new SubtitleRenderer(document, SubtitleRendererTests.Options);
        Raster<Rgba8> raster = Raster.Create(1920, 1080, new Rgba8(0, 0, 0, 255));
        renderer.Draw(raster, MediaTime.FromSeconds(seconds));
        return raster;
    }

    /// <summary>The box of what is drawn on a black raster: pixels with a channel above 24, as the gates measure.</summary>
    private static (int L, int T, int R, int B) Ink(Raster<Rgba8> raster)
    {
        int l = int.MaxValue, t = int.MaxValue, r = -1, b = -1;
        for (int y = 0; y < raster.Height; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                if (Math.Max(row[x].R, Math.Max(row[x].G, row[x].B)) > 24)
                {
                    l = Math.Min(l, x);
                    t = Math.Min(t, y);
                    r = Math.Max(r, x + 1);
                    b = Math.Max(b, y + 1);
                }
            }
        }

        raster.Dispose();
        return (l, t, r, b);
    }

    private static Rgba8 Brightest(Raster<Rgba8> raster)
    {
        Rgba8 best = default;
        for (int y = 0; y < raster.Height; y++)
        {
            foreach (Rgba8 p in raster.Row(y))
            {
                if (p.R + p.G + p.B > best.R + best.G + best.B)
                {
                    best = p;
                }
            }
        }

        return best;
    }

    /// <summary>The brightest pixel of a column between two rows.</summary>
    private static Rgba8 Column(Raster<Rgba8> raster, int x, int top, int bottom)
    {
        Rgba8 best = default;
        for (int y = top; y < bottom; y++)
        {
            Rgba8 p = raster.Row(y)[x];
            if (p.R + p.G + p.B > best.R + best.G + best.B)
            {
                best = p;
            }
        }

        return best;
    }
}
