using System.Runtime.Intrinsics;

using Egami.Formats.Av1;

namespace Egami.Tests.Formats.Av1;

/// <summary>
/// The vector forms of the AV1 decoder's kernels (roadmap 2.4.13) give exactly what the scalar ones give, the 128-bit forms
/// that Arm64 and x86 without AVX2 take included.
/// </summary>
public class Av1SimdTests
{
    public static TheoryData<int> BitDepths() => new() { 8, 10, 12 };

    [Theory]
    [MemberData(nameof(BitDepths))]
    public void InverseTransformVectorsEqualScalar(int bitDepth)
    {
        Assert.SkipUnless(Vector128.IsHardwareAccelerated, "128-bit vectors are not accelerated.");
        Random random = new(bitDepth);
        int[] coeffs = new int[32 * 32];
        ushort[] scalar = new ushort[64 * 64], narrow = new ushort[64 * 64], wide = new ushort[64 * 64];
        int max = (1 << bitDepth) - 1;
        try
        {
            for (int txSize = 0; txSize < Tx.Count; txSize++)
            {
                int w = Av1Tables.TxSizeWide[txSize], h = Av1Tables.TxSizeHigh[txSize];
                int coded = Math.Min(w, 32) * Math.Min(h, 32);
                for (int txType = 0; txType < 16; txType++)
                {
                    if (!Allowed(h, Av1Tables.VtxTab[txType]) || !Allowed(w, Av1Tables.HtxTab[txType]))
                    {
                        continue;
                    }

                    for (int trial = 0; trial < 60; trial++)
                    {
                        // Sparse blocks as coded, dense ones of small and of any size, and the extremes the coefficient reader
                        // clamps to (bitDepth + 8 bits signed).
                        int kind = trial % 4, limit = 1 << (bitDepth + 7);
                        for (int i = 0; i < coded; i++)
                        {
                            coeffs[i] = kind switch
                            {
                                0 => random.Next(6) == 0 ? random.Next(-2000, 2001) : 0,
                                1 => random.Next(-4096, 4097),
                                2 => random.Next(2) == 0 ? -limit : limit - 1,
                                _ => random.Next(-limit, limit),
                            };
                        }

                        for (int i = 0; i < w * h; i++)
                        {
                            scalar[i] = (ushort)random.Next(max + 1);
                        }

                        scalar.AsSpan(0, w * h).CopyTo(narrow);
                        scalar.AsSpan(0, w * h).CopyTo(wide);
                        Av1InverseTransform.UseVectors = false;
                        Av1InverseTransform.Add((int[])coeffs.Clone(), txSize, txType, false, coded, scalar, 0, w, bitDepth);
                        Av1InverseTransform.UseVectors = true;
                        Av1Vectors.UseAvx2 = false;
                        Av1InverseTransform.Add((int[])coeffs.Clone(), txSize, txType, false, coded, narrow, 0, w, bitDepth);
                        Av1Vectors.UseAvx2 = true;
                        Av1InverseTransform.Add((int[])coeffs.Clone(), txSize, txType, false, coded, wide, 0, w, bitDepth);
                        Assert.True(scalar.AsSpan(0, w * h).SequenceEqual(narrow.AsSpan(0, w * h)), $"128-bit: size {txSize} type {txType} kind {kind} " + Diff(scalar, narrow, w * h, w));
                        Assert.True(scalar.AsSpan(0, w * h).SequenceEqual(wide.AsSpan(0, w * h)), $"Wide: size {txSize} type {txType} kind {kind}");
                    }
                }
            }
        }
        finally
        {
            Av1InverseTransform.UseVectors = true;
            Av1Vectors.UseAvx2 = true;
        }
    }

    [Theory]
    [MemberData(nameof(Av1ReconstructionTests.CorpusFiles), MemberType = typeof(Av1ReconstructionTests))]
    public void CorpusOutput128BitEqualsDav1ds(string file) => Narrow(() => new Av1ReconstructionTests().OutputWithFilmGrainEqualsDav1ds(file));

    [Fact]
    public void ExtraOutput128BitEqualsDav1ds() => Narrow(() => new Av1ReconstructionTests().ExtraOutputWithFilmGrainEqualsDav1ds());

    [Theory]
    [MemberData(nameof(Av1ReconstructionTests.Streams), MemberType = typeof(Av1ReconstructionTests))]
    public void StreamOutput128BitEqualsDav1ds(string set, string summary) =>
        Narrow(() => new Av1ReconstructionTests().StreamOutputWithFilmGrainEqualsDav1ds(set, summary));

    [Theory]
    [MemberData(nameof(Av1StreamTests.Vectors), MemberType = typeof(Av1StreamTests))]
    public void Frames128BitEqualLibaoms(string vector) => Narrow(() => new Av1StreamTests().FramesEqualLibaoms(vector));

    /// <summary>
    /// Runs a decoding test on the 128-bit forms; other classes that decode meanwhile take them as well, which give the same
    /// samples.
    /// </summary>
    private static void Narrow(Action test)
    {
        Assert.SkipUnless(Vector128.IsHardwareAccelerated, "128-bit vectors are not accelerated.");
        Av1Vectors.UseAvx2 = false;
        try
        {
            test();
        }
        finally
        {
            Av1Vectors.UseAvx2 = true;
        }
    }

    private static string Diff(ushort[] a, ushort[] b, int n, int w)
    {
        System.Text.StringBuilder sb = new();
        for (int i = 0; i < n; i++)
        {
            if (a[i] != b[i])
            {
                sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"({i % w},{i / w}:{a[i]}/{b[i]}) ");
            }
        }

        return sb.ToString();
    }

    private static bool Allowed(int points, int type) => points <= 16 || (points == 32 && type is 0 or 3) || (points == 64 && type == 0);
}
