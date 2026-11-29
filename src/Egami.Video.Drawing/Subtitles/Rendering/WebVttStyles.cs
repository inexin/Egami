using System.Text;

using Egami.Css;
using Egami.Pixels;

namespace Egami.Video.Subtitles.Rendering;

/// <summary>
/// WebVTT's <c>::cue</c> CSS (W3C WebVTT, section 8): the file's STYLE blocks and the default color classes (<c>.yellow</c>,
/// <c>.bg_blue</c>) cascaded with Egami.Css over a tree made from each span's elements (the cue as the root, then
/// <c>v</c>, <c>lang</c>, <c>c</c>, <c>b</c>, <c>i</c>, <c>u</c>), and turned into the spans' colors, fonts, sizes, weights,
/// slants and decorations and the cue box's background.
/// </summary>
internal sealed class WebVttStyles
{
    /// <summary>The WebVTT default text color classes and their colors, as presentational hints.</summary>
    private static readonly (string Name, string Color)[] ColorClasses =
    [
        ("white", "#ffffff"), ("lime", "#00ff00"), ("cyan", "#00ffff"), ("red", "#ff0000"),
        ("yellow", "#ffff00"), ("magenta", "#ff00ff"), ("blue", "#0000ff"), ("black", "#000000"),
    ];

    /// <summary>The properties <c>::cue</c> allows that the renderer does not draw.</summary>
    private static readonly string[] NotDrawn = ["text-shadow", "outline-style", "outline-width", "outline-color", "ruby-position", "text-combine-upright", "line-height"];

    private readonly CssCascade _cascade;

    private WebVttStyles(CssCascade cascade)
    {
        _cascade = cascade;
    }

    /// <summary>Reads a document's style sheets; notes the properties it uses that are not drawn.</summary>
    public static WebVttStyles Of(SubtitleDocument document, HashSet<string> unsupported)
    {
        var sheets = new List<(CssStyleSheet, CssOrigin)>();
        foreach (string text in document.StyleSheets)
        {
            CssStyleSheet sheet = CssStyleSheet.Parse(Unwrap(text));
            sheets.Add((sheet, CssOrigin.Author));
            foreach (CssRule rule in sheet.Rules)
            {
                if (rule is CssStyleRule style)
                {
                    foreach (CssDeclaration declaration in style.Declarations)
                    {
                        if (Array.IndexOf(NotDrawn, declaration.Name) >= 0 || declaration.Name is "outline" or "white-space")
                        {
                            unsupported.Add($"the ::cue property {declaration.Name}");
                        }
                    }
                }
            }
        }

        return new WebVttStyles(new CssCascade(sheets));
    }

    /// <summary>
    /// Turns a WebVTT style sheet's <c>::cue</c> selectors into selectors over the cue's tree, which Egami.Css matches:
    /// <c>::cue</c> alone matches the cue (<c>:root</c>), <c>::cue(selector)</c> the elements the selector matches inside it.
    /// <c>::cue-region</c> rules are left as they are, which drops them.
    /// </summary>
    internal static string Unwrap(string css)
    {
        var output = new StringBuilder(css.Length);
        int depth = 0;
        int i = 0;
        while (i < css.Length)
        {
            char c = css[i];
            if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                int end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? css.Length : end + 2;
                output.Append(css, i, end - i);
                i = end;
                continue;
            }

            if (c is '"' or '\'')
            {
                int end = i + 1;
                while (end < css.Length && css[end] != c)
                {
                    end += css[end] == '\\' ? 2 : 1;
                }

                end = Math.Min(css.Length, end + 1);
                output.Append(css, i, end - i);
                i = end;
                continue;
            }

            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0 && string.CompareOrdinal(css, i, "::cue", 0, 5) == 0 && (i + 5 >= css.Length || css[i + 5] is not '-' and not '_' && !char.IsAsciiLetterOrDigit(css[i + 5])))
            {
                int at = i + 5;
                if (at < css.Length && css[at] == '(')
                {
                    // The selector inside the parentheses, which may hold parentheses of its own.
                    int level = 1, end = at + 1;
                    while (end < css.Length && level > 0)
                    {
                        char d = css[end];
                        if (d is '"' or '\'')
                        {
                            // A string, which may hold parentheses.
                            end++;
                            while (end < css.Length && css[end] != d)
                            {
                                end += css[end] == '\\' ? 2 : 1;
                            }
                        }
                        else
                        {
                            level += d == '(' ? 1 : d == ')' ? -1 : 0;
                        }

                        end++;
                    }

                    end = Math.Min(end, css.Length);

                    output.Append(' ').Append(css, at + 1, Math.Max(0, end - at - 2)).Append(' ');
                    i = end;
                    continue;
                }

                output.Append(":root");
                i = at;
                continue;
            }

            output.Append(c);
            i++;
        }

        return output.ToString();
    }

    /// <summary>
    /// The cue's spans with the style sheets' looks, and the cue's style with its color, font and box background. A span
    /// whose look nothing changes keeps its own.
    /// </summary>
    public (List<SubtitleSpan> Spans, SubtitleStyle Style) Apply(SubtitleCue cue, SubtitleStyle style, int height)
    {
        var root = new Node("cue-root", null) { Id = cue.Id };
        Look rootLook = Resolve(root, new Look(style.PrimaryColor, style.FontName, style.FontSize, Bold: false, Italic: false, Underline: false, Strikeout: false), height, out Rgba8? background);
        SubtitleStyle result = style with { PrimaryColor = rootLook.Color, FontName = rootLook.Font, FontSize = rootLook.Size };
        if (background is Rgba8 back)
        {
            result = result with { OutlineColor = back };
        }

        var spans = new List<SubtitleSpan>(cue.Spans.Count);
        var cache = new Dictionary<string, Look>(StringComparer.Ordinal);
        foreach (SubtitleSpan span in cue.Spans)
        {
            string key = $"{span.Voice}\u0001{span.Language}\u0001{string.Join('.', span.Classes)}\u0001{span.Bold}{span.Italic}{span.Underline}";
            if (!cache.TryGetValue(key, out Look look))
            {
                look = rootLook;
                foreach (Node node in Chain(span, root))
                {
                    look = Resolve(node, Uagent(node, look), height, out _);
                }

                cache[key] = look;
            }

            spans.Add(span with
            {
                Color = look.Color,
                Font = look.Font,
                FontSize = look.Size,
                Bold = look.Bold,
                Italic = look.Italic,
                Underline = look.Underline,
                Strikeout = look.Strikeout,
            });
        }

        return (spans, result);
    }

    /// <summary>The elements a span sits in, outermost first, each the child of the one before.</summary>
    private static List<Node> Chain(SubtitleSpan span, Node root)
    {
        var chain = new List<Node>();
        Node parent = root;
        void Add(string name, Action<Node>? set = null)
        {
            var node = new Node(name, parent);
            set?.Invoke(node);
            parent.FirstChild = node;
            chain.Add(node);
            parent = node;
        }

        if (span.Voice is string voice)
        {
            Add("v", n => n.Attributes["voice"] = voice);
        }

        if (span.Language is string language)
        {
            Add("lang", n => n.Attributes["lang"] = language);
        }

        // The reader keeps a span's classes together, not which element had them, so they go on a c element and on the
        // innermost element: both ::cue(.loud) and ::cue(b.loud) find them.
        if (span.Classes.Count > 0)
        {
            Add("c", n => n.Classes.UnionWith(span.Classes));
        }

        if (span.Bold)
        {
            Add("b");
        }

        if (span.Italic)
        {
            Add("i");
        }

        if (span.Underline)
        {
            Add("u");
        }

        if (span.Classes.Count > 0 && chain[^1].LocalName != "c")
        {
            chain[^1].Classes.UnionWith(span.Classes);
        }

        return chain;
    }

    /// <summary>What the user agent's styles give an element: bold for b, italic for i, an underline for u.</summary>
    private static Look Uagent(Node node, Look look) => node.LocalName switch
    {
        "b" => look with { Bold = true },
        "i" => look with { Italic = true },
        "u" => look with { Underline = true },
        _ => look,
    };

    /// <summary>An element's look: its parent's, changed by the declarations the cascade gives it.</summary>
    private Look Resolve(Node node, Look parent, int height, out Rgba8? background)
    {
        background = null;
        List<CssDeclaration>? hints = null;
        foreach ((string name, string hex) in ColorClasses)
        {
            if (node.Classes.Contains(name))
            {
                (hints ??= []).Add(CssDeclaration.Create("color", hex));
            }

            if (node.Classes.Contains("bg_" + name))
            {
                (hints ??= []).Add(CssDeclaration.Create("background-color", hex));
            }
        }

        CssCascadedStyle cascaded = _cascade.Cascade(node, hints);
        if (cascaded.Count == 0)
        {
            return parent;
        }

        Look look = parent;
        double opacity = 1;
        if (Declared(cascaded, "opacity") is { } opacityValue && double.TryParse(opacityValue.TrimEnd('%'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double o))
        {
            opacity = Math.Clamp(opacityValue.EndsWith('%') ? o / 100 : o, 0, 1);
        }

        if (cascaded.TryGetDeclaration("color", out CssDeclaration? colorDeclaration) && Color(colorDeclaration, parent.Color) is Rgba8 color)
        {
            look = look with { Color = color };
        }

        if (cascaded.TryGetDeclaration("background-color", out CssDeclaration? backgroundDeclaration) && Color(backgroundDeclaration, parent.Color) is Rgba8 back)
        {
            background = back;
        }

        if (Declared(cascaded, "visibility") is "hidden" or "collapse")
        {
            look = look with { Color = look.Color with { A = 0 } };
        }

        if (opacity < 1)
        {
            look = look with { Color = look.Color with { A = (byte)Math.Round(look.Color.A * opacity) } };
            if (background is Rgba8 b)
            {
                background = b with { A = (byte)Math.Round(b.A * opacity) };
            }
        }

        if (cascaded.TryGetDeclaration("font-family", out CssDeclaration? family) && CssFontFamilyList.TryParse(family.Value, out CssFontFamilyList? families)
            && families.Families.Count > 0)
        {
            look = look with { Font = families.Families[0].Name };
        }

        if (cascaded.TryGetDeclaration("font-size", out CssDeclaration? sizeDeclaration) && Size(sizeDeclaration, parent.Size, height) is double size)
        {
            look = look with { Size = size };
        }

        if (Declared(cascaded, "font-weight") is string weight)
        {
            look = weight switch
            {
                "bold" or "bolder" => look with { Bold = true },
                "normal" or "lighter" => look with { Bold = false },
                _ when double.TryParse(weight, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double w) => look with { Bold = w >= 600 },
                _ => look,
            };
        }

        if (Declared(cascaded, "font-style") is string slant)
        {
            look = look with { Italic = slant.StartsWith("italic", StringComparison.Ordinal) || slant.StartsWith("oblique", StringComparison.Ordinal) };
        }

        // A decoration is drawn across the element's descendants too, so the parent's stays.
        if (Declared(cascaded, "text-decoration-line") is string decoration)
        {
            look = look with
            {
                Underline = look.Underline || decoration.Contains("underline", StringComparison.Ordinal),
                Strikeout = look.Strikeout || decoration.Contains("line-through", StringComparison.Ordinal),
            };
        }

        return look;
    }

    private static string? Declared(CssCascadedStyle cascaded, string name) =>
        cascaded.TryGetDeclaration(name, out CssDeclaration? declaration) ? declaration.ValueText.Trim().ToLowerInvariant() : null;

    private static Rgba8? Color(CssDeclaration declaration, Rgba8 current)
    {
        string text = declaration.ValueText.Trim().ToLowerInvariant();
        if (text is "inherit" or "currentcolor")
        {
            return current;
        }

        if (!CssColor.TryParse(declaration.Value, out CssColor color) || color.IsCurrentColor)
        {
            return null;
        }

        static byte Channel(float v) => (byte)Math.Clamp(Math.Round(v * 255), 0, 255);
        return new Rgba8(Channel(color.R), Channel(color.G), Channel(color.B), Channel(color.A));
    }

    /// <summary>A font size in the renderer's WebVTT units (a 288-pixel-tall frame), from the parent's size.</summary>
    private static double? Size(CssDeclaration declaration, double parent, int height)
    {
        string text = declaration.ValueText.Trim().ToLowerInvariant();
        double? keyword = text switch
        {
            "inherit" => parent,
            "larger" => parent * 1.2,
            "smaller" => parent / 1.2,
            "xx-small" => 288 * 0.05 * 3 / 5,
            "x-small" => 288 * 0.05 * 3 / 4,
            "small" => 288 * 0.05 * 8 / 9,
            "medium" or "initial" => 288 * 0.05,
            "large" => 288 * 0.05 * 6 / 5,
            "x-large" => 288 * 0.05 * 3 / 2,
            "xx-large" => 288 * 0.05 * 2,
            _ => null,
        };
        if (keyword is not null)
        {
            return keyword;
        }

        if (!CssLength.TryParse(declaration.Value, out CssLength length) || !(length.Value >= 0) || !double.IsFinite(length.Value))
        {
            return null;
        }

        // CSS pixels are the frame's pixels; vh and vw are hundredths of the frame.
        double size = length.Unit switch
        {
            CssUnit.Em => parent * length.Value,
            CssUnit.Percent => parent * length.Value / 100,
            CssUnit.Rem => 288 * 0.05 * length.Value,
            CssUnit.Vh => 288 * length.Value / 100,
            CssUnit.Px => height > 0 ? length.Value * 288 / height : double.NaN,
            CssUnit.Pt => height > 0 ? length.Value * 4 / 3 * 288 / height : double.NaN,
            _ => double.NaN,
        };
        return double.IsFinite(size) ? Math.Min(size, 4096) : null;
    }

    /// <summary>What a span looks like, in the renderer's terms.</summary>
    private readonly record struct Look(Rgba8 Color, string Font, double Size, bool Bold, bool Italic, bool Underline, bool Strikeout);

    /// <summary>One element of a cue's tree, as Egami.Css matches selectors against it.</summary>
    private sealed class Node(string name, Node? parent) : ICssElement
    {
        public string LocalName { get; } = name;

        public string? NamespaceUri => null;

        public ICssElement? Parent { get; } = parent;

        public ICssElement? PreviousSibling => null;

        public ICssElement? NextSibling => null;

        public ICssElement? FirstChild { get; set; }

        public bool IsEmpty => false;

        public string? Id { get; init; }

        public HashSet<string> Classes { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);

        IEnumerable<CssAttribute> ICssElement.Attributes =>
            Attributes.Select(a => new CssAttribute(null, a.Key, a.Value)).Concat(Classes.Count > 0 ? [new CssAttribute(null, "class", string.Join(' ', Classes))] : []);

        public bool HasClass(string name) => Classes.Contains(name);

        public string? GetAttribute(string localName, string? namespaceUri)
        {
            if (namespaceUri is not null)
            {
                return null;
            }

            if (localName == "class")
            {
                return Classes.Count > 0 ? string.Join(' ', Classes) : null;
            }

            return Attributes.TryGetValue(localName, out string? value) ? value : null;
        }
    }
}
