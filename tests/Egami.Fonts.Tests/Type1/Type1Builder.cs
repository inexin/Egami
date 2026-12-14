using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Egami.Fonts.Tests.Type1;

/// <summary>Writes synthetic Type 1 font programs (Adobe Type 1 Font Format); the fuzz target takes its seeds from it too.</summary>
internal sealed class Type1Builder
{
    public string FontName { get; set; } = "Test-Roman";

    public string ClearExtra { get; set; } = "/FontMatrix [0.001 0 0 0.001 0 0] readonly def";

    public string FontInfo { get; set; } = "/FullName (Test Roman) readonly def /FamilyName (Test) readonly def /Weight (Medium) readonly def /ItalicAngle 0 def /isFixedPitch false def";

    public string Encoding { get; set; } = "/Encoding StandardEncoding def";

    public int? LenIV { get; set; }

    public bool Hex { get; set; }

    /// <summary>The first byte of the eexec ciphertext, when the test chooses it.</summary>
    public byte? FirstCipherByte { get; set; }

    public List<(string Name, byte[] Code)> Glyphs { get; } = [(".notdef", CharString(0, 250, "hsbw", "endchar"))];

    public List<byte[]> Subrs { get; } = [];

    private static readonly Dictionary<string, int> s_commands = new(StringComparer.Ordinal)
    {
        ["hstem"] = 1,
        ["vstem"] = 3,
        ["vmoveto"] = 4,
        ["rlineto"] = 5,
        ["hlineto"] = 6,
        ["vlineto"] = 7,
        ["rrcurveto"] = 8,
        ["closepath"] = 9,
        ["callsubr"] = 10,
        ["return"] = 11,
        ["hsbw"] = 13,
        ["endchar"] = 14,
        ["rmoveto"] = 21,
        ["hmoveto"] = 22,
        ["vhcurveto"] = 30,
        ["hvcurveto"] = 31,
        ["dotsection"] = 1200,
        ["vstem3"] = 1201,
        ["hstem3"] = 1202,
        ["seac"] = 1206,
        ["sbw"] = 1207,
        ["div"] = 1212,
        ["callothersubr"] = 1216,
        ["pop"] = 1217,
        ["setcurrentpoint"] = 1233,
    };

    /// <summary>Encodes a charstring (sections 6.2 and 6.3): integers, and command names.</summary>
    public static byte[] CharString(params object[] items)
    {
        var code = new List<byte>();
        foreach (object item in items)
        {
            if (item is string command)
            {
                int value = s_commands[command];
                if (value >= 1200)
                {
                    code.Add(12);
                    value -= 1200;
                }

                code.Add((byte)value);
                continue;
            }

            int v = (int)item;
            if (v is >= -107 and <= 107)
            {
                code.Add((byte)(v + 139));
            }
            else if (v is >= 108 and <= 1131)
            {
                code.Add((byte)(((v - 108) >> 8) + 247));
                code.Add((byte)(v - 108));
            }
            else if (v is >= -1131 and <= -108)
            {
                code.Add((byte)(((-v - 108) >> 8) + 251));
                code.Add((byte)(-v - 108));
            }
            else
            {
                code.Add(255);
                var four = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(four, v);
                code.AddRange(four);
            }
        }

        return [.. code];
    }

    /// <summary>The four subroutines of section 8.4, which flex and hint replacement call.</summary>
    public Type1Builder WithStandardSubrs()
    {
        Subrs.Add(CharString(3, 0, "callothersubr", "pop", "pop", "setcurrentpoint", "return"));
        Subrs.Add(CharString(0, 1, "callothersubr", "return"));
        Subrs.Add(CharString(0, 2, "callothersubr", "return"));
        Subrs.Add(CharString("return"));
        return this;
    }

    public Type1Builder Glyph(string name, params object[] items)
    {
        Glyphs.Add((name, CharString(items)));
        return this;
    }

    public static byte[] Encrypt(ReadOnlySpan<byte> plain, ushort key, int lead, byte? first = null)
    {
        var cipher = new byte[plain.Length + lead];
        uint r = key;
        for (int i = 0; i < cipher.Length; i++)
        {
            byte c = i == 0 && first is byte chosen ? chosen : (byte)((i < lead ? 0 : plain[i - lead]) ^ (r >> 8));
            cipher[i] = c;
            r = (((c + r) * 52845) + 22719) & 0xFFFF;
        }

        return cipher;
    }

    /// <summary>The three parts of a program: clear text, ciphertext (binary) and the zeros after it.</summary>
    public (byte[] Clear, byte[] Cipher, byte[] Tail) Parts()
    {
        string clear = string.Create(CultureInfo.InvariantCulture, $"""
            %!PS-AdobeFont-1.0: {FontName} 001.000
            11 dict begin
            /FontInfo 8 dict dup begin
            {FontInfo}
            end readonly def
            /FontName /{FontName} def
            /PaintType 0 def
            /FontType 1 def
            {ClearExtra}
            {Encoding}
            /FontBBox {"{"}0 -200 1000 900{"}"} readonly def
            currentdict end
            currentfile eexec

            """).Replace("\r\n", "\n", StringComparison.Ordinal);

        var secret = new MemoryStream();
        void Text(string text) => secret.Write(System.Text.Encoding.Latin1.GetBytes(text));
        int lead = LenIV ?? 4;
        void Entry(byte[] code)
        {
            byte[] bytes = lead < 0 ? code : Encrypt(code, 4330, lead);
            Text(string.Create(CultureInfo.InvariantCulture, $"{bytes.Length} RD "));
            secret.Write(bytes);
        }

        Text("dup /Private 8 dict dup begin\n/RD {string currentfile exch readstring pop} executeonly def\n");
        Text("/ND {noaccess def} executeonly def\n/NP {noaccess put} executeonly def\n");
        if (LenIV is not null)
        {
            Text(string.Create(CultureInfo.InvariantCulture, $"/lenIV {lead} def\n"));
        }

        Text(string.Create(CultureInfo.InvariantCulture, $"/Subrs {Subrs.Count} array\n"));
        for (int i = 0; i < Subrs.Count; i++)
        {
            Text(string.Create(CultureInfo.InvariantCulture, $"dup {i} "));
            Entry(Subrs[i]);
            Text(" NP\n");
        }

        Text(string.Create(CultureInfo.InvariantCulture, $"ND\n2 index /CharStrings {Glyphs.Count} dict dup begin\n"));
        foreach ((string name, byte[] code) in Glyphs)
        {
            Text($"/{name} ");
            Entry(code);
            Text(" ND\n");
        }

        Text("end\nend\nreadonly put\nnoaccess put\ndup /FontName get exch definefont pop\nmark currentfile closefile\n");
        var tail = new StringBuilder();
        for (int i = 0; i < 8; i++)
        {
            tail.Append('0', 64).Append('\n');
        }

        tail.Append("cleartomark\n");
        return (System.Text.Encoding.Latin1.GetBytes(clear), Encrypt(secret.ToArray(), 55665, 4, FirstCipherByte), System.Text.Encoding.Latin1.GetBytes(tail.ToString()));
    }

    public byte[] ToPfa()
    {
        (byte[] clear, byte[] cipher, byte[] tail) = Parts();
        if (!Hex)
        {
            return [.. clear, .. cipher, .. tail];
        }

        var hex = new StringBuilder();
        for (int i = 0; i < cipher.Length; i++)
        {
            hex.Append(cipher[i].ToString("x2", CultureInfo.InvariantCulture));
            if (i % 32 == 31)
            {
                hex.Append('\n');
            }
        }

        return [.. clear, .. System.Text.Encoding.Latin1.GetBytes(hex.Append('\n').ToString()), .. tail];
    }

    public byte[] ToPfb()
    {
        (byte[] clear, byte[] cipher, byte[] tail) = Parts();
        var file = new List<byte>();
        void Segment(byte type, byte[] data)
        {
            file.Add(0x80);
            file.Add(type);
            var length = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, data.Length);
            file.AddRange(length);
            file.AddRange(data);
        }

        Segment(1, clear);
        Segment(2, cipher);
        Segment(1, tail);
        file.Add(0x80);
        file.Add(3);
        return [.. file];
    }
}
