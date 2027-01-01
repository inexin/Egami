using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;

using Egami.Drawing;
using Egami.Pixels;
using Egami.VectorFormats.Odg;

namespace Egami.VectorFormats.Cdr;

/// <summary>
/// Reads a Corel Presentation Exchange drawing (CMX, docs/research/coreldraw/cmx-format-note.md) into pages of resolved shapes:
/// 16-bit (CorelDRAW 5) and 32-bit (CorelDRAW 6 and later) files, little-endian <c>RIFF</c> and big-endian <c>RIFX</c> ones, and
/// CorelDRAW 7's clip-art files (<c>CDRX</c>), whose CMX body is deflated in a <c>pack</c> chunk. The header's index leads to
/// the colour, pen, line-style, dash and outline tables, the images and bitmap patterns, and the pages; each page is a command
/// stream whose objects are stored back to front. Fills and outlines are made as CorelDRAW drawings' are.
/// </summary>
internal sealed class CmxReader
{
    /// <summary>The deepest groups and layers may nest.</summary>
    private const int MaxDepth = 64;

    /// <summary>The most commands a file may run, jumps included.</summary>
    private const int MaxCommands = 4_000_000;

    /// <summary>Where the header's fields start: the data of the <c>cont</c> chunk, the first in the file.</summary>
    private const int Header = 0x14;

    private readonly byte[] _data;
    private readonly bool _big;
    private readonly bool _wide;
    private readonly int _version;
    private readonly OdgReport _report;
    private readonly EgamiContext _context;
    private readonly CdrReader _looks;
    private readonly List<CdrColor> _colors = [];
    private readonly List<ushort[]> _dashes = [];
    private readonly List<(double Width, double Stretch, double Angle)> _pens = [];
    private readonly List<(int Flags, int CapJoin)> _lineStyles = [];
    private readonly List<CdrOutline> _outlines = [];
    private readonly HashSet<string> _warned = [];
    private readonly HashSet<int> _jumpedBack = [];
    private readonly Dictionary<int, (int Width, int Height, byte[] Bits)?> _patternsAt = [];
    private readonly Dictionary<int, CdrImage?> _imagesAt = [];
    private readonly CdrBudget _budget;
    private int _commands;

    private CmxReader(byte[] data, EgamiContext context, OdgReport report, CdrBudget budget)
    {
        _budget = budget;
        _data = data;
        _report = report;
        _context = context;
        _big = data[..4].AsSpan().SequenceEqual("RIFX"u8) || data[Header + 0x30] == '4';
        _wide = data[Header + 0x34] != '2';
        _version = _wide ? 600 : 500;
        _looks = new CdrReader(report, context, _version, budget);
    }

    /// <summary>Returns whether bytes start a CMX drawing: <c>RIFF</c> or <c>RIFX</c>, a length, then <c>CMX</c> in either case, or CorelDRAW 7's <c>CDRX</c>.</summary>
    public static bool Matches(ReadOnlySpan<byte> head) =>
        head.Length >= 12
        && (head[..4].SequenceEqual("RIFF"u8) || head[..4].SequenceEqual("RIFX"u8))
        && (head[8..11].SequenceEqual("CMX"u8) || head[8..11].SequenceEqual("cmx"u8) || (head[..4].SequenceEqual("RIFF"u8) && head[8..12].SequenceEqual("CDRX"u8)));

    /// <summary>Reads a CMX drawing.</summary>
    /// <exception cref="CorruptDataException">The data is no CMX drawing, or is broken.</exception>
    /// <exception cref="LimitExceededException">The drawing is past a limit.</exception>
    public static OdgDocument Read(byte[] data, EgamiContext context, OdgReport report)
    {
        CdrBudget budget = new(context.Limits.MaxTotalBytes);
        if (data.Length >= 12 && data.AsSpan(8, 4).SequenceEqual("CDRX"u8))
        {
            data = Unpack(data, context.Limits, budget);
        }

        if (data.Length < Header + 0x70 || !data.AsSpan(12, 4).SequenceEqual("cont"u8))
        {
            throw Corrupt("the file has no CMX header.");
        }

        return new CmxReader(data, context, report, budget).ReadDocument();
    }

    private static CorruptDataException Corrupt(string problem, Exception? inner = null) => new("CMX", -1, problem, inner);

    /// <summary>
    /// The CMX file a CorelDRAW 7 clip-art file (<c>CDRX</c>) holds: the bytes before its <c>pack</c> chunk, then the chunk's
    /// deflated body (a <c>u32</c> size, <c>CPng</c>, two <c>u16</c>s, then a zlib stream), which the header's offsets count into.
    /// </summary>
    private static byte[] Unpack(byte[] data, SafetyLimits limits, CdrBudget budget)
    {
        int offset = 12;
        while (offset + 8 <= data.Length)
        {
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4));
            if (data.AsSpan(offset, 4).SequenceEqual("pack"u8))
            {
                if (size < 12 || offset + 8 + size > data.Length || !data.AsSpan(offset + 12, 4).SequenceEqual("CPng"u8))
                {
                    throw Corrupt("the clip-art file's packed body is broken.");
                }

                uint unpacked = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 8));
                long total = (long)offset + unpacked;
                long max = Math.Min(limits.MaxTotalBytes, Array.MaxLength);
                if (total > max)
                {
                    throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limits.MaxTotalBytes, total);
                }

                // Deflate packs no tighter than about 1032 to 1, so a larger size is not one the body can give.
                if (unpacked > (size - 12) * 1032L)
                {
                    throw Corrupt("the clip-art file's packed body is shorter than the size it declares.");
                }

                budget.Charge(total);
                byte[] result = new byte[total];
                data.AsSpan(0, offset).CopyTo(result);
                try
                {
                    using MemoryStream source = new(data, offset + 20, (int)size - 12);
                    using ZLibStream inflate = new(source, CompressionMode.Decompress);
                    inflate.ReadAtLeast(result.AsSpan(offset), (int)unpacked, throwOnEndOfStream: true);
                }
                catch (Exception e) when (e is InvalidDataException or IOException)
                {
                    throw Corrupt("the clip-art file's packed body does not inflate.", e);
                }

                return result;
            }

            offset += 8 + (int)Math.Min(size, int.MaxValue - 16) + (int)(size & 1);
            if (offset < 0)
            {
                break;
            }
        }

        throw Corrupt("the clip-art file has no packed body.");
    }

    private CdrData At(int offset, int length = -1)
    {
        if (offset < 0 || offset > _data.Length)
        {
            throw new CdrTruncatedException("an offset points past the file");
        }

        int end = length < 0 ? _data.Length : (int)Math.Min(_data.Length, (long)offset + length);
        return new CdrData(_data.AsSpan(offset, end - offset), _version, _big);
    }

    private uint U32At(int offset) => At(offset, 4).U32();

    private void WarnOnce(string id, string message)
    {
        if (_warned.Add(id + message))
        {
            _report.Warn(id, message);
        }
    }

    private OdgDocument ReadDocument()
    {
        OdgDocument document = new() { Kind = VectorDrawingKind.Cmx };
        uint thumbnail = U32At(Header + 0x5C);
        if (thumbnail != uint.MaxValue && thumbnail < _data.Length - 8 && _data.AsSpan((int)thumbnail, 4).SequenceEqual("DISP"u8))
        {
            int length = (int)Math.Min(U32At((int)thumbnail + 4), (uint)(_data.Length - (int)thumbnail - 8));
            document.Thumbnail = _looks.Thumbnail(_data.AsSpan((int)thumbnail + 8, length));
        }

        Dictionary<int, int> index = ReadIndex();
        Guard(index, 21, "rclr", ReadColors);
        Guard(index, 20, "rdot", ReadDashes);
        Guard(index, 19, "rpen", ReadPens);
        Guard(index, 16, "rott", ReadLineStyles);
        Guard(index, 15, "rotl", ReadOutlines);
        Guard(index, 5, "ixtl", ReadPatterns);
        Guard(index, 8, "ixef", ReadImages);
        Vector2 size = new(8.5f, 11);
        try
        {
            CdrData box = At(Header + 0x60);
            double x0 = box.Coord(), y0 = box.Coord(), x1 = box.Coord(), y1 = box.Coord();
            Vector2 own = new((float)Math.Abs(x1 - x0), (float)Math.Abs(y1 - y0));
            size = own.X > 0.01f && own.Y > 0.01f && own.X < 2000 && own.Y < 2000 ? own : size;
        }
        catch (CdrTruncatedException)
        {
        }

        if (!index.TryGetValue(2, out int pages))
        {
            throw Corrupt("the drawing has no page index.");
        }

        foreach (int page in PageOffsets(pages))
        {
            if (document.Pages.Count >= _context.Limits.MaxFrames)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxFrames), _context.Limits.MaxFrames, document.Pages.Count + 1);
            }

            _report.Page = document.Pages.Count;
            try
            {
                if (ReadPage(page, size) is { } read)
                {
                    document.Pages.Add(read);
                }
            }
            catch (CdrTruncatedException e)
            {
                _report.Warn("Cdr.RecordSkipped", $"A CMX page could not be read ({e.Message}); it is left out.");
            }
        }

        _report.Page = null;
        if (document.Pages.Count == 0)
        {
            throw Corrupt("the drawing has no pages.");
        }

        return document;
    }

    /// <summary>The master index (4.1): section id to absolute offset.</summary>
    private Dictionary<int, int> ReadIndex()
    {
        uint offset = U32At(Header + 0x54);
        if (offset >= _data.Length - 14 || !_data.AsSpan((int)offset, 4).SequenceEqual("ixmr"u8))
        {
            throw Corrupt("the drawing has no master index.");
        }

        Dictionary<int, int> index = [];
        try
        {
            CdrData data = At((int)offset + 8);
            data.Skip(4);
            int count = data.U16();
            for (int i = 0; i < count && data.Remaining >= 6; i++)
            {
                int id = data.U16();
                uint at = data.U32();
                if (at < _data.Length)
                {
                    index.TryAdd(id, (int)at);
                }
            }
        }
        catch (CdrTruncatedException)
        {
        }

        return index;
    }

    /// <summary>Reads a section the index names, if its chunk id is the one expected; a broken one is a warning.</summary>
    private void Guard(Dictionary<int, int> index, int id, string chunk, Action<CdrData, int> read)
    {
        if (!index.TryGetValue(id, out int offset))
        {
            return;
        }

        if (offset > _data.Length - 10 || !_data.AsSpan(offset, 4).SequenceEqual(System.Text.Encoding.ASCII.GetBytes(chunk)))
        {
            _report.Warn("Cdr.RecordSkipped", $"The CMX index points to no {chunk} table; it is left out.");
            return;
        }

        try
        {
            CdrData data = At(offset + 4);
            uint length = data.U32();
            CdrData table = At(offset + 8, (int)Math.Min(length, int.MaxValue));
            int count = table.U16();
            read(table, count);
        }
        catch (CdrTruncatedException e)
        {
            _report.Warn("Cdr.RecordSkipped", $"A CMX {chunk} table could not be read whole ({e.Message}); what was read is used.");
        }
        catch (NotSupportedException e)
        {
            _report.Warn("Cdr.RecordSkipped", $"A CMX {chunk} table is left out: {e.Message}.");
        }
    }

    /// <summary>A tag of a 32-bit file (3): its id and data; the list's end tag (255) has no data.</summary>
    private static (int Id, int Start, int End) Tag(ref CdrData data)
    {
        int id = data.U8();
        if (id == 255)
        {
            return (255, data.Position, data.Position);
        }

        int start = data.Position - 1;
        int length = Math.Max(3, (int)data.U16());
        int end = Math.Min(data.Length, start + length);
        return (id, data.Position, end);
    }

    /// <summary>The data of each tag of a tag list, by id (the first of an id), the cursor left after the list's end.</summary>
    private static Dictionary<int, (int Start, int End)> Tags(ref CdrData data)
    {
        Dictionary<int, (int Start, int End)> tags = [];
        while (data.Remaining > 0)
        {
            (int id, int start, int end) = Tag(ref data);
            if (id == 255)
            {
                break;
            }

            tags.TryAdd(id, (start, end));
            data.Position = end;
        }

        return tags;
    }

    /// <summary>A cursor over one tag's data, or an empty one when the list has no such tag.</summary>
    private CdrData TagData(ReadOnlySpan<byte> data, Dictionary<int, (int Start, int End)> tags, int id) =>
        tags.TryGetValue(id, out (int Start, int End) t)
            ? new CdrData(data[t.Start..t.End], _version, _big)
            : new CdrData([], _version, _big);

    private void ReadColors(CdrData table, int count)
    {
        for (int i = 0; i < count && table.Remaining > 0; i++)
        {
            if (_wide)
            {
                Dictionary<int, (int Start, int End)> tags = Tags(ref table);
                CdrData head = TagData(table.All, tags, 1);
                CdrData value = TagData(table.All, tags, 2);
                byte model = head.Remaining > 0 ? head.U8() : (byte)0;
                byte palette = head.Remaining > 0 ? head.U8() : (byte)0;
                _colors.Add(Color(model, palette, ref value));
            }
            else
            {
                byte model = table.U8(), palette = table.U8();
                _colors.Add(Color(model, palette, ref table));
            }
        }
    }

    /// <summary>A colour value of a model (4.3) as the CDR colour it matches, so CDR's conversions apply.</summary>
    private static CdrColor Color(byte model, byte palette, ref CdrData data)
    {
        static uint Pack(ReadOnlySpan<byte> b) => b.Length switch
        {
            >= 4 => (uint)(b[0] | (b[1] << 8) | (b[2] << 16) | (b[3] << 24)),
            3 => (uint)(b[0] | (b[1] << 8) | (b[2] << 16)),
            _ => b.Length == 1 ? b[0] : 0u,
        };

        switch (model)
        {
            case 1:
                {
                    uint id = data.U16();
                    data.U16();
                    return new CdrColor(0x19, palette, id);
                }

            case 2 or 3:
                return new CdrColor(model, palette, Pack(data.Bytes(4)));
            case 4 or 10 or 11 or 12:
                return new CdrColor(model switch { 4 => 4, 10 => 0x0B, _ => 0x0C }, palette, Pack(data.Bytes(3)));
            case 5:
                {
                    ReadOnlySpan<byte> rgb = data.Bytes(3);
                    return new CdrColor(5, palette, (uint)(rgb[2] | (rgb[1] << 8) | (rgb[0] << 16)));
                }

            case 6 or 7:
                {
                    uint hue = data.U16();
                    uint a = data.U8(), b = data.U8();
                    return new CdrColor(model, palette, hue | (a << 16) | (b << 24));
                }

            case 8 or 9:
                return new CdrColor(model, palette, data.U8());
            default:
                return new CdrColor(model == 0 ? (ushort)9 : (ushort)(0x100 + model), palette, 0);
        }
    }

    private void ReadDashes(CdrData table, int count)
    {
        for (int i = 0; i < count && table.Remaining > 0; i++)
        {
            CdrData record = _wide ? TagData(table.All, Tags(ref table), 1) : table;
            int n = Math.Min(record.U16(), record.Remaining / 2);
            ushort[] dashes = new ushort[n];
            for (int j = 0; j < n; j++)
            {
                dashes[j] = record.U16();
            }

            if (!_wide)
            {
                table = record;
            }

            _dashes.Add(dashes);
        }
    }

    private void ReadPens(CdrData table, int count)
    {
        for (int i = 0; i < count && table.Remaining > 0; i++)
        {
            CdrData record = _wide ? TagData(table.All, Tags(ref table), 1) : table;
            double width = record.Coord();
            int aspect = record.U16();
            double angle = record.Angle();
            if (!_wide)
            {
                record.Skip(2);
            }

            Matrix3x2 m = Matrix(ref record);
            if (!_wide)
            {
                table = record;
            }

            double sx = Math.Sqrt((m.M11 * m.M11) + (m.M12 * m.M12)), sy = Math.Sqrt((m.M21 * m.M21) + (m.M22 * m.M22));
            double stretch = (sy > 0 ? sx / sy : 1) * aspect / 100;
            _pens.Add((width * (sx + sy) / 2, stretch, angle));
        }
    }

    private void ReadLineStyles(CdrData table, int count)
    {
        for (int i = 0; i < count && table.Remaining > 0; i++)
        {
            CdrData record = _wide ? TagData(table.All, Tags(ref table), 1) : table;
            _lineStyles.Add((record.U8(), record.U8()));
            if (!_wide)
            {
                table = record;
            }
        }
    }

    private void ReadOutlines(CdrData table, int count)
    {
        for (int i = 0; i < count && table.Remaining > 0; i++)
        {
            CdrData record = _wide ? TagData(table.All, Tags(ref table), 1) : table;
            int style = record.U16();
            record.U16();
            int color = record.U16();
            record.U16();
            int pen = record.U16(), dash = record.U16();
            if (!_wide)
            {
                table = record;
            }

            (int flags, int capJoin) = Item(_lineStyles, style, (0x02, 0));
            (double width, double stretch, double angle) = Item(_pens, pen, (0.0, 1.0, 0.0));
            _outlines.Add(new CdrOutline(flags, capJoin & 0x0F, capJoin >> 4, width, stretch, angle, Item(_colors, color, CdrColor.Black), Item(_dashes, dash, []), 0, 0));
        }
    }

    /// <summary>A table's record by its 1-based number, or a default for a number out of range.</summary>
    private static T Item<T>(List<T> list, int number, T fallback) => number >= 1 && number <= list.Count ? list[number - 1] : fallback;

    /// <summary>A matrix (4.4): identity for kind 0 or 1, else six <c>f64</c>, the move in coordinate units.</summary>
    private Matrix3x2 Matrix(ref CdrData data)
    {
        int kind = data.U16();
        if (kind <= 1)
        {
            return Matrix3x2.Identity;
        }

        double unit = _wide ? 254000 : 1000;
        double m11 = data.F64(), m12 = data.F64(), m21 = data.F64(), m22 = data.F64(), dx = data.F64() / unit, dy = data.F64() / unit;
        Matrix3x2 m = new((float)m11, (float)m12, (float)m21, (float)m22, (float)dx, (float)dy);
        return float.IsFinite(m.M11 + m.M12 + m.M21 + m.M22 + m.M31 + m.M32) ? m : Matrix3x2.Identity;
    }

    /// <summary>The bitmap index (4.5): its two-colour patterns (type 5), each a <c>LIST imag</c> holding a 1-bit BMP.</summary>
    private void ReadPatterns(CdrData table, int count)
    {
        int recordSize = _wide ? table.U16() : 4;
        int type = table.U16();
        if (type != 5)
        {
            return;
        }

        for (int i = 1; i <= count && table.Remaining >= 4; i++)
        {
            uint offset = table.U32();
            table.Skip(Math.Min(table.Remaining, Math.Max(0, recordSize - 4)));
            // Entries may name the same picture: it is decoded and kept once.
            int at = (int)Math.Min(offset, int.MaxValue);
            if (!_patternsAt.TryGetValue(at, out (int Width, int Height, byte[] Bits)? bits))
            {
                bits = Image(at) is { } bytes ? Bmp(bytes.Span) : null;
                _budget.Charge(bits?.Bits.Length ?? 0);
                _patternsAt[at] = bits;
            }

            if (bits is { } found)
            {
                _looks.Patterns[(uint)i] = found;
            }
        }
    }

    /// <summary>The embedded file index (4.6): its images (type 0x11), each a <c>LIST imag</c> holding Corel's raster block.</summary>
    private void ReadImages(CdrData table, int count)
    {
        for (int i = 1; i <= count && table.Remaining >= 6; i++)
        {
            int recordSize = _wide ? table.U16() : 6;
            uint offset = table.U32();
            int type = table.U16();
            table.Skip(Math.Min(table.Remaining, Math.Max(0, recordSize - 6)));
            int at = (int)Math.Min(offset, int.MaxValue);
            if (type != 0x11)
            {
                continue;
            }

            if (_imagesAt.TryGetValue(at, out CdrImage? known))
            {
                if (known is not null)
                {
                    _looks.Images[(uint)i] = known;
                }

                continue;
            }

            _imagesAt[at] = null;
            if (Image(at) is not { } bytes)
            {
                continue;
            }

            _budget.Charge(bytes.Length);
            try
            {
                CdrData block = new(bytes.Span, _version, _big);
                if (bytes.Span is [(byte)'R', (byte)'I', ..])
                {
                    _looks.Images[(uint)i] = _imagesAt[at] = CdrImage.ReadBlock(ref block, _looks.Colors, _context, _budget);
                }
            }
            catch (CdrTruncatedException e)
            {
                _report.Warn("Cdr.RecordSkipped", $"A CMX image could not be read ({e.Message}); it is left out.");
            }
            catch (NotSupportedException e)
            {
                _report.Warn("Cdr.RecordSkipped", $"A CMX image is left out: {e.Message}.");
            }
        }
    }

    /// <summary>The image bytes of a <c>LIST imag</c> (7): its <c>data</c> chunk, through tag 2 for a 32-bit image of type 0x10.</summary>
    private ReadOnlyMemory<byte>? Image(int offset)
    {
        if (offset > _data.Length - 12 || !_data.AsSpan(offset, 4).SequenceEqual("LIST"u8) || !_data.AsSpan(offset + 8, 4).SequenceEqual("imag"u8))
        {
            return null;
        }

        int end = (int)Math.Min(_data.Length, offset + 8L + U32At(offset + 4));
        int position = offset + 12, imageType = 0;
        while (position + 8 <= end)
        {
            uint length = U32At(position + 4);
            int start = position + 8, stop = (int)Math.Min(end, start + (long)length);
            ReadOnlySpan<byte> id = _data.AsSpan(position, 4);
            if (id.SequenceEqual("info"u8))
            {
                CdrData info = At(start, stop - start);
                if (_wide)
                {
                    Dictionary<int, (int Start, int End)> tags = Tags(ref info);
                    info = TagData(info.All, tags, 1);
                }

                imageType = info.Remaining >= 2 ? info.U16() : 0;
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (_wide && imageType == 0x10)
                {
                    // Tags with u32 lengths, the 5-byte header counted; tag 2 holds the image.
                    int p = start;
                    while (p + 5 <= stop && _data[p] != 255)
                    {
                        int tag = _data[p];
                        uint size = U32At(p + 1);
                        int next = (int)Math.Min(stop, p + (long)Math.Max(5, size));
                        if (tag == 2)
                        {
                            return _data.AsMemory()[(p + 5)..next];
                        }

                        p = next;
                    }

                    return null;
                }

                return _data.AsMemory()[start..stop];
            }

            position = stop + (int)(length & 1);
        }

        return null;
    }

    /// <summary>A 1-bit BMP (7.2) as pattern bits, top row first, one byte a pixel (1 for a set bit); null when it is not one.</summary>
    private static (int Width, int Height, byte[] Bits)? Bmp(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 54 || bytes[0] != 'B' || bytes[1] != 'M')
        {
            return null;
        }

        ReadOnlySpan<byte> span = bytes;
        int fileSize = BinaryPrimitives.ReadInt32LittleEndian(span[2..]);
        int width = BinaryPrimitives.ReadInt32LittleEndian(span[18..]), height = BinaryPrimitives.ReadInt32LittleEndian(span[22..]);
        int bpp = BinaryPrimitives.ReadUInt16LittleEndian(span[28..]);
        int imageSize = BinaryPrimitives.ReadInt32LittleEndian(span[34..]);
        int rows = height == int.MinValue ? 0 : Math.Abs(height);
        if (bpp != 1 || width <= 0 || rows == 0 || width > 4096 || rows > 4096)
        {
            return null;
        }

        int stride = ((width + 31) / 32) * 4;
        int body = Math.Min(fileSize - 14, bytes.Length - 14);
        if (imageSize <= 0)
        {
            imageSize = stride * rows;
        }

        if (imageSize > body || imageSize < stride * rows)
        {
            return null;
        }

        ReadOnlySpan<byte> pixels = span.Slice(14 + body - imageSize, stride * rows);
        byte[] bits = new byte[width * rows];
        for (int y = 0; y < rows; y++)
        {
            ReadOnlySpan<byte> row = pixels.Slice((height > 0 ? rows - 1 - y : y) * stride, stride);
            for (int x = 0; x < width; x++)
            {
                bits[(y * width) + x] = (byte)((row[x >> 3] >> (7 - (x & 7))) & 1);
            }
        }

        return (width, rows, bits);
    }

    /// <summary>The page index (4.7): each page's offset, once.</summary>
    private List<int> PageOffsets(int offset)
    {
        List<int> pages = [];
        if (offset > _data.Length - 10 || !_data.AsSpan(offset, 4).SequenceEqual("ixpg"u8))
        {
            throw Corrupt("the page index is missing.");
        }

        try
        {
            CdrData table = At(offset + 8, (int)Math.Min(U32At(offset + 4), int.MaxValue));
            int count = table.U16();
            for (int i = 0; i < count && table.Remaining >= 16; i++)
            {
                int size = _wide ? table.U16() : 16;
                uint page = table.U32();
                table.Skip(Math.Min(table.Remaining, Math.Max(12, size - 4)));
                if (page < _data.Length && !pages.Contains((int)page))
                {
                    pages.Add((int)page);
                }
            }
        }
        catch (CdrTruncatedException)
        {
        }

        return pages;
    }

    /// <summary>A page (5): its command stream from the <c>page</c> chunk, back to front, with jumps followed.</summary>
    private OdgPage? ReadPage(int offset, Vector2 size)
    {
        if (offset > _data.Length - 8 || !_data.AsSpan(offset, 4).SequenceEqual("page"u8))
        {
            throw new CdrTruncatedException("the page index points to no page");
        }

        Vector2 pageSize = size * 72;
        List<OdgItem> top = [];
        Matrix3x2 place = Matrix3x2.CreateScale(72, -72) * Matrix3x2.CreateTranslation(0, size.Y * 72);
        Stack<List<OdgItem>> open = new();
        Stack<OdgGroup?> groups = new();
        List<OdgItem> items = top;
        bool skipped = false;
        int position = offset + 8;
        _jumpedBack.Clear();
        while (position >= 0 && position + 4 <= _data.Length)
        {
            if (++_commands > MaxCommands)
            {
                throw new LimitExceededException("MaxCommands", MaxCommands, _commands);
            }

            CdrData head = At(position);
            int length = head.S16();
            int code = Math.Abs((int)head.S16());
            int header = 4;
            if (length < 0)
            {
                length = head.S32();
                header = 8;
            }

            if (length < header || position + (long)length > _data.Length)
            {
                break;
            }

            CdrData data = At(position + header, length - header);
            int next = position + length;
            switch (code)
            {
                case 9:
                    {
                        if (_wide)
                        {
                            Dictionary<int, (int Start, int End)> tags = Tags(ref data);
                            data = TagData(data.All, tags, 1);
                        }

                        data.Skip(2);
                        uint flags = data.U32();
                        double x0 = data.Coord(), y0 = data.Coord(), x1 = data.Coord(), y1 = data.Coord();
                        if ((flags & 0x00FF0000) != 0)
                        {
                            skipped = true;
                        }

                        Vector2 own = new((float)Math.Abs(x1 - x0), (float)Math.Abs(y1 - y0));
                        if (own.X > 0.01f && own.Y > 0.01f && own.X < 2000 && own.Y < 2000)
                        {
                            pageSize = own * 72;
                            place = Matrix3x2.CreateTranslation((float)-Math.Min(x0, x1), (float)-Math.Max(y0, y1)) * Matrix3x2.CreateScale(72, -72);
                        }

                        break;
                    }

                case 10:
                    if (skipped)
                    {
                        _report.Warn("Cdr.PageSkipped", "A page marked as special is left out.");
                        return null;
                    }

                    return Page(pageSize, top);
                case 11 or 13:
                    open.Push(items);
                    if (open.Count > MaxDepth)
                    {
                        WarnOnce("Cdr.TooDeep", $"Groups nested deeper than {MaxDepth} levels are left out.");
                        groups.Push(null);
                        items = [];
                    }
                    else
                    {
                        OdgGroup? group = code == 13 ? new OdgGroup() : null;
                        groups.Push(group);
                        items = group?.Items ?? [];
                    }

                    break;
                case 12 or 14:
                    if (open.Count > 0)
                    {
                        List<OdgItem> inner = items;
                        OdgGroup? group = groups.Pop();
                        items = open.Pop();
                        if (open.Count < MaxDepth)
                        {
                            if (group is not null)
                            {
                                if (group.Items.Count > 0)
                                {
                                    items.Add(group);
                                }
                            }
                            else
                            {
                                items.AddRange(inner);
                            }
                        }
                    }

                    break;
                case 66 or 67 or 68 or 69:
                    if (!skipped && Guarded(code, data, place) is { } item)
                    {
                        items.Add(item);
                    }

                    break;
                case 111:
                    {
                        if (_wide)
                        {
                            Dictionary<int, (int Start, int End)> tags = Tags(ref data);
                            data = TagData(data.All, tags, 1);
                        }

                        uint target = data.U32();
                        next = target < _data.Length ? (int)target : -1;

                        // Each command leads to one other, so a jump back taken a second time would be taken for ever.
                        if (next >= 0 && next < position && !_jumpedBack.Add(position))
                        {
                            WarnOnce("Cdr.RecordSkipped", "A CMX page jumps back to commands it has already run; the page ends there.");
                            next = -1;
                        }

                        break;
                    }

                case 20 or 65 or 70 or 72 or 85 or 86 or 98 or 99 or 101 or 102:
                    WarnOnce("Cdr.TextSkipped", "Text in CMX drawings is not drawn; it is left out.");
                    break;
                case 88:
                    WarnOnce("Cdr.ClipSkipped", "Clipping regions in CMX drawings are not applied; what they clip is drawn whole.");
                    break;
            }

            if (next == position || next < 0)
            {
                break;
            }

            position = next;
        }

        // A stream that ends without EndPage keeps what was read.
        while (open.Count > 0)
        {
            OdgGroup? group = groups.Pop();
            List<OdgItem> inner = items;
            items = open.Pop();
            if (group is not null && group.Items.Count > 0)
            {
                items.Add(group);
            }
            else if (group is null)
            {
                items.AddRange(inner);
            }
        }

        return skipped ? null : Page(pageSize, top);
    }

    private static OdgPage Page(Vector2 size, List<OdgItem> items)
    {
        OdgPage page = new() { Size = size };
        page.Items.AddRange(items);
        return page;
    }

    private OdgShape? Guarded(int code, CdrData data, Matrix3x2 place)
    {
        try
        {
            return Shape(code, data, place);
        }
        catch (CdrTruncatedException e)
        {
            _report.Warn("Cdr.RecordSkipped", $"A CMX object could not be read ({e.Message}); it is left out.");
            return null;
        }
    }

    /// <summary>A drawing command (5.1): an ellipse, curve, rectangle or image with its rendering attributes.</summary>
    private OdgShape? Shape(int code, CdrData data, Matrix3x2 place)
    {
        // Pages and jumps may reach the same bytes more than once, so each object is counted.
        _budget.Charge(CdrBudget.ObjectBytes + data.Length);
        CdrData attributes = data, geometry = data;
        Dictionary<int, (int Start, int End)>? tags = null;
        if (_wide)
        {
            tags = Tags(ref data);
            attributes = TagData(data.All, tags, 1);
            geometry = TagData(data.All, tags, 2);
        }

        (CdrFill? fill, CdrOutline? outline, float opacity) = attributes.Remaining > 0 ? Attributes(ref attributes) : (null, null, 1);
        if (!_wide)
        {
            geometry = attributes;
        }

        bool closed = true;
        Path path;
        switch (code)
        {
            case 67:
                {
                    int count = geometry.U16();
                    path = CdrGeometry.Points(ref geometry, count, out closed);
                    break;
                }

            case 66:
                path = Ellipse(ref geometry, out closed);
                break;
            case 68:
                path = Rectangle(ref geometry);
                break;
            default:
                return Picture(ref geometry, fill, outline, opacity, place);
        }

        if (path.IsEmpty)
        {
            return null;
        }

        Path placed = path.Transform(place);
        OdgShape shape = new() { Box = placed.Bounds, Open = !closed };
        shape.Outlines.Add(new OdgOutline(placed, Fill: closed, Stroke: true));
        if (closed && fill is not null)
        {
            shape.Fill = _looks.FillLook(fill, null, Matrix3x2.Identity, placed.Bounds, opacity);
        }

        shape.Stroke = _looks.Stroke(outline, Matrix3x2.Identity);
        return shape.Fill is null && shape.Stroke is null ? null : shape;
    }

    /// <summary>
    /// An ellipse (5.1): centre, diameters, start and end angles, rotation and the pie flag; equal angles give the whole
    /// ellipse, else an arc counter-clockwise from start to end, closed through the centre for a pie. Then turned about the centre.
    /// </summary>
    private static Path Ellipse(ref CdrData data, out bool closed)
    {
        double cx = data.Coord(), cy = data.Coord();
        float rx = (float)Math.Abs(data.Coord() / 2), ry = (float)Math.Abs(data.Coord() / 2);
        double start = data.Angle(), end = data.Angle(), rotation = data.Angle();
        bool pie = data.U8() != 0;
        Vector2 centre = new((float)cx, (float)cy);
        Path path;
        closed = true;
        double sweep = end - start;
        sweep -= Math.Floor(sweep / (2 * Math.PI)) * 2 * Math.PI;
        if (sweep < 1e-6 || Math.Abs(sweep - (2 * Math.PI)) < 1e-6)
        {
            path = Path.Oval(new RectF(centre.X - rx, centre.Y - ry, 2 * rx, 2 * ry));
        }
        else
        {
            PathBuilder builder = new();
            Vector2 Point(double t) => centre + new Vector2(rx * (float)Math.Cos(t), ry * (float)Math.Sin(t));
            builder.MoveTo(Point(start));
            int parts = Math.Max(1, (int)Math.Ceiling(sweep / (Math.PI / 2)));
            double step = sweep / parts;
            float k = (float)(4.0 / 3 * Math.Tan(step / 4));
            for (int i = 0; i < parts; i++)
            {
                double t0 = start + (i * step), t1 = t0 + step;
                Vector2 d0 = new(-rx * (float)Math.Sin(t0), ry * (float)Math.Cos(t0));
                Vector2 d1 = new(-rx * (float)Math.Sin(t1), ry * (float)Math.Cos(t1));
                builder.CubicTo(Point(t0) + (d0 * k), Point(t1) - (d1 * k), Point(t1));
            }

            if (pie)
            {
                builder.LineTo(centre);
                builder.Close();
            }

            closed = pie;
            path = builder.ToPath();
        }

        return rotation == 0 ? path : path.Transform(Matrix3x2.CreateRotation((float)rotation, centre));
    }

    /// <summary>A rectangle (5.1): centre, width, height, one corner radius, turned about its centre.</summary>
    private static Path Rectangle(ref CdrData data)
    {
        double cx = data.Coord(), cy = data.Coord();
        float w = (float)Math.Abs(data.Coord()), h = (float)Math.Abs(data.Coord());
        float r = (float)Math.Clamp(Math.Abs(data.Coord()), 0, Math.Min(w, h) / 2);
        double rotation = data.Angle();
        RectF rect = new((float)cx - (w / 2), (float)cy - (h / 2), w, h);
        Path path = r > 0 ? Path.RoundRect(new RoundRect(rect, r)) : Path.Rect(rect);
        return rotation == 0 ? path : path.Transform(Matrix3x2.CreateRotation((float)rotation, new Vector2((float)cx, (float)cy)));
    }

    /// <summary>
    /// An image (5.1): stretched over its placement box, then mapped by its matrix; a black-and-white image takes the outline's
    /// colour for black and the fill's for white.
    /// </summary>
    private OdgShape? Picture(ref CdrData data, CdrFill? fill, CdrOutline? outline, float opacity, Matrix3x2 place)
    {
        double x0 = data.Coord(), y0 = data.Coord(), x1 = data.Coord(), y1 = data.Coord();
        data.Skip(_wide ? 16 : 8);
        Matrix3x2 matrix = Matrix(ref data);
        data.U16();
        uint id = data.U16();
        if (!_looks.Images.TryGetValue(id, out CdrImage? image))
        {
            _report.Warn("Cdr.ImageMissing", "A bitmap object whose image is not in the file is left out.");
            return null;
        }

        if (image.IsEmpty)
        {
            return null;
        }

        Raster<Rgba8> raster = image.Raster ?? image.Colored(
            outline is { } l && (l.Flags & 0x01) == 0 ? _looks.Colors.ToRgb(l.Color) : new RgbaF32(0, 0, 0, 1),
            fill is CdrSolid s ? _looks.Colors.ToRgb(s.Color) : new RgbaF32(0, 0, 0, 0),
            _context,
            _budget);
        RectF destination = RectF.FromEdges((float)Math.Min(x0, x1), (float)Math.Min(y0, y1), (float)Math.Max(x0, x1), (float)Math.Max(y0, y1));
        return new OdgShape
        {
            Transform = matrix * place,
            Box = destination,
            Picture = new OdgPictureLook(OdgPicture.FromRaster(raster), destination, null, opacity, MirrorX: false, MirrorY: true, OdgColorMode.Standard),
        };
    }

    /// <summary>
    /// Rendering attributes (6): a mask, then the fill, outline, lens, canvas and container parts its bits name. A glass lens
    /// with tint method 0 gives the object's opacity, its rate in thousandths.
    /// </summary>
    private (CdrFill? Fill, CdrOutline? Outline, float Opacity) Attributes(ref CdrData data)
    {
        int mask = data.U8();
        CdrFill? fill = null;
        CdrOutline? outline = null;
        float opacity = 1;
        if ((mask & 0x01) != 0)
        {
            fill = _wide ? Part(ref data, WideFill) : NarrowFill(ref data);
        }

        if ((mask & 0x02) != 0)
        {
            outline = Item(_outlines, _wide ? Part(ref data, (ref CdrData d) => d.U16()) : data.U16(), null!);
        }

        if ((mask & 0x04) != 0)
        {
            opacity = _wide ? Part(ref data, Lens) : Lens(ref data);
        }

        if ((mask & 0x18) != 0)
        {
            if (!_wide)
            {
                throw new CdrTruncatedException("its canvas or container part is not one this reader knows");
            }

            for (int part = 0x08; part <= 0x10; part <<= 1)
            {
                if ((mask & part) != 0)
                {
                    Tags(ref data);
                    WarnOnce("Cdr.ObjectSkipped", "The canvas and container parts of CMX objects (presumably PowerClip) are not drawn; the objects are drawn without them.");
                }
            }
        }

        return (fill, outline, opacity);
    }

    private delegate T PartReader<T>(ref CdrData data);

    /// <summary>A part of a 32-bit file's rendering attributes: a tag list whose tag 1 holds the fields.</summary>
    private T Part<T>(ref CdrData data, PartReader<T> read)
    {
        Dictionary<int, (int Start, int End)> tags = Tags(ref data);
        CdrData fields = TagData(data.All, tags, 1);
        return read(ref fields);
    }

    private CdrColor ColorRef(int number) => Item(_colors, number, CdrColor.Black);

    /// <summary>A 16-bit file's fill (6.1).</summary>
    private CdrFill? NarrowFill(ref CdrData data)
    {
        int type = data.U16();
        switch (type)
        {
            case 0:
                return null;
            case 1:
                {
                    CdrColor color = ColorRef(data.U16());
                    data.U16();
                    return new CdrSolid(color);
                }

            case 2:
                {
                    int kind = data.U16();
                    data.U16();
                    int pad = data.U16();
                    double angle = data.Angle();
                    data.Skip(2);
                    int cx = data.S16(), cy = data.S16();
                    data.Skip(4);
                    return Fountain(kind, angle, pad, cx, cy, 50, Stops(ref data));
                }

            case 6:
                {
                    data.U32();
                    data.Skip(2 * Math.Min(data.U16(), data.Remaining / 2));
                    data.Skip(Math.Min(data.U16(), data.Remaining));
                    return new CdrOtherFill(6);
                }

            case 7 or 8:
                {
                    int pattern = data.U16();
                    CdrTile tile = NarrowTile(ref data, withBox: false);
                    CdrColor fore = ColorRef(data.U16()), back = ColorRef(data.U16());
                    data.U16();
                    return new CdrTwoColorPattern((uint)pattern, tile, fore, back);
                }

            case 9 or 10 or 11:
                {
                    int image = data.U16();
                    CdrTile tile = NarrowTile(ref data, withBox: true);
                    if (type == 11)
                    {
                        data.Skip(1 + 4 + 2);
                        for (int i = 0; i < 3; i++)
                        {
                            data.Skip(Math.Min(data.U16(), data.Remaining));
                        }

                        data.Skip(8 * Math.Min(data.U16(), data.Remaining / 8));
                    }

                    return new CdrImagePattern(type, (uint)image, tile, null);
                }

            default:
                throw new CdrTruncatedException($"its fill of the unknown type {type} cannot be stepped over");
        }
    }

    /// <summary>A 32-bit file's fill (6.1): the type, then a tag list.</summary>
    private CdrFill? WideFill(ref CdrData data)
    {
        int type = data.U16();
        if (type == 0)
        {
            return null;
        }

        Dictionary<int, (int Start, int End)> tags = Tags(ref data);
        CdrData first = TagData(data.All, tags, 1);
        switch (type)
        {
            case 1:
                return new CdrSolid(ColorRef(first.U16()));
            case 2:
                {
                    int kind = first.U16();
                    first.U16();
                    int pad = first.U16();
                    double angle = first.Angle();
                    int cx = first.S32(), cy = first.S32();
                    first.Skip(4);
                    int rateMethod = first.Remaining >= 4 ? first.U16() : 0, rate = first.Remaining >= 2 ? first.U16() : 50;
                    CdrData stops = TagData(data.All, tags, 2);
                    return Fountain(kind, angle, pad, cx, cy, rateMethod != 0 ? rate : 50, Stops(ref stops));
                }

            case 7 or 8:
                {
                    int pattern = first.U16();
                    CdrTile tile = WideTile(ref first);
                    CdrColor fore = ColorRef(first.U16()), back = ColorRef(first.U16());
                    return new CdrTwoColorPattern((uint)pattern, tile, fore, back);
                }

            case 9 or 10:
                {
                    int image = first.U16();
                    return new CdrImagePattern(type, (uint)image, WideTile(ref first), null);
                }

            case 11:
                {
                    Dictionary<int, (int Start, int End)> inner = Tags(ref first);
                    CdrData sub = TagData(first.All, inner, 1);
                    int image = sub.U16();
                    return new CdrImagePattern(type, (uint)image, WideTile(ref sub), null);
                }

            default:
                return new CdrOtherFill(type);
        }
    }

    private static CdrFountain Fountain(int kind, double angle, int pad, int cx, int cy, int midpoint, (CdrColor, float)[] stops) =>
        new(kind + 1, angle, pad, cx, cy, midpoint, stops);

    /// <summary>A fountain's colour stops: a count, then colour references and positions in percent.</summary>
    private (CdrColor, float)[] Stops(ref CdrData data)
    {
        if (data.Remaining < 2)
        {
            return [];
        }

        int count = Math.Min(data.U16(), data.Remaining / 4);
        (CdrColor, float)[] stops = new (CdrColor, float)[count];
        for (int i = 0; i < count; i++)
        {
            CdrColor color = ColorRef(data.U16());
            stops[i] = (color, Math.Clamp((int)data.U16(), 0, 100) / 100f);
        }

        return stops;
    }

    /// <summary>A 16-bit tile: width and height in thousandths of an inch, the offsets and flags, and for a bitmap its box.</summary>
    private static CdrTile NarrowTile(ref CdrData data, bool withBox)
    {
        double w = data.U16(), h = data.U16();
        float ox = data.U16() / 100f, oy = data.U16() / 100f;
        int row = data.U16(), flags = data.U16();
        if (withBox)
        {
            data.Skip(8);
        }

        bool relative = (flags & 0x04) != 0;
        return relative ? new CdrTile(w / 100, h / 100, true, false, ox, oy, row) : new CdrTile(w / 1000, h / 1000, false, false, ox, oy, row);
    }

    /// <summary>A 32-bit tile: a nested tag with the width and height in 1/254000 inch, the offsets and flags, then its end tag.</summary>
    private CdrTile WideTile(ref CdrData data)
    {
        (_, int start, int end) = Tag(ref data);
        CdrData tile = new(data.All[start..end], _version, _big);
        data.Position = end;
        if (data.Remaining > 0 && data.All[data.Position] == 255)
        {
            data.Skip(1);
        }

        double w = tile.S32(), h = tile.S32();
        float ox = tile.U16() / 100f, oy = tile.U16() / 100f;
        int row = tile.U16(), flags = tile.U16();
        bool relative = (flags & 0x04) != 0;
        return relative ? new CdrTile(w / 100, h / 100, true, false, ox, oy, row) : new CdrTile(w / 254000, h / 254000, false, false, ox, oy, row);
    }

    /// <summary>A lens (6.3): the opacity a glass lens of tint method 0 gives; other lenses are warned about.</summary>
    private float Lens(ref CdrData data)
    {
        int type = data.U8();
        switch (type)
        {
            case 1:
                {
                    int tint = data.U8();
                    int rate = data.U16();
                    data.Skip(Math.Min(4, data.Remaining));
                    if (tint == 0)
                    {
                        return Math.Clamp(rate / 1000f, 0, 1);
                    }

                    WarnOnce("Cdr.LensSkipped", "CMX transparency lenses other than uniform ones are not drawn; such objects are drawn opaque.");
                    return 1;
                }

            case 2 or 3:
                data.Skip(Math.Min(4, data.Remaining));
                break;
            case 4:
                data.Skip(Math.Min(8, data.Remaining));
                break;
            default:
                if (!_wide)
                {
                    throw new CdrTruncatedException($"its lens of the unknown type {type} cannot be stepped over");
                }

                break;
        }

        WarnOnce("Cdr.LensSkipped", "Magnify, fish-eye and wireframe lenses in CMX drawings are not drawn; such objects are drawn plain.");
        return 1;
    }
}
