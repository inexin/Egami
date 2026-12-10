using System.Globalization;

using Egami.Pixels;
using Egami.Video.Audio;
using Egami.Video.Audio.Codecs.Aac;
using Egami.Video.Audio.Codecs.Ac3;
using Egami.Video.Audio.Codecs.Mp3;

namespace Egami.Video.Containers.MpegTs;

/// <summary>
/// Reads one program of an MPEG transport stream (ITU-T H.222.0 | ISO/IEC 13818-1). The packets are read in place from a window
/// over the file; each elementary stream's PES packets (2.4.3.6) are gathered in a buffer of its own, which grows to the
/// largest access unit and is kept, so reading allocates per packet given out, never per transport packet.
/// </summary>
/// <remarks>
/// Opening reads the program association table and the program map tables, picks the program, then reads on until each of its
/// streams has shown its first header (a sequence parameter set, an audio frame header) and timestamp, keeping the packets made
/// on the way. Their timestamps are moved to start at zero once the program's first presentation time is known.
/// </remarks>
internal sealed class MpegTsDemuxer : IDemuxer, ISavesReadState
{
    private const int WindowBytes = 192 * 1024;
    private const int TicksPerSecond = TsClock.Rate;
    private static readonly Rational TimeBase = new(1, TicksPerSecond);

    private readonly MediaInput _input;
    private readonly MediaContext _context;
    private readonly byte[] _window = new byte[WindowBytes];
    private readonly int _spacing;
    private readonly int _syncOffset;
    private readonly long _dataStart;
    private readonly TsStream?[] _byPid = new TsStream?[8192];
    private readonly List<TsStream> _streams = [];
    private readonly Queue<EncodedPacket> _ready = new();
    private readonly List<(long Time, long Position, TsClock.State Clock)> _keyframes = [];
    private TsStream? _seekStream;

    // Seeking: whether reading goes on unbroken from the start (so keyframes go in the index), and the stream a seek looks
    // through with the keyframes it found and the time past which it stops.
    private bool _indexing = true;
    private bool? _continuous;
    private TsStream? _scanStream;
    private readonly List<(long Time, long Position, TsClock.State Clock)> _scanFound = [];
    private long _scanUntil;
    private bool _scanDone;
    private byte[]? _sampleBuffer;
    private long _windowStart;
    private int _at;
    private int _end;
    private bool _endOfInput;
    private bool _ended;
    private long _packetPosition;
    private TsClock _clock = new(0);
    private long _origin;
    private bool _probing = true;
    private bool _warnedScrambled;
    private bool _warnedBlocks;
    private bool _indexComplete;

    // The tables read while opening.
    private readonly TsSectionReader?[] _sections = new TsSectionReader?[8192];
    private readonly List<byte[]> _completed = [];
    private readonly List<(int Program, int Pid)> _programs = [];
    private readonly bool[] _patSections = new bool[256];
    private readonly Dictionary<int, TsProgramMap> _pmts = [];
    private int _patLast = -1;
    private bool _patComplete;
    private int _program = -1;
    private int _pmtPid = -1;
    private int _pmtVersion = -1;

    public MpegTsDemuxer(Stream stream, MediaContext context, bool leaveOpen, int? programNumber)
    {
        _input = new MediaInput(stream, leaveOpen, MpegTsFormat.Instance.Name, context);
        _context = context;
        try
        {
            _windowStart = _input.Position;
            Refill(8 * 204);
            ReadOnlySpan<byte> head = _window.AsSpan(0, _end);
            if (!TsSync.Find(head, 3, out int offset, out _spacing) && !(_endOfInput && TsSync.Find(head, 1, out offset, out _spacing)))
            {
                throw _input.Corrupt(_windowStart, "No transport stream packets were found.");
            }

            // An M2TS packet's 4-byte arrival stamp comes before its sync byte.
            _syncOffset = _spacing == 192 ? 4 : 0;
            _at = offset >= _syncOffset ? offset - _syncOffset : offset + TsSync.PacketBytes;
            _dataStart = _windowStart + _at;

            Probe(programNumber);
            Tracks = [.. _streams.Select(s => s.Track!)];
            double start = ((_origin % (1L << 33)) + (1L << 33)) % (1L << 33) / (double)TicksPerSecond;
            Info = new MediaInfo
            {
                FormatName = MpegTsFormat.Instance.Name,
                Duration = CanSeek ? ReadDuration() : null,
                Tracks = Tracks,
                Tags = new Dictionary<string, string> { ["start_time"] = start.ToString("0.000000", CultureInfo.InvariantCulture) },
            };
        }
        catch
        {
            DisposeReady();
            _input.Dispose();
            throw;
        }
    }

    public MediaInfo Info { get; }

    public IReadOnlyList<TrackInfo> Tracks { get; }

    public bool CanSeek => _input.CanSeek;

    /// <summary>Gets the program's first presentation time as the file holds it, in 90 kHz ticks: what the timestamps are moved by.</summary>
    internal long Origin => _origin;

    public EncodedPacket? ReadPacket()
    {
        while (_ready.Count == 0)
        {
            if (_ended)
            {
                return null;
            }

            if (!NextPacket(out int at))
            {
                Flush();
                _ended = true;
                continue;
            }

            HandlePacket(at);
        }

        return _ready.Dequeue();
    }

    /// <summary>
    /// Seeks to the last keyframe of the track (the first video track by default) at or before <paramref name="time"/>, or the
    /// first keyframe when the time is before it. The file is bisected by the track's timestamps, then read from the place found
    /// until the track's decoding times pass the target; when the timestamps there do not rise with the position (a splice), the
    /// keyframe index built by reading on from the start is used instead, read as far as it needs to be.
    /// </summary>
    public void Seek(MediaTime time, int? trackNumber = null)
    {
        if (!CanSeek)
        {
            throw new NotSupportedException("The stream cannot seek.");
        }

        TsStream stream = _seekStream!;
        if (trackNumber is { } n)
        {
            stream = _streams.Find(s => s.Track!.Number == n) ?? throw new ArgumentException($"Track {n} is not in the file.", nameof(trackNumber));
            if (stream.IsSubtitle)
            {
                stream = _seekStream!; // subtitles may be minutes apart: the other tracks find the place
            }
        }

        long target = time.Rescale(TimeBase).Ticks + _origin;
        (long Time, long Position, TsClock.State Clock)? entry = null;
        if (stream.FirstDts is { } first && target > stream.FirstTime)
        {
            _continuous ??= IsContinuous(stream, first);
            entry = _continuous == true ? Bisect(stream, target, first) : null;
        }
        else if (stream.FirstTime is not null)
        {
            entry = (0, _dataStart, default);
        }

        bool indexing = entry is null || entry.Value.Position == _dataStart;
        entry ??= FromIndex(target);
        GoTo(entry.Value.Position, entry.Value.Clock, indexing);
    }

    /// <summary>Moves to a place to read on from, with the program clock as it was there, and forgets everything gathered.</summary>
    private void GoTo(long position, TsClock.State clock, bool indexing)
    {
        MoveTo(position);
        if (clock.Mapping is null)
        {
            _clock.Clear();
        }
        else
        {
            _clock.Restore(clock);
        }

        DisposeReady();
        _ended = false;
        _indexing = indexing;
        foreach (TsStream s in _streams)
        {
            s.Reset();
        }
    }

    /// <summary>Finds the keyframe in the index built by reading on from the start, reading on from its last entry as far as needed.</summary>
    private (long Time, long Position, TsClock.State Clock) FromIndex(long target)
    {
        if (!_indexComplete && (_keyframes.Count == 0 || _keyframes[^1].Time < target))
        {
            (long Time, long Position, TsClock.State Clock) last = _keyframes.Count > 0 ? _keyframes[^1] : (0, _dataStart, default);
            GoTo(last.Position, last.Clock, indexing: true);
            while (_keyframes.Count == 0 || _keyframes[^1].Time < target)
            {
                if (ReadPacket() is not { } skipped)
                {
                    _indexComplete = true;
                    break;
                }

                skipped.Dispose();
            }
        }

        (long Time, long Position, TsClock.State Clock) entry = (0, _dataStart, default);
        foreach ((long Time, long Position, TsClock.State Clock) k in _keyframes)
        {
            if (k.Time > target)
            {
                break;
            }

            entry = k;
        }

        return entry;
    }

    /// <summary>
    /// Bisects the file for the last PES packet of the stream whose decoding time is at or before the target, then reads on from it
    /// to the last keyframe at or before the target. When there is none between, it looks further back, twice as far each time.
    /// Returns null when the timestamps do not rise with the position.
    /// </summary>
    private (long Time, long Position, TsClock.State Clock)? Bisect(TsStream stream, long target, (long Raw, long Placed) first)
    {
        long back = TicksPerSecond;
        long goal = target;
        while (true)
        {
            if (FindPes(stream, goal, first) is not { } found)
            {
                return null;
            }

            if (Scan(stream, found.Position, found.Raw, found.Placed, target) is { } keyframe)
            {
                return keyframe;
            }

            if (found.Position <= _dataStart)
            {
                return (0, _dataStart, default);
            }

            goal = found.Placed - back;
            back *= 2;
        }
    }

    /// <summary>
    /// Tells whether the stream's timestamps rise through the file, by sampling them at 16 places: a splice or a restarted encoder
    /// makes them fall somewhere, and then bisection cannot find a time.
    /// </summary>
    private bool IsContinuous(TsStream stream, (long Raw, long Placed) first)
    {
        const long Wrap = 1L << 33;
        long last = first.Placed;
        long length = _input.Length - _dataStart;
        for (int i = 1; i < 16; i++)
        {
            if (Sample(stream.Pid, _dataStart + (length * i / 16), _input.Length) is { } sample)
            {
                long placed = first.Placed + ((sample.Raw - first.Raw) & (Wrap - 1));
                if (placed < last)
                {
                    return false;
                }

                last = placed;
            }
        }

        return true;
    }

    /// <summary>Finds by bisection the last PES packet of the stream with a decoding time at or before <paramref name="goal"/>.</summary>
    private (long Position, long Raw, long Placed)? FindPes(TsStream stream, long goal, (long Raw, long Placed) first)
    {
        const long Wrap = 1L << 33;
        long lo = _dataStart, hi = _input.Length;
        long loPlaced = first.Placed, loRaw = first.Raw;
        if (goal <= first.Placed)
        {
            return (_dataStart, first.Raw, first.Placed);
        }

        while (hi - lo > 64 * _spacing)
        {
            long mid = lo + ((hi - lo) / 2);
            if (Sample(stream.Pid, mid, hi) is not { } sample)
            {
                hi = mid;
                continue;
            }

            long placed = first.Placed + ((sample.Raw - first.Raw) & (Wrap - 1));
            if (placed < loPlaced)
            {
                return null; // a splice or a reordering that the times alone cannot place
            }

            if (placed <= goal)
            {
                (lo, loRaw, loPlaced) = (sample.Position, sample.Raw, placed);
            }
            else
            {
                hi = mid;
            }
        }

        return (lo, loRaw, loPlaced);
    }

    /// <summary>
    /// Reads from a PES packet of the stream whose raw decoding time is known to belong at <paramref name="placed"/>, until the
    /// stream's decoding times pass the target; returns the last keyframe at or before it, or null when there was none.
    /// </summary>
    private (long Time, long Position, TsClock.State Clock)? Scan(TsStream stream, long position, long raw, long placed, long target)
    {
        GoTo(position, default, indexing: false);
        if (position > _dataStart)
        {
            _clock.Anchor(raw, placed); // from the start, the clock starts as it did on opening
        }

        _scanStream = stream;
        _scanUntil = target;
        _scanDone = false;
        _scanFound.Clear();
        try
        {
            while (!_scanDone && ReadPacket() is { } packet)
            {
                packet.Dispose();
            }
        }
        finally
        {
            _scanStream = null;
        }

        (long Time, long Position, TsClock.State Clock)? best = null;
        foreach ((long Time, long Position, TsClock.State Clock) k in _scanFound)
        {
            if (k.Time <= target && (best is null || k.Time >= best.Value.Time))
            {
                best = k;
            }
        }

        return best;
    }

    /// <summary>
    /// Reads the raw decoding time of the first PES packet of a PID that starts at or after <paramref name="from"/> and before
    /// <paramref name="limit"/>, without disturbing the reader; null when there is none in the 4 MB looked at.
    /// </summary>
    private (long Position, long Raw, long Pts)? Sample(int pid, long from, long limit)
    {
        byte[] buffer = _sampleBuffer ??= new byte[64 * 1024];
        long end = Math.Min(limit, from + (4L << 20));
        long at = from;
        int aligned = -1;
        while (at < end)
        {
            _input.Seek(at);
            int length = 0;
            while (length < buffer.Length)
            {
                int read = _input.Read(buffer.AsSpan(length));
                if (read <= 0)
                {
                    break;
                }

                length += read;
            }

            if (aligned < 0)
            {
                // Find the packets' rhythm: a sync byte that repeats at the spacing.
                for (int o = 0; o < _spacing && aligned < 0; o++)
                {
                    if (TsSync.Repeats(buffer.AsSpan(o + _syncOffset, Math.Max(0, length - o - _syncOffset)), 0, _spacing, Math.Min(3, Math.Max(1, (length - o - _syncOffset) / _spacing))))
                    {
                        aligned = o;
                    }
                }

                if (aligned < 0)
                {
                    return null;
                }
            }

            int p = aligned;
            for (; p + _spacing <= length && at + p < end; p += _spacing)
            {
                ReadOnlySpan<byte> packet = buffer.AsSpan(p + _syncOffset, TsSync.PacketBytes);
                if (packet[0] != TsSync.SyncByte || (packet[1] & 0x40) == 0 || (((packet[1] & 0x1F) << 8) | packet[2]) != pid || (packet[3] & 0x10) == 0)
                {
                    continue;
                }

                int start = (packet[3] & 0x20) != 0 ? 5 + packet[4] : 4;
                if (start + 19 > packet.Length)
                {
                    continue;
                }

                ReadOnlySpan<byte> pes = packet[start..];
                if (pes[0] != 0 || pes[1] != 0 || pes[2] != 1 || (pes[7] >> 6) < 2)
                {
                    continue;
                }

                long pts = ReadTimestamp(pes[9..]);
                return (at + p, (pes[7] >> 6) == 3 ? ReadTimestamp(pes[14..]) : pts, pts);
            }

            if (length < buffer.Length)
            {
                break;
            }

            at += p;
            aligned = 0;
        }

        return null;
    }

    /// <summary>
    /// Works out the duration from the last presentation times near the end of the file: up to 1 MB is read back, then 8 MB.
    /// The times are placed after each stream's first, across one wrap; splices in between are not seen.
    /// </summary>
    private MediaTime? ReadDuration()
    {
        const long Wrap = 1L << 33;
        long saved = _input.Position;
        try
        {
            foreach (long span in (ReadOnlySpan<long>)[1L << 20, 8L << 20])
            {
                long end = 0;
                foreach (TsStream s in _streams)
                {
                    if (s.FirstDts is not { } first || s.IsSubtitle)
                    {
                        continue;
                    }

                    long from = Math.Max(_dataStart, _input.Length - span);
                    while (Sample(s.Pid, from, _input.Length) is { } found)
                    {
                        // The PTS placed beside its DTS, as the reader places it: B-frames may show after the last decoded.
                        long placed = first.Placed + ((found.Raw - first.Raw) & (Wrap - 1));
                        end = Math.Max(end, TsClock.Beside(found.Pts, found.Raw, placed) + s.FrameTicks);
                        from = found.Position + _spacing;
                    }
                }

                if (end > 0)
                {
                    return new MediaTime(end - _origin, TimeBase);
                }

                if (_input.Length - span <= _dataStart)
                {
                    break;
                }
            }

            return null;
        }
        finally
        {
            _input.Seek(saved);
        }
    }

    public ValueTask<EncodedPacket?> ReadPacketAsync(CancellationToken cancellationToken = default) => AsyncPackets.ReadAsync(this, _input, cancellationToken);

    public SavedRead SaveReadState()
    {
        // After opening, the streams stay the same objects in the same order: a restore puts copies of them in their place.
        long position = _input.Position;
        byte[] window = _window.AsSpan(0, _end).ToArray();
        (long windowStart, int at, int end, bool endOfInput, long packetPosition) = (_windowStart, _at, _end, _endOfInput, _packetPosition);
        (bool ended, bool indexing, bool warnedScrambled, bool warnedBlocks) = (_ended, _indexing, _warnedScrambled, _warnedBlocks);
        (int patLast, bool patComplete, int pmtVersion) = (_patLast, _patComplete, _pmtVersion);
        bool[] patSections = [.. _patSections];
        (int Program, int Pid)[] programs = [.. _programs];
        KeyValuePair<int, TsProgramMap>[] pmts = [.. _pmts];
        TsClock.State clock = _clock.Save();
        TsStream[] streams = [.. _streams.Select(s => s.Clone())];
        int seekStream = _seekStream is null ? -1 : _streams.IndexOf(_seekStream);
        List<(int Pid, TsSectionReader Reader)> sections = [];
        for (int pid = 0; pid < _sections.Length; pid++)
        {
            if (_sections[pid] is { } reader)
            {
                sections.Add((pid, reader.Clone()));
            }
        }

        return SavedRead.WithQueue(_ready, () =>
        {
            _input.Seek(position);
            window.CopyTo(_window, 0);
            (_windowStart, _at, _end, _endOfInput, _packetPosition) = (windowStart, at, end, endOfInput, packetPosition);
            (_ended, _indexing, _warnedScrambled, _warnedBlocks) = (ended, indexing, warnedScrambled, warnedBlocks);
            (_patLast, _patComplete, _pmtVersion) = (patLast, patComplete, pmtVersion);
            patSections.CopyTo(_patSections, 0);
            _programs.Clear();
            _programs.AddRange(programs);
            _pmts.Clear();
            foreach ((int program, TsProgramMap map) in pmts)
            {
                _pmts[program] = map;
            }

            _clock.Restore(clock);
            for (int i = 0; i < streams.Length; i++)
            {
                TsStream live = _streams[i];
                if (_byPid[live.Pid] == live)
                {
                    _byPid[live.Pid] = streams[i];
                }

                _streams[i] = streams[i];
            }

            _seekStream = seekStream < 0 ? null : _streams[seekStream];
            Array.Clear(_sections);
            foreach ((int pid, TsSectionReader reader) in sections)
            {
                _sections[pid] = reader;
            }
        });
    }

    public ValueTask SeekAsync(MediaTime time, int? trackNumber = null, CancellationToken cancellationToken = default) =>
        AsyncPackets.SeekAsync(this, _input, time, trackNumber, cancellationToken);

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        DisposeReady();
        _input.Dispose();
    }

    private void DisposeReady()
    {
        while (_ready.TryDequeue(out EncodedPacket? packet))
        {
            packet.Dispose();
        }
    }

    private void Warn(string code, string message, int? track = null) => _context.Warnings?.Invoke(new MediaWarning(code, message, track));

    // ---- Opening ----

    /// <summary>Reads the tables, picks the program and reads on until every stream has shown its first header.</summary>
    private void Probe(int? programNumber)
    {
        _sections[0] = new TsSectionReader();
        int? program = null;
        long budget = _context.Limits.MaxHeaderBytes;
        while (true)
        {
            int at = 0;
            bool more = _windowStart + _at - _dataStart <= budget && NextPacket(out at);
            if (more)
            {
                HandlePacket(at);
            }

            if (program is null)
            {
                program = ChooseProgram(programNumber, !more);
                if (program is { } chosen)
                {
                    AddStreams(chosen);
                    _seekStream = _streams.Find(s => s.IsVideo) ?? _streams[0];
                }
                else if (!more)
                {
                    throw _input.Corrupt(_dataStart, _patComplete ? "No program map table was found." : "No program association table was found.");
                }
            }

            // Subtitles may not show for minutes, so they count as ready, but some stream must have given the first timestamp.
            if (program is not null && (!more || (_streams.TrueForAll(s => s.Ready || _byPid[s.Pid] != s) && _streams.Exists(s => s.FirstTime is not null))))
            {
                break;
            }
        }

        FinishProbe();
    }

    /// <summary>Picks the program once the tables allow: the one asked for, else the first with video, else the first.</summary>
    private int? ChooseProgram(int? programNumber, bool last)
    {
        if (!_patComplete && !last)
        {
            return null;
        }

        if (programNumber is { } wanted)
        {
            if (_patComplete && !_programs.Exists(p => p.Program == wanted))
            {
                throw new UnsupportedFormatException($"The transport stream has no program {wanted}.");
            }

            return _pmts.ContainsKey(wanted) ? wanted : null;
        }

        foreach ((int number, _) in _programs)
        {
            if (!_pmts.TryGetValue(number, out TsProgramMap? map))
            {
                if (!last)
                {
                    return null; // an earlier program's table is still to come
                }

                continue;
            }

            if (map.Streams.Exists(e => IsVideoType(e.StreamType)))
            {
                return number;
            }
        }

        foreach ((int number, _) in _programs)
        {
            if (_pmts.ContainsKey(number))
            {
                return number;
            }
        }

        return null;
    }

    /// <summary>Gets whether a stream type is video, whether or not Egami reads it.</summary>
    private static bool IsVideoType(int type) => type is 0x01 or 0x02 or 0x10 or 0x1B or 0x1F or 0x20 or 0x24 or 0x42 or 0xD1 or 0xEA;

    private void AddStreams(int program)
    {
        TsProgramMap map = _pmts[program];
        _program = program;
        _pmtPid = _programs.Find(p => p.Program == program).Pid;
        _pmtVersion = map.Version;

        // Blu-ray's stream types 0x80 to 0x90 (LPCM, DTS, TrueHD, PGS) mean other things in ATSC streams, such as SCTE-35 (0x86).
        bool bluRay = _spacing == 192 || map.Registration == TsTables.HdmvRegistration;
        foreach (TsStreamEntry entry in map.Streams)
        {
            TsCodec? codec = CodecOf(entry, bluRay);
            if (codec is not { } c)
            {
                Warn("ts-stream-unsupported", $"Stream type 0x{entry.StreamType:X2} on PID {entry.Pid} is not read.");
                continue;
            }

            if (_byPid[entry.Pid] is not null || entry.Pid is < 0x10 or 0x1FFF)
            {
                continue;
            }

            TsStream stream = new(entry.Pid, c, entry.Language, _streams.Count + 1, _streams.Count) { Subtitling = entry.Subtitling };
            _streams.Add(stream);
            _byPid[entry.Pid] = stream;
        }

        _clock = new TsClock(_streams.Count);
        foreach (TsStream s in _streams)
        {
            s.PesClock = _clock.NewState();
            s.UnitClock = _clock.NewState();
        }

        if (_streams.Count == 0)
        {
            throw new UnsupportedFormatException($"Program {program} of the transport stream has no stream Egami.Video reads.");
        }
    }

    /// <summary>Gets the codec of a program map table entry, or null for a stream that is not read.</summary>
    private static TsCodec? CodecOf(TsStreamEntry entry, bool bluRay) => entry.StreamType switch
    {
        0x01 => TsCodec.Mpeg1Video,
        0x02 => TsCodec.Mpeg2Video,
        0x1B => TsCodec.H264,
        0x24 => TsCodec.Hevc,
        0x0F => TsCodec.Aac,
        0x11 => TsCodec.AacLatm,
        0x03 or 0x04 => TsCodec.MpegAudio,
        0x81 => TsCodec.Ac3,
        0x87 => TsCodec.Eac3,
        0x84 or 0xA1 when bluRay => TsCodec.Eac3,
        0x82 => TsCodec.Dts,
        0x85 or 0x86 or 0xA2 when bluRay => TsCodec.Dts,
        0x83 => TsCodec.TrueHd,
        0x80 when bluRay => TsCodec.Lpcm,
        0x90 => TsCodec.Pgs,
        0x06 when entry.Ac3Descriptor || entry.Registration == TsTables.Ac3Registration => TsCodec.Ac3,
        0x06 when entry.Eac3Descriptor || entry.Registration == TsTables.Eac3Registration => TsCodec.Eac3,
        0x06 when entry.DtsDescriptor || TsTables.IsDtsRegistration(entry.Registration) => TsCodec.Dts,
        0x06 when entry.Subtitling is not null => TsCodec.DvbSubtitle,
        0x06 when entry.Teletext => TsCodec.Teletext,
        0x06 when entry.Registration == 0 => TsCodec.Private,
        _ => null,
    };

    private void HandleSection(int pid, ReadOnlySpan<byte> payload, bool unitStart)
    {
        TsSectionReader? reader = _sections[pid];
        if (reader is null)
        {
            return;
        }

        _completed.Clear();
        reader.Add(payload, unitStart, _completed);
        foreach (byte[] section in _completed)
        {
            if (pid == 0)
            {
                List<(int, int)> programs = [];
                if (_patComplete || !TsTables.TryReadPat(section, out int number, out int last, programs))
                {
                    continue;
                }

                if (_patLast >= 0 && last != _patLast)
                {
                    Array.Clear(_patSections);
                    _programs.Clear();
                }

                _patLast = last;
                if (!_patSections[number])
                {
                    _patSections[number] = true;
                    _programs.AddRange(programs);
                }

                _patComplete = Array.IndexOf(_patSections, false, 0, last + 1) < 0;
                foreach ((_, int pmtPid) in _programs)
                {
                    if (pmtPid is >= 0x10 and < 0x1FFF)
                    {
                        _sections[pmtPid] ??= new TsSectionReader();
                    }
                }
            }
            else
            {
                if (!TsTables.TryReadPmt(section, _context.Limits.MaxTracks, out int program, out TsProgramMap? map))
                {
                    continue;
                }

                if (_program >= 0)
                {
                    if (program == _program && map!.Version != _pmtVersion)
                    {
                        ProgramChanged(map);
                    }
                }
                else if (!_pmts.ContainsKey(program) && _programs.Exists(p => p.Program == program && p.Pid == pid))
                {
                    _pmts[program] = map!;
                }
            }
        }
    }

    /// <summary>
    /// Takes in a new version of the program's map table, read mid-stream. The tracks stay as they are: a stream that keeps its
    /// PID and codec reads on (its codec data comes in its own headers), one that left gives no more packets, and a new one is
    /// not read. Anything but a same-codec update is warned about.
    /// </summary>
    private void ProgramChanged(TsProgramMap map)
    {
        _pmtVersion = map.Version;
        bool bluRay = _spacing == 192 || map.Registration == TsTables.HdmvRegistration;
        List<string> changes = [];
        foreach (TsStream s in _streams)
        {
            TsStreamEntry? entry = map.Streams.Find(e => e.Pid == s.Pid);
            if (entry is null)
            {
                changes.Add($"PID {s.Pid} left");
            }
            else if (CodecOf(entry, bluRay) is not { } c || (c != s.Codec && !(s.Codec is TsCodec.Aac or TsCodec.Ac3 && c == TsCodec.Private)))
            {
                changes.Add($"PID {s.Pid} changed to stream type 0x{entry.StreamType:X2}");
            }
        }

        foreach (TsStreamEntry entry in map.Streams)
        {
            if (!_streams.Exists(s => s.Pid == entry.Pid) && CodecOf(entry, bluRay) is not null)
            {
                changes.Add($"PID {entry.Pid} (stream type 0x{entry.StreamType:X2}) was added");
            }
        }

        if (changes.Count > 0)
        {
            Warn("ts-pmt-changed", $"The program map table changed to version {map.Version} ({string.Join(", ", changes)}); the tracks stay as they were.");
        }
    }

    /// <summary>Builds the tracks of the streams that showed their headers, drops the rest and moves the timestamps to start at zero.</summary>
    private void FinishProbe()
    {
        _probing = false;
        List<TsStream> kept = [];
        foreach (TsStream s in _streams)
        {
            if (s.Ready)
            {
                kept.Add(s);
            }
            else if (s.Codec == TsCodec.Private)
            {
                Warn("ts-stream-unsupported", $"The private stream (type 0x06) on PID {s.Pid} has no descriptor that names it and is not AAC or AC-3; it is not read.");
                _byPid[s.Pid] = null;
            }
            else
            {
                Warn("ts-stream-skipped", $"The {s.Codec} stream on PID {s.Pid} showed no {(s.IsVideo ? "sequence parameter set" : "frame header")} or timestamp in the first {_context.Limits.MaxHeaderBytes} bytes, and is left out.");
                _byPid[s.Pid] = null;
            }
        }

        if (kept.Count == 0)
        {
            DisposeReady();
            throw new UnsupportedFormatException("No stream of the transport stream's program could be read.");
        }

        _origin = kept.Where(s => s.FirstTime is not null).Select(s => s.FirstTime!.Value).DefaultIfEmpty(0).Min();
        Dictionary<int, int> numbers = [];
        for (int i = 0; i < kept.Count; i++)
        {
            numbers[kept[i].TrackNumber] = i + 1;
            kept[i].TrackNumber = i + 1;
            kept[i].Track = MakeTrack(kept[i]);
        }

        int count = _ready.Count;
        for (int i = 0; i < count; i++)
        {
            EncodedPacket packet = _ready.Dequeue();
            if (!numbers.TryGetValue(packet.TrackNumber, out int number))
            {
                packet.Dispose();
                continue;
            }

            packet.TrackNumber = number;
            packet.Timestamp = new MediaTime(packet.Timestamp.Ticks - _origin, TimeBase);
            if (packet.DecodeTimestamp is { } dts)
            {
                packet.DecodeTimestamp = new MediaTime(dts.Ticks - _origin, TimeBase);
            }

            _ready.Enqueue(packet);
        }

        _streams.Clear();
        _streams.AddRange(kept);
        TsStream seek = _streams.Find(s => s.IsVideo) ?? _streams[0];
        if (seek != _seekStream)
        {
            _seekStream = seek;
            _keyframes.Clear();
        }
    }

    private static TrackInfo MakeTrack(TsStream s)
    {
        switch (s.Codec)
        {
            case TsCodec.H264 or TsCodec.Hevc:
                TsVideoHeaders.Sequence q = s.Sequence!.Value;
                return new VideoTrackInfo
                {
                    Number = s.TrackNumber,
                    Kind = TrackKind.Video,
                    CodecId = s.Codec == TsCodec.Hevc ? CodecIds.Hevc : CodecIds.Avc,
                    TimeBase = TimeBase,
                    Language = s.Language,
                    Width = q.Width,
                    Height = q.Height,
                    FrameRate = q.FrameRate,
                    BitDepth = q.BitDepth,
                    ChromaFormat = q.ChromaFormatIdc switch { 0 => ChromaFormat.Yuv400, 1 => ChromaFormat.Yuv420, 2 => ChromaFormat.Yuv422, _ => ChromaFormat.Yuv444 },
                    ChromaSiting = q.Siting,
                    Color = q.Color,
                    PixelAspectRatio = q.AspectRatio,
                };
            case TsCodec.Aac:
                AdtsHeader adts = s.Adts!.Value;
                byte[] config = adts.ToAudioSpecificConfig();
                AacConfig.TryRead(config, out AacConfig aac);
                return new AudioTrackInfo
                {
                    Number = s.TrackNumber,
                    Kind = TrackKind.Audio,
                    CodecId = CodecIds.Aac,
                    CodecPrivate = config,
                    TimeBase = TimeBase,
                    Language = s.Language,
                    SampleRate = adts.SampleRate,
                    Channels = aac.Channels,
                    Layout = AacConfig.LayoutOf(adts.ChannelConfiguration),
                };
            case TsCodec.MpegAudio:
                MpegAudioHeader mpeg = new(s.MpegHeader);
                return new AudioTrackInfo
                {
                    Number = s.TrackNumber,
                    Kind = TrackKind.Audio,
                    CodecId = mpeg.Layer switch { 1 => CodecIds.Mp1, 2 => CodecIds.Mp2, _ => CodecIds.Mp3 },
                    TimeBase = TimeBase,
                    Language = s.Language,
                    SampleRate = mpeg.SampleRate,
                    Channels = mpeg.Channels,
                };
            case TsCodec.Mpeg1Video or TsCodec.Mpeg2Video:
                TsVideoHeaders.Sequence m = s.Sequence!.Value;
                return new VideoTrackInfo
                {
                    Number = s.TrackNumber,
                    Kind = TrackKind.Video,
                    CodecId = s.Codec == TsCodec.Mpeg1Video ? CodecIds.Mpeg1Video : CodecIds.Mpeg2Video,
                    TimeBase = TimeBase,
                    Language = s.Language,
                    Width = m.Width,
                    Height = m.Height,
                    FrameRate = m.FrameRate,
                    BitDepth = 8,
                    ChromaFormat = m.ChromaFormatIdc switch { 2 => ChromaFormat.Yuv422, 3 => ChromaFormat.Yuv444, _ => ChromaFormat.Yuv420 },
                    PixelAspectRatio = m.AspectRatio,
                };
            case TsCodec.Eac3 or TsCodec.Dts or TsCodec.TrueHd or TsCodec.AacLatm or TsCodec.Lpcm:
                return new AudioTrackInfo
                {
                    Number = s.TrackNumber,
                    Kind = TrackKind.Audio,
                    CodecId = s.Codec switch
                    {
                        TsCodec.Eac3 => CodecIds.EAc3,
                        TsCodec.Dts => CodecIds.Dts,
                        TsCodec.TrueHd => CodecIds.TrueHd,
                        TsCodec.AacLatm => CodecIds.AacLatm,
                        _ => CodecIds.PcmBigEndian,
                    },
                    TimeBase = TimeBase,
                    Language = s.Language,
                    SampleRate = s.AudioRate,
                    Channels = s.AudioChannels,
                    Layout = s.AudioLayout,
                    BitsPerSample = s.Codec == TsCodec.Lpcm ? s.AudioBits : 0,
                };
            case TsCodec.DvbSubtitle or TsCodec.Teletext or TsCodec.Pgs:
                return new TrackInfo
                {
                    Number = s.TrackNumber,
                    Kind = TrackKind.Subtitle,
                    CodecId = s.Codec switch { TsCodec.DvbSubtitle => CodecIds.DvbSubtitle, TsCodec.Teletext => CodecIds.Teletext, _ => CodecIds.Pgs },
                    CodecPrivate = s.Codec == TsCodec.DvbSubtitle && s.Subtitling is { } subtitling ? subtitling : ReadOnlyMemory<byte>.Empty,
                    TimeBase = TimeBase,
                    Language = s.Language,
                };
            default:
                Ac3Header ac3 = s.Ac3!.Value;
                return new AudioTrackInfo
                {
                    Number = s.TrackNumber,
                    Kind = TrackKind.Audio,
                    CodecId = CodecIds.Ac3,
                    TimeBase = TimeBase,
                    Language = s.Language,
                    SampleRate = ac3.SampleRate,
                    Channels = ac3.Channels,
                    Layout = ac3.Layout,
                };
        }
    }

    // ---- Transport packets ----

    /// <summary>Finds the next packet; returns false at the end of the data. <paramref name="at"/> is the sync byte's index in the window.</summary>
    private bool NextPacket(out int at)
    {
        while (true)
        {
            int lookahead = _spacing + _syncOffset + 1;
            if (_end - _at < lookahead && !Refill(lookahead) && _end - _at < _syncOffset + TsSync.PacketBytes)
            {
                at = 0;
                return false;
            }

            int sync = _at + _syncOffset;
            if (_window[sync] == TsSync.SyncByte && (_end - _at < lookahead || _window[sync + _spacing] == TsSync.SyncByte || !Overlapped()))
            {
                at = _at + _syncOffset;
                _packetPosition = _windowStart + _at;

                // The last packet of a 204-byte stream may come without its parity.
                _at = Math.Min(_at + _spacing, _end);
                return true;
            }

            if (!Resync())
            {
                at = 0;
                return false;
            }
        }
    }

    /// <summary>
    /// Tells whether a packet whose next sync byte is missing is a stray 0x47 rather than a packet: when packets in step start
    /// again within its length, it overlaps them. A real packet followed by damage is kept.
    /// </summary>
    private bool Overlapped()
    {
        Refill((3 * _spacing) + _syncOffset);
        int first = _at + _syncOffset;
        for (int q = first + 1; q < first + _spacing && q < _end; q++)
        {
            if (_window[q] == TsSync.SyncByte && TsSync.Repeats(_window.AsSpan(q, _end - q), 0, _spacing, Math.Min(3, ((_end - q - 1) / _spacing) + 1)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Moves to the next place where sync bytes repeat at the packet spacing three times (or until the data ends).</summary>
    private bool Resync()
    {
        long lost = _windowStart + _at;
        _at++;
        while (true)
        {
            Refill((3 * _spacing) + _syncOffset);
            if (_end - _at < _syncOffset + TsSync.PacketBytes)
            {
                _at = _end;
                return false;
            }

            int found = _window.AsSpan(_at + _syncOffset, _end - _at - _syncOffset).IndexOf(TsSync.SyncByte);
            if (found < 0)
            {
                _at = _end - _syncOffset;
                continue;
            }

            _at += found;
            ReadOnlySpan<byte> rest = _window.AsSpan(_at + _syncOffset, _end - _at - _syncOffset);
            if (TsSync.Repeats(rest, 0, _spacing, Math.Min(3, ((rest.Length - 1) / _spacing) + 1)))
            {
                if (!_probing || _streams.Count > 0)
                {
                    Warn("ts-sync", $"The packets lost their sync byte at byte {lost}; {_windowStart + _at - lost} bytes were skipped.");
                }

                return true;
            }

            _at++;
        }
    }

    /// <summary>Makes at least <paramref name="count"/> bytes readable from the window's position, as far as the data goes; returns false when none were added.</summary>
    private bool Refill(int count)
    {
        if (_end - _at >= count)
        {
            return true;
        }

        if (_at > 0)
        {
            _window.AsSpan(_at, _end - _at).CopyTo(_window);
            _end -= _at;
            _windowStart += _at;
            _at = 0;
        }

        bool added = false;
        while (_end < count && !_endOfInput)
        {
            int read = _input.Read(_window.AsSpan(_end));
            if (read <= 0)
            {
                _endOfInput = true;
                break;
            }

            _end += read;
            added = true;
        }

        return added;
    }

    private void MoveTo(long position)
    {
        _input.Seek(position);
        _windowStart = position;
        _at = _end = 0;
        _endOfInput = false;
    }

    private void HandlePacket(int at)
    {
        ReadOnlySpan<byte> packet = _window.AsSpan(at, TsSync.PacketBytes);
        byte flags = packet[1];
        if ((flags & 0x80) != 0)
        {
            return; // transport_error_indicator: the continuity check catches what is lost
        }

        int pid = ((flags & 0x1F) << 8) | packet[2];
        byte control = packet[3];
        if ((control & 0x10) == 0)
        {
            return; // no payload
        }

        int start = 4;
        bool discontinuity = false;
        if ((control & 0x20) != 0)
        {
            int length = packet[4];
            if (length > 183)
            {
                return;
            }

            discontinuity = length > 0 && (packet[5] & 0x80) != 0;
            start = 5 + length;
        }

        ReadOnlySpan<byte> payload = packet[start..];
        bool unitStart = (flags & 0x40) != 0;
        TsStream? stream = _byPid[pid];
        if (stream is null)
        {
            if (_probing || pid == _pmtPid)
            {
                HandleSection(pid, payload, unitStart);
            }

            return;
        }

        int counter = control & 0x0F;
        if (stream.Continuity >= 0 && !discontinuity)
        {
            if (counter == stream.Continuity)
            {
                return; // a duplicate packet (2.4.3.3)
            }

            if (counter != ((stream.Continuity + 1) & 0x0F))
            {
                Lost(stream);
            }
        }

        stream.Continuity = counter;
        if ((control & 0xC0) != 0)
        {
            if (!_warnedScrambled)
            {
                _warnedScrambled = true;
                Warn("ts-scrambled", "Scrambled packets cannot be read and are skipped.", stream.TrackNumber);
            }

            return;
        }

        Feed(stream, payload, unitStart);
    }

    /// <summary>
    /// Ends the PES packet a skipped continuity counter broke. Video gives the access unit gathered so far, as FFmpeg does: at a
    /// splice the counters start over though nothing is lost, and where something was lost the decoder conceals it. Audio gives
    /// the whole frames gathered so far; a frame the gap cut into is dropped, and so is a PES packet of LPCM or subtitles.
    /// </summary>
    private void Lost(TsStream s)
    {
        if (!s.Waiting || s.Length > 0)
        {
            Warn("ts-continuity", $"A packet of PID {s.Pid} was lost or the counters started over; the data after the gap waits for the next PES packet.", _probing ? null : s.TrackNumber);
        }

        if (!s.Waiting && !s.SkipPes)
        {
            if (s.IsVideo)
            {
                EmitVideo(s);
            }
            else if (!s.IsPerPes)
            {
                DrainAudio(s, final: false);
            }
        }

        s.Drop();
    }

    // ---- PES packets ----

    private void Feed(TsStream s, ReadOnlySpan<byte> payload, bool unitStart)
    {
        if (unitStart)
        {
            if (s.InHeader)
            {
                s.Drop();
            }

            s.Waiting = false;
            s.InHeader = true;
            s.HeaderLength = 0;
            s.HeaderNeeded = 9;
            s.PesPosition = _packetPosition;
        }
        else if (s.Waiting)
        {
            return;
        }

        if (s.SkipPes && !s.InHeader)
        {
            return;
        }

        if (s.InHeader)
        {
            while (s.HeaderLength < s.HeaderNeeded && payload.Length > 0)
            {
                int take = Math.Min(payload.Length, s.HeaderNeeded - s.HeaderLength);
                payload[..take].CopyTo(s.Header.AsSpan(s.HeaderLength));
                s.HeaderLength += take;
                payload = payload[take..];
                if (s.HeaderLength == 9 && s.HeaderNeeded == 9)
                {
                    if (s.Header[0] != 0 || s.Header[1] != 0 || s.Header[2] != 1)
                    {
                        s.Drop();
                        return;
                    }

                    // Streams without the optional header (2.4.3.7 Table 2-21): padding, private_stream_2 and the like.
                    s.HeaderNeeded = s.Header[3] is 0xBC or 0xBE or 0xBF or 0xF0 or 0xF1 or 0xF2 or 0xF8 or 0xFF ? 6 : 9 + s.Header[8];
                }
            }

            if (s.HeaderLength < s.HeaderNeeded)
            {
                return;
            }

            s.InHeader = false;
            StartPes(s);
            if (s.SkipPes)
            {
                return;
            }

            if (s.HeaderLength > s.HeaderNeeded)
            {
                // A header without the optional fields: the three bytes read past it are payload.
                Feed(s, s.Header.AsSpan(s.HeaderNeeded, s.HeaderLength - s.HeaderNeeded), unitStart: false);
            }
        }

        if (s.PesRemaining >= 0)
        {
            if (payload.Length > s.PesRemaining)
            {
                payload = payload[..s.PesRemaining];
            }

            s.PesRemaining -= payload.Length;
        }

        if (payload.Length > 0)
        {
            if (s.Length + payload.Length > _context.Limits.MaxPacketBytes)
            {
                throw new LimitExceededException("MaxPacketBytes", _context.Limits.MaxPacketBytes, (long)s.Length + payload.Length);
            }

            s.Append(payload);
        }

        if (s.IsPerPes)
        {
            if (s.PesRemaining == 0)
            {
                EmitPes(s);
            }
        }
        else if (!s.IsVideo && (s.PesRemaining == 0 || s.Length >= 1 << 16))
        {
            DrainAudio(s, final: false);
        }
    }

    private void StartPes(TsStream s)
    {
        ReadOnlySpan<byte> h = s.Header;
        int pesLength = (h[4] << 8) | h[5];
        s.PesRemaining = pesLength == 0 ? -1 : Math.Max(0, pesLength - (s.HeaderNeeded - 6));
        if (s.IsPerPes)
        {
            EmitPes(s);
        }

        s.SkipPes = s.Codec == TsCodec.TrueHd && StreamIdExtension(h[..s.HeaderNeeded]) == 0x76;
        if (s.SkipPes)
        {
            return; // the AC-3 that Blu-ray interleaves with TrueHD on the same PID
        }

        long? pts = null, dts = null;
        if (s.HeaderNeeded > 9)
        {
            int flags = h[7] >> 6;
            if (flags >= 2 && s.HeaderNeeded >= 14)
            {
                long rawPts = ReadTimestamp(h[9..]);
                long rawDts = flags == 3 && s.HeaderNeeded >= 19 ? ReadTimestamp(h[14..]) : rawPts;
                int jumps = _clock.Jumps;
                long placed = _clock.Place(s.ClockIndex, rawDts);
                if (_clock.Jumps != jumps)
                {
                    Warn("ts-discontinuity", "The timestamps jumped; the times after the jump are moved to follow on.", _probing ? null : s.TrackNumber);
                }

                dts = placed;
                pts = TsClock.Beside(rawPts, rawDts, placed);
                if (s == _scanStream && placed > _scanUntil)
                {
                    _scanDone = true; // no later frame of the stream can show at or before the target
                }

                s.FirstTime ??= pts;
                s.FirstDts ??= (rawDts, placed);
                if (IsIndexed(s) && s.IsVideo)
                {
                    _clock.SaveInto(ref s.PesClock);
                }
            }
        }

        if (s.IsPerPes)
        {
            s.PesTime = pts;
            s.UnitPosition = s.PesPosition;
            if (IsIndexed(s) && pts is { } at)
            {
                NoteKeyframe(s, at, s.PesPosition, _clock.Save());
            }
        }
        else if (s.IsVideo)
        {
            if (pts is null && s.HasUnit)
            {
                return; // the access unit goes on in this PES packet
            }

            EmitVideo(s);
            s.HasUnit = true;
            s.UnitPts = pts;
            s.UnitDts = dts;
            s.UnitPosition = s.PesPosition;
            if (IsIndexed(s) && pts is not null)
            {
                (s.UnitClock, s.PesClock) = (s.PesClock, s.UnitClock);
            }
        }
        else
        {
            DrainAudio(s, final: false);
            if (pts is { } time)
            {
                s.AddAnchor(time, s.PesPosition, IsIndexed(s) ? _clock.Save() : default);
            }
        }
    }

    /// <summary>Reads stream_id_extension from a PES header that has one (2.4.3.7, PES_extension_flag_2), or -1.</summary>
    private static int StreamIdExtension(ReadOnlySpan<byte> h)
    {
        if (h.Length < 10 || h[3] != 0xFD || (h[7] & 1) == 0)
        {
            return -1;
        }

        int flags = h[7];
        int at = 9 + ((flags >> 6) == 3 ? 10 : (flags >> 6) == 2 ? 5 : 0) + ((flags & 0x20) != 0 ? 6 : 0) + ((flags & 0x10) != 0 ? 3 : 0)
            + ((flags & 0x08) != 0 ? 1 : 0) + ((flags & 0x04) != 0 ? 1 : 0) + ((flags & 0x02) != 0 ? 2 : 0);
        if (at >= h.Length)
        {
            return -1;
        }

        int ext = h[at++];
        if ((ext & 0x80) != 0)
        {
            at += 16; // PES_private_data
        }

        if ((ext & 0x40) != 0)
        {
            at += at < h.Length ? 1 + h[at] : 1; // pack_header_field
        }

        at += ((ext & 0x20) != 0 ? 2 : 0) + ((ext & 0x10) != 0 ? 2 : 0);
        if ((ext & 0x01) == 0 || at + 1 >= h.Length)
        {
            return -1;
        }

        return (h[at + 1] & 0x80) == 0 ? h[at + 1] & 0x7F : -1;
    }

    /// <summary>Reads a 33-bit PTS or DTS from its five bytes (2.4.3.7).</summary>
    private static long ReadTimestamp(ReadOnlySpan<byte> b) =>
        ((long)((b[0] >> 1) & 7) << 30) | ((long)b[1] << 22) | ((long)(b[2] >> 1) << 15) | ((long)b[3] << 7) | (long)(b[4] >> 1);

    private void Flush()
    {
        foreach (TsStream s in _streams)
        {
            if (s.IsVideo)
            {
                if (!s.InHeader)
                {
                    EmitVideo(s);
                }

                s.HasUnit = false;
            }
            else if (s.IsPerPes)
            {
                EmitPes(s);
            }
            else
            {
                DrainAudio(s, final: true);
            }
        }
    }

    /// <summary>Gives the access unit gathered so far as a packet.</summary>
    private void EmitVideo(TsStream s)
    {
        if (!s.HasUnit || s.Length == 0 || _byPid[s.Pid] != s)
        {
            s.Length = 0;
            return;
        }

        ReadOnlySpan<byte> data = s.Data.AsSpan(0, s.Length);
        TsVideoHeaders.Sequence? sequence;
        bool key = s.Codec is TsCodec.H264 or TsCodec.Hevc
            ? TsVideoHeaders.Scan(data, s.Codec == TsCodec.Hevc, s.Sequence is null, out sequence)
            : TsFrames.ScanMpegVideo(data, s.Sequence is null, out sequence);
        s.Sequence ??= sequence;
        long frame = s.Sequence?.FrameRate is { } rate && rate.Numerator > 0 ? (long)Math.Round((double)TicksPerSecond * rate.Denominator / rate.Numerator) : 0;
        long dts = s.UnitDts ?? (s.LastDts is { } last ? last + frame : 0);
        long pts = s.UnitPts ?? dts;
        if (s.UnitPts is null && s.LastDts is null)
        {
            s.Length = 0; // nothing to time it by yet
            return;
        }

        s.LastDts = dts;
        s.FrameTicks = frame;
        _clock.Extend(dts + frame);
        EncodedPacket packet = EncodedPacket.Rent(s.TrackNumber, s.Length, new MediaTime(pts - _origin, TimeBase));
        data.CopyTo(packet.GetWritableData().Span);
        packet.DecodeTimestamp = dts != pts ? new MediaTime(dts - _origin, TimeBase) : null;
        packet.Duration = frame > 0 ? new MediaTime(frame, TimeBase) : null;
        packet.IsKeyframe = key;
        if (key && s.UnitPts is not null && IsIndexed(s))
        {
            NoteKeyframe(s, pts, s.UnitPosition, s.UnitClock);
        }

        s.LastTime = pts;

        s.Length = 0;
        _ready.Enqueue(packet);
    }

    /// <summary>Gets whether keyframes of the stream are noted: the seek stream's for the index, and the stream a seek looks through.</summary>
    private bool IsIndexed(TsStream s) => s == _seekStream || s == _scanStream;

    /// <summary>
    /// Notes a keyframe (an audio frame with its own timestamp counts as one): in the index while reading on from the start,
    /// and in the seek's list while a seek looks through the file.
    /// </summary>
    private void NoteKeyframe(TsStream s, long time, long position, TsClock.State clock)
    {
        if (clock.Mapping is null)
        {
            return;
        }

        if (_scanStream is not null)
        {
            if (s == _scanStream)
            {
                _scanFound.Add((time, position, TsClock.Copy(clock)));
            }

            return;
        }

        if (s != _seekStream || !_indexing || (_keyframes.Count > 0 && _keyframes[^1].Time >= time))
        {
            return;
        }

        if (_keyframes.Count >= _context.Limits.MaxIndexEntries)
        {
            throw new LimitExceededException("MaxIndexEntries", _context.Limits.MaxIndexEntries, _keyframes.Count + 1L);
        }

        _keyframes.Add((time, position, TsClock.Copy(clock)));
    }

    /// <summary>Gives the PES packet gathered so far as one packet: LPCM with its header and padding channel taken out, or subtitles.</summary>
    private void EmitPes(TsStream s)
    {
        if (s.Length == 0 || _byPid[s.Pid] != s)
        {
            s.Length = 0;
            return;
        }

        ReadOnlySpan<byte> data = s.Data.AsSpan(0, s.Length);
        long time = s.PesTime ?? s.LastTime;
        s.PesTime = null;
        if (s.Codec == TsCodec.Lpcm)
        {
            EmitLpcm(s, data, time);
            s.Length = 0;
            return;
        }

        if (s.Codec == TsCodec.DvbSubtitle && data.Length >= 2 && data[0] == 0x20)
        {
            // PES_data_field (EN 300 743 7.1): data_identifier and subtitle_stream_id, the segments, then the 0xFF end marker.
            // Matroska's blocks hold the segments only.
            data = data[2..];
            if (data.Length > 0 && data[^1] == 0xFF)
            {
                data = data[..^1];
            }
        }

        if (s.FirstTime is null || data.Length == 0)
        {
            s.Length = 0;
            return; // no time to give it yet
        }

        s.LastTime = time;
        EncodedPacket packet = EncodedPacket.Rent(s.TrackNumber, data.Length, new MediaTime(time - _origin, TimeBase));
        data.CopyTo(packet.GetWritableData().Span);
        packet.IsKeyframe = true;
        s.Length = 0;
        _ready.Enqueue(packet);
    }

    /// <summary>Gives a Blu-ray LPCM PES packet as big-endian PCM in WAVE channel order, without its header and padding channel.</summary>
    private void EmitLpcm(TsStream s, ReadOnlySpan<byte> data, long time)
    {
        if (!TsFrames.TryReadLpcm(data, out int coded, out int rate, out int bits, out ChannelLayout? layout, out byte[] order))
        {
            return;
        }

        if (s.AudioRate == 0)
        {
            (s.AudioRate, s.AudioChannels, s.AudioLayout, s.AudioBits, s.LpcmCoded, s.LpcmOrder) = (rate, order.Length, layout, bits, coded, order);
        }
        else if (rate != s.AudioRate || bits != s.AudioBits || coded != s.LpcmCoded || order.Length != s.AudioChannels)
        {
            return; // a change of format mid-track cannot be given on the same track
        }

        if (s.FirstTime is null)
        {
            return;
        }

        int bytes = bits / 8;
        int frames = (data.Length - 4) / (coded * bytes);
        int channels = order.Length;
        EncodedPacket packet = EncodedPacket.Rent(s.TrackNumber, frames * channels * bytes, new MediaTime(time - _origin, TimeBase));
        Span<byte> output = packet.GetWritableData().Span;
        ReadOnlySpan<byte> samples = data[4..];
        if (channels == coded && IsIdentity(order))
        {
            samples[..output.Length].CopyTo(output);
        }
        else
        {
            for (int f = 0; f < frames; f++)
            {
                ReadOnlySpan<byte> from = samples.Slice(f * coded * bytes, coded * bytes);
                Span<byte> to = output.Slice(f * channels * bytes, channels * bytes);
                for (int c = 0; c < channels; c++)
                {
                    from.Slice(order[c] * bytes, bytes).CopyTo(to[(c * bytes)..]);
                }
            }
        }

        long duration = (long)frames * TicksPerSecond / rate;
        s.LastTime = time + duration;
        s.FrameTicks = duration;
        _clock.Extend(time + duration);
        packet.Duration = new MediaTime(duration, TimeBase);
        packet.IsKeyframe = true;
        _ready.Enqueue(packet);
    }

    private static bool IsIdentity(byte[] order)
    {
        for (int i = 0; i < order.Length; i++)
        {
            if (order[i] != i)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Gives the whole audio frames gathered so far as packets, and keeps the rest.</summary>
    private void DrainAudio(TsStream s, bool final)
    {
        int at = 0;
        ReadOnlySpan<byte> data = s.Data.AsSpan(0, s.Length);
        if (s.Codec == TsCodec.Private)
        {
            // Private data with no descriptor to name it, as FFmpeg writes AAC in M2TS: AAC or AC-3 when it starts with their frames.
            if (data.Length < 8)
            {
                return;
            }

            s.Codec = AdtsHeader.TryRead(data, out _) ? TsCodec.Aac : Ac3Header.TryRead(data, out Ac3Header h) && !h.IsEac3 ? TsCodec.Ac3 : TsCodec.Private;
            if (s.Codec == TsCodec.Private)
            {
                _byPid[s.Pid] = null;
                s.Length = 0;
                return;
            }
        }
        while (data.Length - at >= 8)
        {
            if (!TryFrame(s, data[at..], final, out int frameBytes, out int skip, out int samples, out int rate))
            {
                // Not a frame here: on to the next byte that could start one.
                byte sync = s.Codec switch { TsCodec.Ac3 or TsCodec.Eac3 => 0x0B, TsCodec.Dts => 0x7F, TsCodec.AacLatm => 0x56, _ => 0xFF };
                int next = s.Codec == TsCodec.TrueHd ? -1 : data[(at + 1)..].IndexOf(sync);
                at = next < 0 ? data.Length : at + 1 + next;
                continue;
            }

            if (frameBytes > data.Length - at)
            {
                break;
            }

            EmitAudio(s, at, data.Slice(at + skip, frameBytes - skip), samples, rate);
            at += frameBytes;
        }

        if (final)
        {
            at = data.Length;
        }

        s.Consume(at);
    }

    /// <summary>Reads the frame header at the start of <paramref name="data"/>, which must belong to the stream.</summary>
    private bool TryFrame(TsStream s, ReadOnlySpan<byte> data, bool final, out int frameBytes, out int skip, out int samples, out int rate)
    {
        frameBytes = skip = samples = rate = 0;
        switch (s.Codec)
        {
            case TsCodec.Eac3:
                return TryEac3(s, data, final, out frameBytes, out samples, out rate);
            case TsCodec.Dts:
                if (!TsFrames.TryReadDts(data, out frameBytes, out samples, out rate, out int channels) || (s.AudioRate > 0 && rate != s.AudioRate))
                {
                    return false;
                }

                if (!final && frameBytes + 10 > data.Length)
                {
                    frameBytes = data.Length + 1; // an extension substream may follow the core: wait to see
                }

                if (s.AudioRate == 0 && frameBytes <= data.Length)
                {
                    (s.AudioRate, s.AudioChannels) = (rate, channels);
                }

                return true;
            case TsCodec.TrueHd:
                if (!TsFrames.TryReadTrueHd(data, out frameBytes, out int hdRate, out int hdChannels))
                {
                    return false;
                }

                if (hdRate > 0 && s.AudioRate == 0)
                {
                    (s.AudioRate, s.AudioChannels) = (hdRate, hdChannels);
                }

                rate = s.AudioRate;
                samples = TsFrames.TrueHdSamples(rate);
                return rate > 0 || frameBytes > data.Length; // units before the first major sync cannot be timed
            case TsCodec.AacLatm:
                if (!TsFrames.TryReadLoas(data, out frameBytes, out int latmRate, out int latmChannels, out samples))
                {
                    return false;
                }

                if (latmRate > 0 && s.AudioRate == 0 && frameBytes <= data.Length)
                {
                    (s.AudioRate, s.AudioChannels) = (latmRate, latmChannels);
                    s.AudioBits = samples; // the frame's samples, kept for the frames that refer back to the configuration
                }

                rate = s.AudioRate;
                samples = s.AudioBits > 0 ? s.AudioBits : samples;
                return rate > 0 || frameBytes > data.Length;
            case TsCodec.Aac:
                if (!AdtsHeader.TryRead(data, out AdtsHeader adts) || (s.Adts is { } first && !first.Matches(adts)) || adts.ChannelConfiguration == 0)
                {
                    return false;
                }

                frameBytes = adts.FrameBytes;
                skip = adts.HeaderBytes;
                samples = adts.Samples;
                rate = adts.SampleRate;
                if (adts.HasCrc && adts.Blocks > 1)
                {
                    // Each raw data block carries its own CRC: without parsing the blocks they cannot be told apart.
                    if (!_warnedBlocks)
                    {
                        _warnedBlocks = true;
                        Warn("adts-blocks", "ADTS frames with several raw data blocks and CRCs are skipped.", s.TrackNumber);
                    }

                    skip = frameBytes;
                }

                if (frameBytes <= data.Length)
                {
                    s.Adts ??= adts;
                }

                return true;
            case TsCodec.MpegAudio:
                if (!MpegAudioHeader.IsValid(data) || (s.MpegHeader.Length > 0 && !MpegAudioHeader.Matches(s.MpegHeader, data)))
                {
                    return false;
                }

                MpegAudioHeader mpeg = new(data);
                frameBytes = mpeg.TotalBytes(0);
                samples = mpeg.SamplesPerFrame;
                rate = mpeg.SampleRate;
                if (frameBytes == 0)
                {
                    return false; // free format: its length is not in the header
                }

                if (frameBytes <= data.Length && s.MpegHeader.Length == 0)
                {
                    s.MpegHeader = data[..MpegAudioHeader.Size].ToArray();
                }

                return true;
            default:
                if (!Ac3Header.TryRead(data, out Ac3Header ac3) || ac3.IsEac3 || ac3.FrameBytes <= 0)
                {
                    return false;
                }

                frameBytes = ac3.FrameBytes;
                samples = ac3.Samples;
                rate = ac3.SampleRate;
                if (frameBytes <= data.Length)
                {
                    s.Ac3 ??= ac3;
                }

                return true;
        }
    }

    /// <summary>
    /// Reads an E-AC-3 packet: an independent frame of substream 0 and the frames that follow it until the next one, its dependent
    /// substreams and any further programs, as one packet. Without the next frame in sight it waits, except at the end.
    /// </summary>
    private static bool TryEac3(TsStream s, ReadOnlySpan<byte> data, bool final, out int frameBytes, out int samples, out int rate)
    {
        frameBytes = samples = rate = 0;
        if (!Ac3Header.TryRead(data, out Ac3Header first) || !first.IsEac3 || first.StreamType == Ac3Header.Dependent || first.SubstreamId != 0
            || first.FrameBytes <= 0 || (s.AudioRate > 0 && first.SampleRate != s.AudioRate))
        {
            return false;
        }

        samples = first.Samples;
        rate = first.SampleRate;
        int at = first.FrameBytes;
        while (true)
        {
            if (at + Ac3Header.Size > data.Length)
            {
                frameBytes = final && at <= data.Length ? at : data.Length + 1;
                break;
            }

            if (!Ac3Header.TryRead(data[at..], out Ac3Header next) || !next.IsEac3 || (next.StreamType != Ac3Header.Dependent && next.SubstreamId == 0) || next.FrameBytes <= 0)
            {
                frameBytes = at;
                break;
            }

            at += next.FrameBytes;
        }

        if (s.AudioRate == 0 && frameBytes <= data.Length)
        {
            (s.AudioRate, s.AudioChannels, s.AudioLayout) = (first.SampleRate, first.Channels, first.Layout);
        }

        return true;
    }

    private void EmitAudio(TsStream s, int offset, ReadOnlySpan<byte> frame, int samples, int rate)
    {
        if (s.TakeAnchor(offset, out long anchor, out long position, out TsClock.State clock))
        {
            s.AnchorTime = anchor;
            s.SamplesSinceAnchor = 0;
            s.HasTime = true;
            if (IsIndexed(s))
            {
                NoteKeyframe(s, anchor, position, clock);
            }
        }

        if (!s.HasTime || frame.Length == 0 || _byPid[s.Pid] != s)
        {
            s.SamplesSinceAnchor += samples;
            return; // before the first timestamp, or a skipped frame
        }

        long time = s.AnchorTime + (s.SamplesSinceAnchor * TicksPerSecond / rate);
        long next = s.AnchorTime + ((s.SamplesSinceAnchor + samples) * TicksPerSecond / rate);
        s.SamplesSinceAnchor += samples;
        s.FrameTicks = next - time;
        _clock.Extend(next);
        s.LastTime = time;
        EncodedPacket packet = EncodedPacket.Rent(s.TrackNumber, frame.Length, new MediaTime(time - _origin, TimeBase));
        frame.CopyTo(packet.GetWritableData().Span);
        packet.Duration = new MediaTime(next - time, TimeBase);

        // A TrueHD access unit can be decoded from only where a major sync restarts the decoder's state.
        packet.IsKeyframe = s.Codec != TsCodec.TrueHd || (frame.Length >= 8 && frame[4] == 0xF8 && frame[5] == 0x72 && frame[6] == 0x6F && frame[7] == 0xBA);
        _ready.Enqueue(packet);
    }
}
