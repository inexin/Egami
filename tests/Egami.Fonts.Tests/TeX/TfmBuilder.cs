using System.Buffers.Binary;
using System.Text;

namespace Egami.Fonts.Tests.TeX;

/// <summary>Builds TFM files (tftopl.web, sections 8 to 18) for the tests, valid or deliberately not.</summary>
internal sealed class TfmBuilder
{
    public const int One = 1 << 20;

    private readonly SortedDictionary<int, byte[]> _characters = [];

    public uint Checksum { get; set; } = 0x1234ABCD;

    public int DesignSize { get; set; } = 10 * One;

    /// <summary>Gets or sets the header length in words; the fields that fit are written.</summary>
    public int HeaderWords { get; set; } = 18;

    public string Scheme { get; set; } = "TeX text";

    public string Family { get; set; } = "Test";

    public byte Face { get; set; }

    public bool SevenBitSafe { get; set; }

    public List<uint> ExtraHeader { get; } = [];

    // Index 0 of each size table is zero.
    public List<int> Widths { get; } = [0, One / 2];

    public List<int> Heights { get; } = [0];

    public List<int> Depths { get; } = [0];

    public List<int> Italics { get; } = [0];

    public List<byte[]> Program { get; } = [];

    public List<int> Kerns { get; } = [];

    public List<byte[]> Recipes { get; } = [];

    public List<int> Parameters { get; } = [];

    /// <summary>Gets or sets the code range, else that of the characters added.</summary>
    public (int First, int Last)? Range { get; set; }

    public TfmBuilder Character(int code, int width = 1, int height = 0, int depth = 0, int italic = 0, int tag = 0, int remainder = 0)
    {
        _characters[code] = [(byte)width, (byte)((height << 4) | depth), (byte)((italic << 2) | tag), (byte)remainder];
        return this;
    }

    public TfmBuilder Characters(string text)
    {
        foreach (char c in text)
        {
            Character(c);
        }

        return this;
    }

    /// <summary>Makes a character's program the steps that follow.</summary>
    public TfmBuilder Label(int code)
    {
        // char_info's remainder is a byte; a program further on needs a restart step.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Program.Count, 255);
        byte[] entry = _characters[code];
        entry[2] = (byte)((entry[2] & 0xFC) | 1);
        entry[3] = (byte)Program.Count;
        return this;
    }

    public TfmBuilder Step(int skip, int next, int op, int remainder)
    {
        Program.Add([(byte)skip, (byte)next, (byte)op, (byte)remainder]);
        return this;
    }

    /// <summary>Adds a ligature step with op 4a+2b+c; <paramref name="skip"/> is 128 for the last step of a program.</summary>
    public TfmBuilder Ligature(int next, int op, int result, int skip = 0) => Step(skip, next, op, result);

    public TfmBuilder Kern(int next, int amount, int skip = 0)
    {
        Kerns.Add(amount);
        return Step(skip, next, 128 + ((Kerns.Count - 1) >> 8), (Kerns.Count - 1) & 255);
    }

    public byte[] Build()
    {
        int first = Range?.First ?? (_characters.Count == 0 ? 1 : _characters.Keys.First());
        int last = Range?.Last ?? (_characters.Count == 0 ? 0 : _characters.Keys.Last());

        var header = new byte[4 * Math.Max(HeaderWords, 18)];
        BinaryPrimitives.WriteUInt32BigEndian(header, Checksum);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), DesignSize);
        header[8] = (byte)Scheme.Length;
        Encoding.Latin1.GetBytes(Scheme, header.AsSpan(9, Math.Min(Scheme.Length, 39)));
        header[48] = (byte)Family.Length;
        Encoding.Latin1.GetBytes(Family, header.AsSpan(49, Math.Min(Family.Length, 19)));
        header[68] = SevenBitSafe ? (byte)128 : (byte)0;
        header[71] = Face;
        var body = new MemoryStream();
        body.Write(header, 0, 4 * Math.Min(HeaderWords, 18));
        foreach (uint word in ExtraHeader)
        {
            Write(body, (int)word);
        }

        int headerWords = (int)body.Length / 4;
        for (int c = first; c <= last; c++)
        {
            body.Write(_characters.GetValueOrDefault(c) ?? new byte[4]);
        }

        foreach (int value in Widths.Concat(Heights).Concat(Depths).Concat(Italics))
        {
            Write(body, value);
        }

        Program.ForEach(step => body.Write(step));
        Kerns.ForEach(k => Write(body, k));
        Recipes.ForEach(recipe => body.Write(recipe));
        Parameters.ForEach(p => Write(body, p));

        int[] sizes =
        [
            6 + ((int)body.Length / 4), headerWords, first, last, Widths.Count, Heights.Count, Depths.Count, Italics.Count,
            Program.Count, Kerns.Count, Recipes.Count, Parameters.Count,
        ];
        var file = new byte[24 + body.Length];
        for (int i = 0; i < sizes.Length; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(2 * i), (ushort)sizes[i]);
        }

        body.ToArray().CopyTo(file, 24);
        return file;
    }

    private static void Write(Stream stream, int word)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, word);
        stream.Write(bytes);
    }
}
