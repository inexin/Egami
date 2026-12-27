using System.Numerics;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.VectorFormats.Odf;

using static Egami.VectorFormats.Odf.OdfNames;

namespace Egami.VectorFormats.Odg;

/// <summary>The shapes of a page (ODF 1.3 Part 3, 10.3 to 10.9).</summary>
internal sealed partial class OdgReader
{
    /// <summary>Reads the shapes of a page, master page or group into <paramref name="items"/>, in z-order.</summary>
    private void ReadShapes(XElement container, int scope, List<OdgItem> items)
    {
        foreach (XElement child in Ordered(container.Elements()))
        {
            if (Item(child, scope) is { } item)
            {
                items.Add(item);
            }
        }
    }

    /// <summary>Drawing elements in z-order: by draw:z-index where shapes give one, otherwise as they come.</summary>
    private static IEnumerable<XElement> Ordered(IEnumerable<XElement> elements)
    {
        List<XElement> list = [.. elements];
        if (!list.Exists(e => e.Attribute(DrawNs + "z-index") is not null))
        {
            return list;
        }

        return list.Select((e, i) => (Element: e, Index: i, Z: OdfUnits.Int(e.Attr(DrawNs, "z-index")) ?? int.MaxValue))
            .OrderBy(x => x.Z).ThenBy(x => x.Index).Select(x => x.Element);
    }

    /// <summary>One drawing element as an item, or null when it draws nothing.</summary>
    private OdgItem? Item(XElement element, int scope)
    {
        Count();
        if (_depth >= MaxDepth)
        {
            _report.Warn("Odg.TooDeep", $"Groups nest deeper than {MaxDepth}; the shapes below are left out.");
            return null;
        }

        string display = element.Attr(DrawNs, "display") ?? "always";
        if (display is "none" or "printer")
        {
            return null;
        }

        if (element.Attr(PresentationNs, "placeholder") == "true")
        {
            // An empty placeholder is a prompt on screen, never drawn in output.
            return null;
        }

        _depth++;
        try
        {
            OdgItem? item = element.Name.Namespace == Dr3dNs ? Scene3d(element)
                : element.Name.Namespace != DrawNs ? Unknown(element)
                : element.Name.LocalName switch
                {
                    "rect" => Rect(element, scope),
                    "circle" or "ellipse" => Ellipse(element, scope),
                    "line" => Line(element, scope),
                    "polyline" or "polygon" => Polygon(element, scope),
                    "regular-polygon" => RegularPolygon(element, scope),
                    "path" => PathShape(element, scope),
                    "custom-shape" => CustomShape(element, scope),
                    "connector" => Connector(element, scope),
                    "measure" => Measure(element, scope),
                    "caption" => Caption(element, scope),
                    "frame" => Frame(element, scope),
                    "g" => Group(element, scope),
                    "a" => Link(element, scope),
                    "control" => Skip("Odg.ControlSkipped", "Form controls are not drawn; they are left out."),
                    "page-thumbnail" => Skip("Odg.ThumbnailShapeSkipped", "Page thumbnails (handout and notes views) are left out."),
                    "layer-set" => null,
                    _ => Unknown(element),
                };
            if (item is not null)
            {
                item.Layer ??= element.Attr(DrawNs, "layer");
            }

            return item;
        }
        finally
        {
            _depth--;
        }
    }

    private OdgItem? Skip(string id, string message)
    {
        _report.Warn(id, message);
        return null;
    }

    private OdgItem? Unknown(XElement element)
    {
        if (element.Name.Namespace == SvgNs || element.Name.Namespace == OfficeNs || element.Name.LocalName is "glue-point" or "event-listeners" or "image-map")
        {
            return null;
        }

        string prefix = element.Name.Namespace == DrawNs ? "draw" : element.Name.Namespace.NamespaceName;
        _report.Warn("Odg.ShapeSkipped", $"Shapes of the kind {prefix}:{element.Name.LocalName} are not drawn; they are left out.");
        return null;
    }

    private OdgItem? Scene3d(XElement element)
    {
        if (element.Name.LocalName == "scene")
        {
            _report.Warn("Odg.Scene3dSkipped", "3D scenes are not drawn (a drawing stores no picture of them); they are left out.");
        }

        return null;
    }

    /// <summary>A shape's style: draw:style-name (graphic) or presentation:style-name (presentation).</summary>
    private static (string Family, string? Name) StyleOf(XElement element) =>
        element.Attr(PresentationNs, "style-name") is { } presentation ? ("presentation", presentation) : ("graphic", element.Attr(DrawNs, "style-name"));

    private IReadOnlyDictionary<XName, string> Graphic(XElement element, int scope)
    {
        (string family, string? name) = StyleOf(element);
        return _styles.Properties(scope, family, name, StyleNs + "graphic-properties");
    }

    /// <summary>
    /// Where a shape's box goes: svg:x, svg:y, svg:width and svg:height, and draw:transform after them. Returns the transform
    /// from the box (from (0, 0)) to the page, and the box's size.
    /// </summary>
    private static (Matrix3x2 Transform, float Width, float Height) Place(XElement element)
    {
        float x = (float)(OdfUnits.Length(element.Attr(SvgNs, "x")) ?? 0), y = (float)(OdfUnits.Length(element.Attr(SvgNs, "y")) ?? 0);
        float width = (float)Math.Max(0, OdfUnits.Length(element.Attr(SvgNs, "width")) ?? OdfUnits.Length(element.Attr(FoNs, "min-width")) ?? 0);
        float height = (float)Math.Max(0, OdfUnits.Length(element.Attr(SvgNs, "height")) ?? OdfUnits.Length(element.Attr(FoNs, "min-height")) ?? 0);
        Matrix3x2 transform = Matrix3x2.CreateTranslation(x, y);
        if (element.Attr(DrawNs, "transform") is { } text && OdgTransform.Parse(text) is { } matrix)
        {
            transform *= matrix;
        }

        if (!float.IsFinite(width) || !float.IsFinite(height) || !float.IsFinite(transform.M31) || !float.IsFinite(transform.M32))
        {
            return (Matrix3x2.Identity, 0, 0);
        }

        return (transform, width, height);
    }

    /// <summary>A shape with its look (fill, stroke, shadow, glow) from its style, its box, outline and text.</summary>
    private OdgShape NewShape(XElement element, int scope, Matrix3x2 transform, float width, float height, bool open)
    {
        IReadOnlyDictionary<XName, string> graphic = Graphic(element, scope);
        OdgShape shape = new()
        {
            Transform = transform,
            Box = new RectF(0, 0, width, height),
            Open = open,
            Fill = open ? null : Fill(graphic, scope),
            Stroke = Stroke(graphic),
            Shadow = Shadow(graphic),
            Glow = Glow(graphic),
        };

        return shape;
    }

    private OdgShape Rect(XElement element, int scope)
    {
        (Matrix3x2 transform, float w, float h) = Place(element);
        OdgShape shape = NewShape(element, scope, transform, w, h, open: false);
        float rx = (float)(OdfUnits.Length(element.Attr(DrawNs, "corner-radius")) ?? OdfUnits.Length(element.Attr(SvgNs, "rx")) ?? 0);
        float ry = (float)(OdfUnits.Length(element.Attr(SvgNs, "ry")) ?? rx);
        RectF box = shape.Box;
        Path path = rx > 0 || ry > 0
            ? Path.RoundRect(new RoundRect(box, Math.Clamp(rx, 0, w / 2), Math.Clamp(ry, 0, h / 2)))
            : Path.Rect(box);
        shape.Outlines.Add(new OdgOutline(path, true, true));
        shape.Text = Text(element, scope, box);
        return shape;
    }

    private OdgShape Ellipse(XElement element, int scope)
    {
        (Matrix3x2 transform, float w, float h) = Place(element);
        if (element.Name.LocalName == "circle" && element.Attribute(SvgNs + "width") is null && OdfUnits.Length(element.Attr(SvgNs, "r")) is { } r)
        {
            // A circle by centre and radius (svg:cx, svg:cy, svg:r).
            float cx = (float)(OdfUnits.Length(element.Attr(SvgNs, "cx")) ?? 0), cy = (float)(OdfUnits.Length(element.Attr(SvgNs, "cy")) ?? 0);
            transform = Matrix3x2.CreateTranslation(cx - (float)r, cy - (float)r);
            w = h = (float)(2 * r);
        }

        string kind = element.Attr(DrawNs, "kind") ?? "full";
        OdgShape shape = NewShape(element, scope, transform, w, h, open: kind == "arc");
        RectF box = shape.Box;
        if (kind == "full")
        {
            shape.Outlines.Add(new OdgOutline(Path.Oval(box), true, true));
        }
        else
        {
            // ODF's angles turn counter-clockwise from 3 o'clock, as the page shows them; Egami's turn clockwise.
            double start = OdfUnits.Degrees(element.Attr(DrawNs, "start-angle"), tenths: false) ?? 0;
            double end = OdfUnits.Degrees(element.Attr(DrawNs, "end-angle"), tenths: false) ?? 360;
            double sweep = ((end - start) % 360 + 360) % 360;
            if (sweep == 0)
            {
                sweep = 360;
            }

            // The angles are of the circle the ellipse is squashed from, as LibreOffice draws them.
            float from = (float)-start, by = (float)-sweep;
            Path arc = Path.Arc(box, from, by);
            Path path = kind switch
            {
                "section" => Path.Pie(box, from, by),
                "cut" => new PathBuilder().AddPath(arc).Close().ToPath(),
                _ => arc,
            };
            shape.Outlines.Add(new OdgOutline(path, kind != "arc", true));
        }

        // The text of an ellipse goes in the rectangle inside it.
        float inset = (float)((1 - (1 / Math.Sqrt(2))) / 2);
        shape.Text = Text(element, scope, new RectF(w * inset, h * inset, w * (1 - (2 * inset)), h * (1 - (2 * inset))));
        return shape;
    }

    private OdgShape? Line(XElement element, int scope)
    {
        Vector2 a = new((float)(OdfUnits.Length(element.Attr(SvgNs, "x1")) ?? 0), (float)(OdfUnits.Length(element.Attr(SvgNs, "y1")) ?? 0));
        Vector2 b = new((float)(OdfUnits.Length(element.Attr(SvgNs, "x2")) ?? 0), (float)(OdfUnits.Length(element.Attr(SvgNs, "y2")) ?? 0));
        Matrix3x2 transform = element.Attr(DrawNs, "transform") is { } text && OdgTransform.Parse(text) is { } matrix ? matrix : Matrix3x2.Identity;
        return LineShape(element, scope, a, b, transform);
    }

    /// <summary>A straight line between two points, its box their bounds; its text centred on it.</summary>
    private OdgShape LineShape(XElement element, int scope, Vector2 a, Vector2 b, Matrix3x2 transform)
    {
        Vector2 min = Vector2.Min(a, b), max = Vector2.Max(a, b);
        OdgShape shape = NewShape(element, scope, Matrix3x2.CreateTranslation(min) * transform, max.X - min.X, max.Y - min.Y, open: true);
        shape.Outlines.Add(new OdgOutline(Path.Line(a - min, b - min), false, true));
        shape.Text = Text(element, scope, shape.Box);
        return shape;
    }

    private OdgShape? Polygon(XElement element, int scope)
    {
        (Matrix3x2 transform, float w, float h) = Place(element);
        bool closed = element.Name.LocalName == "polygon";
        Vector2[]? points = OdgGeometry.Points(element.Attr(DrawNs, "points"), element.Attr(SvgNs, "viewBox"), w, h);
        if (points is null)
        {
            _report.Warn("Odg.EmptyShape", $"A draw:{element.Name.LocalName} has no two points that read within range; it is left out.");
            return null;
        }

        TakePoints(points.Length);
        OdgShape shape = NewShape(element, scope, transform, w, h, open: !closed);
        shape.Outlines.Add(new OdgOutline(Path.Polygon(points, closed).WithFillRule(FillRuleOf(element, scope)), closed, true));
        shape.Text = Text(element, scope, shape.Box);
        return shape;
    }

    private OdgShape RegularPolygon(XElement element, int scope)
    {
        (Matrix3x2 transform, float w, float h) = Place(element);
        int corners = Math.Clamp(OdfUnits.Int(element.Attr(DrawNs, "corners")) ?? 5, 3, 1000);
        bool star = element.Attr(DrawNs, "concave") == "true";
        double sharpness = Math.Clamp(OdfUnits.Percent(element.Attr(DrawNs, "sharpness")) ?? 0, 0, 100) / 100;
        int count = star ? corners * 2 : corners;
        TakePoints(count);
        Vector2[] points = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            double angle = (-Math.PI / 2) + (i * 2 * Math.PI / count);
            double radius = star && i % 2 == 1 ? 1 - sharpness : 1;
            points[i] = new Vector2((float)(w / 2 * (1 + (radius * Math.Cos(angle)))), (float)(h / 2 * (1 + (radius * Math.Sin(angle)))));
        }

        OdgShape shape = NewShape(element, scope, transform, w, h, open: false);
        shape.Outlines.Add(new OdgOutline(Path.Polygon(points), true, true));
        shape.Text = Text(element, scope, shape.Box);
        return shape;
    }

    private OdgShape? PathShape(XElement element, int scope)
    {
        (Matrix3x2 transform, float w, float h) = Place(element);
        string? data = element.Attr(SvgNs, "d");
        Path? path = OdgGeometry.SvgPath(data, element.Attr(SvgNs, "viewBox"), w, h);
        if (path is null || path.IsEmpty)
        {
            _report.Warn("Odg.EmptyShape", "A draw:path has no path data that reads; it is left out.");
            return null;
        }

        TakePoints(path.Points.Length);

        // A path that never closes is a line: not filled, and its ends take markers.
        bool closed = data!.Contains('z', StringComparison.Ordinal) || data.Contains('Z', StringComparison.Ordinal);
        OdgShape shape = NewShape(element, scope, transform, w, h, open: !closed);
        shape.Outlines.Add(new OdgOutline(path.WithFillRule(FillRuleOf(element, scope)), closed, true));
        shape.Text = Text(element, scope, shape.Box);
        return shape;
    }

    private FillRule FillRuleOf(XElement element, int scope) =>
        Graphic(element, scope).Get(SvgNs, "fill-rule") == "nonzero" ? FillRule.NonZero : FillRule.EvenOdd;

    private OdgShape? CustomShape(XElement element, int scope)
    {
        (Matrix3x2 transform, float w, float h) = Place(element);
        XElement? geometry = element.Element(DrawNs + "enhanced-geometry");
        RectF? textArea = null;
        List<OdgOutline>? outlines = geometry is null ? [new OdgOutline(Path.Rect(new RectF(0, 0, w, h)), true, true)]
            : OdgGeometry.CustomShape(geometry, w, h, out textArea);
        if (outlines is null)
        {
            string type = geometry?.Attr(DrawNs, "type") ?? "non-primitive";
            _report.Warn("Odg.CustomShapeFallback", $"A custom shape of the type {type} has no path that reads; it is drawn as its box.");
            outlines = [new OdgOutline(Path.Rect(new RectF(0, 0, w, h)), true, true)];
        }

        TakePoints(outlines.Sum(o => (long)o.Path.Points.Length));
        bool mirrorX = geometry?.Attr(DrawNs, "mirror-horizontal") == "true", mirrorY = geometry?.Attr(DrawNs, "mirror-vertical") == "true";
        if (mirrorX || mirrorY)
        {
            Matrix3x2 mirror = Matrix3x2.CreateScale(mirrorX ? -1 : 1, mirrorY ? -1 : 1) * Matrix3x2.CreateTranslation(mirrorX ? w : 0, mirrorY ? h : 0);
            outlines = [.. outlines.Select(o => o with { Path = o.Path.Transform(mirror) })];
            if (textArea is RectF area)
            {
                // The text's area mirrors with the outline; the text itself does not.
                textArea = new RectF(mirrorX ? w - area.Right : area.X, mirrorY ? h - area.Bottom : area.Y, area.Width, area.Height);
            }
        }

        bool anyFill = outlines.Exists(o => o.Fill);
        OdgShape shape = NewShape(element, scope, transform, w, h, open: !anyFill);
        if (!anyFill)
        {
            shape.Open = true;
        }

        shape.Outlines.AddRange(outlines);
        if (geometry?.Attr(DrawNs, "text-path") == "true")
        {
            _report.Warn("Odg.FontworkSkipped", "Fontwork (text on the shape's path) is not drawn as Fontwork; its text is laid out as ordinary text.");
        }

        if (geometry?.Attr(DrawNs, "extrusion") == "true")
        {
            _report.Warn("Odg.ExtrusionSkipped", "3D extrusion of custom shapes is not drawn; the shape is drawn flat.");
        }

        shape.Text = Text(element, scope, textArea ?? shape.Box);
        if (shape.Text is not null && geometry?.Attr(DrawNs, "text-rotate-angle") is { } rotate && OdfUnits.Degrees(rotate, tenths: false) is { } degrees)
        {
            shape.Text.Rotation = (float)-degrees;
        }

        return shape;
    }

    private OdgShape? Connector(XElement element, int scope)
    {
        Vector2 a = new((float)(OdfUnits.Length(element.Attr(SvgNs, "x1")) ?? 0), (float)(OdfUnits.Length(element.Attr(SvgNs, "y1")) ?? 0));
        Vector2 b = new((float)(OdfUnits.Length(element.Attr(SvgNs, "x2")) ?? 0), (float)(OdfUnits.Length(element.Attr(SvgNs, "y2")) ?? 0));
        string? data = element.Attr(SvgNs, "d");
        if (!string.IsNullOrWhiteSpace(data))
        {
            Path raw = Path.ParseSvg(data, FillRule.NonZero, lenient: true);
            ReadOnlySpan<Vector2> points = raw.Points;
            // The stored route is in 1/100 mm; its first point is the connector's start.
            const float Scale = 72f / 2540f;
            Matrix3x2 place = points.Length >= 2 ? Matrix3x2.CreateScale(Scale) * Matrix3x2.CreateTranslation(a - (points[0] * Scale)) : default;
            if (points.Length >= 2 && OdgGeometry.InRange(raw, place))
            {
                TakePoints(points.Length);
                Path route = raw.Transform(place);
                RectF bounds = route.Bounds;
                OdgShape shape = NewShape(element, scope, Matrix3x2.CreateTranslation(bounds.X, bounds.Y), bounds.Width, bounds.Height, open: true);
                shape.Outlines.Add(new OdgOutline(route.Transform(Matrix3x2.CreateTranslation(-bounds.X, -bounds.Y)), false, true));
                shape.Text = Text(element, scope, shape.Box);
                return shape;
            }
        }

        if ((element.Attr(DrawNs, "type") ?? "standard") is not "line")
        {
            _report.Warn("Odg.ConnectorRoute", "A connector stores no route (svg:d); it is drawn as a straight line between its ends.");
        }

        return LineShape(element, scope, a, b, Matrix3x2.Identity);
    }

    private OdgGroup? Group(XElement element, int scope)
    {
        OdgGroup group = new();
        List<OdgItem> items = group.Items;
        ReadShapes(element, scope, items);
        return items.Count == 0 ? null : group;
    }

    private OdgGroup? Link(XElement element, int scope)
    {
        OdgGroup group = new();
        foreach (XElement child in element.Elements())
        {
            if (Item(child, scope) is { } item)
            {
                group.Items.Add(item);
            }
        }

        return group.Items.Count == 0 ? null : group;
    }

    private OdgShape? Caption(XElement element, int scope)
    {
        (Matrix3x2 transform, float w, float h) = Place(element);
        OdgShape shape = NewShape(element, scope, transform, w, h, open: false);
        RectF box = shape.Box;
        float rx = (float)(OdfUnits.Length(element.Attr(DrawNs, "corner-radius")) ?? 0);
        shape.Outlines.Add(new OdgOutline(rx > 0 ? Path.RoundRect(new RoundRect(box, Math.Min(rx, Math.Min(w, h) / 2))) : Path.Rect(box), true, true));
        if (OdfUnits.Length(element.Attr(DrawNs, "caption-point-x")) is { } px && OdfUnits.Length(element.Attr(DrawNs, "caption-point-y")) is { } py)
        {
            // The leader runs from where the line to the box's centre leaves the box to the caption point.
            Vector2 point = new((float)px, (float)py), centre = box.Center;
            Vector2 d = point - centre;
            float t = 1;
            if (d.X != 0)
            {
                t = Math.Min(t, Math.Abs(w / 2 / d.X));
            }

            if (d.Y != 0)
            {
                t = Math.Min(t, Math.Abs(h / 2 / d.Y));
            }

            if (!box.Contains(point))
            {
                shape.Guides = [Path.Line(centre + (d * t), point)];
            }
        }

        shape.Text = Text(element, scope, box);
        return shape;
    }
}
