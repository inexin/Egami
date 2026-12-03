using Egami.Simd;
using Egami.Video.Codecs.Vp9;

namespace Egami.Video.Tests.Codecs;

/// <summary>
/// The VP9 codec's vector kernels against its scalar ones: the 128-bit forms that run on Arm64 and on x86 without AVX2, and the
/// AVX-512 forms where the CPU has it (Intel SDE runs them on machines without).
/// </summary>
public class Vp9SimdTests
{
    public static TheoryData<int, int> Transforms => new()
    {
        { 0, 0 }, { 0, 1 }, { 0, 2 }, { 0, 3 },
        { 1, 0 }, { 1, 1 }, { 1, 2 }, { 1, 3 },
        { 2, 0 }, { 2, 1 }, { 2, 2 }, { 2, 3 },
        { 3, 0 },
    };

    /// <summary>The vector forms here: 128-bit, 256-bit and, with AVX-512, 512-bit for the 16x16 and 32x32 sizes.</summary>
    private static (bool UseWide, bool Use512)[] Modes()
    {
        List<(bool, bool)> modes = [(false, false)];
        if (Vp9TransformSimd.IsSupported)
        {
            modes.Add((true, false));
            if (System.Runtime.Intrinsics.X86.Avx512BW.IsSupported && System.Runtime.Intrinsics.Vector512.IsHardwareAccelerated)
            {
                modes.Add((true, true));
            }
        }

        return [.. modes];
    }

    [Theory]
    [MemberData(nameof(Transforms))]
    public void InverseTransformsMatchTheScalarOnes(int txSize, int txType)
    {
        Assert.SkipUnless(Simd128.IsSupported, "No 128-bit SIMD here.");
        int n = 4 << txSize;
        int[] coefficients = new int[n * n];
        byte[] prediction = new byte[n * n];
        uint seed = (uint)((txSize * 4) + txType + 1);
        bool wide = Vp9TransformSimd.UseWide;
        bool wide512 = Vp9TransformSimd.Use512;
        try
        {
            for (int round = 0; round < 60; round++)
            {
                for (int i = 0; i < coefficients.Length; i++)
                {
                    seed = (seed * 1664525) + 1013904223;
                    prediction[i] = (byte)(seed >> 24);

                    // Dense, sparse (most rows zero, as most blocks are) and DC-only blocks, with large values too.
                    int value = ((int)(seed >> 20) % 4096) - 2048;
                    coefficients[i] = (round % 3) switch
                    {
                        0 => value,
                        1 => i / n < 2 && i % n < 3 ? value * 4 : 0,
                        _ => i == 0 ? value * 8 : 0,
                    };
                }

                int eob = round % 3 == 2 ? 1 : n * n;
                ushort[] expected = [.. prediction.Select(p => (ushort)p)];
                Vp9Transform.InverseAdd<ushort>(coefficients, expected, n, txSize, txType, eob, 8);
                foreach ((bool useWide, bool use512) in Modes())
                {
                    Vp9TransformSimd.UseWide = useWide;
                    Vp9TransformSimd.Use512 = use512;
                    byte[] actual = [.. prediction];
                    Vp9Transform.InverseAdd<byte>(coefficients, actual, n, txSize, txType, eob, 8);
                    Assert.Equal(expected.Select(v => (byte)v), actual);
                }
            }
        }
        finally
        {
            Vp9TransformSimd.UseWide = wide;
            Vp9TransformSimd.Use512 = wide512;
        }
    }

    [Theory]
    [MemberData(nameof(Transforms))]
    public void ForwardTransformsMatchTheScalarOnes(int txSize, int txType)
    {
        Assert.SkipUnless(Simd128.IsSupported, "No 128-bit SIMD here.");
        int n = 4 << txSize;
        short[] residual = new short[n * n];
        int[] expected = new int[n * n], actual = new int[n * n];
        Random random = new((txSize * 4) + txType);
        bool wide = Vp9TransformSimd.UseWide;
        bool wide512 = Vp9TransformSimd.Use512;
        try
        {
            for (int round = 0; round < 60; round++)
            {
                for (int i = 0; i < residual.Length; i++)
                {
                    residual[i] = round switch
                    {
                        0 => 255,
                        1 => (short)(((i + (i / n)) & 1) == 0 ? 255 : -255),
                        _ => (short)(random.Next(-255, 256) >> random.Next(8)),
                    };
                }

                Vp9Transform.Forward(residual, n, expected, txSize, txType, txSize == Vp9Tables.Tx32x32);
                foreach ((bool useWide, bool use512) in Modes())
                {
                    Vp9TransformSimd.UseWide = useWide;
                    Vp9TransformSimd.Use512 = use512;
                    Vp9TransformSimd.Forward(residual, n, actual, txSize, txType);
                    Assert.Equal(expected, actual);
                }
            }
        }
        finally
        {
            Vp9TransformSimd.UseWide = wide;
            Vp9TransformSimd.Use512 = wide512;
        }
    }

    [Theory]
    [InlineData(4, 4)]
    [InlineData(8, 8)]
    [InlineData(8, 16)]
    [InlineData(16, 16)]
    [InlineData(32, 8)]
    [InlineData(32, 32)]
    [InlineData(64, 32)]
    [InlineData(64, 64)]
    public void EncoderKernelsMatchTheScalarOnes(int w, int h)
    {
        const int Stride = 80;
        Random random = new((w * 100) + h);
        byte[] a = new byte[Stride * 70], b = new byte[Stride * 70];
        short[] residual = new short[w * h];
        for (int round = 0; round < 20; round++)
        {
            random.NextBytes(a);
            random.NextBytes(b);
            if (round == 0)
            {
                Array.Fill(a, (byte)255);
                Array.Clear(b);
            }

            ushort[] a16 = [.. a.Select(v => (ushort)v)], b16 = [.. b.Select(v => (ushort)v)];
            int at = random.Next(4), atB = random.Next(4);
            Assert.Equal(Vp9EncoderSimd.Sse(a16, at, Stride, b16, atB, Stride, w, h), Vp9EncoderSimd.Sse(a, at, Stride, b, atB, Stride, w, h));
            Assert.Equal(Vp9EncoderSimd.Sad(a16, at, Stride, b16, atB, Stride, w, h), Vp9EncoderSimd.Sad(a, at, Stride, b, atB, Stride, w, h));
            Vp9EncoderSimd.Subtract(a, at, Stride, b, atB, Stride, residual, w, h);
            long squares = 0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int d = a[at + (y * Stride) + x] - b[atB + (y * Stride) + x];
                    Assert.Equal(d, residual[(y * w) + x]);
                    squares += d * d;
                }
            }

            Assert.Equal(squares, Vp9EncoderSimd.SumSquares(residual));
        }
    }

    [Theory]
    [InlineData(4, 8)]
    [InlineData(8, 8)]
    [InlineData(16, 16)]
    [InlineData(32, 16)]
    [InlineData(32, 32)]
    [InlineData(64, 32)]
    [InlineData(64, 64)]
    public void ConvolutionMatchesTheFilterDefinition(int w, int h)
    {
        Assert.SkipUnless(Vp9ConvolveSimd.IsSupported, "No 128-bit SIMD here.");
        const int Stride = 96;
        Random random = new((w * 100) + h);
        byte[] src = new byte[Stride * 80];
        byte[] mid = new byte[64 * 80 * 4], temp = new byte[64 * 64];
        short[][] tables = [Vp9Tables.SubPelFilters8, Vp9Tables.SubPelFilters8S, Vp9Tables.SubPelFilters8Lp, Vp9Tables.BilinearFilters];
        for (int round = 0; round < 24; round++)
        {
            random.NextBytes(src);
            short[] kernel = tables[round % tables.Length];
            int x0Q4 = random.Next(16), y0Q4 = round % 5 == 0 ? 0 : random.Next(16);
            bool average = (round & 1) == 1;
            int at = (4 * Stride) + 4 + random.Next(8);
            byte[] start = new byte[64 * 64];
            random.NextBytes(start);
            byte[] expected = [.. start], actual = [.. start];
            Reference(src, at, Stride, expected, 64, x0Q4, y0Q4, w, h, average, kernel);
            Vp9ConvolveSimd.Predict(src, at, Stride, actual, 0, 64, x0Q4, y0Q4, w, h, average, kernel, mid, temp);
            Assert.Equal(expected, actual);
        }
    }

    /// <summary>The 8-tap filter as the VP9 spec states it: horizontal then vertical, each rounded by 7 bits and clamped.</summary>
    private static void Reference(byte[] src, int at, int stride, byte[] dst, int dstStride, int x0Q4, int y0Q4, int w, int h, bool average,
        short[] kernel)
    {
        int[] mid = new int[(h + 7) * w];
        for (int y = 0; y < h + 7; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int p = at + ((y - 3) * stride) + x;
                int sum = 0;
                for (int k = 0; k < 8; k++)
                {
                    sum += kernel[(x0Q4 * 8) + k] * src[p - 3 + k];
                }

                mid[(y * w) + x] = x0Q4 == 0 ? src[p] : Math.Clamp((sum + 64) >> 7, 0, 255);
            }
        }

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int sum = 0;
                for (int k = 0; k < 8; k++)
                {
                    sum += kernel[(y0Q4 * 8) + k] * mid[((y + k) * w) + x];
                }

                int value = y0Q4 == 0 ? mid[((y + 3) * w) + x] : Math.Clamp((sum + 64) >> 7, 0, 255);
                ref byte d = ref dst[(y * dstStride) + x];
                d = average ? (byte)((d + value + 1) >> 1) : (byte)value;
            }
        }
    }
}
