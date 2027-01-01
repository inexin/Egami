using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Egami.VectorFormats.Tests;

/// <summary>
/// CMX files built in code for the tests, from docs/research/coreldraw/cmx-format-note.md: the header, the master index, the
/// colour, pen, line style and outline tables, the bitmap pattern index, the page index and pages of commands, in 16-bit or
/// 32-bit coordinates, little-endian (<c>RIFF</c>) or big-endian (<c>RIFX</c>), and CorelDRAW 7's packed clip art (<c>CDRX</c>).
/// </summary>
internal sealed class CmxFiles(bool wide = true, bool big = false)
{
    /// <summary>Where the header's data starts: after <c>RIFF</c>, the size, <c>CMX1</c>, <c>cont</c> and its length.</summary>
    private const int Header = 0x14;

    private const int HeaderLength = 0x80;

    public bool Wide { get; } = wide;

    public bool Big { get; } = big;

    public byte[] U16(int value)
    {
        byte[] b = new byte[2];
        if (Big)
        {
            BinaryPrimitives.WriteUInt16BigEndian(b, unchecked((ushort)value));
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(b, unchecked((ushort)value));
        }

        return b;
    }

    public byte[] U32(uint value)
    {
        byte[] b = new byte[4];
        if (Big)
        {
            BinaryPrimitives.WriteUInt32BigEndian(b, value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        }

        return b;
    }

    /// <summary>A coordinate in inches: <c>s32</c> in 1/254000 inch, or <c>s16</c> in 1/1000 inch.</summary>
    public byte[] Coord(double inches) => Wide ? U32(unchecked((uint)(int)Math.Round(inches * 254000))) : U16((int)Math.Round(inches * 1000));

    /// <summary>An angle in degrees: <c>s32</c> in millionths, or <c>s16</c> in tenths.</summary>
    public byte[] Angle(double degrees) => Wide ? U32(unchecked((uint)(int)Math.Round(degrees * 1_000_000))) : U16((int)Math.Round(degrees * 10));

    /// <summary>A tag of a 32-bit file: its id, its length with the 3-byte header, its data.</summary>
    public byte[] Tag(int id, byte[] data) => [(byte)id, .. U16(data.Length + 3), .. data];

    /// <summary>A record: in a 32-bit file a tag list whose tag 1 holds the fields, in a 16-bit file the fields alone.</summary>
    public byte[] Record(byte[] fields) => Wide ? [.. Tag(1, fields), 255] : fields;

    public byte[] Chunk(string id, byte[] data) =>
        [.. Encoding.ASCII.GetBytes(id), .. U32((uint)data.Length), .. data, .. (data.Length & 1) == 1 ? [(byte)0] : Array.Empty<byte>()];

    /// <summary>An RGB colour of the colour table.</summary>
    public byte[] Rgb(int r, int g, int b) =>
        Wide ? [.. Tag(1, [5, 0]), .. Tag(2, [(byte)r, (byte)g, (byte)b]), 255] : [5, 0, (byte)r, (byte)g, (byte)b];

    /// <summary>A pen: its width in inches, aspect 100, no angle and the identity matrix.</summary>
    public byte[] Pen(double width) => Record([.. Coord(width), .. U16(100), .. Angle(0), .. Wide ? [] : U16(0), .. U16(1)]);

    /// <summary>A line style: its flags (0x02 a solid line, 0x04 a dashed one, 0x01 none) and caps and joins.</summary>
    public byte[] LineStyle(int flags = 0x02, int capJoin = 0) => Record([(byte)flags, (byte)capJoin]);

    /// <summary>An outline: line style, colour, pen and dash numbers, each 1-based.</summary>
    public byte[] Outline(int style, int color, int pen, int dash = 0) =>
        Record([.. U16(style), .. U16(0), .. U16(color), .. U16(0), .. U16(pen), .. U16(dash)]);

    /// <summary>A command: its size with the 4-byte header, its code as negative, its data.</summary>
    public byte[] Command(int code, byte[] data) => [.. U16(data.Length + 4), .. U16(-code), .. data];

    /// <summary>Begin Page: its flags and its box in inches.</summary>
    public byte[] BeginPage(double x0, double y0, double x1, double y1, uint flags = 0) =>
        Command(9, Record([.. U16(1), .. U32(flags), .. Coord(x0), .. Coord(y0), .. Coord(x1), .. Coord(y1)]));

    public byte[] EndPage() => Command(10, []);

    public byte[] BeginGroup() => Command(13, Record([.. U16(0)]));

    public byte[] EndGroup() => Command(14, []);

    /// <summary>A uniform fill of a colour number.</summary>
    public byte[] Solid(int color) => Wide ? Part([.. U16(1), .. Tag(1, U16(color)), 255]) : [.. U16(1), .. U16(color), .. U16(0)];

    /// <summary>A fountain fill: kind 0 linear, 1 radial, 2 conical, 3 square; angle in degrees; stops of colour numbers.</summary>
    public byte[] Fountain(int kind, double angle, params (int Color, int Position)[] stops)
    {
        byte[] list = [.. U16(stops.Length), .. stops.SelectMany(s => U16(s.Color).Concat(U16(s.Position)))];
        if (Wide)
        {
            byte[] first = [.. U16(kind), .. U16(1), .. U16(0), .. Angle(angle), .. U32(0), .. U32(0), .. U32(0), .. U16(0), .. U16(50)];
            return Part([.. U16(2), .. Tag(1, first), .. Tag(2, list), 255]);
        }

        return [.. U16(2), .. U16(kind), .. U16(1), .. U16(0), .. Angle(angle), .. U16(0), .. U16(0), .. U16(0), .. U16(0), .. U16(0), .. list];
    }

    /// <summary>A two-colour bitmap pattern fill: the pattern's number, a tile in inches, the fore and back colour numbers.</summary>
    public byte[] TwoColor(int pattern, double tile, int fore, int back)
    {
        if (Wide)
        {
            int size = (int)Math.Round(tile * 254000);
            byte[] t = [.. Tag(1, [.. U32((uint)size), .. U32((uint)size), .. U16(0), .. U16(0), .. U16(0), .. U16(0)]), 255];
            return Part([.. U16(7), .. Tag(1, [.. U16(pattern), .. t, .. U16(fore), .. U16(back)]), 255]);
        }

        int thousandths = (int)Math.Round(tile * 1000);
        return [.. U16(7), .. U16(pattern), .. U16(thousandths), .. U16(thousandths), .. U16(0), .. U16(0), .. U16(0), .. U16(0), .. U16(fore), .. U16(back), .. U16(0)];
    }

    /// <summary>A part of a 32-bit file's attributes: a tag list whose tag 1 holds the fields.</summary>
    private byte[] Part(byte[] fields) => [.. Tag(1, fields), 255];

    /// <summary>
    /// Rendering attributes: the mask its parts give, then the fill, the outline number and a glass lens of tint method 0 at a
    /// rate in thousandths.
    /// </summary>
    public byte[] Attributes(byte[]? fill = null, int? outline = null, int? lens = null)
    {
        int mask = (fill is null ? 0 : 1) | (outline is null ? 0 : 2) | (lens is null ? 0 : 4);
        List<byte> b = [(byte)mask];
        if (fill is not null)
        {
            b.AddRange(fill);
        }

        if (outline is int o)
        {
            b.AddRange(Wide ? Part(U16(o)) : U16(o));
        }

        if (lens is int rate)
        {
            byte[] fields = [1, 0, .. U16(rate), 0, 0, 0, 0];
            b.AddRange(Wide ? Part(fields) : fields);
        }

        return [.. b];
    }

    /// <summary>A drawing command: in a 32-bit file the attributes in tag 1 and the geometry in tag 2.</summary>
    private byte[] Shape(int code, byte[] attributes, byte[] geometry) =>
        Command(code, Wide ? [.. Tag(1, attributes), .. Tag(2, geometry), 255] : [.. attributes, .. geometry]);

    /// <summary>A rectangle: centre and size in inches.</summary>
    public byte[] Rectangle(byte[] attributes, double cx, double cy, double w, double h) =>
        Shape(68, attributes, [.. Coord(cx), .. Coord(cy), .. Coord(w), .. Coord(h), .. Coord(0), .. Angle(0)]);

    /// <summary>A whole ellipse: centre and diameters in inches.</summary>
    public byte[] Ellipse(byte[] attributes, double cx, double cy, double w, double h) =>
        Shape(66, attributes, [.. Coord(cx), .. Coord(cy), .. Coord(w), .. Coord(h), .. Angle(0), .. Angle(0), .. Angle(0), 0]);

    /// <summary>A polycurve: points in inches and their node types (0 a move, 0x40 a line, 0x48 a line that closes).</summary>
    public byte[] Polycurve(byte[] attributes, params (double X, double Y, byte Type)[] points) =>
        Shape(67, attributes, [.. U16(points.Length), .. points.SelectMany(p => Coord(p.X).Concat(Coord(p.Y))), .. points.Select(p => p.Type), .. Wide ? [] : new byte[8]]);

    /// <summary>A closed square polycurve: lower left corner and side in inches.</summary>
    public byte[] Square(byte[] attributes, double x, double y, double side) =>
        Polycurve(attributes, (x, y, 0), (x + side, y, 0x40), (x + side, y + side, 0x40), (x, y + side, 0x40), (x, y, 0x48));

    /// <summary>A 1-bit BMP of a pattern, every bit set or none.</summary>
    public static byte[] Bmp(int size, bool set)
    {
        int stride = ((size + 31) / 32) * 4;
        byte[] b = new byte[62 + (stride * size)];
        "BM"u8.CopyTo(b);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(2), b.Length);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(10), 62);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(18), size);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(22), size);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(28), 1);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(34), stride * size);
        b.AsSpan(58, 4).Fill(0xFF);
        b.AsSpan(62).Fill(set ? (byte)0xFF : (byte)0);
        return b;
    }

    /// <summary>
    /// A drawing: the colours, pens, line styles, outlines and patterns of its tables, then its pages of commands, each a list
    /// of commands from Begin Page to End Page.
    /// </summary>
    public byte[] Document(byte[][] colors, byte[][][] pages, byte[][]? pens = null, byte[][]? lineStyles = null, byte[][]? outlines = null, byte[][]? patterns = null, byte[][]? dashes = null)
    {
        List<byte> body = [];
        Dictionary<int, int> index = [];
        int offset = Header + HeaderLength;

        int Add(byte[] chunk)
        {
            int at = offset + body.Count;
            body.AddRange(chunk);
            return at;
        }

        byte[] Table(byte[][] records) => [.. U16(records.Length), .. records.SelectMany(r => r)];

        index[21] = Add(Chunk("rclr", Table(colors)));
        if (pens is not null)
        {
            index[19] = Add(Chunk("rpen", Table(pens)));
        }

        if (lineStyles is not null)
        {
            index[16] = Add(Chunk("rott", Table(lineStyles)));
        }

        if (outlines is not null)
        {
            index[15] = Add(Chunk("rotl", Table(outlines)));
        }

        if (dashes is not null)
        {
            index[20] = Add(Chunk("rdot", Table(dashes)));
        }

        if (patterns is not null)
        {
            // The same array given twice is stored once, and both entries point at it.
            List<int> lists = [];
            Dictionary<byte[], int> stored = [];
            foreach (byte[] bmp in patterns)
            {
                if (!stored.TryGetValue(bmp, out int at))
                {
                    stored[bmp] = at = Add(Chunk("LIST", [.. "imag"u8, .. Chunk("data", bmp)]));
                }

                lists.Add(at);
            }

            index[5] = Add(Chunk("ixtl", [.. U16(lists.Count), .. Wide ? U16(4) : [], .. U16(5), .. lists.SelectMany(l => U32((uint)l))]));
        }

        List<int> pageOffsets = [];
        foreach (byte[][] commands in pages)
        {
            pageOffsets.Add(Add(Chunk("page", [.. commands.SelectMany(c => c)])));
        }

        index[2] = Add(Chunk("ixpg", [.. U16(pageOffsets.Count), .. pageOffsets.SelectMany(p => (Wide ? U16(16) : []).Concat(U32((uint)p)).Concat(new byte[12]))]));
        int ixmr = Add(Chunk("ixmr", [.. U32(0), .. U16(index.Count), .. index.SelectMany(e => U16(e.Key).Concat(U32((uint)e.Value)))]));

        byte[] header = new byte[HeaderLength];
        header[0x44 - Header] = (byte)(Big ? '4' : '2');
        header[0x48 - Header] = (byte)(Wide ? '4' : '2');
        U32((uint)ixmr).CopyTo(header, 0x68 - Header);
        U32(uint.MaxValue).CopyTo(header, 0x70 - Header);
        byte[] box = [.. Coord(0), .. Coord(0), .. Coord(10), .. Coord(5)];
        box.CopyTo(header, 0x74 - Header);

        byte[] file = [.. Encoding.ASCII.GetBytes(Big ? "RIFX" : "RIFF"), .. U32(0), .. "CMX1"u8, .. Chunk("cont", header), .. body];
        U32((uint)(file.Length - 8)).CopyTo(file, 4);
        return file;
    }

    /// <summary>
    /// CorelDRAW 7 clip art holding a little-endian CMX drawing: <c>CDRX</c>, the drawing's <c>cont</c> chunk, then a
    /// <c>pack</c> chunk with the rest deflated.
    /// </summary>
    public static byte[] ClipArt(byte[] cmx)
    {
        int split = Header + HeaderLength;
        byte[] rest = cmx[split..];
        using MemoryStream packed = new();
        using (ZLibStream z = new(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            z.Write(rest);
        }

        byte[] zlib = packed.ToArray();
        CmxFiles le = new(big: false);
        byte[] pack = le.Chunk("pack", [.. le.U32((uint)rest.Length), .. "CPng"u8, .. le.U16(1), .. le.U16(4), .. zlib]);
        byte[] file = [.. cmx[..split], .. pack];
        "CDRX"u8.CopyTo(file.AsSpan(8));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)(file.Length - 8));
        return file;
    }
}
