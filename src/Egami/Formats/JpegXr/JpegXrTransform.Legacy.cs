namespace Egami.Formats.JpegXr;

/// <summary>
/// The overlap post filters of HD Photo 1.0 streams, which came before T.832: as jxrlib applies them to codec subversion 0.
/// The core transform is T.832's.
/// </summary>
internal static partial class JpegXrTransform
{
    public static void LegacyPost2(ref int a, ref int b)
    {
        b += (a + 4) >> 3;
        a += (b + 2) >> 2;
        b += (a + 4) >> 3;
    }

    public static void LegacyPost2x2(ref int a, ref int b, ref int c, ref int d)
    {
        a += d;
        b += c;
        d -= (a + 1) >> 1;
        c -= (b + 1) >> 1;
        b += (a + 2) >> 2;
        a += (b + 1) >> 1;
        b += (a + 2) >> 2;
        d += (a + 1) >> 1;
        c += (b + 1) >> 1;
        a -= d;
        b -= c;
    }

    public static void LegacyPost4(ref int a, ref int b, ref int c, ref int d)
    {
        a += d;
        b += c;
        d -= (a + 1) >> 1;
        c -= (b + 1) >> 1;
        Rotate1(ref c, ref d);
        d += (a + 1) >> 1;
        c += (b + 1) >> 1;
        a -= d - (((d * 3) + 16) >> 5);
        b -= c - (((c * 3) + 16) >> 5);
        d += ((a * 3) + 8) >> 4;
        c += ((b * 3) + 8) >> 4;
        a += ((d * 3) + 16) >> 5;
        b += ((c * 3) + 16) >> 5;
    }

    private static void LegacyHadamardScale(ref int a, ref int d)
    {
        a += d;
        d = (a >> 1) - d;
        a += (d * 3) >> 3;
        d += (a * 3) >> 4;
    }

    /// <summary>
    /// The first level filter across four blocks. It then takes out of each row of four values a small part of their mean, as
    /// long as that part is below the highpass step <paramref name="step"/> of the macroblock last decoded.
    /// </summary>
    public static void LegacyPost4x4FirstStage(int[] p0, int at0, int[] p1, int at1, int offset, int step, bool noHighpass)
    {
        Span<int> a = p0.AsSpan(at0 + 12, 4);
        Span<int> b = p0.AsSpan(at0 + 72 - offset, 4);
        Span<int> c = p1.AsSpan(at1 + 4, 4);
        Span<int> d = p1.AsSpan(at1 + 64 - offset, 4);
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
            LegacyHadamardScale(ref a[i], ref d[i]);
        }

        for (int i = 0; i < 4; i++)
        {
            Hadamard(ref a[i], ref b[i], ref c[i], ref d[i]);
        }

        for (int i = 0; i < 4; i++)
        {
            int mean = (((a[i] + b[i] + c[i] + d[i]) >> 1) * 595 + 65536) >> 17;
            if ((Math.Abs(mean) < step && step > 20) || noHighpass)
            {
                int other = (a[i] - c[i] - b[i] + d[i]) >> 1;
                int part = mean > 0 ? Math.Max(0, Math.Min(mean, other)) : Math.Min(0, Math.Max(mean, other));
                part >>= 1;
                a[i] -= part;
                d[i] -= part;
                b[i] += part;
                c[i] += part;
            }
        }
    }

    public static void LegacyPost4x4SecondStage(int[] p0, int at0, int[] p1, int at1)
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
        LegacyHadamardScale(ref p0[at0 - 96], ref p1[at1 + 80]);
        LegacyHadamardScale(ref p0[at0 - 32], ref p1[at1 + 16]);
        LegacyHadamardScale(ref p0[at0 - 80], ref p1[at1 + 64]);
        LegacyHadamardScale(ref p0[at0 - 16], ref p1[at1]);
        Hadamard(ref p0[at0 - 96], ref p1[at1 - 112], ref p0[at0 + 96], ref p1[at1 + 80]);
        Hadamard(ref p0[at0 - 32], ref p1[at1 - 48], ref p0[at0 + 32], ref p1[at1 + 16]);
        Hadamard(ref p0[at0 - 80], ref p1[at1 - 128], ref p0[at0 + 112], ref p1[at1 + 64]);
        Hadamard(ref p0[at0 - 16], ref p1[at1 - 64], ref p0[at0 + 48], ref p1[at1]);
    }
}
