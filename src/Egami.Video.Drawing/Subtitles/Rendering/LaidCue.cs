using System.Numerics;

using Egami.Drawing;
using Egami.Pixels;

using Path = Egami.Drawing.Path;

namespace Egami.Video.Subtitles.Rendering;

/// <summary>
/// Where a cue is laid out, when not by its alignment and margins: <see cref="Anchor"/> for ASS's <c>\pos</c> and
/// <c>\move</c> (the alignment's point of the text, in frame pixels), or a WebVTT cue box (<see cref="BoxLeft"/> and
/// <see cref="BoxWidth"/>, with the lines aligned in it by <see cref="Column"/>: 0 left, 1 center, 2 right).
/// </summary>
internal readonly record struct CueFrame(Vector2? Anchor = null, float BoxLeft = 0, float? BoxWidth = null, int? Column = null);

/// <summary>A rectangle in whole pixels, as libass finds collisions with.</summary>
internal readonly record struct CueRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;

    public int Bottom => Top + Height;
}

/// <summary>
/// A cue laid out for one frame size: the shapes to draw and their colors, the area they reach, and the boxes placement
/// works with (the text's block, each line's box, libass's collision rectangle). Moving it moves all of them.
/// </summary>
internal sealed class LaidCue(SubtitleStyle style, List<(Path Path, Rgba8 Color)> fills, Path outline, Path boxes, RectF area, bool isBox, float border, float borderX, float shadow, float shadowX)
{
    public SubtitleStyle Style { get; } = style;

    public List<(Path Path, Rgba8 Color)> Fills { get; } = fills;

    public Path Outline { get; } = outline;

    public Path Boxes { get; } = boxes;

    /// <summary>Everything drawn, outlines, boxes and shadows included, with a margin.</summary>
    public RectF Area { get; } = area;

    public bool IsBox { get; } = isBox;

    public float Border { get; } = border;

    public float BorderX { get; } = borderX;

    public float Shadow { get; } = shadow;

    public float ShadowX { get; } = shadowX;

    /// <summary>The lines' boxes together: from the leftmost line's start to the rightmost's end, the first line's top to the last's bottom.</summary>
    public RectF Block { get; init; }

    /// <summary>Each line's box, empty lines included.</summary>
    public List<RectF> LineBoxes { get; init; } = [];

    /// <summary>libass's rectangle for collision stacking.</summary>
    public CueRect Collision { get; init; }

    /// <summary>The groups of an event with full ASS (per-glyph colors, blur, karaoke, 3D transforms), drawn instead of <see cref="Fills"/>.</summary>
    public List<CueGroup>? Groups { get; init; }

    /// <summary>Whether BorderStyle 3's box is drawn in the outline color: not at Outline 0, where libass draws its shadow alone.</summary>
    public bool BoxOutlined { get; init; } = true;

    /// <summary>BorderStyle 3's box color, for an event with full ASS.</summary>
    public Rgba8 BoxColor { get; init; }

    /// <summary>BorderStyle 3's box shadow color, for an event with full ASS.</summary>
    public Rgba8 BoxShadowColor { get; init; }

    /// <summary>BorderStyle 3's box shadow offset, for an event with full ASS.</summary>
    public Vector2 BoxShadow { get; init; }

    /// <summary>The event's rectangle <c>\clip</c> or <c>\iclip</c> in frame pixels.</summary>
    public RectF? ClipRect { get; init; }

    /// <summary>The event's vector <c>\clip</c> or <c>\iclip</c> in frame pixels.</summary>
    public Path? ClipPath { get; init; }

    /// <summary>Whether the clip keeps what is outside it (<c>\iclip</c>).</summary>
    public bool ClipInverse { get; init; }

    /// <summary>The first line's height: the step WebVTT moves cues by.</summary>
    public float Step => LineBoxes.Count > 0 ? LineBoxes[0].Height : 0;
}
