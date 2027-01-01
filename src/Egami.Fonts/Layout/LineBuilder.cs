using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

using Egami.Fonts.Shaping;
using Egami.Fonts.Unicode;

namespace Egami.Fonts.Layout;

/// <summary>
/// Every character's advance from the paragraph's shaping, and the spacing after it, as prefix sums, so a line's width is a
/// subtraction until a break falls where shaping must be redone.
/// </summary>
internal class AdvanceTable
{
    /// <summary>Measures a paragraph's text: with East Asian spacing, in a table that also keeps its lead and autospace.</summary>
    public static AdvanceTable Create(RichText text, ResolvedStyle[] styles, ParagraphRun[] runs, CombineTable? combine, ParagraphStyle paragraph)
    {
        if (!EastAsianSpacing.AppliesTo(paragraph))
        {
            return new AdvanceTable(text, styles, runs, combine);
        }

        int n = text.Text.Length;
        return new EastAsianAdvanceTable(text, styles, runs, combine, paragraph, new float[n], paragraph.Autospace != TextAutospace.None ? new float[n] : null);
    }

    public AdvanceTable(RichText text, ResolvedStyle[] styles, ParagraphRun[] runs, CombineTable? combine = null, ParagraphStyle? paragraph = null, float[]? lead = null, float[]? autospace = null)
    {
        string s = text.Text;
        int n = s.Length;
        float[] advance = new float[n];
        float[] spacing = new float[n];
        Unsafe = new byte[n + 1];
        RunOf = new int[n];
        TabsBefore = new int[n + 1];
        for (int r = 0; r < runs.Length; r++)
        {
            ParagraphRun run = runs[r];
            Array.Fill(RunOf, r, run.Start, run.Length);
            if (run.Kind == RunKind.Placeholder)
            {
                advance[run.Start] = text.Placeholders[run.Placeholder].Width;
            }
            else if (run.Glyphs is GlyphBuffer glyphs)
            {
                for (int g = 0; g < glyphs.Count; g++)
                {
                    int cluster = glyphs.Clusters[g];
                    advance[cluster] += run.Upright ? -glyphs.Positions[g].YAdvance : glyphs.Positions[g].XAdvance;
                    if ((glyphs.Flags[g] & GlyphFlags.UnsafeToBreak) != 0 && cluster > run.Start)
                    {
                        Unsafe[cluster] |= UnsafeToBreak;
                    }
                }

                MarkInsideClusters(glyphs, run.Start + run.Length);
            }
        }

        // Letter spacing after each grapheme cluster (none in cursive scripts), word spacing on each word separator (CSS Text 3).
        foreach (TextSegment cluster in TextSegmenter.Graphemes(s))
        {
            ParagraphRun run = runs[RunOf[cluster.Start]];
            ResolvedStyle style = styles[text.SpanAt(cluster.Start) + 1];
            if (run.Kind is RunKind.Control || (combine is not null && combine.Splits(cluster.Start + cluster.Length)))
            {
                // Inside a tate-chu-yoko unit nothing spaces: only its end does.
                continue;
            }

            float extra = 0;
            if (style.LetterSpacing != 0 && !IsCursive(run.Script))
            {
                extra += style.LetterSpacing;
            }

            if (style.WordSpacing != 0 && IsWordSeparator(TextSegmenter.CodePointAt(s, cluster.Start, out _)))
            {
                extra += style.WordSpacing;
            }

            spacing[cluster.Start] = extra;
        }

        if (paragraph is not null && lead is not null)
        {
            // East Asian spacing: punctuation trimmed where it meets more, autospace and the character grid.
            EastAsianSpacing.Apply(s, paragraph, styles, text, RunOf, runs, combine, advance, spacing, lead, autospace);
        }

        Spacing = spacing;
        Prefix = new float[n + 1];
        _blocks = RunningSums.Blocks(n);
        for (int i = 0; i < n; i++)
        {
            RunningSums.Add(Prefix, _blocks, i, advance[i] + spacing[i] + (lead is null ? 0 : lead[i]));
            TabsBefore[i + 1] = TabsBefore[i] + (s[i] == '\t' ? 1 : 0);
        }

        Advance = advance;
    }

    /// <summary>
    /// Marks the indexes inside a glyph cluster (after its first code unit): a window shaped again around an unsafe line end
    /// must not start or end there, or a lone mark, such as a Myanmar asat before a dictionary word end, would be measured with
    /// a dotted circle.
    /// </summary>
    private void MarkInsideClusters(GlyphBuffer glyphs, int runEnd)
    {
        if (glyphs.Count == 0)
        {
            return;
        }

        bool ascending = glyphs.Clusters[0] <= glyphs.Clusters[glyphs.Count - 1];
        int previous = -1;
        for (int k = 0; k < glyphs.Count; k++)
        {
            int cluster = glyphs.Clusters[ascending ? k : glyphs.Count - 1 - k];
            if (cluster > previous)
            {
                for (int i = previous + 1; previous >= 0 && i < cluster; i++)
                {
                    Unsafe[i] |= InsideCluster;
                }

                previous = cluster;
            }
        }

        for (int i = previous + 1; i < runEnd; i++)
        {
            Unsafe[i] |= InsideCluster;
        }
    }

    /// <summary>A flag of <see cref="Unsafe"/>: the shaping marks the index unsafe to break at.</summary>
    public const byte UnsafeToBreak = 1;

    /// <summary>A flag of <see cref="Unsafe"/>: the index is inside a glyph cluster.</summary>
    public const byte InsideCluster = 2;

    /// <summary>The sum of advances and spacing before each index, from its block's start (see <see cref="RunningSums"/>).</summary>
    private float[] Prefix { get; }

    private readonly double[]? _blocks;

    /// <summary>The advances and spacing of <c>[start, end)</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Width(int start, int end) => RunningSums.Between(Prefix, _blocks, start, end);

    /// <summary>The glyph advance of the cluster starting at each index (0 inside clusters).</summary>
    public float[] Advance { get; }

    /// <summary>The letter and word spacing after the cluster starting at each index.</summary>
    public float[] Spacing { get; }

    /// <summary>The space before the cluster starting at each index (negative where punctuation is trimmed), or null for
    /// none: only East Asian spacing sets it.</summary>
    public float[]? Lead => (this as EastAsianAdvanceTable)?.LeadSpace;

    /// <summary>The autospace inside <see cref="Spacing"/> after each index, which a line's end drops, or null when autospace is
    /// off.</summary>
    public float[]? Autospace => (this as EastAsianAdvanceTable)?.AutospaceAfter;

    /// <summary>The space before the cluster at an index.</summary>
    public float LeadAt(int i) => Lead is null ? 0 : Lead[i];

    /// <summary>Per index: <see cref="UnsafeToBreak"/> when a line breaking before it inside a run must shape the pieces again,
    /// and <see cref="InsideCluster"/> when it falls inside a glyph cluster.</summary>
    public byte[] Unsafe { get; }

    /// <summary>The run each UTF-16 index belongs to.</summary>
    public int[] RunOf { get; }

    /// <summary>The number of tabs before each index.</summary>
    public int[] TabsBefore { get; }

    /// <summary>The scripts CSS Text 3 calls cursive, which letter spacing leaves alone.</summary>
    public static bool IsCursive(Script script) =>
        script == Script.Arabic || script == Script.Syriac || script == Script.Mongolian || script == Script.Nko || script == Script.Mandaic
        || script == Script.PhagsPa || script == Script.HanifiRohingya;

    /// <summary>CSS Text 3's word separators.</summary>
    public static bool IsWordSeparator(int cp) => cp is 0x20 or 0xA0 or 0x1361 or 0x10100 or 0x10101 or 0x1039F or 0x1091F;
}

/// <summary>A line decided but not yet placed: its text range and its runs in visual order with relative positions.</summary>
/// <summary>An advance table with East Asian spacing: a subclass, so paragraphs without it carry no fields for it.</summary>
internal sealed class EastAsianAdvanceTable(RichText text, ResolvedStyle[] styles, ParagraphRun[] runs, CombineTable? combine, ParagraphStyle paragraph, float[] lead, float[]? autospace)
    : AdvanceTable(text, styles, runs, combine, paragraph, lead, autospace)
{
    /// <summary>The space before each cluster.</summary>
    public float[] LeadSpace { get; } = lead;

    /// <summary>The autospace after each cluster, or null when autospace is off.</summary>
    public float[]? AutospaceAfter { get; } = autospace;
}

internal sealed class LineDraft
{
    public required int Start { get; init; }

    /// <summary>Where the next line starts.</summary>
    public required int End { get; init; }

    public required bool HardBreak { get; init; }

    public required List<DraftRun> Runs { get; init; }

    /// <summary>The line's width without hanging spaces.</summary>
    public required float ContentWidth { get; init; }

    /// <summary>The width of hanging spaces, which sit past the content's end.</summary>
    public required float HangWidth { get; init; }

    public required float Ascent { get; init; }

    public required float Descent { get; init; }

    public required int ParagraphLevel { get; init; }

    /// <summary>The end of the line's content: hanging spaces and the hard break left out.</summary>
    public required int ContentEnd { get; init; }

    /// <summary>Whether the line ends with an ellipsis.</summary>
    public bool Ellipsized { get; init; }

    /// <summary>Whether the ellipsis cuts the line at its start or inside it, so the line shows the end of the text and never
    /// stretches.</summary>
    public bool Spliced { get; init; }

    /// <summary>Whether the line ends inside a word at an automatic hyphenation point, with a hyphen.</summary>
    public bool AutoHyphen { get; init; }

    /// <summary>The line's ruby boxes, in logical order, or null for none.</summary>
    public List<DraftRuby>? Rubies => (Runs as RubyPieces)?.Rubies;
}

/// <summary>A run of a draft line: glyphs (with spacing in their advances) or a glyphless box, at an x from the line's start.</summary>
internal sealed class DraftRun
{
    public required RunKind Kind { get; init; }

    public required int Start { get; init; }

    public required int Length { get; init; }

    public required int Level { get; init; }

    public required int Style { get; init; }

    public required Font Font { get; init; }

    public required ushort[] Glyphs { get; init; }

    public required int[] Clusters { get; init; }

    public required float[] Advances { get; init; }

    public required Vector2[] Offsets { get; init; }

    /// <summary>The piece's advance; ruby spacing adds to it.</summary>
    public required float Advance { get; set; }

    public required int Placeholder { get; init; }

    public required Script Script { get; init; }

    public required string? Language { get; init; }

    /// <summary>Whether the piece stands upright in a vertical line: its advances and offsets are vertical.</summary>
    public bool Upright { get; init; }

    public float X { get; set; }
}

/// <summary>Fills lines greedily at break opportunities, shapes pieces again where a break is unsafe, reorders each line's bidi
/// runs and places them (design stage C).</summary>
internal sealed partial class LineBuilder
{
    private const float Epsilon = 1e-4f;

    private readonly Paragraph _paragraph;
    private readonly string _text;
    private readonly AdvanceTable _m;
    private readonly RubyTable? _ruby;
    private readonly Dictionary<(int, int), GlyphBuffer> _reshaped = [];
    private readonly Dictionary<Font, (GlyphBuffer Ltr, GlyphBuffer Rtl)?> _hyphens = [];
    private List<int>? _order;
    private float _tabInterval = -1;
    private LazyState? _lazy;

    /// <summary>The width the line being built is filled to, which decides whether punctuation hangs under
    /// <see cref="HangingPunctuation.AllowEnd"/>.</summary>
    private float _width = float.PositiveInfinity;

    /// <summary>Whether East Asian spacing changes lines at their edges (<see cref="EastAsianSpacing.AtEdges"/>).</summary>
    private bool Edges => EastAsianSpacing.AtEdges(_paragraph.Style);

    public LineBuilder(Paragraph paragraph)
    {
        _paragraph = paragraph;
        _text = paragraph.Text;
        _m = paragraph.Measures;
        _ruby = paragraph.Ruby;
        if (paragraph.Style.SpaceShrink > 0)
        {
            // The sums of shrinkable spaces ride on the lazy state, so paragraphs without shrinking keep it as small as before.
            _lazy = new ShrinkState();
        }
    }

    /// <summary>Decides the line starting at <paramref name="start"/> for a width, greedily.</summary>
    public LineDraft Fill(int start, float width)
    {
        width = Room(width, start);
        _width = width;
        LineBreak[] breaks = _paragraph.Breaks;
        int k = FirstBreakAfter(start);
        int chosen = -1;
        int over = -1;
        bool shrinks = _paragraph.Style.SpaceShrink > 0 && float.IsFinite(width);
        bool compresses = _paragraph.Style.PunctuationShrink > 0 && float.IsFinite(width);
        float previousWidth = 0;
        for (int i = k; i < breaks.Length; i++)
        {
            LineBreak b = breaks[i];
            float w = LineWidth(start, b);
            if (w > width + Epsilon)
            {
                // ParagraphStyle.SpaceShrink: the line may still fit with its word spaces shrunk; ParagraphStyle.PunctuationShrink:
                // with its punctuation compressed too.
                bool last = AlignsLast(b.Index, b.IsMandatory);
                bool fits = shrinks && CanShrink(last)
                    && FitsShrunk(start, ContentEnd(start, b.Index), w, width, i > k ? ContentEnd(start, breaks[i - 1].Index) : -1, previousWidth);
                if (!fits && compresses && Justifies(last))
                {
                    int contentEnd = ContentEnd(start, b.Index);
                    fits = w - width <= SpaceShrinkLimit(start, contentEnd) + CompressiblePunctuation(start, contentEnd) + Epsilon;
                }

                if (!fits)
                {
                    over = i;
                    break;
                }
            }

            chosen = i;
            if (b.IsMandatory)
            {
                break;
            }

            previousWidth = w;
        }

        // Automatic hyphenation: only the piece that crosses the line's end is looked up, as browsers do.
        HyphenationOptions? auto = _paragraph.Style.Hyphens == Hyphens.Auto ? _paragraph.Style.Hyphenation : null;
        int hyphenatedBefore = 0;
        if (auto is not null)
        {
            if (auto.MaxConsecutiveLines > 0 && _lazy?.HyphenatedLines is { } lines)
            {
                lines.TryGetValue(start, out hyphenatedBefore);
            }

            if (over >= 0 && (auto.MaxConsecutiveLines == 0 || hyphenatedBefore < auto.MaxConsecutiveLines)
                && (chosen < 0 || width - LineWidth(start, breaks[chosen]) > auto.Zone)
                && Hyphenate(start, chosen >= 0 ? breaks[chosen].Index : k > 0 ? breaks[k - 1].Index : 0, breaks[over].Index, width, auto, shrinks && CanShrink(false), chosen >= 0 ? ContentEnd(start, breaks[chosen].Index) : -1, previousWidth) is int point)
            {
                return Hyphenated(start, point, true, hyphenatedBefore, auto, automatic: true);
            }
        }

        int end;
        bool hyphen = false;
        bool hard = false;
        if (chosen >= 0)
        {
            end = breaks[chosen].Index;
            hyphen = ShowsHyphen(breaks[chosen]);
            hard = breaks[chosen].IsMandatory && IsHardBreakAt(end - 1);
        }
        else
        {
            LineBreak first = breaks[k];
            end = first.Index;
            hard = first.IsMandatory && IsHardBreakAt(end - 1);
            hyphen = ShowsHyphen(first);
            if (_paragraph.Style.LineBreaking.OverflowWrap != OverflowWrap.Normal)
            {
                // overflow-wrap: the piece is too wide, so break it between grapheme clusters, at least one per line.
                int fit = -1;
                int g = NextBreakableGrapheme(start);
                while (g < first.Index)
                {
                    float w = Measure(start, g);
                    if (w > width + Epsilon && (!shrinks || !CanShrink(false) || !FitsShrunk(start, g, w, width, -1, 0)))
                    {
                        break;
                    }

                    fit = g;
                    g = NextBreakableGrapheme(g);
                }

                if (g < first.Index || fit >= 0)
                {
                    end = fit >= 0 ? fit : NextBreakableGrapheme(start);
                    hard = false;
                    hyphen = false;
                }
            }
        }

        if (auto is { MaxConsecutiveLines: > 0 })
        {
            return Hyphenated(start, end, hyphen, hyphenatedBefore, auto, hard);
        }

        return Build(start, end, hard, hyphen);
    }

    /// <summary>The next grapheme cluster boundary after <paramref name="index"/> that is not inside a ruby base or a
    /// tate-chu-yoko unit.</summary>
    private int NextBreakableGrapheme(int index)
    {
        int g = TextSegmenter.NextGraphemeBoundary(_text, index);
        while (g < _text.Length && ((_ruby is not null && _ruby.SplitsUnit(g)) || (_paragraph.Combine is { } combine && combine.Splits(g))))
        {
            g = TextSegmenter.NextGraphemeBoundary(_text, g);
        }

        return g;
    }

    /// <summary>The width of the line from <paramref name="start"/> to a break: content and a soft hyphen's hyphen.</summary>
    private float LineWidth(int start, LineBreak b)
    {
        int contentEnd = ContentEnd(start, b.Index);
        return ShowsHyphen(b)
            ? Measure(start, contentEnd) + HyphenWidth(b.Index) - EdgeTrim(start, contentEnd)
            : Measure(start, contentEnd) - EdgeTrim(start, contentEnd) - EndGiveUp(start, contentEnd);
    }

    /// <summary>Whether a line ending at a break shows a hyphen: a break at a soft hyphen that the text goes on after.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool ShowsHyphen(LineBreak b) => b.IsSoftHyphen && !b.IsMandatory && b.Index < _text.Length;

    /// <summary>What a line's last mark takes off its width beyond <see cref="EdgeTrim"/>: all of a hanging mark that the
    /// line's end has not trimmed already, else what <see cref="TextSpacingTrim.AllowEnd"/> may trim.</summary>
    private float EndGiveUp(int start, int contentEnd)
    {
        float hung = HangingEnd(start, contentEnd);
        return hung > 0 ? hung - EndTrim(start, contentEnd, TextSpacingTrim.TrimEnd) : EndTrim(start, contentEnd, TextSpacingTrim.AllowEnd);
    }

    /// <summary>
    /// What East Asian spacing takes off a line's width at its edges, whatever the line's width: opening punctuation trimmed
    /// at its start (<see cref="TextSpacingTrim.TrimStart"/>, <see cref="TextSpacingTrim.SpaceFirst"/>), closing punctuation
    /// trimmed at its end (<see cref="TextSpacingTrim.TrimEnd"/>) and autospace after its last character.
    /// </summary>
    private float EdgeTrim(int start, int contentEnd)
    {
        if (!Edges || contentEnd <= start)
        {
            return 0;
        }

        float autospace = _m.Autospace is { } a ? a[ClusterBefore(contentEnd)] : 0;
        return StartTrim(start, contentEnd) + EndTrim(start, contentEnd, TextSpacingTrim.TrimEnd) + autospace;
    }

    /// <summary>Half of the fullwidth opening punctuation that starts a line, when the line's start trims it; negative, to
    /// give the half back, when it was trimmed only against the mark that now ends the line before.</summary>
    private float StartTrim(int start, int contentEnd)
    {
        if (start >= contentEnd)
        {
            _startTrimAt = -1;
            _startShift = 0;
            return 0;
        }

        // Asked for every break a line might end at, so worked out once a line.
        if (start != _startTrimAt)
        {
            (_startTrimAt, _startTrim) = (start, TrimOfStart(start));
        }

        return _startTrim;
    }

    private int _startTrimAt = -1;
    private float _startTrim;

    // How far the first glyph moves back: the trim, except on a character grid, where a mark given back its half stands in the
    // middle of its cells again, which is not as far as its cells grow.
    private float _startShift;

    // The last cluster of the cells that mark shares with narrow text after it, or -1.
    private int _startSharesTo = -1;

    private float TrimOfStart(int start)
    {
        _startShift = 0;
        _startSharesTo = -1;
        TextSpacingTrim trim = _paragraph.Style.SpacingTrim;
        bool first = start == 0 || IsHardBreakAt(start - 1);
        bool trims = (trim & (TextSpacingTrim.TrimStart | TextSpacingTrim.SpaceFirst)) != 0 && !(first && (trim & TextSpacingTrim.SpaceFirst) != 0);
        if ((!trims && (trim & TextSpacingTrim.TrimAdjacent) == 0) || _text[start] < '\u00A0' || InUnit(start))
        {
            return 0;
        }

        int cp = TextSegmenter.CodePointAt(_text, start, out _);
        if (!EastAsianSpacing.IsOpening(cp))
        {
            return 0;
        }

        float half = EastAsianSpacing.Half(cp, _m.Advance[start], SizeAt(start));
        if (TrimmedBefore(start))
        {
            if (trims || half == 0)
            {
                return 0;
            }

            float given = GivenBack(start, half);
            _startShift = -(half + given) / 2;
            return -given;
        }

        return _startShift = !trims || _m.LeadAt(start) < 0 ? 0 : half;
    }

    /// <summary>What a trimmed mark gets back at a line's start: the half, or on a character grid the cells the trim saved it,
    /// none where its one cell holds the whole mark anyway.</summary>
    private float GivenBack(int start, float half)
    {
        if (_paragraph.Style.CharacterStep is not float step)
        {
            return half;
        }

        // A fullwidth quote is not a wide character: its cells are those of the narrow text around it.
        int end = TextSegmenter.NextGraphemeBoundary(_text, start);
        if (SharesCells(start))
        {
            // Inside such text, which began on a line before, the mark has no cells of its own to grow.
            if (start > 0 && SharesCells(ClusterBefore(start)))
            {
                return half;
            }

            for (int next = end; next < _text.Length && SharesCells(next); next = TextSegmenter.NextGraphemeBoundary(_text, next))
            {
                _startSharesTo = next;
                end = TextSegmenter.NextGraphemeBoundary(_text, next);
            }
        }

        // What the cells hold once the mark has its half: letter and word spacing too, but not the grid's padding, which is
        // half in the lead, otherwise the trim, and half in the last spacing.
        float width = _m.Width(start, end) - (2 * _m.LeadAt(start)) - half;
        return (EastAsianSpacing.Cells(width, step) - EastAsianSpacing.Cells(width - half, step)) * step;
    }

    private bool SharesCells(int index) =>
        !InUnit(index) && _paragraph.Runs[_m.RunOf[index]].Kind == RunKind.Text
            && EastAsianSpacing.SharesCells(TextSegmenter.CodePointAt(_text, index, out _));

    /// <summary>Whether the mark at <paramref name="start"/> was trimmed against the character before it
    /// (<see cref="TextSpacingTrim.TrimAdjacent"/>).</summary>
    private bool TrimmedBefore(int start)
    {
        TextSpacingTrim trim = _paragraph.Style.SpacingTrim;
        if ((trim & TextSpacingTrim.TrimAdjacent) == 0 || (trim & TextSpacingTrim.TrimAll) != 0 || start <= 0)
        {
            return false;
        }

        int previous = ClusterBefore(start);
        return EastAsianSpacing.TrimsAfter(
            TextSegmenter.CodePointAt(_text, previous, out _), SizeAt(previous), TextSegmenter.CodePointAt(_text, start, out _), SizeAt(start));
    }

    /// <summary>Whether an index is inside a tate-chu-yoko unit, which spacing treats as one ideograph.</summary>
    private bool InUnit(int index) => _paragraph.Combine is { } combine && combine.UnitAt(index) >= 0;

    /// <summary>Half of the fullwidth closing punctuation that ends a line's content, when <paramref name="flag"/> is on and
    /// nothing has trimmed it yet.</summary>
    private float EndTrim(int start, int contentEnd, TextSpacingTrim flag)
    {
        TextSpacingTrim trim = _paragraph.Style.SpacingTrim;
        if (!Edges || (trim & flag) == 0 || (trim & TextSpacingTrim.TrimAll) != 0 || contentEnd <= start)
        {
            return 0;
        }

        int i = ClusterBefore(contentEnd);
        int cp = TextSegmenter.CodePointAt(_text, i, out _);
        if (i < start || InUnit(i) || !EastAsianSpacing.IsClosing(cp) || ((trim & TextSpacingTrim.TrimAdjacent) != 0 && TrimmedAfter(i)))
        {
            return 0;
        }

        return EastAsianSpacing.Half(cp, _m.Advance[i], SizeAt(i));
    }

    /// <summary>Whether the spacing after the cluster at <paramref name="i"/> holds more than its letter and word spacing would
    /// less a trim: a closing mark trimmed against what follows it.</summary>
    private bool TrimmedAfter(int i)
    {
        int next = TextSegmenter.NextGraphemeBoundary(_text, i);
        if (next >= _text.Length)
        {
            return false;
        }

        int cp = TextSegmenter.CodePointAt(_text, next, out _);
        return EastAsianSpacing.IsClosing(cp) || cp is 0x3000 or 0x00B7 or 0x2027 or 0x30FB
            || (EastAsianSpacing.IsOpening(cp) && SizeAt(next) > SizeAt(i))
            || UnicodeData.CategoryOf(cp) == System.Globalization.UnicodeCategory.ClosePunctuation;
    }

    /// <summary>The start of the grapheme cluster that ends at <paramref name="end"/>.</summary>
    private int ClusterBefore(int end)
    {
        int i = end - 1;
        while (i > 0 && (char.IsLowSurrogate(_text[i]) || (_m.Unsafe[i] & AdvanceTable.InsideCluster) != 0))
        {
            i--;
        }

        return i;
    }

    private float SizeAt(int i) => _paragraph.Styles[_paragraph.RichText.SpanAt(i) + 1].Size;

    /// <summary>
    /// The advance of the stop or comma at a line's content end that may hang past the end (CSS <c>hanging-punctuation</c>
    /// <c>allow-end</c> or <c>force-end</c>), or 0: one cluster, a character of <see cref="ParagraphStyle.HangingCharacters"/>.
    /// </summary>
    private float HangingEnd(int start, int contentEnd)
    {
        ParagraphStyle style = _paragraph.Style;
        if (style.HangingPunctuation == HangingPunctuation.None || contentEnd <= start + 1)
        {
            return 0;
        }

        int i = contentEnd - 1;
        if (char.IsLowSurrogate(_text[i]) || (_m.Unsafe[i] & AdvanceTable.InsideCluster) != 0 || InUnit(i))
        {
            return 0;
        }

        bool hangs = style.HangingCharacters is { } set ? set.Contains(_text[i]) : IsStopOrComma(_text[i]);
        return hangs ? _m.Advance[i] + _m.Spacing[i] : 0;
    }

    /// <summary>The stops and commas CSS Text 3 lets hang.</summary>
    private static bool IsStopOrComma(char c) => c is '\u002C' or '\u002E' or '\u060C' or '\u06D4' or '\u3001' or '\u3002' or '\uFF0C'
        or '\uFF0E' or '\uFE50' or '\uFE51' or '\uFE52' or '\uFF61' or '\uFF64';

    /// <summary>Builds a line and keeps count of the lines in a row that end with a hyphen, for
    /// <see cref="HyphenationOptions.MaxConsecutiveLines"/>.</summary>
    private LineDraft Hyphenated(int start, int end, bool hyphen, int hyphenatedBefore, HyphenationOptions auto, bool hard = false, bool automatic = false)
    {
        if (auto.MaxConsecutiveLines > 0)
        {
            ((_lazy ??= new()).HyphenatedLines ??= [])[end] = hyphen ? hyphenatedBefore + 1 : 0;
        }

        return Build(start, end, hard, hyphen, automatic);
    }

    /// <summary>
    /// The furthest automatic hyphenation point in <c>[segmentStart, segmentEnd)</c> (the piece crossing the line's end) at which
    /// the line from <paramref name="start"/>, with its hyphen, fits, or null. With <paramref name="shrink"/>, a line fits too
    /// when its word spaces may shrink to fit (<see cref="FitsShrunk"/>), the opportunity before each point being the point
    /// before it or, for the first, the break that ends the line without the piece (<paramref name="previousEnd"/>, -1 for
    /// none, where the line is <paramref name="previousWidth"/> wide).
    /// </summary>
    private int? Hyphenate(int start, int segmentStart, int segmentEnd, float width, HyphenationOptions auto, bool shrink, int previousEnd, float previousWidth)
    {
        // One list per builder: greedy filling looks up a piece for nearly every line.
        List<int> points = Breaks.Points ??= [];
        points.Clear();
        WordPoints(segmentStart, segmentEnd, auto, points);
        for (int p = points.Count - 1; p >= 0; p--)
        {
            int point = points[p];
            if (point <= start)
            {
                break;
            }

            float w = Measure(start, point) + HyphenWidth(point);
            if (w <= width + Epsilon)
            {
                return point;
            }

            if (shrink)
            {
                int before = p > 0 && points[p - 1] > start ? points[p - 1] : previousEnd;
                float beforeWidth = p > 0 && points[p - 1] > start ? Measure(start, before) + HyphenWidth(before) : previousWidth;
                if (FitsShrunk(start, point, w, width, before, beforeWidth))
                {
                    return point;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the line from <paramref name="start"/> with its content ending at <paramref name="contentEnd"/>, <paramref name="w"/>
    /// wide and over <paramref name="width"/>, fits with its word spaces shrunk (<see cref="ParagraphStyle.SpaceShrink"/>): the
    /// overflow is at most that share of the spaces' widths, and the shrink of each space at most half the stretch each would
    /// take on the line ending at the opportunity before (content ending at <paramref name="previousEnd"/>, the line
    /// <paramref name="previousWidth"/> wide; -1 when there is none on the line). Between hyphenation points of one word, that
    /// lets the line shrink by a third of the piece the later point adds.
    /// </summary>
    private bool FitsShrunk(int start, int contentEnd, float w, float width, int previousEnd, float previousWidth)
    {
        float over = w - width;
        (float spaces, int n) = ShrinkableSpaces(start, contentEnd);
        if (n == 0 || over > (_paragraph.Style.SpaceShrink * spaces) + Epsilon)
        {
            return false;
        }

        if (previousEnd < 0)
        {
            return true;
        }

        // Shrink per space over/n against half the stretch per space at the opportunity before, (width - previousWidth)/n'/2.
        int before = ShrinkableSpaces(start, previousEnd).Count;
        float added = w - previousWidth;
        return over <= (added * n / ((2f * before) + n)) + Epsilon;
    }

    /// <summary>Whether a line may shrink its word spaces (<see cref="ParagraphStyle.SpaceShrink"/>): one that
    /// <see cref="ParagraphStyle.Align"/> or <see cref="ParagraphStyle.AlignLast"/> justifies, or the
    /// <paramref name="last"/> line (see <see cref="AlignsLast"/>) of a justified paragraph.</summary>
    private bool CanShrink(bool last) => _paragraph.Style.SpaceShrink > 0 && Justifies(last);

    /// <summary>Whether a line is justified: one that <see cref="ParagraphStyle.Align"/> or <see cref="ParagraphStyle.AlignLast"/>
    /// justifies, or the <paramref name="last"/> line of a justified paragraph.</summary>
    private bool Justifies(bool last)
    {
        ParagraphStyle style = _paragraph.Style;
        return style.Justify != TextJustify.None && (style.Align == TextAlign.Justify || (last && style.AlignLast == TextAlignLast.Justify));
    }

    /// <summary>How much the word spaces of a line may shrink in all (<see cref="ParagraphStyle.SpaceShrink"/>).</summary>
    private float SpaceShrinkLimit(int start, int contentEnd) =>
        _paragraph.Style.SpaceShrink > 0 ? _paragraph.Style.SpaceShrink * ShrinkableSpaces(start, contentEnd).Width : 0;

    /// <summary>
    /// How much the fullwidth punctuation of the line from <paramref name="start"/>, its content ending at
    /// <paramref name="contentEnd"/>, can give up (<see cref="ParagraphStyle.PunctuationShrink"/>), adding each mark's cluster
    /// and what it gives before and after itself to <paramref name="marks"/> when that is not null.
    /// </summary>
    private float CompressiblePunctuation(int start, int contentEnd, List<(int Cluster, float Before, float After)>? marks = null)
    {
        float share = _paragraph.Style.PunctuationShrink;
        if (share <= 0 || contentEnd <= start)
        {
            return 0;
        }

        // A mark that hangs past the end, or that the line's end trims, gives nothing more.
        string? set = _paragraph.Style.PunctuationShrinkCharacters;
        int last = ClusterBefore(contentEnd);
        bool lastKeeps = HangingEnd(start, contentEnd) > 0 || EndTrim(start, contentEnd, TextSpacingTrim.TrimEnd | TextSpacingTrim.AllowEnd) > 0;
        float total = 0;
        for (int i = start; i < contentEnd; i++)
        {
            char c = _text[i];
            if (c < '\u00B7' || char.IsLowSurrogate(c) || (_m.Unsafe[i] & AdvanceTable.InsideCluster) != 0 || (i == last && lastKeeps)
                || InUnit(i) || (set is not null && !set.Contains(c)))
            {
                continue;
            }

            int cp = TextSegmenter.CodePointAt(_text, i, out _);
            bool opening = EastAsianSpacing.IsOpening(cp);
            bool closing = !opening && EastAsianSpacing.IsClosing(cp);
            if (!opening && !closing && !EastAsianSpacing.IsMiddleDot(cp))
            {
                continue;
            }

            float half = EastAsianSpacing.Half(cp, _m.Advance[i], SizeAt(i));
            if (half <= 0)
            {
                continue;
            }

            // What trimming already took from a side counts against it; an opening mark that starts the line keeps its space.
            float take = 2 * share * half;
            float before = opening ? (i > start ? Math.Max(0, take + Math.Min(0, _m.LeadAt(i))) : 0) : closing ? 0 : i > start ? take / 2 : 0;
            float after = closing ? Math.Max(0, take + Math.Min(0, _m.Spacing[i])) : opening ? 0 : take / 2;
            if (before + after > 0)
            {
                total += before + after;
                marks?.Add((i, before, after));
            }
        }

        return total;
    }

    /// <summary>
    /// Takes <paramref name="ratio"/> of what each mark can give (see <see cref="CompressiblePunctuation"/>) from the space
    /// after the glyph before it (space before the mark) and after its own last glyph, into <paramref name="expansion"/>.
    /// </summary>
    private static void Compress(LineDraft draft, List<(int Cluster, float Before, float After)> marks, float ratio, Dictionary<(DraftRun, int), float> expansion)
    {
        // Each content cluster's logically last glyph, in logical order, as justification finds them.
        List<(int Cluster, DraftRun Piece, int Glyph)> clusters = [];
        foreach (DraftRun piece in draft.Runs)
        {
            if (piece.Kind == RunKind.Placeholder && piece.Start < draft.ContentEnd)
            {
                clusters.Add((piece.Start, piece, -1));
                continue;
            }

            bool rtl = (piece.Level & 1) != 0;
            for (int g = 0; g < piece.Glyphs.Length; g++)
            {
                int c = piece.Clusters[g];
                if (c < draft.ContentEnd && (rtl ? g == 0 || piece.Clusters[g - 1] != c : g == piece.Glyphs.Length - 1 || piece.Clusters[g + 1] != c))
                {
                    clusters.Add((c, piece, g));
                }
            }
        }

        clusters.Sort((a, b) => a.Cluster.CompareTo(b.Cluster));
        int j = 0;
        foreach ((int cluster, float before, float after) in marks)
        {
            while (j < clusters.Count && clusters[j].Cluster < cluster)
            {
                j++;
            }

            if (j == clusters.Count || clusters[j].Cluster != cluster)
            {
                continue;
            }

            if (before > 0 && j > 0)
            {
                (int _, DraftRun piece, int glyph) = clusters[j - 1];
                expansion[(piece, glyph)] = expansion.GetValueOrDefault((piece, glyph)) - (before * ratio);
            }

            if (after > 0)
            {
                (int _, DraftRun piece, int glyph) = clusters[j];
                expansion[(piece, glyph)] = expansion.GetValueOrDefault((piece, glyph)) - (after * ratio);
            }
        }
    }

    /// <summary>
    /// Whether the line ending at <paramref name="end"/> (at a hard break when <paramref name="hard"/>) aligns as the last line,
    /// by <see cref="ParagraphStyle.AlignLast"/>: the paragraph's last line, and a line before a hard break unless
    /// <see cref="ParagraphStyle.JustifyLineBreaks"/> justifies it.
    /// </summary>
    private bool AlignsLast(int end, bool hard)
    {
        if (end >= _text.Length)
        {
            return true;
        }

        if (!hard)
        {
            return false;
        }

        ParagraphStyle style = _paragraph.Style;
        return !style.JustifyLineBreaks || style.Align != TextAlign.Justify || style.Justify == TextJustify.None || end <= 0
            || _text[end - 1] == '\u2029';
    }

    /// <summary>Where justification opportunities of the line content <c>[start, end)</c> begin: after its last tab, so text after
    /// each tab stays on its stop, or at <paramref name="start"/> when it has none.</summary>
    private int AfterLastTab(int start, int end)
    {
        if (end <= start || _m.TabsBefore[end] == _m.TabsBefore[start])
        {
            return start;
        }

        int i = end - 1;
        while (_text[i] != '\t')
        {
            i--;
        }

        return i + 1;
    }

    /// <summary>The summed width and count of the shrinkable word spaces (<see cref="IsShrinkableSpace"/>) of the line content
    /// <c>[start, contentEnd)</c> after its last tab, its last character left out as justification leaves it out.</summary>
    private (float Width, int Count) ShrinkableSpaces(int start, int contentEnd)
    {
        start = AfterLastTab(start, contentEnd);
        int end = contentEnd - 1;
        if (end > start && char.IsLowSurrogate(_text[end]) && char.IsHighSurrogate(_text[end - 1]))
        {
            end--;
        }

        if (end <= start)
        {
            return (0, 0);
        }

        ShrinkState state = (ShrinkState)_lazy!;
        if (state.Widths is null)
        {
            float[] widths = new float[_text.Length + 1];
            int[] counts = new int[_text.Length + 1];
            double[]? blocks = RunningSums.Blocks(_text.Length);
            for (int i = 0; i < _text.Length; i++)
            {
                char c = _text[i];
                bool space = c == ' ' || (c > 0xFF && !char.IsLowSurrogate(c) && IsShrinkableSpace(TextSegmenter.CodePointAt(_text, i, out _)));
                RunningSums.Add(widths, blocks, i, space ? _m.Advance[i] + _m.Spacing[i] : 0);
                counts[i + 1] = counts[i] + (space ? 1 : 0);
            }

            (state.Widths, state.WidthBlocks, state.Counts) = (widths, blocks, counts);
        }

        return (RunningSums.Between(state.Widths!, state.WidthBlocks, start, end), state.Counts![end] - state.Counts[start]);
    }

    /// <summary>The word separators that shrink: all but the no-break space.</summary>
    private static bool IsShrinkableSpace(int cp) => cp != 0xA0 && AdvanceTable.IsWordSeparator(cp);

    /// <summary>
    /// Adds the automatic hyphenation points of the piece <c>[segmentStart, segmentEnd)</c> between two break opportunities to
    /// <paramref name="points"/>, in order. Words are runs of letters and marks (apostrophes inside them included) of a language
    /// with a dictionary; a piece with a soft hyphen, and words next to a digit or a hyphen, keep the breaks they have.
    /// </summary>
    private void WordPoints(int segmentStart, int segmentEnd, HyphenationOptions auto, List<int> points)
    {
        ReadOnlySpan<char> piece = _text.AsSpan(segmentStart, segmentEnd - segmentStart);
        if (piece.Contains('\u00AD'))
        {
            return;
        }

        // Points of one word at a time: on the stack for ordinary pieces.
        Span<int> found = segmentEnd - segmentStart <= 64 ? stackalloc int[64] : new int[segmentEnd - segmentStart];
        int i = segmentStart;
        while (i < segmentEnd)
        {
            if (!IsWordRune(i, out int length))
            {
                i += length;
                continue;
            }

            int wordStart = i;
            while (i < segmentEnd)
            {
                if (IsWordRune(i, out length))
                {
                    i += length;
                }
                else if (_text[i] is '\'' or '\u2019' && i + 1 < segmentEnd && IsWordRune(i + 1, out _))
                {
                    i++;
                }
                else
                {
                    break;
                }
            }

            // A word of fewer code units than MinWordLength has fewer letters too: skip it before looking closer.
            if (i - wordStart < auto.MinWordLength || !Eligible(wordStart, i, auto) || HyphenatorAt(wordStart, auto) is not Hyphenator hyphenator)
            {
                continue;
            }

            int count = hyphenator.GetPoints(_text.AsSpan(wordStart, i - wordStart), found, auto.MinBefore ?? hyphenator.MinBefore, auto.MinAfter ?? hyphenator.MinAfter);
            for (int p = 0; p < count; p++)
            {
                int point = wordStart + found[p];
                if ((_ruby is not null && _ruby.SplitsUnit(point)) || (_paragraph.Combine is { } combine && combine.Splits(point)))
                {
                    continue;
                }

                if (!IsClusterStart(point))
                {
                    // A break inside a glyph cluster (a ligature) shapes both pieces again.
                    (Breaks.ForcedUnsafe ??= []).Add(point);
                }

                points.Add(point);
            }
        }
    }

    private bool IsWordRune(int i, out int length)
    {
        Rune.DecodeFromUtf16(_text.AsSpan(i), out Rune rune, out length);
        length = Math.Max(1, length);
        return Rune.IsLetter(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
    }

    /// <summary>Whether a word may be hyphenated automatically: long enough, not in capitals when they are excluded, and not
    /// joined to a digit or a hyphen.</summary>
    private bool Eligible(int start, int end, HyphenationOptions auto)
    {
        if ((start > 0 && IsJoiner(_text[start - 1])) || (end < _text.Length && IsJoiner(_text[end])))
        {
            return false;
        }

        int letters = 0;
        bool lower = false;
        bool upper = false;
        for (int i = start; i < end;)
        {
            Rune.DecodeFromUtf16(_text.AsSpan(i, end - i), out Rune rune, out int length);
            i += Math.Max(1, length);
            if (Rune.IsLetter(rune))
            {
                letters++;
                lower |= Rune.IsLower(rune);
                upper |= Rune.IsUpper(rune);
            }
        }

        return letters >= auto.MinWordLength && (auto.HyphenateCapitalized || lower || !upper);

        static bool IsJoiner(char c) => char.IsAsciiDigit(c) || c is '-' or '\u2010' or '\u2011' or '\u00AD' || char.IsDigit(c);
    }

    private Hyphenator? HyphenatorAt(int i, HyphenationOptions auto)
    {
        string? language = _paragraph.Styles[_paragraph.RichText.SpanAt(i) + 1].Language;
        if (language is null)
        {
            return null;
        }

        Dictionary<string, Hyphenator?> cache = (_lazy ??= new()).Hyphenators ??= new(StringComparer.OrdinalIgnoreCase);
        if (!cache.TryGetValue(language, out Hyphenator? hyphenator))
        {
            hyphenator = auto.Dictionaries.TryGet(language, out Hyphenator? found) ? found : null;
            cache[language] = hyphenator;
        }

        return hyphenator;
    }

    /// <summary>Whether a glyph cluster of the paragraph's shaping starts at <paramref name="i"/>.</summary>
    private bool IsClusterStart(int i)
    {
        ParagraphRun run = _paragraph.Runs[_m.RunOf[i]];
        if (run.Kind != RunKind.Text || run.Glyphs is not GlyphBuffer glyphs || i == run.Start)
        {
            return true;
        }

        // Clusters run up in left-to-right runs and down in right-to-left ones (at the monotone levels): search the way they run.
        ReadOnlySpan<int> clusters = glyphs.Clusters;
        int lo = 0, hi = clusters.Length - 1;
        bool rising = clusters.Length == 0 || clusters[0] <= clusters[^1];
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            int c = clusters[mid];
            if (c == i)
            {
                return true;
            }

            if ((c < i) == rising)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        // Clusters that may go down keep no order to search.
        return run.Properties.ClusterLevel == ClusterLevel.Characters && clusters.Contains(i);
    }

    /// <summary>Whether a line breaking before <paramref name="i"/> must shape its pieces again.</summary>
    private bool UnsafeAt(int i) => (_m.Unsafe[i] & AdvanceTable.UnsafeToBreak) != 0 || (_lazy?.Breaks?.ForcedUnsafe?.Contains(i) ?? false);

    /// <summary>Whether a window shaped again may not start or end at an index: unsafe to break, or inside a cluster.</summary>
    private bool NoWindowEdgeAt(int i) => (_m.Unsafe[i] & AdvanceTable.InsideCluster) != 0 || UnsafeAt(i);

    /// <summary>What kashida justification and automatic hyphenation keep, made only when a paragraph uses them, so the
    /// builder of a plain paragraph stays small.</summary>
    private class LazyState
    {
        /// <summary>Each font's tatweel glyph and advance, or null when it has none.</summary>
        public Dictionary<Font, (ushort Glyph, float Advance)?>? Tatweels;

        /// <summary>Whether the paragraph's shaping marked each cluster safe for a tatweel before it.</summary>
        public bool[]? SafeForTatweel;

        /// <summary>The number of lines in a row ending with a hyphen, by the index the next line starts at.</summary>
        public Dictionary<int, int>? HyphenatedLines;

        /// <summary>The hyphenator of each language, or null for none.</summary>
        public Dictionary<string, Hyphenator?>? Hyphenators;

        /// <summary>What hyphenation points and <see cref="LineFill.Optimal"/> keep, in an object of its own so the lazy state
        /// of a paragraph that uses only kashidas stays as small as before.</summary>
        public BreakState? Breaks;
    }

    /// <summary>The lazy state of a paragraph whose word spaces may shrink (<see cref="ParagraphStyle.SpaceShrink"/>).</summary>
    private sealed class ShrinkState : LazyState
    {
        /// <summary>The running sum of the widths of shrinkable word spaces, made the first time it is needed.</summary>
        public float[]? Widths;

        /// <summary>The blocks' starts of <see cref="Widths"/> (see <see cref="RunningSums"/>).</summary>
        public double[]? WidthBlocks;

        /// <summary>The running count of shrinkable word spaces.</summary>
        public int[]? Counts;
    }

    /// <summary>The state of hyphenation points inside clusters and of optimal filling.</summary>
    private sealed class BreakState
    {
        /// <summary>Hyphenation points inside glyph clusters, where both pieces shape again.</summary>
        public HashSet<int>? ForcedUnsafe;

        /// <summary>A list for the hyphenation points of the piece greedy filling looks up, reused line after line.</summary>
        public List<int>? Points;

        /// <summary>The running sum of word separators' stretch, for <see cref="LineFill.Optimal"/>.</summary>
        public float[]? Stretch;

        /// <summary>The blocks' starts of <see cref="Stretch"/> (see <see cref="RunningSums"/>).</summary>
        public double[]? StretchBlocks;

        /// <summary>The <see cref="LineFlow"/>'s plan for <see cref="LineFill.Optimal"/>.</summary>
        public OptimalPlan? Plan;
    }

    private BreakState Breaks => (_lazy ??= new()).Breaks ??= new();

    /// <summary>
    /// The line ends for <see cref="LineFill.Balanced"/> (CSS <c>text-wrap: balance</c>), or null to fill greedily: between hard
    /// breaks, the breaks that fit and make the sum of the squared space left on every line, the last included, smallest.
    /// Paragraphs that fill more than 6 lines greedily stay greedy.
    /// </summary>
    public List<int>? BalancedEnds(float width)
    {
        _width = width;
        int count = CountLines(width);
        if (count <= 1 || count > 6)
        {
            return null;
        }

        LineBreak[] breaks = _paragraph.Breaks;
        List<int> ends = [];
        int segmentStart = 0;
        int k = 0;
        while (segmentStart < _text.Length)
        {
            // The candidates up to the next mandatory break (or the end).
            List<LineBreak> candidates = [];
            for (; k < breaks.Length; k++)
            {
                candidates.Add(breaks[k]);
                if (breaks[k].IsMandatory)
                {
                    k++;
                    break;
                }
            }

            int n = candidates.Count;
            // Only the segment's first line can have other room than the rest.
            float firstRoom = Room(width, segmentStart);
            float restRoom = Less(width, RestIndent);
            double[] cost = new double[n + 1];
            int[] from = new int[n + 1];
            Array.Fill(cost, double.PositiveInfinity);
            cost[0] = 0;
            for (int j = 1; j <= n; j++)
            {
                LineBreak end = candidates[j - 1];
                for (int i = j - 1; i >= 0; i--)
                {
                    if (double.IsPositiveInfinity(cost[i]))
                    {
                        continue;
                    }

                    int start = i == 0 ? segmentStart : candidates[i - 1].Index;
                    float room = i == 0 ? firstRoom : restRoom;
                    float w = LineWidth(start, end);
                    if (w > room + Epsilon)
                    {
                        // Longer lines from earlier starts only get wider; a single overflowing piece still has to go somewhere,
                        // unless overflow-wrap breaks it, which greedy filling does.
                        if (i == j - 1 && _paragraph.Style.LineBreaking.OverflowWrap != OverflowWrap.Normal)
                        {
                            return null;
                        }

                        if (i < j - 1)
                        {
                            if (i > 0 && firstRoom > restRoom)
                            {
                                // A hanging indent: the segment's first line has more room, so it may still fit.
                                i = 1;
                                continue;
                            }

                            break;
                        }
                    }

                    double slack = Math.Max(0, room - w);
                    double c = cost[i] + (slack * slack);
                    if (c < cost[j])
                    {
                        cost[j] = c;
                        from[j] = i;
                    }
                }
            }

            List<int> segment = [];
            for (int j = n; j > 0; j = from[j])
            {
                segment.Add(candidates[j - 1].Index);
            }

            segment.Reverse();
            ends.AddRange(segment);
            segmentStart = candidates[^1].Index;
        }

        return ends;
    }

    /// <summary>Decides the line from <paramref name="start"/> to a chosen end, for a line <paramref name="width"/> wide.</summary>
    public LineDraft FillTo(int start, int end, float width)
    {
        _width = Room(width, start);
        LineBreak b = _paragraph.Breaks[FirstBreakAfter(end - 1)];
        bool hard = b.Index == end && b.IsMandatory && IsHardBreakAt(end - 1);
        bool hyphen = b.Index == end && ShowsHyphen(b);
        return Build(start, end, hard, hyphen);
    }

    /// <summary>Decides the line from <paramref name="start"/> to a chosen end, which may be an automatic hyphenation point.</summary>
    public LineDraft FillTo(int start, OptimalBreak end, float width)
    {
        _width = Room(width, start);
        return end.AutoHyphen ? Build(start, end.End, false, true, autoHyphen: true) : FillTo(start, end.End, width);
    }

    private int CountLines(float width)
    {
        int count = 0;
        for (int start = 0; start < _text.Length; count++)
        {
            start = Fill(start, width).End;
        }

        return count;
    }

    private int FirstBreakAfter(int start)
    {
        LineBreak[] breaks = _paragraph.Breaks;
        int lo = 0, hi = breaks.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (breaks[mid].Index <= start)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    private bool IsHardBreakAt(int i) => i >= 0 && i < _text.Length && IsHardBreakChar(_text[i]);

    private static bool IsHardBreakChar(char c) => c is '\n' or '\r' or '\u000B' or '\u000C' or '\u0085' or '\u2028' or '\u2029';

    /// <summary>Spaces that hang past the line's end (CSS <c>white-space: pre-wrap</c>): spaces, tabs and other space separators
    /// except the no-break ones.</summary>
    private static bool IsHangingSpace(char c) => c is ' ' or '\t' or '\u1680' or (>= '\u2000' and <= '\u2006') or (>= '\u2008' and <= '\u200A') or '\u205F' or '\u3000';

    /// <summary>The end of a line's content: its hard break and hanging spaces left out.</summary>
    private int ContentEnd(int start, int end)
    {
        int j = end;
        while (j > start && IsHardBreakChar(_text[j - 1]))
        {
            j--;
        }

        while (j > start && IsHangingSpace(_text[j - 1]))
        {
            j--;
        }

        return j;
    }

    /// <summary>The width of a line holding <c>[start, end)</c>, tabs and shaping again at unsafe ends included.</summary>
    public float Measure(int start, int end)
    {
        if (end <= start)
        {
            return 0;
        }

        // Pieces whose ends fall where shaping must be redone: replace their advances with the reshaped ones. Only the text
        // between an unsafe end and the nearest point the shaping marks safe changes, as HarfBuzz describes, so only that window
        // is shaped again, and lines through the same unsafe point share it.
        int[] runOf = _m.RunOf;
        ParagraphRun first = _paragraph.Runs[runOf[start]];
        ParagraphRun last = _paragraph.Runs[runOf[end - 1]];
        bool unsafeStart = first.Kind == RunKind.Text && start > first.Start && UnsafeAt(start);
        bool unsafeEnd = last.Kind == RunKind.Text && end < last.End && UnsafeAt(end);
        float startCorrection = 0, endCorrection = 0;
        if (unsafeStart || unsafeEnd)
        {
            int startWindow = unsafeStart ? SafeAfter(start, first == last ? end : first.End) : start;
            int endWindow = unsafeEnd ? SafeBefore(end, first == last ? start : last.Start) : end;
            if (first == last && unsafeStart && unsafeEnd && endWindow <= startWindow)
            {
                startCorrection = Correction(start, end);
            }
            else
            {
                if (unsafeStart)
                {
                    startCorrection = Correction(start, startWindow);
                }

                if (unsafeEnd)
                {
                    endCorrection = Correction(endWindow, end);
                }
            }
        }

        float width;
        if (_m.TabsBefore[end] == _m.TabsBefore[start])
        {
            width = _m.Width(start, end) + startCorrection;
        }
        else
        {
            width = MeasureTabbed(start, end, startCorrection);
        }

        width += endCorrection;
        if (_ruby is not null)
        {
            width += _ruby.Extra(start, end);
        }

        return width;
    }

    // Measure's walk over the tabs: a tab's stop is found from the pen as the line is drawn, with what ruby and shaping again
    // added before it. Its own method, so that lines without tabs do not pay for its locals.
    private float MeasureTabbed(int start, int end, float startCorrection)
    {
        List<RubyBox>? boxes = null;
        if (_ruby is not null)
        {
            _ruby.Boxes(start, end, boxes = []);
        }

        float pen = 0, added = startCorrection;
        int box = 0;
        float indent = IndentAt(start);
        int cur = start;
        for (int i = start; i < end; i++)
        {
            if (_text[i] == '\t')
            {
                pen += _m.Width(cur, i);
                while (boxes is not null && box < boxes.Count && boxes[box].End <= i)
                {
                    added += Math.Max(0, boxes[box++].Extra);
                }

                pen += TabAdvance(pen + added, i, end, indent);
                cur = i + 1;
            }
        }

        return pen + _m.Width(cur, end) + startCorrection;
    }

    /// <summary>The first point after <paramref name="start"/>, and before <paramref name="limit"/>, where the paragraph's
    /// shaping may break safely; <paramref name="limit"/> when there is none.</summary>
    private int SafeAfter(int start, int limit)
    {
        int i = start + 1;
        while (i < limit && NoWindowEdgeAt(i))
        {
            i++;
        }

        return i;
    }

    /// <summary>The last point before <paramref name="end"/>, and after <paramref name="limit"/>, where the paragraph's
    /// shaping may break safely; <paramref name="limit"/> when there is none.</summary>
    private int SafeBefore(int end, int limit)
    {
        int i = end - 1;
        while (i > limit && NoWindowEdgeAt(i))
        {
            i--;
        }

        return i;
    }

    /// <summary>The reshaped advance of a piece less the paragraph-shaped one.</summary>
    private float Correction(int start, int end)
    {
        float shaped = 0;
        for (int i = start; i < end; i++)
        {
            shaped += _m.Advance[i];
        }

        return Reshape(start, end).Advance - shaped;
    }

    /// <summary>Shapes a piece of a run again on its own, as HarfBuzz recommends at an unsafe break.</summary>
    private GlyphBuffer Reshape(int start, int end)
    {
        if (!_reshaped.TryGetValue((start, end), out GlyphBuffer? buffer))
        {
            ParagraphRun run = _paragraph.Runs[_m.RunOf[start]];
            buffer = new GlyphBuffer();
            TextShaper.ShapeRun(_text, start, end - start, run.Font, run.Properties, buffer);
            _reshaped[(start, end)] = buffer;
        }

        return buffer;
    }

    /// <summary>
    /// The advance of the tab at <paramref name="tab"/> with the pen at <paramref name="pen"/>: to the next tab stop, where the
    /// text up to the next tab (or <paramref name="limit"/>) starts, ends, centres or puts its first decimal separator by the
    /// stop's alignment; never backwards. Stops are measured from the box's start edge, <paramref name="indent"/> before the
    /// line's (<see cref="ParagraphStyle.TextIndent"/>).
    /// </summary>
    private float TabAdvance(float pen, int tab, int limit, float indent)
    {
        TabStop stop = NextTabStop(pen + indent);
        float position = stop.Position - indent;
        if (stop.Alignment == TabAlignment.Start)
        {
            return position - pen;
        }

        int end = tab + 1;
        while (end < limit && _text[end] != '\t')
        {
            end++;
        }

        float segment = _m.Width(tab + 1, end);
        float before = stop.Alignment switch
        {
            TabAlignment.End => segment,
            TabAlignment.Center => segment / 2,
            _ => DecimalOffset(tab + 1, end),
        };
        return Math.Max(0, position - before - pen);
    }

    /// <summary>The width from a segment's start to its first decimal separator (a full stop, comma or U+066B), or the whole
    /// segment when it has none.</summary>
    private float DecimalOffset(int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            if (_text[i] is '.' or ',' or '\u066B')
            {
                return _m.Width(start, i);
            }
        }

        return _m.Width(start, end);
    }

    private TabStop NextTabStop(float pen)
    {
        ParagraphStyle style = _paragraph.Style;
        if (style.TabStops is { } stops)
        {
            foreach (TabStop stop in stops.OrderBy(s => s.Position))
            {
                if (stop.Position > pen + Epsilon)
                {
                    return stop;
                }
            }
        }

        float interval = TabInterval();
        if (interval <= 0)
        {
            return new TabStop(pen);
        }

        // CSS Text 3: a tab advances to the next stop at least half a space away.
        float next = MathF.Floor(pen / interval) * interval + interval;
        if (next - pen < SpaceWidth() / 2)
        {
            next += interval;
        }

        return new TabStop(next);
    }

    private float TabInterval()
    {
        if (_tabInterval < 0)
        {
            ResolvedStyle d = _paragraph.Styles[0];
            _tabInterval = _paragraph.Style.TabSize * (SpaceWidth() + d.LetterSpacing + d.WordSpacing);
        }

        return _tabInterval;
    }

    private float SpaceWidth()
    {
        Font? font = _paragraph.Styles[0].Primary;
        if (font is not Font f)
        {
            return 0;
        }

        ushort space = f.Typeface.GetGlyph(' ');
        return f.GetAdvance(space);
    }

    /// <summary>The hyphen a line ending at a soft hyphen before <paramref name="end"/> shows, shaped in that character's run.</summary>
    private float HyphenWidth(int end) => HyphenGlyphs(end) is GlyphBuffer g ? g.Advance : 0;

    private GlyphBuffer? HyphenGlyphs(int end)
    {
        string? hyphen = _paragraph.Style.Hyphen;
        if (string.IsNullOrEmpty(hyphen) || end <= 0)
        {
            return null;
        }

        ParagraphRun run = _paragraph.Runs[_m.RunOf[end - 1]];
        Font font = run.Font;
        if (!_hyphens.TryGetValue(font, out var shaped))
        {
            string text = hyphen;
            if (text == "\u2010" && font.Typeface.GetGlyph(0x2010) == 0)
            {
                text = "-";
            }

            GlyphBuffer ltr = new();
            GlyphBuffer rtl = new();
            TextShaper.ShapeRun(text, 0, text.Length, font, run.Properties with { Direction = TextDirection.LeftToRight }, ltr);
            TextShaper.ShapeRun(text, 0, text.Length, font, run.Properties with { Direction = TextDirection.RightToLeft }, rtl);
            shaped = (ltr, rtl);
            _hyphens[font] = shaped;
        }

        return shaped is { } pair ? ((run.Level & 1) != 0 ? pair.Rtl : pair.Ltr) : null;
    }

    /// <summary>Builds the draft of the line <c>[start, end)</c>: pieces per run, level and style, glyphs shaped again where a break is
    /// unsafe, the hyphen of a taken soft hyphen, runs reordered (UAX #9 L1 and L2) and placed from x = 0.</summary>
    private LineDraft Build(int start, int end, bool hard, bool hyphen, bool autoHyphen = false)
    {
        BidiData bidi = _paragraph.Bidi;
        int paragraphLevel = bidi.ParagraphLevelAt(start);
        int length = end - start;
        byte[] levels = new byte[length];
        bidi.Levels.AsSpan(start, length).CopyTo(levels);
        if (length > 0)
        {
            BidiResolver.ApplyLineRule(bidi.Classes.AsSpan(start, length), levels, paragraphLevel);
        }

        int contentEnd = ContentEnd(start, end);
        List<RubyBox>? boxes = RubyBoxes(start, contentEnd, levels);
        List<DraftRuby>? rubies = boxes is null ? null : new(boxes.Count);
        List<DraftRun> pieces = rubies is null ? [] : new RubyPieces(rubies);
        float pen = 0;
        AddSegment(pieces, boxes, rubies, start, end, levels, hyphen, ref pen, start, contentEnd, paragraphLevel, IndentAt(start));
        float content = Measure(start, contentEnd) + (hyphen ? HyphenWidth(end) : 0);
        float trimmedMark = 0;
        if (Edges && contentEnd > start)
        {
            content -= TrimEdges(pieces, start, contentEnd, hyphen ? 0 : EndTrim(start, contentEnd, TextSpacingTrim.AllowEnd), content, out trimmedMark);
        }

        if (!hyphen && HangingEnd(start, contentEnd) is > 0 and float hung
            && (_paragraph.Style.HangingPunctuation == HangingPunctuation.ForceEnd || content > _width + Epsilon))
        {
            // The stop hangs past the line's end: alignment and justification leave it out, less what trimming took already.
            content -= hung - trimmedMark;
        }

        Reorder(pieces);
        float x = Place(pieces);
        (float ascent, float descent) = Stepped(LineMetrics(pieces, start, rubies));
        return new LineDraft
        {
            Start = start,
            End = end,
            HardBreak = hard,
            Runs = pieces,
            ContentWidth = content,
            HangWidth = Math.Max(0, x - content),
            Ascent = ascent,
            Descent = descent,
            ParagraphLevel = paragraphLevel,
            ContentEnd = contentEnd,
            AutoHyphen = autoHyphen,
        };
    }

    /// <summary>
    /// Trims a line's edges as East Asian spacing asks (<see cref="EdgeTrim"/>, and <paramref name="optional"/>, the closing
    /// punctuation <see cref="TextSpacingTrim.AllowEnd"/> trims when the line is otherwise too wide): moves the first glyph back
    /// and shortens the last. Returns how much narrower the line got.
    /// </summary>
    private float TrimEdges(List<DraftRun> pieces, int start, int contentEnd, float optional, float content, out float mark)
    {
        float head = StartTrim(start, contentEnd);
        float shift = _startShift;
        int last = ClusterBefore(contentEnd);
        mark = EndTrim(start, contentEnd, TextSpacingTrim.TrimEnd);
        float tail = mark + (_m.Autospace is { } a ? a[last] : 0);
        if (optional > 0 && content - head - tail > _width + Epsilon)
        {
            tail += optional;
            mark += optional;
        }

        if (shift != 0)
        {
            foreach (DraftRun piece in pieces)
            {
                int g = Array.IndexOf(piece.Clusters, start);
                if (start < piece.Start || start >= piece.Start + piece.Length || g < 0)
                {
                    continue;
                }

                if ((piece.Level & 1) != 0)
                {
                    // Right to left the line starts at the cluster's right side, after its visually last glyph.
                    g = Array.LastIndexOf(piece.Clusters, start);

                    // On a character grid a mark given its half back moves to the middle of its cells.
                    if (shift != head)
                    {
                        piece.Offsets[g] = piece.Offsets[g] with { X = piece.Offsets[g].X + shift - head };
                    }
                }
                else
                {
                    piece.Offsets[g] = piece.Upright ? piece.Offsets[g] with { Y = piece.Offsets[g].Y + shift } : piece.Offsets[g] with { X = piece.Offsets[g].X - shift };
                }

                piece.Advances[g] -= head;
                piece.Advance -= head;
                break;
            }
        }

        // Where the mark shares its cells with narrow text, that text moves as far as the mark does, and the rest of what the
        // cells grew by follows it.
        int sharesTo = Math.Min(_startSharesTo, last);
        if (sharesTo > start && shift != head)
        {
            MoveShared(pieces, start, sharesTo, head - shift);
        }

        if (tail > 0)
        {
            AddAfterCluster(pieces, 0, pieces.Count - 1, last, contentEnd, -tail);
        }

        return head + tail;
    }

    /// <summary>Moves the clusters after <paramref name="start"/>, up to the one at <paramref name="to"/>, forward by
    /// <paramref name="gap"/> without changing the line's width.</summary>
    private void MoveShared(List<DraftRun> pieces, int start, int to, float gap)
    {
        bool rightToLeft = false, mixed = false;
        foreach (DraftRun piece in pieces)
        {
            bool odd = (piece.Level & 1) != 0;
            if (start >= piece.Start && start < piece.Start + piece.Length)
            {
                rightToLeft = odd;
            }

            mixed |= odd && piece.Start <= to && piece.Start + piece.Length > start;
        }

        if (!mixed)
        {
            AddAfterCluster(pieces, 0, pieces.Count - 1, start, TextSegmenter.NextGraphemeBoundary(_text, start), gap);
            AddAfterCluster(pieces, 0, pieces.Count - 1, to, TextSegmenter.NextGraphemeBoundary(_text, to), -gap);
            return;
        }

        // Where a run goes right to left the advances lie the other way round, so the glyphs themselves move.
        foreach (DraftRun piece in pieces)
        {
            for (int g = 0; g < piece.Clusters.Length; g++)
            {
                if (piece.Clusters[g] > start && piece.Clusters[g] <= to)
                {
                    piece.Offsets[g] = piece.Offsets[g] with { X = piece.Offsets[g].X + (rightToLeft ? -gap : gap) };
                }
            }
        }
    }

    /// <summary>The ruby boxes wholly inside <c>[start, contentEnd)</c>, or null for none; each box's text takes the level of its
    /// first character in <paramref name="levels"/> (which starts at <paramref name="start"/>), so a base stays in one bidi run.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private List<RubyBox>? RubyBoxes(int start, int contentEnd, byte[] levels)
    {
        if (_ruby is null)
        {
            return null;
        }

        List<RubyBox> boxes = [];
        _ruby.Boxes(start, contentEnd, boxes);
        if (boxes.Count == 0)
        {
            return null;
        }

        foreach (RubyBox box in boxes)
        {
            levels.AsSpan(box.Start - start, box.End - box.Start).Fill(levels[box.Start - start]);
        }

        return boxes;
    }

    /// <summary>
    /// Adds the pieces of the text <c>[start, end)</c> in logical order, <paramref name="levels"/> (from <paramref name="start"/>)
    /// giving their bidi levels, and spaces the ruby bases of <paramref name="boxes"/> into <paramref name="rubies"/>.
    /// <paramref name="lineStart"/> and <paramref name="contentEnd"/> are the line's edges for ruby overhang, -1 where the segment
    /// does not touch that edge; its tabs count from <paramref name="tabIndent"/>, the line's indent.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddSegment(List<DraftRun> pieces, List<RubyBox>? boxes, List<DraftRuby>? rubies, int start, int end, byte[] levels, bool hyphen, ref float pen, int lineStart, int contentEnd, int paragraphLevel, float tabIndent)
    {
        int i = start;
        int nextBox = 0, boxFirst = 0;
        bool cutBefore = false;
        while (i < end)
        {
            ParagraphRun run = _paragraph.Runs[_m.RunOf[i]];
            int pieceEnd = Math.Min(run.End, end);
            bool cut = false;
            if (boxes is not null && nextBox < boxes.Count)
            {
                // Pieces end at ruby bases' edges, without shaping again there, so each base has pieces of its own.
                RubyBox box = boxes[nextBox];
                if (i == box.Start)
                {
                    boxFirst = pieces.Count;
                }

                int edge = i < box.Start ? box.Start : box.End;
                if (edge < pieceEnd)
                {
                    pieceEnd = edge;
                    cut = true;
                }
            }

            byte level = levels[i - start];
            int j = i + 1;
            while (j < pieceEnd && levels[j - start] == level)
            {
                j++;
            }

            cut &= j == pieceEnd;
            pieceEnd = j;
            // A tab aligns the text up to the line's content end, as Measure has it, not the spaces that hang past it.
            int lineEnd = run.Kind == RunKind.Tab && contentEnd >= 0 ? contentEnd : end;
            AddPieces(pieces, run, i, pieceEnd, level, ref pen, hyphen && pieceEnd == end && run.Kind == RunKind.Text ? HyphenGlyphs(end) : null, lineEnd, tabIndent, cutBefore, cut);
            cutBefore = cut;
            i = pieceEnd;
            if (boxes is not null && nextBox < boxes.Count && i == boxes[nextBox].End)
            {
                rubies!.Add(SpaceBase(boxes[nextBox], pieces, boxFirst, ref pen, lineStart, contentEnd, paragraphLevel));
                nextBox++;
            }
        }
    }

    /// <summary>UAX #9 L2: reverses each sequence of pieces at or above each odd level, highest first.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Reorder(List<DraftRun> pieces)
    {
        if (pieces.Count > 1)
        {
            int highest = pieces.Max(p => p.Level);
            int lowestOdd = pieces.Min(p => p.Level) | 1;
            for (int level = highest; level >= lowestOdd; level--)
            {
                for (int a = 0; a < pieces.Count; a++)
                {
                    if (pieces[a].Level < level)
                    {
                        continue;
                    }

                    int b = a;
                    while (b < pieces.Count && pieces[b].Level >= level)
                    {
                        b++;
                    }

                    pieces.Reverse(a, b - a);
                    a = b;
                }
            }
        }
    }

    /// <summary>Places pieces in visual order from x = 0 and returns where the last ends.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Place(List<DraftRun> pieces)
    {
        float x = 0;
        foreach (DraftRun piece in pieces)
        {
            piece.X = x;
            x += piece.Advance;
        }

        return x;
    }

    /// <summary>
    /// Spreads a ruby base, whose pieces are <paramref name="first"/> to the last of <paramref name="pieces"/>, to its box's width
    /// by the annotation's alignment: the gap right of each grapheme cluster on that cluster's visually last glyph, the gap at
    /// the box's left edge before the leftmost piece's first glyph. An inter-character column's room goes right of the base.
    /// </summary>
    private DraftRuby SpaceBase(RubyBox box, List<DraftRun> pieces, int first, ref float pen, int lineStart, int contentEnd, int paragraphLevel)
    {
        RubyTable ruby = _ruby!;
        int last = pieces.Count - 1;
        int level = pieces[first].Level;
        bool rtl = (level & 1) != 0;
        bool lineRtl = (paragraphLevel & 1) != 0;
        bool atStart = box.Start == lineStart, atEnd = box.End == contentEnd;
        bool atLeft = lineRtl ? atEnd : atStart, atRight = lineRtl ? atStart : atEnd;
        DraftRun anchor = rtl ? pieces[last] : pieces[first];
        float free = box.Width - box.Base;
        if (free > Epsilon)
        {
            List<int> starts = _order ??= [];
            starts.Clear();
            for (int g = box.Start; g < box.End; g = TextSegmenter.NextGraphemeBoundary(_text, g))
            {
                starts.Add(g);
            }

            int n = starts.Count;
            Span<float> gaps = n < 32 ? stackalloc float[n + 1] : new float[n + 1];
            if (ruby.Entries[box.First].Column)
            {
                gaps.Clear();
                gaps[n] = free;
            }
            else
            {
                RubyTable.Gaps(gaps, n, free, ruby.Annotations[box.First].Align, atLeft, atRight);
            }

            for (int k = 0; k < n; k++)
            {
                float gap = gaps[(rtl ? n - 1 - k : k) + 1];
                if (gap != 0)
                {
                    AddAfterCluster(pieces, first, last, starts[k], k + 1 < n ? starts[k + 1] : box.End, gap);
                }
            }

            if (gaps[0] != 0)
            {
                float lead = gaps[0];
                if (anchor.Glyphs.Length > 0)
                {
                    anchor.Advances[0] += lead;
                    if (anchor.Upright)
                    {
                        anchor.Offsets[0].Y -= lead;
                    }
                    else
                    {
                        anchor.Offsets[0].X += lead;
                    }
                }

                anchor.Advance += lead;
            }

            pen += free;
        }

        return new DraftRuby { Box = box, Anchor = anchor, Level = level, AtLeft = atLeft, AtRight = atRight };
    }

    /// <summary>Adds space right of the grapheme cluster <c>[start, end)</c>: to its visually last glyph in the piece holding it
    /// (the ligature's glyph when it has none of its own), or to a glyphless piece's advance.</summary>
    private static void AddAfterCluster(List<DraftRun> pieces, int first, int last, int start, int end, float gap)
    {
        for (int p = first; p <= last; p++)
        {
            DraftRun piece = pieces[p];
            if (start < piece.Start || start >= piece.Start + piece.Length)
            {
                continue;
            }

            int glyph = -1, ligature = -1, ligatureCluster = int.MinValue;
            for (int g = 0; g < piece.Clusters.Length; g++)
            {
                int c = piece.Clusters[g];
                if (c >= start && c < end)
                {
                    glyph = g;
                }
                else if (c < start && c >= ligatureCluster)
                {
                    (ligature, ligatureCluster) = (g, c);
                }
            }

            glyph = glyph >= 0 ? glyph : ligature;
            if (glyph >= 0)
            {
                piece.Advances[glyph] += gap;
            }

            piece.Advance += gap;
            return;
        }
    }

    /// <summary>
    /// Adds the pieces of the segment <c>[start, end)</c> of a run (one line, one bidi level) in logical order: one piece, or for
    /// a text run whose style changes inside the segment, one piece per style. The segment is shaped as one, so kerning and
    /// ligatures carry across a color change; a glyph cluster that crosses a style change (a ligature) takes the style of its
    /// first character. The hyphen goes on the last piece.
    /// </summary>
    private void AddPieces(List<DraftRun> pieces, ParagraphRun run, int start, int end, int level, ref float pen, GlyphBuffer? hyphen, int lineEnd, float tabIndent, bool keepStart = false, bool keepEnd = false)
    {
        if (run.Kind != RunKind.Text)
        {
            float boxAdvance = run.Kind switch
            {
                RunKind.Placeholder => _paragraph.RichText.Placeholders[run.Placeholder].Width + _m.Spacing[start] + _m.LeadAt(start),
                RunKind.Tab => TabAdvance(pen, start, lineEnd, tabIndent),
                _ => 0,
            };
            pen += boxAdvance;
            pieces.Add(Piece(run, start, end, level, [], [], [], [], boxAdvance));
            return;
        }

        // A ruby base's edge cuts the run's glyphs as they are (keepStart, keepEnd), as Measure measures them.
        bool again = (start > run.Start && !keepStart && UnsafeAt(start)) || (end < run.End && !keepEnd && UnsafeAt(end));
        GlyphBuffer buffer = again ? Reshape(start, end) : run.Glyphs!;
        bool rtl = (run.Level & 1) != 0;

        // The segment's glyphs in visual order, in a list the builder reuses; whether their clusters run one way (up in
        // left-to-right runs, down in right-to-left ones), as they do unless the shaping keeps clusters per character.
        List<int> order = _order ??= [];
        order.Clear();
        int first = end;
        int previous = rtl ? int.MaxValue : int.MinValue;
        bool monotone = true;
        ReadOnlySpan<int> bufferClusters = buffer.Clusters;
        (int glyph, int glyphEnd) = GlyphRange(run, bufferClusters, start, end);
        for (int g = glyph; g < glyphEnd; g++)
        {
            int c = bufferClusters[g];
            if (c >= start && c < end)
            {
                order.Add(g);
                first = Math.Min(first, c);
                monotone &= rtl ? c <= previous : c >= previous;
                previous = c;
            }
        }

        ReadOnlySpan<int> all = CollectionsMarshal.AsSpan(order);
        if (run.StyleBreaks is int[] styleBreaks && StyleCuts(styleBreaks, bufferClusters, all, start, end, first) is List<int> cuts)
        {
            AddStyledPieces(pieces, run, buffer, all, monotone, cuts, start, end, level, ref pen, hyphen, lineEnd);
            return;
        }

        pieces.Add(TextPiece(run, buffer, all, monotone, start, end, level, ref pen, hyphen, lineEnd));
    }

    /// <summary>The glyphs that may hold clusters of <c>[start, end)</c>: found by halving where clusters run one way, as they
    /// do at the monotone cluster levels, so a line costs its own glyphs and not its run's.</summary>
    private static (int Start, int End) GlyphRange(ParagraphRun run, ReadOnlySpan<int> clusters, int start, int end)
    {
        if (clusters.Length == 0 || run.Properties.ClusterLevel == ClusterLevel.Characters)
        {
            return (0, clusters.Length);
        }

        if (clusters[0] <= clusters[^1])
        {
            return (FirstAtLeast(clusters, start), FirstAtLeast(clusters, end));
        }

        return (FirstAtMost(clusters, end - 1), FirstAtMost(clusters, start - 1));

        static int FirstAtLeast(ReadOnlySpan<int> clusters, int bound)
        {
            int lo = 0, hi = clusters.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) >>> 1;
                if (clusters[mid] >= bound)
                {
                    hi = mid;
                }
                else
                {
                    lo = mid + 1;
                }
            }

            return lo;
        }

        static int FirstAtMost(ReadOnlySpan<int> clusters, int bound)
        {
            int lo = 0, hi = clusters.Length;
            while (lo < hi)
            {
                int mid = (lo + hi) >>> 1;
                if (clusters[mid] <= bound)
                {
                    hi = mid;
                }
                else
                {
                    lo = mid + 1;
                }
            }

            return lo;
        }
    }

    /// <summary>Adds one piece per style range of a segment, <paramref name="cuts"/> apart, in logical order.</summary>
    private void AddStyledPieces(List<DraftRun> pieces, ParagraphRun run, GlyphBuffer buffer, ReadOnlySpan<int> all, bool monotone, List<int> cuts, int start, int end, int level, ref float pen, GlyphBuffer? hyphen, int lineEnd)
    {
        ReadOnlySpan<int> clusters = buffer.Clusters;
        if (monotone)
        {
            // Each piece's glyphs are a slice of the visual order: from the left in left-to-right runs, from the right in
            // right-to-left ones.
            bool rtl = (run.Level & 1) != 0;
            int o = rtl ? all.Length : 0;
            for (int p = 0; p <= cuts.Count; p++)
            {
                int pieceStart = p == 0 ? start : cuts[p - 1];
                int pieceEnd = p == cuts.Count ? end : cuts[p];
                int from = o;
                if (rtl)
                {
                    while (o > 0 && clusters[all[o - 1]] < pieceEnd)
                    {
                        o--;
                    }
                }
                else
                {
                    while (o < all.Length && clusters[all[o]] < pieceEnd)
                    {
                        o++;
                    }
                }

                ReadOnlySpan<int> slice = rtl ? all[o..from] : all[from..o];
                pieces.Add(TextPiece(run, buffer, slice, true, pieceStart, pieceEnd, level, ref pen, p == cuts.Count ? hyphen : null, lineEnd));
            }

            return;
        }

        // Clusters in no order: each glyph goes to the piece whose range holds its cluster, keeping the visual order.
        List<int>[] parts = new List<int>[cuts.Count + 1];
        for (int p = 0; p < parts.Length; p++)
        {
            parts[p] = [];
        }

        foreach (int g in all)
        {
            int c = clusters[g];
            int p = 0;
            while (p < cuts.Count && cuts[p] <= c)
            {
                p++;
            }

            parts[p].Add(g);
        }

        for (int p = 0; p < parts.Length; p++)
        {
            int pieceStart = p == 0 ? start : cuts[p - 1];
            int pieceEnd = p == cuts.Count ? end : cuts[p];
            pieces.Add(TextPiece(run, buffer, CollectionsMarshal.AsSpan(parts[p]), false, pieceStart, pieceEnd, level, ref pen, p == cuts.Count ? hyphen : null, lineEnd));
        }
    }

    /// <summary>
    /// Where a segment's pieces after its first start: each style change inside <c>(start, end)</c> moved to the first glyph
    /// cluster at or after it, so no cluster is split; changes that land on one cluster, or before the segment's first cluster
    /// <paramref name="first"/>, are taken once or not at all. Null when there are none.
    /// </summary>
    private static List<int>? StyleCuts(int[] styleBreaks, ReadOnlySpan<int> clusters, ReadOnlySpan<int> order, int start, int end, int first)
    {
        List<int>? cuts = null;
        foreach (int b in styleBreaks)
        {
            if (b <= start)
            {
                continue;
            }

            if (b >= end)
            {
                break;
            }

            int cut = end;
            foreach (int g in order)
            {
                int c = clusters[g];
                if (c >= b && c < cut)
                {
                    cut = c;
                }
            }

            if (cut < end && cut > first && (cuts is null || cut > cuts[^1]))
            {
                (cuts ??= []).Add(cut);
            }
        }

        return cuts;
    }

    /// <summary>A text piece of the glyphs <paramref name="order"/> of <paramref name="buffer"/> (in visual order, their clusters
    /// <paramref name="monotone"/> or not), with the letter and word spacing in their advances and the hyphen, if any, at the
    /// logical end.</summary>
    private DraftRun TextPiece(ParagraphRun run, GlyphBuffer buffer, ReadOnlySpan<int> order, bool monotone, int start, int end, int level, ref float pen, GlyphBuffer? hyphen, int lineEnd)
    {
        bool rtl = (run.Level & 1) != 0;
        int n = order.Length;
        int h = hyphen?.Count ?? 0;
        ushort[] glyphs = new ushort[n + h];
        int[] clusters = new int[n + h];
        float[] advances = new float[n + h];
        Vector2[] offsets = new Vector2[n + h];
        float advance = 0;
        int at = 0;
        if (hyphen is not null && rtl)
        {
            advance += PutGlyphs(hyphen, lineEnd - 1, glyphs, clusters, advances, offsets, 0);
            at = h;
        }

        // Spacing goes on the logically last glyph of each cluster: the visually last in left-to-right runs, the visually
        // first in right-to-left ones. Clusters that run one way keep a cluster's glyphs together, so its neighbor tells.
        ReadOnlySpan<int> bufferClusters = buffer.Clusters;
        ReadOnlySpan<GlyphPosition> positions = buffer.Positions;
        ReadOnlySpan<ushort> ids = buffer.GlyphIds;
        float[]? extraOf = monotone ? null : ScatteredSpacing(bufferClusters, order, rtl);
        for (int o = 0; o < n; o++)
        {
            int g = order[o];
            int c = bufferClusters[g];
            float extra;
            if (extraOf is not null)
            {
                extra = extraOf[o];
            }
            else
            {
                bool logicallyLast = rtl ? o == 0 || bufferClusters[order[o - 1]] != c : o == n - 1 || bufferClusters[order[o + 1]] != c;
                extra = logicallyLast ? _m.Spacing[c] : 0;
            }

            GlyphPosition p = positions[g];
            float along = (run.Upright ? -p.YAdvance : p.XAdvance) + extra;
            Vector2 offset = new(p.XOffset, p.YOffset);
            if (rtl)
            {
                // Right to left the spacing after a cluster lies left of all of it: its first glyph moves along the line with the
                // rest, or a mark before its letter would stay behind. The space before the cluster lies right of its last glyph.
                if (extra != 0)
                {
                    offset = run.Upright ? offset with { Y = offset.Y - extra } : offset with { X = offset.X + extra };
                }

                if (_m.Lead is { } after && after[c] != 0 && (o == n - 1 || bufferClusters[order[o + 1]] != c))
                {
                    along += after[c];
                }
            }
            else if (_m.Lead is { } leads && leads[c] != 0 && (o == 0 || bufferClusters[order[o - 1]] != c))
            {
                // The space before the cluster goes on its first glyph: the glyph moves along the line and its advance grows.
                along += leads[c];
                offset = run.Upright ? offset with { Y = offset.Y - leads[c] } : offset with { X = offset.X + leads[c] };
            }

            glyphs[at] = ids[g];
            clusters[at] = c;
            advances[at] = along;
            offsets[at] = offset;
            advance += along;
            at++;
        }

        if (hyphen is not null && !rtl)
        {
            advance += PutGlyphs(hyphen, lineEnd - 1, glyphs, clusters, advances, offsets, at);
        }

        pen += advance;
        return Piece(run, start, end, level, glyphs, clusters, advances, offsets, advance);
    }

    /// <summary>The spacing of each glyph of <paramref name="order"/> when a cluster's glyphs may be apart: on the first glyph
    /// of each cluster met from the logical end.</summary>
    private float[] ScatteredSpacing(ReadOnlySpan<int> clusters, ReadOnlySpan<int> order, bool rtl)
    {
        HashSet<int> spaced = [];
        float[] extraOf = new float[order.Length];
        for (int o = 0; o < order.Length; o++)
        {
            int idx = rtl ? o : order.Length - 1 - o;
            int c = clusters[order[idx]];
            if (spaced.Add(c))
            {
                extraOf[idx] = _m.Spacing[c];
            }
        }

        return extraOf;
    }

    /// <summary>Writes a shaped string's glyphs (a hyphen) at <paramref name="at"/>, all in one cluster, and returns their advance.</summary>
    private static float PutGlyphs(GlyphBuffer buffer, int cluster, ushort[] glyphs, int[] clusters, float[] advances, Vector2[] offsets, int at)
    {
        float advance = 0;
        for (int g = 0; g < buffer.Count; g++)
        {
            GlyphPosition p = buffer.Positions[g];
            glyphs[at + g] = buffer.GlyphIds[g];
            clusters[at + g] = cluster;
            advances[at + g] = p.XAdvance;
            offsets[at + g] = new Vector2(p.XOffset, p.YOffset);
            advance += p.XAdvance;
        }

        return advance;
    }

    private DraftRun Piece(ParagraphRun run, int start, int end, int level, ushort[] glyphs, int[] clusters, float[] advances, Vector2[] offsets, float advance) => new()
    {
        Kind = run.Kind,
        Start = start,
        Length = end - start,
        Level = level,
        Style = _paragraph.RichText.SpanAt(start) + 1,
        Font = run.Font,
        Glyphs = glyphs,
        Clusters = clusters,
        Advances = advances,
        Offsets = offsets,
        Advance = advance,
        Placeholder = run.Placeholder,
        Script = run.Script,
        Language = _paragraph.Styles[run.Style].Language,
        Upright = run.Upright,
    };

    /// <summary>
    /// The line box above and below the baseline (CSS Inline Layout 3): the root inline box (the paragraph's default style, the
    /// strut CSS gives every line), the <see cref="ParagraphStyle.Strut"/>, and each run's inline box, moved by its baseline
    /// shift; placeholders by their alignment, those aligned to the line box's top or bottom stretching it last; ruby where
    /// it reaches past them. With <see cref="Strut.Force"/> the strut alone sets the line box.
    /// </summary>
    private (float Ascent, float Descent) LineMetrics(List<DraftRun> pieces, int start, List<DraftRuby>? rubies)
    {
        float top, bottom;
        (top, bottom) = RootBox();
        if (StrutBox() is (float StrutTop, float StrutBottom) strut)
        {
            if (_paragraph.Style.Strut!.Force)
            {
                return (-strut.StrutTop, strut.StrutBottom);
            }

            top = Math.Min(top, strut.StrutTop);
            bottom = Math.Max(bottom, strut.StrutBottom);
        }

        List<Placeholder> stretching = [];
        foreach (DraftRun piece in pieces)
        {
            ResolvedStyle style = _paragraph.Styles[piece.Style];
            float t, b;
            if (piece.Kind == RunKind.Placeholder)
            {
                Placeholder box = _paragraph.RichText.Placeholders[piece.Placeholder];
                if (box.Alignment is PlaceholderAlignment.Top or PlaceholderAlignment.Bottom)
                {
                    stretching.Add(box);
                    continue;
                }

                (t, b) = PlaceholderBox(box);
            }
            else
            {
                (t, b) = Box(piece.Font, style.LineHeight);
            }

            t += style.BaselineShift;
            b += style.BaselineShift;
            top = Math.Min(top, t);
            bottom = Math.Max(bottom, b);
        }

        if (rubies is not null)
        {
            // The line grows for ruby its box does not already hold.
            foreach (DraftRuby ruby in rubies)
            {
                for (int a = ruby.Box.First; a <= ruby.Box.Last; a++)
                {
                    RubyTable.Entry e = _ruby!.Entries[a];
                    top = Math.Min(top, e.Top);
                    bottom = Math.Max(bottom, e.Bottom);
                }
            }
        }

        if (_paragraph.Emphasis is { } emphasis)
        {
            // And for emphasis marks, outside the ruby on their side.
            foreach (DraftRun piece in pieces)
            {
                if (piece.Kind == RunKind.Text && emphasis.ByStyle[piece.Style] is { } mark)
                {
                    int end = piece.Start + piece.Length;
                    for (int c = piece.Start; c < end; c = NextMarkCluster(c))
                    {
                        if (TakesMark(c))
                        {
                            float edge = MarkEdge(c, NextMarkCluster(c), mark.Over, piece.Style, rubies);
                            top = Math.Min(top, mark.Over ? edge - mark.Thickness : top);
                            bottom = Math.Max(bottom, mark.Over ? bottom : edge + mark.Thickness);
                        }
                    }
                }
            }
        }

        float ascent = -top, descent = bottom;
        foreach (Placeholder box in stretching)
        {
            if (box.Height > ascent + descent)
            {
                if (box.Alignment == PlaceholderAlignment.Top)
                {
                    descent = box.Height - ascent;
                }
                else
                {
                    ascent = box.Height - descent;
                }
            }
        }

        return (ascent, descent);
    }

    /// <summary>
    /// A line box rounded up to a whole number of <see cref="ParagraphStyle.LineHeightStep"/>s, the extra split evenly above and
    /// below; unchanged without a step. A line already a whole number of steps tall keeps its height.
    /// </summary>
    private (float Ascent, float Descent) Stepped((float Ascent, float Descent) box)
    {
        if (_paragraph.Style.LineHeightStep is not float step)
        {
            return box;
        }

        float height = box.Ascent + box.Descent;
        float extra = (MathF.Ceiling((height / step) - 1e-4f) * step) - height;
        return extra > 0 ? (box.Ascent + (extra / 2), box.Descent + (extra / 2)) : box;
    }

    /// <summary>The root inline box: the default style's primary font and line height.</summary>
    private (float Top, float Bottom) RootBox()
    {
        ResolvedStyle root = _paragraph.Styles[0];
        return root.Primary is Font f ? Box(f, root.LineHeight) : (0, 0);
    }

    private (float StrutTop, float StrutBottom)? StrutBox()
    {
        if (_paragraph.Style.Strut is not Strut strut)
        {
            return null;
        }

        ResolvedStyle root = _paragraph.Styles[0];
        IReadOnlyList<FontFamily> families = strut.FontFamilies ?? root.Families;
        if (families.Count == 0)
        {
            return null;
        }

        FontMatch match = families[0].Match(strut.FontStyle ?? root.FontStyle);
        Font font = new(match.Typeface, strut.Size ?? root.Size) { Synthesis = match.Synthesis };
        return Box(font, strut.LineHeight);
    }

    /// <summary>Whether lines run vertically.</summary>
    private bool Vertical => _paragraph.Style.WritingMode != WritingMode.HorizontalTb;

    /// <summary>Whether vertical lines align on the central baseline (CSS's for mixed and upright text) rather than the alphabetic.</summary>
    private bool Central => Vertical && _paragraph.Style.TextOrientation != TextOrientation.Sideways;

    /// <summary>An inline box on the line's baseline: <see cref="InlineBox"/>, or about the central baseline in vertical lines.</summary>
    private (float Top, float Bottom) Box(Font font, LineHeight lineHeight) => Central ? CentralBox(font, lineHeight) : InlineBox(font, lineHeight);

    /// <summary>An inline box about the central baseline: the font's rounded ascent and descent split evenly on each side (the
    /// over half rounded down), then the leading as <see cref="InlineBox"/> splits it.</summary>
    internal static (float Top, float Bottom) CentralBox(Font font, LineHeight lineHeight)
    {
        (float a, float d, float gap) = Rounded(font);
        float over = MathF.Floor((a + d) / 2), under = a + d - over;
        float height = lineHeight.Kind switch
        {
            LineHeightKind.Multiple => LayoutUnit(lineHeight.Value * font.Size),
            LineHeightKind.Absolute => LayoutUnit(lineHeight.Value),
            _ => a + d + gap,
        };
        float leading = height - (a + d);
        float half = MathF.Floor(leading / 2);
        return (-(over + half), under + (leading - half));
    }

    /// <summary>The top of a placeholder's box on a line with the given top, baseline (moved by the style's shift) and bottom.</summary>
    /// <summary>A placeholder's top, or in vertical lines its physical left.</summary>
    private float PlaceholderBoxTop(Placeholder box, float top, float baseline, float thickness, float blockSize)
    {
        float boxTop = PlaceholderTop(box, top, baseline, top + thickness);
        return Vertical ? ToPhysical(boxTop + box.Height, top, thickness, blockSize) : boxTop;
    }

    private float PlaceholderTop(Placeholder box, float top, float baseline, float bottom) => box.Alignment switch
    {
        PlaceholderAlignment.Top => top,
        PlaceholderAlignment.Bottom => bottom - box.Height,
        _ => baseline + PlaceholderBox(box).Top,
    };

    /// <summary>The widths CSS calls min-content and max-content: the widest piece between break opportunities (with its
    /// hyphen; grapheme clusters with <see cref="OverflowWrap.Anywhere"/>), and the widest line between hard breaks.</summary>
    public (float Min, float Max) IntrinsicWidths()
    {
        float min = 0, max = 0;
        int start = 0;
        int lineStart = 0;
        bool anywhere = _paragraph.Style.LineBreaking.OverflowWrap == OverflowWrap.Anywhere;
        foreach (LineBreak b in _paragraph.Breaks)
        {
            if (anywhere)
            {
                for (int g = start; g < b.Index; g = NextBreakableGrapheme(g))
                {
                    int next = NextBreakableGrapheme(g);
                    int content = ContentEnd(g, next);
                    min = Math.Max(min, Measure(g, content) + AtLineStart(g, content) + IndentAt(g));
                }
            }
            else
            {
                int content = ContentEnd(start, b.Index);
                min = Math.Max(min, Measure(start, content) + AtLineStart(start, content) + (b.IsSoftHyphen && !b.IsMandatory ? HyphenWidth(b.Index) : 0) + IndentAt(start));
            }

            start = b.Index;
            if (b.IsMandatory)
            {
                max = Math.Max(max, Measure(lineStart, ContentEnd(lineStart, b.Index)) + IndentAt(lineStart));
                lineStart = b.Index;
            }
        }

        if (lineStart < _text.Length)
        {
            max = Math.Max(max, Measure(lineStart, ContentEnd(lineStart, _text.Length)) + IndentAt(lineStart));
        }

        // Negative letter spacing can make a whole line narrower than its widest piece; max-content is never below min-content,
        // as Blink clamps it.
        return (min, Math.Max(min, max));
    }

    /// <summary>What a piece is wider by where it starts a line: a mark trimmed against the one before it gets that back.</summary>
    private float AtLineStart(int start, int contentEnd) =>
        (_paragraph.Style.SpacingTrim & TextSpacingTrim.TrimAdjacent) != 0 ? Math.Max(0, -StartTrim(start, contentEnd)) : 0;

    /// <summary>A placeholder's box relative to the baseline, for the alignments that hang off the baseline.</summary>
    private (float Top, float Bottom) PlaceholderBox(Placeholder box) => box.Alignment switch
    {
        PlaceholderAlignment.Baseline => (-box.BaselineOffset, box.Height - box.BaselineOffset),
        PlaceholderAlignment.AboveBaseline => (-box.Height, 0),
        PlaceholderAlignment.BelowBaseline => (0, box.Height),

        // CSS vertical-align: middle: the box's middle half the root font's x-height above the baseline.
        _ => (-(RootXHeight() / 2) - (box.Height / 2), -(RootXHeight() / 2) + (box.Height / 2)),
    };

    private float RootXHeight() => _paragraph.Styles[0].Primary is Font f ? f.Extents.XHeight : 0;

    /// <summary>
    /// A text inline box relative to the baseline: the font's ascent and descent rounded to whole units, as browsers round them,
    /// then the half-leading from the line height, the top half rounded down; a computed line height is floored to 1/64 unit,
    /// browsers' layout unit, so stacked lines do not drift. <see cref="LineHeight.Normal"/> adds the font's rounded line gap.
    /// </summary>
    internal static (float Top, float Bottom) InlineBox(Font font, LineHeight lineHeight)
    {
        (float a, float d, float gap) = Rounded(font);
        float height = lineHeight.Kind switch
        {
            LineHeightKind.Multiple => LayoutUnit(lineHeight.Value * font.Size),
            LineHeightKind.Absolute => LayoutUnit(lineHeight.Value),
            _ => a + d + gap,
        };
        float leading = height - (a + d);
        float half = MathF.Floor(leading / 2);
        return (-(a + half), d + (leading - half));
    }

    /// <summary>A font's ascent, descent and line gap rounded to whole units, as browsers keep them.</summary>
    internal static (float Ascent, float Descent, float LineGap) Rounded(Font font)
    {
        FontExtents e = font.Extents;
        return (MathF.Floor(e.Ascent + 0.5f), MathF.Floor(-e.Descent + 0.5f), MathF.Floor(e.LineGap + 0.5f));
    }

    /// <summary>A length floored to 1/64, browsers' layout unit.</summary>
    internal static float LayoutUnit(float value) => MathF.Floor(value * 64) / 64;

    /// <summary>Places a draft: its content starts at the start edge (left, or right in right-to-left paragraphs), moved in by
    /// its <see cref="ParagraphStyle.TextIndent"/>, its top at <paramref name="top"/>.</summary>
    public TextLine Finish(LineDraft draft, float width, float top, bool trimTop = false, bool trimBottom = false, float blockSize = float.NaN)
    {
        // CSS text-box-trim: the first line's box starts at the root font's ascent, the last one's ends at its descent.
        float lineAscent = draft.Ascent, lineDescent = draft.Descent;
        if ((trimTop || trimBottom) && _paragraph.Styles[0].Primary is Font root)
        {
            (float a, float d, _) = Rounded(root);
            lineAscent = trimTop ? a : lineAscent;
            lineDescent = trimBottom ? d : lineDescent;
        }

        bool rtl = (draft.ParagraphLevel & 1) != 0;
        // The room beside the indent, which lies left of it in left-to-right paragraphs and right of it in right-to-left ones.
        float indent = IndentAt(draft.Start);
        float boxWidth = float.IsFinite(width) ? Less(width, indent) : draft.ContentWidth;

        // Alignment: the last line and lines before a hard break use AlignLast (unless JustifyLineBreaks justifies the latter);
        // justified lines stretch from the start edge.
        bool last = AlignsLast(draft.End, draft.HardBreak);
        TextAlignLast alignment = Alignment(last);
        Dictionary<(DraftRun, int), float>? expansion = null;
        Dictionary<DraftRun, List<Tatweels>>? tatweels = null;
        float contentWidth = draft.ContentWidth;
        float free = boxWidth - draft.ContentWidth;
        // Optimal filling may have chosen a justified line whose spaces shrink (OptimalLineOptions.ShrinkSpaces); with
        // ParagraphStyle.SpaceShrink, any filling may have, up to its limit, and a last line shrinks too but never stretches.
        bool spaceShrink = _paragraph.Style.SpaceShrink > 0;
        bool shrink = free < -Epsilon && float.IsFinite(width) && (spaceShrink
            ? CanShrink(last) && -free <= (_paragraph.Style.SpaceShrink * ShrinkableSpaces(draft.Start, draft.ContentEnd).Width) + Epsilon
            : _paragraph.Style.LineFill == LineFill.Optimal && _paragraph.Style.OptimalLines is { ShrinkSpaces: true } && alignment == TextAlignLast.Justify);
        if (!shrink && free < -Epsilon && float.IsFinite(width) && _paragraph.Style.PunctuationShrink > 0 && Justifies(last) && !draft.Spliced)
        {
            // ParagraphStyle.PunctuationShrink: the punctuation gives up its share of the overflow, the word spaces the rest.
            List<(int Cluster, float Before, float After)> compressed = [];
            float spaces = SpaceShrinkLimit(draft.Start, draft.ContentEnd);
            float punctuation = CompressiblePunctuation(draft.Start, draft.ContentEnd, compressed);
            if (punctuation > 0 && -free <= spaces + punctuation + Epsilon)
            {
                float ratio = Math.Min(1, -free / (spaces + punctuation));
                expansion = spaces > 0 ? Justify(draft, -spaces * ratio, out tatweels, shrinkOnly: true) ?? [] : [];
                Compress(draft, compressed, ratio, expansion);
                contentWidth = boxWidth;
            }
        }
        else if (((alignment == TextAlignLast.Justify && free > 0) || shrink) && float.IsFinite(width) && !draft.Spliced)
        {
            expansion = Justify(draft, free, out tatweels, shrinkOnly: shrink && spaceShrink);
            if (expansion is not null)
            {
                contentWidth = boxWidth;
            }
        }

        bool leftEdge = alignment switch
        {
            TextAlignLast.Left => true,
            TextAlignLast.Right => false,
            TextAlignLast.End => rtl,
            _ => !rtl,
        };
        float left = alignment == TextAlignLast.Center ? (boxWidth - contentWidth) / 2 : leftEdge ? 0 : boxWidth - contentWidth;
        if (!rtl)
        {
            left += indent;
        }

        // Hanging spaces sit past the content's end: right of it in left-to-right paragraphs, left of it in right-to-left ones.
        float origin = rtl ? left - draft.HangWidth : left;
        float baseline = top + lineAscent;
        EmphasisTable? emphasis = _paragraph.Emphasis;
        List<(LayoutRun, TextBounds)>? marks = null;
        List<LayoutRun> runs = draft.Rubies is null && emphasis is null ? new List<LayoutRun>(draft.Runs.Count) : new RubyLineRuns(draft.Runs.Count);
        float stretch = 0;
        foreach (DraftRun piece in draft.Runs)
        {
            float x = origin + piece.X + stretch;
            if (draft.Rubies is { } anchors)
            {
                foreach (DraftRuby ruby in anchors)
                {
                    if (ReferenceEquals(ruby.Anchor, piece))
                    {
                        ruby.X = x;
                    }
                }
            }

            float[] advances = piece.Advances;
            ushort[] ids = piece.Glyphs;
            int[] clusters = piece.Clusters;
            Vector2[] offsets = piece.Offsets;
            float pieceAdvance = piece.Advance;
            if (expansion is not null)
            {
                advances = (float[])piece.Advances.Clone();
                for (int g = 0; g < advances.Length; g++)
                {
                    if (expansion.TryGetValue((piece, g), out float extra))
                    {
                        advances[g] += extra;
                        pieceAdvance += extra;
                        stretch += extra;
                    }
                }

                if (piece.Kind == RunKind.Placeholder && expansion.TryGetValue((piece, -1), out float boxExtra))
                {
                    pieceAdvance += boxExtra;
                    stretch += boxExtra;
                }
            }

            if (tatweels is not null && piece.Kind == RunKind.Text)
            {
                float added = InsertTatweels(piece, tatweels, ref ids, ref clusters, ref advances, ref offsets);
                pieceAdvance += added;
                stretch += added;
            }

            float shift = _paragraph.Styles[piece.Style].BaselineShift;
            GlyphRun? glyphs = null;
            if (piece.Kind == RunKind.Text && !Vertical)
            {
                Vector2[] points = new Vector2[ids.Length];
                float pen = x;
                for (int g = 0; g < points.Length; g++)
                {
                    points[g] = new Vector2(pen + offsets[g].X, baseline + shift - offsets[g].Y);
                    pen += advances[g];
                }

                glyphs = new GlyphRun(piece.Font, ids, points, _text, clusters, null, advances)
                {
                    BidiLevel = piece.Level,
                    Script = piece.Script,
                    Language = piece.Language,
                    TextEnd = piece.Start + piece.Length,
                };
            }
            else if (piece.Kind == RunKind.Text)
            {
                glyphs = VerticalGlyphs(piece, advances, x, ToPhysical(baseline + shift, top, lineAscent + lineDescent, blockSize));
            }

            if (emphasis is not null && piece.Kind == RunKind.Text && emphasis.ByStyle[piece.Style] is { } mark
                && EmphasisRun(piece, mark, x, advances, clusters, baseline, top, lineAscent + lineDescent, blockSize, draft.Rubies) is { } marked)
            {
                (marks ??= []).Add(marked);
            }

            LayoutRunKind kind = piece.Kind switch
            {
                RunKind.Text => LayoutRunKind.Text,
                RunKind.Placeholder => LayoutRunKind.Placeholder,
                RunKind.Tab => LayoutRunKind.Tab,
                _ => LayoutRunKind.Control,
            };
            runs.Add(new LayoutRun(kind, piece.Start, piece.Length, piece.Level, piece.Style, x, pieceAdvance, glyphs, piece.Kind == RunKind.Placeholder ? piece.Placeholder : -1)
            {
                BoxTop = piece.Kind == RunKind.Placeholder ? PlaceholderBoxTop(_paragraph.RichText.Placeholders[piece.Placeholder], top, baseline + shift, lineAscent + lineDescent, blockSize) : 0,
            });
        }

        if (draft.Rubies is { } rubies)
        {
            RubyRuns((RubyLineRuns)runs, rubies, top, baseline, lineAscent + lineDescent, blockSize);
        }

        if (marks is not null)
        {
            RubyLineRuns annotated = (RubyLineRuns)runs;
            foreach ((LayoutRun run, TextBounds box) in marks)
            {
                annotated.Annotations.Add(run);
                annotated.Boxes.Add(box);
            }
        }

        if (Vertical)
        {
            // In vertical lines the block axis is x: the line's over side is its right edge, its under side its left.
            float over = ToPhysical(top, top, lineAscent + lineDescent, blockSize);
            return new TextLine(draft.Start, draft.End - draft.Start, over - lineAscent - lineDescent, lineDescent, lineAscent, left, contentWidth, draft.HardBreak, draft.Ellipsized, runs)
            {
                AutoHyphen = draft.AutoHyphen,
            };
        }

        return new TextLine(draft.Start, draft.End - draft.Start, top, lineAscent, lineDescent, left, contentWidth, draft.HardBreak, draft.Ellipsized, runs)
        {
            AutoHyphen = draft.AutoHyphen,
        };
    }

    /// <summary>
    /// The ruby runs of a placed line: each box's ruby spread over its extent (the box and its overhang) by the alignment, one run
    /// per annotation and segment, beside the base on its side; an inter-character column right of its base, centred on the
    /// base's em box.
    /// </summary>
    private void RubyRuns(RubyLineRuns runs, List<DraftRuby> rubies, float top, float baseline, float thickness, float blockSize)
    {
        RubyTable table = _ruby!;
        foreach (DraftRuby ruby in rubies)
        {
            RubyBox box = ruby.Box;
            float x = ruby.X;
            bool rtl = (ruby.Level & 1) != 0;
            RubyTable.Entry first = table.Entries[box.First];
            if (first.Column)
            {
                ColumnRuns(runs, box, ruby.Level, x, baseline);
                continue;
            }

            int count = 0;
            for (int a = box.First; a <= box.Last; a++)
            {
                count += table.Entries[a].Clusters.Length - 1;
            }

            float extent = box.Width + box.HangStart + box.HangEnd;
            float[] gaps = new float[count + 1];

            // Short ruby spreads over its base the same at a line edge: only a spread base keeps to the edge.
            RubyTable.Gaps(gaps, count, extent - box.Ruby, table.Annotations[box.First].Align, false, false);
            float pen = x - (rtl ? box.HangEnd : box.HangStart) + gaps[0];
            int k = 0, firstCluster = 0;
            for (int a = box.First; a <= box.Last; a++)
            {
                RubyTable.Entry e = table.Entries[a];
                float block = baseline + e.Anchor;
                float across = Vertical ? ToPhysical(block, top, thickness, blockSize) : block;
                foreach (RubySegment segment in e.Segments)
                {
                    (LayoutRun run, TextBounds bounds) = RubySegmentRun(a, e, segment, ruby.Level, across, gaps, firstCluster, ref k, ref pen);
                    runs.Annotations.Add(run);
                    runs.Boxes.Add(bounds);
                }

                firstCluster += e.Clusters.Length - 1;
            }
        }
    }

    /// <summary>One ruby segment's run: its glyphs from <paramref name="pen"/> along the line, the gaps of the box's clusters and
    /// the ruby style's letter spacing between its grapheme clusters, at <paramref name="across"/> across the line (the ruby's
    /// baseline, or in vertical lines its physical x).</summary>
    private (LayoutRun Run, TextBounds Box) RubySegmentRun(int annotation, RubyTable.Entry e, RubySegment segment, int level, float across, float[] gaps, int firstCluster, ref int k, ref float pen)
    {
        RubyAnnotation a = _ruby!.Annotations[annotation];
        GlyphBuffer buffer = segment.Glyphs;
        int n = buffer.Count;
        ushort[] ids = buffer.GlyphIds.ToArray();
        int[] clusters = buffer.Clusters.ToArray();
        float[] advances = new float[n];
        Vector2[] points = new Vector2[n];
        GlyphTransform[]? transforms = Vertical && !segment.Upright ? new GlyphTransform[n] : null;
        (float ra, float rd, _) = Rounded(segment.Font);
        float alphabetic = Central ? across - ((ra - rd) / 2) : across;
        float runStart = float.NaN;
        for (int g = 0; g < n; g++)
        {
            // Crossing into a later grapheme cluster adds the gaps (and letter spacing inside the annotation) before it.
            int cluster = firstCluster + segment.VisualCluster(ClusterIndex(e.Clusters, clusters[g]));
            while (k < cluster)
            {
                pen += gaps[k + 1] + (k + 1 > firstCluster ? e.Spacing : 0);
                k++;
            }

            if (float.IsNaN(runStart))
            {
                runStart = pen;
            }

            GlyphPosition p = buffer.Positions[g];
            float advance = segment.Upright ? -p.YAdvance : p.XAdvance;
            if (!Vertical)
            {
                points[g] = new Vector2(pen + p.XOffset, across - p.YOffset);
            }
            else if (segment.Upright)
            {
                points[g] = new Vector2(across + p.XOffset, pen - p.YOffset);
            }
            else
            {
                points[g] = new Vector2(alphabetic + p.YOffset, pen + p.XOffset);
                transforms![g] = GlyphTransform.FromRotationScale(1, 90, points[g]);
            }

            advances[g] = advance;
            pen += advance;
        }

        runStart = float.IsNaN(runStart) ? pen : runStart;
        float width = pen - runStart;
        TextBounds bounds = !Vertical
            ? new TextBounds(runStart, across - e.Ascent, pen, across + e.Descent)
            : Central
                ? new TextBounds(across - ((e.Ascent + e.Descent) / 2), runStart, across + ((e.Ascent + e.Descent) / 2), pen)
                : new TextBounds(across - e.Descent, runStart, across + e.Ascent, pen);
        GlyphRun glyphs = new(segment.Font, ids, points, a.Text, clusters, transforms, advances)
        {
            BidiLevel = segment.Level,
            Language = _paragraph.Styles[e.Style].Language,
        };
        return (new LayoutRun(LayoutRunKind.Ruby, a.Start, a.Length, level, e.Style, runStart, width, glyphs, annotation), bounds);
    }

    /// <summary>The grapheme cluster of a ruby text holding a UTF-16 index: the last start at or before it.</summary>
    private static int ClusterIndex(int[] starts, int index)
    {
        int lo = 0, hi = starts.Length - 2;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >>> 1;
            if (starts[mid] <= index)
            {
                lo = mid;
            }
            else
            {
                hi = mid - 1;
            }
        }

        return Math.Max(0, lo);
    }

    /// <summary>An inter-character column's runs: upright glyphs down the column right of the base, centred on the base's em box.</summary>
    private void ColumnRuns(RubyLineRuns runs, RubyBox box, int level, float x, float baseline)
    {
        RubyTable.Entry e = _ruby!.Entries[box.First];
        RubyAnnotation a = _ruby.Annotations[box.First];
        float shift = _paragraph.Styles[e.BaseStyle].BaselineShift;
        float centre = x + box.Base + (e.Advance / 2);
        float pen = baseline + shift - e.BaseAscent + ((e.BaseAscent + e.BaseDescent - e.ColumnLength) / 2);
        int k = 0;
        foreach (RubySegment segment in e.Segments)
        {
            GlyphBuffer buffer = segment.Glyphs;
            int n = buffer.Count;
            ushort[] ids = buffer.GlyphIds.ToArray();
            int[] clusters = buffer.Clusters.ToArray();
            float[] advances = new float[n];
            Vector2[] points = new Vector2[n];
            float runStart = pen;
            for (int g = 0; g < n; g++)
            {
                int cluster = ClusterIndex(e.Clusters, clusters[g]);
                while (k < cluster)
                {
                    pen += e.Spacing;
                    k++;
                }

                GlyphPosition p = buffer.Positions[g];
                points[g] = new Vector2(centre + p.XOffset, pen - p.YOffset);
                advances[g] = -p.YAdvance;
                pen -= p.YAdvance;
            }

            GlyphRun glyphs = new(segment.Font, ids, points, a.Text, clusters, null, advances)
            {
                Language = _paragraph.Styles[e.Style].Language,
            };
            runs.Annotations.Add(new LayoutRun(LayoutRunKind.Ruby, a.Start, a.Length, level, e.Style, centre - (e.Advance / 2), e.Advance, glyphs, box.First));
            runs.Boxes.Add(new TextBounds(centre - (e.Advance / 2), runStart, centre + (e.Advance / 2), pen));
        }
    }

    /// <summary>
    /// A block-axis position of a vertical line as an x: lines stack leftwards from the right edge in
    /// <see cref="WritingMode.VerticalRl"/> and rightwards from the left in <see cref="WritingMode.VerticalLr"/>; inside a line,
    /// the over side (the logical top) is on the right in both.
    /// </summary>
    private float ToPhysical(float position, float lineTop, float thickness, float blockSize)
    {
        float offset = position - lineTop;
        float lineRight = _paragraph.Style.WritingMode == WritingMode.VerticalRl
            ? (float.IsNaN(blockSize) ? thickness : blockSize) - lineTop
            : lineTop + thickness;
        return lineRight - offset;
    }

    /// <summary>
    /// The glyphs of a vertical piece: upright ones on the central baseline with their vertical offsets, sideways ones turned a
    /// quarter clockwise with their alphabetic baseline where the em box centres on the central baseline (or on the line's own
    /// baseline with <see cref="TextOrientation.Sideways"/>).
    /// </summary>
    /// <summary>The end of the grapheme cluster, or tate-chu-yoko unit, an emphasis mark goes beside.</summary>
    private int NextMarkCluster(int index) => _paragraph.Combine is { } combine && combine.UnitAt(index) is int unit and >= 0
        ? combine.EndOf(unit)
        : TextSegmenter.NextGraphemeBoundary(_text, index);

    /// <summary>Whether the cluster at a UTF-16 index takes an emphasis mark.</summary>
    private bool TakesMark(int index) => EmphasisTable.TakesMark(TextSegmenter.CodePointAt(_text, index, out _));

    /// <summary>
    /// Where an emphasis mark beside <c>[start, end)</c> starts, as an offset from the line's baseline: the base's edge on the
    /// mark's side (its ascent or descent, half its height in central vertical lines, with its baseline shift), or the outer edge
    /// of ruby on that side.
    /// </summary>
    private float MarkEdge(int start, int end, bool over, int style, List<DraftRuby>? rubies)
    {
        ResolvedStyle resolved = _paragraph.Styles[style];
        (float ba, float bd, _) = resolved.Primary is Font font ? Rounded(font) : (0, 0, 0);
        float above = Central ? MathF.Floor((ba + bd) / 2) : ba;
        float edge = over ? resolved.BaselineShift - above : resolved.BaselineShift + (Central ? ba + bd - above : bd);
        if (rubies is not null)
        {
            foreach (DraftRuby ruby in rubies)
            {
                if (ruby.Box.Start >= end || ruby.Box.End <= start)
                {
                    continue;
                }

                for (int a = ruby.Box.First; a <= ruby.Box.Last; a++)
                {
                    RubyTable.Entry e = _ruby!.Entries[a];
                    if (e.Column)
                    {
                        continue;
                    }

                    if (over && e.Position == RubyPosition.Over)
                    {
                        edge = Math.Min(edge, e.Top);
                    }
                    else if (!over && e.Position == RubyPosition.Under)
                    {
                        edge = Math.Max(edge, e.Bottom);
                    }
                }
            }
        }

        return edge;
    }

    /// <summary>
    /// The emphasis marks of a placed piece: one beside each cluster that takes one, centred on its advance (before
    /// justification), upright in vertical lines; null when no cluster takes one.
    /// </summary>
    private (LayoutRun Run, TextBounds Box)? EmphasisRun(DraftRun piece, EmphasisTable.Mark mark, float x, float[] advances, int[] clusters, float baseline, float top, float thickness, float blockSize, List<DraftRuby>? rubies)
    {
        CombineTable? combine = _paragraph.Combine;
        float[] own = piece.Advances.Length == advances.Length ? piece.Advances : advances;

        // Each cluster's pen span, a tate-chu-yoko unit as one, in logical order.
        List<(int Key, float Pen, float Width)> spans = [];
        float pen = x;
        for (int g = 0; g < clusters.Length; g++)
        {
            int key = combine is not null && combine.UnitAt(clusters[g]) is int unit and >= 0 ? combine.Starts[unit] : clusters[g];
            if (spans.Count > 0 && spans[^1].Key == key)
            {
                spans[^1] = (key, Math.Min(spans[^1].Pen, pen), spans[^1].Width + own[g]);
            }
            else
            {
                spans.Add((key, pen, own[g]));
            }

            pen += advances[g];
        }

        spans.Sort((a, b) => a.Key.CompareTo(b.Key));
        GlyphBuffer glyphs = mark.Glyphs;
        List<ushort> ids = [];
        List<Vector2> points = [];
        List<float> markAdvances = [];
        TextBounds box = TextBounds.Empty;
        float first = float.PositiveInfinity, last = float.NegativeInfinity;
        int end = piece.Start + piece.Length;
        int s = 0;
        for (int c = piece.Start; c < end; c = NextMarkCluster(c))
        {
            if (!TakesMark(c) || spans.Count == 0)
            {
                continue;
            }

            while (s + 1 < spans.Count && spans[s + 1].Key <= c)
            {
                s++;
            }

            // Clusters that share a span (a ligature) share its advance.
            (int key, float spanPen, float spanWidth) = spans[s];
            int spanEnd = s + 1 < spans.Count ? spans[s + 1].Key : end;
            int count = 0, index = 0;
            for (int k = key; k < spanEnd; k = NextMarkCluster(k))
            {
                index = k == c ? count : index;
                count++;
            }

            float centre = spanPen + (spanWidth * (index + 0.5f) / Math.Max(1, count));
            float edge = MarkEdge(c, NextMarkCluster(c), mark.Over, piece.Style, rubies);
            float h = mark.Thickness;
            float block = baseline + (mark.Over ? edge - (h / 2) : edge + (h / 2));
            float left, y;
            if (!Vertical)
            {
                left = centre - (mark.Advance / 2);
                y = mark.Over ? baseline + edge - mark.Descent : baseline + edge + mark.Ascent;
                box = box.Union(new TextBounds(left, block - (h / 2), left + mark.Advance, block + (h / 2)));
            }
            else
            {
                float across = ToPhysical(block, top, thickness, blockSize);
                left = across;
                y = centre - (mark.Advance / 2);
                box = box.Union(new TextBounds(across - (h / 2), centre - (mark.Advance / 2), across + (h / 2), centre + (mark.Advance / 2)));
            }

            // Horizontal: glyphs along x on the baseline y. Vertical: upright glyphs down from y, their offsets from the shaper
            // holding the vertical origin.
            float gx = left;
            for (int g = 0; g < glyphs.Count; g++)
            {
                GlyphPosition p = glyphs.Positions[g];
                ids.Add(glyphs.GlyphIds[g]);
                points.Add(new Vector2(gx + p.XOffset, y - p.YOffset));
                markAdvances.Add(Vertical ? -p.YAdvance : p.XAdvance);
                if (Vertical)
                {
                    y -= p.YAdvance;
                }
                else
                {
                    gx += p.XAdvance;
                }
            }

            first = Math.Min(first, centre - (mark.Advance / 2));
            last = Math.Max(last, centre + (mark.Advance / 2));
        }

        if (ids.Count == 0)
        {
            return null;
        }

        GlyphRun run = new(mark.Font, [.. ids], [.. points], null, null, null, [.. markAdvances]);
        return (new LayoutRun(LayoutRunKind.Emphasis, piece.Start, piece.Length, piece.Level, piece.Style, first, last - first, run, -1), box);
    }

    private GlyphRun VerticalGlyphs(DraftRun piece, float[] advances, float start, float baselineX)
    {
        int n = piece.Glyphs.Length;
        float pen = start;
        if (piece.Upright)
        {
            Vector2[] points = new Vector2[n];
            float scale = _paragraph.Combine?.ScaleAt(piece.Start) ?? 1;
            GlyphTransform[]? scaled = scale < 1 ? new GlyphTransform[n] : null;
            for (int g = 0; g < n; g++)
            {
                points[g] = new Vector2(baselineX + piece.Offsets[g].X, pen - piece.Offsets[g].Y);
                if (scaled is not null)
                {
                    // A tate-chu-yoko unit too wide for its em, squashed across the line only.
                    scaled[g] = new GlyphTransform(1, 0, points[g].X, points[g].Y) { WidthScale = scale };
                }

                pen += advances[g];
            }

            return new GlyphRun(piece.Font, piece.Glyphs, points, _text, piece.Clusters, scaled, advances)
            {
                BidiLevel = piece.Level,
                Script = piece.Script,
                Language = piece.Language,
                TextEnd = piece.Start + piece.Length,
            };
        }

        (float a, float d, _) = Rounded(piece.Font);
        float alphabetic = Central ? baselineX - ((a - d) / 2) : baselineX;
        GlyphTransform[] transforms = new GlyphTransform[n];
        Vector2[] origins = new Vector2[n];
        for (int g = 0; g < n; g++)
        {
            origins[g] = new Vector2(alphabetic + piece.Offsets[g].Y, pen + piece.Offsets[g].X);
            transforms[g] = GlyphTransform.FromRotationScale(1, 90, origins[g]);
            pen += advances[g];
        }

        return new GlyphRun(piece.Font, piece.Glyphs, origins, _text, piece.Clusters, transforms, advances)
        {
            BidiLevel = piece.Level,
            Script = piece.Script,
            Language = piece.Language,
            TextEnd = piece.Start + piece.Length,
        };
    }

    /// <summary>
    /// The last kept line made room for the ellipsis where <see cref="ParagraphStyle.EllipsisPosition"/> puts it: at its end
    /// (<see cref="EllipsizeEnd"/>), or at its start, in its middle or before a path's file name (<see cref="Splice"/>).
    /// <paramref name="hiddenStart"/> and <paramref name="hiddenEnd"/> bound the hidden text.
    /// </summary>
    public LineDraft Ellipsize(LineDraft line, float width, out int hiddenStart, out int hiddenEnd)
    {
        // The cut line's own room; the line filled after it may have set another.
        width = Room(width, line.Start);
        _width = width;
        EllipsisPosition position = _paragraph.Style.EllipsisPosition;
        if (position != EllipsisPosition.End && Splice(line, width, position, out hiddenStart, out hiddenEnd) is LineDraft spliced)
        {
            return spliced;
        }

        hiddenEnd = _text.Length;
        return EllipsizeEnd(line, width, out hiddenStart);
    }

    /// <summary>
    /// The last kept line made room for the ellipsis at its end: whole grapheme clusters dropped from its logical end until the
    /// text and the ellipsis (shaped in the style of the last kept character) fit the width, and the ellipsis placed at the
    /// line's end in the paragraph's direction. As in Chromium's line clamp, a line that has room keeps its trailing spaces
    /// before the ellipsis. <paramref name="hidden"/> is where the hidden text starts.
    /// </summary>
    private LineDraft EllipsizeEnd(LineDraft line, float width, out int hidden)
    {
        int cut = line.End;
        while (cut > line.Start && IsHardBreakAt(cut - 1))
        {
            cut--;
        }

        int styleIndex = _paragraph.RichText.SpanAt(Math.Max(line.Start, cut - 1)) + 1;
        float room = _paragraph.Ellipses![styleIndex].Glyphs.Advance;
        if (cut > line.Start && float.IsFinite(width) && Measure(line.Start, cut) + room > width + Epsilon)
        {
            // The boundaries are found once; text far wider than the width is passed over without measuring it.
            List<int> bounds = [];
            for (int g = line.Start; g < cut; g = TextSegmenter.NextGraphemeBoundary(_text, g))
            {
                bounds.Add(g);
            }

            int at = bounds.Count - 1;
            while (at > 0 && (_m.Width(line.Start, bounds[at]) > (2 * width) + 100 || Measure(line.Start, bounds[at]) + room > width + Epsilon))
            {
                at--;
            }

            cut = bounds[at];
        }

        int content = cut;
        hidden = content;
        LineDraft kept = Build(line.Start, content, false, false);
        bool rtl = (kept.ParagraphLevel & 1) != 0;
        DraftRun ellipsis = EllipsisPiece(content, styleIndex, kept.ParagraphLevel);
        List<DraftRun> runs = kept.Rubies is { } rubies ? new RubyPieces(rubies) : new List<DraftRun>(kept.Runs.Count + 1);
        runs.AddRange(kept.Runs);
        runs.Insert(rtl ? 0 : runs.Count, ellipsis);
        Place(runs);
        (float ascent, float descent) = LineMetrics(runs, line.Start, kept.Rubies);
        (float Ascent, float Descent) stepped = Stepped((Math.Max(ascent, line.Ascent), Math.Max(descent, line.Descent)));
        return new LineDraft
        {
            Start = line.Start,
            End = line.End,
            HardBreak = false,
            Runs = runs,
            ContentWidth = Measure(line.Start, content) + ellipsis.Advance,
            HangWidth = 0,
            Ascent = stepped.Ascent,
            Descent = stepped.Descent,
            ParagraphLevel = kept.ParagraphLevel,
            ContentEnd = content,
            Ellipsized = true,
        };
    }

    /// <summary>The ellipsis shaped in a style, as a glyph run of no text at <paramref name="at"/>.</summary>
    private DraftRun EllipsisPiece(int at, int styleIndex, int level)
    {
        (Font font, GlyphBuffer glyphs) = _paragraph.Ellipses![styleIndex];
        ushort[] ids = new ushort[glyphs.Count];
        int[] clusters = new int[glyphs.Count];
        float[] advances = new float[glyphs.Count];
        Vector2[] offsets = new Vector2[glyphs.Count];
        float advance = PutGlyphs(glyphs, at, ids, clusters, advances, offsets, 0);
        return new DraftRun
        {
            Kind = RunKind.Text,
            Start = at,
            Length = 0,
            Level = level,
            Style = styleIndex,
            Font = font,
            Glyphs = ids,
            Clusters = clusters,
            Advances = advances,
            Offsets = offsets,
            Advance = advance,
            Placeholder = -1,
            Script = Script.Common,
            Language = _paragraph.Styles[styleIndex].Language,
        };
    }

    /// <summary>
    /// The last kept line cut at its start, in its middle or before a path's file name: the line's start up to
    /// <paramref name="head"/> (nothing for <see cref="EllipsisPosition.Start"/>), the ellipsis, then the end of the text from
    /// <paramref name="tail"/>, the two filling the width from both ends whatever the line's own wrap, in whole grapheme clusters,
    /// ruby bases and tate-chu-yoko units. The tail goes back to the last hard break at most and leaves out the text's trailing
    /// hard breaks and spaces; the head stops at the line's hard break. The line is ordered as if the ellipsis stood in the text
    /// between them and UAX #9 resolved it as a neutral, so a left-to-right path in a right-to-left paragraph reads in order; at
    /// the start the ellipsis takes the paragraph's level, as it does at the end. It is shaped in the style of the last kept
    /// character before it (for the start, the first after it). Null when the text from the line's start fits whole, so only
    /// trailing breaks are hidden, and the line ends with the ellipsis instead.
    /// </summary>
    private LineDraft? Splice(LineDraft line, float width, EllipsisPosition position, out int head, out int tail)
    {
        int start = line.Start;
        int end = _text.Length;
        while (end > start && (IsHardBreakChar(_text[end - 1]) || IsHangingSpace(_text[end - 1])))
        {
            end--;
        }

        int floor = end;
        while (floor > start && !IsHardBreakChar(_text[floor - 1]))
        {
            floor--;
        }

        List<int> bounds = UnitBoundaries(floor, end, width);
        int styleIndex = EllipsisStyle(position, start, start, end, end);
        head = start;
        tail = end;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            // The ellipsis takes the style next to the cut, which the cut decides: cut again when that style's is wider.
            float room = _paragraph.Ellipses![styleIndex].Glyphs.Advance;
            (head, tail) = Cut(position, start, end, float.IsFinite(width) ? width - room : float.PositiveInfinity, bounds);
            int chosen = EllipsisStyle(position, start, head, tail, end);
            bool fits = _paragraph.Ellipses[chosen].Glyphs.Advance <= room + Epsilon;
            styleIndex = chosen;
            if (fits)
            {
                break;
            }
        }

        if (tail <= head)
        {
            return null;
        }

        while (true)
        {
            LineDraft draft = Assemble(line, head, tail, end, position == EllipsisPosition.Start, styleIndex);
            if (!float.IsFinite(width) || draft.ContentWidth <= width + Epsilon)
            {
                return draft;
            }

            // A tab in the tail advances from where the head and the ellipsis leave the pen, which the cut could not know: drop a
            // cluster (the head's first for a path, to keep its file name) and try again.
            if (tail < end && (position != EllipsisPosition.Path || head == start))
            {
                tail = bounds[bounds.BinarySearch(tail) + 1];
            }
            else if (head > start)
            {
                do
                {
                    head = PreviousGrapheme(head, start);
                }
                while (head > start && SplitsUnit(head));
            }
            else
            {
                return draft;
            }
        }
    }

    /// <summary>The line of the head <c>[line.Start, head)</c>, the ellipsis and the tail <c>[tail, end)</c>, ordered as if the
    /// ellipsis stood in the text between them (at the paragraph's level when it starts the line).</summary>
    private LineDraft Assemble(LineDraft line, int head, int tail, int end, bool atStart, int styleIndex)
    {
        int start = line.Start;
        int paragraphLevel = _paragraph.Bidi.ParagraphLevelAt(start);
        int headLength = head - start;
        char[] shown = new char[headLength + 1 + end - tail];
        _text.AsSpan(start, headLength).CopyTo(shown);
        shown[headLength] = (char)0x2026;
        _text.AsSpan(tail, end - tail).CopyTo(shown.AsSpan(headLength + 1));
        byte[] levels;
        using (BidiResult resolved = Unicode.Bidi.Resolve(shown, (paragraphLevel & 1) != 0 ? TextDirection.RightToLeft : TextDirection.LeftToRight))
        {
            levels = resolved.Levels.ToArray();
            BidiResolver.ApplyLineRule(resolved.Classes, levels, paragraphLevel);
        }

        byte[] headLevels = levels[..headLength];
        byte[] tailLevels = levels[(headLength + 1)..];
        int ellipsisLevel = atStart ? paragraphLevel : levels[headLength];
        List<RubyBox>? headBoxes = RubyBoxes(start, head, headLevels);
        List<RubyBox>? tailBoxes = RubyBoxes(tail, end, tailLevels);
        int boxes = (headBoxes?.Count ?? 0) + (tailBoxes?.Count ?? 0);
        List<DraftRuby>? rubies = boxes == 0 ? null : new(boxes);
        List<DraftRun> pieces = rubies is null ? [] : new RubyPieces(rubies);
        float pen = 0;
        float indent = IndentAt(start);
        AddSegment(pieces, headBoxes, rubies, start, head, headLevels, false, ref pen, start, -1, paragraphLevel, indent);
        DraftRun ellipsis = EllipsisPiece(head, styleIndex, ellipsisLevel);
        pieces.Add(ellipsis);
        pen += ellipsis.Advance;
        AddSegment(pieces, tailBoxes, rubies, tail, end, tailLevels, false, ref pen, -1, end, paragraphLevel, indent);
        Reorder(pieces);
        float x = Place(pieces);
        (float ascent, float descent) = LineMetrics(pieces, start, rubies);
        (float Ascent, float Descent) stepped = Stepped((Math.Max(ascent, line.Ascent), Math.Max(descent, line.Descent)));
        return new LineDraft
        {
            Start = start,
            End = _text.Length,
            HardBreak = false,
            Runs = pieces,
            ContentWidth = x,
            HangWidth = 0,
            Ascent = stepped.Ascent,
            Descent = stepped.Descent,
            ParagraphLevel = paragraphLevel,
            ContentEnd = end,
            Ellipsized = true,
            Spliced = true,
        };
    }

    /// <summary>The style index the ellipsis takes: the last kept character's before it, or for
    /// <see cref="EllipsisPosition.Start"/> the first kept one's after it; the other side's when that side keeps nothing.</summary>
    private int EllipsisStyle(EllipsisPosition position, int start, int head, int tail, int end)
    {
        int at = position == EllipsisPosition.Start
            ? (tail < end ? tail : Math.Max(start, tail - 1))
            : (head > start ? head - 1 : tail < end ? tail : start);
        return _paragraph.RichText.SpanAt(at) + 1;
    }

    /// <summary>
    /// The grapheme cluster boundaries in <c>[floor, end]</c> that split no ruby base or tate-chu-yoko unit, in order; for a finite
    /// <paramref name="width"/> only those the tail can reach. The tail is never wider than the line, so the walk starts where the
    /// text to the end is surely wider, moved back to a boundary between two ASCII characters (always one, but within CR LF).
    /// </summary>
    private List<int> UnitBoundaries(int floor, int end, float width)
    {
        int from = floor;
        if (float.IsFinite(width))
        {
            float limit = (2 * Math.Max(0, width)) + 100;
            from = end;
            while (from > floor && _m.Width(from, end) <= limit)
            {
                from--;
            }

            while (from > floor && !(_text[from] < 0x80 && _text[from - 1] < 0x80 && !(_text[from - 1] == '\r' && _text[from] == '\n')))
            {
                from--;
            }
        }

        List<int> bounds = [];
        for (int g = from; g < end; g = TextSegmenter.NextGraphemeBoundary(_text, g))
        {
            if (g == floor || !SplitsUnit(g))
            {
                bounds.Add(g);
            }
        }

        bounds.Add(end);
        return bounds;
    }

    private bool SplitsUnit(int index) => (_ruby is not null && _ruby.SplitsUnit(index)) || (_paragraph.Combine is { } combine && combine.Splits(index));

    /// <summary>Where the head ends and the tail starts for a position, the ellipsis's width taken off the width
    /// (<paramref name="budget"/>).</summary>
    private (int Head, int Tail) Cut(EllipsisPosition position, int start, int end, float budget, List<int> bounds)
    {
        if (position == EllipsisPosition.Start)
        {
            return (start, GrowTail(bounds, end, budget, start));
        }

        if (position == EllipsisPosition.Path && FileNameStart(bounds, end) is int name && Measure(name, end) <= budget + Epsilon)
        {
            // The file name stays whole and the head gets the rest, as DT_PATH_ELLIPSIS cuts.
            return (GrowHead(start, name, budget - Measure(name, end)).End, name);
        }

        // Half the room each, the head taking what the tail leaves; when a hard break or the tail stops the head first, the tail
        // takes the rest.
        int tail = GrowTail(bounds, end, budget / 2, start);
        (int head, bool full) = GrowHead(start, tail, budget - Measure(tail, end));
        if (!full)
        {
            tail = GrowTail(bounds, end, budget - Measure(start, head), head);
        }

        return (head, tail);
    }

    /// <summary>The furthest grapheme boundary up to <paramref name="max"/> that splits no unit, at which the text from
    /// <paramref name="start"/> is at most <paramref name="limit"/> wide, never past a hard break; and whether the width stopped it.</summary>
    private (int End, bool Full) GrowHead(int start, int max, float limit)
    {
        int g = start;
        while (g < max && !IsHardBreakAt(g))
        {
            int next = NextBreakableGrapheme(g);
            if (next > max)
            {
                return (g, false);
            }

            if (Measure(start, next) > limit + Epsilon)
            {
                return (g, true);
            }

            g = next;
        }

        return (g, false);
    }

    /// <summary>The earliest boundary of <paramref name="bounds"/>, not before <paramref name="min"/>, from which the text to
    /// <paramref name="end"/> is at most <paramref name="limit"/> wide.</summary>
    private int GrowTail(List<int> bounds, int end, float limit, int min)
    {
        int tail = end;
        for (int k = bounds.Count - 2; k >= 0; k--)
        {
            int b = bounds[k];
            if (b < min || Measure(b, end) > limit + Epsilon)
            {
                break;
            }

            tail = b;
        }

        return tail;
    }

    /// <summary>Where the text's last <c>/</c> or <c>\</c> starts its file name, when that is one of <paramref name="bounds"/>;
    /// null when there is none.</summary>
    private int? FileNameStart(List<int> bounds, int end)
    {
        for (int i = end - 1; i >= bounds[0]; i--)
        {
            if (_text[i] is '/' or '\\')
            {
                return bounds.BinarySearch(i) >= 0 ? i : null;
            }
        }

        return null;
    }

    private int PreviousGrapheme(int index, int floor)
    {
        int previous = floor;
        for (int g = floor; g < index; g = TextSegmenter.NextGraphemeBoundary(_text, g))
        {
            previous = g;
        }

        return previous;
    }

    /// <summary>A line's alignment: <see cref="ParagraphStyle.Align"/>, or for the <paramref name="last"/> line (see
    /// <see cref="AlignsLast"/>) <see cref="ParagraphStyle.AlignLast"/>, whose Auto is the start for justified paragraphs.</summary>
    private TextAlignLast Alignment(bool last)
    {
        ParagraphStyle style = _paragraph.Style;
        TextAlignLast align = style.Align switch
        {
            TextAlign.End => TextAlignLast.End,
            TextAlign.Left => TextAlignLast.Left,
            TextAlign.Right => TextAlignLast.Right,
            TextAlign.Center => TextAlignLast.Center,
            TextAlign.Justify => TextAlignLast.Justify,
            _ => TextAlignLast.Start,
        };
        if (!last)
        {
            return align;
        }

        return style.AlignLast == TextAlignLast.Auto ? (align == TextAlignLast.Justify ? TextAlignLast.Start : align) : style.AlignLast;
    }

    /// <summary>
    /// The extra advance each justification opportunity gets, keyed by piece and glyph (-1 for a placeholder's box), or null
    /// when the line has none. Opportunities sit between grapheme clusters of the content: after word separators
    /// (<see cref="TextJustify.InterWord"/> and <see cref="TextJustify.Kashida"/>), between any two clusters outside cursive scripts
    /// (<see cref="TextJustify.InterCharacter"/>), or, for <see cref="TextJustify.Auto"/>, after word separators and on both sides
    /// of Chinese, Japanese and Korean characters, as browsers justify; never after the content's last cluster, nor before the
    /// line's last tab, and with <see cref="ParagraphStyle.StretchNoBreakSpaces"/> false never after U+00A0. With
    /// <see cref="TextJustify.Kashida"/>, <paramref name="tatweels"/> first takes what whole tatweels can (see <see cref="Kashida"/>).
    /// A line too wide shrinks its word separators only, with <paramref name="shrinkOnly"/> those
    /// <see cref="ParagraphStyle.SpaceShrink"/> shrinks (no-break spaces keep their width).
    /// </summary>
    private Dictionary<(DraftRun, int), float>? Justify(LineDraft draft, float free, out Dictionary<DraftRun, List<Tatweels>>? tatweels, bool shrinkOnly = false)
    {
        tatweels = null;
        TextJustify mode = _paragraph.Style.Justify;
        if (mode == TextJustify.None)
        {
            return null;
        }

        // A line too wide shrinks its word spaces only.
        if (free < 0)
        {
            mode = TextJustify.InterWord;
        }

        // Each content cluster's logically last glyph (or a placeholder's box), in logical order.
        List<(int Cluster, DraftRun Piece, int Glyph)> clusters = [];
        foreach (DraftRun piece in draft.Runs)
        {
            if (piece.Kind == RunKind.Placeholder && piece.Start < draft.ContentEnd)
            {
                clusters.Add((piece.Start, piece, -1));
                continue;
            }

            bool rtl = (piece.Level & 1) != 0;
            for (int g = 0; g < piece.Glyphs.Length; g++)
            {
                int c = piece.Clusters[g];
                if (c >= draft.ContentEnd)
                {
                    continue;
                }

                // The logically last glyph of a cluster: the visually last in left-to-right pieces, the first in right-to-left.
                bool lastOfCluster = rtl ? g == 0 || piece.Clusters[g - 1] != c : g == piece.Glyphs.Length - 1 || piece.Clusters[g + 1] != c;
                if (lastOfCluster)
                {
                    clusters.Add((c, piece, g));
                }
            }
        }

        clusters.Sort((a, b) => a.Cluster.CompareTo(b.Cluster));
        bool kashida = mode == TextJustify.Kashida && !Vertical;
        bool stretchNoBreak = _paragraph.Style.StretchNoBreakSpaces;
        int from = AfterLastTab(draft.Start, draft.ContentEnd);
        List<(DraftRun Piece, int Glyph)> opportunities = [];
        List<KashidaPoint>? points = kashida ? [] : null;
        KashidaPoint? best = null;
        for (int i = 0; i + 1 < clusters.Count; i++)
        {
            // Before the line's last tab nothing stretches, so the text after each tab stays on its stop.
            if (clusters[i].Cluster < from)
            {
                continue;
            }

            int cp = TextSegmenter.CodePointAt(_text, clusters[i].Cluster, out _);
            int next = TextSegmenter.CodePointAt(_text, clusters[i + 1].Cluster, out _);
            bool boundary = AdvanceTable.IsWordSeparator(cp);
            bool separator = shrinkOnly ? IsShrinkableSpace(cp) : boundary;
            bool opportunity = mode switch
            {
                TextJustify.InterWord or TextJustify.Kashida => separator,
                TextJustify.InterCharacter => separator || (!AdvanceTable.IsCursive(clusters[i].Piece.Script) && !AdvanceTable.IsCursive(clusters[i + 1].Piece.Script)),
                _ => separator || IsCjk(cp) || IsCjk(next),
            };
            if (opportunity && (cp != 0xA0 || stretchNoBreak) && !InsideRuby(draft, clusters[i].Cluster, clusters[i + 1].Cluster)
                && !(_paragraph.Combine is { } combine && combine.Splits(clusters[i + 1].Cluster)))
            {
                (_, DraftRun at, int glyph) = clusters[i];
                (_, DraftRun after, int left) = clusters[i + 1];
                if (!boundary && (at.Level & 1) != 0 && (after.Level & 1) != 0 && left >= 0)
                {
                    // Right to left the gap after a cluster is right of the next one: after that one's visually last glyph.
                    while (left + 1 < after.Glyphs.Length && after.Clusters[left + 1] == after.Clusters[left])
                    {
                        left++;
                    }

                    (at, glyph) = (after, left);
                }

                opportunities.Add((at, glyph));
            }

            if (kashida)
            {
                // One point per word: the best safe one, the later of equals.
                if (KashidaPointAt(clusters[i], clusters[i + 1]) is KashidaPoint point && (best is null || point.Priority <= best.Value.Priority))
                {
                    best = point;
                }

                if (boundary && best is not null)
                {
                    points!.Add(best.Value);
                    best = null;
                }
            }
        }

        if (best is not null)
        {
            points!.Add(best.Value);
        }

        float remaining = free;
        if (points is { Count: > 0 })
        {
            tatweels = PlaceTatweels(points, Kashida.Cap(_paragraph.Style.Kashida), opportunities.Count > 0, ref remaining);
        }

        if (opportunities.Count == 0)
        {
            return tatweels is null ? null : [];
        }

        float each = (free < 0 ? remaining : Math.Max(0, remaining)) / opportunities.Count;
        Dictionary<(DraftRun, int), float> result = [];
        foreach ((DraftRun piece, int glyph) in opportunities)
        {
            result[(piece, glyph)] = result.GetValueOrDefault((piece, glyph)) + each;
        }

        return result;
    }

    /// <summary>Whether two clusters are inside one ruby box, which justification leaves as it is.</summary>
    private static bool InsideRuby(LineDraft draft, int cluster, int next)
    {
        if (draft.Rubies is { } rubies)
        {
            foreach (DraftRuby ruby in rubies)
            {
                if (ruby.Box.Start <= cluster && next < ruby.Box.End)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Spreads a line's free space over its words' kashida points: whole tatweels, a round at a time over the words, best points
    /// first, up to <paramref name="cap"/> each. What is left stays in <paramref name="remaining"/> for the separators; with none,
    /// one more tatweel, overlapping the letter after it, takes it in the word with fewest. (Kept out of
    /// <see cref="Justify"/> so that its lambdas allocate nothing on lines without kashida.)
    /// </summary>
    private static Dictionary<DraftRun, List<Tatweels>>? PlaceTatweels(List<KashidaPoint> points, int cap, bool separators, ref float remaining)
    {
        int[] counts = new int[points.Count];
        float[] last = new float[points.Count];
        int[] order = [.. Enumerable.Range(0, points.Count).OrderBy(k => points[k].Priority)];
        for (int round = 0; round < cap; round++)
        {
            bool took = false;
            foreach (int k in order)
            {
                if (points[k].Width <= remaining + Epsilon)
                {
                    counts[k]++;
                    remaining -= points[k].Width;
                    took = true;
                }
            }

            if (!took)
            {
                break;
            }
        }

        for (int k = 0; k < points.Count; k++)
        {
            last[k] = points[k].Width;
        }

        if (!separators && remaining > Epsilon)
        {
            int k = order.MinBy(k => counts[k]);
            counts[k]++;
            last[k] = remaining;
            remaining = 0;
        }

        Dictionary<DraftRun, List<Tatweels>>? tatweels = null;
        for (int k = 0; k < points.Count; k++)
        {
            if (counts[k] > 0)
            {
                KashidaPoint point = points[k];
                tatweels ??= [];
                if (!tatweels.TryGetValue(point.Piece, out List<Tatweels>? list))
                {
                    list = [];
                    tatweels[point.Piece] = list;
                }

                list.Add(new Tatweels(InsertionIndex(point.Piece, point.AfterGlyph), point.Glyph, point.Cluster, counts[k], point.Width, last[k]));
            }
        }

        return tatweels;
    }

    /// <summary>
    /// The kashida point before the cluster <paramref name="after"/>, or null: both clusters in one text piece of a script that joins
    /// with U+0640, the shaping marking the cluster safe for a tatweel, and the piece's font having one. Tatweels go just before the
    /// cluster's glyphs in logical order, so after them visually in right-to-left pieces, and join the cluster before.
    /// </summary>
    private KashidaPoint? KashidaPointAt((int Cluster, DraftRun Piece, int Glyph) before, (int Cluster, DraftRun Piece, int Glyph) after)
    {
        DraftRun piece = after.Piece;
        if (before.Piece != piece || piece.Kind != RunKind.Text || piece.Upright || !Kashida.Joins(piece.Script) || after.Glyph < 0
            || !SafeForTatweel(after.Cluster) || TatweelOf(piece.Font) is not (ushort glyph, float width))
        {
            return null;
        }

        return new KashidaPoint(piece, after.Glyph, before.Cluster, Kashida.Priority(_text, before.Cluster, after.Cluster), glyph, width);
    }

    /// <summary>Where in a piece's visual order tatweels go before the cluster of <paramref name="glyph"/> (its logically last
    /// glyph): after the cluster's glyphs in right-to-left pieces, before them in left-to-right ones.</summary>
    private static int InsertionIndex(DraftRun piece, int glyph)
    {
        int cluster = piece.Clusters[glyph];
        int g = glyph;
        if ((piece.Level & 1) != 0)
        {
            while (g < piece.Clusters.Length && piece.Clusters[g] == cluster)
            {
                g++;
            }

            return g;
        }

        while (g > 0 && piece.Clusters[g - 1] == cluster)
        {
            g--;
        }

        return g;
    }

    /// <summary>Whether the paragraph's shaping marked the cluster starting at an index safe for a tatweel before it.</summary>
    private bool SafeForTatweel(int cluster)
    {
        _lazy ??= new();
        if (_lazy.SafeForTatweel is null)
        {
            bool[] safe = new bool[_text.Length];
            foreach (ParagraphRun run in _paragraph.Runs)
            {
                if (run.Glyphs is GlyphBuffer glyphs && run.Properties.ProduceSafeToInsertTatweel)
                {
                    for (int g = 0; g < glyphs.Count; g++)
                    {
                        if ((glyphs.Flags[g] & GlyphFlags.SafeToInsertTatweel) != 0)
                        {
                            safe[glyphs.Clusters[g]] = true;
                        }
                    }
                }
            }

            _lazy.SafeForTatweel = safe;
        }

        return _lazy.SafeForTatweel[cluster];
    }

    /// <summary>A font's tatweel glyph and advance, or null when it has none.</summary>
    private (ushort Glyph, float Advance)? TatweelOf(Font font)
    {
        Dictionary<Font, (ushort Glyph, float Advance)?> tatweels = (_lazy ??= new()).Tatweels ??= [];
        if (!tatweels.TryGetValue(font, out var tatweel))
        {
            ushort glyph = font.Typeface.GetGlyph(Kashida.Tatweel);
            float advance = glyph == 0 ? 0 : font.GetAdvance(glyph);
            tatweel = advance > 0 ? (glyph, advance) : null;
            tatweels[font] = tatweel;
        }

        return tatweel;
    }

    /// <summary>Puts a piece's tatweels into its glyph arrays and returns their total advance.</summary>
    private static float InsertTatweels(DraftRun piece, Dictionary<DraftRun, List<Tatweels>> tatweels, ref ushort[] ids, ref int[] clusters, ref float[] advances, ref Vector2[] offsets)
    {
        if (!tatweels.TryGetValue(piece, out List<Tatweels>? list))
        {
            return 0;
        }

        list.Sort((a, b) => a.Index.CompareTo(b.Index));
        int n = ids.Length + list.Sum(t => t.Count);
        ushort[] newIds = new ushort[n];
        int[] newClusters = new int[n];
        float[] newAdvances = new float[n];
        Vector2[] newOffsets = new Vector2[n];
        float added = 0;
        int o = 0;
        int next = 0;
        for (int g = 0; g <= ids.Length; g++)
        {
            while (next < list.Count && list[next].Index == g)
            {
                Tatweels t = list[next++];
                for (int k = 0; k < t.Count; k++)
                {
                    float advance = k == t.Count - 1 ? t.Last : t.Advance;
                    newIds[o] = t.Glyph;
                    newClusters[o] = t.Cluster;
                    newAdvances[o] = advance;
                    added += advance;
                    o++;
                }
            }

            if (g < ids.Length)
            {
                newIds[o] = ids[g];
                newClusters[o] = clusters[g];
                newAdvances[o] = advances[g];
                newOffsets[o] = offsets[g];
                o++;
            }
        }

        ids = newIds;
        clusters = newClusters;
        advances = newAdvances;
        offsets = newOffsets;
        return added;
    }

    /// <summary>A word's kashida point: tatweels go before the cluster of the piece's glyph <see cref="AfterGlyph"/> and join
    /// <see cref="Cluster"/>.</summary>
    private readonly record struct KashidaPoint(DraftRun Piece, int AfterGlyph, int Cluster, int Priority, ushort Glyph, float Width);

    /// <summary>Tatweels put into a piece before its glyph <see cref="Index"/> (in visual order): <see cref="Count"/> glyphs, each
    /// <see cref="Advance"/> wide but the last, which is <see cref="Last"/> wide (less where it overlaps the letter after it).</summary>
    private readonly record struct Tatweels(int Index, ushort Glyph, int Cluster, int Count, float Advance, float Last);

    /// <summary>Chinese, Japanese and Korean characters, which justify between each other: ideographs, kana, Hangul, Bopomofo
    /// and their fullwidth punctuation and symbols.</summary>
    private static bool IsCjk(int cp) =>
        cp is (>= 0x1100 and <= 0x11FF) or (>= 0x2E80 and <= 0x2FDF) or (>= 0x3000 and <= 0x9FFF) or (>= 0xA960 and <= 0xA97F)
            or (>= 0xAC00 and <= 0xD7FF) or (>= 0xF900 and <= 0xFAFF) or (>= 0xFE30 and <= 0xFE4F) or (>= 0xFF00 and <= 0xFFEF)
            or (>= 0x20000 and <= 0x3FFFF);
}
