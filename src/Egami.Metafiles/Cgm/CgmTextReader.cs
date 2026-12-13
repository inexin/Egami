using System.Buffers;
using System.Collections.Frozen;
using System.Globalization;

namespace Egami.Metafiles.Cgm;

/// <summary>
/// The clear text encoding (ISO/IEC 8632-4): an element is its name, parameters and a terminator, <c>;</c> or <c>/</c>.
/// Names and enumerated words are read whatever their case, <c>_</c> and <c>$</c> are ignored outside strings and comments
/// stand between percent signs. Numbers carry their own form, so the precision elements change nothing here. Nothing is
/// copied except a string with a doubled quote in it.
/// </summary>
internal sealed class CgmTextReader : CgmReader
{
    private const int Incremental = 1 << 16;
    private const int EndDefaults = 1 << 15;
    private const int MaximumWord = 40;
    private const int MaximumNumber = 128;

    private static readonly FrozenDictionary<string, int> s_names = Names();
    private static readonly FrozenDictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> s_lookup = s_names.GetAlternateLookup<ReadOnlySpan<char>>();
    private static readonly SearchValues<byte> s_stops = SearchValues.Create("'\"%;/"u8);
    private static readonly SearchValues<byte> s_wordEnd = SearchValues.Create(" \t\r\n\v\f\0,()%'\";/"u8);

    private readonly ReadOnlyMemory<byte> _data;
    private readonly long _base;
    private int _position;
    private int _at;
    private int _end;
    private int _commas;
    private bool _incremental;
    private bool _havePoint;
    private CgmPoint _last;
    private (int Start, int End) _nested;

    public CgmTextReader(ReadOnlyMemory<byte> data, int start = 0, long baseOffset = 0)
    {
        _data = data;
        _position = start;
        _base = baseOffset;
    }

    public override int Position => _position;

    public override bool HasMore
    {
        get
        {
            SkipSeparators();
            return _at < _end;
        }
    }

    /// <summary>Returns whether the data starts like a clear text CGM: BEGMF after blanks, comments and escapes.</summary>
    public static bool LooksLikeClearText(ReadOnlySpan<byte> data)
    {
        int at = SkipBlank(data, 0);
        ReadOnlySpan<byte> word = "BEGMF"u8;
        int matched = 0;
        for (; at < data.Length && matched < word.Length; at++)
        {
            if (data[at] is (byte)'_' or (byte)'$')
            {
                continue;
            }

            if ((data[at] & 0xDF) != word[matched++])
            {
                return false;
            }
        }

        while (at < data.Length && data[at] is (byte)'_' or (byte)'$')
        {
            at++;
        }

        return matched == word.Length && at < data.Length && !char.IsAsciiLetterOrDigit((char)data[at]);
    }

    public override void Seek(int position) => _position = Math.Clamp(position, 0, _data.Length);

    public override CgmReader Fork() => new CgmTextReader(_data, _position, _base);

    public override CgmReader OpenRecord(ReadOnlySpan<byte> record)
    {
        // The members are written as an element's parameters are.
        CgmTextReader reader = new((byte[])[.. "ESCAPE "u8, .. record, (byte)';'], baseOffset: Offset);
        reader.MoveNext();
        return reader;
    }

    public override bool MoveNext()
    {
        if (!Scan(out int code, out string? unknown))
        {
            return false;
        }

        _commas = 0;
        _havePoint = false;
        _incremental = (code & Incremental) != 0;

        // An END METAFILE DEFAULTS REPLACEMENT with no block before it says nothing.
        code = code == EndDefaults ? 0 : code & ~Incremental;
        UnknownName = unknown;
        Element = unknown is null ? new CgmElement(code >> 7, code & 0x7F) : new CgmElement(-1, 0);
        _nested = default;
        if (Element.Code == ((1 << 7) | 12))
        {
            ReadDefaultsBlock();
        }

        return true;
    }

    public override CgmReader OpenNested()
    {
        _at = _end;
        return new CgmTextReader(_data[.._nested.End], _nested.Start, _base);
    }

    public override int ReadInt() => Integer(Number());

    public override int ReadIndex() => Integer(Number());

    public override int ReadName() => Integer(Number());

    public override int ReadColourIndex() => Math.Max(Integer(Number()), 0);

    public override uint ReadColourComponent()
    {
        double value = Number();
        return value > 0 ? (uint)Math.Min(value, uint.MaxValue) : 0;
    }

    public override double ReadReal() => Number();

    public override double ReadScaleFactor() => Number();

    public override double ReadVdc() => Number();

    public override CgmPoint ReadPoint()
    {
        CgmPoint point = new(Number(), Number());
        if (_incremental && _havePoint)
        {
            point += _last;
        }

        (_last, _havePoint) = (point, true);
        return point;
    }

    public override int ReadEnum(ReadOnlySpan<string> words)
    {
        Span<char> word = stackalloc char[MaximumWord];
        ReadOnlySpan<char> read = word[..Normalise(Word(), word)];
        for (int i = 0; i < words.Length; i++)
        {
            if (read.SequenceEqual(words[i]))
            {
                return i;
            }
        }

        throw Broken($"'{read}' is not one of its words");
    }

    public override ReadOnlySpan<byte> ReadString()
    {
        SkipSeparators();
        TakeParameter();
        ReadOnlySpan<byte> data = _data.Span[.._end];
        if (_at >= _end || data[_at] is not ((byte)'\'' or (byte)'"'))
        {
            throw Broken("a string is missing");
        }

        byte quote = data[_at];
        int start = ++_at, doubled = 0;
        while (true)
        {
            int length = data[_at..].IndexOf(quote);
            if (length < 0)
            {
                throw Broken("a string is not closed");
            }

            _at += length + 1;
            if (_at >= data.Length || data[_at] != quote)
            {
                break;
            }

            _at++;
            doubled++;
        }

        ReadOnlySpan<byte> raw = data[start..(_at - 1)];
        if (doubled == 0)
        {
            return raw;
        }

        byte[] text = new byte[raw.Length - doubled];
        for (int from = 0, to = 0; from < raw.Length; from++)
        {
            text[to++] = raw[from];
            if (raw[from] == quote)
            {
                from++;
            }
        }

        return text;
    }

    /// <summary>A bit stream is written as hexadecimal digits, two to an octet, blanks between them allowed.</summary>
    public override ReadOnlyMemory<byte> ReadBitstream()
    {
        SkipSeparators();
        TakeParameter();
        ReadOnlySpan<byte> rest = _data.Span[_at.._end];
        _at = _end;
        byte[] octets = new byte[(rest.Length + 1) / 2];
        int digits = 0;
        for (int i = 0; i < rest.Length; i++)
        {
            byte b = rest[i];
            int digit = b switch
            {
                >= (byte)'0' and <= (byte)'9' => b - '0',
                >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
                >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
                _ => -1,
            };
            if (digit >= 0)
            {
                octets[digits >> 1] |= (byte)(digit << ((digits & 1) == 0 ? 4 : 0));
                digits++;
            }
            else if (b == (byte)'%')
            {
                int close = rest[(i + 1)..].IndexOf((byte)'%');
                i = close < 0 ? rest.Length : i + close + 1;
            }
            else if (b is not ((byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\v' or (byte)'\f' or 0 or (byte)',' or (byte)'_' or (byte)'$' or (byte)'\'' or (byte)'"'))
            {
                throw Broken("a bit stream is not hexadecimal");
            }
        }

        return octets.AsMemory(0, (digits + 1) / 2);
    }

    public override int ReadLocalPrecision() => ReadInt();

    public override uint ReadCellValue(int largest, bool index) => ReadColourComponent();

    public override bool RowClosed()
    {
        ReadOnlySpan<byte> data = _data.Span;
        for (int at = _at; at < _end; at++)
        {
            switch (data[at])
            {
                case (byte)')':
                    return true;
                case (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\v' or (byte)'\f' or 0 or (byte)',' or (byte)'_' or (byte)'$':
                    break;
                default:
                    return false;
            }
        }

        return false;
    }

    /// <summary>Steps over blanks, ISO 2022 escape sequences and a byte order mark, which may stand before an element.</summary>
    private static int SkipBlank(ReadOnlySpan<byte> data, int at)
    {
        while (at < data.Length)
        {
            byte b = data[at];
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\v' or (byte)'\f' or 0 or (byte)';' or (byte)'/' or (byte)',')
            {
                at++;
            }
            else if (b == (byte)'%')
            {
                int close = data[(at + 1)..].IndexOf((byte)'%');
                at = close < 0 ? data.Length : at + close + 2;
            }
            else if (b == 0x1B)
            {
                at++;
                while (at < data.Length && data[at] is >= 0x20 and <= 0x2F)
                {
                    at++;
                }

                at = Math.Min(at + 1, data.Length);
            }
            else if (data[at..].StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
            {
                at += 3;
            }
            else
            {
                break;
            }
        }

        return at;
    }

    /// <summary>A word in upper case without its null characters; one too long to be any word is cut.</summary>
    private static int Normalise(ReadOnlySpan<byte> raw, Span<char> word)
    {
        int length = 0;
        foreach (byte b in raw)
        {
            if (b is not ((byte)'_' or (byte)'$') && length < word.Length)
            {
                word[length++] = char.ToUpperInvariant((char)b);
            }
        }

        return length;
    }

    /// <summary>Finds the next element: its name's code, and where its parameters lie.</summary>
    private bool Scan(out int code, out string? unknown)
    {
        ReadOnlySpan<byte> data = _data.Span;
        int at = SkipBlank(data, _position);
        code = 0;
        unknown = null;
        _at = _end = 0;
        if (at >= data.Length)
        {
            _position = data.Length;
            return false;
        }

        Offset = _base + at;
        int name = at;
        while (at < data.Length && (char.IsAsciiLetterOrDigit((char)data[at]) || data[at] is (byte)'_' or (byte)'$'))
        {
            at++;
        }

        Span<char> word = stackalloc char[MaximumWord];
        int length = Normalise(data[name..at], word);
        if (!s_lookup.TryGetValue(word[..length], out code))
        {
            unknown = length > 0 ? new string(word[..length]) : $"0x{data[name]:X2}";
        }

        _at = at;
        while (true)
        {
            int stop = data[at..].IndexOfAny(s_stops);
            if (stop < 0)
            {
                break;
            }

            at += stop;
            if (data[at] is (byte)';' or (byte)'/')
            {
                _end = at;
                _position = at + 1;
                return true;
            }

            // Past a string or a comment, whose terminators are only text.
            int close = data[(at + 1)..].IndexOf(data[at]);
            if (close < 0)
            {
                break;
            }

            at += close + 2;
        }

        // The data ends inside the element. END METAFILE and END PICTURE lose nothing without their terminator.
        _end = _position = data.Length;
        if (unknown is null && code is 2 or 5)
        {
            return true;
        }

        Truncated = true;
        return false;
    }

    /// <summary>
    /// METAFILE DEFAULTS REPLACEMENT is the elements between BEGMFDEFAULTS and ENDMFDEFAULTS: they are kept for
    /// <see cref="OpenNested"/> and stepped over. A block left open stops before the first picture.
    /// </summary>
    private void ReadDefaultsBlock()
    {
        long offset = Offset;
        int at = _at, end = _end, start = _position, last;
        while (true)
        {
            last = _position;
            if (!Scan(out int code, out string? unknown))
            {
                break;
            }

            if (unknown is null && code == EndDefaults)
            {
                break;
            }

            if (unknown is null && code is 2 or 3)
            {
                _position = last;
                break;
            }
        }

        _nested = (start, last);
        Offset = offset;
        (_at, _end) = (at, end);
    }

    private void SkipSeparators()
    {
        ReadOnlySpan<byte> data = _data.Span;
        while (_at < _end)
        {
            switch (data[_at])
            {
                case (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\v' or (byte)'\f' or 0 or (byte)'(' or (byte)')' or (byte)'_' or (byte)'$':
                    _at++;
                    break;
                case (byte)',':
                    _commas++;
                    _at++;
                    break;
                case (byte)'%':
                    int close = data[(_at + 1).._end].IndexOf((byte)'%');
                    _at = close < 0 ? _end : _at + close + 2;
                    break;
                default:
                    return;
            }
        }
    }

    /// <summary>Two commas with nothing between them leave a parameter out, which no element read here allows.</summary>
    private void TakeParameter()
    {
        int commas = _commas;
        _commas = 0;
        if (commas > 1)
        {
            throw Broken("a parameter is left out");
        }
    }

    private ReadOnlySpan<byte> Word()
    {
        SkipSeparators();
        TakeParameter();
        if (_at >= _end)
        {
            throw Broken("it ends before its parameters do");
        }

        ReadOnlySpan<byte> rest = _data.Span[_at.._end];
        int length = rest.IndexOfAny(s_wordEnd);
        length = length < 0 ? rest.Length : length;
        if (length == 0)
        {
            throw Broken("a string stands where a number or word should");
        }

        _at += length;
        return rest[..length];
    }

    /// <summary>A number: an integer, one in a base (<c>16#FF</c>), or a real with a point or an exponent.</summary>
    private double Number()
    {
        ReadOnlySpan<byte> raw = Word();
        if (raw.IndexOfAny((byte)'_', (byte)'$') >= 0)
        {
            Span<byte> clean = stackalloc byte[MaximumNumber];
            int length = 0;
            foreach (byte b in raw)
            {
                if (b is not ((byte)'_' or (byte)'$'))
                {
                    if (length == clean.Length)
                    {
                        throw Broken("a number is too long");
                    }

                    clean[length++] = b;
                }
            }

            return Parse(clean[..length]);
        }

        return Parse(raw);
    }

    private double Parse(ReadOnlySpan<byte> text)
    {
        int hash = text.IndexOf((byte)'#');
        if (hash >= 0)
        {
            return Based(text, hash);
        }

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
        {
            throw Broken("a parameter is not a number");
        }

        return double.IsFinite(value) ? Math.Clamp(value, -1e30, 1e30) : 0;
    }

    private double Based(ReadOnlySpan<byte> text, int hash)
    {
        bool negative = text[0] == (byte)'-';
        ReadOnlySpan<byte> radixText = text[(text[0] is (byte)'+' or (byte)'-' ? 1 : 0)..hash], digits = text[(hash + 1)..];
        if (!int.TryParse(radixText, NumberStyles.None, CultureInfo.InvariantCulture, out int radix) || radix is < 2 or > 16 || digits.IsEmpty)
        {
            throw Broken("a parameter is not a number");
        }

        double value = 0;
        foreach (byte b in digits)
        {
            int digit = b switch
            {
                >= (byte)'0' and <= (byte)'9' => b - '0',
                >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
                >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
                _ => radix,
            };
            if (digit >= radix)
            {
                throw Broken("a parameter is not a number");
            }

            value = Math.Min((value * radix) + digit, 1e30);
        }

        return negative ? -value : value;
    }

    private static int Integer(double value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    private CorruptDataException Broken(string why) => new("CGM", Offset, $"{Element}: {why}.");

    private static FrozenDictionary<string, int> Names()
    {
        // The names of each class in the order of their ids, from 1; "" where an id has none here.
        string[][] classes =
        [
            ["BEGMF", "ENDMF", "BEGPIC", "BEGPICBODY", "ENDPIC", "BEGSEG", "ENDSEG", "BEGFIGURE", "ENDFIGURE", "", "", "", "BEGPROTREGION", "ENDPROTREGION", "BEGCOMPOLINE", "ENDCOMPOLINE", "BEGCOMPOTEXTPATH", "ENDCOMPOTEXTPATH", "BEGTILEARRAY", "ENDTILEARRAY", "BEGAPS", "BEGAPSBODY", "ENDAPS"],
            ["MFVERSION", "MFDESC", "VDCTYPE", "INTEGERPREC", "REALPREC", "INDEXPREC", "COLRPREC", "COLRINDEXPREC", "MAXCOLRINDEX", "COLRVALUEEXT", "MFELEMLIST", "BEGMFDEFAULTS", "FONTLIST", "CHARSETLIST", "CHARCODING", "NAMEPREC", "MAXVDCEXT", "SEGPRIEXT", "COLRMODEL", "COLRCALIB", "FONTPROP", "GLYPHMAP", "SYMBOLLIBLIST", "PICDIR"],
            ["SCALEMODE", "COLRMODE", "LINEWIDTHMODE", "MARKERSIZEMODE", "EDGEWIDTHMODE", "VDCEXT", "BACKCOLR", "DEVVP", "DEVVPMODE", "DEVVPMAP", "LINEREP", "MARKERREP", "TEXTREP", "FILLREP", "EDGEREP", "INTSTYLEMODE", "LINEEDGETYPEDEF", "HATCHSTYLEDEF", "GEOPATDEF", "APSDIR"],
            ["VDCINTEGERPREC", "VDCREALPREC", "AUXCOLR", "TRANSPARENCY", "CLIPRECT", "CLIP", "LINECLIPMODE", "MARKERCLIPMODE", "EDGECLIPMODE", "NEWREGION", "SAVEPRIMCONT", "RESPRIMCONT", "", "", "", "", "PROTREGION", "GENTEXTPATHMODE", "MITRELIMIT", "TRANSPCELLCOLR"],
            ["LINE", "DISJTLINE", "MARKER", "TEXT", "RESTRTEXT", "APNDTEXT", "POLYGON", "POLYGONSET", "CELLARRAY", "GDP", "RECT", "CIRCLE", "ARC3PT", "ARC3PTCLOSE", "ARCCTR", "ARCCTRCLOSE", "ELLIPSE", "ELLIPARC", "ELLIPARCCLOSE", "ARCCTRREV", "CONNEDGE", "HYPERBARC", "PARABARC", "NUB", "NURB", "POLYBEZIER", "SYMBOL", "BITONALTILE", "TILE"],
            ["LINEINDEX", "LINETYPE", "LINEWIDTH", "LINECOLR", "MARKERINDEX", "MARKERTYPE", "MARKERSIZE", "MARKERCOLR", "TEXTINDEX", "TEXTFONTINDEX", "TEXTPREC", "CHAREXPAN", "CHARSPACE", "TEXTCOLR", "CHARHEIGHT", "CHARORI", "TEXTPATH", "TEXTALIGN", "CHARSETINDEX", "ALTCHARSETINDEX", "FILLINDEX", "INTSTYLE", "FILLCOLR", "HATCHINDEX", "PATINDEX", "EDGEINDEX", "EDGETYPE", "EDGEWIDTH", "EDGECOLR", "EDGEVIS", "FILLREFPT", "PATTABLE", "PATSIZE", "COLRTABLE", "ASF", "PICKID", "LINECAP", "LINEJOIN", "LINETYPECONT", "LINETYPEINITOFFSET", "TEXTSCORETYPE", "RESTRTEXTTYPE", "INTERPINT", "EDGECAP", "EDGEJOIN", "EDGETYPECONT", "EDGETYPEINITOFFSET", "SYMBOLLIBINDEX", "SYMBOLCOLR", "SYMBOLSIZE", "SYMBOLORI"],
            ["ESCAPE"],
            ["MESSAGE", "APPLDATA"],
            ["COPYSEG", "INHFILTER", "CLIPINH", "SEGTRAN", "SEGHIGHL", "SEGDISPPRI", "SEGPICKPRI"],
            ["APSATTR"],
        ];
        Dictionary<string, int> names = new(StringComparer.Ordinal);
        for (int c = 0; c < classes.Length; c++)
        {
            for (int i = 0; i < classes[c].Length; i++)
            {
                if (classes[c][i].Length > 0)
                {
                    names.Add(classes[c][i], (c << 7) | (i + 1));
                }
            }
        }

        // The forms whose points after the first are steps from the one before.
        foreach (string name in (string[])["LINE", "DISJTLINE", "MARKER", "POLYGON", "POLYGONSET", "SYMBOL"])
        {
            names.Add("INCR" + name, names[name] | Incremental);
        }

        names.Add("SYMBOLINDEX", names["SYMBOLLIBINDEX"]);
        names.Add("ENDMFDEFAULTS", EndDefaults);
        return names.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
