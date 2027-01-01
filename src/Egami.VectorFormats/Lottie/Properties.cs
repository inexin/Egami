using System.Numerics;

namespace Egami.VectorFormats.Lottie;

/// <summary>A keyframe's easing for one dimension: the two inner points of a cubic Bézier from (0,0) to (1,1).</summary>
internal readonly record struct Easing(float OutX, float OutY, float InX, float InY)
{
    public static Easing Linear { get; } = new(0, 0, 1, 1);

    /// <summary>The interpolation factor at <paramref name="time"/> (0 to 1) of the way between two keyframes.</summary>
    public float At(float time)
    {
        if (time <= 0)
        {
            return 0;
        }

        if (time >= 1)
        {
            return 1;
        }

        if (OutX == OutY && InX == InY)
        {
            return time;
        }

        float x1 = Math.Clamp(OutX, 0, 1), x2 = Math.Clamp(InX, 0, 1);

        // x(s) rises with s for control points in 0..1, so Newton's steps are kept inside a bisection bracket.
        float low = 0, high = 1, s = time;
        for (int i = 0; i < 32; i++)
        {
            float x = Curve(s, x1, x2) - time;
            if (MathF.Abs(x) < 1e-6f)
            {
                break;
            }

            if (x > 0)
            {
                high = s;
            }
            else
            {
                low = s;
            }

            float u = 1 - s;
            float slope = (3 * u * u * x1) + (6 * u * s * (x2 - x1)) + (3 * s * s * (1 - x2));
            float next = slope > 1e-6f ? s - (x / slope) : -1;
            s = next > low && next < high ? next : (low + high) / 2;
        }

        return Curve(s, OutY, InY);
    }

    private static float Curve(float s, float a, float b)
    {
        float u = 1 - s;
        return (3 * u * u * s * a) + (3 * u * s * s * b) + (s * s * s);
    }
}

/// <summary>The curve a position moves along between two keyframes, measured by length.</summary>
internal sealed class SpatialCurve
{
    private const int Samples = 128;

    private readonly Vector2 _start;
    private readonly Vector2 _first;
    private readonly Vector2 _second;
    private readonly Vector2 _end;
    private readonly float[] _lengths = new float[Samples + 1];

    public SpatialCurve(Vector2 start, Vector2 outTangent, Vector2 inTangent, Vector2 end)
    {
        _start = start;
        _first = start + outTangent;
        _second = end + inTangent;
        _end = end;
        Vector2 previous = start;
        for (int i = 1; i <= Samples; i++)
        {
            Vector2 point = Point(i / (float)Samples);
            _lengths[i] = _lengths[i - 1] + Vector2.Distance(previous, point);
            previous = point;
        }
    }

    /// <summary>The point <paramref name="progress"/> of the curve's length along it; easing that overshoots goes on along the end tangents.</summary>
    public Vector2 AtLength(float progress)
    {
        float total = _lengths[Samples];
        if (!(total > 0))
        {
            return _start;
        }

        float at = progress * total;
        if (at <= 0)
        {
            return _start + (Direction(_start, _first, _second, _end) * at);
        }

        if (at >= total)
        {
            return _end - (Direction(_end, _second, _first, _start) * (at - total));
        }

        int found = Array.BinarySearch(_lengths, at);
        if (found >= 0)
        {
            return Point(found / (float)Samples);
        }

        int high = ~found;
        float before = _lengths[high - 1];
        float span = _lengths[high] - before;
        return Point((high - 1 + (span > 0 ? (at - before) / span : 0)) / Samples);
    }

    // The unit direction the curve leaves its first point in.
    private static Vector2 Direction(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        Vector2 v = b != a ? b - a : c != a ? c - a : d - a;
        float length = v.Length();
        return length > 0 ? v / length : Vector2.Zero;
    }

    private Vector2 Point(float t)
    {
        float u = 1 - t;
        return (_start * (u * u * u)) + (_first * (3 * u * u * t)) + (_second * (3 * u * t * t)) + (_end * (t * t * t));
    }
}

/// <summary>One keyframe of numbers: its frame, the value at it and the value it moves to.</summary>
internal sealed class Keyframe
{
    public float Time { get; init; }

    public float[] Start { get; set; } = [];

    public float[] End { get; set; } = [];

    public bool Hold { get; init; }

    /// <summary>Gets the easing of each dimension; dimensions past the end take the last.</summary>
    public Easing[] Easing { get; init; } = [];

    public SpatialCurve? Spatial { get; set; }
}

/// <summary>A number, a vector, a color or a gradient's numbers, fixed or animated. Immutable, so frames draw at once.</summary>
internal sealed class Animatable
{
    private readonly float[] _value;
    private readonly Keyframe[]? _keys;

    public Animatable(params float[] value)
    {
        _value = value;
    }

    public Animatable(Keyframe[] keys)
    {
        _value = keys[0].Start;
        _keys = keys;
    }

    public bool IsAnimated => _keys is not null;

    /// <summary>Gets or sets how the property goes on outside its keyframes, an expression's loop.</summary>
    public Loop? Loop { get; set; }

    public IReadOnlyList<Keyframe> Keys => _keys ?? [];

    /// <summary>The number of components the value has.</summary>
    public int Size => _value.Length;

    /// <summary>Writes the value at <paramref name="frame"/>; components the property lacks are left as they were.</summary>
    public void Evaluate(double frame, Span<float> result)
    {
        if (Loop is null || _keys is not { Length: > 1 } keys)
        {
            AtFrame(frame, result);
            return;
        }

        LoopSample sample = Loop.At(frame, keys.Length, keys, static (all, i) => all[i].Time);
        AtFrame(sample.At, result);

        // A value held until the last keyframe has no rate of change to go on with: the jump to it is not one.
        if (sample.Times == 0 || result.Length > 16 || (Loop.ContinuesAfter && frame > keys[^1].Time && keys[^2].Hold))
        {
            return;
        }

        Span<float> from = stackalloc float[result.Length], to = stackalloc float[result.Length];
        result.CopyTo(from);
        result.CopyTo(to);
        AtFrame(sample.From, from);
        AtFrame(sample.To, to);
        for (int i = 0; i < result.Length; i++)
        {
            float added = result[i] + (float)((to[i] - from[i]) * sample.Times);

            // Past what a number holds, the value stays as the keyframes give it.
            result[i] = float.IsFinite(added) ? added : result[i];
        }
    }

    private void AtFrame(double frame, Span<float> result)
    {
        if (_keys is null)
        {
            Copy(_value, result);
            return;
        }

        int index = Find(frame);
        Keyframe key = _keys[index];
        if (index == _keys.Length - 1 || key.Hold || frame <= key.Time)
        {
            Copy(key.Start, result);
            return;
        }

        float time = (float)((frame - key.Time) / (_keys[index + 1].Time - key.Time));
        if (key.Spatial is SpatialCurve curve)
        {
            Vector2 point = curve.AtLength(Ease(key, 0).At(time));
            if (result.Length > 0)
            {
                result[0] = point.X;
            }

            if (result.Length > 1)
            {
                result[1] = point.Y;
            }

            return;
        }

        int count = Math.Min(result.Length, Math.Min(key.Start.Length, key.End.Length));
        Easing easing = default;
        float factor = 0;
        for (int i = 0; i < count; i++)
        {
            Easing own = Ease(key, i);
            if (i == 0 || own != easing)
            {
                easing = own;
                factor = own.At(time);
            }

            result[i] = key.Start[i] + ((key.End[i] - key.Start[i]) * factor);
        }
    }

    public float Scalar(double frame, float fallback = 0)
    {
        Span<float> value = [fallback];
        Evaluate(frame, value);
        return value[0];
    }

    public Vector2 Vector(double frame, Vector2 fallback = default)
    {
        Span<float> value = [fallback.X, fallback.Y];
        Evaluate(frame, value);
        return new Vector2(value[0], value[1]);
    }

    private static Easing Ease(Keyframe key, int dimension)
        => key.Easing.Length == 0 ? Easing.Linear : key.Easing[Math.Min(dimension, key.Easing.Length - 1)];

    private static void Copy(float[] from, Span<float> to) => from.AsSpan(0, Math.Min(from.Length, to.Length)).CopyTo(to);

    // The last keyframe at or before the frame, or the first.
    private int Find(double frame)
    {
        int low = 0, high = _keys!.Length - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (_keys[middle].Time <= frame)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }
}

/// <summary>A Lottie Bézier shape: vertices with tangents relative to them.</summary>
internal sealed record BezierShape(Vector2[] Vertices, Vector2[] InTangents, Vector2[] OutTangents, bool Closed)
{
    public static BezierShape Empty { get; } = new([], [], [], false);
}

/// <summary>One keyframe of a path.</summary>
internal sealed class PathKeyframe
{
    public float Time { get; init; }

    public BezierShape Start { get; set; } = BezierShape.Empty;

    public BezierShape End { get; set; } = BezierShape.Empty;

    public bool Hold { get; init; }

    public Easing Easing { get; init; } = Easing.Linear;
}

/// <summary>A Bézier shape, fixed or animated.</summary>
internal sealed class AnimatablePath
{
    private readonly BezierShape _value;
    private readonly PathKeyframe[]? _keys;

    public AnimatablePath(BezierShape value)
    {
        _value = value;
    }

    public AnimatablePath(PathKeyframe[] keys)
    {
        _value = keys[0].Start;
        _keys = keys;
    }

    public bool IsAnimated => _keys is not null;

    /// <summary>The same keyframes, looping another way.</summary>
    public AnimatablePath WithLoop(Loop? loop) => new(_keys!) { Loop = loop };

    /// <summary>Gets or sets how the shape goes on outside its keyframes; a shape only repeats, so adding on is left out.</summary>
    public Loop? Loop { get; set; }

    public BezierShape Evaluate(double frame)
    {
        if (_keys is null)
        {
            return _value;
        }

        if (Loop is not null && _keys is { Length: > 1 } keys)
        {
            frame = Loop.At(frame, keys.Length, keys, static (all, i) => all[i].Time).At;
        }

        int low = 0, high = _keys.Length - 1;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (_keys[middle].Time <= frame)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        PathKeyframe key = _keys[low];
        BezierShape a = key.Start, b = key.End;
        if (low == _keys.Length - 1 || key.Hold || frame <= key.Time || a.Vertices.Length != b.Vertices.Length)
        {
            return a;
        }

        float f = key.Easing.At((float)((frame - key.Time) / (_keys[low + 1].Time - key.Time)));
        int n = a.Vertices.Length;
        Vector2[] v = new Vector2[n], i = new Vector2[n], o = new Vector2[n];
        for (int k = 0; k < n; k++)
        {
            v[k] = Vector2.Lerp(a.Vertices[k], b.Vertices[k], f);
            i[k] = Vector2.Lerp(a.InTangents[k], b.InTangents[k], f);
            o[k] = Vector2.Lerp(a.OutTangents[k], b.OutTangents[k], f);
        }

        return new BezierShape(v, i, o, a.Closed);
    }
}
