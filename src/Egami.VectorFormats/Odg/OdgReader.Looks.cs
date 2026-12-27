using System.Numerics;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.Pixels;
using Egami.VectorFormats.Odf;

using static Egami.VectorFormats.Odf.OdfNames;

namespace Egami.VectorFormats.Odg;

/// <summary>Fills, strokes, markers, shadows and glows of graphic styles (ODF 1.3 Part 3, 20.2 and 16.40).</summary>
internal sealed partial class OdgReader
{
    /// <summary>The most dash lengths a stroke-dash may give.</summary>
    private const int MaxDots = 1000;

    /// <summary>The most stops a multi-colour gradient may have.</summary>
    private const int MaxStops = 256;

    private readonly Dictionary<string, OdgMarker?> _markers = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Name, float Width, bool Center), OdgMarker> _sizedMarkers = [];
    private readonly Dictionary<(XElement Element, float LineWidth), (DashPattern? Dash, bool Round)> _dashes = [];
    private readonly Dictionary<(XElement Element, int Steps), OdgGradient> _gradients = [];
    private readonly Dictionary<XElement, OdgGradient> _opacityGradients = [];

    // A style's resolved properties are one object, so shapes of one style share its fill and stroke.
    private readonly Dictionary<(IReadOnlyDictionary<XName, string> Properties, int Scope), OdgFillLook?> _fills = [];
    private readonly Dictionary<IReadOnlyDictionary<XName, string>, OdgStroke?> _strokes = [];

    /// <summary>A shape's or page's fill (draw:fill and the properties that go with it), or null for none.</summary>
    private OdgFillLook? Fill(IReadOnlyDictionary<XName, string> props, int scope)
    {
        if (!_fills.TryGetValue((props, scope), out OdgFillLook? look))
        {
            _fills[(props, scope)] = look = ReadFill(props);
        }

        return look;
    }

    private OdgFillLook? ReadFill(IReadOnlyDictionary<XName, string> props)
    {
        string? kind = props.Get(DrawNs, "fill");
        if (kind is null)
        {
            // No draw:fill: a fill colour on its own still fills, as LibreOffice reads it.
            kind = props.Get(DrawNs, "fill-color") is not null ? "solid" : "none";
        }

        OdgFill? fill;
        switch (kind)
        {
            case "none":
                return null;
            case "solid":
                fill = new OdgSolidFill(Color(props.Get(DrawNs, "fill-color"), new Rgba8(0x72, 0x9F, 0xCF, 255)));
                break;
            case "gradient":
                fill = Gradient(_styles.Named("gradient", props.Get(DrawNs, "fill-gradient-name")), props) is { } gradient
                    ? new OdgGradientFill(gradient)
                    : Fallback("gradient");
                break;
            case "hatch":
                fill = Hatch(props) ?? Fallback("hatch");
                break;
            case "bitmap":
                fill = Bitmap(props) ?? Fallback("bitmap");
                break;
            default:
                _report.Warn("Odg.FillUnknown", $"The fill kind {kind} is not known; the shape is not filled.");
                return null;
        }

        if (fill is null)
        {
            return null;
        }

        // Uniform transparency (draw:opacity) or a transparency gradient (draw:opacity-name).
        float opacity = (float)Math.Clamp((OdfUnits.Percent(props.Get(DrawNs, "opacity")) ?? 100) / 100, 0, 1);
        OdgGradient? transparency = null;
        if (props.Get(DrawNs, "opacity-name") is { } opacityName)
        {
            if (_styles.Named("opacity", opacityName) is { } element)
            {
                if (!_opacityGradients.TryGetValue(element, out transparency))
                {
                    _opacityGradients[element] = transparency = OpacityGradient(element);
                }
            }
            else
            {
                _report.Warn("Odg.StyleMissing", $"The transparency gradient {opacityName} is not in the styles; the fill is drawn without it.");
            }
        }

        return new OdgFillLook(fill, opacity, transparency);

        OdgFill? Fallback(string what)
        {
            // A fill whose named definition is missing: LibreOffice falls back to the fill colour; so does this reader.
            _report.Warn("Odg.FillFallback", $"A {what} fill names a definition that is missing or broken; the shape is filled with its fill colour.");
            return props.Get(DrawNs, "fill-color") is { } color ? new OdgSolidFill(Color(color, default)) : null;
        }
    }

    /// <summary>A gradient (draw:gradient), with the step count of the style's properties; null when it is missing.</summary>
    private OdgGradient? Gradient(XElement? element, IReadOnlyDictionary<XName, string> props)
    {
        if (element is null)
        {
            return null;
        }

        int steps = Math.Clamp(OdfUnits.Int(props.Get(DrawNs, "gradient-step-count")) ?? 0, 0, 256);
        if (_gradients.TryGetValue((element, steps), out OdgGradient? cached))
        {
            return cached;
        }

        string style = element.Attr(DrawNs, "style") ?? "linear";
        RgbaF32 start = Intensity(Color(element.Attr(DrawNs, "start-color"), new Rgba8(0, 0, 0, 255)), element.Attr(DrawNs, "start-intensity"));
        RgbaF32 end = Intensity(Color(element.Attr(DrawNs, "end-color"), new Rgba8(255, 255, 255, 255)), element.Attr(DrawNs, "end-intensity"));
        GradientStop[] stops = MultiStops(element) ?? [new GradientStop(0, start), new GradientStop(1, end)];
        return _gradients[(element, steps)] = new OdgGradient(
            style,
            stops,
            (float)(OdfUnits.Degrees(element.Attr(DrawNs, "angle"), tenths: true) ?? 0),
            Share(element.Attr(DrawNs, "border"), 0),
            Share(element.Attr(DrawNs, "cx"), 0.5f),
            Share(element.Attr(DrawNs, "cy"), 0.5f),
            steps);
    }

    /// <summary>A transparency gradient (draw:opacity) as a gradient of greys whose value is the opacity.</summary>
    private static OdgGradient OpacityGradient(XElement element)
    {
        float start = Share(element.Attr(DrawNs, "start"), 1), end = Share(element.Attr(DrawNs, "end"), 0);
        GradientStop[] stops = MultiStops(element, opacity: true) ?? [new GradientStop(0, Grey(start)), new GradientStop(1, Grey(end))];
        return new OdgGradient(
            element.Attr(DrawNs, "style") ?? "linear",
            stops,
            (float)(OdfUnits.Degrees(element.Attr(DrawNs, "angle"), tenths: true) ?? 0),
            Share(element.Attr(DrawNs, "border"), 0),
            Share(element.Attr(DrawNs, "cx"), 0.5f),
            Share(element.Attr(DrawNs, "cy"), 0.5f),
            0);

        static RgbaF32 Grey(float value) => new(value, value, value, 1);
    }

    /// <summary>The stops of LibreOffice's multi-colour gradients (loext:gradient-stop), or null when there are fewer than two.</summary>
    private static GradientStop[]? MultiStops(XElement element, bool opacity = false)
    {
        // LibreOffice writes a transparency gradient's stops as loext:opacity-stop, with the opacity itself.
        XName name = LoExtNs + (opacity && element.Elements(LoExtNs + "opacity-stop").Any() ? "opacity-stop" : "gradient-stop");
        List<GradientStop> stops = [];
        foreach (XElement stop in element.Elements(name))
        {
            if (stops.Count >= MaxStops)
            {
                break;
            }

            float offset = (float)Math.Clamp(OdfUnits.Number(stop.Attr(SvgNs, "offset")) ?? 0, 0, 1);
            if (stops.Count > 0 && offset < stops[^1].Offset)
            {
                offset = stops[^1].Offset;
            }

            RgbaF32 color;
            if (name.LocalName == "opacity-stop")
            {
                float value = (float)Math.Clamp(OdfUnits.Number(stop.Attr(SvgNs, "stop-opacity")) ?? 1, 0, 1);
                color = new RgbaF32(value, value, value, 1);
            }
            else if (opacity)
            {
                // The opacity stops are greys: their value is the opacity.
                Rgba8 grey = OdfUnits.Color(stop.Attr(LoExtNs, "color-value")) ?? new Rgba8(255, 255, 255, 255);
                float value = 1 - (grey.R / 255f);
                color = new RgbaF32(value, value, value, 1);
            }
            else
            {
                color = Color(stop.Attr(LoExtNs, "color-value"), new Rgba8(0, 0, 0, 255));
            }

            stops.Add(new GradientStop(offset, color));
        }

        return stops.Count >= 2 ? [.. stops] : null;
    }

    /// <summary>A hatch fill (draw:fill-hatch-name), over the fill colour when draw:fill-hatch-solid is true.</summary>
    private OdgHatchFill? Hatch(IReadOnlyDictionary<XName, string> props)
    {
        if (_styles.Named("hatch", props.Get(DrawNs, "fill-hatch-name")) is not { } hatch)
        {
            return null;
        }

        int directions = hatch.Attr(DrawNs, "style") switch
        {
            "double" => 2,
            "triple" => 3,
            _ => 1,
        };

        float distance = (float)(OdfUnits.Length(hatch.Attr(DrawNs, "distance")) ?? (0.1 * 72 / 2.54));
        if (!(distance > 0.05f) || !float.IsFinite(distance))
        {
            distance = 0.05f;
        }

        RgbaF32? background = props.Get(DrawNs, "fill-hatch-solid") == "true"
            ? Color(props.Get(DrawNs, "fill-color"), new Rgba8(0x72, 0x9F, 0xCF, 255))
            : null;
        return new OdgHatchFill(
            Color(hatch.Attr(DrawNs, "color"), new Rgba8(0, 0, 0, 255)),
            distance,
            (float)(OdfUnits.Degrees(hatch.Attr(DrawNs, "rotation"), tenths: true) ?? 0),
            directions,
            background);
    }

    /// <summary>A bitmap fill (draw:fill-image-name) and how it is laid out.</summary>
    private OdgBitmapFill? Bitmap(IReadOnlyDictionary<XName, string> props)
    {
        if (_styles.Named("fill-image", props.Get(DrawNs, "fill-image-name")) is not { } image || Picture(image) is not { } picture)
        {
            return null;
        }

        OdgBitmapMode mode = props.Get(StyleNs, "repeat") switch
        {
            "stretch" => OdgBitmapMode.Stretch,
            "no-repeat" => OdgBitmapMode.NoRepeat,
            _ => OdgBitmapMode.Repeat,
        };

        // The tile's size: lengths, or shares of the picture's own size when given in percent.
        string? widthText = props.Get(DrawNs, "fill-image-width"), heightText = props.Get(DrawNs, "fill-image-height");
        bool percent = widthText?.EndsWith('%') == true || heightText?.EndsWith('%') == true;
        Vector2? size = null;
        if (percent)
        {
            float w = (float)((OdfUnits.Percent(widthText) ?? 100) / 100), h = (float)((OdfUnits.Percent(heightText) ?? 100) / 100);
            size = w > 0 && h > 0 ? new Vector2(w, h) : null;
        }
        else if (OdfUnits.Length(widthText) is { } w && OdfUnits.Length(heightText) is { } h && w > 0 && h > 0)
        {
            size = new Vector2((float)w, (float)h);
        }

        // The tiles start from a reference point of the box, moved by shares of a tile.
        Vector2 refPoint = props.Get(DrawNs, "fill-image-ref-point") switch
        {
            "top-left" => new Vector2(0, 0),
            "top" => new Vector2(0.5f, 0),
            "top-right" => new Vector2(1, 0),
            "left" => new Vector2(0, 0.5f),
            "right" => new Vector2(1, 0.5f),
            "bottom-left" => new Vector2(0, 1),
            "bottom" => new Vector2(0.5f, 1),
            "bottom-right" => new Vector2(1, 1),
            _ => new Vector2(0.5f, 0.5f),
        };

        Vector2 offset = new(Share(props.Get(DrawNs, "fill-image-ref-point-x"), 0), Share(props.Get(DrawNs, "fill-image-ref-point-y"), 0));
        Vector2 tileOffset = Vector2.Zero;
        if (props.Get(DrawNs, "tile-repeat-offset") is { } repeatOffset)
        {
            string[] parts = repeatOffset.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && OdfUnits.Percent(parts[0]) is { } share)
            {
                tileOffset = parts[1] == "vertical" ? new Vector2(0, (float)(share / 100)) : new Vector2((float)(share / 100), 0);
            }
        }

        return new OdgBitmapFill(picture, mode, size, percent, refPoint, offset, tileOffset);
    }

    /// <summary>A shape's stroke (draw:stroke and the svg:stroke properties), or null for none.</summary>
    private OdgStroke? Stroke(IReadOnlyDictionary<XName, string> props)
    {
        if (!_strokes.TryGetValue(props, out OdgStroke? stroke))
        {
            _strokes[props] = stroke = ReadStroke(props);
        }

        return stroke;
    }

    private OdgStroke? ReadStroke(IReadOnlyDictionary<XName, string> props)
    {
        string kind = props.Get(DrawNs, "stroke") ?? "solid";
        if (kind == "none")
        {
            return null;
        }

        RgbaF32 color = Color(props.Get(SvgNs, "stroke-color"), new Rgba8(0, 0, 0, 255));
        color.A *= (float)Math.Clamp((OdfUnits.Percent(props.Get(SvgNs, "stroke-opacity")) ?? 100) / 100, 0, 1);
        float width = (float)Math.Max(0, props.Length(SvgNs, "stroke-width") ?? 0);
        if (!float.IsFinite(width))
        {
            width = 0;
        }

        LineJoin join = (props.Get(DrawNs, "stroke-linejoin") ?? props.Get(SvgNs, "stroke-linejoin")) switch
        {
            "miter" => LineJoin.Miter,
            "bevel" or "none" => LineJoin.Bevel,
            _ => LineJoin.Round,
        };

        LineCap cap = props.Get(SvgNs, "stroke-linecap") switch
        {
            "round" => LineCap.Round,
            "square" => LineCap.Square,
            _ => LineCap.Butt,
        };

        DashPattern? dash = null;
        if (kind == "dash")
        {
            if (_styles.Named("stroke-dash", props.Get(DrawNs, "stroke-dash")) is { } element)
            {
                if (!_dashes.TryGetValue((element, width), out (DashPattern? Dash, bool Round) read))
                {
                    _dashes[(element, width)] = read = Dash(element, width);
                }

                (dash, bool round) = read;
                if (round && cap == LineCap.Butt)
                {
                    cap = LineCap.Round;
                }
            }
            else
            {
                _report.Warn("Odg.StyleMissing", "A dashed line names a dash that is not in the styles; it is drawn solid.");
            }
        }

        OdgMarker? start = Marker(props.Get(DrawNs, "marker-start"), props.Length(DrawNs, "marker-start-width"), props.Get(DrawNs, "marker-start-center"), width);
        OdgMarker? end = Marker(props.Get(DrawNs, "marker-end"), props.Length(DrawNs, "marker-end-width"), props.Get(DrawNs, "marker-end-center"), width);
        return new OdgStroke(color, width, cap, join, dash, start, end);
    }

    /// <summary>
    /// A dash (draw:stroke-dash): dots1 dashes of dots1-length, then dots2 of dots2-length, each followed by draw:distance.
    /// Lengths in percent are shares of the line's width; a dash of no length is a dot as long as the line is wide.
    /// </summary>
    private (DashPattern? Dash, bool Round) Dash(XElement element, float lineWidth)
    {
        float unit = Math.Max(lineWidth, 0.5f);
        float Length(string? text, float fallback)
        {
            if (text is null)
            {
                return fallback;
            }

            if (text.EndsWith('%'))
            {
                return (float)((OdfUnits.Percent(text) ?? 0) / 100 * unit);
            }

            return (float)(OdfUnits.Length(text) ?? fallback);
        }

        int dots1 = Math.Clamp(OdfUnits.Int(element.Attr(DrawNs, "dots1")) ?? 1, 0, MaxDots);
        int dots2 = Math.Clamp(OdfUnits.Int(element.Attr(DrawNs, "dots2")) ?? 0, 0, MaxDots);
        float length1 = Length(element.Attr(DrawNs, "dots1-length"), 0);
        float length2 = Length(element.Attr(DrawNs, "dots2-length"), 0);
        float gap = Length(element.Attr(DrawNs, "distance"), unit);
        length1 = length1 > 0 && float.IsFinite(length1) ? length1 : unit;
        length2 = length2 > 0 && float.IsFinite(length2) ? length2 : unit;
        gap = gap > 0 && float.IsFinite(gap) ? gap : unit;
        if (dots1 + dots2 == 0)
        {
            return (null, false);
        }

        TakePoints((dots1 + dots2) * 2);
        List<float> intervals = new((dots1 + dots2) * 2);
        for (int i = 0; i < dots1; i++)
        {
            intervals.Add(length1);
            intervals.Add(gap);
        }

        for (int i = 0; i < dots2; i++)
        {
            intervals.Add(length2);
            intervals.Add(gap);
        }

        return (new DashPattern(intervals.ToArray()), element.Attr(DrawNs, "style") == "round");
    }

    /// <summary>A line end (draw:marker), its width, and whether its centre sits on the end; null for none.</summary>
    private OdgMarker? Marker(string? name, double? width, string? center, float lineWidth)
    {
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (!_markers.TryGetValue(name, out OdgMarker? unit))
        {
            unit = null;
            if (_styles.Named("marker", name) is { } element
                && OdgGeometry.ViewBox(element.Attr(SvgNs, "viewBox")) is (double bx, double by, double bw, double bh) && bw > 0 && bh > 0
                && element.Attr(SvgNs, "d") is { } d)
            {
                // The marker's tip is the top middle of its view box; its body goes down from there. Kept at a width of 1.
                Path path = Path.ParseSvg(d, FillRule.NonZero, lenient: true);
                Matrix3x2 normalize = Matrix3x2.CreateTranslation((float)-(bx + (bw / 2)), (float)-by) * Matrix3x2.CreateScale((float)(1 / bw));
                float length = (float)(bh / bw);
                if (OdgGeometry.InRange(path, normalize) && OdgGeometry.InRange(new Vector2(0, length)))
                {
                    unit = new OdgMarker(path.Transform(normalize), 1, length, false);
                }
            }

            if (unit is null)
            {
                _report.Warn("Odg.MarkerMissing", $"The line end {name} is not in the styles or cannot be read; the line has no end there.");
            }

            _markers[name] = unit;
        }

        if (unit is null)
        {
            return null;
        }

        // LibreOffice's default marker width is a little over three times the line's.
        float w = (float)(width ?? Math.Max(0.3 * 72 / 2.54, lineWidth * 3.5));
        if (!(w > 0) || !float.IsFinite(w))
        {
            return null;
        }

        bool centred = center == "true";
        if (_sizedMarkers.TryGetValue((name, w, centred), out OdgMarker? sized))
        {
            return sized;
        }

        Matrix3x2 scale = Matrix3x2.CreateScale(w);
        if (!OdgGeometry.InRange(unit.Shape, scale))
        {
            return null;
        }

        TakePoints(unit.Shape.Points.Length);
        return _sizedMarkers[(name, w, centred)] = new OdgMarker(unit.Shape.Transform(scale), w, unit.Length * w, centred);
    }

    /// <summary>A shape's shadow (draw:shadow), or null for none.</summary>
    private static OdgShadow? Shadow(IReadOnlyDictionary<XName, string> props)
    {
        if (props.Get(DrawNs, "shadow") != "visible")
        {
            return null;
        }

        float dx = (float)(props.Length(DrawNs, "shadow-offset-x") ?? (0.2 * 72 / 2.54));
        float dy = (float)(props.Length(DrawNs, "shadow-offset-y") ?? (0.2 * 72 / 2.54));
        RgbaF32 color = Color(props.Get(DrawNs, "shadow-color"), new Rgba8(0x80, 0x80, 0x80, 255));
        color.A *= (float)Math.Clamp((OdfUnits.Percent(props.Get(DrawNs, "shadow-opacity")) ?? 100) / 100, 0, 1);
        float blur = (float)Math.Clamp(props.Length(LoExtNs, "shadow-blur") ?? 0, 0, 1000);
        return float.IsFinite(dx) && float.IsFinite(dy) ? new OdgShadow(new Vector2(dx, dy), color, blur) : null;
    }

    /// <summary>A shape's glow (loext:glow-radius), or null for none. A soft edge is not drawn and warns.</summary>
    private OdgGlow? Glow(IReadOnlyDictionary<XName, string> props)
    {
        if (props.Length(LoExtNs, "softedge-radius") is > 0)
        {
            _report.Warn("Odg.SoftEdgeSkipped", "Soft edges (loext:softedge-radius) are not drawn; the shape keeps its hard edge.");
        }

        if (props.Length(LoExtNs, "glow-radius") is not { } radius || !(radius > 0) || radius > 1000)
        {
            return null;
        }

        RgbaF32 color = Color(props.Get(LoExtNs, "glow-color"), new Rgba8(0xFF, 0xFF, 0x00, 255));
        color.A *= 1 - (float)Math.Clamp((OdfUnits.Percent(props.Get(LoExtNs, "glow-transparency")) ?? 0) / 100, 0, 1);
        return new OdgGlow((float)radius, color);
    }

    /// <summary>A colour of the file, or <paramref name="fallback"/> when it is missing or not a colour.</summary>
    private static RgbaF32 Color(string? value, Rgba8 fallback) => RgbaF32.FromRgba8(OdfUnits.Color(value) ?? fallback);

    /// <summary>A gradient colour at an intensity (draw:start-intensity, draw:end-intensity): a share of the colour, towards black.</summary>
    private static RgbaF32 Intensity(RgbaF32 color, string? intensity)
    {
        float share = (float)Math.Clamp((OdfUnits.Percent(intensity) ?? 100) / 100, 0, 1);
        return new RgbaF32(color.R * share, color.G * share, color.B * share, color.A);
    }

    /// <summary>A percentage as a share from 0 to 1, or <paramref name="fallback"/>.</summary>
    private static float Share(string? value, float fallback) =>
        OdfUnits.Percent(value) is { } percent ? (float)Math.Clamp(percent / 100, 0, 1) : fallback;
}
