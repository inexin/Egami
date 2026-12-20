using System.Text;

namespace Egami.Formats.Extended.Tests.PaintNet;

/// <summary>Writes [MS-NRBF] records, for tests.</summary>
internal sealed class NrbfWriter
{
    private readonly List<byte> _data = [0];

    public NrbfWriter(int rootId = 1) => Int(rootId, -1, 1, 0);

    public NrbfWriter Byte(params byte[] values)
    {
        _data.AddRange(values);
        return this;
    }

    public NrbfWriter Int(params int[] values)
    {
        foreach (int value in values)
        {
            _data.AddRange(BitConverter.GetBytes(value));
        }

        return this;
    }

    // The test's strings are short: one length byte.
    public NrbfWriter Text(params string[] values)
    {
        foreach (string value in values)
        {
            _data.Add((byte)value.Length);
            _data.AddRange(Encoding.ASCII.GetBytes(value));
        }

        return this;
    }

    public byte[] End() => Byte(11).ToArray();

    public byte[] ToArray() => [.. _data];
}
