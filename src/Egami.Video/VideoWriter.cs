using Egami.Metadata;
using Egami.Pixels;
using Egami.Tracing;
using Egami.Video.Audio;
using Egami.Video.Codecs;
using Egami.Video.Containers;

namespace Egami.Video;

/// <summary>
/// Writes a video file from rasters in a few lines: encodes each frame and muxes it, picking the container from the file
/// extension. The picture size comes from the first frame. Other tracks, such as audio copied from a source file, can be
/// written alongside with <see cref="WritePacket"/>.
/// </summary>
/// <remarks>
/// The file opens at the first frame, whose size every later frame must have: a frame of another size throws
/// <see cref="ArgumentException"/>, as does an odd width or height for H.264 and HEVC 4:2:0. To scale decoded frames without
/// converting them to RGB, use <see cref="YuvRaster.ResizeTo"/>. Each <c>WriteFrame</c> copies the frame into the encoder
/// before it returns, so one frame can be written to several writers.
/// </remarks>
/// <example>
/// <code language="csharp">
/// using var writer = VideoWriter.Create("out.mkv",
///     new VideoWriterOptions { Codec = VideoCodecs.MotionJpeg, FrameRate = new Rational(30, 1), Quality = 85 });
/// foreach (Raster&lt;Rgb8&gt; image in images)
///     writer.WriteFrame(image);
/// </code>
/// </example>
public sealed class VideoWriter : IDisposable, IAsyncDisposable
{
    private readonly Func<VideoWriter, IReadOnlyList<TrackInfo>, IMuxer> _createMuxer;
    private readonly VideoWriterOptions _options;
    private readonly MediaContext _context;
    private readonly int _videoNumber;
    private readonly IAudioEncoder? _audio;
    private readonly Queue<EncodedPacket> _audioWaiting = new();
    private readonly Queue<EncodedPacket> _packetsWaiting = new();
    private IVideoEncoder? _encoder;
    private IMuxer? _muxer;

    // With VideoWriterOptions.Progress: the reporter, the output wrapped to count its bytes, and a stream the writer opened or
    // was given to close, which the muxer (on the wrapper) leaves open.
    private ProgressReporter? _progress;
    private JobStream? _counted;
    private Stream? _closeAfterMuxer;

    // The video track as the first encoder described it, kept when a smart render restarts the encoder.
    private VideoTrackInfo? _track;
    private FieldOrder _fieldOrder;
    private long _frames;
    private bool _finished;

    // During an asynchronous call: the packets the encoders made, copied, which the call then awaits the muxer with.
    private List<EncodedPacket>? _pending;

    // An asynchronous write failed or was cancelled: the container is part-written and the writer refuses to go on.
    private bool _broken;

    // The caller's stream, holding the container's header when an asynchronous call made the muxer, until it is awaited out.
    private HeldStream? _held;
    private bool _holding;
    private readonly PackageSession? _trace;
    private long _packets;

    private VideoWriter(Func<VideoWriter, IReadOnlyList<TrackInfo>, IMuxer> createMuxer, VideoWriterOptions options, MediaContext context, string? format)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Codec.CanEncode)
        {
            throw new NotSupportedException($"{options.Codec.Name} cannot encode.");
        }

        _createMuxer = createMuxer;
        _options = options;
        _context = context;
        _videoNumber = options.OtherTracks.Count == 0 ? 1 : options.OtherTracks.Max(t => t.Number) + 1;
        if (options.AudioCodec is { } audio)
        {
            if (options.AudioSampleRate < 1 || options.AudioLayout is not { ChannelCount: > 0 } layout)
            {
                throw new ArgumentException("An audio codec needs AudioSampleRate and AudioLayout.", nameof(options));
            }

            _audio = audio.CreateEncoder(new AudioEncoderOptions { SampleRate = options.AudioSampleRate, Layout = layout, BitsPerSample = options.AudioBitsPerSample }, context);
        }

        _trace = VideoTracer.Session(VideoTracer.Write);
        _trace?.Tag("egami.format", format);
    }

    /// <summary>Gets the audio track that <see cref="WriteAudio"/> encodes, numbered after the video, or <see langword="null"/> without <see cref="VideoWriterOptions.AudioCodec"/>.</summary>
    public AudioTrackInfo? AudioTrack => _audio is null ? null : _audio.Track with { Number = _videoNumber + 1 };

    /// <summary>Gets the video track, once the first frame has been written.</summary>
    public VideoTrackInfo? Track => (_encoder?.Track ?? _track) is { } track ? Stated(track) : null;

    /// <summary>Gets or sets the packets written to each track, counted when set, for an edit render's trace.</summary>
    internal Dictionary<int, long>? PacketsByTrack { get; set; }

    /// <summary>Gets the video codec the writer encodes with.</summary>
    internal VideoCodec Codec => _options.Codec;

    /// <summary>Gets how many frames have been written.</summary>
    public long FrameCount => _frames;

    /// <summary>Creates a video file, choosing the container by the extension. An existing file is replaced.</summary>
    /// <param name="path">The file path, such as "out.avi" or "out.mkv".</param>
    /// <param name="options">The codec, frame rate and quality.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <returns>The writer. The caller must dispose it, which finishes the file.</returns>
    /// <exception cref="UnsupportedFormatException">No registered container writes the extension.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Video.cs" region="video-write"/>
    /// </example>
    public static VideoWriter Create(string path, VideoWriterOptions? options = null, MediaContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        context ??= MediaContext.Default;
        string format = MediaFile.FormatForPath(path, context).Name;
        options ??= new VideoWriterOptions();
        if (options.Progress is null)
        {
            return new VideoWriter((_, tracks) => MediaFile.CreateMuxer(path, tracks, context, options.Metadata), options, context, format);
        }

        return new VideoWriter(
            (writer, tracks) =>
            {
                ContainerFormat format = MediaFile.FormatForPath(path, context);
                FileStream file = new(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16);
                try
                {
                    return writer.OpenCounted(file, closeAfter: true, counted => format.CreateMuxer(counted, tracks, options.Metadata, context, leaveOpen: true));
                }
                catch
                {
                    File.Delete(path);
                    throw;
                }
            },
            options,
            context,
            format);
    }

    /// <summary>Creates a writer to a stream in the named container.</summary>
    /// <param name="stream">Where to write.</param>
    /// <param name="formatNameOrExtension">"AVI", "Matroska", ".mkv" and so on.</param>
    /// <param name="options">The codec, frame rate and quality.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="leaveOpen">Whether disposing the writer leaves the stream open.</param>
    /// <returns>The writer. The caller must dispose it, which finishes the file.</returns>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Video.cs" region="video-write"/>
    /// </example>
    public static VideoWriter Create(Stream stream, string formatNameOrExtension, VideoWriterOptions? options = null, MediaContext? context = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(formatNameOrExtension);
        context ??= MediaContext.Default;
        options ??= new VideoWriterOptions();
        string? format = context.FindContainer(formatNameOrExtension)?.Name;
        return options.Progress is null
            ? new VideoWriter((writer, tracks) => MediaFile.CreateMuxer(writer.Output(stream), formatNameOrExtension, tracks, context, leaveOpen, options.Metadata), options, context, format)
            : new VideoWriter(
                (writer, tracks) => writer.OpenCounted(stream, closeAfter: !leaveOpen, counted => MediaFile.CreateMuxer(writer.Output(counted), formatNameOrExtension, tracks, context, leaveOpen: true, options.Metadata)),
                options,
                context,
                format);
    }

    /// <summary>
    /// Runs the first pass of a two-pass encode over frames: it learns how hard each one is to code, so the second pass, with
    /// <see cref="VideoWriterOptions.FirstPassStats"/> and <see cref="RateControlMode.Bitrate"/>, spreads the bitrate over the
    /// whole clip. Save the result with <see cref="FirstPassStats.Save(string)"/> to run the passes apart.
    /// </summary>
    /// <param name="frames">The frames in display order, all one size: the same frames the second pass writes. They are not disposed.</param>
    /// <param name="progress">Told the position and frame count as the pass goes, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Stops the pass.</param>
    /// <returns>The statistics.</returns>
    /// <exception cref="ArgumentException">The frames change size, or there are none.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VideoEncode.cs" region="video-encode-two-pass"/>
    /// </example>
    public static FirstPassStats AnalyzeFirstPass(IEnumerable<VideoFrame> frames, IProgress<MediaProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frames);
        long count = 0;
        long start = TimeProvider.System.GetTimestamp();
        MediaTime position = MediaTime.Zero;
        FirstPassStats stats = FirstPassStats.Analyze(frames, cancellationToken, progress is null ? null : frame =>
        {
            count++;
            position = frame.Timestamp;
            progress.Report(new MediaProgress { Position = position, Frames = count, Elapsed = TimeProvider.System.GetElapsedTime(start) });
        });
        progress?.Report(new MediaProgress { Position = position, Frames = count, Elapsed = TimeProvider.System.GetElapsedTime(start), Fraction = 1, IsFinal = true });
        return stats;
    }

    /// <summary>Runs the first pass of a two-pass encode over a video file's first video track: it reads the file once, decoding every frame.</summary>
    /// <param name="inputPath">The source file, which the second pass reads again.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="progress">Told the position and frame count as the pass goes, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Stops the pass.</param>
    /// <returns>The statistics.</returns>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VideoEncode.cs" region="video-encode-two-pass"/>
    /// </example>
    public static FirstPassStats AnalyzeFirstPass(string inputPath, MediaContext? context = null, IProgress<MediaProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputPath);
        using VideoReader reader = VideoReader.Open(inputPath, null, context);
        return AnalyzeFirstPass(Disposing(reader.ReadFrames()), progress, cancellationToken);
    }

    private static IEnumerable<VideoFrame> Disposing(IEnumerable<YuvVideoFrame> frames)
    {
        foreach (YuvVideoFrame frame in frames)
        {
            using (frame)
            {
                yield return frame;
            }
        }
    }

    /// <summary>Writes a frame at the next frame time (frame count over the frame rate).</summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="image">The picture. The writer does not keep it.</param>
    public void WriteFrame<TPixel>(Raster<TPixel> image)
        where TPixel : unmanaged, IPixelType<TPixel> => WriteFrame(image, NextTime());

    /// <summary>Writes a frame at a given time.</summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="image">The picture. The writer does not keep it.</param>
    /// <param name="timestamp">When the frame is shown.</param>
    public void WriteFrame<TPixel>(Raster<TPixel> image, MediaTime timestamp)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        ArgumentNullException.ThrowIfNull(image);
        Encode(new BorrowedFrame(image, null, timestamp));
    }

    /// <summary>Writes a frame given as planes at the next frame time.</summary>
    /// <param name="planes">The planes. The writer does not keep them.</param>
    public void WriteFrame(YuvRaster planes) => WriteFrame(planes, NextTime());

    /// <summary>Writes a frame given as planes at a given time.</summary>
    /// <param name="planes">The planes. The writer does not keep them.</param>
    /// <param name="timestamp">When the frame is shown.</param>
    public void WriteFrame(YuvRaster planes, MediaTime timestamp)
    {
        ArgumentNullException.ThrowIfNull(planes);
        Encode(new BorrowedFrame(null, planes, timestamp));
    }

    /// <summary>
    /// Writes a decoded frame at its own timestamp, for example one read from a <see cref="VideoReader"/>. The frame is copied
    /// into the encoder's own picture before this returns, so the same frame can be written to several writers; dispose it
    /// after the last.
    /// </summary>
    /// <param name="frame">The frame. The writer does not keep or dispose it.</param>
    /// <exception cref="ArgumentException">The frame's size differs from the first frame's, or the codec cannot code its size.</exception>
    public void WriteFrame(VideoFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        Encode(frame);
    }

    /// <summary>
    /// Writes a packet of one of <see cref="VideoWriterOptions.OtherTracks"/>, numbered as there. Keep packets roughly in
    /// time order with the frames. The file starts at the first frame, which sets the picture size: packets written before it
    /// are copied and held in memory until then, and dropped if no frame is ever written.
    /// </summary>
    /// <param name="packet">The packet. The caller keeps ownership.</param>
    /// <exception cref="ObjectDisposedException">The writer has finished.</exception>
    public void WritePacket(EncodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ObjectDisposedException.ThrowIf(_finished, this);
        if (_muxer is null)
        {
            _packetsWaiting.Enqueue(packet.Clone());
            return;
        }

        Mux(packet);
    }

    /// <summary>
    /// Encodes audio into the track <see cref="VideoWriterOptions.AudioCodec"/> sets up. Its samples follow the ones before; keep
    /// audio roughly in time with the frames. Audio written before the first frame waits until the file starts.
    /// </summary>
    /// <param name="frame">The audio, in any sample format, at the options' rate and layout. The writer does not keep it.</param>
    /// <exception cref="InvalidOperationException">The options name no audio codec.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Audio.cs" region="audio-video"/>
    /// </example>
    public void WriteAudio(AudioFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ObjectDisposedException.ThrowIf(_finished, this);
        if (_audio is null)
        {
            throw new InvalidOperationException("Set VideoWriterOptions.AudioCodec to write audio.");
        }

        _audio.Send(frame);
        DrainAudio();
    }

    /// <summary>
    /// Writes a frame at the next frame time as <see cref="WriteFrame{TPixel}(Raster{TPixel})"/> does, awaiting the container's
    /// writes; encoding stays on the calling thread, or the codec's own threads.
    /// </summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="image">The picture. The writer does not keep it.</param>
    /// <param name="cancellationToken">Cancels the wait for the output. A cancelled write leaves the file part-written and the
    /// writer refusing further writes; dispose it.</param>
    /// <returns>A task that completes when the frame's packets are written.</returns>
    public ValueTask WriteFrameAsync<TPixel>(Raster<TPixel> image, CancellationToken cancellationToken = default)
        where TPixel : unmanaged, IPixelType<TPixel> => WriteFrameAsync(image, NextTime(), cancellationToken);

    /// <summary>Writes a frame at a given time as <see cref="WriteFrame{TPixel}(Raster{TPixel}, MediaTime)"/> does, awaiting the container's writes.</summary>
    /// <typeparam name="TPixel">The pixel type.</typeparam>
    /// <param name="image">The picture. The writer does not keep it.</param>
    /// <param name="timestamp">When the frame is shown.</param>
    /// <param name="cancellationToken">Cancels the wait for the output; see <see cref="WriteFrameAsync{TPixel}(Raster{TPixel}, CancellationToken)"/>.</param>
    /// <returns>A task that completes when the frame's packets are written.</returns>
    public ValueTask WriteFrameAsync<TPixel>(Raster<TPixel> image, MediaTime timestamp, CancellationToken cancellationToken = default)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        ArgumentNullException.ThrowIfNull(image);
        return EncodeAsync(new BorrowedFrame(image, null, timestamp), cancellationToken);
    }

    /// <summary>Writes a frame given as planes at the next frame time as <see cref="WriteFrame(YuvRaster)"/> does, awaiting the container's writes.</summary>
    /// <param name="planes">The planes. The writer does not keep them.</param>
    /// <param name="cancellationToken">Cancels the wait for the output; see <see cref="WriteFrameAsync{TPixel}(Raster{TPixel}, CancellationToken)"/>.</param>
    /// <returns>A task that completes when the frame's packets are written.</returns>
    public ValueTask WriteFrameAsync(YuvRaster planes, CancellationToken cancellationToken = default) => WriteFrameAsync(planes, NextTime(), cancellationToken);

    /// <summary>Writes a frame given as planes at a given time as <see cref="WriteFrame(YuvRaster, MediaTime)"/> does, awaiting the container's writes.</summary>
    /// <param name="planes">The planes. The writer does not keep them.</param>
    /// <param name="timestamp">When the frame is shown.</param>
    /// <param name="cancellationToken">Cancels the wait for the output; see <see cref="WriteFrameAsync{TPixel}(Raster{TPixel}, CancellationToken)"/>.</param>
    /// <returns>A task that completes when the frame's packets are written.</returns>
    public ValueTask WriteFrameAsync(YuvRaster planes, MediaTime timestamp, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(planes);
        return EncodeAsync(new BorrowedFrame(null, planes, timestamp), cancellationToken);
    }

    /// <summary>Writes a decoded frame at its own timestamp as <see cref="WriteFrame(VideoFrame)"/> does, awaiting the container's writes.</summary>
    /// <param name="frame">The frame. The writer does not keep or dispose it.</param>
    /// <param name="cancellationToken">Cancels the wait for the output; see <see cref="WriteFrameAsync{TPixel}(Raster{TPixel}, CancellationToken)"/>.</param>
    /// <returns>A task that completes when the frame's packets are written.</returns>
    /// <exception cref="ArgumentException">The frame's size differs from the first frame's, or the codec cannot code its size.</exception>
    /// <exception cref="InvalidOperationException">An earlier asynchronous write failed or was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-read-write-async"/>
    /// </example>
    public ValueTask WriteFrameAsync(VideoFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return EncodeAsync(frame, cancellationToken);
    }

    /// <summary>Writes a packet of one of <see cref="VideoWriterOptions.OtherTracks"/> as <see cref="WritePacket"/> does, awaiting the container's writes.</summary>
    /// <param name="packet">The packet. The caller keeps ownership.</param>
    /// <param name="cancellationToken">Cancels the wait for the output; see <see cref="WriteFrameAsync{TPixel}(Raster{TPixel}, CancellationToken)"/>.</param>
    /// <returns>A task that completes when the packet is written, or held until the first frame.</returns>
    /// <exception cref="ObjectDisposedException">The writer has finished.</exception>
    public ValueTask WritePacketAsync(EncodedPacket packet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        return RunAsync(static (writer, packet) => writer.WritePacket(packet), packet, cancellationToken);
    }

    /// <summary>Encodes audio as <see cref="WriteAudio"/> does, awaiting the container's writes.</summary>
    /// <param name="frame">The audio. The writer does not keep it.</param>
    /// <param name="cancellationToken">Cancels the wait for the output; see <see cref="WriteFrameAsync{TPixel}(Raster{TPixel}, CancellationToken)"/>.</param>
    /// <returns>A task that completes when the audio's packets are written.</returns>
    /// <exception cref="InvalidOperationException">The options name no audio codec.</exception>
    public ValueTask WriteAudioAsync(AudioFrame frame, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return RunAsync(static (writer, frame) => writer.WriteAudio(frame), frame, cancellationToken);
    }

    /// <summary>Flushes the encoder and finishes the file. Called by <see cref="Dispose"/>.</summary>
    public void Finish()
    {
        if (FlushEncoders())
        {
            _held?.Release();
            _muxer!.Finish();
            _progress?.Finish();
        }
    }

    /// <summary>Flushes the encoder and finishes the file as <see cref="Finish"/> does, awaiting the container's writes. Called by <see cref="DisposeAsync"/>.</summary>
    /// <param name="cancellationToken">Cancels the wait for the output; a cancelled finish leaves the file part-written.</param>
    /// <returns>A task that completes when the file is finished.</returns>
    public async ValueTask FinishAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfBroken();
        _pending ??= [];
        bool started;
        try
        {
            started = FlushEncoders();
        }
        catch
        {
            DropPending();
            throw;
        }

        await WritePendingAsync(cancellationToken).ConfigureAwait(false);
        if (started)
        {
            try
            {
                await _muxer!.FinishAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                _broken = true;
                throw;
            }

            _progress?.Finish();
        }
    }

    private ValueTask EncodeAsync(VideoFrame frame, CancellationToken cancellationToken) =>
        RunAsync(static (writer, frame) => writer.Encode(frame), frame, cancellationToken);

    /// <summary>
    /// Runs a synchronous write with the packets it makes held, then awaits the muxer with them: the encoders work on the
    /// calling thread, and only the output is awaited.
    /// </summary>
    private async ValueTask RunAsync<T>(Action<VideoWriter, T> work, T state, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfBroken();
        _pending ??= [];
        try
        {
            work(this, state);
        }
        catch
        {
            DropPending();
            throw;
        }

        await WritePendingAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask WritePendingAsync(CancellationToken cancellationToken)
    {
        List<EncodedPacket> pending = _pending!;
        _pending = _holding ? [] : null;
        try
        {
            if (_held is { Holding: true } held)
            {
                try
                {
                    await held.ReleaseAsync(cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    _broken = true;
                    throw;
                }
            }

            foreach (EncodedPacket packet in pending)
            {
                await WriteAsync(packet, cancellationToken).ConfigureAwait(false);
                Counted(packet);
            }
        }
        finally
        {
            pending.ForEach(p => p.Dispose());
        }
    }

    /// <summary>
    /// Holds the packets every synchronous write makes from now on, for <see cref="WriteHeldAsync"/> to write: a job that
    /// drives the writer synchronously between its own awaits.
    /// </summary>
    internal void Hold()
    {
        _holding = true;
        _pending ??= [];
    }

    /// <summary>Writes the packets held since the last call, awaiting the muxer.</summary>
    internal ValueTask WriteHeldAsync(CancellationToken cancellationToken) =>
        _pending is { Count: > 0 } || _held is { Holding: true } ? WritePendingAsync(cancellationToken) : ValueTask.CompletedTask;

    /// <summary>The stream a muxer writes to: during an asynchronous call, one that holds the header the muxer writes as it is made.</summary>
    private Stream Output(Stream stream) => _pending is null ? stream : _held = new HeldStream(stream);

    private async ValueTask WriteAsync(EncodedPacket packet, CancellationToken cancellationToken)
    {
        try
        {
            await _muxer!.WritePacketAsync(packet, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            _broken = true;
            throw;
        }
    }

    private void ThrowIfBroken()
    {
        if (_broken)
        {
            throw new InvalidOperationException("An asynchronous write failed or was cancelled; the file is part-written. Dispose the writer.");
        }
    }

    /// <summary>Disposes the muxer; after a failed asynchronous write, without letting it write any more or throw.</summary>
    private void CloseMuxer()
    {
        if (!_broken)
        {
            _muxer?.Dispose();
            return;
        }

        _held?.Abandon();
        try
        {
            _muxer?.Dispose();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or OperationCanceledException)
        {
            // The output is part-written; the write that failed reported it.
        }
    }

    private async ValueTask CloseMuxerAsync()
    {
        if (_muxer is null)
        {
            return;
        }

        if (!_broken)
        {
            await _muxer.DisposeAsync().ConfigureAwait(false);
            return;
        }

        _held?.Abandon();
        try
        {
            await _muxer.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or OperationCanceledException)
        {
            // The output is part-written; the write that failed reported it.
        }
    }

    private void DropPending()
    {
        _pending?.ForEach(p => p.Dispose());
        _pending = null;
    }

    /// <summary>Marks the writer finished and flushes the encoders into the file; false when the file never started.</summary>
    private bool FlushEncoders()
    {
        if (_finished)
        {
            return false;
        }

        _finished = true;
        if (_muxer is null)
        {
            return false;
        }

        // A smart render can end on copied packets, with no encoder running.
        if (_encoder is not null)
        {
            _encoder.Flush();
            Drain();
        }

        if (_audio is not null)
        {
            _audio.Flush();
            DrainAudio();
        }

        return true;
    }

    /// <summary>
    /// Finishes the file and closes it; after <see cref="VideoWriterOptions.CancellationToken"/> is cancelled, or an asynchronous
    /// write failed or was cancelled, only closes it.
    /// </summary>
    public void Dispose()
    {
        try
        {
            if (!_options.CancellationToken.IsCancellationRequested && !_broken)
            {
                Finish();
            }
        }
        catch (Exception e) when (_trace?.Fail(e) ?? false)
        {
            throw;
        }
        finally
        {
            Release();
            CloseMuxer();
            _closeAfterMuxer?.Dispose();
            _trace?.End();
        }
    }

    /// <summary>
    /// Finishes the file as <see cref="FinishAsync"/> does and closes it, awaiting the container's writes; after
    /// <see cref="VideoWriterOptions.CancellationToken"/> is cancelled, or an asynchronous write failed, only closes it.
    /// </summary>
    /// <returns>A task that completes when the file is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_options.CancellationToken.IsCancellationRequested && !_broken)
            {
                await FinishAsync().ConfigureAwait(false);
            }
        }
        catch (Exception e) when (_trace?.Fail(e) ?? false)
        {
            throw;
        }
        finally
        {
            Release();
            await CloseMuxerAsync().ConfigureAwait(false);

            if (_closeAfterMuxer is not null)
            {
                await _closeAfterMuxer.DisposeAsync().ConfigureAwait(false);
            }

            _trace?.End();
        }
    }

    private void Release()
    {
        if (_trace is not null)
        {
            if (Track is { } track)
            {
                VideoTracer.Tag(_trace.Recorded, track);
            }

            _trace.Tag("egami.frames", _frames);
        }

        _encoder?.Dispose();
        _audio?.Dispose();
        while (_audioWaiting.TryDequeue(out EncodedPacket? packet))
        {
            packet.Dispose();
        }

        while (_packetsWaiting.TryDequeue(out EncodedPacket? packet))
        {
            packet.Dispose();
        }

        DropPending();
    }

    private MediaTime NextTime() => new(_frames, _options.FrameRate.Reciprocal());

    /// <summary>An encoder with the writer's settings for frames of a size: the one it writes with, or one to compare streams with.</summary>
    internal IVideoEncoder CreateEncoder(int width, int height) => _options.Codec.CreateEncoder(
        new VideoEncoderOptions
        {
            Width = width,
            Height = height,
            FrameRate = _options.FrameRate,
            Quality = _options.Quality,
            ChromaFormat = _options.ChromaFormat,
            Effort = _options.Effort,
            RateControl = _options.RateControl,
            Bitrate = _options.Bitrate,
            MaxBitrate = _options.MaxBitrate,
            BufferSize = _options.BufferSize,
            Quantizer = _options.Quantizer,
            LatencyMode = _options.LatencyMode,
            Lookahead = _options.Lookahead,
            KeyframeInterval = _options.KeyframeInterval,
            SceneCutKeyframes = _options.SceneCutKeyframes,
            FirstPassStats = _options.FirstPassStats,
            Vp8 = _options.Vp8,
            Vp9 = _options.Vp9,
            Av1 = _options.Av1,
            Ffv1 = _options.Ffv1,
            H264 = _options.H264,
            Hevc = _options.Hevc,
            CancellationToken = _options.CancellationToken,
        },
        _context);

    /// <summary>
    /// Smart render: writes a video packet copied from a source whose stream matches the encoder's, timed for this file. The
    /// encoder in use is flushed first, and a new one starts at the next frame, so it begins with a keyframe.
    /// </summary>
    internal void WriteCopiedPacket(EncodedPacket packet, int width, int height)
    {
        ObjectDisposedException.ThrowIf(_finished, this);
        if (_muxer is null)
        {
            using IVideoEncoder describe = CreateEncoder(width, height);
            _track = describe.Track;
            OpenMuxer(_track);
        }
        else if (_encoder is not null)
        {
            _encoder.Flush();
            Drain();
            _track ??= _encoder.Track;
            _encoder.Dispose();
            _encoder = null;
        }

        packet.TrackNumber = _videoNumber;
        Mux(packet);
        _frames++;
        if (_audio is not null && _audioWaiting.Count > 0)
        {
            DrainAudio();
        }
    }

    private void OpenMuxer(VideoTrackInfo track)
    {
        IReadOnlyList<TrackInfo> tracks = AudioTrack is { } audioTrack
            ? [.. _options.OtherTracks, Stated(track), audioTrack]
            : [.. _options.OtherTracks, Stated(track)];
        _muxer = _createMuxer(this, tracks);
        if (_options.Progress is { } progress)
        {
            _progress = new ProgressReporter(progress, _options.Duration, tracks, input: null, inputLength: 0, _counted);
            _progress.Start();
        }

        if (Turned && _muxer is not (Containers.Mp4.Mp4Muxer or Containers.Mp4.Mp4FragmentMuxer))
        {
            _context.Warnings?.Invoke(new MediaWarning("orientation-dropped", $"The container has no display orientation, so {_options.Orientation} is not written; only MP4 and QuickTime hold one. Turn the frames instead."));
        }

        while (_packetsWaiting.TryDequeue(out EncodedPacket? waiting))
        {
            using (waiting)
            {
                Mux(waiting);
            }
        }
    }

    /// <summary>Writes a packet to the file and counts it for <see cref="VideoWriterOptions.Progress"/>.</summary>
    private void Mux(EncodedPacket packet)
    {
        if (_pending is { } pending)
        {
            // An asynchronous call awaits the muxer with it once the encoders are done.
            pending.Add(packet.Clone());
            return;
        }

        _muxer!.WritePacket(packet);
        Counted(packet);
    }

    private void Counted(EncodedPacket packet)
    {
        if (PacketsByTrack is { } counts)
        {
            counts[packet.TrackNumber] = counts.GetValueOrDefault(packet.TrackNumber) + 1;
        }

        _progress?.Written(packet);
    }

    /// <summary>
    /// Opens the muxer on a wrapper that counts the bytes written, for <see cref="VideoWriterOptions.Progress"/>; the stream is
    /// closed after the muxer when <paramref name="closeAfter"/> is set.
    /// </summary>
    private IMuxer OpenCounted(Stream stream, bool closeAfter, Func<Stream, IMuxer> create)
    {
        JobStream counted = new(stream);
        try
        {
            IMuxer muxer = create(counted);
            _counted = counted;
            _closeAfterMuxer = closeAfter ? stream : null;
            return muxer;
        }
        catch
        {
            if (closeAfter)
            {
                stream.Dispose();
            }

            throw;
        }
    }

    /// <summary>The track numbered for the file, with the first frame's field order when the encoder states none.</summary>
    private VideoTrackInfo Stated(VideoTrackInfo track) => track with
    {
        Number = _videoNumber,
        FieldOrder = track.FieldOrder != FieldOrder.Progressive ? track.FieldOrder : _fieldOrder,
        Orientation = Turned ? _options.Orientation : track.Orientation,
    };

    /// <summary>Gets whether <see cref="VideoWriterOptions.Orientation"/> asks players to turn the picture.</summary>
    private bool Turned => _options.Orientation is not (ImageOrientation.Normal or ImageOrientation.Unknown);

    private void Encode(VideoFrame frame)
    {
        if (_trace is null)
        {
            EncodeCore(frame);
            return;
        }

        try
        {
            EncodeCore(frame);
        }
        catch (Exception e) when (_trace.Fail(e))
        {
            throw;
        }
    }

    private void EncodeCore(VideoFrame frame)
    {
        ObjectDisposedException.ThrowIf(_finished, this);
        if (_encoder is null)
        {
            if (_muxer is null)
            {
                _fieldOrder = frame.FieldOrder;
            }

            _encoder = CreateEncoder(frame.Width, frame.Height);
            _encoder.Send(frame);

            // Some encoders (uncompressed video) learn their layout from the first frame.
            if (_muxer is null)
            {
                _track = _encoder.Track;
                OpenMuxer(_encoder.Track);
            }
        }
        else
        {
            _encoder.Send(frame);
        }

        _frames++;
        Drain();
    }

    private void DrainAudio()
    {
        while (_audio!.TryReceive(out EncodedPacket? packet))
        {
            packet.TrackNumber = _videoNumber + 1;
            _audioWaiting.Enqueue(packet);
        }

        while (_muxer is not null && _audioWaiting.TryDequeue(out EncodedPacket? waiting))
        {
            using (waiting)
            {
                Mux(waiting);
            }
        }
    }

    private void Drain()
    {
        while (_encoder!.TryReceive(out EncodedPacket? packet))
        {
            using (packet)
            {
                packet.TrackNumber = _videoNumber;
                Mux(packet);
                if (_trace is not null)
                {
                    Traced(packet);
                }
            }
        }

        if (_audio is not null && _audioWaiting.Count > 0)
        {
            DrainAudio();
        }
    }

    /// <summary>Adds an <c>egami.packet</c> event for a video packet the encoder made, up to the session's cap, when the listener asked for events.</summary>
    private void Traced(EncodedPacket packet)
    {
        if (_trace!.NextEvent(out System.Diagnostics.Activity? activity, out double seconds))
        {
            activity.AddEvent(new System.Diagnostics.ActivityEvent("egami.packet", tags: new System.Diagnostics.ActivityTagsCollection
            {
                ["egami.packet.index"] = _packets,
                ["egami.packet.bytes"] = packet.Data.Length,
                ["egami.packet.keyframe"] = packet.IsKeyframe,
                ["egami.packet.seconds"] = seconds,
            }));
        }

        _packets++;
    }

    /// <summary>Wraps a caller's raster or planes as a frame without taking ownership.</summary>
    private sealed class BorrowedFrame(Raster? pixels, YuvRaster? planes, MediaTime timestamp) : VideoFrame(timestamp, null, null)
    {
        public override int Width => pixels?.Width ?? planes!.Width;

        public override int Height => pixels?.Height ?? planes!.Height;

        public override Raster? Pixels => pixels;

        public override YuvRaster? Planes => planes;

        protected override void Dispose(bool disposing)
        {
        }
    }
}

/// <summary>What a <see cref="VideoWriter"/> writes.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Video.cs" region="video-write"/>
/// </example>
public sealed record VideoWriterOptions
{
    /// <summary>Gets the codec. Default <see cref="VideoCodecs.MotionJpeg"/>.</summary>
    public VideoCodec Codec { get; init; } = MotionJpegCodec.Instance;

    /// <summary>Gets the frame rate. Default 30/1.</summary>
    public Rational FrameRate { get; init; } = new(30, 1);

    /// <summary>Gets the quality from 1 to 100, or <see langword="null"/> for the codec's default.</summary>
    public int? Quality { get; init; }

    /// <summary>Gets the chroma subsampling for RGB frames, or <see langword="null"/> for the codec's default.</summary>
    public ChromaFormat? ChromaFormat { get; init; }

    /// <summary>Gets how hard the encoder works, 0 to 10, or <see langword="null"/> for the codec's default (<see cref="VideoEncoderOptions.Effort"/>).</summary>
    public int? Effort { get; init; }

    /// <summary>Gets how the encoder spends bits (<see cref="VideoEncoderOptions.RateControl"/>). Default constant quality.</summary>
    public RateControlMode RateControl { get; init; }

    /// <summary>Gets the target bitrate in bits per second for the bitrate modes (<see cref="VideoEncoderOptions.Bitrate"/>).</summary>
    public long? Bitrate { get; init; }

    /// <summary>Gets the highest bitrate for <see cref="RateControlMode.Bitrate"/> (<see cref="VideoEncoderOptions.MaxBitrate"/>).</summary>
    public long? MaxBitrate { get; init; }

    /// <summary>Gets the decoder buffer for <see cref="RateControlMode.ConstantBitrate"/> (<see cref="VideoEncoderOptions.BufferSize"/>).</summary>
    public long? BufferSize { get; init; }

    /// <summary>Gets the codec's own quantizer for <see cref="RateControlMode.Quantizer"/> (<see cref="VideoEncoderOptions.Quantizer"/>).</summary>
    public int? Quantizer { get; init; }

    /// <summary>Gets whether the encoder may hold frames back (<see cref="VideoEncoderOptions.LatencyMode"/>). Default <see cref="Codecs.LatencyMode.Quality"/>.</summary>
    public LatencyMode LatencyMode { get; init; }

    /// <summary>
    /// Gets how many frames the encoder holds ahead in <see cref="Codecs.LatencyMode.Quality"/>, 0 to 25, or <see langword="null"/>
    /// for the codec's default (<see cref="VideoEncoderOptions.Lookahead"/>), which also says what each frame costs in memory.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VideoEncode.cs" region="video-encode-lookahead"/>
    /// </example>
    public int? Lookahead { get; init; }

    /// <summary>
    /// Gets how players must turn or mirror the frames to show them upright, as a phone camera records sideways video, written
    /// as the track's display matrix in MP4 and QuickTime (flat and fragmented), the way <see cref="VideoTrackInfo.Orientation"/>
    /// reads it back. Default <see cref="ImageOrientation.Normal"/>. The frames are coded as they are sent; to copy a source's
    /// orientation, pass its track's <see cref="VideoTrackInfo.Orientation"/>. Other containers have no such field: they write
    /// the frames as they are and report an orientation-dropped <see cref="MediaWarning"/>.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Video.cs" region="video-write-orientation"/>
    /// </example>
    public ImageOrientation Orientation { get; init; } = ImageOrientation.Normal;

    /// <summary>Gets the most frames between keyframes, or <see langword="null"/> for 10 seconds' worth (<see cref="VideoEncoderOptions.KeyframeInterval"/>).</summary>
    public int? KeyframeInterval { get; init; }

    /// <summary>Gets whether scene cuts start keyframes (<see cref="VideoEncoderOptions.SceneCutKeyframes"/>). Default on.</summary>
    public bool SceneCutKeyframes { get; init; } = true;

    /// <summary>
    /// Gets the statistics from <see cref="VideoWriter.AnalyzeFirstPass(IEnumerable{VideoFrame}, IProgress{MediaProgress}?, CancellationToken)"/>
    /// for the second pass of a two-pass <see cref="RateControlMode.Bitrate"/> encode, or <see langword="null"/> for one pass.
    /// </summary>
    public FirstPassStats? FirstPassStats { get; init; }

    /// <summary>Gets the VP8 expert settings, or <see langword="null"/> for the defaults.</summary>
    public Vp8EncoderOptions? Vp8 { get; init; }

    /// <summary>Gets the VP9 expert settings, or <see langword="null"/> for <see cref="Vp9EncoderOptions.Default"/>.</summary>
    public Vp9EncoderOptions? Vp9 { get; init; }

    /// <summary>Gets the AV1 expert settings, or <see langword="null"/> for <see cref="Av1EncoderOptions.Default"/>.</summary>
    public Av1EncoderOptions? Av1 { get; init; }

    /// <summary>Gets the FFV1 expert settings, or <see langword="null"/> for <see cref="Ffv1EncoderOptions.Default"/>.</summary>
    public Ffv1EncoderOptions? Ffv1 { get; init; }

    /// <summary>
    /// Gets the H.264 expert settings, or <see langword="null"/> for <see cref="H264EncoderOptions.Default"/>. The encoder is in
    /// the Egami.Video.H264 package.
    /// </summary>
    public H264EncoderOptions? H264 { get; init; }

    /// <summary>
    /// Gets the HEVC expert settings, or <see langword="null"/> for <see cref="HevcEncoderOptions.Default"/>. The encoder is in
    /// the Egami.Video.Hevc package.
    /// </summary>
    public HevcEncoderOptions? Hevc { get; init; }

    /// <summary>
    /// Gets tracks written alongside the video, such as audio from the source file, whose packets go through
    /// <see cref="VideoWriter.WritePacket"/>. The video track is numbered after them.
    /// </summary>
    public IReadOnlyList<TrackInfo> OtherTracks { get; init; } = [];

    /// <summary>Gets the tags, chapters and attachments to write, where the container can hold them.</summary>
    public MediaMetadata Metadata { get; init; } = MediaMetadata.Empty;

    /// <summary>
    /// Gets the codec of an audio track that <see cref="VideoWriter.WriteAudio"/> encodes, numbered after the video, or
    /// <see langword="null"/> for none. Needs <see cref="AudioSampleRate"/> and <see cref="AudioLayout"/>.
    /// </summary>
    public AudioCodec? AudioCodec { get; init; }

    /// <summary>Gets the audio track's sample rate in hertz.</summary>
    public int AudioSampleRate { get; init; }

    /// <summary>Gets the audio track's channels.</summary>
    public ChannelLayout? AudioLayout { get; init; }

    /// <summary>Gets the audio track's bits per sample, or 0 for the codec's default.</summary>
    public int AudioBitsPerSample { get; init; }

    /// <summary>
    /// Gets the token that stops the video encoder (<see cref="VideoEncoderOptions.CancellationToken"/>), or
    /// <see cref="CancellationToken.None"/> (the default) for none. Once it is cancelled, <see cref="VideoWriter.WriteFrame(VideoFrame)"/>
    /// and <see cref="VideoWriter.Finish"/> throw <see cref="OperationCanceledException"/>, an H.264 or HEVC encoder within a row
    /// of blocks of the frame it is coding. The file is left unfinished; dispose the writer.
    /// </summary>
    public CancellationToken CancellationToken { get; init; }

    /// <summary>
    /// Gets where the writer reports how far it has come, as <see cref="MediaFile"/>'s jobs do, or <see langword="null"/> (the
    /// default) to report nothing and time nothing. A <see cref="MediaProgress"/> comes when the file starts at the first frame,
    /// then at most every 250 ms as packets are written, on the thread that writes, then once more with
    /// <see cref="MediaProgress.IsFinal"/> set when <see cref="VideoWriter.Finish"/> completes. It counts frames, packets and
    /// bytes written; <see cref="MediaProgress.Position"/> is the newest timestamp written, and
    /// <see cref="MediaProgress.Fraction"/> is that over <see cref="Duration"/>, or <see langword="null"/> without one.
    /// <see cref="MediaProgress.BytesRead"/> is 0. An encoder that holds frames back for its lookahead writes behind the frames
    /// sent, so <see cref="MediaProgress.Position"/> trails them by up to that many frames.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/VideoEncode.cs" region="video-encode-progress"/>
    /// </example>
    public IProgress<MediaProgress>? Progress { get; init; }

    /// <summary>
    /// Gets how long the video will be, such as the source's <see cref="MediaInfo.Duration"/>, so <see cref="Progress"/> can
    /// give a <see cref="MediaProgress.Fraction"/>, or <see langword="null"/> (the default) when it is unknown. The writer does
    /// not cut or pad the video to it.
    /// </summary>
    public MediaTime? Duration { get; init; }
}
