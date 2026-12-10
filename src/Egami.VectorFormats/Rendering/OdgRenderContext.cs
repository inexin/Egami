using Egami.Fonts;
using Egami.Fonts.Shaping;
using Egami.Metafiles;
using Egami.VectorFormats.Odg;

namespace Egami.VectorFormats.Rendering;

/// <summary>What one drawing of a page needs: the options, the fonts, the layers shown and the report of what was skipped.</summary>
internal sealed class OdgRenderContext
{
    private readonly Dictionary<string, bool> _layers = new(StringComparer.Ordinal);

    public OdgRenderContext(VectorRenderOptions options, VectorDrawing drawing, OdgReport report)
    {
        Options = options;
        Report = report;
        Fonts = new OdgFonts(options, report);
        MetafileOptions = new MetafileRenderOptions
        {
            Fonts = options.Fonts,
            FontSubstitutions = options.FontSubstitutions,
            Context = options.Context,
        };

        foreach (VectorLayer layer in drawing.Layers)
        {
            _layers.TryAdd(layer.Name, layer.Visible);
        }

        if (options.LayerVisibility is { } overrides)
        {
            foreach ((string name, bool visible) in overrides)
            {
                _layers[name] = visible;
            }
        }
    }

    public VectorRenderOptions Options { get; }

    public OdgReport Report { get; }

    public OdgFonts Fonts { get; }

    /// <summary>Gets the options embedded WMF and EMF pictures are played with: the same fonts.</summary>
    public MetafileRenderOptions MetafileOptions { get; }

    /// <summary>Returns whether shapes on a layer are left out: the layer is hidden by the file or the options.</summary>
    public bool IsHidden(string? layer) => layer is not null && _layers.TryGetValue(layer, out bool visible) && !visible;
}

/// <summary>
/// Finds the font families text asks for: the options' fonts (the installed fonts by default), then a built-in table of
/// metric-compatible open fonts, then the caller's substitutions, then the generic family. One warning per face substituted.
/// </summary>
internal sealed class OdgFonts(VectorRenderOptions options, OdgReport report)
{
    /// <summary>
    /// What stands in for a face that is not installed, best first: the metric-compatible open fonts for the Office and Windows
    /// core fonts, and the faces LibreOffice was seen to set for the PostScript core names (observed from its output only).
    /// </summary>
    private static readonly Dictionary<string, string[]> s_builtIn = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Arial"] = ["Liberation Sans", "Arimo"],
        ["Helvetica"] = ["Liberation Sans", "Arimo", "Arial"],
        ["Liberation Sans"] = ["Arimo", "Arial"],
        ["Times New Roman"] = ["Liberation Serif", "Tinos"],
        ["Times"] = ["Liberation Serif", "Tinos", "Times New Roman"],
        ["Liberation Serif"] = ["Tinos", "Times New Roman"],
        ["Courier New"] = ["Liberation Mono", "Cousine"],
        ["Courier"] = ["Courier New", "Liberation Mono", "Cousine"],
        ["Courier-Bold"] = ["Liberation Mono", "Cousine", "Courier New"],
        ["Courier-Oblique"] = ["Liberation Mono", "Cousine", "Courier New"],
        ["Courier-BoldOblique"] = ["Liberation Mono", "Cousine", "Courier New"],
        ["Liberation Mono"] = ["Cousine", "Courier New"],
        ["Calibri"] = ["Carlito"],
        ["Cambria"] = ["Caladea"],
        ["Carlito"] = ["Calibri"],
        ["Caladea"] = ["Cambria"],
        ["Arial Narrow"] = ["Liberation Sans Narrow"],
        ["DejaVu Sans"] = ["Verdana", "Liberation Sans"],
        ["Noto Sans"] = ["Open Sans", "Liberation Sans"],
        ["AvantGarde"] = ["Century Gothic", "TeX Gyre Adventor", "URW Gothic"],
        ["Avant Garde"] = ["Century Gothic", "TeX Gyre Adventor", "URW Gothic"],
        ["Palatino"] = ["Book Antiqua", "Palatino Linotype", "TeX Gyre Pagella", "P052"],
        ["Bookman"] = ["Bookman Old Style", "TeX Gyre Bonum", "URW Bookman"],
        ["NewCenturySchlbk"] = ["Century Schoolbook", "TeX Gyre Schola", "C059"],
        ["New Century Schoolbook"] = ["Century Schoolbook", "TeX Gyre Schola", "C059"],
        ["Century Schoolbook"] = ["TeX Gyre Schola", "C059"],
        ["Frutiger"] = ["Arial", "Liberation Sans"],
        ["Univers"] = ["Arial", "Liberation Sans"],
    };

    /// <summary>
    /// The faces a name that nothing else matches falls back to, as LibreOffice was seen to: a name with Sans in it is set in a
    /// Liberation Sans, one with Serif (and no Sans) in Liberation Serif, one with Mono in Liberation Mono, any other in
    /// DejaVu Sans.
    /// </summary>
    private static readonly Dictionary<GenericFamily, string[]> s_generic = new()
    {
        [GenericFamily.SansSerif] = ["Liberation Sans", "Arimo", "Arial", "DejaVu Sans"],
        [GenericFamily.Serif] = ["Liberation Serif", "Tinos", "Times New Roman", "DejaVu Serif"],
        [GenericFamily.Monospace] = ["Liberation Mono", "Cousine", "Courier New", "DejaVu Sans Mono"],
    };

    /// <summary>
    /// The faces a name with no family word in it falls back to, by style (regular, italic, bold, bold italic): the faces
    /// LibreOffice was seen to set such a name in on Windows, then open ones.
    /// </summary>
    private static readonly string[][] s_unknown =
    [
        ["DejaVu Sans", "Liberation Sans", "Arimo", "Arial"],
        ["Liberation Sans", "Arimo", "Arial", "DejaVu Sans"],
        ["Arial Black", "DejaVu Sans", "Liberation Sans", "Arimo", "Arial"],
        ["Segoe UI Black", "Arial Black", "Liberation Sans", "Arimo", "Arial", "DejaVu Sans"],
    ];

    private readonly FontCollection _fonts = options.Fonts ?? FontCollection.System;
    private readonly Dictionary<(string, int, bool), IReadOnlyList<FontFamily>> _cache = [];
    private readonly HashSet<string> _warned = new(StringComparer.OrdinalIgnoreCase);
    private FontFallback? _fallback;

    /// <summary>Gets per-character fallback over the fonts.</summary>
    public FontFallback Fallback => _fallback ??= new FontFallback([], new SystemFontFallback(_fonts));

    /// <summary>The families to lay a face out with: the face, or what stands in for it; empty when no font is available.</summary>
    public IReadOnlyList<FontFamily> Families(string face, int weight, bool italic)
    {
        face = face.Trim();
        if (_cache.TryGetValue((face, weight, italic), out IReadOnlyList<FontFamily>? cached))
        {
            return cached;
        }

        FontStyle style = new(Math.Clamp(weight, 1, 1000), 5, italic ? FontSlant.Italic : FontSlant.Upright);
        FontFamily? found = null;
        if (face.Length > 0 && _fonts.TryGetFamily(face, out FontFamily? exact))
        {
            found = exact;
        }
        else
        {
            // A PostScript or run-together name (ArialMS, GillSans, TimesNewRoman) names the installed family it spells.
            found = Spelled(face);

            // Then the stand-ins for the name, or for the family before a PostScript style suffix (Frutiger-Cn, AvantGarde-Demi).
            int dash = face.IndexOf('-', StringComparison.Ordinal);
            string? family = dash > 0 ? face[..dash] : null;
            IEnumerable<string> candidates = (options.FontSubstitutions is { } subs ? subs.Where(s => string.Equals(s.Key, face, StringComparison.OrdinalIgnoreCase)).Select(s => s.Value) : [])
                .Concat(s_builtIn.TryGetValue(face, out string[]? table) ? table : [])
                .Concat(family is not null && s_builtIn.TryGetValue(family, out string[]? baseTable) ? baseTable : [])
                .Concat(family is not null ? [family] : [])
                .Concat(Generic(face) is GenericFamily named ? s_generic[named] : s_unknown[(weight >= 600 ? 2 : 0) + (italic ? 1 : 0)]);
            foreach (string candidate in found is null ? candidates : [])
            {
                if (_fonts.TryGetFamily(candidate, out FontFamily? f))
                {
                    found = f;
                    break;
                }
            }

            if (found is null && _fonts.Match(Generic(face) ?? GenericFamily.SansSerif, style) is FontMatch generic && _fonts.TryGetFamily(generic.Typeface.FamilyName, out FontFamily? g))
            {
                found = g;
            }

            if (face.Length > 0 && _warned.Add(face))
            {
                report.Warn(
                    "Odg.FontSubstituted",
                    found is null
                        ? $"No font is available for the face '{face}'; its text is not drawn."
                        : $"The face '{face}' is not installed; '{found.Name}' is used.");
            }
        }

        IReadOnlyList<FontFamily> result = found is null ? [] : [found];
        _cache[(face, weight, italic)] = result;
        return result;
    }

    /// <summary>
    /// The weight to set a face at: a regular run whose face is not installed takes the weight its name spells, such as 900
    /// for "Helvetica LT Black", so the stand-in is the closest weight to the face asked for rather than a regular one.
    /// </summary>
    public int Weight(string face, int weight)
    {
        if (weight != 400 || face.Length == 0 || _fonts.TryGetFamily(face.Trim(), out _) || Spelled(face.Trim()) is not null)
        {
            return weight;
        }

        foreach (string word in face.Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries).Reverse())
        {
            int named = word.ToUpperInvariant() switch
            {
                "THIN" or "HAIRLINE" => 100,
                "EXTRALIGHT" or "ULTRALIGHT" => 200,
                "LIGHT" => 300,
                "MEDIUM" => 500,
                "SEMIBOLD" or "DEMIBOLD" or "DEMI" => 600,
                "BOLD" => 700,
                "EXTRABOLD" or "ULTRABOLD" => 800,
                "BLACK" or "HEAVY" or "ULTRA" or "EXTRABLACK" => 900,
                _ => 0,
            };
            if (named > 0)
            {
                return named;
            }
        }

        return weight;
    }

    /// <summary>
    /// The installed family a run-together or PostScript name spells, ignoring case, spaces and hyphens and an MS, MT or PSMT
    /// ending on either side (ArialMS is Arial, GillSans is Gill Sans MT), or <see langword="null"/>.
    /// </summary>
    private FontFamily? Spelled(string face)
    {
        string key = Key(face);
        if (key.Length < 3)
        {
            return null;
        }

        _spelled ??= _fonts.Families.GroupBy(f => Key(f.Name), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        return _spelled.GetValueOrDefault(key);
    }

    private Dictionary<string, FontFamily>? _spelled;

    private static string Key(string name)
    {
        string key = string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        foreach (string ending in (ReadOnlySpan<string>)["psmt", "mt", "ms"])
        {
            if (key.Length > ending.Length + 2 && key.EndsWith(ending, StringComparison.Ordinal))
            {
                return key[..^ending.Length];
            }
        }

        return key;
    }

    /// <summary>
    /// The generic family a face name plainly names, as LibreOffice was seen to read it: monospaced (Mono), sans-serif (Sans)
    /// or serif (Serif without Sans); <see langword="null"/> for any other name.
    /// </summary>
    private static GenericFamily? Generic(string face) =>
        face.Contains("Mono", StringComparison.OrdinalIgnoreCase) ? GenericFamily.Monospace
            : face.Contains("Sans", StringComparison.OrdinalIgnoreCase) ? GenericFamily.SansSerif
            : face.Contains("Serif", StringComparison.OrdinalIgnoreCase) ? GenericFamily.Serif
            : null;
}
