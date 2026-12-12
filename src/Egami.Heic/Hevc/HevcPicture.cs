using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Egami.FrameThreads;

namespace Egami.Heic.Hevc;

/// <summary>
/// A picture being decoded: its sample planes and what the decoding, deblocking and SAO of later blocks need to know about each
/// 4x4 luma block (intra mode, coding tree depth, QpY, PCM and bypass flags, transform edges) and each coding tree block (its
/// slice, SAO parameters).
/// </summary>
internal sealed class HevcPicture
{
    internal const byte Pcm = 1;
    internal const byte Bypass = 2;
    internal const byte EdgeLeft = 4;
    internal const byte EdgeTop = 8;
    internal const byte Coded = 16;
    internal const byte TransformLeft = 32;
    internal const byte TransformTop = 64;

    /// <summary>
    /// Makes a picture of the parameter sets' size. A <paramref name="decoder"/>'s pictures of 8-bit streams hold bytes; every
    /// other picture, the encoders' included, holds ushorts.
    /// </summary>
    internal HevcPicture(HevcSps sps, HevcPps pps, bool decoder = false, bool reference = false)
    {
        Sps = sps;
        Pps = pps;
        Layout = new HevcLayout(sps, pps);
        Components = sps.ChromaFormatIdc == 0 ? 1 : 3;
        Narrow = decoder && EightBit(sps);
        Planes = Narrow ? null! : new ushort[Components][];
        _bytes = Narrow ? new byte[Components][] : null;
        Widths = new int[Components];
        Heights = new int[Components];
        Strides = new int[Components];
        Origins = new int[Components];
        PadX = new int[Components];
        PadY = new int[Components];
        for (int c = 0; c < Components; c++)
        {
            Widths[c] = c == 0 ? sps.Width : sps.Width / sps.SubWidthC;
            Heights[c] = c == 0 ? sps.Height : sps.Height / sps.SubHeightC;
            if (Narrow && reference)
            {
                PadX[c] = c == 0 ? LumaMargin : LumaMargin / sps.SubWidthC;
                PadY[c] = c == 0 ? LumaMargin : LumaMargin / sps.SubHeightC;
            }

            Strides[c] = Widths[c] + (2 * PadX[c]);
            Origins[c] = (PadY[c] * Strides[c]) + PadX[c];
            if (Narrow)
            {
                _bytes![c] = new byte[Strides[c] * (Heights[c] + (2 * PadY[c]))];
            }
            else
            {
                Planes[c] = new ushort[Strides[c] * Heights[c]];
            }
        }

        Width4 = (sps.Width + 3) >> 2;
        Height4 = (sps.Height + 3) >> 2;
        int blocks = Width4 * Height4;
        IntraMode = new byte[blocks];
        CtDepth = new byte[blocks];
        QpY = new sbyte[blocks];
        Flags = new byte[blocks];
        ZScan = new int[blocks];
        int ctbs = sps.WidthInCtbs * sps.HeightInCtbs;
        CtbSlice = new int[ctbs];
        Array.Fill(CtbSlice, -1);
        CtbSliceHeader = new HevcSliceHeader?[ctbs];
        Sao = new HevcSaoParameters[ctbs];
        PredFlags = new byte[blocks];
        SkipFlags = new byte[blocks];
        RefIdx = [new sbyte[blocks], new sbyte[blocks]];
        Mv = [new int[blocks], new int[blocks]];
        RefId = [new int[blocks], new int[blocks]];
        CtbRefs = new HevcSliceRefs?[ctbs];

        // MinTbAddrZs (6-10) at 4x4 granularity: the tile scan address of the CTB, then the z-order inside it.
        int shift = sps.CtbLog2Size - 2, mask = (1 << shift) - 1;
        Span<int> spreadX = stackalloc int[16], spreadY = stackalloc int[16];
        for (int v = 0; v <= mask; v++)
        {
            for (int i = 0; i < shift; i++)
            {
                spreadX[v] |= ((v >> i) & 1) << (2 * i);
                spreadY[v] |= ((v >> i) & 1) << ((2 * i) + 1);
            }
        }

        for (int y = 0; y < Height4; y++)
        {
            for (int x = 0; x < Width4; x++)
            {
                int ctbRs = ((y >> shift) * sps.WidthInCtbs) + (x >> shift);
                ZScan[(y * Width4) + x] = (Layout.RsToTs[ctbRs] << (2 * shift)) + spreadX[x & mask] + spreadY[y & mask];
            }
        }
    }

    internal HevcSps Sps { get; private set; }

    /// <summary>
    /// Gets whether the picture's arrays and layout fit pictures of these parameter sets: the same size, chroma format, block
    /// sizes and tiles, as when a stream sends its parameter sets again.
    /// </summary>
    internal bool Fits(HevcSps sps, HevcPps pps) =>
        (!Narrow || EightBit(sps))
        && (sps == Sps || (sps.Width == Sps.Width && sps.Height == Sps.Height && sps.ChromaFormatIdc == Sps.ChromaFormatIdc
            && sps.CtbLog2Size == Sps.CtbLog2Size && sps.MinCbLog2Size == Sps.MinCbLog2Size && sps.MinTbLog2Size == Sps.MinTbLog2Size))
        && (pps == Pps || (pps.TilesEnabled == Pps.TilesEnabled && pps.ColumnWidths.AsSpan().SequenceEqual(Pps.ColumnWidths)
            && pps.RowHeights.AsSpan().SequenceEqual(Pps.RowHeights) && pps.TileColumns == Pps.TileColumns && pps.TileRows == Pps.TileRows));

    /// <summary>Makes a recycled picture ready for the next one: its parameter sets, and the block maps a picture fills only where it is decoded.</summary>
    internal void Clear(HevcSps sps, HevcPps pps)
    {
        Sps = sps;
        Pps = pps;
        Array.Clear(Flags);
        Array.Clear(PredFlags);
        Array.Clear(SkipFlags);
        Array.Fill(CtbSlice, -1);
        Array.Clear(CtbSliceHeader);
        Array.Clear(CtbRefs);
        Array.Clear(Sao);
    }

    internal HevcPps Pps { get; private set; }

    internal HevcLayout Layout { get; }

    /// <summary>Gets the number of components: 1 for monochrome, else 3.</summary>
    internal int Components { get; }

    /// <summary>Gets whether the samples are bytes: <see cref="Bytes"/> holds them, and <see cref="Planes"/> is null.</summary>
    internal bool Narrow { get; }

    /// <summary>Gets the sample planes of a picture of ushorts, Y then Cb and Cr, each row after row; null when <see cref="Narrow"/>.</summary>
    internal ushort[][] Planes { get; }

    private readonly byte[][]? _bytes;

    /// <summary>Gets the sample planes of a <see cref="Narrow"/> picture.</summary>
    internal byte[][] Bytes => _bytes!;

    /// <summary>Gets how far apart each plane's rows are, in samples.</summary>
    internal int[] Strides { get; }

    /// <summary>Gets where each plane's sample (0, 0) is in its array.</summary>
    internal int[] Origins { get; }

    /// <summary>
    /// How far past each edge a reference picture of bytes repeats its edge samples, in luma samples: a block whose vector
    /// points that little outside the picture is read from the plane itself.
    /// </summary>
    private const int LumaMargin = 80;

    /// <summary>Gets how many columns each plane has left of and right of the picture.</summary>
    internal int[] PadX { get; }

    /// <summary>Gets how many rows each plane has above and below the picture.</summary>
    internal int[] PadY { get; }

    /// <summary>
    /// Repeats the edge samples into the margins beside luma rows <paramref name="from"/> to <paramref name="to"/>, whose
    /// samples are final; above the picture too when they include its first row, and below it when they include its last.
    /// </summary>
    internal void ExtendEdges(int from, int to)
    {
        for (int c = 0; c < Components; c++)
        {
            int padX = PadX[c], padY = PadY[c];
            if (padX == 0)
            {
                continue;
            }

            int sy = c == 0 ? 1 : Sps.SubHeightC;
            int width = Widths[c], height = Heights[c], stride = Strides[c], origin = Origins[c];
            int first = from / sy, end = to >= Sps.Height ? height : to / sy;
            if (end <= first)
            {
                continue;
            }

            byte[] plane = _bytes![c];
            for (int y = first; y < end; y++)
            {
                int at = origin + (y * stride);
                plane.AsSpan(at - padX, padX).Fill(plane[at]);
                plane.AsSpan(at + width, padX).Fill(plane[at + width - 1]);
            }

            if (first == 0)
            {
                for (int y = 1; y <= padY; y++)
                {
                    plane.AsSpan(origin - padX, stride).CopyTo(plane.AsSpan(origin - (y * stride) - padX));
                }
            }

            if (end == height)
            {
                int last = origin + ((height - 1) * stride) - padX;
                for (int y = 1; y <= padY; y++)
                {
                    plane.AsSpan(last, stride).CopyTo(plane.AsSpan(last + (y * stride)));
                }
            }
        }
    }

    /// <summary>Gets a component's array, of the picture's own sample type.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal T[] Plane<T>(int c)
        where T : unmanaged =>
        typeof(T) == typeof(byte) ? Unsafe.As<T[]>(_bytes![c]) : Unsafe.As<T[]>(Planes[c]);

    /// <summary>Gets sample (0, 0) of a component; sample (x, y) is y * <see cref="Strides"/> + x from it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref T Samples<T>(int c)
        where T : unmanaged =>
        ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Plane<T>(c)), Origins[c]);

    /// <summary>Gets a component's array, of either type.</summary>
    internal System.Array Raw(int c) => Narrow ? _bytes![c] : Planes[c];

    /// <summary>Gets sample (x, y) of a component.</summary>
    internal int Sample(int c, int x, int y)
    {
        int at = Origins[c] + (y * Strides[c]) + x;
        return Narrow ? _bytes![c][at] : Planes[c][at];
    }

    /// <summary>Sets <paramref name="count"/> samples of row <paramref name="y"/> from column <paramref name="x"/> to one value.</summary>
    internal void Fill(int c, int x, int y, int count, int value)
    {
        int at = Origins[c] + (y * Strides[c]) + x;
        if (Narrow)
        {
            _bytes![c].AsSpan(at, count).Fill((byte)value);
        }
        else
        {
            Planes[c].AsSpan(at, count).Fill((ushort)value);
        }
    }

    /// <summary>Gets a copy of a component as ushorts, rows of <see cref="Widths"/> one after another.</summary>
    internal ushort[] Copy(int c)
    {
        int width = Widths[c], height = Heights[c];
        ushort[] copy = new ushort[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                copy[(y * width) + x] = (ushort)Sample(c, x, y);
            }
        }

        return copy;
    }

    /// <summary>Gets whether every component of the parameter sets has 8-bit samples.</summary>
    internal static bool EightBit(HevcSps sps) => sps.BitDepthLuma == 8 && (sps.ChromaFormatIdc == 0 || sps.BitDepthChroma == 8);

    /// <summary>Gets each plane's width.</summary>
    internal int[] Widths { get; }

    /// <summary>Gets each plane's height.</summary>
    internal int[] Heights { get; }

    /// <summary>Gets the width in 4x4 blocks.</summary>
    internal int Width4 { get; }

    /// <summary>Gets the height in 4x4 blocks.</summary>
    internal int Height4 { get; }

    /// <summary>Gets IntraPredModeY of each 4x4 block.</summary>
    internal byte[] IntraMode { get; }

    /// <summary>Gets CtDepth of each 4x4 block.</summary>
    internal byte[] CtDepth { get; }

    /// <summary>Gets QpY of each 4x4 block.</summary>
    internal sbyte[] QpY { get; }

    /// <summary>
    /// Gets the flags of each 4x4 block: <see cref="Pcm"/>, <see cref="Bypass"/>, the block edges the deblocking filter looks at
    /// (<see cref="EdgeLeft"/>, <see cref="EdgeTop"/>), which of them are transform block edges, and <see cref="Coded"/> for a
    /// luma transform block with coefficients.
    /// </summary>
    internal byte[] Flags { get; }

    /// <summary>Gets MinTbAddrZs of each 4x4 block.</summary>
    internal int[] ZScan { get; }

    /// <summary>Gets SliceAddrRs of each CTB (in raster scan), or -1 before it is decoded.</summary>
    internal int[] CtbSlice { get; }

    /// <summary>Gets the slice header (of the independent slice segment) each CTB belongs to.</summary>
    internal HevcSliceHeader?[] CtbSliceHeader { get; }

    /// <summary>Gets each CTB's SAO parameters.</summary>
    internal HevcSaoParameters[] Sao { get; }

    /// <summary>Gets predFlagL0 (bit 0) and predFlagL1 (bit 1) of each 4x4 block: 0 for an intra block.</summary>
    internal byte[] PredFlags { get; }

    /// <summary>Gets cu_skip_flag of each 4x4 block.</summary>
    internal byte[] SkipFlags { get; }

    /// <summary>Gets refIdxL0 and refIdxL1 of each 4x4 block.</summary>
    internal sbyte[][] RefIdx { get; }

    /// <summary>Gets mvL0 and mvL1 of each 4x4 block: the horizontal component in the low 16 bits, the vertical one in the high.</summary>
    internal int[][] Mv { get; }

    /// <summary>Gets, per list, the <see cref="HevcDpbPicture.Id"/> of each 4x4 block's reference picture, which the deblocking filter compares.</summary>
    internal int[][] RefId { get; }

    /// <summary>Gets the reference pictures of the slice each CTB belongs to (null for an I slice).</summary>
    internal HevcSliceRefs?[] CtbRefs { get; }

    /// <summary>
    /// Gets the motion a later picture's temporal motion vector prediction reads (8.5.3.2.8), one per 16x16 block, kept when the
    /// picture is done: or null before.
    /// </summary>
    internal HevcColMotion? ColMotion { get; set; }

    /// <summary>
    /// Gets or sets how far the picture is decoded when a frame worker decodes it (lane 0: luma rows of final samples; lane 1:
    /// luma rows of <see cref="ColMotion"/>), or null when it is whole: decoded on the caller's thread, or generated.
    /// </summary>
    internal FrameProgress? Progress { get; set; }

    /// <summary>Gets or sets how many pictures in flight read this one; it is not used again while any does. The caller's thread only.</summary>
    internal int UseCount { get; set; }

    /// <summary>Waits until the first <paramref name="rows"/> luma rows are final, when a frame worker decodes the picture.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void WaitRows(int rows) => Progress?.Wait(0, rows);

    /// <summary>
    /// Gets whether an intra block at (xC, yC) may predict from the samples at (xN, yN) (8.4.4.2.2): available, and with
    /// constrained_intra_pred_flag not in an inter block.
    /// </summary>
    internal bool IntraReferenceAvailable(int xC, int yC, int xN, int yN) =>
        Available(xC, yC, xN, yN) && (!Pps.ConstrainedIntraPred || PredFlags[((yN >> 2) * Width4) + (xN >> 2)] == 0);

    /// <summary>
    /// Gets whether the neighbouring luma location (xN, yN) is available to the current one (xC, yC) (6.4.1): inside the
    /// picture, before it in z-scan order, in the same slice and the same tile.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool Available(int xC, int yC, int xN, int yN)
    {
        HevcSps sps = Sps;
        if ((uint)xN >= (uint)sps.Width || (uint)yN >= (uint)sps.Height)
        {
            return false;
        }

        int n = ((yN >> 2) * Width4) + (xN >> 2), c = ((yC >> 2) * Width4) + (xC >> 2);
        if (ZScan[n] > ZScan[c])
        {
            return false;
        }

        // Inside one CTB the slice and tile are the same.
        if (((xN ^ xC) >> sps.CtbLog2Size) == 0 && ((yN ^ yC) >> sps.CtbLog2Size) == 0)
        {
            return true;
        }

        return SameSliceAndTile(xC, yC, xN, yN);
    }

    /// <summary>Gets whether the CTBs of two luma locations lie in the same slice and the same tile.</summary>
    private bool SameSliceAndTile(int xC, int yC, int xN, int yN)
    {
        int ctbN = ((yN >> Sps.CtbLog2Size) * Sps.WidthInCtbs) + (xN >> Sps.CtbLog2Size);
        int ctbC = ((yC >> Sps.CtbLog2Size) * Sps.WidthInCtbs) + (xC >> Sps.CtbLog2Size);
        return CtbSlice[ctbN] == CtbSlice[ctbC] && (!Pps.TilesEnabled || Layout.TileId[Layout.RsToTs[ctbN]] == Layout.TileId[Layout.RsToTs[ctbC]]);
    }
}

/// <summary>The SAO parameters of one CTB (H.265 7.4.9.3): per component its type, offsets and band position or edge class.</summary>
internal struct HevcSaoParameters
{
    /// <summary>SaoTypeIdx per component: 0 off, 1 band offset, 2 edge offset.</summary>
    internal int TypeY, TypeCb, TypeCr;

    /// <summary>The band position (band offset) or edge class (edge offset) per component.</summary>
    internal int ClassY, ClassCb, ClassCr;

    /// <summary>SaoOffsetVal[1..4] per component, already scaled by the offset scale.</summary>
    internal OffsetSet OffsetsY, OffsetsCb, OffsetsCr;

    internal readonly int Type(int c) => c == 0 ? TypeY : c == 1 ? TypeCb : TypeCr;

    internal readonly int Class(int c) => c == 0 ? ClassY : c == 1 ? ClassCb : ClassCr;

    internal readonly OffsetSet Offsets(int c) => c == 0 ? OffsetsY : c == 1 ? OffsetsCb : OffsetsCr;

    /// <summary>Four offsets.</summary>
    [System.Runtime.CompilerServices.InlineArray(4)]
    internal struct OffsetSet
    {
        private int _first;
    }
}

/// <summary>
/// A decoded picture's motion as a co-located picture gives it (8.5.3.2.8, compressed to 16x16 blocks as its "((xColBr &gt;&gt; 4)
/// &lt;&lt; 4)"): per 16x16 block and list, the vector, the order count of its reference picture and whether that was long-term.
/// </summary>
internal sealed class HevcColMotion
{
    /// <summary>Keeps the motion of each 16x16 block's top-left 4x4 block, with its slice's reference order counts.</summary>
    internal HevcColMotion(HevcPicture picture)
        : this(picture.Sps)
    {
        Update(picture);
    }

    /// <summary>Makes room for the motion of a picture of the SPS's size, to fill row by row with <see cref="Update(HevcPicture, int, int)"/>.</summary>
    internal HevcColMotion(HevcSps sps)
    {
        Width16 = (sps.Width + 15) >> 4;
        Height16 = (sps.Height + 15) >> 4;
        int count = Width16 * Height16;
        PredFlags = new byte[count];
        Mv = [new int[count], new int[count]];
        RefPoc = [new int[count], new int[count]];
        LongTerm = [new bool[count], new bool[count]];
    }

    /// <summary>Takes the motion of a picture of the same size again, for a recycled picture.</summary>
    internal void Update(HevcPicture picture) => Update(picture, 0, Height16);

    /// <summary>Takes the motion of rows <paramref name="y16Start"/> to <paramref name="y16End"/> of 16x16 blocks.</summary>
    internal void Update(HevcPicture picture, int y16Start, int y16End)
    {
        HevcSps sps = picture.Sps;
        y16End = Math.Min(y16End, Height16);
        for (int y = y16Start; y < y16End; y++)
        {
            for (int x = 0; x < Width16; x++)
            {
                int i = (y * Width16) + x, b = (y * 4 * picture.Width4) + (x * 4);
                int ctb = ((y << 4 >> sps.CtbLog2Size) * sps.WidthInCtbs) + (x << 4 >> sps.CtbLog2Size);
                HevcSliceRefs? refs = picture.CtbRefs[ctb];
                byte flags = picture.PredFlags[b];
                PredFlags[i] = refs is null ? (byte)0 : flags;
                for (int list = 0; list < 2 && refs is not null; list++)
                {
                    if ((flags & (1 << list)) != 0)
                    {
                        int r = picture.RefIdx[list][b];
                        Mv[list][i] = picture.Mv[list][b];
                        RefPoc[list][i] = refs.Lists[list][r].Poc;
                        LongTerm[list][i] = refs.LongTerm[list][r];
                    }
                }
            }
        }
    }

    /// <summary>Gets the width in 16x16 blocks.</summary>
    internal int Width16 { get; }

    /// <summary>Gets the height in 16x16 blocks.</summary>
    internal int Height16 { get; }

    /// <summary>Gets predFlagL0 and predFlagL1 per 16x16 block, as <see cref="HevcPicture.PredFlags"/>.</summary>
    internal byte[] PredFlags { get; }

    /// <summary>Gets the vectors per list and 16x16 block.</summary>
    internal int[][] Mv { get; }

    /// <summary>Gets the order count of the reference picture per list and 16x16 block.</summary>
    internal int[][] RefPoc { get; }

    /// <summary>Gets whether the reference picture was a long-term one, per list and 16x16 block.</summary>
    internal bool[][] LongTerm { get; }
}
