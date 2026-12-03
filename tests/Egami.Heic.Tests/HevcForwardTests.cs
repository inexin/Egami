using Egami.Heic.Hevc;

namespace Egami.Heic.Tests;

public class HevcForwardTests
{
    private static readonly int[] Dst = [29, 55, 74, 84, 74, 74, 0, -74, 84, -29, -74, 55, 55, -84, 74, -29];

    /// <summary>The forward DCT (and 4x4 DST) equals the two matrix products done by hand, with the stage shifts, for any residual.</summary>
    [Theory]
    [InlineData(2, 8, false)]
    [InlineData(2, 8, true)]
    [InlineData(2, 10, true)]
    [InlineData(3, 8, false)]
    [InlineData(4, 8, false)]
    [InlineData(5, 8, false)]
    [InlineData(4, 10, false)]
    [InlineData(5, 10, false)]
    [InlineData(5, 12, false)]
    public void MatchesTheMatrixProductsDoneByHand(int log2, int bitDepth, bool dst)
    {
        int n = 1 << log2, step = 32 >> log2;
        int M(int k, int x) => dst ? Dst[(k * 4) + x] : HevcTransform.Matrix[(k * step * 32) + x];
        int shift1 = log2 + bitDepth - 9, shift2 = log2 + 6;
        Random random = new((log2 * 100) + bitDepth);
        for (int trial = 0; trial < 20; trial++)
        {
            int max = trial == 0 ? (1 << bitDepth) - 1 : random.Next(1, 1 << bitDepth);
            int[] residual = new int[n * n];
            for (int i = 0; i < residual.Length; i++)
            {
                residual[i] = trial == 0 ? (i % 3 == 0 ? -max : max) : random.Next(-max, max + 1);
            }

            long[] temp = new long[n * n];
            for (int y = 0; y < n; y++)
            {
                for (int k = 0; k < n; k++)
                {
                    long sum = 1L << (shift1 - 1);
                    for (int x = 0; x < n; x++)
                    {
                        sum += M(k, x) * (long)residual[(y * n) + x];
                    }

                    temp[(y * n) + k] = sum >> shift1;
                }
            }

            int[] expected = new int[n * n];
            for (int k = 0; k < n; k++)
            {
                for (int x = 0; x < n; x++)
                {
                    long sum = 1L << (shift2 - 1);
                    for (int y = 0; y < n; y++)
                    {
                        sum += M(k, y) * temp[(y * n) + x];
                    }

                    expected[(k * n) + x] = (int)(sum >> shift2);
                }
            }

            int[] coefficients = new int[n * n];
            HevcForward.Transform(residual, coefficients, log2, bitDepth, dst);
            Assert.Equal(expected, coefficients);
        }
    }

    [Theory]
    [InlineData(3, 8)]
    [InlineData(4, 8)]
    [InlineData(5, 8)]
    [InlineData(3, 10)]
    [InlineData(4, 10)]
    [InlineData(5, 10)]
    public void NarrowTransformMatchesTheScalarOne(int log2, int bitDepth)
    {
        Assert.SkipUnless(System.Runtime.Intrinsics.X86.Sse41.IsSupported || System.Runtime.Intrinsics.Arm.AdvSimd.Arm64.IsSupported, "No 128-bit SIMD here.");
        int n = 1 << log2, limit = (1 << bitDepth) - 1;
        Random random = new((log2 * 100) + bitDepth);
        int[] residual = new int[n * n], expected = new int[n * n], actual = new int[n * n];
        for (int round = 0; round < 100; round++)
        {
            for (int i = 0; i < residual.Length; i++)
            {
                residual[i] = round switch
                {
                    0 => limit,
                    1 => ((i + (i >> log2)) & 1) == 0 ? limit : -limit,
                    _ => random.Next(-limit, limit + 1) >> random.Next(bitDepth),
                };
            }

            HevcForward.Transform(residual, expected, log2, bitDepth, false);
            HevcForward.TransformNarrow(residual, actual, log2, log2 + bitDepth - 9, log2 + 6);
            Assert.Equal(expected, actual);
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    public void Avx512TransformMatchesTheScalarOne(int bitDepth)
    {
        Assert.SkipUnless(System.Runtime.Intrinsics.X86.Avx512BW.IsSupported && System.Runtime.Intrinsics.Vector512.IsHardwareAccelerated,
            "No AVX-512 here (Intel SDE runs it on machines without).");
        const int Log2 = 5, N = 32;
        int limit = (1 << bitDepth) - 1;
        Random random = new(bitDepth);
        int[] residual = new int[N * N], expected = new int[N * N], actual = new int[N * N];
        for (int round = 0; round < 100; round++)
        {
            for (int i = 0; i < residual.Length; i++)
            {
                residual[i] = round switch
                {
                    0 => limit,
                    1 => ((i + (i >> Log2)) & 1) == 0 ? limit : -limit,
                    _ => random.Next(-limit, limit + 1) >> random.Next(bitDepth),
                };
            }

            HevcForward.TransformScalar(residual, expected, Log2, HevcForward.Matrix(Log2), Log2 + bitDepth - 9, Log2 + 6);
            HevcForward.TransformSplit512(residual, actual, Log2 + bitDepth - 9, Log2 + 6);
            Assert.Equal(expected, actual);
        }
    }
}
