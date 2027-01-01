using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace Egami.VectorFormats.Cdr;

/// <summary>A font of the font table (<c>font</c>, cdr-format-note.md, 9.1): its name, charset suffix taken off, and charset.</summary>
internal readonly record struct CdrFont(string Name, ushort Charset);

/// <summary>
/// The formatting a text run sets (9.4, 9.5): each field null where the run leaves it to the paragraph's style. Sizes are in
/// inches, shifts in hundredths of an em (y up), rotation in radians.
/// </summary>
internal sealed record CdrRunStyle
{
    public ushort? Font { get; init; }

    /// <summary>Gets the font's name, as X6 and later name it in the run (no font table entry).</summary>
    public string? FontName { get; init; }

    public ushort? Charset { get; init; }

    public uint? StyleWord { get; init; }

    /// <summary>Gets the weight alone, where a run sets it and nothing below it gives a style word to change.</summary>
    public bool? Bold { get; init; }

    /// <summary>Gets the slant alone, as <see cref="Bold"/>.</summary>
    public bool? Italic { get; init; }

    public double? Size { get; init; }

    public double? Rotation { get; init; }

    public int? XShift { get; init; }

    public int? YShift { get; init; }

    public uint? Fill { get; init; }

    /// <summary>Gets the text colour X6 and later give in the run itself.</summary>
    public CdrColor? Color { get; init; }

    /// <summary>Gets a value indicating whether <see cref="Color"/> stands in for a fountain or pattern fill.</summary>
    public bool OneColorFill { get; init; }

    public uint? Outline { get; init; }

    /// <summary>Gets the alignment X6 and later give in the paragraph's style string (9.3's values).</summary>
    public uint? Align { get; init; }

    /// <summary>Gets an empty run style, which overrides nothing.</summary>
    public static CdrRunStyle None { get; } = new();

    /// <summary>This style with the fields another sets taken from it.</summary>
    public CdrRunStyle Over(CdrRunStyle other) => new()
    {
        Font = other.Font ?? Font,
        FontName = other.FontName ?? (other.Font is null ? FontName : null),
        Charset = other.Charset ?? Charset,
        StyleWord = other.StyleWord ?? StyleWord,
        Bold = other.StyleWord is not null ? other.Bold : other.Bold ?? Bold,
        Italic = other.StyleWord is not null ? other.Italic : other.Italic ?? Italic,
        Size = other.Size ?? Size,
        Rotation = other.Rotation ?? Rotation,
        XShift = other.XShift ?? XShift,
        YShift = other.YShift ?? YShift,
        Fill = other.Fill ?? Fill,
        Color = other.Color ?? Color,
        OneColorFill = other.Color is not null ? other.OneColorFill : OneColorFill,
        Outline = other.Outline ?? Outline,
        Align = other.Align ?? Align,
    };
}

/// <summary>One character of fitted text: its shift from where straight text would put it (hundredths of an em, y up) and rotation.</summary>
internal readonly record struct CdrFittedChar(int XShift, int YShift, double Rotation);

/// <summary>
/// A run of a paragraph: its characters and the formatting its run style sets. A character <paramref name="OneByte"/> marks is
/// still the file's byte; <see cref="CdrText.Decoded"/> turns it into text once the styles that name its charset are known.
/// </summary>
internal sealed record CdrTextRun(string Text, CdrRunStyle Style, bool[]? OneByte = null);

/// <summary>A paragraph of a text body: its style (a <c>stlt</c> style id), runs and, for fitted text, its characters' places.</summary>
internal sealed record CdrTextParagraph(uint StyleId, CdrRunStyle Default, List<CdrTextRun> Runs, List<CdrFittedChar>? Fitted);

/// <summary>
/// Text bodies (<c>txsm</c>, cdr-format-note.md, 9.4 and 9.5): the paragraphs of each text, keyed by the frame id that the text
/// object's <c>spnd</c> record names. A body with several frames (linked frames) puts all its text in the last one.
/// </summary>
internal static class CdrText
{
    /// <summary>The most characters one paragraph may hold; more is a broken count.</summary>
    private const int MaxCharacters = 1 << 20;

    // What a body's parts count against the memory budget as they are kept: a paragraph, a run style, a run with its
    // characters (two bytes each and a flag) and a fitted character's place.
    private const long ParagraphBytes = 128, StyleBytes = 160, RunBytes = 128, CharacterBytes = 4, PlaceBytes = 16;

    /// <summary>Reads a font record (9.1); the first of an id wins.</summary>
    public static (ushort Id, CdrFont Font) ReadFont(ref CdrData data)
    {
        ushort id = data.U16(), charset = 0;
        if (data.Version >= 500)
        {
            // CorelDRAW 4's font records hold the id and the name only (cdr-v3-v6-note.md, 3).
            charset = CdrStyles.OldCharset(data.U16(), data.Version);
            data.Skip(14);
        }

        string name;
        if (data.Version >= 1200)
        {
            ReadOnlySpan<byte> rest = data.Bytes(data.Remaining & ~1);
            int end = 0;
            while (end + 1 < rest.Length && (rest[end] != 0 || rest[end + 1] != 0))
            {
                end += 2;
            }

            name = Encoding.Unicode.GetString(rest[..end]);
        }
        else
        {
            ReadOnlySpan<byte> rest = data.Bytes(data.Remaining);
            int end = rest.IndexOf((byte)0);
            name = Decode(rest[..(end < 0 ? rest.Length : end)], charset);
        }

        (name, charset) = Suffix(name, charset);
        return (id, new CdrFont(name, charset));
    }

    /// <summary>A font name's charset suffix (9.1), taken off the name, when the charset is 0.</summary>
    public static (string Name, ushort Charset) Suffix(string name, ushort charset)
    {
        name = name.Trim();
        if (charset != 0)
        {
            return (name, charset);
        }

        (string Suffix, ushort Charset)[] suffixes =
        [
            (" CE", 0xEE), (" Cyrillic", 0xCC), (" Cyr", 0xCC), (" CYR", 0xCC), (" Baltic", 0xBA), (" Greek", 0xA1), (" Tur", 0xA2),
            (" TUR", 0xA2), (" Hebrew", 0xB1), (" Arabic", 0xB2), (" Thai", 0xDE),
        ];
        foreach ((string suffix, ushort set) in suffixes)
        {
            if (name.EndsWith(suffix, StringComparison.Ordinal) && name.Length > suffix.Length)
            {
                return (name[..^suffix.Length], set);
            }
        }

        return (name, name.StartsWith("GOST", StringComparison.Ordinal) ? (ushort)0xCC : charset);
    }

    /// <summary>
    /// Reads a text body: its frame ids and paragraphs, counted in <paramref name="budget"/> as they are kept. Throws
    /// <see cref="CdrTruncatedException"/> when it ends early.
    /// </summary>
    public static (List<uint> Frames, List<CdrTextParagraph> Paragraphs) Read(ReadOnlySpan<byte> bytes, int version, CdrBudget? budget = null)
    {
        CdrData data = new(bytes, version);
        return version >= 1600 ? ReadJson(ref data, budget)
            : version >= 700 ? ReadBinary(ref data, budget)
            : version >= 600 ? ReadV6(ref data, budget)
            : ReadV5(ref data, budget);
    }

    /// <summary>A text body of CorelDRAW 5 (cdr-v3-v6-note.md, 8.3): 16-bit counts, 36-byte run styles, 8-byte characters.</summary>
    private static (List<uint>, List<CdrTextParagraph>) ReadV5(ref CdrData data, CdrBudget? budget)
    {
        data.Skip(2);
        List<uint> frames = [];
        int frameCount = Math.Min((int)data.U16(), data.Remaining / 4);
        for (int i = 0; i < frameCount; i++)
        {
            frames.Add(data.U16());
            data.Skip(2);
        }

        List<CdrTextParagraph> paragraphs = [];
        int paragraphCount = Math.Min((int)data.U16(), data.Remaining / 6);
        for (int p = 0; p < paragraphCount; p++)
        {
            uint style = data.U16();
            int runCount = Math.Min((int)data.U16(), data.Remaining / 36);
            List<CdrRunStyle> runs = [];
            for (int r = 0; r < runCount; r++)
            {
                budget?.Charge(StyleBytes);
                runs.Add(ReadV5RunStyle(ref data));
            }

            int count = Math.Min((int)data.U16(), data.Remaining / 8);
            byte[] characters = new byte[count];
            int[] runOf = new int[count];
            for (int i = 0; i < count; i++)
            {
                data.Skip(4);
                characters[i] = data.U8();
                data.Skip(1);
                runOf[i] = data.U16() >> 4;
            }

            paragraphs.Add(OldParagraph(style, characters, runOf, runs, budget));
        }

        return (frames, paragraphs);
    }

    /// <summary>A 36-byte run style of CorelDRAW 5 (8.3).</summary>
    private static CdrRunStyle ReadV5RunStyle(ref CdrData data)
    {
        int start = data.Position;
        byte flags = data.U8();
        data.Skip(1);
        ushort? font = null, charset = null;
        if ((flags & 0x01) != 0)
        {
            font = data.U8();
            ushort set = CdrStyles.OldCharset(data.U8(), data.Version);
            charset = set != 0 ? set : null;
        }
        else
        {
            data.Skip(2);
        }

        uint? style = (flags & 0x02) != 0 ? data.U16() : null;
        if (style is null)
        {
            data.Skip(2);
        }

        data.Skip(3);
        int placement = data.U8();
        double? size = (flags & 0x04) != 0 ? data.Coord() : null;
        if (size is null)
        {
            data.Skip(2);
        }

        int rotation = data.S16();
        uint? fill = (flags & 0x10) != 0 ? data.U32() : null;
        if (fill is null)
        {
            data.Skip(4);
        }

        uint? outline = (flags & 0x20) != 0 ? data.U32() : null;
        if (outline is null)
        {
            data.Skip(4);
        }

        int x = data.S16(), y = data.S16();
        data.Position = start + 36;
        int? yShift = (flags & 0x80) != 0 ? y : null;
        if (placement == 4 && (flags & 0x02) != 0 && size is double full)
        {
            // Subscript: half the size, down 0.4 of the smaller em.
            size = full / 2;
            yShift = (yShift ?? 0) - 40;
        }

        return new CdrRunStyle
        {
            Font = font,
            Charset = charset,
            StyleWord = style,
            Size = size,
            Rotation = (flags & 0x08) != 0 ? rotation / 10.0 * Math.PI / 180 : null,
            XShift = (flags & 0x40) != 0 ? x : null,
            YShift = yShift,
            Fill = fill,
            Outline = outline,
        };
    }

    /// <summary>
    /// The characters of a CorelDRAW 4 artistic text, kept in its object's geometry (cdr-v3-v6-note.md, 8.1): skip 2, a count,
    /// skip 2, then per character its flags, the character and a zero byte, and when flags bit 0 is set a 22-byte style that
    /// is not read. The text takes the object's style.
    /// </summary>
    public static CdrTextParagraph ReadV4Artistic(ref CdrData data, uint style)
    {
        data.Skip(2);
        int count = Math.Min((int)data.U16(), data.Remaining / 3);
        data.Skip(2);
        List<byte> characters = [];
        for (int i = 0; i < count && data.Remaining >= 3; i++)
        {
            byte flags = data.U8();
            characters.Add(data.U8());
            data.Skip(1);
            if ((flags & 0x01) != 0)
            {
                data.Skip(Math.Min(22, data.Remaining));
            }
        }

        return OldParagraph(style, [.. characters], new int[characters.Count], [CdrRunStyle.None]);
    }

    /// <summary>A text body of CorelDRAW 6 (cdr-v3-v6-note.md, 8.4): 32-bit counts and 12-byte characters.</summary>
    private static (List<uint>, List<CdrTextParagraph>) ReadV6(ref CdrData data, CdrBudget? budget)
    {
        uint frameFlag = data.U32();
        data.Skip(24);
        if (data.U32() == 1)
        {
            data.Skip(32);
        }

        List<uint> frames = [];
        int frameCount = Count(ref data, 52);
        for (int i = 0; i < frameCount; i++)
        {
            frames.Add(data.U32());
            data.Skip(48);
            if (frameFlag == 0)
            {
                data.Skip(8);
            }
        }

        List<CdrTextParagraph> paragraphs = [];
        int paragraphCount = Count(ref data, 12);
        for (int p = 0; p < paragraphCount; p++)
        {
            uint style = data.U32();
            int runCount = Count(ref data, 60);
            List<CdrRunStyle> runs = [];
            for (int r = 0; r < runCount; r++)
            {
                byte flags = data.U8();
                data.Skip(3);
                ushort? font = null, charset = null;
                if ((flags & 0x01) != 0)
                {
                    font = data.U16();
                    ushort set = data.U16();
                    charset = set != 0 ? set : null;
                }
                else
                {
                    data.Skip(4);
                }

                data.Skip(4);
                double? size = (flags & 0x04) != 0 ? data.Coord() : null;
                if (size is null)
                {
                    data.Skip(4);
                }

                data.Skip(44);
                uint? fill = (flags & 0x10) != 0 ? data.U32() : null;
                uint? outline = (flags & 0x20) != 0 ? data.U32() : null;
                budget?.Charge(StyleBytes);
                runs.Add(new CdrRunStyle { Font = font, Charset = charset, Size = size, Fill = fill, Outline = outline });
            }

            int count = Count(ref data, 12);
            data.Skip(4);
            count = Math.Min(count, data.Remaining / 12);
            byte[] characters = new byte[count];
            int[] runOf = new int[count];
            for (int i = 0; i < count; i++)
            {
                characters[i] = data.U8();
                data.Skip(5);
                runOf[i] = data.U8();
                data.Skip(5);
            }

            paragraphs.Add(OldParagraph(style, characters, runOf, runs, budget));
        }

        return (frames, paragraphs);
    }

    /// <summary>
    /// A paragraph of CorelDRAW 4 to 6 text: one-byte characters split into runs by their run style index; a CR followed by LF
    /// is one line break (8.1, 8.3).
    /// </summary>
    internal static CdrTextParagraph OldParagraph(uint style, ReadOnlySpan<byte> characters, ReadOnlySpan<int> runOf, List<CdrRunStyle> runs, CdrBudget? budget = null)
    {
        budget?.Charge(ParagraphBytes);
        List<CdrTextRun> result = [];
        RunBuilder current = new();
        int currentRun = -1;
        for (int i = 0; i < characters.Length; i++)
        {
            if (characters[i] == 0x0A && i > 0 && characters[i - 1] == 0x0D)
            {
                continue;
            }

            int run = runOf[i];
            if (run != currentRun && current.Length > 0)
            {
                current.Take(result, currentRun, runs, budget);
            }

            currentRun = run;
            current.OneByte(characters[i]);
        }

        if (current.Length > 0)
        {
            current.Take(result, currentRun, runs, budget);
        }

        return new CdrTextParagraph(style, CdrRunStyle.None, result, null);
    }

    /// <summary>
    /// A paragraph with its one-byte characters decoded (9.2): each run's in the charset the run sets, or its font's, else what
    /// <paramref name="baseStyle"/> (the paragraph's and object's styles) gives. Consecutive bytes are decoded together, so
    /// that a double-byte character is one character, which keeps the place of its first byte when the text is fitted.
    /// </summary>
    public static CdrTextParagraph Decoded(CdrTextParagraph paragraph, CdrRunStyle baseStyle, Func<ushort, CdrFont?> fonts)
    {
        if (paragraph.Runs.TrueForAll(r => r.OneByte is null))
        {
            return paragraph;
        }

        List<CdrFittedChar>? places = paragraph.Fitted is null ? null : [];
        List<CdrTextRun> runs = [];
        int position = 0;
        foreach (CdrTextRun run in paragraph.Runs)
        {
            CdrFont? font = (run.Style.Font ?? baseStyle.Font) is ushort f ? fonts(f) : null;
            ushort charset = run.Style.Charset ?? (run.Style.Font is not null ? font?.Charset ?? 0 : baseStyle.Charset ?? font?.Charset ?? 0);
            bool symbol = font is { Name: "Symbol" };

            // ASCII reads the same in every code page but the symbol ones, so such a run stands as it is.
            if (!symbol && charset != 2 && Ascii.IsValid(run.Text))
            {
                for (int i = 0; places is not null && i < run.Text.Length; i++)
                {
                    places.Add(position + i < paragraph.Fitted!.Count ? paragraph.Fitted[position + i] : default);
                }

                runs.Add(run);
                position += run.Text.Length;
                continue;
            }

            StringBuilder text = new(run.Text.Length);
            for (int i = 0; i < run.Text.Length;)
            {
                if (run.OneByte is null || !run.OneByte[i])
                {
                    Add(run.Text.AsSpan(i, 1), i);
                    i++;
                    continue;
                }

                int end = i;
                while (end < run.Text.Length && run.OneByte[end])
                {
                    end++;
                }

                byte[] bytes = new byte[end - i];
                for (int k = 0; k < bytes.Length; k++)
                {
                    bytes[k] = (byte)run.Text[i + k];
                }

                if (symbol)
                {
                    for (int k = 0; k < bytes.Length; k++)
                    {
                        char sign = Symbol(bytes[k]);
                        Add(new ReadOnlySpan<char>(in sign), i + k);
                    }
                }
                else if (places is null)
                {
                    text.Append(Decode(bytes, charset));
                }
                else
                {
                    for (int k = 0, length; k < bytes.Length; k += length)
                    {
                        length = k + 1 < bytes.Length && IsLeadByte(bytes[k], charset) ? 2 : 1;
                        Add(Decode(bytes.AsSpan(k, length), charset), i + k);
                    }
                }

                i = end;
            }

            runs.Add(new CdrTextRun(text.ToString(), run.Style));
            position += run.Text.Length;

            void Add(ReadOnlySpan<char> characters, int source)
            {
                text.Append(characters);
                if (places is not null)
                {
                    CdrFittedChar place = position + source < paragraph.Fitted!.Count ? paragraph.Fitted[position + source] : default;
                    for (int k = 0; k < characters.Length; k++)
                    {
                        places.Add(place);
                    }
                }
            }
        }

        return paragraph with { Runs = runs, Fitted = places };
    }

    /// <summary>Whether a byte starts a two-byte character in the code page of a Japanese, Korean or Chinese charset.</summary>
    private static bool IsLeadByte(byte b, ushort charset) => charset switch
    {
        0x80 => b is >= 0x81 and <= 0x9F or >= 0xE0 and <= 0xFC,
        0x81 or 0x86 or 0x88 => b is >= 0x81 and <= 0xFE,
        _ => false,
    };

    /// <summary>A run being read: its characters and which of them are still bytes.</summary>
    private sealed class RunBuilder
    {
        private readonly StringBuilder _text = new();
        private readonly List<bool> _oneByte = [];
        private bool _anyByte;

        public int Length => _text.Length;

        public void OneByte(byte b)
        {
            _text.Append((char)b);
            _oneByte.Add(true);
            _anyByte = true;
        }

        public void Text(string characters)
        {
            _text.Append(characters);
            for (int i = 0; i < characters.Length; i++)
            {
                _oneByte.Add(false);
            }
        }

        public void Take(List<CdrTextRun> runs, int run, List<CdrRunStyle> styles, CdrBudget? budget)
        {
            budget?.Charge(RunBytes + (CharacterBytes * _text.Length));
            runs.Add(new CdrTextRun(_text.ToString(), run >= 0 && run < styles.Count ? styles[run] : CdrRunStyle.None, _anyByte ? [.. _oneByte] : null));
            _text.Clear();
            _oneByte.Clear();
            _anyByte = false;
        }
    }

    private static (List<uint>, List<CdrTextParagraph>) ReadBinary(ref CdrData data, CdrBudget? budget)
    {
        int v = data.Version;
        uint frameFlag = data.U32();
        data.Skip(32 + (v >= 1500 ? 1 : 0));
        bool fitted = false;
        if (v < 800 && data.U32() == 1)
        {
            data.Skip(32);
            fitted = true;
        }

        List<uint> frames = [];
        int frameCount = Count(ref data, 52);
        for (int i = 0; i < frameCount; i++)
        {
            frames.Add(data.U32());
            data.Skip(48);
            if (v >= 800)
            {
                if (data.U32() == 1)
                {
                    fitted = true;
                    data.Skip(4 + (v >= 1300 ? 8 : 0) + 28 + (v >= 1500 ? 8 : 0));
                }
                else if (v >= 1500)
                {
                    data.Skip(8);
                }
            }

            if (frameFlag == 0)
            {
                data.Skip(v >= 1500 ? 40 : v >= 1400 ? 36 : v >= 900 ? 34 : v >= 800 ? 32 : 36);
            }
            else if (v >= 1500)
            {
                data.Skip(4);
            }
        }

        List<CdrTextParagraph> paragraphs = [];
        int paragraphCount = Count(ref data, 9);
        for (int i = 0; i < paragraphCount; i++)
        {
            uint style = data.U32();
            data.Skip(1 + (v >= 1300 && frameFlag != 0 ? 1 : 0));
            int runCount = Count(ref data, 4);
            List<CdrRunStyle> runs = [];
            for (int r = 0; r < runCount; r++)
            {
                budget?.Charge(StyleBytes);
                runs.Add(ReadRunStyle(ref data));
            }

            paragraphs.Add(ReadCharacters(ref data, style, CdrRunStyle.None, runs, fitted, budget));
        }

        return (frames, paragraphs);
    }

    /// <summary>A run style (9.4): a character count, flags, and the fields the flags give.</summary>
    private static CdrRunStyle ReadRunStyle(ref CdrData data)
    {
        int v = data.Version;
        data.Skip(2);
        byte a = data.U8(), b = v >= 800 ? data.U8() : (byte)0;
        ushort? font = null, charset = null;
        if ((a & 0x01) != 0)
        {
            font = data.U16();
            ushort set = data.U16();
            charset = set != 0 ? set : null;
        }

        uint? style = (a & 0x02) != 0 ? data.U32() & 0xFFFF : null;
        double? size = (a & 0x04) != 0 ? data.Coord() : null;
        double? rotation = (a & 0x08) != 0 ? data.S32() / 1_000_000.0 * Math.PI / 180 : null;
        int? x = (a & 0x10) != 0 ? data.S32() : null;
        int? y = (a & 0x20) != 0 ? data.S32() : null;
        uint? fill = null, outline = null;
        if ((a & 0x40) != 0)
        {
            fill = data.U32();
            if (v >= 1300)
            {
                data.Skip(48);
            }
        }

        if ((a & 0x80) != 0)
        {
            outline = data.U32();
        }

        if ((b & 0x08) != 0)
        {
            if (v >= 1300)
            {
                data.Skip((int)Math.Min(data.U32(), (uint)data.Remaining / 2) * 2);
            }
            else
            {
                data.Skip(4);
            }
        }

        if ((b & 0x20) != 0)
        {
            if (data.Remaining == 0)
            {
                throw new CdrTruncatedException("A run style ends before its fill.");
            }

            if (data.All[data.Position] == 0)
            {
                data.Skip(1);
            }
            else
            {
                fill = data.U32();
                if (v >= 1500)
                {
                    data.Skip(48);
                }
            }
        }

        return new CdrRunStyle { Font = font, Charset = charset, StyleWord = style, Size = size, Rotation = rotation, XShift = x, YShift = y, Fill = fill, Outline = outline };
    }

    /// <summary>
    /// A paragraph's characters (9.4, step 3d of 9.5): the descriptors, the bytes, a zero byte and, for fitted text, each
    /// character's place; split into runs by the descriptors' run index.
    /// </summary>
    private static CdrTextParagraph ReadCharacters(ref CdrData data, uint style, CdrRunStyle paragraphDefault, List<CdrRunStyle> runs, bool fitted, CdrBudget? budget)
    {
        budget?.Charge(ParagraphBytes);
        int v = data.Version;
        int descriptorSize = v >= 1200 ? 8 : 4;
        int count = Count(ref data, descriptorSize);
        if (count > MaxCharacters)
        {
            throw new CdrTruncatedException("A paragraph holds more characters than a text can.");
        }

        ulong[] descriptors = new ulong[count];
        for (int i = 0; i < count; i++)
        {
            descriptors[i] = v >= 1200 ? BinaryPrimitives.ReadUInt64LittleEndian(data.Bytes(8)) : data.U32();
        }

        int byteCount = v >= 1200 ? (int)Math.Min(data.U32(), (uint)data.Remaining) : count;
        ReadOnlySpan<byte> text = data.Bytes(Math.Min(byteCount, data.Remaining));
        if (data.Remaining > 0)
        {
            data.Skip(1);
        }

        List<CdrFittedChar>? places = null;
        if (fitted)
        {
            budget?.Charge(PlaceBytes * count);
            places = [];
            for (int i = 0; i < count; i++)
            {
                int x = data.S32(), y = data.S32();
                double rotation = data.S32() / 1_000_000.0 * Math.PI / 180;
                data.Skip(12);
                places.Add(new CdrFittedChar(x, y, rotation));
            }
        }

        List<CdrTextRun> result = [];
        RunBuilder current = new();
        int currentRun = -1, position = 0;
        foreach (ulong descriptor in descriptors)
        {
            int run = (int)((descriptor >> 16) & 0xFE) / 2;
            if (run != currentRun && current.Length > 0)
            {
                current.Take(result, currentRun, runs, budget);
            }

            currentRun = run;
            if ((descriptor & 1) != 0)
            {
                if (position + 2 <= text.Length)
                {
                    current.Text(((char)BinaryPrimitives.ReadUInt16LittleEndian(text[position..])).ToString());
                }

                position += 2;
            }
            else
            {
                if (position < text.Length)
                {
                    current.OneByte(text[position]);
                }

                position += 1;
            }
        }

        if (current.Length > 0)
        {
            current.Take(result, currentRun, runs, budget);
        }

        return new CdrTextParagraph(style, paragraphDefault, result, places);
    }

    /// <summary>A text body of X6 and later (9.5): the run styles are JSON strings.</summary>
    private static (List<uint>, List<CdrTextParagraph>) ReadJson(ref CdrData data, CdrBudget? budget)
    {
        int v = data.Version;
        uint frameFlag = data.U32();
        data.Skip(37);
        bool fitted = false;
        List<uint> frames = [];
        int frameCount = Count(ref data, 56);
        for (int i = 0; i < frameCount; i++)
        {
            frames.Add(data.U32());
            data.Skip(48);
            if (data.U32() == 1)
            {
                fitted = true;
                data.Skip(48);
            }
            else
            {
                data.Skip(8);
            }

            if (frameFlag == 0)
            {
                data.Skip(16);
                uint n = data.U32();
                data.Skip((int)Math.Min(v >= 1700 ? n : n * 2L, data.Remaining));
            }
        }

        List<CdrTextParagraph> paragraphs = [];
        int paragraphCount = Count(ref data, 13);
        for (int i = 0; i < paragraphCount; i++)
        {
            uint style = data.U32();
            data.Skip(1 + (frameFlag != 0 ? 1 : 0));
            CdrRunStyle paragraphDefault = JsonStyle(JsonString(ref data), CdrRunStyle.None);
            int runCount = Count(ref data, 6);
            List<CdrRunStyle> runs = [];
            for (int r = 0; r < runCount; r++)
            {
                data.Skip(2);
                ushort flag1 = data.U16(), flag2 = data.U16();
                if ((flag2 & 0x04) != 0)
                {
                    data.Skip((int)Math.Min(data.U32() * 2L, data.Remaining));
                }

                budget?.Charge(StyleBytes);
                runs.Add(flag1 != 0 || (flag2 & 0x04) != 0 ? JsonStyle(JsonString(ref data), paragraphDefault) : paragraphDefault);
            }

            paragraphs.Add(ReadCharacters(ref data, style, paragraphDefault, runs, fitted, budget));
        }

        return (frames, paragraphs);
    }

    /// <summary>A style string: UTF-16 in version 16, UTF-8 from 17.</summary>
    private static string JsonString(ref CdrData data)
    {
        uint n = data.U32();
        return data.Version >= 1700
            ? Encoding.UTF8.GetString(data.Bytes((int)Math.Min(n, (uint)data.Remaining)))
            : Encoding.Unicode.GetString(data.Bytes((int)Math.Min(n * 2L, data.Remaining & ~1)));
    }

    /// <summary>The run style a JSON style string gives (9.5), over a base; a string that does not parse changes nothing.</summary>
    internal static CdrRunStyle JsonStyle(string json, CdrRunStyle baseStyle)
    {
        json = json.TrimEnd('\0');
        if (json.Length == 0)
        {
            return baseStyle;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, MaxDepth = 32 });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return baseStyle;
            }

            JsonElement root = document.RootElement;
            string? fontName = null;
            ushort? charset = null;
            double? size = null;
            uint? styleWord = null, align = null;
            int? x = null, y = null;
            CdrColor? color = null;
            bool oneColorFill = false;
            bool? onlyBold = null, onlyItalic = null;
            if (Child(root, "character") is { } character)
            {
                if (Child(character, "latin") is { } latin)
                {
                    fontName = Text(latin, "font");
                    charset = Number(latin, "charset") is double c ? (ushort)Math.Clamp(c, 0, ushort.MaxValue) : null;
                    size = Number(latin, "size") is double s && s > 0 ? s / 254000 : null;
                    double? weight = Number(latin, "weight");
                    double? italic = Number(latin, "italic");
                    bool? bold = weight is double w ? ((int)w & 0x1000) != 0 : null;
                    bool? slanted = italic is double it ? it != 0 : null;
                    if (bold is not null || slanted is not null)
                    {
                        // A run string changes only the fields it holds; where one is missing, the style word below gives it,
                        // and without one below, the given field alone is carried to the paragraph's style.
                        uint? below = baseStyle.StyleWord;
                        bool? fullBold = bold ?? baseStyle.Bold ?? (below is null ? null : below is 0x1000 or 0x2000);
                        bool? fullSlanted = slanted ?? baseStyle.Italic ?? (below is null ? null : below is 0x80 or 0x2000);
                        if (fullBold is bool isBold && fullSlanted is bool isSlanted)
                        {
                            styleWord = isBold ? isSlanted ? 0x2000u : 0x1000u : isSlanted ? 0x80u : 0x40u;
                        }
                        else
                        {
                            (onlyBold, onlyItalic) = (bold, slanted);
                        }
                    }
                }

                x = Number(character, "h_shift") is double h ? (int)h : null;
                y = Number(character, "v_shift") is double vs ? (int)vs : null;
                if (Child(character, "fill") is { } fill && Number(fill, "type") is double type)
                {
                    // Fill types as in 5.1: 0 is none, 1 uniform; the others are drawn in their first colour.
                    if (type == 0)
                    {
                        color = CdrColor.NoFill;
                    }
                    else if (Text(fill, "primaryColor") is { } primary)
                    {
                        color = CdrColor.Parse(primary);
                        oneColorFill = type != 1;
                    }
                }
            }

            if (Child(root, "paragraph") is { } paragraph && Number(paragraph, "justify") is double j)
            {
                align = (uint)Math.Clamp(j, 0, 5);
            }

            if (fontName is not null)
            {
                (fontName, ushort set) = Suffix(fontName, charset ?? 0);
                charset ??= set != 0 ? set : null;
            }

            return baseStyle.Over(new CdrRunStyle { FontName = fontName, Charset = charset, Size = size, StyleWord = styleWord, Bold = onlyBold, Italic = onlyItalic, XShift = x, YShift = y, Color = color, OneColorFill = oneColorFill, Align = align });
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: a string that is not valid text, such as half of a surrogate pair.
            return baseStyle;
        }
    }

    private static JsonElement? Child(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement child) && child.ValueKind == JsonValueKind.Object ? child : null;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? Number(JsonElement element, string name) =>
        !element.TryGetProperty(name, out JsonElement value) ? null
        : value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double d) ? d
        : value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double p) ? p
        : null;

    /// <summary>A count, capped so the entries fit in what is left.</summary>
    private static int Count(ref CdrData data, int entrySize) => (int)Math.Min(data.U32(), (uint)(data.Remaining / Math.Max(1, entrySize)));

    /// <summary>The code page a charset stands for (9.1).</summary>
    public static int CodePage(ushort charset) => charset switch
    {
        0x80 => 932,
        0x81 => 949,
        0x86 => 936,
        0x88 => 950,
        0xA1 => 1253,
        0xA2 => 1254,
        0xA3 => 1258,
        0xB1 => 1255,
        0xB2 => 1256,
        0xBA => 1257,
        0xCC => 1251,
        0xDE => 874,
        0xEE => 1250,
        _ => 1252,
    };

    /// <summary>8-bit text in a charset's code page.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes, ushort charset)
    {
        if (charset == 2)
        {
            StringBuilder symbol = new(bytes.Length);
            foreach (byte b in bytes)
            {
                symbol.Append(Symbol(b));
            }

            return symbol.ToString();
        }

        Encoding encoding = CodePagesEncodingProvider.Instance.GetEncoding(CodePage(charset)) ?? Encoding.Latin1;
        return encoding.GetString(bytes);
    }

    /// <summary>A byte of the Adobe Symbol encoding as Unicode (Greek letters, mathematical signs, arrows and bracket pieces).</summary>
    public static char Symbol(byte b) => b switch
    {
        >= 0x41 and <= 0x5A => "ΑΒΧΔΕΦΓΗΙϑΚΛΜΝΟΠΘΡΣΤΥςΩΞΨΖ"[b - 0x41],
        >= 0x61 and <= 0x7A => "αβχδεφγηιϕκλμνοπθρστυϖωξψζ"[b - 0x61],
        0x22 => '∀',
        0x24 => '∃',
        0x27 => '∋',
        0x2A => '∗',
        0x2D => '−',
        0x40 => '≅',
        0x5C => '∴',
        0x5E => '⊥',
        0x60 => '‾',
        0x7E => '∼',
        >= 0xA0 and <= 0xFE => "€ϒ′≤⁄∞ƒ♣♦♥♠↔←↑→↓°±″≥×∝∂•÷≠≡≈…⏐⎯↵ℵℑℜ℘⊗⊕∅∩∪⊃⊇⊄⊂⊆∈∉∠∇®©™∏√⋅¬∧∨⇔⇐⇑⇒⇓◊〈®©™∑⎛⎜⎝⎡⎢⎣⎧⎨⎩⎪〉∫⌠⎮⌡⎞⎟⎠⎤⎥⎦⎫⎬⎭"[b - 0xA0],
        < 0x20 or 0x7F => (char)b,
        _ => (char)b,
    };
}
