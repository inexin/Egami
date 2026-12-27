using System.Globalization;
using System.Numerics;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.VectorFormats.Odf;

using static Egami.VectorFormats.Odf.OdfNames;

namespace Egami.VectorFormats.Odg;

/// <summary>One part of a shape's outline: a path in the shape's box, and whether it is filled and stroked.</summary>
/// <param name="Path">The path, in points in the shape's own box from (0, 0).</param>
/// <param name="Fill">Whether the part is filled.</param>
/// <param name="Stroke">Whether the part is stroked.</param>
/// <param name="Shade">How the fill is shaded: 0 as it is, below 0 darker, above 0 lighter (the enhanced path's H, I, J and K).</param>
internal sealed record OdgOutline(Path Path, bool Fill, bool Stroke, float Shade = 0);

/// <summary>
/// Shape outlines as paths: an enhanced geometry's path evaluated with its equations and modifiers (ODF 1.3 Part 3, 19.145
/// draw:enhanced-path and 19.170 draw:formula), an SVG path (svg:d), a polygon's points, or a few common shapes by their type's
/// name when a custom shape has no path of its own. The enhanced path reader and its formula evaluator are moved from Egap's ODP
/// reader (same maintainer, MIT) and draw to Egami paths here.
/// </summary>
internal static class OdgGeometry
{
    /// <summary>Kappa, the control distance of a cubic Bézier quarter ellipse, as a share of the radius.</summary>
    private const double Kappa = 0.5522847498307936;

    /// <summary>The furthest a point of an outline may lie from its shape's origin, in points.</summary>
    private const float MaxCoordinate = 1e8f;

    /// <summary>Returns whether a point is a number and within range.</summary>
    public static bool InRange(Vector2 point) => Math.Abs(point.X) <= MaxCoordinate && Math.Abs(point.Y) <= MaxCoordinate;

    /// <summary>Returns whether a path's points stay within range under a transform.</summary>
    public static bool InRange(Path path, Matrix3x2 transform)
    {
        foreach (Vector2 point in path.Points)
        {
            if (!InRange(Vector2.Transform(point, transform)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The outline of a draw:custom-shape of <paramref name="width"/> by <paramref name="height"/> points, from its enhanced
    /// path, or by its type when it has none (null when the type is not one this knows); also its text area in the shape's box
    /// when the geometry names one.
    /// </summary>
    public static List<OdgOutline>? CustomShape(XElement geometry, float width, float height, out RectF? textArea)
    {
        textArea = null;
        string? path = geometry.Attr(DrawNs, "enhanced-path");
        string type = geometry.Attr(DrawNs, "type") ?? "non-primitive";
        if (string.IsNullOrWhiteSpace(path))
        {
            return Preset(type, width, height);
        }

        (double x, double y, double w, double h) = CustomViewBox(geometry.Attr(SvgNs, "viewBox"), width, height);
        Mapping map = Mapping.Create(geometry, x, y, w, h, width, height);
        Evaluator evaluator;
        List<PathOp> ops;
        List<OdgOutline> outlines;
        try
        {
            evaluator = new(geometry, x, y, w, h, width, height);
            ops = EnhancedPath(path, evaluator);
            outlines = Build(ops, map);
        }
        catch (FormatException)
        {
            return null;
        }

        if (geometry.Attr(DrawNs, "text-areas") is { } areas)
        {
            // A text area whose formulas do not evaluate is left out: the text takes the whole shape.
            try
            {
                double[] values = [.. Tokens(areas).Take(4).Select(evaluator.Value)];
                if (values.Length == 4)
                {
                    Vector2 a = map.Map(values[0], values[1]), b = map.Map(values[2], values[3]);
                    if (InRange(a) && InRange(b))
                    {
                        textArea = RectF.FromEdges(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
                    }
                }
            }
            catch (FormatException)
            {
                textArea = null;
            }
        }

        return outlines;
    }

    /// <summary>
    /// A custom shape's coordinate space. A view box of no width or height, as LibreOffice writes for the shapes of Office
    /// files, leaves that side in the shape's own size in 1/100 mm; no view box is 21600 square.
    /// </summary>
    private static (double X, double Y, double Width, double Height) CustomViewBox(string? value, float width, float height)
    {
        double[] numbers = [.. Numbers(value ?? "")];
        if (numbers.Length != 4 || !(numbers[2] >= 0) || !(numbers[3] >= 0))
        {
            return (0, 0, 21600, 21600);
        }

        return (numbers[0], numbers[1],
            numbers[2] > 0 ? numbers[2] : Math.Max(1, width * 2540.0 / 72),
            numbers[3] > 0 ? numbers[3] : Math.Max(1, height * 2540.0 / 72));
    }

    /// <summary>
    /// From path coordinates to the shape's box: the view box stretched to it, or, on the longer side of a shape that names a
    /// stretch point (draw:path-stretchpoint-x and -y), scaled as the other side and lengthened only past that point.
    /// </summary>
    private readonly record struct Mapping(double X, double Y, double ScaleX, double ScaleY, double StretchX, double StretchY, double ExtraX, double ExtraY)
    {
        public static Mapping Create(XElement geometry, double x, double y, double w, double h, float width, float height)
        {
            double scaleX = width / w, scaleY = height / h, extraX = 0, extraY = 0;
            double? stretchX = OdfUnits.Number(geometry.Attr(DrawNs, "path-stretchpoint-x"));
            double? stretchY = OdfUnits.Number(geometry.Attr(DrawNs, "path-stretchpoint-y"));
            if (stretchX is not null && scaleX > scaleY && scaleY > 0)
            {
                extraX = (width / scaleY) - w;
                scaleX = scaleY;
            }
            else if (stretchY is not null && scaleY > scaleX && scaleX > 0)
            {
                extraY = (height / scaleX) - h;
                scaleY = scaleX;
            }

            return new Mapping(x, y, scaleX, scaleY, stretchX ?? 0, stretchY ?? 0, extraX, extraY);
        }

        public Vector2 Map(double px, double py) => new(
            (float)((px - X + (px > StretchX ? ExtraX : 0)) * ScaleX),
            (float)((py - Y + (py > StretchY ? ExtraY : 0)) * ScaleY));
    }

    /// <summary>The outline of an SVG path (svg:d) in the viewBox's space, stretched to the box; null when it does not read.</summary>
    public static Path? SvgPath(string? data, string? viewBox, float width, float height)
    {
        if (string.IsNullOrWhiteSpace(data))
        {
            return null;
        }

        // As SVG asks, every complete command before an error still draws.
        Path path = Path.ParseSvg(data, FillRule.EvenOdd, lenient: true);

        if (ViewBox(viewBox) is (double x, double y, double w, double h))
        {
            (double scaleX, double scaleY) = Scales(w, h, width, height);
            Matrix3x2 map = Matrix3x2.CreateTranslation((float)-x, (float)-y) * Matrix3x2.CreateScale((float)scaleX, (float)scaleY);
            return InRange(path, map) ? path.Transform(map) : null;
        }

        return InRange(path, Matrix3x2.Identity) ? path : null;
    }

    /// <summary>The points of a polygon or polyline (svg:points) in the viewBox's space, stretched to the box; null with fewer than two.</summary>
    public static Vector2[]? Points(string? points, string? viewBox, float width, float height)
    {
        double[] numbers = [.. Numbers(points ?? "")];
        if (numbers.Length < 4)
        {
            return null;
        }

        (double x, double y, double w, double h) = ViewBox(viewBox) ?? (0, 0, Math.Max(1, width), Math.Max(1, height));
        (double scaleX, double scaleY) = Scales(w, h, width, height);
        Vector2[] result = new Vector2[numbers.Length / 2];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = new Vector2((float)((numbers[2 * i] - x) * scaleX), (float)((numbers[(2 * i) + 1] - y) * scaleY));
            if (!InRange(result[i]))
            {
                return null;
            }
        }

        return result;
    }

    /// <summary>
    /// Points to the viewBox's units along each axis. A viewBox with no width or no height, as a straight upright or level
    /// line has, takes the other axis's scale, or 1/100 mm a unit where it has neither.
    /// </summary>
    private static (double X, double Y) Scales(double w, double h, float width, float height)
    {
        const double HundredthMillimetre = 72 / 2540.0;
        double x = w > 0 ? width / w : 0, y = h > 0 ? height / h : 0;
        return (w > 0 ? x : h > 0 ? y : HundredthMillimetre, h > 0 ? y : w > 0 ? x : HundredthMillimetre);
    }

    /// <summary>A viewBox ("x y width height"), or null.</summary>
    public static (double X, double Y, double Width, double Height)? ViewBox(string? value)
    {
        double[] numbers = [.. Numbers(value ?? "")];
        return numbers.Length == 4 && numbers[2] >= 0 && numbers[3] >= 0 ? (numbers[0], numbers[1], numbers[2], numbers[3]) : null;
    }

    /// <summary>The numbers of a list separated by spaces or commas.</summary>
    public static IEnumerable<double> Numbers(string text)
    {
        foreach (string token in text.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number))
            {
                yield return number;
            }
        }
    }

    /// <summary>A few common custom shapes by type, for geometry without an enhanced path; null for the others.</summary>
    private static List<OdgOutline>? Preset(string type, float w, float h)
    {
        RectF box = new(0, 0, w, h);
        Path? path = type switch
        {
            "rectangle" or "rect" or "square" or "flowchart-process" or "ooxml-rect" => Path.Rect(box),
            "ellipse" or "circle" or "flowchart-connector" or "ooxml-ellipse" => Path.Oval(box),
            "round-rectangle" or "round-square" or "ooxml-roundRect" => Path.RoundRect(new RoundRect(box, Math.Min(w, h) / 6)),
            "diamond" or "flowchart-decision" or "ooxml-diamond" => Path.Polygon([new(w / 2, 0), new(w, h / 2), new(w / 2, h), new(0, h / 2)]),
            "isosceles-triangle" or "ooxml-triangle" => Path.Polygon([new(w / 2, 0), new(w, h), new(0, h)]),
            "right-triangle" or "ooxml-rtTriangle" => Path.Polygon([new(0, 0), new(w, h), new(0, h)]),
            "parallelogram" or "flowchart-data" => Path.Polygon([new(w / 4, 0), new(w, 0), new(w * 3 / 4, h), new(0, h)]),
            "trapezoid" => Path.Polygon([new(0, 0), new(w, 0), new(w * 3 / 4, h), new(w / 4, h)]),
            "hexagon" => Path.Polygon([new(w / 4, 0), new(w * 3 / 4, 0), new(w, h / 2), new(w * 3 / 4, h), new(w / 4, h), new(0, h / 2)]),
            "pentagon" => Path.Polygon([new(w / 2, 0), new(w, h * 0.38f), new(w * 0.81f, h), new(w * 0.19f, h), new(0, h * 0.38f)]),
            "octagon" => Path.Polygon([new(w * 0.29f, 0), new(w * 0.71f, 0), new(w, h * 0.29f), new(w, h * 0.71f), new(w * 0.71f, h), new(w * 0.29f, h), new(0, h * 0.71f), new(0, h * 0.29f)]),
            "line" or "ooxml-line" => Path.Line(Vector2.Zero, new Vector2(w, h)),
            _ => null,
        };
        return path is null ? null : [new OdgOutline(path, type is not ("line" or "ooxml-line"), true)];
    }

    private static string[] Tokens(string text) => text.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A path command and its parameters, in path space; the letters are the enhanced path's.</summary>
    private sealed record PathOp(char Command, double[] Values);

    /// <summary>The commands of an enhanced path, its parameters evaluated, in its own letters.</summary>
    private static List<PathOp> EnhancedPath(string path, Evaluator evaluator)
    {
        List<PathOp> ops = [];
        char command = 'M';
        List<double> values = [];
        int count = 0;

        void Flush()
        {
            int arity = Arity(command);
            if (arity == 0)
            {
                ops.Add(new(command, []));
                return;
            }

            for (int i = 0; i + arity <= values.Count; i += arity)
            {
                // A moveto's further pairs are linetos, as in SVG; an elliptical quadrant's further points start along the
                // other axis each time (ODF 1.3 Part 3, 19.145).
                char each = command switch
                {
                    'M' when i > 0 => 'L',
                    'X' when i / arity % 2 == 1 => 'Y',
                    'Y' when i / arity % 2 == 1 => 'X',
                    _ => command,
                };
                ops.Add(new(each, values.GetRange(i, arity).ToArray()));
            }
        }

        bool pending = false;
        foreach (string token in PathTokens(path))
        {
            if (++count > 100_000)
            {
                throw new FormatException("The path is too long.");
            }

            if (token.Length == 1 && char.IsAsciiLetter(token[0]) && token[0] is not ('e' or 'E'))
            {
                if (pending)
                {
                    Flush();
                }

                command = char.ToUpperInvariant(token[0]);
                values.Clear();
                pending = true;
                if (Arity(command) == 0)
                {
                    Flush();
                    pending = false;
                }

                continue;
            }

            values.Add(evaluator.Value(token));
        }

        if (pending)
        {
            Flush();
        }

        return ops;
    }

    private static int Arity(char command) => command switch
    {
        'M' or 'L' or 'X' or 'Y' => 2,
        'C' => 6,
        'Q' => 4,
        'A' or 'B' or 'W' or 'V' => 8,
        'T' or 'U' => 6,
        'G' => 4,
        _ => 0,
    };

    /// <summary>A path's tokens: command letters, and parameters (numbers, ?name and $n references).</summary>
    private static IEnumerable<string> PathTokens(string path)
    {
        int i = 0;
        while (i < path.Length)
        {
            char c = path[i];
            if (char.IsWhiteSpace(c) || c == ',')
            {
                i++;
                continue;
            }

            int start = i;
            if (c is '?' or '$')
            {
                i++;
                while (i < path.Length && (char.IsAsciiLetterOrDigit(path[i]) || path[i] == '_'))
                {
                    i++;
                }

                yield return path[start..i];
                continue;
            }

            if (char.IsAsciiLetter(c))
            {
                i++;
                yield return path[start..i];
                continue;
            }

            if (char.IsAsciiDigit(c) || c is '-' or '+' or '.')
            {
                i++;
                while (i < path.Length && (char.IsAsciiDigit(path[i]) || path[i] == '.' || ((path[i] is 'e' or 'E') && i + 1 < path.Length && (char.IsAsciiDigit(path[i + 1]) || path[i + 1] is '-' or '+'))
                    || ((path[i] is '-' or '+') && path[i - 1] is 'e' or 'E')))
                {
                    i++;
                }

                yield return path[start..i];
                continue;
            }

            throw new FormatException($"The path holds '{c}'.");
        }
    }

    /// <summary>The outline parts of path ops, mapped into the shape's box.</summary>
    /// <exception cref="FormatException">A point falls out of range.</exception>
    private static List<OdgOutline> Build(List<PathOp> ops, Mapping map)
    {
        double x = map.X, y = map.Y;
        List<OdgOutline> outlines = [];
        PathBuilder builder = new();
        bool fill = true, stroke = true;
        float shade = 0;
        double currentX = x, currentY = y, startX = x, startY = y;
        bool open = false;

        Vector2 P(double px, double py)
        {
            Vector2 point = map.Map(px, py);
            return InRange(point) ? point : throw new FormatException("A point of the path is out of range.");
        }

        void Finish()
        {
            if (!builder.IsEmpty)
            {
                outlines.Add(new OdgOutline(builder.ToPath(FillRule.EvenOdd), fill, stroke, shade));
            }

            builder = new PathBuilder();
            fill = stroke = true;
            shade = 0;
            open = false;
        }

        void MoveTo(double px, double py)
        {
            builder.MoveTo(P(px, py));
            currentX = startX = px;
            currentY = startY = py;
            open = true;
        }

        void LineTo(double px, double py)
        {
            if (!open)
            {
                MoveTo(currentX, currentY);
            }

            builder.LineTo(P(px, py));
            currentX = px;
            currentY = py;
        }

        void Curve(double x1, double y1, double x2, double y2, double px, double py)
        {
            if (!open)
            {
                MoveTo(currentX, currentY);
            }

            builder.CubicTo(P(x1, y1), P(x2, y2), P(px, py));
            currentX = px;
            currentY = py;
        }

        // An elliptical arc from a parametric angle to another (radians, screen coordinates), as cubic curves.
        void Arc(double centreX, double centreY, double rx, double ry, double from, double sweep, bool move)
        {
            (double sx, double sy) = (centreX + (rx * Math.Cos(from)), centreY + (ry * Math.Sin(from)));
            if (move || !open)
            {
                MoveTo(sx, sy);
            }
            else if (Math.Abs(sx - currentX) > 1e-9 || Math.Abs(sy - currentY) > 1e-9)
            {
                LineTo(sx, sy);
            }

            if (rx <= 0 || ry <= 0 || sweep == 0 || !double.IsFinite(sweep))
            {
                return;
            }

            int segments = Math.Clamp((int)Math.Ceiling((Math.Abs(sweep) / (Math.PI / 2)) - 1e-9), 1, 64);
            double step = sweep / segments, k = 4.0 / 3 * Math.Tan(step / 4), t = from;
            for (int s = 0; s < segments; s++)
            {
                double t2 = t + step;
                double ax = centreX + (rx * Math.Cos(t)), ay = centreY + (ry * Math.Sin(t));
                double bx = centreX + (rx * Math.Cos(t2)), by = centreY + (ry * Math.Sin(t2));
                Curve(ax - (k * rx * Math.Sin(t)), ay + (k * ry * Math.Cos(t)), bx + (k * rx * Math.Sin(t2)), by - (k * ry * Math.Cos(t2)), bx, by);
                t = t2;
            }
        }

        foreach (PathOp op in ops)
        {
            double[] v = op.Values;
            switch (op.Command)
            {
                case 'M':
                    MoveTo(v[0], v[1]);
                    break;
                case 'L':
                    LineTo(v[0], v[1]);
                    break;
                case 'C':
                    Curve(v[0], v[1], v[2], v[3], v[4], v[5]);
                    break;
                case 'Q':
                    if (!open)
                    {
                        MoveTo(currentX, currentY);
                    }

                    builder.QuadTo(P(v[0], v[1]), P(v[2], v[3]));
                    currentX = v[2];
                    currentY = v[3];
                    break;
                case 'Z':
                    if (open)
                    {
                        builder.Close();
                        currentX = startX;
                        currentY = startY;
                        open = false;
                    }

                    break;
                case 'N':
                    Finish();
                    break;
                case 'F':
                    fill = false;
                    break;
                case 'S':
                    stroke = false;
                    break;
                case 'H':
                    shade = -0.4f;
                    break;
                case 'I':
                    shade = -0.2f;
                    break;
                case 'J':
                    shade = 0.4f;
                    break;
                case 'K':
                    shade = 0.2f;
                    break;
                case 'A' or 'B' or 'W' or 'V':
                    {
                        // The ellipse in a bounding box, from the angle of the start point to the angle of the end point:
                        // counter-clockwise (A, B) or clockwise (W, V) as the page shows it.
                        double left = Math.Min(v[0], v[2]), right = Math.Max(v[0], v[2]), top = Math.Min(v[1], v[3]), bottom = Math.Max(v[1], v[3]);
                        double rx = (right - left) / 2, ry = (bottom - top) / 2, ccx = (left + right) / 2, ccy = (top + bottom) / 2;
                        if (rx <= 0 || ry <= 0)
                        {
                            if (op.Command is 'B' or 'V')
                            {
                                MoveTo(v[4], v[5]);
                            }

                            LineTo(v[6], v[7]);
                            break;
                        }

                        double from = Math.Atan2((v[5] - ccy) / ry, (v[4] - ccx) / rx);
                        double to = Math.Atan2((v[7] - ccy) / ry, (v[6] - ccx) / rx);
                        bool clockwise = op.Command is 'W' or 'V';
                        double sweep = to - from;
                        if (clockwise)
                        {
                            if (sweep <= 1e-12)
                            {
                                sweep += 2 * Math.PI;
                            }
                        }
                        else if (sweep >= -1e-12)
                        {
                            sweep -= 2 * Math.PI;
                        }

                        // The same start and end point: the whole ellipse.
                        Arc(ccx, ccy, rx, ry, from, sweep, op.Command is 'B' or 'V');
                        break;
                    }

                case 'T' or 'U':
                    {
                        // Centre, radii and angles in degrees, counter-clockwise as on a y-up page: an angle-ellipse.
                        // The sweep goes clockwise on the page, less than a whole turn. Angles of any size come into one turn
                        // by a remainder, not by a loop: subtracting a turn from 1e300 changes nothing.
                        double from = -v[4] * Math.PI / 180, to = -v[5] * Math.PI / 180;
                        if (!double.IsFinite(from) || !double.IsFinite(to))
                        {
                            break;
                        }

                        double sweep = (to - from) % (2 * Math.PI);
                        from %= 2 * Math.PI;
                        if (sweep >= -1e-12)
                        {
                            sweep -= 2 * Math.PI;
                        }

                        Arc(v[0], v[1], v[2], v[3], from, sweep, op.Command == 'U');
                        break;
                    }

                case 'G':
                    {
                        // An arc by radii, start angle and swing in degrees, clockwise on the page, from the current point
                        // (as DrawingML's arcTo).
                        double rx = v[0], ry = v[1], start = v[2] * Math.PI / 180, swing = v[3] * Math.PI / 180;
                        if (!double.IsFinite(start) || !double.IsFinite(swing))
                        {
                            break;
                        }

                        double t0 = Math.Atan2(rx * Math.Sin(start), ry * Math.Cos(start));
                        double t1 = Math.Atan2(rx * Math.Sin(start + swing), ry * Math.Cos(start + swing));
                        double sweep = t1 - t0;
                        if (swing > 0 && sweep < 0)
                        {
                            sweep += 2 * Math.PI;
                        }
                        else if (swing < 0 && sweep > 0)
                        {
                            sweep -= 2 * Math.PI;
                        }

                        if (Math.Abs(swing) >= (2 * Math.PI) - 1e-9)
                        {
                            sweep = swing > 0 ? 2 * Math.PI : -2 * Math.PI;
                        }

                        double centreX = currentX - (rx * Math.Cos(t0)), centreY = currentY - (ry * Math.Sin(t0));
                        Arc(centreX, centreY, rx, ry, t0, sweep, move: false);
                        break;
                    }

                case 'X' or 'Y':
                    {
                        // A quarter ellipse to the point, starting along x (X) or along y (Y).
                        if (!open)
                        {
                            MoveTo(currentX, currentY);
                        }

                        double x0 = currentX, y0 = currentY, x1 = v[0], y1 = v[1];
                        if (op.Command == 'X')
                        {
                            Curve(x0 + (Kappa * (x1 - x0)), y0, x1, y1 - (Kappa * (y1 - y0)), x1, y1);
                        }
                        else
                        {
                            Curve(x0, y0 + (Kappa * (y1 - y0)), x1 - (Kappa * (x1 - x0)), y1, x1, y1);
                        }

                        break;
                    }
            }
        }

        Finish();
        return outlines;
    }

    /// <summary>
    /// The value of enhanced geometry parameters and formulas (ODF 1.3 Part 3, 19.170): numbers, ?name for an equation, $n for
    /// a modifier, the names left, top, right, bottom, width, height, logwidth, logheight, xstretch, ystretch, hasfill,
    /// hasstroke and pi, the four operators, and the functions abs, sqrt, sin, cos, tan, atan, atan2, min, max and if.
    /// </summary>
    private sealed class Evaluator
    {
        /// <summary>The most formulas, parentheses and function calls may nest, equations calling equations included.</summary>
        private const int MaxDepth = 128;

        private readonly Dictionary<string, string> _formulas = new(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _values = new(StringComparer.Ordinal);
        private readonly HashSet<string> _evaluating = new(StringComparer.Ordinal);
        private readonly double[] _modifiers;
        private readonly double _left, _top, _width, _height, _logWidth, _logHeight, _xStretch, _yStretch;

        /// <summary>
        /// How deep the formulas nest now, across every equation an equation calls: one budget for the whole geometry, so that
        /// chained equations cannot multiply each formula's nesting.
        /// </summary>
        private int _depth;

        public Evaluator(XElement geometry, double x, double y, double w, double h, float widthPoints, float heightPoints)
        {
            foreach (XElement equation in geometry.Elements(DrawNs + "equation"))
            {
                if (equation.Attr(DrawNs, "name") is { } name && equation.Attr(DrawNs, "formula") is { } formula)
                {
                    _formulas.TryAdd(name, formula);
                }

                if (_formulas.Count > 10_000)
                {
                    throw new FormatException("The geometry has too many equations.");
                }
            }

            _modifiers = [.. Numbers(geometry.Attr(DrawNs, "modifiers") ?? "")];
            _left = x;
            _top = y;
            _width = w;
            _height = h;

            // The shape's size in 1/100 mm.
            _logWidth = widthPoints * 2540.0 / 72;
            _logHeight = heightPoints * 2540.0 / 72;
            _xStretch = OdfUnits.Number(geometry.Attr(DrawNs, "path-stretchpoint-x")) ?? 0;
            _yStretch = OdfUnits.Number(geometry.Attr(DrawNs, "path-stretchpoint-y")) ?? 0;
        }

        /// <summary>A path parameter's value: a number, ?name or $n.</summary>
        public double Value(string token)
        {
            if (token.StartsWith('?'))
            {
                return Equation(token[1..]);
            }

            if (token.StartsWith('$'))
            {
                return int.TryParse(token.AsSpan(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int index) && index >= 0 && index < _modifiers.Length ? _modifiers[index] : 0;
            }

            return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : Formula(token);
        }

        private double Equation(string name)
        {
            if (_values.TryGetValue(name, out double value))
            {
                return value;
            }

            if (!_formulas.TryGetValue(name, out string? formula) || !_evaluating.Add(name))
            {
                return 0;
            }

            try
            {
                value = Formula(formula);
            }
            finally
            {
                _evaluating.Remove(name);
            }

            if (!double.IsFinite(value))
            {
                value = 0;
            }

            _values[name] = value;
            return value;
        }

        private double Formula(string formula)
        {
            Parser parser = new(this, formula);
            double value = parser.Expression();
            return parser.AtEnd ? value : throw new FormatException($"The formula \"{formula}\" has more after its end.");
        }

        private double Name(string name) => name switch
        {
            "pi" => Math.PI,
            "left" => _left,
            "top" => _top,
            "right" => _left + _width,
            "bottom" => _top + _height,
            "width" => _width,
            "height" => _height,
            "logwidth" => _logWidth,
            "logheight" => _logHeight,
            "xstretch" => _xStretch,
            "ystretch" => _yStretch,
            "hasfill" or "hasstroke" => 1,
            _ => throw new FormatException($"The formula names \"{name}\"."),
        };

        /// <summary>A recursive descent parser over one formula.</summary>
        private sealed class Parser(Evaluator evaluator, string text)
        {
            private int _position;

            public bool AtEnd
            {
                get
                {
                    Skip();
                    return _position >= text.Length;
                }
            }

            public double Expression()
            {
                if (++evaluator._depth > MaxDepth)
                {
                    evaluator._depth--;
                    throw new FormatException("The formula nests too deep.");
                }

                try
                {
                    double value = Term();
                    while (true)
                    {
                        Skip();
                        if (Take('+'))
                        {
                            value += Term();
                        }
                        else if (Take('-'))
                        {
                            value -= Term();
                        }
                        else
                        {
                            return value;
                        }
                    }
                }
                finally
                {
                    evaluator._depth--;
                }
            }

            private double Term()
            {
                double value = Unary();
                while (true)
                {
                    Skip();
                    if (Take('*'))
                    {
                        value *= Unary();
                    }
                    else if (Take('/'))
                    {
                        double divisor = Unary();
                        value = divisor == 0 ? 0 : value / divisor;
                    }
                    else
                    {
                        return value;
                    }
                }
            }

            private double Unary()
            {
                // Signs in a loop, not by recursion: a formula of a million minus signs must not take a frame each.
                bool negate = false;
                while (true)
                {
                    Skip();
                    if (Take('-'))
                    {
                        negate = !negate;
                    }
                    else if (!Take('+'))
                    {
                        break;
                    }
                }

                double value = Primary();
                return negate ? -value : value;
            }

            private double Primary()
            {
                Skip();
                if (_position >= text.Length)
                {
                    throw new FormatException("The formula ends early.");
                }

                char c = text[_position];
                if (Take('('))
                {
                    double inner = Expression();
                    Expect(')');
                    return inner;
                }

                if (c is '?' or '$')
                {
                    int start = _position++;
                    while (_position < text.Length && (char.IsAsciiLetterOrDigit(text[_position]) || text[_position] == '_'))
                    {
                        _position++;
                    }

                    return evaluator.Value(text[start.._position]);
                }

                if (char.IsAsciiDigit(c) || c == '.')
                {
                    int start = _position;
                    while (_position < text.Length && (char.IsAsciiDigit(text[_position]) || text[_position] == '.'
                        || (text[_position] is 'e' or 'E' && _position + 1 < text.Length && (char.IsAsciiDigit(text[_position + 1]) || text[_position + 1] is '-' or '+'))
                        || (text[_position] is '-' or '+' && text[_position - 1] is 'e' or 'E')))
                    {
                        _position++;
                    }

                    return double.TryParse(text.AsSpan(start, _position - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : throw new FormatException("A bad number.");
                }

                if (char.IsAsciiLetter(c))
                {
                    int start = _position;
                    while (_position < text.Length && char.IsAsciiLetterOrDigit(text[_position]))
                    {
                        _position++;
                    }

                    string name = text[start.._position];
                    Skip();
                    if (!Take('('))
                    {
                        return evaluator.Name(name);
                    }

                    List<double> arguments = [];
                    Skip();
                    if (!Take(')'))
                    {
                        do
                        {
                            arguments.Add(Expression());
                            Skip();
                        }
                        while (Take(','));
                        Expect(')');
                    }

                    double Arg(int i) => i < arguments.Count ? arguments[i] : 0;
                    return name switch
                    {
                        "abs" => Math.Abs(Arg(0)),
                        "sqrt" => Math.Sqrt(Math.Max(0, Arg(0))),
                        "sin" => Math.Sin(Arg(0)),
                        "cos" => Math.Cos(Arg(0)),
                        "tan" => Math.Tan(Arg(0)),
                        "atan" => Math.Atan(Arg(0)),
                        "atan2" => Math.Atan2(Arg(0), Arg(1)),
                        "min" => Math.Min(Arg(0), Arg(1)),
                        "max" => Math.Max(Arg(0), Arg(1)),
                        "if" => Arg(0) > 0 ? Arg(1) : Arg(2),
                        _ => throw new FormatException($"The formula calls \"{name}\"."),
                    };
                }

                throw new FormatException($"The formula holds '{c}'.");
            }

            private void Skip()
            {
                while (_position < text.Length && char.IsWhiteSpace(text[_position]))
                {
                    _position++;
                }
            }

            private bool Take(char c)
            {
                if (_position < text.Length && text[_position] == c)
                {
                    _position++;
                    return true;
                }

                return false;
            }

            private void Expect(char c)
            {
                Skip();
                if (!Take(c))
                {
                    throw new FormatException($"The formula lacks '{c}'.");
                }
            }
        }
    }
}
