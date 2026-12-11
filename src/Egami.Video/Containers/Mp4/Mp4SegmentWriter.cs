using Egami.Video.Containers.Mp4;
using Egami.Video.Subtitles;

namespace Egami.Video.Containers;

/// <summary>
/// Writes a file as segments for HLS and DASH (V4.3 Design Q6 and Q7): for each track a CMAF init segment (ftyp and moov) and
/// numbered media segments (styp, sidx, moof and mdat), cut at the first video keyframe after
/// <see cref="Mp4SegmentOptions.SegmentDuration"/> so every segment starts with one, plus an HLS multivariant playlist with a
/// media playlist a track and a static DASH MPD. Each segment, read after its track's init segment, is valid fragmented MP4.
/// A track is named after its kind and number: video1-init.mp4, video1-00001.m4s, video1.m3u8; the playlists are master.m3u8
/// and manifest.mpd. Holds the audio and video codecs <see cref="Mp4Format"/> writes, one rendition (<see cref="HlsPackager"/>
/// writes several, and <see cref="HlsLadder"/> encodes a bitrate ladder); <see cref="Mp4SegmentOptions.Hls"/> adds live and event playlists, AES-128 encryption, byte ranges, I-frame
/// playlists and WebVTT subtitle renditions.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-segments"/>
/// </example>
public sealed class Mp4SegmentWriter : IMuxer
{
    private readonly Func<string, Stream> _open;
    private readonly MediaMetadata _metadata;
    private readonly Mp4SegmentOptions _options;
    private readonly Mp4Fragmenter _fragmenter;
    private readonly Dictionary<FragmentTrack, FragmentTrack[]> _alone = [];
    private readonly BoxWriter _head = new();
    private readonly BoxWriter _moof = new();
    private readonly List<long> _offsets = [];
    private readonly HlsStreamWriter? _hls;
    private readonly MuxSpools _spools = new(direct: true);
    private bool _initialized;
    private bool _finished;
    private bool _broken;

    /// <summary>Creates a writer that puts its files in a folder, which is created when needed; files there with the same names are replaced.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="tracks">The tracks: audio and video only.</param>
    /// <param name="metadata">The tags and cover art for the init segments, or <see langword="null"/> for none.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <exception cref="NotSupportedException">A track is not audio or video, or MP4 cannot hold its codec.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-segments"/>
    /// </example>
    public Mp4SegmentWriter(string folder, IReadOnlyList<TrackInfo> tracks, MediaMetadata? metadata = null, Mp4SegmentOptions? options = null, MediaContext? context = null)
        : this(InFolder(folder), tracks, metadata, options, context, name => File.Delete(Path.Combine(folder, name)), master: true)
    {
    }

    /// <summary>
    /// Creates a writer that asks <paramref name="open"/> for a stream for each file it writes, by name, as for blob storage: it
    /// writes the whole file and disposes the stream, so an upload stream commits when its file is done.
    /// </summary>
    /// <param name="open">Opens a stream to write the named file to.</param>
    /// <param name="tracks">The tracks: audio and video only.</param>
    /// <param name="metadata">The tags and cover art for the init segments, or <see langword="null"/> for none.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="MediaContext.Default"/>.</param>
    /// <exception cref="NotSupportedException">A track is not audio or video, or MP4 cannot hold its codec.</exception>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-segments"/>
    /// </example>
    public Mp4SegmentWriter(Func<string, Stream> open, IReadOnlyList<TrackInfo> tracks, MediaMetadata? metadata = null, Mp4SegmentOptions? options = null, MediaContext? context = null)
        : this(open, tracks, metadata, options, context, null, master: true)
    {
    }

    // The full constructor: delete deletes a file by name in place of HlsWriteOptions.Delete, and without master the HLS
    // multivariant playlist is left to the caller (HlsPackager).
    internal Mp4SegmentWriter(Func<string, Stream> open, IReadOnlyList<TrackInfo> tracks, MediaMetadata? metadata, Mp4SegmentOptions? options, MediaContext? context, Action<string>? delete, bool master)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(tracks);
        _options = options ?? new Mp4SegmentOptions();
        HlsWriteOptions? hls = _options.Hls;
        if (hls is not null)
        {
            HlsStreamWriter.Check(hls, _options.Playlists);
        }

        if (_options.SegmentDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "SegmentDuration must be positive.");
        }

        if (tracks.Count == 0 || tracks.Count > 1000)
        {
            throw new NotSupportedException("This writer holds 1 to 1000 tracks.");
        }

        List<TrackInfo> media = [], subtitles = [];
        foreach (TrackInfo track in tracks)
        {
            if (hls is not null && track.Kind == TrackKind.Subtitle && SubtitlePackets.IsText(track.CodecId))
            {
                subtitles.Add(track);
                continue;
            }

            if (track.Kind is not (TrackKind.Audio or TrackKind.Video))
            {
                throw new NotSupportedException(hls is null
                    ? $"Segments hold audio and video; track {track.Number} is {track.Kind}."
                    : $"HLS segments hold audio, video and text subtitles; track {track.Number} is {track.Kind} ({track.CodecId}).");
            }

            if (Mp4SampleEntries.Unsupported(track) is { } reason)
            {
                throw new NotSupportedException(reason + ".");
            }

            media.Add(track);
        }

        if (media.Count == 0)
        {
            throw new NotSupportedException("HLS segments need an audio or video track besides the subtitles.");
        }

        MediaContext ctx = context ?? MediaContext.Default;
        _open = _spools.Open(open);
        _metadata = metadata ?? MediaMetadata.Empty;
        _fragmenter = new Mp4Fragmenter(media, _options.SegmentDuration, long.MaxValue, ctx.Warnings, WriteSegments);
        foreach (FragmentTrack track in _fragmenter.Tracks)
        {
            _alone[track] = [track];
        }

        List<TrackInfo> outputs = [.. _fragmenter.Tracks.Select(t => t.Output)];
        if (hls is not null)
        {
            List<TrackInfo> numbered = [];
            foreach (TrackInfo subtitle in subtitles)
            {
                numbered.Add(subtitle);
                outputs.Add(subtitle with { Number = outputs.Count + 1 });
            }

            if (numbered.Count > 0 && (_options.Playlists & SegmentPlaylists.Dash) != 0)
            {
                ctx.Warnings?.Invoke(new MediaWarning("segment-subtitles-dash", "The DASH manifest leaves the subtitle tracks out; only the HLS playlists list them.", null));
            }

            _hls = new HlsStreamWriter(_open, delete, hls, _fragmenter, numbered, _options.SegmentDuration, ctx) { WritesMaster = master };
        }

        Tracks = outputs;
    }

    /// <inheritdoc/>
    public IReadOnlyList<TrackInfo> Tracks { get; }

    /// <summary>Gets the tracks being cut, with the fragments written so far.</summary>
    internal IReadOnlyList<FragmentTrack> Fragmented => _fragmenter.Tracks;

    /// <summary>Gets the HLS writer, when <see cref="Mp4SegmentOptions.Hls"/> is set.</summary>
    internal HlsStreamWriter? HlsWriter => _hls;

    /// <summary>Gets whether an asynchronous call failed or was cancelled after it had started writing.</summary>
    internal bool Broken => _broken;

    /// <inheritdoc/>
    public void WritePacket(EncodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ThrowIfBroken();
        if (_finished)
        {
            throw new InvalidOperationException("The writer was finished.");
        }

        if (!_fragmenter.TryGet(packet.TrackNumber, out FragmentTrack? track))
        {
            if (_hls is not null && _hls.AddSubtitle(packet))
            {
                return;
            }

            throw new ArgumentException($"Track {packet.TrackNumber} was not given to the writer.", nameof(packet));
        }

        _fragmenter.Add(track, packet);
    }

    /// <summary>
    /// Writes a packet as <see cref="WritePacket"/> does; a segment the packet completes, and the playlists it changes, are
    /// written to the streams <c>open</c> returns with <see cref="Stream.WriteAsync(ReadOnlyMemory{byte}, CancellationToken)"/>
    /// and disposed with <see cref="Stream.DisposeAsync"/>.
    /// </summary>
    /// <inheritdoc cref="IMuxer.WritePacketAsync"/>
    public async ValueTask WritePacketAsync(EncodedPacket packet, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ThrowIfBroken();
        cancellationToken.ThrowIfCancellationRequested();
        long written = _spools.Written;
        _spools.ExitDirect();
        try
        {
            try
            {
                WritePacket(packet);
            }
            catch when (_spools.Written == written)
            {
                throw;
            }
            catch
            {
                _broken = true;
                throw;
            }

            await Drain(_spools.DrainAsync(cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            if (!_broken)
            {
                _spools.EnterDirect();
            }
        }
    }

    /// <summary>Writes the last segments and the playlists as <see cref="Finish"/> does, awaiting the streams.</summary>
    /// <inheritdoc cref="IMuxer.FinishAsync"/>
    public async ValueTask FinishAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfBroken();
        if (_finished)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        _spools.ExitDirect();
        try
        {
            try
            {
                Finish();
            }
            catch
            {
                _broken = true;
                throw;
            }

            await Drain(_spools.FinishAsync(cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            if (!_broken)
            {
                _spools.EnterDirect();
            }
        }
    }

    /// <summary>Finishes the files as <see cref="FinishAsync"/> does if they were not finished, then releases the writer.</summary>
    /// <returns>A task that completes when the writer is released.</returns>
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

    /// <summary>Writes the last segments, then the playlists <see cref="Mp4SegmentOptions.Playlists"/> asks for.</summary>
    public void Finish()
    {
        ThrowIfBroken();
        if (_finished)
        {
            return;
        }

        _finished = true;
        _fragmenter.Finish();
        if (!_initialized)
        {
            WriteInits();
        }

        if (_hls is not null)
        {
            _hls.Finish();
        }
        else if ((_options.Playlists & SegmentPlaylists.Hls) != 0)
        {
            SegmentPlaylistWriter.Hls(_open, _fragmenter.Tracks);
        }

        if ((_options.Playlists & SegmentPlaylists.Dash) != 0)
        {
            SegmentPlaylistWriter.Dash(_open, _fragmenter.Tracks);
        }
    }

    /// <summary>Stops without finishing: the files written stay, and no playlist is written again.</summary>
    internal void Abandon()
    {
        _finished = true;
        Dispose();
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

    private void Release()
    {
        _fragmenter.Release();
        if (_broken)
        {
            // Nothing more is written: the streams still open are closed as they are.
            _spools.Abandon();
        }

        _hls?.Dispose();
        _head.Dispose();
        _moof.Dispose();
    }

    private async ValueTask Drain(ValueTask drain)
    {
        try
        {
            await drain.ConfigureAwait(false);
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
            throw new InvalidOperationException("An asynchronous call to the writer failed or was cancelled; the files are part-written.");
        }
    }

    internal static string NameOf(FragmentTrack track) => $"{(track.Input.Kind == TrackKind.Video ? "video" : "audio")}{track.Id}";

    internal static Func<string, Stream> InFolder(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        Directory.CreateDirectory(folder);
        return name => name.EndsWith(".m3u8", StringComparison.Ordinal)
            ? new ReplacingFileStream(Path.Combine(folder, name))
            : new FileStream(Path.Combine(folder, name), FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
    }

    private void WriteInits()
    {
        _initialized = true;
        foreach (FragmentTrack track in _fragmenter.Tracks)
        {
            _head.Clear();
            Mp4FragmentBoxes.Ftyp(_head, _alone[track], cmaf: true);
            Mp4FragmentBoxes.Moov(_head, _alone[track], _metadata, mehd: false);
            if (_hls is not null)
            {
                _hls.WriteInit(track, _head);
                continue;
            }

            using Stream stream = _open($"{NameOf(track)}-init.mp4");
            _head.WriteTo(stream);
        }
    }

    private void WriteSegments()
    {
        if (!_initialized)
        {
            WriteInits();
        }

        foreach (FragmentTrack track in _fragmenter.Tracks)
        {
            if (track.Ready == 0)
            {
                continue;
            }

            long earliest = long.MaxValue;
            for (int i = 0; i < track.Ready; i++)
            {
                earliest = Math.Min(earliest, track.Samples[i].Dts + track.Samples[i].Composition);
            }

            bool startsWithKey = track.Samples[0].Key;
            uint number = track.Sequence++;
            _moof.Clear();
            long size = Mp4FragmentBoxes.Moof(_moof, number, _alone[track], -1, _offsets);
            long duration = track.Fragments[^1].Duration;
            if (size > int.MaxValue)
            {
                throw new NotSupportedException("A segment holds more than 2 GB; use a shorter SegmentDuration.");
            }

            _head.Clear();
            if (_hls is { ByteRanges: true })
            {
                // One file a track: the fragments follow the init segment as in any fragmented MP4, without styp and sidx.
                _hls.WriteSegment(track, number, _head, _moof, startsWithKey ? track.Samples[0].Size : -1, duration);
                continue;
            }

            Mp4FragmentBoxes.Ftyp(_head, _alone[track], cmaf: true, segment: true);
            _head.StartFull("sidx", 1, 0);
            _head.U32((uint)track.Id);
            _head.U32(track.Timescale);
            _head.U64((ulong)Math.Max(0, earliest));
            _head.U64(0); // first_offset: the moof follows at once
            _head.U16(0);
            _head.U16(1);
            _head.U32((uint)size); // reference_type 0: media
            _head.U32((uint)Math.Min(duration, uint.MaxValue));
            _head.U32(startsWithKey ? 0x90000000u : 0); // starts_with_SAP, SAP type 1
            _head.End();
            if (_hls is not null)
            {
                _hls.WriteSegment(track, number, _head, _moof, startsWithKey ? track.Samples[0].Size : -1, duration);
                continue;
            }

            using Stream stream = _open($"{NameOf(track)}-{number:D5}.m4s");
            _head.WriteTo(stream);
            _moof.WriteTo(stream);
            track.Data.WriteTo(stream, track.ReadyBytes);
        }

        _hls?.SegmentsWritten();
    }
}

/// <summary>Which playlists <see cref="Mp4SegmentWriter"/> writes with its segments (V4.3 Design Q7).</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-segments"/>
/// </example>
[Flags]
public enum SegmentPlaylists
{
    /// <summary>Segments only.</summary>
    None = 0,

    /// <summary>An HLS multivariant playlist (master.m3u8) and a media playlist a track, with EXT-X-MAP for the init segment (RFC 8216).</summary>
    Hls = 1,

    /// <summary>A static DASH MPD (manifest.mpd) with a SegmentTemplate and SegmentTimeline a track (ISO/IEC 23009-1).</summary>
    Dash = 2,
}

/// <summary>How <see cref="Mp4SegmentWriter"/> cuts segments and which playlists it writes.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-segments"/>
/// </example>
public sealed record Mp4SegmentOptions
{
    /// <summary>Gets how long a segment lasts at least, up to the next video keyframe. Default 6 seconds, as Apple's HLS authoring spec suggests.</summary>
    public TimeSpan SegmentDuration { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>Gets which playlists are written. Default both HLS and DASH.</summary>
    public SegmentPlaylists Playlists { get; init; } = SegmentPlaylists.Hls | SegmentPlaylists.Dash;

    /// <summary>
    /// Gets how HLS is written beyond a VOD playlist: live and event playlists, encryption, byte ranges, I-frame playlists and
    /// subtitles. <see langword="null"/> (the default) writes the plain VOD playlists, byte for byte as before. Needs
    /// <see cref="SegmentPlaylists.Hls"/> in <see cref="Playlists"/>.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-hls-live"/>
    /// </example>
    public HlsWriteOptions? Hls { get; init; }
}

/// <summary>Writes a file under a temporary name and moves it over the real one when disposed, so readers never see half of it.</summary>
internal sealed class ReplacingFileStream : FileStream, IDiscardableStream
{
    private readonly string _path;
    private readonly string _temporary;
    private bool _moved;

    public ReplacingFileStream(string path)
        : this(path, path + ".tmp")
    {
    }

    private ReplacingFileStream(string path, string temporary)
        : base(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096)
    {
        _path = path;
        _temporary = temporary;
    }

    public void Discard()
    {
        _moved = true;
        Dispose();
        File.Delete(_temporary);
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync().ConfigureAwait(false);
        Move();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            Move();
        }
    }

    private void Move()
    {
        if (!_moved)
        {
            _moved = true;
            File.Move(_temporary, _path, overwrite: true);
        }
    }
}
