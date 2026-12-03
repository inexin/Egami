using Egami.Heic.Hevc;
using Egami.Video.Codecs.Hevc.Encoder;

namespace Egami.Video.Hevc.Tests;

/// <summary>The motion search's 8-bit kernels give exactly the sums of the general ones.</summary>
public sealed class SearchKernelTests
{
    [Theory]
    [InlineData(8, 8)]
    [InlineData(16, 8)]
    [InlineData(8, 16)]
    [InlineData(16, 16)]
    [InlineData(32, 16)]
    [InlineData(32, 32)]
    [InlineData(64, 16)]
    [InlineData(64, 64)]
    [InlineData(8, 4)]
    [InlineData(4, 8)]
    public void NarrowKernelsMatchTheWideOnes(int w, int h)
    {
        Random random = new(w * 100 + h);
        const int Stride = 80;
        ushort[] a = new ushort[Stride * 70], b = new ushort[Stride * 70];
        for (int i = 0; i < a.Length; i++)
        {
            (a[i], b[i]) = ((ushort)random.Next(256), (ushort)random.Next(256));
        }

        // Extremes too: the largest differences the 16-bit lanes must hold.
        for (int i = 0; i < Stride * 8; i++)
        {
            (a[i], b[i]) = ((i & 1) == 0 ? (ushort)255 : (ushort)0, (i & 1) == 0 ? (ushort)0 : (ushort)255);
        }

        byte[] a8 = HevcReference.Bytes(a), b8 = HevcReference.Bytes(b);
        foreach (int at in (int[])[0, 3, Stride + 5])
        {
            Assert.Equal(HevcMotionSearch.Satd(a, at, Stride, b, at + 1, Stride, w, h), HevcMotionSearch.Satd(a, at, Stride, b, at + 1, Stride, w, h, true));
            if ((w & 7) == 0)
            {
                Assert.Equal(HevcMotionSearch.Sad(a, at, Stride, b, at + 2, Stride, w, h), HevcMotionSearch.Sad8(a8, at, Stride, b8, at + 2, Stride, w, h));
            }
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void NarrowTrialQuantizationMatchesTheScalarOne(int log2)
    {
        Assert.SkipUnless(System.Runtime.Intrinsics.X86.Sse41.IsSupported || System.Runtime.Intrinsics.Arm.AdvSimd.Arm64.IsSupported, "No 128-bit SIMD here.");
        int count = 1 << (2 * log2);
        Random random = new(log2);
        int[] coefficients = new int[count], expected = new int[count], actual = new int[count];
        for (int round = 0; round < 300; round++)
        {
            // Mostly small coefficients, as residuals give, some large; a coefficient's magnitude fits 16 bits.
            for (int i = 0; i < count; i++)
            {
                coefficients[i] = round == 0 ? 32767 : random.Next(-32767, 32768) >> random.Next(4, 16);
            }

            int bitDepth = (round & 1) == 0 ? 8 : 10, qp = random.Next(52);
            int scale = HevcForward.QuantScale[qp % 6], shift = HevcForward.QuantShift(qp, log2, bitDepth);
            long offset = 85L << (shift - 9);
            int last = HevcCtuSearch.QuantizeScalar(coefficients, expected, count, log2, scale, offset, shift, out double saved);
            Assert.Equal(last, HevcCtuSearch.QuantizeNarrow(coefficients, actual, count, log2, scale, (int)offset, shift, out double narrowSaved));
            Assert.Equal(expected, actual);
            Assert.Equal(saved, narrowSaved);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Avx512TrialQuantizationMatchesTheAvx2One(int log2)
    {
        Assert.SkipUnless(HevcCtuSearch.Avx512, "No AVX-512 here (Intel SDE runs it on machines without).");
        int count = 1 << (2 * log2);
        Random random = new(log2 + 10);
        int[] coefficients = new int[count], expected = new int[count], actual = new int[count];
        for (int round = 0; round < 300; round++)
        {
            for (int i = 0; i < count; i++)
            {
                coefficients[i] = round == 0 ? 32767 : random.Next(-32767, 32768) >> random.Next(4, 16);
            }

            int bitDepth = (round & 1) == 0 ? 8 : 10, qp = random.Next(52);
            int scale = HevcForward.QuantScale[qp % 6], shift = HevcForward.QuantShift(qp, log2, bitDepth);
            int offset = (int)(85L << (shift - 9));
            int last = HevcCtuSearch.QuantizeAvx2(coefficients, expected, count, log2, scale, offset, shift, out double saved);
            Assert.Equal(last, HevcCtuSearch.QuantizeAvx512(coefficients, actual, count, log2, scale, offset, shift, out double wideSaved));
            Assert.Equal(expected, actual);
            Assert.Equal(BitConverter.DoubleToInt64Bits(saved), BitConverter.DoubleToInt64Bits(wideSaved));
        }
    }
}
