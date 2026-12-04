using System.Buffers;
using System.Runtime.CompilerServices;

using Egami.Fonts.Layout;
using Egami.Fonts.Layout.WordBreaking;

namespace Egami.Fonts.Unicode;

/// <summary>A range of UTF-16 units: a grapheme cluster, a word, a sentence or a run.</summary>
/// <param name="Start">The index of the first UTF-16 unit.</param>
/// <param name="Length">The number of UTF-16 units.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Unicode.cs" region="segments"/>
/// </example>
public readonly record struct TextSegment(int Start, int Length)
{
    /// <summary>Gets the index just past the segment.</summary>
    public int End => Start + Length;
}

/// <summary>
/// Text boundaries from UAX #29: extended grapheme clusters (what a reader sees as one character), words and sentences, with
/// Unicode's default rules, or for words optionally with word dictionaries for Thai, Lao, Khmer and Myanmar.
/// </summary>
/// <remarks>Unpaired surrogates count as one character each. Enumerators walk the text once and allocate nothing.</remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Unicode.cs" region="segments"/>
/// </example>
public static class TextSegmenter
{
    /// <summary>Enumerates the extended grapheme clusters of a text.</summary>
    /// <param name="text">The text.</param>
    /// <returns>An enumerator of the clusters in order.</returns>
    public static GraphemeEnumerator Graphemes(ReadOnlySpan<char> text) => new(text);

    /// <summary>
    /// Enumerates the segments between word boundaries: words, and the spaces, punctuation and symbols between them, each as its
    /// own segment.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>An enumerator of the segments in order.</returns>
    public static WordEnumerator Words(ReadOnlySpan<char> text) => new(text);

    /// <summary>
    /// Enumerates the segments between word boundaries as <see cref="Words(ReadOnlySpan{char})"/> does, except inside a run of
    /// complex-context (line breaking class SA) letters of one script, such as Thai, Lao, Khmer or Myanmar, which has no
    /// spaces between words: there a boundary falls only where the script's dictionary finds a word end, as ICU and browsers
    /// segment words. As in ICU's word rules these letters count as letters, so a word joins the digits and other letters
    /// next to it. A run of a script with no dictionary is one segment.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="dictionaries">The word dictionaries: <see langword="null"/> for <see cref="WordDictionaries.BuiltIn"/>, or
    /// <see cref="WordDictionaries.None"/> to keep each run whole.</param>
    /// <returns>An enumerator of the segments in order.</returns>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Unicode.cs" region="dictionary-words"/>
    /// </example>
    [MethodImpl(MethodImplOptions.NoInlining)] // keeps the caller's inlining budget for the walk
    public static DictionaryWordEnumerator Words(ReadOnlySpan<char> text, WordDictionaries? dictionaries)
    {
        WordDictionaries set = dictionaries ?? WordDictionaries.BuiltIn;
        return new DictionaryWordEnumerator(text, set.IsEmpty ? null : set);
    }

    /// <summary>
    /// Enumerates the sentences of a text with Unicode's default sentence rules: each sentence runs to the start of the next, so it
    /// keeps its closing punctuation, the spaces after it and a paragraph separator that ends it.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <returns>An enumerator of the sentences in order.</returns>
    /// <remarks>The default rules know no abbreviations: "Mr. Smith" breaks after "Mr. ", while "e.g. the" does not, because a
    /// lowercase letter follows. <see cref="Sentences(ReadOnlySpan{char}, SentenceAbbreviations)"/> keeps abbreviations
    /// together.</remarks>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Unicode.cs" region="sentences"/>
    /// </example>
    public static SentenceEnumerator Sentences(ReadOnlySpan<char> text) => new(text, null);

    /// <summary>
    /// Enumerates the sentences of a text as <see cref="Sentences(ReadOnlySpan{char})"/> does, except that a boundary after an
    /// abbreviation in <paramref name="abbreviations"/> is dropped, so "Mr. Smith" stays in one sentence.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="abbreviations">The abbreviations, such as <see cref="SentenceAbbreviations.ForLanguage"/> gives; null or
    /// <see cref="SentenceAbbreviations.None"/> for Unicode's default rules alone.</param>
    /// <returns>An enumerator of the sentences in order.</returns>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Unicode.cs" region="sentence-abbreviations"/>
    /// </example>
    public static SentenceEnumerator Sentences(ReadOnlySpan<char> text, SentenceAbbreviations? abbreviations) =>
        new(text, abbreviations is { IsEmpty: false } ? abbreviations : null);

    /// <summary>Gets whether an index is an extended grapheme cluster boundary.</summary>
    /// <param name="text">The text.</param>
    /// <param name="index">An index from 0 to the text's length.</param>
    /// <returns><see langword="true"/> at the start and end of the text and between clusters.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or past the end.</exception>
    public static bool IsGraphemeBoundary(ReadOnlySpan<char> text, int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, text.Length);
        if (index == 0 || index == text.Length)
        {
            return true;
        }

        // A cluster never continues past a control, CR or LF except CR LF, so the walk can start just after the last one.
        int start = index - 1;
        while (start > 0)
        {
            int cp = CodePointBefore(text, start, out int size);
            GraphemeClusterBreak g = UnicodeData.GraphemeBreakOf(cp);
            if (g is GraphemeClusterBreak.Control or GraphemeClusterBreak.LF || (g == GraphemeClusterBreak.CR && text[start] != '\n'))
            {
                break;
            }

            start -= size;
        }

        int boundary = Math.Max(start, 0);
        while (boundary < index)
        {
            boundary = NextGraphemeBoundary(text, boundary);
        }

        return boundary == index;
    }

    /// <summary>Gets whether an index is a sentence boundary.</summary>
    /// <param name="text">The text.</param>
    /// <param name="index">An index from 0 to the text's length.</param>
    /// <returns><see langword="true"/> at the start and end of the text and between sentences.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or past the end.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Unicode.cs" region="sentences"/>
    /// </example>
    public static bool IsSentenceBoundary(ReadOnlySpan<char> text, int index) => IsSentenceBoundary(text, index, null);

    /// <summary>Gets whether an index is a sentence boundary, as
    /// <see cref="Sentences(ReadOnlySpan{char}, SentenceAbbreviations)"/> finds them.</summary>
    /// <param name="text">The text.</param>
    /// <param name="index">An index from 0 to the text's length.</param>
    /// <param name="abbreviations">The abbreviations whose boundaries are dropped; null or
    /// <see cref="SentenceAbbreviations.None"/> for Unicode's default rules alone.</param>
    /// <returns><see langword="true"/> at the start and end of the text and between sentences.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or past the end.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Unicode.cs" region="sentence-abbreviations"/>
    /// </example>
    public static bool IsSentenceBoundary(ReadOnlySpan<char> text, int index, SentenceAbbreviations? abbreviations)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, text.Length);
        if (index == 0 || index == text.Length)
        {
            return true;
        }

        // A sentence always ends after a paragraph separator (rule SB4) except between CR and LF, and no abbreviation drops that
        // boundary, so the walk can start just after the last one.
        int start = index;
        while (start > 0)
        {
            int cp = CodePointBefore(text, start, out int size);
            SentenceBreak s = UnicodeData.SentenceBreakOf(cp);
            if (s is SentenceBreak.Sep or SentenceBreak.LF || (s == SentenceBreak.CR && text[start] != '\n'))
            {
                break;
            }

            start -= size;
        }

        SentenceState state = default;
        state.LookAhead = -1;
        int boundary = start;
        abbreviations = abbreviations is { IsEmpty: false } ? abbreviations : null;
        while (boundary < index)
        {
            boundary = NextSentenceBoundary(text, boundary, ref state);
            if (abbreviations is not null)
            {
                boundary = SkipAbbreviations(text, boundary, ref state, abbreviations);
            }
        }

        return boundary == index;
    }

    /// <summary>
    /// The next sentence boundary after <paramref name="start"/>, which must be a boundary; <paramref name="state"/> holds the walk
    /// over every code point before <paramref name="start"/> (default at the start of the text or after a paragraph separator) and
    /// is carried to the boundary returned.
    /// </summary>
    internal static int NextSentenceBoundary(ReadOnlySpan<char> text, int start, ref SentenceState state)
    {
        if (start >= text.Length)
        {
            return text.Length;
        }

        int cp = CodePointAt(text, start, out int size);
        state.Advance(UnicodeData.SentenceBreakOf(cp));
        int pos = start + size;
        while (pos < text.Length)
        {
            cp = CodePointAt(text, pos, out size);
            SentenceBreak cur = UnicodeData.SentenceBreakOf(cp);
            if (IsSentenceBreak(text, pos, ref state, cur))
            {
                return pos;
            }

            state.Advance(cur);
            pos += size;
        }

        return text.Length;
    }

    /// <summary>Moves past the boundaries <paramref name="abbreviations"/> drops, from <paramref name="boundary"/> on.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static int SkipAbbreviations(ReadOnlySpan<char> text, int boundary, ref SentenceState state, SentenceAbbreviations abbreviations)
    {
        while (boundary < text.Length && abbreviations.Suppresses(text, boundary))
        {
            boundary = NextSentenceBoundary(text, boundary, ref state);
        }

        return boundary;
    }

    /// <summary>Whether rules SB3 to SB998 break before <paramref name="cur"/>, the class of the code point at <paramref name="pos"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsSentenceBreak(ReadOnlySpan<char> text, int pos, ref SentenceState state, SentenceBreak cur)
    {
        SentenceBreak raw = state.Raw;
        if (raw is SentenceBreak.Sep or SentenceBreak.CR or SentenceBreak.LF)
        {
            return !(raw == SentenceBreak.CR && cur == SentenceBreak.LF); // SB3, SB4
        }

        if (cur is SentenceBreak.Extend or SentenceBreak.Format)
        {
            return false; // SB5
        }

        SentenceBreak p1 = state.Effective;
        if (p1 == SentenceBreak.ATerm
            && (cur == SentenceBreak.Numeric || cur == SentenceBreak.Upper && state.Previous is SentenceBreak.Upper or SentenceBreak.Lower))
        {
            return false; // SB6, SB7
        }

        return state.Sequence != TermSequence.None && IsTermBreak(text, pos, ref state, cur);
    }

    /// <summary>Rules SB8 to SB11, after a sentence terminator, its closing punctuation and its spaces.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsTermBreak(ReadOnlySpan<char> text, int pos, ref SentenceState state, SentenceBreak cur)
    {
        if (cur is SentenceBreak.SContinue or SentenceBreak.STerm or SentenceBreak.ATerm)
        {
            return false; // SB8a
        }

        if (cur is SentenceBreak.Sp or SentenceBreak.Sep or SentenceBreak.CR or SentenceBreak.LF
            || cur == SentenceBreak.Close && state.Sequence == TermSequence.Term)
        {
            return false; // SB9, SB10
        }

        return !(state.ATermSequence && LowerFollows(text, pos, ref state)); // SB8, SB11
    }

    /// <summary>
    /// Whether the first code point from <paramref name="pos"/> on that is OLetter, Upper, Lower, a paragraph separator or a
    /// sentence terminator is Lower (rule SB8). The answer holds for every later index up to that code point, so it is kept in
    /// <paramref name="state"/>: each part of the text is scanned once however long the run of closing punctuation and spaces.
    /// </summary>
    private static bool LowerFollows(ReadOnlySpan<char> text, int pos, ref SentenceState state)
    {
        if (state.LookAhead >= pos)
        {
            return state.LowerAhead;
        }

        while (pos < text.Length)
        {
            SentenceBreak s = UnicodeData.SentenceBreakOf(CodePointAt(text, pos, out int size));
            if (s is SentenceBreak.OLetter or SentenceBreak.Upper or SentenceBreak.Lower or SentenceBreak.Sep or SentenceBreak.CR
                or SentenceBreak.LF or SentenceBreak.STerm or SentenceBreak.ATerm)
            {
                state.LookAhead = pos;
                state.LowerAhead = s == SentenceBreak.Lower;
                return state.LowerAhead;
            }

            pos += size;
        }

        state.LookAhead = text.Length;
        state.LowerAhead = false;
        return false;
    }

    /// <summary>The next grapheme cluster boundary after <paramref name="start"/>, which must be a boundary.</summary>
    internal static int NextGraphemeBoundary(ReadOnlySpan<char> text, int start)
    {
        if (start >= text.Length)
        {
            return text.Length;
        }

        int cp = CodePointAt(text, start, out int size);
        GraphemeClusterBreak prev = UnicodeData.GraphemeBreakOf(cp);
        int regional = prev == GraphemeClusterBreak.RegionalIndicator ? 1 : 0;
        EmojiState emoji = UnicodeData.HasFlag(cp, UnicodeTables.ExtendedPictographicFlag) ? EmojiState.Pictographic : EmojiState.None;
        ConjunctState conjunct = UnicodeData.IndicConjunctBreakOf(cp) == IndicConjunctBreak.Consonant ? ConjunctState.Consonant : ConjunctState.None;
        int pos = start + size;
        while (pos < text.Length)
        {
            cp = CodePointAt(text, pos, out size);
            GraphemeClusterBreak cur = UnicodeData.GraphemeBreakOf(cp);
            IndicConjunctBreak incb = UnicodeData.IndicConjunctBreakOf(cp);
            bool pictographic = UnicodeData.HasFlag(cp, UnicodeTables.ExtendedPictographicFlag);
            if (IsGraphemeBreak(prev, cur, regional, emoji, conjunct, incb, pictographic))
            {
                return pos;
            }

            regional = cur == GraphemeClusterBreak.RegionalIndicator ? regional + 1 : 0;
            emoji = pictographic ? EmojiState.Pictographic
                : emoji == EmojiState.Pictographic && cur == GraphemeClusterBreak.Extend ? EmojiState.Pictographic
                : emoji == EmojiState.Pictographic && cur == GraphemeClusterBreak.ZWJ ? EmojiState.PictographicZwj
                : EmojiState.None;
            conjunct = incb switch
            {
                IndicConjunctBreak.Consonant => ConjunctState.Consonant,
                IndicConjunctBreak.Linker when conjunct != ConjunctState.None => ConjunctState.ConsonantLinker,
                IndicConjunctBreak.Extend => conjunct,
                _ => ConjunctState.None,
            };
            prev = cur;
            pos += size;
        }

        return text.Length;
    }

    /// <summary>
    /// The next word boundary after <paramref name="start"/>, which must be a boundary; <paramref name="state"/> holds the walk over
    /// every code point before <paramref name="start"/> (default at the start of the text) and is carried to the boundary returned.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int NextWordBoundary(ReadOnlySpan<char> text, int start, ref WordState state) =>
        NextWordBoundary<Uax29Words>(text, start, ref state);

    /// <inheritdoc cref="NextWordBoundary(ReadOnlySpan{char}, int, ref WordState)"/>
    /// <typeparam name="TClasses">Whether complex-context letters walk as ALetter; a struct, so each walk compiles on its own.</typeparam>
    internal static int NextWordBoundary<TClasses>(ReadOnlySpan<char> text, int start, ref WordState state)
        where TClasses : struct, IWordClasses
    {
        if (start >= text.Length)
        {
            return text.Length;
        }

        int pos = start + Advance<TClasses>(ref state, text, start);
        while (pos < text.Length)
        {
            int cp = CodePointAt(text, pos, out int size);
            if (IsWordBreak<TClasses>(text, pos + size, state, WordBreakOf<TClasses>(cp), UnicodeData.HasFlag(cp, UnicodeTables.ExtendedPictographicFlag)))
            {
                return pos;
            }

            pos += Advance<TClasses>(ref state, text, pos);
        }

        return text.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int CodePointAt(ReadOnlySpan<char> text, int index, out int size)
    {
        char c = text[index];
        if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
        {
            size = 2;
            return char.ConvertToUtf32(c, text[index + 1]);
        }

        size = 1;
        return c;
    }

    internal static int CodePointBefore(ReadOnlySpan<char> text, int index, out int size)
    {
        char c = text[index - 1];
        if (char.IsLowSurrogate(c) && index >= 2 && char.IsHighSurrogate(text[index - 2]))
        {
            size = 2;
            return char.ConvertToUtf32(text[index - 2], c);
        }

        size = 1;
        return c;
    }

    private static bool IsGraphemeBreak(GraphemeClusterBreak prev, GraphemeClusterBreak cur, int regional, EmojiState emoji, ConjunctState conjunct,
        IndicConjunctBreak incb, bool pictographic)
    {
        if (prev == GraphemeClusterBreak.CR && cur == GraphemeClusterBreak.LF)
        {
            return false; // GB3
        }

        if (prev is GraphemeClusterBreak.Control or GraphemeClusterBreak.CR or GraphemeClusterBreak.LF
            || cur is GraphemeClusterBreak.Control or GraphemeClusterBreak.CR or GraphemeClusterBreak.LF)
        {
            return true; // GB4, GB5
        }

        if (prev == GraphemeClusterBreak.L && cur is GraphemeClusterBreak.L or GraphemeClusterBreak.V or GraphemeClusterBreak.LV or GraphemeClusterBreak.LVT)
        {
            return false; // GB6
        }

        if (prev is GraphemeClusterBreak.LV or GraphemeClusterBreak.V && cur is GraphemeClusterBreak.V or GraphemeClusterBreak.T)
        {
            return false; // GB7
        }

        if (prev is GraphemeClusterBreak.LVT or GraphemeClusterBreak.T && cur == GraphemeClusterBreak.T)
        {
            return false; // GB8
        }

        if (cur is GraphemeClusterBreak.Extend or GraphemeClusterBreak.ZWJ or GraphemeClusterBreak.SpacingMark || prev == GraphemeClusterBreak.Prepend)
        {
            return false; // GB9, GB9a, GB9b
        }

        if (conjunct == ConjunctState.ConsonantLinker && incb == IndicConjunctBreak.Consonant)
        {
            return false; // GB9c
        }

        if (emoji == EmojiState.PictographicZwj && pictographic)
        {
            return false; // GB11
        }

        return !(prev == GraphemeClusterBreak.RegionalIndicator && cur == GraphemeClusterBreak.RegionalIndicator && (regional & 1) == 1); // GB12, GB13, GB999
    }

    /// <summary>
    /// A code point's word break class; with <see cref="IcuWords"/>, complex-context letters (Other in UAX #29) are ALetter, as
    /// in ICU's word rules, so a run of them stays one word for the dictionaries to split.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static WordBreak WordBreakOf<TClasses>(int cp)
        where TClasses : struct, IWordClasses
    {
        WordBreak w = UnicodeData.WordBreakOf(cp);
        return TClasses.ComplexAsLetter && w == WordBreak.Other && cp >= 0x0E01 && UnicodeData.LineBreakClassOf(cp) == LineBreakClass.ComplexContext ? WordBreak.ALetter : w;
    }

    private static bool IsIgnorable(WordBreak w) => w is WordBreak.Extend or WordBreak.Format or WordBreak.ZWJ;

    private static bool IsAHLetter(WordBreak w) => w is WordBreak.ALetter or WordBreak.HebrewLetter;

    private static bool IsMidNumLetQ(WordBreak w) => w is WordBreak.MidNumLet or WordBreak.SingleQuote;

    /// <summary>Takes the code point at <paramref name="index"/> into the walk's state (rule WB4 folds ignorables into what precedes them).</summary>
    /// <returns>The code point's size in UTF-16 units.</returns>
    private static int Advance<TClasses>(ref WordState state, ReadOnlySpan<char> text, int index)
        where TClasses : struct, IWordClasses
    {
        WordBreak cur = WordBreakOf<TClasses>(CodePointAt(text, index, out int size));
        if (IsIgnorable(cur) && state.HasEffective && state.Effective is not (WordBreak.CR or WordBreak.LF or WordBreak.Newline))
        {
            state = state with { Raw = cur };
        }
        else
        {
            int regional = cur == WordBreak.RegionalIndicator ? state.Regional + 1 : 0;
            state = new WordState(cur, cur, state.HasEffective ? state.Effective : WordBreak.Other, true, regional);
        }

        return size;
    }

    private static bool IsWordBreak<TClasses>(ReadOnlySpan<char> text, int afterCurrent, in WordState state, WordBreak cur, bool pictographic)
        where TClasses : struct, IWordClasses
    {
        WordBreak raw = state.Raw;
        if (raw == WordBreak.CR && cur == WordBreak.LF)
        {
            return false; // WB3
        }

        if (raw is WordBreak.Newline or WordBreak.CR or WordBreak.LF || cur is WordBreak.Newline or WordBreak.CR or WordBreak.LF)
        {
            return true; // WB3a, WB3b
        }

        if (raw == WordBreak.ZWJ && pictographic)
        {
            return false; // WB3c
        }

        if (raw == WordBreak.WSegSpace && cur == WordBreak.WSegSpace)
        {
            return false; // WB3d
        }

        if (IsIgnorable(cur))
        {
            return false; // WB4
        }

        WordBreak p1 = state.Effective;
        WordBreak p2 = state.Previous;
        if (IsAHLetter(p1) && IsAHLetter(cur))
        {
            return false; // WB5
        }

        if (IsAHLetter(p1) && (cur == WordBreak.MidLetter || IsMidNumLetQ(cur)) && IsAHLetter(NextEffective<TClasses>(text, afterCurrent)))
        {
            return false; // WB6
        }

        if (IsAHLetter(p2) && (p1 == WordBreak.MidLetter || IsMidNumLetQ(p1)) && IsAHLetter(cur))
        {
            return false; // WB7
        }

        if (p1 == WordBreak.HebrewLetter && cur == WordBreak.SingleQuote)
        {
            return false; // WB7a
        }

        if (p1 == WordBreak.HebrewLetter && cur == WordBreak.DoubleQuote && NextEffective<TClasses>(text, afterCurrent) == WordBreak.HebrewLetter)
        {
            return false; // WB7b
        }

        if (p2 == WordBreak.HebrewLetter && p1 == WordBreak.DoubleQuote && cur == WordBreak.HebrewLetter)
        {
            return false; // WB7c
        }

        if ((p1 == WordBreak.Numeric || IsAHLetter(p1)) && cur == WordBreak.Numeric || p1 == WordBreak.Numeric && IsAHLetter(cur))
        {
            return false; // WB8, WB9, WB10
        }

        if (p2 == WordBreak.Numeric && (p1 == WordBreak.MidNum || IsMidNumLetQ(p1)) && cur == WordBreak.Numeric)
        {
            return false; // WB11
        }

        if (p1 == WordBreak.Numeric && (cur == WordBreak.MidNum || IsMidNumLetQ(cur)) && NextEffective<TClasses>(text, afterCurrent) == WordBreak.Numeric)
        {
            return false; // WB12
        }

        if (p1 == WordBreak.Katakana && cur == WordBreak.Katakana)
        {
            return false; // WB13
        }

        if ((IsAHLetter(p1) || p1 is WordBreak.Numeric or WordBreak.Katakana or WordBreak.ExtendNumLet) && cur == WordBreak.ExtendNumLet)
        {
            return false; // WB13a
        }

        if (p1 == WordBreak.ExtendNumLet && (IsAHLetter(cur) || cur is WordBreak.Numeric or WordBreak.Katakana))
        {
            return false; // WB13b
        }

        return !(p1 == WordBreak.RegionalIndicator && cur == WordBreak.RegionalIndicator && (state.Regional & 1) == 1); // WB15, WB16, WB999
    }

    /// <summary>The class of the next code point that is not Extend, Format or ZWJ, or Other at the end.</summary>
    private static WordBreak NextEffective<TClasses>(ReadOnlySpan<char> text, int index)
        where TClasses : struct, IWordClasses
    {
        while (index < text.Length)
        {
            WordBreak w = WordBreakOf<TClasses>(CodePointAt(text, index, out int size));
            if (!IsIgnorable(w))
            {
                return w;
            }

            index += size;
        }

        return WordBreak.Other;
    }

    private enum EmojiState : byte
    {
        None,
        Pictographic,
        PictographicZwj,
    }

    private enum ConjunctState : byte
    {
        None,
        Consonant,
        ConsonantLinker,
    }

    /// <summary>
    /// The word walk's state: the last code point's class, the last two classes after rule WB4 (Other before the text), and the
    /// number of regional indicators in a row.
    /// </summary>
    // Complex-context letters lie in Thai to Tai Tham (U+0E01 to U+1AAF) and Myanmar Extended-B to Tai Viet (U+A9E0 to
    // U+AADF); a cheaper test than the table for most text.
    private const char FirstComplex = (char)0x0E01;
    private const char LastComplex = (char)0x1AAF;
    private const char FirstComplexB = (char)0xA9E0;
    private const char LastComplexB = (char)0xAADF;

    /// <summary>Gets whether a character lies in a block with complex-context (SA) letters.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool MayBeComplex(char c) =>
        (uint)(c - FirstComplex) <= LastComplex - FirstComplex || (uint)(c - FirstComplexB) <= LastComplexB - FirstComplexB;

    /// <summary>The index of the first character from <paramref name="start"/> on that may be a complex-context letter, or -1.</summary>
    internal static int NextComplexCandidate(ReadOnlySpan<char> text, int start)
    {
        ReadOnlySpan<char> rest = text[start..];
        int found = rest.IndexOfAny(ComplexBlocks);
        int foundB = (found < 0 ? rest : rest[..found]).IndexOfAny(ComplexBlocksB);
        found = foundB >= 0 ? foundB : found;
        return found < 0 ? -1 : start + found;
    }

    // Each a single range, which SearchValues vectorizes as a range test.
    private static readonly SearchValues<char> ComplexBlocks = SearchValues.Create(Range(FirstComplex, LastComplex));
    private static readonly SearchValues<char> ComplexBlocksB = SearchValues.Create(Range(FirstComplexB, LastComplexB));

    private static string Range(char first, char last)
    {
        var chars = new char[last - first + 1];
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] = (char)(first + i);
        }

        return new string(chars);
    }

    /// <summary>Which word break classes a walk uses.</summary>
    internal interface IWordClasses
    {
        /// <summary>Gets whether complex-context (SA) letters count as ALetter, as in ICU's word rules.</summary>
        static abstract bool ComplexAsLetter { get; }
    }

    /// <summary>Unicode's default classes (UAX #29).</summary>
    internal readonly struct Uax29Words : IWordClasses
    {
        public static bool ComplexAsLetter => false;
    }

    /// <summary>ICU's classes, for the dictionary walk: complex-context letters are ALetter.</summary>
    internal readonly struct IcuWords : IWordClasses
    {
        public static bool ComplexAsLetter => true;
    }

    internal readonly record struct WordState(WordBreak Raw, WordBreak Effective, WordBreak Previous, bool HasEffective, int Regional);

    /// <summary>Where the sentence walk stands after a terminator (rules SB8 to SB11).</summary>
    internal enum TermSequence : byte
    {
        /// <summary>Not after a terminator.</summary>
        None,

        /// <summary>After a terminator and any closing punctuation.</summary>
        Term,

        /// <summary>After a terminator, any closing punctuation and one or more spaces.</summary>
        Space,
    }

    /// <summary>
    /// The sentence walk's state: the last code point's class, the last two classes after rule SB5 (Other before the text), where
    /// the walk stands after a terminator, and the cached look-ahead of rule SB8.
    /// </summary>
    internal struct SentenceState
    {
        public SentenceBreak Raw;
        public SentenceBreak Effective;
        public SentenceBreak Previous;
        public bool HasEffective;
        public TermSequence Sequence;

        /// <summary>Whether the terminator of <see cref="Sequence"/> is ATerm.</summary>
        public bool ATermSequence;

        /// <summary>Whether the code point at <see cref="LookAhead"/> is Lower.</summary>
        public bool LowerAhead;

        /// <summary>The index rule SB8's look-ahead stopped at; the text's length when it found nothing; -1 before the first.</summary>
        public int LookAhead;

        /// <summary>Takes a code point's class into the state; rule SB5 folds Extend and Format into what precedes them, except at
        /// the start of the text and after a paragraph separator.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Advance(SentenceBreak cur)
        {
            Raw = cur;
            if (cur is SentenceBreak.Extend or SentenceBreak.Format && HasEffective
                && Effective is not (SentenceBreak.Sep or SentenceBreak.CR or SentenceBreak.LF))
            {
                return;
            }

            Previous = HasEffective ? Effective : SentenceBreak.Other;
            Effective = cur;
            HasEffective = true;
            switch (cur)
            {
                case SentenceBreak.STerm:
                case SentenceBreak.ATerm:
                    Sequence = TermSequence.Term;
                    ATermSequence = cur == SentenceBreak.ATerm;
                    break;
                case SentenceBreak.Close when Sequence == TermSequence.Term:
                    break;
                case SentenceBreak.Sp when Sequence != TermSequence.None:
                    Sequence = TermSequence.Space;
                    break;
                default:
                    Sequence = TermSequence.None;
                    break;
            }
        }
    }
}

/// <summary>Enumerates extended grapheme clusters; get one from <see cref="TextSegmenter.Graphemes(ReadOnlySpan{char})"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Unicode.cs" region="segments"/>
/// </example>
public ref struct GraphemeEnumerator
{
    private readonly ReadOnlySpan<char> _text;
    private int _next;

    internal GraphemeEnumerator(ReadOnlySpan<char> text)
    {
        _text = text;
        Current = default;
        _next = 0;
    }

    /// <summary>Gets the current cluster.</summary>
    public TextSegment Current { get; private set; }

    /// <summary>Returns this enumerator, for <c>foreach</c>.</summary>
    /// <returns>This enumerator.</returns>
    public readonly GraphemeEnumerator GetEnumerator() => this;

    /// <summary>Moves to the next cluster.</summary>
    /// <returns><see langword="false"/> at the end of the text.</returns>
    public bool MoveNext()
    {
        if (_next >= _text.Length)
        {
            return false;
        }

        int end = TextSegmenter.NextGraphemeBoundary(_text, _next);
        Current = new TextSegment(_next, end - _next);
        _next = end;
        return true;
    }
}

/// <summary>Enumerates sentences; get one from <see cref="TextSegmenter.Sentences(ReadOnlySpan{char})"/> or
/// <see cref="TextSegmenter.Sentences(ReadOnlySpan{char}, SentenceAbbreviations)"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Unicode.cs" region="sentences"/>
/// </example>
public ref struct SentenceEnumerator
{
    private readonly ReadOnlySpan<char> _text;
    private int _next;
    private TextSegmenter.SentenceState _state;
    private readonly SentenceAbbreviations? _abbreviations;

    internal SentenceEnumerator(ReadOnlySpan<char> text, SentenceAbbreviations? abbreviations)
    {
        _text = text;
        _abbreviations = abbreviations;
        Current = default;
        _next = 0;
        _state = default;
        _state.LookAhead = -1;
    }

    /// <summary>Gets the current sentence.</summary>
    public TextSegment Current { get; private set; }

    /// <summary>Returns this enumerator, for <c>foreach</c>.</summary>
    /// <returns>This enumerator.</returns>
    public readonly SentenceEnumerator GetEnumerator() => this;

    /// <summary>Moves to the next sentence.</summary>
    /// <returns><see langword="false"/> at the end of the text.</returns>
    public bool MoveNext()
    {
        if (_next >= _text.Length)
        {
            return false;
        }

        int end = TextSegmenter.NextSentenceBoundary(_text, _next, ref _state);
        if (_abbreviations is not null)
        {
            end = TextSegmenter.SkipAbbreviations(_text, end, ref _state, _abbreviations);
        }
        Current = new TextSegment(_next, end - _next);
        _next = end;
        return true;
    }
}

/// <summary>Enumerates the segments between word boundaries; get one from <see cref="TextSegmenter.Words(ReadOnlySpan{char})"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Unicode.cs" region="segments"/>
/// </example>
public ref struct WordEnumerator
{
    private readonly ReadOnlySpan<char> _text;
    private int _next;
    private TextSegmenter.WordState _state;

    internal WordEnumerator(ReadOnlySpan<char> text)
    {
        _text = text;
        Current = default;
        _next = 0;
        _state = default;
    }

    /// <summary>Gets the current segment.</summary>
    public TextSegment Current { get; private set; }

    /// <summary>Returns this enumerator, for <c>foreach</c>.</summary>
    /// <returns>This enumerator.</returns>
    public readonly WordEnumerator GetEnumerator() => this;

    /// <summary>Moves to the next segment.</summary>
    /// <returns><see langword="false"/> at the end of the text.</returns>
    public bool MoveNext()
    {
        if (_next >= _text.Length)
        {
            return false;
        }

        int end = TextSegmenter.NextWordBoundary(_text, _next, ref _state);
        Current = new TextSegment(_next, end - _next);
        _next = end;
        return true;
    }
}

/// <summary>
/// Enumerates word segments with word dictionaries; get one from
/// <see cref="TextSegmenter.Words(ReadOnlySpan{char}, WordDictionaries)"/>. Complex-context letters walk as ALetter, as in ICU's
/// word rules, so their runs stay whole, and the dictionaries split them at word ends; a word end before the rule boundary
/// leaves the rule walk ahead, to resume from there.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Unicode.cs" region="dictionary-words"/>
/// </example>
public ref struct DictionaryWordEnumerator
{
    private readonly ReadOnlySpan<char> _text;

    /// <summary>Whether the text holds no complex-context letters, so that the plain UAX #29 walk gives the same segments.</summary>
    private readonly bool _plain;
    private int _next;

    /// <summary>Where the rule walk has reached; <see cref="_state"/> is the walk's state there. It runs ahead of
    /// <see cref="_next"/> when a word inside a complex-context run ends first.</summary>
    private int _walked;
    private TextSegmenter.WordState _state;
    /// <summary>The next complex-context letter at or after where the last search began (int.MaxValue for none): segments
    /// before it need no dictionary.</summary>
    private int _complex;

    private readonly WordDictionaries? _set;

    /// <summary>The dictionary segmenter, taken from a per-thread cache when the walk first meets a complex-context letter, so
    /// that the enumerator stays small; <see cref="Dispose"/> returns it.</summary>
    private SegmenterBox? _words;

    internal DictionaryWordEnumerator(ReadOnlySpan<char> text, WordDictionaries? set)
    {
        _text = text;
        Current = default;
        _next = 0;
        _walked = 0;
        _state = default;
        _set = set;
        _words = null;
        int found = TextSegmenter.NextComplexCandidate(text, 0);
        _plain = found < 0;
        _complex = found < 0 || set is null ? int.MaxValue : found;
    }

    /// <summary>Gets the current segment.</summary>
    public TextSegment Current { get; private set; }

    /// <summary>Returns this enumerator, for <c>foreach</c>.</summary>
    /// <returns>This enumerator.</returns>
    public readonly DictionaryWordEnumerator GetEnumerator() => this;

    /// <summary>Moves to the next segment.</summary>
    /// <returns><see langword="false"/> at the end of the text.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool MoveNext()
    {
        if (_next >= _text.Length)
        {
            return false;
        }

        int end = _plain ? TextSegmenter.NextWordBoundary(_text, _next, ref _state) : NextWithComplex();
        Current = new TextSegment(_next, end - _next);
        _next = end;
        return true;
    }

    /// <summary>The next boundary in text with complex-context letters: the ICU walk, split at the dictionaries' word ends.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int NextWithComplex()
    {
        int end = _walked > _next ? _walked : (_walked = TextSegmenter.NextWordBoundary<TextSegmenter.IcuWords>(_text, _next, ref _state));
        return _complex < end ? WordEnd() : end;
    }

    /// <summary>Returns the dictionary segmenter to the per-thread cache; <c>foreach</c> calls this at the end.</summary>
    public void Dispose()
    {
        if (_words is not null)
        {
            SegmenterBox.Return(_words);
            _words = null;
        }
    }

    /// <summary>The first dictionary word end inside a complex-context run before the rule boundary, or the boundary.</summary>
    private int WordEnd()
    {
        _words ??= SegmenterBox.Take(_set!);
        for (int i = Math.Max(_next + 1, _complex); i < _walked; i++)
        {
            if (TextSegmenter.MayBeComplex(_text[i]) && DictionarySegmenter.IsInsideRun(_text, i) && _words!.Segmenter.IsWordEnd(_text, i))
            {
                return i;
            }
        }

        int found = TextSegmenter.NextComplexCandidate(_text, _walked);
        _complex = found < 0 ? int.MaxValue : found;
        return _walked;
    }

    /// <summary>A <see cref="DictionarySegmenter"/> on the heap, kept per thread so that enumerating allocates nothing.</summary>
    private sealed class SegmenterBox
    {
        [ThreadStatic]
        private static SegmenterBox? t_cached;

        public DictionarySegmenter Segmenter;

        public static SegmenterBox Take(WordDictionaries set)
        {
            SegmenterBox box = t_cached ?? new SegmenterBox();
            t_cached = null;
            box.Segmenter = new DictionarySegmenter(set);
            return box;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Return(SegmenterBox box)
        {
            box.Segmenter = default;
            t_cached = box;
        }
    }
}
