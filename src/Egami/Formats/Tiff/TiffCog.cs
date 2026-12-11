using System.Buffers.Binary;
using System.Text;

using Egami.Operations;
using Egami.Pixels;

namespace Egami.Formats.Tiff;

/// <summary>
/// What every Cloud Optimized GeoTIFF shares: the tile size, the overview sizes and GDAL's structural metadata, the "ghost area"
/// GDAL's COG driver writes right after the header (documented with that driver).
/// </summary>
internal static class TiffCog
{
    /// <summary>The side of a COG's tiles unless the options say otherwise, as GDAL's COG driver's default.</summary>
    public const int DefaultTileSize = 512;

    /// <summary>The first line of the ghost area, up to the six digits of its size.</summary>
    public const string SizeKey = "GDAL_STRUCTURAL_METADATA_SIZE=";

    /// <summary>The ghost area's lines after the first: every one the writer keeps to, ending in a space as GDAL's does.</summary>
    private const string Structure = "LAYOUT=IFDS_BEFORE_DATA\nBLOCK_ORDER=ROW_MAJOR\nBLOCK_LEADER=SIZE_AS_UINT4\nBLOCK_TRAILER=LAST_4_BYTES_REPEATED\nKNOWN_INCOMPATIBLE_EDITION=NO\n ";

    /// <summary>Gets the ghost area: a 43-byte line giving the size of the rest, then the rest.</summary>
    public static byte[] Ghost { get; } = Encoding.ASCII.GetBytes($"{SizeKey}{Structure.Length:D6} bytes\n{Structure}");

    /// <summary>
    /// Returns the overviews' sizes, largest first: each half the one before, rounded down as GDAL's COG driver does (never below
    /// 1), until both sides fit in a tile, or <paramref name="count"/> of them; never past 1 × 1.
    /// </summary>
    public static List<(int Width, int Height)> Overviews(int width, int height, int tile, int? count)
    {
        List<(int, int)> sizes = [];
        while (count is int wanted ? sizes.Count < wanted : width > tile || height > tile)
        {
            if (width == 1 && height == 1)
            {
                break;
            }

            width = Math.Max(1, width / 2);
            height = Math.Max(1, height / 2);
            sizes.Add((width, height));
        }

        return sizes;
    }
}

/// <summary>
/// Writes a Cloud Optimized GeoTIFF from rows: the full image's rows are stored and tiled as a plain TIFF's are, and each also
/// feeds a cascade of 2:1 reducers, one per overview, whose rows are tiled in turn. Compressed tiles wait in a
/// <see cref="TiffTileStore"/>; once the last row is in, every IFD, offset array and tile has a known place, and the file is
/// written front to back in GDAL's COG layout without patching anything.
/// </summary>
internal sealed class TiffCogEncoder<TPixel> : RowEncoder<TPixel>
    where TPixel : unmanaged, IPixelType<TPixel>
{
    private readonly Stream _output;
    private readonly TiffWriterOptions _options;
    private readonly bool _bigEndian;
    private readonly TiffTileStore _store;
    private readonly List<TiffPageEncoder<TPixel>> _levels = [];
    private bool _completed;

    /// <summary>
    /// Starts the file. <paramref name="plan"/> gives the stored samples when the caller writes them itself with
    /// <see cref="WriteStored"/>, as WriteBands does.
    /// </summary>
    public TiffCogEncoder(Stream output, EncodeStart<TPixel> start, TiffPlan? plan = null)
    {
        _output = output;
        _options = start.Options as TiffWriterOptions ?? TiffWriterOptions.Default;
        _bigEndian = TiffPlan.BigEndianFor(start.Metadata, start.Options);
        _store = new TiffTileStore(_options.SpillBytes, _options.SpillDirectory);
        TiffOutput detached = TiffOutput.Detached(_bigEndian);
        try
        {
            TiffPageEncoder<TPixel> full = new(detached, start, pageIndex: 0, pageCount: 1, ownsFile: false, plan, _store) { ZeroPadding = true };
            _levels.Add(full);
            TiffPlan stored = full.Plan;
            ResampleFilter filter = _options.OverviewFilter ?? ResampleFilter.Bicubic;

            // With ParallelCompression the overviews are filtered on several threads too, as their tiles are compressed.
            int parallelism = _options.ParallelCompression ? start.Context.MaxParallelism : 1;
            foreach ((int width, int height) in TiffCog.Overviews(start.Width, start.Height, stored.TileSize, _options.OverviewCount))
            {
                TiffPageEncoder<TPixel> above = _levels[^1];
                EncodeStart<TPixel> level = new(width, height, start.Metadata, start.Options, start.Context, null, seekable: false);
                TiffPageEncoder<TPixel> encoder = new(detached, level, pageIndex: 0, pageCount: 1, ownsFile: false, stored, _store) { ZeroPadding = true };
                _levels.Add(encoder);
                above.Next = new TiffOverviewReducer(stored, above.Width, above.Height, width, height, filter, encoder, start.Metadata.GeoReference?.NoData, parallelism);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public override void WriteRow(ReadOnlySpan<TPixel> row) => _levels[0].WriteRow(row);

    /// <summary>Writes a row of the full image already in the stored form; see <see cref="TiffPageEncoder{TPixel}.WriteStored"/>.</summary>
    public void WriteStored(ReadOnlySpan<byte> row) => _levels[0].WriteStored(row);

    public override void Complete()
    {
        if (_completed)
        {
            return;
        }

        // Every overview's last row came with the full image's last row, so each level is whole in turn.
        foreach (TiffPageEncoder<TPixel> level in _levels)
        {
            level.Complete();
        }

        _completed = true;
        bool big = _options.Layout == TiffLayout.Big;
        Placement place = Place(big);
        if (!big && place.End > uint.MaxValue)
        {
            big = true;
            place = Place(big);
        }

        using TiffOutput file = TiffOutput.Direct(_output, _bigEndian, big, place.Ifds[0]);
        file.Write(TiffCog.Ghost);

        // The full image's EXIF, GPS and Interoperability sub-IFDs are built with its IFD but go after every IFD, as GDAL's
        // layout keeps the main IFD straight after the ghost area.
        using MemoryStream held = new();
        using TiffOutput subs = TiffOutput.Part(held, _bigEndian, big, place.SubIfds);
        for (int i = 0; i < _levels.Count; i++)
        {
            TiffIfdWriter ifd = Ifd(file, subs, i, place);
            file.Align();
            Expect(file, place.Ifds[i]);
            ifd.Write(link: false, next: i + 1 < _levels.Count ? place.Ifds[i + 1] : 0);
        }

        file.Align();
        Expect(file, place.SubIfds);
        file.Write(held.GetBuffer().AsSpan(0, (int)held.Length));
        file.Align();
        int size = big ? 8 : 4;
        byte[] array = [];
        for (int i = 0; i < _levels.Count; i++)
        {
            if (place.OffsetArrays[i] < 0)
            {
                continue;
            }

            int count = _levels[i].Units.Length;
            if (array.Length < count * size)
            {
                array = new byte[count * size];
            }

            Expect(file, place.OffsetArrays[i]);
            file.Write(Values(file, place.Tiles[i], array.AsSpan(0, count * size)));
            file.Write(Values(file, _levels[i].UnitBytes, array.AsSpan(0, count * size)));
        }

        // The smallest overview's tiles first, the full image's last, each in row order: its byte count before it (GDAL's
        // leader, always little-endian) and its last four bytes after it (the trailer), neither counted in TileByteCounts.
        Span<byte> four = stackalloc byte[4];
        for (int i = _levels.Count - 1; i >= 0; i--)
        {
            ReadOnlySpan<ulong> units = _levels[i].Units;
            for (int t = 0; t < units.Length; t++)
            {
                ReadOnlySpan<byte> tile = _store.Get((int)units[t]);
                BinaryPrimitives.WriteUInt32LittleEndian(four, (uint)tile.Length);
                file.Write(four);
                Expect(file, (long)place.Tiles[i][t]);
                file.Write(tile);
                four.Clear();
                tile[Math.Max(0, tile.Length - 4)..].CopyTo(four[Math.Max(0, 4 - tile.Length)..]);
                file.Write(four);
            }
        }

        Expect(file, place.End);
    }

    /// <summary>Returns integers in the file's byte order and offset size.</summary>
    private static ReadOnlySpan<byte> Values(TiffOutput file, ReadOnlySpan<ulong> values, Span<byte> target)
    {
        int size = file.Big ? 8 : 4;
        for (int i = 0; i < values.Length; i++)
        {
            if (file.Big)
            {
                file.Put64(target[(i * size)..], values[i]);
            }
            else
            {
                file.Put32(target[(i * size)..], checked((uint)values[i]));
            }
        }

        return target;
    }

    private static void Expect(TiffOutput file, long position)
    {
        if (file.Position != position)
        {
            throw new InvalidOperationException($"TIFF: a Cloud Optimized GeoTIFF's part was placed at {position} but lands at {file.Position}.");
        }
    }

    /// <summary>
    /// Builds level <paramref name="index"/>'s IFD for <paramref name="file"/>: its tags, and its tile offsets and byte counts,
    /// inline or pointing at the arrays after every IFD. Without a placement the tile values are placeholders, for measuring.
    /// </summary>
    private TiffIfdWriter Ifd(TiffOutput file, TiffOutput subs, int index, Placement? place)
    {
        TiffPageEncoder<TPixel> level = _levels[index];
        TiffIfdWriter ifd = new(file, subs);
        level.AddTags(ifd, reduced: index > 0);
        int type = file.Big ? 16 : 4;
        int count = level.Units.Length;
        if (count * (file.Big ? 8 : 4) > (file.Big ? 8 : 4))
        {
            ifd.AddExternal(TiffTags.TileOffsets, type, count, place?.OffsetArrays[index] ?? 0);
            ifd.AddExternal(TiffTags.TileByteCounts, type, count, (place?.OffsetArrays[index] ?? 0) + ((long)count * (file.Big ? 8 : 4)));
        }
        else
        {
            ifd.Add(TiffTags.TileOffsets, type, place?.Tiles[index] ?? new ulong[count]);
            ifd.Add(TiffTags.TileByteCounts, type, level.UnitBytes.ToArray());
        }

        return ifd;
    }

    /// <summary>
    /// Places every part of the file: IFDs, then the full image's EXIF, GPS and Interoperability sub-IFDs, then the tile arrays,
    /// then the tiles, smallest level first. The sub-IFDs are measured by building them into a detached part counted from an
    /// aligned zero, so they and their alignment take as many bytes as they do from their aligned place in the file.
    /// </summary>
    private Placement Place(bool big)
    {
        TiffOutput sizing = TiffOutput.Detached(_bigEndian, big);
        TiffOutput subs = TiffOutput.Part(Stream.Null, _bigEndian, big, 0);
        int unit = big ? 8 : 2;
        int size = big ? 8 : 4;
        int n = _levels.Count;
        long[] ifds = new long[n];
        long[] arrays = new long[n];
        ulong[][] tiles = new ulong[n][];
        long at = (big ? 16 : 8) + TiffCog.Ghost.Length;
        for (int i = 0; i < n; i++)
        {
            at = Up(at, unit);
            ifds[i] = at;
            at += Ifd(sizing, subs, i, null).Size();
        }

        long subIfds = Up(at, unit);
        at = Up(subIfds + subs.Position, unit);
        for (int i = 0; i < n; i++)
        {
            int count = _levels[i].Units.Length;
            arrays[i] = count * size > size ? at : -1;
            at += count * size > size ? 2L * count * size : 0;
        }

        for (int i = n - 1; i >= 0; i--)
        {
            ReadOnlySpan<ulong> bytes = _levels[i].UnitBytes;
            tiles[i] = new ulong[bytes.Length];
            for (int t = 0; t < bytes.Length; t++)
            {
                at += 4;
                tiles[i][t] = (ulong)at;
                at += (long)bytes[t] + 4;
            }
        }

        return new Placement(ifds, subIfds, arrays, tiles, at);

        static long Up(long value, int unit) => (value + unit - 1) / unit * unit;
    }

    protected override void Dispose(bool disposing)
    {
        foreach (TiffPageEncoder<TPixel> level in _levels)
        {
            level.Dispose();
        }

        _store.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>
    /// Where each part of the file goes: each level's IFD, the full image's sub-IFDs, each level's tile arrays (-1 when inline)
    /// and its tiles, and the end.
    /// </summary>
    private sealed record Placement(long[] Ifds, long SubIfds, long[] OffsetArrays, ulong[][] Tiles, long End);
}

/// <summary>
/// Holds compressed tiles until a Cloud Optimized GeoTIFF's layout is known: packed into large chunks in memory, so millions of
/// small tiles do not each cost an array, until they pass <c>spillBytes</c>; then every tile moves to a temporary file opened
/// with <see cref="FileOptions.DeleteOnClose"/>, so it goes when the store is disposed, or when the process ends however it ends.
/// </summary>
internal sealed class TiffTileStore : IDisposable
{
    private const int ChunkBytes = 4 << 20;
    private readonly long _spillBytes;
    private readonly string? _directory;
    private readonly List<byte[]> _chunks = [];

    // A tile in memory is at (chunk, offset); one in the file has chunk -1 and its offset in the file.
    private readonly List<(int Chunk, long Offset, int Length)> _tiles = [];
    private FileStream? _file;
    private byte[] _read = [];
    private bool _unflushed;
    private int _current = -1;
    private int _used;

    /// <summary>Starts a store that spills past <paramref name="spillBytes"/> into a file in <paramref name="directory"/> (the temp folder if null).</summary>
    public TiffTileStore(long spillBytes = long.MaxValue, string? directory = null)
    {
        _spillBytes = spillBytes;
        _directory = directory;
    }

    /// <summary>Gets the bytes held.</summary>
    public long Bytes { get; private set; }

    /// <summary>Gets whether the tiles are in a temporary file.</summary>
    public bool Spilled => _file is not null;

    /// <summary>Keeps a copy of <paramref name="data"/> and returns its index.</summary>
    public int Add(ReadOnlySpan<byte> data)
    {
        if (_file is null && Bytes + data.Length > _spillBytes)
        {
            Spill();
        }

        Bytes += data.Length;
        if (_file is not null)
        {
            _tiles.Add((-1, _file.Position, data.Length));
            _file.Write(data);
            _unflushed = true;
            return _tiles.Count - 1;
        }

        int chunk;
        int offset;
        if (data.Length > ChunkBytes / 4)
        {
            // A large tile gets an array of its own, so chunks are not left mostly empty.
            _chunks.Add(data.ToArray());
            (chunk, offset) = (_chunks.Count - 1, 0);
        }
        else
        {
            if (_current < 0 || _used + data.Length > ChunkBytes)
            {
                _chunks.Add(GC.AllocateUninitializedArray<byte>(ChunkBytes));
                _current = _chunks.Count - 1;
                _used = 0;
            }

            data.CopyTo(_chunks[_current].AsSpan(_used));
            (chunk, offset) = (_current, _used);
            _used += data.Length;
        }

        _tiles.Add((chunk, offset, data.Length));
        return _tiles.Count - 1;
    }

    /// <summary>Returns tile <paramref name="index"/>'s bytes, valid until the next call.</summary>
    public ReadOnlySpan<byte> Get(int index)
    {
        (int chunk, long offset, int length) = _tiles[index];
        if (chunk >= 0)
        {
            return _chunks[chunk].AsSpan((int)offset, length);
        }

        if (_unflushed)
        {
            _file!.Flush();
            _unflushed = false;
        }

        if (_read.Length < length)
        {
            _read = new byte[Math.Max(length, _read.Length * 2)];
        }

        Span<byte> target = _read.AsSpan(0, length);
        for (int done = 0; done < length;)
        {
            int read = RandomAccess.Read(_file!.SafeFileHandle, target[done..], offset + done);
            if (read == 0)
            {
                throw new IOException("TIFF: a Cloud Optimized GeoTIFF's temporary tile file ended early.");
            }

            done += read;
        }

        return target;
    }

    /// <summary>Moves every tile held so far to a new temporary file, in the order they came, and lets the chunks go.</summary>
    private void Spill()
    {
        string path = Path.Combine(_directory ?? Path.GetTempPath(), $"egami-cog-{Guid.NewGuid():N}.tmp");
        _file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose);
        for (int i = 0; i < _tiles.Count; i++)
        {
            (int chunk, long offset, int length) = _tiles[i];
            _tiles[i] = (-1, _file.Position, length);
            _file.Write(_chunks[chunk].AsSpan((int)offset, length));
        }

        _unflushed = true;
        _chunks.Clear();
        _current = -1;
    }

    public void Dispose()
    {
        _file?.Dispose();
        _file = null;
        _chunks.Clear();
        _tiles.Clear();
        _current = -1;
    }
}
