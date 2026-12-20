using System.Buffers.Binary;
using System.Text;

namespace Egami.Formats.Extended.PaintNet;

/// <summary>An object of a serialized stream: its class's name and member values, as data.</summary>
internal sealed class NrbfObject(string className, string[] memberNames, object?[] values)
{
    public string ClassName { get; } = className;

    public string[] MemberNames { get; } = memberNames;

    public object?[] Values { get; } = values;
}

/// <summary>A member or item that points at the object with an id, which may come later in the stream.</summary>
internal readonly record struct NrbfReference(int Id);

/// <summary>What a stream holds, and where it ends.</summary>
/// <param name="Root">The root object.</param>
/// <param name="Objects">Every object, string and array that has an id.</param>
/// <param name="End">The bytes the stream took, up to and including its end record.</param>
internal sealed record NrbfGraph(object? Root, Dictionary<int, object> Objects, int End)
{
    /// <summary>Returns the value, or the object a reference points at.</summary>
    public object? Resolve(object? value) => value is NrbfReference reference
        ? Objects.TryGetValue(reference.Id, out object? target) ? target : throw new CorruptDataException(NrbfReader.Format, -1, $"The serialized data refers to object {reference.Id}, which it does not have.")
        : value;
}

/// <summary>
/// Reads .NET's binary serialization format ([MS-NRBF]) into plain values: numbers, strings, <see cref="NrbfObject"/>s and
/// arrays. No type named in the data is ever looked up or created, so reading runs no code of the file's choosing.
/// </summary>
internal ref struct NrbfReader
{
    /// <summary>The most records nested in one another.</summary>
    public const int MaxDepth = 64;

    /// <summary>The most values the stream's records can hold together, its byte and other primitive arrays' items apart.</summary>
    public const int MaxValues = 1_000_000;

    /// <summary>The name of the format this stream is read for.</summary>
    public const string Format = "Paint.NET";

    private static readonly UTF8Encoding Utf8 = new(false, true);

    private readonly ReadOnlySpan<byte> _data;
    private readonly Dictionary<int, object> _objects;
    private readonly Dictionary<int, ClassShape> _shapes;
    private int _at;
    private int _values;

    private NrbfReader(ReadOnlySpan<byte> data)
    {
        _data = data;
        _objects = [];
        _shapes = [];
    }

    private enum Record : byte
    {
        Header = 0,
        ClassWithId = 1,
        SystemClassWithMembersAndTypes = 4,
        ClassWithMembersAndTypes = 5,
        ObjectString = 6,
        BinaryArray = 7,
        PrimitiveTyped = 8,
        Reference = 9,
        Null = 10,
        End = 11,
        Library = 12,
        NullMultiple256 = 13,
        NullMultiple = 14,
        PrimitiveArray = 15,
        ObjectArray = 16,
        StringArray = 17,
    }

    private enum BinaryType : byte
    {
        Primitive = 0,
        String = 1,
        Object = 2,
        SystemClass = 3,
        Class = 4,
        ObjectArray = 5,
        StringArray = 6,
        PrimitiveArray = 7,
    }

    private enum Primitive : byte
    {
        Boolean = 1,
        Byte = 2,
        Char = 3,
        Decimal = 5,
        Double = 6,
        Int16 = 7,
        Int32 = 8,
        Int64 = 9,
        SByte = 10,
        Single = 11,
        TimeSpan = 12,
        DateTime = 13,
        UInt16 = 14,
        UInt32 = 15,
        UInt64 = 16,
        Null = 17,
        String = 18,
    }

    /// <summary>Reads one stream, from its header record to its end record.</summary>
    /// <exception cref="CorruptDataException">The data is not a whole, well-formed stream.</exception>
    /// <exception cref="LimitExceededException">The stream holds more than <see cref="MaxValues"/> values or nests past <see cref="MaxDepth"/>.</exception>
    public static NrbfGraph Read(ReadOnlySpan<byte> data)
    {
        NrbfReader reader = new(data);
        return reader.ReadStream();
    }

    private NrbfGraph ReadStream()
    {
        if (Byte() != (byte)Record.Header)
        {
            throw Corrupt("it does not start with a header record");
        }

        int rootId = Int32();
        Int32();
        if (Int32() != 1 || Int32() != 0)
        {
            throw Corrupt("its version is not 1.0");
        }

        while (true)
        {
            Record record = (Record)Byte();
            if (record == Record.End)
            {
                object? root = _objects.TryGetValue(rootId, out object? found) ? found : throw Corrupt("it has no root object");
                return new NrbfGraph(root, _objects, _at);
            }

            Value(record, 0);
        }
    }

    /// <summary>Reads the rest of the record whose type byte was <paramref name="record"/> and returns its value.</summary>
    private object? Value(Record record, int depth)
    {
        while (record == Record.Library)
        {
            Int32();
            String();
            record = (Record)Byte();
        }

        if (depth >= MaxDepth)
        {
            throw new LimitExceededException("MaxNestingDepth", MaxDepth, depth + 1);
        }

        switch (record)
        {
            case Record.ClassWithId:
                {
                    int id = Int32(), of = Int32();
                    return _shapes.TryGetValue(of, out ClassShape? shape) ? Members(id, shape, depth) : throw Corrupt("an object repeats a class it has not described");
                }

            case Record.SystemClassWithMembersAndTypes:
            case Record.ClassWithMembersAndTypes:
                return Class(record == Record.ClassWithMembersAndTypes, depth);
            case Record.ObjectString:
                {
                    int id = Int32();
                    return Keep(id, String());
                }

            case Record.Reference:
                return new NrbfReference(Int32());
            case Record.Null:
                return null;
            case Record.PrimitiveTyped:
                return PrimitiveValue((Primitive)Byte());
            case Record.ObjectArray:
            case Record.StringArray:
                {
                    int id = Int32();
                    return Items(id, Count(Int32()), depth);
                }

            case Record.PrimitiveArray:
                {
                    int id = Int32(), length = Int32();
                    return Primitives(id, length, (Primitive)Byte());
                }

            case Record.BinaryArray:
                return BinaryArray(depth);
            default:

                // Records 2 and 3 give no member types, so their values cannot be told apart; method calls are not data.
                throw Corrupt($"it has a record of type {(byte)record} where a value belongs");
        }
    }

    private NrbfObject Class(bool library, int depth)
    {
        int id = Int32();
        string name = String();
        int count = Count(Int32());
        string[] names = new string[count];
        for (int i = 0; i < count; i++)
        {
            names[i] = String();
        }

        BinaryType[] types = new BinaryType[count];
        for (int i = 0; i < count; i++)
        {
            types[i] = (BinaryType)Byte();
        }

        Primitive[] primitives = new Primitive[count];
        for (int i = 0; i < count; i++)
        {
            primitives[i] = TypeInfo(types[i]);
        }

        if (library)
        {
            Int32();
        }

        ClassShape shape = new(name, names, types, primitives);
        _shapes[id] = shape;
        return Members(id, shape, depth);
    }

    /// <summary>Reads what follows a type's code to say which type it is, and returns a primitive's.</summary>
    private Primitive TypeInfo(BinaryType type)
    {
        switch (type)
        {
            case BinaryType.Primitive:
            case BinaryType.PrimitiveArray:
                return (Primitive)Byte();
            case BinaryType.SystemClass:
                String();
                return default;
            case BinaryType.Class:
                String();
                Int32();
                return default;
            case BinaryType.String:
            case BinaryType.Object:
            case BinaryType.ObjectArray:
            case BinaryType.StringArray:
                return default;
            default:
                throw Corrupt($"it has a member of type {(byte)type}");
        }
    }

    private NrbfObject Members(int id, ClassShape shape, int depth)
    {
        _values = Add(_values, shape.Names.Length);
        object?[] values = new object?[shape.Names.Length];

        // Kept before its members are read: one of them may be a class that repeats this one's shape.
        NrbfObject result = new(shape.Name, shape.Names, values);
        Keep(id, result);
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = shape.Types[i] == BinaryType.Primitive ? PrimitiveValue(shape.Primitives[i]) : Value((Record)Byte(), depth + 1);
        }

        return result;
    }

    private object BinaryArray(int depth)
    {
        int id = Int32();
        byte shape = Byte();
        int rank = Int32();
        if (shape > 5 || rank is < 1 or > 32)
        {
            throw Corrupt("it has an array of an unknown shape");
        }

        long length = 1;
        for (int i = 0; i < rank; i++)
        {
            int side = Int32();
            if (side < 0 || (length *= side) > int.MaxValue)
            {
                throw Corrupt("it has an array of an impossible size");
            }
        }

        // Shapes 3 to 5 have lower bounds, which do not matter to the items' order.
        if (shape >= 3)
        {
            Take((long)rank * 4);
        }

        BinaryType type = (BinaryType)Byte();
        Primitive primitive = TypeInfo(type);
        return type == BinaryType.Primitive ? Primitives(id, (int)length, primitive) : Items(id, Count((int)length), depth);
    }

    private object?[] Items(int id, int length, int depth)
    {
        object?[] items = new object?[length];
        Keep(id, items);
        for (int i = 0; i < length;)
        {
            Record record = (Record)Byte();
            while (record == Record.Library)
            {
                Int32();
                String();
                record = (Record)Byte();
            }

            if (record is Record.NullMultiple256 or Record.NullMultiple)
            {
                int nulls = record == Record.NullMultiple256 ? Byte() : Int32();
                if (nulls <= 0 || nulls > length - i)
                {
                    throw Corrupt("an array's nulls do not fit it");
                }

                i += nulls;
                continue;
            }

            items[i++] = Value(record, depth + 1);
        }

        return items;
    }

    /// <summary>Reads an array of primitives: bytes as a <see cref="byte"/> array, others as their values.</summary>
    private object Primitives(int id, int length, Primitive type)
    {
        if (length < 0)
        {
            throw Corrupt("it has an array of a negative length");
        }

        if (type == Primitive.Byte)
        {
            return Keep(id, Take(length).ToArray());
        }

        object?[] items = new object?[Count(length)];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = PrimitiveValue(type);
        }

        return Keep(id, items);
    }

    private object PrimitiveValue(Primitive type) => type switch
    {
        Primitive.Boolean => Byte() != 0,
        Primitive.Byte => Byte(),
        Primitive.SByte => (sbyte)Byte(),
        Primitive.Int16 => BinaryPrimitives.ReadInt16LittleEndian(Take(2)),
        Primitive.UInt16 => BinaryPrimitives.ReadUInt16LittleEndian(Take(2)),
        Primitive.Int32 => Int32(),
        Primitive.UInt32 => BinaryPrimitives.ReadUInt32LittleEndian(Take(4)),
        Primitive.Int64 or Primitive.TimeSpan or Primitive.DateTime => BinaryPrimitives.ReadInt64LittleEndian(Take(8)),
        Primitive.UInt64 => BinaryPrimitives.ReadUInt64LittleEndian(Take(8)),
        Primitive.Single => BinaryPrimitives.ReadSingleLittleEndian(Take(4)),
        Primitive.Double => BinaryPrimitives.ReadDoubleLittleEndian(Take(8)),
        Primitive.Char => Character(),
        Primitive.Decimal => String(),
        _ => throw Corrupt($"it has a value of primitive type {(byte)type}"),
    };

    /// <summary>Reads one character in UTF-8, whose first byte says how many there are.</summary>
    private string Character()
    {
        ReadOnlySpan<byte> rest = _data[_at..];
        int length = rest.IsEmpty ? 1 : rest[0] switch { < 0x80 => 1, < 0xE0 => 2, < 0xF0 => 3, _ => 4 };
        return Decode(Take(length));
    }

    /// <summary>Returns a count of values, having made sure the stream may hold that many more.</summary>
    private int Count(int count)
    {
        if (count < 0)
        {
            throw Corrupt("it has a negative count");
        }

        _values = Add(_values, count);
        return count;
    }

    private static int Add(int values, int more) =>
        (long)values + more <= MaxValues ? values + more : throw new LimitExceededException("MaxEntries", MaxValues, (long)values + more);

    private T Keep<T>(int id, T value)
        where T : class
    {
        // Negative ids are objects nothing refers to; they are never looked up.
        _values = Add(_values, 1);
        _objects[id] = value;
        return value;
    }

    private byte Byte() => Take(1)[0];

    private int Int32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

    /// <summary>Reads a string with its length before it, seven bits a byte, lowest first.</summary>
    private string String()
    {
        long length = 0;
        for (int shift = 0; ; shift += 7)
        {
            byte next = Byte();
            length |= (long)(next & 0x7F) << shift;
            if (next < 0x80)
            {
                break;
            }

            if (shift == 28)
            {
                throw Corrupt("it has a string length of more than five bytes");
            }
        }

        return Decode(Take(length));
    }

    private static string Decode(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return Utf8.GetString(bytes);
        }
        catch (ArgumentException)
        {
            throw Corrupt("it has text that is not UTF-8");
        }
    }

    private ReadOnlySpan<byte> Take(long count)
    {
        if (count > _data.Length - _at)
        {
            throw Corrupt("it ends too soon");
        }

        ReadOnlySpan<byte> taken = _data.Slice(_at, (int)count);
        _at += (int)count;
        return taken;
    }

    private static CorruptDataException Corrupt(string why) => new(Format, -1, $"The serialized data cannot be read: {why}.");

    private sealed record ClassShape(string Name, string[] Names, BinaryType[] Types, Primitive[] Primitives);
}
