using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Egami.Heic.Hevc;

/// <summary>
/// Reads and writes samples held as bytes (8-bit pictures the decoder makes) or ushorts (every other picture). T is byte or
/// ushort: each instantiation is compiled on its own, and the other type's branch disappears.
/// </summary>
internal static class HevcSamples
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Get<T>(ref T p)
        where T : unmanaged =>
        typeof(T) == typeof(byte) ? Unsafe.As<T, byte>(ref p) : Unsafe.As<T, ushort>(ref p);

    /// <summary>The sample <paramref name="offset"/> samples from <paramref name="origin"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Get<T>(ref T origin, nint offset)
        where T : unmanaged =>
        Get(ref Unsafe.Add(ref origin, offset));

    /// <summary>Stores a value that is already in the sample's range.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Set<T>(ref T p, int value)
        where T : unmanaged
    {
        if (typeof(T) == typeof(byte))
        {
            Unsafe.As<T, byte>(ref p) = (byte)value;
        }
        else
        {
            Unsafe.As<T, ushort>(ref p) = (ushort)value;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Set<T>(ref T origin, nint offset, int value)
        where T : unmanaged =>
        Set(ref Unsafe.Add(ref origin, offset), value);

    /// <summary>Eight samples as shorts.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<short> Load8<T>(ref T origin, nint offset)
        where T : unmanaged
    {
        ref byte p = ref Unsafe.As<T, byte>(ref Unsafe.Add(ref origin, offset));
        return typeof(T) == typeof(byte)
            ? Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref p)).AsByte()).AsInt16()
            : Unsafe.ReadUnaligned<Vector128<short>>(ref p);
    }

    /// <summary>Four samples as shorts, in the low half of the vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector128<short> Load4<T>(ref T origin, nint offset)
        where T : unmanaged
    {
        ref byte p = ref Unsafe.As<T, byte>(ref Unsafe.Add(ref origin, offset));
        return typeof(T) == typeof(byte)
            ? Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(ref p)).AsByte()).AsInt16()
            : Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(ref p)).AsInt16();
    }

    /// <summary>Sixteen samples as shorts; for the AVX2 forms.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Vector256<short> Load16<T>(ref T origin, nint offset)
        where T : unmanaged
    {
        ref byte p = ref Unsafe.As<T, byte>(ref Unsafe.Add(ref origin, offset));
        return typeof(T) == typeof(byte)
            ? Avx2.ConvertToVector256Int16(Unsafe.ReadUnaligned<Vector128<byte>>(ref p))
            : Unsafe.ReadUnaligned<Vector256<short>>(ref p);
    }

    /// <summary>Stores eight values that are already in the sample's range.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Store8<T>(ref T origin, nint offset, Vector128<short> v)
        where T : unmanaged
    {
        ref byte p = ref Unsafe.As<T, byte>(ref Unsafe.Add(ref origin, offset));
        if (typeof(T) == typeof(byte))
        {
            Unsafe.WriteUnaligned(ref p, Vector128.Narrow(v.AsUInt16(), v.AsUInt16()).AsUInt64().ToScalar());
        }
        else
        {
            Unsafe.WriteUnaligned(ref p, v);
        }
    }

    /// <summary>Stores the four low values, already in the sample's range.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Store4<T>(ref T origin, nint offset, Vector128<short> v)
        where T : unmanaged
    {
        ref byte p = ref Unsafe.As<T, byte>(ref Unsafe.Add(ref origin, offset));
        if (typeof(T) == typeof(byte))
        {
            Unsafe.WriteUnaligned(ref p, Vector128.Narrow(v.AsUInt16(), v.AsUInt16()).AsUInt32().ToScalar());
        }
        else
        {
            Unsafe.WriteUnaligned(ref p, v.AsUInt64().ToScalar());
        }
    }

    /// <summary>Stores sixteen values that are already in the sample's range; for the AVX2 forms.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Store16<T>(ref T origin, nint offset, Vector256<short> v)
        where T : unmanaged
    {
        ref byte p = ref Unsafe.As<T, byte>(ref Unsafe.Add(ref origin, offset));
        if (typeof(T) == typeof(byte))
        {
            Unsafe.WriteUnaligned(ref p, Sse2.PackUnsignedSaturate(v.GetLower(), v.GetUpper()));
        }
        else
        {
            Unsafe.WriteUnaligned(ref p, v);
        }
    }

    /// <summary>Stores the first <paramref name="count"/> (2, 4, 6 or 8 or more) values of a vector, already in the sample's range.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Store<T>(ref T origin, nint offset, Vector128<short> v, int count)
        where T : unmanaged
    {
        if (count >= 8)
        {
            Store8(ref origin, offset, v);
            return;
        }

        if ((count & 4) != 0)
        {
            Store4(ref origin, offset, v);
            if ((count & 2) != 0)
            {
                Set(ref origin, offset + 4, v.GetElement(4));
                Set(ref origin, offset + 5, v.GetElement(5));
            }

            return;
        }

        Set(ref origin, offset, v.GetElement(0));
        Set(ref origin, offset + 1, v.GetElement(1));
    }
}
