using System.Buffers.Binary;
using System.Text;

namespace Egami.Metafiles.Tests;

/// <summary>Writes small EMF and EMF+ files by hand, 200 by 200 pixels.</summary>
internal static class MetafileBytes
{
    private const uint Version = 0xDBC01002;

    /// <summary>A block of 32-bit values, floats by their bits.</summary>
    public static byte[] Values(params object[] values)
    {
        List<byte> bytes = [];
        Span<byte> four = stackalloc byte[4];
        foreach (object value in values)
        {
            switch (value)
            {
                case byte[] raw:
                    bytes.AddRange(raw);
                    continue;
                case float f:
                    BinaryPrimitives.WriteSingleLittleEndian(four, f);
                    break;
                case uint u:
                    BinaryPrimitives.WriteUInt32LittleEndian(four, u);
                    break;
                default:
                    BinaryPrimitives.WriteInt32LittleEndian(four, (int)value);
                    break;
            }

            bytes.AddRange(four);
        }

        return [.. bytes];
    }

    /// <summary>An EMF record, padded to four bytes.</summary>
    public static byte[] Record(int type, params object[] values)
    {
        byte[] body = Values(values);
        int padded = (body.Length + 3) & ~3;
        byte[] record = new byte[8 + padded];
        Values(type, record.Length).CopyTo(record, 0);
        body.CopyTo(record, 8);
        return record;
    }

    /// <summary>An EMF+ record.</summary>
    public static byte[] Plus(int type, int flags, params object[] values)
    {
        byte[] body = Values(values);
        int padded = (body.Length + 3) & ~3;
        byte[] record = new byte[12 + padded];
        Values(type | (flags << 16), record.Length, body.Length).CopyTo(record, 0);
        body.CopyTo(record, 12);
        return record;
    }

    /// <summary>An EMF+ Object record.</summary>
    public static byte[] Object(int type, int id, params object[] values) => Plus(0x4008, (type << 8) | id, [(object)Version, .. values]);

    /// <summary>An EMF+ DrawImage of an image object's source rectangle into a destination rectangle.</summary>
    public static byte[] DrawImage(int id, float size, float at = 0) => Plus(0x401A, id, -1, 2, 0f, 0f, size, size, at, at, size, size);

    /// <summary>A file of EMF records between the header and the end.</summary>
    public static byte[] Emf(params byte[][] records)
    {
        byte[] body = [.. records.SelectMany(r => r)];
        byte[] end = Record(14, 0, 16, 20);
        byte[] header = Record(
            1, 0, 0, 199, 199, 0, 0, 5292, 5292, 0x464D4520, 0x10000, 88 + body.Length + end.Length, records.Length + 2, 64, 0, 0, 0, 200, 200, 53, 53);
        return [.. header, .. body, .. end];
    }

    /// <summary>An EMF+ file: the records in one comment after the EMF+ header.</summary>
    public static byte[] EmfPlus(params byte[][] records)
    {
        byte[] plus = [.. Plus(0x4001, 0, Version, 1, 96, 96), .. records.SelectMany(r => r), .. Plus(0x4002, 0)];
        return Emf(Record(70, plus.Length + 4, Encoding.ASCII.GetBytes("EMF+"), plus));
    }
}
