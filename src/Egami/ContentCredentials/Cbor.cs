using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Egami.ContentCredentials;

/// <summary>
/// Reads CBOR (RFC 8949): checks that a data item is well-formed (section 5.3 and appendix C) and writes it as JSON, the form
/// the typed assertion decoders and the public <see cref="JsonElement"/> values share.
/// </summary>
internal static class Cbor
{
    /// <summary>The deepest nesting a data item may have. Deeper input is refused as hostile.</summary>
    internal const int MaxDepth = 64;

    private const int Break = 0xFF;

    /// <summary>
    /// Returns whether <paramref name="data"/> is exactly one well-formed data item. Nesting beyond <see cref="MaxDepth"/>
    /// throws <see cref="CorruptDataException"/>.
    /// </summary>
    internal static bool IsWellFormed(ReadOnlySpan<byte> data)
    {
        int position = 0;
        return Skip(data, ref position, 0) && position == data.Length;
    }

    /// <summary>Gets the length of the well-formed data item that starts <paramref name="data"/>, whatever follows it.</summary>
    internal static bool TryGetLength(ReadOnlySpan<byte> data, out int length)
    {
        length = 0;
        return Skip(data, ref length, 0);
    }

    /// <summary>
    /// Converts one well-formed data item to JSON: byte strings become Base64 text, tags become their content, map keys that are
    /// not text become their JSON text (arrays, maps and tags as keys become the Base64 of their CBOR bytes), and NaN and
    /// infinities become text.
    /// </summary>
    internal static JsonElement ToJson(ReadOnlySpan<byte> data, bool wrapBytes = false)
    {
        ArrayBufferWriter<byte> buffer = new(Math.Max(64, data.Length));
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { SkipValidation = true, MaxDepth = MaxDepth + 8 }))
        {
            int position = 0;
            Write(writer, data, ref position, wrapBytes);
        }

        Utf8JsonReader reader = new(buffer.WrittenSpan, new JsonReaderOptions { MaxDepth = MaxDepth + 8 });
        return JsonElement.ParseValue(ref reader);
    }

    private static bool Skip(ReadOnlySpan<byte> data, ref int position, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new CorruptDataException("C2PA", position, $"CBOR nests deeper than {MaxDepth} levels.");
        }

        if (!ReadHead(data, ref position, out int major, out int info, out ulong argument))
        {
            return false;
        }

        bool indefinite = info == 31;
        switch (major)
        {
            case 0 or 1:
                return !indefinite;
            case 2 or 3:
                if (!indefinite)
                {
                    return Advance(data, ref position, argument);
                }

                // Chunks are definite strings of the same major type (appendix C).
                while (position < data.Length && data[position] != Break)
                {
                    if (!ReadHead(data, ref position, out int chunk, out int chunkInfo, out ulong length)
                        || chunk != major || chunkInfo == 31 || !Advance(data, ref position, length))
                    {
                        return false;
                    }
                }

                return position++ < data.Length;
            case 4 or 5:
                int perItem = major == 4 ? 1 : 2;
                if (!indefinite)
                {
                    // Each item takes a byte or more, so a longer count cannot be real.
                    if (argument > (ulong)(data.Length - position))
                    {
                        return false;
                    }

                    for (long i = (long)argument * perItem; i > 0; i--)
                    {
                        if (!Skip(data, ref position, depth + 1))
                        {
                            return false;
                        }
                    }

                    return true;
                }

                while (position < data.Length && data[position] != Break)
                {
                    for (int i = 0; i < perItem; i++)
                    {
                        if (!Skip(data, ref position, depth + 1))
                        {
                            return false;
                        }
                    }
                }

                return position++ < data.Length;
            case 6:
                return !indefinite && Skip(data, ref position, depth + 1);
            default:
                // A break outside an indefinite item, or a two-byte simple value below 32, is not well-formed.
                return !indefinite && !(info == 24 && argument < 32);
        }
    }

    private static bool Advance(ReadOnlySpan<byte> data, ref int position, ulong length)
    {
        if (length > (ulong)(data.Length - position))
        {
            return false;
        }

        position += (int)length;
        return true;
    }

    internal static bool ReadHead(ReadOnlySpan<byte> data, ref int position, out int major, out int info, out ulong argument)
    {
        argument = 0;
        if (position >= data.Length)
        {
            major = info = 0;
            return false;
        }

        byte first = data[position++];
        major = first >> 5;
        info = first & 31;
        if (info < 24)
        {
            argument = (ulong)info;
            return true;
        }

        if (info == 31)
        {
            return true;
        }

        if (info > 27)
        {
            return false;
        }

        int bytes = 1 << (info - 24);
        if (bytes > data.Length - position)
        {
            return false;
        }

        ReadOnlySpan<byte> field = data.Slice(position, bytes);
        position += bytes;
        argument = bytes switch
        {
            1 => field[0],
            2 => BinaryPrimitives.ReadUInt16BigEndian(field),
            4 => BinaryPrimitives.ReadUInt32BigEndian(field),
            _ => BinaryPrimitives.ReadUInt64BigEndian(field),
        };
        return true;
    }

    // The input has passed IsWellFormed, so lengths and nesting need no further checks.
    private static void Write(Utf8JsonWriter writer, ReadOnlySpan<byte> data, ref int position, bool wrapBytes)
    {
        ReadHead(data, ref position, out int major, out int info, out ulong argument);
        bool indefinite = info == 31;
        switch (major)
        {
            case 0:
                writer.WriteNumberValue(argument);
                break;
            case 1:
                if (argument <= long.MaxValue)
                {
                    writer.WriteNumberValue(-1 - (long)argument);
                }
                else
                {
                    writer.WriteRawValue((-1 - (Int128)argument).ToString(CultureInfo.InvariantCulture), skipInputValidation: true);
                }

                break;
            case 2:
                if (wrapBytes)
                {
                    // The crJSON form of a byte string.
                    writer.WriteStringValue("b64'" + Convert.ToBase64String(ReadString(data, ref position, indefinite, argument)) + "'");
                }
                else
                {
                    writer.WriteBase64StringValue(ReadString(data, ref position, indefinite, argument));
                }

                break;
            case 3:
                writer.WriteStringValue(ReadString(data, ref position, indefinite, argument));
                break;
            case 4:
                writer.WriteStartArray();
                for (ulong i = 0; indefinite ? data[position] != Break : i < argument; i++)
                {
                    Write(writer, data, ref position, wrapBytes);
                }

                position += indefinite ? 1 : 0;
                writer.WriteEndArray();
                break;
            case 5:
                writer.WriteStartObject();
                for (ulong i = 0; indefinite ? data[position] != Break : i < argument; i++)
                {
                    WriteKey(writer, data, ref position);
                    Write(writer, data, ref position, wrapBytes);
                }

                position += indefinite ? 1 : 0;
                writer.WriteEndObject();
                break;
            case 6:
                Write(writer, data, ref position, wrapBytes);
                break;
            default:
                WriteSimple(writer, info, argument);
                break;
        }
    }

    private static void WriteKey(Utf8JsonWriter writer, ReadOnlySpan<byte> data, ref int position)
    {
        int start = position;
        ReadHead(data, ref position, out int major, out int info, out ulong argument);
        if (major is 2 or 3)
        {
            ReadOnlySpan<byte> text = ReadString(data, ref position, info == 31, argument);
            if (major == 3)
            {
                writer.WritePropertyName(text);
            }
            else
            {
                writer.WritePropertyName(Convert.ToBase64String(text));
            }

            return;
        }

        position = start;
        Skip(data, ref position, 0);

        // The JSON text of a key that holds further keys would be escaped again at every level, doubling each time.
        if (major is 4 or 5 or 6)
        {
            writer.WritePropertyName(Convert.ToBase64String(data[start..position]));
        }
        else
        {
            writer.WritePropertyName(ToJson(data[start..position]).GetRawText());
        }
    }

    private static ReadOnlySpan<byte> ReadString(ReadOnlySpan<byte> data, ref int position, bool indefinite, ulong argument)
    {
        if (!indefinite)
        {
            ReadOnlySpan<byte> text = data.Slice(position, (int)argument);
            position += (int)argument;
            return text;
        }

        ArrayBufferWriter<byte> joined = new();
        while (data[position] != Break)
        {
            ReadHead(data, ref position, out _, out _, out ulong length);
            joined.Write(data.Slice(position, (int)length));
            position += (int)length;
        }

        position++;
        return joined.WrittenSpan;
    }

    private static void WriteSimple(Utf8JsonWriter writer, int info, ulong argument)
    {
        switch (info)
        {
            case 20 or 21:
                writer.WriteBooleanValue(info == 21);
                return;
            case 25:
                WriteNumber(writer, (double)BitConverter.UInt16BitsToHalf((ushort)argument));
                return;
            case 26:
                WriteNumber(writer, BitConverter.UInt32BitsToSingle((uint)argument));
                return;
            case 27:
                WriteNumber(writer, BitConverter.UInt64BitsToDouble(argument));
                return;
            case < 20 or 24:
                writer.WriteNumberValue(argument);
                return;
            default:
                writer.WriteNullValue();
                return;
        }
    }

    private static void WriteNumber(Utf8JsonWriter writer, double value)
    {
        if (double.IsFinite(value))
        {
            writer.WriteNumberValue(value);
        }
        else
        {
            writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
        }
    }
}
