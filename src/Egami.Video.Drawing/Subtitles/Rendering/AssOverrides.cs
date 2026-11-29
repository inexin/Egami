using System.Globalization;
using System.Numerics;

using Egami.Pixels;

namespace Egami.Video.Subtitles.Rendering;

/// <summary>The kinds of ASS override tags the renderer reads beyond the span fields.</summary>
internal enum AssTag : byte
{
    FontSize,
    FontSizeStep,
    ScaleX,
    ScaleY,
    ScaleReset,
    Spacing,
    RotateX,
    RotateY,
    RotateZ,
    ShearX,
    ShearY,
    Border,
    BorderX,
    BorderY,
    Shadow,
    ShadowX,
    ShadowY,
    Blur,
    EdgeBlur,
    Color,
    Alpha,
    AllAlpha,
    Weight,
    Clip,
    Origin,
    Wrap,
    Drawing,
    DrawingBaseline,
    Karaoke,
    Transform,
    Reset,
}

/// <summary>One override tag: its kind, its numbers, and for <c>\t</c> the tags it animates.</summary>
internal sealed class AssOp(AssTag tag)
{
    public AssTag Tag { get; } = tag;

    /// <summary>The tag's number, or for colors and alphas the value; <c>\1c</c> to <c>\4c</c> keep their index in <see cref="Index"/>.</summary>
    public double Value { get; init; }

    public int Index { get; init; }

    /// <summary>A color's red, green and blue, or a rectangle clip's corners.</summary>
    public double[] Values { get; init; } = [];

    /// <summary>The style name of <c>\r</c>, or a vector clip's drawing commands.</summary>
    public string? Text { get; init; }

    /// <summary>Whether a clip is <c>\iclip</c>.</summary>
    public bool Inverse { get; init; }

    /// <summary>The karaoke kind: <c>k</c>, <c>f</c> (<c>\kf</c> and <c>\K</c>) or <c>o</c>.</summary>
    public char Kind { get; init; }

    /// <summary>For <c>\t</c>: its start and end in milliseconds from the event's start (both 0: the whole event), its acceleration and its tags.</summary>
    public long T1 { get; init; }

    public long T2 { get; init; }

    public double Accel { get; init; } = 1;

    public List<AssOp>? Inner { get; init; }
}

/// <summary>
/// How a span of an ASS event looks at one time: the style with the event's override tags applied up to the span, <c>\t</c>
/// animations at their point, and the karaoke syllable it is in. Colors carry their alpha as opacity (255 opaque).
/// </summary>
internal sealed class AssLook
{
    public string? Font;
    public double FontSize;
    public int Weight;
    public bool Italic;
    public bool Underline;
    public bool Strikeout;

    /// <summary>ScaleX and ScaleY in percent.</summary>
    public double ScaleX;
    public double ScaleY;
    public double Spacing;
    public double RotateX;
    public double RotateY;
    public double RotateZ;
    public double ShearX;
    public double ShearY;
    public double BorderX;
    public double BorderY;
    public double ShadowX;
    public double ShadowY;
    public double Blur;
    public double EdgeBlur;
    public Rgba8 C1;
    public Rgba8 C2;
    public Rgba8 C3;
    public Rgba8 C4;

    /// <summary>The drawing scale of <c>\p</c> (0: text) and the drawing's baseline offset (<c>\pbo</c>).</summary>
    public int Drawing;
    public double DrawingBaseline;

    /// <summary>The karaoke kind of the syllable (<c>\0</c> none), when it starts and ends in milliseconds, and how far it is sung, 0 to 1.</summary>
    public char Karaoke;
    public long KaraokeStart;
    public long KaraokeEnd;
    public double KaraokeDone;

    /// <summary>The index of the karaoke syllable, so spans of one syllable sweep together.</summary>
    public int Syllable;

    public void ResetTo(SubtitleStyle style)
    {
        Font = style.FontName;
        FontSize = style.FontSize;
        Weight = style.Bold ? 700 : 400;
        Italic = style.Italic;
        Underline = style.Underline;
        Strikeout = style.Strikeout;
        ScaleX = AssOverrides.Scale(style.ScaleX);
        ScaleY = AssOverrides.Scale(style.ScaleY);
        Spacing = style.Spacing;
        RotateX = 0;
        RotateY = 0;
        RotateZ = style.Angle;
        ShearX = 0;
        ShearY = 0;
        BorderX = BorderY = Math.Max(0, style.Outline);
        ShadowX = ShadowY = style.Shadow;
        Blur = 0;
        EdgeBlur = 0;
        C1 = style.PrimaryColor;
        C2 = style.SecondaryColor;
        C3 = style.OutlineColor;
        C4 = style.BackColor;
    }

    public void CopyFrom(AssLook o)
    {
        Font = o.Font;
        FontSize = o.FontSize;
        Weight = o.Weight;
        Italic = o.Italic;
        Underline = o.Underline;
        Strikeout = o.Strikeout;
        ScaleX = o.ScaleX;
        ScaleY = o.ScaleY;
        Spacing = o.Spacing;
        RotateX = o.RotateX;
        RotateY = o.RotateY;
        RotateZ = o.RotateZ;
        ShearX = o.ShearX;
        ShearY = o.ShearY;
        BorderX = o.BorderX;
        BorderY = o.BorderY;
        ShadowX = o.ShadowX;
        ShadowY = o.ShadowY;
        Blur = o.Blur;
        EdgeBlur = o.EdgeBlur;
        C1 = o.C1;
        C2 = o.C2;
        C3 = o.C3;
        C4 = o.C4;
        Drawing = o.Drawing;
        DrawingBaseline = o.DrawingBaseline;
        Karaoke = o.Karaoke;
        KaraokeStart = o.KaraokeStart;
        KaraokeEnd = o.KaraokeEnd;
        KaraokeDone = o.KaraokeDone;
        Syllable = o.Syllable;
    }

    /// <summary>Whether two looks draw the same.</summary>
    public bool Same(AssLook o) =>
        Font == o.Font && FontSize == o.FontSize && Weight == o.Weight && Italic == o.Italic && Underline == o.Underline && Strikeout == o.Strikeout
        && ScaleX == o.ScaleX && ScaleY == o.ScaleY && Spacing == o.Spacing && RotateX == o.RotateX && RotateY == o.RotateY && RotateZ == o.RotateZ
        && ShearX == o.ShearX && ShearY == o.ShearY && BorderX == o.BorderX && BorderY == o.BorderY && ShadowX == o.ShadowX && ShadowY == o.ShadowY
        && Blur == o.Blur && EdgeBlur == o.EdgeBlur && C1 == o.C1 && C2 == o.C2 && C3 == o.C3 && C4 == o.C4 && Drawing == o.Drawing
        && DrawingBaseline == o.DrawingBaseline && Karaoke == o.Karaoke && KaraokeDone == o.KaraokeDone && Syllable == o.Syllable;

    /// <summary>Whether the look turns or shears the text.</summary>
    public bool IsTransformed => RotateX != 0 || RotateY != 0 || RotateZ != 0 || ShearX != 0 || ShearY != 0;
}

/// <summary>The event-wide tags: the clip, the rotation origin and the wrap style.</summary>
internal sealed class AssEvent
{
    /// <summary>A rectangle clip's corners in script pixels, or <see langword="null"/>.</summary>
    public double[]? ClipRect;

    /// <summary>A vector clip's drawing commands and scale, or <see langword="null"/>.</summary>
    public string? ClipDrawing;
    public int ClipScale = 1;
    public bool ClipInverse;

    /// <summary>The rotation origin (<c>\org</c>) in script pixels, or <see langword="null"/> for the text's base point.</summary>
    public Vector2? Origin;

    /// <summary>The wrap style of <c>\q</c>, or <see langword="null"/> for the script's.</summary>
    public int? Wrap;

    /// <summary>The style a <c>\r</c> last went to, whose margins the event takes, or <see langword="null"/>.</summary>
    public SubtitleStyle? Style;

    /// <summary>A clip rectangle's array kept from an earlier evaluation, so evaluating again every frame allocates nothing.</summary>
    private double[]? _spare;

    /// <summary>An array for <see cref="ClipRect"/>: the one kept, or a new one.</summary>
    public double[] NewRect()
    {
        double[] rect = _spare ?? new double[4];
        _spare = null;
        return rect;
    }

    public void Clear()
    {
        _spare = ClipRect ?? _spare;
        ClipRect = null;
        ClipDrawing = null;
        ClipScale = 1;
        ClipInverse = false;
        Origin = null;
        Wrap = null;
        Style = null;
    }

    public bool Same(AssEvent o)
    {
        if (ClipDrawing != o.ClipDrawing || ClipScale != o.ClipScale || ClipInverse != o.ClipInverse || Origin != o.Origin || Wrap != o.Wrap || !ReferenceEquals(Style, o.Style))
        {
            return false;
        }

        if (ClipRect is null || o.ClipRect is null)
        {
            return ClipRect is null && o.ClipRect is null;
        }

        for (int i = 0; i < 4; i++)
        {
            if (ClipRect[i] != o.ClipRect[i])
            {
                return false;
            }
        }

        return true;
    }

    public void CopyFrom(AssEvent o)
    {
        if (o.ClipRect is null)
        {
            ClipRect = null;
        }
        else
        {
            ClipRect ??= NewRect();
            o.ClipRect.AsSpan().CopyTo(ClipRect);
        }

        ClipDrawing = o.ClipDrawing;
        ClipScale = o.ClipScale;
        ClipInverse = o.ClipInverse;
        Origin = o.Origin;
        Wrap = o.Wrap;
        Style = o.Style;
    }
}

/// <summary>
/// An ASS event's override tags read once (per span: the tags after its last <c>\r</c>, its karaoke syllable) and applied at a
/// time, as the ASS tag reference and libass apply them: tags carry over from span to span, <c>\r</c> goes back to a style,
/// <c>\t</c> moves animatable values from where they are to its own over its time, and the karaoke tags time syllables.
/// </summary>
internal sealed class AssOverrides
{
    /// <summary>The tags the renderer reads elsewhere, or that change nothing it draws.</summary>
    private static readonly HashSet<string> Elsewhere = new(StringComparer.Ordinal) { "move", "fad", "fade", "pos", "an", "a", "fe", "fn", "b", "i", "u", "s", "c", "1c", "fs", "kt" };

    private readonly SpanOps[] _spans;
    private readonly long _duration;

    /// <summary>The script's size: a <c>\t</c> moves a rectangle clip from the whole script when the event had none.</summary>
    public double[] Script { get; set; } = [0, 0, 384, 288];

    private sealed record SpanOps(string? ResetStyle, bool HasReset, List<AssOp> Ops, char Karaoke, long KaraokeStart, long KaraokeEnd, int Syllable);

    private AssOverrides(SpanOps[] spans, long duration, bool animated, bool advanced)
    {
        _spans = spans;
        _duration = duration;
        IsAnimated = animated;
        IsAdvanced = advanced;
    }

    /// <summary>Whether the look changes while the event shows (<c>\t</c>, karaoke).</summary>
    public bool IsAnimated { get; }

    /// <summary>Whether any tag the span fields do not hold is used.</summary>
    public bool IsAdvanced { get; }

    public int Count => _spans.Length;

    /// <summary>Reads a cue's tags; the names of tags it does not know go to <paramref name="unknown"/>.</summary>
    public static AssOverrides Read(SubtitleCue cue, long durationMs, SortedSet<string>? unknown)
    {
        var spans = new SpanOps[cue.Spans.Count];
        bool animated = false, advanced = false;

        // Karaoke: \k becomes the spans' timestamps (counting only \k), the other kinds stay tags; libass counts them all.
        var kTimes = new List<long>();
        foreach (SubtitleSpan span in cue.Spans)
        {
            if (span.Timestamp is MediaTime ts)
            {
                kTimes.Add(Milliseconds(ts - cue.Start));
            }
        }

        long clock = 0;
        int kIndex = 0, syllable = -1;
        char kind = '\0';
        long kStart = 0, kEnd = 0;
        for (int s = 0; s < cue.Spans.Count; s++)
        {
            SubtitleSpan span = cue.Spans[s];
            List<AssOp> ops = span.OtherTags is string tags ? Parse(tags, unknown) : [];
            string? reset = null;
            bool hasReset = false;
            int last = ops.FindLastIndex(o => o.Tag == AssTag.Reset);
            if (last >= 0)
            {
                hasReset = true;
                reset = ops[last].Text;
                BeforeReset(ops, last);
            }

            if (span.Timestamp is not null)
            {
                long duration = kIndex + 1 < kTimes.Count ? kTimes[kIndex + 1] - kTimes[kIndex] : Math.Max(0, durationMs - kTimes[kIndex]);
                kind = 'k';
                kStart = clock;
                kEnd = clock + duration;
                clock = kEnd;
                kIndex++;
                syllable++;
            }

            foreach (AssOp op in ops)
            {
                if (op.Tag == AssTag.Karaoke)
                {
                    kind = op.Kind;
                    kStart = clock;
                    kEnd = clock + (long)(op.Value * 10);
                    clock = kEnd;
                    syllable++;
                }

                animated |= op.Tag == AssTag.Transform;
            }

            ops.RemoveAll(o => o.Tag == AssTag.Karaoke);
            advanced |= ops.Count > 0 || hasReset || kind != '\0';
            animated |= kind != '\0';
            spans[s] = new SpanOps(reset, hasReset, ops, kind, kStart, kEnd, syllable);
        }

        return new AssOverrides(spans, durationMs, animated, advanced);
    }

    /// <summary>
    /// What a block keeps from before its last <c>\r</c>: <c>\r</c> resets the look, so the look's tags go, but the event's own
    /// (clips, <c>\org</c>, <c>\q</c>) and karaoke stay where they were, as libass applies them; a <c>\t</c> keeps only the clip
    /// it animates.
    /// </summary>
    private static void BeforeReset(List<AssOp> ops, int last)
    {
        int kept = 0;
        for (int i = 0; i < last; i++)
        {
            AssOp op = ops[i];
            if (op.Tag is AssTag.Clip or AssTag.Origin or AssTag.Wrap or AssTag.Karaoke)
            {
                ops[kept++] = op;
            }
            else if (op.Tag == AssTag.Transform && op.Inner!.Exists(o => o.Tag == AssTag.Clip))
            {
                ops[kept++] = new AssOp(AssTag.Transform) { T1 = op.T1, T2 = op.T2, Accel = op.Accel, Inner = op.Inner.FindAll(o => o.Tag == AssTag.Clip) };
            }
        }

        ops.RemoveRange(kept, last + 1 - kept);
    }

    /// <summary>
    /// Applies the tags at a time in milliseconds from the event's start: one look per span into <paramref name="looks"/>, the
    /// event-wide tags into <paramref name="ev"/>. <paramref name="styleOf"/> finds a style by name (<see langword="null"/>: the
    /// event's own).
    /// </summary>
    public void Apply(SubtitleCue cue, Func<string?, SubtitleStyle> styleOf, long now, AssLook[] looks, AssEvent ev)
    {
        ev.Clear();
        bool originSet = false;
        var look = looks.Length > 0 ? looks[0] : new AssLook();
        SubtitleStyle base0 = styleOf(null);
        look.ResetTo(base0);
        look.Drawing = 0;
        look.DrawingBaseline = 0;
        SubtitleStyle current = base0;
        SubtitleSpan? previous = null;
        for (int s = 0; s < _spans.Length; s++)
        {
            AssLook target = looks[s];
            if (s > 0)
            {
                target.CopyFrom(looks[s - 1]);
            }

            SpanOps ops = _spans[s];
            SubtitleSpan span = cue.Spans[s];
            if (ops.HasReset)
            {
                current = styleOf(ops.ResetStyle is { Length: > 0 } name ? name : null);
                target.ResetTo(current);
            }

            // The span fields: applied where a tag changed them (or a reset), so animated values carry over to later spans.
            bool all = s == 0 || ops.HasReset;
            if (all || span.Font != previous!.Font)
            {
                target.Font = span.Font ?? current.FontName;
            }

            if (all || !Nullable.Equals(span.FontSize, previous!.FontSize))
            {
                target.FontSize = span.FontSize ?? current.FontSize;
            }

            if (all || span.Bold != previous!.Bold)
            {
                target.Weight = span.Bold ? 700 : 400;
            }

            target.Italic = span.Italic;
            target.Underline = span.Underline;
            target.Strikeout = span.Strikeout;
            if (all || !Nullable.Equals(span.Color, previous!.Color))
            {
                Rgba8 c = span.Color ?? current.PrimaryColor;
                target.C1 = new Rgba8(c.R, c.G, c.B, target.C1.A);
            }

            foreach (AssOp op in ops.Ops)
            {
                Set(target, ev, op, current, 1, ref originSet, now);
            }

            target.Karaoke = ops.Karaoke;
            target.KaraokeStart = ops.KaraokeStart;
            target.KaraokeEnd = ops.KaraokeEnd;
            target.Syllable = ops.Syllable;
            target.KaraokeDone = ops.Karaoke switch
            {
                '\0' => 1,
                'f' => ops.KaraokeEnd <= ops.KaraokeStart ? (now >= ops.KaraokeStart ? 1 : 0) : Math.Clamp((double)(now - ops.KaraokeStart) / (ops.KaraokeEnd - ops.KaraokeStart), 0, 1),
                _ => now >= ops.KaraokeStart ? 1 : 0,
            };
            if (span.IsDrawing && target.Drawing == 0)
            {
                target.Drawing = 1;
            }

            previous = span;
        }

        // libass takes the margins from the style a \r last went to.
        ev.Style = ReferenceEquals(current, base0) ? null : current;
    }

    /// <summary>Applies one tag at a strength (1: fully; less inside <c>\t</c>).</summary>
    private void Set(AssLook look, AssEvent ev, AssOp op, SubtitleStyle style, double k, ref bool originSet, long now)
    {
        static double Mix(double from, double to, double k) => k >= 1 ? to : from + ((to - from) * k);
        double v = op.Value;
        switch (op.Tag)
        {
            case AssTag.FontSize:
                look.FontSize = Mix(look.FontSize, v > 0 ? v : style.FontSize, k);
                break;
            case AssTag.FontSizeStep:
                look.FontSize = Math.Max(1, look.FontSize * (1 + (v / 10)));
                break;
            case AssTag.ScaleX:
                look.ScaleX = Mix(look.ScaleX, Scale(v), k);
                break;
            case AssTag.ScaleY:
                look.ScaleY = Mix(look.ScaleY, Scale(v), k);
                break;
            case AssTag.ScaleReset:
                look.ScaleX = Mix(look.ScaleX, Scale(style.ScaleX), k);
                look.ScaleY = Mix(look.ScaleY, Scale(style.ScaleY), k);
                break;
            case AssTag.Spacing:
                look.Spacing = Mix(look.Spacing, v, k);
                break;
            case AssTag.RotateX:
                look.RotateX = Mix(look.RotateX, v, k);
                break;
            case AssTag.RotateY:
                look.RotateY = Mix(look.RotateY, v, k);
                break;
            case AssTag.RotateZ:
                look.RotateZ = Mix(look.RotateZ, v, k);
                break;
            case AssTag.ShearX:
                look.ShearX = Mix(look.ShearX, v, k);
                break;
            case AssTag.ShearY:
                look.ShearY = Mix(look.ShearY, v, k);
                break;
            case AssTag.Border:
                look.BorderX = Mix(look.BorderX, Math.Max(0, v), k);
                look.BorderY = Mix(look.BorderY, Math.Max(0, v), k);
                break;
            case AssTag.BorderX:
                look.BorderX = Mix(look.BorderX, Math.Max(0, v), k);
                break;
            case AssTag.BorderY:
                look.BorderY = Mix(look.BorderY, Math.Max(0, v), k);
                break;
            case AssTag.Shadow:
                look.ShadowX = Mix(look.ShadowX, v, k);
                look.ShadowY = Mix(look.ShadowY, v, k);
                break;
            case AssTag.ShadowX:
                look.ShadowX = Mix(look.ShadowX, v, k);
                break;
            case AssTag.ShadowY:
                look.ShadowY = Mix(look.ShadowY, v, k);
                break;
            case AssTag.Blur:
                look.Blur = Mix(look.Blur, Math.Max(0, v), k);
                break;
            case AssTag.EdgeBlur:
                look.EdgeBlur = Mix(look.EdgeBlur, Math.Max(0, v), k);
                break;
            case AssTag.Color:
                {
                    Rgba8 to = op.Values.Length == 3 ? new Rgba8((byte)op.Values[0], (byte)op.Values[1], (byte)op.Values[2], 255) : DefaultColor(style, op.Index);
                    ref Rgba8 c = ref ColorRef(look, op.Index);
                    c = new Rgba8(MixByte(c.R, to.R, k), MixByte(c.G, to.G, k), MixByte(c.B, to.B, k), c.A);
                    break;
                }

            case AssTag.Alpha:
                {
                    ref Rgba8 c = ref ColorRef(look, op.Index);
                    byte to = op.Values.Length == 0 ? DefaultColor(style, op.Index).A : (byte)(255 - (int)v);
                    c = new Rgba8(c.R, c.G, c.B, MixByte(c.A, to, k));
                    break;
                }

            case AssTag.AllAlpha:
                for (int i = 1; i <= 4; i++)
                {
                    ref Rgba8 c = ref ColorRef(look, i);
                    byte to = op.Values.Length == 0 ? DefaultColor(style, i).A : (byte)(255 - (int)v);
                    c = new Rgba8(c.R, c.G, c.B, MixByte(c.A, to, k));
                }

                break;
            case AssTag.Weight:
                if (k >= 1)
                {
                    look.Weight = v switch { 0 => 400, 1 => 700, >= 100 => (int)v, _ => look.Weight };
                }

                break;
            case AssTag.Clip:
                if (op.Text is not null)
                {
                    if (k >= 1)
                    {
                        ev.ClipRect = null;
                        ev.ClipDrawing = op.Text;
                        ev.ClipScale = Math.Max(1, (int)v);
                        ev.ClipInverse = op.Inverse;
                    }
                }
                else
                {
                    // A \t moves a rectangle from the one before it, or from the whole script when there was none.
                    if (ev.ClipRect is null)
                    {
                        ev.ClipRect = ev.NewRect();
                        Script.AsSpan().CopyTo(ev.ClipRect);
                    }

                    for (int i = 0; i < 4; i++)
                    {
                        ev.ClipRect[i] = Mix(ev.ClipRect[i], op.Values[i], k);
                    }

                    ev.ClipDrawing = null;
                    ev.ClipInverse = op.Inverse;
                }

                break;
            case AssTag.Origin:
                if (!originSet && k >= 1)
                {
                    ev.Origin = new Vector2((float)op.Values[0], (float)op.Values[1]);
                    originSet = true;
                }

                break;
            case AssTag.Wrap:
                if (k >= 1)
                {
                    ev.Wrap = (int)v;
                }

                break;
            case AssTag.Drawing:
                if (k >= 1)
                {
                    look.Drawing = Math.Max(0, (int)v);
                }

                break;
            case AssTag.DrawingBaseline:
                if (k >= 1)
                {
                    look.DrawingBaseline = v;
                }

                break;
            case AssTag.Transform:
                {
                    long t1 = op.T1, t2 = op.T2;
                    if (t1 == 0 && t2 == 0)
                    {
                        t2 = _duration;
                    }

                    double power = now < t1 ? 0 : now >= t2 || t2 <= t1 ? 1 : Math.Pow((double)(now - t1) / (t2 - t1), op.Accel);
                    if (!double.IsFinite(power))
                    {
                        power = now >= t2 ? 1 : 0;
                    }

                    foreach (AssOp inner in op.Inner!)
                    {
                        if (Animatable(inner.Tag))
                        {
                            Set(look, ev, inner, style, power, ref originSet, now);
                        }
                    }

                    break;
                }
        }
    }

    private static bool Animatable(AssTag tag) => tag switch
    {
        AssTag.FontSize or AssTag.ScaleX or AssTag.ScaleY or AssTag.ScaleReset or AssTag.Spacing or AssTag.RotateX or AssTag.RotateY or AssTag.RotateZ
            or AssTag.ShearX or AssTag.ShearY or AssTag.Border or AssTag.BorderX or AssTag.BorderY or AssTag.Shadow or AssTag.ShadowX or AssTag.ShadowY
            or AssTag.Blur or AssTag.EdgeBlur or AssTag.Color or AssTag.Alpha or AssTag.AllAlpha => true,
        AssTag.Clip => true,
        _ => false,
    };

    /// <summary>
    /// A scale in percent as drawn: 0 to 10000 (100 times). Larger ones only make glyphs far bigger than any frame, whose outlines
    /// take minutes to flatten; NaN is 0.
    /// </summary>
    internal static double Scale(double percent) => percent > 0 ? Math.Min(percent, 10_000) : 0;

    private static byte MixByte(byte from, byte to, double k) => k >= 1 ? to : (byte)Math.Clamp((int)(((1 - k) * from) + (k * to)), 0, 255);

    private static ref Rgba8 ColorRef(AssLook look, int index)
    {
        switch (index)
        {
            case 2:
                return ref look.C2;
            case 3:
                return ref look.C3;
            case 4:
                return ref look.C4;
            default:
                return ref look.C1;
        }
    }

    private static Rgba8 DefaultColor(SubtitleStyle style, int index) => index switch
    {
        2 => style.SecondaryColor,
        3 => style.OutlineColor,
        4 => style.BackColor,
        _ => style.PrimaryColor,
    };

    /// <summary>
    /// Reads a span's other tags into operations; tags it does not know go to <paramref name="unknown"/>. Inside a <c>\t</c>
    /// (<paramref name="nested"/>) a further <c>\t</c> is skipped, as it would not animate anything: read, a line of nested
    /// ones would recurse once per level.
    /// </summary>
    internal static List<AssOp> Parse(string tags, SortedSet<string>? unknown, bool nested = false)
    {
        var ops = new List<AssOp>();
        int at = tags.IndexOf('\\');
        while (at >= 0 && at < tags.Length)
        {
            int end = TagEnd(tags, at + 1);
            ReadOnlySpan<char> tag = tags.AsSpan(at + 1, end - at - 1).Trim();
            if (Read(tag, unknown, nested) is AssOp op)
            {
                ops.Add(op);
            }

            at = end;
        }

        return ops;
    }

    /// <summary>Reads one tag, or returns <see langword="null"/> for one read elsewhere or not known.</summary>
    private static AssOp? Read(ReadOnlySpan<char> tag, SortedSet<string>? unknown, bool nested)
    {
        if (tag.IsEmpty)
        {
            return null;
        }

        // The longest names first, as libass matches them.
        if (Match(tag, "xbord", out ReadOnlySpan<char> rest))
        {
            return Number(AssTag.BorderX, rest);
        }

        if (Match(tag, "ybord", out rest))
        {
            return Number(AssTag.BorderY, rest);
        }

        if (Match(tag, "xshad", out rest))
        {
            return Number(AssTag.ShadowX, rest);
        }

        if (Match(tag, "yshad", out rest))
        {
            return Number(AssTag.ShadowY, rest);
        }

        if (Match(tag, "iclip", out rest))
        {
            return ClipOf(rest, inverse: true);
        }

        if (Match(tag, "clip", out rest))
        {
            return ClipOf(rest, inverse: false);
        }

        if (Match(tag, "blur", out rest))
        {
            return Number(AssTag.Blur, rest);
        }

        if (Match(tag, "bord", out rest))
        {
            return Number(AssTag.Border, rest);
        }

        if (Match(tag, "shad", out rest))
        {
            return Number(AssTag.Shadow, rest);
        }

        if (Match(tag, "fscx", out rest))
        {
            return Number(AssTag.ScaleX, rest);
        }

        if (Match(tag, "fscy", out rest))
        {
            return Number(AssTag.ScaleY, rest);
        }

        if (Match(tag, "fsc", out rest))
        {
            return new AssOp(AssTag.ScaleReset);
        }

        if (Match(tag, "fsp", out rest))
        {
            return Number(AssTag.Spacing, rest);
        }

        if (Match(tag, "fs", out rest))
        {
            // \fs+n and \fs-n step the size by n tenths; a plain \fs is a span field.
            if (rest.Length > 0 && rest[0] is '+' or '-' && Prefix(rest, out double step))
            {
                return new AssOp(AssTag.FontSizeStep) { Value = step };
            }

            return Prefix(rest, out double size) ? new AssOp(AssTag.FontSize) { Value = size } : null;
        }

        if (Match(tag, "frx", out rest))
        {
            return Number(AssTag.RotateX, rest);
        }

        if (Match(tag, "fry", out rest))
        {
            return Number(AssTag.RotateY, rest);
        }

        if (Match(tag, "frz", out rest) || Match(tag, "fr", out rest))
        {
            return Number(AssTag.RotateZ, rest);
        }

        if (Match(tag, "fax", out rest))
        {
            return Number(AssTag.ShearX, rest);
        }

        if (Match(tag, "fay", out rest))
        {
            return Number(AssTag.ShearY, rest);
        }

        if (Match(tag, "be", out rest))
        {
            return Number(AssTag.EdgeBlur, rest);
        }

        if (Match(tag, "org", out rest))
        {
            return Numbers(rest) is { Length: >= 2 } o ? new AssOp(AssTag.Origin) { Values = [o[0], o[1]] } : null;
        }

        if (Match(tag, "pbo", out rest))
        {
            return Number(AssTag.DrawingBaseline, rest);
        }

        if (Match(tag, "alpha", out rest))
        {
            return AlphaOf(AssTag.AllAlpha, 0, rest);
        }

        if (tag.Length >= 2 && tag[0] is >= '1' and <= '4' && tag[1] is 'c' or 'a')
        {
            int index = tag[0] - '0';
            return tag[1] == 'c' ? ColorOf(index, tag[2..]) : AlphaOf(AssTag.Alpha, index, tag[2..]);
        }

        if (tag[0] == 'c' && tag.Length > 1 && tag[1] != 'l')
        {
            return ColorOf(1, tag[1..]);
        }

        if (tag[0] == 't' && tag.Length > 1 && tag[1] == '(')
        {
            return nested ? null : TransformOf(tag[1..], unknown);
        }

        if (tag[0] == 'r' && !tag.StartsWith("rnd"))
        {
            return new AssOp(AssTag.Reset) { Text = tag[1..].Trim().ToString() };
        }

        if (tag[0] == 'q' && tag.Length > 1 && char.IsAsciiDigit(tag[1]))
        {
            return new AssOp(AssTag.Wrap) { Value = Math.Clamp(tag[1] - '0', 0, 3) };
        }

        if (tag[0] == 'p' && tag.Length > 1 && Prefix(tag[1..], out double scale))
        {
            return new AssOp(AssTag.Drawing) { Value = Math.Clamp(scale, 0, 31) };
        }

        if (tag[0] == 'k' || tag[0] == 'K')
        {
            ReadOnlySpan<char> value = tag[1..];
            char kind = 'k';
            if (tag[0] == 'K' || (value.Length > 0 && value[0] == 'f'))
            {
                kind = 'f';
                value = tag[0] == 'K' ? value : value[1..];
            }
            else if (value.Length > 0 && value[0] == 'o')
            {
                kind = 'o';
                value = value[1..];
            }
            else if (value.Length > 0 && value[0] == 't')
            {
                return null;
            }

            return Prefix(value, out double cs) ? new AssOp(AssTag.Karaoke) { Kind = kind, Value = Math.Clamp(cs, 0, 1e9) } : null;
        }

        if (tag[0] == 'b' && tag.Length > 1 && Prefix(tag[1..], out double weight))
        {
            return new AssOp(AssTag.Weight) { Value = weight };
        }

        if (unknown is not null)
        {
            string name = Name(tag);
            if (name.Length > 0 && !Elsewhere.Contains(name))
            {
                unknown.Add(name);
            }
        }

        return null;
    }

    private static bool Match(ReadOnlySpan<char> tag, string name, out ReadOnlySpan<char> rest)
    {
        if (tag.StartsWith(name, StringComparison.Ordinal))
        {
            rest = tag[name.Length..];
            return true;
        }

        rest = default;
        return false;
    }

    private static AssOp? Number(AssTag kind, ReadOnlySpan<char> rest) => Prefix(rest, out double v) ? new AssOp(kind) { Value = v } : null;

    /// <summary>The number a value starts with, as libass reads it (<c>2.5px</c> is 2.5).</summary>
    internal static bool Prefix(ReadOnlySpan<char> text, out double value)
    {
        text = text.TrimStart();
        int i = 0;
        if (i < text.Length && text[i] is '+' or '-')
        {
            i++;
        }

        int digits = 0;
        while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '.'))
        {
            i++;
            digits++;
        }

        if (digits > 0 && i < text.Length && text[i] is 'e' or 'E')
        {
            int j = i + 1;
            if (j < text.Length && text[j] is '+' or '-')
            {
                j++;
            }

            if (j < text.Length && char.IsAsciiDigit(text[j]))
            {
                i = j;
                while (i < text.Length && char.IsAsciiDigit(text[i]))
                {
                    i++;
                }
            }
        }

        value = 0;
        if (digits == 0 || !double.TryParse(text[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !double.IsFinite(value))
        {
            value = 0;
            return false;
        }

        value = Math.Clamp(value, -1e6, 1e6);
        return true;
    }

    /// <summary>The numbers in parentheses, or <see langword="null"/>.</summary>
    private static double[]? Numbers(ReadOnlySpan<char> rest)
    {
        rest = rest.Trim();
        if (rest.Length == 0 || rest[0] != '(')
        {
            return null;
        }

        rest = rest[1..];
        int close = rest.LastIndexOf(')');
        if (close >= 0)
        {
            rest = rest[..close];
        }

        var values = new List<double>();
        foreach (Range part in rest.Split(','))
        {
            if (!Prefix(rest[part], out double v))
            {
                return null;
            }

            values.Add(v);
        }

        return [.. values];
    }

    private static AssOp? ClipOf(ReadOnlySpan<char> rest, bool inverse)
    {
        rest = rest.Trim();
        if (rest.Length == 0 || rest[0] != '(')
        {
            return null;
        }

        if (Numbers(rest) is { Length: 4 } r)
        {
            return new AssOp(AssTag.Clip) { Values = [Math.Min(r[0], r[2]), Math.Min(r[1], r[3]), Math.Max(r[0], r[2]), Math.Max(r[1], r[3])], Inverse = inverse };
        }

        // A vector clip: [scale,] drawing commands.
        ReadOnlySpan<char> body = rest[1..];
        int close = body.LastIndexOf(')');
        if (close >= 0)
        {
            body = body[..close];
        }

        int scale = 1;
        int comma = body.IndexOf(',');
        if (comma >= 0 && Prefix(body[..comma], out double s))
        {
            scale = (int)Math.Clamp(s, 1, 31);
            body = body[(comma + 1)..];
        }

        return body.Trim().IsEmpty ? null : new AssOp(AssTag.Clip) { Text = body.Trim().ToString(), Value = scale, Inverse = inverse };
    }

    private static AssOp? ColorOf(int index, ReadOnlySpan<char> value)
    {
        if (Hex(value) is not uint bgr)
        {
            return value.Trim().IsEmpty ? new AssOp(AssTag.Color) { Index = index } : null;
        }

        return new AssOp(AssTag.Color) { Index = index, Values = [bgr & 0xFF, (bgr >> 8) & 0xFF, (bgr >> 16) & 0xFF] };
    }

    private static AssOp? AlphaOf(AssTag kind, int index, ReadOnlySpan<char> value)
    {
        if (Hex(value) is not uint a)
        {
            return value.Trim().IsEmpty ? new AssOp(kind) { Index = index } : null;
        }

        return new AssOp(kind) { Index = index, Value = a & 0xFF, Values = [a & 0xFF] };
    }

    /// <summary>An ASS hex value (<c>&amp;H00FF00&amp;</c>, with or without the ampersands and the H).</summary>
    private static uint? Hex(ReadOnlySpan<char> value)
    {
        value = value.Trim().TrimStart('&');
        if (value.Length > 0 && value[0] is 'H' or 'h')
        {
            value = value[1..];
        }

        int i = 0;
        uint result = 0;
        while (i < value.Length && char.IsAsciiHexDigit(value[i]) && i < 8)
        {
            result = (result << 4) | (uint)Convert.ToInt32(value[i].ToString(), 16);
            i++;
        }

        return i == 0 ? null : result;
    }

    private static AssOp? TransformOf(ReadOnlySpan<char> rest, SortedSet<string>? unknown)
    {
        ReadOnlySpan<char> body = rest[1..];
        int close = body.LastIndexOf(')');
        if (close >= 0)
        {
            body = body[..close];
        }

        int slash = body.IndexOf('\\');
        if (slash < 0)
        {
            return null;
        }

        var numbers = new List<double>();
        foreach (Range part in body[..slash].Split(','))
        {
            ReadOnlySpan<char> p = body[..slash][part].Trim();
            if (p.IsEmpty)
            {
                continue;
            }

            if (!Prefix(p, out double v))
            {
                return null;
            }

            numbers.Add(v);
        }

        (long t1, long t2, double accel) = numbers.Count switch
        {
            0 => (0L, 0L, 1.0),
            1 => (0L, 0L, numbers[0]),
            2 => ((long)numbers[0], (long)numbers[1], 1.0),
            _ => ((long)numbers[0], (long)numbers[1], numbers[2]),
        };

        return new AssOp(AssTag.Transform) { T1 = t1, T2 = t2, Accel = accel > 0 ? accel : 1, Inner = Parse(body[slash..].ToString(), unknown, nested: true) };
    }

    /// <summary>A tag's name: an optional digit and the letters after it.</summary>
    private static string Name(ReadOnlySpan<char> tag)
    {
        int i = 0;
        if (i < tag.Length && char.IsAsciiDigit(tag[i]))
        {
            i++;
        }

        while (i < tag.Length && char.IsAsciiLetter(tag[i]))
        {
            i++;
        }

        return tag[..i].ToString();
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

    private static long Milliseconds(MediaTime time)
    {
        try
        {
            return Math.Clamp(time.Rescale(new Rational(1, 1000)).Ticks, -(1L << 40), 1L << 40);
        }
        catch (OverflowException)
        {
            return time.Ticks < 0 ? -(1L << 40) : 1L << 40;
        }
    }
}
