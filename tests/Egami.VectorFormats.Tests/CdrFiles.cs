using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Egami.VectorFormats.Tests;

/// <summary>
/// CorelDRAW files built in code for the tests, written from the layouts in docs/research/coreldraw: a RIFF tree of records and
/// lists, the X4 and X5 ZIP holding it, the X6 and later ZIP with records moved to a data stream, and compressed lists.
/// </summary>
internal sealed class CdrFiles(int version = 1300)
{
    /// <summary>Coordinate units in an inch.</summary>
    public const double Unit = 254000;

    public int Version { get; } = version;

    /// <summary>A record or list chunk: id, length, data, and a pad byte when the length is odd.</summary>
    public static byte[] Chunk(string id, byte[] data)
    {
        using MemoryStream stream = new();
        stream.Write(Encoding.Latin1.GetBytes(id));
        stream.Write(U32((uint)data.Length));
        stream.Write(data);
        if (data.Length % 2 == 1)
        {
            stream.WriteByte(0);
        }

        return stream.ToArray();
    }

    /// <summary>A <c>LIST</c> of a type holding chunks.</summary>
    public static byte[] List(string type, params byte[][] children) => Chunk("LIST", [.. Encoding.Latin1.GetBytes(type), .. children.SelectMany(c => c)]);

    public static byte[] U16(int value)
    {
        byte[] b = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, (ushort)value);
        return b;
    }

    public static byte[] U32(uint value)
    {
        byte[] b = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        return b;
    }

    public static byte[] S32(int value) => U32(unchecked((uint)value));

    public static byte[] F64(double value)
    {
        byte[] b = new byte[8];
        BinaryPrimitives.WriteDoubleLittleEndian(b, value);
        return b;
    }

    public static byte[] Zeros(int count) => new byte[count];

    /// <summary>A coordinate in inches.</summary>
    public static byte[] Coord(double inches) => S32((int)Math.Round(inches * Unit));

    /// <summary>A colour: model, palette, and the model's value.</summary>
    public static byte[] Color(int model, uint value, int palette = 0) => [.. U16(model), .. U16(palette), .. U32(0), .. U32(value)];

    public static byte[] Rgb(int r, int g, int b) => Color(5, (uint)(b | (g << 8) | (r << 16)));

    public static byte[] Cmyk(int c, int m, int y, int k) => Color(2, (uint)(c | (m << 8) | (y << 16) | (k << 24)));

    /// <summary>An argument list: total, count, offset table, and with an object type the type table too (stored reversed).</summary>
    public static byte[] Arguments(IReadOnlyList<(uint Type, byte[] Data)> args, uint? objectType)
    {
        int n = args.Count;
        int head = objectType is null ? 12 : 20;
        List<byte> data = [];
        List<int> offsets = [];
        foreach ((_, byte[] bytes) in args)
        {
            offsets.Add(head + data.Count);
            data.AddRange(bytes);
        }

        int offsetTable = head + data.Count;
        int typeTable = offsetTable + (4 * n);
        int total = typeTable + (objectType is null ? 0 : 4 * n);
        List<byte> result = [.. U32((uint)total), .. U32((uint)n), .. U32((uint)offsetTable)];
        if (objectType is uint type)
        {
            result.AddRange(U32((uint)typeTable));
            result.AddRange(U32(type));
        }

        result.AddRange(data);
        foreach (int offset in offsets)
        {
            result.AddRange(U32((uint)offset));
        }

        if (objectType is not null)
        {
            for (int i = n - 1; i >= 0; i--)
            {
                result.AddRange(U32(args[i].Type));
            }
        }

        return [.. result];
    }

    /// <summary>An object's <c>loda</c>: its kind, geometry, fill and outline ids, and other arguments.</summary>
    public static byte[] Loda(uint objectType, byte[] geometry, uint? fill = null, uint? outline = null, params (uint, byte[])[] extra)
    {
        List<(uint, byte[])> args = [(0x1E, geometry)];
        if (fill is uint f)
        {
            args.Add((0x14, U32(f)));
        }

        if (outline is uint o)
        {
            args.Add((0x0A, U32(o)));
        }

        args.AddRange(extra);
        return Chunk("loda", Arguments(args, objectType));
    }

    /// <summary>A transform list holding one matrix, the offsets in inches.</summary>
    public byte[] Trfd(double a = 1, double b = 0, double tx = 0, double c = 0, double d = 1, double ty = 0)
    {
        byte[] body = [.. Version >= 1300 ? Zeros(8) : [], .. U16(8), .. Zeros(6), .. F64(a), .. F64(b), .. F64(tx * Unit), .. F64(c), .. F64(d), .. F64(ty * Unit)];
        return List("trfl", Chunk("trfd", Arguments([(0, body)], null)));
    }

    /// <summary>A rectangle's geometry from its corner at the origin, with one corner radius.</summary>
    public byte[] Rect(double w, double h, double r = 0)
    {
        if (Version >= 1500)
        {
            byte[] corner = [.. Zeros(16), .. F64(r * Unit)];
            return [.. F64(w * Unit), .. F64(h * Unit), .. F64(1), .. F64(1), 1, .. Zeros(7), .. F64(r * Unit), 0, .. Zeros(15), .. F64(r * Unit), .. corner, .. corner];
        }

        return Version >= 900 ? [.. Coord(w), .. Coord(h), .. Coord(r), .. Coord(r), .. Coord(r), .. Coord(r)] : [.. Coord(w), .. Coord(h), .. Coord(r)];
    }

    /// <summary>An ellipse's geometry: its box from the origin, and for an arc or pie its angles in degrees.</summary>
    public static byte[] Ellipse(double w, double h, double a1 = 0, double a2 = 0, bool pie = false) =>
        [.. Coord(w), .. Coord(h), .. S32((int)Math.Round(a1 * 1e6)), .. S32((int)Math.Round(a2 * 1e6)), .. U32(pie ? 1u : 0)];

    /// <summary>A curve's geometry: points in inches and their types.</summary>
    public static byte[] Curve(params (double X, double Y, byte Type)[] points) =>
        [.. U16(points.Length), .. U16(0), .. points.SelectMany(p => Coord(p.X).Concat(Coord(p.Y))), .. points.Select(p => p.Type)];

    private byte[] Fild(uint id, int kind, byte[] body) => Chunk("fild", [.. U32(id), .. Version >= 1300 ? Zeros(8) : [], .. U16(kind), .. body]);

    public byte[] Uniform(uint id, byte[] color) => Fild(id, 1, [.. Zeros(Version >= 1300 ? 13 : 2), .. color]);

    /// <summary>A vector pattern fill of a <c>vect</c> list, on a tile one inch square (version 13 and later).</summary>
    public byte[] VectorFill(uint id, uint vector) => Fild(id, 10, [.. Coord(1), .. Coord(1), .. Zeros(4), .. U16(0), 0, .. Zeros(17), .. U32(vector)]);

    /// <summary>A fountain fill: kind 1 linear, 2 radial, 3 conical, 4 square; angle in degrees; stops at 0 to 100.</summary>
    public byte[] Fountain(uint id, int kind, double angle, (int Position, byte[] Color)[] stops, int pad = 0, int cx = 0, int cy = 0, int mid = 50)
    {
        int v = Version;
        List<byte> b = [.. Zeros(v >= 1300 ? 8 : 2), (byte)kind];
        b.AddRange(v >= 1300 ? [.. Zeros(17), .. U16(pad)] : [.. Zeros(19), .. S32(pad)]);
        b.AddRange([.. S32((int)Math.Round(angle * 1e6)), .. S32(cx), .. S32(cy), 0, 0, .. U32(0), (byte)mid, 0]);
        b.AddRange([.. U32((uint)stops.Length), .. Zeros(v >= 1300 ? 3 : 0)]);
        foreach ((int position, byte[] color) in stops)
        {
            b.AddRange([.. color, .. Zeros(v >= 1500 ? 26 : v >= 1300 ? 5 : 0), .. U32((uint)position), .. Zeros(v >= 1300 ? 3 : 0)]);
        }

        return Fild(id, 2, [.. b]);
    }

    /// <summary>A two-colour pattern fill of a <c>bmpf</c> pattern, the tile in inches.</summary>
    public byte[] TwoColor(uint id, uint pattern, double tileWidth, double tileHeight, byte[] foreground, byte[] background)
    {
        int v = Version;
        List<byte> b = [.. Zeros(v >= 1300 ? 8 : 2), .. U32(pattern), .. Coord(tileWidth), .. Coord(tileHeight), .. Zeros(4), .. U16(0), 0, .. Zeros(v >= 1300 ? 6 : 1), .. foreground];
        if (v >= 1300)
        {
            b.AddRange(Zeros(v >= 1600 ? 31 : 10));
        }

        b.AddRange(background);
        return Fild(id, 7, [.. b]);
    }

    /// <summary>An outline: flags (2 draws it), width in inches, colour, cap, join, dashes, stretch, arrowhead ids.</summary>
    public byte[] Outline(uint id, double width, byte[] color, int flags = 2, int cap = 0, int join = 0, int[]? dashes = null, int stretch = 100, uint start = 0, uint end = 0)
    {
        dashes ??= [];
        List<byte> f = [.. U16(flags), .. U16(cap), .. U16(join), .. Version >= 1300 ? [] : Zeros(2), .. Coord(width), .. U16(stretch), 0, 0, .. S32(0)];
        f.AddRange([.. Zeros(Version >= 1300 ? 46 : 52), .. color, .. Zeros(16)]);
        byte[] dash = [.. U16(dashes.Length), .. dashes.SelectMany(U16)];
        f.AddRange([.. dash, .. Zeros(22 - dash.Length), .. U32(start), .. U32(end)]);
        byte[] body = Version >= 1300 ? [.. U32(1), .. U32((uint)f.Count), .. f] : [.. f];
        return Chunk("outl", [.. U32(id), .. body]);
    }

    /// <summary>An arrowhead shape: points in units of the line, stored y first.</summary>
    public static byte[] Arrow(uint id, params (double X, double Y, byte Type)[] points) =>
        Chunk("arrw", [.. U32(id), .. Zeros(4), .. U16(points.Length), .. Zeros(4), .. points.Select(p => p.Type), 0, .. points.SelectMany(p => Coord(p.Y).Concat(Coord(p.X)))]);

    /// <summary>A palette colour (<c>uidr</c>): its index and the colour it stands for.</summary>
    public static byte[] PaletteColor(uint index, byte[] color) => Chunk("uidr", [.. U32(index), .. Zeros(40), .. color]);

    /// <summary>A 24-bit image (<c>bmp </c>), rows given top first.</summary>
    public static byte[] Image(uint id, (byte R, byte G, byte B)[][] rows)
    {
        int width = rows[0].Length, height = rows.Length;
        int stride = ((width * 3) + 3) / 4 * 4;
        List<byte> pixels = [];
        for (int y = height - 1; y >= 0; y--)
        {
            foreach ((byte r, byte g, byte b) in rows[y])
            {
                pixels.AddRange([b, g, r]);
            }

            pixels.AddRange(Zeros(stride - (width * 3)));
        }

        byte[] body = [.. U32(id), .. Zeros(36), (byte)'R', (byte)'I', .. Zeros(12), .. U32(1), .. Zeros(4), .. U32((uint)width), .. U32((uint)height), .. Zeros(4), .. U32(24), .. Zeros(4), .. U32((uint)pixels.Count), .. Zeros(32), .. pixels];
        return Chunk("bmp ", body);
    }

    /// <summary>An image object's geometry: its corners in inches, its image, and an outline it is clipped to.</summary>
    public byte[] ImageObject(uint image, double x1, double y1, double x2, double y2, params (double X, double Y, byte Type)[] outline) =>
        [.. Coord(x1), .. Coord(y1), .. Coord(x2), .. Coord(y2), .. Zeros(32), .. U32(image), .. Zeros(Version >= 900 ? 20 : 12), .. Curve(outline)];

    /// <summary>A 1-bit pattern (<c>bmpf</c>), rows top first.</summary>
    public static byte[] Pattern(uint id, bool[][] rows)
    {
        int width = rows[0].Length, height = rows.Length, stride = (width + 7) / 8;
        List<byte> pixels = [];
        foreach (bool[] row in rows)
        {
            byte[] bytes = new byte[stride];
            for (int x = 0; x < row.Length; x++)
            {
                if (row[x])
                {
                    bytes[x >> 3] |= (byte)(0x80 >> (x & 7));
                }
            }

            pixels.AddRange(bytes);
        }

        byte[] header = [.. U32(40), .. S32(width), .. S32(height), .. U16(1), .. U16(1), .. U32(0), .. U32((uint)pixels.Count), .. S32(0), .. S32(0), .. U32(2), .. U32(0), 0, 0, 0, 0, 255, 255, 255, 0];
        return Chunk("bmpf", [.. U32(id), .. header, .. pixels]);
    }

    /// <summary>A polygon's parameters (argument 0x2AF8): corners, star step, and radii.</summary>
    public byte[] PolygonArguments(int corners, int step, double rx = 1, double ry = 1) =>
        Version >= 1300
            ? [.. U32((uint)corners), .. U32((uint)step), .. U32(0), .. U32(0), .. F64(rx), .. F64(ry), .. Coord(0), .. Coord(0)]
            : [.. Zeros(4), .. U32((uint)corners), .. U32((uint)step), .. U32(0), .. F64(rx), .. F64(ry), .. Coord(0), .. Coord(0)];

    /// <summary>A uniform transparency argument (0x1F40) of a value 0 to 1000.</summary>
    public (uint, byte[]) Transparency(int value) => (0x1F40, [.. Zeros(Version >= 1300 ? 14 : 10), .. U16(value)]);

    public static byte[] Object(params byte[][] records) => List("obj ", records);

    public static byte[] Group(params byte[][] children) => List("grp ", children);

    public static byte[] Layer(byte[][] objects, uint flags = 0) => List("layr", Chunk("flgs", U32(flags)), List("lgob", objects));

    /// <summary>A page: its flags, its own size in inches when given, and its layers.</summary>
    public static byte[] Page(byte[][] layers, uint flags = 0, (double W, double H)? size = null)
    {
        List<byte[]> records = [Chunk("flgs", U32(flags))];
        if (size is { } s)
        {
            records.Add(Chunk("loda", Arguments([(0x4ABA, [.. Coord(s.W), .. Coord(s.H)])], 0)));
        }

        return List("page", [.. records, .. layers]);
    }

    /// <summary>The document's default page size (<c>mcfg</c>).</summary>
    public byte[] Mcfg(double w, double h)
    {
        int skip = Version >= 1300 ? 12 : Version >= 900 ? 4 : 0;
        return Chunk("mcfg", [.. Zeros(skip), .. Coord(w), .. Coord(h), .. Zeros(64)]);
    }

    /// <summary>The RIFF form type's version letter.</summary>
    public char Letter => Version < 1000 ? (char)('0' + (Version / 100)) : (char)('A' + (Version / 100) - 10);

    /// <summary>A whole RIFF file: version, the document list with its resources, a master page, then the pages.</summary>
    public byte[] Document(double w, double h, byte[][] resources, byte[][] pages, byte[][]? masterLayers = null, byte[][]? extra = null)
    {
        byte[] doc = List("doc ", [Mcfg(w, h), .. resources]);
        byte[] master = Page(masterLayers ?? [], 0x00010000);
        byte[] body = [.. Encoding.Latin1.GetBytes("CDR" + Letter), .. Chunk("vrsn", U16(Version)), .. doc, .. (extra ?? []).SelectMany(e => e), .. master, .. pages.SelectMany(p => p)];
        return Chunk("RIFF", body);
    }

    /// <summary>An X4 or X5 file: the RIFF file in a ZIP as <c>content/riffData.cdr</c>.</summary>
    public static byte[] ZipX4(byte[] riff, params (string Name, byte[] Data)[] others) =>
        Zip([("content/riffData.cdr", riff), .. others]);

    /// <summary>
    /// An X6 or later file: the RIFF file as <c>content/root.dat</c> with every record CorelDRAW may move moved to the data
    /// stream <c>content/data/data1.dat</c>, the record keeping a 16-byte pointer.
    /// </summary>
    public static byte[] ZipX6(byte[] riff)
    {
        MemoryStream stream = new();
        byte[] root = Rebuild(riff, (id, data) =>
        {
            if (!s_moved.Contains(id))
            {
                return data;
            }

            int offset = (int)stream.Length;
            stream.Write(data);
            return [.. U32(0), .. U32((uint)data.Length), .. U32((uint)offset), .. U32(0)];
        });
        return Zip([("content/root.dat", root), ("content/dataFileList.dat", "data1.dat\n"u8.ToArray()), ("content/data/data1.dat", stream.ToArray())]);
    }

    private static readonly HashSet<string> s_moved = ["loda", "trfd", "outl", "fild", "flgs", "mcfg", "bmp ", "bmpf", "uidr", "vrsn"];

    /// <summary>A compressed list (<c>cmpr</c>) holding chunks, every length inside written as an index into its block table.</summary>
    public static byte[] Compressed(params byte[][] children)
    {
        List<uint> table = [];
        byte[] inner = Rebuild([.. children.SelectMany(c => c)], (_, d) => d, length =>
        {
            table.Add((uint)length);
            return (uint)(table.Count - 1);
        });
        byte[] packed = Deflate(inner);
        byte[] packedTable = Deflate([.. table.SelectMany(U32)]);
        return List("cmpr", [.. U32((uint)packed.Length), .. Zeros(20), .. packed, .. packedTable]);
    }

    /// <summary>Rewrites a chunk sequence: records through <paramref name="record"/>, and every length through <paramref name="length"/>.</summary>
    private static byte[] Rebuild(byte[] bytes, Func<string, byte[], byte[]> record, Func<int, uint>? length = null)
    {
        using MemoryStream output = new();
        int position = 0;
        while (position + 8 <= bytes.Length)
        {
            string id = Encoding.Latin1.GetString(bytes, position, 4);
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position + 4));
            byte[] data = bytes.AsSpan(position + 8, size).ToArray();
            position += 8 + size + (size % 2);
            byte[] body = id is "RIFF" or "LIST"
                ? [.. data.AsSpan(0, 4), .. Rebuild(data[4..], record, length)]
                : record(id, data);
            output.Write(Encoding.Latin1.GetBytes(id));
            output.Write(U32(length is null ? (uint)body.Length : length(body.Length)));
            output.Write(body);
            if (body.Length % 2 == 1)
            {
                output.WriteByte(0);
            }
        }

        return output.ToArray();
    }

    private static byte[] Deflate(byte[] data)
    {
        using MemoryStream output = new();
        using (ZLibStream zlib = new(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    private static byte[] Zip(IEnumerable<(string Name, byte[] Data)> files)
    {
        using MemoryStream output = new();
        using (ZipArchive zip = new(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, byte[] data) in files)
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        }

        return output.ToArray();
    }
}
