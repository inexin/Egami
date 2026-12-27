using Egami.Fonts.Parsing;
using Egami.Fonts.Shaping;
using Egami.Fonts.Subsetting;
using Egami.Fonts.Unicode;

namespace Egami.Fonts;

/// <summary>What <see cref="FontSubsetter"/> writes.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="subset"/>
/// </example>
public enum SubsetFormat
{
    /// <summary>The input's own kind: TrueType for 'glyf' faces, OpenType CFF for CFF faces, bare CFF for a bare CFF face.</summary>
    Auto,

    /// <summary>A TrueType font (.ttf), as PDF embeds in FontFile2. Needs a face with TrueType outlines.</summary>
    TrueType,

    /// <summary>An OpenType font with a CFF table (.otf), as PDF embeds in FontFile3 with subtype OpenType. Needs CFF outlines.</summary>
    OpenTypeCff,

    /// <summary>A bare CID-keyed CFF stream with an identity charset (CID = new glyph id), as PDF embeds for CIDFontType0C. Needs CFF outlines.</summary>
    BareCff,
}

/// <summary>How <see cref="FontSubsetter.Subset(Typeface, IEnumerable{ushort}, SubsetOptions?)"/> writes a subset.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="subset"/>
/// </example>
public sealed record SubsetOptions
{
    /// <summary>Gets the default options: the input's format, dense renumbering, a character map, no extra tables, no name prefix.</summary>
    public static SubsetOptions Default { get; } = new();

    /// <summary>Gets the output format. Defaults to <see cref="SubsetFormat.Auto"/>.</summary>
    public SubsetFormat Format { get; init; }

    /// <summary>
    /// Gets whether glyphs keep their ids, with empty glyphs in the gaps, rather than being renumbered densely in ascending order.
    /// Defaults to false.
    /// </summary>
    public bool RetainGlyphIds { get; init; }

    /// <summary>Gets whether a character map for the kept glyphs is written (sfnt output only; PDF CIDFontType2 needs none). Defaults to true.</summary>
    public bool KeepCmap { get; init; } = true;

    /// <summary>Gets tables copied unchanged, such as 'GSUB'; the caller answers for glyph ids inside them.</summary>
    public IReadOnlyList<FontTag> KeepTables { get; init; } = [];

    /// <summary>Gets the prefix put before the PostScript and CFF font names, such as the six-letter PDF subset tag "ABCDEF+".</summary>
    public string? FontNamePrefix { get; init; }

    /// <summary>
    /// Gets the position a variable face's subset is written at, applied over the face's own position, or <see langword="null"/>
    /// (the default) for the face's position. Unless <see cref="KeepVariations"/> is set, a variable face's subset is a static
    /// font: glyf with gvar's deltas applied and rounded, hmtx from the varied metrics, OS/2 and post with MVAR's values, CFF2
    /// written as CFF with blends resolved, and the variation tables left out, so PDF viewers draw the position rather than the
    /// default instance. With <see cref="KeepVariations"/>, it pins the axes it names instead, and the others stay variable.
    /// </summary>
    public IReadOnlyList<FontVariation>? Variations { get; init; }

    /// <summary>
    /// Gets whether the subset can be shaped again as the full face would be: the kept glyphs gain every glyph GSUB can substitute
    /// for them (<see cref="OpenTypeLayout.GetClosure"/> with <see cref="LayoutFeatures"/>), the dotted circle (U+25CC) a syllabic
    /// script's shaper puts into a broken cluster (see <see cref="KeepDottedCircle"/>), and the larger variants and assembly parts
    /// MATH gives them; and GDEF, GSUB and GPOS are
    /// written cut down to the kept glyphs. They keep every script and language system, the features of
    /// <see cref="LayoutFeatures"/>, the lookups those features (and their contextual rules) name that still apply to a kept glyph,
    /// and in each lookup only the entries for kept glyphs, with glyph ids, classes and lookup indexes renumbered. Defaults to
    /// false, as a PDF needs only the glyphs drawn. Needs sfnt output.
    /// </summary>
    /// <remarks>
    /// <para>
    /// MATH is cut down to the kept glyphs and renumbered the same way, the legacy kern table keeps the format 0 pairs and the
    /// format 2 classes of kept glyphs (its other formats only with <see cref="RetainGlyphIds"/>), or goes when the subset's GPOS
    /// kerns every script instead, and vhea, vmtx and VORG keep the kept glyphs' vertical metrics. With
    /// <see cref="RetainGlyphIds"/> the tables are cut down without renumbering.
    /// </para>
    /// <para>
    /// A variable face's subset is static, so its layout is baked in at the position written: GPOS values and anchors, GDEF caret
    /// positions and MATH values take their rounded variation deltas, the feature variations that hold there replace their
    /// features, and vertical advances and origins are those of the position.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="subset-layout"/>
    /// </example>
    public bool LayoutClosure { get; init; }

    /// <summary>
    /// Gets the layout features a <see cref="LayoutClosure"/> subset keeps, or <see langword="null"/> (the default) for
    /// <see cref="OpenTypeLayout.DefaultClosureFeatures"/>. The glyph closure follows the same features. To keep more, such as
    /// stylistic sets or old-style figures, pass the default list with the extra tags.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="subset-layout-features"/>
    /// </example>
    public IReadOnlyList<FontTag>? LayoutFeatures { get; init; }

    /// <summary>
    /// Gets the characters the subset is for, as passed to <see cref="FontSubsetter.GlyphsFor"/>, or <see langword="null"/> (the
    /// default). When set, the character map holds only them and the characters the shaper draws in their place, as
    /// <see cref="FontSubsetter.GlyphsFor"/> finds them; otherwise it maps every character whose glyph the subset keeps, such as the
    /// presentation forms and ligature characters of glyphs that only a layout closure reached.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="subset-characters"/>
    /// </example>
    public IReadOnlyCollection<int>? Characters { get; init; }

    /// <summary>Gets whether every GSUB and GPOS lookup is written as an extension lookup, as when 16-bit offsets overflow (for tests).</summary>
    internal bool ExtensionLookups { get; init; }

    /// <summary>
    /// Gets whether hinting is left out, so the subset is smaller and renderers rasterize it unhinted. Defaults to false. For
    /// TrueType: the fpgm, prep and cvt tables and every glyph's instructions, with maxp's hinting limits set to none (gasp is
    /// kept). For CFF and CFF2: the charstrings' stems and hint masks and the Private DICTs' blue zones, stem widths and snaps,
    /// with the outlines unchanged.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="subset-unhinted"/>
    /// </example>
    public bool DropHinting { get; init; }

    /// <summary>
    /// Gets whether a <see cref="LayoutClosure"/> subset always keeps the face's dotted circle (U+25CC). Defaults to false: it is
    /// kept when <see cref="Characters"/> is unset or holds a character of a script whose shaper makes broken clusters (Indic,
    /// Khmer, Myanmar and the Universal Shaping Engine's scripts), where ordinary text can need it, and otherwise left out, as
    /// pyftsubset and hb-subset leave it out. Without it, a run that starts with a mark (Thai, or Latin with a combining mark)
    /// shapes as the bare mark, where the full face puts it on a dotted circle.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="subset-dotted-circle"/>
    /// </example>
    public bool KeepDottedCircle { get; init; }

    /// <summary>
    /// Gets whether a variable face's subset stays variable, with every axis of the full face that <see cref="Variations"/> does not
    /// pin: fvar, avar, STAT and (with the cvt) cvar as the face has them; for TrueType, gvar with each kept glyph's variation
    /// data; for CFF2, a CFF2 table with the kept charstrings, their blends and vsindex unchanged, the subroutines they call, the font dicts they use and the variation
    /// store; HVAR, VVAR and MVAR with their variation stores cut to the rows the kept glyphs use; and, with
    /// <see cref="LayoutClosure"/>, GDEF's variation store cut the same way, the GPOS and GDEF device tables that index it
    /// renumbered, and the feature variations kept. Defaults to false, so a variable face's subset is a static font at its
    /// position. The subset is written from the face's default position, whatever position the face passed in is at; a static
    /// face's subset is the same either way. Needs sfnt output.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With <see cref="Variations"/>, the axes it names are pinned at its values and the others stay variable, as a partial instance:
    /// the new default is the face at the pins, with outlines, advances and layout values rounded there as a static instance rounds
    /// them; gvar, cvar, HVAR, VVAR, MVAR, GDEF's variation store and CFF2's blends keep only the variation over the axes left,
    /// scaled at the pins; fvar loses the pinned axes and the named instances off the pins, avar and STAT lose the pinned axes, and
    /// the feature variations lose the records whose conditions fail at the pins, a record that always holds there replacing its
    /// features. A CFF2 subset's charstrings then call no subroutines. An axis pinned at its default goes too, its variation left
    /// out, and a value for an axis the face does not have changes nothing; pinning every axis gives the static instance, as without
    /// <see cref="KeepVariations"/>.
    /// A face whose avar version 2 table moves an axis left at the pins, or a pinned axis along those left, cannot be pinned.
    /// </para>
    /// <para>
    /// With <see cref="DropHinting"/>, a CFF2 subset's stems and hint masks come out of its charstrings byte by byte; where that
    /// cannot be done (a subroutine whose hints some calls would drop and others keep), the charstrings and Private DICTs keep their
    /// hints.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="subset-variable"/>
    /// </example>
    public bool KeepVariations { get; init; }

    /// <summary>Gets the axes a <see cref="KeepVariations"/> subset pins, which the subsetter sets from <see cref="Variations"/>.</summary>
    internal Subsetting.AxisPins? Pins { get; init; }
}

/// <summary>A font holding only some glyphs of another, from <see cref="FontSubsetter"/>.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="subset"/>
/// </example>
public sealed class FontSubset
{
    private readonly ushort[] _oldIds;
    private readonly Dictionary<ushort, ushort> _map;

    internal FontSubset(ReadOnlyMemory<byte> data, SubsetFormat format, ushort[] oldIds, Dictionary<ushort, ushort> map)
    {
        Data = data;
        Format = format;
        _oldIds = oldIds;
        _map = map;
    }

    /// <summary>Gets the subset's bytes: an sfnt, or a bare CFF stream.</summary>
    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>Gets the format written, never <see cref="SubsetFormat.Auto"/>.</summary>
    public SubsetFormat Format { get; }

    /// <summary>Gets each kept glyph's new id, by old id; glyphs pulled in by composites and seac accents are included.</summary>
    public IReadOnlyDictionary<ushort, ushort> GlyphMap => _map;

    /// <summary>Gets the old id of each new glyph id; gap glyphs of a <see cref="SubsetOptions.RetainGlyphIds"/> subset map to themselves.</summary>
    public IReadOnlyList<ushort> Glyphs => _oldIds;

    /// <summary>Loads the subset as a face.</summary>
    /// <returns>The face.</returns>
    public Typeface ToTypeface() => Format == SubsetFormat.BareCff ? Typeface.FromCff(Data) : Typeface.FromMemory(Data);
}

/// <summary>
/// Writes fonts that hold only the glyphs a document uses, as PDF embedding and SVG export want: TrueType, OpenType CFF or bare CFF,
/// with composite glyphs and seac accents closed over and unused CFF subroutines dropped.
/// </summary>
/// <remarks>
/// Glyph 0 (.notdef) is always kept. The subsetter reads <see cref="Typeface.Embedding"/> but never enforces it: the caller decides
/// whether a face may be subsetted and embedded.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="subset"/>
/// </example>
public static class FontSubsetter
{
    /// <summary>
    /// Gets the glyphs that draw characters as the shaper does: the glyph of each one the face maps; for one the face lacks, the
    /// glyphs of its canonical decomposition when the face draws every part (the shaper draws a missing "é" as "e" and a combining
    /// acute); and the glyph of each precomposed character the face maps whose decomposition the characters hold (the shaper
    /// composes "e" and a combining acute to "é"), with the Hangul syllables their jamo make, Bengali yya, and the Hebrew
    /// presentation forms of a face without GPOS mark positioning. The shaper's other stand-ins are added too: the decompositions that Indic,
    /// Khmer, Myanmar and Universal Shaping Engine scripts always make (split vowels, Thai and Lao sara am), mirrored brackets for
    /// right-to-left text, vertical forms when the face has no vert feature, the space for default-ignorable characters and for
    /// spaces the face lacks, U+2010 for a missing U+2011, the Arabic presentation forms when the face has no Arabic GSUB, and
    /// the glyphs cmap format 14 gives the variation sequences the characters can make. Characters the face cannot draw add
    /// nothing; .notdef is not included.
    /// </summary>
    /// <param name="face">The face.</param>
    /// <param name="codePoints">The characters, as Unicode code points; duplicates are fine.</param>
    /// <returns>The glyphs, in ascending order, ready for <see cref="Subset"/>.</returns>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="subset-text"/>
    /// </example>
    public static IReadOnlyList<ushort> GlyphsFor(Typeface face, IEnumerable<int> codePoints)
    {
        ArgumentNullException.ThrowIfNull(face);
        ArgumentNullException.ThrowIfNull(codePoints);
        HashSet<int> codes = CharactersFor(face, codePoints);
        var glyphs = new SortedSet<ushort>();
        foreach (int code in codes)
        {
            if (face.TryGetGlyph(code, out ushort glyph) && glyph != 0)
            {
                glyphs.Add(glyph);
            }
        }

        // The glyphs cmap format 14 gives a character followed by a variation selector the characters hold.
        if (face.Cmap.Variations is { } variations)
        {
            foreach (int selector in variations.Records.Select(r => r.Selector).Where(codes.Contains))
            {
                foreach (int code in codes)
                {
                    int glyph = face.Cmap.MapVariation(code, selector);
                    if (glyph > 0 && glyph < face.GlyphCount)
                    {
                        glyphs.Add((ushort)glyph);
                    }
                }
            }
        }

        return [.. glyphs];
    }

    /// <summary>Whether the shaper may insert a dotted circle for the characters: null, or a script with broken clusters.</summary>
    private static bool MayNeedDottedCircle(IReadOnlyCollection<int>? characters)
    {
        if (characters is null)
        {
            return true;
        }

        // An array is walked as a span, without an enumerator.
        foreach (int c in characters is int[] array ? array : [.. characters])
        {
            if (c == 0x25CC || ShaperSelector.MayInsertDottedCircle(UnicodeData.GetScript(c)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The characters <see cref="GlyphsFor"/> takes the glyphs of: the given ones with the shaper's stand-ins for them.</summary>
    internal static HashSet<int> CharactersFor(Typeface face, IEnumerable<int> codePoints)
    {
        var codes = new HashSet<int>();
        var pending = new Queue<int>(codePoints);
        while (pending.TryDequeue(out int code))
        {
            // Decompose to a fixed point where the shaper decomposes characters the face maps: U+0DDD to U+0DDC and U+0DCA, and
            // U+0DDC in turn.
            List<int> parts = [];
            if (codes.Add(code) && (!Maps(face, code) || AlwaysDecomposes(code)) && Decomposes(face, code, parts))
            {
                foreach (int part in parts)
                {
                    pending.Enqueue(part);
                }
            }
        }

        AddStandIns(face, codes);

        // Compose to a fixed point: a two-step composition such as U+0390 needs U+03CA, itself a composition.
        ReadOnlySpan<int> table = UnicodeTables.Compositions;
        bool shaped = MayShapeCompositions(codes, out bool points);
        bool forms = points && NeedsHebrewForms(face);
        bool grew = true;
        while (grew)
        {
            grew = false;
            for (int i = 0; i + 2 < table.Length; i += 3)
            {
                if (!codes.Contains(table[i + 2]) && codes.Contains(table[i]) && codes.Contains(table[i + 1]) && face.TryGetGlyph(table[i + 2], out ushort composed) && composed != 0)
                {
                    codes.Add(table[i + 2]);
                    grew = true;
                }
            }

            grew |= shaped && AddShaperCompositions(face, codes, forms);
        }

        if (shaped)
        {
            AddLooseJamo(face, codes);
        }

        return codes;
    }

    private const int HangulSBase = 0xAC00, HangulSCount = 11172, HangulTCount = 28, LBase = 0x1100, VBase = 0x1161, TBase = 0x11A7;
    private const int BengaliYa = 0x09AF, BengaliNukta = 0x09BC, BengaliYya = 0x09DF;

    private static bool IsLeadingJamo(int c) => c is >= LBase and < LBase + 19;

    private static bool IsVowelJamo(int c) => c is >= VBase and < VBase + 21;

    private static bool IsComposingTrailingJamo(int c) => c is > TBase and < TBase + HangulTCount;

    private static bool IsTrailingJamo(int c) => c is (>= 0x11A8 and <= 0x11FF) or (>= 0xD7CB and <= 0xD7FB);

    private static bool IsLvSyllable(int c) => c is >= HangulSBase and < HangulSBase + HangulSCount && (c - HangulSBase) % HangulTCount == 0;

    // Whether the codes hold Hebrew, Bengali ya or Hangul, the only ones AddShaperCompositions and AddLooseJamo act on.
    private static bool MayShapeCompositions(HashSet<int> codes, out bool points)
    {
        bool shaped = false;
        points = false;
        foreach (int c in codes)
        {
            shaped |= c is (>= 0x05B4 and <= 0x05F2) or BengaliYa or (>= LBase and <= 0x11FF) or (>= HangulSBase and <= 0xD7FF) or (>= 0xFB2A and <= 0xFB49);
            points |= c is >= 0x05B4 and <= 0x05C2;
        }

        return shaped;
    }

    // The compositions the shapers make that Unicode's composition table does not list: Hangul syllables from jamo (computed, not
    // listed), Bengali yya, and the Hebrew presentation forms of a face without mark positioning.
    private static bool AddShaperCompositions(Typeface face, HashSet<int> codes, bool hebrewForms)
    {
        List<int> added = [];
        void Add(int code)
        {
            if (code != 0 && !codes.Contains(code) && Maps(face, code))
            {
                added.Add(code);
            }
        }

        List<int> leading = [.. codes.Where(IsLeadingJamo)], vowels = [.. codes.Where(IsVowelJamo)];
        List<int> trailing = [.. codes.Where(IsComposingTrailingJamo)], syllables = [.. codes.Where(IsLvSyllable)];
        foreach (int l in leading)
        {
            foreach (int v in vowels)
            {
                int lv = HangulSBase + ((((l - LBase) * 21) + (v - VBase)) * HangulTCount);
                Add(lv);
                foreach (int t in trailing)
                {
                    Add(lv + t - TBase);
                }
            }
        }

        foreach (int lv in syllables)
        {
            foreach (int t in trailing)
            {
                Add(lv + t - TBase);
            }
        }

        if (codes.Contains(BengaliYa) && codes.Contains(BengaliNukta))
        {
            Add(BengaliYya);
        }

        if (hebrewForms)
        {
            foreach (int letter in codes.Where(c => c is (>= 0x05D0 and <= 0x05F2) or (>= 0xFB2A and <= 0xFB49)).ToArray())
            {
                foreach (int point in (ReadOnlySpan<int>)[0x05B4, 0x05B7, 0x05B8, 0x05B9, 0x05BC, 0x05BF, 0x05C1, 0x05C2])
                {
                    if (codes.Contains(point))
                    {
                        Add(HebrewShaper.PresentationForm(letter, point));
                    }
                }
            }
        }

        int before = codes.Count;
        codes.UnionWith(added);
        return codes.Count != before;
    }

    // The Hangul shaper draws a syllable with a trailing jamo after it that the two do not make one glyph of as loose jamo.
    private static void AddLooseJamo(Typeface face, HashSet<int> codes)
    {
        List<int> trailing = [.. codes.Where(IsTrailingJamo)];
        if (trailing.Count == 0)
        {
            return;
        }

        foreach (int lv in codes.Where(IsLvSyllable).ToArray())
        {
            if (trailing.Any(t => !IsComposingTrailingJamo(t) || !Maps(face, lv + t - TBase)))
            {
                int index = (lv - HangulSBase) / HangulTCount;
                int l = LBase + (index / 21), v = VBase + (index % 21);
                if (Maps(face, l) && Maps(face, v))
                {
                    codes.Add(l);
                    codes.Add(v);
                }
            }
        }
    }

    // As the Hebrew shaper, which composes presentation forms only where GPOS has no mark feature for Hebrew.
    private static bool NeedsHebrewForms(Typeface face)
    {
        OpenTypeLayout layout = face.Layout;
        FontTag hebrew = new("hebr"), mark = new("mark");
        return !layout.HasGpos || !layout.GetFeatures(hebrew).Contains(mark)
            || layout.GetLanguageSystems(hebrew).Any(language => !layout.GetFeatures(hebrew, language).Contains(mark));
    }

    // The scripts whose shapers decompose every character they can before shaping (no short circuit for mapped characters).
    private static bool AlwaysDecomposes(int code) =>
        ShaperSelector.Select(UnicodeData.GetScript(code), LayoutDirection.LeftToRight, 0).NormalizationPreference ==
        NormalizationMode.ComposedDiacriticsNoShortCircuit;

    // The characters the shaper draws in place of others: see GlyphsFor.
    private static void AddStandIns(Typeface face, HashSet<int> codes)
    {
        List<int> added = [];
        bool arabicFallback = false;
        bool verticalForms = !face.Layout.Features.Contains(new FontTag("vert"));
        foreach (int code in codes)
        {

            if (UnicodeData.IsDefaultIgnorable(code) ||
                (UnicodeProps.SpaceFallbackType(code) != UnicodeProps.NotSpace && !Maps(face, code)))
            {
                added.Add(0x0020);
            }

            if (code == 0x2011 && !Maps(face, code))
            {
                added.Add(0x2010);
            }

            if (UnicodeData.TryGetBidiMirroringGlyph(code, out int mirror))
            {
                added.Add(mirror);
            }

            if ((code & ~0x80) == 0x0E33)
            {
                // Thai and Lao sara am: nikhahit (niggahita) and sara aa.
                added.Add(code - 0x0E33 + 0x0E4D);
                added.Add(code - 1);
            }

            if (code is 0x17BE or 0x17BF or 0x17C0 or 0x17C4 or 0x17C5)
            {
                // Khmer split vowels: the shaper adds the pre-base part.
                added.Add(0x17C1);
            }

            arabicFallback |= code is >= ArabicTables.ShapingTableFirst and <= ArabicTables.ShapingTableLast;
        }

        codes.UnionWith(added);
        if (verticalForms)
        {
            // Of the mirrored brackets too: bottom-to-top text mirrors them.
            codes.UnionWith([.. codes.Select(OtShaper.VerticalCharFor)]);
        }

        if (arabicFallback && !HasArabicGsub(face))
        {
            AddArabicPresentationForms(codes);
        }
    }

    // As the Arabic shaper, which shapes with presentation forms only when the script it picks has none of the Arabic joining
    // features: the script 'arab', or the one the shaper falls back to.
    private static bool HasArabicGsub(Typeface face)
    {
        OpenTypeLayout layout = face.Layout;
        if (!layout.HasGsub)
        {
            return false;
        }

        foreach (FontTag script in s_arabicScripts)
        {
            if (layout.Scripts.Contains(script))
            {
                IReadOnlyList<FontTag> features = layout.GetFeatures(script);
                return s_joiningFeatures.Any(features.Contains);
            }
        }

        return false;
    }

    private static readonly FontTag[] s_arabicScripts = [new("arab"), new("DFLT"), new("dflt"), new("latn")];

    private static readonly FontTag[] s_joiningFeatures = [new("isol"), new("fina"), new("medi"), new("init")];

    // As the Arabic shaper's fallback shaping: each character's presentation forms, and the ligatures of forms the text holds.
    private static void AddArabicPresentationForms(HashSet<int> codes)
    {
        ReadOnlySpan<ushort> table = ArabicTables.ShapingTable;
        foreach (int code in codes.ToArray())
        {
            if (code is >= ArabicTables.ShapingTableFirst and <= ArabicTables.ShapingTableLast)
            {
                foreach (ushort form in table.Slice((code - ArabicTables.ShapingTableFirst) * 4, 4))
                {
                    if (form != 0)
                    {
                        codes.Add(form);
                    }
                }
            }
        }

        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (var ligatures in (ReadOnlySpan<(ushort First, (ushort[] Components, ushort Ligature)[] Ligatures)[]>)[ArabicTables.Ligatures, ArabicTables.Ligatures3, ArabicTables.MarkLigatures])
            {
                foreach ((ushort first, (ushort[] Components, ushort Ligature)[] list) in ligatures)
                {
                    if (!codes.Contains(first))
                    {
                        continue;
                    }

                    foreach ((ushort[] components, ushort ligature) in list)
                    {
                        if (!codes.Contains(ligature) && components.All(c => codes.Contains(c)))
                        {
                            codes.Add(ligature);
                            grew = true;
                        }
                    }
                }
            }
        }
    }

    private static bool Maps(Typeface face, int code) => face.TryGetGlyph(code, out ushort glyph) && glyph != 0;

    // As the shaper decomposes: only when the mark maps and the base maps or decomposes in turn, else the character stays .notdef.
    private static bool Decomposes(Typeface face, int code, List<int> parts)
    {
        if (!NormalizeContext.DecomposeUnicode(code, out int a, out int b) || (b != 0 && !Maps(face, b)))
        {
            return false;
        }

        if (!Maps(face, a) && !Decomposes(face, a, parts))
        {
            return false;
        }

        parts.Add(a);
        if (b != 0)
        {
            parts.Add(b);
        }

        return true;
    }

    /// <summary>Writes a subset of a face.</summary>
    /// <param name="face">The face.</param>
    /// <param name="glyphs">The glyphs to keep; duplicates are fine.</param>
    /// <param name="options">How to write it, or <see langword="null"/> for <see cref="SubsetOptions.Default"/>.</param>
    /// <returns>The subset with its glyph map.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A glyph id is past the face's glyph count.</exception>
    /// <exception cref="ArgumentException">
    /// The format needs outlines of the other kind, such as CFF output from a TrueType face; <see cref="SubsetOptions.LayoutClosure"/>
    /// is set with bare CFF output; or <see cref="SubsetOptions.KeepVariations"/> is set with bare CFF output and leaves an axis variable.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// <see cref="SubsetOptions.KeepVariations"/> pins some axes of a face whose avar version 2 table moves an axis left at the pins,
    /// or a pinned axis along the axes left. Or static CFF output from a CFF2 face would need more than 256 font dicts: the kept
    /// glyphs use more than that many that differ.
    /// </exception>
    /// <exception cref="CorruptDataException">
    /// A kept glyph's data cannot be read; or, with <see cref="SubsetOptions.LayoutClosure"/>, a GDEF, GSUB or GPOS table is damaged.
    /// </exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Text.cs" region="subset"/>
    /// </example>
    public static FontSubset Subset(Typeface face, IEnumerable<ushort> glyphs, SubsetOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(face);
        ArgumentNullException.ThrowIfNull(glyphs);
        options ??= SubsetOptions.Default;
        if (options.KeepVariations && face.IsVariable)
        {
            face = face.Root;
            if (Subsetting.AxisPins.For(face, options.Variations) is { } pins)
            {
                // Every axis pinned is a static instance at the pins; otherwise the axes left stay variable.
                (face, options) = pins.Remaining == 0 ? (pins.Base, options with { KeepVariations = false }) : (face, options with { Pins = pins });
            }
        }
        else if (options.Variations is { } variations && face.IsVariable)
        {
            face = face.WithVariations([.. variations]);
        }

        if (face.Outlines == FontOutlines.None)
        {
            throw new ArgumentException("A face without outlines (bitmap-only, or without glyph data) has none to subset.", nameof(face));
        }

        SubsetFormat format = options.Format;
        if (format == SubsetFormat.Auto)
        {
            format = face.Outlines == FontOutlines.TrueType ? SubsetFormat.TrueType : face.IsBareCff ? SubsetFormat.BareCff : SubsetFormat.OpenTypeCff;
        }

        if ((format == SubsetFormat.TrueType) != (face.Outlines == FontOutlines.TrueType))
        {
            throw new ArgumentException($"{format} output needs {(format == SubsetFormat.TrueType ? "TrueType" : "CFF")} outlines; the face has {face.Outlines}.", nameof(options));
        }

        if (face.IsBareCff && format == SubsetFormat.OpenTypeCff)
        {
            throw new ArgumentException("A bare CFF face has no sfnt tables to write OpenType output from; use BareCff.", nameof(options));
        }

        if (options.KeepVariations && face.IsVariable && format == SubsetFormat.BareCff)
        {
            throw new ArgumentException("KeepVariations needs sfnt output to hold the variation tables; bare CFF has none.", nameof(options));
        }

        if (options.LayoutClosure && format == SubsetFormat.BareCff)
        {
            throw new ArgumentException("LayoutClosure needs sfnt output to hold the layout tables; bare CFF has none.", nameof(options));
        }

        var wanted = new SortedSet<ushort> { 0 };
        foreach (ushort glyph in glyphs)
        {
            if (glyph >= face.GlyphCount)
            {
                throw new ArgumentOutOfRangeException(nameof(glyphs), glyph, $"The face has {face.GlyphCount} glyphs.");
            }

            wanted.Add(glyph);
        }

        if (options.LayoutClosure)
        {
            // The shaper puts a dotted circle before a mark that starts a run and into a syllabic script's broken cluster, so the
            // subset keeps it to shape as the face does, unless the characters it is cut for can make neither.
            if (face.TryGetGlyph(0x25CC, out ushort dottedCircle) && (options.KeepDottedCircle || MayNeedDottedCircle(options.Characters)))
            {
                wanted.Add(dottedCircle);
            }

            IReadOnlyList<FontTag> features = options.LayoutFeatures ?? OpenTypeLayout.DefaultClosureFeatures;
            wanted.UnionWith(face.Layout.GetClosure(wanted, features));
            if (face.Math is { } math && AddMathGlyphs(math, wanted, face.GlyphCount))
            {
                wanted.UnionWith(face.Layout.GetClosure(wanted, features));
            }
        }

        return format == SubsetFormat.TrueType
            ? TrueTypeSubsetter.Subset(face, wanted, options)
            : CffSubsetter.Subset(face, wanted, options, format);
    }

    /// <summary>Adds the larger variants and assembly parts MATH gives the kept glyphs; true when any were added.</summary>
    private static bool AddMathGlyphs(TypefaceMath math, SortedSet<ushort> wanted, int glyphCount)
    {
        var added = new HashSet<ushort>();

        // Glyphs share constructions, which are read once; distinct ones can still overlap, so what is read is counted.
        var read = new HashSet<int>();
        long bytes = 0;
        foreach (ushort glyph in wanted)
        {
            foreach (MathDirection direction in (ReadOnlySpan<MathDirection>)[MathDirection.Vertical, MathDirection.Horizontal])
            {
                int construction = math.ConstructionOffset(glyph, direction);
                if (construction == 0 || !read.Add(construction))
                {
                    continue;
                }

                IReadOnlyList<MathGlyphVariant> variants = math.GetVariants(glyph, direction);
                bytes += 4L * variants.Count;
                foreach (MathGlyphVariant variant in variants)
                {
                    added.Add(variant.Glyph);
                }

                if (math.GetAssembly(glyph, direction) is { } assembly)
                {
                    bytes += 10L * assembly.Parts.Count;
                    foreach (MathGlyphPart part in assembly.Parts)
                    {
                        added.Add(part.Glyph);
                    }
                }

                if (bytes > Math.Max(1 << 20, 16L * math.Length))
                {
                    throw FontErrors.Corrupt(0, "The MATH table's structures overlap.");
                }
            }
        }

        int before = wanted.Count;
        wanted.UnionWith(added.Where(g => g < glyphCount));
        return wanted.Count > before;
    }

    /// <summary>Gives the kept glyphs their new ids: dense in ascending old order, or the old ids with gaps.</summary>
    internal static (ushort[] OldIds, Dictionary<ushort, ushort> Map) Number(SortedSet<ushort> kept, bool retain)
    {
        var map = new Dictionary<ushort, ushort>(kept.Count);
        if (retain)
        {
            int count = kept.Max + 1;
            var old = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                old[i] = (ushort)i;
            }

            foreach (ushort g in kept)
            {
                map[g] = g;
            }

            return (old, map);
        }

        ushort[] ids = [.. kept];
        for (int i = 0; i < ids.Length; i++)
        {
            map[ids[i]] = (ushort)i;
        }

        return (ids, map);
    }
}
