using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Egami.Formats.Av1;

/// <summary>The loop restoration of one unit: its type and its filter (section 5.11.58).</summary>
internal struct Av1RestorationUnit
{
    /// <summary>The unit's type: 0 none, 1 Wiener, 2 self-guided.</summary>
    internal int Type;

    /// <summary>The Wiener filter's vertical taps 0 to 2 (the rest mirror them).</summary>
    internal int V0, V1, V2;

    /// <summary>The Wiener filter's horizontal taps 0 to 2.</summary>
    internal int H0, H1, H2;

    /// <summary>The self-guided filter's parameter set.</summary>
    internal int SgrSet;

    /// <summary>The self-guided filter's projection weights.</summary>
    internal int Xqd0, Xqd1;
}

/// <summary>A plane's loop restoration units.</summary>
internal sealed class Av1RestorationPlane
{
    /// <summary>Gets or sets the frame's restoration type for the plane.</summary>
    internal Av1RestorationType Type { get; init; }

    /// <summary>Gets or sets the unit size, in samples.</summary>
    internal int UnitSize { get; init; }

    /// <summary>Gets or sets the number of unit columns.</summary>
    internal int HorzUnits { get; init; }

    /// <summary>Gets or sets the number of unit rows.</summary>
    internal int VertUnits { get; init; }

    /// <summary>Gets the units, row by row.</summary>
    internal Av1RestorationUnit[] Units { get; init; } = [];
}

/// <summary>
/// The state of one frame being decoded: the mode info grid the tiles fill in, the maps later stages read (segments, transform
/// sizes and types, CDEF indexes, loop restoration units) and the tile data of the frame's tile groups.
/// </summary>
internal sealed partial class Av1Frame
{
    /// <summary>Creates the state of a frame.</summary>
    /// <param name="header">The frame header.</param>
    /// <param name="formatName">The format name errors name.</param>
    /// <param name="reconstruct">Whether to reconstruct samples, or only parse.</param>
    /// <param name="compact">Whether an 8-bit frame keeps its samples as bytes; the encoder keeps 16-bit samples.</param>
    internal Av1Frame(Av1FrameHeader header, string formatName, bool reconstruct, bool compact = true)
    {
        Header = header;
        Sequence = header.Sequence;
        FormatName = formatName;
        Init(header, formatName, reconstruct, compact);
    }

    /// <summary>
    /// Makes the frame the state of a new frame, as the constructor does, keeping its arrays where they fit: a decoder that
    /// recycles frames (<see cref="Av1Stream.Recycle"/>) reuses one whose last frame no reference slot, output or worker holds.
    /// Every array is cleared or filled as a new one would be.
    /// </summary>
    internal void Reuse(Av1FrameHeader header, string formatName, bool reconstruct)
    {
        Header = header;
        Sequence = header.Sequence;
        FormatName = formatName;
        SavedContext = null;
        PreviousSegmentMap = null;
        MotionFieldStride = 0;
        Showable = false;
        TileDataDamaged = false;
        TemporalId = SpatialId = 0;
        Init(header, formatName, reconstruct, _compactWanted);
    }

    /// <summary>
    /// <see cref="Reuse"/> for a still picture decoded after another, as a grid's cells are: the frame-sized arrays and blocks are
    /// kept, but every sample is cleared and the tiles get new reconstructors, so nothing of the last picture can show in this one.
    /// </summary>
    internal void ReuseStill(Av1FrameHeader header, string formatName, bool reconstruct)
    {
        Reuse(header, formatName, reconstruct);
        _reconstructors = null;
        _spare = null;
        foreach (Array plane in Planes ?? [])
        {
            Array.Clear(plane);
        }
    }

    private void Init(Av1FrameHeader header, string formatName, bool reconstruct, bool compact)
    {
        // Whether bytes are wanted, not whether the last frame had them: a recycled 10-bit frame in a later 8-bit sequence
        // takes byte planes again.
        _compactWanted = compact;
        MiRows = header.MiRows;
        MiCols = header.MiCols;
        SbSize = Sequence.Use128x128Superblock ? Bs.B128x128 : Bs.B64x64;
        SbMiLog2 = Sequence.Use128x128Superblock ? 5 : 4;
        int cells = MiRows * MiCols;
        Grid = Fresh(Grid, cells);
        SegmentMap = Fresh(SegmentMap, cells);
        TxTypeMap = Fresh(TxTypeMap, cells);
        TxSizeMap = Fresh(TxSizeMap, cells);
        CdefStride = (MiCols + 15) >> 4;
        CdefIndex = Fresh(CdefIndex, CdefStride * ((MiRows + 15) >> 4));
        CdefIndex.AsSpan().Fill(-1);
        SbCols = (MiCols + (1 << SbMiLog2) - 1) >> SbMiLog2;
        SuperblockBits = Fresh(SuperblockBits, SbCols * ((MiRows + (1 << SbMiLog2) - 1) >> SbMiLog2));
        Av1RestorationPlane[]? oldRestoration = Restoration.Length == header.NumPlanes ? Restoration : null;
        Restoration = new Av1RestorationPlane[header.NumPlanes];
        for (int plane = 0; plane < header.NumPlanes; plane++)
        {
            int ssx = plane > 0 ? Sequence.SubsamplingX : 0, ssy = plane > 0 ? Sequence.SubsamplingY : 0;
            int size = header.LoopRestorationSize[plane];
            int horz = Math.Max((((header.UpscaledWidth + ssx) >> ssx) + (size >> 1)) / size, 1);
            int vert = Math.Max((((header.FrameHeight + ssy) >> ssy) + (size >> 1)) / size, 1);
            Av1RestorationType type = header.UsesLr ? header.LrType[plane] : Av1RestorationType.None;
            Restoration[plane] = new Av1RestorationPlane
            {
                Type = type,
                UnitSize = size,
                HorzUnits = horz,
                VertUnits = vert,
                Units = type == Av1RestorationType.None ? [] : Fresh(oldRestoration?[plane].Units, horz * vert),
            };
        }

        int tiles = header.TileCols * header.TileRows;
        if (_tileBlocks.Length < tiles)
        {
            Array.Resize(ref _tileBlocks, tiles);
            Array.Resize(ref _tileBlockCount, tiles);
            Array.Resize(ref _tileContexts, tiles);
        }

        Array.Clear(_tileBlockCount);

        // The primary reference frame's saved CDFs (load_cdfs), else the defaults for the frame's quantizer.
        if (_context is null)
        {
            _context = header.PrimaryRef?.FinalContext.Clone() ?? Av1FrameContext.CreateDefault(header.BaseQIdx);
        }
        else if (header.PrimaryRef is { } primary)
        {
            _context.CopyFrom(primary.FinalContext);
        }
        else
        {
            _context.SetDefault(header.BaseQIdx);
        }

        if (header.SegmentationEnabled && header.PrimaryRef is { } previous && previous.MiRows == MiRows && previous.MiCols == MiCols)
        {
            PreviousSegmentMap = previous.SegmentMap;
        }

        if (reconstruct)
        {
            // Superblock-aligned planes: transform blocks reach past the frame's edge as far as their superblock.
            int sbPixels = 4 << SbMiLog2;
            int width = ((MiCols * 4) + sbPixels - 1) & ~(sbPixels - 1), height = ((MiRows * 4) + sbPixels - 1) & ~(sbPixels - 1);
            if ((long)width * height > Array.MaxLength)
            {
                throw new CorruptDataException(formatName, -1, $"The AV1 frame is {header.UpscaledWidth} x {header.FrameHeight}, too large to decode.");
            }

            bool wasCompact = Compact;
            Compact = compact && Sequence.BitDepth == 8;
            bool same = Planes is not null && Planes.Length == header.NumPlanes && wasCompact == Compact && _planeBitDepth == Sequence.BitDepth && _planeWidth == width
                && _planeHeight == height && _planeSsx == Sequence.SubsamplingX && _planeSsy == Sequence.SubsamplingY;
            if (!same)
            {
                Planes = Compact ? new byte[header.NumPlanes][] : new ushort[header.NumPlanes][];
                Strides = new int[header.NumPlanes];
                _reconstructors = null;
                _deblocked = null;
            }

            (_planeWidth, _planeHeight, _planeSsx, _planeSsy, _planeBitDepth) = (width, height, Sequence.SubsamplingX, Sequence.SubsamplingY, Sequence.BitDepth);
            for (int plane = 0; plane < header.NumPlanes; plane++)
            {
                int ssx = plane > 0 ? Sequence.SubsamplingX : 0, ssy = plane > 0 ? Sequence.SubsamplingY : 0;
                int stride = width >> ssx, rows = height >> ssy;
                int size = stride * rows;
                if (same && Strides[plane] == stride && Planes![plane].Length == size + (Compact ? Av1Samples.Padding : 0))
                {
                    // A reused plane: what blocks write is written again; what lies past the frame's 4x4 units is cleared,
                    // as in a new plane, for the filters and predictions that read there.
                    ClearOutside(Planes[plane], stride, rows, (MiCols * 4) >> ssx, (MiRows * 4) >> ssy);
                    continue;
                }

                Strides[plane] = stride;
                Planes![plane] = Compact ? new byte[size + Av1Samples.Padding] : new ushort[size];
            }
        }
    }

    private int _planeWidth, _planeHeight, _planeSsx, _planeSsy, _planeBitDepth;
    private List<Av1BlockInfo>[] _tileBlocks = [];
    private int[] _tileBlockCount = [];
    private Av1FrameContext?[] _tileContexts = [];
    private Av1FrameContext? _context;
    private Av1FrameContext? _savedStore;
    private IAv1Reconstructor?[]? _reconstructors;

    private bool _compactWanted;

    private readonly Lock _tileLock = new();
    private Array[]? _deblocked;
    private Array?[]? _spare;

    /// <summary>Gets the source of the filters' frame-sized scratch buffers.</summary>
    internal IPixelMemorySource MemorySource { get; init; } = PooledPixelMemorySource.Shared;

    /// <summary>Gets an array of <paramref name="length"/> cleared, reusing <paramref name="old"/> when it is that long.</summary>
    internal static T[] Fresh<T>(T[]? old, int length)
    {
        if (old is not null && old.Length == length)
        {
            Array.Clear(old);
            return old;
        }

        return new T[length];
    }

    private static void ClearOutside(Array plane, int stride, int rows, int width, int height)
    {
        if (plane is byte[] bytes)
        {
            ClearOutside(bytes.AsSpan(), stride, rows, width, height);
        }
        else
        {
            ClearOutside(((ushort[])plane).AsSpan(), stride, rows, width, height);
        }
    }

    private static void ClearOutside<T>(Span<T> plane, int stride, int rows, int width, int height)
    {
        if (width < stride)
        {
            for (int y = 0; y < Math.Min(height, rows); y++)
            {
                plane.Slice((y * stride) + width, stride - width).Clear();
            }
        }

        plane[(Math.Min(height, rows) * stride)..].Clear();
    }

    /// <summary>
    /// Gets a block for the parser of tile <paramref name="tile"/> to fill: one the frame used before, reset, or a new one. A
    /// tile's blocks are its own, so tiles parse in parallel.
    /// </summary>
    internal Av1BlockInfo RentBlock(int tile, int size, int partition, int miRow, int miCol)
    {
        List<Av1BlockInfo> blocks = _tileBlocks[tile] ??= [];
        int next = _tileBlockCount[tile]++;
        if (next < blocks.Count)
        {
            Av1BlockInfo b = blocks[next];
            b.Reset(size, partition, miRow, miCol);
            return b;
        }

        Av1BlockInfo fresh = new() { Size = size, Partition = partition, MiRow = miRow, MiCol = miCol };
        blocks.Add(fresh);
        return fresh;
    }

    /// <summary>Gets the CDFs tile <paramref name="tile"/> starts with: a copy of the frame's, in a context the frame keeps.</summary>
    internal Av1FrameContext TileContext(int tile)
    {
        if (_tileContexts[tile] is { } context)
        {
            context.CopyFrom(Context);
            return context;
        }

        return _tileContexts[tile] = Context.Clone();
    }

    /// <summary>Gets the reconstructor of tile <paramref name="tile"/>, which the frame keeps for its next frames.</summary>
    internal IAv1Reconstructor Reconstructor(int tile)
    {
        // Tiles ask from several threads at once.
        lock (_tileLock)
        {
            int tiles = Header.TileCols * Header.TileRows;
            if (_reconstructors is null || _reconstructors.Length < tiles)
            {
                Array.Resize(ref _reconstructors, tiles);
            }

            return _reconstructors[tile] ??= Compact ? new Av1Reconstructor<byte>(this) : new Av1Reconstructor<ushort>(this);
        }
    }

    /// <summary>Gets an array the size of <paramref name="like"/> to write plane <paramref name="plane"/>'s next samples into, which <see cref="SwapPlane"/> then makes the plane.</summary>
    internal T[] SparePlane<T>(int plane, T[] like)
    {
        _spare ??= new Array[3];
        return _spare[plane] is T[] spare && spare.Length == like.Length ? spare : new T[like.Length];
    }

    /// <summary>Makes <paramref name="samples"/> plane <paramref name="plane"/>, keeping the plane it replaces as the next spare.</summary>
    internal void SwapPlane(int plane, Array samples)
    {
        _spare ??= new Array[3];
        _spare[plane] = Planes![plane];
        Planes[plane] = samples;
    }

    /// <summary>Gets a copy of the frame's planes as they are now, in buffers the frame keeps, for loop restoration.</summary>
    internal T[][] CopyPlanes<T>()
    {
        T[][] copies = DeblockedBuffers<T>();
        for (int plane = 0; plane < copies.Length; plane++)
        {
            ((T[])Planes![plane]).AsSpan().CopyTo(copies[plane]);
        }

        return copies;
    }

    /// <summary>
    /// Gets the reconstructed planes (Y, U, V), or null when only parsing: <see cref="byte"/> arrays when <see cref="Compact"/>,
    /// else <see cref="ushort"/> arrays.
    /// </summary>
    internal Array[]? Planes { get; private set; }

    /// <summary>Gets whether the planes hold bytes (an 8-bit frame the decoder reconstructs).</summary>
    internal bool Compact { get; private set; }

    /// <summary>Gets a plane as an array of the frame's sample type, <see cref="byte"/> or <see cref="ushort"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal T[] Plane<T>(int plane)
        where T : unmanaged => Unsafe.As<T[]>(Planes![plane]);

    /// <summary>Gets the planes widened to 16 bits (the planes themselves when they already are).</summary>
    internal ushort[][] WidePlanes() => Av1Samples.Widen(Planes!);

    /// <summary>Gets each plane's stride.</summary>
    internal int[] Strides { get; private set; } = [];

    /// <summary>
    /// Applies the in-loop filters (section 7.14 to 7.17): deblocking, CDEF, superres upscaling and loop restoration, which
    /// reads the deblocked frame for the rows beyond each stripe.
    /// </summary>
    internal void ApplyFilters()
    {
        if (Planes is null)
        {
            return;
        }

        if (Compact)
        {
            ApplyFilters<byte>();
        }
        else
        {
            ApplyFilters<ushort>();
        }
    }

    private void ApplyFilters<T>()
        where T : unmanaged
    {
        Array[] planes = Planes!;
        Av1LoopFilter.Apply<T>(this);
        bool restore = Restoration.Any(r => r.Type != Av1RestorationType.None);
        T[][]? deblocked = restore ? CopyPlanes<T>() : null;
        Av1Cdef.Apply<T>(this);
        if (Header.FrameWidth != Header.UpscaledWidth)
        {
            int[] strides = [.. Strides];
            For(planes.Length * (deblocked is null ? 1 : 2), i =>
            {
                int plane = i % planes.Length;
                if (i < planes.Length)
                {
                    (planes[plane], Strides[plane]) = Av1Superres.Upscale(this, Plane<T>(plane), strides[plane], plane);
                }
                else
                {
                    deblocked![plane] = Av1Superres.Upscale(this, deblocked[plane], strides[plane], plane).Plane;
                }
            });
        }

        if (deblocked is not null)
        {
            Av1Restoration.Apply(this, [.. planes.Select(p => (T[])p)], deblocked, Strides);
        }
    }

    /// <summary>Gets or sets the frame header; the encoder swaps in headers that differ in their filter parameters only.</summary>
    internal Av1FrameHeader Header { get; set; }

    /// <summary>Gets the sequence header.</summary>
    internal Av1SequenceHeader Sequence { get; private set; }

    /// <summary>Gets the format name errors name.</summary>
    internal string FormatName { get; private set; }

    /// <summary>Gets the frame's height in 4x4 units.</summary>
    internal int MiRows { get; private set; }

    /// <summary>Gets the frame's width in 4x4 units, also the stride of the grids.</summary>
    internal int MiCols { get; private set; }

    /// <summary>Gets the superblock size (<see cref="Bs"/>).</summary>
    internal int SbSize { get; private set; }

    /// <summary>Gets the log2 of the superblock size in 4x4 units.</summary>
    internal int SbMiLog2 { get; private set; }

    /// <summary>Gets the number of superblock columns.</summary>
    internal int SbCols { get; private set; }

    /// <summary>Gets each 4x4 unit's block.</summary>
    internal Av1BlockInfo?[] Grid { get; private set; } = [];

    /// <summary>Gets each 4x4 unit's segment.</summary>
    internal byte[] SegmentMap { get; private set; } = [];

    /// <summary>Gets the luma transform type at each transform block's top left 4x4 unit.</summary>
    internal byte[] TxTypeMap { get; private set; } = [];

    /// <summary>Gets each 4x4 unit's luma transform size.</summary>
    internal byte[] TxSizeMap { get; private set; } = [];

    /// <summary>Gets the stride of <see cref="CdefIndex"/>.</summary>
    internal int CdefStride { get; private set; }

    /// <summary>Gets each 64x64 unit's CDEF strength index, -1 where none was coded.</summary>
    internal sbyte[] CdefIndex { get; private set; } = [];

    /// <summary>Gets each plane's loop restoration.</summary>
    internal Av1RestorationPlane[] Restoration { get; private set; } = [];

    /// <summary>Gets the bits each superblock's symbols took, for tests against libaom.</summary>
    internal int[] SuperblockBits { get; private set; } = [];

    /// <summary>Gets the frame's CDFs as the frame starts.</summary>
    internal Av1FrameContext Context => _context!;

    /// <summary>Gets or sets the CDFs the frame saves (the context_update_tile_id tile's, at its end).</summary>
    internal Av1FrameContext? SavedContext { get; set; }

    /// <summary>Gets the CDFs later frames load from this one: the saved ones, or the starting ones when the frame saves none.</summary>
    internal Av1FrameContext FinalContext => SavedContext ?? Context;

    /// <summary>Gets the segment map of the primary reference frame, which segments not coded in this frame take; null for none.</summary>
    internal byte[]? PreviousSegmentMap { get; private set; }

    /// <summary>Gets or sets the stride of the projected motion field, in 8x8 blocks.</summary>
    internal int MotionFieldStride { get; set; }

    /// <summary>Gets or sets the projected motion field's vector rows, one per 8x8 block (the projection's input vectors).</summary>
    internal short[]? MotionFieldRows { get; set; }

    /// <summary>Gets or sets the projected motion field's vector columns.</summary>
    internal short[]? MotionFieldCols { get; set; }

    /// <summary>Gets or sets the projected motion field's frame distances; 0 marks a block with no projected vector.</summary>
    internal sbyte[]? MotionFieldOffsets { get; set; }

    /// <summary>Gets or sets the reference frame of each 8x8 block's saved vector (MfRefFrames), or -1.</summary>
    internal sbyte[]? SavedRefFrames { get; set; }

    /// <summary>Gets or sets the rows of each 8x8 block's saved vector.</summary>
    internal int[]? SavedMvRows { get; set; }

    /// <summary>Gets or sets the columns of each 8x8 block's saved vector.</summary>
    internal int[]? SavedMvCols { get; set; }

    /// <summary>Gets the temporal layer of the frame's headers.</summary>
    internal int TemporalId { get; set; }

    /// <summary>Gets the spatial layer of the frame's headers.</summary>
    internal int SpatialId { get; set; }

    /// <summary>Gets or sets the stream that recycles the frame once nothing holds it, or null for a frame it does not.</summary>
    internal Av1Stream? Pool { get; set; }

    /// <summary>The holds on a recycled frame: its reference slots, the outputs and the work that still read it.</summary>
    internal int Holds;

    /// <summary>Gets or sets whether show_existing_frame may still show this frame (a key frame is shown that way once).</summary>
    internal bool Showable { get; set; }

    /// <summary>Whether the frame stands in for a missing reference. Nothing writes to such a frame, so several may share arrays.</summary>
    private bool _grey;

    /// <summary>
    /// Makes the neutral grey frame libaom puts in a reference slot whose frame is missing. It has the sequence's largest frame
    /// size, which is checked against <paramref name="limits"/> first; a grey frame already in <paramref name="slots"/> lends
    /// its arrays to the next.
    /// </summary>
    internal static Av1Frame Grey(Av1SequenceHeader sequence, int orderHint, string formatName, Av1Frame?[] slots, SafetyLimits? limits)
    {
        foreach (Av1Frame? held in slots)
        {
            if (held is { _grey: true } && held.Sequence == sequence)
            {
                Av1Frame shared = (Av1Frame)held.MemberwiseClone();
                shared.Header = Av1FrameHeader.Missing(sequence, orderHint);
                return shared;
            }
        }

        if (limits is not null)
        {
            limits.CheckFrameSize(sequence.MaxFrameWidth, sequence.MaxFrameHeight);

            // The planes, then about 24 bytes of block state for each 4x4 unit.
            long pixels = (long)sequence.MaxFrameWidth * sequence.MaxFrameHeight;
            long samples = sequence.Monochrome ? pixels : pixels + ((2 * pixels) >> (sequence.SubsamplingX + sequence.SubsamplingY));
            long bytes = (samples * (sequence.BitDepth > 8 ? 2 : 1)) + ((pixels / 16) * 24);
            if (bytes > limits.MaxTotalBytes)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), limits.MaxTotalBytes, bytes);
            }
        }

        Av1Frame frame = new(Av1FrameHeader.Missing(sequence, orderHint), formatName, true);
        int grey = 1 << (sequence.BitDepth - 1);
        foreach (Array plane in frame.Planes!)
        {
            if (plane is byte[] bytes)
            {
                bytes.AsSpan().Fill((byte)grey);
            }
            else
            {
                ((ushort[])plane).AsSpan().Fill((ushort)grey);
            }
        }

        Av1MotionField.Save(frame);
        frame._grey = true;
        return frame;
    }

    /// <summary>Gets or sets whether a tile's data ended badly (overflow or wrong trailing bits); decoding goes on, as dav1d's does.</summary>
    internal bool TileDataDamaged { get; set; }

    /// <summary>Lists a tile group OBU's tiles (section 5.11.1): each one's number, offset and size.</summary>
    internal List<(int Tile, int Offset, int Size)> TileGroupTiles(byte[] data, int start, int length, int next = 0)
    {
        int numTiles = Header.TileCols * Header.TileRows;
        Av1BitReader r = new(data.AsSpan(start, length), FormatName);
        int tgStart = 0, tgEnd = numTiles - 1;
        if (numTiles > 1 && r.Flag())
        {
            int bits = Header.TileColsLog2 + Header.TileRowsLog2;
            tgStart = (int)r.Bits(bits);
            tgEnd = (int)r.Bits(bits);
        }

        r.ByteAlign();
        if (tgEnd < tgStart || tgEnd >= numTiles)
        {
            throw new CorruptDataException(FormatName, start, "An AV1 tile group's tile range is out of the frame's tiles.");
        }

        if (tgStart != next)
        {
            // Each group starts where the last one ended (spec 6.10.1); a group that skips or repeats tiles would leave blocks
            // of the frame undecoded.
            throw new CorruptDataException(FormatName, start, "An AV1 tile group does not start at the frame's next tile.");
        }

        int at = start + (r.Position >> 3), end = start + length;
        List<(int, int, int)> tiles = [];
        for (int tile = tgStart; tile <= tgEnd; tile++)
        {
            int size;
            if (tile == tgEnd)
            {
                size = end - at;
            }
            else
            {
                if (end - at < Header.TileSizeBytes)
                {
                    throw new CorruptDataException(FormatName, at, "An AV1 tile group ends inside a tile size.") { IsTruncation = true };
                }

                size = 1;
                for (int i = 0; i < Header.TileSizeBytes; i++)
                {
                    size += data[at + i] << (8 * i);
                }

                at += Header.TileSizeBytes;
                if (size > end - at)
                {
                    throw new CorruptDataException(FormatName, at, "An AV1 tile is larger than its tile group.") { IsTruncation = true };
                }
            }

            if (size <= 0)
            {
                throw new CorruptDataException(FormatName, at, "An AV1 tile has no data.");
            }

            tiles.Add((tile, at, size));
            at += size;
        }

        return tiles;
    }

    /// <summary>Gets or sets how many threads the frame's tiles and filters may use.</summary>
    internal int Parallelism { get; set; } = 1;

    /// <summary>Gets or sets the token that cancels decoding.</summary>
    internal CancellationToken CancellationToken { get; set; }

    /// <summary>Decodes the frame's tiles, in parallel when there are several and threads to spare.</summary>
    internal void DecodeTiles(byte[] data, List<(int Tile, int Offset, int Size)> tiles)
    {
        if (Parallelism > 1 && tiles.Count > 1)
        {
            ParallelOptions options = new() { MaxDegreeOfParallelism = Parallelism, CancellationToken = CancellationToken };
            try
            {
                Parallel.ForEach(tiles, options, t => DecodeTile(t.Tile, data, t.Offset, t.Size));
            }
            catch (AggregateException e) when (e.InnerExceptions.Count > 0)
            {
                // A damaged tile throws as it would on one thread.
                ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw();
            }

            return;
        }

        foreach ((int tile, int offset, int size) in tiles)
        {
            CancellationToken.ThrowIfCancellationRequested();
            DecodeTile(tile, data, offset, size);
        }
    }

    /// <summary>Runs <paramref name="body"/> for 0 to <paramref name="count"/> - 1, on the frame's threads.</summary>
    internal void For(int count, Action<int> body)
    {
        if (Parallelism > 1 && count > 1)
        {
            try
            {
                Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = CancellationToken }, body);
            }
            catch (AggregateException e) when (e.InnerExceptions.Count > 0)
            {
                ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw();
            }

            return;
        }

        for (int i = 0; i < count; i++)
        {
            CancellationToken.ThrowIfCancellationRequested();
            body(i);
        }
    }

    /// <summary>Decodes one tile.</summary>
    internal void DecodeTile(int tile, byte[] data, int offset, int size)
    {
        int row = tile / Header.TileCols, col = tile % Header.TileCols;
        IAv1Reconstructor? reconstructor = Planes is null ? null : Record ? Recording(tile) : Reconstructor(tile);
        if (reconstructor is Av1Recording begin)
        {
            begin.Begin(this, Header.MiRowStarts[row]);
        }

        Av1TileParser parser = new(this, row, col, data, offset, size, reconstructor, TileContext(tile));
        parser.Parse();
        if (reconstructor is Av1Recording end)
        {
            int sbRows = (Math.Min(Header.MiRowStarts[row + 1], MiRows) - Header.MiRowStarts[row] + (1 << SbMiLog2) - 1) >> SbMiLog2;
            end.End(sbRows);
        }

        if (tile == Header.ContextUpdateTileId && !Header.DisableFrameEndUpdateCdf)
        {
            if (_savedStore is null)
            {
                _savedStore = parser.Context.Clone();
            }
            else
            {
                _savedStore.CopyFrom(parser.Context);
            }

            _savedStore.ResetCounters();
            SavedContext = _savedStore;
        }
    }
}
