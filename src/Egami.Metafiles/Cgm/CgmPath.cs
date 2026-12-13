using System.Numerics;

using Egami.Drawing;

namespace Egami.Metafiles.Cgm;

/// <summary>A path in the frame's points, with its length to within the control polygon, which bounds the dashes on it.</summary>
internal sealed class CgmPath
{
    private readonly PathBuilder _builder = new();
    private Vector2 _start;
    private Vector2 _last;

    public double Length { get; private set; }

    public void MoveTo(Vector2 point)
    {
        _builder.MoveTo(point);
        _start = _last = point;
    }

    public void LineTo(Vector2 point)
    {
        _builder.LineTo(point);
        Length += Vector2.Distance(_last, point);
        _last = point;
    }

    public void CubicTo(Vector2 control1, Vector2 control2, Vector2 end)
    {
        _builder.CubicTo(control1.X, control1.Y, control2.X, control2.Y, end.X, end.Y);
        Length += Vector2.Distance(_last, control1) + Vector2.Distance(control1, control2) + Vector2.Distance(control2, end);
        _last = end;
    }

    public void Close()
    {
        _builder.Close();
        Length += Vector2.Distance(_last, _start);
        _last = _start;
    }

    public void AddCircle(Vector2 centre, float radius)
    {
        _builder.AddCircle(centre, radius);
        Length += 2 * Math.PI * radius;
    }

    public Drawing.Path ToPath(FillRule fillRule = FillRule.NonZero) => _builder.ToPath(fillRule);

    public CgmPath Reset()
    {
        _builder.Reset();
        _start = _last = default;
        Length = 0;
        return this;
    }
}
