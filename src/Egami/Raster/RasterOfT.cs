using System.Runtime.InteropServices;

using Egami.Formats;
using Egami.Metadata;
using Egami.Operations;
using Egami.Operations.Animation;
using Egami.Pixels;

namespace Egami;

/// <summary>An image whose pixels are of type <typeparamref name="TPixel"/>. Pixel access is by row span.</summary>
/// <typeparam name="TPixel">The pixel type.</typeparam>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/GettingStarted.cs" region="pixel-types"/>
/// </example>
public sealed class Raster<TPixel> : Raster
    where TPixel : unmanaged, IPixelType<TPixel>
{
    private readonly List<Frame<TPixel>> _frames;
    private bool _disposed;

    internal Raster(PixelPlane<TPixel> plane, RasterMetadata metadata, EgamiContext context)
        : this([new Frame<TPixel>(plane, new FrameMetadata())], metadata, context)
    {
    }

    internal Raster(List<Frame<TPixel>> frames, RasterMetadata metadata, EgamiContext context)
        : base(frames[0].Plane.Width, frames[0].Plane.Height, metadata, context)
    {
        _frames = frames;
        Frames = new FrameList<TPixel>(frames, this);
    }

    /// <inheritdoc/>
    public override PixelLayoutInfo Layout => TPixel.Layout;

    /// <inheritdoc/>
    public override int FrameCount => _frames.Count;

    /// <summary>Gets the frames. <c>Frames[0]</c> always exists.</summary>
    public FrameList<TPixel> Frames { get; }

    /// <summary>Returns one row of the first frame. Do not use the span after the raster is disposed or resized, and keep the raster alive while you use it (see <see cref="PixelPlane{TPixel}"/>).</summary>
    /// <param name="y">The row index, 0 to <see cref="Raster.Height"/> - 1.</param>
    /// <returns>The row, exactly <see cref="Raster.Width"/> pixels long.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="y"/> is outside the raster.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public Span<TPixel> Row(int y)
    {
        ThrowIfDisposed();
        return _frames[0].Plane.Row(y);
    }

    /// <summary>Gets all pixels of the first frame as one span, if they are contiguous in memory.</summary>
    /// <param name="pixels">All pixels, row by row, or an empty span.</param>
    /// <returns><see langword="true"/> if the pixels are contiguous.</returns>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public bool TryGetContiguous(out Span<TPixel> pixels)
    {
        ThrowIfDisposed();
        return _frames[0].Plane.TryGetContiguous(out pixels);
    }

    /// <summary>
    /// Calls <paramref name="action"/> once for every row of the first frame. Large rasters are processed in bands of rows on several
    /// threads, up to the context's <see cref="EgamiContext.MaxParallelism"/>, so <paramref name="action"/> may run concurrently for
    /// different rows.
    /// </summary>
    /// <param name="action">The work to do on each row.</param>
    /// <param name="cancellationToken">Cancels between bands of rows.</param>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public void ForEachRow(RowAction<TPixel> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        ThrowIfDisposed();
        PixelPlane<TPixel> plane = _frames[0].Plane;
        RowRunner.Run(Height, (long)Width * System.Runtime.CompilerServices.Unsafe.SizeOf<TPixel>(), Context.MaxParallelism, (start, end) =>
        {
            for (int y = start; y < end; y++)
            {
                action(plane.Row(y), y);
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Runs a chain of operations on every frame, changing this raster in place. Steps that keep the size work on the existing
    /// pixels; steps that change it get new pixel memory, and the old memory is returned at once.
    /// </summary>
    /// <param name="build">Records the chain, for example <c>ops =&gt; ops.Add(operation)</c>.</param>
    /// <param name="cancellationToken">Cancels between steps and between bands of rows.</param>
    /// <remarks>
    /// Arguments are checked while the chain is recorded, before any pixel changes. If a step fails or the chain is cancelled
    /// part way, the raster may be left partly changed. Spans from <see cref="Row"/> taken before a size change become invalid.
    /// </remarks>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="LimitExceededException">A new plane would break <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public new void Apply(Action<RasterOps> build, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        using TraceSpan span = Tracer.StartChain(Tracer.Apply);
        try
        {
            ApplyChain(build, span, cancellationToken);
        }
        catch (Exception e) when (span.Fail(e))
        {
            throw;
        }
    }

    private void ApplyChain(Action<RasterOps> build, TraceSpan span, CancellationToken cancellationToken)
    {
        Size input = new(Width, Height);
        using OperationPipeline.Plan plan = OperationPipeline.Build(build, input, Metadata, Context.Reports(DiagnosticLevel.Info), changing: this);
        if (plan.Notes is string notes)
        {
            DiagnosticReporter? diagnostics = null;
            Context.Emit(ref diagnostics, DiagnosticLevel.Info, "Operation.ChainPlanned", $"{notes}");
        }

        string[]? names = span.Names(plan.Steps);
        if (plan.Steps.Count == 0)
        {
            span.Chain(names, null, input, input, _frames.Count, typeof(TPixel).Name);
            return;
        }

        long[]? ticks = span.StepTimes(plan.Steps.Count);
        using OperationPipeline.StepTiming timing = OperationPipeline.TimeSteps(plan, ticks);

        BudgetedMemorySource memory = new(Context.Memory, Context.Limits.MaxTotalBytes);
        try
        {
            RunInPlace(plan, memory, cancellationToken);
        }
        catch
        {
            // A step failed or was canceled after the frames took a new size: the raster takes it too, so rows stay as long as Width says.
            PixelPlane<TPixel> first = _frames[0].Plane;
            if (first.Width != Width || first.Height != Height)
            {
                Width = first.Width;
                Height = first.Height;
                ClearStoredLayout(_frames);
            }

            throw;
        }

        plan.UpdateMetadata(Metadata, new Size(Width, Height), Context, Colors.ColorTransform.ModelOf<TPixel>());
        if (plan.ChangesGeometry(new Size(Width, Height)))
        {
            ClearStoredLayout(_frames);
        }

        Size size = plan.FinalSize(new Size(Width, Height));
        Width = size.Width;
        Height = size.Height;
        span.Chain(names, ticks, input, size, _frames.Count, typeof(TPixel).Name);
    }

    // Cuts or pads each frame to the last one's size. One plane at a time, from the context's memory rather than the chain's
    // budget, which the failure may have used up: the raster held these frames at this size before the chain.
    private void Refit(List<FrameSlot<TPixel>> slots)
    {
        Size size = new(slots[^1].Plane.Width, slots[^1].Plane.Height);
        for (int i = slots.Count - 2; i >= 0; i--)
        {
            PixelPlane<TPixel> plane = slots[i].Plane;
            if (plane.Width == size.Width && plane.Height == size.Height)
            {
                continue;
            }

            PixelPlane<TPixel> fitted;
            try
            {
                fitted = PixelPlane.Allocate<TPixel>(size.Width, size.Height, Context.Memory, ClearMode.Zero);
            }
            catch (Exception e) when (e is OutOfMemoryException or LimitExceededException)
            {
                // Without room for it the frame goes, and the raster stays one size.
                plane.Dispose();
                slots.RemoveAt(i);
                continue;
            }

            int width = Math.Min(plane.Width, size.Width);
            for (int y = Math.Min(plane.Height, size.Height) - 1; y >= 0; y--)
            {
                plane.Row(y)[..width].CopyTo(fitted.Row(y));
            }

            plane.Dispose();
            slots[i].Plane = fitted;
        }
    }

    // Runs a planned chain on the frames. Every frame takes a new size or none does.
    private void RunInPlace(OperationPipeline.Plan plan, BudgetedMemorySource memory, CancellationToken cancellationToken)
    {
        // These runs free a frame's plane as soon as a new one stands for it, before the raster takes the new one. A step that
        // reads this raster goes on finding its planes, so they are freed after the chain.
        PixelPlane<TPixel>[]? held = plan.ReadsChanging && (plan.HasFrameSteps || plan.HasMeasuredSteps) ? [.. _frames.Select(frame => frame.Plane)] : null;
        if (held is null)
        {
            RunPlan(plan, memory, cancellationToken);
            return;
        }

        foreach (PixelPlane<TPixel> plane in held)
        {
            plane.Held = true;
        }

        try
        {
            RunPlan(plan, memory, cancellationToken);
        }
        finally
        {
            foreach (PixelPlane<TPixel> plane in held)
            {
                plane.Held = false;
                if (!HasPlane(plane))
                {
                    plane.Dispose();
                }
            }
        }
    }

    private void RunPlan(OperationPipeline.Plan plan, BudgetedMemorySource memory, CancellationToken cancellationToken)
    {
        if (plan.HasFrameSteps)
        {
            List<FrameSlot<TPixel>> slots = [.. _frames.Select(frame => new FrameSlot<TPixel>(frame.Plane, frame.Metadata, owned: true))];
            try
            {
                OperationPipeline.RunTimeline(plan, ref slots, Metadata, Context, memory, cancellationToken);
            }
            finally
            {
                // The raster takes the frames the chain reached, also when a step failed: the planes it left behind are disposed.
                // A step that failed part way through the frames leaves them two sizes; all take that of those it did not reach.
                Refit(slots);
                _frames.Clear();
                foreach (FrameSlot<TPixel> slot in slots)
                {
                    _frames.Add(new Frame<TPixel>(slot.Plane, slot.Metadata));
                }

                ClearStoredLayout(_frames);
            }
        }
        else if (plan.HasMeasuredSteps)
        {
            // Measured steps need every frame run up to them before the rest of the chain can be sized.
            PixelPlane<TPixel>[] planes = [.. _frames.Select(frame => frame.Plane)];
            bool[] owned = [.. planes.Select(_ => true)];

            // With more than one frame, the last plane of each frame's first size is kept until every frame has finished.
            PixelPlane<TPixel>?[]? before = planes.Length > 1 ? new PixelPlane<TPixel>?[planes.Length] : null;
            bool finished = false;
            try
            {
                OperationPipeline.RunFrames(plan, planes, owned, Context, memory, cancellationToken, before);
                finished = true;
            }
            finally
            {
                // Each frame takes the plane it reached, or goes back to its first size, so nothing leaks if a step fails part way.
                for (int i = 0; i < planes.Length; i++)
                {
                    if (before?[i] is PixelPlane<TPixel> kept)
                    {
                        if (finished)
                        {
                            kept.Dispose();
                        }
                        else
                        {
                            planes[i].Dispose();
                            planes[i] = kept;
                        }
                    }

                    _frames[i].Plane = planes[i];
                }
            }
        }
        else
        {
            // Planes of a new size wait here until every frame has one.
            PixelPlane<TPixel>?[] resized = new PixelPlane<TPixel>?[_frames.Count];

            // A step that reads this raster reads its first frame, which therefore takes its new plane only when every frame has run.
            PixelPlane<TPixel>? first = null;
            try
            {
                for (int i = 0; i < _frames.Count; i++)
                {
                    Frame<TPixel> frame = _frames[i];
                    PixelPlane<TPixel> result = OperationPipeline.RunFrame(plan, frame.Plane, inPlace: true, Context, memory, i, cancellationToken);
                    if (ReferenceEquals(result, frame.Plane))
                    {
                        continue;
                    }

                    if (result.Width == frame.Plane.Width && result.Height == frame.Plane.Height)
                    {
                        if (i == 0 && plan.ReadsChanging && _frames.Count > 1)
                        {
                            first = result;
                            continue;
                        }

                        PixelPlane<TPixel> old = frame.Plane;
                        frame.Plane = result;
                        old.Dispose();
                    }
                    else
                    {
                        resized[i] = result;
                    }
                }

                for (int i = 0; i < resized.Length; i++)
                {
                    if (resized[i] is PixelPlane<TPixel> result)
                    {
                        PixelPlane<TPixel> old = _frames[i].Plane;
                        _frames[i].Plane = result;
                        resized[i] = null;
                        old.Dispose();
                    }
                }
            }
            finally
            {
                if (first is not null)
                {
                    PixelPlane<TPixel> old = _frames[0].Plane;
                    _frames[0].Plane = first;
                    old.Dispose();
                }

                foreach (PixelPlane<TPixel>? left in resized)
                {
                    left?.Dispose();
                }
            }
        }
    }

    /// <summary>Gives the frames the planes in <paramref name="planes"/>, in order, without taking or disposing any.</summary>
    /// <returns>The planes the frames had.</returns>
    internal PixelPlane<TPixel>[] ExchangePlanes(IReadOnlyList<PixelPlane<TPixel>> planes)
    {
        PixelPlane<TPixel>[] had = [.. _frames.Select(frame => frame.Plane)];
        for (int i = 0; i < _frames.Count && i < planes.Count; i++)
        {
            _frames[i].Plane = planes[i];
        }

        return had;
    }

    /// <summary>
    /// Runs a chain of operations and returns the result as a new raster, leaving this one untouched. The first step reads this
    /// raster directly, so no full-size copy is made first.
    /// </summary>
    /// <param name="build">Records the chain, for example <c>ops =&gt; ops.Add(operation)</c>.</param>
    /// <param name="cancellationToken">Cancels between steps and between bands of rows.</param>
    /// <returns>The new raster, with a copy of this raster's metadata. The caller must dispose it.</returns>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    /// <exception cref="LimitExceededException">A new plane would break <see cref="SafetyLimits.MaxTotalBytes"/>.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public new Raster<TPixel> Derive(Action<RasterOps> build, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        using TraceSpan span = Tracer.StartChain(Tracer.Derive);
        try
        {
            return DeriveChain(build, span, cancellationToken);
        }
        catch (Exception e) when (span.Fail(e))
        {
            throw;
        }
    }

    private Raster<TPixel> DeriveChain(Action<RasterOps> build, TraceSpan span, CancellationToken cancellationToken)
    {
        Size input = new(Width, Height);
        using OperationPipeline.Plan plan = OperationPipeline.Build(build, input, Metadata, Context.Reports(DiagnosticLevel.Info));
        if (plan.Notes is string notes)
        {
            DiagnosticReporter? diagnostics = null;
            Context.Emit(ref diagnostics, DiagnosticLevel.Info, "Operation.ChainPlanned", $"{notes}");
        }

        string[]? names = span.Names(plan.Steps);
        if (plan.Steps.Count == 0)
        {
            span.Chain(names, null, input, input, _frames.Count, typeof(TPixel).Name);
            return Copy();
        }

        long[]? ticks = span.StepTimes(plan.Steps.Count);
        using OperationPipeline.StepTiming timing = OperationPipeline.TimeSteps(plan, ticks);

        BudgetedMemorySource memory = new(Context.Memory, Context.Limits.MaxTotalBytes);
        List<Frame<TPixel>> frames = new(_frames.Count);
        RasterMetadata derived = Metadata.Copy();
        if (plan.HasFrameSteps)
        {
            List<FrameSlot<TPixel>> slots = [.. _frames.Select(frame => new FrameSlot<TPixel>(frame.Plane, frame.Metadata.Copy(), owned: false))];
            try
            {
                OperationPipeline.RunTimeline(plan, ref slots, derived, Context, memory, cancellationToken);
                foreach (FrameSlot<TPixel> slot in slots)
                {
                    // A frame the chain left as it was still gets its own pixels.
                    if (!slot.Owned)
                    {
                        PixelPlane<TPixel> copy = PixelPlane.Allocate<TPixel>(slot.Plane.Width, slot.Plane.Height, memory);
                        for (int y = 0; y < copy.Height; y++)
                        {
                            slot.Plane.Row(y).CopyTo(copy.Row(y));
                        }

                        slot.Plane = copy;
                        slot.Owned = true;
                    }

                    frames.Add(new Frame<TPixel>(slot.Plane, slot.Metadata));
                }
            }
            catch
            {
                foreach (FrameSlot<TPixel> slot in slots)
                {
                    if (slot.Owned)
                    {
                        slot.Plane.Dispose();
                    }
                }

                throw;
            }

            ClearStoredLayout(frames);
        }
        else if (plan.HasMeasuredSteps)
        {
            PixelPlane<TPixel>[] planes = [.. _frames.Select(frame => frame.Plane)];
            bool[] owned = new bool[planes.Length];
            try
            {
                OperationPipeline.RunFrames(plan, planes, owned, Context, memory, cancellationToken);
                for (int i = 0; i < planes.Length; i++)
                {
                    // A chain that left a frame untouched (a Trim with nothing to trim) still returns new pixels.
                    if (!owned[i])
                    {
                        PixelPlane<TPixel> copy = PixelPlane.Allocate<TPixel>(planes[i].Width, planes[i].Height, memory);
                        for (int y = 0; y < copy.Height; y++)
                        {
                            planes[i].Row(y).CopyTo(copy.Row(y));
                        }

                        planes[i] = copy;
                        owned[i] = true;
                    }

                    frames.Add(new Frame<TPixel>(planes[i], _frames[i].Metadata.Copy()));
                }
            }
            catch
            {
                for (int i = 0; i < planes.Length; i++)
                {
                    if (owned[i])
                    {
                        planes[i].Dispose();
                    }
                }

                throw;
            }
        }
        else
        {
            try
            {
                for (int i = 0; i < _frames.Count; i++)
                {
                    PixelPlane<TPixel> result = OperationPipeline.RunFrame(plan, _frames[i].Plane, inPlace: false, Context, memory, i, cancellationToken);
                    frames.Add(new Frame<TPixel>(result, _frames[i].Metadata.Copy()));
                }
            }
            catch
            {
                foreach (Frame<TPixel> frame in frames)
                {
                    frame.Plane.Dispose();
                }

                throw;
            }
        }

        RasterMetadata metadata = derived;
        plan.UpdateMetadata(metadata, new Size(Width, Height), Context, Colors.ColorTransform.ModelOf<TPixel>());
        if (plan.ChangesGeometry(new Size(Width, Height)))
        {
            ClearStoredLayout(frames);
        }

        Raster<TPixel> made = new(frames, metadata, Context);
        span.Chain(names, ticks, input, new Size(made.Width, made.Height), frames.Count, typeof(TPixel).Name);
        return made;
    }

    private protected override void ApplyCore(Action<RasterOps> build, CancellationToken cancellationToken)
    {
        Apply(build, cancellationToken);
    }

    private protected override Raster DeriveCore(Action<RasterOps> build, CancellationToken cancellationToken)
    {
        return Derive(build, cancellationToken);
    }

    /// <summary>Reads one pixel of the first frame. This is slow; use <see cref="Row"/> for bulk access.</summary>
    /// <param name="x">The column.</param>
    /// <param name="y">The row.</param>
    /// <returns>The pixel.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The position is outside the raster.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public TPixel GetPixel(int x, int y)
    {
        CheckColumn(x);
        return Row(y)[x];
    }

    /// <summary>Writes one pixel of the first frame. This is slow; use <see cref="Row"/> for bulk access.</summary>
    /// <param name="x">The column.</param>
    /// <param name="y">The row.</param>
    /// <param name="value">The pixel.</param>
    /// <exception cref="ArgumentOutOfRangeException">The position is outside the raster.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public void SetPixel(int x, int y, TPixel value)
    {
        CheckColumn(x);
        Row(y)[x] = value;
    }

    /// <summary>Copies the first frame's pixels, row by row with no gaps, to <paramref name="destination"/>.</summary>
    /// <param name="destination">Where to copy. It must hold at least <see cref="Raster.Width"/> × <see cref="Raster.Height"/> pixels.</param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too short.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public void CopyPixelsTo(Span<TPixel> destination)
    {
        ThrowIfDisposed();
        CheckLength(destination.Length, nameof(destination));
        for (int y = 0; y < Height; y++)
        {
            Row(y).CopyTo(destination.Slice(y * Width, Width));
        }
    }

    /// <summary>Copies the first frame's pixels as raw bytes, row by row with no gaps, to <paramref name="destination"/>.</summary>
    /// <param name="destination">Where to copy. It must hold at least <see cref="Raster.Width"/> × <see cref="Raster.Height"/> × the pixel size bytes.</param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too short.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public void CopyPixelsTo(Span<byte> destination)
    {
        CopyPixelsTo(MemoryMarshal.Cast<byte, TPixel>(destination));
    }

    /// <summary>Overwrites the first frame's pixels from <paramref name="source"/>, which holds them row by row with no gaps.</summary>
    /// <param name="source">The pixels. It must hold at least <see cref="Raster.Width"/> × <see cref="Raster.Height"/> pixels.</param>
    /// <exception cref="ArgumentException"><paramref name="source"/> is too short.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public void CopyPixelsFrom(ReadOnlySpan<TPixel> source)
    {
        ThrowIfDisposed();
        CheckLength(source.Length, nameof(source));
        for (int y = 0; y < Height; y++)
        {
            source.Slice(y * Width, Width).CopyTo(Row(y));
        }
    }

    /// <summary>Overwrites the first frame's pixels from raw bytes laid out row by row with no gaps.</summary>
    /// <param name="source">The bytes. It must hold at least <see cref="Raster.Width"/> × <see cref="Raster.Height"/> × the pixel size bytes.</param>
    /// <exception cref="ArgumentException"><paramref name="source"/> is too short.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public void CopyPixelsFrom(ReadOnlySpan<byte> source)
    {
        CopyPixelsFrom(MemoryMarshal.Cast<byte, TPixel>(source));
    }

    /// <summary>Returns a new one-frame raster with a copy of frame <paramref name="index"/> and of the raster's metadata.</summary>
    /// <param name="index">The frame to copy.</param>
    /// <returns>The new raster. The caller must dispose it.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is not a frame.</exception>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public Raster<TPixel> CopyFrame(int index)
    {
        ThrowIfDisposed();
        if ((uint)index >= (uint)_frames.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, $"The raster has {_frames.Count} frames.");
        }

        Frame<TPixel> source = _frames[index];
        PixelPlane<TPixel> plane = PixelPlane.Allocate<TPixel>(Width, Height, Context.Memory);
        for (int y = 0; y < Height; y++)
        {
            source.Plane.Row(y).CopyTo(plane.Row(y));
        }

        return new Raster<TPixel>([new Frame<TPixel>(plane, source.Metadata.Copy())], Metadata.Copy(), Context);
    }

    /// <summary>Returns a deep copy of the raster: every frame and all metadata.</summary>
    /// <returns>The new raster. The caller must dispose it.</returns>
    /// <exception cref="ObjectDisposedException">The raster has been disposed.</exception>
    public Raster<TPixel> Copy()
    {
        return As<TPixel>();
    }

    internal override void ReadRow<TTo>(int y, int x, Span<TTo> destination)
    {
        ThrowIfDisposed();
        PixelConvert.Convert<TPixel, TTo>(_frames[0].Plane.Row(y).Slice(x, destination.Length), destination);
    }

    internal override void ReadFrameRow<TTo>(int frame, int y, int x, Span<TTo> destination)
    {
        ThrowIfDisposed();
        PixelConvert.Convert<TPixel, TTo>(_frames[frame].Plane.Row(y).Slice(x, destination.Length), destination);
    }

    internal override FrameMetadata FrameMetadataAt(int frame)
    {
        return _frames[frame].Metadata;
    }

    internal override TResult Accept<TResult>(IRasterVisitor<TResult> visitor)
    {
        return visitor.Visit(this);
    }

    internal override bool HasPlane(object plane)
    {
        // A view of part of a frame counts as that frame.
        object root = plane is PixelPlane<TPixel> view ? view.Root : plane;
        foreach (Frame<TPixel> frame in _frames)
        {
            if (ReferenceEquals(frame.Plane, root))
            {
                return true;
            }
        }

        return false;
    }

    private protected override Raster<TTo> ConvertColorTo<TTo>(Colors.ColorProfile target, Colors.ColorTransformOptions options)
    {
        ThrowIfDisposed();
        Colors.ColorProfile from = Operations.Color.ConvertColorOperation.ForPixels(Metadata.GetColorProfile(), Colors.ColorTransform.ModelOf<TPixel>() ?? Colors.ColorModel.Rgb);
        Colors.ColorProfile to = Operations.Color.ConvertColorOperation.ForPixels(target, Colors.ColorTransform.ModelOf<TTo>() ?? Colors.ColorModel.Rgb);
        Colors.ColorTransform transform = Colors.ColorTransform.CreateFor(from, to, options, Metadata.Hdr, Context);
        List<Frame<TTo>> frames = new(_frames.Count);
        try
        {
            foreach (Frame<TPixel> frame in _frames)
            {
                PixelPlane<TTo> plane = PixelPlane.Allocate<TTo>(Width, Height, Context.Memory);
                frames.Add(new Frame<TTo>(plane, frame.Metadata.Copy()));
                Operations.RowRunner.Run(Height, (long)Width * System.Runtime.CompilerServices.Unsafe.SizeOf<TTo>(), Context.MaxParallelism, (start, end) =>
                {
                    for (int y = start; y < end; y++)
                    {
                        transform.Apply<TPixel, TTo>(frame.Plane.Row(y), plane.Row(y));
                    }
                }, CancellationToken.None);
            }
        }
        catch
        {
            foreach (Frame<TTo> frame in frames)
            {
                frame.Plane.Dispose();
            }

            throw;
        }

        RasterMetadata metadata = Metadata.Copy();
        metadata.FormatDetails?.PixelsChanged();
        if (metadata.GainMap is not null && !from.IsEquivalentTo(to))
        {
            // The map was made for the colours the pixels had.
            metadata.GainMap = null;
            DiagnosticReporter? diagnostics = null;
            Context.Emit(ref diagnostics, DiagnosticLevel.Warning, "Operation.GainMapDropped", $"The pixels were converted to another colour space, which the gain map cannot follow; the gain map was dropped, so the image saves as SDR only.");
            diagnostics?.Complete();
        }

        Operations.Color.ConvertColorOperation.Record(metadata, target, options, Colors.ColorTransform.ModelOf<TTo>());
        return new Raster<TTo>(frames, metadata, Context);
    }

    private protected override Raster<TTo> ConvertTo<TTo>()
    {
        ThrowIfDisposed();
        List<Frame<TTo>> frames = new(_frames.Count);
        try
        {
            foreach (Frame<TPixel> frame in _frames)
            {
                PixelPlane<TTo> plane = PixelPlane.Allocate<TTo>(Width, Height, Context.Memory);
                frames.Add(new Frame<TTo>(plane, frame.Metadata.Copy()));
                for (int y = 0; y < Height; y++)
                {
                    PixelConvert.Convert<TPixel, TTo>(frame.Plane.Row(y), plane.Row(y));
                }
            }
        }
        catch
        {
            foreach (Frame<TTo> frame in frames)
            {
                frame.Plane.Dispose();
            }

            throw;
        }

        RasterMetadata metadata = Metadata.Copy();
        Colors.ColorModel model = Colors.ColorTransform.ModelOf<TTo>() ?? Colors.ColorModel.Rgb;
        if (model is Colors.ColorModel.Gray or Colors.ColorModel.Rgb && !metadata.IccProfile.IsEmpty)
        {
            // Set only when it changes: setting a profile reads its gain curve again, over what the metadata holds now.
            ReadOnlyMemory<byte> icc = metadata.ProfileForm(metadata.IccProfile, model == Colors.ColorModel.Gray);
            if (!icc.Equals(metadata.IccProfile))
            {
                metadata.IccProfile = icc;
            }
        }

        return new Raster<TTo>(frames, metadata, Context);
    }

    private protected override void WriteWith(Formats.IFormatWriter writer, Stream output, Formats.WriterOptions options)
    {
        ThrowIfDisposed();
        if (writer is Formats.IRowFormatWriter rows)
        {
            Streaming.RowEncoding.Save(rows, this, output, options);
            return;
        }

        writer.Write(this, output, options);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (Frame<TPixel> frame in _frames)
        {
            frame.Plane.Dispose();
        }
    }

    internal void CheckNotDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    /// <summary>Forgets where each frame was stored in its file and its format details, which a size or layout change makes wrong.</summary>
    private static void ClearStoredLayout(List<Frame<TPixel>> frames)
    {
        foreach (Frame<TPixel> frame in frames)
        {
            frame.Metadata.Bounds = null;
            frame.Metadata.FormatDetails = null;
        }
    }

    internal override void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void CheckColumn(int x)
    {
        if ((uint)x >= (uint)Width)
        {
            throw new ArgumentOutOfRangeException(nameof(x), x, $"The column must be between 0 and {Width - 1}.");
        }
    }

    private void CheckLength(int length, string paramName)
    {
        long needed = (long)Width * Height;
        if (length < needed)
        {
            throw new ArgumentException($"Holds {length} pixels but the raster has {needed}.", paramName);
        }
    }
}
