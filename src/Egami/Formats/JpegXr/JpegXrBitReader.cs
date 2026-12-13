using System.Runtime.CompilerServices;

namespace Egami.Formats.JpegXr;

/// <summary>
/// Reads a JPEG XR codestream most significant bit first. Past the end it reads zeros and records that the data ran out
/// (<see cref="Overrun"/>), so a truncated stream never reads outside the buffer.
/// </summary>
internal sealed class JpegXrBitReader
{
    private readonly byte[] _data;
    private readonly int _start;
    private readonly int _end;
    private int _next;
    private ulong _cache;
    private int _bits;

    public JpegXrBitReader(byte[] data, int start, int end)
    {
        _data = data;
        _end = end;
        _start = Math.Clamp(start, 0, end);
        _next = _start;
    }

    /// <summary>Gets the offset in the data of the byte the next bit comes from, once the position is byte aligned.</summary>
    public int Position => _next - (_bits >> 3);

    /// <summary>Gets about how many bytes are left to read.</summary>
    public int RemainingBytes => Math.Max(0, _end - Position);

    /// <summary>Gets whether more bits were consumed than the data holds.</summary>
    public bool Overrun => ((long)_next * 8) - _bits > (long)_end * 8;

    /// <summary>Returns the next <paramref name="count"/> (0 to 32) bits without consuming them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint Peek(int count)
    {
        if (_bits < count)
        {
            Fill();
        }

        return (uint)((_cache >> 1) >> (63 - count));
    }

    /// <summary>Consumes bits already peeked.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Skip(int count)
    {
        _cache <<= count;
        _bits -= count;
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
    public void AlignToByte() => Skip(_bits & 7);

    private void Fill()
    {
        while (_bits <= 56)
        {
            ulong next = (uint)_next < (uint)_end ? _data[_next] : 0u;
            _cache |= next << (56 - _bits);
            _bits += 8;
            _next++;
        }
    }
}
