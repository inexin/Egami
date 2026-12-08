using Egami.Video.Audio.Codecs.Aac;
using Egami.Video.Audio.Codecs.Ac3;

namespace Egami.Video.Containers.MpegTs;

/// <summary>The codecs the transport stream reader turns into tracks.</summary>
internal enum TsCodec
{
    H264,
    Hevc,
    Aac,
    MpegAudio,
    Ac3,

    /// <summary>A private stream (type 0x06) without a descriptor that names it, recognized by its first bytes.</summary>
    Private,
}

/// <summary>
/// One elementary stream of the program: its PES packet being gathered, its elementary stream bytes waiting to become packets,
/// and what its first headers said.
/// </summary>
internal sealed class TsStream(int pid, TsCodec codec, string? language, int trackNumber, int clockIndex)
{
    private readonly List<(int Offset, long Time, long Position, TsClock.State Clock)> _anchors = [];

    public int Pid { get; } = pid;

    /// <summary>Gets the stream's index in the program clock.</summary>
    public int ClockIndex { get; } = clockIndex;

    public TsCodec Codec { get; set; } = codec;

    public string? Language { get; } = language;

    public bool IsVideo => Codec is TsCodec.H264 or TsCodec.Hevc;

    /// <summary>Gets or sets the track number: the stream's place among those read, renumbered once the unreadable ones are dropped.</summary>
    public int TrackNumber { get; set; } = trackNumber;

    public TrackInfo? Track { get; set; }

    /// <summary>Gets or sets the last continuity_counter, or -1.</summary>
    public int Continuity { get; set; } = -1;

    /// <summary>Gets or sets whether the stream waits for the start of a PES packet: at the start, and after a lost packet.</summary>
    public bool Waiting { get; set; } = true;

    // The PES header being read: 9 bytes, then PES_header_data_length more (2.4.3.6).
    public byte[] Header { get; } = new byte[9 + 255];

    public bool InHeader { get; set; }

    public int HeaderLength { get; set; }

    public int HeaderNeeded { get; set; }

    /// <summary>Gets or sets the payload bytes left in a PES packet of known length, or -1 for an unbounded one.</summary>
    public int PesRemaining { get; set; } = -1;

    /// <summary>Gets or sets the file position of the transport packet that started the PES packet being read.</summary>
    public long PesPosition { get; set; }

    /// <summary>The program clock as it was once the PES packet's timestamps were placed, kept for the seek stream only.</summary>
    public TsClock.State PesClock;

    /// <summary>Gets the elementary stream bytes gathered: a video access unit, or audio frames.</summary>
    public byte[] Data { get; private set; } = new byte[16 << 10];

    public int Length { get; set; }

    /// <summary>Gets or sets the first presentation time on the program's time line.</summary>
    public long? FirstTime { get; set; }

    // Video: the access unit being gathered.
    public bool HasUnit { get; set; }

    public long? UnitPts { get; set; }

    public long? UnitDts { get; set; }

    public long UnitPosition { get; set; }

    public TsClock.State UnitClock;

    public long? LastDts { get; set; }

    public TsVideoHeaders.Sequence? Sequence { get; set; }

    // Audio: the first header, and the time of the frames since the last timestamp.
    public AdtsHeader? Adts { get; set; }

    public byte[] MpegHeader { get; set; } = [];

    public Ac3Header? Ac3 { get; set; }

    public bool HasTime { get; set; }

    public long AnchorTime { get; set; }

    public long SamplesSinceAnchor { get; set; }

    /// <summary>Gets whether the stream has shown its first header and timestamp.</summary>
    public bool Ready => FirstTime is not null && Codec switch
    {
        TsCodec.H264 or TsCodec.Hevc => Sequence is not null,
        TsCodec.Aac => Adts is not null,
        TsCodec.MpegAudio => MpegHeader.Length > 0,
        TsCodec.Ac3 => Ac3 is not null,
        _ => false,
    };

    public void Append(ReadOnlySpan<byte> bytes)
    {
        if (Length + bytes.Length > Data.Length)
        {
            byte[] larger = new byte[Math.Max(Data.Length * 2, Length + bytes.Length)];
            Data.AsSpan(0, Length).CopyTo(larger);
            Data = larger;
        }

        bytes.CopyTo(Data.AsSpan(Length));
        Length += bytes.Length;
    }

    /// <summary>Removes the first <paramref name="count"/> bytes, which have become packets or were skipped.</summary>
    public void Consume(int count)
    {
        if (count <= 0)
        {
            return;
        }

        Data.AsSpan(count, Length - count).CopyTo(Data);
        Length -= count;
        for (int i = _anchors.Count - 1; i >= 0; i--)
        {
            (int offset, long time, long position, TsClock.State clock) = _anchors[i];
            if (offset < count)
            {
                // A timestamp for bytes that held no frame start: it goes to the next frame.
                offset = count;
            }

            _anchors[i] = (offset - count, time, position, clock);
        }
    }

    /// <summary>Notes a PES packet's presentation time for the first frame that starts in it, at the current end of the data.</summary>
    public void AddAnchor(long time, long position, TsClock.State clock) => _anchors.Add((Length, time, position, clock));

    /// <summary>Takes the latest timestamp for frames at or before <paramref name="offset"/>, dropping any earlier.</summary>
    public bool TakeAnchor(int offset, out long time, out long position, out TsClock.State clock)
    {
        int last = -1;
        for (int i = 0; i < _anchors.Count && _anchors[i].Offset <= offset; i++)
        {
            last = i;
        }

        if (last < 0)
        {
            (time, position, clock) = (0, 0, default);
            return false;
        }

        (_, time, position, clock) = _anchors[last];
        _anchors.RemoveRange(0, last + 1);
        return true;
    }

    /// <summary>Drops the PES packet and the unit being gathered, after a lost packet, and waits for the next PES packet.</summary>
    public void Drop()
    {
        Length = 0;
        HasUnit = false;
        InHeader = false;
        Waiting = true;
        PesRemaining = -1;
        _anchors.Clear();
        HasTime = false;
    }

    /// <summary>Forgets all state of the position, after a seek.</summary>
    public void Reset()
    {
        Drop();
        Continuity = -1;
        LastDts = null;
    }
}
