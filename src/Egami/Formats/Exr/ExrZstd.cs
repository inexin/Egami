using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

using Egami.Compression;

namespace Egami.Formats.Exr;

/// <summary>
/// ZSTD blocks (OpenEXR 3.5): a 24-byte header (<c>zstd-exr</c>, a version, flags and the frame's size) and one Zstandard
/// frame. Inside it, every line's 2-byte channels come before every line's 4-byte ones; each of the two groups has its length
/// in front and is stored as byte planes. Version 2 with flag 1 also stores each sample of a line as the difference from the
/// one before.
/// </summary>
internal static class ExrZstd
{
    private const int HeaderBytes = 24;

    public static bool Decompress(in ExrBlock block, ReadOnlySpan<byte> source, Span<byte> destination, Span<byte> scratch)
    {
        if (source.Length < HeaderBytes || !source.StartsWith("zstd-exr"u8))
        {
            return false;
        }

        uint version = BinaryPrimitives.ReadUInt32LittleEndian(source[8..]);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(source[12..]);
        if (!((version == 1 && flags == 0) || (version == 2 && flags <= 1))
            || BinaryPrimitives.ReadUInt64LittleEndian(source[16..]) != (ulong)(source.Length - HeaderBytes))
        {
            return false;
        }

        long halfBytes = 0;
        foreach (ExrChannelInfo c in block.Part.Channels)
        {
            if (c.Bytes == 2)
            {
                halfBytes += 2L * ExrBlock.Sampled(block.X0, block.X1, c.XSampling) * ExrBlock.Sampled(block.Y0, block.Y1, c.YSampling);
            }
        }

        int halves = (int)Math.Min(halfBytes, destination.Length);
        int words = destination.Length - halves;
        int expected = destination.Length + (halves > 0 ? 8 : 0) + (words > 0 ? 8 : 0);
        Span<byte> inner = scratch[..(destination.Length + 16)];
        try
        {
            if (Zstandard.Decompress(source[HeaderBytes..], inner) != expected)
            {
                return false;
            }
        }
        catch (Exception e) when (e is CorruptDataException or UnsupportedFormatException)
        {
            return false;
        }

        int at = 0;
        ReadOnlySpan<byte> half = [], word = [];
        if (halves > 0)
        {
            if (BinaryPrimitives.ReadUInt64LittleEndian(inner) != (ulong)halves)
            {
                return false;
            }

            half = inner.Slice(8, halves);
            at = 8 + halves;
        }

        if (words > 0)
        {
            if (BinaryPrimitives.ReadUInt64LittleEndian(inner[at..]) != (ulong)words)
            {
                return false;
            }

            word = inner.Slice(at + 8, words);
        }

        Assemble(block, half, word, destination, flags != 0);
        return true;
    }

    /// <summary>Puts the planes' samples back line by line and channel by channel.</summary>
    private static void Assemble(in ExrBlock block, ReadOnlySpan<byte> half, ReadOnlySpan<byte> word, Span<byte> destination, bool delta)
    {
        int halfCount = half.Length / 2, wordCount = word.Length / 4;
        int h = 0, w = 0, pos = 0;
        for (int y = block.Y0; y <= block.Y1; y++)
        {
            foreach (ExrChannelInfo c in block.Part.Channels)
            {
                if (y % c.YSampling != 0)
                {
                    continue;
                }

                int n = ExrBlock.Sampled(block.X0, block.X1, c.XSampling);
                Span<byte> line = destination.Slice(pos, n * c.Bytes);
                if (c.Bytes == 2)
                {
                    Halves(half.Slice(h, n), half.Slice(halfCount + h, n), line, delta);
                    h += n;
                }
                else
                {
                    Words(word.Slice(w, n), word.Slice(wordCount + w, n), word.Slice((2 * wordCount) + w, n), word.Slice((3 * wordCount) + w, n), line, delta);
                    w += n;
                }

                pos += line.Length;
            }
        }
    }

    /// <summary>Joins a line's two byte planes into 16-bit samples, summing them when they are differences.</summary>
    private static void Halves(ReadOnlySpan<byte> b0, ReadOnlySpan<byte> b1, Span<byte> destination, bool delta)
    {
        int n = b0.Length;
        ref byte p0 = ref MemoryMarshal.GetReference(b0);
        ref byte p1 = ref MemoryMarshal.GetReference(b1);
        ref byte d = ref MemoryMarshal.GetReference(destination);
        int i = 0;
        ushort sum = 0;
        if (Vector128.IsHardwareAccelerated && n >= 16)
        {
            Vector128<ushort> carry = Vector128<ushort>.Zero;
            for (; i <= n - 16; i += 16)
            {
                Vector128<byte> l = Vector128.LoadUnsafe(ref p0, (nuint)i), u = Vector128.LoadUnsafe(ref p1, (nuint)i);
                Vector128<ushort> a = Vector128.WidenLower(l) | (Vector128.WidenLower(u) << 8);
                Vector128<ushort> b = Vector128.WidenUpper(l) | (Vector128.WidenUpper(u) << 8);
                if (delta)
                {
                    a = PrefixSum(a) + carry;
                    carry = Vector128.Shuffle(a, Vector128.Create((ushort)7));
                    b = PrefixSum(b) + carry;
                    carry = Vector128.Shuffle(b, Vector128.Create((ushort)7));
                }

                a.AsByte().StoreUnsafe(ref d, (nuint)(2 * i));
                b.AsByte().StoreUnsafe(ref d, (nuint)((2 * i) + 16));
            }

            sum = carry.GetElement(0);
        }

        for (; i < n; i++)
        {
            ushort v = (ushort)(Unsafe.Add(ref p0, i) | (Unsafe.Add(ref p1, i) << 8));
            if (delta)
            {
                v = sum = (ushort)(sum + v);
            }

            BinaryPrimitives.WriteUInt16LittleEndian(destination[(2 * i)..], v);
        }
    }

    /// <summary>Joins a line's four byte planes into 32-bit samples, summing them when they are differences.</summary>
    private static void Words(ReadOnlySpan<byte> b0, ReadOnlySpan<byte> b1, ReadOnlySpan<byte> b2, ReadOnlySpan<byte> b3, Span<byte> destination, bool delta)
    {
        int n = b0.Length;
        ref byte p0 = ref MemoryMarshal.GetReference(b0);
        ref byte p1 = ref MemoryMarshal.GetReference(b1);
        ref byte p2 = ref MemoryMarshal.GetReference(b2);
        ref byte p3 = ref MemoryMarshal.GetReference(b3);
        ref byte d = ref MemoryMarshal.GetReference(destination);
        int i = 0;
        uint sum = 0;
        if (Vector128.IsHardwareAccelerated && n >= 16)
        {
            Vector128<uint> carry = Vector128<uint>.Zero;
            for (; i <= n - 16; i += 16)
            {
                Vector128<byte> v0 = Vector128.LoadUnsafe(ref p0, (nuint)i), v1 = Vector128.LoadUnsafe(ref p1, (nuint)i);
                Vector128<byte> v2 = Vector128.LoadUnsafe(ref p2, (nuint)i), v3 = Vector128.LoadUnsafe(ref p3, (nuint)i);
                Vector128<ushort> low = Vector128.WidenLower(v0) | (Vector128.WidenLower(v1) << 8);
                Vector128<ushort> high = Vector128.WidenLower(v2) | (Vector128.WidenLower(v3) << 8);
                Store(Vector128.WidenLower(low) | (Vector128.WidenLower(high) << 16), ref d, 4 * i, delta, ref carry);
                Store(Vector128.WidenUpper(low) | (Vector128.WidenUpper(high) << 16), ref d, (4 * i) + 16, delta, ref carry);
                low = Vector128.WidenUpper(v0) | (Vector128.WidenUpper(v1) << 8);
                high = Vector128.WidenUpper(v2) | (Vector128.WidenUpper(v3) << 8);
                Store(Vector128.WidenLower(low) | (Vector128.WidenLower(high) << 16), ref d, (4 * i) + 32, delta, ref carry);
                Store(Vector128.WidenUpper(low) | (Vector128.WidenUpper(high) << 16), ref d, (4 * i) + 48, delta, ref carry);
            }

            sum = carry.GetElement(0);
        }

        for (; i < n; i++)
        {
            uint v = (uint)(Unsafe.Add(ref p0, i) | (Unsafe.Add(ref p1, i) << 8) | (Unsafe.Add(ref p2, i) << 16) | (Unsafe.Add(ref p3, i) << 24));
            if (delta)
            {
                v = sum += v;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(destination[(4 * i)..], v);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store(Vector128<uint> v, ref byte destination, int offset, bool delta, ref Vector128<uint> carry)
    {
        if (delta)
        {
            v += Vector128.Shuffle(v, Vector128.Create(uint.MaxValue, 0, 1, 2));
            v += Vector128.Shuffle(v, Vector128.Create(uint.MaxValue, uint.MaxValue, 0, 1));
            v += carry;
            carry = Vector128.Shuffle(v, Vector128.Create(3u));
        }

        v.AsByte().StoreUnsafe(ref destination, (nuint)offset);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> PrefixSum(Vector128<ushort> v)
    {
        const ushort Zero = ushort.MaxValue;
        v += Vector128.Shuffle(v, Vector128.Create(Zero, 0, 1, 2, 3, 4, 5, 6));
        v += Vector128.Shuffle(v, Vector128.Create(Zero, Zero, 0, 1, 2, 3, 4, 5));
        return v + Vector128.Shuffle(v, Vector128.Create(Zero, Zero, Zero, Zero, 0, 1, 2, 3));
    }
}
