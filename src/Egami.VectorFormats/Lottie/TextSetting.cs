using System.Globalization;
using System.Numerics;
using System.Text;

using Egami.Drawing;
using Egami.Fonts;
using Egami.Fonts.Shaping;

namespace Egami.VectorFormats.Lottie;

/// <summary>One letter in its place: its outline from where its baseline starts.</summary>
internal sealed class TextLetter
{
    public required string Text { get; init; }

    public required Path Outline { get; init; }

    public float Advance { get; init; }

    public float X { get; set; }

    public int Line { get; set; }

    public bool IsSpace => string.IsNullOrWhiteSpace(Text);
}

/// <summary>A text document's letters in their places.</summary>
internal sealed class TextSetting
{
    /// <summary>How many characters one text document may hold.</summary>
    public const int MaxCharacters = 10_000;

    public required TextLetter[] Letters { get; init; }

    /// <summary>Gets each line's width, without the spaces at its end.</summary>
    public required float[] LineWidths { get; init; }

    public float Ascent { get; init; }

    /// <summary>Sets a document's text; <paramref name="outline"/> draws the glyphs the file holds.</summary>
    public static TextSetting Of(TextDocument document, TextSources sources, Func<ShapeItem[], float, Path> outline)
    {
        sources.Fonts.TryGetValue(document.FontName, out LottieFont? font);
        string family = font?.Family ?? document.FontName;
        string text = document.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace('\u0003', '\n');
        if (text.Length > MaxCharacters)
        {
            throw new LimitExceededException("MaxTextLength", MaxCharacters, text.Length);
        }

        if (document.AllCaps)
        {
            text = text.ToUpperInvariant();
        }

        ISetter setter = OwnSetter.Create(text, family, font?.Style ?? "", document.Size, sources, outline) is ISetter own
            ? own
            : new FontSetter(sources.PackagedByName.GetValueOrDefault(document.FontName) ?? Match(sources, family, font), sources.Collection ?? FontCollection.System, document.Size);

        List<TextLetter> letters = [];
        List<float> widths = [];
        foreach (string paragraph in text.Split('\n'))
        {
            foreach (string line in Wrap(paragraph, document, setter))
            {
                float x = 0, width = 0;
                int first = letters.Count;
                foreach (TextLetter letter in setter.Set(line))
                {
                    letter.X += x;
                    letter.Line = widths.Count;
                    letters.Add(letter);
                }

                for (int i = letters.Count - 1; i >= first && letters[i].IsSpace; i--)
                {
                    width -= letters[i].Advance + document.Tracking;
                }

                // Tracking opens a gap after each letter in the order they stand, which is not the order they are read in
                // right-to-left text.
                int count = 0;
                foreach (TextLetter letter in VisualOrder(letters, first))
                {
                    letter.X += document.Tracking * count++;
                    width += letter.Advance + document.Tracking;
                }

                widths.Add(count > 0 ? width - document.Tracking : 0);
            }
        }

        return new TextSetting
        {
            Letters = [.. letters],
            LineWidths = [.. widths],
            Ascent = (font?.Ascent ?? 75) * document.Size / 100,
        };
    }

    // The letters from first on, left to right. Left-to-right text stands in that order already and is not copied.
    private static IEnumerable<TextLetter> VisualOrder(List<TextLetter> letters, int first)
    {
        for (int i = first + 1; i < letters.Count; i++)
        {
            if (letters[i].X < letters[i - 1].X)
            {
                return letters.Skip(first).OrderBy(l => l.X).ToArray();
            }
        }

        return letters.Count == first ? [] : letters.GetRange(first, letters.Count - first);
    }

    // Splits a paragraph at spaces so that its lines fit the box; a word wider than the box is cut.
    private static IEnumerable<string> Wrap(string paragraph, TextDocument document, ISetter setter)
    {
        if (document.BoxSize is not Vector2 box || paragraph.Length == 0)
        {
            yield return paragraph;
            yield break;
        }

        List<TextLetter> letters = [.. setter.Set(paragraph)];
        letters.Sort((a, b) => a.X.CompareTo(b.X));
        List<float> advances = [];
        List<string> texts = [];
        TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(paragraph);
        Dictionary<string, float> known = new(StringComparer.Ordinal);
        foreach (TextLetter letter in letters)
        {
            known[letter.Text] = letter.Advance;
        }

        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            texts.Add(element);
            advances.Add(known.GetValueOrDefault(element));
        }

        int start = 0, space = -1;
        float width = 0;
        for (int i = 0; i < texts.Count; i++)
        {
            bool isSpace = texts[i] == " ";
            if (!isSpace && i > start && width + advances[i] > box.X)
            {
                int end = space >= start ? space : i;
                yield return string.Concat(texts.GetRange(start, end - start));
                start = space >= start ? space + 1 : i;
                width = 0;
                for (int k = start; k < i; k++)
                {
                    width += advances[k] + document.Tracking;
                }
            }

            if (isSpace)
            {
                space = i;
            }

            width += advances[i] + document.Tracking;
        }

        yield return string.Concat(texts.GetRange(start, texts.Count - start));
    }

    private static Typeface? Match(TextSources sources, string family, LottieFont? font)
    {
        string style = font?.Style ?? "";
        bool Has(string word) => style.Contains(word, StringComparison.OrdinalIgnoreCase);
        int weight = font is { Weight: > 0 } ? font.Weight
            : Has("thin") ? 100
            : Has("extralight") || Has("ultralight") ? 200
            : Has("light") ? 300
            : Has("medium") ? 500
            : Has("semibold") || Has("demi") ? 600
            : Has("extrabold") || Has("ultrabold") ? 800
            : Has("black") || Has("heavy") ? 900
            : Has("bold") ? 700
            : 400;
        FontStyle wanted = new(weight, Slant: Has("italic") || Has("oblique") ? FontSlant.Italic : FontSlant.Upright);
        FontCollection fonts = sources.Collection ?? FontCollection.System;
        return sources.Packaged.MatchTypeface(family, wanted) ?? fonts.MatchTypeface(family, wanted) ?? fonts.Match(GenericFamily.SansSerif, wanted)?.Typeface;
    }

    private interface ISetter
    {
        /// <summary>The letters of one line in the order they are read, each with where it starts.</summary>
        IEnumerable<TextLetter> Set(string line);
    }

    // The outlines the file holds, used when it has one for every letter of the text.
    private sealed class OwnSetter(Dictionary<string, (float Advance, Path Outline)> glyphs) : ISetter
    {
        public static OwnSetter? Create(string text, string family, string style, float size, TextSources sources, Func<ShapeItem[], float, Path> outline)
        {
            Dictionary<string, (float, Path)> found = new(StringComparer.Ordinal);
            TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(text);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                if (element == "\n" || found.ContainsKey(element))
                {
                    continue;
                }

                if (sources.Glyphs.TryGetValue((element, family, style), out LottieGlyph? glyph))
                {
                    found[element] = (glyph.Width * size / 100, outline(glyph.Shapes, size / 100));
                }
                else if (!string.IsNullOrWhiteSpace(element))
                {
                    return null;
                }
                else
                {
                    found[element] = (size / 4, Path.Empty);
                }
            }

            return found.Count > 0 ? new OwnSetter(found) : null;
        }

        public IEnumerable<TextLetter> Set(string line)
        {
            float x = 0;
            TextElementEnumerator elements = StringInfo.GetTextElementEnumerator(line);
            while (elements.MoveNext())
            {
                string element = elements.GetTextElement();
                (float advance, Path outline) = glyphs[element];
                yield return new TextLetter { Text = element, Outline = outline, Advance = advance, X = x };
                x += advance;
            }
        }
    }

    // Fonts: the line is shaped whole, and each letter takes the glyphs of its characters.
    private sealed class FontSetter(Typeface? face, FontCollection fonts, float size) : ISetter
    {
        private readonly ShapingOptions _options = new() { Fallback = new FontFallback([], new SystemFontFallback(fonts)) };

        public IEnumerable<TextLetter> Set(string line)
        {
            if (face is null || line.Length == 0 || !(size > 0))
            {
                return [];
            }

            int[] starts = StringInfo.ParseCombiningCharacters(line);
            PathBuilder?[] outlines = new PathBuilder?[starts.Length];
            float[] advances = new float[starts.Length];
            float[] places = new float[starts.Length];
            Array.Fill(places, float.MaxValue);

            float pen = 0;
            foreach (ShapedLine shaped in TextShaper.Shape(line, new Font(face, size), _options).Lines)
            {
                foreach (ShapedRun run in shaped.Runs)
                {
                    float scale = run.Font.Size / run.Font.Typeface.UnitsPerEm;
                    ReadOnlySpan<ushort> ids = run.Glyphs.GlyphIds;
                    ReadOnlySpan<int> clusters = run.Glyphs.Clusters;
                    ReadOnlySpan<GlyphPosition> positions = run.Glyphs.Positions;
                    for (int g = 0; g < run.Glyphs.Count; g++)
                    {
                        int letter = Array.BinarySearch(starts, clusters[g]);
                        letter = letter >= 0 ? letter : Math.Max(0, ~letter - 1);
                        places[letter] = Math.Min(places[letter], pen);
                        advances[letter] += positions[g].XAdvance;
                        PathBuilder builder = outlines[letter] ??= new PathBuilder();
                        run.Font.Typeface.GetGlyphOutline(ids[g], new Sink(builder, scale, pen + positions[g].XOffset, -positions[g].YOffset));
                        pen += positions[g].XAdvance;
                    }
                }
            }

            List<TextLetter> letters = new(starts.Length);
            for (int i = 0; i < starts.Length; i++)
            {
                float x = places[i] == float.MaxValue ? (letters.Count > 0 ? letters[^1].X + letters[^1].Advance : 0) : places[i];
                Path outline = Path.Empty;
                if (outlines[i] is PathBuilder builder)
                {
                    Path made = builder.ToPath();
                    outline = made.IsEmpty ? made : made.Transform(Matrix3x2.CreateTranslation(-x, 0));
                }

                string text = line[starts[i]..(i + 1 < starts.Length ? starts[i + 1] : line.Length)];
                letters.Add(new TextLetter { Text = text, Outline = outline, Advance = advances[i], X = x });
            }

            return letters;
        }

        // A font's outlines have y up and are in its own units.
        private sealed class Sink(PathBuilder builder, float scale, float x, float y) : IGlyphOutlineSink
        {
            private Vector2 At(float px, float py) => new(x + (px * scale), y - (py * scale));

            public void MoveTo(float px, float py) => builder.MoveTo(At(px, py));

            public void LineTo(float px, float py) => builder.LineTo(At(px, py));

            public void QuadTo(float cx, float cy, float px, float py) => builder.QuadTo(At(cx, cy), At(px, py));

            public void CubicTo(float c1x, float c1y, float c2x, float c2y, float px, float py) => builder.CubicTo(At(c1x, c1y), At(c2x, c2y), At(px, py));

            public void Close() => builder.Close();
        }
    }
}
