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
    public static Path? Parse(string text, float kx, float ky) => Parse(text, kx, ky, out _);

    /// <summary>
    /// Reads a drawing, and the box of every point its commands name (a B-spline's control points and a lone <c>m</c> included),
    /// which libass sizes a drawing by.
    /// </summary>
    public static Path? Parse(string text, float kx, float ky, out RectF box)
    {
        var points = new List<Vector2>();
        var builder = new PathBuilder();
        var state = new State();
        char command = '\0';
        var spline = new List<Vector2>();
        Vector2 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        int i = 0, count = 0;
        while (i < text.Length && count < MaxPoints)
        {
            char c = text[i];
            if (c is 'm' or 'n' or 'l' or 'b' or 's' or 'p' or 'c')
            {
                // p extends the B-spline before it; every other command ends it (c closing it).
                if (c != 'p')
                {
                    FlushSpline(builder, spline, ref state, close: c == 'c');
                }

                command = c == 'c' ? '\0' : c;
                i++;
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
            if (command != '\0')
            {
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }

            switch (command)
            {
                case 'm':
                case 'n':
                    if (state.Open)
                    {
                        builder.Close();
                    }

                    state.Open = false;
                    state.Drawn = false;
                    state.Current = point;
                    break;
                case 'l':
                    Begin(builder, ref state);
                    builder.LineTo(point);
                    state.Drawn = true;
                    state.Current = point;
                    break;
                case 'b':
                    points.Add(point);
                    if (points.Count == 3)
                    {
                        Begin(builder, ref state);
                        builder.CubicTo(points[0], points[1], points[2]);
                        state.Drawn = true;
                        state.Current = points[2];
                        points.Clear();
                    }

                    break;
                case 's':
                case 'p':
                    if (spline.Count == 0)
                    {
                        spline.Add(state.Current);
                    }

                    spline.Add(point);
                    break;
                default:
                    break;
            }
        }

        FlushSpline(builder, spline, ref state, close: false);
        if (state.Open)
        {
            builder.Close();
        }

        box = max.X >= min.X ? new RectF(min.X, min.Y, max.X - min.X, max.Y - min.Y) : default;
        Path path = builder.ToPath();
        return path.IsEmpty ? null : path;
    }

    /// <summary>Starts the contour at the pen when nothing has started it yet.</summary>
    private static void Begin(PathBuilder builder, ref State state)
    {
        if (!state.Open)
        {
            builder.MoveTo(state.Current);
            state.Open = true;
        }
    }

    /// <summary>
    /// Draws a uniform cubic B-spline through its control points as Béziers; closed, it wraps around to its first three. A spline
    /// that starts a contour starts it where the curve starts, not at the pen, as libass draws it.
    /// </summary>
    private static void FlushSpline(PathBuilder builder, List<Vector2> spline, ref State state, bool close)
    {
        if (spline.Count < 4)
        {
            if (spline.Count > 1)
            {
                Begin(builder, ref state);
                for (int k = 1; k < spline.Count; k++)
                {
                    builder.LineTo(spline[k]);
                }

                state.Drawn = true;
                state.Current = spline[^1];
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
            if (k == 0)
            {
                Vector2 start = (p0 + (4 * p1) + p2) / 6;
                if (state.Drawn)
                {
                    builder.LineTo(start);
                }
                else
                {
                    if (state.Open)
                    {
                        builder.Close();
                    }

                    builder.MoveTo(start);
                    state.Open = true;
                }
            }

            builder.CubicTo(((2 * p1) + p2) / 3, (p1 + (2 * p2)) / 3, (p1 + (4 * p2) + p3) / 6);
            state.Current = (p1 + (4 * p2) + p3) / 6;
        }

        state.Drawn = true;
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

    /// <summary>Where the pen is, and whether its contour has started and drawn anything.</summary>
    private struct State
    {
        public Vector2 Current;
        public bool Open;
        public bool Drawn;
    }
}
