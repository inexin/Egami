using System.Text;

using Egami.Metadata;
using Egami.Video.Audio.Codecs.Ac3;
using Egami.Video.Codecs;

namespace Egami.Video.Containers.Mp4;

/// <summary>
/// Writes ISO MP4 (V4.1 Design Q4, Q8, Q11): ftyp, moov and one mdat, each track's samples in chunks of about half a second,
/// interleaved by time. By default moov goes before mdat: on a stream that can seek and read, the media is written in place and
/// moved forward at the end; otherwise it waits in a temporary file. With moov at the end, the media goes straight to the
/// output. Edit lists keep start offsets and codec delays; tags, cover art and chapters (Nero chpl and a QuickTime chapter
/// track) are written. With <c>quickTime</c> set (<see cref="MovFormat"/>) the file is a QuickTime movie instead: the qt brand,
/// a wide atom before mdat, QuickTime's handlers and sample descriptions (<see cref="MovSampleEntries"/>), a timecode track
/// the first video track refers to (<see cref="MovFormat.StartTimecode"/>, or one read from the source), and tags as QuickTime
/// meta keys (mdta) as well.
/// </summary>
internal sealed class Mp4Muxer : SpooledMuxer
{
    private const int HeaderReserve = 16;
    private const int ChunkBytes = 1 << 20;
    private const uint MovieTimescale = 1000;

    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly bool _moovAtEnd;
    private readonly bool _inPlace;
    private readonly bool _quickTime;
    private readonly MediaMetadata _metadata;
    private readonly Action<MediaWarning>? _warnings;
    private readonly List<TrackWriter> _tracks = [];
    private readonly Dictionary<int, TrackWriter> _byInput = [];
    private readonly Stream _media;
    private Stream _mediaOut;
    private readonly byte[] _ftyp;
    private readonly long _mediaStart;
    private readonly TrackWriter? _timecodeVideo;
    private readonly uint _timecodeFrame;
    private long _mediaLength;
    private bool _finished;

    public Mp4Muxer(Stream stream, IReadOnlyList<TrackInfo> tracks, MediaMetadata metadata, MediaContext context, bool leaveOpen, bool moovAtEnd, bool quickTime = false, string? timecode = null)
    {
        if (!stream.CanWrite)
        {
            throw new NotSupportedException("The output is not writable.");
        }

        if (tracks.Count == 0 || tracks.Count > 1000)
        {
            throw new NotSupportedException("This writer holds 1 to 1000 tracks.");
        }

        if (moovAtEnd && !stream.CanSeek)
        {
            throw new NotSupportedException("Writing moov after the media needs a stream that can seek, to set mdat's size; write moov first instead.");
        }

        // A start timecode: the tmcd sample description and frame number, counted at the first video track's frame rate.
        VideoTrackInfo? timecodeVideo = null;
        byte[]? timecodeEntry = null;
        if (timecode is not null && quickTime)
        {
            MovTimecode start = MovTimecode.Parse(timecode, nameof(MovFormat.StartTimecode));
            timecodeVideo = tracks.OfType<VideoTrackInfo>().FirstOrDefault()
                ?? throw new NotSupportedException("A timecode track counts the frames of a video track, and there is none.");
            Rational rate = timecodeVideo.FrameRate is { Numerator: > 0, Denominator: > 0 } r ? r
                : throw new NotSupportedException($"Track {timecodeVideo.Number}'s frame rate is unknown, and a timecode track counts its frames at it.");
            _timecodeFrame = start.FrameNumber(rate, nameof(MovFormat.StartTimecode));
            timecodeEntry = start.SampleEntry(rate, TimescaleOf(timecodeVideo));
        }

        foreach (TrackInfo track in tracks)
        {
            if ((quickTime ? MovSampleEntries.Unsupported(track) : Mp4SampleEntries.Unsupported(track)) is { } reason)
            {
                throw new NotSupportedException(reason + ".");
            }

            if (_byInput.ContainsKey(track.Number))
            {
                throw new ArgumentException($"Track number {track.Number} appears twice.", nameof(tracks));
            }

            // A timecode track given with a start timecode set keeps its place and gets the new timecode.
            bool restamp = timecodeEntry is not null && Mp4SampleEntries.HandlerOf(track) == "tmcd";
            TrackWriter writer = new(restamp ? TimecodeTrack(track, timecodeEntry!) : track, _tracks.Count + 1, quickTime) { IsTimecode = restamp };
            _tracks.Add(writer);
            _byInput[track.Number] = writer;
        }

        Tracks = [.. _tracks.Select(t => t.Output)];
        if (timecodeVideo is not null)
        {
            _timecodeVideo = _byInput[timecodeVideo.Number];
            if (!_tracks.Any(t => t.IsTimecode))
            {
                TrackInfo added = TimecodeTrack(new TrackInfo { Number = 0, Kind = TrackKind.Other, CodecId = CodecIds.QuickTimeOther, TimeBase = new Rational(1, 1), IsDefault = false }, timecodeEntry!);
                _tracks.Add(new TrackWriter(added, _tracks.Count + 1, quickTime) { IsTimecode = true });
            }
        }

        _stream = stream;
        _leaveOpen = leaveOpen;
        _moovAtEnd = moovAtEnd;
        _quickTime = quickTime;
        _metadata = metadata;
        _warnings = context.Warnings;
        _ftyp = quickTime ? MovSampleEntries.Ftyp() : Ftyp(tracks);
        _inPlace = moovAtEnd || (stream.CanSeek && stream.CanRead);
        if (_inPlace)
        {
            _mediaStart = stream.Position + _ftyp.Length + HeaderReserve;
            stream.Write(_ftyp);
            stream.Write(new byte[HeaderReserve]);
            _media = new BufferedStream(stream, 1 << 16);
        }
        else
        {
            _media = context.CreateTemporaryFile();
        }

        _mediaOut = _media;

        if (metadata.Attachments.Any(a => !IsCover(a)) || metadata.Chapters.Any(c => c.Language is not null))
        {
            _warnings?.Invoke(new MediaWarning("metadata-dropped", (quickTime ? "QuickTime" : "MP4") + " holds cover art but no other attachments, and no chapter languages; they are left out."));
        }
    }

    public override IReadOnlyList<TrackInfo> Tracks { get; }

    protected override async ValueTask SpoolAsync(MuxSpools spools, CancellationToken cancellationToken) =>
        _mediaOut = await spools.AddAsync(_mediaOut, cancellationToken).ConfigureAwait(false);

    protected override void Write(EncodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (_finished)
        {
            throw new InvalidOperationException("The muxer was finished.");
        }

        if (!_byInput.TryGetValue(packet.TrackNumber, out TrackWriter? track))
        {
            throw new ArgumentException($"Track {packet.TrackNumber} was not given to the muxer.", nameof(packet));
        }

        if (track.IsTimecode)
        {
            // The source's timecode samples: the start timecode takes their place.
            return;
        }

        if (track.Add(packet, _warnings))
        {
            Flush(track);
        }
    }

    protected override void Complete()
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        ChapterTrack? chapters = EndMedia();
        _mediaOut.Flush();
        Ending ending = End(chapters);
        if (_moovAtEnd)
        {
            _stream.Position = ending.HeaderAt;
            _stream.Write(ending.MdatHeader);
            _stream.Position = _mediaStart + _mediaLength;
            _stream.Write(ending.Moov);
        }
        else if (_inPlace)
        {
            ShiftForward(ending.HeaderAt, ending.MdatSize, ending.Moov.Length);
            _stream.Position = ending.HeaderAt;
            _stream.Write(ending.Moov);
            _stream.Write(ending.MdatHeader);
        }
        else
        {
            _stream.Write(_ftyp);
            _stream.Write(ending.Moov);
            _stream.Write(ending.MdatHeader);
            _media.Position = 0;
            _media.CopyTo(_stream);
        }

        _stream.Flush();
    }

    protected override async ValueTask CompleteAsync(MuxSpools spools, CancellationToken cancellationToken)
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        ChapterTrack? chapters = EndMedia();
        _mediaOut.Flush();
        await spools.FinishAsync(cancellationToken).ConfigureAwait(false);
        Ending ending = End(chapters);
        if (_moovAtEnd)
        {
            _stream.Position = ending.HeaderAt;
            await _stream.WriteAsync(ending.MdatHeader, cancellationToken).ConfigureAwait(false);
            _stream.Position = _mediaStart + _mediaLength;
            await _stream.WriteAsync(ending.Moov, cancellationToken).ConfigureAwait(false);
        }
        else if (_inPlace)
        {
            await ShiftForwardAsync(ending.HeaderAt, ending.MdatSize, ending.Moov.Length, cancellationToken).ConfigureAwait(false);
            _stream.Position = ending.HeaderAt;
            await _stream.WriteAsync(ending.Moov, cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync(ending.MdatHeader, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await _stream.WriteAsync(_ftyp, cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync(ending.Moov, cancellationToken).ConfigureAwait(false);
            await _stream.WriteAsync(ending.MdatHeader, cancellationToken).ConfigureAwait(false);
            _media.Position = 0;
            await _media.CopyToAsync(_stream, cancellationToken).ConfigureAwait(false);
        }

        await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override void Close()
    {
        if (!_inPlace)
        {
            _media.Dispose();
        }

        if (!_leaveOpen)
        {
            _stream.Dispose();
        }
    }

    /// <summary>Writes the samples still waiting: the timecode's, each track's last chunk and the chapter track's.</summary>
    private ChapterTrack? EndMedia()
    {
        if (_timecodeVideo is not null)
        {
            AddTimecodeSamples(_timecodeVideo);
        }

        foreach (TrackWriter track in _tracks.Where(t => t.PendingCount > 0).OrderBy(t => t.PendingStart))
        {
            Flush(track);
        }

        return _metadata.Chapters.Count > 0 ? WriteChapterSamples() : null;
    }

    /// <summary>The moov box and mdat header, and where they go.</summary>
    private Ending End(ChapterTrack? chapters)
    {
        long mdatSize = HeaderReserve + _mediaLength;
        long headerAt = _mediaStart - HeaderReserve;
        byte[] header = MdatHeader(mdatSize, _quickTime);
        if (_moovAtEnd)
        {
            return new Ending(Moov(_mediaStart, chapters), header, headerAt, mdatSize);
        }

        // moov first: its size moves the media, and the move may need 64-bit chunk offsets, which changes its size again.
        // From a temporary file the output is written from its start.
        long ftypEnd = _inPlace ? headerAt : _ftyp.Length;
        byte[] moov = Moov(ftypEnd + HeaderReserve, chapters);
        for (int i = 0; i < 3; i++)
        {
            byte[] next = Moov(ftypEnd + moov.Length + HeaderReserve, chapters);
            if (next.Length == moov.Length)
            {
                moov = next;
                break;
            }

            moov = next;
        }

        return new Ending(moov, header, headerAt, mdatSize);
    }

    /// <summary>A timecode track with the start timecode's sample description, in its time scale.</summary>
    private static TrackInfo TimecodeTrack(TrackInfo track, byte[] entry)
    {
        uint timescale = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(entry.AsSpan(24));
        return track with { CodecId = CodecIds.QuickTimeOther, CodecPrivate = entry, TimeBase = new Rational(1, Math.Max(1, timescale)), Duration = null, CodecDelay = null };
    }

    /// <summary>Adds each timecode track's one sample: the start frame number, lasting from the video's first shown frame to its end.</summary>
    private void AddTimecodeSamples(TrackWriter video)
    {
        (long start, long end) = video.Shown();
        start = Math.Max(0, start);
        byte[] frame = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(frame, _timecodeFrame);
        foreach (TrackWriter track in _tracks.Where(t => t.IsTimecode))
        {
            long at = (long)((Int128)start * track.Timescale / video.Timescale);
            long length = Math.Max(1, (long)(((Int128)Math.Max(0, end - start) * track.Timescale + video.Timescale - 1) / video.Timescale));
            using EncodedPacket packet = new(0, frame, new MediaTime(at, track.TimeBase)) { Duration = new MediaTime(length, track.TimeBase), IsKeyframe = true };
            track.Add(packet, null);
        }
    }

    internal static bool IsCover(AttachmentInfo a) => a.IsCoverArt && a.MediaType is "image/jpeg" or "image/png";

    private void Flush(TrackWriter track)
    {
        track.Chunks.Add((_mediaLength, track.PendingCount));
        _mediaOut.Write(track.Pending.GetBuffer().AsSpan(0, (int)track.Pending.Length));
        _mediaLength += track.Pending.Length;
        track.ClearPending();
    }

    /// <summary>Moves <paramref name="length"/> bytes at <paramref name="start"/> forward by <paramref name="by"/>, last block first.</summary>
    private void ShiftForward(long start, long length, long by)
    {
        byte[] block = new byte[1 << 20];
        for (long end = start + length; end > start;)
        {
            int n = (int)Math.Min(block.Length, end - start);
            _stream.Position = end - n;
            _stream.ReadExactly(block, 0, n);
            _stream.Position = end - n + by;
            _stream.Write(block, 0, n);
            end -= n;
        }
    }

    /// <summary>Moves bytes forward as <see cref="ShiftForward"/> does, awaiting the reads and writes.</summary>
    private async ValueTask ShiftForwardAsync(long start, long length, long by, CancellationToken cancellationToken)
    {
        byte[] block = new byte[1 << 20];
        for (long end = start + length; end > start;)
        {
            int n = (int)Math.Min(block.Length, end - start);
            _stream.Position = end - n;
            await _stream.ReadExactlyAsync(block.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
            _stream.Position = end - n + by;
            await _stream.WriteAsync(block.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
            end -= n;
        }
    }

    private static byte[] MdatHeader(long size, bool quickTime)
    {
        BoxWriter w = new();
        if (size - 8 <= uint.MaxValue)
        {
            // An 8-byte free box (QuickTime's wide, which is there to become a 64-bit size) fills the reserve, then a 32-bit mdat header.
            w.U32(8);
            w.Type(quickTime ? "wide" : "free");
            w.U32((uint)(size - 8));
            w.Type("mdat");
        }
        else
        {
            w.U32(1);
            w.Type("mdat");
            w.U64((ulong)size);
        }

        return w.ToArray();
    }

    private static byte[] Ftyp(IReadOnlyList<TrackInfo> tracks)
    {
        BoxWriter w = new();
        w.Start("ftyp");
        w.Type("isom");
        w.U32(0x200);
        w.Type("isom");
        w.Type("iso2");
        w.Type("iso6");
        if (tracks.Any(t => t.CodecId == CodecIds.Av1))
        {
            w.Type("av01");
        }

        w.Type("mp41");
        w.End();
        return w.ToArray();
    }

    /// <summary>Writes the chapter titles as samples of a text track, after the media.</summary>
    private ChapterTrack WriteChapterSamples()
    {
        List<ChapterInfo> chapters = [.. _metadata.Chapters.OrderBy(c => c.Start)];
        Rational ms = new(1, 1000);
        ChapterTrack track = new(_tracks.Count + 1);
        long offset = _mediaLength;
        for (int i = 0; i < chapters.Count; i++)
        {
            long start = Math.Max(0, chapters[i].Start.Rescale(ms).Ticks);
            long end = i + 1 < chapters.Count ? chapters[i + 1].Start.Rescale(ms).Ticks : chapters[i].End?.Rescale(ms).Ticks ?? start + 1;
            byte[] title = Encoding.UTF8.GetBytes(chapters[i].Title ?? "");
            int length = Math.Min(title.Length, ushort.MaxValue);
            BoxWriter sample = new();
            sample.U16(length);
            sample.Bytes(title.AsSpan(0, length));
            sample.U32(12); // encd: the text is UTF-8
            sample.Type("encd");
            sample.U32(0x100);
            byte[] bytes = sample.ToArray();
            _mediaOut.Write(bytes);
            track.Samples.Add((bytes.Length, Math.Max(1, end - start), start));
            _mediaLength += bytes.Length;
        }

        track.Offset = offset;
        return track;
    }

    private byte[] Moov(long mediaData, ChapterTrack? chapters)
    {
        BoxWriter w = new();
        long movieDuration = _tracks.Count == 0 ? 0 : _tracks.Max(t => t.MovieDuration(MovieTimescale));
        w.Start("moov");
        w.StartFull("mvhd", 0, 0);
        w.U32(0);
        w.U32(0);
        w.U32(MovieTimescale);
        w.U32((uint)Math.Min(movieDuration, uint.MaxValue));
        w.U32(0x00010000); // rate
        w.U16(0x0100); // volume
        w.Zeros(10);
        Matrix(w, ImageOrientation.Normal, 0, 0);
        w.Zeros(24);
        w.U32((uint)(_tracks.Count + (chapters is null ? 1 : 2)));
        w.End();
        // In a QuickTime movie the first video track refers to the first timecode track, so players show its timecode.
        TrackWriter? timecode = _quickTime ? _tracks.FirstOrDefault(t => Mp4SampleEntries.HandlerOf(t.Input) == "tmcd") : null;
        TrackWriter? timed = timecode is null ? null : _timecodeVideo ?? _tracks.FirstOrDefault(t => t.Input.Kind == TrackKind.Video);
        foreach (TrackWriter track in _tracks)
        {
            track.WriteTrak(w, mediaData, MovieTimescale, chapters is not null && track == _tracks[0] ? chapters.Id : null, track == timed ? timecode!.Id : null);
        }

        chapters?.WriteTrak(w, mediaData, MovieTimescale, movieDuration, _quickTime);
        if (_quickTime)
        {
            MovKeys(w, _metadata);
        }

        Udta(w, _metadata, _tracks.Select(t => t.GaplessTag()).FirstOrDefault(t => t is not null), _quickTime);

        w.End();
        return w.ToArray();
    }

    /// <summary>
    /// Writes moov's udta: Nero chapters (chpl), and the tags and cover art as iTunes items. A source's iTunSMPB tag is left out,
    /// as it describes the source's packets; <paramref name="gapless"/> is the one for this file's AAC track, if it has priming.
    /// A QuickTime movie (<paramref name="quickTime"/>) also has the ©-named tags as QuickTime user data text, which QuickTime's
    /// own readers show.
    /// </summary>
    internal static void Udta(BoxWriter w, MediaMetadata metadata, string? gapless = null, bool quickTime = false)
    {
        const uint Freeform = 0x2D2D2D2D; // "----"
        List<(uint Type, string? Name, string Value)> items = [];
        Dictionary<string, uint> reverse = Mp4Metadata.ItemTags.GroupBy(p => p.Value).ToDictionary(g => g.Key, g => g.First().Key, StringComparer.OrdinalIgnoreCase);
        foreach ((string name, string value) in metadata.Tags)
        {
            if (name is "MAJOR_BRAND" or Mp4Gapless.TagName)
            {
                continue;
            }

            if (quickTime && !reverse.ContainsKey(name) && Mp4Metadata.AppleKeyOf(name) is not null)
            {
                // A tag only QuickTime's meta keys name (MAKE, MODEL, com.apple.quicktime.*): written there, by MovKeys.
                continue;
            }

            items.Add(reverse.TryGetValue(name, out uint code) ? (code, null, value) : (Freeform, name, value));
        }

        if (gapless is not null)
        {
            items.Add((Freeform, Mp4Gapless.TagName, gapless));
        }

        List<AttachmentInfo> covers = [.. metadata.Attachments.Where(IsCover)];
        if (items.Count == 0 && covers.Count == 0 && metadata.Chapters.Count == 0)
        {
            return;
        }

        w.Start("udta");
        if (metadata.Chapters.Count > 0)
        {
            // Nero chapters: start times in 100 ns units and Pascal titles.
            List<ChapterInfo> chapters = [.. metadata.Chapters.OrderBy(c => c.Start).Take(255)];
            w.StartFull("chpl", 1, 0);
            w.U32(0);
            w.U8(chapters.Count);
            foreach (ChapterInfo chapter in chapters)
            {
                w.U64((ulong)Math.Max(0, chapter.Start.Rescale(new Rational(1, 10_000_000)).Ticks));
                byte[] title = Encoding.UTF8.GetBytes(chapter.Title ?? "");
                int length = Utf8Prefix(title, 255);
                w.U8(length);
                w.Bytes(title.AsSpan(0, length));
            }

            w.End();
        }

        if (quickTime)
        {
            // QuickTime File Format, User Data Text: a 16-bit length, a language (packed ISO 639-2 "und", so the text is
            // UTF-8), then the text. The encoder tag is QuickTime's ©swr.
            foreach ((uint type, string? name, string value) in items)
            {
                if (name is null && type >> 24 == 0xA9)
                {
                    byte[] text = Encoding.UTF8.GetBytes(value);
                    int length = Utf8Prefix(text, ushort.MaxValue);
                    w.Start(type == 0xA9746F6F ? 0xA9737772 : type); // ©too, ©swr
                    w.U16(length);
                    w.U16(0x55C4);
                    w.Bytes(text.AsSpan(0, length));
                    w.End();
                }
            }
        }

        if (items.Count > 0 || covers.Count > 0)
        {
            w.StartFull("meta", 0, 0);
            w.StartFull("hdlr", 0, 0);
            w.U32(0);
            w.Type("mdir");
            w.Type("appl");
            w.Zeros(9);
            w.End();
            w.Start("ilst");
            foreach ((uint type, string? name, string value) in items)
            {
                w.Start(type);
                if (name is not null)
                {
                    w.StartFull("mean", 0, 0);
                    w.Bytes("com.apple.iTunes"u8);
                    w.End();
                    w.StartFull("name", 0, 0);
                    w.Bytes(Encoding.UTF8.GetBytes(name));
                    w.End();
                }

                w.Start("data");
                w.U32(1); // UTF-8
                w.U32(0);
                w.Bytes(Encoding.UTF8.GetBytes(value));
                w.End();
                w.End();
            }

            if (covers.Count > 0)
            {
                w.Start("covr");
                foreach (AttachmentInfo cover in covers)
                {
                    w.Start("data");
                    w.U32(cover.MediaType == "image/png" ? 14u : 13u);
                    w.U32(0);
                    w.Bytes(cover.Data.Span);
                    w.End();
                }

                w.End();
            }

            w.End();
            w.End();
        }

        w.End();
    }

    /// <summary>
    /// Writes moov's QuickTime metadata (QuickTime File Format, Metadata): a meta atom with an mdta handler, the keys, and an
    /// item list whose items are numbered by key, each with one UTF-8 data atom. It holds the tags that have one of Apple's
    /// keys (TITLE as com.apple.quicktime.title, DATE as creationdate, LOCATION as location.ISO6709, ENCODER as software, MAKE,
    /// MODEL and the like) and tags named with an Apple key.
    /// </summary>
    internal static void MovKeys(BoxWriter w, MediaMetadata metadata)
    {
        List<(string Key, string Value)> entries = [];
        foreach ((string name, string value) in metadata.Tags)
        {
            if (Mp4Metadata.AppleKeyOf(name) is { } key && !entries.Exists(e => e.Key == key))
            {
                entries.Add((key, value));
            }
        }

        if (entries.Count == 0)
        {
            return;
        }

        w.Start("meta");
        w.StartFull("hdlr", 0, 0);
        w.U32(0);
        w.Type("mdta");
        w.Zeros(12);
        w.U8(0); // empty name
        w.End();
        w.StartFull("keys", 0, 0);
        w.U32((uint)entries.Count);
        foreach ((string key, _) in entries)
        {
            w.Start("mdta");
            w.Bytes(Encoding.UTF8.GetBytes(key));
            w.End();
        }

        w.End();
        w.Start("ilst");
        for (int i = 0; i < entries.Count; i++)
        {
            w.Start((uint)(i + 1));
            w.Start("data");
            w.U32(1); // UTF-8
            w.U32(0); // the default locale
            w.Bytes(Encoding.UTF8.GetBytes(entries[i].Value));
            w.End();
            w.End();
        }

        w.End();
        w.End();
    }

    /// <summary>Gets how many leading bytes of a UTF-8 string fit in <paramref name="max"/> without cutting a character.</summary>
    private static int Utf8Prefix(byte[] text, int max)
    {
        int length = Math.Min(text.Length, max);
        while (length > 0 && length < text.Length && (text[length] & 0xC0) == 0x80)
        {
            length--;
        }

        return length;
    }

    /// <summary>Writes a tkhd matrix that turns the coded picture upright: the reverse of <see cref="Mp4Codecs.OrientationOf"/>.</summary>
    internal static void Matrix(BoxWriter w, ImageOrientation orientation, int width, int height)
    {
        const int One = 0x10000;
        (int a, int b, int c, int d, int x, int y) = orientation switch
        {
            ImageOrientation.FlipHorizontal => (-One, 0, 0, One, width, 0),
            ImageOrientation.Rotate180 => (-One, 0, 0, -One, width, height),
            ImageOrientation.FlipVertical => (One, 0, 0, -One, 0, height),
            ImageOrientation.Transpose => (0, One, One, 0, 0, 0),
            ImageOrientation.Rotate90 => (0, One, -One, 0, height, 0),
            ImageOrientation.Transverse => (0, -One, -One, 0, height, width),
            ImageOrientation.Rotate270 => (0, -One, One, 0, 0, width),
            _ => (One, 0, 0, One, 0, 0),
        };
        w.I32(a);
        w.I32(b);
        w.U32(0);
        w.I32(c);
        w.I32(d);
        w.U32(0);
        w.I32(x << 16);
        w.I32(y << 16);
        w.U32(0x40000000);
    }

    /// <summary>The ISO 639-2/T language packed five bits a letter, as mdhd stores it; "und" when unknown.</summary>
    internal static int PackLanguage(string? language)
    {
        string code = language is { Length: 3 } l && l.All(char.IsAsciiLetterLower) ? l : "und";
        return ((code[0] - 0x60) << 10) | ((code[1] - 0x60) << 5) | (code[2] - 0x60);
    }

    /// <summary>Gets a track's media timescale: the sample rate for audio (48 kHz for Opus), else its time base, else 90 kHz.</summary>
    internal static uint TimescaleOf(TrackInfo input) => input is AudioTrackInfo audio && (audio.SampleRate > 0 || input.CodecId == CodecIds.Opus)
        ? (uint)(input.CodecId == CodecIds.Opus ? 48000 : audio.SampleRate)
        : input.TimeBase.Numerator == 1 && input.TimeBase.Denominator <= uint.MaxValue ? (uint)input.TimeBase.Denominator : 90000;

    /// <summary>The samples of one track, gathered as packets come, with its chunk being filled.</summary>
    private sealed class TrackWriter
    {
        private readonly List<int> _sizes = [];
        private readonly List<long> _decodeTimes = [];
        private readonly List<int> _compositions = [];
        private readonly List<uint> _sync = [];
        private readonly List<bool> _discard = [];
        private readonly bool _quickTime;
        private readonly MovRawVideo? _raw;
        private readonly byte[]? _rawFrame;
        private readonly int _pcmFrame;
        private readonly AnnexBSamples? _annexB;
        private long? _lastDuration;
        private bool _hasCompositions;
        private bool _recordSet;

        public TrackWriter(TrackInfo input, int id, bool quickTime)
        {
            Input = input;
            Id = id;
            _quickTime = quickTime;
            if (quickTime && input is VideoTrackInfo video && MovRawVideo.For(video) is { } raw)
            {
                // QuickTime's uncompressed layouts: packets in another layout are repacked as they come.
                _raw = raw;
                _rawFrame = raw.IsCopy ? null : new byte[raw.FrameSize];
            }

            Output = input with { Number = id };
            _annexB = AnnexBSamples.For(input);
            Timescale = TimescaleOf(input);
            if (quickTime && input is AudioTrackInfo { CodecId: CodecIds.PcmLittleEndian or CodecIds.PcmBigEndian or CodecIds.PcmFloat } pcm
                && pcm.SampleRate > 0 && Timescale == pcm.SampleRate)
            {
                // QuickTime's sound media stores PCM one sample a frame (all channels of one instant), MovSampleEntries'
                // bytes per frame; the tables say so when the packets allow it (FramesOf).
                int bits = pcm.BitsPerSample > 0 ? pcm.BitsPerSample : pcm.CodecId == CodecIds.PcmFloat ? 32 : 16;
                _pcmFrame = bits / 8 * Math.Max(1, pcm.Channels);
            }
            TimeBase = new Rational(1, Timescale);
        }

        public TrackInfo Input { get; private set; }

        public TrackInfo Output { get; }

        public int Id { get; }

        /// <summary>Gets whether this is a timecode track the muxer writes itself, from the start timecode.</summary>
        public bool IsTimecode { get; init; }

        public uint Timescale { get; }

        public Rational TimeBase { get; }

        public MemoryStream Pending { get; } = new();

        public int PendingCount { get; private set; }

        public long PendingStart { get; private set; }

        /// <summary>Gets the chunks: where each starts in the media data and how many samples it holds.</summary>
        public List<(long Offset, int Samples)> Chunks { get; } = [];

        /// <summary>Adds a packet to the chunk being filled; returns whether the chunk is full (half a second, or 1 MB).</summary>
        public bool Add(EncodedPacket packet, Action<MediaWarning>? warnings)
        {
            long pts = packet.Timestamp.Rescale(TimeBase).Ticks;
            long dts = (packet.DecodeTimestamp ?? packet.Timestamp).Rescale(TimeBase).Ticks;
            if (_decodeTimes.Count > 0 && dts < _decodeTimes[^1])
            {
                warnings?.Invoke(new MediaWarning("mp4-timestamps", $"Track {Output.Number} has a packet that decodes before the one before it; it was moved after it.", Output.Number));
                dts = _decodeTimes[^1];
            }

            if (_decodeTimes.Count >= int.MaxValue - 1)
            {
                throw new NotSupportedException("A track holds at most 2^31 samples.");
            }

            if (_sizes.Count == 0 && Input.CodecPrivate.IsEmpty && Input is AudioTrackInfo { CodecId: CodecIds.Ac3 or CodecIds.EAc3 } audio)
            {
                // dac3 and dec3 describe the stream as its frames do: take them from the first packet.
                ReadOnlySpan<byte> data = packet.Data.Span;
                byte[] config = audio.CodecId == CodecIds.EAc3 ? Ac3Config.Dec3(data) : Ac3Header.TryRead(data, out Ac3Header h) && !h.IsEac3 ? Ac3Config.Dac3(h) : [];
                Input = audio with { CodecPrivate = config };
            }

            if (_sizes.Count == 0 && Input.CodecPrivate.IsEmpty && Input is VideoTrackInfo { CodecId: CodecIds.Mpeg1Video or CodecIds.Mpeg2Video } mpeg)
            {
                // esds carries the sequence header; a transport stream's track has it only in the packets.
                Input = mpeg with { CodecPrivate = MpegSequenceHeader(packet.Data.Span) };
            }

            ReadOnlySpan<byte> bytes = packet.Data.Span;
            if (_annexB is not null)
            {
                bytes = _annexB.Convert(bytes);
            }

            if (_rawFrame is not null)
            {
                _raw!.Convert(bytes, _rawFrame);
                bytes = _rawFrame;
            }

            long composition = Math.Clamp(pts - dts, int.MinValue, int.MaxValue);
            _hasCompositions |= composition != 0;
            _sizes.Add(bytes.Length);
            _decodeTimes.Add(dts);
            _compositions.Add((int)composition);
            if (packet.IsKeyframe)
            {
                _sync.Add((uint)_sizes.Count);
            }

            long duration = packet.Duration?.Rescale(TimeBase).Ticks ?? 0;
            _lastDuration = duration > 0 ? duration : null;
            _discard.Add(packet.IsDiscardable);

            if (PendingCount == 0)
            {
                PendingStart = dts;
            }

            Pending.Write(bytes);
            PendingCount++;
            return dts - PendingStart >= Timescale / 2 || Pending.Length >= ChunkBytes;
        }

        /// <summary>
        /// The sequence header of an MPEG-1 or MPEG-2 picture with its extensions (ISO/IEC 13818-2 6.2.2): from the sequence
        /// header code (0xB3) to the next group of pictures or picture start code; empty when the packet has none.
        /// </summary>
        private static byte[] MpegSequenceHeader(ReadOnlySpan<byte> data)
        {
            int start = data.IndexOf((ReadOnlySpan<byte>)[0, 0, 1, 0xB3]);
            if (start < 0)
            {
                return [];
            }

            int at = start + 4;
            while (true)
            {
                int next = data[at..].IndexOf((ReadOnlySpan<byte>)[0, 0, 1]);
                if (next < 0 || at + next + 3 >= data.Length)
                {
                    return data[start..].ToArray();
                }

                at += next + 3;
                if (data[at] is 0x00 or 0xB8)
                {
                    return data[start..(at - 3)].ToArray();
                }
            }
        }

        public void ClearPending()
        {
            Pending.SetLength(0);
            PendingCount = 0;
        }

        // The last packet lasts its duration; PCM without one lasts its frames, else as long as the one before it.
        private long Duration(int i) => i + 1 < _decodeTimes.Count ? _decodeTimes[i + 1] - _decodeTimes[i]
            : _lastDuration ?? (_pcmFrame > 0 && _sizes[i] > 0 && _sizes[i] % _pcmFrame == 0 ? _sizes[i] / _pcmFrame
                : _decodeTimes.Count > 1 ? _decodeTimes[^1] - _decodeTimes[^2] : 1);

        private long MediaDuration => _decodeTimes.Count == 0 ? 0 : _decodeTimes[^1] - _decodeTimes[0] + Duration(_decodeTimes.Count - 1);

        /// <summary>Gets the presented span: from the first packet shown to the end of the last, in the track's timescale.</summary>
        public (long Start, long End) Shown()
        {
            long start = long.MaxValue, end = long.MinValue;
            for (int i = 0; i < _decodeTimes.Count; i++)
            {
                if (!_discard[i])
                {
                    long pts = _decodeTimes[i] + _compositions[i];
                    start = Math.Min(start, pts);
                    // A sample without a duration still shows: an edit that ended at its start would cut it.
                    end = Math.Max(end, pts + Math.Max(Duration(i), 1));
                }
            }

            return start == long.MaxValue ? (0, 0) : (start, end);
        }

        /// <summary>
        /// Gets iTunes's gapless tag for an AAC track whose first packets are priming (shown from after their start), so that
        /// players that read iTunSMPB and not the edit list trim it too: the priming, the padding after the last shown sample
        /// and the shown length, in samples. Returns <see langword="null"/> for other tracks.
        /// </summary>
        public string? GaplessTag()
        {
            if (Input is not AudioTrackInfo { CodecId: CodecIds.Aac } audio || Timescale != audio.SampleRate || _decodeTimes.Count < 2)
            {
                return null;
            }

            (long start, long end) = Shown();
            long priming = Math.Max(start, 0) - _decodeTimes[0];
            long samples = end - Math.Max(start, 0);
            if (priming <= 0 || samples <= 0)
            {
                return null;
            }

            // Every AAC frame holds the same number of samples, the last one too, however much of it shows.
            long frame = _decodeTimes[^1] - _decodeTimes[^2];
            long total = _decodeTimes[^1] - _decodeTimes[0] + frame;
            return Mp4Gapless.Format(priming, Math.Max(0, total - priming - samples), samples);
        }

        public long MovieDuration(uint movieTimescale)
        {
            (long start, long end) = Shown();
            long delay = Math.Max(0, start);
            return (long)((Int128)(delay + Math.Max(0, end - Math.Max(start, 0))) * movieTimescale / Timescale);
        }

        public void WriteTrak(BoxWriter w, long mediaData, uint movieTimescale, int? chapterTrack, int? timecodeTrack = null)
        {
            (long shownStart, long shownEnd) = Shown();
            long delay = Math.Max(0, shownStart);
            long movieDuration = (long)((Int128)Math.Max(0, shownEnd - Math.Max(shownStart, 0) + delay) * movieTimescale / Timescale);
            VideoTrackInfo? video = Input as VideoTrackInfo;
            w.Start("trak");
            w.StartFull("tkhd", 0, Input.IsDefault ? 3u : 2u);
            w.U32(0);
            w.U32(0);
            w.U32((uint)Id);
            w.U32(0);
            w.U32((uint)Math.Min(movieDuration, uint.MaxValue));
            w.Zeros(8);
            w.U16(0); // layer
            w.U16(0); // alternate group
            w.U16(Input.Kind == TrackKind.Audio ? 0x0100 : 0);
            w.U16(0);
            Matrix(w, video?.Orientation ?? ImageOrientation.Normal, video?.Width ?? 0, video?.Height ?? 0);
            double aspect = video is null ? 1 : (double)video.PixelAspectRatio.Numerator / Math.Max(1, video.PixelAspectRatio.Denominator);
            w.U32(video is null ? 0 : (uint)Math.Clamp(Math.Round(video.Width * aspect * 65536), 0, uint.MaxValue));
            w.U32(video is null ? 0 : (uint)video.Height << 16);
            w.End();
            if (chapterTrack is not null || timecodeTrack is not null)
            {
                w.Start("tref");
                if (chapterTrack is { } chap)
                {
                    w.Start("chap");
                    w.U32((uint)chap);
                    w.End();
                }

                if (timecodeTrack is { } tmcd)
                {
                    w.Start("tmcd");
                    w.U32((uint)tmcd);
                    w.End();
                }

                w.End();
            }

            // An edit list when the track starts later than 0 (an empty edit) or its media starts before what it shows.
            long mediaTime = _decodeTimes.Count == 0 ? 0 : (shownStart > 0 ? shownStart : 0) - _decodeTimes[0];
            if (delay > 0 || mediaTime != 0)
            {
                w.Start("edts");
                w.StartFull("elst", 0, 0);
                w.U32(delay > 0 ? 2u : 1u);
                if (delay > 0)
                {
                    w.U32((uint)Math.Min((long)Math.Round((double)delay * movieTimescale / Timescale), uint.MaxValue));
                    w.I32(-1);
                    w.U32(0x10000);
                }

                w.U32(Movie(Math.Max(0, shownEnd - Math.Max(shownStart, 0)), movieTimescale));
                w.I32((int)Math.Clamp(mediaTime, 0, int.MaxValue));
                w.U32(0x10000);
                w.End();
                w.End();
            }

            w.Start("mdia");
            w.StartFull("mdhd", 0, 0);
            w.U32(0);
            w.U32(0);
            w.U32(Timescale);
            w.U32((uint)Math.Min(MediaDuration, uint.MaxValue));
            w.U16(PackLanguage(Input.Language));
            w.U16(0);
            w.End();
            string handler = _quickTime ? MovSampleEntries.TrackHandler(w, Input) : TrackHandler(w, Input);
            w.Start("minf");
            if (_quickTime)
            {
                MovSampleEntries.MediaHeaderAndData(w, handler);
            }
            else
            {
                MediaHeader(w, handler);
                Dinf(w);
            }

            w.Start("stbl");
            w.StartFull("stsd", 0, 0);
            w.U32(1);
            if (_annexB is { HasRecord: true } && !_recordSet)
            {
                // Annex B samples were made length-prefixed as they came; their parameter sets go into the record.
                Input = Input with { CodecPrivate = _annexB.Record(complete: !_annexB.InBand) };
                _recordSet = true;
            }

            bool inBand = _annexB?.InBand ?? false;
            if (_quickTime)
            {
                MovSampleEntries.Write(w, Input, inBand);
            }
            else
            {
                Mp4SampleEntries.Write(w, Input, inBand);
            }
            w.End();
            WriteTables(w, mediaData);
            w.End();
            w.End();
            w.End();
            if (Input.Name is { } name)
            {
                w.Start("udta");
                w.Start("name");
                w.Bytes(Encoding.UTF8.GetBytes(name));
                w.End();
                w.End();
            }

            w.End();
        }

        /// <summary>Converts ticks to the movie timescale, rounding up so an edit never ends before the last sample it shows.</summary>
        private uint Movie(long ticks, uint movieTimescale) => (uint)Math.Min((long)(((Int128)ticks * movieTimescale + Timescale - 1) / Timescale), uint.MaxValue);

        /// <summary>
        /// Gets the PCM frames of the track when it is written in QuickTime's layout, a sample a frame (QuickTime File Format,
        /// Sound Sample Descriptions: uncompressed sound has one frame a sample): every packet whole frames, each starting
        /// where the one before ends, all sync and shown when decoded. Else 0, and the track keeps a sample a packet, which
        /// QuickTime's readers read too.
        /// </summary>
        private long FramesOf()
        {
            if (_pcmFrame <= 0 || _hasCompositions || _sync.Count != _sizes.Count || _sizes.Count == 0)
            {
                return 0;
            }

            long total = 0;
            for (int i = 0; i < _sizes.Count; i++)
            {
                int frames = _sizes[i] / _pcmFrame;
                total += frames;
                if (frames == 0 || _sizes[i] % _pcmFrame != 0 || Duration(i) != frames)
                {
                    return 0;
                }
            }

            return total <= uint.MaxValue ? total : 0;
        }

        private void WriteTables(BoxWriter w, long mediaData)
        {
            if (FramesOf() is > 0 and long frames)
            {
                WriteFrameTables(w, mediaData, frames);
                return;
            }

            // stts: runs of equal durations.
            List<(long Count, long Delta)> times = [];
            for (int i = 0; i < _decodeTimes.Count; i++)
            {
                long delta = Math.Clamp(Duration(i), 0, uint.MaxValue);
                if (times.Count > 0 && times[^1].Delta == delta)
                {
                    times[^1] = (times[^1].Count + 1, delta);
                }
                else
                {
                    times.Add((1, delta));
                }
            }

            w.StartFull("stts", 0, 0);
            w.U32((uint)times.Count);
            foreach ((long count, long delta) in times)
            {
                w.U32((uint)count);
                w.U32((uint)delta);
            }

            w.End();
            if (_hasCompositions)
            {
                List<(long Count, int Offset)> runs = [];
                foreach (int c in _compositions)
                {
                    if (runs.Count > 0 && runs[^1].Offset == c)
                    {
                        runs[^1] = (runs[^1].Count + 1, c);
                    }
                    else
                    {
                        runs.Add((1, c));
                    }
                }

                w.StartFull("ctts", _compositions.Any(c => c < 0) ? 1 : 0, 0);
                w.U32((uint)runs.Count);
                foreach ((long count, int offset) in runs)
                {
                    w.U32((uint)count);
                    w.I32(offset);
                }

                w.End();
            }

            if (_sync.Count < _sizes.Count)
            {
                w.StartFull("stss", 0, 0);
                w.U32((uint)_sync.Count);
                foreach (uint s in _sync)
                {
                    w.U32(s);
                }

                w.End();
            }

            // stsc: runs of chunks with the same number of samples.
            List<(int FirstChunk, int Samples)> chunkRuns = [];
            for (int i = 0; i < Chunks.Count; i++)
            {
                if (chunkRuns.Count == 0 || chunkRuns[^1].Samples != Chunks[i].Samples)
                {
                    chunkRuns.Add((i + 1, Chunks[i].Samples));
                }
            }

            w.StartFull("stsc", 0, 0);
            w.U32((uint)chunkRuns.Count);
            foreach ((int first, int samples) in chunkRuns)
            {
                w.U32((uint)first);
                w.U32((uint)samples);
                w.U32(1);
            }

            w.End();
            bool constant = _sizes.Count > 0 && _sizes.All(s => s == _sizes[0]);
            w.StartFull("stsz", 0, 0);
            w.U32(constant ? (uint)_sizes[0] : 0);
            w.U32((uint)_sizes.Count);
            if (!constant)
            {
                foreach (int size in _sizes)
                {
                    w.U32((uint)size);
                }
            }

            w.End();
            WriteChunkOffsets(w, mediaData);
        }

        /// <summary>Writes PCM a sample a frame: each lasts one tick of the sample rate, has the frame's size, and is a sync sample.</summary>
        private void WriteFrameTables(BoxWriter w, long mediaData, long total)
        {
            w.StartFull("stts", 0, 0);
            w.U32(1);
            w.U32((uint)total);
            w.U32(1);
            w.End();

            // stsc: runs of chunks with the same number of frames.
            List<(int FirstChunk, long Samples)> chunkRuns = [];
            int packet = 0;
            for (int i = 0; i < Chunks.Count; i++)
            {
                long samples = 0;
                for (int end = packet + Chunks[i].Samples; packet < end; packet++)
                {
                    samples += _sizes[packet] / _pcmFrame;
                }

                if (chunkRuns.Count == 0 || chunkRuns[^1].Samples != samples)
                {
                    chunkRuns.Add((i + 1, samples));
                }
            }

            w.StartFull("stsc", 0, 0);
            w.U32((uint)chunkRuns.Count);
            foreach ((int first, long samples) in chunkRuns)
            {
                w.U32((uint)first);
                w.U32((uint)samples);
                w.U32(1);
            }

            w.End();
            w.StartFull("stsz", 0, 0);
            w.U32((uint)_pcmFrame);
            w.U32((uint)total);
            w.End();
            WriteChunkOffsets(w, mediaData);
        }

        private void WriteChunkOffsets(BoxWriter w, long mediaData)
        {
            bool wide = Chunks.Count > 0 && mediaData + Chunks[^1].Offset > uint.MaxValue;
            w.StartFull(wide ? "co64" : "stco", 0, 0);
            w.U32((uint)Chunks.Count);
            foreach ((long offset, _) in Chunks)
            {
                if (wide)
                {
                    w.U64((ulong)(mediaData + offset));
                }
                else
                {
                    w.U32((uint)(mediaData + offset));
                }
            }

            w.End();
        }
    }

    /// <summary>The QuickTime chapter text track (V4.1 Design Q8): a disabled text track whose samples are the chapter titles.</summary>
    private sealed class ChapterTrack(int id)
    {
        public int Id { get; } = id;

        public long Offset { get; set; }

        public List<(int Size, long Duration, long Start)> Samples { get; } = [];

        public void WriteTrak(BoxWriter w, long mediaData, uint movieTimescale, long movieDuration, bool quickTime)
        {
            long first = Samples.Count > 0 ? Samples[0].Start : 0;
            long duration = Samples.Sum(s => s.Duration);
            w.Start("trak");
            w.StartFull("tkhd", 0, 0); // disabled: players list it as chapters, not as a track
            w.U32(0);
            w.U32(0);
            w.U32((uint)Id);
            w.U32(0);
            w.U32((uint)Math.Min(Math.Max(movieDuration, first + duration), uint.MaxValue));
            w.Zeros(8);
            w.Zeros(8);
            Matrix(w, ImageOrientation.Normal, 0, 0);
            w.U32(0);
            w.U32(0);
            w.End();
            if (first > 0)
            {
                w.Start("edts");
                w.StartFull("elst", 0, 0);
                w.U32(2);
                w.U32((uint)first);
                w.I32(-1);
                w.U32(0x10000);
                w.U32((uint)duration);
                w.I32(0);
                w.U32(0x10000);
                w.End();
                w.End();
            }

            w.Start("mdia");
            w.StartFull("mdhd", 0, 0);
            w.U32(0);
            w.U32(0);
            w.U32(movieTimescale);
            w.U32((uint)Math.Min(duration, uint.MaxValue));
            w.U16(PackLanguage(null));
            w.U16(0);
            w.End();
            if (quickTime)
            {
                MovSampleEntries.Hdlr(w, "mhlr", "text", "Chapter Text Media Handler");
                w.Start("minf");
                MovSampleEntries.MediaHeaderAndData(w, "text");
            }
            else
            {
                Hdlr(w, "text", "ChapterHandler");
                w.Start("minf");
                w.StartFull("nmhd", 0, 0);
                w.End();
                Dinf(w);
            }

            w.Start("stbl");
            w.StartFull("stsd", 0, 0);
            w.U32(1);
            w.Start("text");
            w.Zeros(6);
            w.U16(1);
            w.Zeros(51); // display flags, justification, colors, text box, font and face: all defaults
            w.U8(0); // empty font name
            w.End();
            w.End();
            w.StartFull("stts", 0, 0);
            w.U32((uint)Samples.Count);
            foreach ((_, long d, _) in Samples)
            {
                w.U32(1);
                w.U32((uint)Math.Min(d, uint.MaxValue));
            }

            w.End();
            w.StartFull("stsc", 0, 0);
            w.U32(1);
            w.U32(1);
            w.U32((uint)Samples.Count);
            w.U32(1);
            w.End();
            w.StartFull("stsz", 0, 0);
            w.U32(0);
            w.U32((uint)Samples.Count);
            foreach ((int size, _, _) in Samples)
            {
                w.U32((uint)size);
            }

            w.End();
            bool wide = mediaData + Offset > uint.MaxValue;
            w.StartFull(wide ? "co64" : "stco", 0, 0);
            w.U32(1);
            if (wide)
            {
                w.U64((ulong)(mediaData + Offset));
            }
            else
            {
                w.U32((uint)(mediaData + Offset));
            }

            w.End();
            w.End();
            w.End();
            w.End();
            w.End();
        }
    }

    /// <summary>Writes a track's hdlr, named by its HANDLER_NAME tag or after its type; returns the handler type.</summary>
    internal static string TrackHandler(BoxWriter w, TrackInfo track)
    {
        string handler = Mp4SampleEntries.HandlerOf(track);
        Hdlr(w, handler, track.Tags.GetValueOrDefault("HANDLER_NAME") ?? handler switch
        {
            "vide" => "VideoHandler",
            "soun" => "SoundHandler",
            "sbtl" => "SubtitleHandler",
            "text" => "TextHandler",
            "tmcd" => "TimeCodeHandler",
            _ => "DataHandler",
        });
        return handler;
    }

    internal static void Hdlr(BoxWriter w, string handler, string name)
    {
        w.StartFull("hdlr", 0, 0);
        w.U32(0);
        w.Type(handler);
        w.Zeros(12);
        w.Bytes(Encoding.UTF8.GetBytes(name));
        w.U8(0);
        w.End();
    }

    internal static void MediaHeader(BoxWriter w, string handler)
    {
        switch (handler)
        {
            case "vide":
                w.StartFull("vmhd", 0, 1);
                w.Zeros(8);
                break;
            case "soun":
                w.StartFull("smhd", 0, 0);
                w.Zeros(4);
                break;
            case "sbtl":
                w.StartFull("sthd", 0, 0);
                break;
            default:
                w.StartFull("nmhd", 0, 0);
                break;
        }

        w.End();
    }

    internal static void Dinf(BoxWriter w)
    {
        w.Start("dinf");
        w.StartFull("dref", 0, 0);
        w.U32(1);
        w.StartFull("url ", 0, 1); // the media is in this file
        w.End();
        w.End();
        w.End();
    }

    /// <summary>What finishing writes besides the media: moov, the mdat header, where the header goes and mdat's size.</summary>
    private readonly record struct Ending(byte[] Moov, byte[] MdatHeader, long HeaderAt, long MdatSize);
}
