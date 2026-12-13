using System.Runtime.Intrinsics;

namespace Egami.Formats.JpegXr;

/// <summary>
/// T.832's inverse core transform (IPCT, clause 9.9.6) and overlap post filters (IPOT, clause 9.9.7), as lifting steps on
/// integers. Buffers hold macroblocks in the transform's own order.
/// </summary>
internal static partial class JpegXrTransform
{
    private static void Butterfly(ref int a, ref int b, ref int c, ref int d)
    {
        int held = c;
        a += d;
        b -= held;
        int t = (a - b) >> 1;
        c = t - d;
        d = t - held;
        a -= d;
        b += c;
    }

    private static void ButterflyUp(ref int a, ref int b, ref int c, ref int d)
    {
        int held = c;
        a += d;
        b -= held;
        int t = (a - b + 1) >> 1;
        c = t - d;
        d = t - held;
        a -= d;
        b += c;
    }

    /// <summary>The 2x2 transform of a subsampled chroma's lowpass, scaled by 2 in scaled mode.</summary>
    public static void SecondStageChroma(int[] p, int a, int b, int c, int d, bool scaled)
    {
        Butterfly(ref p[a], ref p[b], ref p[c], ref p[d]);
        if (scaled)
        {
            p[a] *= 2;
            p[b] *= 2;
            p[c] *= 2;
            p[d] *= 2;
        }
    }

    // Rotations by -pi/8.
    private static void Rotate1(ref int a, ref int b)
    {
        a -= (b + 1) >> 1;
        b += (a + 1) >> 1;
    }

    private static void Rotate2(ref int a, ref int b)
    {
        a -= ((b * 3) + 4) >> 3;
        b += ((a * 3) + 4) >> 3;
    }

    private static void InverseOdd(ref int a, ref int b, ref int c, ref int d)
    {
        b += d;
        a -= c;
        d -= b >> 1;
        c += (a + 1) >> 1;
        Rotate2(ref a, ref b);
        Rotate2(ref c, ref d);
        c -= (b + 1) >> 1;
        d = ((a + 1) >> 1) - d;
        b += c;
        a -= d;
    }

    private static void InverseOddOdd(ref int a, ref int b, ref int c, ref int d)
    {
        d += a;
        c -= b;
        int t1 = d >> 1;
        a -= t1;
        int t2 = c >> 1;
        b += t2;
        a -= ((b * 3) + 3) >> 3;
        b += ((a * 3) + 3) >> 2;
        a -= ((b * 3) + 4) >> 3;
        b -= t2;
        a += t1;
        c += b;
        d -= a;
        b = -b;
        c = -c;
    }

    private static void InverseOddOddPost(ref int a, ref int b, ref int c, ref int d)
    {
        d += a;
        c -= b;
        int t1 = d >> 1;
        a -= t1;
        int t2 = c >> 1;
        b += t2;
        a -= ((b * 3) + 6) >> 3;
        b += ((a * 3) + 2) >> 2;
        a -= ((b * 3) + 4) >> 3;
        b -= t2;
        a += t1;
        c += b;
        d -= a;
    }

    /// <summary>The inverse transform of one 4x4 block of 16 coefficients.</summary>
    public static void FirstStage(int[] buffer, int at)
    {
        Span<int> p = buffer.AsSpan(at, 16);
        ButterflyUp(ref p[0], ref p[1], ref p[2], ref p[3]);
        InverseOdd(ref p[5], ref p[4], ref p[7], ref p[6]);
        InverseOdd(ref p[10], ref p[8], ref p[11], ref p[9]);
        InverseOddOdd(ref p[15], ref p[14], ref p[13], ref p[12]);
        Butterfly(ref p[0], ref p[4], ref p[8], ref p[12]);
        Butterfly(ref p[1], ref p[5], ref p[9], ref p[13]);
        Butterfly(ref p[2], ref p[6], ref p[10], ref p[14]);
        Butterfly(ref p[3], ref p[7], ref p[11], ref p[15]);
    }

    /// <summary>The inverse transform of a macroblock's 4x4 lowpass coefficients, one per 4x4 block.</summary>
    public static void SecondStage(int[] buffer, int at)
    {
        Span<int> p = buffer.AsSpan(at, 256);
        InverseOdd(ref p[32], ref p[48], ref p[96], ref p[112]);
        InverseOdd(ref p[128], ref p[192], ref p[144], ref p[208]);
        InverseOddOdd(ref p[160], ref p[224], ref p[176], ref p[240]);
        ButterflyUp(ref p[0], ref p[64], ref p[16], ref p[80]);
        Butterfly(ref p[0], ref p[192], ref p[48], ref p[240]);
        Butterfly(ref p[64], ref p[128], ref p[112], ref p[176]);
        Butterfly(ref p[16], ref p[208], ref p[32], ref p[224]);
        Butterfly(ref p[80], ref p[144], ref p[96], ref p[160]);
    }

    public static void Post2(ref int a, ref int b)
    {
        b += (a + 2) >> 2;
        a += (b + 1) >> 1;
        a += b >> 5;
        a += b >> 9;
        a += b >> 13;
        b += (a + 2) >> 2;
    }

    public static void Post2x2(ref int a, ref int b, ref int c, ref int d)
    {
        a += d;
        b += c;
        d -= (a + 1) >> 1;
        c -= (b + 1) >> 1;
        Post2(ref a, ref b);
        d += (a + 1) >> 1;
        c += (b + 1) >> 1;
        a -= d;
        b -= c;
    }

    public static void Post4(ref int a, ref int b, ref int c, ref int d)
    {
        a += d;
        b += c;
        d -= (a + 1) >> 1;
        c -= (b + 1) >> 1;
        HadamardScaleEdge(ref a, ref d);
        HadamardScaleEdge(ref b, ref c);
        Rotate1(ref c, ref d);
        d += (a + 1) >> 1;
        c += (b + 1) >> 1;
        a -= d;
        b -= c;
    }

    private static void HadamardScale(ref int a, ref int d)
    {
        a += d;
        d = (a >> 1) - d;
        a += (d * 3) >> 3;
        d += (a * 3) >> 4;
        d += a >> 7;
        d -= a >> 10;
    }

    private static void HadamardScaleEdge(ref int a, ref int d)
    {
        HadamardScale(ref a, ref d);
        a += ((d * 3) + 4) >> 3;
        d -= a >> 1;
        a += d;
        d = -d;
    }

    private static void Hadamard(ref int a, ref int b, ref int c, ref int d)
    {
        b -= c;
        a += ((d * 3) + 4) >> 3;
        d -= b >> 1;
        c = ((a - b) >> 1) - c;
        int third = c;
        c = d;
        d = third;
        a -= third;
        b += c;
    }

    /// <summary>
    /// The first level overlap filter across four blocks, two from <paramref name="p0"/> and two from <paramref name="p1"/>;
    /// <paramref name="offset"/> is 32 for 4:2:0 chroma, whose blocks are closer.
    /// </summary>
    public static void Post4x4FirstStage(int[] p0, int at0, int[] p1, int at1, int offset)
    {
        Span<int> a = p0.AsSpan(at0 + 12, 4);
        Span<int> b = p0.AsSpan(at0 + 72 - offset, 4);
        Span<int> c = p1.AsSpan(at1 + 4, 4);
        Span<int> d = p1.AsSpan(at1 + 64 - offset, 4);
        if (Vector128.IsHardwareAccelerated)
        {
            Post4x4Vectorized(ref a[0], ref b[0], ref c[0], ref d[0]);
            return;
        }

        for (int i = 0; i < 4; i++)
        {
            Butterfly(ref a[i], ref b[i], ref c[i], ref d[i]);
        }

        InverseOddOddPost(ref d[0], ref d[1], ref d[2], ref d[3]);
        Rotate1(ref c[2], ref c[3]);
        Rotate1(ref c[0], ref c[1]);
        Rotate1(ref b[1], ref b[3]);
        Rotate1(ref b[0], ref b[2]);
        for (int i = 0; i < 4; i++)
        {
            HadamardScale(ref a[i], ref d[i]);
        }

        for (int i = 0; i < 4; i++)
        {
            Hadamard(ref a[i], ref b[i], ref c[i], ref d[i]);
        }
    }

    /// <summary>The second level overlap filter across the lowpass coefficients of four macroblocks.</summary>
    public static void Post4x4SecondStage(int[] p0, int at0, int[] p1, int at1)
    {
        Butterfly(ref p0[at0 - 96], ref p0[at0 + 96], ref p1[at1 - 112], ref p1[at1 + 80]);
        Butterfly(ref p0[at0 - 32], ref p0[at0 + 32], ref p1[at1 - 48], ref p1[at1 + 16]);
        Butterfly(ref p0[at0 - 80], ref p0[at0 + 112], ref p1[at1 - 128], ref p1[at1 + 64]);
        Butterfly(ref p0[at0 - 16], ref p0[at0 + 48], ref p1[at1 - 64], ref p1[at1]);
        InverseOddOddPost(ref p1[at1], ref p1[at1 + 64], ref p1[at1 + 16], ref p1[at1 + 80]);
        Rotate1(ref p0[at0 + 48], ref p0[at0 + 32]);
        Rotate1(ref p0[at0 + 112], ref p0[at0 + 96]);
        Rotate1(ref p1[at1 - 64], ref p1[at1 - 128]);
        Rotate1(ref p1[at1 - 48], ref p1[at1 - 112]);
        HadamardScale(ref p0[at0 - 96], ref p1[at1 + 80]);
        HadamardScale(ref p0[at0 - 32], ref p1[at1 + 16]);
        HadamardScale(ref p0[at0 - 80], ref p1[at1 + 64]);
        HadamardScale(ref p0[at0 - 16], ref p1[at1]);
        Hadamard(ref p0[at0 - 96], ref p1[at1 - 112], ref p0[at0 + 96], ref p1[at1 + 80]);
        Hadamard(ref p0[at0 - 32], ref p1[at1 - 48], ref p0[at0 + 32], ref p1[at1 + 16]);
        Hadamard(ref p0[at0 - 80], ref p1[at1 - 128], ref p0[at0 + 112], ref p1[at1 + 64]);
        Hadamard(ref p0[at0 - 16], ref p1[at1 - 64], ref p0[at0 + 48], ref p1[at1]);
    }
}
