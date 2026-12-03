using System.Text;
using System.Text.Json;

using Egami.Formats.Extended.DjVu;
using Egami.Metadata;
using Egami.Ocr;

namespace Egami.Formats.Extended.Tests.DjVu;

/// <summary>
/// Hidden text, metadata annotations and single layers, against DjVuLibre's own tools run on the corpus tools/make-djvu-references.py
/// makes (djvused sets the text and metadata): every word's text and box against djvutxt -detail=word, the metadata against
/// djvused's print-meta and print-xmp, and each layer against ddjvu -mode=mask, foreground and background.
/// </summary>
public sealed class DjVuTextTests
{
    private static readonly string Images = Path.Combine(AppContext.BaseDirectory, "images", "djvu");
    private static readonly string References = Path.Combine(AppContext.BaseDirectory, "reference", "djvu");
    private static readonly Lazy<JsonElement> s_manifest = new(() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Images, "manifest.json"))).RootElement);

    public static TheoryData<string> TextFiles => [.. s_manifest.Value.GetProperty("text").EnumerateObject().Select(p => p.Name)];

    public static TheoryData<string, string> Layers => [.. s_manifest.Value.GetProperty("files").EnumerateObject()
        .Where(p => p.Value.TryGetProperty("layers", out _))
        .SelectMany(p => p.Value.GetProperty("layers").EnumerateObject().Select(l => (p.Name, l.Name)))];

    [Theory]
    [MemberData(nameof(TextFiles))]
    public void EveryWordMatchesDjvutxt(string name)
    {
        JsonElement entry = s_manifest.Value.GetProperty("text").GetProperty(name);
        string[] references = [.. entry.GetProperty("text").EnumerateArray().Select(r => r.GetString()!)];
        IReadOnlyList<OcrResult> pages = DjVuFormat.ReadText(PathOf(name), TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Strict });
        Assert.Equal(references.Length, pages.Count);
        for (int i = 0; i < pages.Count; i++)
        {
            OcrResult page = pages[i];
            object? tree = SExpression.Parse(File.ReadAllText(Path.Combine(References, references[i]), Encoding.UTF8));
            if (tree is null or List<object> { Count: 0 })
            {
                Assert.Empty(page.Lines);
                continue;
            }

            List<object> root = Assert.IsType<List<object>>(tree);
            RasterInfo size = Raster.Probe(PathOf(name), TestImages.Context, new DjVuReaderOptions { Page = i });
            int height = size.Height;
            Assert.Equal(new Size(size.Width, size.Height), page.ImageSize);

            // djvutxt gives each word (and each line or larger zone with no words below it) as a list ending in its text.
            List<(string Text, int Left, int Bottom, int Right, int Top)> expected = [];
            Leaves(root, expected);
            List<(string, int, int, int, int)> actual = [.. page.Words.Select(w =>
            {
                Rect box = w.Box.Bounds;
                return (w.Text, box.X, height - box.Y - box.Height, box.X + box.Width, height - box.Y);
            })];
            Assert.Equal(expected, actual);

            // Lines hold the words djvutxt puts in them.
            List<string> lines = [];
            Lines(root, lines);
            Assert.Equal(lines, page.Lines.Select(l => l.Text).Take(lines.Count));
            Assert.Equal(name == "text-rotated" ? 90 : 0, page.Rotation);
        }
    }

    [Theory]
    [MemberData(nameof(TextFiles))]
    public void MetadataMatchesDjvused(string name)
    {
        JsonElement entry = s_manifest.Value.GetProperty("text").GetProperty(name);
        Dictionary<string, string> shared = Meta(entry.GetProperty("shared_meta").GetString()!);
        string[] meta = [.. entry.GetProperty("meta").EnumerateArray().Select(m => m.GetString()!)];
        string[] xmp = [.. entry.GetProperty("xmp").EnumerateArray().Select(m => m.GetString()!)];
        for (int i = 0; i < meta.Length; i++)
        {
            using Raster page = Raster.Load(PathOf(name), TestImages.Context, new DjVuReaderOptions { Page = i, Recovery = RecoveryMode.Strict });
            Dictionary<string, string> expected = new(shared);
            foreach ((string key, string value) in Meta(meta[i]))
            {
                expected[key] = value;
            }

            Assert.Equal(expected.OrderBy(p => p.Key, StringComparer.Ordinal), page.Metadata.Text.Select(t => KeyValuePair.Create(t.Key, t.Value)).OrderBy(p => p.Key, StringComparer.Ordinal));
            Assert.Equal(xmp[i].TrimEnd('\n'), Encoding.UTF8.GetString(page.Metadata.Xmp.Span));
            Assert.Empty(page.Metadata.Warnings);
        }
    }

    /// <summary>Each layer alone matches ddjvu's -mode rendering of it.</summary>
    [Theory]
    [MemberData(nameof(Layers))]
    public void EveryLayerMatchesDdjvu(string name, string mode)
    {
        string reference = s_manifest.Value.GetProperty("files").GetProperty(name).GetProperty("layers").GetProperty(mode).GetString()!;
        DjVuLayer layer = Enum.Parse<DjVuLayer>(mode, ignoreCase: true);
        using Raster page = Raster.Load(PathOf(name), TestImages.Context, new DjVuReaderOptions { Layer = layer, Recovery = RecoveryMode.Strict });
        Assert.Equal(layer, Assert.IsType<DjVuDetails>(page.Metadata.FormatDetails).Layer);
        Assert.Equal(Raster.Probe(PathOf(name), TestImages.Context, new DjVuReaderOptions { Layer = layer }).Layout.ChannelCount, page.Layout.ChannelCount);
        DjVuCorpusTests.AssertSame(page, reference, $"{name} {mode}", orient: false);
    }

    [Fact]
    public void TextReadsFromStreamsAndMemoryAlike()
    {
        byte[] data = File.ReadAllBytes(PathOf("text-bundled"));
        IReadOnlyList<OcrResult> fromPath = DjVuFormat.ReadText(PathOf("text-bundled"));
        IReadOnlyList<OcrResult> fromMemory = DjVuFormat.ReadText(data);
        using MemoryStream stream = new(data);
        IReadOnlyList<OcrResult> fromStream = DjVuFormat.ReadText(stream);
        Assert.Equal(3, fromPath.Count);
        Assert.Equal(fromPath.Select(p => p.Text), fromMemory.Select(p => p.Text));
        Assert.Equal(fromPath.Select(p => p.Text), fromStream.Select(p => p.Text));
        Assert.Empty(fromPath[1].Lines);
        Assert.Equal(new Size(640, 420), fromPath[1].ImageSize);
    }

    [Fact]
    public void ADamagedTextChunkThrowsWhenStrictAndKeepsWhatReadWhenLenient()
    {
        // The TXTa page's page zone claims millions of children: more than the chunk has room for.
        byte[] damaged = File.ReadAllBytes(PathOf("text-plain"));
        int at = damaged.AsSpan().IndexOf("TXTa"u8);
        int textLength = (damaged[at + 8] << 16) | (damaged[at + 9] << 8) | damaged[at + 10];
        int zones = at + 8 + 3 + textLength + 1;
        damaged[zones + 14] = 0x7f;
        Assert.Throws<CorruptDataException>(() => DjVuFormat.ReadText(damaged, options: new ReaderOptions { Recovery = RecoveryMode.Strict }));
        OcrResult lenient = Assert.Single(DjVuFormat.ReadText(damaged));
        Assert.Equal(new Size(640, 420), lenient.ImageSize);
    }

    [Fact]
    public void TextCountsAgainstTheMemoryBudget()
    {
        EgamiContext tight = TestImages.Context with { Limits = TestImages.Context.Limits with { MaxTotalBytes = 2_000 } };
        Assert.Throws<LimitExceededException>(() => DjVuFormat.ReadText(PathOf("text-zones"), tight));
    }

    [Fact]
    public void ProbeSaysAPageWithAnnotationsHasMetadata()
    {
        Assert.True(Raster.Probe(PathOf("text-zones"), TestImages.Context).HasMetadata);
        Assert.False(Raster.Probe(PathOf("text-page"), TestImages.Context).HasMetadata);
        using Raster bare = Raster.Load(PathOf("text-zones"), TestImages.Context, new DjVuReaderOptions { ReadMetadata = false });
        Assert.Empty(bare.Metadata.Text);
    }

    private static string PathOf(string name) => name == "text-indirect" ? Path.Combine(Images, name, "index.djvu") : DjVuCorpusTests.PathOf(name);

    /// <summary>Collects the lists that end in a string: djvutxt's words, and zones with no words below them.</summary>
    private static void Leaves(List<object> zone, List<(string, int, int, int, int)> leaves)
    {
        if (zone[^1] is SExpression.Text text)
        {
            if (text.Value.Trim().Length > 0)
            {
                leaves.Add((Collapse(text.Value), Int(zone[1]), Int(zone[2]), Int(zone[3]), Int(zone[4])));
            }

            return;
        }

        foreach (object child in zone.Skip(5))
        {
            if (child is List<object> list)
            {
                Leaves(list, leaves);
            }
        }
    }

    private static void Lines(List<object> zone, List<string> lines)
    {
        if (zone[0] is string { } type && type == "line")
        {
            List<(string Text, int, int, int, int)> words = [];
            Leaves(zone, words);
            lines.Add(string.Join(' ', words.Select(w => w.Text)));
            return;
        }

        foreach (object child in zone.Skip(5))
        {
            if (child is List<object> list)
            {
                Lines(list, lines);
            }
        }
    }

    private static string Collapse(string text) => string.Join(' ', text.Split((char[])[' ', '\n', '\t', '\v', '\x1d', '\x1e', '\x1f', '\0'], StringSplitOptions.RemoveEmptyEntries));

    private static int Int(object value) => int.Parse((string)value, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Reads djvused's print-meta output: a line per key, its value a C-escaped string.</summary>
    private static Dictionary<string, string> Meta(string printed)
    {
        Dictionary<string, string> meta = [];
        List<object> tokens = SExpression.ParseAll("(" + printed + ")") is [List<object> list] ? list : [];
        for (int i = 0; i + 1 < tokens.Count; i += 2)
        {
            meta[(string)tokens[i]] = ((SExpression.Text)tokens[i + 1]).Value;
        }

        return meta;
    }

    /// <summary>A small reader of DjVuLibre's S-expressions: lists, bare symbols as strings, and quoted strings with C escapes.</summary>
    private static class SExpression
    {
        public static object? Parse(string text) => ParseAll(text) is [object first, ..] ? first : null;

        public static List<object> ParseAll(string text)
        {
            int at = 0;
            List<object> items = [];
            while (Skip(text, ref at))
            {
                items.Add(Read(text, ref at));
            }

            return items;
        }

        private static bool Skip(string text, ref int at)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at]))
            {
                at++;
            }

            return at < text.Length;
        }

        private static object Read(string text, ref int at)
        {
            if (text[at] == '(')
            {
                at++;
                List<object> list = [];
                while (Skip(text, ref at) && text[at] != ')')
                {
                    list.Add(Read(text, ref at));
                }

                at++;
                return list;
            }

            if (text[at] == '"')
            {
                at++;
                List<byte> bytes = [];
                while (text[at] != '"')
                {
                    char c = text[at++];
                    if (c != '\\')
                    {
                        bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
                        continue;
                    }

                    char e = text[at++];
                    if (e is >= '0' and <= '7')
                    {
                        int code = e - '0';
                        for (int i = 0; i < 2 && text[at] is >= '0' and <= '7'; i++)
                        {
                            code = (code * 8) + (text[at++] - '0');
                        }

                        bytes.Add((byte)code);
                    }
                    else
                    {
                        bytes.Add((byte)(e switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'v' => '\v', 'f' => '\f', 'b' => '\b', 'a' => '\a', _ => e }));
                    }
                }

                at++;
                return new Text(Encoding.UTF8.GetString([.. bytes]));
            }

            int start = at;
            while (at < text.Length && !char.IsWhiteSpace(text[at]) && text[at] is not ('(' or ')' or '"'))
            {
                at++;
            }

            return text[start..at];
        }

        public sealed record Text(string Value);
    }
}
