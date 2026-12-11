using Egami.Operations;
using Egami.Operations.Filters;
using Egami.Pixels;

using static Egami.Tests.Operations.Filters.FilterAssert;

namespace Egami.Tests.Operations.Filters;

/// <summary>Hub step 2.5.10: point spreads, Wiener deconvolution, its tiles and edges, its noise estimate, and Richardson-Lucy.</summary>
public class DeblurTests
{
    public static TheoryData<string> Spreads => ["gaussian", "disc", "hexagon", "motion", "motion-blur", "kernel"];

    [Theory]
    [MemberData(nameof(Spreads))]
    public void SpreadsAddUpToOneAndFitTheirRadius(string name)
    {
        PointSpread psf = Spread(name);
        double sum = 0;
        bool edge = false;
        for (int y = -psf.Radius; y <= psf.Radius; y++)
        {
            for (int x = -psf.Radius; x <= psf.Radius; x++)
            {
                Assert.True(psf[x, y] >= 0);
                sum += psf[x, y];
                edge |= psf[x, y] > 0 && (Math.Abs(x) == psf.Radius || Math.Abs(y) == psf.Radius);
            }
        }

        Assert.Equal(1, sum, 1e-5);
        Assert.True(edge || psf.Radius == 0, "the spread reaches its radius");
        Assert.Equal(0, psf[psf.Radius + 1, 0]);
        Assert.Equal(0, psf[0, -psf.Radius - 5]);
    }

    [Fact]
    public void GaussianIsBlursOwnKernel()
    {
        PointSpread psf = PointSpread.Gaussian(1.5f);
        float[] weights = ConvolutionOperation.GaussianWeights(1.5f);
        int r = weights.Length / 2;
        Assert.Equal(r, psf.Radius);
        Assert.Equal(weights[r] * weights[r + 2], psf[2, 0], 1e-6f);
        Assert.Equal(weights[r + 1] * weights[r - 3], psf[1, -3], 1e-6f);
    }

    [Fact]
    public void MotionStreakRunsAlongItsAngle()
    {
        // 0° is along +x; 90° is down, as MotionBlur takes angles; the streak is centered, so it is its own point reflection.
        PointSpread across = PointSpread.Motion(9, 0), down = PointSpread.Motion(9, 90);
        Assert.True(across[4, 0] > 0 && across[-4, 0] > 0 && across[0, 2] == 0);
        Assert.True(down[0, 4] > 0 && down[0, -4] > 0 && down[2, 0] == 0);
        PointSpread slant = PointSpread.Motion(12, 30);
        for (int y = -slant.Radius; y <= slant.Radius; y++)
        {
            for (int x = -slant.Radius; x <= slant.Radius; x++)
            {
                Assert.Equal(slant[x, y], slant[-x, -y], 1e-6f);
            }
        }

        Assert.True(slant[5, 3] > 0 && slant[5, -3] == 0);
        Assert.Equal(0, PointSpread.Motion(0, 45).Radius);
    }

    [Fact]
    public void FromMotionBlurAndFromKernelSpreadAPointAsTheOperationsDo()
    {
        // One bright point on black, in float so nothing rounds: each operation spreads it exactly as the spread says.
        Check(ops => ops.MotionBlur(6, 3, 30), PointSpread.FromMotionBlur(6, 3, 30));
        Check(ops => ops.MotionBlur(5, 10, 200, centered: true), PointSpread.FromMotionBlur(5, 10, 200, centered: true));
        ConvolutionKernel kernel = new(3, 3, [0, 1, 0, 0, 2, 3, 0, 0, 0], divisor: 6);
        Check(ops => ops.Convolve(kernel), PointSpread.FromKernel(kernel));

        static void Check(Action<RasterOps> blur, PointSpread psf)
        {
            using Raster<RgbaF32> point = Raster.Create<RgbaF32>(41, 41);
            for (int y = 0; y < 41; y++)
            {
                point.Row(y).Fill(new RgbaF32(0, 0, 0, 1));
            }

            point.Row(20)[20] = new RgbaF32(1, 1, 1, 1);
            point.Apply(blur, Ct);
            for (int y = -psf.Radius; y <= psf.Radius; y++)
            {
                for (int x = -psf.Radius; x <= psf.Radius; x++)
                {
                    Assert.Equal(psf[x, y], point.Row(20 + y)[20 + x].R, 1e-5f);
                }
            }
        }
    }

    public static TheoryData<string, double> Restorations => new()
    {
        { "blur", 2.5 },
        { "lens-blur", 2.5 },
        { "motion-blur", 3 },
        { "motion-blur-slanted", 2.5 },
        { "convolve", 2.5 },
    };

    [Theory]
    [MemberData(nameof(Restorations))]
    public void DeblurUndoesEgamisOwnBlurs(string blur, double gain)
    {
        // Egami's own blur, then the matching spread: the result is closer to the sharp picture by at least the gain in dB.
        using Raster<Rgba8> sharp = Load("duck");
        (Action<RasterOps> apply, PointSpread psf, ColorSpace space) = blur switch
        {
            "blur" => ((Action<RasterOps>)(ops => ops.Blur(2)), PointSpread.Gaussian(2), ColorSpace.Encoded),
            "lens-blur" => (ops => ops.LensBlur(4), PointSpread.Disc(4), ColorSpace.Linear),
            "motion-blur" => (ops => ops.MotionBlur(6, 100, 0, centered: true), PointSpread.FromMotionBlur(6, 100, 0, centered: true), ColorSpace.Encoded),
            "motion-blur-slanted" => (ops => ops.MotionBlur(7, 100, 30), PointSpread.FromMotionBlur(7, 100, 30), ColorSpace.Encoded),
            _ => (ops => ops.Convolve(Box(5)), PointSpread.FromKernel(Box(5)), ColorSpace.Encoded),
        };

        using Raster<Rgba8> blurred = sharp.Derive(apply, Ct);
        using Raster<Rgba8> restored = blurred.Derive(ops => ops.Deblur(psf, new DeblurOptions { ColorSpace = space }), Ct);
        double before = Psnr(sharp, blurred), after = Psnr(sharp, restored);
        Assert.True(after >= before + gain, $"{blur}: {before:F2} dB blurred, {after:F2} dB restored");
    }

    [Theory]
    [MemberData(nameof(Restorations))]
    [Trait("Category", "Slow")]
    public void RichardsonLucyUndoesEgamisOwnBlurs(string blur, double gain)
    {
        // As Wiener's filter, with 30 steps, which sharpen less than Wiener's filter does on these: half its gain at least.
        using Raster<Rgba8> sharp = Load("duck");
        (Action<RasterOps> apply, PointSpread psf, ColorSpace space) = blur switch
        {
            "blur" => ((Action<RasterOps>)(ops => ops.Blur(2)), PointSpread.Gaussian(2), ColorSpace.Encoded),
            "lens-blur" => (ops => ops.LensBlur(4), PointSpread.Disc(4), ColorSpace.Linear),
            "motion-blur" => (ops => ops.MotionBlur(6, 100, 0, centered: true), PointSpread.FromMotionBlur(6, 100, 0, centered: true), ColorSpace.Encoded),
            "motion-blur-slanted" => (ops => ops.MotionBlur(7, 100, 30), PointSpread.FromMotionBlur(7, 100, 30), ColorSpace.Encoded),
            _ => (ops => ops.Convolve(Box(5)), PointSpread.FromKernel(Box(5)), ColorSpace.Encoded),
        };

        using Raster<Rgba8> blurred = sharp.Derive(apply, Ct);
        using Raster<Rgba8> restored = blurred.Derive(ops => ops.Deblur(psf, new DeblurOptions { Method = DeblurMethod.RichardsonLucy, ColorSpace = space }), Ct);
        double before = Psnr(sharp, blurred), after = Psnr(sharp, restored);
        Assert.True(after >= before + (gain / 2), $"{blur}: {before:F2} dB blurred, {after:F2} dB restored");
    }

    [Fact]
    public void MoreStepsSharpenFurther()
    {
        using Raster<Rgba8> sharp = Load("duck");
        using Raster<Rgba8> blurred = sharp.Derive(ops => ops.Blur(2), Ct);
        double Change(int iterations)
        {
            using Raster<Rgba8> r = blurred.Derive(ops => ops.Deblur(PointSpread.Gaussian(2), new DeblurOptions { Method = DeblurMethod.RichardsonLucy, Iterations = iterations, ColorSpace = ColorSpace.Encoded }), Ct);
            return Psnr(blurred, r);
        }

        double few = Change(3), some = Change(10), many = Change(40);
        Assert.True(few > some && some > many, $"{few:F2}, {some:F2}, {many:F2} dB from the blurred picture");
    }

    [Fact]
    public void RichardsonLucyKeepsRowAndColumnSpreadsApart()
    {
        // A Gaussian and a box blur in two passes; a disc, a slanted streak and a level one (one row: as cheap) by their shares.
        Assert.NotNull(DeblurOperation.Kernel.For(PointSpread.Gaussian(2)).Row);
        Assert.NotNull(DeblurOperation.Kernel.For(PointSpread.FromKernel(Box(5))).Row);
        Assert.Null(DeblurOperation.Kernel.For(PointSpread.Motion(31, 0)).Row);
        Assert.Null(DeblurOperation.Kernel.For(PointSpread.Disc(4)).Row);
        Assert.Null(DeblurOperation.Kernel.For(PointSpread.Motion(15, 30)).Row);
        DeblurOperation.Kernel disc = DeblurOperation.Kernel.For(PointSpread.Disc(4));
        Assert.Equal(1, disc.Taps.Sum(t => t.Weight), 4);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void RichardsonLucyTilesDoNotShow()
    {
        // A streak long enough for the widest margin, so the duck takes two tiles across: the same on one thread and many, and
        // where the tiles meet no further from the sharp picture than elsewhere.
        PointSpread psf = PointSpread.Motion(70, 0);
        DeblurOptions options = new() { Method = DeblurMethod.RichardsonLucy, Iterations = 10, ColorSpace = ColorSpace.Encoded };
        SameOnOneThread("duck", ops => ops.Deblur(psf, options));
        SameOnOneThread("egret", ops => ops.Deblur(PointSpread.Motion(11, 30), options with { Noise = 1f / 255 }));

        using Raster<Rgba8> sharp = Load("duck");
        using Raster<Rgba8> blurred = sharp.Derive(ops => ops.MotionBlur(35, 100, 0, centered: true), Ct);
        using Raster<Rgba8> restored = blurred.Derive(ops => ops.Deblur(PointSpread.FromMotionBlur(35, 100, 0, centered: true), options), Ct);
        int step = DeblurOperation.LucyLayout(35).Step;
        Assert.True(step < sharp.Width, "the duck takes two tiles across");
        double seam = 0, all = 0;
        int seams = 0, count = 0;
        for (int y = 40; y < sharp.Height - 40; y++)
        {
            for (int x = 40; x < sharp.Width - 40; x++)
            {
                double e = Math.Abs(sharp.Row(y)[x].G - restored.Row(y)[x].G);
                all += e;
                count++;
                if (x % step is 0 or 1 || x % step == step - 1)
                {
                    seam += e;
                    seams++;
                }
            }
        }

        Assert.True(seam / seams < 1.25 * all / count, $"{seam / seams:F2} levels at seams, {all / count:F2} overall");
    }

    [Fact]
    public void GivenNoiseHoldsBackMore()
    {
        // The more noise the filter is told of, the less it sharpens: the result's edges move less from the blurred picture.
        using Raster<Rgba8> sharp = Load("duck");
        using Raster<Rgba8> blurred = sharp.Derive(ops => ops.Blur(2), Ct);
        double Change(float noise)
        {
            using Raster<Rgba8> r = blurred.Derive(ops => ops.Deblur(PointSpread.Gaussian(2), new DeblurOptions { Noise = noise, ColorSpace = ColorSpace.Encoded }), Ct);
            return Psnr(blurred, r);
        }

        double quiet = Change(0.5f / 255), loud = Change(2f / 255), louder = Change(5f / 255);
        Assert.True(quiet < loud && loud < louder, $"{quiet:F2}, {loud:F2}, {louder:F2} dB from the blurred picture");
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(2)]
    [InlineData(5)]
    public void ImmerkaersEstimateFindsTheNoise(double levels)
    {
        // A smooth blurred picture with Gaussian noise of a known size: the estimate is within 15 % of it.
        using Raster<Rgba8> sharp = Load("egret");
        using Raster<RgbaF32> noisy = sharp.As<RgbaF32>();
        noisy.Apply(ops => ops.Blur(3), Ct);
        Random random = new(7);
        float sigma = (float)(levels / 255);
        for (int y = 0; y < noisy.Height; y++)
        {
            Span<RgbaF32> row = noisy.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                RgbaF32 p = row[x];
                row[x] = new RgbaF32(p.R + (sigma * Gaussian(random)), p.G + (sigma * Gaussian(random)), p.B + (sigma * Gaussian(random)), 1);
            }
        }

        DeblurOperation.Statistics stats = MeasureOf(noisy);
        Assert.InRange(stats.Noise, sigma * 0.85, sigma * 1.15);
    }

    [Fact]
    public void ResultIsTheSameOnOneThreadAndMany()
    {
        // Large enough for many tiles; slanted streaks take the edge taper's extra pass on the border tiles.
        SameOnOneThread("duck", ops => ops.Deblur(PointSpread.Gaussian(1.5f)));
        SameOnOneThread("egret", ops => ops.Deblur(PointSpread.Motion(11, 30), new DeblurOptions { Noise = 1f / 255 }));
    }

    [Fact]
    public void OpaqueTilePairsMatchTilesDeblurredAlone()
    {
        // Two opaque tiles share the transform of their blues; a tile with any transparency goes alone, as does its partner. A
        // nearly opaque pixel in one corner sends that pair down the single path; elsewhere the result is the same to a level.
        using Raster<Rgba8> duck = Load("duck");
        using Raster<Rgba8> marked = duck.Derive(ops => ops.Crop(new Rect(0, 0, duck.Width, duck.Height)), Ct);
        Rgba8 corner = marked.Row(0)[0];
        marked.Row(0)[0] = new Rgba8(corner.R, corner.G, corner.B, 254);
        PointSpread psf = PointSpread.Gaussian(1.5f);
        Assert.True(DeblurOperation.TileLayout.For(psf.Radius, duck.Width, duck.Height, symmetric: true).Step < duck.Width / 2, "several tiles");
        using Raster<Rgba8> paired = duck.Derive(ops => ops.Deblur(psf, new DeblurOptions { Noise = 1f / 255 }), Ct);
        using Raster<Rgba8> alone = marked.Derive(ops => ops.Deblur(psf, new DeblurOptions { Noise = 1f / 255 }), Ct);
        for (int y = 8; y < duck.Height; y++)
        {
            for (int x = 8; x < duck.Width; x++)
            {
                Rgba8 a = paired.Row(y)[x], b = alone.Row(y)[x];
                Assert.True(Math.Abs(a.R - b.R) <= 1 && Math.Abs(a.G - b.G) <= 1 && Math.Abs(a.B - b.B) <= 1 && a.A == b.A, $"({x}, {y}): {a} paired, {b} alone");
            }
        }

        SameOnOneThread("duck", ops => ops.Deblur(psf));
    }

    [Fact]
    public void TileSeamsDoNotShow()
    {
        // Where one tile's kept middle meets the next, the result is no further from the sharp picture than elsewhere.
        using Raster<Rgba8> sharp = Load("duck");
        using Raster<Rgba8> blurred = sharp.Derive(ops => ops.MotionBlur(5, 100, 0, centered: true), Ct);
        PointSpread psf = PointSpread.FromMotionBlur(5, 100, 0, centered: true);
        int step = DeblurOperation.TileLayout.For(psf.Radius, sharp.Width, sharp.Height, DeblurOperation.IsMirrorSymmetric(psf)).Step;
        Assert.True(step < sharp.Width / 2, "the duck takes several tiles across");
        using Raster<Rgba8> restored = blurred.Derive(ops => ops.Deblur(psf, new DeblurOptions { ColorSpace = ColorSpace.Encoded }), Ct);
        double seam = 0, all = 0;
        int seams = 0, count = 0;
        for (int y = 40; y < sharp.Height - 40; y++)
        {
            for (int x = 40; x < sharp.Width - 40; x++)
            {
                double e = Math.Abs(sharp.Row(y)[x].G - restored.Row(y)[x].G);
                all += e;
                count++;
                if (x % step is 0 or 1 || x % step == step - 1)
                {
                    seam += e;
                    seams++;
                }
            }
        }

        Assert.True(seam / seams < 1.25 * all / count, $"{seam / seams:F2} levels at seams, {all / count:F2} overall");
    }

    [Fact]
    public void FlatPicturesStayFlatAndOpaqueStaysOpaque()
    {
        using Raster<Rgba8> flat = Raster.Create<Rgba8>(90, 70);
        for (int y = 0; y < flat.Height; y++)
        {
            flat.Row(y).Fill(new Rgba8(120, 60, 200, 255));
        }

        flat.Apply(ops => ops.Deblur(PointSpread.Motion(15, 30)), Ct);
        flat.Apply(ops => ops.Deblur(PointSpread.Disc(3), new DeblurOptions { Method = DeblurMethod.RichardsonLucy }), Ct);
        for (int y = 0; y < flat.Height; y++)
        {
            foreach (Rgba8 p in flat.Row(y))
            {
                Assert.Equal(new Rgba8(120, 60, 200, 255), p);
            }
        }
    }

    [Fact]
    public void TransparencyDoesNotBleedItsColor()
    {
        // Premultiplied: the hidden color of transparent pixels next to an opaque square does not leak into it.
        using Raster<Rgba8> image = Raster.Create<Rgba8>(80, 80);
        for (int y = 0; y < 80; y++)
        {
            Span<Rgba8> row = image.Row(y);
            for (int x = 0; x < 80; x++)
            {
                row[x] = x is >= 20 and < 60 && y is >= 20 and < 60 ? new Rgba8(0, 0, 255, 255) : new Rgba8(255, 0, 0, 0);
            }
        }

        foreach (DeblurMethod method in Enum.GetValues<DeblurMethod>())
        {
            using Raster<Rgba8> result = image.Derive(ops => ops.Deblur(PointSpread.Gaussian(1), new DeblurOptions { Method = method }), Ct);
            for (int y = 0; y < 80; y++)
            {
                foreach (Rgba8 p in result.Row(y))
                {
                    Assert.True(p.A < 8 || p.R < 16, $"{method}: {p}");
                }
            }
        }
    }

    [Fact]
    public void APointSpreadChangesNothing()
    {
        using Raster<Rgba8> duck = Load("duck");
        using Raster<Rgba8> same = duck.Derive(ops => ops.Deblur(PointSpread.Motion(0, 0)), Ct);
        Same(duck, same);
    }

    [Fact]
    public void TileLayoutsKeepMarginsOfTheirReach()
    {
        foreach (int r in new[] { 0, 1, 6, 16, 40 })
        {
            foreach ((int w, int h) in new[] { (1, 1), (100, 70), (4000, 3000) })
            {
                foreach (bool symmetric in new[] { false, true })
                {
                    DeblurOperation.TileLayout layout = DeblurOperation.TileLayout.For(r, w, h, symmetric);
                    Assert.True(layout.Step >= 16, $"r {r} {w}×{h}: step {layout.Step}");
                    Assert.True(layout.Margin >= layout.Taper + (4 * r));
                    Assert.True(layout.Taper >= Math.Min((symmetric ? 6 : 8) * r, (DeblurOperation.MaxTile * 3 / 8) - (4 * r)));
                    Assert.True(layout.Size <= DeblurOperation.MaxTile);
                }
            }
        }
    }

    [Fact]
    public void RichardsonLucyPlanesFitThePoolsBuckets()
    {
        // A plane just past a power of two would be handed an array twice its size.
        for (int r = 1; r <= PointSpread.MaxRadius; r++)
        {
            (int margin, int step) = DeblurOperation.LucyLayout(r);
            Assert.True(step >= 256, $"r {r}: step {step}");
            Assert.True(margin >= Math.Min(DeblurOperation.MarginReaches * r, DeblurOperation.MaxMargin));
            Assert.True(DeblurOperation.LucyPlane(step + (2 * margin), r) <= DeblurOperation.MaxPlane, $"r {r}");
        }
    }

    [Fact]
    public void ReflectRepeatsTheEdgePixel()
    {
        Assert.Equal([2, 1, 0, 0, 1, 2, 3, 3, 2, 1, 0, 0], Enumerable.Range(-3, 12).Select(i => DeblurOperation.Reflect(i, 4)));
        Assert.Equal([0, 0, 0], Enumerable.Range(-1, 3).Select(i => DeblurOperation.Reflect(i, 1)));
    }

    [Fact]
    public void ArgumentsAreChecked()
    {
        using Raster<Rgba8> image = Raster.Create<Rgba8>(4, 4);
        Assert.Throws<ArgumentNullException>(() => image.Apply(ops => ops.Deblur(null!), Ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => image.Apply(ops => ops.Deblur(PointSpread.Gaussian(1), new DeblurOptions { Noise = -0.1f }), Ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => image.Apply(ops => ops.Deblur(PointSpread.Gaussian(1), new DeblurOptions { Noise = float.NaN }), Ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => image.Apply(ops => ops.Deblur(PointSpread.Gaussian(1), new DeblurOptions { Noise = 1.5f }), Ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => image.Apply(ops => ops.Deblur(PointSpread.Gaussian(1), new DeblurOptions { Method = (DeblurMethod)99 }), Ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => image.Apply(ops => ops.Deblur(PointSpread.Gaussian(1), new DeblurOptions { ColorSpace = (ColorSpace)99 }), Ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => image.Apply(ops => ops.Deblur(PointSpread.Gaussian(1), new DeblurOptions { Iterations = 0 }), Ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => image.Apply(ops => ops.Deblur(PointSpread.Gaussian(1), new DeblurOptions { Iterations = 1001 }), Ct));

        Assert.Throws<ArgumentOutOfRangeException>(() => PointSpread.Gaussian(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointSpread.Gaussian(13.5f));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointSpread.Gaussian(float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointSpread.Disc(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointSpread.Disc(41));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointSpread.Disc(4, blades: 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointSpread.Disc(4, 6, float.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointSpread.Motion(-1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointSpread.Motion(81, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointSpread.Motion(10, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointSpread.FromMotionBlur(30, 100, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointSpread.FromMotionBlur(4, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => PointSpread.FromMotionBlur(4, 2, float.NaN));
        Assert.Throws<ArgumentNullException>(() => PointSpread.FromKernel(null!));
        Assert.Throws<ArgumentException>(() => PointSpread.FromKernel(new ConvolutionKernel(3, 3, [0, -1, 0, -1, 5, -1, 0, -1, 0])));
        Assert.Throws<ArgumentException>(() => PointSpread.FromKernel(new ConvolutionKernel(3, 1, [0, 0, 0])));
        Assert.Throws<ArgumentException>(() => PointSpread.FromKernel(new ConvolutionKernel(83, 1, new float[83])));
    }

    internal static PointSpread Spread(string name) => name switch
    {
        "gaussian" => PointSpread.Gaussian(2.5f),
        "disc" => PointSpread.Disc(4.5f),
        "hexagon" => PointSpread.Disc(6, 6, 15),
        "motion" => PointSpread.Motion(15, 30),
        "motion-blur" => PointSpread.FromMotionBlur(5, 3, 120),
        _ => PointSpread.FromKernel(Box(5)),
    };

    private static ConvolutionKernel Box(int size) => new(size, size, Enumerable.Repeat(1f, size * size).ToArray(), divisor: size * size);

    private static float Gaussian(Random random)
    {
        double u = 1 - random.NextDouble(), v = random.NextDouble();
        return (float)(Math.Sqrt(-2 * Math.Log(u)) * Math.Cos(2 * Math.PI * v));
    }

    private static DeblurOperation.Statistics MeasureOf(Raster<RgbaF32> raster)
    {
        Measurer measurer = new();
        raster.Derive(ops => ops.Add(measurer), Ct).Dispose();
        return measurer.Result;
    }

    /// <summary>Runs the deblur's measuring pass on its input and copies the input through.</summary>
    private sealed class Measurer : IRasterOperation
    {
        internal DeblurOperation.Statistics Result { get; private set; }

        public Size OutputSize(Size input) => input;

        public void Run<TPixel>(OperationInput<TPixel> input)
            where TPixel : unmanaged, IPixelType<TPixel>
        {
            Result = DeblurOperation.Statistics.Measure(input, new Egami.Operations.Resampling.RowConverter<TPixel>(null), null, measureNoise: true);
            for (int y = 0; y < input.Source.Height; y++)
            {
                input.Source.Row(y).CopyTo(input.Destination.Row(y));
            }
        }
    }
}
