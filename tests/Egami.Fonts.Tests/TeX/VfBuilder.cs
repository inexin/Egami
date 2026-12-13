using System.Buffers.Binary;
using System.Text;

namespace Egami.Fonts.Tests.TeX;

/// <summary>Builds VF files (vftovp.web, sections 6 to 9) for the tests, valid or deliberately not.</summary>
internal sealed class VfBuilder
{
    private readonly List<byte> _fonts = [];
    private readonly List<byte> _packets = [];

    public string Comment { get; set; } = "made here";

    public uint Checksum { get; set; } = 0x1234ABCD;

    public int DesignSize { get; set; } = 10 << 20;

    public VfBuilder Font(
        int number = 0, string name = "cmr10", string area = "", uint checksum = 0, int scale = 1 << 20, int designSize = 10 << 20)
    {
        int length = number is >= 0 and < 256 ? 1 : number is >= 0 and < 65536 ? 2 : number is >= 0 and < (1 << 24) ? 3 : 4;
        _fonts.Add((byte)(242 + length));
        Number(_fonts, number, length);
        Number(_fonts, checksum, 4);
        Number(_fonts, scale, 4);
        Number(_fonts, designSize, 4);
        Number(_fonts, area.Length, 1);
        Number(_fonts, name.Length, 1);
        _fonts.AddRange(Encoding.Latin1.GetBytes(area + name));
        return this;
    }

    /// <summary>Adds a packet in the short form, or the long one when it does not fit or it is asked for.</summary>
    public VfBuilder Character(int code, int width, byte[] packet, bool longForm = false)
    {
        if (longForm || packet.Length > 241 || code is < 0 or > 255 || width is < 0 or >= (1 << 24))
        {
            _packets.Add(242);
            Number(_packets, packet.Length, 4);
            Number(_packets, code, 4);
            Number(_packets, width, 4);
        }
        else
        {
            _packets.Add((byte)packet.Length);
            _packets.Add((byte)code);
            Number(_packets, width, 3);
        }

        _packets.AddRange(packet);
        return this;
    }

    public byte[] Build()
    {
        var file = new List<byte> { 247, 202, (byte)Comment.Length };
        file.AddRange(Encoding.Latin1.GetBytes(Comment));
        Number(file, Checksum, 4);
        Number(file, DesignSize, 4);
        file.AddRange(_fonts);
        file.AddRange(_packets);
        do
        {
            file.Add(248);
        }
        while (file.Count % 4 != 0);

        return [.. file];
    }

    private static void Number(List<byte> to, long value, int length)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        to.AddRange(bytes[(8 - length)..]);
    }
}
