using System.Buffers.Binary;

namespace Egami.Video.Subtitles.Dvd;

/// <summary>
/// A VobSub .sub file: an MPEG program stream whose private stream 1 packets carry the subpicture units, split across packets
/// when they are long. A packet's first payload byte says which of the disc's 32 subpicture streams it belongs to.
/// </summary>
internal static class VobSubStream
{
    private const int PackHeader = 0xBA;
    private const int PrivateStream1 = 0xBD;

    /// <summary>How far past a unit's first pack its last may be: a unit is at most 64 KiB, with video packs between.</summary>
    private const int MaxScan = 4 << 20;

    /// <summary>
    /// Reads the unit that starts at or after <paramref name="position"/>, from the subpicture stream
    /// <paramref name="stream"/> (-1 for whichever comes first). Returns <see langword="null"/> when there is none; a unit the
    /// file cuts off comes back short.
    /// </summary>
    public static byte[]? ReadUnit(Stream file, long position, int stream, byte[] buffer)
    {
        if (position < 0 || position >= file.Length)
        {
            return null;
        }

        file.Position = position;
        byte[]? unit = null;
        int filled = 0, wanted = 0;
        while (file.Position - position < MaxScan)
        {
            Span<byte> start = buffer.AsSpan(0, 4);
            if (file.ReadAtLeast(start, 4, throwOnEndOfStream: false) < 4 || start[0] != 0 || start[1] != 0 || start[2] != 1 || start[3] < 0xB9)
            {
                break;
            }

            int id = start[3];
            if (id == 0xB9)
            {
                continue; // The end of one program; another may follow.
            }

            if (id == PackHeader)
            {
                if (!SkipPackHeader(file, buffer))
                {
                    break;
                }

                continue;
            }

            if (file.ReadAtLeast(buffer.AsSpan(0, 2), 2, throwOnEndOfStream: false) < 2)
            {
                break;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(buffer);
            if (id != PrivateStream1)
            {
                file.Position += length;
                continue;
            }

            int read = file.ReadAtLeast(buffer.AsSpan(0, length), length, throwOnEndOfStream: false);
            ReadOnlySpan<byte> packet = buffer.AsSpan(0, read);

            // An MPEG-2 PES header: two bytes of flags, the length of the rest, then the substream's number.
            if (packet.Length < 4 || (packet[0] & 0xC0) != 0x80 || 3 + packet[2] >= packet.Length)
            {
                continue;
            }

            int substream = packet[3 + packet[2]];
            if (substream is < 0x20 or > 0x3F || (stream >= 0 && substream != 0x20 + stream))
            {
                continue;
            }

            stream = substream - 0x20;
            ReadOnlySpan<byte> data = packet[(4 + packet[2])..];
            if (unit is null)
            {
                wanted = DvdSubtitleUnit.DeclaredSize(data);
                if (wanted < 4)
                {
                    return null;
                }

                unit = new byte[wanted];
            }

            int take = Math.Min(data.Length, wanted - filled);
            data[..take].CopyTo(unit.AsSpan(filled));
            filled += take;
            if (filled == wanted)
            {
                return unit;
            }
        }

        return unit is null ? null : unit.AsSpan(0, filled).ToArray();
    }

    private static bool SkipPackHeader(Stream file, byte[] buffer)
    {
        if (file.ReadAtLeast(buffer.AsSpan(0, 8), 8, throwOnEndOfStream: false) < 8)
        {
            return false;
        }

        // MPEG-2 packs are two bytes longer than MPEG-1's and end with a count of stuffing bytes.
        if ((buffer[0] & 0xC0) != 0x40)
        {
            return true;
        }

        if (file.ReadAtLeast(buffer.AsSpan(0, 2), 2, throwOnEndOfStream: false) < 2)
        {
            return false;
        }

        file.Position += buffer[1] & 7;
        return true;
    }
}
