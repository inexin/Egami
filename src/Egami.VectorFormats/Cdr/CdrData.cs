using System.Buffers.Binary;

namespace Egami.VectorFormats.Cdr;

/// <summary>A record's bytes ran out before a field the record's layout promises.</summary>
internal sealed class CdrTruncatedException : Exception
{
    public CdrTruncatedException()
        : base("The record ends early.")
    {
    }

    public CdrTruncatedException(string message)
        : base(message)
    {
    }

    public CdrTruncatedException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// A cursor over one record's bytes, little-endian, in the units of the file's version (docs/research/coreldraw: 16-bit coordinates
/// in 1/1000 inch before version 6, 32-bit ones in 1/254000 inch from it). Reading past the end throws
/// <see cref="CdrTruncatedException"/>, which the reader turns into a warning for that record.
/// </summary>
internal ref struct CdrData
{
    private readonly ReadOnlySpan<byte> _data;
    private readonly bool _bigEndian;

    public CdrData(ReadOnlySpan<byte> data, int version)
    {
        _data = data;
        Version = version;
    }

    /// <summary>A cursor over big-endian bytes when <paramref name="bigEndian"/> is set, as in a CMX <c>RIFX</c> file.</summary>
    public CdrData(ReadOnlySpan<byte> data, int version, bool bigEndian)
    {
        _data = data;
        Version = version;
        _bigEndian = bigEndian;
    }

    /// <summary>Gets the file's version, 100 times CorelDRAW's major version (1300 for X3).</summary>
    public int Version { get; }

    /// <summary>Gets or sets the position in the record.</summary>
    public int Position { get; set; }

    /// <summary>Gets the record's length.</summary>
    public readonly int Length => _data.Length;

    /// <summary>Gets the bytes left after the position.</summary>
    public readonly int Remaining => Math.Max(0, _data.Length - Position);

    /// <summary>Gets a value indicating whether numbers are big-endian.</summary>
    public readonly bool BigEndian => _bigEndian;

    /// <summary>Gets the record's bytes.</summary>
    public readonly ReadOnlySpan<byte> All => _data;

    /// <summary>Gets a value indicating whether coordinates are 32-bit (version 6 and later).</summary>
    public readonly bool Wide => Version >= 600;

    public void Skip(int count)
    {
        if (count < 0 || count > Remaining)
        {
            throw new CdrTruncatedException();
        }

        Position += count;
    }

    public ReadOnlySpan<byte> Bytes(int count)
    {
        if (count < 0 || count > Remaining)
        {
            throw new CdrTruncatedException();
        }

        ReadOnlySpan<byte> bytes = _data.Slice(Position, count);
        Position += count;
        return bytes;
    }

    public byte U8() => Bytes(1)[0];

    public ushort U16() => _bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(Bytes(2)) : BinaryPrimitives.ReadUInt16LittleEndian(Bytes(2));

    public short S16() => _bigEndian ? BinaryPrimitives.ReadInt16BigEndian(Bytes(2)) : BinaryPrimitives.ReadInt16LittleEndian(Bytes(2));

    public uint U32() => _bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(Bytes(4)) : BinaryPrimitives.ReadUInt32LittleEndian(Bytes(4));

    public int S32() => _bigEndian ? BinaryPrimitives.ReadInt32BigEndian(Bytes(4)) : BinaryPrimitives.ReadInt32LittleEndian(Bytes(4));

    public double F64()
    {
        double value = _bigEndian ? BinaryPrimitives.ReadDoubleBigEndian(Bytes(8)) : BinaryPrimitives.ReadDoubleLittleEndian(Bytes(8));
        return double.IsFinite(value) ? value : 0;
    }

    /// <summary>A word: <c>u32</c> from version 6, <c>u16</c> before.</summary>
    public uint Word() => Wide ? U32() : U16();

    /// <summary>A coordinate in inches.</summary>
    public double Coord() => Wide ? S32() / 254000.0 : S16() / 1000.0;

    /// <summary>An angle in radians.</summary>
    public double Angle() => (Wide ? S32() / 1_000_000.0 : S16() / 10.0) * Math.PI / 180;

    /// <summary>A 16.16 fixed-point number.</summary>
    public double Fixed()
    {
        uint value = U32();
        return (short)(value >> 16) + ((value & 0xFFFF) / 65536.0);
    }
}
