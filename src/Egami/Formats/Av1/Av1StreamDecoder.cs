using System.Runtime.ExceptionServices;

using Egami.Colors;
using Egami.FrameThreads;
using Egami.Pixels;

namespace Egami.Formats.Av1;

/// <summary>
/// Decodes an AV1 video stream (AV1 Bitstream and Decoding Process 1.0.0 with errata 1) a temporal unit at a time, as WebM, Matroska,
/// MP4 and IVF files carry it: key, inter, intra-only and switch frames with every inter tool of the Main, High and Professional
/// profiles, 8 to 12 bits and 4:0:0 to 4:4:4, film grain, scaled references and scalable streams. The frames equal libaom's and
/// dav1d's sample for sample. Containers are not read here: Egami.Video reads them and uses this decoder, and any other source of
/// AV1 temporal units can too.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Send"/> takes one temporal unit: low-overhead OBUs (section 5), each with its size field, as containers store them.
/// It can show no frame (a hidden frame, kept as a reference), one, or with <see cref="Av1DecoderOptions.OutputAllLayers"/> one per
/// spatial layer; <see cref="TryReceiveFrame"/> then copies each out in order. A frame shown with show_existing_frame comes out
/// again without decoding.
/// </para>
/// <para>
/// The decoder keeps at most eight reference frames and the frame being decoded, decodes a frame's tiles and its loop filters'
/// rows on up to <see cref="EgamiContext.MaxParallelism"/> threads, and checks each frame's size against the context's
/// <see cref="EgamiContext.Limits"/>. An instance is not thread-safe.
/// </para>
/// <para>
/// With <see cref="Av1DecoderOptions.FrameThreads"/>, where <see cref="EgamiContext.MaxParallelism"/> is above 1,
/// <see cref="Send"/> parses each frame and then reconstructs and filters it on threads of its own while the next frames parse,
/// up to 16 frames at once (fewer for large frames): a frame waits only for the rows of its references that its predictions
/// reach. A shown frame then comes out of <see cref="TryReceiveFrame"/> once it is done, or after <see cref="Flush"/>, and frames
/// not yet received stay queued when the next unit is sent. The frames are the same either way, bit for bit.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Av1.cs" region="av1-stream"/>
/// </example>
public sealed class Av1StreamDecoder : IDisposable
{
    private readonly Av1Stream _stream;
    private readonly bool _filmGrain;
    private readonly Queue<Output> _frames = new();
    private readonly FrameWorkers? _workers;
    private byte[] _data = [];
    private bool _disposed;

    /// <summary>Starts a stream.</summary>
    /// <param name="options">The operating point, layers and film grain; <see cref="Av1DecoderOptions.Default"/> when null.</param>
    /// <param name="context">The threads and limits to use; <see cref="EgamiContext.Default"/> when null.</param>
    /// <exception cref="ArgumentOutOfRangeException">The options' operating point is not 0 to 31.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Av1.cs" region="av1-stream"/>
    /// </example>
    public Av1StreamDecoder(Av1DecoderOptions? options = null, EgamiContext? context = null)
    {
        options ??= Av1DecoderOptions.Default;
        ArgumentOutOfRangeException.ThrowIfNegative(options.OperatingPoint, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.OperatingPoint, 31, nameof(options));
        EgamiContext c = context ?? EgamiContext.Default;
        _filmGrain = options.ApplyFilmGrain;
        if (options.FrameThreads && !options.LowDelay && options.MaxFramesInFlight != 1 && c.MaxParallelism > 1)
        {
            _workers = new FrameWorkers(Math.Min(16, c.MaxParallelism), "Egami AV1 frame worker");
        }

        _stream = new Av1Stream("AV1")
        {
            OperatingPoint = options.OperatingPoint,
            OutputAllLayers = options.OutputAllLayers,
            Parallelism = c.MaxParallelism,
            MemorySource = c.Memory,
            Limits = c.Limits,
            Recycle = true,
            Workers = _workers,
            MaxFramesInFlight = Math.Min(16, options.MaxFramesInFlight ?? 16),
        };
    }

    /// <summary>
    /// Gets the information of the next frame <see cref="TryReceiveFrame"/> gives, to size its raster, or null when there is none
    /// yet.
    /// </summary>
    /// <remarks>
    /// With frame threads it is null while the next frame still decodes, or a hidden frame before it does; <see cref="Flush"/>
    /// waits for them. A frame that could not be reconstructed, shown or hidden, still comes in its turn: <see cref="NextFrame"/>
    /// gives its information, and <see cref="TryReceiveFrame"/> throws its error.
    /// </remarks>
    public Av1FrameInfo? NextFrame
    {
        get
        {
            foreach (Output next in _frames)
            {
                if (next.Job is { IsDone: false })
                {
                    return null;
                }

                if (next.Frame is { } frame)
                {
                    return Info(frame, next.Existing);
                }

                if (next.Job?.Error is not null)
                {
                    return next.Hidden;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Gets how many shown frames wait for <see cref="TryReceiveFrame"/>, decoded or, with frame threads, still decoding: what
    /// <see cref="Send"/> added tells which unit a frame came from.
    /// </summary>
    public int PendingFrames
    {
        get
        {
            int count = 0;
            foreach (Output output in _frames)
            {
                count += output.Frame is null ? 0 : 1;
            }

            return count;
        }
    }

    /// <summary>Gets or sets, for tests, which frames fail as if their reconstruction met broken data, by decode order from 0.</summary>
    internal Func<int, bool>? FailReconstruction
    {
        get => _stream.FailReconstruction;
        set => _stream.FailReconstruction = value;
    }

    /// <summary>Gets the most frames that decoded on frame threads at once, for tests.</summary>
    internal int PeakInFlight => _stream.PeakInFlight;

    /// <summary>
    /// Gets the fields of the sequence and frame headers of the last temporal unit <see cref="Send"/> took, in order, under the
    /// specification's syntax element and variable names; a list field carries its index (<c>loop_filter_ref_deltas[2]</c>).
    /// </summary>
    public IReadOnlyList<KeyValuePair<string, long>> LastHeaders => _stream.LastHeaders;

    /// <summary>
    /// Decodes one temporal unit and updates the references. Its shown frames wait for <see cref="TryReceiveFrame"/>; frames not yet
    /// received when the next unit is sent are dropped, unless frame threads decode them.
    /// </summary>
    /// <param name="temporalUnit">The temporal unit's OBUs; a temporal delimiter at its start is allowed but not needed.</param>
    /// <exception cref="CorruptDataException">The data is broken, or refers to a frame the decoder does not have (the stream did not start at a key frame).</exception>
    /// <exception cref="LimitExceededException">A frame's size breaks the context's safety limits.</exception>
    public void Send(ReadOnlySpan<byte> temporalUnit)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_data.Length < temporalUnit.Length)
        {
            _data = new byte[Math.Max(temporalUnit.Length, _data.Length * 2)];
        }

        temporalUnit.CopyTo(_data);
        if (_workers is null)
        {
            DropFrames();
            foreach ((Av1Frame frame, bool existing) in _stream.DecodeUnit(_data, 0, temporalUnit.Length))
            {
                _frames.Enqueue(new Output(frame, existing, null));
            }

            return;
        }

        List<(Av1Frame Frame, bool Existing)> shown;
        try
        {
            shown = _stream.DecodeUnit(_data, 0, temporalUnit.Length);
        }
        catch
        {
            // The frames before the broken one are whole when the error is seen, as without frame threads, so a caller that
            // takes them and starts again gets the same frames.
            _stream.WaitForJobs();
            throw;
        }

        // Every frame comes out in its turn: a hidden one (or a lower layer's) with no picture, only to throw an error its
        // reconstruction met. The unit gives the last of its shown frames.
        int skip = _stream.Decoded.Count(d => d.Shown) - shown.Count, at = 0;
        foreach ((Av1Frame decoded, bool isShown, FrameWork? job) in _stream.Decoded)
        {
            if (isShown && skip-- <= 0)
            {
                _frames.Enqueue(new Output(shown[at].Frame, shown[at].Existing, job));
                at++;
            }
            else if (job is not null)
            {
                _frames.Enqueue(new Output(null, false, job, Info(decoded, false)));
            }
        }
    }

    /// <summary>Waits until every unit sent is decoded, so each shown frame can be received.</summary>
    /// <remarks>Without frame threads, frames are decoded when <see cref="Send"/> returns and this does nothing.</remarks>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _stream.WaitForJobs();
    }

    /// <summary>
    /// Copies the next shown frame of the last temporal unit into <paramref name="destination"/>, film grain applied unless the
    /// options turn it off. The copy is the caller's: the decoder's references do not share it.
    /// </summary>
    /// <param name="destination">
    /// A raster of the frame's size (<see cref="NextFrame"/>) and chroma format: 8-bit for an 8-bit stream, else 16-bit of the
    /// stream's bit depth. A monochrome frame needs a 4:0:0 raster. Its color is left as it is.
    /// </param>
    /// <param name="info">What the frame was.</param>
    /// <returns>
    /// True when a frame was copied; false when the unit has no frame left, or with frame threads when the next one still decodes.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="destination"/> does not match the frame.</exception>
    /// <exception cref="CorruptDataException">With frame threads: the frame, or a hidden frame before it, could not be reconstructed.</exception>
    public bool TryReceiveFrame(YuvRaster destination, out Av1FrameInfo info)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ObjectDisposedException.ThrowIf(_disposed, this);
        info = default;
        Output next;
        while (true)
        {
            if (!_frames.TryPeek(out next) || next.Job is { IsDone: false })
            {
                return false;
            }

            if (next.Frame is not null)
            {
                break;
            }

            _frames.Dequeue();
            if (next.Job!.Error is { } hiddenError)
            {
                ExceptionDispatchInfo.Throw(hiddenError);
            }
        }

        Av1Frame frame = next.Frame;
        info = Info(frame, next.Existing);
        if (next.Job?.Error is { } failed)
        {
            // The frame's turn: its error, whatever the destination.
            _frames.Dequeue();
            Av1Stream.Release(frame);
            ExceptionDispatchInfo.Throw(failed);
        }

        if (destination.Width != info.Width || destination.Height != info.Height || destination.ChromaFormat != info.Chroma || destination.BitDepth != info.BitDepth)
        {
            throw new ArgumentException($"The destination must be {info.BitDepth}-bit {info.Chroma} at {info.Width}×{info.Height}; it is "
                + $"{destination.BitDepth}-bit {destination.ChromaFormat} at {destination.Width}×{destination.Height}.", nameof(destination));
        }

        _frames.Dequeue();
        try
        {
            Copy(frame, info, destination);
        }
        finally
        {
            Av1Stream.Release(frame);
        }

        return true;
    }

    /// <summary>Drops the references, the frames not yet received and the sequence header; the next unit must start a sequence with a key frame.</summary>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _stream.WaitForJobs();
        DropFrames();
        _stream.Reset();
    }

    /// <summary>Drops the references.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            DropFrames();
            _stream.Reset();
            _workers?.Dispose();
        }
    }

    private void DropFrames()
    {
        while (_frames.TryDequeue(out Output dropped))
        {
            if (dropped.Frame is not null)
            {
                Av1Stream.Release(dropped.Frame);
            }
        }
    }

    private void Copy(Av1Frame frame, Av1FrameInfo info, YuvRaster destination)
    {
        Array[] planes = _filmGrain ? Av1FilmGrainSynthesis.Apply(frame) : frame.Planes!;
        int ssx = frame.Sequence.SubsamplingX, ssy = frame.Sequence.SubsamplingY;
        int cw = (info.Width + ssx) >> ssx, ch = (info.Height + ssy) >> ssy;
        if (destination is YuvRaster<byte> bytes)
        {
            Copy(planes[0], frame.Strides[0], bytes.Y, info.Width, info.Height);
            if (planes.Length > 1)
            {
                Copy(planes[1], frame.Strides[1], bytes.U!, cw, ch);
                Copy(planes[2], frame.Strides[2], bytes.V!, cw, ch);
            }
        }
        else if (destination is YuvRaster<ushort> words)
        {
            Copy(planes[0], frame.Strides[0], words.Y, info.Width, info.Height);
            if (planes.Length > 1)
            {
                Copy(planes[1], frame.Strides[1], words.U!, cw, ch);
                Copy(planes[2], frame.Strides[2], words.V!, cw, ch);
            }
        }
        else
        {
            throw new ArgumentException("The destination must have byte or ushort samples.", nameof(destination));
        }
    }

    /// <summary>A frame waiting to come out: a shown frame, or with frame threads a hidden one (no frame) with its work.</summary>
    private readonly record struct Output(Av1Frame? Frame, bool Existing, FrameWork? Job, Av1FrameInfo? Hidden = null);

    private static Av1FrameInfo Info(Av1Frame frame, bool existing)
    {
        Av1FrameHeader h = frame.Header;
        Av1SequenceHeader s = frame.Sequence;
        Av1FrameKind kind = (Av1FrameKind)h.FrameType;
        return new Av1FrameInfo(kind, kind == Av1FrameKind.Key && !existing, h.UpscaledWidth, h.FrameHeight,
            h.RenderWidth, h.RenderHeight, s.BitDepth, s.Chroma, frame.TemporalId, frame.SpatialId,
            new ColorCodePoints((byte)s.ColorPrimaries, (byte)s.TransferCharacteristics, (byte)s.MatrixCoefficients, s.FullRange));
    }

    private static void Copy<T>(Array plane, int stride, YuvPlane<T> to, int width, int height)
        where T : unmanaged
    {
        for (int y = 0; y < height; y++)
        {
            Span<T> row = to.Row(y)[..width];
            if (plane is T[] same)
            {
                same.AsSpan(y * stride, width).CopyTo(row);
            }
            else if (plane is byte[] bytes)
            {
                ReadOnlySpan<byte> source = bytes.AsSpan(y * stride, width);
                for (int x = 0; x < width; x++)
                {
                    row[x] = Av1Samples.From<T>(source[x]);
                }
            }
            else
            {
                ReadOnlySpan<ushort> source = ((ushort[])plane).AsSpan(y * stride, width);
                for (int x = 0; x < width; x++)
                {
                    row[x] = Av1Samples.From<T>(source[x]);
                }
            }
        }
    }
}

/// <summary>How an <see cref="Av1StreamDecoder"/> decodes.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Av1.cs" region="av1-stream"/>
/// </example>
public sealed record Av1DecoderOptions
{
    /// <summary>Gets the default options: film grain applied, operating point 0, the highest spatial layer only.</summary>
    public static Av1DecoderOptions Default { get; } = new();

    /// <summary>Gets a value indicating whether the stream's film grain is added to the frames that come out. Defaults to true.</summary>
    public bool ApplyFilmGrain { get; init; } = true;

    /// <summary>Gets the operating point of a scalable stream whose layers decode, 0 to 31; a point past the stream's last takes its last. Defaults to 0.</summary>
    public int OperatingPoint { get; init; }

    /// <summary>
    /// Gets a value indicating whether every spatial layer of a temporal unit comes out, not only the last (the highest).
    /// Defaults to false, as players show.
    /// </summary>
    public bool OutputAllLayers { get; init; }

    /// <summary>
    /// Gets a value indicating whether <see cref="Av1StreamDecoder.Send"/> uses frame threads where
    /// <see cref="EgamiContext.MaxParallelism"/> is above 1: frames parse in <see cref="Av1StreamDecoder.Send"/> and reconstruct on
    /// threads of their own, several at once, so a frame comes out of <see cref="Av1StreamDecoder.TryReceiveFrame"/> a few frames
    /// later, and an error met reconstructing it is thrown there. The frames are the same either way. Defaults to false;
    /// Egami.Video's AV1 decoder turns it on.
    /// </summary>
    public bool FrameThreads { get; init; }

    /// <summary>
    /// Gets a value indicating whether each frame decodes in <see cref="Av1StreamDecoder.Send"/> and is ready at once, even with
    /// <see cref="FrameThreads"/>: frame threads are then off, and a frame's tiles and filter rows still run in parallel. The
    /// frames are the same either way. Defaults to false.
    /// </summary>
    public bool LowDelay { get; init; }

    /// <summary>
    /// Gets how many frames may decode at once with <see cref="FrameThreads"/>, at most, which bounds the memory they take;
    /// <see langword="null"/>, the default, lets the decoder choose (up to 16, fewer at large sizes, so the frames in flight stay
    /// near 200 MB). 1 turns frame threads off, as <see cref="LowDelay"/> does; a number above 16 changes nothing. The frames
    /// are the same either way.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int? MaxFramesInFlight
    {
        get;
        init => field = value is < 1 ? throw new ArgumentOutOfRangeException(nameof(value), value, "At least one frame must be in flight.") : value;
    }
}

/// <summary>The type of an AV1 frame (frame_type).</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Av1.cs" region="av1-stream"/>
/// </example>
public enum Av1FrameKind
{
    /// <summary>A key frame: decodes on its own; a shown one resets every reference.</summary>
    Key = 0,

    /// <summary>An inter frame, predicted from reference frames.</summary>
    Inter = 1,

    /// <summary>An intra-only frame: decodes on its own without resetting the references.</summary>
    IntraOnly = 2,

    /// <summary>A switch frame: an inter frame that refreshes every reference, where a stream may switch resolution.</summary>
    Switch = 3,
}

/// <summary>What an AV1 frame was, as <see cref="Av1StreamDecoder.TryReceiveFrame"/> gives it.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Av1.cs" region="av1-stream"/>
/// </example>
/// <param name="Kind">The frame type.</param>
/// <param name="IsShownKeyFrame">Whether the frame is a key frame being shown: a point a player can start from.</param>
/// <param name="Width">The frame width (the upscaled width when superres is on).</param>
/// <param name="Height">The frame height.</param>
/// <param name="RenderWidth">The width the frame is meant to be shown at.</param>
/// <param name="RenderHeight">The height the frame is meant to be shown at.</param>
/// <param name="BitDepth">The bits per sample: 8, 10 or 12.</param>
/// <param name="Chroma">The chroma format.</param>
/// <param name="TemporalId">The temporal layer of the frame's headers.</param>
/// <param name="SpatialId">The spatial layer of the frame's headers.</param>
/// <param name="Color">The sequence header's color primaries, transfer characteristics, matrix and range.</param>
public readonly record struct Av1FrameInfo(Av1FrameKind Kind, bool IsShownKeyFrame, int Width, int Height, int RenderWidth, int RenderHeight,
    int BitDepth, ChromaFormat Chroma, int TemporalId, int SpatialId, ColorCodePoints Color);
