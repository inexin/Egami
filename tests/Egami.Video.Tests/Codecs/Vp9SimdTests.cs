using Egami.Simd;
using Egami.Video.Codecs.Vp9;

namespace Egami.Video.Tests.Codecs;

/// <summary>The VP9 decoder's vector kernels against its scalar ones: the 128-bit forms that run on Arm64 and on x86 without AVX2.</summary>
public class Vp9SimdTests
{
    public static TheoryData<int, int> Transforms => new()
    {
        { 0, 0 }, { 0, 1 }, { 0, 2 }, { 0, 3 },
        { 1, 0 }, { 1, 1 }, { 1, 2 }, { 1, 3 },
        { 2, 0 }, { 2, 1 }, { 2, 2 }, { 2, 3 },
        { 3, 0 },
    };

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
                foreach (bool useWide in Vp9TransformSimd.IsSupported ? new[] { false, true } : [false])
                {
                    Vp9TransformSimd.UseWide = useWide;
                    byte[] actual = [.. prediction];
                    Vp9Transform.InverseAdd<byte>(coefficients, actual, n, txSize, txType, eob, 8);
                    Assert.Equal(expected.Select(v => (byte)v), actual);
                }
            }
        }
        finally
        {
            Vp9TransformSimd.UseWide = wide;
        }
    }
}
