using System.Numerics;

using Egami.Drawing;
using Egami.Fonts.Layout;
using Egami.Pixels;

namespace Egami.VectorFormats.Odg;

/// <summary>Something a page draws: a shape or a group, on a layer.</summary>
internal abstract class OdgItem
{
    /// <summary>Gets or sets the layer the item is on (draw:layer), or null for the default layer.</summary>
    public string? Layer { get; set; }

    /// <summary>Gets or sets a value indicating whether the item, or one in it, has a field a page fills in.</summary>
    public bool HasFields { get; set; }
}

/// <summary>A group of items (draw:g, draw:a), drawn in order.</summary>
internal sealed class OdgGroup : OdgItem
{
    public List<OdgItem> Items { get; } = [];

    /// <summary>Gets or sets the area the group's items are clipped to, in page points, or null.</summary>
    public Path? Clip { get; set; }
}

/// <summary>
/// A shape read and resolved: its outline in its own box, the transform that places the box on the page, how it is filled,
/// stroked and shadowed, and its picture and text. Drawing it needs no more of the file.
/// </summary>
internal sealed class OdgShape : OdgItem
{
    /// <summary>Gets or sets the transform from the shape's box (from (0, 0)) to the page, in points.</summary>
    public Matrix3x2 Transform { get; set; } = Matrix3x2.Identity;

    /// <summary>Gets or sets the shape's box: (0, 0) to its width and height in points.</summary>
    public RectF Box { get; set; }

    /// <summary>Gets the parts of the outline.</summary>
    public List<OdgOutline> Outlines { get; } = [];

    /// <summary>Gets or sets a value indicating whether the outline is an open line, which markers end.</summary>
    public bool Open { get; set; }

    /// <summary>Gets or sets the fill, or null for none.</summary>
    public OdgFillLook? Fill { get; set; }

    /// <summary>Gets or sets the stroke, or null for none.</summary>
    public OdgStroke? Stroke { get; set; }

    /// <summary>Gets or sets the shadow, or null for none.</summary>
    public OdgShadow? Shadow { get; set; }

    /// <summary>Gets or sets the glow (LibreOffice's extension), or null for none.</summary>
    public OdgGlow? Glow { get; set; }

    /// <summary>Gets or sets the picture the shape shows, or null.</summary>
    public OdgPictureLook? Picture { get; set; }

    /// <summary>Gets or sets the text, or null.</summary>
    public OdgText? Text { get; set; }

    /// <summary>Gets or sets a value indicating whether the stroke is drawn behind the fill (CorelDRAW's behind fill).</summary>
    public bool StrokeBehind { get; set; }

    /// <summary>Gets or sets extra lines drawn with the stroke but never filled, such as a measure's guides.</summary>
    public List<Path>? Guides { get; set; }

    /// <summary>A copy of the shape with another text.</summary>
    public OdgShape With(OdgText text)
    {
        OdgShape copy = (OdgShape)MemberwiseClone();
        copy.Text = text;
        return copy;
    }
}

/// <summary>A fill and its opacity: uniform, or a transparency gradient.</summary>
internal sealed record OdgFillLook(OdgFill Fill, float Opacity, OdgGradient? Transparency);

/// <summary>What fills a shape.</summary>
internal abstract record OdgFill;

/// <summary>A solid colour.</summary>
internal sealed record OdgSolidFill(RgbaF32 Color) : OdgFill;

/// <summary>A gradient (draw:gradient).</summary>
internal sealed record OdgGradientFill(OdgGradient Gradient) : OdgFill;

/// <summary>A hatch (draw:hatch): lines of a colour at a distance and angle, one, two or three directions, over an optional background.</summary>
internal sealed record OdgHatchFill(RgbaF32 Color, float Distance, float Angle, int Directions, RgbaF32? Background) : OdgFill;

/// <summary>A bitmap fill: a picture stretched, tiled or placed once.</summary>
internal sealed record OdgBitmapFill(OdgPicture Picture, OdgBitmapMode Mode, Vector2? Size, bool SizeIsPercent, Vector2 RefPoint, Vector2 Offset, Vector2 TileOffset) : OdgFill;

/// <summary>How a bitmap fill is laid out (style:repeat).</summary>
internal enum OdgBitmapMode
{
    Repeat,
    Stretch,
    NoRepeat,
}

/// <summary>
/// A gradient as ODF gives it: its style (linear, axial, radial, ellipsoid, square, rectangular), the stops from start to
/// end (two, or more with ODF 1.3's and LibreOffice's multi-colour stops), the angle in degrees, the border and centre as
/// shares of the box, and the number of steps (0 for smooth).
/// </summary>
internal sealed record OdgGradient(string Style, GradientStop[] Stops, float Angle, float Border, float CenterX, float CenterY, int Steps);

/// <summary>A stroke.</summary>
internal sealed record OdgStroke(RgbaF32 Color, float Width, LineCap Cap, LineJoin Join, DashPattern? Dash, OdgMarker? Start, OdgMarker? End);

/// <summary>A line end (draw:marker): its outline with the tip at (0, 0) pointing towards negative y, its width, and whether its centre sits on the line's end.</summary>
internal sealed record OdgMarker(Path Shape, float Width, float Length, bool Center);

/// <summary>A shadow: its offset, colour (with its opacity) and blur radius in points.</summary>
internal sealed record OdgShadow(Vector2 Offset, RgbaF32 Color, float Blur);

/// <summary>A glow around the outline: its radius in points and colour (with its opacity).</summary>
internal sealed record OdgGlow(float Radius, RgbaF32 Color);

/// <summary>A picture in a shape: where it goes in the box, the part of the picture shown, and how it is drawn.</summary>
internal sealed record OdgPictureLook(OdgPicture Picture, RectF Destination, RectF? Crop, float Opacity, bool MirrorX, bool MirrorY, OdgColorMode Mode);

/// <summary>A picture's colour mode (draw:color-mode).</summary>
internal enum OdgColorMode
{
    Standard,
    Greyscale,
    Mono,
    Watermark,
}

/// <summary>The text of a shape, and where it goes.</summary>
internal sealed class OdgText
{
    public List<OdgParagraph> Paragraphs { get; private set; } = [];

    /// <summary>A copy of the text with other paragraphs.</summary>
    public OdgText With(List<OdgParagraph> paragraphs)
    {
        OdgText copy = (OdgText)MemberwiseClone();
        copy.Paragraphs = paragraphs;
        return copy;
    }

    /// <summary>Gets or sets the text area in the shape's box, padding taken off.</summary>
    public RectF Area { get; set; }

    /// <summary>Gets or sets the vertical anchor: top, middle, bottom or justify; or baseline, the first line's baseline at the area's top (CorelDRAW's artistic text).</summary>
    public string VerticalAlign { get; set; } = "top";

    /// <summary>Gets or sets the horizontal anchor of the text block: left, center, right or justify (the whole width).</summary>
    public string HorizontalAlign { get; set; } = "justify";

    /// <summary>Gets or sets a value indicating whether lines wrap at the area's width.</summary>
    public bool Wrap { get; set; } = true;

    /// <summary>Gets or sets the clockwise rotation of the text about the area's centre, in degrees.</summary>
    public float Rotation { get; set; }

    /// <summary>
    /// Gets or sets, for text fitted to a path (CorelDRAW), each character's place: its shift from where one straight line would
    /// put it, in points with y up, and its counter-clockwise rotation in radians. Null for text laid out in lines.
    /// </summary>
    public List<OdgCharacterPlace>? Places { get; set; }
}

/// <summary>Where a character of fitted text goes: shifted from its place on a straight line (points, y up) and turned (radians, counter-clockwise).</summary>
internal readonly record struct OdgCharacterPlace(float X, float Y, float Rotation);

/// <summary>A paragraph: its runs and its layout.</summary>
internal sealed class OdgParagraph
{
    public List<OdgRun> Runs { get; private set; } = [];

    /// <summary>A copy of the paragraph with other runs.</summary>
    public OdgParagraph With(List<OdgRun> runs)
    {
        OdgParagraph copy = (OdgParagraph)MemberwiseClone();
        copy.Runs = runs;
        return copy;
    }

    public required OdgRunStyle Style { get; init; }

    /// <summary>
    /// Gets a value indicating whether the paragraph's own style is the least a line is tall (CorelDRAW), rather than its first
    /// run's (LibreOffice).
    /// </summary>
    public bool StyleSetsLines { get; init; }

    public TextAlign Align { get; set; } = TextAlign.Start;

    public float MarginLeft { get; set; }

    public float MarginRight { get; set; }

    public float Indent { get; set; }

    public float SpaceBefore { get; set; }

    public float SpaceAfter { get; set; }

    /// <summary>Gets or sets a fixed line height in points, or null.</summary>
    public float? LineFixed { get; set; }

    /// <summary>
    /// Gets or sets the line height as a multiple of the font's own line height (its ascent and descent), or null; used when
    /// <see cref="LineFixed"/> is not set.
    /// </summary>
    public float? LineProportional { get; set; }

    /// <summary>Gets or sets the distance between default tab stops in points, or null for tabs of eight spaces.</summary>
    public float? TabInterval { get; set; }

    /// <summary>Gets or sets a minimum line height in points, or null.</summary>
    public float? LineAtLeast { get; set; }

    /// <summary>Gets or sets extra space between lines in points (style:line-spacing).</summary>
    public float LineSpacing { get; set; }

    /// <summary>Gets or sets the bullet or number of a list item, or null.</summary>
    public string? Label { get; set; }

    /// <summary>Gets or sets the style of the label.</summary>
    public OdgRunStyle? LabelStyle { get; set; }

    /// <summary>Gets or sets where the label starts, from the area's left edge.</summary>
    public float LabelIndent { get; set; }
}

/// <summary>
/// A run of text in one style. A field's text depends on the page it is shown on: the run holds the text the file saved until
/// the page puts in its own.
/// </summary>
internal sealed record OdgRun(string Text, OdgRunStyle Style, OdgField Field = OdgField.None, string? NumberFormat = null);

/// <summary>What a page's fields show: its number, the number of pages and its name.</summary>
internal sealed record OdgPageFields(int Number, int Count, string Name, string? NumberFormat = null)
{
    /// <summary>The text a run shows on the page.</summary>
    public string Value(OdgRun run) => run.Field switch
    {
        // A page number without a format of its own takes its page layout's.
        OdgField.PageNumber => Written(Number, run.NumberFormat ?? NumberFormat),
        OdgField.PageCount => Written(Count, run.NumberFormat),
        OdgField.PageName when Name.Length > 0 => Name,
        _ => run.Text,
    };

    // A number in a format; none where the format is empty, as for a list.
    private static string Written(int number, string? format) => format?.Length == 0 ? "" : OdgReader.Numeral(number, format ?? "1");

    /// <summary>The item with the page's values in its fields: a copy of what holds one, else the item itself.</summary>
    public OdgItem Fill(OdgItem item)
    {
        if (item.HasFields && item is OdgGroup group)
        {
            OdgGroup copy = new() { Layer = group.Layer, Clip = group.Clip };
            copy.Items.AddRange(group.Items.Select(Fill));
            return copy;
        }

        return item.HasFields && item is OdgShape { Text: { } text } shape
            ? shape.With(text.With([.. text.Paragraphs.Select(p => p.With([.. p.Runs.Select(r => r with { Text = Value(r) })]))]))
            : item;
    }
}

/// <summary>A field that shows something of the page.</summary>
internal enum OdgField
{
    None,
    PageNumber,
    PageCount,
    PageName,
}

/// <summary>A run's formatting, resolved.</summary>
internal sealed record OdgRunStyle(
    string Family,
    float Size,
    int Weight,
    bool Italic,
    RgbaF32 Color,
    TextDecorationLines Lines,
    TextDecorationStyle LineStyle,
    float Rise,
    float LetterSpacing,
    RgbaF32? Highlight,
    bool Shadow,
    bool Kerning = false,
    float TextScale = 1,
    OdgStroke? Outline = null);
