namespace Egami.ContentCredentials;

/// <summary>
/// Verification of ML-DSA signatures (FIPS 204), the pure variant with an empty context, as COSE (RFC 9964) and X.509
/// (RFC 9881) use it. Only public values are handled, so nothing here needs constant time.
/// </summary>
internal static class MlDsaVerifier
{
    private const int Q = 8380417;
    private const int D = 13;
    private const int N = 256;

    private static readonly int[] Zetas = CreateZetas();

    /// <summary>Verifies a signature with a public key of parameter set 44, 65 or 87.</summary>
    internal static bool Verify(int parameterSet, ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature) =>
        // M' = 0 (pure), the context length 0, then the message (algorithm 3).
        VerifyInternal(parameterSet, publicKey, [0, 0], message, signature);

    /// <summary>
    /// ML-DSA.Verify_internal (algorithm 8) on the formatted message <paramref name="prefix"/> followed by
    /// <paramref name="message"/>.
    /// </summary>
    internal static bool VerifyInternal(
        int parameterSet, ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
    {
        // FIPS 204, table 1.
        (int k, int l, int tau, int lambda, int gamma1Bits, int gamma2, int eta, int omega) = parameterSet switch
        {
            44 => (4, 4, 39, 128, 17, (Q - 1) / 88, 2, 80),
            65 => (6, 5, 49, 192, 19, (Q - 1) / 32, 4, 55),
            87 => (8, 7, 60, 256, 19, (Q - 1) / 32, 2, 75),
            _ => throw new ArgumentOutOfRangeException(nameof(parameterSet)),
        };
        int beta = tau * eta;
        int gamma1 = 1 << gamma1Bits;
        int zBytes = 32 * (gamma1Bits + 1);
        int hashLength = lambda / 4;
        if (publicKey.Length != 32 + (320 * k) || signature.Length != hashLength + (l * zBytes) + omega + k)
        {
            return false;
        }

        // sigDecode (algorithm 27): the commitment hash, z, and the hints.
        ReadOnlySpan<byte> challenge = signature[..hashLength];
        int[][] z = new int[l][];
        for (int i = 0; i < l; i++)
        {
            z[i] = Unpack(signature.Slice(hashLength + (i * zBytes), zBytes), gamma1Bits + 1);
            for (int j = 0; j < N; j++)
            {
                int value = gamma1 - z[i][j];
                if (Math.Abs(value) >= gamma1 - beta)
                {
                    return false;
                }

                z[i][j] = value < 0 ? value + Q : value;
            }
        }

        if (!TryUnpackHints(signature[^(omega + k)..], k, omega, out bool[][] hints))
        {
            return false;
        }

        Span<byte> tr = stackalloc byte[64];
        Shake.Create256().Absorb(publicKey).Squeeze(tr);
        Span<byte> mu = stackalloc byte[64];
        Shake.Create256().Absorb(tr).Absorb(prefix).Absorb(message).Squeeze(mu);

        int[] c = SampleInBall(challenge, tau);
        Ntt(c);
        foreach (int[] polynomial in z)
        {
            Ntt(polynomial);
        }

        int alpha = 2 * gamma2;
        int buckets = (Q - 1) / alpha;
        int w1Bits = buckets == 44 ? 6 : 4;
        byte[] w1 = new byte[k * N * w1Bits / 8];
        Span<byte> seed = stackalloc byte[34];
        publicKey[..32].CopyTo(seed);
        int[] w = new int[N];
        for (int row = 0; row < k; row++)
        {
            Array.Clear(w);
            for (int column = 0; column < l; column++)
            {
                seed[32] = (byte)column;
                seed[33] = (byte)row;
                MultiplyAdd(w, RejNttPoly(seed), z[column]);
            }

            int[] t1 = Unpack(publicKey.Slice(32 + (320 * row), 320), 10);
            for (int j = 0; j < N; j++)
            {
                t1[j] <<= D;
            }

            Ntt(t1);
            for (int j = 0; j < N; j++)
            {
                w[j] = (int)((w[j] - ((long)c[j] * t1[j]) % Q + Q) % Q);
            }

            InverseNtt(w);
            for (int j = 0; j < N; j++)
            {
                int high = UseHint(hints[row][j], w[j], alpha, buckets);
                int bit = ((row * N) + j) * w1Bits;
                for (int b = 0; b < w1Bits; b++, bit++)
                {
                    w1[bit >> 3] |= (byte)(((high >> b) & 1) << (bit & 7));
                }
            }
        }

        Span<byte> expected = stackalloc byte[64];
        Shake.Create256().Absorb(mu).Absorb(w1).Squeeze(expected[..hashLength]);
        return expected[..hashLength].SequenceEqual(challenge);
    }

    private static int[] CreateZetas()
    {
        // zetas[m] = 1753^BitRev8(m) mod q (algorithm 41).
        int[] zetas = new int[N];
        for (int m = 0; m < N; m++)
        {
            int reversed = 0;
            for (int bit = 0; bit < 8; bit++)
            {
                reversed |= ((m >> bit) & 1) << (7 - bit);
            }

            long power = 1;
            for (int i = 0; i < reversed; i++)
            {
                power = power * 1753 % Q;
            }

            zetas[m] = (int)power;
        }

        return zetas;
    }

    private static void Ntt(int[] w)
    {
        int m = 0;
        for (int length = 128; length >= 1; length >>= 1)
        {
            for (int start = 0; start < N; start += 2 * length)
            {
                long zeta = Zetas[++m];
                for (int j = start; j < start + length; j++)
                {
                    int t = (int)(zeta * w[j + length] % Q);
                    w[j + length] = (w[j] - t + Q) % Q;
                    w[j] = (w[j] + t) % Q;
                }
            }
        }
    }

    private static void InverseNtt(int[] w)
    {
        int m = N;
        for (int length = 1; length < N; length <<= 1)
        {
            for (int start = 0; start < N; start += 2 * length)
            {
                long zeta = Q - Zetas[--m];
                for (int j = start; j < start + length; j++)
                {
                    int t = w[j];
                    w[j] = (t + w[j + length]) % Q;
                    w[j + length] = (int)(zeta * ((t - w[j + length] + Q) % Q) % Q);
                }
            }
        }

        // 8347681 is the inverse of 256 modulo q (algorithm 42).
        for (int j = 0; j < N; j++)
        {
            w[j] = (int)(8347681L * w[j] % Q);
        }
    }

    private static void MultiplyAdd(int[] sum, int[] a, int[] b)
    {
        for (int j = 0; j < N; j++)
        {
            sum[j] = (int)((sum[j] + ((long)a[j] * b[j])) % Q);
        }
    }

    // SimpleBitUnpack and the first half of BitUnpack (algorithms 18 and 19): 256 values of the width, lowest bit first.
    private static int[] Unpack(ReadOnlySpan<byte> data, int width)
    {
        int[] values = new int[N];
        ulong buffer = 0;
        int bits = 0;
        int next = 0;
        for (int i = 0; i < N; i++)
        {
            while (bits < width)
            {
                buffer |= (ulong)data[next++] << bits;
                bits += 8;
            }

            values[i] = (int)(buffer & ((1UL << width) - 1));
            buffer >>= width;
            bits -= width;
        }

        return values;
    }

    // HintBitUnpack (algorithm 21), with its checks that there is one encoding.
    private static bool TryUnpackHints(ReadOnlySpan<byte> data, int k, int omega, out bool[][] hints)
    {
        hints = new bool[k][];
        int index = 0;
        for (int i = 0; i < k; i++)
        {
            hints[i] = new bool[N];
            int end = data[omega + i];
            if (end < index || end > omega)
            {
                return false;
            }

            for (int first = index; index < end; index++)
            {
                if (index > first && data[index - 1] >= data[index])
                {
                    return false;
                }

                hints[i][data[index]] = true;
            }
        }

        return !data[index..omega].ContainsAnyExcept((byte)0);
    }

    // SampleInBall (algorithm 29).
    private static int[] SampleInBall(ReadOnlySpan<byte> seed, int tau)
    {
        Shake shake = Shake.Create256().Absorb(seed);
        Span<byte> signs = stackalloc byte[8];
        shake.Squeeze(signs);
        ulong bits = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(signs);
        int[] c = new int[N];
        Span<byte> next = stackalloc byte[1];
        for (int i = N - tau; i < N; i++)
        {
            do
            {
                shake.Squeeze(next);
            }
            while (next[0] > i);

            c[i] = c[next[0]];
            c[next[0]] = (bits & 1) == 0 ? 1 : Q - 1;
            bits >>= 1;
        }

        return c;
    }

    // RejNTTPoly (algorithm 30), with CoeffFromThreeBytes (algorithm 14).
    private static int[] RejNttPoly(ReadOnlySpan<byte> seed)
    {
        Shake shake = Shake.Create128().Absorb(seed);
        int[] a = new int[N];
        Span<byte> three = stackalloc byte[3];
        for (int i = 0; i < N;)
        {
            shake.Squeeze(three);
            int value = three[0] | (three[1] << 8) | ((three[2] & 127) << 16);
            if (value < Q)
            {
                a[i++] = value;
            }
        }

        return a;
    }

    // Decompose and UseHint (algorithms 36 and 40).
    private static int UseHint(bool hint, int r, int alpha, int buckets)
    {
        int low = r % alpha;
        if (low > alpha / 2)
        {
            low -= alpha;
        }

        int high;
        if (r - low == Q - 1)
        {
            high = 0;
            low--;
        }
        else
        {
            high = (r - low) / alpha;
        }

        return !hint ? high : low > 0 ? (high + 1) % buckets : (high - 1 + buckets) % buckets;
    }
}
