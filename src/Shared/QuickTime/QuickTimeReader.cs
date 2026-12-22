using System;
using System.Buffers.Binary;
using System.IO;

namespace Egami.QuickTime;

// Sequential big-endian reads; reading past the end throws EndOfStreamException.
internal ref struct QuickTimeReader(ReadOnlySpan<byte> data, int position)
{
    private readonly ReadOnlySpan<byte> _data = data;

    public int Position { get; private set; } = Math.Min(position, data.Length);

    public readonly int Remaining => _data.Length - Position;

    public ReadOnlySpan<byte> ReadBytes(int count)
    {
        if ((uint)count > (uint)Remaining)
        {
            throw new EndOfStreamException("The data is truncated.");
        }

        ReadOnlySpan<byte> bytes = _data.Slice(Position, count);
        Position += count;
        return bytes;
    }

    public readonly byte Peek() => Remaining > 0 ? _data[Position] : throw new EndOfStreamException("The data is truncated.");

    public byte ReadByte() => ReadBytes(1)[0];

    public int ReadUInt16() => BinaryPrimitives.ReadUInt16BigEndian(ReadBytes(2));

    public uint ReadUInt32() => BinaryPrimitives.ReadUInt32BigEndian(ReadBytes(4));

    public void Skip(int count) => ReadBytes(count);
}
