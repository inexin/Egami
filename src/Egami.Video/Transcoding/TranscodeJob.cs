using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;

using Egami.Colors;
using Egami.Metadata;
using Egami.Operations;
using Egami.Pixels;
using Egami.Video.Audio;
using Egami.Video.Audio.Codecs;
using Egami.Video.Codecs;
using Egami.Video.Containers;
using Egami.Video.Containers.Matroska;
using Egami.Video.Containers.Mp4;

namespace Egami.Video.Transcoding;

/// <summary>
/// The job behind <see cref="MediaFile.Transcode(Stream, IReadOnlyList{TranscodeOutput}, TranscodeOptions?, MediaContext?, bool, CancellationToken)"/>:
/// one demux and one video decode; each frame tone mapped and turned at most once, scaled once per distinct size and handed to
/// every output; the audio copied, or decoded once and encoded once per codec, with the packets fanned out.
/// </summary>
[SuppressMessage("Reliability", "CA1001", Justification = "The read counter owns nothing; Close disposes the input it wraps.")]
internal sealed class TranscodeJob
{
    /// <summary>The track number the audio has in every output; the writer numbers the video after it.</summary>
    private const int AudioNumber = 1;

    /// <summary>The rate Opus always decodes at, whatever rate its header says the source had.</summary>
    private const int OpusDecodeRate = 48000;

    private readonly Stream _input;
    private readonly bool _leaveOpen;
    private readonly TranscodeOutput[] _outputs;
    private readonly ContainerFormat?[] _formats;
    private readonly TranscodeOptions _options;
    private readonly MediaContext _context;
    private readonly JobStream? _counted;
    private readonly long _inputLength;
    private bool _closed;

    private TranscodeJob(Stream input, bool leaveOpen, TranscodeOutput[] outputs, ContainerFormat?[] formats, TranscodeOptions options, MediaContext context)
    {
        (_input, _leaveOpen, _outputs, _formats, _options, _context) = (input, leaveOpen, outputs, formats, options, context);
        if (options.Progress is not null)
        {
            _inputLength = input.CanSeek ? Math.Max(0, input.Length - input.Position) : 0;
            _counted = new JobStream(input);
        }
    }

    /// <summary>Gets the stream to open the input from: the input, or a wrapper that counts what is read for progress.</summary>
    public Stream Source => (Stream?)_counted ?? _input;

    /// <summary>Checks the outputs and makes the job, which then owns the streams.</summary>
    public static TranscodeJob Prepare(Stream input, bool leaveOpen, IReadOnlyList<TranscodeOutput> outputs, TranscodeOptions options, MediaContext context)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        if (outputs.Count == 0)
        {
            throw new ArgumentException("Give at least one output.", nameof(outputs));
        }

        Rational defaultRate = new VideoWriterOptions().FrameRate;
        ContainerFormat?[] formats = new ContainerFormat?[outputs.Count];
        for (int i = 0; i < outputs.Count; i++)
        {
            TranscodeOutput output = outputs[i] ?? throw new ArgumentException($"Output {i} is null.", nameof(outputs));
            ArgumentOutOfRangeException.ThrowIfLessThan(output.DivisibleBy, 1, nameof(outputs));
            if (output.MaxWidth < output.DivisibleBy || output.MaxHeight < output.DivisibleBy)
            {
                throw new ArgumentOutOfRangeException(nameof(outputs), $"Output {i}'s MaxWidth and MaxHeight must be at least its DivisibleBy, {output.DivisibleBy}.");
            }

            if (output.Kind != TranscodeOutputKind.Video)
            {
                continue;
            }

            if (output.VideoOptions.FrameRate != defaultRate)
            {
                throw new ArgumentException($"Output {i} sets VideoWriterOptions.FrameRate; leave it unset, as Transcode keeps the source's timestamps.", nameof(outputs));
            }

            formats[i] = context.FindContainer(output.Format) is { CanMux: true } format
                ? format
                : throw new UnsupportedFormatException($"No registered container writes '{output.Format}'.");
        }

        return new TranscodeJob(input, leaveOpen, [.. outputs], formats, options, context);
    }

    /// <summary>Closes the input and the outputs that are not left open. Called once.</summary>
    public void Close()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        if (!_leaveOpen)
        {
            _input.Dispose();
        }

        foreach (TranscodeOutput output in _outputs)
        {
            if (!output.LeaveOpen)
            {
                output.Output.Dispose();
            }
        }
    }

    /// <summary>Runs the job on an open demuxer, which it disposes, and closes the streams.</summary>
    public TranscodeResult Run(IDemuxer demuxer, CancellationToken cancellationToken)
    {
        try
        {
            using Execution run = new(this, demuxer, async: false, cancellationToken);
            ValueTask<TranscodeResult> done = run.Execute();
            Debug.Assert(done.IsCompleted, "A synchronous run completes at once.");
            return done.GetAwaiter().GetResult();
        }
        finally
        {
            demuxer.Dispose();
            Close();
        }
    }

    /// <summary>
    /// Runs the job as <see cref="Run"/> does, awaiting the packet reads and the outputs' writes; decoding, scaling and
    /// encoding stay on the thread that resumes the job.
    /// </summary>
    public async Task<TranscodeResult> RunAsync(IDemuxer demuxer, CancellationToken cancellationToken)
    {
        try
        {
            Execution run = new(this, demuxer, async: true, cancellationToken);
            try
            {
                return await run.Execute().ConfigureAwait(false);
            }
            finally
            {
                await run.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            await demuxer.DisposeAsync().ConfigureAwait(false);
            await CloseAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Closes the streams as <see cref="Close"/> does, awaiting their release.</summary>
    private async ValueTask CloseAsync()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        if (!_leaveOpen)
        {
            await _input.DisposeAsync().ConfigureAwait(false);
        }

        foreach (TranscodeOutput output in _outputs)
        {
            if (!output.LeaveOpen)
            {
                await output.Output.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Whether a container's browsers play an audio codec copied into it, or <see langword="null"/> where browsers play no such files and anything is copied.</summary>
    private static bool? BrowserPlays(ContainerFormat format, string codecId) => Family(format) switch
    {
        Container.Mp4 => codecId is CodecIds.Aac or CodecIds.Mp3,
        Container.WebM => codecId is CodecIds.Opus or CodecIds.Vorbis,
        _ => null,
    };

    /// <summary>The codec a container's audio is encoded in when none is named: AAC in MP4 and QuickTime, Opus in WebM, FLAC elsewhere.</summary>
    private static AudioCodec UsualCodec(ContainerFormat format) => Family(format) switch
    {
        Container.Mp4 => AacCodec.Instance,
        Container.WebM => OpusCodec.Instance,
        _ => FlacCodec.Instance,
    };

    private static Container Family(ContainerFormat format) => format switch
    {
        Mp4Format or MovFormat => Container.Mp4,
        MatroskaFormat { Name: "WebM" } => Container.WebM,
        _ => Container.Other,
    };

    private enum Container
    {
        Mp4,
        WebM,
        Other,
    }

    /// <summary>What one output does with each frame.</summary>
    private sealed class Plan
    {
        public required TranscodeOutput Output { get; init; }

        public required JobStream Sink { get; init; }

        public required int Width { get; init; }

        public required int Height { get; init; }

        /// <summary>Whether the frames are turned upright for this output.</summary>
        public required bool Upright { get; init; }

        public ImageOrientation Flag { get; init; } = ImageOrientation.Normal;

        public AudioTrackInfo? AudioTrack { get; init; }

        public bool CopiesAudio { get; init; }

        public IAudioEncoder? Encoder { get; init; }

        public VideoWriter? Writer { get; set; }

        public LastReport Report { get; } = new();

        public bool StillDone { get; set; }

        /// <summary>In an asynchronous run: the still picture encoded, for the run to await writing.</summary>
        public MemoryStream? Still { get; set; }
    }

    /// <summary>Keeps a writer's latest report, for its packet count.</summary>
    private sealed class LastReport : IProgress<MediaProgress>
    {
        public MediaProgress Value { get; private set; }

        public void Report(MediaProgress value) => Value = value;
    }

    /// <summary>One run of the job.</summary>
    private sealed class Execution : IDisposable
    {
        private readonly TranscodeJob _job;
        private readonly IDemuxer _demuxer;
        private readonly bool _async;
        private readonly CancellationToken _cancellationToken;
        private readonly MediaContext _context;
        private readonly List<Plan> _plans = [];
        private readonly Dictionary<(bool Toned, bool Upright, int Width, int Height, ResampleFilter Filter), YuvRaster> _sized = [];
        private readonly List<(IAudioEncoder Encoder, List<Plan> Plans)> _encoders = [];
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private VideoTrackInfo _video = null!;
        private AudioTrackInfo? _audio;
        private ImageOrientation _orientation;
        private IVideoDecoder? _decoder;
        private IAudioDecoder? _audioDecoder;
        private YuvVideoFrame? _held;
        private long _decoded;
        private MediaTime _position = MediaTime.Zero;
        private long _nextReport;
        private double _fraction;
        private bool _finished;

        public Execution(TranscodeJob job, IDemuxer demuxer, bool async, CancellationToken cancellationToken)
        {
            (_job, _demuxer, _async, _cancellationToken, _context) = (job, demuxer, async, cancellationToken, job._context);
        }

        /// <summary>
        /// Runs the job: synchronously, when every await completes at once, or awaiting the packet reads and, after each packet,
        /// the writes its outputs held.
        /// </summary>
        public async ValueTask<TranscodeResult> Execute()
        {
            _cancellationToken.ThrowIfCancellationRequested();
            MediaInfo info = _demuxer.Info;
            ReferenceFollower.ThrowIfUnresolved(info);
            Func<TrackInfo, bool> pass = _job._options.Tracks ?? (_ => true);
            _video = info.Tracks.OfType<VideoTrackInfo>().FirstOrDefault(t => pass(t)) ?? throw new InvalidDataException("The input has no video track to transcode.");
            _audio = _job._options.Audio == TranscodeAudio.Drop ? null : info.Tracks.OfType<AudioTrackInfo>().FirstOrDefault(t => pass(t));
            _orientation = _video.Orientation == ImageOrientation.Unknown ? ImageOrientation.Normal : _video.Orientation;
            Prepare(info);
            Report(final: false, force: true);

            _decoder = VideoCodecs.CreateDecoder(_video, context: _context);
            if (_async)
            {
                foreach (Plan plan in _plans)
                {
                    plan.Writer?.Hold();
                }
            }

            while ((_async ? await _demuxer.ReadPacketAsync(_cancellationToken).ConfigureAwait(false) : _demuxer.ReadPacket()) is { } packet)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (packet.TrackNumber == _video.Number)
                {
                    using (packet)
                    {
                        _decoder.Send(packet);
                    }

                    ReceiveFrames();
                }
                else if (packet.TrackNumber == _audio?.Number)
                {
                    Audio(packet);
                }
                else
                {
                    packet.Dispose();
                }

                if (_async)
                {
                    await WriteHeld().ConfigureAwait(false);
                }
            }

            _decoder.Flush();
            ReceiveFrames();
            FinishAudio();
            FinishStills();
            foreach (Plan plan in _plans)
            {
                if (!_async)
                {
                    plan.Writer?.Finish();
                    continue;
                }

                await WriteHeld(plan).ConfigureAwait(false);
                if (plan.Writer is { } writer)
                {
                    await writer.FinishAsync(_cancellationToken).ConfigureAwait(false);
                }
            }

            _finished = true;
            Report(final: true, force: true);
            return new TranscodeResult { Input = info, Outputs = [.. _plans.Select(Result)], FramesDecoded = _decoded };
        }

        /// <summary>Awaits the writes every output held while the run worked on a packet.</summary>
        private async ValueTask WriteHeld()
        {
            foreach (Plan plan in _plans)
            {
                await WriteHeld(plan).ConfigureAwait(false);
            }
        }

        private async ValueTask WriteHeld(Plan plan)
        {
            if (plan.Writer is { } writer)
            {
                await writer.WriteHeldAsync(_cancellationToken).ConfigureAwait(false);
            }

            if (plan.Still is { } still)
            {
                plan.Still = null;
                using (still)
                {
                    await plan.Sink.WriteAsync(still.GetBuffer().AsMemory(0, (int)still.Length), _cancellationToken).ConfigureAwait(false);
                }

                await plan.Sink.FlushAsync(_cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Releases everything the run holds as <see cref="Dispose"/> does, closing the writers' containers asynchronously.</summary>
        public async ValueTask DisposeAsync()
        {
            if (!_finished)
            {
                foreach (Plan plan in _plans)
                {
                    plan.Sink.Abandon();
                }
            }

            foreach (Plan plan in _plans)
            {
                plan.Still?.Dispose();
                if (plan.Writer is { } writer)
                {
                    plan.Writer = null;
                    try
                    {
                        await writer.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception) when (!_finished)
                    {
                        // The job's own exception is the one to report.
                    }
                }
            }

            Dispose();
        }

        /// <summary>
        /// Releases everything the run holds. A run that did not finish leaves no finished output: every sink refuses further
        /// writes first, so no writer completes a truncated file, and the job's own exception is the one the caller sees. Each
        /// item is released on its own, so one that throws does not keep the others.
        /// </summary>
        public void Dispose()
        {
            if (!_finished)
            {
                foreach (Plan plan in _plans)
                {
                    plan.Sink.Abandon();
                }
            }

            Exception? error = null;
            Release(_held);
            foreach (Plan plan in _plans)
            {
                Release(plan.Writer);
            }

            foreach ((IAudioEncoder encoder, _) in _encoders)
            {
                Release(encoder);
            }

            Release(_audioDecoder);
            Release(_decoder);
            foreach (YuvRaster raster in _sized.Values)
            {
                Release(raster);
            }

            // After a failure the job's exception is already on its way; only a finished run reports a failed release.
            if (error is not null && _finished)
            {
                ExceptionDispatchInfo.Throw(error);
            }

            void Release(IDisposable? item)
            {
                try
                {
                    item?.Dispose();
                }
                catch (Exception e)
                {
                    error ??= e;
                }
            }
        }

        private static TranscodeOutputResult Result(Plan plan) => plan.Writer is { } writer
            ? new TranscodeOutputResult
            {
                Kind = TranscodeOutputKind.Video,
                Width = plan.Width,
                Height = plan.Height,
                Frames = writer.FrameCount,
                Packets = plan.Report.Value.Packets,
                BytesWritten = plan.Sink.BytesWritten,
                Orientation = plan.Flag,
                Tracks = writer.Track is { } track ? plan.AudioTrack is { } audio ? [audio, track] : [track] : [],
            }
            : new TranscodeOutputResult
            {
                Kind = TranscodeOutputKind.Still,
                Width = plan.Width,
                Height = plan.Height,
                Frames = plan.StillDone ? 1 : 0,
                BytesWritten = plan.Sink.BytesWritten,
            };

        /// <summary>Works out each output's size, orientation and audio, and creates the writers and audio encoders.</summary>
        private void Prepare(MediaInfo info)
        {
            bool turned = _orientation != ImageOrientation.Normal;
            bool transposed = _orientation >= ImageOrientation.Transpose;
            Size shown = transposed ? new Size(_video.Height, _video.Width) : new Size(_video.Width, _video.Height);
            AudioCodec? sourceCodec = _audio is null ? null : _context.FindAudioCodec(_audio);
            for (int i = 0; i < _job._outputs.Length; i++)
            {
                TranscodeOutput output = _job._outputs[i];
                Size fit = YuvRaster.FitSize(shown, output.MaxWidth ?? int.MaxValue, output.MaxHeight ?? int.MaxValue, enlarge: false, output.DivisibleBy);
                JobStream sink = new(output.Output);
                if (output.Kind == TranscodeOutputKind.Still)
                {
                    _plans.Add(new Plan { Output = output, Sink = sink, Width = fit.Width, Height = fit.Height, Upright = turned });
                    continue;
                }

                ContainerFormat format = _job._formats[i]!;
                bool flag = turned && _job._options.Orientation == TranscodeOrientation.Flag && Family(format) == Container.Mp4;
                Size coded = flag && transposed ? new Size(fit.Height, fit.Width) : fit;
                (AudioTrackInfo? track, bool copies, IAudioEncoder? encoder) = AudioFor(format, sourceCodec);
                Plan plan = new()
                {
                    Output = output,
                    Sink = sink,
                    Width = coded.Width,
                    Height = coded.Height,
                    Upright = turned && !flag,
                    Flag = flag ? _orientation : ImageOrientation.Normal,
                    AudioTrack = track,
                    CopiesAudio = copies,
                    Encoder = encoder,
                };
                _plans.Add(plan);
                if (encoder is not null)
                {
                    _encoders.Find(e => e.Encoder == encoder).Plans.Add(plan);
                }

                VideoWriterOptions options = output.VideoOptions with
                {
                    FrameRate = _video.FrameRate is { Numerator: > 0 } rate ? rate : new Rational(30, 1),
                    OtherTracks = track is null ? [] : [track],
                    AudioCodec = null,
                    Orientation = plan.Flag,
                    Progress = plan.Report,
                    Duration = info.Duration,
                    CancellationToken = _cancellationToken,
                };
                plan.Writer = VideoWriter.Create(sink, output.Format, options, _context, leaveOpen: true);
            }
        }

        /// <summary>Picks what a video output in <paramref name="format"/> does with the audio, making a shared encoder when it encodes.</summary>
        private (AudioTrackInfo? Track, bool Copies, IAudioEncoder? Encoder) AudioFor(ContainerFormat format, AudioCodec? sourceCodec)
        {
            if (_audio is not { } audio)
            {
                return (null, false, null);
            }

            AudioCodec? target = _job._options.Audio switch
            {
                TranscodeAudio.Encode => _job._options.AudioCodec ?? UsualCodec(format),
                TranscodeAudio.BrowserSafe when BrowserPlays(format, audio.CodecId) == false => UsualCodec(format),
                _ => null,
            };
            if (target is null)
            {
                return (audio with { Number = AudioNumber }, true, null);
            }

            if (!target.CanEncode)
            {
                throw new NotSupportedException($"{target.Name} cannot encode.");
            }

            foreach ((IAudioEncoder existing, _) in _encoders)
            {
                if (existing.Track.CodecId == target.CodecId)
                {
                    return (Numbered(existing.Track), false, existing);
                }
            }

            _audioDecoder ??= (sourceCodec ?? throw new NotSupportedException($"No registered codec decodes the {audio.CodecId} audio."))
                .CreateDecoder(audio, new AudioDecoderOptions { Errors = DecodeErrorMode.Conceal }, _context);
            IAudioEncoder encoder = target.CreateEncoder(
                new AudioEncoderOptions
                {
                    SampleRate = audio.CodecId == CodecIds.Opus ? OpusDecodeRate : audio.SampleRate,
                    Layout = audio.EffectiveLayout,
                    BitsPerSample = target.CodecId == CodecIds.PcmFloat ? 32 : audio.BitsPerSample is > 0 and <= 32 && audio.CodecId != CodecIds.PcmFloat ? audio.BitsPerSample : target.CodecId == CodecIds.Flac ? 24 : 16,
                    Level = _job._options.AudioLevel,
                },
                _context);
            _encoders.Add((encoder, []));
            return (Numbered(encoder.Track), false, encoder);

            AudioTrackInfo Numbered(AudioTrackInfo track) =>
                track with { Number = AudioNumber, Language = audio.Language, Name = audio.Name, IsDefault = audio.IsDefault, Tags = audio.Tags };
        }

        private void Audio(EncodedPacket packet)
        {
            using (packet)
            {
                if (_audioDecoder is not null)
                {
                    _audioDecoder.Send(packet);
                    DrainAudio();
                }

                packet.TrackNumber = AudioNumber;
                foreach (Plan plan in _plans)
                {
                    if (plan.CopiesAudio)
                    {
                        plan.Writer!.WritePacket(packet);
                    }
                }
            }
        }

        private void DrainAudio()
        {
            while (_audioDecoder!.TryReceive(out AudioFrame? frame))
            {
                using (frame)
                {
                    if (!TrimBeforeZero(frame))
                    {
                        continue;
                    }

                    foreach ((IAudioEncoder encoder, _) in _encoders)
                    {
                        encoder.Send(frame);
                    }
                }
            }

            DrainEncoders();
        }

        private void DrainEncoders()
        {
            foreach ((IAudioEncoder encoder, List<Plan> plans) in _encoders)
            {
                while (encoder.TryReceive(out EncodedPacket? packet))
                {
                    using (packet)
                    {
                        packet.TrackNumber = AudioNumber;
                        foreach (Plan plan in plans)
                        {
                            plan.Writer!.WritePacket(packet);
                        }
                    }
                }
            }
        }

        private void FinishAudio()
        {
            if (_audioDecoder is null)
            {
                return;
            }

            _audioDecoder.Flush();
            DrainAudio();
            foreach ((IAudioEncoder encoder, _) in _encoders)
            {
                encoder.Flush();
            }

            DrainEncoders();
        }

        /// <summary>
        /// Drops the codec's priming delay (samples before time zero, such as AAC's in an MP4 edit list), as the other jobs do:
        /// the new encoder adds its own. False when the whole frame is priming.
        /// </summary>
        private static bool TrimBeforeZero(AudioFrame frame)
        {
            if (frame.Timestamp >= MediaTime.Zero)
            {
                return true;
            }

            long skip = -frame.Timestamp.Rescale(new Rational(1, frame.SampleRate)).Ticks;
            if (skip >= frame.SampleCount)
            {
                return false;
            }

            frame.Trim((int)skip, frame.SampleCount - (int)skip);
            return true;
        }

        private void ReceiveFrames()
        {
            while (_decoder!.TryReceive(out YuvVideoFrame? frame))
            {
                _decoded++;
                _position = frame.Timestamp;
                try
                {
                    Frame(frame, last: false);
                }
                catch
                {
                    frame.Dispose();
                    throw;
                }

                // A still past the end of the video is taken from the last frame, so the latest is held while one waits.
                _held?.Dispose();
                _held = null;
                if (_plans.Any(p => p.Writer is null && !p.StillDone))
                {
                    _held = frame;
                }
                else
                {
                    frame.Dispose();
                }

                Report(final: false, force: false);
            }
        }

        private void FinishStills()
        {
            if (_held is { } last)
            {
                Frame(last, last: true);
            }
        }

        /// <summary>Hands one frame to every output: tone mapped and turned at most once, scaled once per distinct size.</summary>
        private void Frame(YuvVideoFrame frame, bool last)
        {
            YuvRaster planes = frame.Raster;
            ColorCodePoints? color = frame.Color ?? _video.Color;
            bool hdr = color is { TransferCharacteristics: 16 or 18 };
            YuvRaster? toned = null, tonedUpright = null, upright = null;
            try
            {
                foreach (Plan plan in _plans)
                {
                    bool still = plan.Writer is null;
                    if (still ? plan.StillDone || (!last && frame.Timestamp < plan.Output.StillAt) : last)
                    {
                        continue;
                    }

                    // Stills are always SDR images; video is tone mapped as the options say.
                    bool tone = hdr && (still || _job._options.ToneMapHdr);
                    YuvRaster source = tone ? toned ??= planes.ToneMap(color, frame.Hdr ?? _video.Hdr) : planes;
                    if (plan.Upright)
                    {
                        source = tone ? tonedUpright ??= source.AutoOrient(_orientation) : upright ??= source.AutoOrient(_orientation);
                    }

                    YuvRaster sized = Sized(source, plan, tone);
                    if (still)
                    {
                        SaveStill(plan, sized, _async);
                    }
                    else
                    {
                        plan.Writer!.WriteFrame(sized, frame.Timestamp);
                    }
                }
            }
            finally
            {
                upright?.Dispose();
                tonedUpright?.Dispose();
                toned?.Dispose();
            }
        }

        /// <summary>Scales planes to an output's size into a raster kept per size and reused, or returns them when they fit.</summary>
        private YuvRaster Sized(YuvRaster source, Plan plan, bool toned)
        {
            if (source.Width == plan.Width && source.Height == plan.Height)
            {
                return source;
            }

            (bool, bool, int, int, ResampleFilter) key = (toned, plan.Upright, plan.Width, plan.Height, plan.Output.Filter);
            if (_sized.TryGetValue(key, out YuvRaster? target)
                && target.GetType() == source.GetType() && target.ChromaFormat == source.ChromaFormat && target.BitDepth == source.BitDepth && target.Color == source.Color && target.HasAlpha == source.HasAlpha)
            {
                source.ResizeTo(target, plan.Output.Filter);
                return target;
            }

            target?.Dispose();
            target = source.Resize(plan.Width, plan.Height, plan.Output.Filter);
            _sized[key] = target;
            return target;
        }

        private static void SaveStill(Plan plan, YuvRaster planes, bool async)
        {
            using Raster<Rgb8> picture = planes.ToRaster<Rgb8>();
            if (async)
            {
                // Encoded here; the run awaits writing it.
                MemoryStream still = new();
                picture.Save(still, plan.Output.Format);
                plan.Still = still;
            }
            else
            {
                picture.Save(plan.Sink, plan.Output.Format);
                plan.Sink.Flush();
            }

            plan.StillDone = true;
        }

        /// <summary>Reports the whole job: on the first and last call, and at most every 250 ms between.</summary>
        private void Report(bool final, bool force)
        {
            if (_job._options.Progress is not { } progress)
            {
                return;
            }

            long now = _clock.ElapsedMilliseconds;
            if (!force && now < _nextReport)
            {
                return;
            }

            _nextReport = now + 250;
            MediaTime? duration = _demuxer.Info.Duration is { Ticks: > 0 } d ? d : null;
            long read = _job._counted?.BytesRead ?? 0;
            double? fraction = final ? 1
                : duration is { } total ? _position.Seconds / total.Seconds
                : _job._inputLength > 0 ? (double)read / _job._inputLength
                : null;
            if (fraction is { } f)
            {
                _fraction = Math.Max(_fraction, Math.Clamp(f, 0, 1));
                fraction = _fraction;
            }

            TimeSpan elapsed = _clock.Elapsed;
            progress.Report(new MediaProgress
            {
                Position = _position,
                Duration = duration,
                Fraction = fraction,
                Frames = _decoded,
                Packets = _plans.Sum(p => p.Report.Value.Packets),
                BytesRead = read,
                BytesWritten = _plans.Sum(p => p.Sink.BytesWritten),
                Elapsed = elapsed,
                Speed = elapsed > TimeSpan.Zero ? _position.Seconds / elapsed.TotalSeconds : null,
                IsFinal = final,
            });
        }
    }
}
