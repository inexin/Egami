using System.Numerics;

using Egami.Drawing;

namespace Egami.Video.Subtitles.Rendering;

/// <summary>
/// Places WebVTT cues as W3C WebVTT's rules for updating the display do (section 7.2) for horizontal cues: the cue box from
/// the position, position alignment and size settings, the line setting as whole lines (snap-to-lines) or a percentage, and
/// cues moved so they do not overlap the cues already shown; and cues in regions, stacked from the region's bottom, cut to
/// it, and scrolled up over 0.433 s when the region has <c>scroll:up</c>.
/// </summary>
internal static class WebVttPlacement
{
    /// <summary>How long a region's lines take to scroll up, in nanoseconds.</summary>
    private const long ScrollTime = 433_000_000;

    /// <summary>The box a cue's lines wrap to and align in: the cue box, or its region's box.</summary>
    public static CueFrame FrameOf(SubtitleCue cue, SubtitleRegion? region, int width, int height)
    {
        WebVttCueSettings settings = cue.WebVtt ?? new WebVttCueSettings();
        bool rtl = IsRightToLeft(cue);
        int column = settings.Align switch
        {
            WebVttAlign.Left => 0,
            WebVttAlign.Right => 2,
            WebVttAlign.Start => rtl ? 2 : 0,
            WebVttAlign.End => rtl ? 0 : 2,
            _ => 1,
        };

        if (region is not null)
        {
            RectF box = RegionBox(region, width, height);
            return new CueFrame(BoxLeft: box.X, BoxWidth: box.Width, Column: column);
        }

        double position = settings.Position ?? settings.Align switch
        {
            WebVttAlign.Left => 0,
            WebVttAlign.Right => 100,
            _ => 50,
        };
        WebVttPositionAlign positionAlign = settings.PositionAlign != WebVttPositionAlign.Auto ? settings.PositionAlign : settings.Align switch
        {
            WebVttAlign.Left => WebVttPositionAlign.LineLeft,
            WebVttAlign.Right => WebVttPositionAlign.LineRight,
            WebVttAlign.Start => rtl ? WebVttPositionAlign.LineRight : WebVttPositionAlign.LineLeft,
            WebVttAlign.End => rtl ? WebVttPositionAlign.LineLeft : WebVttPositionAlign.LineRight,
            _ => WebVttPositionAlign.Center,
        };
        double maximum = positionAlign switch
        {
            WebVttPositionAlign.LineLeft => 100 - position,
            WebVttPositionAlign.LineRight => position,
            _ => position <= 50 ? position * 2 : (100 - position) * 2,
        };
        double size = Math.Max(0, Math.Min(settings.Size, maximum));
        double x = positionAlign switch
        {
            WebVttPositionAlign.LineLeft => position,
            WebVttPositionAlign.LineRight => position - size,
            _ => position - (size / 2),
        };
        return new CueFrame(BoxLeft: (float)(x * width / 100), BoxWidth: (float)(size * width / 100), Column: column);
    }

    /// <summary>A region's box: its width, its lines at 6% of the frame's height each, placed by its two anchors.</summary>
    public static RectF RegionBox(SubtitleRegion region, int width, int height)
    {
        double w = Math.Clamp(region.Width, 0, 100) * width / 100;
        double h = Math.Clamp(region.Lines, 0, 1000) * 0.06 * height;
        double left = (region.ViewportAnchorX * width / 100) - (region.RegionAnchorX * w / 100);
        double top = (region.ViewportAnchorY * height / 100) - (region.RegionAnchorY * h / 100);
        return new RectF((float)left, (float)top, (float)w, (float)h);
    }

    /// <summary>
    /// Places the cues showing, in text track cue order (<paramref name="cues"/>): a cue already placed keeps its place while
    /// it shows, as its boxes are the display state the rules keep.
    /// </summary>
    public static void Place(List<CueEntry> cues, long time, int width, int height, List<RectF> output)
    {
        output.Clear();
        foreach (CueEntry entry in cues)
        {
            if (entry.Region is not null || entry.Laid is not LaidCue laid)
            {
                continue;
            }

            if (!entry.Placed)
            {
                entry.Placed = true;
                entry.Clip = null;
                float? dy = entry.Cue.WebVtt is { SnapToLines: false } settings
                    ? Percent(laid, settings, width, height, output)
                    : Snapped(laid, entry.Cue.WebVtt?.Line ?? -1, width, height, output);
                entry.Hidden = dy is null;
                entry.Offset = new Vector2(0, dy ?? 0);
            }

            if (!entry.Hidden)
            {
                foreach (RectF box in laid.LineBoxes)
                {
                    output.Add(Moved(box, entry.Offset.Y));
                }
            }
        }

        // Regions: each cue under the one before, the last at the region's bottom; lines that do not fit are cut.
        for (int i = 0; i < cues.Count; i++)
        {
            SubtitleRegion? region = cues[i].Region;
            if (region is null || IsDone(cues, i, region))
            {
                continue;
            }

            RectF box = RegionBox(region, width, height);
            float total = 0, scroll = 0;
            bool first = true;
            for (int j = i; j < cues.Count; j++)
            {
                CueEntry entry = cues[j];
                if (!ReferenceEquals(entry.Region, region) || entry.Laid is not LaidCue laid)
                {
                    continue;
                }

                total += laid.Block.Height;
                long since = time - entry.Start;
                if (region.ScrollUp && !first && since < ScrollTime)
                {
                    // The lines before it are still moving up to make room for it.
                    scroll += laid.Block.Height * (float)(1 - Ease((double)since / ScrollTime));
                }

                first = false;
            }

            float y = box.Bottom - total + scroll;
            for (int j = i; j < cues.Count; j++)
            {
                CueEntry entry = cues[j];
                if (!ReferenceEquals(entry.Region, region) || entry.Laid is not LaidCue laid)
                {
                    continue;
                }

                entry.Placed = true;
                entry.Hidden = false;
                entry.Offset = new Vector2(0, y - laid.Block.Y);
                entry.Clip = box;
                y += laid.Block.Height;
            }
        }
    }

    /// <summary>Whether an earlier cue in the list is in the same region, so the region was placed with it.</summary>
    private static bool IsDone(List<CueEntry> cues, int index, SubtitleRegion region)
    {
        for (int i = 0; i < index; i++)
        {
            if (ReferenceEquals(cues[i].Region, region) && cues[i].Laid is not null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Snap-to-lines: the cue moves by whole lines (its first line's height) from the top for a line of 0 or more, from the
    /// bottom for a negative one, then on by a line at a time while it overlaps the cues shown or leaves the frame; at the
    /// frame's edge it tries the other way once, and is not shown when that fails too.
    /// </summary>
    private static float? Snapped(LaidCue laid, double line, int width, int height, List<RectF> output)
    {
        float step = laid.Step;
        if (!(step > 0))
        {
            return 0;
        }

        double rounded = Math.Floor(line + 0.5);
        double position = step * rounded;
        if (rounded < 0)
        {
            position += height;
            step = -step;
        }

        float specified = (float)Math.Clamp(position, -1e7, 1e7), dy = specified;
        bool switched = false;
        int limit = (int)Math.Min(100_000, (2 * ((height / Math.Abs(step)) + laid.LineBoxes.Count)) + 8);
        for (int i = 0; i < limit; i++)
        {
            if (!Overlaps(laid, 0, dy, output) && Inside(laid, dy, width, height))
            {
                return dy;
            }

            dy += step;
            if ((step < 0 && laid.Block.Y + dy < 0) || (step > 0 && laid.Block.Bottom + dy > height))
            {
                if (switched)
                {
                    return null;
                }

                switched = true;
                dy = specified;
                step = -step;
            }
        }

        return null;
    }

    /// <summary>
    /// A line setting as a percentage of the frame's height, which the line alignment puts the cue's top, middle or bottom at;
    /// when the cue overlaps the cues shown or leaves the frame, the nearest place where it does neither, the highest of two
    /// as near, and where it was when there is none.
    /// </summary>
    private static float Percent(LaidCue laid, WebVttCueSettings settings, int width, int height, List<RectF> output)
    {
        double line = settings.Line is double l && l is >= 0 and <= 100 ? l : 100;
        float top = (float)(line * height / 100);
        float h = laid.Block.Height;
        top -= settings.LineAlign switch
        {
            WebVttLineAlign.Center => h / 2,
            WebVttLineAlign.End => h,
            _ => 0,
        };
        float dy = top - laid.Block.Y;
        if (!Overlaps(laid, 0, dy, output) && Inside(laid, dy, width, height))
        {
            return dy;
        }

        float low = -laid.Block.Y, high = height - laid.Block.Bottom;
        float best = float.NaN;
        void Try(float candidate)
        {
            if (candidate < low - 1e-3f || candidate > high + 1e-3f || Overlaps(laid, 0, candidate, output) || !Inside(laid, candidate, width, height))
            {
                return;
            }

            if (float.IsNaN(best) || Math.Abs(candidate - dy) < Math.Abs(best - dy) - 1e-4f || (Math.Abs(Math.Abs(candidate - dy) - Math.Abs(best - dy)) <= 1e-4f && candidate < best))
            {
                best = candidate;
            }
        }

        Try(Math.Clamp(dy, low, Math.Max(low, high)));
        foreach (RectF box in output)
        {
            Try(box.Bottom - laid.Block.Y);
            Try(box.Y - laid.Block.Bottom);
        }

        return float.IsNaN(best) ? dy : best;
    }

    private static bool Overlaps(LaidCue laid, float dx, float dy, List<RectF> output)
    {
        foreach (RectF line in laid.LineBoxes)
        {
            float l = line.X + dx, t = line.Y + dy, r = line.Right + dx, b = line.Bottom + dy;
            if (r - l <= 0 || b - t <= 0)
            {
                continue;
            }

            foreach (RectF box in output)
            {
                if (l < box.Right - 1e-3f && r > box.X + 1e-3f && t < box.Bottom - 1e-3f && b > box.Y + 1e-3f)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool Inside(LaidCue laid, float dy, int width, int height)
    {
        foreach (RectF line in laid.LineBoxes)
        {
            if (line.Y + dy < -1e-3f || line.Bottom + dy > height + 1e-3f || line.X < -1e-3f || line.Right > width + 1e-3f)
            {
                return false;
            }
        }

        return true;
    }

    private static RectF Moved(RectF box, float dy) => new(box.X, box.Y + dy, box.Width, box.Height);

    /// <summary>CSS's <c>ease</c> timing function, cubic-bezier(0.25, 0.1, 0.25, 1), at a progress from 0 to 1.</summary>
    internal static double Ease(double progress)
    {
        if (progress <= 0)
        {
            return 0;
        }

        if (progress >= 1)
        {
            return 1;
        }

        static double Bezier(double t, double p1, double p2) => (3 * (1 - t) * (1 - t) * t * p1) + (3 * (1 - t) * t * t * p2) + (t * t * t);

        // Find the curve's t at this x by bisection, then its y.
        double lo = 0, hi = 1;
        for (int i = 0; i < 40; i++)
        {
            double mid = (lo + hi) / 2;
            if (Bezier(mid, 0.25, 0.25) < progress)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return Bezier((lo + hi) / 2, 0.1, 1);
    }

    /// <summary>Whether the cue's text starts with a right-to-left letter, which makes its base direction right to left.</summary>
    private static bool IsRightToLeft(SubtitleCue cue)
    {
        foreach (SubtitleSpan span in cue.Spans)
        {
            foreach (char c in span.Text)
            {
                if (c is (>= '֐' and <= 'ࣿ') or (>= 'יִ' and <= '﷿') or (>= 'ﹰ' and <= '﻿'))
                {
                    return true;
                }

                if (char.IsLetter(c))
                {
                    return false;
                }
            }
        }

        return false;
    }
}
