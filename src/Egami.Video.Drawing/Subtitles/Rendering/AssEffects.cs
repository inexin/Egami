using System.Globalization;
using System.Numerics;

namespace Egami.Video.Subtitles.Rendering;

/// <summary>
/// ASS's <c>\move(x1,y1,x2,y2[,t1,t2])</c>: from one position to another, in script pixels, between two times in milliseconds
/// from the event's start (the whole event when both are 0 or less), as the ASS tag reference and libass define it.
/// </summary>
internal sealed record AssMove(double X1, double Y1, double X2, double Y2, long T1, long T2)
{
    /// <summary>The first position, in frame pixels.</summary>
    public Vector2 Start(double scaleX, double scaleY) => new((float)(X1 * scaleX), (float)(Y1 * scaleY));

    /// <summary>The position at a time in milliseconds from the event's start, in frame pixels.</summary>
    public Vector2 At(long now, long duration, double scaleX, double scaleY)
    {
        long t1 = T1, t2 = T2;
        if (t1 <= 0 && t2 <= 0)
        {
            t1 = 0;
            t2 = duration;
        }

        double k = now <= t1 ? 0 : now >= t2 ? 1 : (double)(now - t1) / (t2 - t1);
        return new Vector2((float)(((k * (X2 - X1)) + X1) * scaleX), (float)(((k * (Y2 - Y1)) + Y1) * scaleY));
    }
}

/// <summary>
/// ASS's <c>\fad(in,out)</c> and <c>\fade(a1,a2,a3,t1,t2,t3,t4)</c>: the event's transparency (0 opaque, 255 clear) over
/// time, interpolated between the times in milliseconds from its start, as libass does it.
/// </summary>
internal readonly record struct AssFade(int A1, int A2, int A3, long T1, long T2, long T3, long T4)
{
    /// <summary>How opaque the event is at a time in milliseconds from its start, 0 to 255.</summary>
    public int OpacityAt(long now, long duration)
    {
        long t1 = T1, t2 = T2, t3 = T3, t4 = T4;
        if (t1 == -1 && t4 == -1)
        {
            // \fad(in,out): in from the start, out to the end.
            t1 = 0;
            t4 = duration;
            t3 = t4 - t3;
        }

        int a;
        if (now < t1)
        {
            a = A1;
        }
        else if (now < t2)
        {
            double cf = (double)(now - t1) / (t2 - t1);
            a = (int)((A1 * (1 - cf)) + (A2 * cf));
        }
        else if (now < t3)
        {
            a = A2;
        }
        else if (now < t4)
        {
            double cf = (double)(now - t3) / (t4 - t3);
            a = (int)((A2 * (1 - cf)) + (A3 * cf));
        }
        else
        {
            a = A3;
        }

        return 255 - Math.Clamp(a, 0, 255);
    }
}

/// <summary>Reads the timed override tags a cue's spans keep as other tags: the first <c>\move</c> and the first <c>\fad</c> or <c>\fade</c>.</summary>
internal static class AssEffects
{
    /// <summary>The tags the renderer reads or that change nothing it draws.</summary>
    private static readonly HashSet<string> Handled = new(StringComparer.Ordinal) { "move", "fad", "fade", "r", "p", "pos", "an", "a" };

    public static (AssMove? Move, AssFade? Fade) Read(SubtitleCue cue, SortedSet<string>? unknown)
    {
        AssMove? move = null;
        AssFade? fade = null;
        foreach (SubtitleSpan span in cue.Spans)
        {
            if (span.OtherTags is not string tags)
            {
                continue;
            }

            int at = tags.IndexOf('\\');
            while (at >= 0 && at < tags.Length)
            {
                int end = TagEnd(tags, at + 1);
                ReadOnlySpan<char> tag = tags.AsSpan(at + 1, end - at - 1).Trim();
                string name = Name(tag);
                if (name == "move" && move is null && Arguments(tag[4..]) is { Count: 4 or 6 } m)
                {
                    long t1 = m.Count == 6 ? (long)m[4] : 0, t2 = m.Count == 6 ? (long)m[5] : 0;
                    if (t1 > t2)
                    {
                        (t1, t2) = (t2, t1);
                    }

                    move = new AssMove(m[0], m[1], m[2], m[3], t1, t2);
                }
                else if (name is "fad" or "fade" && fade is null && Arguments(tag[name.Length..]) is { Count: 2 or 7 } f)
                {
                    fade = f.Count == 2
                        ? new AssFade(255, 0, 255, -1, (long)f[0], (long)f[1], -1)
                        : new AssFade((int)Math.Clamp(f[0], -1, 256), (int)Math.Clamp(f[1], -1, 256), (int)Math.Clamp(f[2], -1, 256), (long)f[3], (long)f[4], (long)f[5], (long)f[6]);
                }
                else if (unknown is not null && name.Length > 0 && !Handled.Contains(name))
                {
                    unknown.Add(name);
                }

                at = end;
            }
        }

        return (move, fade);
    }

    /// <summary>A tag's name: an optional digit (<c>1c</c>, <c>3a</c>) and the letters after it.</summary>
    private static string Name(ReadOnlySpan<char> tag)
    {
        int i = 0;
        if (i < tag.Length && char.IsAsciiDigit(tag[i]))
        {
            i++;
        }

        while (i < tag.Length && char.IsAsciiLetterLower(tag[i]))
        {
            i++;
        }

        // \fade and \fad are the same tag; \fscx and \fs are others, so only these two keep a longer name.
        string name = tag[..i].ToString();
        return name.StartsWith("fade", StringComparison.Ordinal) ? "fade" : name.StartsWith("fad", StringComparison.Ordinal) ? "fad" : name;
    }

    /// <summary>The numbers in a tag's parentheses, or <see langword="null"/> when it has none or one does not read.</summary>
    private static List<double>? Arguments(ReadOnlySpan<char> rest)
    {
        rest = rest.Trim();
        if (rest.Length == 0 || rest[0] != '(')
        {
            return null;
        }

        rest = rest[1..];
        int close = rest.IndexOf(')');
        if (close >= 0)
        {
            rest = rest[..close];
        }

        var values = new List<double>();
        foreach (Range part in rest.Split(','))
        {
            if (!double.TryParse(rest[part].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            {
                return null;
            }

            values.Add(Math.Clamp(value, -1e12, 1e12));
        }

        return values;
    }

    /// <summary>Where a tag ends: at the next backslash outside parentheses.</summary>
    private static int TagEnd(string tags, int at)
    {
        int depth = 0;
        while (at < tags.Length)
        {
            char c = tags[at];
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (c == '\\' && depth == 0)
            {
                break;
            }

            at++;
        }

        return at;
    }
}
