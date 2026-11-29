using Egami.Fonts;
using Egami.Fonts.Shaping;

namespace Egami.Video.Subtitles.Rendering;

/// <summary>
/// Finds the families styles name: in the app's fonts, then the fonts attached to the file, then the font folders, then the
/// system's fonts; a family found nowhere
/// is reported once and replaced by the fallback fonts' family of that name, their first family, or the system's sans-serif.
/// </summary>
internal sealed class FontResolver
{
    private readonly List<FontCollection> _collections = [];
    private readonly FontCollection? _fallback;
    private readonly MediaContext _context;
    private readonly Dictionary<string, FontFamily?> _families = new(StringComparer.OrdinalIgnoreCase);
    private FontFamily? _default;
    private bool _defaultResolved;

    public FontResolver(SubtitleRenderOptions options, MediaContext context, IEnumerable<SubtitleAttachment>? attachments = null)
    {
        _context = context;
        if (options.Fonts is not null)
        {
            _collections.Add(options.Fonts);
        }

        if (Attached(attachments, context) is FontCollection attached)
        {
            _collections.Add(attached);
        }

        if (options.FontFolders.Count > 0)
        {
            var folders = new FontCollection();
            foreach (string folder in options.FontFolders)
            {
                if (Directory.Exists(folder))
                {
                    folders.AddDirectory(folder);
                }
                else
                {
                    context.Warnings?.Invoke(new MediaWarning("subtitle-font-folder", $"The font folder \"{folder}\" does not exist."));
                }
            }

            _collections.Add(folders);
        }

        if (options.UseSystemFonts)
        {
            _collections.Add(FontCollection.System);
        }

        _fallback = options.Fallback;
        List<FontFamily> fallbackFamilies = [];
        foreach (FontCollection collection in _collections)
        {
            if (!ReferenceEquals(collection, FontCollection.System))
            {
                fallbackFamilies.AddRange(collection.Families);
            }
        }

        if (_fallback is not null)
        {
            fallbackFamilies.AddRange(_fallback.Families);
        }

        Fallback = fallbackFamilies.Count == 0 && !options.UseSystemFonts ? FontFallback.None
            : new FontFallback(fallbackFamilies, options.UseSystemFonts ? SystemFontFallback.Instance : null);
    }

    /// <summary>The fonts a file carries (ASS [Fonts], Matroska attachments), or <see langword="null"/> when it has none that load.</summary>
    private static FontCollection? Attached(IEnumerable<SubtitleAttachment>? attachments, MediaContext context)
    {
        FontCollection? collection = null;
        foreach (SubtitleAttachment attachment in attachments ?? [])
        {
            if (!attachment.IsFont)
            {
                continue;
            }

            try
            {
                foreach (Typeface typeface in FontLoader.LoadAll(attachment.Data))
                {
                    (collection ??= new FontCollection()).Add(typeface);
                }
            }
            catch (EgamiException e)
            {
                context.Warnings?.Invoke(new MediaWarning("subtitle-font-attachment", $"The attached font \"{attachment.Name}\" could not be read: {e.Message}"));
            }
        }

        return collection;
    }

    /// <summary>Gets the per-character fallback: the given fonts, the fallback fonts, then the system's choice for the script.</summary>
    public FontFallback Fallback { get; }

    /// <summary>Returns the family for a style's font name, or <see langword="null"/> when there are no fonts at all.</summary>
    public FontFamily? Resolve(string name)
    {
        if (_families.TryGetValue(name, out FontFamily? known))
        {
            return known;
        }

        FontFamily? family = Find(name);
        if (family is null)
        {
            family = _fallback is not null && (_fallback.TryGetFamily(name, out FontFamily substitute) || (MetricMatch(name) is { } match && _fallback.TryGetFamily(match, out substitute)))
                ? substitute
                : Default();
            _context.Warnings?.Invoke(new MediaWarning("subtitle-font-missing", family is null
                ? $"The font \"{name}\" was not found, and there are no fonts to draw with instead: its text is left out."
                : $"The font \"{name}\" was not found; \"{family.Name}\" is used instead."));
        }

        _families[name] = family;
        return family;
    }

    private FontFamily? Find(string name)
    {
        if (Generic(name) is GenericFamily generic)
        {
            foreach (FontCollection collection in _collections)
            {
                if (collection.Match(generic, FontStyle.Normal) is FontMatch match && collection.TryGetFamily(match.Typeface.FamilyName, out FontFamily family))
                {
                    return family;
                }
            }
        }

        foreach (FontCollection collection in _collections)
        {
            if (collection.TryGetFamily(name, out FontFamily family))
            {
                return family;
            }
        }

        return null;
    }

    /// <summary>The family a missing font is replaced by: the fallback fonts' first, the sans-serif, or any family at all.</summary>
    private FontFamily? Default()
    {
        if (_defaultResolved)
        {
            return _default;
        }

        _defaultResolved = true;
        if (_fallback is not null && _fallback.Families.Count > 0)
        {
            return _default = _fallback.TryGetFamily("Arial", out FontFamily arial) || _fallback.TryGetFamily("Liberation Sans", out arial) ? arial : _fallback.Families[0];
        }

        _default = Find("sans-serif");
        foreach (FontCollection collection in _collections)
        {
            if (_default is null && collection.Families.Count > 0)
            {
                _default = collection.Families[0];
            }
        }

        return _default;
    }

    /// <summary>
    /// The open family drawn at the widths of a common font a script names, as Egami.Fonts.Substitutes has them: Liberation
    /// Sans for Arial and Helvetica, Liberation Serif for Times New Roman, Liberation Mono for Courier New, Carlito for Calibri
    /// and Caladea for Cambria; <see langword="null"/> for other names.
    /// </summary>
    private static string? MetricMatch(string name)
    {
        string key = new([.. name.Where(char.IsLetter).Select(char.ToLowerInvariant)]);
        return key.StartsWith("arial", StringComparison.Ordinal) || key.StartsWith("helvetica", StringComparison.Ordinal) ? "Liberation Sans"
            : key.StartsWith("times", StringComparison.Ordinal) ? "Liberation Serif"
            : key.StartsWith("courier", StringComparison.Ordinal) ? "Liberation Mono"
            : key.StartsWith("calibri", StringComparison.Ordinal) ? "Carlito"
            : key.StartsWith("cambria", StringComparison.Ordinal) ? "Caladea"
            : null;
    }

    private static GenericFamily? Generic(string name) => name.ToLowerInvariant() switch
    {
        "sans-serif" or "sans" => GenericFamily.SansSerif,
        "serif" => GenericFamily.Serif,
        "monospace" => GenericFamily.Monospace,
        _ => null,
    };
}
