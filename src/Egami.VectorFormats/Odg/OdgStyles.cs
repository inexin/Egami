using System.Globalization;
using System.Xml.Linq;

using Egami.VectorFormats.Odf;

using static Egami.VectorFormats.Odf.OdfNames;

namespace Egami.VectorFormats.Odg;

/// <summary>
/// The styles of an OpenDocument drawing (ODF 1.3 Part 3, 16): the common styles and the default styles, the automatic styles
/// of styles.xml (which master pages use) and of content.xml (which pages use), list styles, the named fills, dashes, markers
/// and transparency gradients, font faces, page layouts, master pages and the layer set. A style's properties resolve through
/// its parents to the family's default style. Moved from Egap's ODP reader (same maintainer, MIT) and reshaped.
/// </summary>
internal sealed class OdgStyles
{
    /// <summary>The scope of the styles.xml automatic styles, which master pages and their shapes name.</summary>
    public const int MasterScope = 0;

    /// <summary>The scope of the content.xml automatic styles, which pages and their shapes name.</summary>
    public const int ContentScope = 1;

    private const int MaxDepth = 32;

    /// <summary>The bytes of the load's limit one merged property stands for.</summary>
    private const long BytesPerProperty = 96;

    private const long MostProperties = 5_000_000;
    private const long LeastProperties = 100_000;

    /// <summary>The attribute that asks for the automatic text colour.</summary>
    private static readonly XName UseWindowColor = StyleNs + "use-window-font-color";

    private static readonly XName Opacity = LoExtNs + "opacity";

    private static readonly Dictionary<XName, string> s_empty = [];

    private readonly Dictionary<(string Family, string Name), XElement> _common = [];
    private readonly Dictionary<(string Family, string Name), XElement>[] _automatic = [[], []];
    private readonly Dictionary<string, XElement> _defaults = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> _commonLists = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement>[] _automaticLists = [new(StringComparer.Ordinal), new(StringComparer.Ordinal)];
    private readonly Dictionary<string, string> _fontFaces = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Kind, string Name), XElement> _named = [];
    private readonly Dictionary<string, XElement> _pageLayouts = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Scope, string Family, string Name, XName Properties), Dictionary<XName, string>> _cache = [];
    private readonly Dictionary<(int Scope, string Family, string Name, XName Element), XElement?> _styleElements = [];
    private readonly Dictionary<XElement, Dictionary<XName, XElement>> _children = [];
    private readonly Dictionary<(XElement, XName), XElement?> _descendants = [];
    private readonly Dictionary<XElement, (Dictionary<int, XElement> ByLevel, XElement? Last)> _levels = [];
    private readonly Dictionary<string, XElement> _masters = new(StringComparer.Ordinal);

    /// <summary>The most properties every resolved style may hold together: each copies its parents' and the defaults'.</summary>
    private readonly long _propertyLimit;
    private long _properties;

    /// <summary>Reads the styles of a styles.xml and a content.xml (or of one flat file, both in <paramref name="content"/>).</summary>
    public OdgStyles(XElement? stylesRoot, XElement content, bool flat, long byteLimit)
    {
        _propertyLimit = Math.Clamp(byteLimit / BytesPerProperty, LeastProperties, MostProperties);
        foreach (XElement root in new[] { stylesRoot, content }.OfType<XElement>().Distinct())
        {
            foreach (XElement faces in root.Elements(OfficeNs + "font-face-decls"))
            {
                foreach (XElement face in faces.Elements(StyleNs + "font-face"))
                {
                    if (face.Attr(StyleNs, "name") is { } name && face.Attr(SvgNs, "font-family") is { } family)
                    {
                        _fontFaces.TryAdd(name, Unquote(family));
                    }
                }
            }
        }

        foreach (XElement root in new[] { stylesRoot, content }.OfType<XElement>().Distinct())
        {
            if (root.Element(OfficeNs + "styles") is { } styles)
            {
                foreach (XElement element in styles.Elements())
                {
                    AddStyle(element, _common, _commonLists);
                }
            }
        }

        if (flat)
        {
            // A flat file holds both sets of automatic styles in one element: masters and pages share it.
            if (content.Element(OfficeNs + "automatic-styles") is { } all)
            {
                foreach (XElement element in all.Elements())
                {
                    AddStyle(element, _automatic[MasterScope], _automaticLists[MasterScope]);
                    AddStyle(element, _automatic[ContentScope], _automaticLists[ContentScope]);
                }
            }
        }
        else
        {
            if (stylesRoot?.Element(OfficeNs + "automatic-styles") is { } masterAutomatic)
            {
                foreach (XElement element in masterAutomatic.Elements())
                {
                    AddStyle(element, _automatic[MasterScope], _automaticLists[MasterScope]);
                }
            }

            if (content.Element(OfficeNs + "automatic-styles") is { } contentAutomatic)
            {
                foreach (XElement element in contentAutomatic.Elements())
                {
                    AddStyle(element, _automatic[ContentScope], _automaticLists[ContentScope]);
                }
            }
        }

        XElement? masters = stylesRoot?.Element(OfficeNs + "master-styles") ?? content.Element(OfficeNs + "master-styles");
        if (masters is not null)
        {
            MasterPages = [.. masters.Elements(StyleNs + "master-page")];
            foreach (XElement master in MasterPages)
            {
                if (master.Attr(StyleNs, "name") is { } masterName)
                {
                    _masters.TryAdd(masterName, master);
                }
            }
        }

        // The layer set is in the master styles; older files and some writers put it in content.xml's drawing.
        LayerSet = masters?.Element(DrawNs + "layer-set")
            ?? content.Element(OfficeNs + "body")?.Element(OfficeNs + "drawing")?.Element(DrawNs + "layer-set");
    }

    /// <summary>Gets the master pages, in document order.</summary>
    public IReadOnlyList<XElement> MasterPages { get; } = [];

    /// <summary>Gets the draw:layer-set, or null.</summary>
    public XElement? LayerSet { get; }

    /// <summary>A master page by name, or the first one, or null.</summary>
    public XElement? MasterPage(string? name) =>
        name is not null && _masters.TryGetValue(name, out XElement? master) ? master
            : MasterPages.Count > 0 ? MasterPages[0] : null;

    /// <summary>The first child of an element by name, or null; indexed, for elements many shapes ask.</summary>
    public XElement? Child(XElement? parent, XName name)
    {
        if (parent is null)
        {
            return null;
        }

        if (!_children.TryGetValue(parent, out Dictionary<XName, XElement>? index))
        {
            index = [];
            foreach (XElement child in parent.Elements())
            {
                index.TryAdd(child.Name, child);
            }

            _children[parent] = index;
        }

        return index.GetValueOrDefault(name);
    }

    /// <summary>A list style's level (text:level from 1), or its last level when it has none of that number.</summary>
    public XElement? Level(XElement? listStyle, int level)
    {
        if (listStyle is null)
        {
            return null;
        }

        if (!_levels.TryGetValue(listStyle, out (Dictionary<int, XElement> ByLevel, XElement? Last) index))
        {
            Dictionary<int, XElement> byLevel = [];
            XElement? last = null;
            foreach (XElement element in listStyle.Elements())
            {
                byLevel.TryAdd(OdfUnits.Int(element.Attr(TextNs, "level")) ?? 1, element);
                last = element;
            }

            _levels[listStyle] = index = (byLevel, last);
        }

        return index.ByLevel.GetValueOrDefault(level) ?? index.Last;
    }

    /// <summary>A page layout (style:page-layout) by name, or null.</summary>
    public XElement? PageLayout(string? name) => name is not null && _pageLayouts.TryGetValue(name, out XElement? layout) ? layout : null;

    /// <summary>A named gradient, hatch, fill image, dash, marker or opacity gradient (draw:gradient and the like), or null.</summary>
    public XElement? Named(string kind, string? name) => name is not null && _named.TryGetValue((kind, name), out XElement? element) ? element : null;

    /// <summary>The family a font face declaration names, or the name itself when there is no declaration.</summary>
    public string FontFamily(string name) => _fontFaces.TryGetValue(name, out string? family) ? family : name;

    /// <summary>A style element by family and name, automatic first in its scope, then common; or null.</summary>
    public XElement? Style(int scope, string family, string? name)
    {
        if (name is null)
        {
            return null;
        }

        return _automatic[scope].TryGetValue((family, name), out XElement? style) ? style
            : _common.TryGetValue((family, name), out style) ? style : null;
    }

    /// <summary>A list style (text:list-style) by name, automatic first in its scope, then common; or null.</summary>
    public XElement? ListStyle(int scope, string? name)
    {
        if (name is null)
        {
            return null;
        }

        return _automaticLists[scope].TryGetValue(name, out XElement? style) ? style : _commonLists.GetValueOrDefault(name);
    }

    /// <summary>The family's default style element (style:default-style), or null.</summary>
    public XElement? Default(string family) => _defaults.GetValueOrDefault(family);

    /// <summary>
    /// The properties of one kind (style:graphic-properties, style:paragraph-properties, style:text-properties and the like)
    /// that a style sets, through its parents and then the family's default style, the nearest winning.
    /// </summary>
    public IReadOnlyDictionary<XName, string> Properties(int scope, string family, string? name, XName properties)
    {
        if (name is null)
        {
            return DefaultProperties(family, properties);
        }

        if (_cache.TryGetValue((scope, family, name, properties), out Dictionary<XName, string>? cached))
        {
            return cached;
        }

        List<XElement> chain = Chain(scope, family, name);
        Dictionary<XName, string> merged = new(DefaultProperties(family, properties));
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            Merge(merged, Child(chain[i], properties));
        }

        Take(merged.Count);
        _cache[(scope, family, name, properties)] = merged;
        return merged;
    }

    /// <summary>The properties a style and its parents set, without the family's default style.</summary>
    public IReadOnlyDictionary<XName, string> Own(int scope, string family, string? name, XName properties)
    {
        if (name is null)
        {
            return s_empty;
        }

        if (_cache.TryGetValue((scope, "own:" + family, name, properties), out Dictionary<XName, string>? cached))
        {
            return cached;
        }

        List<XElement> chain = Chain(scope, family, name);
        Dictionary<XName, string> merged = [];
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            Merge(merged, Child(chain[i], properties));
        }

        Take(merged.Count);
        _cache[(scope, "own:" + family, name, properties)] = merged;
        return merged;
    }

    /// <summary>The first element of a kind inside a style or its parents, such as the text:list-style a graphic style holds.</summary>
    public XElement? StyleElement(int scope, string family, string? name, XName element)
    {
        if (name is null)
        {
            return null;
        }

        if (_styleElements.TryGetValue((scope, family, name, element), out XElement? cached))
        {
            return cached;
        }

        XElement? found = null;
        foreach (XElement style in Chain(scope, family, name))
        {
            if (!_descendants.TryGetValue((style, element), out found))
            {
                _descendants[(style, element)] = found = style.Descendants(element).FirstOrDefault();
            }

            if (found is not null)
            {
                break;
            }
        }

        _styleElements[(scope, family, name, element)] = found;
        return found;
    }

    /// <summary>Copies a properties element's attributes into <paramref name="into"/>, overwriting what is there.</summary>
    public static void Merge(Dictionary<XName, string> into, XElement? properties)
    {
        if (properties is null)
        {
            return;
        }

        OneFontWins(into, properties.Attribute(FontName) is not null, properties.Attribute(FontFamilyName) is not null);
        foreach (XAttribute attribute in properties.Attributes())
        {
            if (!attribute.IsNamespaceDeclaration)
            {
                Set(into, attribute.Name, attribute.Value);
            }
        }

        OneColorWins(into, properties.Attribute(FoNs + "color") is not null, properties.Attribute(UseWindowColor)?.Value, properties.Attribute(Opacity) is not null);
    }

    /// <summary>Copies a style's properties over <paramref name="into"/>, as a style over what it refines.</summary>
    public static void Overlay(Dictionary<XName, string> into, IReadOnlyDictionary<XName, string> over)
    {
        OneFontWins(into, over.ContainsKey(FontName), over.ContainsKey(FontFamilyName));
        foreach ((XName key, string value) in over)
        {
            Set(into, key, value);
        }

        OneColorWins(into, over.ContainsKey(FoNs + "color"), over.GetValueOrDefault(UseWindowColor), over.ContainsKey(Opacity));
    }

    private static readonly XName FontName = StyleNs + "font-name";
    private static readonly XName FontFamilyName = FoNs + "font-family";
    private static readonly XName FontSize = FoNs + "font-size";

    // A percentage font size is a share of the size it refines (XSL), so it is taken of that size where the two meet.
    private static void Set(Dictionary<XName, string> into, XName name, string value)
    {
        if (name == FontSize && value.EndsWith('%') && into.TryGetValue(name, out string? below) && OdfUnits.Percent(value) is { } share)
        {
            if (below.EndsWith('%') && OdfUnits.Percent(below) is { } outer)
            {
                value = (outer * share / 100).ToString("R", CultureInfo.InvariantCulture) + "%";
            }
            else if (OdfUnits.Length(below) is { } points)
            {
                value = (points * share / 100).ToString("R", CultureInfo.InvariantCulture) + "pt";
            }
        }

        into[name] = value;
    }

    // style:font-name and fo:font-family both name the face: the nearer style's stands, whichever it wrote.
    private static void OneFontWins(Dictionary<XName, string> into, bool setsName, bool setsFamily)
    {
        if (setsFamily && !setsName)
        {
            into.Remove(FontName);
        }
        else if (setsName && !setsFamily)
        {
            into.Remove(FontFamilyName);
        }
    }

    /// <summary>A font family as written in svg:font-family or fo:font-family, without the quotes a family with spaces may carry.</summary>
    public static string Unquote(string family)
    {
        string first = family.Split(',')[0].Trim();
        return first.Length >= 2 && first[0] is '\'' or '"' && first[^1] == first[0] ? first[1..^1] : first;
    }

    /// <summary>
    /// fo:color and style:use-window-font-color override each other: whichever the nearer style sets stands, and the
    /// automatic colour when it sets both. The opacity that came with the automatic colour goes with it.
    /// </summary>
    private static void OneColorWins(Dictionary<XName, string> into, bool setsColor, string? useWindowColor, bool setsOpacity)
    {
        if (useWindowColor == "true")
        {
            into.Remove(FoNs + "color");
        }
        else if (setsColor && into.Remove(UseWindowColor) && !setsOpacity)
        {
            into.Remove(Opacity);
        }
    }

    private void Take(int properties)
    {
        if ((_properties += properties) > _propertyLimit)
        {
            throw new LimitExceededException("MaxStyleProperties", _propertyLimit, _properties);
        }
    }

    private List<XElement> Chain(int scope, string family, string name)
    {
        List<XElement> chain = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        string? current = name;
        while (current is not null && chain.Count < MaxDepth && seen.Add(current) && Style(scope, family, current) is { } style)
        {
            chain.Add(style);
            current = style.Attr(StyleNs, "parent-style-name");
        }

        return chain;
    }

    private Dictionary<XName, string> DefaultProperties(string family, XName properties)
    {
        if (_cache.TryGetValue((-1, family, "", properties), out Dictionary<XName, string>? cached))
        {
            return cached;
        }

        Dictionary<XName, string> merged = [];

        // A presentation style's defaults are the graphic family's.
        if (family == "presentation")
        {
            Merge(merged, Child(Default("graphic"), properties));
        }

        Merge(merged, Child(Default(family), properties));
        Take(merged.Count);
        _cache[(-1, family, "", properties)] = merged;
        return merged;
    }

    private void AddStyle(XElement element, Dictionary<(string, string), XElement> styles, Dictionary<string, XElement> lists)
    {
        string? name = element.Attr(StyleNs, "name") ?? element.Attr(DrawNs, "name");
        string local = element.Name.LocalName;
        XNamespace ns = element.Name.Namespace;
        if (ns == StyleNs)
        {
            switch (local)
            {
                case "style":
                    if (name is not null && element.Attr(StyleNs, "family") is { } family)
                    {
                        styles.TryAdd((family, name), element);
                    }

                    break;
                case "default-style":
                    if (element.Attr(StyleNs, "family") is { } defaultFamily)
                    {
                        _defaults.TryAdd(defaultFamily, element);
                    }

                    break;
                case "page-layout":
                    if (name is not null)
                    {
                        _pageLayouts.TryAdd(name, element);
                    }

                    break;
            }
        }
        else if (ns == TextNs && local == "list-style" && name is not null)
        {
            lists.TryAdd(name, element);
        }
        else if (ns == DrawNs && local is "gradient" or "hatch" or "fill-image" or "stroke-dash" or "marker" or "opacity" && name is not null)
        {
            _named.TryAdd((local, name), element);
        }
    }
}

/// <summary>Reading graphic properties.</summary>
internal static class OdgProperties
{
    /// <summary>An attribute of a properties set, or null.</summary>
    public static string? Get(this IReadOnlyDictionary<XName, string> properties, XNamespace ns, string name) =>
        properties.TryGetValue(ns + name, out string? value) ? value : null;

    /// <summary>A length of a properties set in points, or null.</summary>
    public static double? Length(this IReadOnlyDictionary<XName, string> properties, XNamespace ns, string name) =>
        OdfUnits.Length(properties.Get(ns, name));
}
