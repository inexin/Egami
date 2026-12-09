using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;

using Egami.Colors;
using Egami.FrameThreads;
using Egami.Pixels;

namespace Egami.Video.Codecs.Ffv1;

/// <summary>
/// The FFV1 codec adapter: V1's send and receive loop over <see cref="Ffv1Decoder"/>. FFV1 frames stand alone or follow the
/// previous keyframe's states. Without frame threads a frame is ready right after its packet is sent. With them (a version 3
/// stream where <see cref="EgamiContext.MaxParallelism"/> is above the slices a frame has, unless
/// <see cref="VideoDecoderOptions.LowDelay"/> or a <see cref="VideoDecoderOptions.MaxFramesInFlight"/> of 1) each keyframe decodes
/// on a frame worker with a decoder of its own, as its slice states start afresh, and comes out a few packets later; what is
/// done with it (damaged slices reported, skipped or concealed, the last good frame kept) happens on the caller's thread in
/// stream order, as without frame threads. A non-keyframe waits for the frames before it and decodes in <see cref="Send"/>, from
/// the states of the frame before it.
/// </summary>
internal sealed class Ffv1VideoDecoder : IVideoDecoder
{
    /// <summary>The color of YCbCr frames whose container says nothing: BT.601 matrix, limited range, unspecified primaries and transfer.</summary>
    private static readonly ColorCodePoints DefaultColor = new(2, 2, 6, false);

    private readonly Ffv1Decoder _decoder;
    private readonly EgamiContext _egami;
    private readonly DecodeErrorMode _errors;
    private readonly ColorCodePoints? _trackColor;
    private readonly YuvColor _yuvColor;
    private readonly Queue<YuvVideoFrame> _ready = new();
    private readonly List<Ffv1SliceError> _sliceErrors = [];
    private readonly bool _configCrcOk;
    private readonly int _width;
    private readonly int _height;
    private readonly ReadOnlyMemory<byte> _config;
    private readonly FrameWorkers? _workers;
    private readonly EgamiContext _laneContext;
    private readonly int _maxInFlight;
    private readonly Queue<FrameJob> _flight = new();
    private readonly Stack<Ffv1Decoder> _freeLanes = new();
    private readonly List<Ffv1Decoder> _lanes = []; // the frame workers' decoders besides _decoder
    private Ffv1Decoder _last;
    private DiagnosticReporter? _diagnostics;
    private YuvRaster? _lastGood;
    private bool _waitingForKeyframe;
    private bool _configReported;
    private int _packet = -1;
    private bool _disposed;

    public Ffv1VideoDecoder(VideoTrackInfo track, VideoDecoderOptions options, MediaContext context)
    {
        _egami = context.Egami;
        _errors = options.Errors;
        _trackColor = track.Color;
        _yuvColor = track.Color is { } c && c.TryGetYuvColor(track.ChromaSiting ?? ChromaSiting.Left, out YuvColor yuv)
            ? yuv
            : new YuvColor(YuvMatrix.Bt601, YuvRange.Limited, track.ChromaSiting ?? ChromaSiting.Left);
        _config = Ffv1Codec.ConfigurationRecord(track);
        _decoder = new Ffv1Decoder(track.Width, track.Height, _config.Span, out _configCrcOk);
        (_width, _height, _last, _laneContext) = (track.Width, track.Height, _decoder, _egami);

        // Frame threads where a version 3 stream's slices leave threads idle: as many frames at once as fill the threads with the
        // slices of each, up to 16 and about 200 MB of frames; each frame's slices share the threads that are left.
        int threads = Math.Max(1, _egami.MaxParallelism);
        if (_decoder.Parameters is { } p && !options.LowDelay && options.MaxFramesInFlight != 1 && threads > 1)
        {
            int slices = Math.Max(1, p.HorizontalSlices * p.VerticalSlices);
            long frameBytes = Math.Max(1L, (long)_width * _height * (1 + (p.ChromaPlanes ? 2 : 0) + (p.ExtraPlane ? 1 : 0)) * (p.BitsPerRawSample > 8 ? 2 : 1));
            int frames = (int)Math.Min(Math.Min(16, options.MaxFramesInFlight ?? 16), Math.Max(1, 200_000_000 / frameBytes));
            int workers = Math.Min(frames, (threads + slices - 1) / slices);
            if (slices < threads && workers > 1)
            {
                _maxInFlight = frames;
                _workers = new FrameWorkers(workers, "Egami FFV1 frame worker");
                _laneContext = _egami with { MaxParallelism = Math.Max(1, threads / workers) };
            }
        }
    }

    /// <summary>Gets or sets, for tests, which packets fail as if their data were broken, by their number from 0: in <see cref="Send"/> without frame threads, on the frame worker with them.</summary>
    internal Func<int, bool>? FailReconstruction { get; set; }

    /// <summary>Gets whether keyframes decode on frame workers.</summary>
    internal bool FrameThreads => _workers is not null;

    /// <summary>Gets the most frames that decoded on frame workers at once, for tests.</summary>
    internal int PeakInFlight { get; private set; }

    public void Send(EncodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _packet++;
        if (!_configCrcOk && !_configReported)
        {
            _configReported = true;
            Report("Ffv1.ConfigCrc", "The FFV1 configuration record's CRC does not match; its parameters may be damaged.");
            if (_errors == DecodeErrorMode.Throw)
            {
                throw new CorruptDataException("FFV1", -1, "The FFV1 configuration record's CRC does not match.");
            }
        }

        ReadOnlySpan<byte> data = packet.Data.Span;
        if (_workers is not null)
        {
            bool keyframe = Ffv1Decoder.IsKeyframe(data);
            // The frames done by now come out first; a non-keyframe needs the states of the frame before it, so it waits for all.
            Drain(wait: !keyframe);
            if (keyframe)
            {
                Start(packet, data);
                return;
            }
        }

        if (_waitingForKeyframe && !Ffv1Decoder.IsKeyframe(data))
        {
            return;
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(data.Length, 1));
        try
        {
            data.CopyTo(buffer);
            _sliceErrors.Clear();
            YuvRaster? raster = null;
            Ffv1FrameInfo info = default;
            Exception? error = null;
            try
            {
                raster = Decode(_last, buffer, data.Length, FailReconstruction?.Invoke(_packet) == true, _egami, _sliceErrors, out info);
            }
            catch (Exception e) when (e is CorruptDataException or Ffv1MissingKeyframeException)
            {
                error = e;
            }

            Deliver(_last, raster, error, info, _sliceErrors, packet.Timestamp, packet.Duration);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Drain(wait: true);
    }

    public bool TryReceive([NotNullWhen(true)] out YuvVideoFrame? frame) => _ready.TryDequeue(out frame);

    public void Reset()
    {
        Discard();
        while (_ready.TryDequeue(out YuvVideoFrame? frame))
        {
            frame.Dispose();
        }

        _decoder.Reset();
        foreach (Ffv1Decoder lane in _lanes)
        {
            lane.Reset();
        }

        _waitingForKeyframe = false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Discard();
        _workers?.Dispose();
        while (_ready.TryDequeue(out YuvVideoFrame? frame))
        {
            frame.Dispose();
        }

        _lastGood?.Dispose();
        _diagnostics?.Dispose();
    }

    /// <summary>Decodes one frame on <paramref name="lane"/>, or fails as a broken one would for <see cref="FailReconstruction"/>.</summary>
    private YuvRaster Decode(Ffv1Decoder lane, byte[] buffer, int length, bool fail, EgamiContext context, List<Ffv1SliceError> errors, out Ffv1FrameInfo info)
    {
        if (fail)
        {
            throw new CorruptDataException("FFV1", -1, "The FFV1 frame cannot be decoded (a test's failure).");
        }

        return lane.Decode(buffer, length, _yuvColor, context, errors, out info);
    }

    /// <summary>
    /// What follows a frame's decode, in stream order: a broken frame reported, thrown or waited past, damaged slices reported,
    /// skipped or concealed, the frame queued and kept as the last good one. <paramref name="lane"/> decoded it.
    /// </summary>
    private void Deliver(Ffv1Decoder lane, YuvRaster? raster, Exception? error, Ffv1FrameInfo info, List<Ffv1SliceError> errors, MediaTime timestamp, MediaTime? duration)
    {
        _last = lane;
        if (error is not null)
        {
            switch (error)
            {
                case Ffv1MissingKeyframeException when _errors != DecodeErrorMode.Throw:
                    Report("Ffv1.MissingReference", $"Packet {_packet} is not a keyframe and no keyframe came before it; frames up to the next keyframe are dropped.");
                    _waitingForKeyframe = true;
                    return;
                case Ffv1MissingKeyframeException:
                    throw new CorruptDataException("FFV1", -1, error.Message);
                case CorruptDataException when _errors != DecodeErrorMode.Throw:
                    Report("Ffv1.CorruptFrame", $"Packet {_packet} cannot be decoded ({error.Message}); frames up to the next keyframe are dropped.");
                    lane.Reset();
                    _waitingForKeyframe = true;
                    return;
                default:
                    ExceptionDispatchInfo.Throw(error);
                    return;
            }
        }

        try
        {
            if (errors.Count > 0 && !HandleSliceErrors(raster!, errors))
            {
                return;
            }

            _waitingForKeyframe = false;
            if (_errors == DecodeErrorMode.Conceal)
            {
                KeepLastGood(raster!);
            }

            ColorCodePoints color = _trackColor ?? (raster!.Color.Matrix == YuvMatrix.Identity ? new ColorCodePoints(2, 2, 0, true) : DefaultColor);
            FieldOrder fields = info.PictureStructure switch { 1 => FieldOrder.TopFieldFirst, 2 => FieldOrder.BottomFieldFirst, _ => FieldOrder.Progressive };
            _ready.Enqueue(new YuvVideoFrame(raster!, timestamp, duration, color) { FieldOrder = fields });
            raster = null;
        }
        finally
        {
            raster?.Dispose();
        }
    }

    /// <summary>Starts a keyframe on a frame worker, with a decoder of its own, once fewer than the most frames are in flight.</summary>
    private void Start(EncodedPacket packet, ReadOnlySpan<byte> data)
    {
        while (_flight.Count >= _maxInFlight)
        {
            Complete(_flight.Dequeue());
        }

        if (!_freeLanes.TryPop(out Ffv1Decoder? lane))
        {
            lane = new Ffv1Decoder(_width, _height, _config.Span, out _);
            _lanes.Add(lane);
        }

        byte[] buffer = ArrayPool<byte>.Shared.Rent(Math.Max(data.Length, 1));
        data.CopyTo(buffer);
        FrameJob job = new(this, lane, buffer, data.Length, _packet, FailReconstruction?.Invoke(_packet) == true, packet.Timestamp, packet.Duration);
        _flight.Enqueue(job);
        PeakInFlight = Math.Max(PeakInFlight, _flight.Count);
        _workers!.Start(job);
    }

    /// <summary>Takes the frames in flight that are done, in order; all of them with <paramref name="wait"/>.</summary>
    private void Drain(bool wait)
    {
        while (_flight.TryPeek(out FrameJob? job) && (wait || job.IsDone))
        {
            Complete(_flight.Dequeue());
        }
    }

    /// <summary>Waits for a frame in flight and does what follows its decode, under its own packet number.</summary>
    private void Complete(FrameJob job)
    {
        job.WaitDone();
        int packet = _packet;
        _packet = job.Packet;
        try
        {
            Deliver(job.Lane, job.Raster, job.Error, job.Info, job.Errors, job.Timestamp, job.Duration);
        }
        finally
        {
            _packet = packet;
            job.Release();
            _freeLanes.Push(job.Lane);
        }
    }

    /// <summary>Waits for the frames in flight and drops them.</summary>
    private void Discard()
    {
        while (_flight.TryDequeue(out FrameJob? job))
        {
            job.WaitDone();
            job.Raster?.Dispose();
            job.Release();
            _freeLanes.Push(job.Lane);
        }
    }

    /// <summary>A keyframe decoding on a frame worker: its packet's copy, its decoder and, once done, its frame and damaged slices.</summary>
    private sealed class FrameJob(Ffv1VideoDecoder owner, Ffv1Decoder lane, byte[] buffer, int length, int packet, bool fail, MediaTime timestamp, MediaTime? duration)
        : FrameWork
    {
        private byte[]? _buffer = buffer;

        internal Ffv1Decoder Lane => lane;

        internal int Packet => packet;

        internal MediaTime Timestamp => timestamp;

        internal MediaTime? Duration => duration;

        internal List<Ffv1SliceError> Errors { get; } = [];

        internal YuvRaster? Raster { get; private set; }

        internal Ffv1FrameInfo Info { get; private set; }

        /// <summary>Gives the packet's copy back.</summary>
        internal void Release()
        {
            if (_buffer is not null)
            {
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = null;
            }
        }

        protected override void Execute()
        {
            Raster = owner.Decode(lane, _buffer!, length, fail, owner._laneContext, Errors, out Ffv1FrameInfo info);
            Info = info;
        }

        protected override void OnFailed()
        {
        }
    }

    /// <summary>Reports damaged slices and says whether the frame is still shown: concealed from the last good frame, or not at all.</summary>
    private bool HandleSliceErrors(YuvRaster raster, List<Ffv1SliceError> errors)
    {
        foreach (Ffv1SliceError error in errors)
        {
            Report(error.CrcMismatch ? "Ffv1.SliceCrc" : "Ffv1.CorruptFrame", $"Packet {_packet}: {error.Reason}.");
        }

        if (_errors == DecodeErrorMode.Throw)
        {
            throw new CorruptDataException("FFV1", -1, $"FFV1 packet {_packet}: {errors[0].Reason}.");
        }

        if (_errors == DecodeErrorMode.Skip)
        {
            return false;
        }

        // Conceal: the damaged slices show the last good frame; a slice whose place is unknown takes the whole last frame.
        if (_lastGood is not null && _lastGood.Width == raster.Width && _lastGood.Height == raster.Height
            && _lastGood.ChromaFormat == raster.ChromaFormat && _lastGood.BitDepth == raster.BitDepth && _lastGood.HasAlpha == raster.HasAlpha)
        {
            foreach (Ffv1SliceError error in errors)
            {
                Conceal(raster, error.Width > 0 ? error : error with { X = 0, Y = 0, Width = raster.Width, Height = raster.Height });
            }
        }

        return true;
    }

    private void Conceal(YuvRaster raster, Ffv1SliceError area)
    {
        if (raster is YuvRaster<byte> b && _lastGood is YuvRaster<byte> lb)
        {
            CopyArea(b.Y, lb.Y, area, 0, 0);
            CopyChroma(b.U, lb.U, area, raster);
            CopyChroma(b.V, lb.V, area, raster);
            CopyArea(b.A, lb.A, area, 0, 0);
        }
        else if (raster is YuvRaster<ushort> w && _lastGood is YuvRaster<ushort> lw)
        {
            CopyArea(w.Y, lw.Y, area, 0, 0);
            CopyChroma(w.U, lw.U, area, raster);
            CopyChroma(w.V, lw.V, area, raster);
            CopyArea(w.A, lw.A, area, 0, 0);
        }
    }

    private static void CopyChroma<T>(YuvPlane<T>? target, YuvPlane<T>? source, Ffv1SliceError area, YuvRaster raster)
        where T : unmanaged
    {
        if (target is null)
        {
            return;
        }

        (int hs, int vs) = raster.ChromaFormat switch
        {
            ChromaFormat.Yuv420 => (1, 1),
            ChromaFormat.Yuv422 => (1, 0),
            ChromaFormat.Yuv411 => (2, 0),
            ChromaFormat.Yuv410 => (2, 2),
            _ => (0, 0),
        };
        CopyArea(target, source, area, hs, vs);
    }

    private static void CopyArea<T>(YuvPlane<T>? target, YuvPlane<T>? source, Ffv1SliceError area, int hs, int vs)
        where T : unmanaged
    {
        if (target is null || source is null)
        {
            return;
        }

        int x = area.X >> hs;
        int y = area.Y >> vs;
        int w = Math.Min(-(-area.Width >> hs), target.Width - x);
        int h = Math.Min(-(-area.Height >> vs), target.Height - y);
        for (int row = 0; row < h; row++)
        {
            source.Row(y + row).Slice(x, w).CopyTo(target.Row(y + row).Slice(x, w));
        }
    }

    private void KeepLastGood(YuvRaster raster)
    {
        if (_lastGood is null || _lastGood.Width != raster.Width || _lastGood.Height != raster.Height || _lastGood.ChromaFormat != raster.ChromaFormat
            || _lastGood.BitDepth != raster.BitDepth || _lastGood.HasAlpha != raster.HasAlpha)
        {
            _lastGood?.Dispose();
            _lastGood = raster.BitDepth == 8
                ? YuvRaster.Create(raster.Width, raster.Height, raster.ChromaFormat, raster.Color, raster.HasAlpha, _egami)
                : YuvRaster.Create(raster.Width, raster.Height, raster.ChromaFormat, raster.BitDepth, raster.Color, raster.HasAlpha, _egami);
        }

        var whole = new Ffv1SliceError(0, 0, 0, raster.Width, raster.Height, "", false);
        if (raster is YuvRaster<byte> b && _lastGood is YuvRaster<byte> lb)
        {
            CopyArea(lb.Y, b.Y, whole, 0, 0);
            CopyArea(lb.U, b.U, whole with { Width = lb.U?.Width ?? 0, Height = lb.U?.Height ?? 0 }, 0, 0);
            CopyArea(lb.V, b.V, whole with { Width = lb.V?.Width ?? 0, Height = lb.V?.Height ?? 0 }, 0, 0);
            CopyArea(lb.A, b.A, whole, 0, 0);
        }
        else if (raster is YuvRaster<ushort> w && _lastGood is YuvRaster<ushort> lw)
        {
            CopyArea(lw.Y, w.Y, whole, 0, 0);
            CopyArea(lw.U, w.U, whole with { Width = lw.U?.Width ?? 0, Height = lw.U?.Height ?? 0 }, 0, 0);
            CopyArea(lw.V, w.V, whole with { Width = lw.V?.Width ?? 0, Height = lw.V?.Height ?? 0 }, 0, 0);
            CopyArea(lw.A, w.A, whole, 0, 0);
        }
    }

    private void Report(string id, string message)
    {
        if (_egami.Diagnostics is null)
        {
            return;
        }

        _diagnostics ??= _egami.StartDiagnostics();
        _diagnostics.Report(DiagnosticLevel.Warning, id, message, frame: _packet);
    }
}
