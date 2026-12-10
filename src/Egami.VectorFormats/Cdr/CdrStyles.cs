namespace Egami.VectorFormats.Cdr;

/// <summary>A style of the style table: its parent, and the entries of the tables it refers to, 0 for none.</summary>
internal sealed record CdrStyle(uint Id, uint Parent, string Name, uint FillRef, uint OutlineRef, uint FontRef, uint AlignRef, uint SpacingRef, uint IndentRef);

/// <summary>A font entry of the style table: font id, charset, size in inches and style word.</summary>
internal readonly record struct CdrFontEntry(ushort Font, ushort Charset, double Size, uint Style);

/// <summary>A spacing entry: character, word, line spacing and space before and after, and their unit (9.3).</summary>
internal readonly record struct CdrSpacing(int Character, int Word, int Line, int Before, int After, uint Unit);

/// <summary>An indent entry: right, first line and left indents in inches.</summary>
internal readonly record struct CdrIndent(double Right, double FirstLine, double Left);

/// <summary>
/// The style table (<c>stlt</c>, cdr-format-note.md, 9.3) of CorelDRAW 7 and later: its tables of fills, outlines, fonts,
/// alignments, spacings and indents, and the styles that refer to them. Its fill and outline give objects without their own
/// their looks; the rest is text formatting.
/// </summary>
internal sealed class CdrStyles
{
    public Dictionary<uint, CdrStyle> Styles { get; } = [];

    public Dictionary<uint, uint> Fills { get; } = [];

    public Dictionary<uint, uint> Outlines { get; } = [];

    public Dictionary<uint, CdrFontEntry> Fonts { get; } = [];

    public Dictionary<uint, uint> Aligns { get; } = [];

    public Dictionary<uint, CdrSpacing> Spacings { get; } = [];

    public Dictionary<uint, CdrIndent> Indents { get; } = [];

    /// <summary>Reads a style table, trying again with CorelDRAW 8's extra table when the first read runs out.</summary>
    public static CdrStyles Read(ReadOnlySpan<byte> bytes, int version)
    {
        try
        {
            return ReadOnce(bytes, version, version >= 900);
        }
        catch (CdrTruncatedException) when (version is >= 800 and < 900)
        {
            return ReadOnce(bytes, version, true);
        }
    }

    private static CdrStyles ReadOnce(ReadOnlySpan<byte> bytes, int version, bool set11)
    {
        CdrStyles table = new();
        CdrData data = new(bytes, version);
        int v = version;
        int styles = Count(ref data, 4);
        int fills = Count(ref data, v >= 1300 ? 60 : 12);
        for (int i = 0; i < fills; i++)
        {
            uint id = data.U32();
            data.Skip(4);
            table.Fills[id] = data.U32();
            if (v >= 1300)
            {
                data.Skip(48);
            }
        }

        int outlines = Count(ref data, 12);
        for (int i = 0; i < outlines; i++)
        {
            uint id = data.U32();
            data.Skip(4);
            table.Outlines[id] = data.U32();
        }

        int fontSize = 4 + (v < 1000 ? 12 : 20) + 4 + 8 + 4 + (v >= 1000 ? 8 : 0) + 4 + 8;
        int fonts = Count(ref data, fontSize);
        for (int i = 0; i < fonts; i++)
        {
            uint id = data.U32();
            data.Skip(v < 1000 ? 12 : 20);
            ushort font = data.U16(), charset = data.U16();
            data.Skip(8);
            double size = data.Coord();
            if (v >= 1000)
            {
                data.Skip(8);
            }

            uint style = data.U32() & 0xFFFF;
            data.Skip(8);
            table.Fonts[id] = new CdrFontEntry(font, charset, size, style);
        }

        int aligns = Count(ref data, 12);
        for (int i = 0; i < aligns; i++)
        {
            uint id = data.U32();
            data.Skip(4);
            table.Aligns[id] = data.U32();
        }

        int spacings = Count(ref data, 52);
        for (int i = 0; i < spacings; i++)
        {
            uint id = data.U32();
            data.Skip(8);
            int character = data.S32();
            data.Skip(4);
            int word = data.S32(), line = data.S32(), before = data.S32(), after = data.S32();
            data.Skip(12);
            table.Spacings[id] = new CdrSpacing(character, word, line, before, after, data.U32());
        }

        data.Skip(Count(ref data, 152) * 152);
        data.Skip(Count(ref data, 784) * 784);
        int bullets = Count(ref data, 40);
        for (int i = 0; i < bullets; i++)
        {
            data.Skip(40);
            if (v > 1300)
            {
                data.Skip(4);
            }

            if (v >= 1300)
            {
                data.Skip(data.U32() != 0 ? 68 : 12);
            }
            else
            {
                data.Skip(20 + (v >= 1000 ? 8 : 0));
                if (data.U32() != 0)
                {
                    data.Skip(8);
                }

                data.Skip(8);
            }
        }

        int indents = Count(ref data, 28);
        for (int i = 0; i < indents; i++)
        {
            uint id = data.U32();
            data.Skip(12);
            double right = data.Coord(), first = data.Coord(), left = data.Coord();
            table.Indents[id] = new CdrIndent(right, first, left);
        }

        data.Skip(Count(ref data, v >= 1300 ? 36 : 32) * (v >= 1300 ? 36 : 32));
        data.Skip(Count(ref data, 28) * 28);
        if (set11)
        {
            data.Skip(Count(ref data, 12) * 12);
        }

        for (int i = 0; i < styles; i++)
        {
            uint groups = data.U32();
            uint id = data.U32(), parent = data.U32();
            data.Skip(8);
            int length = (int)Math.Min(data.U32(), (uint)data.Remaining);
            string name = v >= 1200
                ? System.Text.Encoding.Unicode.GetString(data.Bytes(Math.Min(length * 2, data.Remaining & ~1)))
                : System.Text.Encoding.Latin1.GetString(data.Bytes(length));
            uint fill = data.U32(), outline = data.U32();
            uint font = 0, align = 0, spacing = 0, indent = 0;
            if (groups > 1)
            {
                font = data.U32();
                align = data.U32();
                spacing = data.U32();
                data.U32();
                if (v >= 900)
                {
                    data.U32();
                }
            }

            if (groups > 2)
            {
                data.U32();
                data.U32();
                indent = data.U32();
                data.U32();
                data.U32();
            }

            table.Styles[id] = new CdrStyle(id, parent, name.TrimEnd('\0'), fill, outline, font, align, spacing, indent);
        }

        return table;
    }

    /// <summary>
    /// Adds a style record of CorelDRAW 4 to 6 (<c>styd</c>, cdr-v3-v6-note.md, 8.2): a style id, then an argument list whose
    /// offsets count from just after the id. Its fill, outline, font, alignment and spacing go into the tables under the style's
    /// own id, so the style refers to them as a CorelDRAW 7 style refers to its table entries.
    /// </summary>
    public void ReadStyd(ReadOnlySpan<byte> record, int version)
    {
        CdrData head = new(record, version);
        uint id = head.U16();
        ReadOnlySpan<byte> list = record[2..];
        CdrData data = new(list, version);
        data.Word();
        uint count = data.Word(), offsets = data.Word(), types = data.Word(), parent = data.Word();
        int word = data.Wide ? 4 : 2;
        if (count > 256 || offsets > list.Length || types > list.Length)
        {
            return;
        }

        uint fill = 0, outline = 0, font = 0, align = 0, spacing = 0;
        for (int i = 0; i < count; i++)
        {
            data.Position = (int)offsets + (i * word);
            int offset = (int)data.Word();
            data.Position = (int)types + (((int)count - 1 - i) * word);
            uint type = data.Word();
            if (offset < 0 || offset >= list.Length)
            {
                continue;
            }

            CdrData arg = new(list[offset..], version);
            try
            {
                switch (type)
                {
                    case 0xCD:
                        Fills[id] = arg.U32();
                        fill = id;
                        break;
                    case 0xD2:
                        Outlines[id] = arg.U32();
                        outline = id;
                        break;
                    case 0xDC:
                        Fonts[id] = OldFont(ref arg);
                        font = id;
                        break;
                    case 0xE1:
                        Aligns[id] = arg.Word();
                        align = id;
                        break;
                    case 0xEB:
                        if (OldSpacing(ref arg) is { } found)
                        {
                            Spacings[id] = found;
                            spacing = id;
                        }

                        break;
                }
            }
            catch (CdrTruncatedException)
            {
            }
        }

        // A parent id of 0xFFFE (or past the ids a file uses) means none.
        uint parentId = parent is 0xFFFE or 0xFFFF or 0xFFFFFFFE or 0xFFFFFFFF ? 0 : parent;
        Styles[id] = new CdrStyle(id, parentId, "", fill, outline, font, align, spacing, 0);
    }

    /// <summary>A <c>styd</c> font argument (0xDC): font id and charset, size, and the style word in CorelDRAW 5's values.</summary>
    private static CdrFontEntry OldFont(ref CdrData data)
    {
        int v = data.Version;
        if (v >= 600)
        {
            data.Skip(4);
        }

        ushort font = v >= 600 ? data.U16() : data.U8();
        ushort charset = v >= 600 ? data.U16() : data.U8();
        if (v >= 600)
        {
            data.Skip(8);
        }

        double size = data.Coord();
        uint style = data.U16();
        if (v < 500)
        {
            // CorelDRAW 4: 1 normal, 2 bold, 4 italic.
            style = (style & 0x06) switch { 0x06 => 0x2000, 0x02 => 0x1000, 0x04 => 0x80, _ => 0x40 };
        }

        return new CdrFontEntry(font, OldCharset(charset, v), size, style);
    }

    /// <summary>
    /// A charset of CorelDRAW 5 to 6's font records and styles: in CorelDRAW 5 files 0x80, 0x81, 0x86 and 0x88 mark Central
    /// European text, so they are read as unknown (8.3).
    /// </summary>
    public static ushort OldCharset(ushort charset, int version) => version is >= 500 and < 600 && charset is 0x80 or 0x81 or 0x86 or 0x88 ? (ushort)0 : charset;

    /// <summary>
    /// A <c>styd</c> spacing argument (0xEB): character, word and line spacing and the space before and after, in percent of the
    /// size, as spacings in millionths of an em; a value of 10000 or more is left out, and a line spacing of 0 is none.
    /// </summary>
    private static CdrSpacing? OldSpacing(ref CdrData data)
    {
        int character = data.S16(), word = data.U16(), line = data.U16(), before = data.U16(), after = data.U16();
        static int Em(int percent) => percent is >= 0 and < 10000 ? percent * 10000 : 0;
        return line is <= 0 or >= 10000 ? null : new CdrSpacing(Em(character), Em(word), Em(line), Em(before), Em(after), 0);
    }

    /// <summary>A count, capped so the entries fit in what is left.</summary>
    private static int Count(ref CdrData data, int entrySize) => (int)Math.Min(data.U32(), (uint)(data.Remaining / Math.Max(1, entrySize)));

    /// <summary>The fill id a style gives, following its parents, or null.</summary>
    public uint? FillOf(uint style) => Resolve<uint>(style, s => s.FillRef != 0 && Fills.TryGetValue(s.FillRef, out uint f) ? f : null);

    /// <summary>The outline id a style gives, following its parents, or null.</summary>
    public uint? OutlineOf(uint style) => Resolve<uint>(style, s => s.OutlineRef != 0 && Outlines.TryGetValue(s.OutlineRef, out uint o) ? o : null);

    /// <summary>The first value along a style's parent chain, stopping on a cycle.</summary>
    public T? Resolve<T>(uint style, Func<CdrStyle, T?> pick)
        where T : struct
    {
        HashSet<uint> seen = [];
        while (style != 0 && seen.Add(style) && Styles.TryGetValue(style, out CdrStyle? s))
        {
            if (pick(s) is T value)
            {
                return value;
            }

            style = s.Parent;
        }

        return null;
    }
}
