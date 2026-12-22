using System.Diagnostics;
using System.Runtime.CompilerServices;

using Egami.Pixels;
using Egami.Video.Audio;
using Egami.Video.Audio.Codecs;
using Egami.Video.Codecs;
using Egami.Video.Containers.Mp4;
using Egami.Video.Subtitles;

namespace Egami.Video.Containers;

/// <summary>
/// A bitrate ladder for HLS: the sizes and bitrates a video is encoded at, each a variant that players switch between.
/// <see cref="Write(string, string, HlsLadderOptions?, MediaContext?, IProgress{MediaProgress}?, CancellationToken)"/> encodes a
/// file to every rung in one pass and packages the result with <see cref="HlsPackager"/>.
/// </summary>
/// <remarks>
/// <para>
/// The input is decoded once. Each frame is scaled to each rung (keeping its shape, both sides even, never enlarged: a rung taller
/// than the source is left out) and encoded at the rung's bitrate. Every rung gets a keyframe at the same frames, at each
/// segment's start, and no other keyframes, so the variants' segments line up and players can switch at any segment boundary.
/// </para>
/// <para>
/// Each audio track is encoded once and shared by every variant: in <see cref="HlsLadderOptions.Audio"/> (AAC by default), copied
/// when it is already in that codec. Text subtitle tracks become WebVTT renditions.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-ladder"/>
/// </example>
public sealed class HlsLadder
{
    private static readonly HlsRung[] Table =
    [
        new(2160, 16_000_000),
        new(1440, 10_000_000),
        new(1080, 6_000_000),
        new(720, 3_000_000),
        new(480, 1_200_000),
        new(360, 700_000),
    ];

    /// <summary>Creates a ladder.</summary>
    /// <param name="rungs">The rungs, usually from the largest down; the first is the variant players start with when they do not measure first.</param>
    /// <exception cref="ArgumentException">There are no rungs, or two have the same height.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-ladder"/>
    /// </example>
    public HlsLadder(IEnumerable<HlsRung> rungs)
    {
        ArgumentNullException.ThrowIfNull(rungs);
        List<HlsRung> list = [.. rungs];
        if (list.Count == 0)
        {
            throw new ArgumentException("A ladder needs at least one rung.", nameof(rungs));
        }

        foreach (HlsRung rung in list)
        {
            ArgumentNullException.ThrowIfNull(rung, nameof(rungs));
        }

        if (list.Select(r => r.Height).Distinct().Count() != list.Count)
        {
            throw new ArgumentException("Two rungs have the same height.", nameof(rungs));
        }

        Rungs = list;
    }

    /// <summary>Gets the rungs.</summary>
    public IReadOnlyList<HlsRung> Rungs { get; }

    /// <summary>
    /// Gets the default rungs: 2160p at 16 Mb/s, 1440p at 10, 1080p at 6, 720p at 3, 480p at 1.2 and 360p at 0.7, loosely after
    /// Apple's HLS authoring spec for H.264.
    /// </summary>
    public static IReadOnlyList<HlsRung> DefaultRungs => Table;

    /// <summary>
    /// Builds a ladder for a source: the <see cref="DefaultRungs"/> no taller than the source (and than <paramref name="maxHeight"/>),
    /// or, for a source shorter than the smallest, one rung at its own height.
    /// </summary>
    /// <param name="sourceHeight">The source's height in pixels.</param>
    /// <param name="maxHeight">The tallest rung wanted, or <see langword="null"/> for no limit but the source.</param>
    /// <returns>The ladder.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A height is less than 2.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-ladder"/>
    /// </example>
    public static HlsLadder FromSource(int sourceHeight, int? maxHeight = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sourceHeight, 2);
        if (maxHeight is { } max)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(max, 2, nameof(maxHeight));
        }

        int top = Math.Min(sourceHeight, maxHeight ?? int.MaxValue);
        List<HlsRung> rungs = [.. Table.Where(r => r.Height <= top)];
        if (rungs.Count == 0)
        {
            // Smaller than 360p: one rung at the source's height, at 360p's bitrate scaled by area.
            long bitrate = Math.Max(100_000, (long)(Table[^1].Bitrate * Math.Pow((double)top / Table[^1].Height, 2)));
            rungs.Add(new HlsRung(top & ~1, bitrate));
        }

        return new HlsLadder(rungs);
    }

    /// <summary>
    /// Encodes a file to every rung in one pass and writes it as HLS in a folder: the multivariant playlist at the top and a
    /// folder a rendition, as <see cref="HlsPackager"/> lays them out.
    /// </summary>
    /// <param name="inputPath">The file to encode; its first video track is the source.</param>
    /// <param name="folder">The folder to write, created when needed.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="progress">Receives <see cref="MediaProgress"/> reports on the job's thread, or <see langword="null"/>; frames count the first rung's.</param>
    /// <param name="cancellationToken">Stops the job between frames; the files written stay, and the playlists are not finished.</param>
    /// <returns>How many packets were written, over every rendition.</returns>
    /// <exception cref="UnsupportedFormatException">The input is not a registered container, or has no video track.</exception>
    /// <exception cref="NotSupportedException">No codec in the context encodes video that MP4 holds, or one of the tracks cannot be decoded or held.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-ladder"/>
    /// </example>
    public long Write(string inputPath, string folder, HlsLadderOptions? options = null, MediaContext? context = null, IProgress<MediaProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputPath);
        ArgumentNullException.ThrowIfNull(folder);
        return Run(inputPath, (tracks, packager) => new HlsPackager(folder, tracks, null, packager, context), options, context, progress, cancellationToken);
    }

    /// <summary>
    /// Encodes a file to every rung in one pass and writes it as HLS through a stream function, by each file's path under the
    /// presentation's root, as for blob storage. See
    /// <see cref="Write(string, string, HlsLadderOptions?, MediaContext?, IProgress{MediaProgress}?, CancellationToken)"/>.
    /// </summary>
    /// <param name="inputPath">The file to encode; its first video track is the source.</param>
    /// <param name="open">Opens a stream to write the named file to.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="progress">Receives <see cref="MediaProgress"/> reports on the job's thread, or <see langword="null"/>; frames count the first rung's.</param>
    /// <param name="cancellationToken">Stops the job between frames; the files written stay, and the playlists are not finished.</param>
    /// <returns>How many packets were written, over every rendition.</returns>
    /// <exception cref="UnsupportedFormatException">The input is not a registered container, or has no video track.</exception>
    /// <exception cref="NotSupportedException">No codec in the context encodes video that MP4 holds, or one of the tracks cannot be decoded or held.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-ladder"/>
    /// </example>
    public long Write(string inputPath, Func<string, Stream> open, HlsLadderOptions? options = null, MediaContext? context = null, IProgress<MediaProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputPath);
        ArgumentNullException.ThrowIfNull(open);
        return Run(inputPath, (tracks, packager) => new HlsPackager(open, tracks, null, packager, context), options, context, progress, cancellationToken);
    }

    /// <summary>
    /// Encodes a file to every rung and writes it as HLS in a folder as
    /// <see cref="Write(string, string, HlsLadderOptions?, MediaContext?, IProgress{MediaProgress}?, CancellationToken)"/> does,
    /// awaiting each packet read and the packager's writes; decoding, scaling and encoding run on the thread that resumes the job.
    /// </summary>
    /// <param name="inputPath">The file to encode; its first video track is the source.</param>
    /// <param name="folder">The folder to write, created when needed.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="progress">Receives <see cref="MediaProgress"/> reports, or <see langword="null"/>; frames count the first rung's.</param>
    /// <param name="cancellationToken">Stops the job, also during a read or write; the files written stay, and the playlists are not finished.</param>
    /// <returns>How many packets were written, over every rendition.</returns>
    /// <exception cref="UnsupportedFormatException">The input is not a registered container, or has no video track.</exception>
    /// <exception cref="NotSupportedException">No codec in the context encodes video that MP4 holds, or one of the tracks cannot be decoded or held.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-hls-ladder-async"/>
    /// </example>
    public Task<long> WriteAsync(string inputPath, string folder, HlsLadderOptions? options = null, MediaContext? context = null, IProgress<MediaProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputPath);
        ArgumentNullException.ThrowIfNull(folder);
        return RunAsync(inputPath, (tracks, packager) => new HlsPackager(folder, tracks, null, packager, context), options, context, progress, cancellationToken);
    }

    /// <summary>
    /// Encodes a file to every rung and writes it as HLS through a stream function as
    /// <see cref="Write(string, Func{string, Stream}, HlsLadderOptions?, MediaContext?, IProgress{MediaProgress}?, CancellationToken)"/>
    /// does, awaiting each packet read and the packager's writes: for blob storage from a server, the streams' asynchronous
    /// members are the ones used.
    /// </summary>
    /// <param name="inputPath">The file to encode; its first video track is the source.</param>
    /// <param name="open">Opens a stream to write the named file to.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <param name="progress">Receives <see cref="MediaProgress"/> reports, or <see langword="null"/>; frames count the first rung's.</param>
    /// <param name="cancellationToken">Stops the job, also during a read or write; the files written stay, and the playlists are not finished.</param>
    /// <returns>How many packets were written, over every rendition.</returns>
    /// <exception cref="UnsupportedFormatException">The input is not a registered container, or has no video track.</exception>
    /// <exception cref="NotSupportedException">No codec in the context encodes video that MP4 holds, or one of the tracks cannot be decoded or held.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/VideoPipelines.cs" region="video-hls-ladder-async"/>
    /// </example>
    public Task<long> WriteAsync(string inputPath, Func<string, Stream> open, HlsLadderOptions? options = null, MediaContext? context = null, IProgress<MediaProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputPath);
        ArgumentNullException.ThrowIfNull(open);
        return RunAsync(inputPath, (tracks, packager) => new HlsPackager(open, tracks, null, packager, context), options, context, progress, cancellationToken);
    }

    /// <summary>Picks the video codec: the one asked for, else H.264 when the context has an encoder for it, else VP9, AV1 or any that MP4 holds.</summary>
    internal static VideoCodec PickCodec(VideoCodec? codec, MediaContext context)
    {
        if (codec is not null)
        {
            if (!codec.CanEncode)
            {
                throw new NotSupportedException($"{codec.Name} cannot encode.");
            }

            return codec;
        }

        string[] order = [CodecIds.Avc, CodecIds.Vp9, CodecIds.Av1, CodecIds.Hevc];
        foreach (string id in order)
        {
            if (context.Codecs.FirstOrDefault(c => c.CanEncode && c.CodecId == id) is { } found)
            {
                return found;
            }
        }

        return context.Codecs.FirstOrDefault(c => c.CanEncode && Mp4SampleEntries.Unsupported(new VideoTrackInfo { Number = 1, CodecId = c.CodecId, Kind = TrackKind.Video, TimeBase = new Rational(1, 30), Width = 16, Height = 16 }) is null)
            ?? throw new NotSupportedException("No codec in the context encodes video that MP4 holds.");
    }

    /// <summary>Gets the size a rung scales a source to: the rung's height, the width keeping the shape, both even.</summary>
    internal static Size SizeOf(HlsRung rung, int width, int height)
    {
        int h = Math.Max(2, Math.Min(rung.Height, height) & ~1);
        int w = Math.Max(2, (int)Math.Round((double)width * h / height / 2, MidpointRounding.AwayFromZero) * 2);
        return new Size(w, h);
    }

    private long Run(string inputPath, Func<IReadOnlyList<TrackInfo>, HlsPackagerOptions, HlsPackager> create, HlsLadderOptions? options, MediaContext? context, IProgress<MediaProgress>? progress, CancellationToken cancellationToken)
    {
        options ??= new HlsLadderOptions();
        MediaContext ctx = context ?? MediaContext.Default;
        VideoCodec codec = PickCodec(options.Codec, ctx);
        TimeSpan segment = SegmentOf(options);
        using IDemuxer demuxer = MediaFile.OpenDemuxer(inputPath, ctx);
        VideoTrackInfo source = demuxer.Info.VideoTrack ?? throw ReferenceFollower.NoTrack(demuxer.Info, "The file has no video track.");
        using Job job = new(this, demuxer, source, codec, options, ctx, segment, create, progress, async: false, cancellationToken);
        ValueTask<long> done = job.Run();
        Debug.Assert(done.IsCompleted, "A synchronous run completes at once.");
        return done.GetAwaiter().GetResult();
    }

    private async Task<long> RunAsync(string inputPath, Func<IReadOnlyList<TrackInfo>, HlsPackagerOptions, HlsPackager> create, HlsLadderOptions? options, MediaContext? context, IProgress<MediaProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        options ??= new HlsLadderOptions();
        MediaContext ctx = context ?? MediaContext.Default;
        VideoCodec codec = PickCodec(options.Codec, ctx);
        TimeSpan segment = SegmentOf(options);
        IDemuxer demuxer = await MediaFile.OpenFileAsync(inputPath, ctx, FileOptions.SequentialScan | FileOptions.Asynchronous, keepToken: false, cancellationToken).ConfigureAwait(false);
        await using ConfiguredAsyncDisposable closeDemuxer = demuxer.ConfigureAwait(false);
        VideoTrackInfo source = demuxer.Info.VideoTrack ?? throw ReferenceFollower.NoTrack(demuxer.Info, "The file has no video track.");
        Job job = new(this, demuxer, source, codec, options, ctx, segment, create, progress, async: true, cancellationToken);
        await using ConfiguredAsyncDisposable closeJob = job.ConfigureAwait(false);
        return await job.Run().ConfigureAwait(false);
    }

    private static TimeSpan SegmentOf(HlsLadderOptions options)
    {
        TimeSpan segment = (options.Packager ?? new HlsPackagerOptions()).SegmentDuration;
        return segment > TimeSpan.Zero ? segment : throw new ArgumentOutOfRangeException(nameof(options), "SegmentDuration must be positive.");
    }

    /// <summary>One run of the ladder: the decoders, scalers, encoders and packager, and the loop that feeds them.</summary>
    private sealed class Job : IDisposable, IAsyncDisposable
    {
        // In an asynchronous run: the packets made while the job worked on one input packet, which the run then awaits the packager with.
        private readonly List<EncodedPacket>? _held;
        private readonly IDemuxer _demuxer;
        private readonly VideoTrackInfo _source;
        private readonly VideoCodec _codec;
        private readonly HlsLadderOptions _options;
        private readonly MediaContext _context;
        private readonly Func<IReadOnlyList<TrackInfo>, HlsPackagerOptions, HlsPackager> _create;
        private readonly IProgress<MediaProgress>? _progress;
        private readonly CancellationToken _cancellationToken;
        private readonly IVideoDecoder _decoder;
        private readonly List<Lane> _lanes = [];
        private readonly Dictionary<int, AudioLane> _audio = [];
        private readonly List<TrackInfo> _copied = [];
        private readonly Queue<EncodedPacket> _waiting = [];
        private readonly HashSet<MediaTime> _discard = [];
        private readonly Dictionary<int, int> _numbers = [];
        private readonly Rational _rate;
        private readonly double _segment;
        private HlsPackager? _packager;
        private ProgressReporter? _reporter;
        private double? _lastKey;
        private long _written;

        public Job(HlsLadder ladder, IDemuxer demuxer, VideoTrackInfo source, VideoCodec codec, HlsLadderOptions options, MediaContext context, TimeSpan segment,
            Func<IReadOnlyList<TrackInfo>, HlsPackagerOptions, HlsPackager> create, IProgress<MediaProgress>? progress, bool async, CancellationToken cancellationToken)
        {
            _held = async ? [] : null;
            _demuxer = demuxer;
            _source = source;
            _codec = codec;
            _options = options;
            _context = context;
            _create = create;
            _progress = progress;
            _cancellationToken = cancellationToken;
            _rate = source.FrameRate is { Numerator: > 0, Denominator: > 0 } r ? r : new Rational(30, 1);

            _segment = segment.TotalSeconds;
            List<HlsRung> rungs = [];
            foreach (HlsRung rung in ladder.Rungs)
            {
                if (rung.Height > source.Height)
                {
                    context.Warnings?.Invoke(new MediaWarning("hls-rung-skipped", $"The {rung.Height}p rung is left out: the source is {source.Height} pixels tall, and rungs are never enlarged."));
                    continue;
                }

                rungs.Add(rung);
            }

            if (rungs.Count == 0)
            {
                rungs.Add(ladder.Rungs.MinBy(r => r.Height)! with { Height = source.Height });
            }

            _decoder = VideoCodecs.CreateDecoder(source, new VideoDecoderOptions { Errors = DecodeErrorMode.Skip }, context);
            foreach (HlsRung rung in rungs)
            {
                _lanes.Add(new Lane(rung, SizeOf(rung, source.Width, source.Height)) { Number = _lanes.Count + 1 });
            }

            // The packager's tracks: the rungs, then the audio and subtitle tracks in the input's order.
            foreach (TrackInfo track in demuxer.Tracks)
            {
                if (track is AudioTrackInfo audio)
                {
                    AddAudio(audio);
                }
                else if (track.Kind == TrackKind.Subtitle && SubtitlePackets.IsText(track.CodecId))
                {
                    _copied.Add(track);
                }
                else
                {
                    continue;
                }

                if (_copied.Contains(track) || _audio.ContainsKey(track.Number))
                {
                    _numbers[track.Number] = _lanes.Count + _numbers.Count + 1;
                }
            }
        }

        /// <summary>Runs the ladder: synchronously, when every await completes at once, or awaiting the reads and, after each packet, the writes it made.</summary>
        public async ValueTask<long> Run()
        {
            try
            {
                while ((_held is null ? _demuxer.ReadPacket() : await _demuxer.ReadPacketAsync(_cancellationToken).ConfigureAwait(false)) is { } packet)
                {
                    using (packet)
                    {
                        _cancellationToken.ThrowIfCancellationRequested();
                        if (packet.TrackNumber == _source.Number)
                        {
                            if (packet.IsDiscardable)
                            {
                                _discard.Add(packet.Timestamp);
                            }

                            _decoder.Send(packet);
                            Decoded();
                        }
                        else if (_audio.TryGetValue(packet.TrackNumber, out AudioLane? audio))
                        {
                            audio.Send(packet, Write);
                        }
                        else if (_numbers.TryGetValue(packet.TrackNumber, out int number))
                        {
                            packet.TrackNumber = number;
                            Write(packet);
                        }
                    }

                    if (_held is not null)
                    {
                        await WriteHeld().ConfigureAwait(false);
                    }
                }

                _decoder.Flush();
                Decoded();
                if (_packager is null)
                {
                    throw new NotSupportedException("The video track has no frame that could be decoded.");
                }

                foreach (Lane lane in _lanes)
                {
                    lane.Encoder!.Flush();
                    Drain(lane);
                }

                foreach (AudioLane audio in _audio.Values)
                {
                    audio.Flush(Write);
                }

                if (_held is null)
                {
                    _packager.Finish();
                }
                else
                {
                    await WriteHeld().ConfigureAwait(false);
                    await _packager.FinishAsync(_cancellationToken).ConfigureAwait(false);
                }

                _reporter?.Finish();
                return _written;
            }
            catch (OperationCanceledException)
            {
                _packager?.Abandon();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            HlsPackager? packager = _packager;
            _packager = null;
            Dispose();
            if (packager is not null)
            {
                await packager.DisposeAsync().ConfigureAwait(false);
            }
        }

        /// <summary>Awaits the packager with the packets held since the last call.</summary>
        private async ValueTask WriteHeld()
        {
            if (_held is not { Count: > 0 } held)
            {
                return;
            }

            try
            {
                foreach (EncodedPacket packet in held)
                {
                    await _packager!.WritePacketAsync(packet, _cancellationToken).ConfigureAwait(false);
                    _written++;
                    _reporter?.Written(packet);
                }
            }
            finally
            {
                held.ForEach(p => p.Dispose());
                held.Clear();
            }
        }

        public void Dispose()
        {
            _held?.ForEach(p => p.Dispose());
            _held?.Clear();
            _decoder.Dispose();
            foreach (Lane lane in _lanes)
            {
                lane.Dispose();
            }

            foreach (AudioLane audio in _audio.Values)
            {
                audio.Dispose();
            }

            while (_waiting.TryDequeue(out EncodedPacket? packet))
            {
                packet.Dispose();
            }

            _packager?.Dispose();
        }

        /// <summary>Writes a packet to the packager, or holds it until the packager opens at the first frame.</summary>
        public void Write(EncodedPacket packet)
        {
            if (_packager is null)
            {
                _waiting.Enqueue(packet.Clone());
                return;
            }

            if (_held is not null)
            {
                _held.Add(packet.Clone());
                return;
            }

            _packager.WritePacket(packet);
            _written++;
            _reporter?.Written(packet);
        }

        private void AddAudio(AudioTrackInfo track)
        {
            AudioCodec wanted = _options.Audio ?? AacCodec.Instance;
            if (track.CodecId == wanted.CodecId && Mp4SampleEntries.Unsupported(track) is null)
            {
                _copied.Add(track);
                return;
            }

            if (_context.FindAudioCodec(track) is not { } own || !wanted.CanEncode)
            {
                if (Mp4SampleEntries.Unsupported(track) is null)
                {
                    _copied.Add(track);
                    return;
                }

                _context.Warnings?.Invoke(new MediaWarning("hls-audio-skipped", $"Audio track {track.Number} ({track.CodecId}) is left out: it can be neither encoded in {wanted.Name} nor held in MP4.", track.Number));
                return;
            }

            _audio[track.Number] = new AudioLane(track, own, wanted, _options.AudioBitrate, _context) { Number = _lanes.Count + _numbers.Count + 1 };
        }

        private void Decoded()
        {
            while (_decoder.TryReceive(out YuvVideoFrame? frame))
            {
                using (frame)
                {
                    if (_discard.Count > 0 && _discard.Remove(frame.Timestamp))
                    {
                        continue;
                    }

                    _cancellationToken.ThrowIfCancellationRequested();
                    Encode(frame);
                }
            }
        }

        private void Encode(YuvVideoFrame frame)
        {
            double time = frame.Timestamp.Seconds;
            // A keyframe a segment after the last (a millisecond's grace for rounding): the packager, which cuts half a frame
            // earlier, starts a segment at each, and at no other frame, so every rung is cut at the same frames.
            bool key = _lastKey is not { } last || time - last >= _segment - 0.001;
            if (key)
            {
                _lastKey = time;
            }

            EncodeFrameOptions frameOptions = key ? new EncodeFrameOptions { ForceKeyframe = true } : EncodeFrameOptions.Default;
            ParallelOptions parallel = new() { MaxDegreeOfParallelism = Math.Max(1, Math.Min(_lanes.Count, _context.Egami.MaxParallelism)) };
            Parallel.ForEach(_lanes, parallel, lane =>
            {
                YuvVideoFrame scaled = lane.Scale(frame, _context);
                lane.Encoder ??= _codec.CreateEncoder(EncoderOptions(lane), _context);
                lane.Encoder.Send(scaled, frameOptions);
            });

            if (_packager is null)
            {
                Open();
            }

            foreach (Lane lane in _lanes)
            {
                Drain(lane);
            }
        }

        private VideoEncoderOptions EncoderOptions(Lane lane) => new()
        {
            Width = lane.Size.Width,
            Height = lane.Size.Height,
            FrameRate = _rate,
            RateControl = RateControlMode.Bitrate,
            Bitrate = lane.Rung.Bitrate,
            MaxBitrate = lane.Rung.MaxBitrate,
            Effort = _options.Effort,
            SceneCutKeyframes = false,
            CancellationToken = _cancellationToken,
        };

        /// <summary>Opens the packager once every encoder has seen a frame and knows its track.</summary>
        private void Open()
        {
            List<TrackInfo> tracks = [.. _lanes.Select(lane => lane.Encoder!.Track with { Number = lane.Number })];
            foreach (TrackInfo track in _demuxer.Tracks)
            {
                if (_audio.TryGetValue(track.Number, out AudioLane? audio))
                {
                    tracks.Add(audio.Encoder.Track with { Number = audio.Number, Language = track.Language, Name = track.Name, IsDefault = track.IsDefault, Tags = track.Tags });
                }
                else if (_copied.Contains(track))
                {
                    tracks.Add(track with { Number = _numbers[track.Number] });
                }
            }

            HlsPackagerOptions packager = _options.Packager ?? new HlsPackagerOptions();
            double half = 0.5 * _rate.Denominator / _rate.Numerator;
            _packager = _create(tracks, packager with { SegmentDuration = TimeSpan.FromSeconds(Math.Max(_segment / 2, _segment - half)) });
            if (_progress is not null)
            {
                _reporter = new ProgressReporter(_progress, _demuxer.Info.Duration, tracks.Take(1), null, 0, null);
                _reporter.Start();
            }

            while (_waiting.TryDequeue(out EncodedPacket? packet))
            {
                using (packet)
                {
                    Write(packet);
                }
            }
        }

        private void Drain(Lane lane)
        {
            while (lane.Encoder!.TryReceive(out EncodedPacket? packet))
            {
                using (packet)
                {
                    packet.TrackNumber = lane.Number;
                    Write(packet);
                }
            }
        }
    }

    /// <summary>A rung's scaler and encoder.</summary>
    private sealed class Lane(HlsRung rung, Size size) : IDisposable
    {
        private YuvRaster? _scaled;

        public HlsRung Rung { get; } = rung;

        public Size Size { get; } = size;

        public IVideoEncoder? Encoder { get; set; }

        public int Number { get; set; }

        /// <summary>Scales a frame to the rung's size into a raster kept for the next frame, or gives the frame itself at its own size.</summary>
        public YuvVideoFrame Scale(YuvVideoFrame frame, MediaContext context)
        {
            YuvRaster planes = frame.Raster;
            if (planes.Width == Size.Width && planes.Height == Size.Height)
            {
                return frame;
            }

            if (_scaled is null || _scaled.GetType() != planes.GetType() || _scaled.ChromaFormat != planes.ChromaFormat || _scaled.BitDepth != planes.BitDepth || _scaled.Color != planes.Color)
            {
                _scaled?.Dispose();
                _scaled = planes.BitDepth > 8
                    ? YuvRaster.Create(Size.Width, Size.Height, planes.ChromaFormat, planes.BitDepth, planes.Color, context: context.Egami)
                    : YuvRaster.Create(Size.Width, Size.Height, planes.ChromaFormat, planes.Color, context: context.Egami);
            }

            planes.ResizeTo(_scaled);

            // The frame does not own the raster: it is not disposed, and the raster is reused for the next frame.
            return new YuvVideoFrame(_scaled, frame.Timestamp, frame.Duration, frame.Color) { FieldOrder = frame.FieldOrder };
        }

        public void Dispose()
        {
            Encoder?.Dispose();
            _scaled?.Dispose();
        }
    }
}

/// <summary>An audio track's decoder and encoder: the track is encoded once for every variant.</summary>
internal sealed class AudioLane : IDisposable
{
    private readonly IAudioDecoder _decoder;

    public AudioLane(AudioTrackInfo track, AudioCodec own, AudioCodec output, int? bitrate, MediaContext context)
    {
        _decoder = own.CreateDecoder(track, new AudioDecoderOptions { Errors = DecodeErrorMode.Conceal }, context);
        try
        {
            Encoder = output.CreateEncoder(
                new AudioEncoderOptions
                {
                    SampleRate = track.CodecId == CodecIds.Opus ? 48000 : track.SampleRate,
                    Layout = track.EffectiveLayout,
                    BitsPerSample = 16,
                    Aac = bitrate is { } b ? new AacEncoderOptions { Bitrate = b } : null,
                },
                context);
        }
        catch
        {
            _decoder.Dispose();
            throw;
        }
    }

    public IAudioEncoder Encoder { get; }

    public int Number { get; init; }

    /// <summary>Decodes a packet and encodes what comes out, handing the packets to <paramref name="write"/>.</summary>
    public void Send(EncodedPacket packet, Action<EncodedPacket> write)
    {
        _decoder.Send(packet);
        Drain(write);
    }

    public void Flush(Action<EncodedPacket> write)
    {
        _decoder.Flush();
        Drain(write);
        Encoder.Flush();
        Encoded(write);
    }

    public void Dispose()
    {
        _decoder.Dispose();
        Encoder.Dispose();
    }

    private void Drain(Action<EncodedPacket> write)
    {
        while (_decoder.TryReceive(out AudioFrame? frame))
        {
            using (frame)
            {
                // The codec's priming (samples before time zero) is dropped: the encoder adds its own.
                if (frame.Timestamp < MediaTime.Zero)
                {
                    long skip = -frame.Timestamp.Rescale(new Rational(1, frame.SampleRate)).Ticks;
                    if (skip >= frame.SampleCount)
                    {
                        continue;
                    }

                    frame.Trim((int)skip, frame.SampleCount - (int)skip);
                }

                Encoder.Send(frame);
            }
        }

        Encoded(write);
    }

    private void Encoded(Action<EncodedPacket> write)
    {
        while (Encoder.TryReceive(out EncodedPacket? packet))
        {
            using (packet)
            {
                packet.TrackNumber = Number;
                write(packet);
            }
        }
    }
}

/// <summary>A rung of an <see cref="HlsLadder"/>: a picture height and the bitrate to encode it at.</summary>
/// <param name="Height">The picture height in pixels; the width follows the source's shape. Both are rounded down to even.</param>
/// <param name="Bitrate">The average bitrate in bits per second.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-ladder"/>
/// </example>
public sealed record HlsRung(int Height, long Bitrate)
{
    /// <summary>Gets the picture height in pixels, at least 2.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 2.</exception>
    public int Height { get; init; } = Height >= 2 ? Height : throw new ArgumentOutOfRangeException(nameof(Height), Height, "A rung is at least 2 pixels tall.");

    /// <summary>Gets the average bitrate in bits per second, more than 0.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is 0 or less.</exception>
    public long Bitrate { get; init; } = Bitrate > 0 ? Bitrate : throw new ArgumentOutOfRangeException(nameof(Bitrate), Bitrate, "A rung's bitrate is more than 0.");

    /// <summary>Gets the highest bitrate over one second, or <see langword="null"/> for the encoder's default (twice <see cref="Bitrate"/>).</summary>
    public long? MaxBitrate { get; init; }
}

/// <summary>How <see cref="HlsLadder"/> encodes and packages.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-ladder"/>
/// </example>
public sealed record HlsLadderOptions
{
    /// <summary>
    /// Gets the video codec, or <see langword="null"/> (the default) for H.264 when the context has its encoder (the
    /// Egami.Video.H264 package), else VP9, AV1 or HEVC, whichever the context encodes first.
    /// </summary>
    public VideoCodec? Codec { get; init; }

    /// <summary>Gets how hard the encoders work, 0 to 10, or <see langword="null"/> for the codec's default.</summary>
    public int? Effort { get; init; }

    /// <summary>Gets the audio codec, or <see langword="null"/> (the default) for AAC. A track already in it is copied; one that cannot be decoded is copied if MP4 holds it.</summary>
    public AudioCodec? Audio { get; init; }

    /// <summary>Gets the AAC bitrate in bits per second, or <see langword="null"/> for the encoder's default.</summary>
    public int? AudioBitrate { get; init; }

    /// <summary>Gets how the renditions are cut and written, or <see langword="null"/> for the defaults: 6-second VOD segments.</summary>
    public HlsPackagerOptions? Packager { get; init; }
}
