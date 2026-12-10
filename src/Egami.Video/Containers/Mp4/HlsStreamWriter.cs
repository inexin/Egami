using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using Egami.Video.Subtitles;

namespace Egami.Video.Containers.Mp4;

/// <summary>
/// The HLS side of <see cref="Mp4SegmentWriter"/> when <see cref="Mp4SegmentOptions.Hls"/> is set (draft-pantos-hls-rfc8216bis-22):
/// writes each segment (encrypted with AES-128 when asked, or into one file a track with byte ranges), cuts the subtitle tracks
/// into WebVTT segments at the same times, and writes the media, I-frame and multivariant playlists, after each segment for
/// event and live playlists.
/// </summary>
internal sealed class HlsStreamWriter : IDisposable
{
    private const string MapLine = "X-TIMESTAMP-MAP=MPEGTS:0,LOCAL:00:00:00.000";

    private readonly Func<string, Stream> _open;
    private readonly Action<string>? _delete;
    private readonly HlsWriteOptions _options;
    private readonly HlsEncryption? _encryption;
    private readonly Mp4Fragmenter _fragmenter;
    private readonly Action<MediaWarning>? _warnings;
    private readonly MediaContext _context;
    private readonly Dictionary<FragmentTrack, Lane> _lanes = [];
    private readonly List<Lane> _subtitleLanes = [];
    private readonly Dictionary<FragmentTrack, Lane> _iframes = [];
    private readonly List<byte[]> _keys = [];
    private readonly Aes? _aes;
    private bool _masterWritten;
    private int _target;
    private bool _targetWarned;

    public HlsStreamWriter(Func<string, Stream> open, Action<string>? delete, HlsWriteOptions options, Mp4Fragmenter fragmenter, IReadOnlyList<TrackInfo> subtitles, TimeSpan segmentDuration, MediaContext context)
    {
        _open = open;
        _delete = delete;
        _options = options;
        _encryption = options.Encryption;
        _fragmenter = fragmenter;
        _context = context;
        _warnings = context.Warnings;
        _target = Math.Max(1, (int)Math.Round(segmentDuration.TotalSeconds, MidpointRounding.AwayFromZero));
        foreach (FragmentTrack track in fragmenter.Tracks)
        {
            Lane lane = new(Mp4SegmentWriter.NameOf(track), track, null);
            _lanes[track] = lane;
            if (options.IFramePlaylists && track.Input.Kind == TrackKind.Video)
            {
                _iframes[track] = new Lane(lane.Name + "-iframes", track, null);
            }
        }

        foreach (TrackInfo subtitle in subtitles)
        {
            _subtitleLanes.Add(new Lane($"subtitles{subtitle.Number}", null, subtitle));
        }

        if (_encryption is { } e)
        {
            _aes = Aes.Create();
            if (e.Key is { } key)
            {
                _keys.Add(key.ToArray());
            }
        }
    }

    public bool ByteRanges => _options.ByteRanges;

    /// <summary>Gets whether this writer writes master.m3u8; <see cref="HlsPackager"/> writes its own.</summary>
    public bool WritesMaster { get; init; } = true;

    /// <summary>Gets or sets what runs after each cut, once the segments and playlists are written.</summary>
    public Action? Cut { get; set; }

    /// <summary>Gets the subtitle tracks, with their file names.</summary>
    public IReadOnlyList<(TrackInfo Track, string Name)> Subtitles => [.. _subtitleLanes.Select(l => (l.Subtitle!, l.Name))];

    private bool Rewrites => _options.PlaylistType != HlsPlaylistType.Vod;

    private bool Live => _options.PlaylistType == HlsPlaylistType.None;

    /// <summary>Checks the options against the tracks and the other playlists before anything is written.</summary>
    public static void Check(HlsWriteOptions options, SegmentPlaylists playlists)
    {
        if ((playlists & SegmentPlaylists.Hls) == 0)
        {
            throw new ArgumentException("Mp4SegmentOptions.Hls needs SegmentPlaylists.Hls in Playlists.", nameof(options));
        }

        if (!Enum.IsDefined(options.PlaylistType))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "HlsWriteOptions.PlaylistType is not a playlist type.");
        }

        if (options.WindowSegments < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "HlsWriteOptions.WindowSegments must be at least 1.");
        }

        bool dash = (playlists & SegmentPlaylists.Dash) != 0;
        if (dash && options.ByteRanges)
        {
            throw new NotSupportedException("DASH is not written with HLS byte ranges: leave SegmentPlaylists.Dash out of Playlists, or ByteRanges off.");
        }

        if (dash && options.Encryption is not null)
        {
            throw new NotSupportedException("DASH cannot describe HLS AES-128 encryption: leave SegmentPlaylists.Dash out of Playlists.");
        }

        if (dash && options.DeleteOldSegments)
        {
            throw new NotSupportedException("The DASH manifest lists every segment, so old segments cannot be deleted: leave SegmentPlaylists.Dash out of Playlists.");
        }

        if (options.ByteRanges && options.DeleteOldSegments)
        {
            throw new NotSupportedException("Old segments cannot be deleted from a file a track: leave DeleteOldSegments or ByteRanges off.");
        }

        if (options.DeleteOldSegments && options.PlaylistType != HlsPlaylistType.None)
        {
            throw new ArgumentException("DeleteOldSegments is for live playlists (PlaylistType None).", nameof(options));
        }

        if (options.IFramePlaylists && options.Encryption is not null)
        {
            throw new NotSupportedException("I-frame playlists are not written for encrypted segments.");
        }

        if (options.Encryption is { } e)
        {
            if (e.Key is { } key)
            {
                if (key.Length != 16)
                {
                    throw new ArgumentException("An AES-128 key has 16 bytes.", nameof(options));
                }

                if (string.IsNullOrEmpty(e.KeyUri))
                {
                    throw new ArgumentException("HlsEncryption.KeyUri is required with a Key: the playlists point players at it.", nameof(options));
                }

                if (e.KeyRotation != 0)
                {
                    throw new ArgumentException("HlsEncryption.KeyRotation needs random keys: leave Key unset.", nameof(options));
                }
            }

            if (e.KeyRotation < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "HlsEncryption.KeyRotation cannot be negative.");
            }

            if (!Enum.IsDefined(e.Iv))
            {
                throw new ArgumentOutOfRangeException(nameof(options), "HlsEncryption.Iv is not an IV mode.");
            }
        }
    }

    /// <summary>Writes a track's init segment: its own file, or the start of the track's file with byte ranges.</summary>
    public void WriteInit(FragmentTrack track, BoxWriter init)
    {
        Lane lane = _lanes[track];
        if (_options.ByteRanges)
        {
            lane.File = _open($"{lane.Name}.mp4");
            init.WriteTo(lane.File);
            lane.InitLength = init.Length;
            lane.Written = init.Length;
            lane.File.Flush();
            return;
        }

        using Stream stream = _open($"{lane.Name}-init.mp4");
        init.WriteTo(stream);
    }

    /// <summary>
    /// Writes one segment of a track: <paramref name="head"/> (styp and sidx, empty with byte ranges), <paramref name="moof"/>
    /// (moof and mdat's header) and the ready samples. <paramref name="keySize"/> is the first sample's size when it is a
    /// keyframe, else -1.
    /// </summary>
    public void WriteSegment(FragmentTrack track, uint number, BoxWriter head, BoxWriter moof, int keySize, long duration)
    {
        Lane lane = _lanes[track];
        long msn = number - 1;
        long plain = head.Length + moof.Length + track.ReadyBytes;
        int key = -1;
        byte[]? iv = null;
        if (_encryption is { } e)
        {
            key = e.KeyRotation > 0 ? (int)(msn / e.KeyRotation) : 0;
            EnsureKey(key);
            iv = e.Iv == HlsIvMode.Random ? RandomNumberGenerator.GetBytes(16) : SequenceIv(msn);
        }

        string uri = _options.ByteRanges ? $"{lane.Name}.mp4" : $"{lane.Name}-{number:D5}.m4s";
        Stream stream = _options.ByteRanges ? lane.File! : _open(uri);
        long offset = _options.ByteRanges ? lane.Written : 0;
        long length = plain;
        try
        {
            if (key >= 0)
            {
                using ICryptoTransform encryptor = _aes!.CreateEncryptor(_keys[key], iv);
                using CryptoStream crypto = new(stream, encryptor, CryptoStreamMode.Write, leaveOpen: true);
                head.WriteTo(crypto);
                moof.WriteTo(crypto);
                track.Data.WriteTo(crypto, track.ReadyBytes);
                crypto.FlushFinalBlock();
                length = (plain / 16 + 1) * 16;
            }
            else
            {
                head.WriteTo(stream);
                moof.WriteTo(stream);
                track.Data.WriteTo(stream, track.ReadyBytes);
            }

            if (_options.ByteRanges)
            {
                stream.Flush();
            }
        }
        finally
        {
            if (!_options.ByteRanges)
            {
                stream.Dispose();
            }
        }

        lane.Written += length;
        double seconds = (double)duration / track.Timescale;
        lane.Add(new Entry(msn, seconds, uri, _options.ByteRanges ? new HlsByteRange(offset, length) : null, key, iv));
        if (keySize >= 0 && _iframes.TryGetValue(track, out Lane? iframes))
        {
            long range = head.Length + moof.Length + keySize;
            iframes.Add(new Entry(msn, seconds, uri, new HlsByteRange(offset, range), -1, null));
        }
    }

    /// <summary>After each cut: the subtitle segments for the same time, then the playlists of event and live streams.</summary>
    public void SegmentsWritten()
    {
        FragmentTrack reference = _fragmenter.Reference;
        if (_subtitleLanes.Count > 0 && reference.Fragments.Count > _subtitleLanes[0].Entries.Count)
        {
            (long start, long length, _) = reference.Fragments[^1];
            double from = (double)(start - reference.Offset) / reference.Timescale;
            double to = from + (double)length / reference.Timescale;
            foreach (Lane lane in _subtitleLanes)
            {
                WriteSubtitles(lane, from, to);
            }
        }

        if (Rewrites)
        {
            WritePlaylists(final: false);
        }

        Cut?.Invoke();
    }

    /// <summary>Gets each video track's I-frame playlist, by file name, with its peak bitrate.</summary>
    public Dictionary<FragmentTrack, (string Uri, long Bandwidth)> IFrames()
    {
        Dictionary<FragmentTrack, (string Uri, long Bandwidth)> iframes = [];
        foreach ((FragmentTrack track, Lane lane) in _iframes)
        {
            long peak = lane.Entries.Count == 0 ? 0 : (long)Math.Ceiling(lane.Entries.Max(e => e.Range!.Value.Length * 8 / Math.Max(e.Duration, 0.001)));
            iframes[track] = ($"{lane.Name}.m3u8", peak);
        }

        return iframes;
    }

    /// <summary>Adds a subtitle packet's cues to its track; false when the packet is not a subtitle track's.</summary>
    public bool AddSubtitle(EncodedPacket packet)
    {
        foreach (Lane lane in _subtitleLanes)
        {
            if (lane.Subtitle!.Number == packet.TrackNumber)
            {
                SubtitleDocument document = SubtitleDocument.FromPackets(lane.Subtitle, [packet], null, _context);
                foreach (SubtitleCue cue in document.Cues.Where(c => !c.IsComment))
                {
                    // Each packet is read on its own, so cues from SubRip and the like all come numbered 1. A cue keeps its
                    // identifier where it is new to the track and gets the next free number otherwise: players such as hls.js
                    // drop a cue whose identifier they already have, which also drops the copy of a cue that crosses into the
                    // next segment, as it should.
                    if (cue.Id is null || !lane.CueIds.Add(cue.Id))
                    {
                        string id;
                        do
                        {
                            id = (++lane.CueNumber).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        }
                        while (!lane.CueIds.Add(id));

                        cue.Id = id;
                    }

                    lane.Cues.Add(cue);
                }
                return true;
            }
        }

        return false;
    }

    /// <summary>Writes the playlists for the end of the stream.</summary>
    public void Finish()
    {
        // The cues that start after the last segment's end go in it too.
        foreach (Lane lane in _subtitleLanes)
        {
            if (lane.Cues.Count > 0 && lane.Entries.Count > 0)
            {
                WriteVtt(lane.Entries[^1].Uri, [.. lane.Cues.Where(c => c.End.Seconds > lane.Entries[^1].From)]);
                lane.Cues.Clear();
            }
        }

        WritePlaylists(final: true);
    }

    public void Dispose()
    {
        foreach (Lane lane in _lanes.Values)
        {
            lane.File?.Dispose();
            lane.File = null;
        }

        _aes?.Dispose();
    }

    private static byte[] SequenceIv(long msn)
    {
        byte[] iv = new byte[16];
        BinaryPrimitives.WriteInt64BigEndian(iv.AsSpan(8), msn);
        return iv;
    }

    private static string Hex(byte[] bytes) => "0x" + Convert.ToHexString(bytes);

    private static string Seconds(double value) => value.ToString("0.000000", CultureInfo.InvariantCulture);

    private void EnsureKey(int index)
    {
        while (_keys.Count <= index)
        {
            byte[] key = RandomNumberGenerator.GetBytes(16);
            _keys.Add(key);
            using Stream stream = _open(KeyFile(_keys.Count - 1));
            stream.Write(key);
        }
    }

    private static string KeyFile(int index) => $"key{index + 1}.key";

    private string KeyUri(int index) => _encryption!.Key is not null ? _encryption.KeyUri! : (_encryption.KeyUri ?? "") + KeyFile(index);

    private void WriteSubtitles(Lane lane, double from, double to)
    {
        int number = lane.Entries.Count + 1;
        string uri = $"{lane.Name}-{number:D5}.vtt";

        // The cues held either cross into this segment or came late; a cue that runs on is written again in the next segment,
        // as segmenters do and readers expect.
        WriteVtt(uri, [.. lane.Cues.Where(c => c.Start.Seconds < to)]);
        lane.Add(new Entry(number - 1, to - from, uri, null, -1, null) { From = from });
        lane.Cues.RemoveAll(c => c.End.Seconds <= to);
    }

    private void WriteVtt(string uri, List<SubtitleCue> cues)
    {
        SubtitleDocument document = new(SubtitleFormat.WebVtt);
        document.Cues.AddRange(cues.Select(c => c.Clone()));
        string text = document.ToText(SubtitleFormat.WebVtt, null, _context).Replace("\r\n", "\n", StringComparison.Ordinal);
        // The header's first line, the timestamp map, then the blank line that ends the header.
        int line = text.IndexOf('\n', StringComparison.Ordinal);
        string first = line < 0 ? text : text[..line], rest = line < 0 ? "" : text[(line + 1)..].TrimStart('\n');
        text = $"{first}\n{MapLine}\n\n{rest}";
        SegmentPlaylistWriter.Write(_open, uri, text);
    }

    private void WritePlaylists(bool final)
    {
        int target = _target;
        foreach (Lane lane in _lanes.Values.Concat(_iframes.Values).Concat(_subtitleLanes))
        {
            foreach (Entry entry in lane.Entries)
            {
                target = Math.Max(target, (int)Math.Round(entry.Duration, MidpointRounding.AwayFromZero));
            }
        }

        if (target > _target && Rewrites && !_targetWarned)
        {
            _warnings?.Invoke(new MediaWarning("hls-target-duration", $"A segment lasts longer than the target duration of {_target} s, which rose to {target} s; cut keyframes at most {_target} s apart for a steady live playlist.", null));
            _targetWarned = true;
        }

        _target = target;
        bool endList = final && (!Live || _options.EndListOnFinish);
        foreach (Lane lane in _lanes.Values)
        {
            WriteMedia(lane, $"{lane.Name}-init.mp4", endList, iframesOnly: false);
        }

        foreach (Lane lane in _iframes.Values)
        {
            WriteMedia(lane, $"{_lanes[lane.Track!].Name}-init.mp4", endList, iframesOnly: true);
        }

        foreach (Lane lane in _subtitleLanes)
        {
            WriteMedia(lane, null, endList, iframesOnly: false);
        }

        if (WritesMaster && (final || !_masterWritten))
        {
            SegmentPlaylistWriter.Master(_open, _fragmenter.Tracks, Subtitles, IFrames());
            _masterWritten = true;
        }
    }

    private void WriteMedia(Lane lane, string? map, bool endList, bool iframesOnly)
    {
        int first = 0;
        if (Live)
        {
            first = Math.Max(0, lane.Entries.Count - _options.WindowSegments);
            double shown = lane.Entries.Skip(first).Sum(e => e.Duration);
            while (first > 0 && shown < 3 * _target)
            {
                first--;
                shown += lane.Entries[first].Duration;
            }

            if (_options.DeleteOldSegments && !iframesOnly)
            {
                // Kept until another window has passed: a client that loaded an older playlist may still ask for them.
                int keep = first - _options.WindowSegments;
                while (lane.Deleted < keep)
                {
                    DeleteFile(lane.Entries[lane.Deleted].Uri);
                    lane.Deleted++;
                }
            }
        }

        StringBuilder text = new("#EXTM3U\n#EXT-X-VERSION:7\n");
        text.Append(CultureInfo.InvariantCulture, $"#EXT-X-TARGETDURATION:{_target}\n");
        long sequence = lane.Entries.Count > first ? lane.Entries[first].Sequence : lane.Entries.Count;
        text.Append(CultureInfo.InvariantCulture, $"#EXT-X-MEDIA-SEQUENCE:{sequence}\n");
        if (!Live)
        {
            text.Append(_options.PlaylistType == HlsPlaylistType.Vod ? "#EXT-X-PLAYLIST-TYPE:VOD\n" : "#EXT-X-PLAYLIST-TYPE:EVENT\n");
        }

        if (iframesOnly)
        {
            text.Append("#EXT-X-I-FRAMES-ONLY\n");
        }

        if (lane.Subtitle is null)
        {
            text.Append("#EXT-X-INDEPENDENT-SEGMENTS\n");
        }

        if (map is not null)
        {
            text.Append(CultureInfo.InvariantCulture, $"#EXT-X-MAP:URI=\"{(_options.ByteRanges ? $"{_lanes[lane.Track!].Name}.mp4" : map)}\"");
            if (_options.ByteRanges)
            {
                text.Append(CultureInfo.InvariantCulture, $",BYTERANGE=\"{_lanes[lane.Track!].InitLength}@0\"");
            }

            text.Append('\n');
        }

        int lastKey = -1;
        for (int i = first; i < lane.Entries.Count; i++)
        {
            Entry entry = lane.Entries[i];
            if (entry.Key >= 0 && (entry.Key != lastKey || _encryption!.Iv == HlsIvMode.Random))
            {
                text.Append(CultureInfo.InvariantCulture, $"#EXT-X-KEY:METHOD=AES-128,URI=\"{KeyUri(entry.Key)}\"");
                if (_encryption!.Iv == HlsIvMode.Random)
                {
                    text.Append(CultureInfo.InvariantCulture, $",IV={Hex(entry.Iv!)}");
                }

                text.Append('\n');
                lastKey = entry.Key;
            }

            if (i == first && _options.ProgramDateTime is { } start)
            {
                DateTimeOffset at = start.ToUniversalTime().AddSeconds(lane.StartOf(i));
                text.Append(CultureInfo.InvariantCulture, $"#EXT-X-PROGRAM-DATE-TIME:{at:yyyy-MM-dd'T'HH:mm:ss.fff'Z'}\n");
            }

            text.Append(CultureInfo.InvariantCulture, $"#EXTINF:{Seconds(entry.Duration)},\n");
            if (entry.Range is { } range)
            {
                text.Append(CultureInfo.InvariantCulture, $"#EXT-X-BYTERANGE:{range.Length}@{range.Offset}\n");
            }

            text.Append(entry.Uri).Append('\n');
        }

        if (endList)
        {
            text.Append("#EXT-X-ENDLIST\n");
        }

        SegmentPlaylistWriter.Write(_open, $"{lane.Name}.m3u8", text.ToString());
    }

    private void DeleteFile(string name)
    {
        if (_delete is { } delete)
        {
            delete(name);
        }
        else if (_options.Delete is { } callback)
        {
            callback(name);
        }
    }

    private sealed record Entry(long Sequence, double Duration, string Uri, HlsByteRange? Range, int Key, byte[]? Iv)
    {
        /// <summary>Gets where a subtitle segment starts, in seconds.</summary>
        public double From { get; init; }
    }

    private sealed class Lane(string name, FragmentTrack? track, TrackInfo? subtitle)
    {
        private readonly List<double> _starts = [];

        public string Name { get; } = name;

        public FragmentTrack? Track { get; } = track;

        public TrackInfo? Subtitle { get; } = subtitle;

        public List<Entry> Entries { get; } = [];

        public List<SubtitleCue> Cues { get; } = [];

        public HashSet<string> CueIds { get; } = [];

        public int CueNumber { get; set; }

        public Stream? File { get; set; }

        public long InitLength { get; set; }

        public long Written { get; set; }

        public int Deleted { get; set; }

        public void Add(Entry entry)
        {
            _starts.Add(_starts.Count == 0 ? 0 : _starts[^1] + Entries[^1].Duration);
            Entries.Add(entry);
        }

        /// <summary>Gets where entry <paramref name="index"/> starts, in seconds from the first segment.</summary>
        public double StartOf(int index) => _starts[index];
    }
}
