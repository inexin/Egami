using System.Text;

using Egami.Fonts.Cff;
using Egami.Fonts.Subsetting;

namespace Egami.Fonts.Type1;

// The bare CFF font (Adobe Technical Note #5176) a Type 1 program becomes: header, Name, Top DICT, String and empty global
// subroutine INDEXes, charset, encoding, CharStrings and Private DICT.
internal static class Type1CffWriter
{
    private static readonly double[] s_defaultMatrix = [0.001, 0, 0, 0.001, 0, 0];

    public static byte[] Write(Type1Font font, IReadOnlyList<byte[]> charStrings)
    {
        var strings = new List<byte[]>();
        var added = new Dictionary<string, int>(StringComparer.Ordinal);
        int Sid(string text)
        {
            if (CffStandardStrings.TryGetSid(text, out int sid) || added.TryGetValue(text, out sid))
            {
                return sid;
            }

            sid = CffStandardStrings.Count + strings.Count;
            strings.Add(Encoding.Latin1.GetBytes(text));
            added.Add(text, sid);
            return sid;
        }

        var top = new List<(int Op, double[] Operands)>();
        if (font.FullName is { Length: > 0 } fullName)
        {
            top.Add((2, [Sid(fullName)]));
        }

        if (font.FamilyName is { Length: > 0 } familyName)
        {
            top.Add((3, [Sid(familyName)]));
        }

        if (font.Weight is { Length: > 0 } weight)
        {
            top.Add((4, [Sid(weight)]));
        }

        if (font.IsFixedPitch)
        {
            top.Add((1201, [1]));
        }

        if (font.ItalicAngle != 0)
        {
            top.Add((1202, [font.ItalicAngle]));
        }

        top.Add((CffFont.OpFontBBox, [.. font.FontBox]));
        if (!font.FontMatrix.SequenceEqual(s_defaultMatrix))
        {
            top.Add((CffFont.OpFontMatrix, [.. font.FontMatrix]));
        }

        var charset = new ByteWriter();
        charset.U8(0);
        for (int g = 1; g < font.GlyphNames.Count; g++)
        {
            charset.U16(Sid(font.GlyphNames[g]));
        }

        byte[]? encoding = font.UsesStandardEncoding ? null : WriteEncoding(font, Sid);
        byte[] charsetBytes = charset.ToArray();
        byte[] charStringIndex = CffEncoding.Index(charStrings);
        byte[] privateDict = CffEncoding.Dict([(20, [0]), (21, [0])]);
        byte[] header = [1, 0, 4, 4];
        byte[] nameIndex = CffEncoding.Index([Encoding.Latin1.GetBytes(font.FontName)]);
        byte[] stringIndex = CffEncoding.Index(strings);
        byte[] globalSubrs = CffEncoding.Index([]);

        // The offsets are written five bytes wide, so the Top DICT's size is known before they are.
        var offsets = new HashSet<int> { CffFont.OpCharset, CffFont.OpEncoding, CffFont.OpCharStrings, CffFont.OpPrivate };
        byte[] TopIndex(int charsetAt, int encodingAt, int charStringsAt, int privateAt)
        {
            var entries = new List<(int Op, double[] Operands)>(top) { (CffFont.OpCharset, [charsetAt]) };
            if (encoding is not null)
            {
                entries.Add((CffFont.OpEncoding, [encodingAt]));
            }

            entries.Add((CffFont.OpCharStrings, [charStringsAt]));
            entries.Add((CffFont.OpPrivate, [privateDict.Length, privateAt]));
            return CffEncoding.Index([CffEncoding.Dict(entries, offsets)]);
        }

        int charsetOffset = header.Length + nameIndex.Length + TopIndex(0, 0, 0, 0).Length + stringIndex.Length + globalSubrs.Length;
        int encodingOffset = charsetOffset + charsetBytes.Length;
        int charStringsOffset = encodingOffset + (encoding?.Length ?? 0);
        int privateOffset = charStringsOffset + charStringIndex.Length;
        return
        [
            .. header, .. nameIndex, .. TopIndex(charsetOffset, encodingOffset, charStringsOffset, privateOffset), .. stringIndex,
            .. globalSubrs, .. charsetBytes, .. encoding ?? [], .. charStringIndex, .. privateDict,
        ];
    }

    // A format 0 encoding lists codes for the glyphs in order, which the font's glyphs need not have; supplements give each
    // code its glyph by name instead (at most 255 of them, so a full encoding puts one code in the first list).
    private static byte[] WriteEncoding(Type1Font font, Func<string, int> sid)
    {
        var glyphs = new Dictionary<string, int>(font.GlyphNames.Count, StringComparer.Ordinal);
        for (int g = 0; g < font.GlyphNames.Count; g++)
        {
            glyphs.TryAdd(font.GlyphNames[g], g);
        }

        int first = -1;
        var supplements = new List<(int Code, string Name)>();
        for (int code = 0; code < 256; code++)
        {
            if (glyphs.TryGetValue(font.Encoding[code], out int glyph) && glyph > 0)
            {
                if (glyph == 1 && first < 0)
                {
                    first = code;
                }
                else
                {
                    supplements.Add((code, font.Encoding[code]));
                }
            }
        }

        var w = new ByteWriter();
        w.U8(0x80);
        if (first < 0)
        {
            w.U8(0);
        }
        else
        {
            w.U8(1);
            w.U8(first);
        }

        int count = Math.Min(supplements.Count, 255);
        w.U8(count);
        for (int i = 0; i < count; i++)
        {
            w.U8(supplements[i].Code);
            w.U16(sid(supplements[i].Name));
        }

        return w.ToArray();
    }
}
