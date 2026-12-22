using Egami.FrameThreads;

namespace Egami.Formats.Av1;

/// <summary>
/// A frame's part in frame threads: its tiles' parses are recorded on the caller's thread, then <see cref="Rebuild"/> reconstructs
/// and filters it on a frame worker a superblock row at a time, publishing in <see cref="Progress"/> the luma rows that every
/// in-loop filter has finished, so later frames' predictions read them while the rows below are still being decoded.
/// </summary>
internal sealed partial class Av1Frame
{
    private Av1Recording?[]? _recordings;

    /// <summary>Gets or sets whether the tiles' parses are recorded for <see cref="Rebuild"/>, rather than reconstructed as they parse.</summary>
    internal bool Record { get; set; }

    /// <summary>Gets or sets the frame worker's work that decodes the frame, or null.</summary>
    internal FrameWork? Job { get; set; }

    /// <summary>Gets or sets how many luma rows of the frame are final while a frame worker decodes it; null when nothing does.</summary>
    internal FrameProgress? Progress { get; set; }

    /// <summary>Gets the recording tile <paramref name="tile"/>'s parse goes into, which the frame keeps for its next frames.</summary>
    internal Av1Recording Recording(int tile)
    {
        // Tiles parse on several threads at once: a recording lost to a racing resize would leave its tile unrecorded.
        lock (_tileLock)
        {
            int tiles = Header.TileCols * Header.TileRows;
            if (_recordings is null || _recordings.Length < tiles)
            {
                Array.Resize(ref _recordings, tiles);
            }

            return _recordings[tile] ??= new Av1Recording();
        }
    }

    /// <summary>Gets about how many bytes the frame holds: its planes, the deblocked copies and spares, and its recordings.</summary>
    internal long Bytes
    {
        get
        {
            long bytes = 0;
            foreach (Array? a in (Planes ?? []).Concat(_deblocked ?? []).Concat(_spare ?? []))
            {
                bytes += a is null ? 0 : (long)a.Length * (a is byte[]? 1 : 2);
            }

            foreach (Av1Recording? recording in _recordings ?? [])
            {
                bytes += recording?.Bytes ?? 0;
            }

            return bytes + ((long)Grid.Length * 16);
        }
    }

    /// <summary>
    /// Waits until a reference frame's luma rows that plane <paramref name="plane"/>'s row <paramref name="lastRow"/> lies in are
    /// final, when a frame worker still decodes it.
    /// </summary>
    internal void WaitForRows(int plane, int lastRow)
    {
        if (Progress is { } progress)
        {
            int ssy = plane > 0 ? Sequence.SubsamplingY : 0;
            progress.Wait(0, (Math.Max(lastRow, 0) + 1) << ssy);
        }
    }

    /// <summary>
    /// Reconstructs the recorded tiles a superblock row at a time, the tile columns of a row on the frame's threads, and filters
    /// the rows each finishes, publishing the final rows in <see cref="Progress"/>. A frame with superres filters at the end.
    /// </summary>
    internal void Rebuild(bool filter)
    {
        if (Compact)
        {
            Rebuild<byte>(filter);
        }
        else
        {
            Rebuild<ushort>(filter);
        }
    }

    private void Rebuild<T>(bool filter)
        where T : unmanaged
    {
        Av1FrameHeader h = Header;
        int tileCols = h.TileCols;
        Av1ReplayTile?[] replays = new Av1ReplayTile?[tileCols * h.TileRows];
        int[][] coeffs = new int[tileCols][];
        int sbRows = (MiRows + (1 << SbMiLog2) - 1) >> SbMiLog2;
        RowFilters<T>? rows = filter && h.FrameWidth == h.UpscaledWidth ? new RowFilters<T>(this) : null;
        try
        {
            int tileRow = 0;
            for (int sbRow = 0; sbRow < sbRows; sbRow++)
            {
                CancellationToken.ThrowIfCancellationRequested();
                int miRow = sbRow << SbMiLog2;
                while (miRow >= h.MiRowStarts[tileRow + 1])
                {
                    tileRow++;
                }

                int rowInTile = sbRow - (h.MiRowStarts[tileRow] >> SbMiLog2);
                For(tileCols, col =>
                {
                    int tile = (tileRow * tileCols) + col;
                    Av1ReplayTile replay = replays[tile] ??= new Av1ReplayTile(this, tileRow, col);
                    Recording(tile).Replay(rowInTile, replay, Reconstructor(tile), coeffs[col] ??= new int[32 * 32]);
                });

                rows?.Reconstructed(Math.Min(MiRows, (sbRow + 1) << SbMiLog2) * 4);
            }

            if (filter && rows is null)
            {
                ApplyFilters();
            }
        }
        finally
        {
            rows?.Dispose();
        }
    }

    /// <summary>
    /// The in-loop filters a band of rows at a time, as rows are reconstructed: deblocking bands of 64 luma rows, then CDEF one
    /// band behind (its taps reach 2 rows into the band below), then loop restoration's stripes, which read the deblocked rows 3
    /// past them. The frame comes out as <see cref="ApplyFilters"/> makes it: deblocking a band changes at most 7 rows of the band
    /// above, CDEF reads a copy of the deblocked frame, and each stripe reads only its own CDEF output.
    /// </summary>
    private sealed class RowFilters<T> : IDisposable
        where T : unmanaged
    {
        private readonly Av1Frame _frame;
        private readonly Av1Buffer<int>?[]? _units;
        private readonly bool _cdef;
        private readonly bool _restore;
        private readonly T[][]? _deblocked;
        private readonly Memory<T>[]? _cdefSource;
        private readonly T[][]? _scratch;
        private readonly int _height;
        private readonly int _bands;
        private readonly int _cdefRows;
        private readonly int _stripes;
        private int _bandsDone, _copied, _cdefDone, _stripesDone, _published;

        internal RowFilters(Av1Frame frame)
        {
            _frame = frame;
            _units = Av1LoopFilter.PrepareUnits(frame);
            _cdef = Av1Cdef.Enabled(frame);
            _restore = frame.Restoration.Any(r => r.Type != Av1RestorationType.None);
            _height = frame.MiRows * 4;
            _bands = (_height + 63) >> 6;
            _cdefRows = (frame.MiRows + 15) >> 4;
            _stripes = (_height + 8 + 63) >> 6;
            if (_cdef || _restore)
            {
                _deblocked = frame.DeblockedBuffers<T>();
                _cdefSource = Array.ConvertAll(_deblocked, plane => (Memory<T>)plane);
            }

            if (_restore)
            {
                _scratch = new T[frame.Planes!.Length][];
                for (int plane = 0; plane < _scratch.Length; plane++)
                {
                    _scratch[plane] = frame.ScratchPlane<T>(plane);
                }
            }
        }

        /// <summary>Filters what the first <paramref name="rows"/> luma rows let filter, and publishes the rows that are final.</summary>
        internal void Reconstructed(int rows)
        {
            // The last reconstructed row waits: the next superblock row's intra prediction reads it unfiltered.
            bool all = rows >= _height;
            int bands = all ? _bands : (rows - 1) >> 6;
            for (; _bandsDone < bands; _bandsDone++)
            {
                if (_units is not null)
                {
                    Av1LoopFilter.ApplyBand<T>(_frame, _units, _bandsDone);
                }
            }

            // A band's horizontal edges change up to 7 rows of the band above.
            int deblocked = _bandsDone == _bands ? _height : Math.Max(0, (_bandsDone * 64) - 8);
            if (_deblocked is not null && deblocked > _copied)
            {
                Copy(_copied, deblocked, deblocked == _height);
            }

            _copied = deblocked;

            // A unit row's taps reach 2 rows below it, 1 more in 4:2:0 chroma; with room to spare.
            int cdefRows = deblocked == _height ? _cdefRows : deblocked >= 72 ? ((deblocked - 72) >> 6) + 1 : 0;
            if (cdefRows > _cdefDone)
            {
                if (_cdef)
                {
                    Av1Cdef.FilterRows(_frame, _cdefSource!, _cdefDone, cdefRows);
                }

                _cdefDone = cdefRows;
            }

            int final = _cdefDone == _cdefRows ? _height : _cdefDone * 64;
            if (_restore)
            {
                // Stripe s is luma rows 64s - 8 to 64s + 56; it reads deblocked rows 3 past its end (6 in 4:2:0 chroma).
                int stripes = final == _height && deblocked == _height ? _stripes : Math.Min(final + 8, deblocked) >= 64 ? (Math.Min(final + 8, deblocked) - 64) / 64 + 1 : 0;
                stripes = Math.Min(stripes, _stripes);
                if (stripes > _stripesDone)
                {
                    int from = Math.Max(0, (_stripesDone * 64) - 8), to = stripes == _stripes ? int.MaxValue : (stripes * 64) - 8;
                    Av1Restoration.ApplyRows(_frame, _scratch!, _deblocked!, from, to);
                    _stripesDone = stripes;
                }

                final = _stripesDone == _stripes ? _height : Math.Max(0, (_stripesDone * 64) - 8);
            }

            if (final > _published)
            {
                _published = final;
                _frame.Progress?.Publish(0, final);
            }
        }

        public void Dispose() => Av1LoopFilter.ReturnUnits(_units);

        /// <summary>Copies the deblocked luma rows <paramref name="from"/> to <paramref name="to"/>, and the chroma rows under them.</summary>
        private void Copy(int from, int to, bool last)
        {
            for (int plane = 0; plane < _deblocked!.Length; plane++)
            {
                int ssy = plane > 0 ? _frame.Sequence.SubsamplingY : 0;
                int stride = _frame.Strides[plane];
                T[] samples = _frame.Plane<T>(plane);
                int start = (from >> ssy) * stride, end = last ? samples.Length : (to >> ssy) * stride;
                samples.AsSpan(start, end - start).CopyTo(_deblocked[plane].AsSpan(start));
            }
        }
    }

    /// <summary>Gets arrays the size of the planes, which the frame keeps, for a copy of the deblocked planes.</summary>
    internal T[][] DeblockedBuffers<T>()
    {
        Array[] planes = Planes!;
        if (_deblocked is null || _deblocked.Length != planes.Length)
        {
            _deblocked = new T[planes.Length][];
        }

        T[][] copies = (T[][])_deblocked;
        for (int plane = 0; plane < planes.Length; plane++)
        {
            if (copies[plane] is null || copies[plane].Length != planes[plane].Length)
            {
                copies[plane] = new T[planes[plane].Length];
            }
        }

        return copies;
    }

    /// <summary>Fills the planes from luma row <paramref name="lumaRow"/> down with mid-gray, where a failed rebuild stopped.</summary>
    internal void FillFrom(int lumaRow)
    {
        for (int plane = 0; plane < (Planes?.Length ?? 0); plane++)
        {
            int ssy = plane > 0 ? Sequence.SubsamplingY : 0;
            int start = Math.Min(Planes![plane].Length, ((lumaRow + ssy) >> ssy) * Strides[plane]);
            if (Planes[plane] is byte[] bytes)
            {
                bytes.AsSpan(start).Fill(128);
            }
            else
            {
                ((ushort[])Planes[plane]).AsSpan(start).Fill((ushort)(1 << (Sequence.BitDepth - 1)));
            }
        }
    }

    /// <summary>Gets an array the size of plane <paramref name="plane"/> that the frame keeps, for scratch.</summary>
    internal T[] ScratchPlane<T>(int plane)
    {
        _spare ??= new Array[3];
        if (_spare[plane] is not T[] spare || spare.Length != Planes![plane].Length)
        {
            _spare[plane] = spare = new T[Planes![plane].Length];
        }

        return spare;
    }
}
