using System.Buffers.Binary;
using System.Text;

namespace Egami.Tests.Formats.Tiff;

/// <summary>One tag of a test TIFF: codes (SHORT), numbers (DOUBLE) or text (ASCII, NUL added).</summary>
internal sealed record GeoTag(int Id, object Values)
{
    public static GeoTag Shorts(int id, params ushort[] values) => new(id, values);

    public static GeoTag Doubles(int id, params double[] values) => new(id, values);

    public static GeoTag Ascii(int id, string text) => new(id, text);
}

/// <summary>One page of a test TIFF: an 8-bit gray strip of a given size and kind, with extra tags.</summary>
internal sealed record GeoPage(int Width, int Height, IReadOnlyList<GeoTag> Tags, uint SubfileType = 0);

/// <summary>
/// Builds small GeoTIFFs in code, classic or BigTIFF, either byte order, as the TIFF 6.0 and BigTIFF layouts say, so tests need no
/// third-party files; and reads a file's tags back for round-trip checks.
/// </summary>
internal static class GeoTiffFiles
{
    /// <summary>Returns the GeoKey directory of a header and keys (id, location, count, value or index).</summary>
    public static ushort[] Directory(int keyRevision, int minorRevision, params (int Id, int Location, int Count, int Value)[] keys)
    {
        List<ushort> d = [1, (ushort)keyRevision, (ushort)minorRevision, (ushort)keys.Length];
        foreach ((int id, int location, int count, int value) in keys)
        {
            d.AddRange([(ushort)id, (ushort)location, (ushort)count, (ushort)value]);
        }

        return [.. d];
    }

    public static byte[] Build(IReadOnlyList<GeoTag> tags, bool bigEndian = false, bool big = false, int width = 4, int height = 4) =>
        BuildPages([new GeoPage(width, height, tags)], bigEndian, big);

    public static byte[] BuildPages(IReadOnlyList<GeoPage> pages, bool bigEndian = false, bool big = false)
    {
        MemoryStream file = new();
        byte[] header = new byte[big ? 16 : 8];
        header[0] = header[1] = (byte)(bigEndian ? 'M' : 'I');
        Put16(header.AsSpan(2), (ushort)(big ? 43 : 42), bigEndian);
        if (big)
        {
            Put16(header.AsSpan(4), 8, bigEndian);
        }

        file.Write(header);
        long linkAt = big ? 8 : 4;
        foreach (GeoPage page in pages)
        {
            long pixels = file.Position;
            for (int i = 0; i < page.Width * page.Height; i++)
            {
                file.WriteByte((byte)(i * 7));
            }

            Align(file);
            List<(int Tag, int Type, long Count, byte[] Value)> entries =
            [
                (254, 4, 1, Long(page.SubfileType, bigEndian)),
                (256, 4, 1, Long((uint)page.Width, bigEndian)),
                (257, 4, 1, Long((uint)page.Height, bigEndian)),
                (258, 3, 1, Short(8, bigEndian)),
                (259, 3, 1, Short(1, bigEndian)),
                (262, 3, 1, Short(1, bigEndian)),
                (273, 4, 1, Long((uint)pixels, bigEndian)),
                (277, 3, 1, Short(1, bigEndian)),
                (278, 4, 1, Long((uint)page.Height, bigEndian)),
                (279, 4, 1, Long((uint)(page.Width * page.Height), bigEndian)),
            ];
            foreach (GeoTag tag in page.Tags)
            {
                entries.Add(tag.Values switch
                {
                    ushort[] s => (tag.Id, 3, s.Length, Shorts(s, bigEndian)),
                    double[] d => (tag.Id, 12, d.Length, Doubles(d, bigEndian)),
                    string t => (tag.Id, 2, Encoding.Latin1.GetByteCount(t) + 1, [.. Encoding.Latin1.GetBytes(t), 0]),
                    _ => throw new ArgumentException("Unknown tag values."),
                });
            }

            entries.Sort((a, b) => a.Tag.CompareTo(b.Tag));
            int inline = big ? 8 : 4;
            int entrySize = big ? 20 : 12;
            long ifd = file.Position;
            long valuesAt = ifd + (big ? 8 : 2) + (entries.Count * entrySize) + (big ? 8 : 4);
            MemoryStream values = new();
            MemoryStream dir = new();
            byte[] buffer = new byte[20];
            if (big)
            {
                Put64(buffer, (ulong)entries.Count, bigEndian);
                dir.Write(buffer, 0, 8);
            }
            else
            {
                Put16(buffer, (ushort)entries.Count, bigEndian);
                dir.Write(buffer, 0, 2);
            }

            foreach ((int tag, int type, long count, byte[] value) in entries)
            {
                Array.Clear(buffer);
                Put16(buffer, (ushort)tag, bigEndian);
                Put16(buffer.AsSpan(2), (ushort)type, bigEndian);
                if (big)
                {
                    Put64(buffer.AsSpan(4), (ulong)count, bigEndian);
                }
                else
                {
                    Put32(buffer.AsSpan(4), (uint)count, bigEndian);
                }

                int at = big ? 12 : 8;
                if (value.Length <= inline)
                {
                    value.CopyTo(buffer, at);
                }
                else
                {
                    if (values.Length % 2 != 0)
                    {
                        values.WriteByte(0);
                    }

                    long offset = valuesAt + values.Length;
                    if (big)
                    {
                        Put64(buffer.AsSpan(at), (ulong)offset, bigEndian);
                    }
                    else
                    {
                        Put32(buffer.AsSpan(at), (uint)offset, bigEndian);
                    }

                    values.Write(value);
                }

                dir.Write(buffer, 0, entrySize);
            }

            long next = dir.Length;
            dir.Write(new byte[inline]);
            file.Write(dir.ToArray());
            file.Write(values.ToArray());
            Align(file);
            byte[] link = new byte[inline];
            if (big)
            {
                Put64(link, (ulong)ifd, bigEndian);
            }
            else
            {
                Put32(link, (uint)ifd, bigEndian);
            }

            long end = file.Position;
            file.Position = linkAt;
            file.Write(link);
            file.Position = end;
            linkAt = ifd + next;
        }

        return file.ToArray();
    }

    /// <summary>Returns a file's first-page tags: type, count and values as stored (in the file's byte order).</summary>
    public static Dictionary<int, (int Type, long Count, byte[] Value)> Tags(byte[] file, int page = 0)
    {
        bool be = file[0] == 'M';
        bool big = U16(file.AsSpan(2), be) == 43;
        long ifd = big ? (long)U64(file.AsSpan(8), be) : U32(file.AsSpan(4), be);
        for (int p = 0; p < page; p++)
        {
            long n = big ? (long)U64(file.AsSpan((int)ifd), be) : U16(file.AsSpan((int)ifd), be);
            long linkAt = ifd + (big ? 8 : 2) + (n * (big ? 20 : 12));
            ifd = big ? (long)U64(file.AsSpan((int)linkAt), be) : U32(file.AsSpan((int)linkAt), be);
        }

        Dictionary<int, (int, long, byte[])> tags = [];
        long count = big ? (long)U64(file.AsSpan((int)ifd), be) : U16(file.AsSpan((int)ifd), be);
        for (int i = 0; i < count; i++)
        {
            ReadOnlySpan<byte> e = file.AsSpan((int)(ifd + (big ? 8 : 2) + (i * (big ? 20 : 12))));
            int tag = U16(e, be);
            int type = U16(e[2..], be);
            long n = big ? (long)U64(e[4..], be) : U32(e[4..], be);
            int size = type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 => 4, _ => 8 };
            long bytes = n * size;
            int at = big ? 12 : 8;
            byte[] value = bytes <= (big ? 8 : 4)
                ? e.Slice(at, (int)bytes).ToArray()
                : file.AsSpan((int)(big ? (long)U64(e[at..], be) : U32(e[at..], be)), (int)bytes).ToArray();
            tags[tag] = (type, n, value);
        }

        return tags;
    }

    private static void Align(MemoryStream s)
    {
        while (s.Position % 8 != 0)
        {
            s.WriteByte(0);
        }
    }

    private static byte[] Short(ushort v, bool be) => Shorts([v], be);

    private static byte[] Shorts(ushort[] v, bool be)
    {
        byte[] b = new byte[v.Length * 2];
        for (int i = 0; i < v.Length; i++)
        {
            Put16(b.AsSpan(i * 2), v[i], be);
        }

        return b;
    }

    private static byte[] Long(uint v, bool be)
    {
        byte[] b = new byte[4];
        Put32(b, v, be);
        return b;
    }

    private static byte[] Doubles(double[] v, bool be)
    {
        byte[] b = new byte[v.Length * 8];
        for (int i = 0; i < v.Length; i++)
        {
            Put64(b.AsSpan(i * 8), (ulong)BitConverter.DoubleToInt64Bits(v[i]), be);
        }

        return b;
    }

    private static void Put16(Span<byte> b, ushort v, bool be)
    {
        if (be)
        {
            BinaryPrimitives.WriteUInt16BigEndian(b, v);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(b, v);
        }
    }

    private static void Put32(Span<byte> b, uint v, bool be)
    {
        if (be)
        {
            BinaryPrimitives.WriteUInt32BigEndian(b, v);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        }
    }

    private static void Put64(Span<byte> b, ulong v, bool be)
    {
        if (be)
        {
            BinaryPrimitives.WriteUInt64BigEndian(b, v);
        }
        else
        {
            BinaryPrimitives.WriteUInt64LittleEndian(b, v);
        }
    }

    private static ushort U16(ReadOnlySpan<byte> b, bool be) => be ? BinaryPrimitives.ReadUInt16BigEndian(b) : BinaryPrimitives.ReadUInt16LittleEndian(b);

    private static uint U32(ReadOnlySpan<byte> b, bool be) => be ? BinaryPrimitives.ReadUInt32BigEndian(b) : BinaryPrimitives.ReadUInt32LittleEndian(b);

    private static ulong U64(ReadOnlySpan<byte> b, bool be) => be ? BinaryPrimitives.ReadUInt64BigEndian(b) : BinaryPrimitives.ReadUInt64LittleEndian(b);
}
