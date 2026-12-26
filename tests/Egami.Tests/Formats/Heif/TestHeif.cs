using System.Buffers.Binary;
using System.Text;

using Egami.Formats.Avif;
using Egami.Formats.Heif;
using Egami.Pixels;

namespace Egami.Tests.Formats.Heif;

/// <summary>Builds small HEIF files whose item model and tracks a test sets field by field, which Egami's writer does not.</summary>
internal static class TestHeif
{
    /// <summary>An item: its data, its properties (indexes from 1, av1C marked essential) and, if set, its own extents.</summary>
    internal sealed record Item(int Id, string Type, byte[] Data, int[] Properties)
    {
        /// <summary>Gets the content type of a mime item.</summary>
        public string? ContentType { get; init; }

        /// <summary>Gets the content encoding of a mime item.</summary>
        public string? ContentEncoding { get; init; }

        /// <summary>Gets the extents, given where the item's data lies; null for one extent over the data.</summary>
        public Func<long, (long Offset, long Length)[]>? Extents { get; init; }
    }

    /// <summary>
    /// Writes ftyp, meta (hdlr, pitm, iinf, iref, iprp, grpl when there are altr groups, iloc with 8-byte fields) and mdat. av1C
    /// and properties of the made-up type zzzz are marked essential.
    /// </summary>
    internal static byte[] Build(IReadOnlyList<Item> items, IReadOnlyList<byte[]> properties, int primary,
        IReadOnlyList<(string Type, int From, int[] To)>? references = null, IReadOnlyList<int[]>? alternatives = null, string extraBrands = "")
    {
        byte[] ftyp = HeifWriter.Box("ftyp", Encoding.ASCII.GetBytes("avif\0\0\0\0avifmif1miaf" + extraBrands));
        List<byte> ipma = [0, 0, 0, 0, .. U32(items.Count)];
        List<byte> infe = [];
        foreach (Item item in items)
        {
            ipma.AddRange(U16(item.Id));
            ipma.Add((byte)item.Properties.Length);
            foreach (int p in item.Properties)
            {
                bool essential = Encoding.ASCII.GetString(properties[p - 1], 4, 4) is "av1C" or "zzzz";
                ipma.Add((byte)((essential ? 0x80 : 0) | p));
            }

            byte[] type = item.ContentType is string content ? [.. Encoding.ASCII.GetBytes(content), 0] : [];
            if (item.ContentEncoding is string encoding)
            {
                type = [.. type, .. Encoding.ASCII.GetBytes(encoding), 0];
            }

            infe.AddRange(HeifWriter.Box("infe", [2, 0, 0, 0, .. U16(item.Id), 0, 0, .. Encoding.ASCII.GetBytes(item.Type), 0, .. type]));
        }

        byte[] hdlr = HeifWriter.Box("hdlr", [0, 0, 0, 0, 0, 0, 0, 0, .. "pict"u8, .. new byte[13]]);
        byte[] pitm = HeifWriter.Box("pitm", [0, 0, 0, 0, .. U16(primary)]);
        byte[] iinf = HeifWriter.Box("iinf", [0, 0, 0, 0, .. U16(items.Count), .. infe]);
        byte[] iref = HeifWriter.Box("iref", [0, 0, 0, 0, .. (references ?? []).SelectMany(r =>
            HeifWriter.Box(r.Type, [.. U16(r.From), .. U16(r.To.Length), .. r.To.SelectMany(U16)]))]);
        byte[] iprp = HeifWriter.Box("iprp", HeifWriter.Box("ipco", [.. properties.SelectMany(p => p)]), HeifWriter.Box("ipma", [.. ipma]));

        byte[] Meta(long mdat)
        {
            List<byte> iloc = [0, 0, 0, 0, 0x88, 0, .. U16(items.Count)];
            foreach (Item item in items)
            {
                (long, long)[] extents = item.Extents?.Invoke(mdat) ?? [(mdat, item.Data.Length)];
                iloc.AddRange([.. U16(item.Id), 0, 0, .. U16(extents.Length)]);
                foreach ((long offset, long length) in extents)
                {
                    iloc.AddRange([.. HeifWriter.U64((ulong)offset), .. HeifWriter.U64((ulong)length)]);
                }

                mdat += item.Data.Length;
            }

            byte[] grpl = alternatives is null ? [] : HeifWriter.Box("grpl", [.. alternatives.SelectMany((g, n) =>
                HeifWriter.Box("altr", [0, 0, 0, 0, .. U32(1000 + n), .. U32(g.Length), .. g.SelectMany(U32)]))]);
            return HeifWriter.Box("meta", new byte[4], hdlr, pitm, iinf, iref, iprp, grpl, HeifWriter.Box("iloc", [.. iloc]));
        }

        long start = ftyp.Length + Meta(0).Length + 8;
        return [.. ftyp, .. Meta(start), .. HeifWriter.Box("mdat", [.. items.SelectMany(i => i.Data)])];
    }

    /// <summary>Gets the primary av01 item of a gray AVIF Egami saves: its data and its property boxes (ispe, pixi, av1C, colr).</summary>
    internal static (byte[] Data, byte[][] Properties) Coded(int width, int height)
    {
        using Raster<Gray8> gray = Raster.Create<Gray8>(width, height, new Gray8(90));
        using MemoryStream file = new();
        gray.Save(file, AvifFormat.Info, new AvifWriterOptions { Lossless = true });
        return Primary(file.ToArray());
    }

    /// <summary>Gets a file's primary item: its data and its property boxes.</summary>
    internal static (byte[] Data, byte[][] Properties) Primary(byte[] file)
    {
        HeifFile heif = HeifFile.Parse(file, "AVIF");
        HeifItem item = heif.PrimaryItem!;
        return (heif.ItemData(item).ToArray(),
            [.. heif.PropertiesOf(item).Select(p => heif.Bytes.Span[p.Property.Box.StartIndex..p.Property.Box.EndIndex].ToArray())]);
    }

    /// <summary>Gets an ispe box.</summary>
    internal static byte[] Size(int width, int height) => HeifWriter.SpatialExtents(width, height);

    /// <summary>Gets a grid item's data with 32-bit fields.</summary>
    internal static byte[] Grid(int rows, int columns, int width, int height) =>
        [0, 1, (byte)(rows - 1), (byte)(columns - 1), .. U32(width), .. U32(height)];

    /// <summary>Gets an image sequence file of the tracks given.</summary>
    internal static byte[] Sequence(string brand, params byte[][] tracks)
    {
        byte[] ftyp = HeifWriter.Box("ftyp", [.. Encoding.ASCII.GetBytes(brand), 0, 0, 0, 0, .. Encoding.ASCII.GetBytes(brand)]);
        return [.. ftyp, .. HeifWriter.Box("moov", [.. tracks.SelectMany(t => t)])];
    }

    /// <summary>Gets a picture track with one sample entry and the sample table boxes given.</summary>
    internal static byte[] Track(int id, string entry, byte[] configuration, params byte[][] table)
    {
        byte[] tkhd = new byte[92];
        BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(12), (uint)id);
        BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(84), 64u << 16);
        BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(88), 64u << 16);
        byte[] mdhd = new byte[24];
        mdhd[15] = 30;
        byte[] sample = HeifWriter.Box(entry, new byte[78], configuration);
        byte[] stsd = HeifWriter.Box("stsd", [0, 0, 0, 0, .. U32(1)], sample);
        byte[] stbl = HeifWriter.Box("stbl", [.. stsd, .. table.SelectMany(t => t)]);
        byte[] mdia = HeifWriter.Box("mdia", HeifWriter.Box("mdhd", mdhd), HeifWriter.Box("hdlr", [0, 0, 0, 0, 0, 0, 0, 0, .. "pict"u8, .. new byte[13]]),
            HeifWriter.Box("minf", stbl));
        return HeifWriter.Box("trak", HeifWriter.Box("tkhd", tkhd), mdia);
    }

    /// <summary>Gets an stsz box of one size for every sample.</summary>
    internal static byte[] Sizes(uint size, uint count) => HeifWriter.Box("stsz", [0, 0, 0, 0, .. U32((int)size), .. U32((int)count)]);

    /// <summary>Gets an stsc box putting every sample in one chunk.</summary>
    internal static byte[] OneChunk(uint samples) => HeifWriter.Box("stsc", [0, 0, 0, 0, .. U32(1), .. U32(1), .. U32((int)samples), .. U32(1)]);

    /// <summary>Gets a co64 box of one chunk.</summary>
    internal static byte[] Chunk(long offset) => HeifWriter.Box("co64", [0, 0, 0, 0, .. U32(1), .. HeifWriter.U64((ulong)offset)]);

    internal static byte[] U16(int value) => HeifWriter.U16(value);

    internal static byte[] U32(int value) => HeifWriter.U32((uint)value);
}
