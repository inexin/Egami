// The coefficient decoder, dequantiser and lifting as Sony's compressed raw uses them are translated from craft-raw
// (crates/raw/src/llvc.rs, commit 2c189086), MIT OR Apache-2.0, taken under MIT. See THIRD-PARTY-NOTICES.md.

using System.Buffers.Binary;
using System.Numerics;

namespace Egami.Formats.Extended.Raw;

/// <summary>
/// The parts of SMPTE RDD 34:2015 (LLVC) that Sony's compressed raw builds on: the coefficient decoder for one line of a
/// sub-band (section 6.3), the dequantiser (section 6.4) and the two-step inverse 5/3 wavelet transform (sections 6.5 and
/// 6.6). Sony departs from the RDD in two places: a zero set at bit depth 0 starts a run, and the dequantiser adds half a
/// step. The checklist in docs/research/arw6 records each section against the code.
/// </summary>
internal static class SonyLlvc
{
    /// <summary>The largest bit depth a coefficient set may have here; dequantised with shift 15 it still fits an int.</summary>
    internal const int MaxDepth = 16;

    /// <summary>
    /// Decodes one line of a sub-band (RDD 34, section 6.3) into <paramref name="line"/>, each value dequantised with
    /// <paramref name="qi"/>. Coefficients come in sets of four; those of the last set past the line's end are read and
    /// discarded (section 6.2). Returns <see langword="false"/> when the data is damaged or ends early.
    /// </summary>
    public static bool DecodeLine(ref Bits bits, Span<int> line, int qi)
    {
        line.Clear();
        int sets = (line.Length + 3) / 4;
        Span<int> previous = stackalloc int[4];
        Span<int> current = stackalloc int[4];
        int depth = 0;
        int state = 0;
        int run = 0;
        for (int set = 0; set < sets; set++)
        {
            // The sets that still follow this one (Cnt, once decremented).
            int after = sets - 1 - set;
            if (run != 0)
            {
                run--;
            }

            if (!Depth(ref bits, after, ref depth, ref state, ref run))
            {
                return false;
            }

            // A set's signs follow the next set's depth (Figures 6.4, 6.7 and 6.9).
            if (set > 0)
            {
                Signs(ref bits, previous, line, (set - 1) * 4, qi);
            }

            for (int i = 0; i < 4; i++)
            {
                current[i] = (int)bits.Read(depth);
            }

            current.CopyTo(previous);
            if (bits.Overrun)
            {
                return false;
            }
        }

        if (sets > 0)
        {
            Signs(ref bits, previous, line, (sets - 1) * 4, qi);
        }

        return !bits.Overrun;
    }

    /// <summary>
    /// Sony's dequantiser, in place of the RDD's plain shift (section 6.4): a value that is not zero becomes
    /// <c>((2|q| + 1) &lt;&lt; (qi - 1)) - (|q| &amp; 1)</c> with its sign; <paramref name="qi"/> 0 leaves it as it is.
    /// </summary>
    public static int Dequantise(int q, int qi)
    {
        if (q == 0 || qi == 0)
        {
            return q;
        }

        int a = Math.Abs(q);
        int m = (((2 * a) + 1) << (qi - 1)) - (a & 1);
        return q < 0 ? -m : m;
    }

    /// <summary>The DPT value of the next coefficient set (RDD 34, Figure 6.6).</summary>
    private static bool Depth(ref Bits bits, int after, ref int depth, ref int state, ref int run)
    {
        if (state == 0)
        {
            if (bits.Read(1) == 0)
            {
                // Sony: a zero set at depth 0 also enters the run state.
                if (depth == 0)
                {
                    state = 1;
                }

                return true;
            }

            if (bits.Read(1) == 0)
            {
                // 1 0 0^n 1: up by n + 1.
                int up = 1;
                while (bits.Read(1) == 0)
                {
                    if (++up > MaxDepth)
                    {
                        return false;
                    }
                }

                depth += up;
                return depth <= MaxDepth;
            }

            // 1 1 0^n 1 with n at most DPT - 2: down by n + 1; 1 1 0^(DPT - 1): to zero.
            if (depth == 0)
            {
                return false;
            }

            for (int n = 0; n < depth - 1; n++)
            {
                if (bits.Read(1) != 0)
                {
                    depth -= n + 1;
                    return true;
                }
            }

            depth = 0;
            state = 1;
            return true;
        }

        if (state == 1)
        {
            if (bits.Read(1) != 0)
            {
                // 1 0^n 1: the run of zero sets ends here.
                state = 0;
                return Fresh(ref bits, ref depth);
            }

            // 0^m 1 and m more bits give the run; Ceil(Log2(Cnt + 2)) zeros say it lasts to the line's end.
            int limit = BitOperations.Log2((uint)after + 1) + 1;
            int m = 1;
            while (m < limit && bits.Read(1) == 0)
            {
                m++;
            }

            run = m == limit ? after + 2 : (1 << m) | (int)bits.Read(m);
            state = 2;
            return true;
        }

        if (run != 1)
        {
            return true;
        }

        // 0^n 1: the set after a run.
        state = 0;
        return Fresh(ref bits, ref depth);
    }

    /// <summary>Reads 0^n 1 as the depth n + 1.</summary>
    private static bool Fresh(ref Bits bits, ref int depth)
    {
        int value = 1;
        while (bits.Read(1) == 0)
        {
            if (++value > MaxDepth)
            {
                return false;
            }
        }

        depth = value;
        return true;
    }

    /// <summary>Reads a sign bit for each value of a set that is not zero and stores the set (RDD 34, Figure 6.7).</summary>
    private static void Signs(ref Bits bits, scoped ReadOnlySpan<int> set, scoped Span<int> line, int at, int qi)
    {
        for (int i = 0; i < set.Length; i++)
        {
            int value = set[i];
            if (value != 0 && bits.Read(1) != 0)
            {
                value = -value;
            }

            if (at + i < line.Length)
            {
                line[at + i] = Dequantise(value, qi);
            }
        }
    }

    /// <summary>
    /// One vertical lifting step (section 6.5) of a row, in place: <paramref name="row"/>'s values at every
    /// <paramref name="step"/>th position, from its neighbour rows <paramref name="above"/> and <paramref name="below"/>.
    /// A low (even) row subtracts <c>(a + b + 2) &gt;&gt; 2</c>; a high (odd) row then adds <c>(a + b) &gt;&gt; 1</c>.
    /// </summary>
    public static void LiftAcross(Span<short> row, ReadOnlySpan<short> above, ReadOnlySpan<short> below, int step, bool low)
    {
        if (low)
        {
            for (int x = 0; x < row.Length; x += step)
            {
                row[x] = Saturate(row[x] - ((above[x] + below[x] + 2) >> 2));
            }
        }
        else
        {
            for (int x = 0; x < row.Length; x += step)
            {
                row[x] = Saturate(row[x] + ((above[x] + below[x]) >> 1));
            }
        }
    }

    /// <summary>
    /// The inverse 5/3 transform of one line in place (section 6.5): the values at every <paramref name="step"/>th position
    /// are low and high coefficients in turn, the first one low. Values past either end mirror about the end sample
    /// (Figure 6.13); a single value stays as it is.
    /// </summary>
    public static void LiftAlong(Span<short> line, int step)
    {
        int count = (line.Length + step - 1) / step;
        if (count < 2)
        {
            return;
        }

        for (int i = 0; i < count; i += 2)
        {
            int before = line[(i == 0 ? 1 : i - 1) * step];
            int after = line[(i + 1 < count ? i + 1 : i - 1) * step];
            line[i * step] = Saturate(line[i * step] - ((before + after + 2) >> 2));
        }

        for (int i = 1; i < count; i += 2)
        {
            int before = line[(i - 1) * step];
            int after = line[(i + 1 < count ? i + 1 : i - 1) * step];
            line[i * step] = Saturate(line[i * step] + ((before + after) >> 1));
        }
    }

    /// <summary>Narrows a sample to 16 bits, which every value of a 12-bit picture fits; damaged data clamps.</summary>
    public static short Saturate(int value) => (short)Math.Clamp(value, short.MinValue, short.MaxValue);

    /// <summary>
    /// A most-significant-bit-first reader of a coding unit's body: the first bit read is the first byte's most significant
    /// one.
    /// </summary>
    internal ref struct Bits(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private ulong _buffer;
        private int _count;
        private int _pos;
        private long _used;

        /// <summary>Gets whether more bits have been read than the data holds; those read as zeros.</summary>
        public readonly bool Overrun => _used > _data.Length * 8L;

        /// <summary>Gets the number of bits read.</summary>
        public readonly long Used => _used;

        /// <summary>Reads <paramref name="n"/> bits, 0 to 32.</summary>
        public uint Read(int n)
        {
            if (n == 0)
            {
                return 0;
            }

            if (_count < n)
            {
                Fill();
            }

            uint value = (uint)(_buffer >> (64 - n));
            _buffer <<= n;
            _count -= n;
            _used += n;
            return value;
        }

        private void Fill()
        {
            if (_pos + 4 <= _data.Length)
            {
                _buffer |= (ulong)BinaryPrimitives.ReadUInt32BigEndian(_data[_pos..]) << (32 - _count);
                _pos += 4;
                _count += 32;
                return;
            }

            while (_count <= 56)
            {
                if (_pos < _data.Length)
                {
                    _buffer |= (ulong)_data[_pos] << (56 - _count);
                }

                _pos++;
                _count += 8;
            }
        }
    }
}
