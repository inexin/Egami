using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Egami.Fonts.Unicode;

/// <summary>
/// Abbreviations after which a full stop does not end a sentence, such as "Mr." or "z. B.": a sentence boundary that
/// <see cref="TextSegmenter.Sentences(ReadOnlySpan{char}, SentenceAbbreviations)"/> finds after a sentence terminator (with any
/// closing punctuation and spaces after it) is dropped when the text before it ends with an entry that starts at a word start,
/// or when an entry starts there that runs on past the boundary ("z. B." over the boundary after "z. ").
/// </summary>
/// <remarks>
/// Entries match case for case, as ICU's sentence break suppressions do, so "Etc." and "etc." are different entries. An entry
/// should end with its full stop; one that does not still keeps together the boundaries inside it. Instances are immutable and
/// safe to share between threads. <see cref="ForLanguage"/> gives the lists CLDR ships (the "standard" sentence break
/// suppressions of CLDR 49; their licence is in THIRD-PARTY-NOTICES.md).
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Unicode.cs" region="sentence-abbreviations"/>
/// </example>
public sealed class SentenceAbbreviations
{
    private const string ResourceName = "Egami.Fonts.Unicode.SentenceAbbreviations.eabbr";

    private static readonly SentenceAbbreviations s_none = new([]);
    private static readonly Lazy<Dictionary<string, SentenceAbbreviations>> s_builtIn = new(LoadBuiltIn);

    private readonly string[] _entries;

    /// <summary>Every prefix of an entry that ends with a sentence terminator, with the entries that start with it.</summary>
    private readonly Dictionary<string, string[]> _byPrefix;
    private readonly Dictionary<string, string[]>.AlternateLookup<ReadOnlySpan<char>> _lookup;

    /// <summary>The lengths of the prefixes in <see cref="_byPrefix"/>, shortest first.</summary>
    private readonly int[] _prefixLengths;

    private SentenceAbbreviations(string[] entries)
    {
        _entries = entries;
        Dictionary<string, List<string>> byPrefix = new(StringComparer.Ordinal);
        foreach (string entry in entries)
        {
            for (int i = 0; i < entry.Length; i++)
            {
                if (char.IsSurrogate(entry[i]) || !IsTerminator(UnicodeData.SentenceBreakOf(entry[i])))
                {
                    continue;
                }

                string prefix = entry[..(i + 1)];
                if (!byPrefix.TryGetValue(prefix, out List<string>? list))
                {
                    byPrefix[prefix] = list = [];
                }

                if (!list.Contains(entry))
                {
                    list.Add(entry);
                }
            }
        }

        _byPrefix = byPrefix.ToDictionary(p => p.Key, p => p.Value.ToArray(), StringComparer.Ordinal);
        _lookup = _byPrefix.GetAlternateLookup<ReadOnlySpan<char>>();
        _prefixLengths = [.. _byPrefix.Keys.Select(k => k.Length).Distinct().Order()];
    }

    /// <summary>Gets an empty list: sentences break by Unicode's default rules alone.</summary>
    public static SentenceAbbreviations None => s_none;

    /// <summary>Gets the languages <see cref="ForLanguage"/> has a list for, such as <c>en</c> and <c>de</c>.</summary>
    public static IReadOnlyCollection<string> Languages => s_builtIn.Value.Keys;

    /// <summary>Gets the entries, in the order they were given.</summary>
    public IReadOnlyList<string> Entries => _entries;

    /// <summary>Gets whether the list has no entry.</summary>
    internal bool IsEmpty => _entries.Length == 0;

    /// <summary>
    /// Gets CLDR's sentence break suppressions for a language: German, English, Spanish, French, Italian, Portuguese and
    /// Russian have one. A tag with a region or script falls back to its language (<c>en-GB</c> to <c>en</c>); a language
    /// with no list gives <see cref="None"/>.
    /// </summary>
    /// <param name="languageTag">A BCP 47 language tag, such as <c>en</c> or <c>pt-BR</c>; case and <c>_</c> for <c>-</c> do
    /// not matter.</param>
    /// <returns>The shared list for the language, loaded on first use.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="languageTag"/> is null.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Unicode.cs" region="sentence-abbreviations"/>
    /// </example>
    public static SentenceAbbreviations ForLanguage(string languageTag)
    {
        ArgumentNullException.ThrowIfNull(languageTag);
        string tag = languageTag.Trim().Replace('_', '-').ToLowerInvariant();
        Dictionary<string, SentenceAbbreviations> builtIn = s_builtIn.Value;
        while (tag.Length > 0)
        {
            if (builtIn.TryGetValue(tag, out SentenceAbbreviations? found))
            {
                return found;
            }

            int dash = tag.LastIndexOf('-');
            tag = dash < 0 ? "" : tag[..dash];
        }

        return s_none;
    }

    /// <summary>Makes a list of a caller's own abbreviations.</summary>
    /// <param name="entries">The abbreviations, each with its full stop, such as <c>Dr.</c>.</param>
    /// <returns>The list.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entries"/> is null.</exception>
    /// <exception cref="ArgumentException">An entry is null or empty.</exception>
    public static SentenceAbbreviations Create(IEnumerable<string> entries) => new(Collect([], entries));

    /// <summary>Makes a list with this list's entries and more, such as a language's list with a field's own terms.</summary>
    /// <param name="entries">The abbreviations to add, each with its full stop.</param>
    /// <returns>A new list; this one is unchanged.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="entries"/> is null.</exception>
    /// <exception cref="ArgumentException">An entry is null or empty.</exception>
    public SentenceAbbreviations With(IEnumerable<string> entries) => new(Collect(_entries, entries));

    /// <summary>
    /// Whether the sentence boundary at <paramref name="boundary"/> is dropped: it follows a sentence terminator, with any
    /// closing punctuation and spaces after it, and an entry that starts at a word start ends at that terminator or runs on
    /// through it.
    /// </summary>
    internal bool Suppresses(ReadOnlySpan<char> text, int boundary)
    {
        int end = boundary;
        while (end > 0)
        {
            SentenceBreak s = UnicodeData.SentenceBreakOf(TextSegmenter.CodePointBefore(text, end, out int size));
            if (s is not (SentenceBreak.Sp or SentenceBreak.Close or SentenceBreak.Extend or SentenceBreak.Format))
            {
                if (!IsTerminator(s))
                {
                    return false;
                }

                break;
            }

            end -= size;
        }

        foreach (int length in _prefixLengths)
        {
            if (length > end)
            {
                break;
            }

            int start = end - length;
            // Most lengths start inside a word: the word start test is cheaper than the hash.
            if (IsWordStart(text, start) && _lookup.TryGetValue(text.Slice(start, length), out string[]? completions))
            {
                ReadOnlySpan<char> rest = text[start..];
                foreach (string entry in completions)
                {
                    if (rest.StartsWith(entry, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool IsTerminator(SentenceBreak s) => s is SentenceBreak.ATerm or SentenceBreak.STerm;

    /// <summary>Whether an entry may start at <paramref name="index"/>: no letter, mark, digit or connector comes before it.</summary>
    private static bool IsWordStart(ReadOnlySpan<char> text, int index)
    {
        if (index == 0)
        {
            return true;
        }

        char before = text[index - 1];
        if (char.IsAscii(before))
        {
            return !char.IsAsciiLetterOrDigit(before) && before != '_';
        }

        UnicodeCategory c = CharUnicodeInfo.GetUnicodeCategory(TextSegmenter.CodePointBefore(text, index, out _));
        return c is not (UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark or UnicodeCategory.DecimalDigitNumber
            or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber or UnicodeCategory.ConnectorPunctuation);
    }

    private static string[] Collect(string[] first, IEnumerable<string> more)
    {
        ArgumentNullException.ThrowIfNull(more);
        List<string> entries = [.. first];
        HashSet<string> seen = new(first, StringComparer.Ordinal);
        foreach (string entry in more)
        {
            if (string.IsNullOrEmpty(entry))
            {
                throw new ArgumentException("An abbreviation is null or empty.", nameof(more));
            }

            if (seen.Add(entry))
            {
                entries.Add(entry);
            }
        }

        return [.. entries];
    }

    /// <summary>Reads the lists tools/make-sentence-abbreviations.py packs: Deflate over UTF-8 lines, "@language" before each
    /// language's entries.</summary>
    private static Dictionary<string, SentenceAbbreviations> LoadBuiltIn()
    {
        using Stream stream = typeof(SentenceAbbreviations).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("The built-in sentence abbreviations are missing.");
        using DeflateStream inflated = new(stream, CompressionMode.Decompress);
        using StreamReader reader = new(inflated, Encoding.UTF8);
        Dictionary<string, SentenceAbbreviations> byLanguage = new(StringComparer.Ordinal);
        string? language = null;
        List<string> entries = [];
        while (reader.ReadLine() is string line)
        {
            if (line.StartsWith('@'))
            {
                Add();
                language = line[1..];
            }
            else if (line.Length > 0)
            {
                entries.Add(line);
            }
        }

        Add();
        return byLanguage;

        void Add()
        {
            if (language is not null)
            {
                byLanguage[language] = new SentenceAbbreviations([.. entries]);
            }

            entries.Clear();
        }
    }
}
