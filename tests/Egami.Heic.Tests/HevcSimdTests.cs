using System.Runtime.Intrinsics.X86;

using Egami.Heic.Hevc;
using Egami.Simd;

namespace Egami.Heic.Tests;

/// <summary>
/// The vector forms of the HEVC decoder's kernels (roadmap 2.4.13) give exactly what the scalar ones give: the inverse
/// transforms directly, for any 16-bit input, and the inter prediction, deblocking and SAO through whole pictures decoded with the
/// 128-bit forms on an AVX2 machine, as Arm64 decodes them.
/// </summary>
public class HevcSimdTests
{
    public static TheoryData<int, bool> Sizes() => new() { { 2, true }, { 2, false }, { 3, false }, { 4, false }, { 5, false } };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void InverseTransform128EqualsScalar(int log2, bool dst)
    {
        Assert.SkipUnless(Simd128.IsSupported, "128-bit SIMD is not available.");
        CheckInverse(log2, dst, wide: false);
    }

    [Theory]
    [MemberData(nameof(Sizes))]
    public void InverseTransformAvx2EqualsScalar(int log2, bool dst)
    {
        Assert.SkipUnless(Avx2.IsSupported, "AVX2 is not available.");
        CheckInverse(log2, dst, wide: true);
    }

    [Fact]
    public void BoundaryStrengthsAvx2EqualScalar()
    {
        Assert.SkipUnless(Avx2.IsSupported, "AVX2 is not available.");

        // A decoded picture's size and block arrays, filled with random side information.
        string[] parts = HevcDecodeTests.Items().First().Data.Split('#');
        HevcPicture picture = HevcDecoder.Decode(HevcTestFiles.ItemNals(parts[0], uint.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture)),
            SafetyLimits.Default, out _, 1, TestContext.Current.CancellationToken);
        Random random = new(1);
        int w4 = picture.Width4, blocks = w4 * picture.Height4;
        byte[] scalar = new byte[w4], vector = new byte[w4];
        for (int trial = 0; trial < 200; trial++)
        {
            // Few pictures and vectors close together, so that every case of 8.7.2.4 comes up, with the extremes now and then.
            for (int b = 0; b < blocks; b++)
            {
                picture.Flags[b] = (byte)random.Next(256);
                picture.PredFlags[b] = (byte)(trial % 2 == 0 ? random.Next(4) : random.Next(1, 4));
                for (int list = 0; list < 2; list++)
                {
                    picture.RefId[list][b] = random.Next(3);
                    picture.Mv[list][b] = (Component(random) & 0xFFFF) | (Component(random) << 16);
                }
            }

            foreach (bool vertical in (ReadOnlySpan<bool>)[true, false])
            {
                int y4 = random.Next(1, picture.Height4);
                int first = (y4 * w4) + (vertical ? 2 : 0), count = vertical ? (w4 - 1) >> 1 : w4;
                HevcLoopFilter.Strengths(picture, vertical, first, count, scalar, wide: false);
                HevcLoopFilter.Strengths(picture, vertical, first, count, vector, wide: true);
                Assert.Equal(scalar.AsSpan(0, count), vector.AsSpan(0, count));
            }
        }

        static int Component(Random random) =>
            random.Next(16) == 0 ? (random.Next(2) == 0 ? short.MinValue : short.MaxValue) : random.Next(-5, 6);
    }

    private static void CheckInverse(int log2, bool dst, bool wide)
    {
        int n = 1 << log2;
        Random random = new((log2 * 2) + (dst ? 1 : 0));
        int[] coefficients = new int[n * n], copy = new int[n * n];
        int[] scalar = new int[n * n], vector = new int[n * n];
        short[] scratch = new short[32 * 32];
        foreach (int bitDepth in (ReadOnlySpan<int>)[8, 10, 12])
        {
            for (int trial = 0; trial < 3000; trial++)
            {
                // Sparse blocks as coded, dense ones, and the 16-bit extremes the scaling clips to.
                int lastRow = random.Next(n), lastColumn = random.Next(n);
                int kind = trial % 4;
                Array.Clear(coefficients);
                for (int y = 0; y <= lastRow; y++)
                {
                    for (int x = 0; x <= lastColumn; x++)
                    {
                        coefficients[(y * n) + x] = kind switch
                        {
                            0 => random.Next(4) == 0 ? random.Next(-300, 301) : 0,
                            1 => random.Next(-4096, 4097),
                            2 => random.Next(2) == 0 ? short.MinValue : short.MaxValue,
                            _ => random.Next(short.MinValue, short.MaxValue + 1),
                        };
                    }
                }

                coefficients.CopyTo(copy, 0);
                Array.Fill(scalar, 12345);
                Array.Fill(vector, -12345);
                HevcTransform.InverseScalar(coefficients, scalar, log2, bitDepth, dst, lastRow, lastColumn);
                HevcTransform.InverseVectors(copy, vector, scratch, log2, bitDepth, dst, lastRow, lastColumn, wide);
                Assert.Equal(scalar, vector);
            }
        }
    }

    [Theory]
    [MemberData(nameof(HevcDecodeTests.Items), MemberType = typeof(HevcDecodeTests))]
    public void Decodes128BitFormsBitExactToHm(string key)
    {
        Assert.SkipUnless(Simd128.IsSupported, "128-bit SIMD is not available.");

        // Other classes that decode meanwhile take the 128-bit forms as well, which give the same pictures.
        HevcInter.UseAvx2 = false;
        try
        {
            new HevcDecodeTests().DecodesBitExactToHm(key);
        }
        finally
        {
            HevcInter.UseAvx2 = Avx2.IsSupported;
        }
    }
}
