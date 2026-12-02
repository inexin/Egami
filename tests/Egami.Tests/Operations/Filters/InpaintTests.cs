using Egami.Operations;
using Egami.Pixels;

using static Egami.Tests.Operations.Filters.FilterAssert;

namespace Egami.Tests.Operations.Filters;

/// <summary>Hub item 2.5.9 stage A: inpainting by Telea's fast marching method.</summary>
public class InpaintTests
{
    [Fact]
    public void AnEmptyMaskChangesNoByte()
    {
        using Raster<Rgba8> source = Translucent(60, 40, 1);
        using Raster<Gray8> mask = Raster.Create<Gray8>(60, 40);
        using Raster<Rgba8> result = source.Derive(o => o.Inpaint(new Mask(mask)), Ct);
        Same(source, result);
    }

    [Fact]
    public void PixelsOutsideTheMaskNeverChange()
    {
        using Raster<Rgba8> source = Translucent(90, 70, 2);
        using Raster<Gray8> mask = Scratches(90, 70, 3);
        using Raster<Rgba8> result = source.Derive(o => o.Inpaint(new Mask(mask), new InpaintOptions { Radius = 4 }), Ct);
        int changed = 0;
        for (int y = 0; y < 70; y++)
        {
            for (int x = 0; x < 90; x++)
            {
                if (mask.Row(y)[x].L == 0)
                {
                    Assert.Equal(source.Row(y)[x], result.Row(y)[x]);
                }
                else if (source.Row(y)[x] != result.Row(y)[x])
                {
                    changed++;
                }
            }
        }

        Assert.True(changed > 100, $"only {changed} hole pixels changed");
    }

    [Fact]
    public void AStraightEdgeCarriesOnThroughAThinHole()
    {
        // Black left of x = 50, white right of it; a 3-pixel band across the edge is filled from above and below.
        using Raster<Gray8> image = Raster.Create<Gray8>(100, 60);
        for (int y = 0; y < 60; y++)
        {
            image.Row(y)[50..].Fill(new Gray8(255));
        }

        using Raster<Gray8> mask = Raster.Create<Gray8>(100, 60);
        for (int y = 29; y < 32; y++)
        {
            mask.Row(y)[10..90].Fill(new Gray8(255));
        }

        using Raster<Gray8> result = image.Derive(o => o.Inpaint(new Mask(mask)), Ct);
        for (int y = 29; y < 32; y++)
        {
            Span<Gray8> row = result.Row(y);
            for (int x = 10; x < 48; x++)
            {
                Assert.True(row[x].L <= 8, $"({x}, {y}) is {row[x].L}");
            }

            for (int x = 52; x < 90; x++)
            {
                Assert.True(row[x].L >= 247, $"({x}, {y}) is {row[x].L}");
            }
        }
    }

    [Fact]
    public void ADiagonalEdgeCarriesOnThroughAThinHole()
    {
        // The edge x = y + 20 crosses a vertical 3-pixel band. The fast method softens an edge crossing a hole at a slant, so
        // only pixels more than 2 columns from it must match; each row must still rise from black to white, within 16 levels,
        // and the band as a whole stays close.
        using Raster<Gray8> image = Raster.Create<Gray8>(100, 80);
        for (int y = 0; y < 80; y++)
        {
            for (int x = 0; x < 100; x++)
            {
                image.Row(y)[x] = new Gray8(x > y + 20 ? (byte)255 : (byte)0);
            }
        }

        using Raster<Gray8> mask = Raster.Create<Gray8>(100, 80);
        for (int y = 10; y < 70; y++)
        {
            mask.Row(y)[49..52].Fill(new Gray8(255));
        }

        using Raster<Gray8> result = image.Derive(o => o.Inpaint(new Mask(mask)), Ct);
        long error = 0;
        for (int y = 10; y < 70; y++)
        {
            for (int x = 49; x < 52; x++)
            {
                int expected = image.Row(y)[x].L, actual = result.Row(y)[x].L;
                error += Math.Abs(expected - actual);
                if (Math.Abs(x - (y + 20)) > 2)
                {
                    Assert.True(Math.Abs(expected - actual) <= 24, $"({x}, {y}): expected {expected}, got {actual}");
                }

                Assert.True(result.Row(y)[x - 1].L <= actual + 16, $"({x}, {y}) falls from {result.Row(y)[x - 1].L} to {actual}");
            }
        }

        Assert.True(error < 8 * 180, $"mean error {error / 180.0:F1} levels");
    }

    [Fact]
    public void AHoleAtTheBorderFillsFromInside()
    {
        using Raster<Rgba8> image = Ramp(64, 48);
        using Raster<Gray8> mask = Raster.Create<Gray8>(64, 48);
        for (int y = 0; y < 6; y++)
        {
            mask.Row(y)[..10].Fill(new Gray8(255));
        }

        using Raster<Rgba8> result = image.Derive(o => o.Inpaint(new Mask(mask)), Ct);
        for (int y = 0; y < 6; y++)
        {
            for (int x = 0; x < 10; x++)
            {
                Rgba8 e = image.Row(y)[x], a = result.Row(y)[x];
                Assert.True(Math.Abs(e.R - a.R) <= 30 && Math.Abs(e.G - a.G) <= 30 && a.A == 255, $"({x}, {y}): {e} against {a}");
            }
        }
    }

    [Fact]
    public void AMaskLargerThanThePictureOrOffsetOffItIsClipped()
    {
        using Raster<Rgba8> image = Ramp(40, 30);
        using Raster<Gray8> big = Raster.Create<Gray8>(100, 100);
        for (int y = 0; y < 100; y++)
        {
            big.Row(y)[54..57].Fill(new Gray8(255));
        }

        // Offset (−40, −20): the band lands on columns 14 to 16 of the picture.
        using Raster<Gray8> small = Raster.Create<Gray8>(40, 30);
        for (int y = 0; y < 30; y++)
        {
            small.Row(y)[14..17].Fill(new Gray8(255));
        }

        using Raster<Rgba8> offset = image.Derive(o => o.Inpaint(new Mask(big, new Point(-40, -20))), Ct);
        using Raster<Rgba8> placed = image.Derive(o => o.Inpaint(new Mask(small)), Ct);
        Same(placed, offset);
        Assert.NotEqual(image.Row(5)[15], offset.Row(5)[15]);

        using Raster<Rgba8> away = image.Derive(o => o.Inpaint(new Mask(big, new Point(500, -300))), Ct);
        Same(image, away);
    }

    [Fact]
    public void AMaskOverTheWholePictureChangesNothing()
    {
        using Raster<Rgba8> image = Translucent(30, 20, 4);
        using Raster<Gray8> mask = Raster.Create<Gray8>(30, 20, new Gray8(255));
        using Raster<Rgba8> result = image.Derive(o => o.Inpaint(new Mask(mask), new InpaintOptions { Grow = 3 }), Ct);
        Same(image, result);
    }

    [Fact]
    public void AnInvertedMaskFillsWhatItLeavesUncovered()
    {
        using Raster<Rgba8> image = Translucent(50, 40, 5);
        using Raster<Gray8> mask = Scratches(50, 40, 6);
        using Raster<Gray8> flipped = mask.Derive(o => o.Invert(), Ct);
        using Raster<Rgba8> inverted = image.Derive(o => o.Inpaint(new Mask(flipped, Inverted: true)), Ct);
        using Raster<Rgba8> plain = image.Derive(o => o.Inpaint(new Mask(mask)), Ct);
        Same(plain, inverted);
    }

    [Fact]
    public void ASoftMaskMixesTheFillWithTheOriginal()
    {
        using Raster<Rgba8> image = Ramp(60, 40);
        using Raster<Gray8> full = Raster.Create<Gray8>(60, 40);
        using Raster<Gray8> half = Raster.Create<Gray8>(60, 40);
        for (int y = 15; y < 25; y++)
        {
            full.Row(y)[20..40].Fill(new Gray8(255));
            half.Row(y)[20..40].Fill(new Gray8(102));
        }

        using Raster<Rgba8> filled = image.Derive(o => o.Inpaint(new Mask(full)), Ct);
        using Raster<Rgba8> mixed = image.Derive(o => o.Inpaint(new Mask(half)), Ct);
        for (int y = 15; y < 25; y++)
        {
            for (int x = 20; x < 40; x++)
            {
                Rgba8 o = image.Row(y)[x], f = filled.Row(y)[x], m = mixed.Row(y)[x];
                Assert.InRange(m.R, (int)Math.Floor(o.R + ((f.R - o.R) * 0.4)) - 1, (int)Math.Ceiling(o.R + ((f.R - o.R) * 0.4)) + 1);
                Assert.InRange(m.G, (int)Math.Floor(o.G + ((f.G - o.G) * 0.4)) - 1, (int)Math.Ceiling(o.G + ((f.G - o.G) * 0.4)) + 1);
            }
        }
    }

    [Fact]
    public void TransparentSurroundingsDoNotBleedTheirColor()
    {
        // Left: transparent red; right: opaque blue. The fill's visible color comes from the blue alone.
        using Raster<Rgba8> image = Raster.Create<Rgba8>(60, 30);
        for (int y = 0; y < 30; y++)
        {
            image.Row(y)[..30].Fill(new Rgba8(255, 0, 0, 0));
            image.Row(y)[30..].Fill(new Rgba8(0, 0, 255, 255));
        }

        using Raster<Gray8> mask = Raster.Create<Gray8>(60, 30);
        for (int y = 10; y < 20; y++)
        {
            mask.Row(y)[25..35].Fill(new Gray8(255));
        }

        using Raster<Rgba8> result = image.Derive(o => o.Inpaint(new Mask(mask)), Ct);
        for (int y = 10; y < 20; y++)
        {
            for (int x = 25; x < 35; x++)
            {
                Rgba8 p = result.Row(y)[x];
                Assert.True(p.A < 40 || (p.R <= 2 && p.B >= 250), $"({x}, {y}) is {p}");
            }
        }
    }

    [Fact]
    public void GrowWidensTheHoleByADisc()
    {
        using Raster<Rgba8> image = Translucent(40, 40, 7);
        using Raster<Gray8> mask = Raster.Create<Gray8>(40, 40);
        mask.Row(20)[20] = new Gray8(255);
        using Raster<Rgba8> result = image.Derive(o => o.Inpaint(new Mask(mask), new InpaintOptions { Grow = 3 }), Ct);
        for (int y = 0; y < 40; y++)
        {
            for (int x = 0; x < 40; x++)
            {
                int dx = x - 20, dy = y - 20;
                if ((dx * dx) + (dy * dy) > 9)
                {
                    Assert.Equal(image.Row(y)[x], result.Row(y)[x]);
                }
            }
        }

        Assert.NotEqual(image.Row(23)[20], result.Row(23)[20]);
        Assert.NotEqual(image.Row(20)[17], result.Row(20)[17]);
    }

    [Fact]
    public void FloatMasksMakeAHoleOfAnyCoverageAboveZero()
    {
        using Raster<Rgba8> image = Translucent(30, 30, 8);
        using Raster<GrayF32> mask = Raster.Create<GrayF32>(30, 30);
        mask.Row(10)[10] = new GrayF32(0.0001f);
        using Raster<Gray8> bytes = Raster.Create<Gray8>(30, 30);
        bytes.Row(10)[10] = new Gray8(1);
        using Raster<Rgba8> fromFloat = image.Derive(o => o.Inpaint(new Mask(mask)), Ct);
        using Raster<Rgba8> fromBytes = image.Derive(o => o.Inpaint(new Mask(bytes)), Ct);
        Same(fromBytes, fromFloat);
    }

    [Fact]
    public void EachFrameIsFilledOnItsOwn()
    {
        using Raster<Rgba8> animation = Translucent(40, 30, 9);
        using Raster<Rgba8> second = Ramp(40, 30);
        animation.Frames.Add(animation.Frames[0]);
        for (int y = 0; y < 30; y++)
        {
            second.Row(y).CopyTo(animation.Frames[1].Row(y));
        }

        using Raster<Gray8> mask = Scratches(40, 30, 10);
        using Raster<Rgba8> first = animation.CopyFrame(0);
        using Raster<Rgba8> result = animation.Derive(o => o.Inpaint(new Mask(mask)), Ct);
        using Raster<Rgba8> firstAlone = first.Derive(o => o.Inpaint(new Mask(mask)), Ct);
        using Raster<Rgba8> secondAlone = second.Derive(o => o.Inpaint(new Mask(mask)), Ct);
        using Raster<Rgba8> r0 = result.CopyFrame(0);
        using Raster<Rgba8> r1 = result.CopyFrame(1);
        Same(firstAlone, r0);
        Same(secondAlone, r1);
    }

    [Fact]
    public void MaskingWithItselfReadsACopy()
    {
        // The picture is its own mask (alpha): the hole is every pixel with alpha above 0, which is filled from the transparent rest.
        using Raster<Rgba8> image = Raster.Create<Rgba8>(30, 20);
        for (int y = 5; y < 10; y++)
        {
            image.Row(y)[5..10].Fill(new Rgba8(200, 100, 50, 255));
        }

        using Raster<Rgba8> copy = image.Derive(_ => { }, Ct);
        using Raster<Rgba8> expected = image.Derive(o => o.Inpaint(new Mask(copy)), Ct);
        image.Apply(o => o.Inpaint(new Mask(image)), Ct);
        Same(expected, image);
    }

    [Fact]
    public void TheSameOnOneThreadAsOnAll()
    {
        using Raster<Rgba8> duck = Load("duck");
        using Raster<Gray8> mask = Scratches(duck.Width, duck.Height, 11);
        SameOnOneThread("duck", o => o.Inpaint(new Mask(mask), new InpaintOptions { Radius = 6, Grow = 1 }));
    }

    [Fact]
    public void InsideAScopeTheWholeImageIsFilledAndTheAreaKept()
    {
        using Raster<Gray8> mask = Scratches(90, 70, 12);
        Assert.Null(RasterOps.Reach(o => o.Inpaint(new Mask(mask))));
        SameInsideArea("duck", new Rect(10, 5, 40, 30), o => o.Inpaint(new Mask(mask, new Point(5, 5))));
    }

    [Fact]
    public void OptionsOutOfRangeThrow()
    {
        using Raster<Gray8> mask = Raster.Create<Gray8>(4, 4);
        RasterOps ops = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => ops.Inpaint(new Mask(mask), new InpaintOptions { Radius = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ops.Inpaint(new Mask(mask), new InpaintOptions { Radius = 51 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ops.Inpaint(new Mask(mask), new InpaintOptions { Grow = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ops.Inpaint(new Mask(mask), new InpaintOptions { Grow = 101 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ops.Inpaint(new Mask(mask), new InpaintOptions { Method = (InpaintMethod)7 }));
        Assert.Throws<ArgumentException>(() => ops.Inpaint(default));
    }

    /// <summary>Random colors and alphas.</summary>
    internal static Raster<Rgba8> Translucent(int width, int height, int seed)
    {
        Random random = new(seed);
        Raster<Rgba8> raster = Raster.Create<Rgba8>(width, height);
        for (int y = 0; y < height; y++)
        {
            foreach (ref Rgba8 p in raster.Row(y))
            {
                p = new Rgba8((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
            }
        }

        return raster;
    }

    /// <summary>A smooth opaque ramp: red across, green down.</summary>
    internal static Raster<Rgba8> Ramp(int width, int height)
    {
        Raster<Rgba8> raster = Raster.Create<Rgba8>(width, height);
        for (int y = 0; y < height; y++)
        {
            Span<Rgba8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = new Rgba8((byte)(x * 255 / (width - 1)), (byte)(y * 255 / (height - 1)), 128, 255);
            }
        }

        return raster;
    }

    /// <summary>Random straight scratches, 1 to 3 pixels wide.</summary>
    internal static Raster<Gray8> Scratches(int width, int height, int seed)
    {
        Random random = new(seed);
        Raster<Gray8> mask = Raster.Create<Gray8>(width, height);
        int count = Math.Max(4, width * height / 600);
        for (int s = 0; s < count; s++)
        {
            double x = random.Next(width), y = random.Next(height), angle = random.NextDouble() * Math.PI;
            int length = 5 + random.Next(Math.Max(6, Math.Min(width, height) / 3)), thickness = 1 + random.Next(3);
            for (int t = 0; t < length; t++)
            {
                int cx = (int)(x + (t * Math.Cos(angle))), cy = (int)(y + (t * Math.Sin(angle)));
                for (int k = 0; k < thickness; k++)
                {
                    int px = cx + k, py = cy;
                    if ((uint)px < (uint)width && (uint)py < (uint)height)
                    {
                        mask.Row(py)[px] = new Gray8(255);
                    }
                }
            }
        }

        return mask;
    }
}
