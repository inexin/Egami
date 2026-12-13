using System.Buffers.Binary;
using System.Text;

namespace Egami.Fonts.Tests.TeX;

/// <summary>Builds GF files (gftype.web, sections 13 to 19) for the tests, with a postamble that matches the characters.</summary>
internal sealed class GfBuilder
{
    private readonly List<byte> _bytes = [];
    private readonly SortedDictionary<int, int> _last = [];
    private int _minM = int.MaxValue;
    private int _maxM = int.MinValue;
    private int _minN = int.MaxValue;
    private int _maxN = int.MinValue;
    private int _end;

    public GfBuilder(string comment = "made here")
    {
        _bytes.AddRange([247, 131, (byte)comment.Length]);
        _bytes.AddRange(Encoding.Latin1.GetBytes(comment));
        _end = _bytes.Count;
    }

    public GfBuilder Special(string text)
    {
        _bytes.AddRange([239, (byte)text.Length]);
        _bytes.AddRange(Encoding.Latin1.GetBytes(text));
        return this;
    }

    public GfBuilder NumSpecial(int value)
    {
        _bytes.Add(243);
        Number(value, 4);
        return this;
    }

    /// <summary>A character: boc, the commands, eoc.</summary>
    public GfBuilder Character(int code, int minM, int maxM, int minN, int maxN, params byte[] commands)
    {
        int start = _end;
        int back = _last.GetValueOrDefault(code & 255, -1);
        _bytes.Add(67);
        Number(code, 4).Number(back, 4).Number(minM, 4).Number(maxM, 4).Number(minN, 4).Number(maxN, 4);
        return Finish(code, start, minM, maxM, minN, maxN, commands);
    }

    /// <summary>The same with the one-byte boc1.</summary>
    public GfBuilder ShortCharacter(int code, int width, int maxM, int height, int maxN, params byte[] commands)
    {
        int start = _end;
        _bytes.AddRange([68, (byte)code, (byte)width, (byte)maxM, (byte)height, (byte)maxN]);
        return Finish(code, start, maxM - width, maxM, maxN - height, maxN, commands);
    }

    public byte[] Build()
    {
        var file = new GfBuilder(_bytes);
        int post = file._bytes.Count;
        file._bytes.Add(248);
        file.Number(_end, 4).Number(10 << 20, 4).Number(0x1234ABCD, 4).Number(272046, 4).Number(272046, 4);
        file.Number(_last.Count > 0 ? _minM : 0, 4).Number(_last.Count > 0 ? _maxM : 0, 4);
        file.Number(_last.Count > 0 ? _minN : 0, 4).Number(_last.Count > 0 ? _maxN : 0, 4);
        foreach ((int residue, int pointer) in _last)
        {
            file._bytes.AddRange([246, (byte)residue, 12]);
            file.Number(1 << 19, 4).Number(pointer, 4);
        }

        file._bytes.Add(249);
        file.Number(post, 4);
        file._bytes.Add(131);
        file._bytes.AddRange([223, 223, 223, 223]);
        while (file._bytes.Count % 4 != 0)
        {
            file._bytes.Add(223);
        }

        return [.. file._bytes];
    }

    private GfBuilder(List<byte> bytes) => _bytes.AddRange(bytes);

    private GfBuilder Finish(int code, int start, int minM, int maxM, int minN, int maxN, byte[] commands)
    {
        _bytes.AddRange(commands);
        _bytes.Add(69);
        _end = _bytes.Count;
        _last[code & 255] = start;
        (_minM, _maxM) = (Math.Min(_minM, minM), Math.Max(_maxM, maxM));
        (_minN, _maxN) = (Math.Min(_minN, minN), Math.Max(_maxN, maxN));
        return this;
    }

    private GfBuilder Number(long value, int length)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        _bytes.AddRange(bytes[(8 - length)..]);
        return this;
    }
}
