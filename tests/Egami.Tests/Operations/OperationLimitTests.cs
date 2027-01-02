using System.Buffers;

using Egami.Operations;
using Egami.Operations.Filters;
using Egami.Operations.Resampling;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Tests.Operations;

/// <summary>Very large values, memory limits, cancellation and cleanup in operations.</summary>
public class OperationLimitTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void TracingChecksCancellationWhereverTheEdgeStarts()
    {
        byte[] marks = [0, 0, 0, 2, 0, 0];
        int[] stack = ArrayPool<int>.Shared.Rent(16);
        try
        {
            Assert.Throws<OperationCanceledException>(() => CannyOperation.TraceFlat(marks, 6, 1, ref stack, new CancellationToken(true)));
        }
        finally
        {
            ArrayPool<int>.Shared.Return(stack);
        }
    }

    [Fact]
    public void TracingTakesAnyWidth()
    {
        byte[] marks = [2, 1, 0, 0];
        int[] stack = ArrayPool<int>.Shared.Rent(16);
        try
        {
            CannyOperation.TraceFlat(marks, 1 << 26, 1, ref stack, Ct);
            Assert.Equal(marks[0], marks[1]);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(stack);
        }
    }

    [Theory]
    [InlineData(1 << 28)]
    [InlineData(int.MaxValue)]
    public void ConvolveTakesAnyParallelism(int threads)
    {
        using Raster<RgbaF32> raster = Raster.Create(8, 8, new RgbaF32(0.5f, 0.5f, 0.5f, 1), new EgamiContext { MaxParallelism = threads });
        raster.Apply(o => o.Convolve(new ConvolutionKernel(3, 3, [0, 0, 0, 0, 1, 0, 0, 0, 0])), Ct);
        Assert.Equal(0.5f, raster.GetPixel(4, 4).R);

        using Raster<Rgba8> bytes = Raster.Create(8, 8, Rgba8.White, new EgamiContext { MaxParallelism = threads });
        bytes.Apply(o => o.Blur(1), Ct);
        Assert.Equal(Rgba8.White, bytes.GetPixel(4, 4));
    }

    [Fact]
    public void ADropShadowFarOffAPictureThatKeepsItsSizeNeedsLittleMemory()
    {
        EgamiContext context = new() { Limits = new SafetyLimits { MaxTotalBytes = 8 << 20 } };
        using Raster<Rgba8> raster = Raster.Create(100, 100, Rgba8.White, context);
        raster.Apply(o => o.DropShadow(10000, -10000, 5, Rgba8.Black, new DropShadowOptions { Expand = false }), Ct);
        Assert.Equal(Rgba8.White, raster.GetPixel(50, 50));
    }

    [Theory]
    [InlineData(BlurMethod.Fast)]
    [InlineData(BlurMethod.Exact)]
    public void ADropShadowKeptOnTheCanvasIsCutAtItsEdges(BlurMethod method)
    {
        // The same shadow drawn on a canvas that holds all of it, cropped back, is what the kept size shows.
        Rgba8 clear = new(0, 0, 0, 0);
        using Raster<Rgba8> small = Raster.Create(20, 20, clear);
        using Raster<Rgba8> wide = Raster.Create(100, 100, clear);
        for (int y = 5; y < 15; y++)
        {
            for (int x = 5; x < 15; x++)
            {
                small.SetPixel(x, y, Rgba8.White);
                wide.SetPixel(x + 40, y + 40, Rgba8.White);
            }
        }

        DropShadowOptions options = new() { Expand = false, Method = method };
        small.Apply(o => o.DropShadow(9.5f, -8, 2, Rgba8.Black, options), Ct);
        wide.Apply(o => o.DropShadow(9.5f, -8, 2, Rgba8.Black, options), Ct);
        for (int y = 0; y < 20; y++)
        {
            for (int x = 0; x < 20; x++)
            {
                Assert.InRange(Math.Abs(small.GetPixel(x, y).A - wide.GetPixel(x + 40, y + 40).A), 0, 1);
            }
        }
    }

    [Fact]
    public void MorphologysScratchCountsAgainstTheMemoryLimit()
    {
        EgamiContext context = new() { Limits = new SafetyLimits { MaxTotalBytes = 2 << 20 } };
        using Raster<Rgba8> raster = Raster.Create(100, 2000, Rgba8.White, context);
        Assert.Throws<LimitExceededException>(() => raster.Apply(o => o.Morphology(MorphologyOp.Dilate, StructuringElement.Rectangle(0, 1000)), Ct));
    }

    [Fact]
    public void AOneRowRectangleTakesNoScratchRows()
    {
        EgamiContext context = new() { Limits = new SafetyLimits { MaxTotalBytes = 3 << 20 } };
        using Raster<Rgba8> raster = Raster.Create(100_000, 2, Rgba8.White, context);
        raster.Apply(o => o.Morphology(MorphologyOp.Dilate, StructuringElement.Rectangle(1, 0)), Ct);
        Assert.Equal(Rgba8.White, raster.GetPixel(50_000, 1));
    }

    [Fact]
    public void ALowPictureCountsOnlyTheRowsItHasForARectangle()
    {
        EgamiContext context = new() { Limits = new SafetyLimits { MaxTotalBytes = 8 << 20 } };
        using Raster<Rgba8> raster = Raster.Create(100_000, 2, Rgba8.White, context);
        raster.Apply(o => o.Morphology(MorphologyOp.Dilate, StructuringElement.Rectangle(1, 1)), Ct);
        Assert.Equal(Rgba8.White, raster.GetPixel(50_000, 1));
    }

    [Fact]
    public void ClaheMapsCountAgainstTheMemoryLimit()
    {
        EgamiContext context = new() { Limits = new SafetyLimits { MaxTotalBytes = 100 << 20 } };
        using Raster<Gray8> raster = Raster.Create(256, 256, new Gray8(9), context);
        Assert.Throws<LimitExceededException>(() => raster.Apply(o => o.Clahe(256, 256, bins: 4096), Ct));
    }

    [Fact]
    public void AnInnerShadowShortOfMemoryGivesBackWhatItTook()
    {
        int refused = 0;

        // Every limit from the picture alone up to enough for the whole step.
        for (long limit = 40_000; limit <= 400_000; limit += 4_000)
        {
            Counting memory = new();
            EgamiContext context = new() { Memory = memory, Limits = new SafetyLimits { MaxTotalBytes = limit } };
            using (Raster<Rgba8> raster = Raster.Create(100, 100, Rgba8.White, context))
            {
                try
                {
                    raster.Apply(o => o.InnerShadow(1, 1, 1, Rgba8.Black), Ct);
                }
                catch (LimitExceededException)
                {
                    refused++;
                }
            }

            Assert.Equal(0, memory.Live);
        }

        Assert.NotEqual(0, refused);
    }

    [Fact]
    public void AConfidenceDeepInAHoleStaysAboveZeroAndKeepsFalling()
    {
        float confidence = 1;
        for (int layer = 0; layer < 2000; layer++)
        {
            // Four of a patch's nine rows are known, all as confident as the layer before.
            float next = PatchInpainter.Confidence(4 * confidence, confidence, 9);
            Assert.True(next > 0 && next < confidence, $"Layer {layer}: {next} after {confidence}");
            confidence = next;
        }
    }

    [Fact]
    public void AFarPatchSourceKeepsItsWholeOffset()
    {
        using PatchInpainter.Level level = new(70_000, 1);
        level.State.AsSpan(0, 70_000).Clear();
        level.State[69_000] = PatchInpainter.Unfilled;
        level.Offsets = true;

        PatchInpainter.Copy(level, 69_000, 1_000, 9);

        Assert.Equal(-68_000, level.OffsetX[69_000]);
        Assert.Equal(0, level.OffsetY[69_000]);
    }

    [Fact]
    public void ALevelWhoseLoadIsCancelledReturnsItsArrays()
    {
        float[] first = ArrayPool<float>.Shared.Rent(4 * 100 * 100);
        ArrayPool<float>.Shared.Return(first);
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(100, 100);
        Assert.Throws<OperationCanceledException>(() => PatchInpainter.Level.Load(
            new OperationInput<Rgba8>(raster.Frames[0].Plane, raster.Frames[0].Plane, EgamiContext.Default, 0, new CancellationToken(true)),
            new RowConverter<Rgba8>(null),
            null!));
        float[] again = ArrayPool<float>.Shared.Rent(4 * 100 * 100);
        ArrayPool<float>.Shared.Return(again);
        Assert.Same(first, again);
    }

    [Fact]
    public void ManyColorsInFewCellsAreCountedWithinABound()
    {
        // Two million distinct colors, made row by row.
        Rgba8[] row = new Rgba8[4096];
        ReadOnlyMemory<Rgba8> Rows(int y)
        {
            for (int x = 0; x < row.Length; x++)
            {
                int v = (y * row.Length) + x;
                row[x] = new Rgba8((byte)v, (byte)(v >> 8), (byte)(v >> 16), 255);
            }

            return row;
        }

        (uint Color, long Weight)[] colors = ColorSplit.Count(512, Rows, binaryAlpha: false, alphaThreshold: 128);
        Assert.InRange(colors.Length, 1, 1 << 20);
        Assert.Equal(512 * 4096, colors.Sum(c => c.Weight));
        Assert.All(colors, c => Assert.Equal(255u, c.Color >> 24));
    }

    [Theory]
    [InlineData(1 << 30, 1 << 30, 16)]
    [InlineData(1 << 22, 1 << 22, 1 << 20)]
    public void AUniformCubeOfHugeLevelsIsRefused(int red, int green, int blue)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Palettes.Uniform(red, green, blue));
    }

    [Theory]
    [InlineData(DitherMode.None)]
    [InlineData(DitherMode.FloydSteinberg)]
    public void MappingToAFixedPaletteChecksCancellation(DitherMode dither)
    {
        using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        int read = 0;
        Assert.Throws<OperationCanceledException>(() => IndexedFrame.Map(
            16,
            4096,
            (y, row) =>
            {
                read++;
                cancel.Cancel();
                row.Fill(Rgba8.White);
            },
            new PaletteOptions { FixedPalette = Palettes.WebSafe, Dither = dither },
            cancel.Token));
        Assert.InRange(read, 1, 64);
    }

    [Theory]
    [InlineData(50001)]
    [InlineData(65536)]
    public void ASeparableKernelThatIsTooLargeIsRefused(int side)
    {
        float[] weights = new float[side];
        Assert.Throws<ArgumentException>(() => ConvolutionKernel.Separable(weights, weights));
    }

    [Fact]
    public void APointSpreadIsZeroFarOutside()
    {
        Assert.Equal(0, PointSpread.Disc(3)[int.MinValue, 0]);
        Assert.Equal(0, PointSpread.Disc(3)[0, int.MinValue]);
    }

    [Fact]
    public void AKernelWhoseWeightsOverflowIsNoPointSpread()
    {
        Assert.Throws<ArgumentException>(() => PointSpread.FromKernel(new ConvolutionKernel(1, 1, [1f], divisor: 1e-45f)));
    }

    [Fact]
    public void BlendingAColorOntoAnEmptyRowDoesNothing()
    {
        Compositor.Blend<RgbaF32>(BlendMode.SourceOver, new RgbaF32(1, 0, 0, 1), [], []);
        Compositor.Blend<Gray8>(BlendMode.SourceOver, Rgba8.White, [], []);
        Compositor.Blend<Rgba8>(BlendMode.SourceOver, Rgba8.White, [], [], colorSpace: ColorSpace.Linear);
    }

    /// <summary>Pooled memory that counts the blocks not yet given back.</summary>
    private sealed class Counting : IPixelMemorySource
    {
        private int _live;

        public int Live => _live;

        public int MaxBlockBytes => PooledPixelMemorySource.Shared.MaxBlockBytes;

        public IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
        {
            Interlocked.Increment(ref _live);
            return new Block(this, PooledPixelMemorySource.Shared.Allocate(byteLength, clear));
        }

        private sealed class Block(Counting source, IMemoryOwner<byte> inner) : IMemoryOwner<byte>
        {
            public Memory<byte> Memory => inner.Memory;

            public void Dispose()
            {
                Interlocked.Decrement(ref source._live);
                inner.Dispose();
            }
        }
    }
}
