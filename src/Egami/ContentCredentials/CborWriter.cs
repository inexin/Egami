using System.Buffers;
using System.Buffers.Binary;
using System.Collections;
using System.Globalization;
using System.Text;

namespace Egami.ContentCredentials;

/// <summary>A CBOR tag and the item it wraps, for <see cref="CborWriter.Write"/>.</summary>
internal sealed record CborTagged(ulong Tag, object? Value);

/// <summary>Data that is already CBOR, to write as it is.</summary>
internal sealed record CborRaw(ReadOnlyMemory<byte> Data);

/// <summary>A map with keys of any kind, written in the order core deterministic encoding gives (RFC 8949, 4.2.1).</summary>
internal sealed class CborMap
{
    internal List<(object Key, object? Value)> Entries { get; } = [];

    internal CborMap Add(object key, object? value)
    {
        Entries.Add((key, value));
        return this;
    }
}

/// <summary>
/// Writes CBOR in the core deterministic form (RFC 8949, 4.2.1): the shortest head for every argument and length, the shortest
/// float that keeps the value, definite lengths only, and map keys sorted by their encoded bytes. C2PA claims must be written
/// this way (C2PA 10.1).
/// </summary>
internal sealed class CborWriter
{
    private readonly ArrayBufferWriter<byte> _buffer = new();

    /// <summary>Gets the bytes written so far.</summary>
    internal ReadOnlySpan<byte> Written => _buffer.WrittenSpan;

    internal byte[] ToArray() => _buffer.WrittenSpan.ToArray();

    /// <summary>Encodes one value: see <see cref="Write"/> for the types.</summary>
    internal static byte[] Encode(object? value)
    {
        CborWriter writer = new();
        writer.Write(value);
        return writer.ToArray();
    }

    /// <summary>The size of a head for an argument.</summary>
    internal static int HeadSize(ulong argument) => argument < 24 ? 1 : argument <= byte.MaxValue ? 2 : argument <= ushort.MaxValue ? 3 : argument <= uint.MaxValue ? 5 : 9;

    /// <summary>The size of a byte string of <paramref name="length"/> bytes.</summary>
    internal static int BytesSize(int length) => HeadSize((ulong)length) + length;

    internal void WriteHead(int major, ulong argument)
    {
        int size = HeadSize(argument);
        Span<byte> head = _buffer.GetSpan(size);
        if (size == 1)
        {
            head[0] = (byte)((major << 5) | (int)argument);
        }
        else
        {
            head[0] = (byte)((major << 5) | (size == 2 ? 24 : size == 3 ? 25 : size == 5 ? 26 : 27));
            switch (size)
            {
                case 2:
                    head[1] = (byte)argument;
                    break;
                case 3:
                    BinaryPrimitives.WriteUInt16BigEndian(head[1..], (ushort)argument);
                    break;
                case 5:
                    BinaryPrimitives.WriteUInt32BigEndian(head[1..], (uint)argument);
                    break;
                default:
                    BinaryPrimitives.WriteUInt64BigEndian(head[1..], argument);
                    break;
            }
        }

        _buffer.Advance(size);
    }

    /// <summary>Writes an unsigned integer in a form that is not the shortest: a head of fixed <paramref name="width"/> (1, 2, 4 or 8 bytes after the first).</summary>
    internal void WriteWideUnsigned(ulong value, int width)
    {
        Span<byte> head = _buffer.GetSpan(1 + width);
        head[0] = (byte)(width switch { 1 => 24, 2 => 25, 4 => 26, _ => 27 });
        switch (width)
        {
            case 1:
                head[1] = (byte)value;
                break;
            case 2:
                BinaryPrimitives.WriteUInt16BigEndian(head[1..], (ushort)value);
                break;
            case 4:
                BinaryPrimitives.WriteUInt32BigEndian(head[1..], (uint)value);
                break;
            default:
                BinaryPrimitives.WriteUInt64BigEndian(head[1..], value);
                break;
        }

        _buffer.Advance(1 + width);
    }

    internal void WriteUnsigned(ulong value) => WriteHead(0, value);

    internal void WriteInteger(long value)
    {
        if (value >= 0)
        {
            WriteHead(0, (ulong)value);
        }
        else
        {
            WriteHead(1, (ulong)(-1 - value));
        }
    }

    internal void WriteInteger(Int128 value)
    {
        if (value >= 0 && value <= ulong.MaxValue)
        {
            WriteHead(0, (ulong)value);
        }
        else if (value < 0 && value >= -(Int128)ulong.MaxValue - 1)
        {
            WriteHead(1, (ulong)(-1 - value));
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(value), "A CBOR integer holds 64 bits and a sign.");
        }
    }

    internal void WriteBytes(ReadOnlySpan<byte> value)
    {
        WriteHead(2, (ulong)value.Length);
        WriteRaw(value);
    }

    internal void WriteText(string value)
    {
        int length = Encoding.UTF8.GetByteCount(value);
        WriteHead(3, (ulong)length);
        Span<byte> span = _buffer.GetSpan(length);
        Encoding.UTF8.GetBytes(value, span);
        _buffer.Advance(length);
    }

    internal void WriteBoolean(bool value) => WriteRaw([value ? (byte)0xF5 : (byte)0xF4]);

    internal void WriteNull() => WriteRaw([0xF6]);

    internal void WriteTag(ulong tag) => WriteHead(6, tag);

    internal void WriteArrayHeader(int count) => WriteHead(4, (ulong)count);

    internal void WriteMapHeader(int count) => WriteHead(5, (ulong)count);

    internal void WriteRaw(ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(_buffer.GetSpan(bytes.Length));
        _buffer.Advance(bytes.Length);
    }

    /// <summary>Writes a float in the shortest of the half, single and double forms that keeps its value (RFC 8949, 4.2.2).</summary>
    internal void WriteDouble(double value)
    {
        if (double.IsNaN(value))
        {
            WriteRaw([0xF9, 0x7E, 0x00]);
        }
        else if ((double)(Half)value == value)
        {
            Span<byte> half = stackalloc byte[3];
            half[0] = 0xF9;
            BinaryPrimitives.WriteHalfBigEndian(half[1..], (Half)value);
            WriteRaw(half);
        }
        else if ((double)(float)value == value)
        {
            Span<byte> single = stackalloc byte[5];
            single[0] = 0xFA;
            BinaryPrimitives.WriteSingleBigEndian(single[1..], (float)value);
            WriteRaw(single);
        }
        else
        {
            Span<byte> number = stackalloc byte[9];
            number[0] = 0xFB;
            BinaryPrimitives.WriteDoubleBigEndian(number[1..], value);
            WriteRaw(number);
        }
    }

    /// <summary>Writes a date and time as tag 0 with an RFC 3339 text in UTC (RFC 8949, 3.4.1).</summary>
    internal void WriteDateTime(DateTimeOffset value)
    {
        WriteTag(0);
        DateTime utc = value.UtcDateTime;
        WriteText(utc.Ticks % TimeSpan.TicksPerSecond == 0
            ? utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
            : utc.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Writes a value: <see langword="null"/>, a <see cref="bool"/>, a text, a number (integers, <see cref="double"/>,
    /// <see cref="float"/>, <see cref="Int128"/>), bytes (<see cref="byte"/>[] or <see cref="ReadOnlyMemory{T}"/>), a
    /// <see cref="DateTimeOffset"/>, a <see cref="CborTagged"/>, a <see cref="CborRaw"/>, a <see cref="CborMap"/>, a dictionary
    /// with text keys, or a sequence of values.
    /// </summary>
    internal void Write(object? value)
    {
        switch (value)
        {
            case null:
                WriteNull();
                break;
            case bool flag:
                WriteBoolean(flag);
                break;
            case string text:
                WriteText(text);
                break;
            case byte[] bytes:
                WriteBytes(bytes);
                break;
            case ReadOnlyMemory<byte> memory:
                WriteBytes(memory.Span);
                break;
            case byte or sbyte or short or ushort or int or uint or long:
                WriteInteger(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case ulong big:
                WriteUnsigned(big);
                break;
            case Int128 wide:
                WriteInteger(wide);
                break;
            case double number:
                WriteDouble(number);
                break;
            case float single:
                WriteDouble(single);
                break;
            case DateTimeOffset time:
                WriteDateTime(time);
                break;
            case CborTagged tagged:
                WriteTag(tagged.Tag);
                Write(tagged.Value);
                break;
            case CborRaw raw:
                WriteRaw(raw.Data.Span);
                break;
            case WideNumber wide:
                WriteWideUnsigned(wide.Value, wide.Width);
                break;
            case CborMap map:
                WriteMap(map.Entries.Select(e => (Encode(e.Key), Encode(e.Value))));
                break;
            case IDictionary dictionary:
                List<(byte[], byte[])> entries = new(dictionary.Count);
                foreach (DictionaryEntry entry in dictionary)
                {
                    entries.Add((Encode(entry.Key), Encode(entry.Value)));
                }

                WriteMap(entries);
                break;
            case IEnumerable sequence:
                List<object?> items = [.. sequence.Cast<object?>()];
                WriteArrayHeader(items.Count);
                foreach (object? item in items)
                {
                    Write(item);
                }

                break;
            default:
                throw new ArgumentException($"A value of type {value.GetType().Name} cannot be written as CBOR.", nameof(value));
        }
    }

    /// <summary>Writes a map from encoded keys and values, sorted by key bytes (RFC 8949, 4.2.1) and without a key twice.</summary>
    internal void WriteMap(IEnumerable<(byte[] Key, byte[] Value)> entries)
    {
        List<(byte[] Key, byte[] Value)> sorted = [.. entries];
        sorted.Sort((a, b) => a.Key.AsSpan().SequenceCompareTo(b.Key));
        for (int i = 1; i < sorted.Count; i++)
        {
            if (sorted[i - 1].Key.AsSpan().SequenceEqual(sorted[i].Key))
            {
                throw new ArgumentException("A map has the same key twice.");
            }
        }

        WriteMapHeader(sorted.Count);
        foreach ((byte[] key, byte[] value) in sorted)
        {
            WriteRaw(key);
            WriteRaw(value);
        }
    }
}
