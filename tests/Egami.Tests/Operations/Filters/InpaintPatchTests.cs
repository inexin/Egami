using Egami.Operations;
using Egami.Pixels;

using static Egami.Tests.Operations.Filters.FilterAssert;
using static Egami.Tests.Operations.Filters.InpaintTests;

namespace Egami.Tests.Operations.Filters;

/// <summary>Hub item 2.5.9 stage B: inpainting by Criminisi, Pérez and Toyama's exemplar-based method.</summary>
public class InpaintPatchTests
{
    private static readonly InpaintOptions Patch = new() { Method = InpaintMethod.Patch };

    [Fact]
    public void AnEmptyMaskChangesNoByte()
    {
        using Raster<Rgba8> source = Translucent(60, 40, 1);
        using Raster<Gray8> mask = Raster.Create<Gray8>(60, 40);
        using Raster<Rgba8> result = source.Derive(o => o.Inpaint(new Mask(mask), Patch), Ct);
        Same(source, result);
    }

    [Fact]
    public void PixelsOutsideTheMaskNeverChange()
    {
        using Raster<Rgba8> source = Translucent(90, 70, 2);
        using Raster<Gray8> mask = Blobs(90, 70, 3, 0.05);
        using Raster<Rgba8> result = source.Derive(o => o.Inpaint(new Mask(mask), Patch), Ct);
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

    [Theory]
    [InlineData(120, 100)]
    [InlineData(640, 480)]
    public void AHoleInACheckerboardIsFilledWithTheCheckerboard(int width, int height)
    {
        // 8-pixel squares; a 30 × 30 hole. The larger picture goes through the pyramid, the smaller one is searched whole.
        using Raster<Gray8> image = Raster.Create<Gray8>(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                image.Row(y)[x] = new Gray8((((x / 8) + (y / 8)) & 1) == 0 ? (byte)30 : (byte)220);
            }
        }

        Rect hole = new((width / 2) - 13, (height / 2) - 17, 30, 30);
        AssertFilledWithTexture(image, hole, Patch);
    }

    [Fact]
    public void AHoleInStripesIsFilledWithTheStripes()
    {
        // Diagonal stripes with a period of 7 pixels, and a 25 × 40 hole.
        using Raster<Gray8> image = Raster.Create<Gray8>(150, 120);
        for (int y = 0; y < 120; y++)
        {
            for (int x = 0; x < 150; x++)
            {
                image.Row(y)[x] = new Gray8((x + y) % 7 < 3 ? (byte)40 : (byte)200);
            }
        }

        AssertFilledWithTexture(image, new Rect(60, 40, 25, 40), Patch);
    }

    [Fact]
    public void TheFastMethodBlursATextureThePatchMethodKeeps()
    {
        using Raster<Gray8> image = Raster.Create<Gray8>(120, 100);
        for (int y = 0; y < 100; y++)
        {
            for (int x = 0; x < 120; x++)
            {
                image.Row(y)[x] = new Gray8((((x / 6) + (y / 6)) & 1) == 0 ? (byte)30 : (byte)220);
            }
        }

        Rect hole = new(45, 35, 30, 30);
        Assert.True(TextureError(image, hole, Patch) * 4 < TextureError(image, hole, InpaintOptions.Default));
    }

    [Fact]
    public void AnEdgeCarriesOnThroughAWideHole()
    {
        // Dark left of x = 70, light right of it, both with a little texture; a 40 × 40 hole sits across the edge.
        using Raster<Gray8> image = Raster.Create<Gray8>(140, 120);
        Random random = new(4);
        for (int y = 0; y < 120; y++)
        {
            for (int x = 0; x < 140; x++)
            {
                image.Row(y)[x] = new Gray8((byte)((x < 70 ? 40 : 210) + random.Next(-6, 7)));
            }
        }

        using Raster<Gray8> mask = Raster.Create<Gray8>(140, 120);
        for (int y = 40; y < 80; y++)
        {
            mask.Row(y)[50..90].Fill(new Gray8(255));
        }

        using Raster<Gray8> result = image.Derive(o => o.Inpaint(new Mask(mask), Patch), Ct);
        for (int y = 40; y < 80; y++)
        {
            Span<Gray8> row = result.Row(y);
            for (int x = 50; x < 90; x++)
            {
                if (x < 67)
                {
                    Assert.True(row[x].L <= 60, $"({x}, {y}) is {row[x].L}");
                }
                else if (x >= 73)
                {
                    Assert.True(row[x].L >= 190, $"({x}, {y}) is {row[x].L}");
                }
            }
        }
    }

    [Fact]
    public void AFarObjectIsNotCopiedIntoAPlainHole()
    {
        // A plain wall with a red disc in its far corner and a 30 × 30 hole in the wall: every patch of the wall matches the hole's
        // edge equally well, and some of them hold a piece of the disc in the part that would be copied.
        Rgba8 wall = new(120, 140, 160, 255), red = new(220, 40, 40, 255);
        using Raster<Rgba8> image = Raster.Create<Rgba8>(200, 150);
        for (int y = 0; y < 150; y++)
        {
            for (int x = 0; x < 200; x++)
            {
                image.Row(y)[x] = ((x - 14) * (x - 14)) + ((y - 14) * (y - 14)) <= 12 * 12 ? red : wall;
            }
        }

        using Raster<Gray8> mask = Raster.Create<Gray8>(200, 150);
        for (int y = 100; y < 130; y++)
        {
            mask.Row(y)[150..180].Fill(new Gray8(255));
        }

        using Raster<Rgba8> result = image.Derive(o => o.Inpaint(new Mask(mask), Patch), Ct);
        for (int y = 100; y < 130; y++)
        {
            for (int x = 150; x < 180; x++)
            {
                Rgba8 p = result.Row(y)[x];
                Assert.True(Math.Abs(p.R - wall.R) + Math.Abs(p.G - wall.G) + Math.Abs(p.B - wall.B) <= 6, $"({x}, {y}) is {p}");
            }
        }
    }

    [Fact]
    public void ATextureFoundOnlyFarAwayStillFillsTheHole()
    {
        // Diagonal stripes on the left and in a 6-pixel frame around a 24 × 24 hole on the right, plain grey between: no wholly
        // known patch near the hole is striped, so the match is a hundred pixels or more away.
        using Raster<Gray8> image = Raster.Create<Gray8>(260, 120);
        for (int y = 0; y < 120; y++)
        {
            for (int x = 0; x < 260; x++)
            {
                bool striped = x < 80 || (x is >= 184 and < 220 && y is >= 42 and < 78);
                image.Row(y)[x] = new Gray8(!striped ? (byte)128 : (x + y) % 7 < 3 ? (byte)40 : (byte)200);
            }
        }

        AssertFilledWithTexture(image, new Rect(190, 48, 24, 24), Patch);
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

        using Raster<Rgba8> result = image.Derive(o => o.Inpaint(new Mask(mask), Patch), Ct);
        for (int y = 0; y < 6; y++)
        {
            for (int x = 0; x < 10; x++)
            {
                Rgba8 e = image.Row(y)[x], a = result.Row(y)[x];
                Assert.True(Math.Abs(e.R - a.R) <= 40 && Math.Abs(e.G - a.G) <= 40 && a.A == 255, $"({x}, {y}): {e} against {a}");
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

        using Raster<Gray8> small = Raster.Create<Gray8>(40, 30);
        for (int y = 0; y < 30; y++)
        {
            small.Row(y)[14..17].Fill(new Gray8(255));
        }

        using Raster<Rgba8> offset = image.Derive(o => o.Inpaint(new Mask(big, new Point(-40, -20)), Patch), Ct);
        using Raster<Rgba8> placed = image.Derive(o => o.Inpaint(new Mask(small), Patch), Ct);
        Same(placed, offset);
        Assert.NotEqual(image.Row(5)[15], offset.Row(5)[15]);

        using Raster<Rgba8> away = image.Derive(o => o.Inpaint(new Mask(big, new Point(500, -300)), Patch), Ct);
        Same(image, away);
    }

    [Fact]
    public void AMaskOverTheWholePictureChangesNothing()
    {
        using Raster<Rgba8> image = Translucent(30, 20, 4);
        using Raster<Gray8> mask = Raster.Create<Gray8>(30, 20, new Gray8(255));
        using Raster<Rgba8> result = image.Derive(o => o.Inpaint(new Mask(mask), Patch with { Grow = 3 }), Ct);
        Same(image, result);
    }

    [Fact]
    public void WithNoWhollyKnownPatchTheFastMethodFills()
    {
        // Every 9 × 9 patch of this picture touches the scratches, so the fast method fills instead.
        using Raster<Rgba8> image = Translucent(20, 14, 5);
        using Raster<Gray8> mask = Raster.Create<Gray8>(20, 14);
        for (int y = 0; y < 14; y++)
        {
            mask.Row(y)[9] = new Gray8(255);
        }

        for (int x = 0; x < 20; x++)
        {
            mask.Row(6)[x] = new Gray8(255);
        }

        using Raster<Rgba8> patch = image.Derive(o => o.Inpaint(new Mask(mask), Patch), Ct);
        using Raster<Rgba8> fast = image.Derive(o => o.Inpaint(new Mask(mask)), Ct);
        Same(fast, patch);

        using Raster<Rgba8> tiny = Translucent(6, 6, 6);
        using Raster<Gray8> dot = Raster.Create<Gray8>(6, 6);
        dot.Row(3)[3] = new Gray8(255);
        using Raster<Rgba8> tinyPatch = tiny.Derive(o => o.Inpaint(new Mask(dot), Patch), Ct);
        using Raster<Rgba8> tinyFast = tiny.Derive(o => o.Inpaint(new Mask(dot)), Ct);
        Same(tinyFast, tinyPatch);
    }

    [Fact]
    public void AnInvertedMaskFillsWhatItLeavesUncovered()
    {
        using Raster<Rgba8> image = Translucent(50, 40, 5);
        using Raster<Gray8> mask = Blobs(50, 40, 6, 0.05);
        using Raster<Gray8> flipped = mask.Derive(o => o.Invert(), Ct);
        using Raster<Rgba8> inverted = image.Derive(o => o.Inpaint(new Mask(flipped, Inverted: true), Patch), Ct);
        using Raster<Rgba8> plain = image.Derive(o => o.Inpaint(new Mask(mask), Patch), Ct);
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

        using Raster<Rgba8> filled = image.Derive(o => o.Inpaint(new Mask(full), Patch), Ct);
        using Raster<Rgba8> mixed = image.Derive(o => o.Inpaint(new Mask(half), Patch), Ct);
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
    public void TransparentSurroundingsKeepTheirPremultipliedValues()
    {
        // Left: transparent; right: opaque blue. A copied pixel is either transparent or the blue, never a mix of red into it.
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

        using Raster<Rgba8> result = image.Derive(o => o.Inpaint(new Mask(mask), Patch), Ct);
        for (int y = 10; y < 20; y++)
        {
            for (int x = 25; x < 35; x++)
            {
                Rgba8 p = result.Row(y)[x];
                Assert.True(p.A == 0 || (p.A == 255 && p.R == 0 && p.B == 255), $"({x}, {y}) is {p}");
            }
        }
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

        using Raster<Gray8> mask = Blobs(40, 30, 10, 0.04);
        using Raster<Rgba8> first = animation.CopyFrame(0);
        using Raster<Rgba8> result = animation.Derive(o => o.Inpaint(new Mask(mask), Patch), Ct);
        using Raster<Rgba8> firstAlone = first.Derive(o => o.Inpaint(new Mask(mask), Patch), Ct);
        using Raster<Rgba8> secondAlone = second.Derive(o => o.Inpaint(new Mask(mask), Patch), Ct);
        using Raster<Rgba8> r0 = result.CopyFrame(0);
        using Raster<Rgba8> r1 = result.CopyFrame(1);
        Same(firstAlone, r0);
        Same(secondAlone, r1);
    }

    [Fact]
    public void MaskingWithItselfReadsACopy()
    {
        using Raster<Rgba8> image = Raster.Create<Rgba8>(30, 20);
        for (int y = 5; y < 10; y++)
        {
            image.Row(y)[5..10].Fill(new Rgba8(200, 100, 50, 255));
        }

        using Raster<Rgba8> copy = image.Derive(_ => { }, Ct);
        using Raster<Rgba8> expected = image.Derive(o => o.Inpaint(new Mask(copy), Patch), Ct);
        image.Apply(o => o.Inpaint(new Mask(image), Patch), Ct);
        Same(expected, image);
    }

    [Theory]
    [InlineData(0, 9)]
    [InlineData(0, 5)]
    [InlineData(20, 7)]
    [Trait("Category", "Slow")]
    public void TheSameOnOneThreadAsOnAll(int searchRadius, int patchSize)
    {
        using Raster<Rgba8> duck = Load("duck");
        using Raster<Gray8> mask = Blobs(duck.Width, duck.Height, 11, 0.04);
        SameOnOneThread("duck", o => o.Inpaint(new Mask(mask), Patch with { PatchSize = patchSize, SearchRadius = searchRadius }));
    }

    [Fact]
    public void TheSameOnOneThreadAsOnAllThroughThePyramid()
    {
        using Raster<Rgba8> egret = Load("egret");
        Assert.True(Math.Max(egret.Width, egret.Height) > 384);
        using Raster<Gray8> mask = Blobs(egret.Width, egret.Height, 12, 0.03);
        SameOnOneThread("egret", o => o.Inpaint(new Mask(mask), Patch));
    }

    [Fact]
    public void InsideAScopeTheWholeImageIsFilledAndTheAreaKept()
    {
        using Raster<Gray8> mask = Blobs(90, 70, 12, 0.05);
        Assert.Null(RasterOps.Reach(o => o.Inpaint(new Mask(mask), Patch)));
        SameInsideArea("duck", new Rect(10, 5, 40, 30), o => o.Inpaint(new Mask(mask, new Point(5, 5)), Patch));
    }

    [Fact]
    public void OptionsOutOfRangeThrow()
    {
        using Raster<Gray8> mask = Raster.Create<Gray8>(4, 4);
        RasterOps ops = new();
        Assert.Throws<ArgumentOutOfRangeException>(() => ops.Inpaint(new Mask(mask), Patch with { PatchSize = 1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ops.Inpaint(new Mask(mask), Patch with { PatchSize = 8 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ops.Inpaint(new Mask(mask), Patch with { PatchSize = 33 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ops.Inpaint(new Mask(mask), Patch with { SearchRadius = -1 }));
        ops.Inpaint(new Mask(mask), Patch with { PatchSize = 31, SearchRadius = 1000 });
    }

    /// <summary>Random filled ellipses covering about <paramref name="share"/> of the picture.</summary>
    internal static Raster<Gray8> Blobs(int width, int height, int seed, double share)
    {
        Random random = new(seed);
        Raster<Gray8> mask = Raster.Create<Gray8>(width, height);
        long covered = 0, target = (long)(width * height * share);
        while (covered < target)
        {
            double cx = random.Next(width), cy = random.Next(height);
            double rx = 2 + (random.NextDouble() * Math.Min(width, height) / 12), ry = 2 + (random.NextDouble() * Math.Min(width, height) / 12);
            for (int y = Math.Max(0, (int)(cy - ry)); y <= Math.Min(height - 1, (int)(cy + ry)); y++)
            {
                for (int x = Math.Max(0, (int)(cx - rx)); x <= Math.Min(width - 1, (int)(cx + rx)); x++)
                {
                    double dx = (x - cx) / rx, dy = (y - cy) / ry;
                    if ((dx * dx) + (dy * dy) <= 1 && mask.Row(y)[x].L == 0)
                    {
                        mask.Row(y)[x] = new Gray8(255);
                        covered++;
                    }
                }
            }
        }

        return mask;
    }

    private static void AssertFilledWithTexture(Raster<Gray8> image, Rect hole, InpaintOptions options)
    {
        double error = TextureError(image, hole, options);
        Assert.True(error < 6, $"mean error {error:F1} levels");
    }

    /// <summary>The mean difference, in levels, between the picture and its fill inside the hole.</summary>
    private static double TextureError(Raster<Gray8> image, Rect hole, InpaintOptions options)
    {
        using Raster<Gray8> mask = Raster.Create<Gray8>(image.Width, image.Height);
        for (int y = hole.Y; y < hole.Y + hole.Height; y++)
        {
            mask.Row(y)[hole.X..(hole.X + hole.Width)].Fill(new Gray8(255));
        }

        using Raster<Gray8> result = image.Derive(o => o.Inpaint(new Mask(mask), options), Ct);
        long error = 0;
        for (int y = hole.Y; y < hole.Y + hole.Height; y++)
        {
            for (int x = hole.X; x < hole.X + hole.Width; x++)
            {
                error += Math.Abs(image.Row(y)[x].L - result.Row(y)[x].L);
            }
        }

        return (double)error / (hole.Width * hole.Height);
    }
}
