using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

using Egami.Tracing;
using Egami.Video.Audio;
using Egami.Video.Audio.Codecs;
using Egami.Video.Containers;

namespace Egami.Video;

/// <summary>
/// Reads the audio of a file in a few lines, the twin of <see cref="VideoReader"/>: opens the container, picks the audio track,
/// decodes it and hands out <see cref="AudioFrame"/>s, converted to the sample format, rate and layout asked for (planar float
/// by default). Codec delay and padding are trimmed, so the audio has exactly the samples the encoder was given; seeking is
/// sample exact.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Audio.cs" region="audio-read"/>
/// </example>
public sealed class AudioReader : IDisposable, IAsyncDisposable
{
    private readonly IDemuxer _demuxer;
    private readonly IAudioDecoder _decoder;
    private readonly MediaContext _context;
    private readonly AudioReaderOptions _options;
    private readonly HashSet<MediaTime> _discard = [];
    private Resampler? _resampler;
    private DiagnosticReporter? _diagnostics;
    private MediaTime? _seekTarget;
    private MediaTime? _emittedEnd;
    private bool _endOfStream;
    private bool _flushed;
    private readonly PackageSession? _trace;
    private long _framesRead;

    private AudioReader(IDemuxer demuxer, AudioReaderOptions? options, MediaContext context, PackageSession? trace)
    {
        _demuxer = demuxer;
        _context = context;
        _options = options ?? AudioReaderOptions.Default;
        Track = (_options.TrackNumber is { } n
                ? demuxer.Tracks.FirstOrDefault(t => t.Number == n) as AudioTrackInfo
                    ?? throw new ArgumentException($"Track {n} is not an audio track.", nameof(options))
                : demuxer.Tracks.OfType<AudioTrackInfo>().FirstOrDefault())
            ?? throw ReferenceFollower.NoTrack(demuxer.Info, "The file has no audio track.");
        AudioDecoderOptions decoderOptions = (_options.Decoder ?? AudioDecoderOptions.Default) with { Errors = _options.Errors, KeepPadding = _options.KeepAllSamples };
        ChannelLayout? downmix = null;
        if (Track.CodecId == CodecIds.Ac3)
        {
            // A mono or stereo Layout on a wider AC-3 track uses the stream's own mix levels (A/52's downmix) unless the caller asked
            // the decoder for a downmix of its own; the downmix asked of the decoder sets the layout handed out, so the reader does
            // not mix the channels back up.
            Ac3DecoderOptions ac3 = decoderOptions.Ac3 ?? Ac3DecoderOptions.Default;
            if (ac3.Downmix is null && _options.Layout is { } layout && (layout == ChannelLayout.Mono || layout == ChannelLayout.Stereo)
                && Track.Channels > layout.ChannelCount)
            {
                ac3 = ac3 with { Downmix = layout };
                decoderOptions = decoderOptions with { Ac3 = ac3 };
            }

            downmix = ac3.Downmix;
        }

        _decoder = AudioCodecs.CreateDecoder(Track, decoderOptions, context);
        SampleRate = _options.SampleRate ?? Track.SampleRate;
        Layout = _options.Layout ?? downmix ?? Track.EffectiveLayout;
        _trace = trace;
        if (trace?.Recorded is { } activity)
        {
            activity.SetTag("egami.format", demuxer.Info.FormatName);
            VideoTracer.Tag(activity, Track);
        }
    }

    /// <summary>Gets what the file holds.</summary>
    public MediaInfo Info => _demuxer.Info;

    /// <summary>Gets the audio track being read.</summary>
    public AudioTrackInfo Track { get; }

    /// <summary>Gets the sample rate of the frames handed out.</summary>
    public int SampleRate { get; }

    /// <summary>Gets the channels of the frames handed out.</summary>
    public ChannelLayout Layout { get; }

    /// <summary>Gets whether <see cref="Seek"/> works: the file must be seekable.</summary>
    public bool CanSeek => _demuxer.CanSeek;

    /// <summary>Opens an audio or video file and its first audio track.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="options">Which track and what to convert to, or <see langword="null"/> for the first audio track as planar float.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <returns>The reader. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered container matches, the file has no audio track, or no codec decodes it.</exception>
    /// <exception cref="CorruptDataException">The headers break the format's rules.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Audio.cs" region="audio-read"/>
    /// </example>
    public static AudioReader Open(string path, AudioReaderOptions? options = null, MediaContext? context = null)
    {
        context ??= MediaContext.Default;
        PackageSession? trace = VideoTracer.Session(VideoTracer.AudioRead);
        try
        {
            return Create(MediaFile.OpenDemuxer(path, context), options, context, trace);
        }
        catch (Exception e) when (trace is not null)
        {
            trace.Fail(e);
            trace.End();
            throw;
        }
    }

    /// <summary>
    /// Opens a file's audio as <see cref="Open(string, AudioReaderOptions?, MediaContext?)"/> does, awaiting a reference movie's
    /// resolver, with a file that packets are read from asynchronously.
    /// </summary>
    internal static async Task<AudioReader> OpenFileAsync(string path, AudioReaderOptions options, MediaContext context, CancellationToken cancellationToken)
    {
        PackageSession? trace = VideoTracer.Session(VideoTracer.AudioRead);
        try
        {
            IDemuxer demuxer = await MediaFile.OpenFileAsync(path, context, FileOptions.SequentialScan | FileOptions.Asynchronous, keepToken: false, cancellationToken).ConfigureAwait(false);
            return Create(demuxer, options, context, trace);
        }
        catch (Exception e) when (trace is not null)
        {
            trace.Fail(e);
            trace.End();
            throw;
        }
    }

    /// <summary>
    /// Opens audio at a URI: a file, or over http or https a media file (read forward) or an HLS playlist, a live one reloaded as
    /// it grows. See <see cref="MediaFile.OpenRead(Uri, MediaContext?, CancellationToken)"/>.
    /// </summary>
    /// <param name="uri">The absolute URI: file, http or https.</param>
    /// <param name="options">Which track and how to read it, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <returns>The reader. The caller must dispose it.</returns>
    /// <exception cref="UnsupportedFormatException">No registered container matches, or no track or codec fits.</exception>
    /// <exception cref="HttpRequestException">The server answered with an error, or could not be reached.</exception>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Video.cs" region="video-hls-http"/>
    /// </example>
    public static AudioReader Open(Uri uri, AudioReaderOptions? options = null, MediaContext? context = null) => OpenUri(uri, options, context, CancellationToken.None);

    /// <summary>Opens audio from a stream, seekable or not.</summary>
    /// <param name="stream">The file, read from its current position.</param>
    /// <param name="options">Which track and what to convert to.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="leaveOpen">Whether disposing the reader leaves the stream open.</param>
    /// <returns>The reader. The caller must dispose it.</returns>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Audio.cs" region="audio-read"/>
    /// </example>
    public static AudioReader Open(Stream stream, AudioReaderOptions? options = null, MediaContext? context = null, bool leaveOpen = false)
    {
        context ??= MediaContext.Default;
        PackageSession? trace = VideoTracer.Session(VideoTracer.AudioRead);
        try
        {
            return Create(MediaFile.OpenDemuxer(stream, context, leaveOpen), options, context, trace);
        }
        catch (Exception e) when (trace is not null)
        {
            trace.Fail(e);
            trace.End();
            throw;
        }
    }

    private static AudioReader OpenUri(Uri uri, AudioReaderOptions? options, MediaContext? context, CancellationToken cancellationToken)
    {
        context ??= MediaContext.Default;
        PackageSession? trace = VideoTracer.Session(VideoTracer.AudioRead);
        try
        {
            IDemuxer demuxer = MediaFile.OpenUri(uri, context, cancellationToken);
            try
            {
                return Create(demuxer, options, context, trace);
            }
            catch
            {
                demuxer.Dispose();
                throw;
            }
        }
        catch (Exception e) when (trace is not null)
        {
            trace.Fail(e);
            trace.End();
            throw;
        }
    }

    /// <summary>Reads the next frame, or returns <see langword="null"/> at the end.</summary>
    /// <returns>The frame, which the caller must dispose, or <see langword="null"/>.</returns>
    /// <exception cref="CorruptDataException">A packet cannot be decoded and <see cref="AudioReaderOptions.Errors"/> is <see cref="DecodeErrorMode.Throw"/>.</exception>
    public AudioFrame? ReadFrame() => TryRead(out AudioFrame? frame) ? frame : null;

    /// <summary>Reads the next frame.</summary>
    /// <param name="frame">The frame, which the caller must dispose.</param>
    /// <returns>Whether a frame was read; <see langword="false"/> at the end.</returns>
    public bool TryRead([NotNullWhen(true)] out AudioFrame? frame)
    {
        if (_trace is null)
        {
            return TryReadCore(out frame);
        }

        try
        {
            if (!TryReadCore(out frame))
            {
                return false;
            }
        }
        catch (Exception e) when (_trace.Fail(e))
        {
            throw;
        }

        _framesRead++;
        return true;
    }

    /// <summary>
    /// Reads the next frame as <see cref="ReadFrame"/> does, awaiting the container's reads
    /// (<see cref="IDemuxer.ReadPacketAsync"/>); decoding and resampling stay on the calling thread.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait for the file's bytes. A cancelled read leaves the reader where it was
    /// in the file, with the packets read so far given to the decoder: the next read goes on from there.</param>
    /// <returns>The frame, which the caller must dispose, or <see langword="null"/> at the end.</returns>
    /// <exception cref="CorruptDataException">A packet cannot be decoded and <see cref="AudioReaderOptions.Errors"/> is <see cref="DecodeErrorMode.Throw"/>.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async ValueTask<AudioFrame?> ReadFrameAsync(CancellationToken cancellationToken = default)
    {
        AudioFrame? frame;
        try
        {
            int step;
            while ((step = Step(out frame)) < 0)
            {
                Feed(await _demuxer.ReadPacketAsync(cancellationToken).ConfigureAwait(false));
            }
        }
        catch (Exception e) when (_trace is not null && _trace.Fail(e))
        {
            throw;
        }

        if (frame is not null && _trace is not null)
        {
            _framesRead++;
        }

        return frame;
    }

    /// <summary>Reads every remaining frame as <see cref="ReadFrames"/> does, awaiting the container's reads. Dispose each frame.</summary>
    /// <param name="cancellationToken">Cancels the wait for the file's bytes.</param>
    /// <returns>The frames.</returns>
    public async IAsyncEnumerable<AudioFrame> ReadFramesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        while (await ReadFrameAsync(cancellationToken).ConfigureAwait(false) is { } frame)
        {
            yield return frame;
        }
    }

    private bool TryReadCore([NotNullWhen(true)] out AudioFrame? frame)
    {
        int step;
        while ((step = Step(out frame)) < 0)
        {
            Feed(_demuxer.ReadPacket());
        }

        return step > 0;
    }

    /// <summary>Hands out a frame (1), finds the end (0), or needs the next packet of the file (-1).</summary>
    private int Step(out AudioFrame? frame)
    {
        while (true)
        {
            if (_resampler is not null && _resampler.TryReceive(out frame))
            {
                return 1;
            }

            if (!TryDecoded(out AudioFrame? decoded))
            {
                frame = null;
                return -1;
            }

            if (decoded is null)
            {
                if (_resampler is not null && !_flushed)
                {
                    _flushed = true;
                    _resampler.Flush();
                    continue;
                }

                frame = null;
                return 0;
            }

            if (Convert(decoded) is { } converted)
            {
                frame = converted;
                return 1;
            }
        }
    }

    /// <summary>Reads every remaining frame. Dispose each frame.</summary>
    /// <returns>The frames.</returns>
    public IEnumerable<AudioFrame> ReadFrames()
    {
        while (TryRead(out AudioFrame? frame))
        {
            yield return frame;
        }
    }

    /// <summary>
    /// Moves so that the next frame starts exactly at <paramref name="time"/>: seeks the container to a packet before it, decodes the
    /// codec's pre-roll (the track's <see cref="AudioTrackInfo.SeekPreRoll"/>) and drops the samples before the time.
    /// </summary>
    /// <param name="time">The target time.</param>
    /// <exception cref="NotSupportedException">The stream is not seekable.</exception>
    public void Seek(MediaTime time)
    {
        _demuxer.Seek(SeekFrom(time), Track.Number);
        Restart(time);
    }

    /// <summary>Moves so that the next frame starts at <paramref name="time"/> as <see cref="Seek"/> does, awaiting the container's reads.</summary>
    /// <param name="time">The target time.</param>
    /// <param name="cancellationToken">Cancels the wait for the file's bytes; after a cancel, seek again before reading.</param>
    /// <returns>A task that completes when the reader has moved.</returns>
    /// <exception cref="NotSupportedException">The stream is not seekable.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public async ValueTask SeekAsync(MediaTime time, CancellationToken cancellationToken = default)
    {
        await _demuxer.SeekAsync(SeekFrom(time), Track.Number, cancellationToken).ConfigureAwait(false);
        Restart(time);
    }

    // One container tick earlier, so a timestamp rounded up (Matroska's milliseconds) still lands before the target.
    private MediaTime SeekFrom(MediaTime time) => (Track.SeekPreRoll is { } preRoll ? time - preRoll : time) - new MediaTime(1, Track.TimeBase);

    private void Restart(MediaTime time)
    {
        _decoder.Reset();
        _resampler?.Reset();
        _discard.Clear();
        _endOfStream = false;
        _flushed = false;
        _seekTarget = time;
        _emittedEnd = null;
    }

    /// <summary>Closes the file.</summary>
    public void Dispose()
    {
        _decoder.Dispose();
        _resampler?.Dispose();
        _demuxer.Dispose();
        End();
    }

    /// <summary>Closes the file as <see cref="Dispose"/> does, awaiting the demuxer's own release.</summary>
    /// <returns>A task that completes when the file is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        _decoder.Dispose();
        _resampler?.Dispose();
        await _demuxer.DisposeAsync().ConfigureAwait(false);
        End();
    }

    private void End()
    {
        _diagnostics?.Dispose();
        if (_trace is not null)
        {
            _trace.Tag("egami.frames", _framesRead);
            _trace.End();
        }
    }

    internal static AudioReader Create(IDemuxer demuxer, AudioReaderOptions? options, MediaContext context, PackageSession? trace = null)
    {
        try
        {
            return new AudioReader(demuxer, options, context, trace);
        }
        catch
        {
            demuxer.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Takes the next decoded frame, trimmed for priming, edit lists and the seek target: <see langword="null"/> at the end;
    /// false when the decoder needs the next packet.
    /// </summary>
    private bool TryDecoded(out AudioFrame? decoded)
    {
        while (true)
        {
            AudioFrame? frame;
            try
            {
                if (!_decoder.TryReceive(out frame))
                {
                    frame = null;
                }
            }
            catch (CorruptDataException e) when (_options.Errors != DecodeErrorMode.Throw)
            {
                Report("Audio.CorruptPacket", $"A packet cannot be decoded ({e.Message}); it was dropped.");
                continue;
            }

            if (frame is not null)
            {
                if (Trim(frame))
                {
                    decoded = frame;
                    return true;
                }

                frame.Dispose();
                continue;
            }

            decoded = null;
            return _endOfStream;
        }
    }

    /// <summary>Gives the decoder the next packet of the track, or flushes it at the end of the file.</summary>
    private void Feed(EncodedPacket? packet)
    {
        if (packet is null)
        {
            _endOfStream = true;
            _decoder.Flush();
            return;
        }

        using (packet)
        {
            if (packet.TrackNumber != Track.Number)
            {
                return;
            }

            if (packet.IsDiscardable && !_options.KeepAllSamples)
            {
                _discard.Add(packet.Timestamp);
            }

            try
            {
                _decoder.Send(packet);
            }
            catch (CorruptDataException e) when (_options.Errors != DecodeErrorMode.Throw)
            {
                Report("Audio.CorruptPacket", $"A packet cannot be decoded ({e.Message}); it was dropped.");
            }
        }
    }

    /// <summary>Drops samples before time zero (codec delay), of discardable packets, and before a seek target; false when none are left.</summary>
    private bool Trim(AudioFrame frame)
    {
        if (_discard.Count > 0 && _discard.Remove(frame.Timestamp))
        {
            return false;
        }

        MediaTime start = _options.KeepAllSamples ? frame.Timestamp : frame.Timestamp < MediaTime.Zero ? MediaTime.Zero : frame.Timestamp;
        if (_seekTarget is { } target && target > start)
        {
            start = target;
        }

        // Audio comes out once: a chained Ogg link's pre-skip, which overlaps the end of the link before, is dropped.
        if (!_options.KeepAllSamples && _emittedEnd is { } emitted && emitted > start)
        {
            start = emitted;
        }

        if (start > frame.Timestamp)
        {
            // In the frame's own sample ticks: a difference taken in a coarser time base (MediaTime.Zero's seconds) would round away.
            Rational samples = new(1, frame.SampleRate);
            long skip = start.Rescale(samples).Ticks - frame.Timestamp.Rescale(samples).Ticks;
            if (skip >= frame.SampleCount)
            {
                return false;
            }

            frame.Trim((int)skip, frame.SampleCount - (int)skip);
        }

        _seekTarget = null;
        _emittedEnd = frame.Timestamp + frame.Duration;
        return true;
    }

    /// <summary>Converts a decoded frame to the output rate, layout and format; null while the resampler fills.</summary>
    private AudioFrame? Convert(AudioFrame decoded)
    {
        SampleFormat format = _options.SampleFormat ?? decoded.Format;
        if (decoded.SampleRate != SampleRate)
        {
            using (decoded)
            {
                if (_resampler is null || _resampler.InputRate != decoded.SampleRate)
                {
                    _resampler?.Dispose();
                    _resampler = new Resampler(decoded.SampleRate, SampleRate, decoded.Layout, _options.Quality, Layout, format, _context);
                }

                _resampler.Send(decoded);
                return null;
            }
        }

        if (decoded.Format == format && decoded.Layout == Layout)
        {
            return decoded;
        }

        using (decoded)
        {
            return decoded.Convert(format, Layout, new AudioConvertOptions { Dither = _options.Dither }, _context);
        }
    }

    private void Report(string id, string message)
    {
        if (_context.Egami.Diagnostics is null)
        {
            return;
        }

        _diagnostics ??= _context.Egami.StartDiagnostics();
        _diagnostics.Report(DiagnosticLevel.Warning, id, message);
    }
}

/// <summary>How an <see cref="AudioReader"/> reads and converts.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Audio.cs" region="audio-read"/>
/// </example>
public sealed record AudioReaderOptions
{
    /// <summary>Gets the default options: the first audio track, as planar float at its own rate and layout.</summary>
    public static AudioReaderOptions Default { get; } = new();

    /// <summary>Gets the track to read, or <see langword="null"/> for the first audio track.</summary>
    public int? TrackNumber { get; init; }

    /// <summary>
    /// Gets the sample format of the frames handed out, or <see langword="null"/> for the codec's own (FLAC's and PCM's integers).
    /// Default <see cref="Audio.SampleFormat.F32Planar"/>.
    /// </summary>
    public SampleFormat? SampleFormat { get; init; } = Audio.SampleFormat.F32Planar;

    /// <summary>Gets the sample rate to resample to, or <see langword="null"/> for the track's.</summary>
    public int? SampleRate { get; init; }

    /// <summary>
    /// Gets the layout to mix to with <see cref="ChannelMixer"/>'s default matrix, or <see langword="null"/> for the track's. A mono or
    /// stereo layout on a wider AC-3 track mixes down in the decoder with the stream's own levels instead (see
    /// <see cref="Ac3DecoderOptions.Downmix"/>).
    /// </summary>
    public ChannelLayout? Layout { get; init; }

    /// <summary>Gets the resampler's quality, when the rate changes. Default <see cref="ResamplerQuality.Good"/>.</summary>
    public ResamplerQuality Quality { get; init; } = ResamplerQuality.Good;

    /// <summary>Gets whether to dither when converting to a smaller integer format. Off by default.</summary>
    public bool Dither { get; init; }

    /// <summary>Gets how to decode, or <see langword="null"/> for the defaults.</summary>
    public AudioDecoderOptions? Decoder { get; init; }

    /// <summary>
    /// Gets what to do with a packet that cannot be decoded: <see cref="DecodeErrorMode.Skip"/> (the default) reports and drops it,
    /// <see cref="DecodeErrorMode.Conceal"/> puts silence or the codec's concealment in its place, and
    /// <see cref="DecodeErrorMode.Throw"/> throws. Overrides the decoder options' own setting.
    /// </summary>
    public DecodeErrorMode Errors { get; init; } = DecodeErrorMode.Skip;

    /// <summary>
    /// Gets whether to keep every decoded sample: the codec's priming delay (samples before time zero, such as Opus's pre-skip), the
    /// padding past a packet's stated duration at the end, and the samples of packets an edit list leaves out. Off by default, so
    /// the audio has exactly the samples the encoder was given.
    /// </summary>
    public bool KeepAllSamples { get; init; }
}
