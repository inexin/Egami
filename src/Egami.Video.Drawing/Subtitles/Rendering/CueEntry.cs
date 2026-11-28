using System.Numerics;

using Egami.Drawing;

namespace Egami.Video.Subtitles.Rendering;

/// <summary>
/// A cue the renderer draws: its place in the file and on the clock, its timed tags, and while it shows its layout, where
/// placement put it and its drawing there.
/// </summary>
internal sealed class CueEntry(SubtitleCue cue, int order, long start, long end)
{
    public SubtitleCue Cue { get; } = cue;

    public int Order { get; } = order;

    public long Start { get; } = start;

    public long End { get; } = end;

    /// <summary>The cue's <c>\move</c>, or <see langword="null"/>.</summary>
    public AssMove? Move { get; init; }

    /// <summary>The cue's <c>\fad</c> or <c>\fade</c>, or <see langword="null"/>.</summary>
    public AssFade? Fade { get; init; }

    /// <summary>The WebVTT region the cue shows in, or <see langword="null"/>.</summary>
    public SubtitleRegion? Region { get; init; }

    public long Seen { get; set; }

    /// <summary>Whether <see cref="Laid"/> is the cue's layout for the current frame size.</summary>
    public bool IsLaid { get; set; }

    public LaidCue? Laid { get; set; }

    /// <summary>The alignment's row: 0 bottom, 1 middle, 2 top.</summary>
    public int Row { get; set; }

    /// <summary>Where placement moved the layout to this frame, and what it cut it to.</summary>
    public Vector2 Offset { get; set; }

    public RectF? Clip { get; set; }

    /// <summary>Whether placement left the cue out (a WebVTT cue with no room).</summary>
    public bool Hidden { get; set; }

    /// <summary>Whether a WebVTT cue has its place for as long as it shows.</summary>
    public bool Placed { get; set; }

    /// <summary>The collision rectangle libass fixed the cue at when it first showed, or <see langword="null"/>.</summary>
    public CueRect? Fixed { get; set; }

    /// <summary>How far collision stacking moves the cue down (negative: up).</summary>
    public int Shift { get; set; }

    public bool Rendered { get; set; }

    public Vector2 RenderedOffset { get; set; }

    public RectF? RenderedClip { get; set; }

    public CueImage? Image { get; set; }

    /// <summary>How opaque the cue is this frame, 0 to 255 (<c>\fad</c>).</summary>
    public int Opacity { get; set; } = 255;

    /// <summary>Whether collision stacking moves the cue: not when it has a position of its own.</summary>
    public bool Collides => Cue.Position is null && Move is null;

    /// <summary>Drops the layout and drawing of a cue that stopped showing; libass keeps its collision place.</summary>
    public void Release()
    {
        Image = null;
        Laid = null;
        IsLaid = false;
        Rendered = false;
        Placed = false;
        Hidden = false;
    }

    /// <summary>Forgets everything that depends on the frame size.</summary>
    public void Reset()
    {
        Release();
        Fixed = null;
        Shift = 0;
    }
}
