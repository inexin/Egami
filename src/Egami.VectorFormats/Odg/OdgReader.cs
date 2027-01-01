using System.Collections;
using System.Numerics;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.Pixels;
using Egami.VectorFormats.Odf;

using static Egami.VectorFormats.Odf.OdfNames;

namespace Egami.VectorFormats.Odg;

/// <summary>A page read: its size, background, master page shapes and its own shapes.</summary>
internal sealed class OdgPage
{
    public string? Name { get; init; }

    public Vector2 Size { get; init; }

    /// <summary>Gets the page's margins (left, top, right, bottom) in points, which a background of draw:background-size border keeps to.</summary>
    public (float Left, float Top, float Right, float Bottom) Margins { get; init; }

    public OdgFillLook? Background { get; init; }

    public bool BackgroundFull { get; init; } = true;

    public IReadOnlyList<OdgItem> MasterItems { get; set; } = [];

    public List<OdgItem> Items { get; } = [];
}

/// <summary>A drawing read: its pages, layers and thumbnail.</summary>
internal sealed class OdgDocument
{
    public required VectorDrawingKind Kind { get; init; }

    public List<OdgPage> Pages { get; } = [];

    public List<VectorLayer> Layers { get; } = [];

    public Raster<Rgba8>? Thumbnail { get; set; }
}

/// <summary>
/// Reads an OpenDocument drawing (ODF 1.3 Part 3, 10) into pages of resolved shapes: the package, its styles, master pages,
/// layers and every shape kind of the draw namespace, so that drawing needs nothing more from the file. What it cannot read
/// becomes a warning; a page is never left blank in silence.
/// </summary>
internal sealed partial class OdgReader
{
    /// <summary>The most shapes and text elements a drawing may hold.</summary>
    private const int MaxElements = 2_000_000;

    /// <summary>The deepest groups may nest.</summary>
    private const int MaxDepth = 64;

    private readonly OdfPackage _package;
    private readonly OdgStyles _styles;
    private readonly OdgReport _report;
    private readonly EgamiContext _context;
    private readonly Dictionary<string, OdgPicture?> _pictures = new(StringComparer.Ordinal);
    private readonly Dictionary<XElement, OdgPicture?> _inlinePictures = [];
    private long _pictureBytes;
    private readonly long _maxPathPoints;
    private long _pathPoints;
    private readonly long _maxTextCharacters;
    private long _textCharacters;
    private int _elements;
    private int _depth;
    private readonly Dictionary<IReadOnlyList<OdgItem>, FieldText> _masterFields = new(ReferenceEqualityComparer.Instance);

    private OdgReader(OdfPackage package, OdgReport report, EgamiContext context)
    {
        _package = package;
        _report = report;
        _context = context;
        _styles = new OdgStyles(package.Styles, package.Content, package.IsFlat, package.Limit);

        // What shapes and text hold is limited for the drawing as a whole: a few bytes of XML can ask for a great many.
        _maxPathPoints = Math.Clamp(package.Limit / 24, 100_000, 20_000_000);
        _maxTextCharacters = Math.Clamp(package.Limit / 32, 1_000_000, 16_000_000);
    }

    /// <summary>Reads a drawing.</summary>
    /// <exception cref="CorruptDataException">The data is no OpenDocument drawing, or is broken.</exception>
    /// <exception cref="VectorPasswordException">The drawing is encrypted and the password is missing or wrong.</exception>
    /// <exception cref="LimitExceededException">The drawing is past a limit.</exception>
    public static OdgDocument Read(byte[] data, string? password, EgamiContext context, OdgReport report)
    {
        OdfPackage package = OdfPackage.Read(data, context.Limits, password);
        OdgReader reader = new(package, report, context);
        return reader.ReadDocument();
    }

    private OdgDocument ReadDocument()
    {
        VectorDrawingKind kind = _package.IsFlat ? VectorDrawingKind.Fodg
            : _package.MediaType == GraphicsTemplateMediaType ? VectorDrawingKind.Otg : VectorDrawingKind.Odg;
        OdgDocument document = new() { Kind = kind };
        ReadLayers(document);

        if (!_package.IsFlat && !_package.WasEncrypted && _package.GetFile("Thumbnails/thumbnail.png") is { } thumbnail)
        {
            try
            {
                document.Thumbnail = Raster.Load<Rgba8>(thumbnail, _context with { Diagnostics = null });
            }
            catch (EgamiException e)
            {
                _report.Warn("Odg.ThumbnailSkipped", "The thumbnail could not be read: " + e.Message);
            }
        }

        XElement? drawing = _package.Content.Element(OfficeNs + "body")?.Element(OfficeNs + "drawing");
        if (drawing is null)
        {
            throw OdfPackage.Corrupt("the document has no office:drawing body.");
        }

        Dictionary<string, IReadOnlyList<OdgItem>> masters = new(StringComparer.Ordinal);
        int index = 0;
        int count = drawing.Elements(DrawNs + "page").Count();
        foreach (XElement page in drawing.Elements(DrawNs + "page"))
        {
            _report.Page = index++;
            if (document.Pages.Count >= _context.Limits.MaxFrames)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxFrames), _context.Limits.MaxFrames, document.Pages.Count + 1);
            }

            document.Pages.Add(ReadPage(page, masters, count));
        }

        _report.Page = null;
        if (document.Pages.Count == 0)
        {
            throw OdfPackage.Corrupt("the drawing has no pages.");
        }

        return document;
    }

    private void ReadLayers(OdgDocument document)
    {
        if (_styles.LayerSet is not { } set)
        {
            return;
        }

        foreach (XElement layer in set.Elements(DrawNs + "layer"))
        {
            if (layer.Attr(DrawNs, "name") is not { } name)
            {
                continue;
            }

            string display = layer.Attr(DrawNs, "display") ?? "always";
            document.Layers.Add(new VectorLayer(name, display is "always" or "screen", display is "always" or "printer", layer.Attr(DrawNs, "protected") == "true"));
        }
    }

    private OdgPage ReadPage(XElement page, Dictionary<string, IReadOnlyList<OdgItem>> masters, int pages)
    {
        XElement? master = _styles.MasterPage(page.Attr(DrawNs, "master-page-name"));
        XElement? layout = _styles.PageLayout(master?.Attr(StyleNs, "page-layout-name"));
        XElement? layoutProperties = _styles.Child(layout, StyleNs + "page-layout-properties");

        // A4 portrait, LibreOffice Draw's default, when no page layout says otherwise.
        float width = (float)(OdfUnits.Length(layoutProperties?.Attr(FoNs, "page-width")) ?? (21.0 * 72 / 2.54));
        float height = (float)(OdfUnits.Length(layoutProperties?.Attr(FoNs, "page-height")) ?? (29.7 * 72 / 2.54));
        if (!(width >= 0.01f && height >= 0.01f && float.IsFinite(width) && float.IsFinite(height)))
        {
            _report.Warn("Odg.PageSize", "The page layout gives no usable page size; the page is A4.");
            (width, height) = ((float)(21.0 * 72 / 2.54), (float)(29.7 * 72 / 2.54));
        }

        float Margin(string name) => (float)Math.Max(0, OdfUnits.Length(layoutProperties?.Attr(FoNs, name)) ?? 0);

        // The page's own background wins over its master page's.
        IReadOnlyDictionary<XName, string> pageProperties = _styles.Own(OdgStyles.ContentScope, "drawing-page", page.Attr(DrawNs, "style-name"), StyleNs + "drawing-page-properties");
        IReadOnlyDictionary<XName, string> masterProperties = _styles.Own(OdgStyles.MasterScope, "drawing-page", master?.Attr(DrawNs, "style-name"), StyleNs + "drawing-page-properties");
        bool pageFills = pageProperties.Get(DrawNs, "fill") is not null;
        IReadOnlyDictionary<XName, string> background = pageFills ? pageProperties : masterProperties;
        // A page without a background of its own may also turn its master's off.
        bool hidden = !pageFills && pageProperties.Get(PresentationNs, "background-visible") == "false";
        OdgFillLook? fill = hidden ? null : Fill(background, pageFills ? OdgStyles.ContentScope : OdgStyles.MasterScope);
        bool full = (pageProperties.Get(DrawNs, "background-size") ?? masterProperties.Get(DrawNs, "background-size")) != "border";

        IReadOnlyList<OdgItem> masterItems = [];
        bool objects = (pageProperties.Get(PresentationNs, "background-objects-visible") ?? "true") != "false";
        if (master is not null && objects)
        {
            string key = master.Attr(StyleNs, "name") ?? "";
            if (!masters.TryGetValue(key, out IReadOnlyList<OdgItem>? items))
            {
                List<OdgItem> list = [];
                ReadShapes(master, OdgStyles.MasterScope, list);
                masters[key] = items = list;
            }

            masterItems = items;
        }

        OdgPage result = new()
        {
            Name = page.Attr(DrawNs, "name"),
            Size = new Vector2(width, height),
            Margins = (Margin("margin-left"), Margin("margin-top"), Margin("margin-right"), Margin("margin-bottom")),
            Background = fill,
            BackgroundFull = full,
            MasterItems = masterItems,
        };

        ReadShapes(page, OdgStyles.ContentScope, result.Items);
        if (_hasFields)
        {
            OdgPageFields fields = new((_report.Page ?? 0) + 1, pages, result.Name ?? "", layoutProperties?.Attr(StyleNs, "num-format"));
            if (!_masterFields.TryGetValue(result.MasterItems, out FieldText? masterText))
            {
                _masterFields.Add(result.MasterItems, masterText = FieldTextOf(result.MasterItems));
            }

            TakeFieldText(masterText, fields);
            TakeFieldText(FieldTextOf(result.Items), fields);

            // The page's own items take its values now. A master page's are shared by its pages: each is filled when it is
            // read, so that no page keeps a copy of the list.
            if (masterText.Any)
            {
                result.MasterItems = new FilledItems(result.MasterItems, fields);
            }

            for (int i = 0; i < result.Items.Count; i++)
            {
                result.Items[i] = fields.Fill(result.Items[i]);
            }
        }

        foreach (XElement other in page.Elements().Where(e => e.Name.Namespace == OfficeNs && e.Name.LocalName == "forms"))
        {
            if (other.HasElements)
            {
                _report.Warn("Odg.FormsSkipped", "The page's form definitions are not drawn; their controls are left out.");
            }
        }

        return result;
    }

    /// <summary>A master page's items as one page shows them: what holds a field is copied each time it is asked for.</summary>
    private sealed class FilledItems(IReadOnlyList<OdgItem> items, OdgPageFields fields) : IReadOnlyList<OdgItem>
    {
        public int Count => items.Count;

        public OdgItem this[int index] => fields.Fill(items[index]);

        public IEnumerator<OdgItem> GetEnumerator()
        {
            for (int i = 0; i < Count; i++)
            {
                yield return this[i];
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// The text of items' shapes that hold a field, as much as a page shows of it: the characters that are the same on every
    /// page, the runs that show a number, and the runs that show the page's name.
    /// </summary>
    private sealed class FieldText
    {
        public bool Any;
        public long Characters;
        public List<OdgRun> Numbers { get; } = [];
        public long Names;
        public long SavedNames;
    }

    private static FieldText FieldTextOf(IReadOnlyList<OdgItem> items)
    {
        FieldText text = new();
        text.Any = Gather(items, text);
        return text;
    }

    // Adds up what the items' fields need and marks the items that hold one; returns whether any does.
    private static bool Gather(IReadOnlyList<OdgItem> items, FieldText found)
    {
        bool any = false;
        foreach (OdgItem item in items)
        {
            if (item is OdgGroup group)
            {
                group.HasFields = Gather(group.Items, found);
                any |= group.HasFields;
            }
            else if (item is OdgShape { Text: { } text } && text.Paragraphs.Exists(p => p.Runs.Exists(r => r.Field != OdgField.None)))
            {
                item.HasFields = any = true;
                foreach (OdgParagraph paragraph in text.Paragraphs)
                {
                    foreach (OdgRun run in paragraph.Runs)
                    {
                        if (run.Field is OdgField.PageNumber or OdgField.PageCount)
                        {
                            found.Numbers.Add(run);
                        }
                        else if (run.Field == OdgField.PageName)
                        {
                            found.Names++;
                            found.SavedNames += run.Text.Length;
                        }
                        else
                        {
                            found.Characters += run.Text.Length;
                        }
                    }
                }
            }
        }

        return any;
    }

    // What every page shows counts for each, whether it keeps the copy or not.
    private void TakeFieldText(FieldText text, OdgPageFields fields)
    {
        TakeText(text.Characters + (fields.Name.Length > 0 ? text.Names * fields.Name.Length : text.SavedNames));
        foreach (OdgRun run in text.Numbers)
        {
            TakeText(fields.Value(run).Length);
        }
    }

    /// <summary>Counts an element read, against the limit.</summary>
    private void Count()
    {
        if (++_elements > MaxElements)
        {
            throw new LimitExceededException("MaxElements", MaxElements, _elements);
        }
    }

    /// <summary>Counts the points of an outline, a dash or a marker the drawing keeps, against the limit.</summary>
    private void TakePoints(long points)
    {
        if ((_pathPoints += points) > _maxPathPoints)
        {
            throw new LimitExceededException("MaxPathPoints", _maxPathPoints, _pathPoints);
        }
    }

    /// <summary>Counts characters of text the drawing keeps, against the limit.</summary>
    private void TakeText(long characters)
    {
        if ((_textCharacters += characters) > _maxTextCharacters)
        {
            throw new LimitExceededException("MaxTextCharacters", _maxTextCharacters, _textCharacters);
        }
    }

    private OdgPicture? ReadPicture(byte[] bytes, string name)
    {
        OdgPicture? picture = OdgPicture.Read(bytes, name, _context, _report, _context.Limits.MaxTotalBytes - _pictureBytes);
        _pictureBytes += picture?.DecodedBytes ?? 0;
        return picture;
    }

    /// <summary>A picture of the package by its xlink:href, or inline office:binary-data, read once.</summary>
    private OdgPicture? Picture(XElement element)
    {
        if (_styles.Child(element, OfficeNs + "binary-data") is { } binary)
        {
            if (_inlinePictures.TryGetValue(binary, out OdgPicture? inline))
            {
                return inline;
            }

            try
            {
                inline = ReadPicture(Convert.FromBase64String(binary.Value), "inline picture");
            }
            catch (FormatException)
            {
                _report.Warn("Odg.PictureSkipped", "An inline picture's base64 data is broken; it is left out.");
            }

            _inlinePictures[binary] = inline;
            return inline;
        }

        string? href = element.Attr(XLinkNs, "href");
        if (string.IsNullOrEmpty(href))
        {
            return null;
        }

        bool data = href.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
        bool external = !data && (href.Contains("://", StringComparison.Ordinal) || href.StartsWith("../", StringComparison.Ordinal) || href.StartsWith('/') || href.StartsWith("file:", StringComparison.OrdinalIgnoreCase));

        // One file of the package is one picture, however its path is written.
        string key = data || external ? href : OdfPackage.NormalizePath(href);
        if (_pictures.TryGetValue(key, out OdgPicture? cached))
        {
            return cached;
        }

        OdgPicture? picture = null;
        if (data)
        {
            int comma = href.IndexOf(',', StringComparison.Ordinal);
            if (comma > 0 && href.AsSpan(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    picture = ReadPicture(Convert.FromBase64String(href[(comma + 1)..]), "data URI picture");
                }
                catch (FormatException)
                {
                    _report.Warn("Odg.PictureSkipped", "A data URI picture's base64 data is broken; it is left out.");
                }
            }
            else
            {
                _report.Warn("Odg.PictureSkipped", "A data URI picture that is not base64 is left out.");
            }
        }
        else if (external)
        {
            _report.Warn("Odg.ExternalPicture", $"The picture {href} is linked from outside the drawing; linked files are not read, so it is left out.");
        }
        else if (_package.GetFile(href) is { } bytes)
        {
            picture = ReadPicture(bytes, href);
        }
        else
        {
            _report.Warn("Odg.PictureMissing", $"The picture {href} is not in the package; it is left out.");
        }

        _pictures[key] = picture;
        return picture;
    }
}
