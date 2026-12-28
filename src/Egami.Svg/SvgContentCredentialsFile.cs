using System.Text;
using System.Text.RegularExpressions;

using Egami.ContentCredentials;

namespace Egami.Svg;

/// <summary>
/// Finds where an SVG file carries a manifest store, in the bytes of the file, and where one goes (C2PA A.3.3). The file is not
/// parsed as a document: what matters is where each tag lies, so that the file keeps every byte it had besides the store.
/// </summary>
internal sealed class SvgContentCredentialsFile
{
    internal const string Namespace = "http://c2pa.org/manifest";

    private static readonly byte[] Utf16Little = [0xFF, 0xFE];
    private static readonly byte[] Utf16Big = [0xFE, 0xFF];

    private readonly byte[] _bytes;

    private SvgContentCredentialsFile(byte[] bytes) => _bytes = bytes;

    /// <summary>Gets the text of the root's start tag name: <c>svg</c>, or <c>prefix:svg</c>.</summary>
    internal string RootName { get; private set; } = "svg";

    /// <summary>Gets the position just after the root's name in its start tag.</summary>
    internal int RootNameEnd { get; private set; }

    /// <summary>Gets whether the root start tag binds <c>c2pa</c> to the C2PA namespace.</summary>
    internal bool RootBindsPrefix { get; private set; }

    /// <summary>Gets whether the root start tag binds <c>c2pa</c> to something else.</summary>
    internal bool RootBindsPrefixElsewhere { get; private set; }

    /// <summary>Gets the position of the root start tag's closing <c>&gt;</c>, or of the <c>/</c> of <c>/&gt;</c>.</summary>
    internal int RootStartEnd { get; private set; }

    /// <summary>Gets whether the root is written <c>&lt;svg ... /&gt;</c>.</summary>
    internal bool RootSelfClosing { get; private set; }

    /// <summary>Gets the first <c>metadata</c> element of the root, or <see langword="null"/>.</summary>
    internal Span? Metadata { get; private set; }

    /// <summary>Gets the <c>c2pa:manifest</c> elements of the metadata elements.</summary>
    internal List<Span> Manifests { get; } = [];

    /// <summary>Gets the name the manifest element has, with its prefix, for a new one: <c>c2pa:manifest</c> or what the file uses.</summary>
    internal string ManifestName { get; private set; } = "c2pa:manifest";

    /// <summary>An element: where its start tag begins and ends, and where its end tag begins and ends.</summary>
    internal sealed record Span(string Name, int Start, int StartTagEnd, bool SelfClosing, int CloseStart, int End, int SlashAt)
    {
        /// <summary>Gets where the content begins.</summary>
        internal int ContentStart => StartTagEnd;
    }

    internal static SvgContentCredentialsFile Read(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(Utf16Little) || bytes.AsSpan().StartsWith(Utf16Big))
        {
            throw new UnsupportedFormatException("Content Credentials are written into SVG files in UTF-8 only.");
        }

        SvgContentCredentialsFile file = new(bytes);
        file.Scan();
        return file;
    }

    /// <summary>Gets the range of the Base64 text of the one manifest element, or <see langword="null"/> when there is not one.</summary>
    internal (long Start, long Length)? ManifestText() =>
        Manifests.Count == 1 && !Manifests[0].SelfClosing ? (Manifests[0].ContentStart, Manifests[0].CloseStart - Manifests[0].ContentStart) : null;

    private sealed record Open(string Name, int Start, int StartTagEnd, int Depth)
    {
        /// <summary>Gets whether the element is a <c>metadata</c> element.</summary>
        internal bool IsMetadata { get; } = LocalName(Name) == "metadata";
    }

    // What each open start tag declares, read once however many manifest elements ask: by where the tag starts, each prefix
    // ("" for none) and whether it is bound to the C2PA namespace.
    private Dictionary<int, Dictionary<string, bool>>? _declarations;

    private void Scan()
    {
        byte[] b = _bytes;
        int position = 0;
        List<Open> stack = [];
        bool rootSeen = false;
        while (position < b.Length)
        {
            int lt = Array.IndexOf(b, (byte)'<', position);
            if (lt < 0)
            {
                break;
            }

            position = lt + 1;
            if (lt + 1 >= b.Length)
            {
                break;
            }

            byte next = b[lt + 1];
            if (next == '!')
            {
                position = SkipDeclaration(lt);
                continue;
            }

            if (next == '?')
            {
                position = After(lt + 2, "?>"u8);
                continue;
            }

            if (next == '/')
            {
                int gt = Array.IndexOf(b, (byte)'>', lt);
                if (gt < 0)
                {
                    throw new CorruptDataException("SVG", lt, "An end tag is not closed.");
                }

                position = gt + 1;
                if (stack.Count == 0)
                {
                    continue;
                }

                Open open = stack[^1];
                stack.RemoveAt(stack.Count - 1);
                Span span = new(open.Name, open.Start, open.StartTagEnd, false, lt, gt + 1, -1);
                Close(open.Depth, span, stack);
                continue;
            }

            // A start tag: the name, then attributes, quoted values not cut at a '>'.
            int nameEnd = lt + 1;
            while (nameEnd < b.Length && !IsSpace(b[nameEnd]) && b[nameEnd] is not (byte)'>' and not (byte)'/')
            {
                nameEnd++;
            }

            string name = Encoding.UTF8.GetString(b, lt + 1, nameEnd - lt - 1);
            int end = nameEnd;
            byte quote = 0;
            while (end < b.Length)
            {
                byte c = b[end];
                if (quote != 0)
                {
                    quote = c == quote ? (byte)0 : quote;
                }
                else if (c is (byte)'"' or (byte)'\'')
                {
                    quote = c;
                }
                else if (c == '>')
                {
                    break;
                }

                end++;
            }

            if (end >= b.Length)
            {
                throw new CorruptDataException("SVG", lt, "A start tag is not closed.");
            }

            bool selfClosing = b[end - 1] == '/';
            int slash = selfClosing ? end - 1 : -1;
            int depth = stack.Count;
            position = end + 1;
            if (depth == 0 && !rootSeen)
            {
                rootSeen = true;
                if (LocalName(name) != "svg")
                {
                    throw new UnsupportedFormatException("The file is not an SVG: its root element is not svg.");
                }

                RootName = name;
                RootNameEnd = nameEnd;
                RootStartEnd = selfClosing ? slash : end;
                RootSelfClosing = selfClosing;
                (RootBindsPrefix, RootBindsPrefixElsewhere) = Binds(Encoding.UTF8.GetString(b, lt, end - lt), "c2pa");
            }

            if (selfClosing)
            {
                Close(depth, new Span(name, lt, end + 1, true, end + 1, end + 1, slash), stack);
            }
            else
            {
                stack.Add(new Open(name, lt, end + 1, depth));
            }

            if (stack.Count == 0 && rootSeen)
            {
                break;
            }
        }

        if (!rootSeen)
        {
            throw new UnsupportedFormatException("The file is not an SVG: it has no root element.");
        }
    }

    /// <summary>Whether a prefix ("" for none) on a tag means the C2PA namespace, by its own declarations or those around it.</summary>
    private bool InC2pa(Span span, string prefix, List<Open> around)
    {
        (bool toC2pa, bool elsewhere) = Binds(Encoding.UTF8.GetString(_bytes, span.Start, span.StartTagEnd - span.Start), prefix);
        if (toC2pa || elsewhere)
        {
            return toC2pa;
        }

        for (int i = around.Count - 1; i >= 0; i--)
        {
            if (Declarations(around[i]).TryGetValue(prefix, out bool bound))
            {
                return bound;
            }
        }

        return false;
    }

    private Dictionary<string, bool> Declarations(Open open)
    {
        _declarations ??= [];
        if (!_declarations.TryGetValue(open.Start, out Dictionary<string, bool>? declared))
        {
            declared = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (Match match in Declaration.Matches(Encoding.UTF8.GetString(_bytes, open.Start, open.StartTagEnd - open.Start)))
            {
                declared.TryAdd(match.Groups[1].Value, Value(match) == Namespace);
            }

            _declarations.Add(open.Start, declared);
        }

        return declared;
    }

    private void Close(int depth, Span span, List<Open> around)
    {
        string local = LocalName(span.Name);
        if (depth == 1 && local == "metadata" && Metadata is null)
        {
            Metadata = span;
        }
        else if (depth == 2 && local == "manifest" && around.Count > 0 && around[^1].IsMetadata)
        {
            string prefix = span.Name.Contains(':', StringComparison.Ordinal) ? span.Name[..span.Name.IndexOf(':', StringComparison.Ordinal)] : "";
            if (InC2pa(span, prefix, around))
            {
                Manifests.Add(span);
                ManifestName = span.Name;
            }
        }
    }

    private int SkipDeclaration(int lt)
    {
        byte[] b = _bytes;
        if (Matches(lt, "<!--"u8))
        {
            return After(lt + 4, "-->"u8);
        }

        if (Matches(lt, "<![CDATA["u8))
        {
            return After(lt + 9, "]]>"u8);
        }

        // A DOCTYPE, which may hold an internal subset in brackets.
        int depth = 0;
        for (int i = lt + 2; i < b.Length; i++)
        {
            if (b[i] == '[')
            {
                depth++;
            }
            else if (b[i] == ']')
            {
                depth--;
            }
            else if (b[i] == '>' && depth <= 0)
            {
                return i + 1;
            }
        }

        throw new CorruptDataException("SVG", lt, "A declaration is not closed.");
    }

    private int After(int from, ReadOnlySpan<byte> terminator)
    {
        int at = _bytes.AsSpan(from).IndexOf(terminator);
        return at < 0 ? throw new CorruptDataException("SVG", from, "A comment, instruction or CDATA section is not closed.") : from + at + terminator.Length;
    }

    private bool Matches(int at, ReadOnlySpan<byte> text) => _bytes.AsSpan(at).StartsWith(text);

    private static bool IsSpace(byte c) => c is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private static string LocalName(string name) => name[(name.IndexOf(':', StringComparison.Ordinal) + 1)..];

    // Whether a start tag binds a prefix to the C2PA namespace, or to another one.
    private static (bool ToC2pa, bool Elsewhere) Binds(string tag, string prefix)
    {
        foreach (Match match in Declaration.Matches(tag))
        {
            if (match.Groups[1].Value == prefix)
            {
                return Value(match) == Namespace ? (true, false) : (false, true);
            }
        }

        return (false, false);
    }

    private static string Value(Match match) => match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;

    private static readonly Regex Declaration = new(
        """\sxmlns(?::([^\s=]+))?\s*=\s*(?:"([^"]*)"|'([^']*)')""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
}
