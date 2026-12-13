using System.Numerics;

using Egami.Drawing;

namespace Egami.Metafiles.Cgm;

/// <summary>
/// A path in the frame's points, with its length to within the control polygon, which bounds the dashes on it. The commands
/// are kept, so that one path can be joined onto another (closed figures, compound lines) and its ends found (caps).
/// </summary>
internal sealed class CgmPath
{
    private readonly List<Command> _commands = [];
    private readonly PathBuilder _builder = new();
    private Vector2 _start;
    private Vector2 _last;

    private enum Verb
    {
        Move,
        Line,
        Cubic,
        Close,
        Circle,
    }

    public double Length { get; private set; }

    public bool IsEmpty => _commands.Count == 0;

    /// <summary>Gets the first point of the path.</summary>
    public Vector2 First => _commands.Count > 0 ? _commands[0].End : default;

    /// <summary>Gets where the path now ends.</summary>
    public Vector2 Last => _last;

    public void MoveTo(Vector2 point)
    {
        _commands.Add(new Command(Verb.Move, default, default, point));
        _start = _last = point;
    }

    public void LineTo(Vector2 point)
    {
        _commands.Add(new Command(Verb.Line, default, default, point));
        Length += Vector2.Distance(_last, point);
        _last = point;
    }

    public void CubicTo(Vector2 control1, Vector2 control2, Vector2 end)
    {
        _commands.Add(new Command(Verb.Cubic, control1, control2, end));
        Length += Vector2.Distance(_last, control1) + Vector2.Distance(control1, control2) + Vector2.Distance(control2, end);
        _last = end;
    }

    public void Close()
    {
        _commands.Add(new Command(Verb.Close, default, default, _start));
        Length += Vector2.Distance(_last, _start);
        _last = _start;
    }

    public void AddCircle(Vector2 centre, float radius)
    {
        _commands.Add(new Command(Verb.Circle, new Vector2(radius), default, centre));
        Length += 2 * Math.PI * radius;
    }

    /// <summary>
    /// Adds another path. Joined, its contours go on from where this one is, each gap bridged by a straight line; else they
    /// stay contours of their own.
    /// </summary>
    public void Append(CgmPath other, bool join)
    {
        foreach (Command c in other._commands)
        {
            switch (c.Verb)
            {
                case Verb.Move when join && !IsEmpty:
                    if (c.End != _last)
                    {
                        LineTo(c.End);
                    }

                    break;
                case Verb.Move:
                    MoveTo(c.End);
                    break;
                case Verb.Line:
                    LineTo(c.End);
                    break;
                case Verb.Cubic:
                    CubicTo(c.Control1, c.Control2, c.End);
                    break;
                case Verb.Close:
                    Close();
                    break;
                default:
                    AddCircle(c.End, c.Control1.X);
                    break;
            }
        }
    }

    /// <summary>Makes each straight piece a contour of its own, so that dashes start again at each vertex.</summary>
    public void AppendPieces(CgmPath other)
    {
        Vector2 at = default, start = default;
        foreach (Command c in other._commands)
        {
            switch (c.Verb)
            {
                case Verb.Move:
                    at = start = c.End;
                    continue;
                case Verb.Line:
                case Verb.Close:
                    MoveTo(at);
                    LineTo(c.Verb == Verb.Close ? start : c.End);
                    break;
                case Verb.Cubic:
                    MoveTo(at);
                    CubicTo(c.Control1, c.Control2, c.End);
                    break;
                default:
                    AddCircle(c.End, c.Control1.X);
                    break;
            }

            at = c.Verb == Verb.Close ? start : c.End;
        }
    }

    /// <summary>Adds an equilateral triangle of side <paramref name="width"/> beyond each open end of the path.</summary>
    public void AppendTriangleCaps(CgmPath other, float width)
    {
        List<Command> commands = other._commands;
        for (int i = 0; i < commands.Count; i++)
        {
            if (commands[i].Verb != Verb.Move)
            {
                continue;
            }

            int end = i + 1;
            while (end < commands.Count && commands[end].Verb is Verb.Line or Verb.Cubic)
            {
                end++;
            }

            if (end == i + 1 || (end < commands.Count && commands[end].Verb == Verb.Close))
            {
                continue;
            }

            Command first = commands[i + 1], last = commands[end - 1];
            Vector2 near = first.Verb == Verb.Cubic && first.Control1 != commands[i].End ? first.Control1 : first.End;
            Vector2 before = last.Verb == Verb.Cubic && last.Control2 != last.End ? last.Control2 : commands[end - 2].End;
            Triangle(commands[i].End, commands[i].End - near);
            Triangle(last.End, last.End - before);
        }

        void Triangle(Vector2 at, Vector2 outward)
        {
            if (outward.LengthSquared() <= 0)
            {
                return;
            }

            outward = Vector2.Normalize(outward);
            Vector2 side = new(-outward.Y * width / 2, outward.X * width / 2);
            MoveTo(at + side);
            LineTo(at + (outward * (width * 0.866f)));
            LineTo(at - side);
            Close();
        }
    }

    /// <summary>Adds the path as a chain of points, its curves cut into short straight pieces.</summary>
    public void Flatten(List<Vector2> points)
    {
        Vector2 at = default;
        foreach (Command c in _commands)
        {
            if (c.Verb == Verb.Circle)
            {
                continue;
            }

            if (c.Verb == Verb.Cubic)
            {
                double reach = Vector2.Distance(at, c.Control1) + Vector2.Distance(c.Control1, c.Control2) + Vector2.Distance(c.Control2, c.End);
                int pieces = (int)Math.Clamp(Math.Ceiling(reach / 2), 4, 128);
                for (int i = 1; i <= pieces && points.Count < 1 << 20; i++)
                {
                    float t = i / (float)pieces, u = 1 - t;
                    points.Add((at * (u * u * u)) + (c.Control1 * (3 * u * u * t)) + (c.Control2 * (3 * u * t * t)) + (c.End * (t * t * t)));
                }
            }
            else if (points.Count < 1 << 20)
            {
                points.Add(c.End);
            }

            at = c.End;
        }
    }

    /// <summary>
    /// Fills <paramref name="piece"/> with the next straight or curved piece of <paramref name="of"/>, from the command at
    /// <paramref name="index"/>; false when there is none.
    /// </summary>
    public static bool NextPiece(CgmPath of, ref int index, CgmPath piece)
    {
        for (; index < of._commands.Count; index++)
        {
            Command c = of._commands[index];
            if (c.Verb is Verb.Line or Verb.Cubic or Verb.Close && index > 0)
            {
                Command before = of._commands[index - 1];
                piece.Reset();
                piece.MoveTo(before.Verb == Verb.Circle ? c.End : before.End);
                if (c.Verb == Verb.Cubic)
                {
                    piece.CubicTo(c.Control1, c.Control2, c.End);
                }
                else
                {
                    piece.LineTo(c.End);
                }

                index++;
                return true;
            }
        }

        return false;
    }

    public Drawing.Path ToPath(FillRule fillRule = FillRule.NonZero)
    {
        _builder.Reset();
        foreach (Command c in _commands)
        {
            switch (c.Verb)
            {
                case Verb.Move:
                    _builder.MoveTo(c.End);
                    break;
                case Verb.Line:
                    _builder.LineTo(c.End);
                    break;
                case Verb.Cubic:
                    _builder.CubicTo(c.Control1.X, c.Control1.Y, c.Control2.X, c.Control2.Y, c.End.X, c.End.Y);
                    break;
                case Verb.Close:
                    _builder.Close();
                    break;
                default:
                    _builder.AddCircle(c.End, c.Control1.X);
                    break;
            }
        }

        return _builder.ToPath(fillRule);
    }

    public CgmPath Reset()
    {
        _commands.Clear();
        _start = _last = default;
        Length = 0;
        return this;
    }

    private readonly record struct Command(Verb Verb, Vector2 Control1, Vector2 Control2, Vector2 End);
}
