using System.Buffers;
using System.Runtime.ExceptionServices;

namespace Egami.Formats.JpegXr;

/// <content>
/// Decoding on several cores, with the same pixels as one thread. The entropy decoding of the next few macroblock rows runs on
/// pool threads while the calling thread transforms and converts the rows before them; with several tile columns, which share
/// no state, each core parses its own columns. The rows pass through a ring of coefficient buffers, and a job the pool has not
/// started when its rows are wanted runs on the calling thread, so a busy pool slows the decode down but never stops it.
/// </content>
internal sealed partial class JpegXrDecoder
{
    // The macroblock rows parsed ahead at a time, and the rows the ring holds: the two in the transform, one batch being read
    // and one being parsed.
    private const int Batch = 4;
    private const int RingRows = (2 * Batch) + 2;

    // Below this many parsed pixels a thread hand-off costs about what it saves.
    private const long ParallelPixels = 256 * 256;

    private ParseJob[]? _jobs;
    private int[][][]? _ring;
    private int[][][]? _alphaRing;

    // The first row no job has been given, the first not yet safe to transform, and the last one the window needs.
    private int _queuedEnd;
    private int _parsedEnd;
    private int _lastParsed;
    private ExceptionDispatchInfo? _error;
    private int _errorRow = int.MaxValue;

    /// <summary>Returns how many threads parse the image's macroblocks ahead of the transform: 0 to do both on one.</summary>
    private static int Parsers(JpegXrImageHeader header, long parsedPixels, int parallelism, bool force)
    {
        // HD Photo 1.0's overlap filter reads each row's quantizers as they are parsed.
        int cores = Math.Min(parallelism, force ? parallelism : Environment.ProcessorCount);
        return cores < 2 || header.SubVersion == 0 || (!force && parsedPixels < ParallelPixels) ? 0 : Math.Min(cores - 1, header.TileColumns.Length);
    }

    // Gives the planes of the calling thread their rows from the ring, and each job planes of its own to parse with.
    private void StartParallel(int count, JpegXrBands bands)
    {
        _ring = RentRing(_primary);
        _alphaRing = _alpha is null ? null : RentRing(_alpha);
        _queuedEnd = _parsedEnd = _nextRow;
        _lastParsed = Math.Min(_header.MbHeight - 1, ((_top + _height - 1) / _samples) + 1);

        // The columns the window needs are dealt out in turn.
        int[] owners = new int[_header.TileColumns.Length];
        for (int column = 0, next = 0; column < owners.Length; column++)
        {
            owners[column] = Needs(column) ? next++ % count : -1;
        }

        _jobs = new ParseJob[count];
        for (int i = 0; i < count; i++)
        {
            JpegXrPlane primary = new(_header, _header.Primary, (int)bands, _scale);
            JpegXrPlane? alpha = _header.Alpha is { } plane ? new JpegXrPlane(_header, plane, (int)bands, _scale) : null;
            primary.Rent(rows: false);
            alpha?.Rent(rows: false);
            _jobs[i] = new ParseJob(this, new Parser(primary, alpha, _tileRow, i, owners));
        }
    }

    private static int[][][] RentRing(JpegXrPlane plane)
    {
        int[][][] ring = new int[RingRows][][];
        for (int slot = 0; slot < RingRows; slot++)
        {
            ring[slot] = new int[plane.Channels][];
            for (int c = 0; c < plane.Channels; c++)
            {
                ring[slot][c] = ArrayPool<int>.Shared.Rent(plane.RowLength(c));
                ring[slot][c].AsSpan().Clear();
            }
        }

        return ring;
    }

    // Waits until macroblock row "row" is parsed, queues the batch after it and binds the transform's planes to the rows.
    private void BindRow(int row)
    {
        if (row < _header.MbHeight && row >= _parsedEnd)
        {
            if (_queuedEnd == _parsedEnd)
            {
                QueueBatch();
            }

            foreach (ParseJob job in _jobs!)
            {
                job.Finish();
                Truncated |= job.Parser.Truncated;
                if (job.Error is { } error && job.ErrorRow < _errorRow)
                {
                    (_error, _errorRow) = (error, job.ErrorRow);
                }
            }

            _parsedEnd = _queuedEnd;
            if (_error is null)
            {
                QueueBatch();
            }
        }

        // Rows above the one that failed are whole, as when one thread decodes.
        if (row >= _errorRow)
        {
            _error!.Throw();
        }

        if (row >= _header.MbHeight)
        {
            // Below the image the transform reads an empty row.
            Clear(_ring![row % RingRows], _primary);
            if (_alphaRing is { } alphas)
            {
                Clear(alphas[row % RingRows], _alpha!);
            }
        }

        int above = (row + RingRows - 1) % RingRows;
        _primary.Bind(_ring![row % RingRows], _ring[above]);
        _alpha?.Bind(_alphaRing![row % RingRows], _alphaRing[above]);

        static void Clear(int[][] rows, JpegXrPlane plane)
        {
            for (int c = 0; c < plane.Channels; c++)
            {
                rows[c].AsSpan(0, plane.RowLength(c)).Clear();
            }
        }
    }

    private void QueueBatch()
    {
        int from = _queuedEnd;
        int to = Math.Min(from + Batch, _lastParsed + 1);
        if (to <= from)
        {
            return;
        }

        _queuedEnd = to;
        foreach (ParseJob job in _jobs!)
        {
            job.Start(from, to);
        }
    }

    // Waits for the jobs before their buffers go back to the pool.
    private void ReleaseParallel()
    {
        if (_jobs is { } jobs)
        {
            _jobs = null;
            foreach (ParseJob job in jobs)
            {
                job.Dispose();
            }
        }

        ReturnRing(ref _ring);
        ReturnRing(ref _alphaRing);

        static void ReturnRing(ref int[][][]? ring)
        {
            if (ring is null)
            {
                return;
            }

            foreach (int[][] rows in ring)
            {
                foreach (int[] channel in rows)
                {
                    ArrayPool<int>.Shared.Return(channel);
                }
            }

            ring = null;
        }
    }

    // What one thread parses with: planes of its own (the decoder's, when there is one thread) and its tile columns.
    private sealed class Parser(JpegXrPlane primary, JpegXrPlane? alpha, int tileRow, int index, int[]? owners)
    {
        public JpegXrPlane Primary { get; } = primary;

        public JpegXrPlane? Alpha { get; } = alpha;

        public int TileRow { get; set; } = tileRow;

        public bool Truncated { get; set; }

        public bool Owns(int column) => owners is null || owners[column] == index;
    }

    // One parser's work on a batch of rows, run by a pool thread or, when none has taken it, by the thread that needs it.
    private sealed class ParseJob(JpegXrDecoder decoder, Parser parser) : IThreadPoolWorkItem, IDisposable
    {
        private const int Idle = 0;
        private const int Queued = 1;
        private const int Running = 2;

        private readonly ManualResetEventSlim _done = new(initialState: true);
        private int _state;
        private int _from;
        private int _to;

        public Parser Parser { get; } = parser;

        public ExceptionDispatchInfo? Error { get; private set; }

        public int ErrorRow { get; private set; }

        public void Start(int from, int to)
        {
            (_from, _to) = (from, to);
            _done.Reset();
            Volatile.Write(ref _state, Queued);
            ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
        }

        public void Execute()
        {
            if (Interlocked.CompareExchange(ref _state, Running, Queued) == Queued)
            {
                Run();
            }
        }

        public void Finish()
        {
            Execute();
            _done.Wait();
        }

        public void Dispose()
        {
            // Work nobody has started is dropped; work under way is waited for.
            if (Interlocked.CompareExchange(ref _state, Idle, Queued) != Queued)
            {
                _done.Wait();
            }

            Parser.Primary.Release();
            Parser.Alpha?.Release();
            _done.Dispose();
        }

        private void Run()
        {
            int row = _from;
            try
            {
                for (; row < _to && Error is null; row++)
                {
                    decoder.ParseIntoRing(Parser, row);
                }
            }
#pragma warning disable CA1031 // Rethrown on the decoding thread when it reaches the row.
            catch (Exception e)
#pragma warning restore CA1031
            {
                (Error, ErrorRow) = (ExceptionDispatchInfo.Capture(e), row);
            }
            finally
            {
                Volatile.Write(ref _state, Idle);
                _done.Set();
            }
        }
    }

    private void ParseIntoRing(Parser parser, int row)
    {
        parser.Primary.Bind(_ring![row % RingRows], null);
        parser.Alpha?.Bind(_alphaRing![row % RingRows], null);

        int[] columns = _header.TileColumns;
        for (int column = 0; column < columns.Length; column++)
        {
            if (parser.Owns(column) && Needs(column))
            {
                int end = column + 1 < columns.Length ? columns[column + 1] : _header.MbWidth;
                parser.Primary.Clear(columns[column], end);
                parser.Alpha?.Clear(columns[column], end);
            }
        }

        DecodeRow(parser, row);
        parser.Primary.AdvancePrediction();
        parser.Alpha?.AdvancePrediction();
    }
}
