using System.Globalization;

using Egami.Fonts.Unicode;

namespace Egami.Fonts.Layout;

/// <summary>
/// The spacing East Asian typography adds to and takes from characters before lines are filled: fullwidth punctuation trimmed
/// where it meets more punctuation (CSS Text 4 <c>text-spacing-trim</c>), space between ideographs and Latin letters or
/// digits (<c>text-autospace</c>) and advances rounded up to a character grid (<see cref="ParagraphStyle.CharacterStep"/>).
/// It writes into the advance table's spacing after and lead before each grapheme cluster.
/// </summary>
internal static class EastAsianSpacing
{
    /// <summary>Whether a style asks for any spacing that does not depend on where lines break.</summary>
    public static bool AppliesTo(ParagraphStyle style) =>
        (style.SpacingTrim & (TextSpacingTrim.TrimAdjacent | TextSpacingTrim.TrimAll)) != 0 || style.Autospace != TextAutospace.None || style.CharacterStep is not null;

    /// <summary>Whether a style asks for spacing at the edges of lines: trimming at a line's start or end, or dropping
    /// autospace at a line's end.</summary>
    public static bool AtEdges(ParagraphStyle style) =>
        (style.SpacingTrim & (TextSpacingTrim.TrimStart | TextSpacingTrim.SpaceFirst | TextSpacingTrim.TrimEnd | TextSpacingTrim.AllowEnd)) != 0
        || style.Autospace != TextAutospace.None;

    /// <summary>
    /// Adds the spacing to <paramref name="spacing"/> and <paramref name="lead"/>, per grapheme cluster start, and records the
    /// autospace after each cluster in <paramref name="autospace"/> (null when autospace is off).
    /// </summary>
    public static void Apply(string text, ParagraphStyle style, ResolvedStyle[] styles, RichText rich, int[] runOf, ParagraphRun[] runs,
        float[] advance, float[] spacing, float[] lead, float[]? autospace)
    {
        List<(int Start, int Cp, float Size)> clusters = [];
        foreach (TextSegment cluster in TextSegmenter.Graphemes(text))
        {
            int cp = TextSegmenter.CodePointAt(text, cluster.Start, out _);
            ParagraphRun run = runs[runOf[cluster.Start]];
            float size = styles[rich.SpanAt(cluster.Start) + 1].Size;
            clusters.Add((cluster.Start, run.Kind == RunKind.Text ? cp : -1, size));
        }

        TextSpacingTrim trim = style.SpacingTrim;
        if ((trim & TextSpacingTrim.TrimAll) != 0)
        {
            foreach ((int start, int cp, float size) in clusters)
            {
                float half = Half(cp, advance[start], size);
                if (IsOpening(cp))
                {
                    lead[start] -= half;
                }
                else if (IsClosing(cp))
                {
                    spacing[start] -= half;
                }
            }
        }
        else if ((trim & TextSpacingTrim.TrimAdjacent) != 0)
        {
            for (int i = 0; i < clusters.Count; i++)
            {
                (int start, int cp, float size) = clusters[i];
                if (IsOpening(cp) && i > 0 && OpensAfter(clusters[i - 1].Cp, clusters[i - 1].Size, size))
                {
                    lead[start] -= Half(cp, advance[start], size);
                }
                else if (IsClosing(cp) && i + 1 < clusters.Count && ClosesBefore(clusters[i + 1].Cp, clusters[i + 1].Size, size))
                {
                    spacing[start] -= Half(cp, advance[start], size);
                }
            }
        }

        if (autospace is not null)
        {
            TextAutospace kinds = style.Autospace;
            for (int i = 0; i + 1 < clusters.Count; i++)
            {
                (int start, int cp, float size) = clusters[i];
                int next = clusters[i + 1].Cp;
                if ((IsIdeograph(cp) && SpacesFromIdeograph(next, kinds)) || (IsIdeograph(next) && SpacesFromIdeograph(cp, kinds)))
                {
                    float gap = style.AutospaceSize * Math.Max(size, clusters[i + 1].Size);
                    spacing[start] += gap;
                    autospace[start] = gap;
                }
            }
        }

        if (style.CharacterStep is float step)
        {
            Snap(clusters, step, advance, spacing, lead);
        }
    }

    /// <summary>
    /// Rounds each wide character's width, and each run of other characters' width as a whole, up to whole steps, the extra
    /// space half before and half after, as a word processor's character grid centres text in its cells.
    /// </summary>
    private static void Snap(List<(int Start, int Cp, float Size)> clusters, float step, float[] advance, float[] spacing, float[] lead)
    {
        int groupFirst = -1;
        float groupWidth = 0;
        int groupLast = -1;
        for (int i = 0; i <= clusters.Count; i++)
        {
            bool end = i == clusters.Count;
            int cp = end ? -1 : clusters[i].Cp;
            bool narrow = !end && cp >= 0 && cp is not ('\t' or '\n' or '\r' or 0x2028 or 0x2029) && !IsWide(cp);
            if (narrow)
            {
                int s = clusters[i].Start;
                groupFirst = groupFirst < 0 ? s : groupFirst;
                groupLast = s;
                groupWidth += advance[s] + spacing[s] + lead[s];
                continue;
            }

            if (groupFirst >= 0)
            {
                float pad = Pad(groupWidth, step);
                lead[groupFirst] += pad / 2;
                spacing[groupLast] += pad / 2;
                (groupFirst, groupLast, groupWidth) = (-1, -1, 0);
            }

            if (!end && cp >= 0 && IsWide(cp))
            {
                int s = clusters[i].Start;
                float pad = Pad(advance[s] + spacing[s] + lead[s], step);
                lead[s] += pad / 2;
                spacing[s] += pad / 2;
            }
        }
    }

    private static float Pad(float width, float step)
    {
        if (width <= 0)
        {
            return 0;
        }

        float cells = MathF.Ceiling((width / step) - 1e-3f);
        return Math.Max(0, (Math.Max(cells, 1) * step) - width);
    }

    /// <summary>Half a punctuation mark's advance when its glyph is fullwidth (at least 0.9 em), else 0: proportional
    /// punctuation has no blank half to trim.</summary>
    public static float Half(int cp, float advance, float size) => advance >= 0.9f * size ? advance / 2 : 0;

    /// <summary>Whether a fullwidth opening mark is set half-width after <paramref name="previous"/>.</summary>
    private static bool OpensAfter(int previous, float previousSize, float size) =>
        IsOpening(previous) || IsMiddleDot(previous) || previous == 0x3000 || (IsClosing(previous) && previousSize >= size)
        || (previous >= 0 && UnicodeData.CategoryOf(previous) == UnicodeCategory.OpenPunctuation);

    /// <summary>Whether a fullwidth closing mark is set half-width before <paramref name="next"/>.</summary>
    private static bool ClosesBefore(int next, float nextSize, float size) =>
        IsClosing(next) || IsMiddleDot(next) || next == 0x3000 || (IsOpening(next) && nextSize > size)
        || (next >= 0 && UnicodeData.CategoryOf(next) == UnicodeCategory.ClosePunctuation);

    private static bool InFullwidthRange(int cp) => cp is >= 0x3000 and <= 0x303F || (cp > 0 && UnicodeData.GetEastAsianWidth(cp) == EastAsianWidth.Fullwidth);

    /// <summary>Fullwidth opening punctuation (CSS Text 4): Ps in U+3000-303F or fullwidth, and the quotes U+2018 and U+201C.</summary>
    public static bool IsOpening(int cp) =>
        cp is 0x2018 or 0x201C || (cp >= 0 && InFullwidthRange(cp) && UnicodeData.CategoryOf(cp) == UnicodeCategory.OpenPunctuation);

    /// <summary>Fullwidth closing punctuation (CSS Text 4): Pe in U+3000-303F or fullwidth, the quotes U+2019 and U+201D, and
    /// the ideographic and fullwidth commas and full stops.</summary>
    public static bool IsClosing(int cp) =>
        cp is 0x2019 or 0x201D or 0x3001 or 0x3002 or 0xFF0C or 0xFF0E
        || (cp >= 0 && InFullwidthRange(cp) && UnicodeData.CategoryOf(cp) == UnicodeCategory.ClosePunctuation);

    private static bool IsMiddleDot(int cp) => cp is 0x00B7 or 0x2027 or 0x30FB;

    /// <summary>Ideographs as CSS Text 4's autospace counts them: kana that is not punctuation, CJK strokes and Han.</summary>
    private static bool IsIdeograph(int cp)
    {
        if (cp is >= 0x3041 and <= 0x30FF)
        {
            return !IsPunctuation(UnicodeData.CategoryOf(cp));
        }

        return cp is (>= 0x31C0 and <= 0x31FF) or (>= 0x2E80 and <= 0x2FDF) or 0x3005 or 0x3007 or (>= 0x3021 and <= 0x3029)
            or (>= 0x3038 and <= 0x303B) or (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF)
            or (>= 0x20000 and <= 0x3FFFF);
    }

    /// <summary>Whether autospace goes between an ideograph and <paramref name="cp"/>: a letter or mark that is not wide
    /// (ideograph-alpha), or a decimal digit that is not fullwidth (ideograph-numeric).</summary>
    private static bool SpacesFromIdeograph(int cp, TextAutospace kinds)
    {
        if (cp < 0 || IsIdeograph(cp))
        {
            return false;
        }

        UnicodeCategory gc = UnicodeData.CategoryOf(cp);
        if (gc == UnicodeCategory.DecimalDigitNumber)
        {
            return (kinds & TextAutospace.IdeographNumeric) != 0 && UnicodeData.GetEastAsianWidth(cp) != EastAsianWidth.Fullwidth;
        }

        bool letter = gc is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
        return letter && (kinds & TextAutospace.IdeographAlpha) != 0 && !IsWide(cp);
    }

    private static bool IsPunctuation(UnicodeCategory gc) => gc is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation
        or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation
        or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation;

    /// <summary>Whether a code point is East Asian wide, fullwidth or halfwidth.</summary>
    public static bool IsWide(int cp) =>
        cp >= 0x1100 && UnicodeData.GetEastAsianWidth(cp) is EastAsianWidth.Wide or EastAsianWidth.Fullwidth or EastAsianWidth.Halfwidth;
}
