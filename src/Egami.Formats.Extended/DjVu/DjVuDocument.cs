using System.Buffers.Binary;
using System.Text;

namespace Egami.Formats.Extended.DjVu;

/// <summary>Bytes a DjVu document is read from at offsets: the input itself, or a whole file in memory.</summary>
internal abstract class DjVuBytes
{
    public abstract long Length { get; }

    /// <summary>Reads exactly <paramref name="destination"/>.Length bytes at <paramref name="offset"/>, or returns false.</summary>
    public abstract bool TryRead(long offset, Span<byte> destination);

    public sealed class Memory(byte[] data, int length) : DjVuBytes
    {
        public override long Length => length;

        public override bool TryRead(long offset, Span<byte> destination)
        {
            if (offset < 0 || offset > length - destination.Length)
            {
                return false;
            }

            data.AsSpan((int)offset, destination.Length).CopyTo(destination);
            return true;
        }
    }

    /// <summary>
    /// A file beside an indirect document's index, read at offsets when a chunk is asked for: nothing of it is kept in memory,
    /// so a directory that names many files (or one file many times) holds no more than their paths.
    /// </summary>
    public sealed class File(string path, long length) : DjVuBytes
    {
        public override long Length => length;

        public override bool TryRead(long offset, Span<byte> destination)
        {
            if (offset < 0 || offset > length - destination.Length)
            {
                return false;
            }

            try
            {
                using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
                if (file.Length != length)
                {
                    return false;
                }

                file.Position = offset;
                file.ReadExactly(destination);
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    public sealed class Seekable(EgamiInput input) : DjVuBytes
    {
        public override long Length { get; } = input.Length ?? 0;

        public override bool TryRead(long offset, Span<byte> destination) => input.TryReadAt(offset, destination);
    }
}

/// <summary>One IFF chunk: its id and where its data lies.</summary>
internal readonly record struct DjVuChunk(string Id, long Offset, int Length);

/// <summary>
/// A component file of a DjVu document (a FORM:DJVU page, a FORM:DJVI of shared data or a FORM:THUM of thumbnails): the bytes
/// it lies in and where its FORM chunk starts there.
/// </summary>
internal sealed class DjVuComponent(DjVuBytes bytes, long offset, string id, DjVuListing? listing = null)
{
    public DjVuBytes Bytes { get; } = bytes;

    public long Offset { get; } = offset;

    public string Id { get; } = id;

    /// <summary>Gets the chunk list, one for all the components of a directory that lie at the same place.</summary>
    public DjVuListing Listing { get; } = listing ?? new DjVuListing();

    /// <summary>Whether the component or a shared file it includes has annotations: 0 not yet known, 1 no, 2 yes.</summary>
    public int Annotated { get; set; }


    /// <summary>
    /// Lists the chunks inside the component's FORM (DjVu v3 specification, 8.2.1), and its secondary id. The list is kept and
    /// given again on the next call (every page lists the shared file it includes): callers must not change it.
    /// </summary>
    public List<DjVuChunk> Chunks(out string form)
    {
        if (Volatile.Read(ref Listing.Chunks) is { } kept)
        {
            form = Listing.Form;
            return kept;
        }

        List<DjVuChunk> chunks = List(out form);
        Listing.Keep(chunks, form);
        return chunks;
    }

    /// <summary>Returns a chunk or form id as a string: the ids DjVu defines without allocating, any other as read.</summary>
    private static string ChunkId(ReadOnlySpan<byte> id)
    {
        return id switch
        {
            [(byte)'I', (byte)'N', (byte)'F', (byte)'O'] => "INFO",
            [(byte)'I', (byte)'N', (byte)'C', (byte)'L'] => "INCL",
            [(byte)'S', (byte)'j', (byte)'b', (byte)'z'] => "Sjbz",
            [(byte)'S', (byte)'m', (byte)'m', (byte)'r'] => "Smmr",
            [(byte)'D', (byte)'j', (byte)'b', (byte)'z'] => "Djbz",
            [(byte)'B', (byte)'G', (byte)'4', (byte)'4'] => "BG44",
            [(byte)'F', (byte)'G', (byte)'4', (byte)'4'] => "FG44",
            [(byte)'F', (byte)'G', (byte)'b', (byte)'z'] => "FGbz",
            [(byte)'B', (byte)'G', (byte)'j', (byte)'p'] => "BGjp",
            [(byte)'F', (byte)'G', (byte)'j', (byte)'p'] => "FGjp",
            [(byte)'B', (byte)'G', (byte)'2', (byte)'k'] => "BG2k",
            [(byte)'F', (byte)'G', (byte)'2', (byte)'k'] => "FG2k",
            [(byte)'T', (byte)'H', (byte)'4', (byte)'4'] => "TH44",
            [(byte)'A', (byte)'N', (byte)'T', (byte)'a'] => "ANTa",
            [(byte)'A', (byte)'N', (byte)'T', (byte)'z'] => "ANTz",
            [(byte)'T', (byte)'X', (byte)'T', (byte)'a'] => "TXTa",
            [(byte)'T', (byte)'X', (byte)'T', (byte)'z'] => "TXTz",
            [(byte)'P', (byte)'M', (byte)'4', (byte)'4'] => "PM44",
            [(byte)'B', (byte)'M', (byte)'4', (byte)'4'] => "BM44",
            [(byte)'D', (byte)'J', (byte)'V', (byte)'U'] => "DJVU",
            [(byte)'D', (byte)'J', (byte)'V', (byte)'I'] => "DJVI",
            [(byte)'D', (byte)'J', (byte)'V', (byte)'M'] => "DJVM",
            [(byte)'T', (byte)'H', (byte)'U', (byte)'M'] => "THUM",
            [(byte)'D', (byte)'I', (byte)'R', (byte)'M'] => "DIRM",
            [(byte)'N', (byte)'A', (byte)'V', (byte)'M'] => "NAVM",
            _ => Encoding.ASCII.GetString(id),
        };
    }

    private List<DjVuChunk> List(out string form)
    {
        Span<byte> header = stackalloc byte[12];
        if (!Bytes.TryRead(Offset, header) || !header[..4].SequenceEqual("FORM"u8))
        {
            throw new InvalidDataException($"Component {Id} does not start with a FORM chunk.");
        }

        form = ChunkId(header[8..12]);
        long end = Math.Min(Offset + 8 + BinaryPrimitives.ReadUInt32BigEndian(header[4..]), Bytes.Length);
        List<DjVuChunk> chunks = [];
        long at = Offset + 12;
        while (at + 8 <= end)
        {
            if (!Bytes.TryRead(at, header[..8]))
            {
                break;
            }

            uint length = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            string id = ChunkId(header[..4]);
            long available = end - at - 8;
            chunks.Add(new DjVuChunk(id, at + 8, (int)Math.Min(Math.Min(length, available), int.MaxValue)));
            if (length > available || chunks.Count > 100000)
            {
                break;
            }

            at += 8 + length + (length & 1);
        }

        return chunks;
    }

    /// <summary>Reads a chunk's data, checking the size against the load's memory budget.</summary>
    public byte[] Read(DjVuChunk chunk, EgamiInput input)
    {
        input.CheckMemory(chunk.Length);
        byte[] data = new byte[chunk.Length];
        if (!Bytes.TryRead(chunk.Offset, data))
        {
            throw new InvalidDataException($"Chunk {chunk.Id} of component {Id} is cut short.");
        }

        return data;
    }
}

/// <summary>The chunks of one FORM, listed once and kept.</summary>
internal sealed class DjVuListing(DjVuListingTally? tally = null)
{
    public List<DjVuChunk>? Chunks;

    public string Form { get; private set; } = string.Empty;

    /// <summary>Keeps a list, counting it with the document's other lists.</summary>
    public void Keep(List<DjVuChunk> chunks, string form)
    {
        tally?.Add(chunks.Count);
        Form = form;
        Volatile.Write(ref Chunks, chunks);
    }
}

/// <summary>The chunk lists a document keeps, together checked against <see cref="SafetyLimits.MaxTotalBytes"/>.</summary>
internal sealed class DjVuListingTally(EgamiInput input)
{
    // A chunk record, its place in the list's array and the id string of a chunk DjVu does not define.
    private const int BytesPerChunk = 64;
    private long _chunks;

    public void Add(int chunks) => input.CheckMemory(Interlocked.Add(ref _chunks, chunks) * BytesPerChunk);
}

/// <summary>
/// A DjVu document: a single page (FORM:DJVU), or a multi-page one (FORM:DJVM) whose DIRM directory lists its component files,
/// bundled in the same file or, for an indirect document, each in a file of its own beside the index.
/// </summary>
internal class DjVuDocument
{
    private const int MaxComponents = 65535;
    private readonly Dictionary<string, DjVuComponent> _components = new(StringComparer.Ordinal);

    // An indirect document's files by name, opened once however many directory entries name them; null for one that is missing.
    private readonly Dictionary<string, (DjVuBytes Bytes, long Start)?> _files = new(StringComparer.Ordinal);

    // One chunk list for each place a directory entry points at, however many entries point there.
    private readonly Dictionary<(DjVuBytes Bytes, long Offset), DjVuListing> _listings = [];
    private DjVuListingTally? _tally;
    private Dictionary<string, int>? _pageIds;

    private protected DjVuDocument()
    {
    }

    /// <summary>Gets the pages, in order.</summary>
    public List<DjVuComponent> Pages { get; } = [];

    /// <summary>Gets the names of an indirect document's component files that could not be read, or are missing.</summary>
    public List<string> Missing { get; } = [];

    /// <summary>Gets whether the document was opened from a file, so an indirect document's files can be looked for beside it.</summary>
    public bool FromFile { get; private set; }

    /// <summary>
    /// Gets the thumbnail files (FORM:THUM, 8.3.1.4), each with the page its first TH44 chunk shows: a thumbnail file holds the
    /// thumbnails of the pages after it in the directory.
    /// </summary>
    public List<(DjVuComponent Thumbnails, int FirstPage)> Thumbnails { get; } = [];

    /// <summary>Gets problems a lenient read noted while reading the directory.</summary>
    public List<string> Problems { get; } = [];


    /// <summary>Returns the component with the id, or null.</summary>
    public DjVuComponent? Find(string id) => _components.GetValueOrDefault(id);

    /// <summary>Returns the first page with the id, from 0, or null.</summary>
    public int? PageWithId(string id)
    {
        Dictionary<string, int> pages = _pageIds ??= IndexPages(static page => page.Id);
        return pages.TryGetValue(id, out int index) ? index : null;
    }

    private protected Dictionary<string, int> IndexPages(Func<DjVuComponent, string?> name)
    {
        Dictionary<string, int> index = new(Pages.Count, StringComparer.Ordinal);
        for (int i = 0; i < Pages.Count; i++)
        {
            if (name(Pages[i]) is string key)
            {
                index.TryAdd(key, i);
            }
        }

        return index;
    }

    private DjVuComponent Component(DjVuBytes bytes, long offset, string id)
    {
        if (!_listings.TryGetValue((bytes, offset), out DjVuListing? listing))
        {
            listing = new DjVuListing(_tally);
            _listings.Add((bytes, offset), listing);
        }

        return new DjVuComponent(bytes, offset, id, listing);
    }

    /// <summary>Returns the component with the id, or null, without making a string of it.</summary>
    public DjVuComponent? Find(ReadOnlySpan<char> id) => _components.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(id, out DjVuComponent? component) ? component : null;

    /// <summary>
    /// Returns whether the signature is a DjVu document Egami reads: "AT&amp;T", then a FORM:DJVU or FORM:DJVM, or a FORM:PM44
    /// or FORM:BM44 photo (an IW44 image on its own).
    /// </summary>
    public static bool Matches(ReadOnlySpan<byte> header)
    {
        if (header.Length < 16 || !header[..8].SequenceEqual("AT&TFORM"u8))
        {
            return false;
        }

        ReadOnlySpan<byte> form = header[12..16];
        return form.SequenceEqual("DJVU"u8) || form.SequenceEqual("DJVM"u8) || form.SequenceEqual("PM44"u8) || form.SequenceEqual("BM44"u8);
    }

    /// <summary>Opens the document the input holds, reading the directory but no page.</summary>
    public static DjVuDocument Open(EgamiInput input, bool book = false)
    {
        DjVuBytes bytes;
        if (input.Length is long)
        {
            bytes = new DjVuBytes.Seekable(input);
        }
        else
        {
            byte[] data = InputData.ReadToEnd(input, long.MaxValue, out int length);
            bytes = new DjVuBytes.Memory(data, length);
        }

        Span<byte> header = stackalloc byte[16];
        if (!bytes.TryRead(0, header) || !Matches(header))
        {
            throw new InvalidDataException("The data is not a DjVu document: it does not start with AT&T and a FORM:DJVU, FORM:DJVM, FORM:PM44 or FORM:BM44 chunk.");
        }

        DjVuDocument document = book ? new DjVuBookDocument() : new DjVuDocument();
        DjVuComponent top = new(bytes, 4, "");
        if (!header[12..16].SequenceEqual("DJVM"u8))
        {
            document.Pages.Add(top);
            return document;
        }

        List<DjVuChunk> chunks = top.Chunks(out _);
        if (chunks.Count == 0 || chunks[0].Id != "DIRM")
        {
            throw new InvalidDataException("The multi-page DjVu document does not start with its DIRM directory.");
        }

        document.FromFile = input.FilePath is not null;
        document._tally = new DjVuListingTally(input);
        document.ReadDirectory(top, chunks[0], input);
        if (document is DjVuBookDocument structure && chunks.FindIndex(c => c.Id == "NAVM") is int navm and >= 0)
        {
            structure.Navigation = (top, chunks[navm]);
        }
        return document;
    }

    /// <summary>Reads the DIRM chunk (8.3.2): flags and count, bundled offsets, then the BZZ-coded sizes, flags and ids.</summary>
    private void ReadDirectory(DjVuComponent top, DjVuChunk dirm, EgamiInput input)
    {
        byte[] data = top.Read(dirm, input);
        if (data.Length < 3)
        {
            throw new InvalidDataException("The DIRM directory is cut short.");
        }

        bool bundled = (data[0] & 0x80) != 0;
        int count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(1));
        int at = 3;
        if (count == 0 || count > MaxComponents)
        {
            throw new InvalidDataException("The DIRM directory lists no component file.");
        }

        long[] offsets = new long[count];
        if (bundled)
        {
            if (data.Length < 3 + (4L * count))
            {
                throw new InvalidDataException($"The DIRM directory lists {count} files but holds fewer offsets.");
            }

            for (int i = 0; i < count; i++)
            {
                offsets[i] = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at + (4 * i)));
            }

            at += 4 * count;
        }

        byte[]? table = Bzz.Decode(data, at, data.Length - at, (count * 4L) + (count * 3L * 1024), input, out byte[] partial, out string? problem);
        table ??= partial;
        if (problem is not null)
        {
            Problems.Add($"The DIRM directory's names are damaged: {problem}");
        }

        // Sizes (three bytes each), flags (one each), then the ids, with names and titles where the flags say.
        int sizesEnd = 3 * count;
        if (table.Length < sizesEnd + count)
        {
            throw new InvalidDataException("The DIRM directory's file list is cut short.");
        }

        int text = sizesEnd + count;
        for (int i = 0; i < count; i++)
        {
            byte flags = table[sizesEnd + i];
            string? id = Text(table, ref text);
            string? name = (flags & 0x80) != 0 ? Text(table, ref text) : null;
            string? title = (flags & 0x40) != 0 ? Text(table, ref text) : null;

            if (id is null)
            {
                throw new InvalidDataException("The DIRM directory's file list is cut short.");
            }

            DjVuComponent? component = bundled ? Bundled(top.Bytes, offsets[i], id) : Indirect(input, name ?? id, id);
            if (component is null)
            {
                // A bundled file's bad offset is a problem the directory notes, and the page is left out; an indirect file's
                // missing page keeps its place, so the page numbers stay those of the document, and fails when it is read.
                if (!bundled)
                {
                    Missing.Add(name ?? id);
                    if ((flags & 0x3F) == 1)
                    {
                        Pages.Add(new DjVuComponent(new DjVuBytes.Memory([], 0), 0, id));
                    }
                }

                continue;
            }

            if (!string.IsNullOrEmpty(title) && this is DjVuBookDocument titled)
            {
                titled.Titles[component] = title;
            }

            _components.TryAdd(id, component);
            if ((flags & 0x3F) == 1)
            {
                Pages.Add(component);
            }
            else if ((flags & 0x3F) == 2)
            {
                Thumbnails.Add((component, Pages.Count));
            }
        }
    }

    private DjVuComponent? Bundled(DjVuBytes bytes, long offset, string id)
    {
        Span<byte> form = stackalloc byte[4];
        if (offset < 16 || !bytes.TryRead(offset, form) || !form.SequenceEqual("FORM"u8))
        {
            Problems.Add($"The DIRM offset of component {id} ({offset}) does not point at a FORM chunk.");
            return null;
        }

        return Component(bytes, offset, id);
    }

    /// <summary>
    /// Finds an indirect document's component file, which must lie in the index file's own folder. Only its first bytes are
    /// read here, to see that it is a FORM; its chunks are read from the file when a page asks for them.
    /// </summary>
    private DjVuComponent? Indirect(EgamiInput input, string name, string id)
    {
        if (!_files.TryGetValue(name, out (DjVuBytes Bytes, long Start)? file))
        {
            file = OpenIndirect(input, name);
            _files[name] = file;
        }

        return file is (DjVuBytes bytes, long start) ? Component(bytes, start, id) : null;
    }

    private static (DjVuBytes Bytes, long Start)? OpenIndirect(EgamiInput input, string name)
    {
        if (input.FilePath is not string index || Path.GetDirectoryName(Path.GetFullPath(index)) is not string folder
            || name.Length == 0 || Path.GetFileName(name) != name || name is "." or "..")
        {
            return null;
        }

        string path = Path.Combine(folder, name);
        try
        {
            using FileStream file = System.IO.File.OpenRead(path);
            if (file.Length < 16)
            {
                return null;
            }

            Span<byte> head = stackalloc byte[8];
            file.ReadExactly(head);
            int start = head[..4].SequenceEqual("AT&T"u8) ? 4 : 0;
            return head.Slice(start, 4).SequenceEqual("FORM"u8) ? (new DjVuBytes.File(path, file.Length), start) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reads a zero-terminated UTF-8 string, or returns null when the table ends first.</summary>
    private static string? Text(byte[] table, ref int at)
    {
        if (at >= table.Length)
        {
            return null;
        }

        int end = Array.IndexOf(table, (byte)0, at);
        if (end < 0)
        {
            end = table.Length;
        }

        string text = Encoding.UTF8.GetString(table, at, end - at);
        at = end + 1;
        return text;
    }
}

/// <summary>
/// A DjVu document opened for <see cref="DjVuBook"/>: with the pages' titles and the bookmarks' chunk, which a load does not
/// need and so does not keep.
/// </summary>
internal sealed class DjVuBookDocument : DjVuDocument
{
    /// <summary>Gets the titles the directory gives components.</summary>
    public Dictionary<DjVuComponent, string> Titles { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Gets or sets the document's NAVM chunk (its bookmarks) and the component holding it, or null for a document without one.</summary>
    public (DjVuComponent Owner, DjVuChunk Chunk)? Navigation { get; set; }

    /// <summary>Returns the title the directory gives a component, or null.</summary>
    public string? Title(DjVuComponent component) => Titles.GetValueOrDefault(component);

    /// <summary>Returns the first page with the title, from 0, or null.</summary>
    public int? PageWithTitle(string title)
    {
        Dictionary<string, int> pages = _pageTitles ??= IndexPages(Title);
        return pages.TryGetValue(title, out int index) ? index : null;
    }

    private Dictionary<string, int>? _pageTitles;
}
