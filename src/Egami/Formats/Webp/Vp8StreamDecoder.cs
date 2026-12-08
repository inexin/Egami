using Egami.Pixels;

namespace Egami.Formats.Webp;

/// <summary>
/// Decodes a VP8 video stream (RFC 6386) a frame at a time, as WebM and IVF files carry it: key frames and inter frames, with the
/// last, golden and alternate references, motion vectors and hidden frames. The frames equal libvpx's sample for sample. Feed the
/// frames in stream order; decoding starts at a key frame. Containers are not read here: Egami.Video reads WebM and IVF and uses
/// this decoder, and any other source of VP8 frames can too.
/// </summary>
/// <remarks>
/// <para>
/// The decoder keeps four frame buffers from the context's <see cref="EgamiContext.Memory"/> for its life and decodes a frame's
/// macroblock rows on up to <see cref="EgamiContext.MaxParallelism"/> threads (as many as the frame's token partitions allow). Its
/// frame size is checked against the context's <see cref="EgamiContext.Limits"/>. An instance is not thread-safe.
/// </para>
/// <para>
/// Frames go in through <see cref="Decode"/>, each decoded before it returns and its picture taken with
/// <see cref="CopyFrameTo"/>, or through <see cref="Send"/>, with the shown pictures taken in order with
/// <see cref="TryReceiveFrame"/>; a decoder uses one pair or the other. With <see cref="Vp8DecoderOptions.FrameThreads"/>, where
/// <see cref="EgamiContext.MaxParallelism"/> is above 1, <see cref="Send"/> decodes up to 16 frames at once (fewer for large
/// frames) on threads of its own, each as soon as the rows its motion vectors reach in its references are done: a picture then
/// comes out of <see cref="TryReceiveFrame"/> a few frames later, or after <see cref="Flush"/>, and damage found in its token
/// data, concealed or thrown, shows there. The pictures are the same either way.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Vp8.cs" region="vp8-stream"/>
/// </example>
public sealed class Vp8StreamDecoder : IDisposable
{
    private readonly Vp8VideoDecoder _video;
    private byte[] _data = [];
    private bool _disposed;

    /// <summary>Starts a stream.</summary>
    /// <param name="context">The memory, threads and limits to use; <see cref="EgamiContext.Default"/> when null.</param>
    public Vp8StreamDecoder(EgamiContext? context = null)
    {
        EgamiContext c = context ?? EgamiContext.Default;
        _video = new Vp8VideoDecoder(c.MaxParallelism, c.Memory, c.Limits);
    }

    /// <summary>Starts a stream that decodes as <paramref name="options"/> say.</summary>
    /// <param name="context">The memory, threads and limits to use; <see cref="EgamiContext.Default"/> when null.</param>
    /// <param name="options">How <see cref="Send"/> decodes: with frame threads or not.</param>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Vp8.cs" region="vp8-frame-threads"/>
    /// </example>
    public Vp8StreamDecoder(EgamiContext? context, Vp8DecoderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        EgamiContext c = context ?? EgamiContext.Default;
        bool frameThreads = options.FrameThreads && !options.LowDelay && options.MaxFramesInFlight != 1 && c.MaxParallelism > 1;
        _video = new Vp8VideoDecoder(c.MaxParallelism, c.Memory, c.Limits)
        {
            FrameThreads = frameThreads ? Math.Min(16, c.MaxParallelism) : 0,
            MaxFramesInFlight = options.MaxFramesInFlight ?? 0,
        };
    }

    /// <summary>Gets the most frames that were in flight at once, for tests.</summary>
    internal int PeakInFlight => _video.PeakInFlight;

    /// <summary>Gets what the next picture <see cref="TryReceiveFrame"/> gives is, to size its raster, or null when there is none yet.</summary>
    /// <remarks>
    /// With frame threads it is null while the next picture still decodes; <see cref="Flush"/> waits for it. A hidden frame whose
    /// modes or token data are broken comes out in its turn too, with <see cref="Vp8FrameInfo.IsShown"/> false:
    /// <see cref="TryReceiveFrame"/> then throws its error, or with <see cref="ConcealErrors"/> says it was concealed, and copies
    /// nothing, as <see cref="Decode"/> throws or reports it for that frame.
    /// </remarks>
    public Vp8FrameInfo? NextFrame
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _video.TryPeek(out Vp8FrameHeader header, out int width, out int height, out bool hidden) ? new Vp8FrameInfo(header.KeyFrame, !hidden, width, height, header.Version, false) : null;
        }
    }

    /// <summary>
    /// Gets or sets whether broken frames are concealed instead of throwing. When set, a frame whose data runs out has the
    /// macroblocks it could not read copied from the previous frame (mid-gray when there is none), a frame whose header cannot be
    /// read shows the previous frame again, and an inter frame with no key frame before it predicts from mid-gray; the frame's
    /// <see cref="Vp8FrameInfo.IsConcealed"/> says so. Defaults to false: broken data throws <see cref="CorruptDataException"/>.
    /// </summary>
    public bool ConcealErrors
    {
        get => _video.Conceal;
        set => _video.Conceal = value;
    }

    /// <summary>
    /// Decodes one VP8 frame and updates the references. When the result's <see cref="Vp8FrameInfo.IsShown"/> is true,
    /// <see cref="CopyFrameTo"/> then copies the picture out; a hidden frame (typically an alternate reference) only updates the
    /// references.
    /// </summary>
    /// <param name="frame">The frame's data, as a WebM block or an IVF frame holds it.</param>
    /// <returns>What the frame was.</returns>
    /// <exception cref="CorruptDataException">The data is broken, or the stream does not start with a key frame, and <see cref="ConcealErrors"/> is false.</exception>
    /// <exception cref="LimitExceededException">A key frame's size breaks the context's safety limits.</exception>
    public Vp8FrameInfo Decode(ReadOnlySpan<byte> frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_data.Length < frame.Length)
        {
            _data = new byte[Math.Max(frame.Length, _data.Length * 2)];
        }

        _video.UseDirect();
        frame.CopyTo(_data);
        Vp8FrameHeader header = _video.Decode(_data, 0, frame.Length);
        return new Vp8FrameInfo(header.KeyFrame, _video.Shown is not null, _video.Width, _video.Height, header.Version, _video.Concealed);
    }

    /// <summary>
    /// Copies the frame the last <see cref="Decode"/> showed into <paramref name="destination"/>: its Y, U and V planes, which
    /// the decoder's references do not share, so the copy can be changed or kept.
    /// </summary>
    /// <param name="destination">A 4:2:0 8-bit raster of the frame's size; its color is left as it is (VP8 is BT.601, limited range).</param>
    /// <exception cref="InvalidOperationException">The last frame decoded was not shown, or none has been.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is not 4:2:0 at the frame's size.</exception>
    public void CopyFrameTo(YuvRaster<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _video.UseDirect();
        Vp8FrameBuffer frame = _video.Shown ?? throw new InvalidOperationException("No shown frame to copy: the last frame decoded was hidden, concealed with nothing to show, or none has been decoded.");
        if (destination.ChromaFormat != ChromaFormat.Yuv420 || destination.Width != frame.Width || destination.Height != frame.Height)
        {
            throw new ArgumentException($"The destination must be 4:2:0 at {frame.Width}×{frame.Height}; it is {destination.ChromaFormat} at {destination.Width}×{destination.Height}.", nameof(destination));
        }

        CopyPlanes(frame, destination);
    }

    /// <summary>
    /// Sends one VP8 frame: it decodes before the call returns, or with frame threads starts decoding, and when it is shown its
    /// picture waits for <see cref="TryReceiveFrame"/>, after the pictures before it. A hidden frame (typically an alternate
    /// reference) only updates the references.
    /// </summary>
    /// <param name="frame">The frame's data, as a WebM block or an IVF frame holds it; the decoder keeps a copy.</param>
    /// <returns>
    /// What the frame is: whether it will be shown, and whether broken data was concealed as far as is known yet; with frame
    /// threads, <see cref="TryReceiveFrame"/> says what was concealed in its modes and token data.
    /// </returns>
    /// <exception cref="CorruptDataException">
    /// The frame's header is broken, or the stream does not start with a key frame, and <see cref="ConcealErrors"/> is false;
    /// without frame threads, its modes or token data are broken too.
    /// </exception>
    /// <exception cref="LimitExceededException">A key frame's size breaks the context's safety limits.</exception>
    /// <exception cref="InvalidOperationException">The decoder is used through <see cref="Decode"/>.</exception>
    public Vp8FrameInfo Send(ReadOnlySpan<byte> frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            Vp8FrameHeader header = _video.Send(frame, out bool shown, out bool concealed);
            return new Vp8FrameInfo(header.KeyFrame, shown, _video.Width, _video.Height, header.Version, concealed);
        }
        catch (CorruptDataException)
        {
            // The pictures before the broken frame are whole when the error is seen, as without frame threads, so a caller that
            // takes them and starts again gets the same pictures.
            _video.WaitForJobs();
            throw;
        }
    }

    /// <summary>Waits until every frame sent is decoded, so each shown picture can be taken.</summary>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _video.WaitForJobs();
    }

    /// <summary>Copies the next shown picture, in the order the frames were sent, into <paramref name="destination"/>.</summary>
    /// <param name="destination">A 4:2:0 8-bit raster of the frame's size (<see cref="NextFrame"/>); its color is left as it is (VP8 is BT.601, limited range).</param>
    /// <param name="info">What the frame was.</param>
    /// <returns>
    /// True when a picture was copied, or with frame threads when a hidden frame whose damage was concealed came out in its turn
    /// (<paramref name="info"/> says it is not shown, and nothing is copied); false when none is ready (it may still be decoding).
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is not 4:2:0 at the frame's size; the picture stays next.</exception>
    /// <exception cref="CorruptDataException">
    /// With frame threads, the frame's modes or token data are broken and <see cref="ConcealErrors"/> is false: the picture is
    /// dropped, and the next call goes on with the one after it. A hidden frame's broken data throws the same way in its turn
    /// (<see cref="NextFrame"/> is then not shown), with no picture. Until the next key frame the frames after either predict from
    /// the broken frame, where <see cref="Decode"/> keeps the references it had: start again at a key frame.
    /// </exception>
    /// <exception cref="InvalidOperationException">The decoder is used through <see cref="Decode"/>.</exception>
    public bool TryReceiveFrame(YuvRaster<byte> destination, out Vp8FrameInfo info)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ObjectDisposedException.ThrowIf(_disposed, this);
        info = default;
        if (!_video.TryPeek(out _, out int width, out int height, out bool hidden))
        {
            return false;
        }

        if (!hidden && (destination.ChromaFormat != ChromaFormat.Yuv420 || destination.Width != width || destination.Height != height))
        {
            throw new ArgumentException($"The destination must be 4:2:0 at {width}×{height}; it is {destination.ChromaFormat} at {destination.Width}×{destination.Height}.", nameof(destination));
        }

        if (!_video.TryReceive(false, out Vp8FrameBuffer frame, out Vp8FrameHeader header, out bool concealed))
        {
            return false;
        }

        try
        {
            if (!hidden)
            {
                CopyPlanes(frame, destination);
            }
        }
        finally
        {
            _video.Release(frame);
        }

        // A damaged hidden frame comes out in its turn with no picture: thrown by TryReceive, or concealed.
        info = new Vp8FrameInfo(header.KeyFrame, !hidden, frame.Width, frame.Height, header.Version, concealed);
        return true;
    }

    /// <summary>
    /// Drops the references, and the pictures waiting for <see cref="TryReceiveFrame"/> once the frames in flight are done; the
    /// next frame must be a key frame (or, with <see cref="ConcealErrors"/>, is concealed).
    /// </summary>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _video.Reset();
    }

    /// <summary>Returns the frame buffers to the memory source and stops the decoder's threads.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _video.Dispose();
        }
    }

    private static void CopyPlanes(Vp8FrameBuffer frame, YuvRaster<byte> destination)
    {
        Copy(frame.Y, frame.OriginY, frame.StrideY, destination.Y, frame.Width, frame.Height);
        Copy(frame.U, frame.OriginC, frame.StrideC, destination.U!, (frame.Width + 1) / 2, (frame.Height + 1) / 2);
        Copy(frame.V, frame.OriginC, frame.StrideC, destination.V!, (frame.Width + 1) / 2, (frame.Height + 1) / 2);
    }

    private static void Copy(ReadOnlySpan<byte> plane, int origin, int stride, YuvPlane<byte> to, int width, int height)
    {
        for (int y = 0; y < height; y++)
        {
            plane.Slice(origin + (y * stride), width).CopyTo(to.Row(y));
        }
    }
}

/// <summary>What a VP8 frame was, as <see cref="Vp8StreamDecoder.Decode"/> returns it.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Vp8.cs" region="vp8-stream"/>
/// </example>
/// <param name="IsKeyFrame">Whether the frame is a key frame, which decodes on its own and resets the references.</param>
/// <param name="IsShown">Whether the frame is shown; a hidden frame (typically an alternate reference) only updates the references.</param>
/// <param name="Width">The frame width, from the last key frame.</param>
/// <param name="Height">The frame height, from the last key frame.</param>
/// <param name="Version">The VP8 version, 0 to 3: 0 uses the six-tap prediction filters and the normal loop filter, 1 to 3 simpler ones.</param>
/// <param name="IsConcealed">Whether <see cref="Vp8StreamDecoder.ConcealErrors"/> concealed broken data in this frame.</param>
public readonly record struct Vp8FrameInfo(bool IsKeyFrame, bool IsShown, int Width, int Height, int Version, bool IsConcealed);

/// <summary>How a <see cref="Vp8StreamDecoder"/> made with them decodes the frames sent with <see cref="Vp8StreamDecoder.Send"/>.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Vp8.cs" region="vp8-frame-threads"/>
/// </example>
public sealed record Vp8DecoderOptions
{
    /// <summary>Gets the default options: no frame threads.</summary>
    public static Vp8DecoderOptions Default { get; } = new();

    /// <summary>
    /// Gets a value indicating whether <see cref="Vp8StreamDecoder.Send"/> uses frame threads where
    /// <see cref="EgamiContext.MaxParallelism"/> is above 1: several frames decode at once on threads of their own, so a picture
    /// comes out of <see cref="Vp8StreamDecoder.TryReceiveFrame"/> a few frames later, and damage in a frame's modes or token data is
    /// concealed or thrown there rather than in <see cref="Vp8StreamDecoder.Send"/>. The pictures are the same either way.
    /// Defaults to false; Egami.Video's VP8 decoder turns it on.
    /// </summary>
    public bool FrameThreads { get; init; }

    /// <summary>
    /// Gets a value indicating whether each frame decodes in <see cref="Vp8StreamDecoder.Send"/> and its picture is ready at once,
    /// even with <see cref="FrameThreads"/>: frame threads are then off, and a frame's macroblock rows still decode in parallel.
    /// The pictures are the same either way. Defaults to false.
    /// </summary>
    public bool LowDelay { get; init; }

    /// <summary>
    /// Gets how many frames may decode at once with <see cref="FrameThreads"/>, at most, which bounds the memory their buffers
    /// take; <see langword="null"/>, the default, lets the decoder choose (up to 16, fewer at large sizes, so the extra frame
    /// buffers stay near 200 MB). 1 turns frame threads off, as <see cref="LowDelay"/> does; a number above the decoder's own
    /// choice changes nothing. The pictures are the same either way.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int? MaxFramesInFlight
    {
        get;
        init => field = value is < 1 ? throw new ArgumentOutOfRangeException(nameof(value), value, "At least one frame must be in flight.") : value;
    }
}
