using System.Globalization;
using System.Numerics;
using System.Text;
using System.Xml;

using Egami.AnimationFrameDrawing;
using Egami.Css;
using Egami.Pixels;
using Egami.Svg.Animation;
using Egami.Svg.Reading;
using Egami.Svg.Resolving;
using Egami.Svg.Styling;

namespace Egami.Svg;

/// <content>Drawing a document's animations as frames.</content>
public sealed partial class SvgDocument
{
    /// <summary>
    /// Draws the document's animations into one animated raster, ready to save as GIF, APNG, WebP or AVIF: a frame every
    /// 1/<see cref="SvgAnimationOptions.FrameRate"/> seconds from <see cref="SvgAnimationOptions.Start"/> for
    /// <see cref="SvgAnimationOptions.Length"/>, or, when that is not set, for one loop period when every animation loops,
    /// else up to and including the end of the last animation, else <see cref="SvgAnimationOptions.MaxLength"/>. Each frame's
    /// <see cref="Metadata.FrameMetadata.Delay"/> is how long it lasts; frames equal to the one before are merged into it
    /// unless <see cref="SvgAnimationOptions.MergeDuplicates"/> is off. The raster loops forever
    /// (<see cref="Metadata.RasterMetadata.LoopCount"/> 0) when the document has a <see cref="SvgAnimationInfo.LoopPeriod"/>
    /// that was not cut at the maximum length, else it plays once. A document without animations gives one frame. Frames are drawn on as many threads as the context
    /// allows.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type of the raster.</typeparam>
    /// <param name="options">The frame rate, start, length and drawing options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The raster, with one frame per distinct moment.</returns>
    /// <exception cref="LimitExceededException">
    /// A frame would break the context's size limits, or all the frames, before merging, would break
    /// <see cref="SafetyLimits.MaxFrames"/> or <see cref="SafetyLimits.MaxTotalBytes"/>. Checked before anything is drawn.
    /// </exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Svg.cs" region="rasterize-animation"/>
    /// </example>
    public Raster<TPixel> RasterizeAnimation<TPixel>(SvgAnimationOptions? options = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        options ??= SvgAnimationOptions.Default;
        SvgRenderOptions render = options.Render ?? SvgRenderOptions.Default;
        EgamiContext context = render.Context ?? Options.EffectiveContext;
        return RasterizePlanned<TPixel>(Plan(options, context), render, context, options.MergeDuplicates);
    }

    /// <summary>Draws planned frames into one animated raster, after checking the size and frame limits.</summary>
    internal Raster<TPixel> RasterizePlanned<TPixel>(FramePlan plan, SvgRenderOptions render, EgamiContext context, bool merge)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        (int w, int h) = RasterSize(render, context.Limits);
        AnimationFrames.Check<TPixel>(plan.Count, plan.Count, w, h, context.Limits);
        return AnimationFrames.Collect(Frames<TPixel>(plan, w, h, context, render, merge), plan.Loops);
    }

    /// <summary>
    /// Draws the document's animations frame by frame, as <see cref="RasterizeAnimation{TPixel}(SvgAnimationOptions?)"/> plans
    /// them, without holding them all: each is drawn as it is needed (a few ahead, one per thread the context allows) and
    /// handed over with the moment it shows and how long it lasts, for a video encoder or anything else that takes frames one
    /// at a time. Turn <see cref="SvgAnimationOptions.MergeDuplicates"/> off for a constant frame rate. Each frame's raster
    /// belongs to the caller, who disposes it; frames not yet taken when the enumeration stops are disposed.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type of the frames.</typeparam>
    /// <param name="options">The frame rate, start, length and drawing options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The frames, in order.</returns>
    /// <exception cref="LimitExceededException">
    /// A frame would break the context's size limits, the frame count <see cref="SafetyLimits.MaxFrames"/>, or the frames drawn
    /// at once <see cref="SafetyLimits.MaxTotalBytes"/>. Checked when this is called, before anything is drawn.
    /// </exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Svg.cs" region="render-frames"/>
    /// </example>
    public IEnumerable<SvgFrame<TPixel>> RenderFrames<TPixel>(SvgAnimationOptions? options = null)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        options ??= SvgAnimationOptions.Default;
        SvgRenderOptions render = options.Render ?? SvgRenderOptions.Default;
        EgamiContext context = render.Context ?? Options.EffectiveContext;
        return RenderPlanned<TPixel>(Plan(options, context), render, context, options.MergeDuplicates);
    }

    /// <summary>Streams planned frames, after checking the size, the frame count and the frames held at once.</summary>
    internal IEnumerable<SvgFrame<TPixel>> RenderPlanned<TPixel>(FramePlan plan, SvgRenderOptions render, EgamiContext context, bool merge)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        (int w, int h) = RasterSize(render, context.Limits);
        AnimationFrames.Check<TPixel>(plan.Count, Math.Min(plan.Count, AnimationFrames.Threads(plan.Count, context.MaxParallelism) + 1), w, h, context.Limits);
        return Wrap(Frames<TPixel>(plan, w, h, context, render, merge));
    }

    /// <summary>
    /// Returns a static copy of the document as it looks at one moment: the values SMIL and CSS animations give then are
    /// written into the copy (SMIL's into the attributes they animate, and into <c>style</c> where a style sheet or style
    /// attribute sets the same property and would win over the attribute; CSS animations' into each element's <c>style</c>
    /// attribute, geometry such as <c>r</c> and <c>d</c> into its attribute and, where a style sheet or style attribute sets it
    /// too, into <c>style</c>; animateMotion's movement into the element's
    /// transform), elements a discard has removed by then are left out, and the animation elements and the elements' CSS
    /// animations are taken away. Drawing the copy gives the picture <see cref="SvgRenderOptions.Time"/> gives at that moment;
    /// saving it gives an SVG any viewer shows as that picture. This document is not changed.
    /// </summary>
    /// <param name="time">The moment since the document began; not negative.</param>
    /// <returns>The static copy, with this document's load options.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="time"/> is negative.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Svg.cs" region="freeze"/>
    /// </example>
    public SvgDocument Freeze(TimeSpan time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(time, TimeSpan.Zero);
        List<SvgElement> source = [Root, .. Root.Descendants()];
        SvgElement root = (SvgElement)Root.Clone();
        List<SvgElement> copy = [root, .. root.Descendants()];
        Dictionary<SvgElement, SvgElement> map = new(IdentityComparer.Instance);
        for (int i = 0; i < source.Count; i++)
        {
            map[source[i]] = copy[i];
        }

        SvgDocument frozen = new(root, Options);
        if (Frame(time, _treeLanguages) is not SvgAnimationFrame frame)
        {
            RemoveAnimationElements(source, map);
            return frozen;
        }

        // The values of this moment, as a draw at this time resolves them.
        SvgReport report = new(strict: false);
        Dictionary<(SvgElement, string), float> pixels = [];
        SvgResolver resolver = new(this, report, _treeLanguages, frame) { MotionTransforms = new(IdentityComparer.Instance), GeometryPixels = pixels };
        resolver.Resolve();

        // Elements of other documents (SVG images) are left alone: only this document's are copied.
        foreach (SvgElement element in frame.Stored)
        {
            if (map.TryGetValue(element, out SvgElement? target))
            {
                CssCascadedStyle? rules = null;
                foreach ((string name, string value) in frame.For(element)!)
                {
                    // An attributeName no XML attribute can have (a typo such as "fi~l", another prefix) animates nothing.
                    if (IsAttributeName(name))
                    {
                        (bool attribute, bool style) = resolver.Styler.Bake(element, name, value, ref rules);
                        if (attribute)
                        {
                            target.Attributes[name] = Pixels(pixels, element, name, value);
                        }

                        if (style || IsMixed(name, value))
                        {
                            AppendStyle(target, $"{name}: {CssValue(name, value)}; ");
                        }
                    }
                }
            }
        }

        if (resolver.Styler.AnimatedValues is { } animated)
        {
            foreach ((SvgElement element, Dictionary<string, string> values) in animated)
            {
                if (!map.TryGetValue(element, out SvgElement? target))
                {
                    continue;
                }

                StringBuilder style = new();
                foreach ((string name, string value) in values)
                {
                    if (SvgProperties.Geometry.TryGetValue(name, out string[]? owners) && owners.Contains(element.Name))
                    {
                        target.Attributes[name] = name == "d" ? PathData(value) : Pixels(pixels, element, name, value);

                        // Where a style sheet or style attribute sets the property too, it wins over the attribute.
                        if (IsMixed(name, value) || resolver.Styler.Cascaded(element).TryGetDeclaration(name, out _))
                        {
                            style.Append(name).Append(": ").Append(value).Append("; ");
                        }
                    }
                    else
                    {
                        style.Append(name).Append(": ").Append(value).Append("; ");
                    }
                }

                AppendStyle(target, style.ToString());
            }
        }

        foreach ((SvgElement element, Matrix3x2 m) in resolver.MotionTransforms)
        {
            if (!map.TryGetValue(element, out SvgElement? target))
            {
                continue;
            }

            // The whole transform of this moment, motion included, in place of what the element's style would make of it.
            AppendStyle(target, string.Create(CultureInfo.InvariantCulture, $"transform: matrix({m.M11:R}, {m.M12:R}, {m.M21:R}, {m.M22:R}, {m.M31:R}, {m.M32:R}) !important; transform-origin: 0 0 !important; translate: none !important; rotate: none !important; scale: none !important; offset-path: none !important; "));
        }

        lock (_timelineLock)
        {
            foreach ((SvgElement element, _) in Timeline(time.TotalSeconds).CssAnimations)
            {
                if (map.TryGetValue(element, out SvgElement? target) && !(target.Attributes["style"]?.Contains("animation-name: none !important", StringComparison.Ordinal) ?? false))
                {
                    AppendStyle(target, "animation-name: none !important; ");
                }
            }
        }

        foreach (SvgElement element in source)
        {
            if (element != Root && frame.IsDiscarded(element) && map[element].Parent is SvgElement parent)
            {
                parent.Children.Remove(map[element]);
            }
        }

        RemoveAnimationElements(source, map);
        return frozen;
    }

    // Takes the SMIL animation elements out of the copy.
    private void RemoveAnimationElements(List<SvgElement> source, Dictionary<SvgElement, SvgElement> map)
    {
        foreach (SvgElement element in source)
        {
            if (element.Name is "animate" or "set" or "animateTransform" or "animateMotion" or "discard" && element.IsSvgOrBare(this)
                && map[element].Parent is SvgElement parent)
            {
                parent.Children.Remove(map[element]);
            }
        }
    }

    // Adds declarations at the end of an element's style attribute, where they win over the same properties before them.
    private static bool IsAttributeName(string name)
    {
        if (name.Length == 0 || !XmlConvert.IsStartNCNameChar(name[0]))
        {
            return false;
        }

        foreach (char c in name.AsSpan(1))
        {
            if (!XmlConvert.IsNCNameChar(c))
            {
                return false;
            }
        }

        return true;
    }

    // A geometry value mixing a percentage and a length, which only the property can say.
    private static bool IsMixed(string name, string value) => value.StartsWith("calc(", StringComparison.Ordinal) && SvgProperties.Geometry.ContainsKey(name);

    // An attribute cannot hold such a mix, so beside the property it gets what the mix came to in pixels, for readers that take
    // geometry from attributes; where nothing was drawn with it, the attribute stays as it was.
    private static string? Pixels(Dictionary<(SvgElement, string), float> pixels, SvgElement element, string name, string value) =>
        !IsMixed(name, value) ? value
        : pixels.TryGetValue((element, name), out float result) ? result.ToString("R", CultureInfo.InvariantCulture)
        : element.Attributes[name];

    // An attribute may give a length without a unit; in a style attribute it needs one.
    private static string CssValue(string name, string value) =>
        (SvgProperties.Geometry.ContainsKey(name) || name is "font-size" or "letter-spacing" or "word-spacing")
        && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && number != 0
            ? value.Trim() + "px"
            : value;

    private static void AppendStyle(SvgElement element, string declarations)
    {
        if (declarations.Length == 0)
        {
            return;
        }

        string? style = element.Attributes["style"]?.TrimEnd();
        element.Attributes["style"] = string.IsNullOrEmpty(style) ? declarations.TrimEnd() : style.TrimEnd(';') + "; " + declarations.TrimEnd();
    }

    // The path data of a CSS path() value, as the d attribute holds it.
    private static string PathData(string value)
    {
        string v = value.Trim();
        if (v.StartsWith("path(", StringComparison.OrdinalIgnoreCase) && v.EndsWith(')'))
        {
            v = v[5..^1].Trim();
            if (v.Length >= 2 && v[0] is '"' or '\'' && v[^1] == v[0])
            {
                v = v[1..^1];
            }
        }

        return v;
    }

    /// <summary>
    /// Gathers frames into one animated raster: the first frame's raster becomes the result, the others are copied in and
    /// disposed; each frame's delay is how long it lasts, and the raster loops forever when the document loops.
    /// </summary>
    internal FramePlan Plan(SvgAnimationOptions options, EgamiContext context)
    {
        FramePlan plan = SvgFramePlan.Of(Animation, options);
        if (plan.Warning is string warning)
        {
            SvgReport report = new(strict: false);
            report.Note("Svg.AnimationLength", warning);
            report.Deliver(context.Diagnostics is null ? Options.EffectiveContext : context);
        }

        return plan;
    }

    private IEnumerable<DrawnFrame<TPixel>> Frames<TPixel>(FramePlan plan, int w, int h, EgamiContext context, SvgRenderOptions render, bool merge)
        where TPixel : unmanaged, IPixelType<TPixel> =>
        AnimationFrames.Draw(plan, context.MaxParallelism, time => RasterizeAt<TPixel>(w, h, context, render, time), merge);

    private static IEnumerable<SvgFrame<TPixel>> Wrap<TPixel>(IEnumerable<DrawnFrame<TPixel>> frames)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        foreach (DrawnFrame<TPixel> frame in frames)
        {
            yield return new SvgFrame<TPixel>(frame.Raster, frame.Time, frame.Duration);
        }
    }

    internal IEnumerable<DrawnFrame<TPixel>> DrawPlanned<TPixel>(FramePlan plan, SvgRenderOptions render, EgamiContext context)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        (int w, int h) = RasterSize(render, context.Limits);
        AnimationFrames.Check<TPixel>(plan.Count, Math.Min(plan.Count, AnimationFrames.Threads(plan.Count, context.MaxParallelism) + 1), w, h, context.Limits);
        return Frames<TPixel>(plan, w, h, context, render, merge: true);
    }
}
