using System.Buffers.Binary;
using System.Numerics;

namespace Egami.ContentCredentials;

/// <summary>
/// SHAKE128 and SHAKE256 (FIPS 202), which ML-DSA needs. .NET's own classes work only where the operating system has SHA-3.
/// </summary>
internal sealed class Shake
{
    private static readonly ulong[] RoundConstants =
    [
        0x0000000000000001, 0x0000000000008082, 0x800000000000808A, 0x8000000080008000, 0x000000000000808B, 0x0000000080000001,
        0x8000000080008081, 0x8000000000008009, 0x000000000000008A, 0x0000000000000088, 0x0000000080008009, 0x000000008000000A,
        0x000000008000808B, 0x800000000000008B, 0x8000000000008089, 0x8000000000008003, 0x8000000000008002, 0x8000000000000080,
        0x000000000000800A, 0x800000008000000A, 0x8000000080008081, 0x8000000000008080, 0x0000000080000001, 0x8000000080008008,
    ];

    // The rotation of each lane (rho) and the lane each moves to (pi), along the single cycle from lane (1, 0).
    private static readonly int[] Rotations = [1, 3, 6, 10, 15, 21, 28, 36, 45, 55, 2, 14, 27, 41, 56, 8, 25, 43, 62, 18, 39, 61, 20, 44];
    private static readonly int[] Lanes = [10, 7, 11, 17, 18, 3, 5, 16, 8, 21, 24, 4, 15, 23, 19, 13, 12, 2, 20, 14, 22, 9, 6, 1];

    private readonly ulong[] _state = new ulong[25];
    private readonly int _rate;
    private int _position;
    private bool _squeezing;

    private Shake(int rate) => _rate = rate;

    internal static Shake Create128() => new(168);

    internal static Shake Create256() => new(136);

    internal Shake Absorb(ReadOnlySpan<byte> data)
    {
        foreach (byte value in data)
        {
            _state[_position >> 3] ^= (ulong)value << (8 * (_position & 7));
            if (++_position == _rate)
            {
                Permute(_state);
                _position = 0;
            }
        }

        return this;
    }

    internal void Squeeze(Span<byte> output)
    {
        if (!_squeezing)
        {
            // The SHAKE suffix 1111, then the padding pad10*1 (FIPS 202, 6.2 and 5.1).
            _state[_position >> 3] ^= 0x1FUL << (8 * (_position & 7));
            _state[(_rate - 1) >> 3] ^= 0x80UL << (8 * ((_rate - 1) & 7));
            Permute(_state);
            _position = 0;
            _squeezing = true;
        }

        Span<byte> lane = stackalloc byte[8];
        for (int i = 0; i < output.Length; i++)
        {
            if (_position == _rate)
            {
                Permute(_state);
                _position = 0;
            }

            BinaryPrimitives.WriteUInt64LittleEndian(lane, _state[_position >> 3]);
            output[i] = lane[_position & 7];
            _position++;
        }
    }

    // Keccak-f[1600] (FIPS 202, 3).
    private static void Permute(ulong[] a)
    {
        Span<ulong> c = stackalloc ulong[5];
        foreach (ulong constant in RoundConstants)
        {
            for (int x = 0; x < 5; x++)
            {
                c[x] = a[x] ^ a[x + 5] ^ a[x + 10] ^ a[x + 15] ^ a[x + 20];
            }

            for (int x = 0; x < 5; x++)
            {
                ulong d = c[(x + 4) % 5] ^ BitOperations.RotateLeft(c[(x + 1) % 5], 1);
                for (int y = 0; y < 25; y += 5)
                {
                    a[y + x] ^= d;
                }
            }

            ulong current = a[1];
            for (int i = 0; i < 24; i++)
            {
                (current, a[Lanes[i]]) = (a[Lanes[i]], BitOperations.RotateLeft(current, Rotations[i]));
            }

            for (int y = 0; y < 25; y += 5)
            {
                for (int x = 0; x < 5; x++)
                {
                    c[x] = a[y + x];
                }

                for (int x = 0; x < 5; x++)
                {
                    a[y + x] = c[x] ^ (~c[(x + 1) % 5] & c[(x + 2) % 5]);
                }
            }

            a[0] ^= constant;
        }
    }
}
