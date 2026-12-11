using System.Globalization;

namespace Egami.Video.Containers.Hls;

/// <summary>
/// Reads an HLS presentation as one file: a variant stream and its renditions, each a lane of segments read whole one at a time,
/// their packets interleaved by time.
/// </summary>
/// <remarks>
/// Every segment's packets are placed on one time line. The presentation's origin is the earliest start of the lanes' first
/// segments. Within a discontinuity sequence (draft-pantos-hls-rfc8216bis 4.4.3.3) a segment's encoder times carry on from the
/// first segment of it read, moved by the same offset, and by whole 2^33-tick wraps to the place its EXTINF durations predict.
/// Each discontinuity sequence's offset is set once, from its first segment in the lane that reaches it first, so every lane
/// and every seek places it the same way: that segment starts where the EXTINF durations before it end.
/// </remarks>
internal sealed class HlsDemuxer : IDemuxer
{
    private static readonly long WrapTicks = 1L << 33;

    private readonly HlsFormat _format;
    private readonly MediaContext _context;
    private readonly HlsLoader _loader;
    private readonly List<Lane> _lanes = [];
    private readonly Dictionary<long, MediaTime> _offsets = [];
    private readonly HashSet<string> _warnedTags = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop;
    private MediaTime _origin;
    private (Uri Uri, HlsByteRange? Range, ReadOnlyMemory<byte> Data)? _init;
    private bool _disposed;

    private HlsDemuxer(HlsFormat format, Uri? baseUri, MediaContext context, CancellationToken cancellation, CancellationToken also)
    {
        _format = format;
        _context = context;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation, also);
        _loader = new HlsLoader(format, context, baseUri, _stop.Token);
        Token = _stop.Token;
        Info = null!;
        Tracks = [];
    }

    /// <summary>Gets the token that stops requests and waits: the demuxer's own, joined to the caller's during an asynchronous call.</summary>
    private CancellationToken Token { get; set; }

    public MediaInfo Info { get; private set; }

    public IReadOnlyList<TrackInfo> Tracks { get; private set; }

    public bool CanSeek { get; private set; }

    /// <summary>Opens the playlist in <paramref name="stream"/>, reading the media playlists and first segments it needs.</summary>
    public static HlsDemuxer Open(HlsFormat format, Stream stream, Uri? baseUri, MediaContext context, CancellationToken cancellation) =>
        Done(OpenAsync(format, stream, baseUri, context, async: false, cancellation, CancellationToken.None));

    /// <summary>
    /// Opens the playlist as <see cref="Open"/> does; with <paramref name="async"/> every request, read, wait and callback is
    /// awaited, and none blocks a thread. <paramref name="cancellation"/> stops the demuxer's requests for as long as it lives;
    /// <paramref name="call"/> stops the open, and the demuxer's later requests too when <paramref name="keepCall"/> is set.
    /// </summary>
    public static async ValueTask<HlsDemuxer> OpenAsync(HlsFormat format, Stream stream, Uri? baseUri, MediaContext context, bool async, CancellationToken cancellation, CancellationToken call, bool keepCall = false)
    {
        HlsDemuxer demuxer = new(format, baseUri, context, cancellation, keepCall ? call : CancellationToken.None);
        try
        {
            await demuxer.Linked(
                async d =>
                {
                    await d.InitializeAsync(stream, baseUri, async).ConfigureAwait(false);
                    return true;
                },
                call).ConfigureAwait(false);
            return demuxer;
        }
        catch
        {
            demuxer.Dispose();
            throw;
        }
    }

    public EncodedPacket? ReadPacket() => Done(ReadAsync(async: false));

    public ValueTask<EncodedPacket?> ReadPacketAsync(CancellationToken cancellationToken = default) => Linked(d => d.ReadAsync(async: true), cancellationToken);

    public void Seek(MediaTime time, int? trackNumber = null) => Done(SeekAsync(time, trackNumber, async: false));

    public async ValueTask SeekAsync(MediaTime time, int? trackNumber = null, CancellationToken cancellationToken = default) =>
        await Linked(
            async d =>
            {
                await d.SeekAsync(time, trackNumber, async: true).ConfigureAwait(false);
                return true;
            },
            cancellationToken).ConfigureAwait(false);

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>The result of a call made synchronously: every await in it completed at once.</summary>
    private static T Done<T>(ValueTask<T> task) => task.IsCompleted ? task.Result : task.AsTask().GetAwaiter().GetResult();

    private static void Done(ValueTask task)
    {
        if (task.IsCompleted)
        {
            task.GetAwaiter().GetResult();
        }
        else
        {
            task.AsTask().GetAwaiter().GetResult();
        }
    }

    private async Task InitializeAsync(Stream stream, Uri? baseUri, bool async)
    {
        string text = await ReadPlaylistAsync(stream, _context.Limits.MaxHeaderBytes, async, Token).ConfigureAwait(false);
        HlsPlaylist root = Parse(text, baseUri, null);
        Dictionary<string, string> tags = new(StringComparer.Ordinal);
        HlsFormat format = _format;
        {
            if (root.IsMultivariant)
            {
                if (root.Variants.Count == 0)
                {
                    throw new CorruptDataException("HLS", -1, "The multivariant playlist has no EXT-X-STREAM-INF variant streams.");
                }

                int chosen = format.Variant.Select(root.Variants);
                HlsVariant variant = root.Variants[chosen];
                for (int i = 0; i < root.Variants.Count; i++)
                {
                    tags[$"hls_variant_{i}"] = Describe(root.Variants[i]);
                }

                tags["hls_variant"] = chosen.ToString(CultureInfo.InvariantCulture);
                (HlsPlaylist media, Uri mediaUri) = await LoadAsync(variant.Uri, root.Definitions, async).ConfigureAwait(false);
                _lanes.Add(new Lane(this, media, null, mediaUri, root.Definitions));
                await AddRenditionAsync(root, HlsRenditionType.Audio, variant.Audio, async).ConfigureAwait(false);
                await AddRenditionAsync(root, HlsRenditionType.Subtitles, variant.Subtitles, async).ConfigureAwait(false);
            }
            else
            {
                _lanes.Add(new Lane(this, root, null, baseUri is { IsAbsoluteUri: true } ? baseUri : null, null));
            }

            foreach (Lane lane in _lanes)
            {
                foreach (HlsSegment segment in lane.Playlist.Segments)
                {
                    HlsLoader.Key(segment.Keys);
                    if (segment.Map is { } map)
                    {
                        HlsLoader.Key(map.Keys);
                    }
                }
            }

            // Each lane's first segment gives its tracks and where its times start.
            List<TrackInfo> tracks = [];
            foreach (Lane lane in _lanes.ToArray())
            {
                if (!await lane.OpenAsync(async).ConfigureAwait(false))
                {
                    if (lane == _lanes[0])
                    {
                        throw new CorruptDataException("HLS", -1, "No segment of the playlist could be read.");
                    }

                    Warn("hls-rendition-skipped", $"No segment of the {lane.Rendition!.Type} rendition \"{lane.Rendition.Name}\" could be read; it is left out.");
                    _lanes.Remove(lane);
                }
            }

            MediaTime? origin = null;
            foreach (Lane lane in _lanes)
            {
                if (lane.FirstAnchor is { } a && (origin is null || a < origin.Value))
                {
                    origin = a;
                }
            }

            _origin = origin ?? HlsSegmentReader.NoTime;
            _offsets[_lanes[0].FirstDiscontinuity] = HlsSegmentReader.NoTime - _origin;
            foreach (Lane lane in _lanes)
            {
                lane.SetBase(_origin);
                lane.NumberTracks(tracks);
                await lane.PlaceCurrentAsync(async).ConfigureAwait(false);
            }

            Tracks = tracks;
            Lane main = _lanes[0];
            CanSeek = main.Playlist.HasEndList || main.Playlist.PlaylistType is HlsPlaylistType.Vod or HlsPlaylistType.Event;
            double start = _origin.Rescale(HlsSegmentReader.Mpeg2Clock).Ticks % WrapTicks / 90000.0;
            tags["start_time"] = Math.Max(0, start).ToString("0.000000", CultureInfo.InvariantCulture);
            tags["hls_playlist_type"] = main.Playlist.PlaylistType switch
            {
                HlsPlaylistType.Vod => "VOD",
                HlsPlaylistType.Event => "EVENT",
                _ => main.Playlist.HasEndList ? "VOD" : "LIVE",
            };
            Info = new MediaInfo
            {
                FormatName = format.Name,
                Duration = main.Playlist.HasEndList || main.Playlist.PlaylistType == HlsPlaylistType.Vod ? main.Duration : null,
                Tracks = tracks,
                Tags = tags,
            };
        }
    }

    /// <summary>Runs an asynchronous call with the caller's token joined to the demuxer's: either stops its requests and waits.</summary>
    private async ValueTask<T> Linked<T>(Func<HlsDemuxer, ValueTask<T>> call, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!cancellationToken.CanBeCanceled)
        {
            return await call(this).ConfigureAwait(false);
        }

        // The call's requests and waits stop at either token.
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, cancellationToken);
        Token = _loader.Cancellation = linked.Token;
        try
        {
            return await call(this).ConfigureAwait(false);
        }
        finally
        {
            Token = _loader.Cancellation = _stop.Token;
        }
    }

    private async ValueTask<EncodedPacket?> ReadAsync(bool async)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Lane? best = null;
        MediaTime bestTime = default;
        foreach (Lane lane in _lanes)
        {
            if (await lane.Peek(async).ConfigureAwait(false) is not { } packet)
            {
                continue;
            }

            MediaTime time = packet.DecodeTimestamp ?? packet.Timestamp;
            if (best is null || time < bestTime)
            {
                best = lane;
                bestTime = time;
            }
        }

        return best?.Take();
    }

    private async ValueTask SeekAsync(MediaTime time, int? trackNumber, bool async)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!CanSeek)
        {
            throw new NotSupportedException("A live HLS playlist cannot seek.");
        }

        if (Tracks.Count == 0)
        {
            // Every segment was missing: there is nothing to seek in.
            if (trackNumber is { } none)
            {
                throw new ArgumentOutOfRangeException(nameof(trackNumber), none, "There is no such track.");
            }

            return;
        }

        TrackInfo? track = trackNumber is { } n
            ? Tracks.FirstOrDefault(t => t.Number == n) ?? throw new ArgumentOutOfRangeException(nameof(trackNumber), n, "There is no such track.")
            : Tracks.FirstOrDefault(t => t.Kind == TrackKind.Video) ?? Tracks[0];
        Lane seekLane = _lanes.First(l => l.Owns(track.Number));
        MediaTime key = await seekLane.SeekToKeyframeAsync(time, track.Number, async).ConfigureAwait(false);
        foreach (Lane lane in _lanes)
        {
            if (lane != seekLane)
            {
                await lane.SeekFromAsync(key, async).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop.Cancel();
        foreach (Lane lane in _lanes)
        {
            lane.Dispose();
        }

        _stop.Dispose();
    }

    private static string Describe(HlsVariant v)
    {
        List<string> parts = [$"bandwidth={v.Bandwidth.ToString(CultureInfo.InvariantCulture)}"];
        if (v.Width is { } w && v.Height is { } h)
        {
            parts.Add($"resolution={w.ToString(CultureInfo.InvariantCulture)}x{h.ToString(CultureInfo.InvariantCulture)}");
        }

        if (v.Codecs is { } codecs)
        {
            parts.Add($"codecs={codecs}");
        }

        parts.Add($"uri={v.Uri}");
        return string.Join(' ', parts);
    }

    private static async ValueTask<string> ReadPlaylistAsync(Stream stream, int limit, bool async, CancellationToken cancellation)
    {
        byte[] buffer = new byte[Math.Min(limit, 1 << 16) + 1];
        int length = 0;
        while (true)
        {
            if (length == buffer.Length)
            {
                if (length > limit)
                {
                    throw new LimitExceededException(nameof(MediaLimits.MaxHeaderBytes), limit, length);
                }

                Array.Resize(ref buffer, (int)Math.Min((long)limit + 1, buffer.Length * 2L));
            }

            int n = async
                ? await stream.ReadAsync(buffer.AsMemory(length, buffer.Length - length), cancellation).ConfigureAwait(false)
                : stream.Read(buffer, length, buffer.Length - length);
            if (n == 0)
            {
                break;
            }

            length += n;
        }

        if (length > limit)
        {
            throw new LimitExceededException(nameof(MediaLimits.MaxHeaderBytes), limit, length);
        }

        return HlsLoader.Text(buffer.AsSpan(0, length));
    }

    private HlsPlaylist Parse(string text, Uri? baseUri, IReadOnlyDictionary<string, string>? imports)
    {
        HlsPlaylist playlist = HlsPlaylistParser.Parse(text, baseUri, _context.Limits, imports);
        foreach (string tag in playlist.UnknownTags)
        {
            int colon = tag.IndexOf(':');
            string name = colon < 0 ? tag : tag[..colon];
            if (_warnedTags.Add(name))
            {
                Warn("hls-unknown-tag", $"The playlist tag {name} is not known and is ignored.");
            }
        }

        return playlist;
    }

    /// <summary>Reads a media playlist, and where it was found after redirects.</summary>
    private async ValueTask<(HlsPlaylist Playlist, Uri Uri)> LoadAsync(Uri uri, IReadOnlyDictionary<string, string>? imports, bool async)
    {
        (string text, Uri final) = await _loader.PlaylistAsync(uri, async).ConfigureAwait(false);
        HlsPlaylist playlist = Parse(text, final.IsAbsoluteUri ? final : null, imports);
        if (playlist.IsMultivariant)
        {
            throw new CorruptDataException("HLS", -1, $"The media playlist {uri} is a multivariant playlist.");
        }

        return (playlist, final);
    }

    private async ValueTask AddRenditionAsync(HlsPlaylist root, HlsRenditionType type, string? group, bool async)
    {
        if (group is null)
        {
            return;
        }

        List<HlsRendition> members = [.. root.Renditions.Where(r => r.Type == type && r.GroupId == group)];
        HlsRendition? chosen = members.FirstOrDefault(r => r.IsDefault) ?? members.FirstOrDefault(r => r.AutoSelect) ?? members.FirstOrDefault();
        if (chosen?.Uri is not { } uri)
        {
            // No playlist of its own: the rendition is in the variant stream.
            return;
        }

        (HlsPlaylist media, Uri mediaUri) = await LoadAsync(uri, root.Definitions, async).ConfigureAwait(false);
        _lanes.Add(new Lane(this, media, chosen, mediaUri, root.Definitions));
    }

    private void Warn(string code, string message, int? track = null) => _context.Warnings?.Invoke(new MediaWarning(code, message, track));

    /// <summary>Reads a segment whole, or returns <see langword="null"/> after a warning when it is missing or broken and may be skipped.</summary>
    private async ValueTask<HlsSegmentData?> ReadSegmentAsync(HlsSegment segment, bool async, bool quiet = false)
    {
        if (segment.IsGap)
        {
            if (!quiet)
            {
                Warn("hls-gap", $"Segment {segment.MediaSequence} ({segment.Uri}) is marked EXT-X-GAP and is skipped.");
            }

            return null;
        }

        RentedBytes data = default;
        try
        {
            ReadOnlyMemory<byte> init = default;
            if (segment.Map is { } map)
            {
                if (_init is not { } cached || cached.Uri != map.Uri || cached.Range != map.Range)
                {
                    using RentedBytes bytes = await _loader.MediaAsync(map.Uri, HlsResourceKind.InitializationSection, map.Range, map.Keys, segment.MediaSequence, async).ConfigureAwait(false);
                    _init = (map.Uri, map.Range, bytes.Span.ToArray());
                }

                init = _init.Value.Data;
            }

            data = await _loader.MediaAsync(segment.Uri, HlsResourceKind.Segment, segment.Range, segment.Keys, segment.MediaSequence, async).ConfigureAwait(false);
            return HlsSegmentReader.Read(data.Memory, init, _context);
        }
        catch (Exception e) when (_format.MissingSegments != DecodeErrorMode.Throw && Skippable(e))
        {
            if (!quiet)
            {
                string code = e is EgamiException ? "hls-segment-corrupt" : "hls-segment-missing";
                Warn(code, $"Segment {segment.MediaSequence} ({segment.Uri}) could not be read and is skipped: {e.Message}");
            }

            return null;
        }
        finally
        {
            data.Dispose();
        }
    }

    private static bool Skippable(Exception e) => e switch
    {
        LimitExceededException or NotSupportedException or OperationCanceledException or OutOfMemoryException => false,
        EgamiException or IOException or UnauthorizedAccessException => true,
        _ => e is System.Net.Http.HttpRequestException,
    };

    /// <summary>Gets the offset that places a discontinuity sequence's encoder times on the time line, setting it from <paramref name="lane"/> when it has none.</summary>
    private async ValueTask<MediaTime> OffsetAsync(Lane lane, long discontinuity, int index, HlsSegmentData data, bool async)
    {
        if (_offsets.TryGetValue(discontinuity, out MediaTime offset))
        {
            return offset;
        }

        offset = await lane.RegionOffsetAsync(discontinuity, index, data, async).ConfigureAwait(false);
        _offsets[discontinuity] = offset;
        return offset;
    }

    /// <summary>One media playlist: the variant stream's or a rendition's.</summary>
    private sealed class Lane(HlsDemuxer owner, HlsPlaylist playlist, HlsRendition? rendition, Uri? uri, IReadOnlyDictionary<string, string>? imports) : IDisposable
    {
        private readonly List<EncodedPacket> _pending = [];
        private readonly Dictionary<int, MediaTime?> _anchors = [];
        private readonly Dictionary<int, MediaTime[]> _ends = [];
        private readonly List<HlsSegment> _segments = [.. playlist.Segments];
        private readonly List<long> _prefix = Prefix(playlist);
        private Uri? _uri = uri;
        private TimeSpan _lastLoad = owner._format.Clock.Now;
        private bool _changed = true;
        private int _unchanged;
        private bool _stalled;
        private List<TrackInfo> _tracks = [];
        private int[] _numbers = [];
        private HlsSegmentData? _current;
        private int _currentIndex = -1;
        private int _at;
        private int _next;
        private MediaTime _base;
        private HashSet<(long, long, int)>? _lastCues;
        private HashSet<(long, long, int)>? _cues;
        private bool _warnedTracks;

        public HlsPlaylist Playlist { get; private set; } = playlist;

        public HlsRendition? Rendition { get; } = rendition;

        public MediaTime? FirstAnchor { get; private set; }

        public long FirstDiscontinuity { get; private set; }

        public int Start { get; } = StartIndex(playlist, owner._format.LiveStartSegments);

        public MediaTime Duration => new(_prefix[^1] - _prefix[Start], Rational.Nanosecond);

        /// <summary>Gets whether the playlist may still grow: live or EVENT, without EXT-X-ENDLIST, and with a URI to reload.</summary>
        private bool Growing => !_stalled && _uri is not null && !Playlist.HasEndList && Playlist.PlaylistType != HlsPlaylistType.Vod;

        public bool Owns(int number) => Array.IndexOf(_numbers, number) >= 0;

        /// <summary>Reads the first segment that can be read, keeping its tracks.</summary>
        public async ValueTask<bool> OpenAsync(bool async)
        {
            for (int i = Start; i < _segments.Count; i++)
            {
                if (await owner.ReadSegmentAsync(_segments[i], async).ConfigureAwait(false) is { } data)
                {
                    _current = data;
                    _currentIndex = i;
                    _next = i + 1;
                    _tracks = [.. data.Tracks];
                    FirstAnchor = data.Anchor is { } a ? a - Expected(i, HlsSegmentReader.NoTime) : null;
                    _anchors[i] = data.Anchor;
                    FirstDiscontinuity = _segments[i].DiscontinuitySequence;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Sets where the lane's first segment starts on the time line: its encoder time less the origin.</summary>
        public void SetBase(MediaTime origin) => _base = FirstAnchor is { } a ? a - origin : HlsSegmentReader.NoTime;

        public void NumberTracks(List<TrackInfo> all)
        {
            _numbers = new int[_tracks.Count];
            for (int i = 0; i < _tracks.Count; i++)
            {
                TrackInfo t = _tracks[i];
                int number = all.Count + 1;
                _numbers[i] = number;
                all.Add(Rendition is { } r
                    ? t with { Number = number, Name = r.Name, Language = r.Language ?? t.Language, IsDefault = r.IsDefault }
                    : t with { Number = number });
            }
        }

        public async ValueTask PlaceCurrentAsync(bool async)
        {
            if (_current is { } data)
            {
                await PlaceAsync(_currentIndex, data, async).ConfigureAwait(false);
            }
        }

        /// <summary>The next packet: one already read without an await, else the next segment's first.</summary>
        public ValueTask<EncodedPacket?> Peek(bool async) => _at < _pending.Count ? new(_pending[_at]) : PeekNextAsync(async);

        private async ValueTask<EncodedPacket?> PeekNextAsync(bool async)
        {
            while (_at >= _pending.Count)
            {
                _pending.Clear();
                _at = 0;
                if (_next >= _segments.Count && !await ReloadAsync(async).ConfigureAwait(false))
                {
                    return null;
                }

                int index = _next++;
                try
                {
                    if (await owner.ReadSegmentAsync(_segments[index], async).ConfigureAwait(false) is { } data)
                    {
                        await PlaceAsync(index, data, async).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (_pending.Count == 0)
                {
                    // Cancelled before any packet of the segment was kept: the next call reads it again.
                    _next = index;
                    throw;
                }
            }

            return _pending[_at];
        }

        public EncodedPacket Take() => _pending[_at++];

        /// <summary>Goes to the last keyframe of a track at or before a time, and returns that keyframe's time.</summary>
        public async ValueTask<MediaTime> SeekToKeyframeAsync(MediaTime time, int number, bool async)
        {
            int index = SegmentAt(time);
            bool steppedBack = false;
            while (true)
            {
                while (index < _segments.Count && !await LoadAsync(index, async).ConfigureAwait(false))
                {
                    index++;
                }

                if (index >= _segments.Count)
                {
                    return time;
                }

                int last = -1, first = -1;
                for (int i = 0; i < _pending.Count; i++)
                {
                    EncodedPacket p = _pending[i];
                    if (p.TrackNumber != number || !p.IsKeyframe)
                    {
                        continue;
                    }

                    first = first < 0 ? i : first;
                    if (p.Timestamp > time)
                    {
                        break;
                    }

                    last = i;
                }

                if (last < 0 && index > Start && !steppedBack)
                {
                    // The segment's first keyframe is after the time: the one before holds the keyframe wanted.
                    steppedBack = true;
                    index--;
                    continue;
                }

                int key = last >= 0 ? last : first;
                if (key < 0)
                {
                    return time;
                }

                Drop(key);
                return _pending[_at].Timestamp;
            }
        }

        /// <summary>Goes to the segment holding a time and skips the packets that end before it.</summary>
        public async ValueTask SeekFromAsync(MediaTime time, bool async)
        {
            int index = SegmentAt(time);

            // A cue from the segment before may still be showing.
            if (_tracks.All(t => t.Kind == TrackKind.Subtitle) && index > Start)
            {
                index--;
            }

            while (index < _segments.Count && !await LoadAsync(index, async).ConfigureAwait(false))
            {
                index++;
            }

            int first = 0;
            while (first < _pending.Count && _pending[first] is var p && p.Timestamp < time && p.Timestamp + (p.Duration ?? MediaTime.Zero) <= time)
            {
                first++;
            }

            Drop(first);
        }

        /// <summary>
        /// The offset of a discontinuity sequence, from its first segment in this lane: that segment starts where the EXTINF
        /// durations before it end, or later, where the segment before it ends, so no track's times go back.
        /// </summary>
        public async ValueTask<MediaTime> RegionOffsetAsync(long discontinuity, int index, HlsSegmentData data, bool async)
        {
            int first = index;
            while (first > Start && _segments[first - 1].DiscontinuitySequence == discontinuity)
            {
                first--;
            }

            HlsSegmentData? start = data;
            bool owned = false;
            for (int i = first; i <= index; i++)
            {
                if (i == index)
                {
                    start = data;
                    first = i;
                    break;
                }

                if (await owner.ReadSegmentAsync(_segments[i], async, quiet: true).ConfigureAwait(false) is { Anchor: not null } read)
                {
                    start = read;
                    owned = true;
                    first = i;
                    break;
                }
            }

            try
            {
                if (start.Anchor is not { } anchor)
                {
                    return HlsSegmentReader.NoTime - owner._origin;
                }

                MediaTime offset = Expected(first, _base) - anchor;
                if (first > Start && await EndsAsync(first - 1, async).ConfigureAwait(false) is { } ends)
                {
                    // Where the new times would start, track by track, against where the segment before ends.
                    MediaTime shift = start.Base!.Value + offset;
                    int[] map = Match(start.Tracks);
                    MediaTime bump = HlsSegmentReader.NoTime;
                    bool[] seen = new bool[map.Length];
                    foreach (EncodedPacket p in start.Packets)
                    {
                        int slot = SlotOf(start.Tracks, p.TrackNumber);
                        if (slot < 0 || seen[slot] || map[slot] < 0 || ends[map[slot]].Ticks == long.MinValue)
                        {
                            continue;
                        }

                        MediaTime end = ends[map[slot]];

                        seen[slot] = true;
                        MediaTime at = (p.DecodeTimestamp ?? p.Timestamp) + shift;
                        if (end - at > bump)
                        {
                            bump = end - at;
                        }
                    }

                    offset += bump;
                }

                return offset;
            }
            finally
            {
                if (owned)
                {
                    start.Dispose();
                }
            }
        }

        public void Dispose()
        {
            for (int i = _at; i < _pending.Count; i++)
            {
                _pending[i].Dispose();
            }

            _pending.Clear();
            _current?.Dispose();
        }

        private static List<long> Prefix(HlsPlaylist playlist)
        {
            List<long> prefix = new(playlist.Segments.Count + 1) { 0 };
            foreach (HlsSegment segment in playlist.Segments)
            {
                prefix.Add(prefix[^1] + segment.Duration.Rescale(Rational.Nanosecond).Ticks);
            }

            return prefix;
        }

        /// <summary>
        /// Where reading starts: the first segment, or for a live playlist (no type, no EXT-X-ENDLIST) the segment EXT-X-START
        /// names, else <paramref name="fromEnd"/> segments before the end (draft-pantos-hls-rfc8216bis 6.3.3).
        /// </summary>
        private static int StartIndex(HlsPlaylist playlist, int fromEnd)
        {
            int count = playlist.Segments.Count;
            if (playlist.HasEndList || playlist.PlaylistType != HlsPlaylistType.None || count == 0)
            {
                return 0;
            }

            if (playlist.StartOffset is { } offset)
            {
                long total = playlist.Segments.Sum(s => s.Duration.Rescale(Rational.Nanosecond).Ticks);
                long at = offset.Rescale(Rational.Nanosecond).Ticks;
                at = Math.Clamp(at < 0 ? total + at : at, 0, total);
                long sum = 0;
                for (int i = 0; i < count; i++)
                {
                    sum += playlist.Segments[i].Duration.Rescale(Rational.Nanosecond).Ticks;
                    if (sum > at)
                    {
                        return i;
                    }
                }

                return count - 1;
            }

            return Math.Max(0, count - Math.Max(1, fromEnd));
        }

        /// <summary>
        /// Reloads a playlist that may grow until it brings new segments (draft-pantos-hls-rfc8216bis 6.3.4): a target duration
        /// after the last load began, or half of it when that load brought nothing new. Returns <see langword="false"/> when it
        /// ends instead: EXT-X-ENDLIST, a cancel, or too many reloads that brought nothing.
        /// </summary>
        private async ValueTask<bool> ReloadAsync(bool async)
        {
            HlsFormat format = owner._format;
            while (Growing)
            {
                TimeSpan target = Playlist.TargetDuration is { } t && t.Ticks > 0
                    ? TimeSpan.FromSeconds(t.Seconds)
                    : TimeSpan.FromSeconds(_segments.Count > 0 ? Math.Max(1, _segments[^1].Duration.Seconds) : 6);
                await format.Clock.Wait(_lastLoad + (_changed ? target : target / 2) - format.Clock.Now, async, owner.Token).ConfigureAwait(false);
                _lastLoad = format.Clock.Now;
                int added;
                try
                {
                    (HlsPlaylist next, Uri final) = await owner.LoadAsync(_uri!, imports, async).ConfigureAwait(false);
                    _uri = final;
                    added = Append(next);
                    Playlist = next;
                }
                catch (Exception e) when (format.MissingSegments != DecodeErrorMode.Throw && Skippable(e))
                {
                    owner.Warn("hls-reload-failed", $"Reloading the playlist {_uri} failed: {e.Message}");
                    added = 0;
                }

                _changed = added > 0;
                if (_changed)
                {
                    _unchanged = 0;
                    return true;
                }

                if (Growing && ++_unchanged > format.MaxStalledReloads)
                {
                    owner.Warn("hls-live-stalled", $"The live playlist {_uri} brought no new segment in {_unchanged} reloads in a row; reading ends.");
                    _stalled = true;
                }
            }

            return false;
        }

        /// <summary>Adds the segments of a reloaded playlist that come after the last one known, by media sequence number.</summary>
        private int Append(HlsPlaylist next)
        {
            long last = _segments.Count > 0 ? _segments[^1].MediaSequence : long.MinValue;
            int added = 0;
            foreach (HlsSegment segment in next.Segments)
            {
                if (segment.MediaSequence <= last)
                {
                    continue;
                }

                if (added == 0 && _segments.Count > 0 && segment.MediaSequence > last + 1)
                {
                    owner.Warn("hls-live-behind", $"Segments {last + 1} to {segment.MediaSequence - 1} left the live playlist {_uri} before they were read.");
                }

                HlsLoader.Key(segment.Keys);
                if (segment.Map is { } map)
                {
                    HlsLoader.Key(map.Keys);
                }

                _segments.Add(segment);
                _prefix.Add(_prefix[^1] + segment.Duration.Rescale(Rational.Nanosecond).Ticks);
                added++;
            }

            return added;
        }

        /// <summary>Where the EXTINF durations place segment <paramref name="index"/>'s start, given where the first one starts.</summary>
        private MediaTime Expected(int index, MediaTime first) => first + new MediaTime(_prefix[index] - _prefix[Start], Rational.Nanosecond);

        private int SegmentAt(MediaTime time)
        {
            int index = Start;
            for (int i = Start; i < _segments.Count; i++)
            {
                if (Expected(i, _base) <= time)
                {
                    index = i;
                }
                else
                {
                    break;
                }
            }

            return index;
        }

        /// <summary>Reads segment <paramref name="index"/> into the pending packets, the next segment to read after it.</summary>
        private async ValueTask<bool> LoadAsync(int index, bool async)
        {
            DropAll();
            _next = index + 1;
            _lastCues = null;
            if (await owner.ReadSegmentAsync(_segments[index], async).ConfigureAwait(false) is not { } data)
            {
                return false;
            }

            await PlaceAsync(index, data, async).ConfigureAwait(false);
            return _pending.Count > 0;
        }

        private async ValueTask<MediaTime?> AnchorAsync(int index, bool async)
        {
            if (_anchors.TryGetValue(index, out MediaTime? known))
            {
                return known;
            }

            using HlsSegmentData? data = await owner.ReadSegmentAsync(_segments[index], async, quiet: true).ConfigureAwait(false);
            MediaTime? anchor = data?.Anchor;
            _anchors[index] = anchor;
            return anchor;
        }

        private void Drop(int count)
        {
            for (int i = _at; i < count; i++)
            {
                _pending[i].Dispose();
            }

            _at = Math.Max(_at, count);
        }

        private void DropAll()
        {
            Drop(_pending.Count);
            _pending.Clear();
            _at = 0;
        }

        /// <summary>Moves a segment's packets onto the time line and numbers them as the lane's tracks, into the pending list.</summary>
        private async ValueTask PlaceAsync(int index, HlsSegmentData data, bool async)
        {
            using (data)
            {
                _anchors[index] = data.Anchor;
                MediaTime shift = await ShiftAsync(index, data, async).ConfigureAwait(false);
                int[] map = Match(data.Tracks);
                bool subtitles = data.Tracks.Count == 1 && data.Tracks[0].Kind == TrackKind.Subtitle;
                _cues = subtitles ? [] : null;
                foreach (EncodedPacket packet in data.Packets)
                {
                    int slot = SlotOf(data.Tracks, packet.TrackNumber);
                    if (slot < 0 || map[slot] < 0)
                    {
                        packet.Dispose();
                        continue;
                    }

                    packet.TrackNumber = _numbers[map[slot]];
                    packet.Timestamp += shift;
                    if (packet.DecodeTimestamp is { } dts)
                    {
                        packet.DecodeTimestamp = dts + shift;
                    }

                    if (_cues is not null && Repeated(packet))
                    {
                        packet.Dispose();
                        continue;
                    }

                    _pending.Add(packet);
                }

                data.Packets.Clear();
                _lastCues = _cues;
                _ends[index] = EndsOf(_pending, 0, _tracks.Count, n => Array.IndexOf(_numbers, n));
                if (Growing)
                {
                    // A live playlist reads on for hours: forget what is far behind.
                    _anchors.Remove(index - 64);
                    _ends.Remove(index - 64);
                }
            }

            if (_current is not null)
            {
                _current = null;
            }
        }

        /// <summary>What moves a segment's packets onto the time line.</summary>
        private async ValueTask<MediaTime> ShiftAsync(int index, HlsSegmentData data, bool async)
        {
            MediaTime expected = Expected(index, _base);
            if (data.OnTimeline)
            {
                return HlsSegmentReader.NoTime;
            }

            if (data.Base is not { } b || data.Anchor is not { } anchor)
            {
                // Nothing in the segment says when it starts: where the durations before it end.
                return expected - FirstPacketTime(data);
            }

            MediaTime offset = await owner.OffsetAsync(this, _segments[index].DiscontinuitySequence, index, data, async).ConfigureAwait(false);
            MediaTime shift = b + offset;
            if (data.Wraps)
            {
                long miss = (expected - (anchor + offset)).Rescale(HlsSegmentReader.Mpeg2Clock).Ticks;
                long wraps = (long)Math.Round(miss / (double)WrapTicks);
                if (wraps != 0)
                {
                    shift += new MediaTime(wraps * WrapTicks, HlsSegmentReader.Mpeg2Clock);
                }
            }

            return shift;
        }

        /// <summary>Where each of the lane's tracks ends in segment <paramref name="index"/>, on the time line; null when it cannot be read.</summary>
        private async ValueTask<MediaTime[]?> EndsAsync(int index, bool async)
        {
            if (_ends.TryGetValue(index, out MediaTime[]? known))
            {
                return known;
            }

            using HlsSegmentData? data = await owner.ReadSegmentAsync(_segments[index], async, quiet: true).ConfigureAwait(false);
            if (data is null || data.OnTimeline)
            {
                return null;
            }

            MediaTime shift = await ShiftAsync(index, data, async).ConfigureAwait(false);
            int[] map = Match(data.Tracks);
            List<EncodedPacket> placed = [];
            foreach (EncodedPacket p in data.Packets)
            {
                int slot = SlotOf(data.Tracks, p.TrackNumber);
                if (slot >= 0 && map[slot] >= 0)
                {
                    p.TrackNumber = map[slot];
                    p.Timestamp += shift;
                    p.DecodeTimestamp = p.DecodeTimestamp is { } dts ? dts + shift : null;
                    placed.Add(p);
                }
            }

            MediaTime[] ends = EndsOf(placed, 0, _tracks.Count, n => n);
            _ends[index] = ends;
            return ends;
        }

        /// <summary>Each track's latest decode time plus duration (or one tick of its time base) among packets.</summary>
        private static MediaTime[] EndsOf(List<EncodedPacket> packets, int from, int tracks, Func<int, int> slotOf)
        {
            MediaTime[] ends = new MediaTime[tracks];
            Array.Fill(ends, new MediaTime(long.MinValue, Rational.Nanosecond));
            for (int i = from; i < packets.Count; i++)
            {
                EncodedPacket p = packets[i];
                int slot = slotOf(p.TrackNumber);
                if (slot < 0)
                {
                    continue;
                }

                MediaTime at = p.DecodeTimestamp ?? p.Timestamp;
                MediaTime end = at + (p.Duration ?? new MediaTime(1, at.TimeBase));
                if (ends[slot].Ticks == long.MinValue || end > ends[slot])
                {
                    ends[slot] = end;
                }
            }

            return ends;
        }

        /// <summary>Whether a WebVTT cue repeats one the previous segment gave, as segmenters repeat cues that cross a boundary.</summary>
        private bool Repeated(EncodedPacket packet)
        {
            (long, long, int) key = (packet.Timestamp.Rescale(new Rational(1, 1000)).Ticks, (packet.Duration ?? MediaTime.Zero).Rescale(new Rational(1, 1000)).Ticks, HashOf(packet.Data.Span));
            _cues!.Add(key);
            return _lastCues is not null && _lastCues.Contains(key);
        }

        private static int HashOf(ReadOnlySpan<byte> data)
        {
            HashCode hash = default;
            hash.AddBytes(data);
            return hash.ToHashCode();
        }

        private static MediaTime FirstPacketTime(HlsSegmentData data)
        {
            MediaTime? min = null;
            foreach (EncodedPacket p in data.Packets)
            {
                if (min is null || p.Timestamp < min.Value)
                {
                    min = p.Timestamp;
                }
            }

            return min ?? HlsSegmentReader.NoTime;
        }

        private static int SlotOf(IReadOnlyList<TrackInfo> tracks, int number)
        {
            for (int i = 0; i < tracks.Count; i++)
            {
                if (tracks[i].Number == number)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>Matches a segment's tracks to the lane's, in order, by kind and codec; -1 for one that has no match.</summary>
        private int[] Match(IReadOnlyList<TrackInfo> tracks)
        {
            int[] map = new int[tracks.Count];
            bool[] used = new bool[_tracks.Count];
            for (int i = 0; i < tracks.Count; i++)
            {
                map[i] = -1;
                for (int j = 0; j < _tracks.Count; j++)
                {
                    if (!used[j] && _tracks[j].Kind == tracks[i].Kind && _tracks[j].CodecId == tracks[i].CodecId)
                    {
                        map[i] = j;
                        used[j] = true;
                        break;
                    }
                }

                if (map[i] < 0 && !_warnedTracks)
                {
                    _warnedTracks = true;
                    owner.Warn("hls-track-changed", $"A segment has a {tracks[i].Kind} track ({tracks[i].CodecId}) the first segment did not have; its packets are left out.");
                }
            }

            return map;
        }
    }
}
