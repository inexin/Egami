using System.Numerics;

using Egami.Drawing;
using Egami.Pixels;

namespace Egami.VectorFormats.Lottie;

/// <summary>A layer's or a group's transform.</summary>
internal sealed class Transform
{
    public static Transform Identity { get; } = new();

    public Animatable Anchor { get; init; } = new(0, 0);

    /// <summary>Gets the position, or <see langword="null"/> when it is split into <see cref="PositionX"/> and <see cref="PositionY"/>.</summary>
    public Animatable? Position { get; init; } = new(0, 0);

    public Animatable? PositionX { get; init; }

    public Animatable? PositionY { get; init; }

    public Animatable Scale { get; init; } = new(100, 100);

    public Animatable Rotation { get; init; } = new(0f);

    public Animatable Opacity { get; init; } = new(100f);

    public Animatable Skew { get; init; } = new(0f);

    public Animatable SkewAxis { get; init; } = new(0f);

    public Vector2 PositionAt(double frame)
        => Position is not null ? Position.Vector(frame) : new Vector2(PositionX?.Scalar(frame) ?? 0, PositionY?.Scalar(frame) ?? 0);

    public float OpacityAt(double frame) => Math.Clamp(Opacity.Scalar(frame, 100) / 100, 0, 1);

    /// <summary>
    /// The matrix at <paramref name="frame"/>: the anchor taken away, then scale, skew along its axis, rotation and position.
    /// With <paramref name="autoOrient"/> the rotation also turns to where the position is heading.
    /// </summary>
    public Matrix3x2 MatrixAt(double frame, bool autoOrient = false)
    {
        Vector2 anchor = Anchor.Vector(frame);
        Vector2 scale = Scale.Vector(frame, new Vector2(100, 100)) / 100;
        float rotation = Rotation.Scalar(frame) * (MathF.PI / 180);
        float skew = Skew.Scalar(frame) * (MathF.PI / 180);
        if (autoOrient)
        {
            rotation += Heading(frame);
        }

        Matrix3x2 m = Matrix3x2.CreateTranslation(-anchor) * Matrix3x2.CreateScale(scale);
        if (skew != 0)
        {
            m *= Skewing(skew, SkewAxis.Scalar(frame) * (MathF.PI / 180));
        }

        return m * Matrix3x2.CreateRotation(rotation) * Matrix3x2.CreateTranslation(PositionAt(frame));
    }

    /// <summary>The slant by <paramref name="skew"/> radians along an axis turned by <paramref name="axis"/> radians.</summary>
    public static Matrix3x2 Skewing(float skew, float axis)
    {
        // Within a degree of a right angle the tangent runs off to infinity.
        float slant = MathF.Tan(-Math.Clamp(skew, -1.5533f, 1.5533f));
        return Matrix3x2.CreateRotation(axis) * new Matrix3x2(1, 0, slant, 1, 0, 0) * Matrix3x2.CreateRotation(-axis);
    }

    // The direction of travel, taken over a hundredth of a frame inside the keyframes' range, or over more where the move in
    // that time is too small to tell from the position's own rounding, as where it eases in or out.
    private float Heading(double frame)
    {
        IReadOnlyList<Keyframe> x = (Position ?? PositionX)?.Keys ?? [];
        IReadOnlyList<Keyframe> y = (Position ?? PositionY)?.Keys ?? [];
        if (x.Count < 2 && y.Count < 2)
        {
            return 0;
        }

        double first = Math.Min(x.Count > 0 ? x[0].Time : float.MaxValue, y.Count > 0 ? y[0].Time : float.MaxValue);
        double last = Math.Max(x.Count > 0 ? x[^1].Time : float.MinValue, y.Count > 0 ? y[^1].Time : float.MinValue);
        // Past its keyframes a looped position goes on moving, and faces the way the loop takes it.
        bool backwards = false;
        if ((frame < first || frame > last - 0.01) && LoopedAt(frame) is LoopSample looped)
        {
            // A cycle that starts again within the next hundredth of a frame would be seen going back to its start: look behind.
            double seen = LoopedAt(frame)?.Lap != (LoopedAt(frame + 0.01)?.Lap ?? 0) ? frame - 0.01 : frame;
            Vector2 here = PositionAt(seen), ahead = PositionAt(seen + 0.01) - here;
            float enough = 3e-5f * MathF.Max(1, MathF.Max(MathF.Abs(here.X), MathF.Abs(here.Y)));
            if (ahead.LengthSquared() >= enough * enough && float.IsFinite(ahead.LengthSquared()))
            {
                return MathF.Atan2(ahead.Y, ahead.X);
            }

            // Where it barely moves, as where it eases, the keyframes it repeats there say the way.
            (frame, backwards) = (looped.At, looped.Backwards);
        }

        double at = Math.Max(first, Math.Min(frame, last - 0.01));

        // An axis that is past its last keyframes or holds says nothing of where the move goes, unless neither moves: also
        // not with a jump a step reaches.
        bool movesX = Moves(x, at), movesY = Moves(y, at);
        Vector2 moving = movesX == movesY ? Vector2.One : movesX ? Vector2.UnitX : Vector2.UnitY;
        Vector2 from = PositionAt(at), step = (PositionAt(at + 0.01) - from) * moving;
        float least = 3e-5f * MathF.Max(1, MathF.Max(MathF.Abs(from.X), MathF.Abs(from.Y)));
        if (step.LengthSquared() < least * least)
        {
            // Within the keyframes around the frame only, so that a hold or a pause keeps no direction.
            double start = first, end = last;
            if (movesX || !movesY)
            {
                Narrow(x, at, ref start, ref end);
            }

            if (movesY || !movesX)
            {
                Narrow(y, at, ref start, ref end);
            }

            for (double span = 0.02; span / 2 < end - start && step.LengthSquared() < least * least; span *= 2)
            {
                double low = Math.Max(start, Math.Min(at, end - span));
                step = (PositionAt(Math.Min(end, low + span)) - PositionAt(low)) * moving;
            }
        }

        if (backwards)
        {
            step = -step;
        }

        return step == Vector2.Zero ? 0 : MathF.Atan2(step.Y, step.X);
    }

    // Where a looped position reads its keyframes at a frame outside them, or null where nothing loops there.
    private LoopSample? LoopedAt(double frame)
    {
        foreach (Animatable? position in (ReadOnlySpan<Animatable?>)[Position, PositionX, PositionY])
        {
            if (position?.Loop is Loop loop && position.Keys is { Count: > 1 } keys)
            {
                LoopSample sample = loop.At(frame, keys.Count, keys, static (all, i) => all[i].Time);
                if (sample.At != frame)
                {
                    return sample;
                }
            }
        }

        return null;
    }

    // Whether a pair of keyframes that does not hold reaches from at or before a frame to past it.
    private static bool Moves(IReadOnlyList<Keyframe> keys, double frame)
    {
        for (int i = keys.Count - 2; i >= 0; i--)
        {
            if (keys[i].Time <= frame)
            {
                return !keys[i].Hold && frame < keys[i + 1].Time;
            }
        }

        return false;
    }

    // Narrows a time range to the two keyframes around a frame. A hold moves nowhere between them, so it empties the range.
    private static void Narrow(IReadOnlyList<Keyframe> keys, double frame, ref double start, ref double end)
    {
        for (int i = keys.Count - 2; i >= 0; i--)
        {
            if (keys[i].Time <= frame)
            {
                start = Math.Max(start, keys[i].Time);
                end = keys[i].Hold ? start : Math.Min(end, keys[i + 1].Time);
                return;
            }
        }
    }
}

internal enum ShapeKind
{
    Group,
    Ellipse,
    Rectangle,
    Path,
    PolyStar,
    Fill,
    Stroke,
    GradientFill,
    GradientStroke,
    Trim,
    Repeater,
    MergePaths,
    OffsetPaths,
    ZigZag,
    RoundCorners,
    PuckerBloat,
}

/// <summary>One item of a shape layer.</summary>
internal sealed class ShapeItem
{
    public ShapeKind Kind { get; init; }

    public ShapeItem[] Items { get; init; } = [];

    /// <summary>Gets how a group or a style mixes with what lies under it.</summary>
    public Operations.BlendMode Blend { get; init; }

    /// <summary>Gets a group's transform, its "tr" item.</summary>
    public Transform Transform { get; init; } = Transform.Identity;

    /// <summary>Gets a shape's path direction: true for 3, which runs backwards.</summary>
    public bool Reversed { get; init; }

    public Animatable Position { get; init; } = new(0, 0);

    public Animatable Size { get; init; } = new(0, 0);

    public Animatable Roundness { get; init; } = new(0f);

    public AnimatablePath? Path { get; init; }

    public bool Star { get; init; }

    public Animatable Points { get; init; } = new(5f);

    public Animatable Rotation { get; init; } = new(0f);

    public Animatable OuterRadius { get; init; } = new(0f);

    public Animatable OuterRoundness { get; init; } = new(0f);

    public Animatable InnerRadius { get; init; } = new(0f);

    public Animatable InnerRoundness { get; init; } = new(0f);

    public Animatable Color { get; init; } = new(0, 0, 0);

    public Animatable Opacity { get; init; } = new(100f);

    public FillRule FillRule { get; init; }

    public Animatable Width { get; init; } = new(0f);

    public LineCap Cap { get; init; } = LineCap.Round;

    public LineJoin Join { get; init; } = LineJoin.Round;

    public Animatable MiterLimit { get; init; } = new(4f);

    /// <summary>Gets the dash and gap lengths in turn.</summary>
    public Animatable[] Dashes { get; init; } = [];

    public Animatable? DashOffset { get; init; }

    public int ColorStops { get; init; }

    public Animatable Gradient { get; init; } = new();

    public bool Radial { get; init; }

    public Animatable Start { get; init; } = new(0, 0);

    public Animatable End { get; init; } = new(0, 0);

    public Animatable HighlightLength { get; init; } = new(0f);

    public Animatable HighlightAngle { get; init; } = new(0f);

    public Animatable TrimStart { get; init; } = new(0f);

    public Animatable TrimEnd { get; init; } = new(100f);

    public Animatable TrimOffset { get; init; } = new(0f);

    /// <summary>Gets whether the trim runs along all shapes as one (2) rather than along each.</summary>
    public bool Sequential { get; init; }

    /// <summary>Gets how far an offset path grows or a zigzag swings, a corner's radius or how much to pucker.</summary>
    public Animatable Amount { get; init; } = new(0f);

    /// <summary>Gets a repeater's number of copies and the number its first copy counts as.</summary>
    public Animatable Copies { get; init; } = new(0f);

    public Animatable Offset { get; init; } = new(0f);

    public Animatable StartOpacity { get; init; } = new(100f);

    public Animatable EndOpacity { get; init; } = new(100f);

    /// <summary>Gets whether a repeater's later copies lie on top of the earlier (2) rather than under them.</summary>
    public bool Above { get; init; }

    /// <summary>Gets a zigzag's ridges between two corners, and whether its points are rounded (2).</summary>
    public Animatable Ridges { get; init; } = new(0f);

    public Animatable PointType { get; init; } = new(1f);

    /// <summary>Gets how merge paths joins the shapes, 1 to 5.</summary>
    public int Mode { get; init; }
}

internal enum LayerKind
{
    Precomposition = 0,
    Solid = 1,
    Image = 2,
    Null = 3,
    Shape = 4,
    Text = 5,
    Other,
}

internal enum MaskMode
{
    None,
    Add,
    Subtract,
    Intersect,
    Difference,
}

/// <summary>A mask of a layer; <paramref name="Expansion"/> grows its area and <paramref name="Feather"/> softens its edge.</summary>
internal sealed record Mask(MaskMode Mode, AnimatablePath Path, Animatable Opacity, bool Inverted, Animatable Expansion, Animatable Feather);

internal enum MatteMode
{
    None = 0,
    Alpha = 1,
    InvertedAlpha = 2,
    Luma = 3,
    InvertedLuma = 4,
}

internal sealed class Layer
{
    public LayerKind Kind { get; init; }

    public string Name { get; init; } = "";

    public int? Index { get; init; }

    public int? ParentIndex { get; init; }

    public Layer? Parent { get; set; }

    public float InPoint { get; init; }

    public float OutPoint { get; init; }

    public float StartTime { get; init; }

    public float Stretch { get; init; } = 1;

    public bool Hidden { get; init; }

    /// <summary>Gets how the layer mixes with what lies under it.</summary>
    public Operations.BlendMode Blend { get; init; }

    public bool AutoOrient { get; init; }

    public Transform Transform { get; init; } = Transform.Identity;

    public MatteMode MatteMode { get; init; }

    public int? MatteIndex { get; init; }

    public Layer? Matte { get; set; }

    /// <summary>Gets or sets whether the layer only shapes another's matte, and is not drawn by itself.</summary>
    public bool IsMatteSource { get; set; }

    public Mask[] Masks { get; init; } = [];

    public Effect[] Effects { get; init; } = [];

    /// <summary>Gets the outlines of all the masks, those of mode none too, where the stroke effect follows them.</summary>
    public AnimatablePath[] MaskShapes { get; init; } = [];

    public string? RefId { get; init; }

    public Composition? Content { get; set; }

    public Raster<Rgba8>? Image { get; set; }

    /// <summary>Gets the width of a solid, a precomposition's clip or an image asset.</summary>
    public float Width { get; set; }

    public float Height { get; set; }

    public RgbaF32 Color { get; init; }

    public ShapeItem[] Shapes { get; init; } = [];

    public Animatable? TimeRemap { get; init; }

    public TextData? Text { get; init; }
}

/// <summary>The layers of the animation or of one precomposition.</summary>
internal sealed class Composition
{
    public required Layer[] Layers { get; init; }

    /// <summary>Gets how many compositions nest in it, itself counted.</summary>
    public int Height { get; init; } = 1;
}
