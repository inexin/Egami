namespace Egami.Formats.Av1;

/// <summary>
/// What a tile's parse hands its reconstructor, kept to hand over later: frame threads parse a frame on the caller's thread and
/// reconstruct it on a frame worker, a superblock row at a time. Each block starts with a marker (its palette color maps when it
/// has any), then come its calls with the coefficients a transform block reads, in scan order up to its end of block. The
/// buffers are the frame's for its next frames.
/// </summary>
internal sealed class Av1Recording : IAv1Reconstructor
{
    private const int BlockMark = 0, Intra = 1, Prediction = 2, Residual = 3, Done = 4;

    private int[] _data = new int[1 << 12];
    private int _length;
    private Av1BlockInfo[] _blocks = new Av1BlockInfo[1 << 8];
    private int _blockCount;
    private byte[] _maps = new byte[1 << 10];
    private int _mapLength;
    private int[] _rowStarts = new int[8];
    private int _rows;
    private int _firstSbRow;
    private int _sbMiLog2;
    private Av1BlockInfo? _last;

    /// <summary>Gets about how many bytes the recording holds.</summary>
    internal long Bytes => ((long)_data.Length * 4) + ((long)_blocks.Length * 8) + _maps.Length;

    /// <summary>Starts recording a tile whose first 4x4 row is <paramref name="miRowStart"/>.</summary>
    internal void Begin(Av1Frame frame, int miRowStart)
    {
        _length = _blockCount = _mapLength = _rows = 0;
        _sbMiLog2 = frame.SbMiLog2;
        _firstSbRow = miRowStart >> _sbMiLog2;
        _last = null;
        Array.Clear(_blocks);
    }

    /// <summary>Ends the recording: superblock rows the tile has but no block reached start at the end.</summary>
    internal void End(int sbRows)
    {
        while (_rows < sbRows)
        {
            AddRowStart();
        }

        _last = null;
    }

    public void IntraBlock(Av1TileState tile, int plane, int x, int y, int txSize, int txType, int eob, int[] coeffs) =>
        Transform(tile, Intra, plane, x, y, txSize, txType, eob, coeffs);

    public void InterPrediction(Av1TileState tile)
    {
        Mark(tile);
        Add(Prediction);
    }

    public void InterResidual(Av1TileState tile, int plane, int x, int y, int txSize, int txType, int eob, int[] coeffs) =>
        Transform(tile, Residual, plane, x, y, txSize, txType, eob, coeffs);

    public void InterDone(Av1TileState tile)
    {
        Mark(tile);
        Add(Done);
    }

    /// <summary>
    /// Hands superblock row <paramref name="row"/> of the tile (counted from the tile's first) to <paramref name="target"/>, through
    /// <paramref name="tile"/>, which takes each block's position as the parse had it.
    /// </summary>
    internal void Replay(int row, Av1ReplayTile tile, IAv1Reconstructor target, int[] coeffs)
    {
        if (row >= _rows)
        {
            return;
        }

        int at = _rowStarts[row], end = row + 1 < _rows ? _rowStarts[row + 1] : _length;
        int[] data = _data;
        while (at < end)
        {
            switch (data[at++])
            {
                case BlockMark:
                    {
                        Av1BlockInfo b = _blocks[data[at++]];
                        int maps = data[at++];
                        tile.Enter(b);
                        if (maps >= 0)
                        {
                            CopyMaps(tile, b, maps, toTile: true);
                        }

                        break;
                    }

                case Prediction:
                    target.InterPrediction(tile);
                    break;
                case Done:
                    target.InterDone(tile);
                    break;
                default:
                    {
                        int kind = data[at - 1];
                        int plane = data[at], x = data[at + 1], y = data[at + 2], txSize = data[at + 3], txType = data[at + 4], eob = data[at + 5];
                        at += 6;
                        short[] scan = Av1Tables.ScanOrders[(txSize * 16) + txType];
                        for (int c = 0; c < eob; c++)
                        {
                            coeffs[scan[c]] = data[at + c];
                        }

                        at += eob;
                        if (kind == Intra)
                        {
                            target.IntraBlock(tile, plane, x, y, txSize, txType, eob, coeffs);
                        }
                        else
                        {
                            target.InterResidual(tile, plane, x, y, txSize, txType, eob, coeffs);
                        }

                        for (int c = 0; c < eob; c++)
                        {
                            coeffs[scan[c]] = 0;
                        }

                        break;
                    }
            }
        }
    }

    private void Transform(Av1TileState tile, int kind, int plane, int x, int y, int txSize, int txType, int eob, int[] coeffs)
    {
        Mark(tile);
        Reserve(7 + eob);
        int[] data = _data;
        int at = _length;
        data[at] = kind;
        data[at + 1] = plane;
        data[at + 2] = x;
        data[at + 3] = y;
        data[at + 4] = txSize;
        data[at + 5] = txType;
        data[at + 6] = eob;
        at += 7;
        short[] scan = Av1Tables.ScanOrders[(txSize * 16) + txType];
        for (int c = 0; c < eob; c++)
        {
            data[at + c] = coeffs[scan[c]];
        }

        _length = at + eob;
    }

    /// <summary>Starts a new block's calls, and a new superblock row's, when the parse has moved on to them.</summary>
    private void Mark(Av1TileState tile)
    {
        Av1BlockInfo b = tile.Block;
        if (ReferenceEquals(b, _last))
        {
            return;
        }

        _last = b;
        int row = (b.MiRow >> _sbMiLog2) - _firstSbRow;
        while (_rows <= row)
        {
            AddRowStart();
        }

        if (_blockCount == _blocks.Length)
        {
            Array.Resize(ref _blocks, _blocks.Length * 2);
        }

        _blocks[_blockCount] = b;
        int maps = -1;
        if (b.PaletteSize[0] > 0 || b.PaletteSize[1] > 0)
        {
            maps = _mapLength;
            CopyMaps(tile, b, maps, toTile: false);
        }

        Reserve(3);
        _data[_length] = BlockMark;
        _data[_length + 1] = _blockCount++;
        _data[_length + 2] = maps;
        _length += 3;
    }

    /// <summary>Copies a palette block's color maps between the tile and the recording.</summary>
    private void CopyMaps(Av1TileState tile, Av1BlockInfo b, int at, bool toTile)
    {
        Av1SequenceHeader s = tile.Frame.Sequence;
        for (int plane = 0; plane < 2; plane++)
        {
            if (b.PaletteSize[plane] == 0)
            {
                continue;
            }

            int ssx = plane > 0 ? s.SubsamplingX : 0, ssy = plane > 0 ? s.SubsamplingY : 0;
            int size = Math.Max((tile.BlockWidth4 * 4) >> ssx, 4) * Math.Max((tile.BlockHeight4 * 4) >> ssy, 4);
            if (toTile)
            {
                _maps.AsSpan(at, size).CopyTo(tile.ColorMaps[plane]);
            }
            else
            {
                if (_maps.Length < _mapLength + size)
                {
                    Array.Resize(ref _maps, Math.Max(_maps.Length * 2, _mapLength + size));
                }

                tile.ColorMaps[plane].AsSpan(0, size).CopyTo(_maps.AsSpan(_mapLength));
                _mapLength += size;
            }

            at += size;
        }
    }

    private void AddRowStart()
    {
        if (_rows == _rowStarts.Length)
        {
            Array.Resize(ref _rowStarts, _rowStarts.Length * 2);
        }

        _rowStarts[_rows++] = _length;
    }

    private void Add(int value)
    {
        Reserve(1);
        _data[_length++] = value;
    }

    private void Reserve(int count)
    {
        if (_data.Length < _length + count)
        {
            Array.Resize(ref _data, Math.Max(_data.Length * 2, _length + count));
        }
    }
}

/// <summary>
/// A tile's block state for <see cref="Av1Recording.Replay"/>: each block's position and neighbours as the parse set them, with
/// none of the parse's contexts.
/// </summary>
internal sealed class Av1ReplayTile : Av1TileState
{
    /// <summary>Starts replaying tile (<paramref name="tileRow"/>, <paramref name="tileCol"/>) of a frame.</summary>
    internal Av1ReplayTile(Av1Frame frame, int tileRow, int tileCol)
        : base(frame, tileRow, tileCol, context: frame.Context, replay: true)
    {
    }

    /// <summary>Makes <paramref name="b"/> the current block, at its position.</summary>
    internal void Enter(Av1BlockInfo b)
    {
        _b = b;
        SetBlockPosition(b.MiRow, b.MiCol, Av1Tables.MiSizeWide[b.Size], Av1Tables.MiSizeHigh[b.Size]);
    }
}
