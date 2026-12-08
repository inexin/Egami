using System.Buffers.Binary;

using Egami.Video.Containers.MpegTs;

namespace Egami.Video.Codecs;

/// <summary>
/// Turns H.264 and HEVC packets in the Annex B byte stream format (start codes, as transport streams and raw .h264 and .h265
/// files carry them) into the samples MP4, QuickTime and Matroska store: each NAL unit after a 4-byte length, access unit
/// delimiters left out, and the parameter sets moved into an AVCDecoderConfigurationRecord or HEVCDecoderConfigurationRecord
/// (ISO/IEC 14496-15 5.3.2.1 and 8.3.2.1). The record holds the parameter sets of the first packet that has any; later copies
/// of the same sets are dropped. A set that differs from them (a new resolution, a new picture parameter set) stays in band
/// from then on, with the sets after it, and <see cref="InBand"/> tells MP4 to use the avc3 or hev1 sample entry. One
/// converter serves one track; <see cref="Convert"/>'s result is valid until its next call.
/// </summary>
internal sealed class AnnexBSamples
{
    private readonly bool _hevc;
    private readonly List<byte[]> _sets = [];
    private byte[] _buffer = [];
    private bool _found;

    /// <summary>Starts a converter for an H.264 or HEVC track.</summary>
    public AnnexBSamples(bool hevc) => _hevc = hevc;

    /// <summary>Gets whether a parameter set changed after the first, so sets stay in the samples too (avc3 or hev1 in MP4).</summary>
    public bool InBand { get; private set; }

    /// <summary>Gets whether a packet with a sequence parameter set was seen, so <see cref="Record"/> can be built.</summary>
    public bool HasRecord => _found;

    /// <summary>
    /// Tells whether a track's packets need converting: an H.264 or HEVC track without a configuration record in its codec
    /// private data (an empty one, or Annex B parameter sets, which start with a zero byte where a record has version 1).
    /// </summary>
    public static bool Applies(TrackInfo track) =>
        track.CodecId is CodecIds.Avc or CodecIds.Hevc && track.CodecPrivate.Span is not [1, _, _, _, _, _, _, ..];

    /// <summary>Starts a converter for a track when <see cref="Applies"/>, else returns <see langword="null"/>.</summary>
    public static AnnexBSamples? For(TrackInfo track) => Applies(track) ? new AnnexBSamples(track.CodecId == CodecIds.Hevc) : null;

    /// <summary>
    /// Collects the parameter sets of a packet into the record, if no earlier packet had any; returns whether the record
    /// is known now. Writers whose header comes before the samples call this on the first packets until it returns
    /// <see langword="true"/>.
    /// </summary>
    public bool Look(ReadOnlySpan<byte> data)
    {
        if (_found)
        {
            return true;
        }

        int at = NextUnit(data, 0, out int end, out int next);
        while (at >= 0)
        {
            ReadOnlySpan<byte> unit = data[at..end];
            int type = Type(unit);

            // A record holds sets of up to 65,535 bytes, and at most 31 H.264 sequence parameter sets; others stay in band.
            if (IsParameterSet(unit) && unit.Length <= ushort.MaxValue && !Contains(unit) && _sets.Count(s => Type(s) == type) < 31)
            {
                _sets.Add(unit.ToArray());
            }

            at = NextUnit(data, next, out end, out next);
        }

        _found = _sets.Exists(s => Type(s) == (_hevc ? 33 : 7));
        if (!_found)
        {
            _sets.Clear();
        }

        return _found;
    }

    /// <summary>Converts a packet's data into a length-prefixed sample, valid until the next call.</summary>
    public ReadOnlySpan<byte> Convert(ReadOnlySpan<byte> data)
    {
        Look(data);

        // A 3-byte start code becomes a 4-byte length, and a NAL unit takes at least one byte after its start code.
        int bound = data.Length + (data.Length / 4) + 4;
        if (_buffer.Length < bound)
        {
            _buffer = new byte[Math.Max(bound, _buffer.Length * 2)];
        }

        int length = 0;
        int at = NextUnit(data, 0, out int end, out int next);
        if (at < 0)
        {
            return data; // no start code: not Annex B, so left as it is
        }

        while (at >= 0)
        {
            ReadOnlySpan<byte> unit = data[at..end];
            int type = Type(unit);
            bool keep = type != (_hevc ? 35 : 9); // access unit delimiters go
            if (keep && IsParameterSet(unit) && _found && !InBand)
            {
                // The record's sets go; any other set means the stream changed, and sets stay in the samples from here on.
                keep = !Contains(unit);
                InBand = keep;
            }

            if (keep && !unit.IsEmpty)
            {
                BinaryPrimitives.WriteInt32BigEndian(_buffer.AsSpan(length), unit.Length);
                unit.CopyTo(_buffer.AsSpan(length + 4));
                length += 4 + unit.Length;
            }

            at = NextUnit(data, next, out end, out next);
        }

        return _buffer.AsSpan(0, length);
    }

    /// <summary>
    /// Builds the configuration record from the collected parameter sets, with 4-byte lengths. Call it when
    /// <see cref="HasRecord"/> is <see langword="true"/>; <paramref name="complete"/> sets HEVC's array_completeness, which
    /// says no set of an array's type is in the samples (true for hvc1, false for hev1).
    /// </summary>
    public byte[] Record(bool complete)
    {
        if (!_found)
        {
            throw new InvalidOperationException("No sequence parameter set was seen.");
        }

        byte[] sps = _sets.Find(s => Type(s) == (_hevc ? 33 : 7))!;
        TsVideoHeaders.Sequence? sequence = TsVideoHeaders.ReadSequence(sps, _hevc);
        return _hevc ? HevcRecord(sps, sequence, complete) : AvcRecord(sps, sequence);
    }

    private byte[] AvcRecord(byte[] sps, TsVideoHeaders.Sequence? sequence)
    {
        using MemoryStream m = new();
        int profile = sps.Length > 1 ? sps[1] : 0;
        m.Write([1, (byte)profile, sps.Length > 2 ? sps[2] : (byte)0, sps.Length > 3 ? sps[3] : (byte)0, 0xFF]);
        WriteSets(m, 7, 0xE0);
        WriteSets(m, 8, 0);

        // The High profiles add the chroma format and the bit depths (5.3.3.1.2).
        if (profile is 100 or 110 or 122 or 144)
        {
            int chroma = sequence?.ChromaFormatIdc ?? 1, luma = sequence?.LumaBits ?? 8, chromaBits = sequence?.ChromaBits ?? 8;
            m.WriteByte((byte)(0xFC | (chroma & 3)));
            m.WriteByte((byte)(0xF8 | ((luma - 8) & 7)));
            m.WriteByte((byte)(0xF8 | ((chromaBits - 8) & 7)));
            m.WriteByte(0); // numOfSequenceParameterSetExt: extensions stay in the samples
        }

        return m.ToArray();
    }

    private byte[] HevcRecord(byte[] sps, TsVideoHeaders.Sequence? sequence, bool complete)
    {
        // The SPS's payload after its 2-byte header starts with the VPS id, sps_max_sub_layers_minus1 and the nesting flag,
        // then profile_tier_level's 12 general bytes (7.3.2.2.1, 7.3.3), byte-aligned once the emulation prevention is out.
        Span<byte> head = stackalloc byte[13];
        head.Clear();
        TsVideoHeaders.UnescapePrefix(sps.AsSpan(Math.Min(2, sps.Length)), head);
        int subLayers = ((head[0] >> 1) & 7) + 1;
        bool nested = (head[0] & 1) != 0;

        using MemoryStream m = new();
        m.WriteByte(1);
        m.Write(head[1..13]); // profile space, tier, profile, compatibility flags, constraint flags, level
        m.Write([0xF0, 0x00]); // min_spatial_segmentation_idc 0: not given
        m.WriteByte(0xFC); // parallelismType 0: unknown
        m.WriteByte((byte)(0xFC | ((sequence?.ChromaFormatIdc ?? 1) & 3)));
        m.WriteByte((byte)(0xF8 | (((sequence?.LumaBits ?? 8) - 8) & 7)));
        m.WriteByte((byte)(0xF8 | (((sequence?.ChromaBits ?? 8) - 8) & 7)));
        m.Write([0, 0]); // avgFrameRate: not given
        m.WriteByte((byte)((subLayers << 3) | (nested ? 4 : 0) | 3)); // constantFrameRate 0, lengthSizeMinusOne 3

        ReadOnlySpan<int> types = [32, 33, 34];
        int arrays = 0;
        foreach (int type in types)
        {
            arrays += _sets.Exists(s => Type(s) == type) ? 1 : 0;
        }

        m.WriteByte((byte)arrays);
        foreach (int type in types)
        {
            int count = _sets.Count(s => Type(s) == type);
            if (count > 0)
            {
                m.WriteByte((byte)((complete ? 0x80 : 0) | type));
                m.Write([(byte)(count >> 8), (byte)count]);
                WriteUnits(m, type);
            }
        }

        return m.ToArray();
    }

    /// <summary>Writes the count of the sets of a type (with <paramref name="flags"/>' bits set), then each after its 16-bit length.</summary>
    private void WriteSets(MemoryStream m, int type, int flags)
    {
        m.WriteByte((byte)(flags | _sets.Count(s => Type(s) == type)));
        WriteUnits(m, type);
    }

    private void WriteUnits(MemoryStream m, int type)
    {
        foreach (byte[] set in _sets)
        {
            if (Type(set) == type)
            {
                m.Write([(byte)(set.Length >> 8), (byte)set.Length]);
                m.Write(set);
            }
        }
    }

    private bool Contains(ReadOnlySpan<byte> unit)
    {
        foreach (byte[] set in _sets)
        {
            if (unit.SequenceEqual(set))
            {
                return true;
            }
        }

        return false;
    }

    // H.264: SPS 7 and PPS 8 (SPS extensions and subset SPSs stay in the samples). HEVC: VPS 32, SPS 33 and PPS 34.
    private bool IsParameterSet(ReadOnlySpan<byte> unit) => _hevc ? Type(unit) is 32 or 33 or 34 : Type(unit) is 7 or 8;

    private int Type(ReadOnlySpan<byte> unit) => unit.IsEmpty ? -1 : TsVideoHeaders.NalType(unit[0], _hevc);

    /// <summary>
    /// Finds the NAL unit that starts after the first start code at or after <paramref name="from"/>: returns its first byte, or
    /// -1; <paramref name="end"/> is where it ends without trailing zero bytes, and <paramref name="next"/> where to look on.
    /// </summary>
    private static int NextUnit(ReadOnlySpan<byte> data, int from, out int end, out int next)
    {
        ReadOnlySpan<byte> startCode = [0, 0, 1];
        int found = from < data.Length ? data[from..].IndexOf(startCode) : -1;
        if (found < 0)
        {
            end = next = data.Length;
            return -1;
        }

        int start = from + found + 3;
        int following = start < data.Length ? data[start..].IndexOf(startCode) : -1;
        next = following < 0 ? data.Length : start + following;
        end = next;
        while (end > start && data[end - 1] == 0)
        {
            end--; // the zero byte of a 4-byte start code, and trailing_zero_8bits (B.2)
        }

        return start;
    }
}
