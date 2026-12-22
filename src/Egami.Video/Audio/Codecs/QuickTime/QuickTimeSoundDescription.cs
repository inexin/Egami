using System.Buffers.Binary;

namespace Egami.Video.Audio.Codecs.QuickTime;

/// <summary>The QuickTime sound compressions Egami.Video decodes, all of a fixed ratio.</summary>
internal enum QuickTimeCompression
{
    /// <summary>IMA 4:1 ('ima4'): 34 bytes hold 64 samples of a channel.</summary>
    Ima4,

    /// <summary>MACE 3:1 ('MAC3'): 2 bytes hold 6 samples of a channel.</summary>
    Mace3,

    /// <summary>MACE 6:1 ('MAC6'): 1 byte holds 6 samples of a channel.</summary>
    Mace6,
}

/// <summary>
/// A QuickTime sound sample description of one of those compressions, version 0 or 1 (QuickTime File Format Specification,
/// "Sound Sample Description"): the whole stsd entry, as a track keeps it in CodecPrivate. The sizes of a packet follow from
/// the compression; the fields version 1 adds for them say the same or nothing, so they are not read.
/// </summary>
/// <param name="Compression">The compression.</param>
/// <param name="SamplesPerPacket">The samples of a channel a packet holds.</param>
/// <param name="BytesPerPacket">The bytes of a packet for one channel; a packet of every channel is this times the channels.</param>
internal readonly record struct QuickTimeSoundDescription(QuickTimeCompression Compression, int SamplesPerPacket, int BytesPerPacket)
{
    /// <summary>The most samples of a channel a demuxed packet holds: packets are grouped up to this many.</summary>
    public const int SamplesPerDemuxedPacket = 1024;

    // Size, format, six reserved bytes, the data reference index, then the version 0 sound fields.
    private const int Length = 36;

    /// <summary>Reads a sample description, or returns <see langword="false"/> when it is not one of these.</summary>
    public static bool TryRead(ReadOnlySpan<byte> entry, out QuickTimeSoundDescription description)
    {
        description = default;
        if (entry.Length < Length || BinaryPrimitives.ReadUInt16BigEndian(entry[16..]) > 1)
        {
            return false;
        }

        ReadOnlySpan<byte> type = entry.Slice(4, 4);
        if (type.SequenceEqual("ima4"u8))
        {
            description = new(QuickTimeCompression.Ima4, 64, 34);
        }
        else if (type.SequenceEqual("MAC3"u8))
        {
            description = new(QuickTimeCompression.Mace3, 6, 2);
        }
        else if (type.SequenceEqual("MAC6"u8))
        {
            description = new(QuickTimeCompression.Mace6, 6, 1);
        }
        else
        {
            return false;
        }

        return true;
    }

    /// <summary>Reads an audio track's description, when the track is QuickTime audio in one of these compressions.</summary>
    public static bool TryRead(TrackInfo track, out QuickTimeSoundDescription description)
    {
        description = default;
        return track.Kind == TrackKind.Audio && track.CodecId == CodecIds.QuickTimeAudio && TryRead(track.CodecPrivate.Span, out description);
    }
}
