using System.Buffers.Binary;
using System.Numerics;

namespace Egami.Metafiles.Cgm;

/// <summary>The precisions of the binary encoding (ISO/IEC 8632-3 clause 9 gives the defaults).</summary>
internal sealed record class CgmPrecisions
{
    public int Integer { get; set; } = 16;

    public int Index { get; set; } = 16;

    public int Name { get; set; } = 16;

    public int Colour { get; set; } = 8;

    public int ColourIndex { get; set; } = 8;

    public CgmRealFormat Real { get; set; } = CgmRealFormat.Fixed32;

    public bool RealVdc { get; set; }

    public int VdcInteger { get; set; } = 16;

    public CgmRealFormat VdcReal { get; set; } = CgmRealFormat.Fixed32;
}

/// <summary>The four real number forms of the binary encoding.</summary>
internal enum CgmRealFormat
{
    Fixed32,
    Fixed64,
    Float32,
    Float64,
}

/// <summary>
/// The binary encoding (ISO/IEC 8632-3): a command header word with class, id and length, the long form with its
/// partitions, parameters big-endian, commands on 16-bit boundaries. Nothing is copied unless the parameters are split over
/// partitions.
/// </summary>
internal sealed class CgmBinaryReader : CgmReader
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly long _base;
    private readonly CgmPrecisions _precisions;
    private ReadOnlyMemory<byte> _parameters;
    private byte[] _joined = [];
    private bool _pooled;
    private int _position;
    private int _at;

    public CgmBinaryReader(ReadOnlyMemory<byte> data, CgmPrecisions precisions, int start = 0, long baseOffset = 0)
    {
        _data = data;
        _precisions = precisions;
        _position = start;
        _base = baseOffset;
    }

    private int _bits;
    private int _bitAt;

    public override int Position => _position;

    /// <summary>Gets the precisions now in force.</summary>
    public CgmPrecisions Precisions => _precisions;

    public override bool HasMore => _at < _parameters.Length;

    /// <summary>Whether the data starts with BEGIN METAFILE and a name that fits its length.</summary>
    internal static bool LooksLikeBinaryCgm(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || (BinaryPrimitives.ReadUInt16BigEndian(data) & 0xFFE0) != 0x0020)
        {
            return false;
        }

        int length = data[1] & 0x1F;
        return length is 0 or 31 || data[2] == length - 1;
    }

    public override void Seek(int position) => _position = Math.Clamp(position, 0, _data.Length);

    public override CgmReader Fork() => new CgmBinaryReader(_data, _precisions with { }, _position, _base);

    public override CgmReader OpenRecord(ReadOnlySpan<byte> record) =>
        new CgmBinaryReader(default, _precisions with { }, 0, Offset) { _parameters = record.ToArray() };

    public override int ReadLocalPrecision()
    {
        _bits = 0;
        int bits = Signed(_precisions.Integer);
        return bits switch
        {
            0 => 0,
            1 or 2 or 4 or 8 or 16 or 24 => (1 << bits) - 1,
            32 => int.MaxValue,
            _ => throw new CorruptDataException("CGM", Offset, $"{Element} asks for a colour precision of {bits} bits."),
        };
    }

    public override uint ReadCellValue(int largest, bool index)
    {
        int bits = largest == 0 ? index ? _precisions.ColourIndex : _precisions.Colour
            : largest == int.MaxValue ? 32 : BitOperations.Log2((uint)largest) + 1;
        return ReadBits(bits);
    }

    public override bool ReadRunLengthMode() => Signed(16) == 0;

    /// <summary>A row of cells starts on a word boundary (ISO/IEC 8632-3, CELL ARRAY).</summary>
    public override void AlignRow()
    {
        _bits = 0;
        _at += _at & 1;
    }

    /// <summary>A run length is an integer that may stand in the middle of an octet, after narrow cells.</summary>
    public override int ReadRunCount()
    {
        int shift = 32 - _precisions.Integer;
        return (int)(ReadBits(_precisions.Integer) << shift) >> shift;
    }

    public override ReadOnlyMemory<byte> ReadBitstream()
    {
        ReadOnlyMemory<byte> rest = _parameters[Math.Min(_at, _parameters.Length)..];
        _at = _parameters.Length;
        return rest;
    }

    /// <summary>Up to 32 bits, the first in the high bits; whole octets are read as such.</summary>
    private uint ReadBits(int bits)
    {
        if (_bits == 0 && (bits & 7) == 0)
        {
            return Unsigned(bits);
        }

        uint value = 0;
        while (bits > 0)
        {
            if (_bits == 0)
            {
                _bitAt = Take(1)[0];
                _bits = 8;
            }

            int take = Math.Min(_bits, bits);
            _bits -= take;
            value = (value << take) | ((uint)(_bitAt >> _bits) & ((1u << take) - 1));
            bits -= take;
        }

        return value;
    }

    public override bool MoveNext()
    {
        ReadOnlySpan<byte> data = _data.Span;
        _at = 0;
        _bits = 0;
        _parameters = default;
        _pooled = false;
        if (_position + 2 > data.Length)
        {
            Truncated |= _position < data.Length;
            return false;
        }

        Offset = _base + _position;
        int header = BinaryPrimitives.ReadUInt16BigEndian(data[_position..]);
        _position += 2;
        Element = new CgmElement(header >> 12, (header >> 5) & 0x7F);
        int length = header & 0x1F;
        if (length < 31)
        {
            if (length > data.Length - _position)
            {
                return Fail();
            }

            _parameters = _data.Slice(_position, length);
            _position += length + (length & 1);
        }
        else if (!ReadPartitions(data))
        {
            return false;
        }

        _position = Math.Min(_position, data.Length);
        ApplyPrecision();
        return true;
    }

    public override int ReadInt() => Signed(_precisions.Integer);

    public override int ReadIndex() => Signed(_precisions.Index);

    public override int ReadEnum(ReadOnlySpan<string> words) => Signed(16);

    public override int ReadName() => Signed(_precisions.Name);

    public override double ReadReal() => Real(_precisions.Real);

    public override double ReadScaleFactor() => Real(_precisions.Real == CgmRealFormat.Float64 ? CgmRealFormat.Float64 : CgmRealFormat.Float32);

    public override double ReadVdc() => _precisions.RealVdc ? Real(_precisions.VdcReal) : Signed(_precisions.VdcInteger);

    public override int ReadColourIndex() => (int)Math.Min(Unsigned(_precisions.ColourIndex), int.MaxValue);

    public override uint ReadColourComponent() => Unsigned(_precisions.Colour);

    public override ReadOnlySpan<byte> ReadString()
    {
        int count = Take(1)[0];
        if (count < 255)
        {
            return Take(count);
        }

        // The long form: 15-bit chunk lengths, the top bit saying that another follows.
        int word = (int)Unsigned(16);
        ReadOnlySpan<byte> first = Take(word & 0x7FFF);
        if ((word & 0x8000) == 0)
        {
            return first;
        }

        List<byte> all = [.. first];
        do
        {
            word = (int)Unsigned(16);
            all.AddRange(Take(word & 0x7FFF));
        }
        while ((word & 0x8000) != 0);

        return all.ToArray();
    }

    public override CgmReader OpenNested()
    {
        ReadOnlyMemory<byte> rest = _parameters[_at..];
        if (_pooled)
        {
            rest = rest.ToArray();
        }

        _at = _parameters.Length;
        return new CgmBinaryReader(rest, _precisions, baseOffset: Offset);
    }

    private bool ReadPartitions(ReadOnlySpan<byte> data)
    {
        int total = 0;
        bool more;
        do
        {
            if (_position + 2 > data.Length)
            {
                return Fail();
            }

            int word = BinaryPrimitives.ReadUInt16BigEndian(data[_position..]);
            _position += 2;
            more = (word & 0x8000) != 0;
            int length = word & 0x7FFF;
            if (length > data.Length - _position)
            {
                return Fail();
            }

            if (total == 0 && !more)
            {
                _parameters = _data.Slice(_position, length);
            }
            else
            {
                if (_joined.Length < total + length)
                {
                    Array.Resize(ref _joined, Math.Max(total + length, (int)Math.Min(Math.Max(_joined.Length * 2L, 4096), data.Length)));
                }

                data.Slice(_position, length).CopyTo(_joined.AsSpan(total));
                _parameters = _joined.AsMemory(0, total + length);
                _pooled = true;
            }

            total += length;
            _position += length + (length & 1);
        }
        while (more);

        return true;
    }

    private bool Fail()
    {
        Truncated = true;
        _position = _data.Length;
        _parameters = default;
        return false;
    }

    /// <summary>Applies an element that says how later parameters are encoded; its parameters stay readable.</summary>
    private void ApplyPrecision()
    {
        switch (Element.Code)
        {
            case (1 << 7) | 3: // VDC TYPE
                _precisions.RealVdc = HasMore && Signed(16) == 1;
                break;
            case (1 << 7) | 4:
                _precisions.Integer = Bits();
                break;
            case (1 << 7) | 5:
                _precisions.Real = RealFormat() ?? _precisions.Real;
                break;
            case (1 << 7) | 6:
                _precisions.Index = Bits();
                break;
            case (1 << 7) | 7:
                _precisions.Colour = Bits();
                break;
            case (1 << 7) | 8:
                _precisions.ColourIndex = Bits();
                break;
            case (1 << 7) | 16:
                _precisions.Name = Bits();
                break;
            case (3 << 7) | 1:
                _precisions.VdcInteger = Bits();
                break;
            case (3 << 7) | 2:
                _precisions.VdcReal = RealFormat() ?? _precisions.VdcReal;
                break;
            default:
                return;
        }

        _at = 0;
    }

    /// <summary>A precision in bits; anything else leaves the parameters that follow unreadable, so the file is refused.</summary>
    private int Bits()
    {
        int bits = Signed(_precisions.Integer);
        return bits is 8 or 16 or 24 or 32
            ? bits
            : throw new CorruptDataException("CGM", Offset, $"{Element} asks for a precision of {bits} bits.");
    }

    private CgmRealFormat? RealFormat()
    {
        int form = Signed(16), first = Signed(_precisions.Integer), second = Signed(_precisions.Integer);
        return (form, first, second) switch
        {
            (0, 9, 23) => CgmRealFormat.Float32,
            (0, 12, 52) => CgmRealFormat.Float64,
            (1, 16, 16) => CgmRealFormat.Fixed32,
            (1, 32, 32) => CgmRealFormat.Fixed64,
            _ => throw new CorruptDataException("CGM", Offset, $"{Element} names no real format ({form}, {first}, {second})."),
        };
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count > _parameters.Length - _at)
        {
            throw new CorruptDataException("CGM", Offset, $"{Element} ends before its parameters do.");
        }

        ReadOnlySpan<byte> taken = _parameters.Span.Slice(_at, count);
        _at += count;
        return taken;
    }

    private uint Unsigned(int bits)
    {
        ReadOnlySpan<byte> bytes = Take(bits / 8);
        uint value = 0;
        foreach (byte b in bytes)
        {
            value = (value << 8) | b;
        }

        return value;
    }

    private int Signed(int bits)
    {
        int shift = 32 - bits;
        return (int)(Unsigned(bits) << shift) >> shift;
    }

    private double Real(CgmRealFormat format)
    {
        switch (format)
        {
            case CgmRealFormat.Fixed32:
                {
                    int whole = BinaryPrimitives.ReadInt16BigEndian(Take(2));
                    return whole + (BinaryPrimitives.ReadUInt16BigEndian(Take(2)) / 65536.0);
                }

            case CgmRealFormat.Fixed64:
                {
                    int whole = BinaryPrimitives.ReadInt32BigEndian(Take(4));
                    return whole + (BinaryPrimitives.ReadUInt32BigEndian(Take(4)) / 4294967296.0);
                }

            case CgmRealFormat.Float32:
                return Finite(BinaryPrimitives.ReadSingleBigEndian(Take(4)));
            default:
                return Finite(BinaryPrimitives.ReadDoubleBigEndian(Take(8)));
        }
    }

    /// <summary>The standard's profiles forbid NaN and infinity; such a value reads as 0, and huge ones are cut off.</summary>
    private static double Finite(double value) => double.IsFinite(value) ? Math.Clamp(value, -1e30, 1e30) : 0;
}
