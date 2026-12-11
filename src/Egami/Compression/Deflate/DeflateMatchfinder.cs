// Ported from libdeflate 1.27 (https://github.com/ebiggers/libdeflate, commit d168ceba9e89e6db03f463dfb0b05e1cf5dd2cf3):
// lib/matchfinder_common.h and lib/x86/matchfinder_impl.h. MIT license, Copyright 2016 Eric Biggers; see
// THIRD-PARTY-NOTICES.md.

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Egami.Compression;

/// <summary>
/// What libdeflate's three matchfinders share: 16-bit positions relative to a base that slides by the 32 KiB window, the
/// multiplicative hash, and match extension a word at a time.
/// </summary>
internal static unsafe class DeflateMatchfinder
{
    /// <summary>MATCHFINDER_WINDOW_SIZE.</summary>
    public const int WindowSize = 1 << DeflateConstants.WindowOrder;

    /// <summary>MATCHFINDER_INITVAL: a position permanently out of the window.</summary>
    public const short InitVal = unchecked((short)-WindowSize);

    /// <summary>
    /// matchfinder_init: sets <paramref name="count"/> entries to <see cref="InitVal"/>. <paramref name="count"/> is a
    /// multiple of 512 (MATCHFINDER_SIZE_ALIGNMENT bytes over 2).
    /// </summary>
    public static void Init(short* data, nint count)
    {
        new Span<short>(data, (int)count).Fill(InitVal);
    }

    /// <summary>
    /// matchfinder_rebase: subtracts the window size from every entry with signed saturation, so positions become relative
    /// to the position one window later and those already out of the window stay out.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Rebase(short* data, nint count)
    {
        nint i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            Vector256<short> v = Vector256.Create(InitVal);
            for (; i + 64 <= count; i += 64)
            {
                if (Avx2.IsSupported)
                {
                    // PADDSW: add packed signed integers with signed saturation.
                    Avx2.Store(data + i, Avx2.AddSaturate(Avx2.LoadVector256(data + i), v));
                    Avx2.Store(data + i + 16, Avx2.AddSaturate(Avx2.LoadVector256(data + i + 16), v));
                    Avx2.Store(data + i + 32, Avx2.AddSaturate(Avx2.LoadVector256(data + i + 32), v));
                    Avx2.Store(data + i + 48, Avx2.AddSaturate(Avx2.LoadVector256(data + i + 48), v));
                }
                else
                {
                    for (nint k = 0; k < 64; k += 16)
                    {
                        Vector256<short> x = Vector256.Load(data + i + k);
                        (v | (x & ~Vector256.ShiftRightArithmetic(x, 15))).Store(data + i + k);
                    }
                }
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            Vector128<short> v = Vector128.Create(InitVal);
            for (; i + 32 <= count; i += 32)
            {
                for (nint k = 0; k < 32; k += 8)
                {
                    Vector128<short> x = Vector128.Load(data + i + k);
                    (v | (x & ~Vector128.ShiftRightArithmetic(x, 15))).Store(data + i + k);
                }
            }
        }

        // The branchless scalar form for 32768-byte windows: clear all bits if the value was already negative, then set
        // the sign bit, which is subtracting 32768 with signed saturation.
        for (; i < count; i++)
        {
            int x = data[i];
            data[i] = (short)(0x8000 | (x & ~(x >> 15)));
        }
    }

    /// <summary>lz_hash: the top <paramref name="numBits"/> bits of the 32-bit product with 0x1E35A7BD.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint LzHash(uint seq, int numBits)
    {
        return (seq * 0x1E35A7BDu) >> (32 - numBits);
    }

    /// <summary>Loads 4 bytes as they lie in memory (little-endian on every platform .NET runs Egami on).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint LoadU32(byte* p)
    {
        return Unsafe.ReadUnaligned<uint>(p);
    }

    /// <summary>load_u24_unaligned: the first 3 bytes at <paramref name="p"/>; 4 bytes must be readable.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint LoadU24(byte* p)
    {
        return Unsafe.ReadUnaligned<uint>(p) & 0xFFFFFF;
    }

    /// <summary>
    /// lz_extend: the number of bytes at <paramref name="matchptr"/> that equal those at <paramref name="strptr"/>, up to
    /// <paramref name="maxLen"/>, given that the first <paramref name="startLen"/> already match.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint LzExtend(byte* strptr, byte* matchptr, uint startLen, uint maxLen)
    {
        uint len = startLen;
        ulong vWord;

        if (maxLen - len >= 4 * sizeof(ulong))
        {
            vWord = Unsafe.ReadUnaligned<ulong>(matchptr + len) ^ Unsafe.ReadUnaligned<ulong>(strptr + len);
            if (vWord != 0)
            {
                goto WordDiffers;
            }

            len += sizeof(ulong);
            vWord = Unsafe.ReadUnaligned<ulong>(matchptr + len) ^ Unsafe.ReadUnaligned<ulong>(strptr + len);
            if (vWord != 0)
            {
                goto WordDiffers;
            }

            len += sizeof(ulong);
            vWord = Unsafe.ReadUnaligned<ulong>(matchptr + len) ^ Unsafe.ReadUnaligned<ulong>(strptr + len);
            if (vWord != 0)
            {
                goto WordDiffers;
            }

            len += sizeof(ulong);
            vWord = Unsafe.ReadUnaligned<ulong>(matchptr + len) ^ Unsafe.ReadUnaligned<ulong>(strptr + len);
            if (vWord != 0)
            {
                goto WordDiffers;
            }

            len += sizeof(ulong);
        }

        while (len + sizeof(ulong) <= maxLen)
        {
            vWord = Unsafe.ReadUnaligned<ulong>(matchptr + len) ^ Unsafe.ReadUnaligned<ulong>(strptr + len);
            if (vWord != 0)
            {
                goto WordDiffers;
            }

            len += sizeof(ulong);
        }

        while (len < maxLen && matchptr[len] == strptr[len])
        {
            len++;
        }

        return len;

    WordDiffers:
        return len + ((uint)BitOperations.TrailingZeroCount(vWord) >> 3);
    }

    /// <summary>prefetchw: asks for the cache line at <paramref name="p"/>, which is about to be written.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Prefetch(void* p)
    {
        if (Sse.IsSupported)
        {
            Sse.Prefetch0(p);
        }
    }
}
