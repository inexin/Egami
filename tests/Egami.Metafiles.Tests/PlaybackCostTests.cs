using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.GdiPlus;
using Egami.Pixels;

using static Egami.Metafiles.Tests.MetafileBytes;

using Path = Egami.Drawing.Path;

namespace Egami.Metafiles.Tests;

/// <summary>
/// EMF+ brushes under text lie where they lie under shapes, curves stay round when scaled, and path operations that would take
/// too long are not run.
/// </summary>
public class PlaybackCostTests
{
    private const uint Version = 0xDBC01002, Black = 0xFF000000, Red = 0xFFFF0000, Blue = 0xFF0000FF;
    private const int Inline = 0x8000, Compressed = 0x4000;

    private static (Raster<Rgba8> Raster, List<string> Warnings) Draw(params byte[][] records)
    {
        List<string> warnings = [];
        FontCollection fonts = new();
        fonts.Add(EmfImageTextTests.Noto);
        MetafileRenderOptions options = new()
        {
            Width = 200,
            Height = 200,
            Antialias = false,
            Fonts = fonts,
            Background = new RgbaF32(1, 1, 1, 1),
            Context = EgamiContext.Default with { Diagnostics = d => warnings.Add(d.Message) },
        };
        using MemoryStream stream = new(EmfPlus(records));
        return (Metafile.Load(stream).Rasterize<Rgba8>(options), warnings);
    }

    private static byte[] Points(IEnumerable<(int X, int Y)> points) =>
        [.. points.SelectMany(p => BitConverter.GetBytes((short)p.X).Concat(BitConverter.GetBytes((short)p.Y)))];

    /// <summary>An EMF+ path: compressed points and their types, padded.</summary>
    private static byte[] PathData(IReadOnlyList<(int X, int Y)> points, Func<int, byte> type)
    {
        byte[] types = [.. Enumerable.Range(0, points.Count).Select(type)];
        return Values(Version, points.Count, Compressed, Points(points), types, new byte[(4 - (types.Length % 4)) % 4]);
    }

    /// <summary>Squares of 100 units lying over one another: every edge crosses many others.</summary>
    private static byte[] Squares(int count)
    {
        Random random = new(3);
        List<(int, int)> points = [];
        for (int i = 0; i < count; i++)
        {
            int x = random.Next(100), y = random.Next(100);
            points.AddRange([(x, y), (x + 100, y + 7), (x + 103, y + 100), (x, y + 100)]);
        }

        return PathData(points, i => (byte)(i % 4 == 0 ? 0 : i % 4 == 3 ? 0x81 : 1));
    }

    private static byte[] Gradient(int id) => Object(1, id, 4, 0, 0, 0f, 0f, 100f, 100f, Red, Blue, 0, 0);

    [Theory]
    [InlineData(0, 2f)]
    [InlineData(0, 1f)]
    [InlineData(2, 1f)]
    public void AGradientUnderTextLiesWhereItLiesUnderAShape(int formatFlags, float scale)
    {
        // Text on the right of a page with a red to blue gradient across it, and under it a rectangle filled with the same.
        float em = 30 / scale, x = 70 / scale;
        bool vertical = (formatFlags & 2) != 0;
        (Raster<Rgba8> raster, List<string> warnings) = Draw(
            Plus(0x402E, 0, scale, scale),
            Object(6, 1, em, 2, 0, 0, 9, Encoding.Unicode.GetBytes("Noto Sans"), new byte[2]),
            Object(7, 2, 0x1000 | formatFlags, 0, 0, 0, 0, 0, 0f, 0, 0f, 0f, 1f, 0, 0, 0),
            Gradient(0),
            Plus(0x401C, 1, 0, 2, 4, x, 0f, vertical ? 60 / scale : 100 / scale, vertical ? 120 / scale : 60 / scale, Encoding.Unicode.GetBytes("HHHH")),
            Plus(0x400A, 0, 0, 1, 0f, 160 / scale, 200 / scale, 20 / scale));
        using (raster)
        {
            int checkedPixels = 0;
            for (int y = 0; y < 150; y++)
            {
                for (int px = 0; px < 200; px++)
                {
                    Rgba8 text = raster.Row(y)[px], rect = raster.Row(170)[px];
                    // Only pixels the text covers whole: an edge pixel is mixed with the white behind it.
                    if (text.G == 0)
                    {
                        checkedPixels++;
                        Assert.True(Math.Abs(text.R - rect.R) <= 12, $"{px},{y}: {text.R},{text.B} against {rect.R},{rect.B}");
                        Assert.InRange(Math.Abs(text.B - rect.B), 0, 12);
                    }
                }
            }

            Assert.True(checkedPixels > 50, $"{checkedPixels} {string.Join("; ", warnings)}");
        }
    }

    [Theory]
    [InlineData(0.7f, 10)]
    [InlineData(0.7f, 45)]
    [InlineData(3f, 10)]
    [InlineData(3f, 45)]
    [InlineData(3.7f, 10)]
    [InlineData(3.7f, 33)]
    [InlineData(7f, 33)]
    [InlineData(11f, 10)]
    public void AHatchUnderScaledTextHasTheSamePixelsAsUnderAShape(float scale, int angle)
    {
        // A diagonal cross hatch, red on blue: under turned and scaled text, and under a rectangle over the whole page.
        byte[] hatch = Object(1, 0, 1, 5, Red, Blue);
        (Raster<Rgba8> text, _) = Draw(
            Plus(0x402E, 0, scale, scale),
            Plus(0x402F, 0, (float)angle),
            Object(6, 1, 60 / scale, 2, 0, 0, 9, Encoding.Unicode.GetBytes("Noto Sans"), new byte[2]),
            hatch,
            Plus(0x401C, 1, 0, 0xFF, 4, 5 / scale, 20 / scale, 190 / scale, 120 / scale, Encoding.Unicode.GetBytes("HHHH")));
        (Raster<Rgba8> shape, _) = Draw(
            Plus(0x402E, 0, scale, scale),
            hatch,
            Plus(0x400A, 0, 0, 1, -400 / scale, -400 / scale, 1000 / scale, 1000 / scale));
        using (text)
        using (shape)
        {
            int checkedPixels = 0, unlike = 0;
            for (int y = 0; y < 200; y++)
            {
                for (int x = 0; x < 200; x++)
                {
                    Rgba8 pixel = text.Row(y)[x];
                    if (pixel.G == 0)
                    {
                        checkedPixels++;
                        unlike += pixel.Equals(shape.Row(y)[x]) ? 0 : 1;
                    }
                }
            }

            Assert.True(checkedPixels > 500, $"{checkedPixels}");
            Assert.Equal(0, unlike);
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ACostlyPathIsNotCombinedWithNoClip(int mode)
    {
        (Raster<Rgba8> raster, List<string> warnings) = Draw(
            Object(3, 1, Squares(300)[4..]),
            Plus(0x4033, (mode << 8) | 1));
        raster.Dispose();
        Assert.Contains(warnings, w => w.Contains("cross too often", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ACostlyClipIsNotCombinedWithTheInfiniteRegion(int mode)
    {
        // The path replaces the clip, which takes no operation; then the clip is combined with an infinite region.
        (Raster<Rgba8> raster, List<string> warnings) = Draw(
            Object(3, 1, Squares(300)[4..]),
            Plus(0x4033, 1),
            Object(4, 2, 0, 0x10000003),
            Plus(0x4034, (mode << 8) | 2));
        raster.Dispose();
        Assert.Contains(warnings, w => w.Contains("cross too often", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ACostlyPathIsNotCombinedWithTheInfiniteRegion(int mode)
    {
        byte[] path = Squares(300);
        (Raster<Rgba8> raster, List<string> warnings) = Draw(
            Object(4, 1, 2, mode, 0x10000003, 0x10000001, path.Length, path),
            Plus(0x4013, Inline | 1, Red));
        raster.Dispose();
        Assert.Contains(warnings, w => w.Contains("region", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("reset")]
    [InlineData("restore")]
    [InlineData("offset")]
    public void AClipKeptBesideTheOthersIsResetRestoredAndMovedWithThem(string then)
    {
        // A clip of the whole picture, then one too costly to combine with it, in its top-left quarter.
        byte[] path = Squares(300);
        byte[][] after = then switch
        {
            "reset" => [Plus(0x4031, 0)],
            "restore" => [Plus(0x4026, 0, 7)],
            _ => [Plus(0x4035, 0, 100f, 100f)],
        };
        (Raster<Rgba8> raster, List<string> warnings) = Draw(
        [
            Plus(0x4032, 0, 0f, 0f, 200f, 200f),
            Plus(0x4025, 0, 7),
            Plus(0x402E, 0, 0.25f, 0.25f),
            Object(3, 1, path[4..]),
            Plus(0x4033, (1 << 8) | 1),
            Plus(0x402B, 0),
            .. after,
            Plus(0x400A, 0x8000, Red, 1, 0f, 0f, 200f, 200f),
        ]);
        using Raster<Rgba8> drawn = raster;
        Assert.Contains(warnings, w => w.Contains("cross too often", StringComparison.Ordinal));
        int Painted(int from) => Enumerable.Range(from, 50).Sum(y => drawn.Row(y)[from..(from + 50)].ToArray().Count(p => p.G < 128));
        if (then == "offset")
        {
            Assert.Equal(0, Painted(0));
            Assert.InRange(Painted(100), 100, 2500);
        }
        else
        {
            Assert.Equal(2500, Painted(100));
        }
    }

    [Fact]
    public void TheClipsOfOnePlaybackShareABudgetThatKeepsSimpleOnes()
    {
        PathBuilder circles = new(), other = new();
        for (int i = 0; i < 15; i++)
        {
            circles.AddOval(new RectF(i * 2, 0, 100, 100));
        }

        Path costly = circles.ToPath(), rect = Path.Rect(new RectF(0, 0, 50, 50));
        GdiPlusWorkBudget budget = new() { Left = 1000 };
        Assert.True(PathOverlaps.Affords(budget, rect, costly)); // what is left when it starts is enough to run it
        Assert.True(budget.Left <= 0);
        Assert.False(PathOverlaps.Affords(budget, rect, costly));
        Assert.True(PathOverlaps.Affords(budget, rect, rect));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void ClipsPastThePlaybacksBudgetAreNotCombined()
    {
        // Each combination is within what one may take; all of them together are not.
        PathBuilder circles = new();
        for (int i = 0; i < 15; i++)
        {
            circles.AddOval(new RectF(i * 2, 0, 100, 100));
        }

        (Vector2[] points, byte[] types) = GdiPlusData.ToPointsAndTypes(circles.ToPath());
        byte[] path = PathData([.. points.Select(p => ((int)MathF.Round(p.X), (int)MathF.Round(p.Y)))], i => types[i]);
        byte[][] pair = [Plus(0x4031, 0), Plus(0x4033, (4 << 8) | 1)];
        (Raster<Rgba8> raster, List<string> warnings) = Draw([Object(3, 1, path[4..]), .. Enumerable.Repeat(pair, 600).SelectMany(p => p)]);
        raster.Dispose();
        Assert.Contains(warnings, w => w.Contains("cross too often", StringComparison.Ordinal));
    }

    [Fact]
    public void ResolvingAnOutlineForAFrameIsChargedToTheClipsBudget()
    {
        PathBuilder circles = new();
        for (int i = 0; i < 15; i++)
        {
            circles.AddOval(new RectF(i * 2, 0, 100, 100));
        }

        Path costly = circles.ToPath();
        GdiPlusWorkBudget budget = new() { Left = 1000 };
        Assert.NotNull(PathOverlaps.Resolve(costly, 0.01f, out _, budget));
        Assert.True(budget.Left <= 0);
        Assert.Null(PathOverlaps.Resolve(costly, 0.01f, out _, budget));
        Assert.NotNull(PathOverlaps.Resolve(Path.Rect(new RectF(0, 0, 50, 50)), 0.01f, out _, budget));
    }

    /// <summary>A pen of two strips, 12 wide: the middle third of its width stays empty.</summary>
    private static byte[] Compound(int id) =>
        Object(2, id, 0, 0x400, 0, 12f, 4, 0f, 0.3f, 0.7f, 1f, Version, 0, Black);

    [Fact]
    public void ACompoundPenAlongAPathThatCrossesItselfOverAndOverIsDrawnWhole()
    {
        (int, int)[] zigzag = [.. Enumerable.Range(0, 60).Select(i => (i % 2 == 0 ? i * 2 : 120 - (i * 2), i % 2 == 0 ? 20 : 180))];
        (Raster<Rgba8> raster, List<string> warnings) = Draw(
            Object(3, 1, PathData(zigzag, i => (byte)(i == 0 ? 0 : 1))[4..]),
            Compound(2),
            Plus(0x4015, 1, 2));
        raster.Dispose();
        Assert.Contains(warnings, w => w.Contains("one line", StringComparison.Ordinal));
    }

    [Fact]
    public void ACompoundPenAlongAScaledCircleKeepsItsStrips()
    {
        // A circle of radius 40 drawn twice as large: the strips are 7 pixels wide with 10 between them.
        (Raster<Rgba8> raster, List<string> warnings) = Draw(
            Plus(0x402E, 0, 2f, 2f),
            Compound(1),
            Plus(0x400F, Compressed | 1, Points([(10, 10), (80, 80)])));
        using (raster)
        {
            Assert.Empty(warnings);
            Assert.True(raster.Row(100)[100 - 80].G > 128);
            Assert.True(raster.Row(100)[100 - 80 + 8].G < 128);
            Assert.True(raster.Row(100)[100 - 80 - 8].G < 128);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStrokeUnderAScaleFollowsItsCurve(bool compound)
    {
        // A circle of radius 2 drawn 45 times as large: a ring of radius 90 around (100, 100).
        const float scale = 45;
        byte[] pen = compound
            ? Object(2, 1, 0, 0x400, 0, 4 / scale, 4, 0f, 0.4f, 0.6f, 1f, Version, 0, Black)
            : Object(2, 1, 0, 0, 0, 3 / scale, Version, 0, Black);
        (Raster<Rgba8> raster, _) = Draw(
            Plus(0x402D, 0, 100f, 100f),
            Plus(0x402E, 0, scale, scale),
            pen,
            Plus(0x400F, 1, -2f, -2f, 4f, 4f));
        using (raster)
        {
            for (int i = 0; i < 64; i++)
            {
                Vector2 way = new(MathF.Cos(i * MathF.Tau / 64), MathF.Sin(i * MathF.Tau / 64));
                Assert.True(
                    Enumerable.Range(-3, 7).Any(d => raster.Row((int)(100 + (way.Y * (90 + d))))[(int)(100 + (way.X * (90 + d)))].G < 128),
                    $"no ink at {i} of 64 around the circle");
            }
        }
    }
}
