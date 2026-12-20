using System.Numerics;
using System.Security.Cryptography;

namespace Egami.ContentCredentials;

/// <summary>
/// Verification of Ed25519 signatures (RFC 8032, section 5.1), which .NET has no class for. Only public values are handled,
/// so nothing here needs constant time.
/// </summary>
internal static class Ed25519Verifier
{
    private const ulong Mask = (1UL << 51) - 1;

    // The order of the base point (RFC 8032, 5.1).
    private static readonly BigInteger Order = (BigInteger.One << 252) + BigInteger.Parse("27742317777372353535851937790883648493", System.Globalization.CultureInfo.InvariantCulture);

    private static readonly BigInteger Prime = (BigInteger.One << 255) - 19;

    // d = -121665/121666, the square root of -1, and the base point, all modulo p.
    private static readonly Fe CurveD = Fe.From(Prime - 121665) * Fe.From(BigInteger.ModPow(121666, Prime - 2, Prime));
    private static readonly Fe SquareRootOfMinusOne = Fe.From(BigInteger.ModPow(2, (Prime - 1) / 4, Prime));
    private static readonly Point Base = CreateBase();

    /// <summary>Verifies a signature of 64 bytes with a public key of 32.</summary>
    internal static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature)
    {
        if (publicKey.Length != 32 || signature.Length != 64
            || !TryDecode(publicKey, out Point a) || !TryDecode(signature[..32], out Point r))
        {
            return false;
        }

        BigInteger s = new(signature[32..], isUnsigned: true);
        if (s >= Order)
        {
            return false;
        }

        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA512);
        hash.AppendData(signature[..32]);
        hash.AppendData(publicKey);
        hash.AppendData(message);
        BigInteger k = new BigInteger(hash.GetHashAndReset(), isUnsigned: true) % Order;

        // [8][S]B = [8]R + [8][k]A, checked as [8]([S]B - [k]A - R) = the neutral element (5.1.7).
        Point negated = a.Negate();
        Point sum = Point.Add(Base, negated);
        Point q = Point.Neutral;
        for (int bit = 252; bit >= 0; bit--)
        {
            q = Point.Add(q, q);
            bool first = !(s >> bit).IsEven;
            bool second = !(k >> bit).IsEven;
            if (first || second)
            {
                q = Point.Add(q, first && second ? sum : first ? Base : negated);
            }
        }

        q = Point.Add(q, r.Negate());
        for (int i = 0; i < 3; i++)
        {
            q = Point.Add(q, q);
        }

        return q.IsNeutral;
    }

    private static Point CreateBase()
    {
        // y = 4/5, x even (5.1).
        BigInteger y = 4 * BigInteger.ModPow(5, Prime - 2, Prime) % Prime;
        byte[] encoded = new byte[32];
        y.TryWriteBytes(encoded, out _, isUnsigned: true);
        BigInteger d = (Prime - 121665) * BigInteger.ModPow(121666, Prime - 2, Prime) % Prime;
        BigInteger u = ((y * y) - 1 + Prime) % Prime;
        BigInteger v = ((d * y % Prime * y) + 1) % Prime;
        BigInteger x = u * BigInteger.ModPow(v, 3, Prime) % Prime
            * BigInteger.ModPow(u * BigInteger.ModPow(v, 7, Prime) % Prime, (Prime - 5) / 8, Prime) % Prime;
        if (v * x % Prime * x % Prime != u)
        {
            x = x * BigInteger.ModPow(2, (Prime - 1) / 4, Prime) % Prime;
        }

        if (!x.IsEven)
        {
            x = Prime - x;
        }

        return new Point(Fe.From(x), Fe.From(y), Fe.One, Fe.From(x * y % Prime));
    }

    // Decoding a point (5.1.3).
    private static bool TryDecode(ReadOnlySpan<byte> encoded, out Point point)
    {
        point = default;
        BigInteger value = new(encoded, isUnsigned: true);
        bool odd = !(value >> 255).IsZero;
        BigInteger number = value & ((BigInteger.One << 255) - 1);
        if (number >= Prime)
        {
            return false;
        }

        Fe y = Fe.From(number);
        Fe u = (y * y) - Fe.One;
        Fe v = (CurveD * y * y) + Fe.One;
        Fe v3 = v * v * v;
        Fe x = u * v3 * (u * v3 * v3 * v).Power((Prime - 5) / 8);
        Fe check = v * x * x;
        if (!check.Matches(u))
        {
            if (!check.Matches(Fe.Zero - u))
            {
                return false;
            }

            x *= SquareRootOfMinusOne;
        }

        BigInteger plain = x.ToInteger();
        if (plain.IsZero && odd)
        {
            return false;
        }

        if (!plain.IsEven != odd)
        {
            x = Fe.Zero - x;
        }

        point = new Point(x, y, Fe.One, x * y);
        return true;
    }

    // A point in extended coordinates (5.1.4); the addition is complete, so it also doubles.
    private readonly record struct Point(Fe X, Fe Y, Fe Z, Fe T)
    {
        internal static Point Neutral => new(Fe.Zero, Fe.One, Fe.One, Fe.Zero);

        internal bool IsNeutral => X.Matches(Fe.Zero) && Y.Matches(Z);

        internal Point Negate() => new(Fe.Zero - X, Y, Z, Fe.Zero - T);

        internal static Point Add(in Point p, in Point q)
        {
            Fe a = (p.Y - p.X) * (q.Y - q.X);
            Fe b = (p.Y + p.X) * (q.Y + q.X);
            Fe c = p.T * (CurveD + CurveD) * q.T;
            Fe d = (p.Z + p.Z) * q.Z;
            Fe e = b - a;
            Fe f = d - c;
            Fe g = d + c;
            Fe h = b + a;
            return new Point(e * f, g * h, f * g, e * h);
        }
    }

    // A number modulo 2^255 - 19 in five limbs of 51 bits.
    private readonly record struct Fe(ulong A, ulong B, ulong C, ulong D, ulong E)
    {
        internal static Fe Zero => default;

        internal static Fe One => new(1, 0, 0, 0, 0);

        internal static Fe From(BigInteger value)
        {
            value %= Prime;
            return new Fe(
                (ulong)(value & Mask),
                (ulong)((value >> 51) & Mask),
                (ulong)((value >> 102) & Mask),
                (ulong)((value >> 153) & Mask),
                (ulong)((value >> 204) & Mask));
        }

        public static Fe operator +(in Fe x, in Fe y) => Carry(x.A + y.A, x.B + y.B, x.C + y.C, x.D + y.D, x.E + y.E);

        // 4p is added first, so no limb goes below zero.
        public static Fe operator -(in Fe x, in Fe y) => Carry(
            x.A + 0x1FFFFFFFFFFFB4 - y.A,
            x.B + 0x1FFFFFFFFFFFFC - y.B,
            x.C + 0x1FFFFFFFFFFFFC - y.C,
            x.D + 0x1FFFFFFFFFFFFC - y.D,
            x.E + 0x1FFFFFFFFFFFFC - y.E);

        public static Fe operator *(in Fe x, in Fe y)
        {
            UInt128 r0 = Times(x.A, y.A) + (19 * (Times(x.B, y.E) + Times(x.C, y.D) + Times(x.D, y.C) + Times(x.E, y.B)));
            UInt128 r1 = Times(x.A, y.B) + Times(x.B, y.A) + (19 * (Times(x.C, y.E) + Times(x.D, y.D) + Times(x.E, y.C)));
            UInt128 r2 = Times(x.A, y.C) + Times(x.B, y.B) + Times(x.C, y.A) + (19 * (Times(x.D, y.E) + Times(x.E, y.D)));
            UInt128 r3 = Times(x.A, y.D) + Times(x.B, y.C) + Times(x.C, y.B) + Times(x.D, y.A) + (19 * Times(x.E, y.E));
            UInt128 r4 = Times(x.A, y.E) + Times(x.B, y.D) + Times(x.C, y.C) + Times(x.D, y.B) + Times(x.E, y.A);
            r1 += r0 >> 51;
            r2 += r1 >> 51;
            r3 += r2 >> 51;
            r4 += r3 >> 51;
            ulong top = (ulong)(r4 >> 51);
            return Carry(
                ((ulong)r0 & Mask) + (19 * top), (ulong)r1 & Mask, (ulong)r2 & Mask, (ulong)r3 & Mask, (ulong)r4 & Mask);
        }

        internal Fe Power(BigInteger exponent)
        {
            Fe result = One;
            for (long bit = exponent.GetBitLength() - 1; bit >= 0; bit--)
            {
                result *= result;
                if (!(exponent >> (int)bit).IsEven)
                {
                    result *= this;
                }
            }

            return result;
        }

        // The number below p; limbs may hold the same number in more than one way.
        internal BigInteger ToInteger() =>
            (A + ((BigInteger)B << 51) + ((BigInteger)C << 102) + ((BigInteger)D << 153) + ((BigInteger)E << 204)) % Prime;

        internal bool Matches(in Fe other) => ToInteger() == other.ToInteger();

        private static UInt128 Times(ulong x, ulong y) => (UInt128)x * y;

        private static Fe Carry(ulong a, ulong b, ulong c, ulong d, ulong e)
        {
            b += a >> 51;
            c += b >> 51;
            d += c >> 51;
            e += d >> 51;
            a = (a & Mask) + (19 * (e >> 51));
            return new Fe(a, b & Mask, c & Mask, d & Mask, e & Mask);
        }
    }
}
