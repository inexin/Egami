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

    /// <summary>The cue's full ASS tags, or <see langword="null"/> when its spans say everything.</summary>
    public AssOverrides? Overrides { get; private set; }

    /// <summary>Finds a style by name for <c>\r</c> (<see langword="null"/>: the cue's own).</summary>
    public Func<string?, SubtitleStyle>? StyleOf { get; private set; }

    /// <summary>The spans' looks and the event's tags the layout was made with, and the ones evaluated for this frame.</summary>
    public AssLook[]? Looks { get; private set; }

    public AssEvent? Event { get; private set; }

    public AssLook[]? Next { get; private set; }

    public AssEvent? NextEvent { get; private set; }

    /// <summary>Whether <see cref="Looks"/> holds the tags evaluated at some time.</summary>
    public bool Evaluated { get; set; }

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

    /// <summary>Gives the cue its full ASS tags, with room for its looks evaluated frame by frame.</summary>
    public void Advanced(AssOverrides overrides, Func<string?, SubtitleStyle> styleOf)
    {
        Overrides = overrides;
        StyleOf = styleOf;
        Looks = new AssLook[overrides.Count];
        Next = new AssLook[overrides.Count];
        for (int i = 0; i < overrides.Count; i++)
        {
            Looks[i] = new AssLook();
            Next[i] = new AssLook();
        }

        Event = new AssEvent();
        NextEvent = new AssEvent();
    }

    /// <summary>Whether the looks evaluated for this frame are the ones the layout was made with.</summary>
    public bool LooksSame()
    {
        for (int i = 0; i < Looks!.Length; i++)
        {
            if (!Looks[i].Same(Next![i]))
            {
                return false;
            }
        }

        return Event!.Same(NextEvent!);
    }

    /// <summary>Makes the looks evaluated for this frame the ones to lay out with.</summary>
    public void SwapLooks()
    {
        (Looks, Next) = (Next, Looks);
        (Event, NextEvent) = (NextEvent, Event);
    }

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
        Evaluated = false;
    }
}
