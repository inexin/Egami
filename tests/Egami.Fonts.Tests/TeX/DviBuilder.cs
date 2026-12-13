using System.Buffers.Binary;
using System.Text;

namespace Egami.Fonts.Tests.TeX;

/// <summary>Writes DVI commands (tex.web, sections 583 to 591) for the tests.</summary>
internal sealed class DviBuilder
{
    private readonly List<byte> _bytes = [];

    public int Position => _bytes.Count;

    public byte[] ToArray() => [.. _bytes];

    public DviBuilder Op(int opcode)
    {
        _bytes.Add((byte)opcode);
        return this;
    }

    /// <summary>A number in <paramref name="length"/> bytes, big-endian.</summary>
    public DviBuilder Number(long value, int length = 4)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        _bytes.AddRange(bytes[(8 - length)..]);
        return this;
    }

    public DviBuilder Text(string text)
    {
        _bytes.AddRange(Encoding.Latin1.GetBytes(text));
        return this;
    }

    /// <summary>A file of one page: a font, two characters, a rule, a special and movements.</summary>
    public static byte[] Sample()
    {
        var dvi = new DviBuilder();
        dvi.Op(247).Number(2, 1).Number(25400000).Number(473628672).Number(1000).Number(4, 1).Text("test");
        int page = dvi.Position;
        dvi.Op(139).Number(1);
        for (int i = 0; i < 9; i++)
        {
            dvi.Number(0);
        }

        dvi.Number(-1);
        dvi.Op(141).Op(160).Number(-65536);
        dvi.Font();
        dvi.Op(171).Op('o').Op(148).Number(3, 1).Op(147).Op('k').Op(128).Number(200, 1).Op(137).Number(26214).Number(65536);
        dvi.Op(239).Number(5, 1).Text("hello").Op(138).Op(142).Op(140);
        int post = dvi.Position;
        dvi.Op(248).Number(page).Number(25400000).Number(473628672).Number(1000).Number(655360).Number(655360).Number(1, 2).Number(1, 2);
        dvi.Font();
        dvi.Op(249).Number(post).Number(2, 1);
        for (int i = 0; i < 4 || dvi.Position % 4 != 0; i++)
        {
            dvi.Op(223);
        }

        return dvi.ToArray();
    }

    private void Font() =>
        Op(243).Number(0, 1).Number(0x4BF16079).Number(655360).Number(655360).Number(0, 1).Number(5, 1).Text("cmr10");
}
