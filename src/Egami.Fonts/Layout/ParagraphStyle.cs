using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;

namespace Egami.Fonts.Layout;

/// <summary>
/// How a paragraph is laid out: its default text style, direction, alignment, line breaking, line filling, hyphens, ellipsis
/// and line limits, line box rules, tabs and writing mode. The defaults follow CSS: start-aligned, greedy filling, normal line
/// height, tab stops every 8 spaces, horizontal lines.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="rich-text"/>
/// </example>
public sealed record class ParagraphStyle
{
    private readonly float _tabSize = 8;
    private readonly int? _maxLines;
    private readonly float? _maxHeight;
    private readonly float? _lineHeightStep;
    private readonly float? _characterStep;
    private readonly float _punctuationShrink;
    private readonly float _autospaceSize = 0.125f;
    private readonly float _spaceShrink;
    private readonly TextIndent _textIndent;
    private readonly RubyOptions _ruby = RubyOptions.Default;

    /// <summary>Gets the default paragraph style.</summary>
    public static ParagraphStyle Default { get; } = new();

    /// <summary>Gets the text style spans inherit unset fields from; its <see cref="TextStyle.FontFamilies"/> must be set when a
    /// span's are not.</summary>
    public TextStyle DefaultStyle { get; init; } = new();

    /// <summary>Gets the paragraph direction; <see cref="TextDirection.Auto"/> takes each paragraph's from its first strong
    /// character (UAX #9 rules P2 and P3).</summary>
    public TextDirection Direction { get; init; }

    /// <summary>Gets how lines align in the layout width.</summary>
    public TextAlign Align { get; init; }

    /// <summary>Gets how the last line, and lines before a hard break, align (see <see cref="JustifyLineBreaks"/> for the
    /// lines before a hard break of a justified paragraph).</summary>
    public TextAlignLast AlignLast { get; init; }

    /// <summary>Gets how justified lines stretch. On a line with tabs, only the opportunities after its last tab stretch (or
    /// shrink), so text after each tab stays on its tab stop.</summary>
    public TextJustify Justify { get; init; }

    /// <summary>Gets how far <see cref="TextJustify.Kashida"/> lengthens words before word spaces take the rest.</summary>
    public KashidaLevel Kashida { get; init; } = KashidaLevel.Medium;

    /// <summary>
    /// Gets the indent at the start edge of the paragraph's lines (CSS <c>text-indent</c>), <see cref="TextIndent.None"/> by
    /// default: of the first line, or with <see cref="TextIndent.Hanging"/> of every other line. The start edge is the left in
    /// left-to-right paragraphs, the right in right-to-left ones and the top in vertical lines. An indented line has the width
    /// less <see cref="TextIndent.Size"/> to fill, and lines align, justify and take their ellipsis in that room. Tab stops
    /// stay measured from the box's start edge. <see cref="TextLine.Left"/> includes the indent, <see cref="TextLine.Width"/>
    /// does not. Without wrapping the box is as wide as the widest indent and line together, and
    /// <see cref="TextLayout.MinIntrinsicWidth"/> and <see cref="TextLayout.MaxIntrinsicWidth"/> count the indent too.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The size is not finite.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="text-indent"/>
    /// </example>
    public TextIndent TextIndent
    {
        get => _textIndent;
        init => _textIndent = float.IsFinite(value.Size) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A finite size.");
    }

    /// <summary>
    /// Gets how far word spaces on justified lines may shrink to fit more on a line, as a share of their width: from 0 (the
    /// default, never) to 1. A line that overflows the width still fits when its word spaces (U+0020 and the other word
    /// separators, but not the no-break space U+00A0) need to shrink by no more than this share in all, and each by no more
    /// than half of what it would stretch had the line ended at the break before, as Word fills justified lines; the next word
    /// is kept whole by shrinking before automatic hyphenation is tried. Such lines are drawn with their word spaces shrunk
    /// evenly; glyphs and letter spacing keep their widths. It applies to lines <see cref="Align"/> or <see cref="AlignLast"/>
    /// justifies and, in a justified paragraph, also to the last line and lines before a hard break, which shrink to fit but
    /// never stretch (unless <see cref="JustifyLineBreaks"/> justifies the latter). Only word spaces after a line's last tab
    /// shrink. <see cref="LineFill.Optimal"/> uses it as its shrink limit (see
    /// <see cref="OptimalLineOptions.ShrinkSpaces"/>). Nothing shrinks when <see cref="Justify"/> is
    /// <see cref="TextJustify.None"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 0, more than 1 or not a number.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="space-shrink"/>
    /// </example>
    public float SpaceShrink
    {
        get => _spaceShrink;
        init => _spaceShrink = value is >= 0 and <= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "From 0 to 1.");
    }

    /// <summary>
    /// Gets whether, in a justified paragraph, a line that ends in a hard break other than U+2029 PARAGRAPH SEPARATOR (LF, CR,
    /// CRLF, VT, FF, NEL or U+2028) is justified like a wrapped line, as Word justifies the line before a manual line break
    /// (Shift+Enter) unless a document sets <c>doNotExpandShiftReturn</c>. Off by default, as CSS lays such lines out like the
    /// last line. When on, and <see cref="Align"/> justifies and <see cref="Justify"/> is not <see cref="TextJustify.None"/>,
    /// such lines stretch to the width (or, with <see cref="SpaceShrink"/>, shrink and stretch as any justified line), and
    /// <see cref="LineFill.Optimal"/> weighs their stretch as it weighs other lines'; a line without justification
    /// opportunities stays at the start, and <see cref="TextLine.HardBreak"/> is still true. The paragraph's last line, and lines
    /// before U+2029, keep <see cref="AlignLast"/>; a hard break at the very end of the text adds no empty line, so the line
    /// before it is the last line.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="justify-line-breaks"/>
    /// </example>
    public bool JustifyLineBreaks { get; init; }

    /// <summary>
    /// Gets whether the no-break space U+00A0 stretches on justified lines, as CSS makes it a word separator: true, the default.
    /// False keeps it at its width, as Word does, so text joined by it stays as set; it then takes no stretch on any justified
    /// line and counts for none in <see cref="LineFill.Optimal"/>. <see cref="SpaceShrink"/> never shrinks it either way.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="justify-line-breaks"/>
    /// </example>
    public bool StretchNoBreakSpaces { get; init; } = true;

    /// <summary>Gets where lines may break.</summary>
    public LineBreakOptions LineBreaking { get; init; }

    /// <summary>
    /// Gets the abbreviations that do not end a sentence for <see cref="TextLayout.GetSentenceBoundary"/> and the sentence caret
    /// moves, such as <see cref="SentenceAbbreviations.ForLanguage"/> gives: null, the default, for Unicode's default sentence
    /// rules alone. Sentences do not change how text lays out.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="sentence-carets"/>
    /// </example>
    public SentenceAbbreviations? SentenceAbbreviations { get; init; }

    /// <summary>Gets how lines are filled.</summary>
    public LineFill LineFill { get; init; }

    /// <summary>Gets the penalties and tolerances <see cref="LineFill.Optimal"/> weighs, or null for the defaults.</summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="optimal-lines"/>
    /// </example>
    public OptimalLineOptions? OptimalLines { get; init; }

    /// <summary>Gets the text drawn where a line ends at a soft hyphen or an automatic hyphenation point: U+2010 (U+002D when the
    /// font has none), a custom string, or null for none.</summary>
    public string? Hyphen { get; init; } = "\u2010";

    /// <summary>Gets whether words break with hyphens at line ends: only at soft hyphens (the default), never, or also where
    /// <see cref="Hyphenation"/>'s dictionaries allow.</summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="auto-hyphens"/>
    /// </example>
    public Hyphens Hyphens { get; init; }

    /// <summary>Gets the dictionaries and limits <see cref="Hyphens.Auto"/> uses; without them it hyphenates only at soft
    /// hyphens. Greedy filling looks up only the word that crosses a line's end, optimal filling every word; balanced filling
    /// breaks only where the text allows.</summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="auto-hyphens"/>
    /// </example>
    public HyphenationOptions? Hyphenation { get; init; }

    /// <summary>Gets the text that ends the last line when <see cref="MaxLines"/> or <see cref="MaxHeight"/> cuts text: U+2026,
    /// a custom string, or null to cut without one.</summary>
    public string? Ellipsis { get; init; } = "\u2026";

    /// <summary>Gets where the ellipsis cuts the last kept line: at its end (the default), at its start, in its middle, or before a
    /// path's file name. Only the last kept line is cut; with any position but <see cref="EllipsisPosition.End"/>, it shows the
    /// end of the text (back to the last hard break at most) and fills the width from both ends.</summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="ellipsis-position"/>
    /// </example>
    public EllipsisPosition EllipsisPosition { get; init; }

    /// <summary>Gets the most lines laid out, or null for no limit.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int? MaxLines
    {
        get => _maxLines;
        init => _maxLines = value is null or >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "At least one line.");
    }

    /// <summary>Gets the height the lines must fit in, in canvas units, or null for no limit.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not a number.</exception>
    public float? MaxHeight
    {
        get => _maxHeight;
        init => _maxHeight = value is null || value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A height is 0 or more.");
    }

    /// <summary>Gets the minimum (or, with <see cref="Strut.Force"/>, exact) line box every line has.</summary>
    public Strut? Strut { get; init; }

    /// <summary>
    /// Gets the unit every line box's height is rounded up to a whole multiple of, in canvas units, or null to leave heights
    /// as they are (the idea of CSS Rhythmic Sizing's <c>line-height-step</c>, and of a word processor's line grid). The
    /// extra space goes half above and half below the line's content, so text sits centred in its rows. It applies after
    /// <see cref="Strut"/>, forced or not, and before <see cref="MaxHeight"/> and <see cref="TrimEdges"/> (a trimmed
    /// edge is trimmed from the stepped line). In vertical writing it rounds the line's block size, the column's width.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is 0, negative or not finite.</exception>
    public float? LineHeightStep
    {
        get => _lineHeightStep;
        init => _lineHeightStep = value is null || (float.IsFinite(value.Value) && value > 0) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A step is more than 0.");
    }

    /// <summary>
    /// Gets whether a stop or comma at a line's end may hang past it (CSS <c>hanging-punctuation</c>):
    /// <see cref="HangingPunctuation.None"/>, the default, keeps it inside the line. A hanging mark is left out of the line's
    /// width when the line is aligned or justified.
    /// </summary>
    public HangingPunctuation HangingPunctuation { get; init; }

    /// <summary>
    /// Gets the characters that hang under <see cref="HangingPunctuation"/>, or null, the default, for the stops and commas CSS
    /// Text 3 lists: U+002C, U+002E, U+060C, U+06D4, U+3001, U+3002, U+FF0C, U+FF0E, U+FE50, U+FE51, U+FE52, U+FF61 and U+FF64.
    /// </summary>
    public string? HangingCharacters { get; init; }

    /// <summary>
    /// Gets where fullwidth opening and closing punctuation loses the blank half of its glyph (CSS Text 4
    /// <c>text-spacing-trim</c>). The default, <see cref="TextSpacingTrim.SpaceAll"/>, trims nothing. Only punctuation whose
    /// glyph is at least 0.9 em wide is trimmed.
    /// </summary>
    public TextSpacingTrim SpacingTrim { get; init; }

    /// <summary>
    /// Gets where space goes between ideographs (Han and kana) and Latin letters or digits (CSS Text 4 <c>text-autospace</c>).
    /// The default, <see cref="TextAutospace.None"/>, adds none. The space is <see cref="AutospaceSize"/> em of the larger of the
    /// two characters; a line that ends between them drops it.
    /// </summary>
    public TextAutospace Autospace { get; init; }

    /// <summary>
    /// Gets the space <see cref="Autospace"/> adds, in em; the default is CSS's 0.125 (an eighth of an em), word processors use
    /// 0.25.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not finite.</exception>
    public float AutospaceSize
    {
        get => _autospaceSize;
        init => _autospaceSize = float.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A size is 0 or more.");
    }

    /// <summary>
    /// Gets the unit every East Asian character's width is rounded up to a whole multiple of, in canvas units, or null to leave
    /// widths as they are (a word processor's character grid, the inline counterpart of <see cref="LineHeightStep"/>). Each
    /// wide, fullwidth or halfwidth character takes whole steps, and each run of other characters between them takes whole
    /// steps as a whole; the extra space goes half before and half after, so text sits centred in its cells.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is 0, negative or not finite.</exception>
    public float? CharacterStep
    {
        get => _characterStep;
        init => _characterStep = value is null || (float.IsFinite(value.Value) && value > 0) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A step is more than 0.");
    }

    /// <summary>
    /// Gets the share of each fullwidth punctuation mark's advance that may be taken from its blank side so a justified line
    /// fits more text, from 0 to 0.5; 0, the default, takes none (JLREQ's reduction of punctuation spacing, which word
    /// processors call punctuation compression). The marks are CSS Text 4's fullwidth opening and closing punctuation and the
    /// middle dots: an opening mark gives up space before it, a closing mark after it and a middle dot half of each. A line too
    /// wide for its width still fits when its punctuation, together with any word spaces <see cref="SpaceShrink"/> lets shrink,
    /// can give up the overflow, and is drawn with each mark cut by the same part of what it can give. It applies to the lines
    /// <see cref="SpaceShrink"/> would shrink, except with <see cref="LineFill.Optimal"/>; an opening mark that starts a line
    /// and a mark that hangs or is trimmed at a line's end keep their widths, and space <see cref="SpacingTrim"/> already took
    /// counts against what a mark can give.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 0, more than 0.5 or not a number.</exception>
    public float PunctuationShrink
    {
        get => _punctuationShrink;
        init => _punctuationShrink = value is >= 0 and <= 0.5f ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "From 0 to 0.5.");
    }

    /// <summary>
    /// Gets the marks <see cref="PunctuationShrink"/> compresses, or null (the default) for all of them: Word, for one, compresses
    /// only the ideographic and fullwidth commas and full stops. A mark in the set must still be fullwidth punctuation or a
    /// middle dot, and gives up space on the side it would anyway.
    /// </summary>
    public string? PunctuationShrinkCharacters { get; init; }

    /// <summary>Gets whether the first line's space above its ascent and the last line's below its descent are dropped
    /// (CSS <c>text-box-trim</c>).</summary>
    public bool TrimEdges { get; init; }

    /// <summary>Gets the distance between default tab stops, in spaces of the default font.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative or not finite.</exception>
    public float TabSize
    {
        get => _tabSize;
        init => _tabSize = float.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "A tab size is 0 or more.");
    }

    /// <summary>Gets explicit tab stops; past the last one, tabs fall back to <see cref="TabSize"/>.</summary>
    public IReadOnlyList<TabStop>? TabStops { get; init; }

    /// <summary>Gets whether lines run horizontally or vertically.</summary>
    public WritingMode WritingMode { get; init; }

    /// <summary>Gets how characters stand in vertical lines.</summary>
    public TextOrientation TextOrientation { get; init; }

    /// <summary>Gets the families and resolver tried after a style's own families.</summary>
    public FontFallback Fallback { get; init; } = FontFallback.None;

    /// <summary>Gets how the rich text's <see cref="RichText.Ruby"/> annotations lay out.</summary>
    /// <exception cref="ArgumentNullException">The value is null.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="ruby"/>
    /// </example>
    public RubyOptions Ruby
    {
        get => _ruby;
        init => _ruby = value ?? throw new ArgumentNullException(nameof(value));
    }
}

/// <summary>The indent at the start edge of a paragraph's lines (CSS <c>text-indent</c>), for
/// <see cref="ParagraphStyle.TextIndent"/>.</summary>
/// <param name="Size">The indent in canvas units; a negative size moves the line out past the start edge. Resolve percentages
/// and ems yourself.</param>
/// <param name="Hanging">Whether the indent goes on every line but the first lines, for hanging indents (CSS
/// <c>hanging</c>).</param>
/// <param name="EachLine">Whether a line after a hard break counts as a first line too (CSS <c>each-line</c>); without it only
/// the paragraph's first line does.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="text-indent"/>
/// </example>
public readonly record struct TextIndent(float Size, bool Hanging = false, bool EachLine = false)
{
    /// <summary>Gets no indent.</summary>
    public static TextIndent None => default;
}

/// <summary>How lines align in their width (CSS <c>text-align</c>).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="rich-text"/>
/// </example>
public enum TextAlign
{
    /// <summary>At the start: left in left-to-right paragraphs, right in right-to-left ones.</summary>
    Start = 0,

    /// <summary>At the end.</summary>
    End = 1,

    /// <summary>At the left.</summary>
    Left = 2,

    /// <summary>At the right.</summary>
    Right = 3,

    /// <summary>Centred.</summary>
    Center = 4,

    /// <summary>Stretched to the full width, except the last line and lines before a hard break.</summary>
    Justify = 5,
}

/// <summary>How the last line, and lines before a hard break, align (CSS <c>text-align-last</c>).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="rich-text"/>
/// </example>
public enum TextAlignLast
{
    /// <summary>As <see cref="TextAlign"/>, except that justified paragraphs end at the start.</summary>
    Auto = 0,

    /// <summary>At the start.</summary>
    Start = 1,

    /// <summary>At the end.</summary>
    End = 2,

    /// <summary>At the left.</summary>
    Left = 3,

    /// <summary>At the right.</summary>
    Right = 4,

    /// <summary>Centred.</summary>
    Center = 5,

    /// <summary>Stretched to the full width.</summary>
    Justify = 6,
}

/// <summary>How justified lines stretch (CSS <c>text-justify</c>).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="rich-text"/>
/// </example>
public enum TextJustify
{
    /// <summary>Word separators in scripts that use spaces; between characters in Chinese, Japanese and scripts without spaces.</summary>
    Auto = 0,

    /// <summary>Word separators only.</summary>
    InterWord = 1,

    /// <summary>Between every two grapheme clusters, except inside cursive scripts.</summary>
    InterCharacter = 2,

    /// <summary>No stretching; justified lines align at the start.</summary>
    None = 3,

    /// <summary>Tatweels (kashida) lengthen words in Arabic and the other scripts that join with U+0640, as Word's kashida
    /// justification does, up to <see cref="ParagraphStyle.Kashida"/>; word separators take the rest, and the only stretch in other
    /// scripts.</summary>
    Kashida = 4,
}

/// <summary>How far <see cref="TextJustify.Kashida"/> lengthens a word, as Word's three kashida justifications.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="kashida"/>
/// </example>
public enum KashidaLevel
{
    /// <summary>Up to one tatweel per word (Word's <c>lowKashida</c>).</summary>
    Low = 0,

    /// <summary>Up to two tatweels per word (Word's <c>mediumKashida</c>).</summary>
    Medium = 1,

    /// <summary>Up to four tatweels per word (Word's <c>highKashida</c>).</summary>
    High = 2,
}

/// <summary>Whether punctuation may hang past a line's end (CSS <c>hanging-punctuation</c>).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="east-asian-spacing"/>
/// </example>
public enum HangingPunctuation
{
    /// <summary>No punctuation hangs.</summary>
    None = 0,

    /// <summary>A stop or comma at the line's end hangs when the line does not fit without it (<c>allow-end</c>).</summary>
    AllowEnd = 1,

    /// <summary>A stop or comma at the line's end always hangs (<c>force-end</c>).</summary>
    ForceEnd = 2,
}

/// <summary>
/// Where fullwidth punctuation is set half-width (CSS Text 4 <c>text-spacing-trim</c>). Opening punctuation loses the blank
/// before its mark and closing punctuation the blank after it.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="east-asian-spacing"/>
/// </example>
[Flags]
public enum TextSpacingTrim
{
    /// <summary>Every mark keeps its full width (<c>space-all</c>).</summary>
    SpaceAll = 0,

    /// <summary>Opening punctuation at a line's start is trimmed (<c>trim-start</c>).</summary>
    TrimStart = 1,

    /// <summary>Opening punctuation at a line's start is trimmed, except on the paragraph's first line (<c>space-first</c>).</summary>
    SpaceFirst = 2,

    /// <summary>Punctuation next to more punctuation is trimmed as CSS collapses it: an opening mark after an opening mark,
    /// middle dot, ideographic space or closing mark, and a closing mark before a closing mark, middle dot or ideographic space
    /// (<c>trim-adjacent</c>). An opening mark trimmed against the line before gets its half back where it starts a line, except
    /// on a <see cref="ParagraphStyle.CharacterStep"/> grid, where it keeps the trim and so its cells.</summary>
    TrimAdjacent = 4,

    /// <summary>Closing punctuation at a line's end is trimmed (<c>trim-end</c>).</summary>
    TrimEnd = 8,

    /// <summary>Closing punctuation at a line's end is trimmed when the line does not fit otherwise (<c>allow-end</c>).</summary>
    AllowEnd = 16,

    /// <summary>Every fullwidth opening and closing mark is trimmed, wherever it is (<c>trim-all</c>).</summary>
    TrimAll = 32,

    /// <summary>CSS's initial value, <c>normal</c>: <see cref="TrimAdjacent"/> and <see cref="AllowEnd"/>.</summary>
    Normal = TrimAdjacent | AllowEnd,

    /// <summary>Trims at both ends of each line (<c>trim-both</c>): <see cref="TrimStart"/> and <see cref="TrimEnd"/>.</summary>
    TrimBoth = TrimStart | TrimEnd,
}

/// <summary>Where space goes between ideographs and other scripts (CSS Text 4 <c>text-autospace</c>).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="east-asian-spacing"/>
/// </example>
[Flags]
public enum TextAutospace
{
    /// <summary>No space is added (<c>no-autospace</c>).</summary>
    None = 0,

    /// <summary>Between ideographs and letters of other scripts that are not wide (<c>ideograph-alpha</c>).</summary>
    IdeographAlpha = 1,

    /// <summary>Between ideographs and decimal digits that are not fullwidth (<c>ideograph-numeric</c>).</summary>
    IdeographNumeric = 2,

    /// <summary>CSS's <c>normal</c>: <see cref="IdeographAlpha"/> and <see cref="IdeographNumeric"/>.</summary>
    Normal = IdeographAlpha | IdeographNumeric,
}

/// <summary>Where <see cref="ParagraphStyle.Ellipsis"/> cuts the last line kept by <see cref="ParagraphStyle.MaxLines"/> or
/// <see cref="ParagraphStyle.MaxHeight"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="ellipsis-position"/>
/// </example>
public enum EllipsisPosition
{
    /// <summary>The line keeps its start and ends with the ellipsis, as CSS <c>text-overflow: ellipsis</c> and Windows
    /// <c>DT_END_ELLIPSIS</c> cut.</summary>
    End = 0,

    /// <summary>The ellipsis starts the line and the end of the text follows it, the mirror of <see cref="End"/>.</summary>
    Start = 1,

    /// <summary>The line keeps its start and the end of the text, with the ellipsis between them: each side gets half the room,
    /// and the start what is left over.</summary>
    Middle = 2,

    /// <summary>The end of the text from its last <c>/</c> or <c>\</c> (a file name and its separator) stays whole and the
    /// line's start gets the rest of the room, as Windows <c>DT_PATH_ELLIPSIS</c> cuts; a file name too wide for the line cuts
    /// as <see cref="Middle"/>.</summary>
    Path = 3,
}

/// <summary>How lines are filled.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="rich-text"/>
/// </example>
public enum LineFill
{
    /// <summary>Each line takes as much as fits, as browsers fill.</summary>
    Greedy = 0,

    /// <summary>Lines of even width, for headings (CSS <c>text-wrap: balance</c>); paragraphs of more than 6 lines fill
    /// greedily.</summary>
    Balanced = 1,

    /// <summary>
    /// The breaks that suit the whole paragraph best, as TeX chooses them (Knuth and Plass's total-fit algorithm, like CSS
    /// <c>text-wrap: pretty</c>): justified paragraphs weigh how far each line's spaces stretch, others how much room each line
    /// leaves, and both weigh hyphens. <see cref="OptimalLineOptions"/> sets the penalties. A <see cref="LineFlow"/> plans the
    /// lines for the width it is given and <see cref="LineFlow.FollowingWidth"/>, and plans again when a width changes.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="optimal-lines"/>
    /// </example>
    Optimal = 2,
}

/// <summary>Whether lines run horizontally or vertically (CSS <c>writing-mode</c>).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="rich-text"/>
/// </example>
public enum WritingMode
{
    /// <summary>Horizontal lines stacked downwards.</summary>
    HorizontalTb = 0,

    /// <summary>Vertical lines stacked right to left, as Chinese and Japanese books.</summary>
    VerticalRl = 1,

    /// <summary>Vertical lines stacked left to right, as Mongolian.</summary>
    VerticalLr = 2,
}

/// <summary>How characters stand in vertical lines (CSS <c>text-orientation</c>).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="rich-text"/>
/// </example>
public enum TextOrientation
{
    /// <summary>Each character as UAX #50 says: Chinese and Japanese upright, Latin turned sideways.</summary>
    Mixed = 0,

    /// <summary>Every character upright.</summary>
    Upright = 1,

    /// <summary>The whole line turned sideways, as horizontal text rotated a quarter turn.</summary>
    Sideways = 2,
}

/// <summary>An explicit tab stop.</summary>
/// <param name="Position">The stop's distance from the box's start edge, in canvas units; <see cref="ParagraphStyle.TextIndent"/>
/// does not move it.</param>
/// <param name="Alignment">How the text after the tab aligns on the stop.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="rich-text"/>
/// </example>
public readonly record struct TabStop(float Position, TabAlignment Alignment = TabAlignment.Start);

/// <summary>How text aligns on a tab stop.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="rich-text"/>
/// </example>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Decimal is CSS and word processors' name for this tab stop.")]
public enum TabAlignment
{
    /// <summary>The text starts at the stop.</summary>
    Start = 0,

    /// <summary>The text ends at the stop.</summary>
    End = 1,

    /// <summary>The text is centred on the stop.</summary>
    Center = 2,

    /// <summary>The first full stop or decimal separator after the tab sits at the stop, for columns of numbers.</summary>
    Decimal = 3,
}

/// <summary>A minimum line box every line has, from a font and a line height (CSS's strut), or with <see cref="Force"/> the exact
/// line box, for line grids in forms and columns.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ParagraphLayout.cs" region="rich-text"/>
/// </example>
public sealed record class Strut
{
    /// <summary>Gets the families whose first match gives the strut's ascent and descent; the paragraph's default style's
    /// when unset.</summary>
    public IReadOnlyList<FontFamily>? FontFamilies { get; init; }

    /// <summary>Gets the strut's font size; the paragraph's default style's when unset.</summary>
    public float? Size { get; init; }

    /// <summary>Gets the strut's font style.</summary>
    public FontStyle? FontStyle { get; init; }

    /// <summary>Gets the strut's line height.</summary>
    public LineHeight LineHeight { get; init; }

    /// <summary>Gets whether every line box is exactly the strut's, whatever its text asks for.</summary>
    public bool Force { get; init; }
}
