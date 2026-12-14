using System.Text;

using Egami.Fonts.Cff;
using Egami.Fonts.Parsing;
using Egami.Fonts.Subsetting;
using Egami.Fonts.Type1;

namespace Egami.Fonts.TeX;

// The rest of the font: the CFF table, the character map and the header tables.
internal sealed partial class TexTypefaceBuilder
{
    // Characters Unicode text types that TeX fonts name otherwise: a glyph name, and a character it also serves.
    private static readonly (string Name, int Character)[] s_also =
    [
        ("Delta", 0x0394), ("Omega", 0x03A9), ("mu", 0x03BC), ("dotlessj", 0x0237), ("hyphen", 0x2010), ("cwm", 0x200C),
        ("compwordmark", 0x200C), ("visiblespace", 0x2423), ("quoteright", '\''), ("quotedblright", '"'),
    ];

    private byte[] Write(SortedDictionary<uint, byte[]> tables)
    {
        SortedDictionary<int, int> map = CharacterMapping();
        AddSpace(map);

        float minX = 0, minY = 0, maxX = 0, maxY = 0;
        int widest = 0, first = -1;
        long total = 0;
        bool fixedPitch = true;
        foreach (Glyph glyph in _glyphs)
        {
            if (!glyph.Bounds.IsEmpty)
            {
                (minX, minY) = (Math.Min(minX, glyph.Bounds.XMin), Math.Min(minY, glyph.Bounds.YMin));
                (maxX, maxY) = (Math.Max(maxX, glyph.Bounds.XMax), Math.Max(maxY, glyph.Bounds.YMax));
            }

            widest = Math.Max(widest, glyph.Advance);
            if (glyph.Code >= 0)
            {
                total += glyph.Advance;
                first = first < 0 ? glyph.Advance : first;
                fixedPitch &= glyph.Advance == first;
            }
        }

        // TeX's heights and depths are what its lines are set by.
        int ascent = 0, descent = 0, capHeight = 0;
        for (int code = 0; code < 256; code++)
        {
            if (_metrics.TryGetCharacter((byte)code, out TexCharacterMetrics character))
            {
                ascent = Math.Max(ascent, Units(character.Height.Raw));
                descent = Math.Max(descent, Units(character.Depth.Raw));
                capHeight = code == 'H' ? Units(character.Height.Raw) : capHeight;
            }
        }

        ascent = Math.Min(ascent, short.MaxValue);
        descent = Math.Min(descent, short.MaxValue);
        int lineGap = Math.Max(0, (UnitsPerEm * 6 / 5) - ascent - descent);
        double slant = _metrics.Slant.Value;
        int weight = _metrics.Face is byte face && face < 18 ? (face / 2 % 3) switch { 1 => 700, 2 => 300, _ => 400 } : 400;
        bool italic = slant != 0;
        short[] box = [Short(Math.Floor(minX)), Short(Math.Floor(minY)), Short(Math.Ceiling(maxX)), Short(Math.Ceiling(maxY))];

        var head = new ByteWriter(54);
        head.U32(0x00010000);
        head.U32(0x00010000);
        head.U32(0);
        head.U32(0x5F0F3CF5);
        head.U16(0x000B);
        head.U16(UnitsPerEm);
        head.U32(0);
        head.U32(0);
        head.U32(0);
        head.U32(0);
        foreach (short edge in box)
        {
            head.U16(edge);
        }

        head.U16((weight == 700 ? 1 : 0) | (italic ? 2 : 0));
        head.U16(8);
        head.U16(2);
        head.U16(0);
        head.U16(0);
        tables[Tag("head")] = head.ToArray();

        var hmtx = new ByteWriter(4 * _glyphs.Count);
        foreach (Glyph glyph in _glyphs)
        {
            // A negative width cannot be written.
            hmtx.U16(Math.Max(0, glyph.Advance));
            hmtx.U16(glyph.Bounds.IsEmpty ? 0 : Short(Math.Floor(glyph.Bounds.XMin)));
        }

        tables[Tag("hmtx")] = hmtx.ToArray();

        var hhea = new ByteWriter(36);
        hhea.U32(0x00010000);
        hhea.U16(ascent);
        hhea.U16(-descent);
        hhea.U16(lineGap);
        hhea.U16(widest);
        hhea.U16(box[0]);
        hhea.U16(0);
        hhea.U16(box[2]);
        hhea.U16(italic ? 1000 : 1);
        hhea.U16(italic ? Short(Math.Round(slant * 1000)) : 0);
        hhea.U16(0);
        hhea.U32(0);
        hhea.U32(0);
        hhea.U16(0);
        hhea.U16(_glyphs.Count);
        tables[Tag("hhea")] = hhea.ToArray();

        var maxp = new ByteWriter(6);
        maxp.U32(0x00005000);
        maxp.U16(_glyphs.Count);
        tables[Tag("maxp")] = maxp.ToArray();

        var os2 = new ByteWriter(96);
        os2.U16(4);
        os2.U16(Short((double)total / Math.Max(1, _glyphs.Count - 1)));
        os2.U16(weight);
        os2.U16(5);
        os2.U16(0); // Installable.
        foreach (int value in (ReadOnlySpan<int>)[2600, 2800, 0, 560, 2600, 2800, 0, 1400])
        {
            os2.U16(value); // Subscript and superscript sizes and offsets.
        }

        os2.U16(200);
        os2.U16(Units(_metrics.XHeight.Raw) / 2);
        os2.U16(0);
        for (int i = 0; i < 10; i++)
        {
            os2.U8(0);
        }

        for (int i = 0; i < 4; i++)
        {
            os2.U32(0);
        }

        os2.U32(0x4E4F4E45); // "NONE"
        os2.U16(0x80 | (italic ? 1 : 0) | (weight == 700 ? 0x20 : 0) | (!italic && weight != 700 ? 0x40 : 0));
        os2.U16(Math.Min(map.Keys.First(), 0xFFFF));
        os2.U16(Math.Min(map.Keys.Last(), 0xFFFF));
        os2.U16(ascent);
        os2.U16(-descent);
        os2.U16(lineGap);
        os2.U16(Math.Max((int)box[3], ascent));
        os2.U16(Math.Max(-box[1], descent));
        os2.U32(0);
        os2.U32(0);
        os2.U16(Units(_metrics.XHeight.Raw));
        os2.U16(capHeight);
        os2.U16(0);
        os2.U16(32);
        os2.U16(MaxLigatureLength);
        tables[Tag("OS/2")] = os2.ToArray();

        var post = new ByteWriter(32);
        post.U32(0x00030000);
        post.U32((uint)(int)Math.Round(-Math.Atan(slant) * 180 / Math.PI * 65536));
        post.U16(-UnitsPerEm / 10);
        post.U16(UnitsPerEm / 20);
        post.U32(fixedPitch ? 1u : 0);
        post.U32(0);
        post.U32(0);
        post.U32(0);
        post.U32(0);
        tables[Tag("post")] = post.ToArray();

        var ranges = new CmapRangeList();
        foreach ((int character, int glyph) in map)
        {
            ranges.Add(character, character, glyph, constant: false);
        }

        tables[Tag("cmap")] = CmapWriter.Write(ranges.Items);

        string postScript = PostScriptName(_font.Name);
        tables[Tag("name")] = Names(_font.Name, weight == 700, italic, postScript);
        tables[Tag("CFF ")] = Cff(postScript, box);
        AddStrike(tables);
        return SfntWriter.Write(0x4F54544F, tables);

        static short Short(double value) => (short)Math.Clamp(value, short.MinValue, short.MaxValue);
    }

    // Glyph names first, the first code of a name winning; then the characters TeX's names leave out; and every code in the
    // code area.
    private SortedDictionary<int, int> CharacterMapping()
    {
        var map = new SortedDictionary<int, int>();
        var named = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int code = 0; code < 256; code++)
        {
            int g = _codeGlyphs[code];
            if (g == 0)
            {
                continue;
            }

            string name = _glyphs[g].Name;
            named.TryAdd(name, g);
            int character = AdobeGlyphNames.ToCodePoint(name);
            if (character > ' ' && character is not (>= CodeArea and <= CodeArea + 255))
            {
                map.TryAdd(character, g);
            }

            map[CodeArea + code] = g;
        }

        foreach ((string name, int character) in s_also)
        {
            if (named.TryGetValue(name, out int g))
            {
                map.TryAdd(character, g);
            }
        }

        return map;
    }

    // TeX fonts have no space: text needs one, of the font's interword space.
    private void AddSpace(SortedDictionary<int, int> map)
    {
        int width = Units(_metrics.Space.Raw);
        width = width > 0 ? width : Units(_metrics.Quad.Raw) / 3;
        int space = _glyphs.Count;
        _glyphs.Add(new Glyph(-1, "space", width, CffEncoding.CharString(new OutlineRecorder(), width), GlyphExtents.Empty) { RightCode = -1 });
        map[' '] = space;
        map.TryAdd(0xA0, space);
    }

    private static string PostScriptName(string name)
    {
        string clean = new(name.Where(c => c is > ' ' and < (char)127 and not ('[' or ']' or '(' or ')' or '{' or '}' or '<' or '>' or '/' or '%')).Take(63).ToArray());
        return clean.Length > 0 ? clean : "TeXFont";
    }

    internal static byte[] Names(string family, bool bold, bool italic, string postScript)
    {
        string style = bold ? italic ? "Bold Italic" : "Bold" : italic ? "Italic" : "Regular";
        string[] values = [family, style, postScript, $"{family} {style}", "Version 1.0", postScript];
        var w = new ByteWriter();
        w.U16(0);
        w.U16(values.Length);
        w.U16(6 + (12 * values.Length));
        int offset = 0;
        for (int i = 0; i < values.Length; i++)
        {
            w.U16(3);
            w.U16(1);
            w.U16(0x409);
            w.U16(i + 1);
            w.U16(2 * values[i].Length);
            w.U16(offset);
            offset += 2 * values[i].Length;
        }

        foreach (string value in values)
        {
            w.Bytes(Encoding.BigEndianUnicode.GetBytes(value));
        }

        return w.ToArray();
    }

    // A small CFF table (Adobe Technical Note #5176).
    private byte[] Cff(string name, short[] box)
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

        var charset = new ByteWriter();
        charset.U8(0);
        foreach (Glyph glyph in _glyphs.Skip(1))
        {
            charset.U16(Sid(glyph.Name));
        }

        byte[] charsetBytes = charset.ToArray();
        byte[] charStrings = CffEncoding.Index([.. _glyphs.Select(g => g.CharString)]);
        byte[] privateDict = CffEncoding.Dict([(20, [0]), (21, [0])]);
        byte[] header = [1, 0, 4, 4];
        byte[] names = CffEncoding.Index([Encoding.Latin1.GetBytes(name)]);
        int fullName = Sid(name);
        byte[] stringIndex = CffEncoding.Index(strings);
        byte[] globalSubrs = CffEncoding.Index([]);
        var offsets = new HashSet<int> { CffFont.OpCharset, CffFont.OpCharStrings, CffFont.OpPrivate };
        byte[] Top(int charsetAt, int charStringsAt, int privateAt)
        {
            List<(int Op, double[] Operands)> entries =
            [
                (2, [fullName]),
                (CffFont.OpFontBBox, [box[0], box[1], box[2], box[3]]),
                (CffFont.OpFontMatrix, [1.0 / UnitsPerEm, 0, 0, 1.0 / UnitsPerEm, 0, 0]),
                (CffFont.OpCharset, [charsetAt]),
                (CffFont.OpCharStrings, [charStringsAt]),
                (CffFont.OpPrivate, [privateDict.Length, privateAt]),
            ];
            return CffEncoding.Index([CffEncoding.Dict(entries, offsets)]);
        }

        int charsetOffset = header.Length + names.Length + Top(0, 0, 0).Length + stringIndex.Length + globalSubrs.Length;
        int charStringsOffset = charsetOffset + charsetBytes.Length;
        int privateOffset = charStringsOffset + charStrings.Length;
        return
        [
            .. header, .. names, .. Top(charsetOffset, charStringsOffset, privateOffset), .. stringIndex, .. globalSubrs,
            .. charsetBytes, .. charStrings, .. privateDict,
        ];
    }
}
