using System.Buffers;

using Egami.Formats.Layers;
using Egami.Metadata;
using Egami.Operations;
using Egami.Operations.Compose;
using Egami.Pixels;

namespace Egami.Formats.Psd;

/// <summary>
/// Flattens a PSD's layers, bottom to top, one layer at a time, into premultiplied float RGBA the canvas's size, as Photoshop
/// composites them: the W3C compositing model with Photoshop's blend modes, a layer's coverage being its transparency times its
/// user mask (unless disabled; the default color outside the mask's bounds), vector mask, fill opacity and blending ranges, its
/// opacity applied as it blends. Clipped layers blend onto their base's content within the base's coverage, and the clipping
/// group goes down with the base's mode and opacity. A pass-through group draws its contents straight onto the backdrop, then
/// mixes the backdrop before and after by the group's opacity and mask; other groups are isolated. 8 and 16-bit documents blend
/// their encoded values, 32-bit ones linear light, as Photoshop does. Gray documents blend as RGB with equal channels. The
/// layers are given with <see cref="Add"/> in file order, so a load can flatten as it decodes them.
/// </summary>
internal sealed partial class PsdFlattener : LayerFlattener
{
    private readonly PsdFile _file;
    private readonly PsdFlattenOptions _options;
    private readonly Func<int, PsdLayer> _infoOf;
    private readonly Dictionary<int, int> _groupOf = [];
    private readonly bool _knocks;
    private readonly bool _lab;
    private PsdMask? _groupMask;

    /// <summary>Starts a flattening.</summary>
    /// <param name="file">The file, its records read.</param>
    /// <param name="options">The options.</param>
    /// <param name="context">The context whose limits the canvases count against.</param>
    /// <param name="warnings">Where to put what was skipped.</param>
    /// <param name="infoOf">The record of each layer as it is to be flattened (the caller's changed copy, or the file's).</param>
    public PsdFlattener(PsdFile file, PsdFlattenOptions options, EgamiContext context, WarningList warnings, Func<int, PsdLayer> infoOf)
        : base(file.Width, file.Height, file.Mode == PsdColorMode.Cmyk ? 4 : 3, context, warnings)
    {
        _file = file;
        _options = options;
        _infoOf = infoOf;
        _knocks = file.Records.Exists(r => r.Knockout is 1 or 2);
        _lab = file.Mode == PsdColorMode.Lab;

        // Each group's hidden start record (its GroupEnd) is matched with the group record that ends it, above its contents.
        Stack<int> open = new();
        for (int i = 0; i < file.Records.Count; i++)
        {
            PsdLayerKind kind = file.Records[i].Info.Kind;
            if (kind == PsdLayerKind.GroupEnd)
            {
                open.Push(i);
            }
            else if (kind != PsdLayerKind.Layer && open.Count > 0)
            {
                _groupOf[open.Pop()] = i;
            }
        }

        _frames.Add(new PsdFrame(NewCanvas(), -1, null, false, false));
    }

    private protected override bool IsFloating => _file.Depth == 32;

    /// <summary>
    /// Gets the bytes of canvases the flattening needs at the most, for <see cref="RasterInfo.WorkingBytes"/>: one per open group
    /// level and two for clipping, at 16 bytes a pixel (20 for CMYK), a coverage plane, one more for a feathered mask, and for
    /// layer effects one more canvas and six planes.
    /// </summary>
    public static long WorkingBytes(PsdFile file)
    {
        int depth = 0, deepest = 0;
        bool feather = false, effects = false;
        foreach (PsdLayerRecord record in file.Records)
        {
            feather |= record.UserMaskFeather > 0;
            effects |= PsdEffects.Has(record);
            if (record.Info.Kind == PsdLayerKind.GroupEnd)
            {
                deepest = Math.Max(deepest, ++depth);
            }
            else if (record.Info.Kind != PsdLayerKind.Layer)
            {
                depth = Math.Max(0, depth - 1);
            }
        }

        long pixel = file.Mode == PsdColorMode.Cmyk ? 20 : 16;
        // Effects: the backdrop kept for the layer's opacity, the clip of a clipped layer, the masks that hide effects, and the
        // shape, distance and two coverage planes they are drawn with (each the size of the effect area, the canvas at most).
        return (long)file.Width * file.Height * ((pixel * (deepest + 3)) + (feather ? 8 : 4) + (effects ? pixel + 24 : 0));
    }

    /// <summary>Adds the record at <paramref name="index"/>, in file order, with its pixels (its ink for CMYK) and mask when it has them.</summary>
    public void Add(int index, Raster? pixels, PsdMask? mask, InkRaster? ink = null)
    {
        PsdLayerRecord record = _file.Records[index];
        PsdFrame frame = (PsdFrame)_frames[^1];
        ReleaseFeather();
        switch (record.Info.Kind)
        {
            case PsdLayerKind.GroupEnd:
                Open(index, frame);
                return;
            case PsdLayerKind.OpenGroup or PsdLayerKind.ClosedGroup:
                if (frame.GroupIndex == index)
                {
                    Close(frame, mask);
                }

                return;
        }

        PsdLayer info = _infoOf(index);
        bool clipped = info.IsClipped && frame.Pending is not null;
        PsdPending? basis = clipped ? (PsdPending)frame.Pending! : null;
        if (!clipped)
        {
            Flush(frame);
        }

        bool hidden = frame.Hidden || !info.IsVisible || (basis?.Hidden ?? false);
        if (record.Info.LayerType == PsdLayerType.Adjustment)
        {
            if (!hidden)
            {
                Adjust(info, record, mask, clipped ? basis! : null, frame);
            }

            if (!clipped)
            {
                // What is clipped to a hidden adjustment layer is hidden with it.
                frame.Pending = hidden ? new PsdPending(null, null, default, info, record, hidden: true) : null;
            }

            return;
        }

        if (hidden)
        {
            if (!clipped)
            {
                frame.Pending = new PsdPending(null, null, default, info, record, hidden: true);
            }

            return;
        }

        PsdEffects? effects = EffectsOf(info, record);
        float[] buffer = clipped ? Scratch() : LayerCanvas();
        float[]? clip = clipped && effects is null ? null : LayerPlane();
        float[]? hide = effects is null ? null : HidePlane(record, mask, effects);
        Rect area = Render(info, record, pixels, ink, mask, buffer, clip, effects);
        if (clipped)
        {
            // The clipped layer blends onto the base's content within the base's coverage, which stays the clipping group's.
            PsdPending b = basis!;
            if (effects is not null)
            {
                EffectPending drawn = new(buffer, clip, area, info, record, effects, hide);
                DrawEffects(drawn, b.Buffer!, b.Clip);
                RecyclePlane(clip!, area);
                if (hide is not null)
                {
                    Release(hide);
                }

                Clear(buffer, DrawnArea(drawn));
            }
            else
            {
                BlendClipped(buffer, area, Blend(info, record.BlendRanges), b);
            }

            if (!record.BlendClippedAsGroup || !b.Record.BlendClippedAsGroup)
            {
                Skip("Psd.ClippingBlendSkipped", info.Name);
            }

            return;
        }

        frame.Pending = effects is null ? new PsdPending(buffer, clip, area, info, record, hidden: false) : new EffectPending(buffer, clip, area, info, record, effects, hide);
    }

    /// <summary>Flattens what is left and returns the canvas in the document's type, with alpha only when some pixel is not opaque.</summary>
    public Raster Finish()
    {
        try
        {
            return Output(Complete());
        }
        finally
        {
            ReleaseAll();
        }
    }

    /// <summary>Flattens what is left of a CMYK document and returns the canvas as an ink raster of <paramref name="inks"/>.</summary>
    public InkRaster FinishInk(Colors.InkSet inks)
    {
        try
        {
            return OutputInk(Complete(), inks);
        }
        finally
        {
            ReleaseAll();
        }
    }

    /// <summary>Returns every buffer the flattening still holds to the pool; the flattener cannot be used after.</summary>
    public override void ReleaseAll()
    {
        base.ReleaseAll();
        ReleaseVector();
        _featherFor = null;
        _featherPlane = null;
        _background = null;
        _groupMask = null;
    }

    private protected override void CloseOpenGroup(Frame frame) => Close((PsdFrame)frame, null);

    protected override string Message(string id, List<string> names)
    {
        string list = Listed(names);
        return id switch
        {
            "Psd.EffectsSkipped" => $"Layer effects Egami cannot draw (noise gradients, missing patterns, effects on knockout layers, damaged settings) were left out, on {list}.",
            "Psd.AdjustmentSkipped" => $"Adjustment layers of a kind Egami does not apply were left out: {list}.",
            "Psd.FillSkipped" => $"Fill layers Egami cannot draw (noise gradients, patterns the document does not hold) were left out: {list}.",
            "Psd.BlendModeUnknown" => $"Layers with a blend mode Egami does not know were blended Normal: {list}.",
            "Psd.ClippingBlendSkipped" => $"Clipped layers that blend with the layers under the base were blended with the base alone: {list}.",
            _ => base.Message(id, names),
        };
    }

    private void Open(int index, PsdFrame parent)
    {
        int group = _groupOf.TryGetValue(index, out int g) ? g : -1;
        PsdLayer? info = group >= 0 ? _infoOf(group) : null;
        bool clipped = info is not null && info.IsClipped && parent.Pending is not null;
        if (!clipped)
        {
            Flush(parent);
        }

        bool hidden = parent.Hidden || (info is not null && !info.IsVisible) || (clipped && parent.Pending!.Hidden);
        // A pass-through group with effects is isolated, as Photoshop draws it: the effects need its contents as one layer.
        bool passThrough = info is not null && info.BlendMode is null && info.BlendModeKey == "pass" && !clipped && !IsClipBase(group)
            && !(_options.ApplyEffects && PsdEffects.Of(_file.Records[group], _file) is not null);
        _frames.Add(new PsdFrame(GroupCanvas(parent, hidden, passThrough), group, info, hidden, passThrough)
        {
            Content = passThrough ? parent.Content : default,
        });
    }

    /// <summary>Returns whether something above the group record at <paramref name="group"/> is clipped to it, which isolates a pass-through group.</summary>
    private bool IsClipBase(int group)
    {
        int above = group + 1;
        if (above >= _file.Records.Count)
        {
            return false;
        }

        PsdLayerKind kind = _file.Records[above].Info.Kind;
        if (kind == PsdLayerKind.GroupEnd)
        {
            // A sibling group starts above: its group record is the one that can be clipped.
            above = _groupOf.TryGetValue(above, out int g) ? g : -1;
        }
        else if (kind != PsdLayerKind.Layer)
        {
            // The group is its parent's top child: the record above is the parent's own, whose clipping is the parent's, not this group's.
            return false;
        }

        return above >= 0 && _file.Records[above].Info.Kind != PsdLayerKind.GroupEnd && _infoOf(above).IsClipped;
    }

    private void Close(PsdFrame frame, PsdMask? mask)
    {
        Flush(frame);
        _frames.RemoveAt(_frames.Count - 1);
        PsdFrame parent = (PsdFrame)_frames[^1];
        bool toBasis = frame.Info is { IsClipped: true } && parent.Pending is not null;
        if (frame.Hidden)
        {
            // What is clipped to a hidden group is hidden with it.
            if (frame.Info is not null && !toBasis)
            {
                parent.Pending = new PsdPending(null, null, default, frame.Info, _file.Records[frame.GroupIndex], hidden: true);
            }

            return;
        }

        if (frame.Info is null)
        {
            // A group start with no group record: its contents go down as they are.
            BlendDown(frame.Canvas, frame.Content, Blend(PlainNormal, []), parent.Canvas);
            parent.Content = Union(parent.Content, frame.Content);
            Recycle(frame.Canvas, frame.Content);
            return;
        }

        PsdLayerRecord record = _file.Records[frame.GroupIndex];
        PsdLayer info = frame.Info;
        Rect all = new(0, 0, _width, _height);
        _groupMask = mask;
        if (frame.PassThrough)
        {
            MixPassThrough(frame, parent, info.Opacity * info.FillOpacity);
            return;
        }

        // An isolated group is a layer whose pixels are its contents flattened.
        PsdEffects? effects = EffectsOf(info, record);
        // A group nothing was drawn in shows nothing; its effects may still, drawn over the whole canvas.
        if (effects is null && frame.Content.Width <= 0)
        {
            Recycle(frame.Canvas, default);
            if (!toBasis)
            {
                parent.Pending = new PsdPending(null, null, default, info, record, hidden: true);
            }

            return;
        }

        float[] buffer = frame.Canvas;
        float[] clip = CutGroup(frame, effects is { InteriorAsGroup: true } ? 1 : info.FillOpacity);
        Rect area = effects is null ? frame.Content : all;
        if (info.IsClipped && parent.Pending is PsdPending { Hidden: false } basis)
        {
            if (effects is not null)
            {
                DrawEffects(new EffectPending(buffer, clip, all, info, record, effects, null), basis.Buffer!, basis.Clip);
            }
            else
            {
                BlendDown(buffer, Intersect(area, basis.Area), Blend(info, record.BlendRanges), basis.Buffer!, basis.Clip);
            }

            Recycle(buffer, area);
            RecyclePlane(clip, area);
            return;
        }

        parent.Pending = effects is null ? new PsdPending(buffer, clip, area, info, record, hidden: false) : new EffectPending(buffer, clip, area, info, record, effects, null);
    }

    private protected override Rect DrawnArea(Pending pending) =>
        pending is EffectPending effects ? EffectArea(effects.Effects, effects.Area) : pending.Area;

    private protected override void GroupMaskRow(Frame group, int y, Span<float> shape)
    {
        PsdFrame frame = (PsdFrame)group;
        MaskRow(_file.Records[frame.GroupIndex], _groupMask, y, 0, shape);
    }

    private protected override void Draw(Frame frame, Pending waiting)
    {
        PsdPending pending = (PsdPending)waiting;
        if (pending.Record.Knockout is 1 or 2)
        {
            if (pending is EffectPending)
            {
                Skip("Psd.EffectsSkipped", pending.Info.Name);
            }

            Knock((PsdFrame)frame, pending);
        }
        else if (pending is EffectPending effects)
        {
            DrawEffects(effects, frame.Canvas, null);
        }
        else
        {
            BlendDown(pending.Buffer!, pending.Area, Blend(pending.Info, pending.Record.BlendRanges), frame.Canvas);
        }

        if (pending is EffectPending { Hide: float[] hide })
        {
            Release(hide);
        }

        KeepBackground((PsdFrame)frame, pending);
    }

    /// <summary>Returns how a layer blends down.</summary>
    private static LayerBlend Blend(PsdLayer info, uint[] blendRanges) =>
        new(info.Name, info.BlendMode, info.Opacity, info.FillOpacity, info.BlendModeKey == "pass", HasRanges(blendRanges) ? blendRanges : null);

    private protected override void BlendIf(uint[] ranges, Span<float> s, ReadOnlySpan<float> d) => BlendIf(ranges, s, d, _file.ColorChannels);

    /// <summary>
    /// Blends a row with Photoshop's special-mode math for the modes whose fill opacity goes into the formula, ink math for
    /// CMYK, Lab's own for its non-separable modes, Photoshop's Soft Light, and core Egami's kernels for the rest.
    /// </summary>
    private protected override void BlendRow(BlendMode mode, Span<float> s, Span<float> d, float opacity, float fill, int x, int y)
    {
        if (IsSpecial(mode) && (fill < 1 || mode is BlendMode.HardMix or BlendMode.VividLight))
        {
            Special(mode, s, d, opacity, fill);
        }
        else if (_channels == 4)
        {
            InkRow(mode, s, d, opacity, x, y);
        }
        else if (_lab && IsLabNonSeparable(mode))
        {
            LabRow(mode, s, d, opacity);
        }
        else if (mode == BlendMode.SoftLight)
        {
            SoftLight(s, d, opacity);
        }
        else
        {
            base.BlendRow(mode, s, d, opacity, fill, x, y);
        }
    }

    /// <summary>
    /// Blends a row of premultiplied ink pixels (four inks, then alpha) onto another with core Egami's ink math, which the ink
    /// canvas shares: every mode on the inks' complements, the non-separable ones on Cyan, Magenta and Yellow with Black kept.
    /// </summary>
    private static void InkRow(BlendMode mode, ReadOnlySpan<float> s, Span<float> d, float opacity, int x, int y)
    {
        int n = d.Length / 5;
        float[] rented = ArrayPool<float>.Shared.Rent(n * 15);
        try
        {
            Span<float> tints = rented.AsSpan(0, 4 * n), alpha = rented.AsSpan(4 * n, n), under = rented.AsSpan(5 * n, 5 * n), result = rented.AsSpan(10 * n, 5 * n);
            for (int i = 0; i < n; i++)
            {
                float a = s[(5 * i) + 4];
                alpha[i] = a;
                for (int p = 0; p < 5; p++)
                {
                    if (p < 4)
                    {
                        tints[(4 * i) + p] = a > 0 ? Math.Clamp(s[(5 * i) + p] / a, 0, 1) : 0;
                    }

                    under[(p * n) + i] = d[(5 * i) + p];
                }
            }

            InkBlend.Mix(InkLayout, n, tints, 4, alpha, default, opacity, mode, default, under, result, x, y);
            for (int i = 0; i < n; i++)
            {
                for (int p = 0; p < 5; p++)
                {
                    d[(5 * i) + p] = result[(p * n) + i];
                }
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(rented);
        }
    }

    private static readonly InkBlend.InkLayout InkLayout = new(4, 4, [0, 1, 2], 3);

    /// <summary>Returns the mode a layer blends with: its <see cref="PsdLayer.BlendMode"/>, or Normal with a warning when Egami has none for its key.</summary>
    private BlendMode ModeOf(PsdLayer info) => ModeOf(Blend(info, []));

    private protected override BlendMode ModeOf(in LayerBlend layer)
    {
        if (layer.Mode is BlendMode mode)
        {
            return mode;
        }

        if (!layer.IsPassThrough)
        {
            Skip("Psd.BlendModeUnknown", layer.Name);
        }

        return BlendMode.SourceOver;
    }

    /// <summary>
    /// Photoshop's Soft Light, which differs from the W3C one (and <see cref="BlendMode.SoftLight"/>) where the source is light:
    /// <c>Cb + (2Cs − 1)(√Cb − Cb)</c> there, without the W3C curve for dark backdrops; then source-over.
    /// </summary>
    private static void SoftLight(Span<float> s, Span<float> d, float opacity)
    {
        for (int i = 0; i < d.Length; i += 4)
        {
            float sa = s[i + 3] * opacity, da = d[i + 3];
            if (sa <= 0)
            {
                continue;
            }

            float both = sa * da;
            for (int c = 0; c < 3; c++)
            {
                float cs = s[i + c] * opacity / sa, cb = da > 0 ? d[i + c] / da : 0;
                float b = cs <= 0.5f ? cb - ((1 - (2 * cs)) * cb * (1 - cb)) : cb + (((2 * cs) - 1) * (MathF.Sqrt(Math.Max(cb, 0)) - cb));
                d[i + c] = (s[i + c] * opacity * (1 - da)) + (d[i + c] * (1 - sa)) + (both * b);
            }

            d[i + 3] = sa + da - both;
        }
    }

    /// <summary>Returns whether a mode is one of the eight whose fill opacity Photoshop applies inside the blend formula.</summary>
    private static bool IsSpecial(BlendMode mode) => mode is BlendMode.ColorBurn or BlendMode.LinearBurn or BlendMode.ColorDodge or BlendMode.Add
        or BlendMode.VividLight or BlendMode.LinearLight or BlendMode.HardMix or BlendMode.Difference;

    /// <summary>
    /// Blends a row of premultiplied pixels in one of Photoshop's eight special modes (see <see cref="IsSpecial"/>), as Photoshop
    /// does: the fill opacity goes into the formula, which sees the source color pulled toward the mode's neutral color by it
    /// (<see cref="SpecialBlend"/>), and where there is a backdrop the result covers it with the layer's coverage and opacity
    /// alone; where there is none the source is drawn with its fill, as in every mode. Ink pixels blend their complements.
    /// </summary>
    private void Special(BlendMode mode, Span<float> s, Span<float> d, float opacity, float fill)
    {
        bool ink = _channels == 4;
        for (int i = 0; i < d.Length; i += _stride)
        {
            float sa = s[i + _channels], da = d[i + _channels];
            if (sa <= 0 || fill <= 0)
            {
                continue;
            }

            // The layer's coverage without the fill, and that coverage times the opacity, over the backdrop.
            float cover = Math.Min(sa / fill, 1) * opacity;
            float drawn = sa * opacity;
            for (int c = 0; c < _channels; c++)
            {
                float cs = Math.Clamp(s[i + c] / sa, 0, 1), cb = da > 0 ? Math.Clamp(d[i + c] / da, 0, 1) : 0;
                if (ink)
                {
                    (cs, cb) = (1 - cs, 1 - cb);
                }

                float b = SpecialBlend(mode, cb, cs, fill);
                if (ink)
                {
                    (cs, cb, b) = (1 - cs, 1 - cb, 1 - b);
                }

                d[i + c] = (drawn * (1 - da) * cs) + (da * ((cover * b) + ((1 - cover) * cb)));
            }

            d[i + _channels] = drawn + da - (drawn * da);
        }
    }

    /// <summary>
    /// Photoshop's blend function for the special modes with fill opacity <paramref name="fill"/>: the source pulled toward the
    /// mode's neutral color (black for the dodges and Difference, white for the burns, middle gray for the lights), and Hard
    /// Mix's threshold widened to a ramp. At pure source values Vivid Light takes the source's side (0 stays 0 and 1 stays 1
    /// whatever the backdrop), and Hard Mix with a white source over black stays black.
    /// </summary>
    internal static float SpecialBlend(BlendMode mode, float cb, float cs, float fill)
    {
        switch (mode)
        {
            case BlendMode.ColorBurn:
                cs = 1 - (fill * (1 - cs));
                return cb >= 1 ? 1 : cs <= 0 ? 0 : 1 - Math.Min(1, (1 - cb) / cs);
            case BlendMode.LinearBurn:
                return Math.Max(0, cb - (fill * (1 - cs)));
            case BlendMode.ColorDodge:
                cs *= fill;
                return cb <= 0 ? 0 : cs >= 1 ? 1 : Math.Min(1, cb / (1 - cs));
            case BlendMode.Add:
                return Math.Min(1, cb + (fill * cs));
            case BlendMode.Difference:
                return Math.Abs(cb - (fill * cs));
            case BlendMode.LinearLight:
                return Math.Clamp(cb + (fill * ((2 * cs) - 1)), 0, 1);
            case BlendMode.VividLight:
                cs = 0.5f + (fill * (cs - 0.5f));
                if (cs <= 0.5f)
                {
                    float burn = 2 * cs;
                    return burn <= 0 ? 0 : Math.Max(0, 1 - ((1 - cb) / burn));
                }

                float dodge = (2 * cs) - 1;
                return dodge >= 1 ? 1 : Math.Min(1, cb / (1 - dodge));
            default:
                if (fill < 1)
                {
                    // Hard Mix: a ramp from the backdrop (no fill) to the threshold of Cb + Cs at 1 (full fill).
                    return Math.Clamp((cb - (fill * (1 - cs))) / (1 - fill), 0, 1);
                }

                return cs >= 1 ? (cb > 0 ? 1 : 0) : cb + cs >= BlendReference.HardMixThreshold ? 1 : 0;
        }
    }

    private static readonly PsdLayer PlainNormal = new("", default, 1, "norm", BlendMode.SourceOver, true, false, PsdLayerKind.Layer, 0);

    /// <summary>One open group, with the group record ending it.</summary>
    private sealed class PsdFrame(float[] canvas, int groupIndex, PsdLayer? info, bool hidden, bool passThrough) : Frame(canvas, hidden, passThrough)
    {
        public int GroupIndex { get; } = groupIndex;

        public PsdLayer? Info { get; } = info;
    }

    /// <summary>A PSD layer waiting to blend down, with its record.</summary>
    private class PsdPending(float[]? buffer, float[]? clip, Rect area, PsdLayer info, PsdLayerRecord record, bool hidden) : Pending(buffer, clip, area, hidden)
    {
        public PsdLayer Info { get; } = info;

        public PsdLayerRecord Record { get; } = record;
    }
}
