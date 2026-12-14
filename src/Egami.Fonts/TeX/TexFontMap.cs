using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Egami.Fonts.TeX;

/// <summary>How a map line asks for its font file to be embedded in output.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-map"/>
/// </example>
public enum TexFontEmbedding
{
    /// <summary>Not embedded: the line names no font file, or marks it so.</summary>
    None,

    /// <summary>Only the glyphs used (a single <c>&lt;</c>, and the dvipdfm form).</summary>
    Subset,

    /// <summary>The whole file (<c>&lt;&lt;</c>).</summary>
    Full,
}

/// <summary>One line of a font map: the outline font behind a TFM name.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-map"/>
/// </example>
public sealed class TexFontMapEntry
{
    internal TexFontMapEntry(string tfmName) => TfmName = tfmName;

    /// <summary>Gets the TFM name the line is for, such as "ptmr8r".</summary>
    public string TfmName { get; }

    /// <summary>Gets the PostScript name of the font, or <see langword="null"/>.</summary>
    public string? PostScriptName { get; internal set; }

    /// <summary>Gets pdfTeX's font descriptor flags, or <see langword="null"/>.</summary>
    public int? Flags { get; internal set; }

    /// <summary>Gets the font file, such as "utmr8a.pfb", or <see langword="null"/>.</summary>
    public string? FontFile { get; internal set; }

    /// <summary>Gets the encoding file, such as "8r.enc", or <see langword="null"/> for the font's own encoding.</summary>
    public string? EncodingFile { get; internal set; }

    /// <summary>Gets what the line asks of the font file.</summary>
    public TexFontEmbedding Embedding { get; internal set; }

    /// <summary>Gets the slant: x grows by this times y. 0 when the line gives none.</summary>
    public double Slant { get; internal set; }

    /// <summary>Gets the horizontal scale; 1 when the line gives none.</summary>
    public double Extend { get; internal set; } = 1;

    /// <summary>Gets the PostScript in quotes, such as ".167 SlantFont", or <see langword="null"/>.</summary>
    public string? Special { get; internal set; }

    /// <summary>Gets the other files a dvips line downloads, such as headers.</summary>
    public IReadOnlyList<string> HeaderFiles { get; internal set; } = [];
}

/// <summary>
/// A font map file (<c>pdftex.map</c>, <c>psfonts.map</c> or a dvipdfm map): for TFM names, their outline fonts and encodings.
/// Immutable and safe to share across threads.
/// </summary>
/// <remarks>
/// <para>
/// Lines of the dvips and pdfTeX form (as their manuals describe it) and of the dvipdfm form
/// (<c>tfmname encoding fontfile -s slant -e extend</c>) may be mixed. Of several lines for one name the first counts.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-map"/>
/// </example>
public sealed class TexFontMap
{
    private const int MaxLine = 4096;
    private const int MaxEntries = 250_000;
    private const int MaxHeaders = 16;
    private const int MaxReported = 16;

    private readonly Dictionary<string, TexFontMapEntry> _byName;

    private TexFontMap(List<TexFontMapEntry> entries, Dictionary<string, TexFontMapEntry> byName)
    {
        Entries = new ReadOnlyCollection<TexFontMapEntry>(entries);
        _byName = byName;
    }

    /// <summary>Gets a map with no lines.</summary>
    public static TexFontMap Empty { get; } = new([], new Dictionary<string, TexFontMapEntry>(StringComparer.Ordinal));

    /// <summary>Gets the entries in the file's order, one for each TFM name.</summary>
    public IReadOnlyList<TexFontMapEntry> Entries { get; }

    /// <summary>Gets the line for a TFM name.</summary>
    /// <param name="tfmName">The name, without ".tfm".</param>
    /// <param name="entry">The entry, or <see langword="null"/>.</param>
    /// <returns>Whether the map has the name.</returns>
    public bool TryGetEntry(string tfmName, [NotNullWhen(true)] out TexFontMapEntry? entry) => _byName.TryGetValue(tfmName, out entry);

    /// <summary>Joins maps; of a name in several, the line of the first map that has it counts.</summary>
    /// <param name="maps">The maps, in order.</param>
    /// <returns>The joined map.</returns>
    public static TexFontMap Combine(params IEnumerable<TexFontMap> maps)
    {
        ArgumentNullException.ThrowIfNull(maps);
        var entries = new List<TexFontMapEntry>();
        var byName = new Dictionary<string, TexFontMapEntry>(StringComparer.Ordinal);
        foreach (TexFontMap map in maps)
        {
            ArgumentNullException.ThrowIfNull(map, nameof(maps));
            foreach (TexFontMapEntry entry in map.Entries)
            {
                if (byName.TryAdd(entry.TfmName, entry))
                {
                    entries.Add(entry);
                }
            }
        }

        return new TexFontMap(entries, byName);
    }

    /// <summary>Reads a map file.</summary>
    /// <param name="data">The file.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The map. A line that cannot be read, or an effect out of range, raises a <c>Font.BadTexMap</c> warning.</returns>
    /// <exception cref="CorruptDataException">A line is damaged and <see cref="FontLoadOptions.Strict"/> is set.</exception>
    /// <exception cref="LimitExceededException">The file is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-map"/>
    /// </example>
    public static TexFontMap Load(ReadOnlySpan<byte> data, FontLoadOptions? options = null)
    {
        options ??= FontLoadOptions.Default;
        Typeface.CheckSize(data.Length, options);
        var entries = new List<TexFontMapEntry>();
        var byName = new Dictionary<string, TexFontMapEntry>(StringComparer.Ordinal);
        int reported = 0;
        int at = 0;
        while (at < data.Length && entries.Count < MaxEntries)
        {
            ReadOnlySpan<byte> rest = data[at..];
            int end = rest.IndexOfAny((byte)'\r', (byte)'\n');
            ReadOnlySpan<byte> line = end < 0 ? rest : rest[..end];
            int offset = at;
            at += end < 0 ? rest.Length : end + 1;
            if (IsComment(line))
            {
                continue;
            }

            string? problem = "A map line is longer than 4,096 bytes.";
            TexFontMapEntry? entry = line.Length > MaxLine ? null : Parse(Encoding.Latin1.GetString(line), out problem);
            if (problem is not null && reported++ < MaxReported)
            {
                Typeface.Report(options, "Font.BadTexMap", problem, offset);
            }

            if (entry is not null && byName.TryAdd(entry.TfmName, entry))
            {
                entries.Add(entry);
            }
        }

        return new TexFontMap(entries, byName);
    }

    /// <summary>Reads a map file from a stream, to its end.</summary>
    /// <param name="stream">The stream; it is read but not closed.</param>
    /// <param name="options">How to load, or <see langword="null"/> for <see cref="FontLoadOptions.Default"/>.</param>
    /// <returns>The map.</returns>
    /// <exception cref="CorruptDataException">A line is damaged and <see cref="FontLoadOptions.Strict"/> is set.</exception>
    /// <exception cref="LimitExceededException">The data is larger than the context's <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Text.cs" region="tex-map"/>
    /// </example>
    public static TexFontMap Load(Stream stream, FontLoadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= FontLoadOptions.Default;
        return Load(Typeface.ReadStream(stream, options), options);
    }

    // The dvips manual, "psfonts.map": empty lines and lines starting with a space, percent, asterisk, semicolon or hash.
    private static bool IsComment(ReadOnlySpan<byte> line)
    {
        ReadOnlySpan<byte> text = line.TrimStart(" \t"u8);
        return text.IsEmpty || text[0] is (byte)'%' or (byte)'*' or (byte)';' or (byte)'#';
    }

    // Words are separated by blanks and tabs; one that opens a quote runs to the next quote.
    private static List<string> Words(string line)
    {
        var words = new List<string>();
        int i = 0;
        while (i < line.Length)
        {
            if (line[i] is ' ' or '\t')
            {
                i++;
                continue;
            }

            int start = i;
            if (line[i] == '"')
            {
                int close = line.IndexOf('"', i + 1);
                i = close < 0 ? line.Length : close + 1;
            }
            else
            {
                while (i < line.Length && line[i] is not (' ' or '\t' or '"'))
                {
                    i++;
                }
            }

            words.Add(line[start..i]);
        }

        return words;
    }

    private static TexFontMapEntry? Parse(string line, out string? problem)
    {
        problem = null;
        List<string> words = Words(line);
        if (words.Count == 0)
        {
            return null;
        }

        // The dvipdfm form has no '<' and no quotes, and after the TFM name an encoding and a font, or options.
        bool dvipdfm = words.Count >= 3 && !line.Contains('<') && !line.Contains('"') && !int.TryParse(words[2], out _);
        return dvipdfm ? ParseDvipdfm(words, out problem) : ParseDvips(words, out problem);
    }

    private static TexFontMapEntry? ParseDvips(List<string> words, out string? problem)
    {
        problem = null;
        string? tfm = null, postScript = null, font = null, encoding = null, special = null;
        int? flags = null;
        var embedding = TexFontEmbedding.None;
        var headers = new List<string>();
        for (int i = 0; i < words.Count; i++)
        {
            string word = words[i];
            if (word[0] == '"')
            {
                string code = word.Trim('"').Trim();
                special = special is null ? code : $"{special} {code}";
            }
            else if (word[0] == '<')
            {
                bool full = word.StartsWith("<<", StringComparison.Ordinal);
                bool vector = word.StartsWith("<[", StringComparison.Ordinal);
                string file = word[(full || vector ? 2 : 1)..];
                if (file.Length == 0 && i + 1 < words.Count)
                {
                    file = words[++i];
                }

                if (vector || file.EndsWith(".enc", StringComparison.OrdinalIgnoreCase))
                {
                    encoding = file;
                }
                else if (IsFontFile(file))
                {
                    font = file;
                    embedding = full ? TexFontEmbedding.Full : TexFontEmbedding.Subset;
                }
                else if (file.Length > 0 && headers.Count < MaxHeaders)
                {
                    headers.Add(file);
                }
            }
            else if (tfm is null)
            {
                tfm = word;
            }
            else if (flags is null && int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            {
                flags = value;
            }
            else if (postScript is null)
            {
                postScript = word;
            }
            else
            {
                problem = $"The map line for {tfm} has a word too many: {word}.";
            }
        }

        if (tfm is null)
        {
            problem = "A map line names no font.";
            return null;
        }

        var entry = new TexFontMapEntry(tfm)
        {
            PostScriptName = postScript,
            Flags = flags,
            FontFile = font,
            EncodingFile = encoding,
            Embedding = embedding,
            Special = special,
            HeaderFiles = headers.Count > 0 ? headers.AsReadOnly() : [],
        };
        if (special is not null)
        {
            string[] code = special.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            for (int i = 1; i < code.Length; i++)
            {
                if (code[i] == "SlantFont")
                {
                    problem = SetSlant(entry, code[i - 1]) ?? problem;
                }
                else if (code[i] == "ExtendFont")
                {
                    problem = SetExtend(entry, code[i - 1]) ?? problem;
                }
            }
        }

        return entry;
    }

    // tfmname [encoding [fontfile]] [options]
    private static TexFontMapEntry ParseDvipdfm(List<string> words, out string? problem)
    {
        problem = null;
        var entry = new TexFontMapEntry(words[0]) { Embedding = TexFontEmbedding.Subset };
        int plain = 1;
        while (plain < words.Count && words[plain][0] != '-')
        {
            plain++;
        }

        string? encoding = plain >= 3 ? words[1] : null;
        string? font = plain >= 3 ? words[2] : plain == 2 ? words[1] : null;
        if (encoding is not (null or "default" or "none" or "unicode" or "H" or "V") && !encoding.EndsWith("-H", StringComparison.Ordinal)
            && !encoding.EndsWith("-V", StringComparison.Ordinal))
        {
            entry.EncodingFile = encoding.EndsWith(".enc", StringComparison.OrdinalIgnoreCase) ? encoding : encoding + ".enc";
        }

        if (font is not null)
        {
            if (font.StartsWith('!'))
            {
                font = font[1..];
                entry.Embedding = TexFontEmbedding.None;
            }

            entry.FontFile = font.Length > 0 ? font : null;
        }

        for (int i = plain; i + 1 < words.Count; i++)
        {
            if (words[i] == "-s")
            {
                problem = SetSlant(entry, words[++i]) ?? problem;
            }
            else if (words[i] == "-e")
            {
                problem = SetExtend(entry, words[++i]) ?? problem;
            }
        }

        return entry;
    }

    private static bool IsFontFile(string file) =>
        file.EndsWith(".pfb", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".pfa", StringComparison.OrdinalIgnoreCase)
        || file.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".otf", StringComparison.OrdinalIgnoreCase)
        || file.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase);

    // pdfTeX's manual, "special": SlantFont from -1 to 1, ExtendFont from -2 to 2.
    private static string? SetSlant(TexFontMapEntry entry, string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !(Math.Abs(value) <= 1))
        {
            return $"The map line for {entry.TfmName} has a slant that is not from -1 to 1.";
        }

        entry.Slant = value;
        return null;
    }

    private static string? SetExtend(TexFontMapEntry entry, string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !(Math.Abs(value) <= 2) || value == 0)
        {
            return $"The map line for {entry.TfmName} has an extension that is not from -2 to 2.";
        }

        entry.Extend = value;
        return null;
    }
}
