using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

using Egami.VectorFormats.Odf;
using Egami.VectorFormats.Odg;

namespace Egami.VectorFormats.Cdr;

/// <summary>
/// A chunk of a CorelDRAW file's RIFF tree: a record with its data, or a list (<c>RIFF</c> or <c>LIST</c>) with its type and
/// children. A record of an X6 or later file that only points into a data stream already holds the bytes it points to.
/// </summary>
internal sealed class CdrNode
{
    public CdrNode(string id, string? listType, ReadOnlyMemory<byte> data)
    {
        Id = id;
        ListType = listType;
        Data = data;
    }

    /// <summary>Gets the chunk id, such as <c>loda</c> or <c>LIST</c>.</summary>
    public string Id { get; }

    /// <summary>Gets the list type of a list, such as <c>page</c> or <c>obj </c>, or null for a record.</summary>
    public string? ListType { get; }

    /// <summary>Gets a record's data, or a list's data after its type.</summary>
    public ReadOnlyMemory<byte> Data { get; set; }

    /// <summary>Gets a list's children, in file order.</summary>
    public List<CdrNode> Children { get; } = [];

    /// <summary>Gets the first record of an id among the children, or null.</summary>
    public CdrNode? Record(string id) => Children.Find(c => c.ListType is null && c.Id == id);

    /// <summary>Gets every record of an id in the list and the lists under it, depth first, not entering lists of the given types.</summary>
    public IEnumerable<CdrNode> Records(string id, params string[] stopAt)
    {
        Stack<IEnumerator<CdrNode>> stack = new();
        stack.Push(Children.GetEnumerator());
        while (stack.Count > 0)
        {
            IEnumerator<CdrNode> current = stack.Peek();
            if (!current.MoveNext())
            {
                stack.Pop();
                continue;
            }

            CdrNode node = current.Current;
            if (node.ListType is null)
            {
                if (node.Id == id)
                {
                    yield return node;
                }
            }
            else if (Array.IndexOf(stopAt, node.ListType) < 0)
            {
                stack.Push(node.Children.GetEnumerator());
            }
        }
    }
}

/// <summary>
/// A CorelDRAW file opened: the container read (docs/research/coreldraw/cdr-format-note.md, 1), a plain RIFF file of
/// CorelDRAW 3 to X3, an X4 or X5 ZIP holding one, or an X6 and later ZIP with its root stream and data streams, and its RIFF
/// tree parsed with compressed lists inflated and redirected records resolved.
/// </summary>
internal sealed class CdrFile
{
    /// <summary>The format name exceptions carry.</summary>
    public const string FormatName = "CDR";

    /// <summary>The most chunks a file may hold.</summary>
    private const int MaxNodes = 4_000_000;

    /// <summary>The deepest lists may nest.</summary>
    private const int MaxDepth = 96;

    /// <summary>The records an X6 or later file may keep in a data stream (cdr-format-note.md, 1.4).</summary>
    private static readonly HashSet<string> Redirected = new(StringComparer.Ordinal)
    {
        "DISP", "loda", "lobj", "vrsn", "trfd", "outl", "fild", "fill", "arrw", "flgs", "mcfg", "bmp ", "bmpf", "ppdt", "ftil",
        "iccd", "bbox", "spnd", "uidr", "vpat", "font", "stlt", "txsm", "ole2", "olel",
    };

    private readonly OdgReport _report;
    private readonly long _limit;
    private readonly List<byte[]> _streams = [];
    private int _nodes;

    private CdrFile(OdgReport report, long limit, CdrBudget budget)
    {
        _report = report;
        _limit = limit;
        Budget = budget;
    }

    /// <summary>Gets the memory the load may still take, which the reader counts against too.</summary>
    public CdrBudget Budget { get; }

    /// <summary>Gets the version from the RIFF header, 100 times CorelDRAW's major version.</summary>
    public int Version { get; private set; }

    /// <summary>Gets the root of the RIFF tree.</summary>
    public CdrNode Root { get; private set; } = null!;

    /// <summary>Gets the ZIP container's files other than the content, by path: colour profiles and the thumbnail.</summary>
    public Dictionary<string, byte[]> ZipFiles { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets a value indicating whether the file came in a ZIP container (X4 and later).</summary>
    public bool IsZip { get; private set; }

    /// <summary>Returns whether bytes start a CorelDRAW RIFF file: <c>RIFF</c>, a length, then <c>CDR</c> in either case.</summary>
    public static bool IsRiff(ReadOnlySpan<byte> head) =>
        head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8) && (head[8..11].SequenceEqual("CDR"u8) || head[8..11].SequenceEqual("cdr"u8) || head[8..11].SequenceEqual("CDT"u8) || head[8..11].SequenceEqual("cdt"u8));

    /// <summary>Returns whether bytes start a CorelDRAW 1 or 2 file.</summary>
    public static bool IsWl(ReadOnlySpan<byte> head) => head is [(byte)'W', (byte)'L', ..];

    /// <summary>
    /// Returns whether bytes start a ZIP that is a CorelDRAW X4 or later file: one of its first entries, which are stored in
    /// the order CorelDRAW writes them, is named <c>content/riffData.cdr</c> or <c>content/root.dat</c>, or the head names one.
    /// </summary>
    public static bool IsZipDrawing(ReadOnlySpan<byte> head) =>
        OdfPackage.IsZip(head) && (head.IndexOf("content/riffData.cdr"u8) >= 0 || head.IndexOf("content/root.dat"u8) >= 0);

    /// <summary>The version a RIFF form type's letter gives (cdr-cmx-format-note.md, version map), or 0.</summary>
    public static int VersionOfLetter(byte letter) => letter switch
    {
        (byte)' ' => 300,
        >= (byte)'1' and <= (byte)'9' => (letter - '0') * 100,
        >= (byte)'A' and <= (byte)'Z' => (letter - 'A' + 10) * 100,
        >= (byte)'a' and <= (byte)'z' => (letter - 'a' + 10) * 100,
        _ => 0,
    };

    /// <summary>Opens a CorelDRAW file.</summary>
    /// <exception cref="CorruptDataException">The data is no CorelDRAW file, or is broken.</exception>
    /// <exception cref="UnsupportedFormatException">The file is from a CorelDRAW version this package does not read.</exception>
    /// <exception cref="LimitExceededException">Past a limit.</exception>
    public static CdrFile Read(byte[] data, SafetyLimits limits, OdgReport report)
    {
        CdrFile file = new(report, Math.Min(limits.MaxTotalBytes, OdfPackage.MaxPackageBytes), new CdrBudget(limits.MaxTotalBytes));
        if (IsWl(data))
        {
            throw new UnsupportedFormatException("The file is a CorelDRAW 1 or 2 drawing (WL); drawings that old are not read. Save it from a later CorelDRAW.");
        }

        byte[] riff = data;
        if (OdfPackage.IsZip(data))
        {
            riff = file.ReadZip(data);
        }

        if (!IsRiff(riff))
        {
            throw Corrupt("the file is not a CorelDRAW drawing: it does not start with a RIFF CDR header.");
        }

        file.Version = VersionOfLetter(riff[11]);
        if (file.Version == 0)
        {
            throw Corrupt($"the RIFF header names an unknown CorelDRAW version (0x{riff[11]:X2}).");
        }

        uint length = BinaryPrimitives.ReadUInt32LittleEndian(riff.AsSpan(4));
        int end = length >= 4 && 8L + length <= riff.Length ? (int)(8 + length) : riff.Length;

        CdrNode root = new("RIFF", Encoding.Latin1.GetString(riff, 8, 4), ReadOnlyMemory<byte>.Empty);
        file.Parse(riff, 12, end, root, null, 0);
        file.Root = root;
        return file;
    }

    /// <summary>A corrupt-data exception for the file.</summary>
    public static CorruptDataException Corrupt(string problem, Exception? inner = null) => new(FormatName, -1, problem, inner);

    /// <summary>Reads the ZIP container: the RIFF stream, and for X6 and later the data streams the root stream points into.</summary>
    private byte[] ReadZip(byte[] data)
    {
        IsZip = true;
        Dictionary<string, byte[]> files = new(StringComparer.Ordinal);
        try
        {
            using ZipArchive zip = new(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
            if (zip.Entries.Count > OdfPackage.MaxEntries)
            {
                throw new LimitExceededException("MaxEntries", OdfPackage.MaxEntries, zip.Entries.Count);
            }

            OdfPackage.CheckClaimedLengths(zip, _limit);
            long total = 0;
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                if (entry.FullName.EndsWith('/'))
                {
                    continue;
                }

                if (entry.Length > 1024 * 1024 && entry.CompressedLength > 0 && (double)entry.Length / entry.CompressedLength > OdfPackage.MaxCompressionRatio)
                {
                    throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), (long)(entry.CompressedLength * OdfPackage.MaxCompressionRatio), entry.Length);
                }

                byte[] bytes = OdfPackage.ReadEntry(entry, _limit - total);
                total += bytes.Length;
                Budget.Charge(bytes.Length);
                files.TryAdd(OdfPackage.NormalizePath(entry.FullName), bytes);
            }
        }
        catch (InvalidDataException e)
        {
            throw Corrupt("the file is not a valid ZIP container: " + e.Message, e);
        }

        foreach ((string name, byte[] bytes) in files)
        {
            if (name.StartsWith("color/", StringComparison.Ordinal) || name.StartsWith("metadata/", StringComparison.Ordinal))
            {
                ZipFiles[name] = bytes;
            }
        }

        if (files.TryGetValue("content/riffData.cdr", out byte[]? riff))
        {
            return riff;
        }

        if (!files.TryGetValue("content/root.dat", out byte[]? root))
        {
            throw Corrupt("the ZIP container holds neither content/riffData.cdr nor content/root.dat.");
        }

        if (files.TryGetValue("content/dataFileList.dat", out byte[]? list))
        {
            foreach (string line in Encoding.Latin1.GetString(list).Split('\n'))
            {
                string name = line.TrimEnd('\r');
                if (name.Length == 0 && _streams.Count > 0)
                {
                    continue;
                }

                _streams.Add(files.TryGetValue("content/data/" + name, out byte[]? stream) ? stream : []);
            }
        }

        return root;
    }

    /// <summary>Parses the chunks between two offsets into a list's children.</summary>
    private void Parse(ReadOnlyMemory<byte> buffer, int start, int end, CdrNode parent, uint[]? blocks, int depth)
    {
        if (depth > MaxDepth)
        {
            _report.Warn("Cdr.TooDeep", $"Lists nested deeper than {MaxDepth} levels are left out.");
            return;
        }

        ReadOnlySpan<byte> span = buffer.Span;
        int position = start;
        while (true)
        {
            // Zero bytes may pad chunks to even offsets.
            while (position < end && span[position] == 0)
            {
                position++;
            }

            if (end - position < 8)
            {
                return;
            }

            string id = Encoding.Latin1.GetString(span.Slice(position, 4));
            long length = BinaryPrimitives.ReadUInt32LittleEndian(span[(position + 4)..]);
            if (blocks is not null && length < blocks.Length)
            {
                length = blocks[length];
            }

            int data = position + 8;
            if (length > end - data)
            {
                _report.Warn("Cdr.Truncated", "The file ends inside a chunk; the chunk is read as far as it goes.");
                length = end - data;
            }

            if (++_nodes > MaxNodes)
            {
                throw new LimitExceededException("MaxElements", MaxNodes, _nodes);
            }

            int next = data + (int)length;
            if (id is "RIFF" or "LIST" && length >= 4)
            {
                string type = Encoding.Latin1.GetString(span.Slice(data, 4));
                CdrNode list = new(id, type, buffer.Slice(data + 4, (int)length - 4));
                parent.Children.Add(list);
                if (type == "cmpr")
                {
                    Inflate(list, depth);
                }
                else if (type is not "stlt" || Version < 700)
                {
                    Parse(buffer, data + 4, next, list, blocks, depth + 1);
                }
            }
            else
            {
                CdrNode record = new(id, null, buffer.Slice(data, (int)length));
                if (length == 16 && _streams.Count > 0 && Redirected.Contains(id))
                {
                    record.Data = Redirect(record.Data.Span);
                }

                parent.Children.Add(record);
            }

            position = next;
        }
    }

    /// <summary>The bytes a redirected record of an X6 or later file points to in a data stream (cdr-format-note.md, 1.4).</summary>
    private ReadOnlyMemory<byte> Redirect(ReadOnlySpan<byte> pointer)
    {
        uint stream = BinaryPrimitives.ReadUInt32LittleEndian(pointer);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(pointer[4..]);
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(pointer[8..]);
        if (stream == 0xFFFFFFFF)
        {
            return pointer.Slice(8, (int)Math.Min(length, 8)).ToArray();
        }

        if (stream >= _streams.Count)
        {
            _report.Warn("Cdr.StreamMissing", "A record points into a data stream the file does not have; it is left out.");
            return ReadOnlyMemory<byte>.Empty;
        }

        byte[] bytes = _streams[(int)stream];
        if (offset > bytes.Length || length > bytes.Length - offset)
        {
            _report.Warn("Cdr.StreamMissing", "A record points past the end of its data stream; it is read as far as it goes.");
            return offset > bytes.Length ? ReadOnlyMemory<byte>.Empty : bytes.AsMemory((int)offset);
        }

        return bytes.AsMemory((int)offset, (int)length);
    }

    /// <summary>
    /// A compressed list (<c>cmpr</c>, cdr-format-note.md, 1.2): two zlib streams, the children and a table of block lengths
    /// that every chunk length inside stands for when it is smaller than the table.
    /// </summary>
    private void Inflate(CdrNode list, int depth)
    {
        ReadOnlySpan<byte> span = list.Data.Span;
        if (span.Length < 24)
        {
            _report.Warn("Cdr.CompressedSkipped", "A compressed list too short for its header is left out.");
            return;
        }

        uint size = BinaryPrimitives.ReadUInt32LittleEndian(span);
        if (size > span.Length - 24)
        {
            _report.Warn("Cdr.CompressedSkipped", "A compressed list's data runs past its end; it is left out.");
            return;
        }

        byte[]? children = Unzlib(list.Data.Slice(24, (int)size));
        byte[]? table = Unzlib(list.Data[(24 + (int)size)..]);
        if (children is null || table is null)
        {
            _report.Warn("Cdr.CompressedSkipped", "A compressed list would not inflate; it is left out.");
            return;
        }

        uint[] blocks = new uint[table.Length / 4];
        for (int i = 0; i < blocks.Length; i++)
        {
            blocks[i] = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(i * 4));
        }

        Parse(children, 0, children.Length, list, blocks, depth + 1);
    }

    /// <summary>Inflates a zlib stream within the file's limit, or returns null when it is broken.</summary>
    private byte[]? Unzlib(ReadOnlyMemory<byte> data)
    {
        try
        {
            using ZLibStream inflate = new(new MemoryStream(data.ToArray(), writable: false), CompressionMode.Decompress);
            using MemoryStream output = new();
            byte[] chunk = new byte[65536];
            int read;
            while ((read = inflate.Read(chunk)) > 0)
            {
                if (output.Length + read > _limit)
                {
                    throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), _limit, output.Length + read);
                }

                // Every list's inflated bytes are kept, so they count together.
                Budget.Charge(read);
                output.Write(chunk, 0, read);
            }

            return output.ToArray();
        }
        catch (InvalidDataException)
        {
            return null;
        }
        catch (IOException)
        {
            // ZLibStream reports some broken streams as a plain IOException (ZLibException).
            return null;
        }
    }
}
