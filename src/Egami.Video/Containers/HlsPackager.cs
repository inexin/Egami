using System.Text;

using Egami.Video.Containers.Mp4;
using Egami.Video.Subtitles;

namespace Egami.Video.Containers;

/// <summary>
/// Writes several renditions of one presentation as HLS (draft-pantos-hls-rfc8216bis-22): each video track a variant, each audio
/// track an alternative audio rendition and each text subtitle track a WebVTT subtitle rendition, with one multivariant playlist
/// that lists them with their BANDWIDTH, AVERAGE-BANDWIDTH, CODECS, RESOLUTION and FRAME-RATE. Feed it the packets of every
/// rendition, as from a bitrate ladder (<see cref="HlsLadder"/> encodes one).
/// </summary>
/// <remarks>
/// <para>
/// Each rendition goes in a folder of its own, cut into fMP4 (CMAF) segments as <see cref="Mp4SegmentWriter"/> cuts them: a video
/// variant in one named after its height (720p, and 720p-2 for a second of that height), an audio rendition in audio-<i>language</i>
/// (audio when the track has no language), each with its playlist, init segment and segments (720p/video1.m3u8,
/// 720p/video1-init.mp4, 720p/video1-00001.m4s); the subtitle renditions go in subtitles. The multivariant playlist,
/// <see cref="HlsPackagerOptions.MasterName"/>, is at the top.
/// </para>
/// <para>
/// Audio renditions with the same codec form one group (GROUP-ID "audio"; with several codecs, one group each, such as
/// "audio-mp4a.40.2"), and each video variant is listed once with each group. Every
/// <see cref="HlsPackagerOptions.Hls"/> option applies to every rendition. Players switch variants at segment boundaries, so the
/// video variants should have keyframes at the same times: when their segments start at different times the packager gives an
/// <c>hls-variants-misaligned</c> warning as it finishes.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-packager"/>
/// </example>
public sealed class HlsPackager : IMuxer
{
    private const string SubtitleFolder = "subtitles";

    private readonly Func<string, Stream> _open;
    private readonly HlsPackagerOptions _options;
    private readonly HlsWriteOptions _hls;
    private readonly MediaContext _context;
    private readonly List<Rendition> _renditions = [];
    private readonly Dictionary<int, Rendition> _byTrack = [];
    private readonly MuxSpools _spools = new(direct: true);
    private bool _masterWritten;
    private bool _finished;
    private bool _broken;

    /// <summary>Creates a packager that puts its files in a folder, and a folder in it for each rendition; files there with the same names are replaced.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="tracks">The tracks: video variants, audio renditions and text subtitles.</param>
    /// <param name="metadata">The tags and cover art for the init segments, or <see langword="null"/> for none.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <exception cref="NotSupportedException">A track is not video, audio or text subtitles, there is no video or audio track, or MP4 cannot hold a track's codec.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-packager"/>
    /// </example>
    public HlsPackager(string folder, IReadOnlyList<TrackInfo> tracks, MediaMetadata? metadata = null, HlsPackagerOptions? options = null, MediaContext? context = null)
        : this(Mp4SegmentWriter.InFolder(folder), tracks, metadata, options, context, folder)
    {
    }

    /// <summary>
    /// Creates a packager that asks <paramref name="open"/> for a stream for each file it writes, by its path under the
    /// presentation's root ("720p/video1-00001.m4s"), as for blob storage; it writes the whole file and disposes the stream.
    /// </summary>
    /// <param name="open">Opens a stream to write the named file to.</param>
    /// <param name="tracks">The tracks: video variants, audio renditions and text subtitles.</param>
    /// <param name="metadata">The tags and cover art for the init segments, or <see langword="null"/> for none.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <exception cref="NotSupportedException">A track is not video, audio or text subtitles, there is no video or audio track, or MP4 cannot hold a track's codec.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-packager"/>
    /// </example>
    public HlsPackager(Func<string, Stream> open, IReadOnlyList<TrackInfo> tracks, MediaMetadata? metadata = null, HlsPackagerOptions? options = null, MediaContext? context = null)
        : this(open, tracks, metadata, options, context, null)
    {
    }

    private HlsPackager(Func<string, Stream> open, IReadOnlyList<TrackInfo> tracks, MediaMetadata? metadata, HlsPackagerOptions? options, MediaContext? context, string? folder)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(tracks);
        _options = options ?? new HlsPackagerOptions();
        _hls = _options.Hls ?? new HlsWriteOptions();
        HlsStreamWriter.Check(_hls, SegmentPlaylists.Hls);
        if (_options.SegmentDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "SegmentDuration must be positive.");
        }

        if (string.IsNullOrWhiteSpace(_options.MasterName) || _options.MasterName.IndexOfAny(['/', '\\']) >= 0)
        {
            throw new ArgumentException("MasterName must be a file name.", nameof(options));
        }

        if (tracks.Count == 0 || tracks.Count > 1000)
        {
            throw new NotSupportedException("The packager holds 1 to 1000 tracks.");
        }

        List<TrackInfo> media = [], subtitles = [];
        HashSet<int> numbers = [];
        foreach (TrackInfo track in tracks)
        {
            ArgumentNullException.ThrowIfNull(track, nameof(tracks));
            if (!numbers.Add(track.Number))
            {
                throw new ArgumentException($"Track number {track.Number} appears twice.", nameof(tracks));
            }

            if (track.Kind == TrackKind.Subtitle && SubtitlePackets.IsText(track.CodecId))
            {
                subtitles.Add(track);
            }
            else if (track.Kind is TrackKind.Audio or TrackKind.Video)
            {
                media.Add(track);
            }
            else
            {
                throw new NotSupportedException($"HLS renditions are video, audio and text subtitles; track {track.Number} is {track.Kind} ({track.CodecId}).");
            }
        }

        if (media.Count == 0)
        {
            throw new NotSupportedException("HLS needs a video or audio track besides the subtitles.");
        }

        _open = _spools.Open(open);
        _context = context ?? MediaContext.Default;
        TrackInfo host = media.FirstOrDefault(t => t.Kind == TrackKind.Video) ?? media[0];
        HashSet<string> used = new(StringComparer.OrdinalIgnoreCase) { SubtitleFolder };
        try
        {
            foreach (TrackInfo track in media)
            {
                string name = Unique(used, FolderName(track));
                if (folder is not null)
                {
                    Directory.CreateDirectory(Path.Combine(folder, name));
                }

                bool hosts = track == host && subtitles.Count > 0;
                if (hosts && folder is not null)
                {
                    Directory.CreateDirectory(Path.Combine(folder, SubtitleFolder));
                }

                string prefix = name + "/";
                string MapPath(string file) => (hosts && file.StartsWith(SubtitleFolder, StringComparison.Ordinal) ? SubtitleFolder + "/" : prefix) + file;
                Func<string, Stream> inner = file => open(MapPath(file));
                Action<string>? delete = folder is not null ? file => File.Delete(Path.Combine(folder, MapPath(file)))
                    : _hls.Delete is { } callback ? file => callback(MapPath(file))
                    : null;
                HlsWriteOptions own = _hls with { Delete = null };
                if (_hls.Encryption is { Key: null, KeyUri: { } keys } encryption)
                {
                    // Each rendition makes its own keys, named key1.key and on in its folder.
                    own = own with { Encryption = encryption with { KeyUri = keys + prefix } };
                }

                Mp4SegmentOptions segments = new() { SegmentDuration = _options.SegmentDuration, Playlists = SegmentPlaylists.Hls, Hls = own };
                Mp4SegmentWriter writer = new(inner, hosts ? [track, .. subtitles] : [track], metadata, segments, _context, delete, master: false);
                Rendition rendition = new(name, track, writer);
                writer.HlsWriter!.Cut = Cut;
                _renditions.Add(rendition);
                _byTrack[track.Number] = rendition;
                if (hosts)
                {
                    foreach (TrackInfo subtitle in subtitles)
                    {
                        _byTrack[subtitle.Number] = rendition;
                    }
                }
            }
        }
        catch
        {
            foreach (Rendition rendition in _renditions)
            {
                rendition.Writer.Dispose();
            }

            throw;
        }

        Tracks = [.. tracks];
    }

    /// <inheritdoc/>
    public IReadOnlyList<TrackInfo> Tracks { get; }

    /// <inheritdoc/>
    public void WritePacket(EncodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ThrowIfBroken();
        if (_finished)
        {
            throw new InvalidOperationException("The packager was finished.");
        }

        if (!_byTrack.TryGetValue(packet.TrackNumber, out Rendition? rendition))
        {
            throw new ArgumentException($"Track {packet.TrackNumber} was not given to the packager.", nameof(packet));
        }

        rendition.Writer.WritePacket(packet);
    }

    /// <summary>Writes each rendition's last segments and playlists, then the multivariant playlist.</summary>
    public void Finish()
    {
        ThrowIfBroken();
        if (_finished)
        {
            return;
        }

        _finished = true;
        foreach (Rendition rendition in _renditions)
        {
            rendition.Writer.Finish();
        }

        CheckAlignment();
        WriteMaster();
    }

    /// <summary>Stops without finishing: the files written stay, and no playlist is written again.</summary>
    internal void Abandon()
    {
        _finished = true;
        foreach (Rendition rendition in _renditions)
        {
            rendition.Writer.Abandon();
        }
    }

    /// <summary>Finishes the files if <see cref="Finish"/> was not called.</summary>
    public void Dispose()
    {
        try
        {
            if (!_broken)
            {
                Finish();
            }
        }
        finally
        {
            Release();
        }
    }

    /// <summary>
    /// Writes a packet as <see cref="WritePacket"/> does; the segments and playlists it completes are written to the streams
    /// <c>open</c> returns with <see cref="Stream.WriteAsync(ReadOnlyMemory{byte}, CancellationToken)"/>.
    /// </summary>
    /// <inheritdoc cref="IMuxer.WritePacketAsync"/>
    public async ValueTask WritePacketAsync(EncodedPacket packet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ThrowIfBroken();
        if (_finished)
        {
            throw new InvalidOperationException("The packager was finished.");
        }

        if (!_byTrack.TryGetValue(packet.TrackNumber, out Rendition? rendition))
        {
            throw new ArgumentException($"Track {packet.TrackNumber} was not given to the packager.", nameof(packet));
        }

        // A rendition's cut rewrites the multivariant playlist: its stream spools too, and is drained after the packet.
        _spools.ExitDirect();
        long written = _spools.Written;
        try
        {
            await rendition.Writer.WritePacketAsync(packet, cancellationToken).ConfigureAwait(false);
            await _spools.DrainAsync(cancellationToken).ConfigureAwait(false);
        }
        catch when (rendition.Writer.Broken || _spools.Written != written)
        {
            _broken = true;
            throw;
        }
        finally
        {
            if (!_broken)
            {
                _spools.EnterDirect();
            }
        }
    }

    /// <summary>Finishes every rendition and writes the multivariant playlist as <see cref="Finish"/> does, awaiting the streams.</summary>
    /// <inheritdoc cref="IMuxer.FinishAsync"/>
    public async ValueTask FinishAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfBroken();
        if (_finished)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        _finished = true;
        try
        {
            _spools.ExitDirect();
            foreach (Rendition rendition in _renditions)
            {
                await rendition.Writer.FinishAsync(cancellationToken).ConfigureAwait(false);
                await _spools.DrainAsync(cancellationToken).ConfigureAwait(false);
            }

            CheckAlignment();
            WriteMaster();
            await _spools.FinishAsync(cancellationToken).ConfigureAwait(false);
            _spools.EnterDirect();
        }
        catch
        {
            _broken = true;
            throw;
        }
    }

    /// <summary>Finishes the files as <see cref="FinishAsync"/> does if they were not finished, then releases the packager.</summary>
    /// <returns>A task that completes when the packager is released.</returns>
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_broken)
            {
                await FinishAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            Release();
        }
    }

    private void Release()
    {
        if (_broken)
        {
            _spools.Abandon();
            Abandon();
            return;
        }

        foreach (Rendition rendition in _renditions)
        {
            rendition.Writer.Dispose();
        }
    }

    private void ThrowIfBroken()
    {
        if (_broken)
        {
            throw new InvalidOperationException("An asynchronous call to the packager failed or was cancelled; the files are part-written.");
        }
    }

    private static string FolderName(TrackInfo track)
    {
        if (track is VideoTrackInfo video)
        {
            return $"{video.Height}p";
        }

        StringBuilder language = new();
        foreach (char c in track.Language ?? "")
        {
            if (char.IsAsciiLetterOrDigit(c) || c == '-')
            {
                language.Append(char.ToLowerInvariant(c));
            }
        }

        return language.Length == 0 ? "audio" : $"audio-{language}";
    }

    private static string Unique(HashSet<string> used, string name)
    {
        string unique = name;
        for (int n = 2; !used.Add(unique); n++)
        {
            unique = $"{name}-{n}";
        }

        return unique;
    }

    /// <summary>After any rendition's cut: an event or live presentation gets its multivariant playlist once every rendition has a segment.</summary>
    private void Cut()
    {
        if (!_masterWritten && _hls.PlaylistType != HlsPlaylistType.Vod && _renditions.All(r => r.Track.Fragments.Count > 0))
        {
            WriteMaster();
        }
    }

    private void CheckAlignment()
    {
        List<Rendition> video = [.. _renditions.Where(r => r.Source.Kind == TrackKind.Video && r.Track.Fragments.Count > 0)];
        if (video.Count < 2)
        {
            return;
        }

        Rendition first = video[0];
        double tolerance = first.Source is VideoTrackInfo { FrameRate: { Numerator: > 0, Denominator: > 0 } rate } ? 0.5 * rate.Denominator / rate.Numerator : 0.02;
        foreach (Rendition other in video.Skip(1))
        {
            int count = Math.Max(first.Track.Fragments.Count, other.Track.Fragments.Count);
            for (int i = 0; i < count; i++)
            {
                double? a = StartOf(first.Track, i), b = StartOf(other.Track, i);
                if (a is null || b is null || Math.Abs(a.Value - b.Value) > tolerance)
                {
                    string at = a is { } x && b is { } y ? $"at {x:0.000} s and {y:0.000} s" : "in different numbers";
                    _context.Warnings?.Invoke(new MediaWarning(
                        "hls-variants-misaligned",
                        $"Segment {i + 1} of {other.Name} and of {first.Name} start {at}; players switch variants at segment boundaries, so give every variant keyframes at the same times.",
                        other.Source.Number));
                    break;
                }
            }
        }

        static double? StartOf(FragmentTrack track, int i) =>
            i < track.Fragments.Count ? SegmentPlaylistWriter.Seconds(track, track.Fragments[i].Start - track.Fragments[0].Start) : null;
    }

    private void WriteMaster()
    {
        _masterWritten = true;
        List<Rendition> video = [.. _renditions.Where(r => r.Source.Kind == TrackKind.Video)];
        List<Rendition> audio = [.. _renditions.Where(r => r.Source.Kind == TrackKind.Audio)];
        List<IGrouping<string, Rendition>> groups = [.. audio.GroupBy(r => Mp4CodecStrings.Of(r.Track.EntryInput, r.Track.InBand))];
        string GroupId(IGrouping<string, Rendition> group) => groups.Count == 1 ? "audio" : $"audio-{group.Key}";
        StringBuilder master = new("#EXTM3U\n#EXT-X-VERSION:7\n#EXT-X-INDEPENDENT-SEGMENTS\n");
        foreach (IGrouping<string, Rendition> group in groups)
        {
            bool first = true;
            foreach (Rendition a in group)
            {
                string language = a.Source.Language is { } l ? SegmentPlaylistWriter.Invariant($",LANGUAGE=\"{SegmentPlaylistWriter.Quoted(l)}\"") : "";
                string channels = a.Source is AudioTrackInfo info ? SegmentPlaylistWriter.Invariant($",CHANNELS=\"{info.Channels}\"") : "";
                string name = SegmentPlaylistWriter.Quoted(a.Source.Name ?? a.Source.Language ?? a.Name);
                master.Append(SegmentPlaylistWriter.Invariant($"#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"{GroupId(group)}\",NAME=\"{name}\"{language},DEFAULT={(first ? "YES" : "NO")},AUTOSELECT=YES{channels},URI=\"{a.Uri}\"\n"));
                first = false;
            }
        }

        List<(TrackInfo Track, string Name)> subtitles = _renditions.SelectMany(r => r.Writer.HlsWriter!.Subtitles).ToList();
        foreach ((TrackInfo track, string file) in subtitles)
        {
            string language = track.Language is { } l ? SegmentPlaylistWriter.Invariant($",LANGUAGE=\"{SegmentPlaylistWriter.Quoted(l)}\"") : "";
            string name = SegmentPlaylistWriter.Quoted(track.Name ?? track.Language ?? file);
            master.Append(SegmentPlaylistWriter.Invariant($"#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID=\"subtitles\",NAME=\"{name}\"{language},DEFAULT={(track.IsDefault ? "YES" : "NO")},AUTOSELECT=YES,URI=\"{SubtitleFolder}/{file}.m3u8\"\n"));
        }

        string subtitleGroup = subtitles.Count > 0 ? ",SUBTITLES=\"subtitles\"" : "";
        if (video.Count > 0)
        {
            foreach (Rendition v in video)
            {
                VideoTrackInfo info = (VideoTrackInfo)v.Source;
                string codec = Mp4CodecStrings.Of(v.Track.EntryInput, v.Track.InBand);
                string rate = info.FrameRate is { Numerator: > 0, Denominator: > 0 } r ? SegmentPlaylistWriter.Invariant($",FRAME-RATE={(double)r.Numerator / r.Denominator:0.000}") : "";
                long peak = SegmentPlaylistWriter.Peak(v.Track), average = SegmentPlaylistWriter.Average(v.Track);
                if (groups.Count == 0)
                {
                    master.Append(SegmentPlaylistWriter.Invariant($"#EXT-X-STREAM-INF:BANDWIDTH={peak},AVERAGE-BANDWIDTH={average},CODECS=\"{codec}\",RESOLUTION={info.Width}x{info.Height}{rate}{subtitleGroup}\n{v.Uri}\n"));
                    continue;
                }

                foreach (IGrouping<string, Rendition> group in groups)
                {
                    long audioPeak = group.Max(a => SegmentPlaylistWriter.Peak(a.Track)), audioAverage = group.Max(a => SegmentPlaylistWriter.Average(a.Track));
                    master.Append(SegmentPlaylistWriter.Invariant($"#EXT-X-STREAM-INF:BANDWIDTH={peak + audioPeak},AVERAGE-BANDWIDTH={average + audioAverage},CODECS=\"{codec},{group.Key}\",RESOLUTION={info.Width}x{info.Height}{rate},AUDIO=\"{GroupId(group)}\"{subtitleGroup}\n{v.Uri}\n"));
                }
            }

            foreach (Rendition v in video)
            {
                foreach ((FragmentTrack track, (string uri, long bandwidth)) in v.Writer.HlsWriter!.IFrames())
                {
                    VideoTrackInfo info = (VideoTrackInfo)v.Source;
                    master.Append(SegmentPlaylistWriter.Invariant($"#EXT-X-I-FRAME-STREAM-INF:BANDWIDTH={bandwidth},CODECS=\"{Mp4CodecStrings.Of(track.EntryInput, track.InBand)}\",RESOLUTION={info.Width}x{info.Height},URI=\"{v.Name}/{uri}\"\n"));
                }
            }
        }
        else
        {
            foreach (Rendition a in audio)
            {
                master.Append(SegmentPlaylistWriter.Invariant($"#EXT-X-STREAM-INF:BANDWIDTH={SegmentPlaylistWriter.Peak(a.Track)},AVERAGE-BANDWIDTH={SegmentPlaylistWriter.Average(a.Track)},CODECS=\"{Mp4CodecStrings.Of(a.Track.EntryInput, a.Track.InBand)}\"{subtitleGroup}\n{a.Uri}\n"));
            }
        }

        SegmentPlaylistWriter.Write(_open, _options.MasterName, master.ToString());
    }

    private sealed class Rendition(string name, TrackInfo source, Mp4SegmentWriter writer)
    {
        public string Name { get; } = name;

        public TrackInfo Source { get; } = source;

        public Mp4SegmentWriter Writer { get; } = writer;

        public FragmentTrack Track => Writer.Fragmented[0];

        public string Uri => $"{Name}/{Mp4SegmentWriter.NameOf(Track)}.m3u8";
    }
}

/// <summary>How <see cref="HlsPackager"/> cuts segments and writes its playlists.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-packager"/>
/// </example>
public sealed record HlsPackagerOptions
{
    /// <summary>Gets how long a segment lasts at least, up to the next video keyframe. Default 6 seconds, as Apple's HLS authoring spec suggests.</summary>
    public TimeSpan SegmentDuration { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>
    /// Gets how the renditions are written: VOD, event or live playlists, encryption, byte ranges, I-frame playlists and program
    /// date-time, as for <see cref="Mp4SegmentWriter"/>; <see langword="null"/> (the default) for VOD playlists. With random keys
    /// each rendition gets its own, in its folder; a <see cref="HlsEncryption.KeyUri"/> prefix is followed by the rendition's
    /// folder (720p/key1.key).
    /// </summary>
    public HlsWriteOptions? Hls { get; init; }

    /// <summary>Gets the multivariant playlist's file name. Default master.m3u8.</summary>
    public string MasterName { get; init; } = "master.m3u8";
}
