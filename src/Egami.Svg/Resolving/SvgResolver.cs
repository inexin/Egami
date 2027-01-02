using System.Numerics;
using System.Runtime.CompilerServices;

using Egami.Css;
using Egami.Drawing;
using Egami.Pixels;
using Egami.Svg.Animation;
using Egami.Svg.Reading;
using Egami.Svg.Styling;
using Egami.Svg.Values;

namespace Egami.Svg.Resolving;

/// <summary>What an element is resolved in: its parent's styles, the viewport lengths resolve against, the context paints.</summary>
internal readonly record struct SvgContext(
    SvgStyle Style,
    CssComputedStyle? Css,
    SvgLengthContext Lengths,
    int Depth,
    SvgContextPaint? ContextPaint,
    bool InClip);

/// <summary>The paints context-fill and context-stroke stand for: those of the shape a marker is on, or of the use element.</summary>
internal sealed record SvgContextPaint(Paint? Fill, Paint? Stroke);

/// <summary>
/// Turns the styled element tree into the render tree (stage A's resolve and simplify steps): units to pixels, percentages
/// against the nearest viewport, <c>use</c> and <c>symbol</c> expanded with depth and cycle checks, paint servers, clip paths,
/// masks and markers linked, shapes as paths. Every element copy counts toward the element limit, so a chain of uses cannot
/// multiply a small file into a huge tree.
/// </summary>
internal sealed partial class SvgResolver
{
    private static readonly HashSet<string> s_neverRendered = new(StringComparer.Ordinal)
    {
        "defs", "symbol", "clipPath", "mask", "marker", "pattern", "linearGradient", "radialGradient", "meshgradient", "filter",
        "style", "script", "title", "desc", "metadata", "font", "font-face", "cursor", "view", "solidcolor", "hatch",
    };

    /// <summary>The elements switch may pick: graphics and containers; unknown elements are passed over, as resvg drops them.</summary>
    /// <summary>The children a switch chooses among.</summary>
    internal static readonly HashSet<string> Switchable = new(StringComparer.Ordinal)
    {
        "g", "a", "svg", "use", "switch", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon", "image", "text", "foreignObject",
    };

    /// <summary>The SVG 1.1 feature strings requiredFeatures may name that Egami supports (resvg's list).</summary>
    private static readonly HashSet<string> s_features = new(StringComparer.Ordinal)
    {
        "http://www.w3.org/TR/SVG11/feature#SVGDOM-static", "http://www.w3.org/TR/SVG11/feature#SVG-static",
        "http://www.w3.org/TR/SVG11/feature#CoreAttribute", "http://www.w3.org/TR/SVG11/feature#Structure",
        "http://www.w3.org/TR/SVG11/feature#BasicStructure", "http://www.w3.org/TR/SVG11/feature#ContainerAttribute",
        "http://www.w3.org/TR/SVG11/feature#ConditionalProcessing", "http://www.w3.org/TR/SVG11/feature#Image",
        "http://www.w3.org/TR/SVG11/feature#Style", "http://www.w3.org/TR/SVG11/feature#Shape", "http://www.w3.org/TR/SVG11/feature#Text",
        "http://www.w3.org/TR/SVG11/feature#BasicText", "http://www.w3.org/TR/SVG11/feature#PaintAttribute",
        "http://www.w3.org/TR/SVG11/feature#BasicPaintAttribute", "http://www.w3.org/TR/SVG11/feature#OpacityAttribute",
        "http://www.w3.org/TR/SVG11/feature#GraphicsAttribute", "http://www.w3.org/TR/SVG11/feature#BasicGraphicsAttribute",
        "http://www.w3.org/TR/SVG11/feature#Marker", "http://www.w3.org/TR/SVG11/feature#Gradient",
        "http://www.w3.org/TR/SVG11/feature#Pattern", "http://www.w3.org/TR/SVG11/feature#Clip",
        "http://www.w3.org/TR/SVG11/feature#BasicClip", "http://www.w3.org/TR/SVG11/feature#Mask",
        "http://www.w3.org/TR/SVG11/feature#Filter", "http://www.w3.org/TR/SVG11/feature#BasicFilter",
        "http://www.w3.org/TR/SVG11/feature#XlinkAttribute",
    };

    private readonly SvgDocument _document;
    private readonly SvgLoadOptions _options;
    private SvgReport _report;
    private readonly SvgStyler _styler;
    private readonly SvgGeometry _geometry;
    private readonly SvgAnimationFrame? _frame;
    private readonly SvgLimits _limits;
    private readonly IReadOnlyList<string> _languages;

    /// <summary>Attr as a delegate, made once, for <see cref="ConditionsHold"/>.</summary>
    private Func<SvgElement, string, string?>? _attribute;
    private readonly Dictionary<SvgElement, (SvgStyle Style, CssComputedStyle Css)> _original = new(IdentityComparer.Instance);
    private readonly Dictionary<SvgElement, (SvgStyle Style, CssComputedStyle Css)> _measured = new(IdentityComparer.Instance);
    private readonly HashSet<SvgElement> _active = new(IdentityComparer.Instance);

    /// <summary>The elements whose filters are being resolved, and whether an feImage named one of them.</summary>
    private readonly HashSet<SvgElement> _filtering = new(IdentityComparer.Instance);
    private bool _filterNamesItsUser;
    private SvgUseCycles? _useCycles;

    /// <summary>Set while a use's copy is only measured: the uses inside it need no measuring of their own.</summary>
    private bool _measuring;

    /// <summary>What this load shares with the SVG images in it.</summary>
    private SvgLoadBudget? _budget;
    private int _depth;
    private int _level;
    private long _elements;

    public SvgResolver(SvgDocument document, SvgReport report, IReadOnlyList<string>? languages = null, SvgAnimationFrame? frame = null)
    {
        _document = document;
        _options = document.Options;
        _report = report;
        _limits = new SvgLimits(_options.EffectiveContext.Limits);
        _languages = languages ?? ["en"];
        Vector2 size = document.Size;
        CssMediaContext media = new() { Width = size.X, Height = size.Y };
        _styler = new SvgStyler(document, report, media, frame, cssAnimations: frame?.CssAnimations == true, frame is null ? null : document.FrameStyleSheets(media));
        _geometry = new SvgGeometry(report) { Frame = frame };
        // Geometry properties CSS sets (x, r, d...) win over the attributes, those its animations set first.
        _geometry.StyleValue = StyleValue;
        _frame = frame;
    }

    /// <summary>Gets what this load shares with the SVG images inside it, made when first needed.</summary>
    private SvgLoadBudget Budget => _budget ??= _options.Budget ?? new SvgLoadBudget(_options.EffectiveContext.Limits);

    /// <summary>Gets how many elements drawing what was resolved visits: copies, markers and SVG images' elements included.</summary>
    public long DrawnElements => _elements + _markersDrawn + _imagesDrawn;

    /// <summary>Gets the styler, whose CSS animation values Freeze reads after a resolve.</summary>
    public SvgStyler Styler => _styler;

    /// <summary>
    /// Gets or sets where the transforms of elements animateMotion moves are kept as they resolve (the whole transform in the
    /// parent's user space, motion included), for Freeze; null (the default) keeps none.
    /// </summary>
    public Dictionary<SvgElement, Matrix3x2>? MotionTransforms { get; set; }

    /// <summary>Sets where the pixels of mixed calc() geometry are kept as it resolves, for Freeze.</summary>
    public Dictionary<(SvgElement Element, string Name), float> GeometryPixels
    {
        set => _geometry.Mixed = value;
    }

    /// <summary>An attribute in no namespace as the render tree is built from it: animated at the frame's time, else as written.</summary>
    private string? Attr(SvgElement element, string name) => _geometry.Attribute(element, name);

    /// <summary>An element's href or xlink:href, animated at the frame's time, else as written.</summary>
    private string? Href(SvgElement element) => _geometry.Href(element);

    /// <summary>Resolves the whole document into its root group, in the root's user units scaled to <see cref="SvgDocument.Size"/>.</summary>
    public SvgGroup Resolve()
    {
        SvgElement root = _document.Root;
        Vector2 size = _document.Size;
        RectF? viewBox = _document.ViewBox;
        if (_frame is not null && _frame.TryGet(root, "viewBox", out string? animatedViewBox))
        {
            // An animated viewBox moves the content inside the document's fixed size.
            viewBox = animatedViewBox is not null && SvgViewBox.TryParse(animatedViewBox, out RectF vb0) && vb0.Width > 0 && vb0.Height > 0 ? vb0 : viewBox;
        }

        (SvgStyle style, CssComputedStyle css) = Style(root, SvgStyle.Initial, null);
        _rootFontSize = style.FontSize;
        if (style.DisplayNone || !Conditions(root))
        {
            return new SvgGroup { ClipRect = new RectF(0, 0, size.X, size.Y) };
        }

        float rootFont = style.FontSize;
        Vector2 viewport = viewBox is RectF vb ? vb.Size : size;
        SvgLengthContext lengths = new(_options.Dpi, style.FontSize, rootFont, viewport.X, viewport.Y, viewport.X, viewport.Y);
        SvgContext context = new(style, css, lengths, 0, _document.OuterPaint, false);
        List<SvgNode> children = Children(root, context);
        RectF rootBox = new(0, 0, size.X, size.Y);
        Matrix3x2 transform = viewBox is RectF box ? Aspect(root).Transform(box, rootBox) : Matrix3x2.Identity;

        // The viewBox maps the content into the root's box; a transform on the root moves that box, about the box's center
        // unless transform-origin says otherwise (the root keeps CSS's initial origin), as resvg does.
        transform *= RootTransform(root, style, rootBox, lengths);
        SvgGroup content = Decorate(new SvgGroup { Children = children, Bounds = Bounds(children) }, root, style, context);
        List<SvgNode> layers = [content];
        if (css.TryGetValue("background-color", out IReadOnlyList<CssComponentValue>? background) &&
            SvgStyleValues.TryColor(background, out CssColor color, out _) && !color.IsCurrentColor && color.A > 0)
        {
            RectF area = viewBox ?? rootBox;
            layers.Insert(0, new SvgPath(Path.Rect(area)) { Fill = Solid(color, 1), Bounds = area });
        }

        SvgGroup mapped = new() { Children = layers, Transform = transform, Bounds = Bounds(layers) };
        return new SvgGroup { Children = [mapped], Bounds = Transformed(mapped), ClipRect = rootBox };
    }

    /// <summary>Resolves one element and what it holds, as if drawn in place, for Draw by id; null when it draws nothing.</summary>
    public SvgNode? ResolveElement(SvgElement element)
    {
        SvgElement? parent = element.Parent;
        (SvgStyle style, CssComputedStyle? css) = parent is null ? (SvgStyle.Initial, null) : OriginalStyle(parent);
        SvgContext context = new(style, css, LengthsAt(element, style), 0, null, false);
        if (element.Name is "symbol" && element.IsSvgOrBare(_document))
        {
            // Drawn alone, a symbol's viewport is its viewBox at scale 1, so Draw can fit the viewBox into its box.
            SvgLength side = new(100, SvgUnit.Percent);
            if (Attr(element, "viewBox") is string vb && SvgViewBox.TryParse(vb, out RectF box) && box.Width > 0 && box.Height > 0)
            {
                return Symbol(element, null, context, new SvgLength(box.Width, SvgUnit.Px), new SvgLength(box.Height, SvgUnit.Px)) is SvgGroup g
                    ? g with { Transform = Matrix3x2.CreateTranslation(box.X, box.Y) * g.Transform }
                    : null;
            }

            return Symbol(element, null, context, side, side);
        }

        return Element(element, context);
    }

    private SvgLengthContext RootLengths()
    {
        Vector2 size = _document.ViewBox?.Size ?? _document.Size;
        return new SvgLengthContext(_options.Dpi, 16, RootFontSize, size.X, size.Y, size.X, size.Y);
    }

    /// <summary>
    /// What an element's lengths measure against where it stands: its parent's font size and the viewport of the nearest
    /// svg or symbol around it.
    /// </summary>
    private SvgLengthContext LengthsAt(SvgElement element, SvgStyle parentStyle)
    {
        List<SvgElement> viewports = [];
        for (SvgElement? a = element.Parent; a is not null && !ReferenceEquals(a, _document.Root); a = a.Parent)
        {
            if (a.Name is "svg" or "symbol" && a.IsSvgOrBare(_document))
            {
                viewports.Add(a);
            }
        }

        SvgLengthContext lengths = RootLengths();
        for (int i = viewports.Count - 1; i >= 0; i--)
        {
            SvgElement viewport = viewports[i];
            Vector2 size = new(lengths.ViewportWidth, lengths.ViewportHeight);
            if (Attr(viewport, "viewBox") is string text && SvgViewBox.TryParse(text, out RectF box) && box.Width > 0 && box.Height > 0)
            {
                size = box.Size;
            }
            else if (viewport.Name == "svg")
            {
                (SvgStyle style, _) = OriginalStyle(viewport);
                SvgLengthContext at = lengths with { FontSize = style.FontSize };
                _geometryStyle = (viewport, style.Css);
                size = new Vector2(
                    _geometry.Read(viewport, "width", out SvgLength w) ? w.ToPixels(at, SvgAxis.X) : size.X,
                    _geometry.Read(viewport, "height", out SvgLength h) ? h.ToPixels(at, SvgAxis.Y) : size.Y);
            }

            lengths = lengths with { ViewportWidth = SvgLimits.Clamp(size.X), ViewportHeight = SvgLimits.Clamp(size.Y) };
        }

        return element.Parent is null ? lengths : lengths with { FontSize = parentStyle.FontSize };
    }

    /// <summary>Resolves the rendered children of an element, in order.</summary>
    private List<SvgNode> Children(SvgElement parent, in SvgContext context)
    {
        List<SvgNode> nodes = [];
        foreach (SvgContent item in parent.Children)
        {
            if (item is SvgElement child && Element(child, context) is SvgNode node)
            {
                nodes.Add(node);
            }
        }

        return nodes;
    }

    /// <summary>Resolves one element in a context, or null when it draws nothing.</summary>
    private SvgNode? Element(SvgElement element, in SvgContext context)
    {
        if (!element.IsSvgOrBare(_document))
        {
            return null;
        }

        CountElements(element, 1);

        if (s_neverRendered.Contains(element.Name))
        {
            return null;
        }

        if (_frame?.IsDiscarded(element) == true)
        {
            return null;
        }

        if (!Conditions(element))
        {
            return null;
        }

        (SvgStyle style, CssComputedStyle css) = Style(element, context.Style, context.Css);
        if (style.DisplayNone)
        {
            return null;
        }

        SvgContext inner = context with
        {
            Style = style,
            Css = css,
            Lengths = context.Lengths with { FontSize = style.FontSize },
        };

        // Nesting and use references add up, and each level recurses here, in the renderer and in the bounds walk.
        if (_level >= SvgLimits.MaxTreeDepth || !RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            _report.Warn("Svg.BadReference", $"Elements and use references nest too deep at <{element.Name}>; the rest is not drawn.", element);
            return null;
        }

        _level++;
        SvgNode? node = Content(element, style, inner);
        _level--;
        return node;
    }

    private void CountElements(SvgElement at, long count)
    {
        if ((_elements += count) > _limits.MaxElements)
        {
            throw new SvgException(at.Line, at.Column, $"The document expands to more than {_limits.MaxElements:N0} elements (use copies count).");
        }
    }

    private SvgNode? Content(SvgElement element, SvgStyle style, in SvgContext inner)
    {
        switch (element.Name)
        {
            case "g":
            case "a":
                return Group(element, style, inner);
            case "switch":
                return Switch(element, style, inner);
            case "svg":
                return NestedSvg(element, style, inner);
            case "use":
                return Use(element, style, inner);
            case "path":
            case "rect":
            case "circle":
            case "ellipse":
            case "line":
            case "polyline":
            case "polygon":
                return Shape(element, style, inner);
            case "image":
                return Image(element, style, inner);
            case "text":
                return Text(element, style, inner);
            case "foreignObject":
                _report.Note("Svg.Unsupported", "foreignObject holds content for an HTML engine; it is skipped.", element);
                return null;
            default:
                return null;
        }
    }

    private SvgGroup? Group(SvgElement element, SvgStyle style, in SvgContext context)
    {
        List<SvgNode> children = Children(element, IntoElement(context, element, style));
        if (children.Count == 0 && style.Filter is null)
        {
            return null;
        }

        RectF bounds = Bounds(children);
        return Decorate(new SvgGroup { Children = children, Bounds = bounds, Transform = ElementTransform(element, style, bounds, context.Lengths) }, element, style, context);
    }

    private SvgGroup? Switch(SvgElement element, SvgStyle style, in SvgContext context)
    {
        foreach (SvgElement child in element.Elements())
        {
            if (!child.IsSvgOrBare(_document) || !Switchable.Contains(child.Name) || !Conditions(child))
            {
                continue;
            }

            SvgNode? node = Element(child, IntoElement(context, element, style));
            if (node is null)
            {
                return null;
            }

            RectF bounds = Transformed(node);
            return Decorate(new SvgGroup { Children = [node], Bounds = bounds, Transform = ElementTransform(element, style, bounds, context.Lengths) }, element, style, context);
        }

        return null;
    }

    /// <summary>A nested svg: a new viewport at x, y of width by height, the viewBox mapped into it, clipped unless overflow is visible.</summary>
    private SvgGroup? NestedSvg(SvgElement element, SvgStyle style, in SvgContext context) =>
        Viewport(element, element, style, context, null, null, isSymbol: false);

    private SvgGroup? Viewport(SvgElement element, SvgElement content, SvgStyle style, in SvgContext context, SvgLength? useWidth, SvgLength? useHeight, bool isSymbol)
    {
        SvgLengthContext lengths = context.Lengths;
        _geometryStyle = (content, style.Css);
        float x = isSymbol ? 0 : _geometry.Length(element, "x", lengths, SvgAxis.X, 0);
        float y = isSymbol ? 0 : _geometry.Length(element, "y", lengths, SvgAxis.Y, 0);
        SvgLength full = new(100, SvgUnit.Percent);
        SvgLength wl = useWidth ?? (_geometry.Read(content, "width", out SvgLength w) ? w : full);
        SvgLength hl = useHeight ?? (_geometry.Read(content, "height", out SvgLength h) ? h : full);
        float width = wl.ToPixels(lengths, SvgAxis.X);
        float height = hl.ToPixels(lengths, SvgAxis.Y);
        if (useWidth is null)
        {
            _geometry.Note(content, "width", wl, width);
        }

        if (useHeight is null)
        {
            _geometry.Note(content, "height", hl, height);
        }

        // A viewport that is not finite, or too large to multiply, draws nothing.
        if (!(width > 0 && height > 0) || !SvgLimits.IsSane(new RectF(x, y, width, height)))
        {
            return null;
        }

        RectF viewport = new(0, 0, width, height);
        Matrix3x2 viewBoxTransform = Matrix3x2.Identity;
        Vector2 inner = new(width, height);
        if (Attr(content, "viewBox") is string vbText)
        {
            if (SvgViewBox.TryParse(vbText, out RectF viewBox))
            {
                if (viewBox.Width <= 0 || viewBox.Height <= 0)
                {
                    return null;
                }

                viewBoxTransform = Aspect(content).Transform(viewBox, viewport);
                inner = viewBox.Size;
            }
            else
            {
                _report.Warn("Svg.BadAttribute", $"The {content.Name}'s viewBox \"{SvgGeometry.Clip(vbText)}\" cannot be read; it is ignored.", content);
            }
        }

        SvgContext children = context with { Lengths = lengths with { ViewportWidth = inner.X, ViewportHeight = inner.Y } };
        if (Movable(children))
        {
            Matrix3x2 outer = Matrix3x2.CreateTranslation(x, y) * (isSymbol ? Matrix3x2.Identity : ElementTransform(element, style, RectF.Empty, context.Lengths));
            children = Into(Into(children, outer), viewBoxTransform);
        }
        List<SvgNode> nodes = Children(content, children);
        if (nodes.Count == 0)
        {
            return null;
        }

        SvgGroup scaled = new() { Children = nodes, Transform = viewBoxTransform, Bounds = Bounds(nodes) };
        RectF bounds = Transformed(scaled);
        Matrix3x2 transform = Matrix3x2.CreateTranslation(x, y) * (isSymbol ? Matrix3x2.Identity : ElementTransform(element, style, bounds, context.Lengths));
        SvgGroup group = new()
        {
            Children = [scaled],
            Transform = transform,
            Bounds = bounds,
            ClipRect = style.OverflowVisible ? null : viewport,
        };
        return Decorate(group, element, style, context);
    }

    /// <summary>A use: the referenced element copied in place, inheriting from the use, moved by x and y.</summary>
    private SvgGroup? Use(SvgElement element, SvgStyle style, in SvgContext context)
    {
        SvgElement? target = Reference(element, "use");
        if (target is null)
        {
            return null;
        }

        if (!Enter(target, element, isUse: true))
        {
            return null;
        }

        try
        {
            _geometryStyle = (element, style.Css);
            float x = _geometry.Length(element, "x", context.Lengths, SvgAxis.X, 0);
            float y = _geometry.Length(element, "y", context.Lengths, SvgAxis.Y, 0);
            SvgLength? width = _geometry.Read(element, "width", out SvgLength w) ? w : null;
            SvgLength? height = _geometry.Read(element, "height", out SvgLength h) ? h : null;
            // The use's size, for a frozen copy's attributes, which the viewport it makes reads under another element's name.
            if (width is SvgLength wide)
            {
                _geometry.Note(element, "width", wide, wide.ToPixels(context.Lengths, SvgAxis.X));
            }

            if (height is SvgLength high)
            {
                _geometry.Note(element, "height", high, high.ToPixels(context.Lengths, SvgAxis.Y));
            }

            SvgContext inner = context with { Depth = context.Depth + 1, ContextPaint = ContextPaints(style, context, null, Matrix3x2.Identity) };
            SvgNode? node;
            if (!_measuring && (style.Fill.Kind == SvgPaintKind.Server || style.Stroke.Kind == SvgPaintKind.Server))
            {
                // context-fill and context-stroke take the use's gradient or pattern over the use's bounding box, which is known
                // only once the copy is resolved: a first, silent pass measures it.
                long elements = _elements, markers = _markersDrawn, images = _imagesDrawn, characters = _copiedCharacters;
                SvgReport report = _report;
                _report = new SvgReport(strict: false);
                _measuring = true;
                try
                {
                    node = UseContent(target, style, inner, context, width, height);
                }
                finally
                {
                    _report = report;
                    (_elements, _markersDrawn, _imagesDrawn, _copiedCharacters) = (elements, markers, images, characters);
                    _measuring = false;
                }

                if (node is not null)
                {
                    RectF measured = Transformed(node).Offset(new Vector2(x, y));
                    inner = inner with { ContextPaint = ContextPaints(style, context, measured, Matrix3x2.CreateTranslation(-x, -y)) };
                }
            }

            node = UseContent(target, style, inner, context, width, height);

            // In a clip path the used shape's own clip-path applies too.
            if (node is not null && context.InClip)
            {
                node = ClipChildClip(target, node, context) is { Opacity: > 0 } clipped ? clipped : null;
            }

            if (node is null)
            {
                return null;
            }

            RectF bounds = Transformed(node);
            Matrix3x2 transform = Matrix3x2.CreateTranslation(x, y) * ElementTransform(element, style, bounds, context.Lengths);
            return Decorate(new SvgGroup { Children = [node], Transform = transform, Bounds = bounds }, element, style, context);
        }
        finally
        {
            Leave(target, isUse: true);
        }
    }

    private SvgNode? UseContent(SvgElement target, SvgStyle style, in SvgContext inner, in SvgContext context, SvgLength? width, SvgLength? height)
    {
        if (target.Name == "symbol" && target.IsSvgOrBare(_document))
        {
            return Symbol(target, null, inner, width, height);
        }

        if (target.Name == "svg" && target.IsSvgOrBare(_document))
        {
            (SvgStyle ts, CssComputedStyle tc) = Style(target, style, context.Css);
            return ts.DisplayNone ? null : Viewport(target, target, ts, inner with { Style = ts, Css = tc }, width, height, isSymbol: false);
        }

        return Element(target, inner);
    }

    /// <summary>A symbol instance: a viewport sized by the use (or the symbol's own width and height, or 100%).</summary>
    private SvgGroup? Symbol(SvgElement symbol, SvgElement? use, in SvgContext context, SvgLength? width, SvgLength? height)
    {
        (SvgStyle style, CssComputedStyle css) = Style(symbol, context.Style, context.Css);
        if (style.DisplayNone)
        {
            return null;
        }

        return Viewport(symbol, symbol, style, context with { Style = style, Css = css }, width, height, isSymbol: true);
    }

    /// <summary>
    /// The element with an id, as references find it: null when there is none, or when a discard has removed it (or an ancestor)
    /// by the frame's time, as it has then left the document.
    /// </summary>
    private SvgElement? FindById(string id)
    {
        SvgElement? element = _document.FindById(id);
        return element is not null && _frame?.IsDiscarded(element) == true ? null : element;
    }

    /// <summary>The element a reference attribute (href) names, reported when missing.</summary>
    private SvgElement? Reference(SvgElement element, string what)
    {
        string? href = Href(element);
        if (href is null)
        {
            return null;
        }

        string? id = SvgStyleValues.LocalId(href);
        SvgElement? target = id is null ? null : FindById(id);
        if (target is null)
        {
            _report.Warn("Svg.BadReference", $"The {what}'s href \"{SvgGeometry.Clip(href)}\" names no element in this document; it draws nothing.", element);
        }

        return target;
    }

    /// <summary>
    /// Marks a marker, pattern, clip path or mask as being expanded; false (reported) when it already is (a reference cycle) or
    /// references nest too deep. A use is checked statically instead (<see cref="UseCycles"/>), so one element may be used again
    /// inside a marker of its own copy, as resvg allows.
    /// </summary>
    private bool Enter(SvgElement target, SvgElement from, bool isUse = false)
    {
        if (_depth >= SvgLimits.MaxReferenceDepth)
        {
            _report.Warn("Svg.BadReference", $"References nest more than {SvgLimits.MaxReferenceDepth} deep at <{from.Name}>; the rest is not drawn.", from);
            return false;
        }

        if (isUse)
        {
            if (UseCycles(target, from))
            {
                _report.Warn("Svg.BadReference", $"The <{from.Name}> refers to an element that holds it, or uses lead back to it; the reference is not drawn.", from);
                return false;
            }
        }
        else if (!_active.Add(target))
        {
            _report.Warn("Svg.BadReference", $"The <{from.Name}> is part of a reference cycle; it is not drawn.", from);
            return false;
        }

        _depth++;
        return true;
    }

    private void Leave(SvgElement target, bool isUse = false)
    {
        _depth--;
        if (!isUse)
        {
            _active.Remove(target);
        }
    }

    /// <summary>
    /// Whether using <paramref name="target"/> from <paramref name="use"/> loops: the target holds the use, or a use inside the
    /// target leads, through other uses, back to the target or one of its ancestors (<see cref="SvgUseCycles"/>).
    /// </summary>
    private bool UseCycles(SvgElement target, SvgElement use)
    {
        for (SvgElement? e = use; e is not null; e = e.Parent)
        {
            if (ReferenceEquals(e, target))
            {
                return true;
            }
        }

        _useCycles ??= new SvgUseCycles(UseTarget);
        return _useCycles.Contains(target);
    }

    /// <summary>The element a use names, or null for any other element.</summary>
    private SvgElement? UseTarget(SvgElement element) =>
        element.Name == "use" && element.IsSvgOrBare(_document) && Href(element) is string href && SvgStyleValues.LocalId(href) is string id ? FindById(id) : null;

    /// <summary>An element's computed styles where its parent's are given.</summary>
    private (SvgStyle Style, CssComputedStyle Css) Style(SvgElement element, SvgStyle parent, CssComputedStyle? parentCss)
    {
        CssComputedStyle css = _styler.Computed(element, parentCss);
        float rem = ReferenceEquals(element, _document.Root) ? float.NaN : RootFontSize;
        return (SvgStyle.Compute(css, parent, rem, _options.Dpi, element, _report), css);
    }

    private float _rootFontSize = float.NaN;

    /// <summary>The root element's font size, which rem refers to.</summary>
    private float RootFontSize => float.IsNaN(_rootFontSize) ? _rootFontSize = OriginalStyle(_document.Root).Style.FontSize : _rootFontSize;

    /// <summary>An element's styles inheriting along its own ancestors, as paint servers, clip paths, masks and markers use them.</summary>
    private (SvgStyle Style, CssComputedStyle Css) OriginalStyle(SvgElement element)
    {
        // Styles computed by a silent measuring pass are kept apart, so that the pass that draws computes and reports them.
        if (_original.TryGetValue(element, out (SvgStyle, CssComputedStyle) cached) || (_measuring && _measured.TryGetValue(element, out cached)))
        {
            return cached;
        }

        (SvgStyle style, CssComputedStyle? css) parent = element.Parent is SvgElement p ? OriginalStyle(p) : (SvgStyle.Initial, null);
        (SvgStyle, CssComputedStyle) result = Style(element, parent.style, parent.css);
        (_measuring ? _measured : _original)[element] = result;
        return result;
    }

    /// <summary>The conditional processing attributes (SVG 2 section 5.8): requiredExtensions, systemLanguage, requiredFeatures.</summary>
    private bool Conditions(SvgElement element) => ConditionsHold(element, _languages, _attribute ??= Attr);

    /// <summary>Gets a value indicating whether an element's conditional processing attributes hold for the reader's languages.</summary>
    internal static bool ConditionsHold(SvgElement element, IReadOnlyList<string> languages, Func<SvgElement, string, string?> attribute)
    {
        // Egami supports no extensions, so any requiredExtensions, even an empty one, fails, as in browsers.
        if (attribute(element, "requiredExtensions") is not null)
        {
            return false;
        }

        if (attribute(element, "requiredFeatures") is string features)
        {
            foreach (string feature in features.Split(' '))
            {
                if (!s_features.Contains(feature))
                {
                    return false;
                }
            }
        }

        if (attribute(element, "systemLanguage") is string listed)
        {
            bool any = false;
            foreach (string language in listed.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (string wanted in languages)
                {
                    if (LanguageMatches(language, wanted))
                    {
                        any = true;
                    }
                }
            }

            if (!any)
            {
                return false;
            }
        }

        return true;
    }

    private static bool LanguageMatches(string tag, string wanted) =>
        tag.Equals(wanted, StringComparison.OrdinalIgnoreCase) ||
        (wanted.Length > tag.Length && wanted.StartsWith(tag, StringComparison.OrdinalIgnoreCase) && wanted[tag.Length] == '-') ||
        (tag.Length > wanted.Length && tag.StartsWith(wanted, StringComparison.OrdinalIgnoreCase) && tag[wanted.Length] == '-');

    private SvgAspectRatio Aspect(SvgElement element)
    {
        if (Attr(element, "preserveAspectRatio") is string text)
        {
            if (SvgAspectRatio.TryParse(text, out SvgAspectRatio aspect))
            {
                return aspect;
            }

            _report.Warn("Svg.BadAttribute", $"The {element.Name}'s preserveAspectRatio \"{SvgGeometry.Clip(text)}\" cannot be read; xMidYMid meet is used.", element);
        }

        return SvgAspectRatio.Default;
    }

    private Matrix3x2 RootTransform(SvgElement root, SvgStyle style, RectF box, in SvgLengthContext lengths)
    {
        SvgLengthContext own = lengths with { FontSize = style.FontSize };
        Matrix3x2 transform = OwnTransform(root, style, "transform", box, own);
        if (transform.IsIdentity && style.Rare is not { HasMotion: true })
        {
            return transform;
        }

        Vector2 origin = box.Center;
        if (style.TransformOrigin is IReadOnlyList<CssComponentValue> o && SvgCssTransforms.TryOrigin(o, box, own, out Vector2 set))
        {
            origin = set;
        }

        if (style.Rare is { HasMotion: true } motion)
        {
            transform *= SvgCssTransforms.Individual(motion, box, origin, own);
        }

        return Matrix3x2.CreateTranslation(-origin) * transform * Matrix3x2.CreateTranslation(origin);
    }

    /// <summary>
    /// The CSS transform property when a style sheet or style attribute sets it, <c>none</c> included, else the attribute.
    /// </summary>
    private Matrix3x2 OwnTransform(SvgElement element, SvgStyle style, string attribute, RectF box, in SvgLengthContext lengths)
    {
        if (style.Css?.IsSetOnElement("transform") == true)
        {
            if (style.Transform is not IReadOnlyList<CssComponentValue> css)
            {
                return Matrix3x2.Identity;
            }

            if (SvgCssTransforms.TryResolve(css, box, lengths, out Matrix3x2 m))
            {
                return m;
            }
        }

        if (Attr(element, attribute) is not string text)
        {
            return Matrix3x2.Identity;
        }

        if (SvgTransforms.TryParse(text, out Matrix3x2 transform))
        {
            return transform;
        }

        _report.Warn("Svg.BadAttribute", $"The {element.Name}'s {attribute} \"{SvgGeometry.Clip(text)}\" cannot be read; it is ignored.", element);
        return Matrix3x2.Identity;
    }

    /// <summary>
    /// The element's transform: the CSS transform property when a style sheet sets it, else the transform attribute, turned
    /// about transform-origin in the box transform-box picks (the nearest viewport by default, as SVG 2's UA sheet says).
    /// </summary>
    private Matrix3x2 ElementTransform(SvgElement element, SvgStyle style, RectF bounds, in SvgLengthContext lengths)
    {
        RectF box = style.TransformBox is "fill-box" or "content-box" or "stroke-box" or "border-box" ? bounds : new RectF(0, 0, lengths.ViewportWidth, lengths.ViewportHeight);
        string attribute = element.Name is "linearGradient" or "radialGradient" ? "gradientTransform" : element.Name == "pattern" ? "patternTransform" : "transform";
        Matrix3x2 transform = OwnTransform(element, style, attribute, box, lengths with { FontSize = style.FontSize });

        Vector2 o = Vector2.Zero;
        bool hasOrigin = (style.Rare is { HasMotion: true } || !transform.IsIdentity)
            && style.TransformOrigin is IReadOnlyList<CssComponentValue> origin && SvgCssTransforms.TryOrigin(origin, box, lengths with { FontSize = style.FontSize }, out o);

        // CSS Transforms 2: translate, rotate, scale and the motion path's offset come before transform, in that order from
        // the outside in, all about the transform origin.
        if (style.Rare is { HasMotion: true } motionStyle)
        {
            // Lengths in em and viewport units resolve against the element's font size and the viewport it is drawn in.
            Matrix3x2 individual = SvgCssTransforms.Individual(motionStyle, box, o, lengths with { FontSize = style.FontSize });
            transform *= individual;
        }

        if (!transform.IsIdentity && hasOrigin && o != Vector2.Zero)
        {
            transform = Matrix3x2.CreateTranslation(-o) * transform * Matrix3x2.CreateTranslation(o);
        }

        // animateMotion's supplemental transform comes after the element's own, in its parent's user space.
        if (_frame is not null && _frame.TryGetMotion(element, out Matrix3x2 motion))
        {
            transform *= motion;
            if (MotionTransforms is not null)
            {
                MotionTransforms[element] = transform;
            }
        }

        return transform;
    }

    /// <summary>Adds what every rendered element may carry: id, classes, opacity, blending, isolation, clip path, mask and filter.</summary>
    private TNode Decorate<TNode>(TNode node, SvgElement element, SvgStyle style, in SvgContext context)
        where TNode : SvgNode
    {
        RectF bounds = node.Bounds;
        bool hidden = false;
        SvgClip? clip = style.ClipPath is string clipUrl && !context.InClip ? ClipPath(element, clipUrl, bounds, context, ref hidden) : null;
        SvgMask? mask = style.Mask is string maskUrl && !context.InClip ? Mask(element, maskUrl, bounds, context, ref hidden) : null;
        SvgFilter? filter = style.Filter is IReadOnlyList<CssComponentValue> filterValue && !context.InClip ? Filter(element, node, filterValue, style, bounds, context, ref hidden) : null;
        if (hidden)
        {
            return node with { Opacity = 0 };
        }

        string? classes = Attr(element, "class");
        return node with
        {
            Element = element,
            Id = element.Id,
            Classes = classes is null ? [] : classes.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries),
            Opacity = context.InClip ? 1 : style.Opacity,
            BlendMode = context.InClip ? Operations.BlendMode.SourceOver : style.BlendMode,
            Isolated = !context.InClip && style.Isolate,
            Clip = clip,
            Mask = mask,
            Filter = filter,
        };
    }

    /// <summary>The union of nodes' bounds in their parent's coordinates.</summary>
    internal static RectF Bounds(IReadOnlyList<SvgNode> nodes)
    {
        RectF bounds = RectF.Empty;
        bool any = false;
        foreach (SvgNode node in nodes)
        {
            RectF b = Transformed(node);
            if ((b.Width <= 0 && b.Height <= 0 && b.X == 0 && b.Y == 0) || !SvgLimits.IsSane(b))
            {
                continue;
            }

            bounds = any ? bounds.Union(b) : b;
            any = true;
        }

        return bounds;
    }

    /// <summary>A node's bounds in its parent's coordinates.</summary>
    internal static RectF Transformed(SvgNode node) => Mapped(node.Bounds, node.Transform);

    /// <summary>The rectangle around a rectangle's corners after a transform.</summary>
    private static RectF Mapped(RectF b, Matrix3x2 transform)
    {
        if (transform.IsIdentity)
        {
            return b;
        }

        Span<Vector2> corners =
        [
            Vector2.Transform(new Vector2(b.Left, b.Top), transform),
            Vector2.Transform(new Vector2(b.Right, b.Top), transform),
            Vector2.Transform(new Vector2(b.Left, b.Bottom), transform),
            Vector2.Transform(new Vector2(b.Right, b.Bottom), transform),
        ];
        return RectF.FromPoints(corners);
    }

    /// <summary>A path under a transform, or null when that takes its points out of range.</summary>
    private static Path? Placed(Path path, Matrix3x2 transform)
    {
        if (transform.IsIdentity)
        {
            return path;
        }

        return SvgLimits.HasFiniteElements(transform) && SvgLimits.IsSane(Mapped(path.Bounds, transform)) ? path.Transform(transform) : null;
    }

    /// <summary>
    /// The context for content in a coordinate system <paramref name="transform"/> maps into the current one: context-fill and
    /// context-stroke gradients and patterns, defined in the context element's space, are moved into the new one.
    /// </summary>
    private static SvgContext Into(in SvgContext context, Matrix3x2 transform)
    {
        if (!Movable(context) || transform.IsIdentity || !Matrix3x2.Invert(transform, out Matrix3x2 inverse))
        {
            return context;
        }

        SvgContextPaint paints = context.ContextPaint!;

        return context with { ContextPaint = new SvgContextPaint(InSpace(paints.Fill, inverse), InSpace(paints.Stroke, inverse)) };
    }

    /// <summary>Whether the context holds a gradient or pattern context paint that coordinate changes move.</summary>
    private static bool Movable(in SvgContext context) =>
        context.ContextPaint is SvgContextPaint p && (p.Fill is not (null or SolidPaint) || p.Stroke is not (null or SolidPaint));

    /// <summary>The context for an element's children, its transform applied to context paints when there are any to move.</summary>
    private SvgContext IntoElement(in SvgContext context, SvgElement element, SvgStyle style) =>
        Movable(context) ? Into(context, ElementTransform(element, style, RectF.Empty, context.Lengths)) : context;

    /// <summary>A computed color with an opacity as a solid paint.</summary>
    internal static SolidPaint Solid(CssColor color, float opacity) => new(new RgbaF32(color.R, color.G, color.B, color.A * opacity));

    /// <summary>The element whose computed style <see cref="GeometryFromStyle"/> reads, set while its shape is built.</summary>
    private (SvgElement? Element, CssComputedStyle? Css) _geometryStyle;

    private string? StyleValue(SvgElement element, string name) =>
        (_styler.Animates ? _styler.AnimatedValue(element, name) : null) ?? GeometryFromStyle(element, name);

    /// <summary>A geometry property set on the element by a style sheet or style attribute (presentation attributes are read as attributes).</summary>
    private string? GeometryFromStyle(SvgElement element, string name)
    {
        if (!ReferenceEquals(element, _geometryStyle.Element) || _geometryStyle.Css is not CssComputedStyle css || !css.IsSetOnElement(name) ||
            !SvgProperties.Geometry.TryGetValue(name, out string[]? elements) || Array.IndexOf(elements, element.Name) < 0)
        {
            return null;
        }

        return css.GetValueText(name);
    }
}
