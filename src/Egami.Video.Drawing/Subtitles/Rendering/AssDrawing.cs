using System.Globalization;
using System.Numerics;

using Egami.Drawing;

using Path = Egami.Drawing.Path;

namespace Egami.Video.Subtitles.Rendering;

/// <summary>
/// Reads an ASS drawing (<c>\p</c> text and vector <c>\clip</c>): <c>m</c> starts a closed shape, <c>n</c> moves without closing,
/// <c>l</c> draws lines, <c>b</c> cubic Béziers, <c>s</c> a cubic B-spline that <c>p</c> extends and <c>c</c> closes. Every
/// shape is filled closed, by the nonzero rule. Numbers that do not parse end the command, as libass reads them.
/// </summary>
internal static class AssDrawing
{
    /// <summary>The most points a drawing may have; more are ignored, so a hostile file cannot make huge paths.</summary>
    private const int MaxPoints = 1 << 16;

    /// <summary>Coordinates are clamped to this, in script units, as libass clamps them to its fixed-point range.</summary>
    private const float Limit = 1 << 20;

    /// <summary>Reads a drawing with coordinates multiplied by <paramref name="kx"/> and <paramref name="ky"/>, or <see langword="null"/> if it draws nothing.</summary>
    public static Path? Parse(string text, float kx, float ky)
    {
        var points = new List<Vector2>();
        var builder = new PathBuilder();
        bool open = false;
        char command = '\0';
        var spline = new List<Vector2>();
        Vector2 current = Vector2.Zero;
        int i = 0, count = 0;
        while (i < text.Length && count < MaxPoints)
        {
            char c = text[i];
            if (c is 'm' or 'n' or 'l' or 'b' or 's' or 'p' or 'c')
            {
                FlushSpline(builder, spline, ref current, close: c == 'c');
                command = c;
                i++;
                if (c == 'c')
                {
                    command = '\0';
                }

                continue;
            }

            if (!Number(text, ref i, out float x))
            {
                i++;
                continue;
            }

            int save = i;
            if (!Number(text, ref i, out float y))
            {
                i = save;
                continue;
            }

            var point = new Vector2(Math.Clamp(x, -Limit, Limit) * kx, Math.Clamp(y, -Limit, Limit) * ky);
            count++;
            switch (command)
            {
                case 'm':
                case 'n':
                    if (open)
                    {
                        builder.Close();
                    }

                    builder.MoveTo(point);
                    open = true;
                    current = point;
                    break;
                case 'l':
                    Begin(builder, ref open, current);
                    builder.LineTo(point);
                    current = point;
                    break;
                case 'b':
                    points.Add(point);
                    if (points.Count == 3)
                    {
                        Begin(builder, ref open, current);
                        builder.CubicTo(points[0], points[1], points[2]);
                        current = points[2];
                        points.Clear();
                    }

                    break;
                case 's':
                case 'p':
                    if (spline.Count == 0)
                    {
                        Begin(builder, ref open, current);
                        spline.Add(current);
                    }

                    spline.Add(point);
                    break;
                default:
                    break;
            }
        }

        FlushSpline(builder, spline, ref current, close: false);
        if (open)
        {
            builder.Close();
        }

        Path path = builder.ToPath();
        return path.IsEmpty ? null : path;
    }

    private static void Begin(PathBuilder builder, ref bool open, Vector2 current)
    {
        if (!open)
        {
            builder.MoveTo(current);
            open = true;
        }
    }

    /// <summary>Draws a uniform cubic B-spline through its control points as Béziers; closed, it wraps around to its first three.</summary>
    private static void FlushSpline(PathBuilder builder, List<Vector2> spline, ref Vector2 current, bool close)
    {
        if (spline.Count < 4)
        {
            if (spline.Count > 1)
            {
                for (int k = 1; k < spline.Count; k++)
                {
                    builder.LineTo(spline[k]);
                }

                current = spline[^1];
            }

            spline.Clear();
            return;
        }

        if (close)
        {
            spline.Add(spline[0]);
            spline.Add(spline[1]);
            spline.Add(spline[2]);
        }

        for (int k = 0; k + 3 < spline.Count; k++)
        {
            Vector2 p0 = spline[k], p1 = spline[k + 1], p2 = spline[k + 2], p3 = spline[k + 3];
            Vector2 start = (p0 + (4 * p1) + p2) / 6;
            if (k == 0)
            {
                builder.LineTo(start);
            }

            builder.CubicTo(((2 * p1) + p2) / 3, (p1 + (2 * p2)) / 3, (p1 + (4 * p2) + p3) / 6);
            current = (p1 + (4 * p2) + p3) / 6;
        }

        spline.Clear();
    }

    /// <summary>Reads a number after any spaces: digits, an optional sign and fraction, as libass reads drawing numbers.</summary>
    private static bool Number(string text, ref int i, out float value)
    {
        int begin = i;
        while (i < text.Length && text[i] is ' ' or '\t')
        {
            i++;
        }

        int start = i;
        if (i < text.Length && text[i] is '-' or '+')
        {
            i++;
        }

        int digits = 0;
        while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '.'))
        {
            i++;
            digits++;
        }

        if (digits == 0 || !float.TryParse(text.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !float.IsFinite(value))
        {
            i = begin;
            value = 0;
            return false;
        }

        return true;
    }
}
