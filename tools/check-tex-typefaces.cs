#:project ../src/Egami.Fonts/Egami.Fonts.csproj
#:property PublishAot=false

// Sets test words with Egami's text layout in TexFont.ToTypeface() and with TexFontMetrics.Shape(), for every TFM file of the
// installed TeX, and lists the fonts where the two differ: without the boundary characters at the word's ends (which OpenType
// cannot express), and counted apart, with them. Needs TeX Live or MiKTeX (on PATH, or name its trees as arguments).
//
//     dotnet run -c Release tools/check-tex-typefaces.cs [tree ...]

using System.Globalization;

using Egami.Fonts;
using Egami.Fonts.Shaping;
using Egami.Fonts.TeX;

const int Units = 4000;
var library = new TexFontLibrary(new TexFontLibraryOptions { Folders = args });
string[] names =
[
    .. library.Trees.Select(t => Path.Combine(t, "fonts", "tfm")).Where(Directory.Exists)
        .SelectMany(t => Directory.EnumerateFiles(t, "*.tfm", SearchOption.AllDirectories))
        .Select(f => Path.GetFileNameWithoutExtension(f)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
];

var kinds = new SortedDictionary<TexFontKind, int>();
var limits = new SortedDictionary<TexTypefaceLimits, List<string>>();
var differing = new List<string>();
var failed = new List<string>();
int unreadable = 0;
long words = 0, differingWords = 0, boundaryWords = 0;
var boundaryFonts = new List<string>();
object gate = new();

Parallel.ForEach(names, new ParallelOptions { MaxDegreeOfParallelism = 4 }, name =>
{
    TexFont? font;
    try
    {
        if (!library.TryGetFont(name, out font))
        {
            return;
        }
    }
    catch (Egami.EgamiException)
    {
        Interlocked.Increment(ref unreadable);
        return;
    }

    lock (gate)
    {
        kinds[font.Kind] = kinds.GetValueOrDefault(font.Kind) + 1;
    }

    if (font.Kind == TexFontKind.MetricsOnly)
    {
        return;
    }

    try
    {
        var face = font.ToTypeface();
        var set = new Font(face, Units);
        TexTypefaceLimits limit = font.TypefaceLimits;
        int wrong = 0, count = 0, atEnds = 0;
        string? example = null;
        foreach (byte[] codes in Words(font.Metrics, name))
        {
            count++;
            var shaped = TextShaper.Shape(string.Concat(codes.Select(c => (char)(0xF000 + c))), set);
            int glyphs = shaped.Lines.Sum(l => l.Runs.Sum(r => r.Glyphs.GlyphIds.Length));
            (double expected, int length, bool same) = Against(font.Metrics, codes, TexBoundaries.None, shaped.Advance, glyphs);
            if (!same)
            {
                wrong++;
                example ??= string.Create(CultureInfo.InvariantCulture, $"{Convert.ToHexString(codes)}: {glyphs} glyphs {shaped.Advance:0.#}, TeX {length} and {expected:0.#}");
            }

            if (!Against(font.Metrics, codes, TexBoundaries.Both, shaped.Advance, glyphs).Same)
            {
                atEnds++;
            }
        }

        lock (gate)
        {
            words += count;
            differingWords += wrong;
            boundaryWords += atEnds;
            if (atEnds > wrong)
            {
                boundaryFonts.Add(name);
            }

            if (limit != TexTypefaceLimits.None)
            {
                if (!limits.TryGetValue(limit, out List<string>? list))
                {
                    limits[limit] = list = [];
                }

                list.Add(name);
            }

            if (wrong > 0)
            {
                differing.Add($"{name} ({font.Kind}, {limit}): {wrong} of {count} words; {example}");
            }
        }
    }
    catch (Exception e)
    {
        lock (gate)
        {
            failed.Add($"{name} ({font.Kind}): {e.GetType().Name}: {e.Message}");
        }
    }
});

Console.WriteLine($"{names.Length} TFM names, {unreadable} unreadable; {string.Join(", ", kinds.Select(k => $"{k.Value} {k.Key}"))}");
Console.WriteLine($"{words} words, {differingWords} differ, in {differing.Count} fonts; {failed.Count} fonts failed");
boundaryFonts.Sort(StringComparer.Ordinal);
Console.WriteLine($"with word boundaries: {boundaryWords} words differ; {boundaryFonts.Count} fonts differ more than without: {string.Join(' ', boundaryFonts)}");
foreach ((TexTypefaceLimits limit, List<string> list) in limits)
{
    list.Sort(StringComparer.Ordinal);
    Console.WriteLine($"limits {limit}: {list.Count} ({string.Join(' ', list.Take(8))})");
}

foreach (string line in differing.Order(StringComparer.Ordinal).Take(60).Concat(failed.Order(StringComparer.Ordinal).Take(30)))
{
    Console.WriteLine(line);
}

return differing.Count + failed.Count == 0 ? 0 : 1;

// What Shape gives, in font units, and whether the layout's advance and glyph count are the same: each width and kern is
// rounded to a unit.
static (double Expected, int Length, bool Same) Against(TexFontMetrics metrics, byte[] codes, TexBoundaries boundaries, float advance, int glyphs)
{
    TexShapedRun run = metrics.Shape(codes, boundaries);
    double expected = run.LeadingKern.Value * 4000;
    int parts = 1;
    foreach (TexShapedCharacter c in run.Characters)
    {
        metrics.TryGetCharacter(c.Code, out TexCharacterMetrics m);
        expected += (Math.Max(0, m.Width.Value) + c.Kern.Value) * 4000;
        parts += c.Kern.Raw == 0 ? 1 : 2;
    }

    return (expected, run.Characters.Length, glyphs == run.Characters.Length && Math.Abs(advance - expected) <= (0.5 * parts) + 0.01);
}

// Every pair of characters (which holds every first ligature step and kern), ligatures run on, and random words.
static IEnumerable<byte[]> Words(TexFontMetrics metrics, string name)
{
    byte[] codes = [.. Enumerable.Range(0, 256).Where(c => metrics.HasCharacter((byte)c)).Select(c => (byte)c)];
    if (codes.Length == 0)
    {
        yield break;
    }

    var ligated = new List<byte[]>();
    foreach (byte left in codes)
    {
        foreach (byte right in codes)
        {
            byte[] pair = [left, right];
            TexShapedRun run = metrics.Shape(pair, TexBoundaries.None);
            if (run.Characters.Length != 2 || run.Characters[0].Code != left || run.Characters[1].Code != right || run.Characters[0].Kern.Raw != 0)
            {
                ligated.Add(pair);
                yield return pair;
            }
        }
    }

    foreach (byte[] pair in ligated.Take(400))
    {
        foreach (byte next in ligated.Select(p => p[1]).Distinct().Take(20))
        {
            yield return [pair[0], pair[1], next];
            yield return [next, pair[0], pair[1]];
        }
    }

    var random = new Random(name.Aggregate(17, (seed, c) => (seed * 31) + c));
    for (int w = 0; w < 200; w++)
    {
        var word = new byte[random.Next(1, 9)];
        for (int i = 0; i < word.Length; i++)
        {
            word[i] = ligated.Count > 0 && random.Next(2) == 0 ? ligated[random.Next(ligated.Count)][random.Next(2)] : codes[random.Next(codes.Length)];
        }

        yield return word;
    }
}
