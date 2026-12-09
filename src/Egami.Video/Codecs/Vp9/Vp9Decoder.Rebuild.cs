namespace Egami.Video.Codecs.Vp9;

/// <summary>
/// A frame decoded in two passes, for frame threads: the parse pass reads every block's modes and coefficient tokens on the
/// calling thread and keeps the blocks and their dequantized coefficients, and the rebuild pass predicts and reconstructs the
/// blocks from them, in the same order, on a frame worker. The pixels equal those of the one-pass decode, which interleaves the
/// two per block: the tokens never depend on pixels. FFmpeg's VP9 decoder splits its frames this way for its frame threads; only
/// that documented idea is used.
/// </summary>
internal sealed partial class Vp9Decoder<T>
{
    internal sealed partial class Tile
    {
        // A block of the parse pass: its position and size, and whether its tokens were coded (not skipped when read).
        private int[] _blocks = [];
        private int _blockCount;

        // Each superblock row's blocks, by superblock row.
        private int[] _rowStart = [];
        private int[] _rowEnd = [];

        // Each transform block's end of block, then that many coefficients in scan order, for the blocks with tokens.
        private int[] _coefs = [];
        private int _coefCount;
        private int _coefRead;

        /// <summary>Starts a frame's parse pass: no blocks or coefficients kept yet.</summary>
        public void BeginFrame(int sbRows)
        {
            _blockCount = 0;
            _coefCount = 0;
            _coefRead = 0;
            if (_rowStart.Length < sbRows)
            {
                _rowStart = new int[sbRows];
                _rowEnd = new int[sbRows];
            }

            Array.Clear(_rowStart, 0, sbRows);
            Array.Clear(_rowEnd, 0, sbRows);
        }

        /// <summary>Reconstructs the tile's blocks of one superblock row from what the parse pass kept.</summary>
        public void RebuildRow(int miRow)
        {
            int sbRow = miRow >> 3;
            for (int i = _rowStart[sbRow]; i < _rowEnd[sbRow]; i++)
            {
                RebuildBlock(i);
            }
        }

        private void ParseBlock(int miRow, int miCol, int bsize, int bwl, int bhl)
        {
            Vp9Decoder<T> d = _d;
            int bw = 1 << (bwl - 1), bh = 1 << (bhl - 1);
            int xMis = Math.Min(bw, d._miCols - miCol), yMis = Math.Min(bh, d._miRows - miRow);
            int cols = d._miCols;
            int index = (miRow * cols) + miCol;
            for (int y = 0; y < yMis; y++)
            {
                d._miGrid.AsSpan(index + (y * cols), xMis).Fill(index);
            }

            ref Vp9ModeInfo mi = ref d._mi[index];
            mi.SbType = (byte)bsize;
            SetBlock(miRow, miCol, bwl, bhl);

            if (bsize >= Vp9Tables.Block8x8 && (d._subX != 0 || d._subY != 0) &&
                Vp9Tables.SsSizeLookup[(bsize * 4) + (d._subX * 2) + d._subY] == Vp9Tables.BlockInvalid)
            {
                throw new CorruptDataException("VP9", -1, "A block size has no chroma block at this subsampling.");
            }

            ReadModeInfo(miRow, miCol, xMis, yMis);

            if (mi.Skip != 0)
            {
                ResetSkipContext();
            }

            if (mi.IsInter)
            {
                // The one-pass decode finds a reference it cannot scale from when it predicts the block, before its tokens.
                for (int reference = 0; reference < (mi.HasSecondRef ? 2 : 1); reference++)
                {
                    if (!d._scales[mi.Ref(reference) - Vp9Tables.LastFrame].IsValid)
                    {
                        throw new CorruptDataException("VP9", -1, "A reference frame has a size this frame cannot predict from.");
                    }
                }
            }

            bool tokens = mi.Skip == 0;
            AddBlock(miRow, miCol, bsize, bwl, bhl, tokens);
            if (tokens)
            {
                int eobTotal = 0;
                for (int plane = 0; plane < 3; plane++)
                {
                    int txSize = plane == 0 ? mi.TxSize : UVTxSize(ref mi, plane);
                    int step = 1 << txSize;
                    SetMaxBlocks(plane, out int maxWide, out int maxHigh);
                    for (int row = 0; row < maxHigh; row += step)
                    {
                        for (int col = 0; col < maxWide; col += step)
                        {
                            Vp9Scan scan = Scan(ref mi, plane, row, col, txSize, out _);
                            int eob = DecodeBlockTokens(plane, scan, col, row, txSize, mi.SegmentId, ref mi);
                            KeepCoefficients(eob, scan);
                            eobTotal += eob;
                        }
                    }
                }

                if (mi.IsInter && bsize >= Vp9Tables.Block8x8 && eobTotal == 0)
                {
                    mi.Skip = 1;
                }
            }

            if (_r.HasError)
            {
                Corrupted = true;
            }

            if (d._header.LoopFilterLevel != 0)
            {
                d._loopFilter.BuildMask(ref mi, miRow, miCol, bw, bh);
            }
        }

        private void RebuildBlock(int block)
        {
            Vp9Decoder<T> d = _d;
            int position = _blocks[2 * block], shape = _blocks[(2 * block) + 1];
            int miRow = position >> 16, miCol = position & 0xffff;
            int bwl = (shape >> 8) & 15, bhl = (shape >> 12) & 15;
            bool tokens = (shape & (1 << 16)) != 0;
            SetBlock(miRow, miCol, bwl, bhl);
            ref Vp9ModeInfo mi = ref d._mi[_miIndex];
            Vp9Frame<T> frame = d._current!;
            if (!mi.IsInter)
            {
                for (int plane = 0; plane < 3; plane++)
                {
                    int txSize = plane == 0 ? mi.TxSize : UVTxSize(ref mi, plane);
                    int step = 1 << txSize;
                    SetMaxBlocks(plane, out int maxWide, out int maxHigh);
                    for (int row = 0; row < maxHigh; row += step)
                    {
                        for (int col = 0; col < maxWide; col += step)
                        {
                            RebuildIntra(ref mi, frame, plane, row, col, txSize, tokens);
                        }
                    }
                }

                return;
            }

            BuildInterPredictors(ref mi, miRow, miCol);
            if (!tokens)
            {
                return;
            }

            for (int plane = 0; plane < 3; plane++)
            {
                int txSize = plane == 0 ? mi.TxSize : UVTxSize(ref mi, plane);
                int step = 1 << txSize;
                SetMaxBlocks(plane, out int maxWide, out int maxHigh);
                int stride = frame.Strides[plane];
                for (int row = 0; row < maxHigh; row += step)
                {
                    for (int col = 0; col < maxWide; col += step)
                    {
                        Vp9Scan scan = Vp9Scan.Default(txSize);
                        int eob = TakeCoefficients(scan);
                        if (eob > 0)
                        {
                            int x0 = ((_miCol * 8) >> _ssX[plane]) + (4 * col);
                            int y0 = ((_miRow * 8) >> _ssY[plane]) + (4 * row);
                            InverseTransform(frame.Plane(plane).Slice((y0 * stride) + x0), stride, txSize, Vp9Tables.DctDct, eob, scan);
                        }
                    }
                }
            }
        }

        private void RebuildIntra(ref Vp9ModeInfo mi, Vp9Frame<T> frame, int plane, int row, int col, int txSize, bool tokens)
        {
            int stride = frame.Strides[plane];
            int x0 = ((_miCol * 8) >> _ssX[plane]) + (4 * col);
            int y0 = ((_miRow * 8) >> _ssY[plane]) + (4 * row);
            int dst = (y0 * stride) + x0;
            Span<T> pixels = frame.Plane(plane);
            Vp9Scan scan = Scan(ref mi, plane, row, col, txSize, out int mode);
            bool haveTop = row != 0 || _aboveMi >= 0;
            bool haveLeft = col != 0 || _leftMi >= 0;
            bool haveRight = col + (1 << txSize) < (1 << _n4Wl[plane]);
            Vp9Intra<T>.Predict(pixels, dst, stride, mode, txSize, haveTop, haveLeft, haveRight, _toRightEdge < 0, _toBottomEdge < 0,
                x0, y0, frame.AlignedWidth(plane), frame.AlignedHeight(plane), _d._bitDepth);
            if (tokens)
            {
                int eob = TakeCoefficients(scan);
                if (eob > 0)
                {
                    int txType = plane != 0 || _d._lossless ? Vp9Tables.DctDct : Vp9Tables.IntraModeToTxTypeLookup[mode];
                    InverseTransform(pixels.Slice(dst), stride, txSize, txType, eob, scan);
                }
            }
        }

        /// <summary>The scan of a transform block, as the one-pass decode picks it, and for an intra block its prediction mode.</summary>
        private Vp9Scan Scan(ref Vp9ModeInfo mi, int plane, int row, int col, int txSize, out int mode)
        {
            if (mi.IsInter)
            {
                mode = 0;
                return Vp9Scan.Default(txSize);
            }

            mode = plane == 0 ? mi.Mode : mi.UVMode;
            if (mi.SbType < Vp9Tables.Block8x8 && plane == 0)
            {
                mode = mi.Bmi[(row << 1) + col].Mode;
            }

            return plane != 0 || _d._lossless ? Vp9Scan.Default(txSize) : Vp9Scan.For(txSize, Vp9Tables.IntraModeToTxTypeLookup[mode]);
        }

        /// <summary>Sets up the block being decoded (set_offsets): its edges and its above and left neighbours.</summary>
        private void SetBlock(int miRow, int miCol, int bwl, int bhl)
        {
            Vp9Decoder<T> d = _d;
            int bw = 1 << (bwl - 1), bh = 1 << (bhl - 1);
            int cols = d._miCols;
            int index = (miRow * cols) + miCol;
            _miRow = miRow;
            _miCol = miCol;
            _miIndex = index;
            for (int p = 0; p < 3; p++)
            {
                _n4W[p] = (bw << 1) >> _ssX[p];
                _n4H[p] = (bh << 1) >> _ssY[p];
                _n4Wl[p] = bwl - _ssX[p];
                _n4Hl[p] = bhl - _ssY[p];
            }

            _toTopEdge = -(miRow * 8 * 8);
            _toBottomEdge = (d._miRows - bh - miRow) * 8 * 8;
            _toLeftEdge = -(miCol * 8 * 8);
            _toRightEdge = (d._miCols - bw - miCol) * 8 * 8;
            _aboveMi = miRow != 0 ? d._miGrid[index - cols] : -1;
            _leftMi = miCol > MiColStart ? d._miGrid[index - 1] : -1;
        }

        private void AddBlock(int miRow, int miCol, int bsize, int bwl, int bhl, bool tokens)
        {
            if (_blocks.Length < (2 * _blockCount) + 2)
            {
                Array.Resize(ref _blocks, Math.Max(256, _blocks.Length * 2));
            }

            _blocks[2 * _blockCount] = (miRow << 16) | miCol;
            _blocks[(2 * _blockCount) + 1] = bsize | (bwl << 8) | (bhl << 12) | (tokens ? 1 << 16 : 0);
            _blockCount++;
        }

        /// <summary>Keeps a transform block's coefficients for the rebuild pass and clears them from the scratch, as its inverse transform would.</summary>
        private void KeepCoefficients(int eob, Vp9Scan scan)
        {
            if (_coefs.Length < _coefCount + eob + 1)
            {
                Array.Resize(ref _coefs, Math.Max(_coefCount + eob + 1, Math.Max(4096, _coefs.Length * 2)));
            }

            int[] coefs = _coefs, dq = _dq;
            int at = _coefCount;
            coefs[at++] = eob;
            ReadOnlySpan<short> order = scan.Order;
            for (int i = 0; i < eob; i++)
            {
                int position = order[i];
                coefs[at++] = dq[position];
                dq[position] = 0;
            }

            _coefCount = at;
        }

        /// <summary>Puts a transform block's kept coefficients back in the scratch and returns its end of block.</summary>
        private int TakeCoefficients(Vp9Scan scan)
        {
            int[] coefs = _coefs, dq = _dq;
            int at = _coefRead;
            int eob = coefs[at++];
            ReadOnlySpan<short> order = scan.Order;
            for (int i = 0; i < eob; i++)
            {
                dq[order[i]] = coefs[at++];
            }

            _coefRead = at;
            return eob;
        }
    }
}
