using System.Globalization;

using Egami.Pixels;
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
internal sealed class MpegTsDemuxer : IDemuxer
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
    private readonly Dictionary<int, List<TsStreamEntry>> _pmts = [];
    private int _patLast = -1;
    private bool _patComplete;

    public MpegTsDemuxer(Stream stream, MediaContext context, bool leaveOpen, int? programNumber)
    {
        _input = new MediaInput(stream, leaveOpen, MpegTsFormat.Instance.Name);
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

    public void Seek(MediaTime time, int? trackNumber = null)
    {
        if (!CanSeek)
        {
            throw new NotSupportedException("The stream cannot seek.");
        }

        if (trackNumber is { } n && n != _seekStream?.Track?.Number)
        {
            if (!_streams.Exists(s => s.Track!.Number == n))
            {
                throw new ArgumentException($"Track {n} is not in the file.", nameof(trackNumber));
            }
        }

        // Stage A keeps one index, of the first video track (or the first track): seeking on another track uses it too.
        long target = time.Rescale(TimeBase).Ticks + _origin;
        while (!_indexComplete && (_keyframes.Count == 0 || _keyframes[^1].Time < target))
        {
            if (ReadPacket() is not { } skipped)
            {
                _indexComplete = true;
                break;
            }

            skipped.Dispose();
        }

        (long Time, long Position, TsClock.State Clock) entry = (0, _dataStart, default);
        if (_keyframes.Count > 0)
        {
            entry = _keyframes[0];
            foreach ((long Time, long Position, TsClock.State Clock) k in _keyframes)
            {
                if (k.Time <= target)
                {
                    entry = k;
                }
            }
        }

        MoveTo(entry.Position);
        if (entry.Clock.Mapping is null)
        {
            _clock.Clear();
        }
        else
        {
            _clock.Restore(entry.Clock);
        }

        DisposeReady();
        _ended = false;
        foreach (TsStream s in _streams)
        {
            s.Reset();
        }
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

            if (program is not null && (!more || _streams.TrueForAll(s => s.Ready || _byPid[s.Pid] != s)))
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
            if (!_pmts.TryGetValue(number, out List<TsStreamEntry>? entries))
            {
                if (!last)
                {
                    return null; // an earlier program's table is still to come
                }

                continue;
            }

            if (entries.Exists(e => IsVideoType(e.StreamType)))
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
        foreach (TsStreamEntry entry in _pmts[program])
        {
            TsCodec? codec = entry.StreamType switch
            {
                0x1B => TsCodec.H264,
                0x24 => TsCodec.Hevc,
                0x0F => TsCodec.Aac,
                0x03 or 0x04 => TsCodec.MpegAudio,
                0x81 => TsCodec.Ac3,
                0x06 when entry.Ac3Descriptor || entry.Registration == TsTables.Ac3Registration => TsCodec.Ac3,
                0x06 when !entry.Eac3Descriptor => TsCodec.Private,
                _ => null,
            };
            if (codec is not { } c)
            {
                Warn("ts-stream-unsupported", $"Stream type 0x{entry.StreamType:X2} on PID {entry.Pid} is not read.");
                continue;
            }

            if (_byPid[entry.Pid] is not null || entry.Pid is < 0x10 or 0x1FFF)
            {
                continue;
            }

            TsStream stream = new(entry.Pid, c, entry.Language, _streams.Count + 1, _streams.Count);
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
                List<TsStreamEntry> entries = [];
                if (TsTables.TryReadPmt(section, _context.Limits.MaxTracks, out int program, entries) && !_pmts.ContainsKey(program)
                    && _programs.Exists(p => p.Program == program && p.Pid == pid))
                {
                    _pmts[program] = entries;
                }
            }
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
                Warn("ts-stream-unsupported", $"The private stream (type 0x06) on PID {s.Pid} is not AAC or AC-3, and is not read.");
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

        _origin = kept.Min(s => s.FirstTime!.Value);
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
            if (_probing)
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

    /// <summary>Drops the PES packet a lost transport packet broke.</summary>
    private void Lost(TsStream s)
    {
        if (!s.Waiting || s.Length > 0)
        {
            Warn("ts-continuity", $"A packet of PID {s.Pid} was lost; its PES packet is dropped.", _probing ? null : s.TrackNumber);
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

        if (!s.IsVideo && (s.PesRemaining == 0 || s.Length >= 1 << 16))
        {
            DrainAudio(s, final: false);
        }
    }

    private void StartPes(TsStream s)
    {
        ReadOnlySpan<byte> h = s.Header;
        int pesLength = (h[4] << 8) | h[5];
        s.PesRemaining = pesLength == 0 ? -1 : Math.Max(0, pesLength - (s.HeaderNeeded - 6));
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
                s.FirstTime ??= pts;
                if (s == _seekStream && s.IsVideo)
                {
                    _clock.SaveInto(ref s.PesClock);
                }
            }
        }

        if (s.IsVideo)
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
            if (s == _seekStream && pts is not null)
            {
                (s.UnitClock, s.PesClock) = (s.PesClock, s.UnitClock);
            }
        }
        else
        {
            DrainAudio(s, final: false);
            if (pts is { } time)
            {
                s.AddAnchor(time, s.PesPosition, s == _seekStream ? _clock.Save() : default);
            }
        }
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
        bool key = TsVideoHeaders.Scan(data, s.Codec == TsCodec.Hevc, s.Sequence is null, out TsVideoHeaders.Sequence? sequence);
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
        _clock.Extend(dts + frame);
        EncodedPacket packet = EncodedPacket.Rent(s.TrackNumber, s.Length, new MediaTime(pts - _origin, TimeBase));
        data.CopyTo(packet.GetWritableData().Span);
        packet.DecodeTimestamp = dts != pts ? new MediaTime(dts - _origin, TimeBase) : null;
        packet.Duration = frame > 0 ? new MediaTime(frame, TimeBase) : null;
        packet.IsKeyframe = key;
        if (key && s == _seekStream && s.UnitPts is not null && (_keyframes.Count == 0 || _keyframes[^1].Time < pts))
        {
            AddKeyframe(pts, s.UnitPosition, TsClock.Copy(s.UnitClock));
        }

        s.Length = 0;
        _ready.Enqueue(packet);
    }

    private void AddKeyframe(long time, long position, TsClock.State clock)
    {
        if (_keyframes.Count >= _context.Limits.MaxIndexEntries)
        {
            throw new LimitExceededException("MaxIndexEntries", _context.Limits.MaxIndexEntries, _keyframes.Count + 1L);
        }

        _keyframes.Add((time, position, clock));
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
            if (!TryFrame(s, data[at..], out int frameBytes, out int skip, out int samples, out int rate))
            {
                // Not a frame here: on to the next byte that could start one.
                int next = data[(at + 1)..].IndexOf(s.Codec == TsCodec.Ac3 ? (byte)0x0B : (byte)0xFF);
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
    private bool TryFrame(TsStream s, ReadOnlySpan<byte> data, out int frameBytes, out int skip, out int samples, out int rate)
    {
        frameBytes = skip = samples = rate = 0;
        switch (s.Codec)
        {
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

    private void EmitAudio(TsStream s, int offset, ReadOnlySpan<byte> frame, int samples, int rate)
    {
        if (s.TakeAnchor(offset, out long anchor, out long position, out TsClock.State clock))
        {
            s.AnchorTime = anchor;
            s.SamplesSinceAnchor = 0;
            s.HasTime = true;
            if (s == _seekStream && (_keyframes.Count == 0 || _keyframes[^1].Time < anchor))
            {
                AddKeyframe(anchor, position, clock);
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
        _clock.Extend(next);
        EncodedPacket packet = EncodedPacket.Rent(s.TrackNumber, frame.Length, new MediaTime(time - _origin, TimeBase));
        frame.CopyTo(packet.GetWritableData().Span);
        packet.Duration = new MediaTime(next - time, TimeBase);
        packet.IsKeyframe = true;
        _ready.Enqueue(packet);
    }
}
