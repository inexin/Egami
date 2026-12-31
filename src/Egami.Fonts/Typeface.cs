using Egami.Fonts.Cff;
using Egami.Fonts.Layout;
using Egami.Fonts.Parsing;
using Egami.Fonts.Tables;
using Egami.Fonts.Woff;

namespace Egami.Fonts;

/// <summary>
/// One font face: its names, style, metrics, character map, glyph outlines and kerning, read from a TrueType or OpenType font, a
/// collection, or a bare CFF stream. Immutable and safe to share across threads, canvases and backends.
/// </summary>
/// <remarks>
/// <para>
/// Loading reads the table directory, head and maxp, and checks that glyph data is there; every other table is parsed the first
/// time it is needed and kept. The font's bytes are held once, as the <see cref="ReadOnlyMemory{T}"/> given or read, and every table
/// is a slice of them. Memory given to <see cref="FromMemory(ReadOnlyMemory{byte}, int, FontLoadOptions?)"/> must not change
/// afterwards.
/// </para>
/// <para>
/// Loading is lenient by default: see <see cref="FontLoadOptions"/> for the defaults damaged or missing tables get and the
/// diagnostics they raise. All glyph metrics and outlines are in font units with y up; <see cref="Font"/> scales them to a size.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="load"/>
/// </example>
public sealed partial class Typeface
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly TableRecord[] _tables;
    private readonly FontLoadOptions _options;
    private readonly HeadTable _head;
    private readonly CffOptions? _cffOptions;
    private NameTable? _name;
    private Os2Table? _os2;
    private bool _os2Missing;
    private Box<HheaTable?>? _hhea;
    private PostTable? _post;
    private StyleAndNames? _style;
    private DecodedFont? _web;
    private bool _inResourceFork;
    private Type1Font? _type1;
    private readonly Lock _lock = new();

    private Typeface(ReadOnlyMemory<byte> data, int faceIndex, int faceOffset, TableRecord[] tables, uint sfntVersion, FontLoadOptions options, SharedTables? shared)
    {
        _data = data;
        FaceIndex = faceIndex;
        FaceOffset = faceOffset;
        _tables = tables;
        SfntVersion = sfntVersion;
        _options = options;

        _head = LoadHead();
        IsCff2 = HasTable(Tags.Cff2) && !HasTable(Tags.Glyf) && !HasTable(Tags.Cff);
        Outlines = (HasTable(Tags.Cff) || IsCff2) && !HasTable(Tags.Glyf) ? FontOutlines.Cff : FontOutlines.TrueType;
        if (Outlines == FontOutlines.TrueType && !HasTable(Tags.Glyf))
        {
            // A bitmap-only color font has images and no outlines; a font with neither (a subset made for shaping, say) still maps,
            // measures and shapes, its glyphs empty, as HarfBuzz and FreeType load it.
            bool bitmaps = (HasTable(new FontTag("CBDT")) && HasTable(new FontTag("CBLC"))) || HasTable(new FontTag("sbix"))
                || (HasTable(s_bdat) && HasTable(s_bloc));
            if (!HasTable(Tags.Maxp))
            {
                throw FontErrors.Corrupt(faceOffset, "The font has no glyph data and no maxp table: neither glyf, CFF, CFF2 nor bitmaps are present.");
            }

            Outlines = FontOutlines.None;
            if (!bitmaps)
            {
                Report(options, "Font.MissingTable", "The font has no glyph data (neither glyf, CFF, CFF2 nor bitmaps); its glyphs draw empty.", faceOffset);
            }
        }

        GlyphCount = LoadGlyphData(shared);
        UnitsPerEm = _head.UnitsPerEm;
    }

    private Typeface(ReadOnlyMemory<byte> data, CffFont cff, CffOptions options)
    {
        _data = data;
        FaceIndex = 0;
        _tables = [];
        _options = options.LoadOptions;
        _cffOptions = options;
        _cff = cff;
        Outlines = FontOutlines.Cff;
        GlyphCount = cff.GlyphCount;
        int unitsPerEm = options.UnitsPerEm ?? cff.UnitsPerEm;
        if (unitsPerEm is < 16 or > 16384)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "UnitsPerEm must be from 16 to 16384.");
        }

        UnitsPerEm = unitsPerEm;
        double[]? box = cff.Top.Get(CffFont.OpFontBBox);
        _head = box is { Length: 4 }
            ? new HeadTable { UnitsPerEm = (ushort)unitsPerEm, XMin = Clamp16(box[0]), YMin = Clamp16(box[1]), XMax = Clamp16(box[2]), YMax = Clamp16(box[3]) }
            : new HeadTable { UnitsPerEm = (ushort)unitsPerEm };
        _cmap = CmapTable.Empty;
        _name = NameTable.Empty;
        IsBareCff = true;
    }

    /// <summary>
    /// What the faces of one file parse once, by where it lies in the file, and a count of what each adds.
    /// </summary>
    internal sealed class SharedTables
    {
        public Dictionary<(int Offset, int Length), CffFont> Cff { get; } = [];

        public Dictionary<(int Offset, int Glyphs, bool Long), uint[]> Loca { get; } = [];

        public Dictionary<(int Offset, int Length), (TableRecord[] Tables, uint Version, string? Problem)> Directories { get; } = [];

        /// <summary>Where the data of the face being loaded starts in the file: a resource fork's faces are slices of it.</summary>
        public int Start { get; set; }

        public long TableRecords { get; set; }

        /// <summary>The bytes of the CFF and loca tables parsed: no more than the file holds, unless tables overlap.</summary>
        public long ParsedBytes { get; set; }
    }

    /// <summary>Gets the face's index in its collection, 0 for a single font.</summary>
    public int FaceIndex { get; }

    /// <summary>Gets the typographic family name in English (name ID 16, else 1), such as "Noto Sans"; "Unknown" when the font has none.</summary>
    public string FamilyName => StyleInfo.Family;

    /// <summary>Gets the typographic subfamily name in English (name ID 17, else 2), such as "Bold Italic"; "Regular" when the font has none.</summary>
    public string SubfamilyName => StyleInfo.Subfamily;

    /// <summary>Gets the full name in English (name ID 4), such as "Noto Sans Bold Italic".</summary>
    public string FullName => StyleInfo.FullName;

    /// <summary>Gets the PostScript name (name ID 6, or the CFF font name), such as "NotoSans-BoldItalic", which PDF uses as BaseFont.</summary>
    public string PostScriptName => StyleInfo.PostScriptName;

    /// <summary>Gets the weight, width and slant the face declares in OS/2 (or head and post when OS/2 is missing).</summary>
    public FontStyle Style => StyleInfo.Style;

    /// <summary>Gets the font units per em, 16 to 16384.</summary>
    public int UnitsPerEm { get; }

    /// <summary>Gets the number of glyphs.</summary>
    public int GlyphCount { get; }

    /// <summary>Gets how the face stores its outlines.</summary>
    public FontOutlines Outlines { get; }

    /// <summary>Gets the embedding permissions the face declares (OS/2 fsType). Egami never enforces them.</summary>
    public FontEmbedding Embedding => (FontEmbedding)(Os2.FsType & 0x030E);

    /// <summary>
    /// Gets the container the face was read from: <see cref="FontFileKind.Sfnt"/>, <see cref="FontFileKind.Collection"/>,
    /// <see cref="FontFileKind.Cff"/>, <see cref="FontFileKind.ResourceFork"/> for a face from a .dfont file or a suitcase's resource fork,
    /// <see cref="FontFileKind.Type1"/> for a PFB or PFA font, or <see cref="FontFileKind.Woff"/>, <see cref="FontFileKind.Woff2"/> and
    /// <see cref="FontFileKind.Eot"/> for a web font, whose
    /// tables <see cref="TryGetTable(FontTag, out ReadOnlyMemory{byte})"/> returns decoded.
    /// </summary>
    public FontFileKind Container => _web?.Container ?? (_inResourceFork ? FontFileKind.ResourceFork : _type1 is not null ? FontFileKind.Type1 : IsBareCff ? FontFileKind.Cff : FaceOffset > 0 || IsInCollection ? FontFileKind.Collection : FontFileKind.Sfnt);

    /// <summary>Gets whether every glyph has the same advance (post isFixedPitch, or the CFF isFixedPitch entry).</summary>
    public bool IsFixedPitch => IsBareCff ? _cff!.Top.GetNumber(1201, 0) != 0 : Post.IsFixedPitch != 0;

    internal bool IsBareCff { get; }

    private bool IsInCollection => _data.Length >= 4 && BigEndian.UInt32(_data.Span, 0) == SfntDirectory.CollectionTag;

    internal int FaceOffset { get; }

    internal uint SfntVersion { get; }

    internal ReadOnlyMemory<byte> FileData => _data;

    internal FontLoadOptions Options => _options;

    internal HeadTable Head => _head;

    internal IReadOnlyList<TableRecord> Tables => _tables;

    /// <summary>Loads one face from a font file, reading the whole file into memory and closing it.</summary>
    /// <param name="path">The file: .ttf, .otf, .ttc, .otc, .woff, .woff2, .eot, .pfb, .pfa or a bare CFF stream.</param>
    /// <param name="index">The face to load from a collection; 0 for a single font.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The face.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not a face of the file.</exception>
    /// <exception cref="UnsupportedFormatException">The file is not a font Egami reads.</exception>
    /// <exception cref="CorruptDataException">The font has no readable glyph data, or is damaged and <see cref="FontLoadOptions.Strict"/> is set.</exception>
    /// <exception cref="LimitExceededException">The file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="load"/>
    /// </example>
    public static Typeface FromFile(string path, int index = 0, FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        options ??= FontLoadOptions.Default;
        return FromMemory(ReadFile(path, options), index, options);
    }

    /// <summary>Loads one face from a stream, reading it to the end.</summary>
    /// <param name="stream">The stream; it is read but not closed.</param>
    /// <param name="index">The face to load from a collection; 0 for a single font.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The face.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not a face of the data.</exception>
    /// <exception cref="UnsupportedFormatException">The data is not a font Egami reads.</exception>
    /// <exception cref="CorruptDataException">The font has no readable glyph data, or is damaged and <see cref="FontLoadOptions.Strict"/> is set.</exception>
    /// <exception cref="LimitExceededException">The data is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="load"/>
    /// </example>
    public static Typeface FromStream(Stream stream, int index = 0, FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= FontLoadOptions.Default;
        return FromMemory(ReadStream(stream, options), index, options);
    }

    /// <summary>
    /// Loads one face from memory, which is kept, not copied, and must not change afterwards. A WOFF, WOFF2 or EOT file is unwrapped
    /// into an sfnt in new memory once, and the compressed input is not kept. A Type 1 font (PFB or PFA) is converted to CFF once
    /// (see <see cref="Type1Font"/>).
    /// </summary>
    /// <param name="data">The font data: an sfnt, a collection, a WOFF, WOFF2 or EOT file, a bare CFF stream, a Type 1 font, or a Macintosh resource
    /// fork (a .dfont file or a suitcase's fork) whose 'sfnt' resources are the faces; the face shares the fork's memory.</param>
    /// <param name="index">The face to load from a collection or resource fork; 0 for a single font.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The face.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not a face of the data.</exception>
    /// <exception cref="UnsupportedFormatException">The data is not a font Egami reads.</exception>
    /// <exception cref="CorruptDataException">The font has no readable glyph data, or is damaged and <see cref="FontLoadOptions.Strict"/> is set.</exception>
    /// <exception cref="LimitExceededException">The data is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="load"/>
    /// </example>
    public static Typeface FromMemory(ReadOnlyMemory<byte> data, int index = 0, FontLoadOptions? options = null)
    {
        options ??= FontLoadOptions.Default;
        CheckSize(data.Length, options);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        FontProbe probe = SfntDirectory.Probe(data.Span);
        switch (probe.Kind)
        {
            case FontFileKind.Cff:
                if (index != 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(index), "A CFF stream holds one face.");
                }

                return FromCff(data, CffOptions.Default with { LoadOptions = options });
            case FontFileKind.Type1:
                if (index != 0)
                {
                    throw new ArgumentOutOfRangeException(nameof(index), "A Type 1 font holds one face.");
                }

                return Type1Font.Load(data.Span, options).CreateTypeface(options);
            case FontFileKind.Woff:
            case FontFileKind.Woff2:
            case FontFileKind.Eot:
                return FromDecoded(WebFontDecoder.Decode(data, options), index, options);
            case FontFileKind.ResourceFork:
                {
                    List<(int Offset, int Length)> fonts = Mac.ResourceFork.FindFonts(data.Span);
                    if ((uint)index >= (uint)fonts.Count)
                    {
                        throw new ArgumentOutOfRangeException(nameof(index), $"The resource fork holds {fonts.Count} fonts.");
                    }

                    return FromResource(data, fonts[index], options);
                }

            case FontFileKind.Unknown:
                throw new UnsupportedFormatException("The data is not a TrueType, OpenType, CFF or Type 1 font.");
        }

        return FromSfnt(data, index, options);
    }

    internal static Typeface FromType1(Type1Font font, FontLoadOptions options)
    {
        var face = new Typeface(font.Cff, CffFont.Read(font.Cff, 0), CffOptions.Default with { LoadOptions = options });
        face._type1 = font;
        return face;
    }

    /// <summary>Loads one face of a decoded web font, sharing its sfnt memory with the file's other faces.</summary>
    internal static Typeface FromDecoded(DecodedFont web, int index, FontLoadOptions options, SharedTables? shared = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        Typeface face = FromSfnt(web.Data, index, options, shared);
        face._web = web;
        return face;
    }

    /// <summary>Loads the face of one 'sfnt' resource of a resource fork.</summary>
    internal static Typeface FromResource(ReadOnlyMemory<byte> fork, (int Offset, int Length) font, FontLoadOptions options, SharedTables? shared = null)
    {
        if (shared is not null)
        {
            shared.Start = font.Offset;
        }

        Typeface face = FromSfnt(fork.Slice(font.Offset, font.Length), 0, options, shared);
        face._inResourceFork = true;
        return face;
    }

    /// <summary>Loads one face of a collection whose faces are all being loaded.</summary>
    internal static Typeface FromCollection(ReadOnlyMemory<byte> data, int index, FontLoadOptions options, SharedTables shared)
    {
        CheckSize(data.Length, options);
        return FromSfnt(data, index, options, shared);
    }

    private static Typeface FromSfnt(ReadOnlyMemory<byte> data, int index, FontLoadOptions options, SharedTables? shared = null)
    {
        ReadOnlySpan<byte> span = data.Span;
        int faceOffset = SfntDirectory.FaceOffset(span, index, out _);
        (TableRecord[] Tables, uint Version, string? Problem) directory = default;
        if (shared is null || !shared.Directories.TryGetValue((shared.Start + faceOffset, span.Length), out directory))
        {
            string? problem = null;
            directory.Tables = SfntDirectory.Read(span, faceOffset, out directory.Version, found => problem ??= found);
            directory.Problem = problem;
            shared?.Directories.Add((shared.Start + faceOffset, span.Length), directory);
        }

        (TableRecord[] tables, uint version, string? damaged) = directory;
        if (damaged is not null)
        {
            Report(options, "Font.BadDirectory", damaged, faceOffset);
        }

        if (shared is not null)
        {
            shared.TableRecords += tables.Length;
        }

        return new Typeface(data, index, faceOffset, tables, version, options, shared);
    }

    /// <summary>
    /// Gets the extended metadata block of a WOFF or WOFF2 file, decompressed: XML in UTF-8, as the W3C WOFF specifications define it.
    /// </summary>
    /// <returns>The XML text, or <see langword="null"/> when the face is not from a web font or the file has no metadata.</returns>
    public string? GetWoffMetadata() => _web?.Metadata is byte[] xml ? System.Text.Encoding.UTF8.GetString(xml) : null;

    /// <summary>Gets the private data block of a WOFF or WOFF2 file, whose meaning only its vendor knows.</summary>
    /// <returns>The bytes; empty when the face is not from a web font or the file has none.</returns>
    public ReadOnlyMemory<byte> GetWoffPrivateData() => _web?.PrivateData ?? ReadOnlyMemory<byte>.Empty;

    /// <summary>
    /// Loads a bare CFF stream as PDF embeds it (FontFile3 with subtype Type1C or CIDFontType0C). The face has no character map:
    /// glyphs are reached by id, or by CID through the charset for a CID-keyed font.
    /// </summary>
    /// <param name="data">The CFF data, kept and not copied.</param>
    /// <param name="options">Units per em and widths the CFF lacks, or <see langword="null"/> for <see cref="CffOptions.Default"/>.</param>
    /// <returns>The face.</returns>
    /// <exception cref="UnsupportedFormatException">The data is CFF2 or uses Type 1 charstrings.</exception>
    /// <exception cref="CorruptDataException">The CFF structures cannot be read.</exception>
    /// <exception cref="LimitExceededException">The data is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="cff"/>
    /// </example>
    public static Typeface FromCff(ReadOnlyMemory<byte> data, CffOptions? options = null)
    {
        options ??= CffOptions.Default;
        CheckSize(data.Length, options.LoadOptions);
        CffFont cff = CffFont.Read(data, 0);
        return new Typeface(data, cff, options);
    }

    /// <summary>Gets every decoded string of the naming table, in every language present.</summary>
    /// <returns>
    /// The records, in table order; empty when the font has no name table. Records that share bytes may share a string, and a
    /// table whose overlapping records would decode to more than about four times its size keeps only the first ones.
    /// </returns>
    public IReadOnlyList<FontNameRecord> GetNames() => Name.Records;

    /// <summary>Gets a table's bytes as stored in the font, without parsing them.</summary>
    /// <param name="tag">The table tag, such as <c>new FontTag("GSUB")</c>.</param>
    /// <param name="data">The table's bytes, a slice of the font's memory.</param>
    /// <returns><see langword="true"/> if the font has the table.</returns>
    public bool TryGetTable(FontTag tag, out ReadOnlyMemory<byte> data)
    {
        foreach (TableRecord record in _tables)
        {
            if (record.Tag == tag)
            {
                data = _data.Slice(record.Offset, record.Length);
                return true;
            }
        }

        data = default;
        return false;
    }

    /// <summary>Returns the full name, such as "Noto Sans Bold".</summary>
    /// <returns>The text.</returns>
    public override string ToString() => FullName;

    internal bool HasTable(FontTag tag)
    {
        foreach (TableRecord record in _tables)
        {
            if (record.Tag == tag)
            {
                return true;
            }
        }

        return false;
    }

    internal ReadOnlySpan<byte> GetTableSpan(FontTag tag, out int offset)
    {
        foreach (TableRecord record in _tables)
        {
            if (record.Tag == tag)
            {
                offset = record.Offset;
                return _data.Span.Slice(record.Offset, record.Length);
            }
        }

        offset = -1;
        return default;
    }

    internal NameTable Name => _base?.Name ?? Volatile.Read(ref _name) ?? Publish(ref _name, LoadTable(Tags.Name, NameTable.Read, NameTable.Empty, "the family is \"Unknown\""));

    /// <summary>The Windows 3.1 font page: the high byte of a version 0 OS/2 table's fsSelection, else 0.</summary>
    internal int FontPage => Os2Missing || Os2.Version != 0 ? 0 : Os2.FsSelection & 0xFF00;

    internal Os2Table Os2
    {
        get
        {
            if (_base is not null)
            {
                return _base.Os2;
            }

            Os2Table? os2 = Volatile.Read(ref _os2);
            if (os2 is not null)
            {
                return os2;
            }

            if (IsBareCff)
            {
                return Publish(ref _os2, new Os2Table());
            }

            ReadOnlySpan<byte> data = GetTableSpan(Tags.OS2, out int offset);
            if (offset < 0)
            {
                Repair("Font.MissingTable", "The OS/2 table is missing; weight 400, width 5 and no embedding restrictions are assumed.", FaceOffset);
                _os2Missing = true;
                return Publish(ref _os2, new Os2Table());
            }

            return Publish(ref _os2, Os2Table.Read(data));
        }
    }

    internal bool Os2Missing
    {
        get
        {
            if (_base is not null)
            {
                return _base.Os2Missing;
            }

            _ = Os2;
            return _os2Missing || IsBareCff;
        }
    }

    internal HheaTable? Hhea
    {
        get
        {
            if (IsBareCff)
            {
                return null;
            }

            if (_base is not null)
            {
                return _base.Hhea;
            }

            Box<HheaTable?>? box = Volatile.Read(ref _hhea);
            return (box ?? Publish(ref _hhea, new Box<HheaTable?>(LoadTable<HheaTable?>(Tags.Hhea, HheaTable.Read, null, "advances and line metrics come from other tables")))).Value;
        }
    }

    internal PostTable Post => _base?.Post ?? Volatile.Read(ref _post) ?? Publish(ref _post, IsBareCff ? new PostTable() : LoadTable(Tags.Post, PostTable.Read, new PostTable(), "the italic angle is 0 and the underline is derived from the em"));

    private StyleAndNames StyleInfo => Volatile.Read(ref _style) ?? Publish(ref _style, StyleAndNames.Compute(this));

    internal static T Publish<T>(ref T? field, T value)
        where T : class
    {
        return Interlocked.CompareExchange(ref field, value, null) ?? value;
    }

    /// <summary>Repairs a problem: throws in strict mode, else reports a Warning diagnostic.</summary>
    internal void Repair(string id, string message, long offset)
    {
        if (_options.Strict)
        {
            throw FontErrors.Corrupt(offset, message);
        }

        Report(_options, id, message, offset);
    }

    internal static void Report(FontLoadOptions options, string id, string message, long offset)
    {
        if (options.Strict)
        {
            throw FontErrors.Corrupt(offset, message);
        }

        EgamiContext context = options.EffectiveContext;
        if (context.Diagnostics is null || context.DiagnosticLevel > DiagnosticLevel.Warning)
        {
            return;
        }

        using DiagnosticReporter reporter = context.StartDiagnostics();
        reporter.Report(DiagnosticLevel.Warning, id, message, offset >= 0 ? offset : null);
    }

    private T LoadTable<T>(FontTag tag, Func<ReadOnlySpan<byte>, long, T> parse, T fallback, string defaultText)
    {
        ReadOnlySpan<byte> data = GetTableSpan(tag, out int offset);
        if (offset < 0)
        {
            Repair("Font.MissingTable", $"The {tag} table is missing; {defaultText}.", FaceOffset);
            return fallback;
        }

        try
        {
            return parse(data, offset);
        }
        catch (CorruptDataException e) when (!_options.Strict)
        {
            Repair("Font.BadTable", $"The {tag} table is damaged ({e.Message}); {defaultText}.", offset);
            return fallback;
        }
    }

    private HeadTable LoadHead()
    {
        ReadOnlySpan<byte> data = GetTableSpan(Tags.Head, out int offset);
        if (offset < 0)
        {
            // An Apple bitmap-only font names its header bhed; the layout is head's.
            data = GetTableSpan(s_bhed, out offset);
        }

        HeadTable head;
        if (offset < 0)
        {
            Repair("Font.MissingTable", "The head table is missing; 1000 units per em are assumed.", FaceOffset);
            head = new HeadTable { UnitsPerEm = 1000, IndexToLocFormat = -1 };
        }
        else
        {
            try
            {
                head = HeadTable.Read(data, offset);
            }
            catch (CorruptDataException e) when (!_options.Strict)
            {
                Repair("Font.BadTable", $"The head table is damaged ({e.Message}); 1000 units per em are assumed.", offset);
                head = new HeadTable { UnitsPerEm = 1000, IndexToLocFormat = -1 };
            }
        }

        if (head.UnitsPerEm is < 16 or > 16384)
        {
            Repair("Font.BadTable", $"The head table gives {head.UnitsPerEm} units per em; 1000 are assumed.", offset);
            head = new HeadTable
            {
                UnitsPerEm = 1000,
                XMin = head.XMin,
                YMin = head.YMin,
                XMax = head.XMax,
                YMax = head.YMax,
                MacStyle = head.MacStyle,
                IndexToLocFormat = head.IndexToLocFormat,
                Flags = head.Flags,
            };
        }

        return head;
    }

    private int LoadGlyphData(SharedTables? shared)
    {
        int declared = -1;
        ReadOnlySpan<byte> maxp = GetTableSpan(Tags.Maxp, out int maxpOffset);
        if (maxpOffset < 0)
        {
            Repair("Font.MissingTable", "The maxp table is missing; the glyph count comes from the glyph data.", FaceOffset);
        }
        else
        {
            try
            {
                _maxp = MaxpTable.Read(maxp, maxpOffset);
                declared = _maxp.NumGlyphs;
            }
            catch (CorruptDataException e) when (!_options.Strict)
            {
                Repair("Font.BadTable", $"The maxp table is damaged ({e.Message}); the glyph count comes from the glyph data.", maxpOffset);
            }
        }

        if (Outlines == FontOutlines.None)
        {
            if (declared <= 0)
            {
                throw FontErrors.Corrupt(FaceOffset, "The bitmap font has no glyphs.");
            }

            return declared;
        }

        if (Outlines == FontOutlines.Cff)
        {
            FontTag cffTag = IsCff2 ? Tags.Cff2 : Tags.Cff;
            TryGetTable(cffTag, out ReadOnlyMemory<byte> cffData);
            GetTableSpan(cffTag, out int cffOffset);
            if (shared is null)
            {
                _cff = CffFont.Read(cffData, cffOffset);
            }
            else if (!shared.Cff.TryGetValue((shared.Start + cffOffset, cffData.Length), out _cff))
            {
                _cff = shared.Cff[(shared.Start + cffOffset, cffData.Length)] = CffFont.Read(cffData, cffOffset);
                shared.ParsedBytes += cffData.Length;
            }

            int count = _cff.GlyphCount;
            if (declared >= 0 && declared != count)
            {
                Repair("Font.BadTable", $"maxp gives {declared} glyphs but the CFF data has {count}; {System.Math.Min(declared, count)} are used.", maxpOffset);
                count = System.Math.Min(declared, count);
            }

            if (count <= 0)
            {
                throw FontErrors.Corrupt(FaceOffset, "The font has no glyphs.");
            }

            return count;
        }

        TryGetTable(Tags.Glyf, out ReadOnlyMemory<byte> glyf);
        GetTableSpan(Tags.Glyf, out int glyfOffset);
        ReadOnlySpan<byte> loca = GetTableSpan(Tags.Loca, out int locaOffset);
        if (locaOffset < 0)
        {
            throw FontErrors.Corrupt(FaceOffset, "The font has a glyf table but no loca table, so no glyph can be found.");
        }

        bool longFormat = _head.IndexToLocFormat switch
        {
            0 => false,
            1 => true,
            _ => declared >= 0 ? loca.Length >= (declared + 1) * 4 : loca.Length / 2 - 1 > 0xFFFF,
        };
        int available = (longFormat ? loca.Length / 4 : loca.Length / 2) - 1;
        int glyphs = declared >= 0 ? declared : System.Math.Min(available, 0xFFFF);
        if (available < glyphs)
        {
            Repair("Font.BadTable", $"The loca table has entries for {System.Math.Max(0, available)} glyphs of {glyphs}; the rest are left out.", locaOffset);
            glyphs = System.Math.Max(0, available);
        }

        if (glyphs <= 0)
        {
            throw FontErrors.Corrupt(locaOffset, "The font has no glyphs.");
        }

        uint[]? offsets = null;
        if (shared is not null && !shared.Loca.TryGetValue((shared.Start + locaOffset, glyphs, longFormat), out offsets))
        {
            offsets = shared.Loca[(shared.Start + locaOffset, glyphs, longFormat)] = GlyfTable.ReadLoca(loca, glyphs, longFormat, locaOffset);
            shared.ParsedBytes += (glyphs + 1L) * (longFormat ? 4 : 2);
        }

        _glyf = new GlyfTable(glyf, offsets ?? GlyfTable.ReadLoca(loca, glyphs, longFormat, locaOffset), glyfOffset);
        return glyphs;
    }

    private static short Clamp16(double value) => (short)System.Math.Clamp(System.Math.Round(value), short.MinValue, short.MaxValue);

    internal static void CheckSize(long length, FontLoadOptions options)
    {
        long limit = options.EffectiveContext.Limits.MaxTotalBytes;
        if (length > limit)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limit, length);
        }
    }

    internal static byte[] ReadFile(string path, FontLoadOptions options)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        CheckSize(stream.Length, options);
        byte[] data = new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }

    internal static byte[] ReadStream(Stream stream, FontLoadOptions options)
    {
        long limit = options.EffectiveContext.Limits.MaxTotalBytes;
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > limit)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limit, buffer.Length);
            }
        }

        return buffer.ToArray();
    }

    /// <summary>The names and style, worked out once from name, OS/2, head and post (or the CFF Top DICT).</summary>
    private sealed record StyleAndNames(string Family, string Subfamily, string FullName, string PostScriptName, FontStyle Style)
    {
        // A Type 1 font names itself in its FontInfo dictionary; the weight is a word and the slant an angle.
        private static StyleAndNames Of(Type1Font font)
        {
            string family = font.FamilyName is { Length: > 0 } given ? given : font.FontName;
            string weight = (font.Weight ?? string.Empty).Replace(" ", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
            int value = weight.ToUpperInvariant() switch
            {
                "THIN" => 100,
                "EXTRALIGHT" or "ULTRALIGHT" => 200,
                "LIGHT" => 300,
                "MEDIUM" => 500,
                "DEMI" or "DEMIBOLD" or "SEMIBOLD" => 600,
                "BOLD" => 700,
                "EXTRABOLD" or "ULTRABOLD" => 800,
                "BLACK" or "HEAVY" => 900,
                _ => 400,
            };
            var style = new FontStyle(value, 5, font.ItalicAngle != 0 ? FontSlant.Italic : FontSlant.Upright);
            string subfamily = font.ItalicAngle != 0 ? (value >= 600 ? "Bold Italic" : "Italic") : (value >= 600 ? "Bold" : "Regular");
            string full = font.FullName is { Length: > 0 } name ? name : subfamily == "Regular" ? family : $"{family} {subfamily}";
            return new StyleAndNames(family, subfamily, full, font.FontName, style);
        }

        public static StyleAndNames Compute(Typeface face)
        {
            if (face._type1 is Type1Font type1)
            {
                return Of(type1);
            }

            NameTable name = face.Name;
            string? cffName = face._cff?.Name;
            string family = name.GetEnglish(16) ?? name.GetEnglish(1) ?? (face.IsBareCff ? StripSubsetTag(cffName) : null) ?? "Unknown";
            string subfamily = name.GetEnglish(17) ?? name.GetEnglish(2) ?? "Regular";
            string postScript = name.GetEnglish(6) ?? cffName ?? family.Replace(" ", string.Empty, StringComparison.Ordinal);
            string full = name.GetEnglish(4) ?? (subfamily == "Regular" ? family : $"{family} {subfamily}");

            FontStyle style = Matching.FaceIndexer.StyleOf(face.Os2Missing ? null : face.Os2, face._head.MacStyle);
            int named = face.NamedInstanceIndex();
            if (named >= 0)
            {
                // A named instance names the face, the default position's too.
                subfamily = face.NamedInstances[named].Name;
                full = subfamily == "Regular" ? family : $"{family} {subfamily}";
            }

            if (face._instance is not null)
            {
                // Another position keeps the default face's names but gets its own PostScript name.
                if (named < 0)
                {
                    subfamily = face.Root.SubfamilyName;
                    full = face.Root.FullName;
                }

                postScript = face.VariedPostScriptName(family, named);
                style = face.VariedStyle(style);
            }
            else if (named >= 0 && face.NamedInstances[named].PostScriptName is string own)
            {
                postScript = own;
            }

            return new StyleAndNames(family, subfamily, full, postScript, style);
        }

        // A PDF subset name such as ABCDEF+Garamond has a six-letter tag before the plus.
        private static string? StripSubsetTag(string? name)
        {
            if (name is { Length: > 7 } && name[6] == '+')
            {
                return name[7..];
            }

            return string.IsNullOrEmpty(name) ? null : name;
        }
    }
}

/// <summary>Holds a value that may be null, so a lazily computed null is published once.</summary>
internal sealed record Box<T>(T Value);
