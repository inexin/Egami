using System.Diagnostics.CodeAnalysis;

using Egami.Colors;
using Egami.Formats.Webp;
using Egami.Pixels;

namespace Egami.Video.Codecs.Vp8;

/// <summary>
/// The VP8 codec adapter: V1's send and receive loop over Egami's <see cref="Vp8StreamDecoder"/>, with a second stream decoder for
/// WebM alpha. A hidden frame gives none. With frame threads (where <see cref="EgamiContext.MaxParallelism"/> is above 1, unless
/// <see cref="VideoDecoderOptions.LowDelay"/> or a <see cref="VideoDecoderOptions.MaxFramesInFlight"/> of 1) frames come out a few
/// packets later, once they are decoded; damage in a frame's modes or token data that is not concealed is then raised (Throw) or
/// reported (Skip) when its frame comes out, and Skip drops the frames up to the next keyframe. Otherwise each frame decodes
/// before <see cref="Send"/> returns.
/// </summary>
internal sealed class Vp8VideoDecoder : IVideoDecoder
{
    /// <summary>VP8's color: BT.601 matrix, limited range, unspecified primaries and transfer (H.273 code points 2, 2, 6).</summary>
    internal static readonly ColorCodePoints Vp8Color = new(2, 2, 6, false);

    private readonly VideoTrackInfo _track;
    private readonly EgamiContext _egami;
    private readonly DecodeErrorMode _errors;
    private readonly Vp8StreamDecoder _video;
    private readonly Vp8StreamDecoder? _alpha;
    private readonly ColorCodePoints _color;
    private readonly YuvColor _yuvColor;
    private readonly Queue<YuvVideoFrame> _ready = new();
    private DiagnosticReporter? _diagnostics;
    private YuvRaster<byte>? _alphaScratch;
    private bool _haveKeyframe;
    private bool _waitingForKeyframe;
    private int _packet = -1;
    private bool _disposed;
#if !EGAMI_RELEASED_DEPENDENCIES
    private readonly bool _frameThreads;
    private readonly Queue<Pending> _pending = new();
    private readonly Queue<int> _hiddenSent = new();
    private int _lastKeySent = -1;
    private bool _dropUntilKey;
    private YuvRaster<byte>? _hiddenScratch;
#endif

    public Vp8VideoDecoder(VideoTrackInfo track, VideoDecoderOptions options, MediaContext context)
    {
        _track = track;
        _egami = context.Egami;
        _errors = options.Errors;
#if EGAMI_RELEASED_DEPENDENCIES
        // Packed against an Egami release without VP8 frame threads: each frame decodes before Send returns.
        _video = new Vp8StreamDecoder(_egami) { ConcealErrors = _errors == DecodeErrorMode.Conceal };
        if (track.HasAlpha && options.DecodeAlpha)
        {
            _alpha = new Vp8StreamDecoder(_egami) { ConcealErrors = _errors == DecodeErrorMode.Conceal };
        }
#else
        // Without frame threads the frames go through Decode, as before them; Send's queue is for frame threads.
        _frameThreads = !options.LowDelay && options.MaxFramesInFlight != 1 && _egami.MaxParallelism > 1;
        Vp8DecoderOptions threads = new() { FrameThreads = true, MaxFramesInFlight = options.MaxFramesInFlight };
        _video = _frameThreads ? new Vp8StreamDecoder(_egami, threads) : new Vp8StreamDecoder(_egami);
        _video.ConcealErrors = _errors == DecodeErrorMode.Conceal;
        if (track.HasAlpha && options.DecodeAlpha)
        {
            _alpha = _frameThreads ? new Vp8StreamDecoder(_egami, threads) : new Vp8StreamDecoder(_egami);
            _alpha.ConcealErrors = _errors == DecodeErrorMode.Conceal;
        }
#endif

        _color = track.Color is { } c ? c.MatrixCoefficients == 2 ? c with { MatrixCoefficients = Vp8Color.MatrixCoefficients } : c : Vp8Color;
        _yuvColor = _color.TryGetYuvColor(track.ChromaSiting ?? ChromaSiting.Center, out YuvColor yuv)
            ? yuv
            : new YuvColor(YuvMatrix.Bt601, YuvRange.Limited, ChromaSiting.Center);
    }

    public void Send(EncodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _packet++;
        ReadOnlySpan<byte> data = packet.Data.Span;
        bool? bit = FrameKind.IsKeyframe(CodecIds.Vp8, data);
        if (bit is { } frameKey && frameKey != packet.IsKeyframe)
        {
            Report(DiagnosticLevel.Warning, "Vp8.KeyframeFlagMismatch", $"The container marks packet {_packet} as {(packet.IsKeyframe ? "a keyframe" : "not a keyframe")}, but the VP8 frame says {(frameKey ? "it is one" : "it is not")}; the frame's own bit is used.");
        }

        bool key = bit ?? false;
        if (_waitingForKeyframe && !key)
        {
            // Skip mode after a broken frame: nothing until the next keyframe.
            return;
        }

        if (!_haveKeyframe && !key && _errors != DecodeErrorMode.Conceal)
        {
            Report(DiagnosticLevel.Warning, "Vp8.MissingReference", $"Packet {_packet} is an inter frame with no keyframe before it.");
            if (_errors == DecodeErrorMode.Skip)
            {
                _waitingForKeyframe = true;
                return;
            }
        }

#if !EGAMI_RELEASED_DEPENDENCIES
        if (_frameThreads)
        {
            SendThreaded(packet, data, key);
            return;
        }
#endif

        Vp8FrameInfo info;
        Vp8FrameInfo? alphaInfo = null;
        try
        {
            info = _video.Decode(data);
            if (_alpha is not null && AlphaData(packet) is { } alpha)
            {
                alphaInfo = _alpha.Decode(alpha.Span);
            }
        }
        catch (CorruptDataException e) when (_errors != DecodeErrorMode.Throw)
        {
            // Conceal reaches here only when nothing can stand in for the frame; both modes then wait for a keyframe.
            Report(DiagnosticLevel.Warning, "Vp8.CorruptFrame", $"Packet {_packet} cannot be decoded ({e.Message}); frames up to the next keyframe are dropped.");
            _video.Reset();
            _alpha?.Reset();
            _haveKeyframe = false;
            _waitingForKeyframe = true;
            return;
        }

        ReportConcealed(info, alphaInfo, key, _packet);
        _haveKeyframe |= key && !info.IsConcealed;
        _waitingForKeyframe = false;
        if (!Showable(ref info, key, out bool gray))
        {
            return;
        }

        YuvRaster<byte> raster = YuvRaster.Create(info.Width, info.Height, ChromaFormat.Yuv420, _yuvColor, alpha: _alpha is not null, context: _egami);
        try
        {
            if (gray)
            {
                FillGray(raster, info.Height);
            }
            else
            {
                _video.CopyFrameTo(raster);
                if (raster.A is { } plane)
                {
                    CopyAlpha(alphaInfo, info, plane, _packet);
                }
            }

            _ready.Enqueue(new YuvVideoFrame(raster, packet.Timestamp, packet.Duration, _color) { Hdr = _track.Hdr });
        }
        catch
        {
            raster.Dispose();
            throw;
        }
    }

    public void Flush()
    {
#if !EGAMI_RELEASED_DEPENDENCIES
        if (_frameThreads)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _video.Flush();
            _alpha?.Flush();
            Collect();
        }
#endif
    }

    public bool TryReceive([NotNullWhen(true)] out YuvVideoFrame? frame) => _ready.TryDequeue(out frame);

    public void Reset()
    {
        while (_ready.TryDequeue(out YuvVideoFrame? frame))
        {
            frame.Dispose();
        }

#if !EGAMI_RELEASED_DEPENDENCIES
        _pending.Clear();
        _hiddenSent.Clear();
        _dropUntilKey = false;
        _lastKeySent = -1;
#endif

        _video.Reset();
        _alpha?.Reset();
        _haveKeyframe = false;
        _waitingForKeyframe = false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        while (_ready.TryDequeue(out YuvVideoFrame? frame))
        {
            frame.Dispose();
        }

        _video.Dispose();
        _alpha?.Dispose();
        _alphaScratch?.Dispose();
#if !EGAMI_RELEASED_DEPENDENCIES
        _hiddenScratch?.Dispose();
#endif
        _diagnostics?.Dispose();
    }

    /// <summary>Reports what a frame's decoders concealed: damage, or an inter frame with no keyframe before it.</summary>
    private void ReportConcealed(Vp8FrameInfo info, Vp8FrameInfo? alphaInfo, bool key, int packet)
    {
        if (info.IsConcealed || alphaInfo is { IsConcealed: true })
        {
            if (_haveKeyframe || key)
            {
                Report(DiagnosticLevel.Warning, "Vp8.CorruptFrame", $"Packet {packet} is damaged; what could not be read was filled from the previous frame.", packet);
            }
            else
            {
                Report(DiagnosticLevel.Warning, "Vp8.MissingReference", $"Packet {packet} is an inter frame with no keyframe before it; it was predicted from mid-gray.", packet);
            }
        }
    }

    /// <summary>
    /// Whether a frame gives a picture: a shown one, or a concealed inter frame before any keyframe, which has no size to show at
    /// and is shown mid-gray at the container's size (<paramref name="gray"/>).
    /// </summary>
    private bool Showable(ref Vp8FrameInfo info, bool key, out bool gray)
    {
        gray = false;
        if (info.IsShown)
        {
            return true;
        }

        if (!(info.IsConcealed && !_haveKeyframe && !key && _track.Width > 0 && _track.Height > 0))
        {
            return false;
        }

        gray = true;
        info = info with { Width = _track.Width, Height = _track.Height };
        return true;
    }

    private static void FillGray(YuvRaster<byte> raster, int height)
    {
        Fill(raster.Y, 128, height);
        Fill(raster.U!, 128, (height + 1) / 2);
        Fill(raster.V!, 128, (height + 1) / 2);
        if (raster.A is { } a)
        {
            Fill(a, 255, height);
        }
    }

#if !EGAMI_RELEASED_DEPENDENCIES
    /// <summary>Sends a packet to the decoders with frame threads; its picture, when it has one, comes out once it is decoded.</summary>
    private void SendThreaded(EncodedPacket packet, ReadOnlySpan<byte> data, bool key)
    {
        Vp8FrameInfo info;
        Vp8FrameInfo? alphaInfo = null;
        try
        {
            info = _video.Send(data);
            if (_alpha is not null && AlphaData(packet) is { } alpha)
            {
                alphaInfo = _alpha.Send(alpha.Span);
            }
        }
        catch (CorruptDataException e) when (_errors != DecodeErrorMode.Throw)
        {
            // The frames before it come out first; then, as without frame threads, nothing until the next keyframe.
            _video.Flush();
            _alpha?.Flush();
            Collect();
            Report(DiagnosticLevel.Warning, "Vp8.CorruptFrame", $"Packet {_packet} cannot be decoded ({e.Message}); frames up to the next keyframe are dropped.");
            DropAll();
            return;
        }

        ReportConcealed(info, alphaInfo, key, _packet);
        _haveKeyframe |= key && !info.IsConcealed;
        _waitingForKeyframe = false;
        if (key)
        {
            _lastKeySent = _packet;
        }

        if (Showable(ref info, key, out bool gray))
        {
            _pending.Enqueue(new Pending(packet.Timestamp, packet.Duration, _packet, key, gray, false, info, alphaInfo));
        }
        else if (alphaInfo is { IsShown: true })
        {
            // An alpha picture whose frame gives none is taken and dropped in its turn.
            _pending.Enqueue(new Pending(packet.Timestamp, packet.Duration, _packet, key, false, true, info, alphaInfo));
        }
        else
        {
            // A hidden frame: damage found in it comes out before the pictures sent after it.
            _hiddenSent.Enqueue(_packet);
        }

        Collect();
    }

    /// <summary>Takes the pictures that are decoded, in order, into the ready frames.</summary>
    private void Collect()
    {
        while (true)
        {
            if (TakeHidden())
            {
                continue;
            }

            if (!_pending.TryPeek(out Pending next))
            {
                return;
            }

            bool alphaShown = next.AlphaInfo is { IsShown: true };
            if ((!next.Gray && !next.AlphaOnly && _video.NextFrame is not { IsShown: true }) || (alphaShown && _alpha!.NextFrame is not { IsShown: true }))
            {
                // Not decoded yet, or a damaged hidden frame came out meanwhile, which goes first.
                if (_video.NextFrame is { IsShown: false } || _alpha?.NextFrame is { IsShown: false })
                {
                    continue;
                }

                return;
            }

            _pending.Dequeue();
            while (_hiddenSent.TryPeek(out int hidden) && hidden < next.Packet)
            {
                _hiddenSent.Dequeue();
            }

            if (next.Gray || next.AlphaOnly)
            {
                if (alphaShown)
                {
                    try
                    {
                        _ = ReceiveAlpha(next.AlphaInfo!.Value);
                    }
                    catch (CorruptDataException e) when (_errors != DecodeErrorMode.Throw)
                    {
                        Report(DiagnosticLevel.Warning, "Vp8.CorruptFrame", $"Packet {next.Packet}'s alpha frame cannot be decoded ({e.Message}).", next.Packet);
                    }
                }

                if (next.Gray && !_dropUntilKey)
                {
                    Emit(next, null, null);
                }

                continue;
            }

            YuvRaster<byte> raster = YuvRaster.Create(next.Info.Width, next.Info.Height, ChromaFormat.Yuv420, _yuvColor, alpha: _alpha is not null, context: _egami);
            try
            {
                Vp8FrameInfo received;
                Vp8FrameInfo? alphaReceived = null;
                try
                {
                    _video.TryReceiveFrame(raster, out received);
                    if (next.AlphaInfo is { IsShown: true } alphaPicture)
                    {
                        alphaReceived = ReceiveAlpha(alphaPicture);
                    }
                }
                catch (CorruptDataException e) when (_errors != DecodeErrorMode.Throw)
                {
                    raster.Dispose();
                    Report(DiagnosticLevel.Warning, "Vp8.CorruptFrame", $"Packet {next.Packet} cannot be decoded ({e.Message}); frames up to the next keyframe are dropped.", next.Packet);
                    DropUntilKey(next);
                    continue;
                }

                if (_dropUntilKey && !next.Key)
                {
                    raster.Dispose();
                    continue;
                }

                _dropUntilKey = false;
                if (received.IsConcealed && !next.Info.IsConcealed || alphaReceived is { IsConcealed: true } && next.AlphaInfo is not { IsConcealed: true })
                {
                    Report(DiagnosticLevel.Warning, "Vp8.CorruptFrame", $"Packet {next.Packet} is damaged; what could not be read was filled from the previous frame.", next.Packet);
                }

                Emit(next, raster, alphaReceived);
            }
            catch
            {
                raster.Dispose();
                throw;
            }
        }
    }

    /// <summary>
    /// Takes the damaged hidden frames (an alternate reference, say) that come out in their turn, before the pictures sent after
    /// them, as without frame threads, where their Send throws or reports. In Throw mode the error is raised; in Skip mode the
    /// frames after it are dropped up to the next keyframe; concealed ones are reported. Returns whether it took any.
    /// </summary>
    private bool TakeHidden()
    {
        bool took = false;
        while (_video.NextFrame is { IsShown: false } || _alpha?.NextFrame is { IsShown: false })
        {
            took = true;

            // The first hidden frame not yet passed, unless one before it in the same gap between pictures came out whole (VP8
            // rarely sends two hidden frames in a row).
            int packet = _hiddenSent.TryPeek(out int first) ? first : _packet;
            CorruptDataException? error = null;
            bool concealed = false;
            if (_video.NextFrame is { IsShown: false })
            {
                _hiddenSent.TryDequeue(out _);
                concealed |= TakeHidden(_video, ref error);
            }

            if (_alpha?.NextFrame is { IsShown: false })
            {
                concealed |= TakeHidden(_alpha, ref error);
            }

            if (error is not null)
            {
                // Every frame still to come out was sent after the broken one.
                Report(DiagnosticLevel.Warning, "Vp8.CorruptFrame", $"Packet {packet} cannot be decoded ({error.Message}); frames up to the next keyframe are dropped.", packet);
                bool keyToCome = false;
                foreach (Pending pending in _pending)
                {
                    keyToCome |= pending.Key;
                }

                if (keyToCome)
                {
                    _dropUntilKey = true;
                }
                else
                {
                    DropAll();
                }

                return true;
            }

            if (concealed)
            {
                Report(DiagnosticLevel.Warning, "Vp8.CorruptFrame", $"Packet {packet} is damaged; what could not be read was filled from the previous frame.", packet);
            }
        }

        return took;
    }

    /// <summary>Takes one damaged hidden frame from a decoder: whether it was concealed, or its error (thrown in Throw mode).</summary>
    private bool TakeHidden(Vp8StreamDecoder decoder, ref CorruptDataException? error)
    {
        try
        {
            _hiddenScratch ??= YuvRaster.Create(16, 16, ChromaFormat.Yuv420, _yuvColor, context: _egami);
            return decoder.TryReceiveFrame(_hiddenScratch, out Vp8FrameInfo info) && info.IsConcealed;
        }
        catch (CorruptDataException e) when (_errors != DecodeErrorMode.Throw)
        {
            error ??= e;
            return false;
        }
    }

    /// <summary>Takes the alpha picture that goes with a frame; one that is another size is dropped and the frame shown opaque.</summary>
    private Vp8FrameInfo? ReceiveAlpha(Vp8FrameInfo shown)
    {
        if (_alpha!.NextFrame is not { } next)
        {
            return null;
        }

        if (_alphaScratch is null || _alphaScratch.Width != next.Width || _alphaScratch.Height != next.Height)
        {
            _alphaScratch?.Dispose();
            _alphaScratch = YuvRaster.Create(next.Width, next.Height, ChromaFormat.Yuv420, _yuvColor, context: _egami);
        }

        return _alpha.TryReceiveFrame(_alphaScratch, out Vp8FrameInfo info) ? info : shown with { IsShown = false };
    }

    /// <summary>Puts a frame's picture (or mid-gray, without one) into the ready frames, with its alpha.</summary>
    private void Emit(Pending next, YuvRaster<byte>? raster, Vp8FrameInfo? alphaReceived)
    {
        if (raster is null)
        {
            raster = YuvRaster.Create(next.Info.Width, next.Info.Height, ChromaFormat.Yuv420, _yuvColor, alpha: _alpha is not null, context: _egami);
            FillGray(raster, next.Info.Height);
        }
        else if (raster.A is { } plane)
        {
            CopyAlpha(alphaReceived, next.Info, plane, next.Packet, copied: true);
        }

        _ready.Enqueue(new YuvVideoFrame(raster, next.Timestamp, next.Duration, _color) { Hdr = _track.Hdr });
    }

    /// <summary>
    /// After a frame whose damage was not concealed: drops the frames up to the next keyframe that was sent, or when none was, the
    /// ones still to come up to the next keyframe, as without frame threads.
    /// </summary>
    private void DropUntilKey(Pending broken)
    {
        if (_lastKeySent > broken.Packet)
        {
            _dropUntilKey = true;
            return;
        }

        DropAll();
    }

    private void DropAll()
    {
        _pending.Clear();
        _hiddenSent.Clear();
        _video.Reset();
        _alpha?.Reset();
        _dropUntilKey = false;
        _haveKeyframe = false;
        _waitingForKeyframe = true;
    }

    /// <summary>A sent packet whose picture is to come out: its time, what its frame and alpha frame were, and whether it is mid-gray.</summary>
    private readonly record struct Pending(MediaTime Timestamp, MediaTime? Duration, int Packet, bool Key, bool Gray, bool AlphaOnly, Vp8FrameInfo Info, Vp8FrameInfo? AlphaInfo);
#endif

    private static void Fill(YuvPlane<byte> plane, byte value, int rows)
    {
        for (int y = 0; y < rows; y++)
        {
            plane.Row(y).Fill(value);
        }
    }

    private static ReadOnlyMemory<byte>? AlphaData(EncodedPacket packet)
    {
        foreach (PacketAddition addition in packet.Additions)
        {
            if (addition.Id == 1)
            {
                return addition.Data;
            }
        }

        return null;
    }

    private void CopyAlpha(Vp8FrameInfo? alphaInfo, Vp8FrameInfo info, YuvPlane<byte> plane, int packet, bool copied = false)
    {
        // A frame without its alpha frame, or whose alpha is hidden or another size, is shown opaque.
        if (alphaInfo is not { IsShown: true } a || a.Width != info.Width || a.Height != info.Height)
        {
            if (alphaInfo is { IsShown: true })
            {
                Report(DiagnosticLevel.Warning, "Vp8.CorruptFrame", $"Packet {packet}'s alpha frame is {alphaInfo.Value.Width}×{alphaInfo.Value.Height}, not {info.Width}×{info.Height}; the frame is shown opaque.");
            }

            Fill(plane, 255, info.Height);
            return;
        }

        if (_alphaScratch is null || _alphaScratch.Width != info.Width || _alphaScratch.Height != info.Height)
        {
            _alphaScratch?.Dispose();
            _alphaScratch = YuvRaster.Create(info.Width, info.Height, ChromaFormat.Yuv420, _yuvColor, context: _egami);
        }

        if (!copied)
        {
            _alpha!.CopyFrameTo(_alphaScratch);
        }

        for (int y = 0; y < info.Height; y++)
        {
            _alphaScratch.Y.Row(y).CopyTo(plane.Row(y));
        }
    }

    private void Report(DiagnosticLevel level, string id, string message) => Report(level, id, message, _packet);

    private void Report(DiagnosticLevel level, string id, string message, int packet)
    {
        if (_egami.Diagnostics is null)
        {
            return;
        }

        _diagnostics ??= _egami.StartDiagnostics();
        _diagnostics.Report(level, id, message, frame: packet);
    }
}
