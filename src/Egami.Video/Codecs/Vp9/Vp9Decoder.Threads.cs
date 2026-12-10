using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

using Egami.FrameThreads;

namespace Egami.Video.Codecs.Vp9;

/// <summary>
/// Frame threads (V10 stage D). A frame's headers and its parse pass (every block's modes and tokens, the probability adaptation
/// and the reference slots) run on the calling thread, in order, so the next frame's parse starts from the adapted
/// probabilities, motion vectors and segment map at once and every error is found where the one-thread decode finds it. The
/// rebuild pass (prediction, reconstruction and the loop filter) runs on a frame worker, publishing rows as they become final,
/// while the next frames are parsed; a frame that predicts from one still rebuilding waits for the rows its vectors reach.
/// </summary>
/// <remarks>
/// Each frame in flight has a decoder of its own, a lane, holding what its rebuild pass reads: its mode info, loop filter masks,
/// tiles with their kept blocks and coefficients, its frame and references. What carries from frame to frame (slots, probability
/// contexts, segmentation, loop filter deltas, the motion vectors and segment maps the next frame reads) is the stream's: a lane
/// shares the stream decoder's objects for it and copies its values in before its parse and back after. FFmpeg's VP9 decoder
/// documents this split for its frame threads; only that idea is used.
/// </remarks>
internal sealed partial class Vp9Decoder<T>
{
    private readonly List<Vp9Decoder<T>> _inFlight = [];
    private readonly Stack<Vp9Decoder<T>> _spareLanes = new();
    private FrameWorkers? _frameWorkers;
    private RebuildJob? _job;
    private readonly bool _parseOnly;
    private bool _rebuildPending;
    private bool _disposed;

    /// <summary>Makes a lane of <paramref name="stream"/>: it shares the stream's state objects and keeps its own per-frame data.</summary>
    private Vp9Decoder(Vp9Decoder<T> stream)
        : this(stream._memory)
    {
        _pool = stream._pool;
        _slots = stream._slots;
        _contexts = stream._contexts;
        _contextInitialized = stream._contextInitialized;
        _fc = stream._fc;
        _counts = stream._counts;
        _refDeltas = stream._refDeltas;
        _modeDeltas = stream._modeDeltas;
        _segTreeProbs = stream._segTreeProbs;
        _segPredProbs = stream._segPredProbs;
        _featureMask = stream._featureMask;
        _featureData = stream._featureData;
        _refSignBias = stream._refSignBias;
        _compVarRef = stream._compVarRef;
        _yDequant = stream._yDequant;
        _uvDequant = stream._uvDequant;
        _aboveContext = stream._aboveContext;
        MaxParallelism = stream.MaxParallelism;
        Limits = stream.Limits;
        _parseOnly = true;
    }

    /// <summary>Gets how many frame workers may rebuild frames; 0 or 1 decodes each frame whole in <see cref="DecodeFrame"/>.</summary>
    public int FrameThreads { get; init; }

    /// <summary>Gets the most frames in flight with frame threads; 0 lets the decoder choose.</summary>
    public int MaxFramesInFlight { get; init; }

    /// <summary>Gets the most frames that were in flight at once, for tests.</summary>
    internal int PeakInFlight { get; private set; }

    /// <summary>Takes a hold on a frame (one <see cref="FrameToShow"/> gave) so it is not reused until <see cref="Unhold"/>.</summary>
    internal static void Hold(Vp9Frame<T> frame) => frame.RefCount++;

    /// <summary>Lets go of a hold; a frame of a disposed decoder is freed once nothing holds it.</summary>
    internal void Unhold(Vp9Frame<T> frame)
    {
        Release(frame);
        if (_disposed && frame.RefCount == 0)
        {
            frame.Dispose();
        }
    }

    /// <summary>Waits until every frame in flight is rebuilt.</summary>
    internal void WaitForFrames()
    {
        foreach (Vp9Decoder<T> lane in _inFlight)
        {
            lane._job!.WaitDone();
        }

        RetireFinished();
    }

    private int DecodeFrameThreaded(ReadOnlySpan<byte> data, out Vp9FrameResult result)
    {
        RetireFinished();
        int limit = FrameLimit();
        if (limit < 2)
        {
            // Too large for two frames in flight: whole frames, their rows in parallel, as without frame threads.
            return DecodeFrameHere(data, out result);
        }

        while (_inFlight.Count >= limit)
        {
            _inFlight[0]._job!.WaitDone();
            RetireFinished();
        }

        Vp9Decoder<T> lane = _spareLanes.TryPop(out Vp9Decoder<T>? spare) ? spare : new Vp9Decoder<T>(this);
        lane.TakeStreamState(this);
        int end;
        try
        {
            end = lane.DecodeFrameHere(data, out result);
        }
        catch
        {
            TakeStreamState(lane);
            FrameToShow = null;
            _spareLanes.Push(lane);
            throw;
        }

        TakeStreamState(lane);
        FrameToShow = lane.FrameToShow;
        if (!lane._rebuildPending)
        {
            // A frame shown again (show_existing_frame) has nothing to rebuild.
            _spareLanes.Push(lane);
            return end;
        }

        lane._rebuildPending = false;
        for (int i = 0; i < 3; i++)
        {
            if (lane._activeRefs[i] is { } reference)
            {
                reference.RefCount++;
            }
        }

        lane._job ??= new RebuildJob(lane);
        _frameWorkers ??= new FrameWorkers(FrameThreads, "Egami VP9 frame worker");
        _inFlight.Add(lane);
        PeakInFlight = Math.Max(PeakInFlight, _inFlight.Count);
        _frameWorkers.Start(lane._job);
        if (FrameDecoded is { } decoded)
        {
            // The test hook sees each frame whole, with its adapted probabilities, so it waits for it.
            lane._job.WaitDone();
            RetireFinished();
            decoded(lane._current!, _fc.P);
        }

        return end;
    }

    /// <summary>
    /// How many frames may be in flight: up to <see cref="FrameThreads"/>, and as many as fit about 200 MB of extra buffers (a
    /// frame in flight holds its buffer and its kept coefficients) and the context's byte limit beside the nine buffers the
    /// stream itself may hold; no more than <see cref="MaxFramesInFlight"/> when set.
    /// </summary>
    private int FrameLimit()
    {
        if (_width == 0)
        {
            return 2;
        }

        long bytes = (long)((_width + 63) & ~63) * ((_height + 63) & ~63) * 3 * Unsafe.SizeOf<T>();
        long limit = Math.Clamp(200_000_000 / (2 * bytes), 2, FrameThreads);
        limit = Math.Min(limit, (Limits.MaxTotalBytes / bytes) - 9);
        if (MaxFramesInFlight > 0)
        {
            limit = Math.Min(limit, MaxFramesInFlight);
        }

        return (int)Math.Max(1, limit);
    }

    /// <summary>Retires the frames at the front of the flight that are rebuilt, in decode order: their holds go, their lanes are free.</summary>
    private void RetireFinished()
    {
        int done = 0;
        Exception? error = null;
        while (done < _inFlight.Count && _inFlight[done]._job!.IsDone)
        {
            Vp9Decoder<T> lane = _inFlight[done];
            error ??= lane._job!.Error;
            Unhold(lane._current!);
            for (int i = 0; i < 3; i++)
            {
                if (lane._activeRefs[i] is { } reference)
                {
                    Unhold(reference);
                }
            }

            _spareLanes.Push(lane);
            done++;
        }

        _inFlight.RemoveRange(0, done);
        if (error is not null)
        {
            // The parse pass finds every broken frame, so a rebuild that fails is a bug: it is not hidden.
            ExceptionDispatchInfo.Throw(error);
        }
    }

    /// <summary>Waits for the frames in flight and lets the frame workers end.</summary>
    private void CloseFrameThreads()
    {
        foreach (Vp9Decoder<T> lane in _inFlight)
        {
            lane._job!.WaitDone();
        }

        try
        {
            RetireFinished();
        }
        finally
        {
            _frameWorkers?.Dispose();
            _frameWorkers = null;
        }
    }

    /// <summary>Takes the stream's values from another decoder of the stream (the stream decoder or a lane).</summary>
    private void TakeStreamState(Vp9Decoder<T> from)
    {
        _segEnabled = from._segEnabled;
        _segUpdateMap = from._segUpdateMap;
        _segTemporalUpdate = from._segTemporalUpdate;
        _segAbsDelta = from._segAbsDelta;
        _lastFrameKey = from._lastFrameKey;
        _lastIntraOnly = from._lastIntraOnly;
        _lastShowFrame = from._lastShowFrame;
        _frameKey = from._frameKey;
        _intraOnly = from._intraOnly;
        _lastWidth = from._lastWidth;
        _lastHeight = from._lastHeight;
        _width = from._width;
        _height = from._height;
        _bitDepth = from._bitDepth;
        _subX = from._subX;
        _subY = from._subY;
        _colorSpace = from._colorSpace;
        _colorRange = from._colorRange;
        _needResync = from._needResync;
        _segMapCurrent = from._segMapCurrent;
        _segMapLast = from._segMapLast;
        _mvsCurrent = from._mvsCurrent;
        _mvsPrevious = from._mvsPrevious;
        _abovePartition = from._abovePartition;
        _data = from._data;
    }

    /// <summary>The rebuild pass of a lane's frame: superblock rows left to right, the loop filter a row behind, rows published as they become final.</summary>
    private void Rebuild()
    {
        Vp9Frame<T> frame = _current!;
        FrameProgress progress = frame.Progress!;
        int tileCols = 1 << _header.TileColsLog2;
        bool filter = _header.LoopFilterLevel != 0;

        // The filter of the row below still changes up to 7 rows above it, in each plane: luma rows count for chroma too.
        int changing = 8 << _subY;
        int nextFilterRow = 0;
        for (int miRow = 0; miRow < _miRows; miRow += 8)
        {
            for (int c = 0; c < tileCols; c++)
            {
                _tiles[c].RebuildRow(miRow);
            }

            if (!filter)
            {
                progress.Publish(0, (miRow + 8) * 8);
            }
            else if (miRow >= 8)
            {
                _loopFilter.FilterRow(frame, _miRows, _miCols, nextFilterRow, _mi, _miGrid);
                nextFilterRow += 8;
                progress.Publish(0, (nextFilterRow * 8) - changing);
            }
        }

        if (filter)
        {
            for (; nextFilterRow < _miRows; nextFilterRow += 8)
            {
                _loopFilter.FilterRow(frame, _miRows, _miCols, nextFilterRow, _mi, _miGrid);
            }
        }

        progress.Release();
    }

    /// <summary>A lane's rebuild pass on a frame worker.</summary>
    private sealed class RebuildJob(Vp9Decoder<T> lane) : FrameWork
    {
        protected override void Execute() => lane.Rebuild();

        protected override void OnFailed() => lane._current!.Progress!.Release();
    }
}
