using Egami.Fonts.Parsing;

namespace Egami.Fonts.Mac;

/// <summary>
/// One resource of a Macintosh resource fork: its type and ID, and where its data is. <paramref name="Offset"/> is the offset of the
/// data's own length word; the data follows it.
/// </summary>
internal readonly record struct ResourceReference(uint Type, short Id, long Offset);

/// <summary>Where a resource fork keeps its data and its map.</summary>
internal readonly record struct ResourceLayout(long DataOffset, long DataLength, long MapOffset, long MapLength);

/// <summary>
/// A read-only reader of a Macintosh resource fork (<i>Inside Macintosh: More Macintosh Toolbox</i>, "Resource File Format"): a
/// header with the data and map offsets and lengths, resource data as length-prefixed blocks, and a map with the type list and each
/// type's reference list (ID, name offset, attributes, 24-bit data offset). A .dfont file is a resource fork stored as a data
/// fork. Ported from the resource reader of ClassicMac, the author's own MIT-licensed project, which keeps its own for QuickDraw.
/// </summary>
internal static class ResourceFork
{
    public const int HeaderSize = 16;

    /// <summary>The resource type of an sfnt font, 'sfnt'.</summary>
    public const uint Sfnt = 0x73666E74;

    private const int MapHeaderSize = 28;

    // The most fonts a fork lists; a damaged map could name tens of thousands of references.
    private const int MaxFonts = 4096;

    /// <summary>
    /// Reads the 16-byte header and checks that the data and the map lie inside a file of <paramref name="fileLength"/> bytes, apart,
    /// and that the map is big enough to hold a type list.
    /// </summary>
    public static bool TryReadLayout(ReadOnlySpan<byte> header, long fileLength, out ResourceLayout layout)
    {
        layout = default;
        if (header.Length < HeaderSize)
        {
            return false;
        }

        long dataOffset = BigEndian.UInt32(header, 0), mapOffset = BigEndian.UInt32(header, 4);
        long dataLength = BigEndian.UInt32(header, 8), mapLength = BigEndian.UInt32(header, 12);
        if (dataOffset < HeaderSize || mapOffset < HeaderSize || mapLength < MapHeaderSize + 2
            || dataOffset + dataLength > fileLength || mapOffset + mapLength > fileLength
            || (dataOffset < mapOffset + mapLength && mapOffset < dataOffset + dataLength))
        {
            return false;
        }

        layout = new ResourceLayout(dataOffset, dataLength, mapOffset, mapLength);
        return true;
    }

    /// <summary>
    /// Lists the resources of one type in a fork's map, in the order the map has them. References that point outside the data are
    /// skipped; the map is read as far as it is consistent.
    /// </summary>
    /// <param name="map">The map's bytes, from the start of the map to its end.</param>
    /// <param name="layout">The layout the header gave.</param>
    /// <param name="type">The resource type to list.</param>
    /// <returns>The references, by offset of their length words in the file.</returns>
    public static List<ResourceReference> ReadReferences(ReadOnlySpan<byte> map, ResourceLayout layout, uint type)
    {
        var result = new List<ResourceReference>();
        if (map.Length < MapHeaderSize + 2)
        {
            return result;
        }

        int typeList = BigEndian.UInt16(map, 24);
        if (typeList < MapHeaderSize - 2 || typeList + 2 > map.Length)
        {
            return result;
        }

        int types = BigEndian.UInt16(map, typeList) + 1;

        // Type entries may list the same references again, so what is looked at is bounded, not only what is found.
        int left = (map.Length / 12) + MaxFonts;
        for (int t = 0; t < types; t++)
        {
            int entry = typeList + 2 + (8 * t);
            if (entry + 8 > map.Length)
            {
                break;
            }

            if (BigEndian.UInt32(map, entry) != type)
            {
                continue;
            }

            int count = BigEndian.UInt16(map, entry + 4) + 1;
            int references = typeList + BigEndian.UInt16(map, entry + 6);
            for (int r = 0; r < count && result.Count < MaxFonts && left > 0; r++, left--)
            {
                int at = references + (12 * r);
                if (at + 12 > map.Length)
                {
                    break;
                }

                long data = layout.DataOffset + ((map[at + 5] << 16) | (map[at + 6] << 8) | map[at + 7]);
                if (data + 4 <= layout.DataOffset + layout.DataLength)
                {
                    result.Add(new ResourceReference(type, (short)BigEndian.UInt16(map, at), data));
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Finds the bytes of every 'sfnt' resource of a fork held in memory whose data starts like a TrueType or OpenType font, in the
    /// map's order.
    /// </summary>
    /// <param name="fork">The fork, or a .dfont file.</param>
    /// <returns>The offset and length of each font's data in <paramref name="fork"/>; empty when the data is no resource fork.</returns>
    public static List<(int Offset, int Length)> FindFonts(ReadOnlySpan<byte> fork)
    {
        var fonts = new List<(int, int)>();
        if (!TryReadLayout(fork, fork.Length, out ResourceLayout layout))
        {
            return fonts;
        }

        ReadOnlySpan<byte> map = fork.Slice((int)layout.MapOffset, (int)layout.MapLength);
        foreach (ResourceReference reference in ReadReferences(map, layout, Sfnt))
        {
            long length = BigEndian.UInt32(fork, (int)reference.Offset);
            long start = reference.Offset + 4;
            if (length < 12 || start + length > layout.DataOffset + layout.DataLength)
            {
                continue;
            }

            if (IsSfntVersion(BigEndian.UInt32(fork, (int)start)))
            {
                fonts.Add(((int)start, (int)length));
            }
        }

        return fonts;
    }

    /// <summary>Whether a version word starts a TrueType or OpenType font.</summary>
    public static bool IsSfntVersion(uint version) => version is SfntDirectory.TrueTypeVersion or SfntDirectory.AppleTrueVersion or SfntDirectory.OpenTypeVersion;
}
