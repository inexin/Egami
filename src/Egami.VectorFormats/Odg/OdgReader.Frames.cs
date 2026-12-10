using System.Numerics;
using System.Xml.Linq;

using Egami.Drawing;
using Egami.VectorFormats.Odf;

using static Egami.VectorFormats.Odf.OdfNames;

namespace Egami.VectorFormats.Odg;

/// <summary>Frames (pictures, text boxes, embedded objects) and measure lines.</summary>
internal sealed partial class OdgReader
{
    private OdgShape? Frame(XElement frame, int scope)
    {
        (Matrix3x2 transform, float w, float h) = Place(frame);
        IReadOnlyDictionary<XName, string> graphic = Graphic(frame, scope);
        OdgShape shape = NewShape(frame, scope, transform, w, h, open: false);
        RectF box = shape.Box;
        shape.Outlines.Add(new OdgOutline(Path.Rect(box), true, true));

        XElement? textBox = frame.Element(DrawNs + "text-box");
        XElement? embedded = frame.Element(DrawNs + "object") ?? frame.Element(DrawNs + "object-ole");

        // A frame may hold several pictures, best first (an SVG, then a PNG of it): the first one that reads is drawn.
        foreach (XElement image in frame.Elements(DrawNs + "image"))
        {
            if (Picture(image) is { } picture)
            {
                shape.Picture = PictureLook(picture, graphic, box);
                break;
            }
        }

        if (shape.Picture is null && embedded is not null)
        {
            _report.Warn("Odg.ObjectSkipped", "An embedded object has no picture of it in the file; it is left out.");
        }

        if (frame.Element(DrawNs + "plugin") is not null && shape.Picture is null)
        {
            _report.Warn("Odg.MediaSkipped", "Media (draw:plugin) without a picture of it is left out.");
        }

        if (frame.Element(TableNs + "table") is not null)
        {
            _report.Warn("Odg.TableSkipped", "Tables in drawings are not drawn; they are left out.");
        }

        if (frame.Element(DrawNs + "floating-frame") is not null)
        {
            _report.Warn("Odg.FloatingFrameSkipped", "Floating frames (linked documents) are not drawn; they are left out.");
        }

        if (textBox is not null)
        {
            shape.Text = Text(textBox, scope, box, frame);
        }

        if (shape.Picture is null && shape.Text is null && shape.Fill is null && shape.Stroke is null)
        {
            return null;
        }

        return shape;
    }

    /// <summary>How a frame's picture is drawn: its crop (fo:clip), opacity, mirroring and colour mode.</summary>
    private OdgPictureLook PictureLook(OdgPicture picture, IReadOnlyDictionary<XName, string> graphic, RectF box)
    {
        RectF? crop = null;
        if (graphic.Get(FoNs, "clip") is { } clip && clip.StartsWith("rect(", StringComparison.Ordinal) && clip.EndsWith(')'))
        {
            // rect(top, right, bottom, left), lengths cut off the picture's own size.
            string[] parts = clip[5..^1].Split([',', ' '], StringSplitOptions.RemoveEmptyEntries);
            Vector2 size = picture.Size;
            if (parts.Length == 4 && size.X > 0 && size.Y > 0)
            {
                double top = OdfUnits.Length(parts[0]) ?? 0, right = OdfUnits.Length(parts[1]) ?? 0, bottom = OdfUnits.Length(parts[2]) ?? 0, left = OdfUnits.Length(parts[3]) ?? 0;
                if (top != 0 || right != 0 || bottom != 0 || left != 0)
                {
                    float l = (float)(left / size.X), t = (float)(top / size.Y);
                    float r = (float)(1 - (right / size.X)), b = (float)(1 - (bottom / size.Y));
                    if (r > l && b > t && float.IsFinite(l + t + r + b))
                    {
                        crop = RectF.FromEdges(l, t, r, b);
                    }
                }
            }
        }

        float opacity = (float)Math.Clamp((OdfUnits.Percent(graphic.Get(DrawNs, "image-opacity")) ?? 100) / 100, 0, 1);
        string mirror = graphic.Get(StyleNs, "mirror") ?? "none";
        OdgColorMode mode = graphic.Get(DrawNs, "color-mode") switch
        {
            "greyscale" => OdgColorMode.Greyscale,
            "mono" => OdgColorMode.Mono,
            "watermark" => OdgColorMode.Watermark,
            _ => OdgColorMode.Standard,
        };

        foreach (string adjustment in (string[])["luminance", "contrast", "red", "green", "blue"])
        {
            if (OdfUnits.Percent(graphic.Get(DrawNs, adjustment)) is { } value && value != 0)
            {
                _report.Warn("Odg.PictureAdjustment", $"Picture adjustments (draw:{adjustment}) are not applied; the picture is drawn as stored.");
            }
        }

        if (OdfUnits.Percent(graphic.Get(DrawNs, "gamma")) is { } gamma && gamma != 100)
        {
            _report.Warn("Odg.PictureAdjustment", "Picture adjustments (draw:gamma) are not applied; the picture is drawn as stored.");
        }

        return new OdgPictureLook(picture, box, crop, opacity, mirror.Contains("horizontal", StringComparison.Ordinal), mirror.Contains("vertical", StringComparison.Ordinal), mode);
    }

    /// <summary>
    /// A measure line (draw:measure): the measured points, guides from them, the dimension line between the guides with the
    /// style's markers, and its text along the line.
    /// </summary>
    private OdgItem? Measure(XElement element, int scope)
    {
        Vector2 a = new((float)(OdfUnits.Length(element.Attr(SvgNs, "x1")) ?? 0), (float)(OdfUnits.Length(element.Attr(SvgNs, "y1")) ?? 0));
        Vector2 b = new((float)(OdfUnits.Length(element.Attr(SvgNs, "x2")) ?? 0), (float)(OdfUnits.Length(element.Attr(SvgNs, "y2")) ?? 0));
        Vector2 along = b - a;
        float length = along.Length();
        if (!(length > 0) || !float.IsFinite(length))
        {
            return null;
        }

        IReadOnlyDictionary<XName, string> graphic = Graphic(element, scope);
        Vector2 dir = along / length;

        // The dimension line sits draw:line-distance from the points, on the side away from the page's top for a positive value.
        Vector2 normal = new(dir.Y, -dir.X);
        float distance = (float)(graphic.Length(DrawNs, "line-distance") ?? (0.8 * 72 / 2.54));
        float overhang = (float)(graphic.Length(DrawNs, "guide-overhang") ?? (0.2 * 72 / 2.54));
        float guideGap = (float)(graphic.Length(DrawNs, "guide-distance") ?? (0.1 * 72 / 2.54));
        Vector2 offset = normal * distance;
        Vector2 la = a + offset, lb = b + offset;

        // The dimension line is an open line with the style's markers; the guides go with it unfilled.
        OdgShape shape = NewShape(element, scope, Matrix3x2.Identity, 0, 0, open: true);
        shape.Outlines.Add(new OdgOutline(Path.Line(la, lb), false, true));
        Vector2 guide = distance >= 0 ? normal : -normal;
        float sign = MathF.Sign(distance) == 0 ? 1 : 1;
        shape.Guides =
        [
            Path.Line(a + (guide * guideGap * sign), la + (guide * overhang)),
            Path.Line(b + (guide * guideGap * sign), lb + (guide * overhang)),
        ];

        // The text runs along the dimension line, above it, in a box as long as the line.
        float angle = MathF.Atan2(dir.Y, dir.X);
        if (angle > MathF.PI / 2 || angle <= -MathF.PI / 2)
        {
            // Text is never upside down: a line drawn right to left reads left to right.
            (la, lb) = (lb, la);
            angle += angle > 0 ? -MathF.PI : MathF.PI;
        }

        Vector2 up = new(MathF.Sin(angle), -MathF.Cos(angle));
        float boxHeight = 200;
        Matrix3x2 textPlace = Matrix3x2.CreateRotation(angle) * Matrix3x2.CreateTranslation(la + (up * boxHeight));
        OdgText? text = Text(element, scope, new RectF(0, 0, length, boxHeight));
        if (text is not null)
        {
            text.VerticalAlign = "bottom";
            text.HorizontalAlign = "center";
            OdgShape label = new() { Transform = textPlace, Box = new RectF(0, 0, length, boxHeight), Text = text };
            OdgGroup group = new();
            group.Items.Add(shape);
            group.Items.Add(label);
            return group;
        }

        return shape;
    }
}
