using System.Buffers.Binary;
using System.Text;

using Egami.Video.Containers.Mp3;
using Egami.Video.Containers.MpegTs;
using Egami.Video.Subtitles;

namespace Egami.Video.Containers.Hls;

/// <summary>
/// One segment's packets, with times as its own container gives them. <see cref="Base"/> is added to each to get the time the
/// segment's encoder stamped (an MPEG-2 presentation time for TS, packed audio and WebVTT; the decode time line for MP4).
/// </summary>
internal sealed class HlsSegmentData : IDisposable
{
    public required IReadOnlyList<TrackInfo> Tracks { get; init; }

    public required List<EncodedPacket> Packets { get; init; }

    /// <summary>Gets what to add to each packet's time, or <see langword="null"/> when the segment does not say (packed audio without its ID3 timestamp).</summary>
    public MediaTime? Base { get; init; }

    /// <summary>Gets the segment's start on the encoder's time line, or <see langword="null"/> when unknown.</summary>
    public MediaTime? Anchor { get; init; }

    /// <summary>Gets whether the times are 33-bit 90 kHz MPEG-2 timestamps, which wrap.</summary>
    public bool Wraps { get; init; }

    /// <summary>Gets whether the packets' times already count from the start of the presentation (WebVTT without X-TIMESTAMP-MAP).</summary>
    public bool OnTimeline { get; init; }

    public void Dispose()
    {
        foreach (EncodedPacket packet in Packets)
        {
            packet.Dispose();
        }

        Packets.Clear();
    }
}

/// <summary>
/// Reads a segment whole: MPEG-TS, fragmented MP4 after its initialization section, packed audio with its ID3 timestamp
/// (draft-pantos-hls-rfc8216bis 3.4) or WebVTT with X-TIMESTAMP-MAP (3.5), recognized by its bytes.
/// </summary>
internal static class HlsSegmentReader
{
    /// <summary>The 90 kHz clock of MPEG-2 timestamps.</summary>
    public static readonly Rational Mpeg2Clock = new(1, 90000);

    /// <summary>Zero in nanoseconds: time arithmetic keeps the left operand's time base, and <see cref="MediaTime.Zero"/>'s is whole seconds.</summary>
    public static readonly MediaTime NoTime = new(0, Rational.Nanosecond);

    private const string TimestampOwner = "com.apple.streaming.transportStreamTimestamp";

    public static HlsSegmentData Read(ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> init, MediaContext context)
    {
        ReadOnlySpan<byte> head = data.Span;
        if (Id3Tag.Size(head) > 0)
        {
            return PackedAudio(data, context);
        }

        if (MpegTsFormat.Instance.IsMatch(head[..Math.Min(head.Length, MpegTsFormat.Instance.SignatureLength)]))
        {
            return TransportStream(data, context);
        }

        if (IsWebVtt(head))
        {
            return WebVtt(data.Span, context);
        }

        if (!init.IsEmpty || IsIsoBox(head))
        {
            return FragmentedMp4(data, init, context);
        }

        if (AudioFormat(head) is not null)
        {
            return PackedAudio(data, context);
        }

        throw new CorruptDataException("HLS", 0, "The segment is not MPEG-TS, fragmented MP4, packed audio or WebVTT.");
    }

    private static bool IsWebVtt(ReadOnlySpan<byte> head)
    {
        if (head is [0xEF, 0xBB, 0xBF, ..])
        {
            head = head[3..];
        }

        return head.StartsWith("WEBVTT"u8) && (head.Length == 6 || head[6] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n');
    }

    private static bool IsIsoBox(ReadOnlySpan<byte> head) =>
        head.Length >= 8 && (head[4..8].SequenceEqual("ftyp"u8) || head[4..8].SequenceEqual("styp"u8) || head[4..8].SequenceEqual("moof"u8)
            || head[4..8].SequenceEqual("sidx"u8) || head[4..8].SequenceEqual("moov"u8) || head[4..8].SequenceEqual("prft"u8) || head[4..8].SequenceEqual("emsg"u8));

    private static ContainerFormat? AudioFormat(ReadOnlySpan<byte> head)
    {
        foreach (ContainerFormat f in (ReadOnlySpan<ContainerFormat>)[AdtsFormat.Instance, Ac3Format.Instance, Mp3Format.Instance])
        {
            if (f.IsMatch(head[..Math.Min(head.Length, f.SignatureLength)]))
            {
                return f;
            }
        }

        return null;
    }

    private static HlsSegmentData TransportStream(ReadOnlyMemory<byte> data, MediaContext context)
    {
        using MpegTsDemuxer demuxer = new(AsStream(data), context, leaveOpen: false, programNumber: null);
        List<EncodedPacket> packets = Drain(demuxer);
        MediaTime origin = new(demuxer.Origin, Mpeg2Clock);
        return new HlsSegmentData { Tracks = demuxer.Tracks, Packets = packets, Base = origin, Anchor = origin, Wraps = true };
    }

    private static HlsSegmentData FragmentedMp4(ReadOnlyMemory<byte> data, ReadOnlyMemory<byte> init, MediaContext context)
    {
        ReadOnlyMemory<byte> whole = data;
        if (!init.IsEmpty)
        {
            byte[] joined = new byte[init.Length + data.Length];
            init.CopyTo(joined);
            data.CopyTo(joined.AsMemory(init.Length));
            whole = joined;
        }

        using IDemuxer demuxer = Mp4Format.Instance.OpenDemuxer(AsStream(whole), context, leaveOpen: false);
        List<EncodedPacket> packets = Drain(demuxer);
        MediaTime? anchor = FirstTimes(packets);
        return new HlsSegmentData { Tracks = demuxer.Tracks, Packets = packets, Base = NoTime, Anchor = anchor };
    }

    private static HlsSegmentData PackedAudio(ReadOnlyMemory<byte> data, MediaContext context)
    {
        long? timestamp = null;
        int skip = 0;
        while (Id3Tag.Size(data.Span[skip..]) is > 0 and int size)
        {
            if (size > data.Length - skip)
            {
                throw new CorruptDataException("HLS", skip, "The segment's ID3 tag runs past its end.");
            }

            timestamp ??= PrivTimestamp(data.Span.Slice(skip, size));
            skip += size;
        }

        ReadOnlyMemory<byte> audio = data[skip..];
        ContainerFormat format = AudioFormat(audio.Span) ?? throw new CorruptDataException("HLS", skip, "The packed audio segment holds no ADTS, MPEG audio or AC-3 frames.");
        using IDemuxer demuxer = format.OpenDemuxer(AsStream(audio), context, leaveOpen: false);
        List<EncodedPacket> packets = Drain(demuxer);
        MediaTime? at = timestamp is { } t ? new MediaTime(t, Mpeg2Clock) : null;
        return new HlsSegmentData { Tracks = demuxer.Tracks, Packets = packets, Base = at, Anchor = at, Wraps = true };
    }

    private static HlsSegmentData WebVtt(ReadOnlySpan<byte> data, MediaContext context)
    {
        string text = Encoding.UTF8.GetString(data);
        if (text.Length > 0 && text[0] == '﻿')
        {
            text = text[1..];
        }

        (long Mpegts, MediaTime Local)? map = TimestampMap(text);
        List<EncodedPacket> packets = [];
        try
        {
            foreach ((string? id, string settings, string payload, MediaTime start, MediaTime end) in SubtitlePackets.WebVttCues(text, context))
            {
                packets.Add(SubtitlePackets.WebVttPacket(1, id, settings, payload, start, end));
            }
        }
        catch
        {
            foreach (EncodedPacket p in packets)
            {
                p.Dispose();
            }

            throw;
        }

        TrackInfo track = new()
        {
            Number = 1,
            Kind = TrackKind.Subtitle,
            CodecId = CodecIds.WebVtt,
            CodecPrivate = "WEBVTT"u8.ToArray(),
            TimeBase = new Rational(1, 1000),
        };
        if (map is not var (mpegts, local))
        {
            return new HlsSegmentData { Tracks = [track], Packets = packets, Base = NoTime, OnTimeline = true };
        }

        MediaTime anchor = new(mpegts, Mpeg2Clock);
        return new HlsSegmentData { Tracks = [track], Packets = packets, Base = anchor - local, Anchor = anchor, Wraps = true };
    }

    /// <summary>Reads X-TIMESTAMP-MAP=MPEGTS:n,LOCAL:t from the WebVTT header (3.5).</summary>
    internal static (long Mpegts, MediaTime Local)? TimestampMap(string text)
    {
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 0)
            {
                break;
            }

            if (!line.StartsWith("X-TIMESTAMP-MAP=", StringComparison.Ordinal))
            {
                continue;
            }

            long? mpegts = null;
            MediaTime? local = null;
            foreach (string part in line["X-TIMESTAMP-MAP=".Length..].Split(','))
            {
                string p = part.Trim();
                if (p.StartsWith("MPEGTS:", StringComparison.Ordinal) && long.TryParse(p.AsSpan(7), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long ts))
                {
                    mpegts = ts & ((1L << 33) - 1);
                }
                else if (p.StartsWith("LOCAL:", StringComparison.Ordinal) && WebVttFormat.TryTimestamp(p[6..], out MediaTime t))
                {
                    local = t;
                }
            }

            return mpegts is { } m ? (m, local ?? MediaTime.Zero) : null;
        }

        return null;
    }

    /// <summary>Finds the PRIV frame com.apple.streaming.transportStreamTimestamp in an ID3v2.3 or 2.4 tag: a 33-bit, 90 kHz time.</summary>
    internal static long? PrivTimestamp(ReadOnlySpan<byte> tag)
    {
        if (tag.Length < Id3Tag.HeaderSize || tag[3] is not (3 or 4))
        {
            return null;
        }

        int version = tag[3];
        int flags = tag[5];
        if ((flags & 0x80) != 0)
        {
            // Unsynchronised tags are rare and never written by HLS segmenters.
            return null;
        }

        ReadOnlySpan<byte> body = tag[Id3Tag.HeaderSize..];
        if ((flags & 0x40) != 0 && body.Length >= 4)
        {
            int extended = version == 4 ? SyncSafe(body) : BinaryPrimitives.ReadInt32BigEndian(body) + 4;
            if (extended < 0 || extended > body.Length)
            {
                return null;
            }

            body = body[extended..];
        }

        while (body.Length >= 10 && body[0] != 0)
        {
            int size = version == 4 ? SyncSafe(body[4..]) : BinaryPrimitives.ReadInt32BigEndian(body[4..]);
            if (size < 0 || size > body.Length - 10)
            {
                return null;
            }

            ReadOnlySpan<byte> frame = body.Slice(10, size);
            if (body[..4].SequenceEqual("PRIV"u8))
            {
                int zero = frame.IndexOf((byte)0);
                if (zero >= 0 && frame[..zero].SequenceEqual(Encoding.ASCII.GetBytes(TimestampOwner)) && frame.Length - zero - 1 >= 8)
                {
                    return BinaryPrimitives.ReadInt64BigEndian(frame[(zero + 1)..]) & ((1L << 33) - 1);
                }
            }

            body = body[(10 + size)..];
        }

        return null;
    }

    private static int SyncSafe(ReadOnlySpan<byte> b) =>
        ((b[0] & 0x7F) << 21) | ((b[1] & 0x7F) << 14) | ((b[2] & 0x7F) << 7) | (b[3] & 0x7F);

    /// <summary>The earliest first presentation time among the tracks, or <see langword="null"/> when there are no packets.</summary>
    private static MediaTime? FirstTimes(List<EncodedPacket> packets)
    {
        HashSet<int> seen = [];
        MediaTime? min = null;
        foreach (EncodedPacket p in packets)
        {
            if (seen.Add(p.TrackNumber) && (min is null || p.Timestamp < min.Value))
            {
                min = p.Timestamp;
            }
        }

        return min;
    }

    private static List<EncodedPacket> Drain(IDemuxer demuxer)
    {
        List<EncodedPacket> packets = [];
        try
        {
            while (demuxer.ReadPacket() is { } packet)
            {
                packets.Add(packet);
            }
        }
        catch
        {
            foreach (EncodedPacket p in packets)
            {
                p.Dispose();
            }

            throw;
        }

        return packets;
    }

    private static MemoryStream AsStream(ReadOnlyMemory<byte> data) =>
        System.Runtime.InteropServices.MemoryMarshal.TryGetArray(data, out ArraySegment<byte> segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(data.ToArray(), writable: false);
}
