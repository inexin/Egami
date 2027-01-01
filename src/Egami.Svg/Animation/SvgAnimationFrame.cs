using System.Numerics;

using Egami.Svg.Reading;

namespace Egami.Svg.Animation;

/// <summary>
/// The animated values at one moment: for each animated element and attribute, the result of its animation sandwich (SMIL
/// Animation, "The animation sandwich model"). The styler and resolver read these in place of the attribute values, so the
/// element tree is never edited.
/// </summary>
internal sealed class SvgAnimationFrame
{
    private readonly Dictionary<SvgElement, Dictionary<string, string>> _values = new(IdentityComparer.Instance);
    private readonly Dictionary<SvgElement, Matrix3x2> _motion = new(IdentityComparer.Instance);
    private readonly HashSet<SvgElement> _discarded = new(IdentityComparer.Instance);
    private Dictionary<SvgElement, SvgFrameElement>? _cssElements;
    private readonly List<SvgElement> _stored = [];

    private SvgAnimationFrame()
    {
    }

    /// <summary>Gets a value indicating whether nothing is animated or discarded at this moment, and no CSS animation may run.</summary>
    public bool IsEmpty => _values.Count == 0 && _motion.Count == 0 && _discarded.Count == 0 && !CssAnimations;

    /// <summary>Gets the moment, in seconds since the document loaded.</summary>
    public double Time { get; private init; }

    /// <summary>Gets a value indicating whether the document has CSS animations, which the styler runs at <see cref="Time"/>.</summary>
    public bool CssAnimations { get; private init; }

    /// <summary>Gets the animated value of an attribute, if it has one at this moment.</summary>
    public bool TryGet(SvgElement element, string name, out string? value)
    {
        if (_values.TryGetValue(element, out Dictionary<string, string>? values) && values.TryGetValue(name, out string? v))
        {
            value = v;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>Gets an element's animated attributes, or null when it has none.</summary>
    public IReadOnlyDictionary<string, string>? For(SvgElement element) => _values.GetValueOrDefault(element);

    /// <summary>Gets the elements whose animated values are stored so far, in the order they were stored.</summary>
    public IReadOnlyList<SvgElement> Stored => _stored;

    /// <summary>Gets a value indicating whether an animation sets some element's class, so selectors must match at this moment.</summary>
    public bool AnimatesClass { get; private set; }

    /// <summary>The element as selectors see it in this frame, with animated classes; one per element.</summary>
    public SvgFrameElement CssElement(SvgElement element)
    {
        _cssElements ??= new Dictionary<SvgElement, SvgFrameElement>(IdentityComparer.Instance);
        if (!_cssElements.TryGetValue(element, out SvgFrameElement? css))
        {
            css = new SvgFrameElement(element, this);
            _cssElements[element] = css;
        }

        return css;
    }

    /// <summary>Gets the supplemental transform animateMotion puts on an element, applied after its own transform.</summary>
    public bool TryGetMotion(SvgElement element, out Matrix3x2 motion) => _motion.TryGetValue(element, out motion);

    /// <summary>Gets a value indicating whether a discard has removed the element, or one of its ancestors, by this moment.</summary>
    public bool IsDiscarded(SvgElement element)
    {
        if (_discarded.Count == 0)
        {
            return false;
        }

        for (SvgElement? e = element; e is not null; e = e.Parent)
        {
            if (_discarded.Contains(e))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Computes the values at <paramref name="time"/> seconds. Each attribute's active and frozen animations are applied in
    /// priority order, the one that began first at the bottom (document order breaks ties); each sees the result below it, or
    /// the base value <paramref name="baseValue"/> gives, as its underlying value. Elements are done ancestors first, and the
    /// frame is passed to <paramref name="baseValue"/> as it fills, so a property's base value can inherit an ancestor's
    /// animated value. Discards that have begun remove their targets, and the animations inside them, from then on. An
    /// animation element <paramref name="applies"/> turns down (conditional processing) has no effect.
    /// </summary>
    public static SvgAnimationFrame Compute(SvgTimeline timeline, double time, Func<SvgAnimationFrame, SvgElement, string, string?> baseValue, Func<SvgElement, bool>? applies = null)
    {
        SvgAnimationFrame frame = new() { Time = time, CssAnimations = timeline.CssAnimations.Count > 0 };
        foreach (SvgAnimation a in timeline.Animations)
        {
            if (a.Kind == SvgAnimationKind.Discard && a.Intervals.Count > 0 && HasBegun(a.Intervals[0].Begin, time))
            {
                frame._discarded.Add(a.Target);
            }
        }

        Dictionary<SvgElement, Dictionary<string, List<Layer>>> sandwiches = new(IdentityComparer.Instance);
        Dictionary<SvgElement, List<Layer>> motions = new(IdentityComparer.Instance);
        foreach (SvgAnimation a in timeline.Animations)
        {
            if ((a.Function is null && a.Motion is null) || frame.IsDiscarded(a.Element) || (applies is not null && !applies(a.Element)) || !TryState(a, time, out Layer layer))
            {
                continue;
            }

            if (a.Motion is not null)
            {
                if (!motions.TryGetValue(a.Target, out List<Layer>? moving))
                {
                    moving = [];
                    motions[a.Target] = moving;
                }

                moving.Add(layer);
                continue;
            }

            if (a.AttributeName is null)
            {
                continue;
            }

            if (!sandwiches.TryGetValue(a.Target, out Dictionary<string, List<Layer>>? byName))
            {
                byName = new Dictionary<string, List<Layer>>(StringComparer.Ordinal);
                sandwiches[a.Target] = byName;
            }

            if (!byName.TryGetValue(a.AttributeName, out List<Layer>? layers))
            {
                layers = [];
                byName[a.AttributeName] = layers;
            }

            layers.Add(layer);
        }

        foreach (SvgElement element in sandwiches.Keys.OrderBy(Depth))
        {
            Dictionary<string, string> values = new(StringComparer.Ordinal);
            Dictionary<string, List<Layer>> byName = sandwiches[element];

            // color first: currentColor in another color's values is the element's color at this moment.
            IEnumerable<KeyValuePair<string, List<Layer>>> ordered = byName.ContainsKey("color") && byName.Count > 1
                ? byName.OrderBy(n => n.Key == "color" ? 0 : 1)
                : byName;
            foreach ((string name, List<Layer> layers) in ordered)
            {
                layers.Sort(Priority);
                string? value = null;
                bool haveBase = false;
                string? baseText = null;
                string? currentColor = null;
                foreach (Layer layer in layers)
                {
                    SvgAnimationFunction f = layer.Animation.Function!;
                    string? underlying = value;
                    if (underlying is null && f.NeedsUnderlying)
                    {
                        if (!haveBase)
                        {
                            baseText = baseValue(frame, element, name);
                            haveBase = true;
                        }

                        underlying = baseText;
                    }

                    if (currentColor is null && name != "color" && f.Kind == SvgValueKind.Color &&
                        (f.UsesCurrentColor || SvgAnimationFunction.IsCurrentColor(underlying)))
                    {
                        currentColor = values.TryGetValue("color", out string? animated) ? animated : baseValue(frame, element, "color");
                    }

                    value = f.Evaluate(layer.Progress, layer.Iteration, underlying, currentColor);
                }

                if (value is not null)
                {
                    values[name] = value;
                }
            }

            if (values.Count > 0)
            {
                frame._values[element] = values;
                frame._stored.Add(element);
                frame.AnimatesClass |= values.ContainsKey("class");
            }
        }

        foreach ((SvgElement element, List<Layer> layers) in motions)
        {
            // Motions stack like transforms: an additive one is applied before (inside) the motion below it, a replacing one
            // stands alone.
            layers.Sort(Priority);
            Matrix3x2 motion = Matrix3x2.Identity;
            foreach (Layer layer in layers)
            {
                SvgMotionFunction m = layer.Animation.Motion!;
                Matrix3x2 here = m.Evaluate(layer.Progress, layer.Iteration);
                motion = m.Additive ? here * motion : here;
            }

            frame._motion[element] = motion;
        }

        return frame;
    }

    private static int Priority(Layer x, Layer y) => x.Begin != y.Begin ? x.Begin.CompareTo(y.Begin) : x.Animation.Order.CompareTo(y.Animation.Order);

    private static int Depth(SvgElement element)
    {
        int depth = 0;
        for (SvgElement? e = element.Parent; e is not null; e = e.Parent)
        {
            depth++;
        }

        return depth;
    }

    /// <summary>
    /// Where an animation is at a time: in an interval (its simple time as a fraction and its repetition), frozen after one,
    /// or not in effect.
    /// </summary>
    internal static bool TryState(SvgAnimation a, double time, out Layer layer)
    {
        layer = default;
        List<SvgInterval> intervals = a.Intervals;

        // The last interval that has begun by now.
        int lo = 0, hi = intervals.Count - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (HasBegun(intervals[mid].Begin, time))
            {
                found = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        if (found < 0)
        {
            return false;
        }

        SvgInterval interval = intervals[found];
        double d = a.SimpleDuration;
        if (time < interval.PlayEnd - SvgTimeline.Tolerance)
        {
            double active = Math.Max(time - interval.Begin, 0);
            if (!double.IsFinite(d))
            {
                layer = new Layer(a, interval.Begin, 0, 0);
                return true;
            }

            double repetitions = Snap(active / d);
            double iteration = Math.Floor(repetitions);
            if (repetitions == iteration)
            {
                active = iteration * d;
            }

            layer = new Layer(a, interval.Begin, (active - (iteration * d)) / d, (long)Math.Min(iteration, long.MaxValue));
            return true;
        }

        // After it plays (and through a min extension): fill="freeze" holds the value it ended on.
        if (!a.Freeze)
        {
            return false;
        }

        double played = interval.PlayEnd - interval.Begin;
        if (!double.IsFinite(d) || played <= 0)
        {
            layer = new Layer(a, interval.Begin, 0, 0);
            return true;
        }

        double repeats = played / d;
        double whole = Math.Round(repeats);
        if (whole >= 1 && Math.Abs(repeats - whole) < 1e-9)
        {
            // Ended on a repeat boundary: the frozen value is the end of the simple duration, in the last repetition.
            layer = new Layer(a, interval.Begin, 1, (long)Math.Min(whole - 1, long.MaxValue));
            return true;
        }

        double floor = Math.Floor(repeats);
        layer = new Layer(a, interval.Begin, repeats - floor, (long)Math.Min(floor, long.MaxValue));
        return true;
    }

    // Begins and ends are sums of durations, which can miss the moment asked for by a rounding error: 0.1 + 0.2 is just
    // after 0.3. An interval has begun, and the one before it ended, within the same tolerance, so a chain leaves no gap.
    private static bool HasBegun(double begin, double time) => begin <= time + SvgTimeline.Tolerance;

    /// <summary>
    /// A number of repetitions, made whole when rounding in the division left it next to a whole number: 0.3 / 0.1 is 3.
    /// </summary>
    internal static double Snap(double repetitions)
    {
        double whole = Math.Round(repetitions);
        return Math.Abs(repetitions - whole) <= Math.Max(1e-9, Math.Abs(repetitions) * 1e-15) ? whole : repetitions;
    }

    /// <summary>One animation's part in a sandwich: its priority (the begin of its interval) and where it is.</summary>
    internal readonly record struct Layer(SvgAnimation Animation, double Begin, double Progress, long Iteration);
}
