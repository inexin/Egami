using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Egami.Formats.JpegXr;

/// <summary>
/// Where a <see cref="JpegXrBitReader"/> is and the bits it holds. A hot loop works on a local copy, which the JIT keeps in
/// registers, and puts it back when it is done; no reference to the copy may leave the methods inlined into the loop.
/// </summary>
internal struct JpegXrBits
{
    /// <summary>The next bits, the first of them in the most significant one.</summary>
    public ulong Cache;

    /// <summary>How many of the cache's bits have been counted as read from the data.</summary>
    public int Count;

    /// <summary>The offset of the first byte not yet counted.</summary>
    public int Next;

    /// <summary>Returns the next <paramref name="count"/> (0 to 56) bits, which the cache must hold.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly uint Top(int count) => (uint)((Cache >> 1) >> (63 - count));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Skip(int count)
    {
        Cache <<= count;
        Count -= count;
    }
}

/// <summary>
/// Reads a JPEG XR codestream most significant bit first. Past the end it reads zeros and records that the data ran out
/// (<see cref="Overrun"/>), so a truncated stream never reads outside the buffer.
/// </summary>
internal sealed class JpegXrBitReader
{
    private readonly byte[] _data;
    private readonly int _end;

    /// <summary>The position, for hot loops to copy and put back.</summary>
    public JpegXrBits State;

    public JpegXrBitReader(byte[] data, int start, int end)
    {
        _data = data;
        _end = end;
        State.Next = Math.Clamp(start, 0, end);
    }

    /// <summary>Gets the offset in the data of the byte the next bit comes from, once the position is byte aligned.</summary>
    public int Position => State.Next - (State.Count >> 3);

    /// <summary>Gets about how many bytes are left to read.</summary>
    public int RemainingBytes => Math.Max(0, _end - Position);

    /// <summary>Gets whether more bits were consumed than the data holds.</summary>
    public bool Overrun => ((long)State.Next * 8) - State.Count > (long)_end * 8;

    /// <summary>Makes a copy of the state hold at least 56 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Refill(ref JpegXrBits state)
    {
        if (state.Next <= _end - 8)
        {
            // Eight bytes at once. The bits below the counted ones are those of the data too, so a later refill, which puts the
            // same bytes in the same places, changes nothing.
            state.Cache |= BinaryPrimitives.ReadUInt64BigEndian(_data.AsSpan(state.Next)) >> state.Count;
            state.Next += (63 - state.Count) >> 3;
            state.Count |= 56;
        }
        else
        {
            state = RefillAtEnd(state);
        }
    }

    /// <summary>Returns the next <paramref name="count"/> (0 to 32) bits without consuming them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Peek(int count)
    {
        if (State.Count < count)
        {
            Refill(ref State);
        }

        return State.Top(count);
    }

    /// <summary>Consumes <paramref name="count"/> (0 to 32) bits, peeked or not.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Skip(int count)
    {
        if (State.Count < count)
        {
            Refill(ref State);
        }

        State.Skip(count);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Read(int count)
    {
        uint value = Peek(count);
        Skip(count);
        return value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ReadBit() => Read(1) != 0;

    /// <summary>
    /// Reads a magnitude of <paramref name="count"/> bits followed by a sign bit that is present only when the magnitude is not
    /// zero.
    /// </summary>
    public int ReadSigned(int count)
    {
        int value = (int)Peek(count + 1);
        value = ((value >> 1) ^ -(value & 1)) + (value & 1);
        Skip(count + (value != 0 ? 1 : 0));
        return value;
    }

    /// <summary>Skips to the next byte boundary.</summary>
    public void AlignToByte() => Skip(State.Count & 7);

    // By value: a reference to a caller's local would keep the local out of registers.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private JpegXrBits RefillAtEnd(JpegXrBits state)
    {
        while (state.Count <= 56)
        {
            ulong next = (uint)state.Next < (uint)_end ? _data[state.Next] : 0u;
            state.Cache |= next << (56 - state.Count);
            state.Count += 8;
            state.Next++;
        }

        return state;
    }
}
