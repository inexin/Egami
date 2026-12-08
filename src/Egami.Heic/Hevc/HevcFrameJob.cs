using Egami.FrameThreads;

namespace Egami.Heic.Hevc;

/// <summary>
/// A picture decoded on a frame worker (V10 stage B): the slice segments whose headers and reference lists the caller's thread
/// worked out, decoded chain after chain in tile-scan order with the in-loop filters close behind. Once a CTB row is decoded its
/// motion goes to <see cref="HevcColMotion"/> for later pictures' temporal prediction (progress lane 1); the row above it is
/// deblocked, and the row above that gets SAO and is final (lane 0), so later pictures that predict from it start before this
/// one ends. Damaged slice data is concealed (<see cref="HevcDecoder.Conceal"/>) and its error kept on the picture, which
/// the stream decoder raises when the picture comes out unless errors are concealed. Jobs and their buffers are reused.
/// </summary>
internal sealed class HevcFrameJob : FrameWork
{
    private readonly ushort[][] _deblocked = [[], [], []];
    private int[] _rowCtbs = [];
    private Action<int>? _ctbDecoded;
    private HevcPicture _picture = null!;
    private readonly object _gate = new();
    private bool _sao;
    private bool _shared;

    // CTB rows decoded from the top without a gap, deblocked but their last eight lines, and given SAO (final); luma lines
    // copied for SAO.
    private int _decodedRows;
    private int _filteredRows;
    private int _finalRows;
    private int _copiedLines;

    /// <summary>Gets the picture's slice segments, in order.</summary>
    internal List<HevcSegment> Segments { get; private set; } = [];

    /// <summary>Gets the pictures whose <see cref="HevcPicture.UseCount"/> the job holds.</summary>
    internal List<HevcPicture> Uses { get; } = [];

    /// <summary>
    /// Gets or sets how many threads the picture's chains (wavefront rows, tiles) decode on: more than one only when few pictures
    /// fit in flight, as at 4K. Its rows are then published only when the picture is done.
    /// </summary>
    internal int Parallelism { get; set; } = 1;

    /// <summary>Gets the picture's buffer entry.</summary>
    internal HevcDpbPicture Current { get; private set; } = null!;

    /// <summary>
    /// Gets ready to decode <paramref name="current"/> from <paramref name="segments"/>, which the job takes; the list the job
    /// had before comes back, empty, for the caller's next picture.
    /// </summary>
    internal List<HevcSegment> Prepare(HevcDpbPicture current, List<HevcSegment> segments)
    {
        List<HevcSegment> spare = Segments;
        spare.Clear();
        Segments = segments;
        Current = current;
        _picture = current.Picture;
        HevcSps sps = _picture.Sps;
        if (_rowCtbs.Length < sps.HeightInCtbs)
        {
            _rowCtbs = new int[sps.HeightInCtbs];
        }

        _rowCtbs.AsSpan(0, sps.HeightInCtbs).Clear();
        _decodedRows = _filteredRows = _finalRows = _copiedLines = 0;
        _sao = false;
        if (sps.SaoEnabled)
        {
            foreach (HevcSegment segment in segments)
            {
                _sao |= segment.Slice.SaoLuma || segment.Slice.SaoChroma;
            }
        }

        if (_sao)
        {
            for (int c = 0; c < _picture.Planes.Length; c++)
            {
                if (_deblocked[c].Length != _picture.Planes[c].Length)
                {
                    _deblocked[c] = new ushort[_picture.Planes[c].Length];
                }
            }
        }

        // What the job's decoding reads of other pictures stays until it is retired.
        foreach (HevcSegment segment in segments)
        {
            if (segment.Refs is not { } refs)
            {
                continue;
            }

            foreach (HevcDpbPicture[] list in refs.Lists)
            {
                foreach (HevcDpbPicture p in list)
                {
                    if (!Uses.Contains(p.Picture))
                    {
                        Uses.Add(p.Picture);
                        p.Picture.UseCount++;
                    }
                }
            }
        }

        return spare;
    }

    /// <summary>Lets go of the pictures the job read and its segments, once it is retired in decode order.</summary>
    internal void Retire()
    {
        foreach (HevcPicture p in Uses)
        {
            p.UseCount--;
        }

        Uses.Clear();
        Segments.Clear();
        Current = null!;
        _picture = null!;
    }

    /// <inheritdoc/>
    protected override void Execute()
    {
        HevcPicture picture = _picture;
        HevcSps sps = picture.Sps;
        Segments[^1].EndTs = picture.Layout.TsToRs.Length;
        HevcChainSet set = new(HevcDecoder.Chains(picture, Segments), Parallelism, CancellationToken.None) { CtbDecoded = _ctbDecoded ??= CtbDecoded };
        _shared = set.Shared;
        try
        {
            set.Decode(picture);
        }
        catch (CorruptDataException e)
        {
            Exception error = e;
            if (_shared)
            {
                // Chains on several threads stop wherever they were: decoded again one after another, the picture keeps what
                // a single thread decodes, and is filtered again from the top. None of its rows was published yet.
                set = new HevcChainSet(HevcDecoder.Chains(picture, Segments), 1, CancellationToken.None);
                try
                {
                    set.Decode(picture);
                }
                catch (CorruptDataException again)
                {
                    error = again;
                }

                _decodedRows = _filteredRows = _finalRows = _copiedLines = 0;
            }

            // The coding tree blocks before the damage stay; the rest are concealed the same way on any number of threads.
            HevcDecoder.Conceal(picture, set.Decoded);
            Current.Error = error;
        }

        // The rows left: their motion, filters and SAO, then every row is final.
        int rows = sps.HeightInCtbs;
        picture.ColMotion!.Update(picture, _decodedRows << (sps.CtbLog2Size - 4), int.MaxValue);
        _decodedRows = rows;
        while (_filteredRows < rows)
        {
            FilterRow(_filteredRows);
        }

        HevcLoopFilter.DeblockLines(picture, FirstPassEnd(rows - 1), picture.Height4);
        if (_sao)
        {
            CopyDeblocked(sps.Height);
            HevcLoopFilter.SaoRows(picture, _deblocked, _finalRows, rows);
        }

        _finalRows = rows;
        picture.Progress!.Release();
    }

    /// <inheritdoc/>
    protected override void OnFailed()
    {
        Current.Error ??= Error;
        _picture.Progress?.Release();
    }

    /// <summary>
    /// Counts a decoded CTB; when that completes the rows above, takes their motion, deblocks a row once the row below it is
    /// decoded, gives SAO to a row once the row below it is deblocked, and publishes what is final.
    /// </summary>
    private void CtbDecoded(int ctbAddrRs)
    {
        if (_shared)
        {
            lock (_gate)
            {
                RowsDecoded(ctbAddrRs);
            }
        }
        else
        {
            RowsDecoded(ctbAddrRs);
        }
    }

    /// <summary>The work of <see cref="CtbDecoded"/>, on one thread at a time.</summary>
    private void RowsDecoded(int ctbAddrRs)
    {
        HevcPicture picture = _picture;
        HevcSps sps = picture.Sps;
        int widthCtbs = sps.WidthInCtbs;
        if (++_rowCtbs[ctbAddrRs / widthCtbs] != widthCtbs)
        {
            return;
        }

        int decoded = _decodedRows;
        while (decoded < sps.HeightInCtbs && _rowCtbs[decoded] == widthCtbs)
        {
            decoded++;
        }

        if (decoded == _decodedRows)
        {
            return;
        }

        int log2 = sps.CtbLog2Size;
        picture.ColMotion!.Update(picture, _decodedRows << (log2 - 4), decoded << (log2 - 4));
        _decodedRows = decoded;
        FrameProgress progress = picture.Progress!;
        if (!_shared)
        {
            progress.Publish(1, decoded << log2);
        }

        while (_filteredRows < decoded)
        {
            FilterRow(_filteredRows);
        }

        // The rows above the last one filtered are final but for SAO; the last one but for its last 12 lines, which the
        // filtering of the next row still changes. The last line of the picture is published only when the job ends: until
        // then the picture is not complete, so it is neither output nor used again.
        int final = _filteredRows - 1;
        if (_sao)
        {
            if (final > _finalRows)
            {
                // SAO of a row reads the deblocked line below it, the first of the next row, which is already final.
                CopyDeblocked((final << log2) + 1);
                HevcLoopFilter.SaoRows(picture, _deblocked, _finalRows, final);
                _finalRows = final;
                if (!_shared)
                {
                    progress.Publish(0, final << log2);
                }
            }
        }
        else
        {
            _finalRows = final;
            if (!_shared)
            {
                progress.Publish(0, Math.Min((_filteredRows << log2) - 12, sps.Height - 1));
            }
        }
    }

    /// <summary>
    /// Deblocks decoded CTB row <paramref name="row"/> but its last two 4x4 rows, which hold the line the row below predicts
    /// from, after those two of the row above, which ends the row above.
    /// </summary>
    private void FilterRow(int row)
    {
        HevcPicture picture = _picture;
        int start = row << (picture.Sps.CtbLog2Size - 2);
        if (row > 0)
        {
            HevcLoopFilter.DeblockLines(picture, FirstPassEnd(row - 1), start);
        }

        HevcLoopFilter.DeblockLines(picture, start, FirstPassEnd(row));
        _filteredRows = row + 1;
    }

    /// <summary>
    /// Where the first pass over CTB row <paramref name="row"/> ends, in 4x4 block rows: before its last two, but past its first
    /// two, so the first pass always takes the row's top edge. Only the picture's last row can be as short as two (eight lines),
    /// and no row below reads it.
    /// </summary>
    private int FirstPassEnd(int row)
    {
        HevcPicture picture = _picture;
        int rowHeight4 = 1 << (picture.Sps.CtbLog2Size - 2);
        int start = row * rowHeight4, end = Math.Min(start + rowHeight4, picture.Height4);
        return Math.Min(end, Math.Max(start + 2, end - 2));
    }

    /// <summary>Copies the deblocked samples of every component from the lines copied so far up to luma line <paramref name="lines"/>.</summary>
    private void CopyDeblocked(int lines)
    {
        HevcPicture picture = _picture;
        HevcSps sps = picture.Sps;
        lines = Math.Min(lines, sps.Height);
        if (lines <= _copiedLines)
        {
            return;
        }

        for (int c = 0; c < picture.Planes.Length; c++)
        {
            int sy = c == 0 ? 1 : sps.SubHeightC, stride = picture.Widths[c];
            int from = _copiedLines / sy * stride, to = Math.Min(picture.Heights[c], (lines + sy - 1) / sy) * stride;
            picture.Planes[c].AsSpan(from, to - from).CopyTo(_deblocked[c].AsSpan(from));
        }

        _copiedLines = lines;
    }
}
