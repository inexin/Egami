using System;
using System.Collections.Generic;
using System.Text;

using Egami.Formats.Extended.MacGraphics;

namespace Egami.Formats.Extended.QuickDraw;

// A Macintosh resource fork (Inside Macintosh: More Macintosh Toolbox, "Resource File Format"): a header with the
// data and map offsets and lengths, resource data as length-prefixed blocks, and a map with the type list, each
// type's reference list (id, name offset, attributes, 24-bit data offset) and the name list (Pascal strings).
internal static class ResourceFork
{
    // A well-formed fork's resources never share data, so their copies together are no longer than the fork; this many
    // times over leaves room for one that is not.
    private const int MaxCopies = 4;

    public static IEnumerable<(string type, int id, string? name, byte[] data)> Read(byte[] fork, Func<string, bool> wanted)
    {
        if (fork.Length < 16)
        {
            throw new ArgumentException("Not a resource fork.", nameof(fork));
        }

        var s = fork.AsMemory();
        var reader = new BigEndianReader(s);
        int dataOffset = (int)reader.ReadUInt32();
        int mapOffset = (int)reader.ReadUInt32();
        if (dataOffset < 16 || mapOffset < 16 || mapOffset + 30 > fork.Length || dataOffset > fork.Length)
        {
            throw new ArgumentException("Not a resource fork.", nameof(fork));
        }

        var map = new BigEndianReader(s.Slice(mapOffset));
        int typeList = mapOffset + map.ReadUInt16At(24);
        int nameList = mapOffset + map.ReadUInt16At(26);
        if (typeList + 2 > fork.Length)
        {
            throw new ArgumentException("Not a resource fork.", nameof(fork));
        }

        int types = reader.ReadUInt16At(typeList) + 1;
        var result = new List<(string, int, string?, byte[])>();
        long references = 0, copied = 0;
        for (int t = 0; t < types && typeList + 2 + 8 * (t + 1) <= fork.Length; t++)
        {
            int entry = typeList + 2 + 8 * t;
            string type = Encoding.Latin1.GetString(fork, entry, 4);
            if (!wanted(type))
            {
                continue;
            }

            int count = reader.ReadUInt16At(entry + 4) + 1;
            int refs = typeList + reader.ReadUInt16At(entry + 6);
            for (int r = 0; r < count && refs + 12 * (r + 1) <= fork.Length; r++)
            {
                // Each reference takes 12 bytes of the fork: more than that many are lists laid over one another.
                if (++references > fork.Length / 12)
                {
                    throw new ArgumentException("Not a resource fork: its reference lists overlap.", nameof(fork));
                }

                int re = refs + 12 * r;
                int id = reader.ReadInt16At(re);
                int nameOffset = reader.ReadUInt16At(re + 2);
                int dataAt = dataOffset + ((s.Span[re + 5] << 16) | (s.Span[re + 6] << 8) | s.Span[re + 7]);
                if (dataAt + 4 > fork.Length)
                {
                    continue;
                }

                int length = (int)reader.ReadUInt32At(dataAt);
                if (length < 0 || dataAt + 4 + length > fork.Length)
                {
                    continue;
                }

                copied += length;
                if (copied > (long)MaxCopies * fork.Length)
                {
                    throw new ArgumentException("Not a resource fork: its resources overlap.", nameof(fork));
                }

                string? name = null;
                if (nameOffset != 0xFFFF && nameList + nameOffset < fork.Length)
                {
                    int at = nameList + nameOffset;
                    int n = Math.Min(fork[at], fork.Length - at - 1);
                    // Mac OS Roman, as the fork's system wrote it and as a picture's font names are read.
                    name = MacRoman.Decode(fork.AsSpan(at + 1, n));
                }
                result.Add((type, id, name, s.Slice(dataAt + 4, length).ToArray()));
            }
        }
        return result;
    }
}
