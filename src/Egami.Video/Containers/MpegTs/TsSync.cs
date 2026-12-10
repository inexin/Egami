namespace Egami.Video.Containers.MpegTs;

/// <summary>
/// Finds transport stream packets in bytes: the sync byte 0x47 that starts each 188-byte packet (H.222.0 2.4.3.2), repeated at
/// the packet spacing. M2TS packets (BDAV, 192 bytes) put a 4-byte arrival time stamp first; DVB and ATSC transmissions may keep
/// 16 bytes of Reed-Solomon parity after each packet (204 bytes).
/// </summary>
internal static class TsSync
{
    /// <summary>The sync byte.</summary>
    public const byte SyncByte = 0x47;

    /// <summary>The bytes of a transport stream packet, without an arrival stamp or parity.</summary>
    public const int PacketBytes = 188;

    /// <summary>The packet spacings tried, commonest first.</summary>
    private static ReadOnlySpan<int> Spacings => [188, 192, 204];

    /// <summary>The most sync bytes checked before a spacing is trusted.</summary>
    private const int MaxChecked = 8;

    /// <summary>
    /// Finds the first offset within one packet's length where sync bytes repeat at one of the spacings: at least
    /// <paramref name="minimum"/> of them, and every one up to <see cref="MaxChecked"/> that <paramref name="data"/> holds.
    /// </summary>
    /// <param name="data">The bytes.</param>
    /// <param name="minimum">How many sync bytes must be found.</param>
    /// <param name="offset">The offset of the first sync byte.</param>
    /// <param name="spacing">The packet spacing.</param>
    /// <returns>Whether packets were found.</returns>
    public static bool Find(ReadOnlySpan<byte> data, int minimum, out int offset, out int spacing)
    {
        int last = Math.Min(data.Length, 204);
        for (int at = 0; at < last; at++)
        {
            if (data[at] != SyncByte)
            {
                continue;
            }

            foreach (int size in Spacings)
            {
                if (Repeats(data, at, size, minimum))
                {
                    offset = at;
                    spacing = size;
                    return true;
                }
            }
        }

        offset = spacing = 0;
        return false;
    }

    /// <summary>Tells whether sync bytes stand at <paramref name="at"/> and every <paramref name="size"/> bytes on, at least <paramref name="minimum"/> times.</summary>
    public static bool Repeats(ReadOnlySpan<byte> data, int at, int size, int minimum)
    {
        int found = 0;
        for (int p = at; p < data.Length && found < MaxChecked; p += size)
        {
            if (data[p] != SyncByte)
            {
                return false;
            }

            found++;
        }

        return found >= minimum;
    }
}
