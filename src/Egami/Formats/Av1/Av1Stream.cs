using Egami.FrameThreads;

namespace Egami.Formats.Av1;

/// <summary>
/// The state of an AV1 stream across frames (sections 7.5, 7.20 and 7.21): the sequence header, the eight reference slots and the
/// operating point. Each temporal unit decodes its frames in order, updates the slots and gives the frames it shows.
/// </summary>
internal sealed class Av1Stream
{
    private readonly string _formatName;
    private readonly Stack<Av1Frame> _free = new();
    private readonly Av1Frame?[] _held = new Av1Frame?[8];
    private readonly Queue<(Av1FrameJob Job, long Bytes)> _jobs = new();
    private byte[] _sequenceBytes = [];
    private long _bytesInFlight;

    /// <summary>Starts a stream.</summary>
    /// <param name="formatName">The format named in errors.</param>
    internal Av1Stream(string formatName) => _formatName = formatName;

    /// <summary>Gets or sets the operating point whose layers decode (Q4: 0 unless asked).</summary>
    internal int OperatingPoint { get; set; }

    /// <summary>Gets or sets whether every shown frame of a temporal unit is output, not only the last (the highest spatial layer).</summary>
    internal bool OutputAllLayers { get; set; }

    /// <summary>Gets or sets the most frames one temporal unit may show.</summary>
    internal int MaxShown { get; set; } = int.MaxValue;

    /// <summary>
    /// Gets or sets whether the stream reuses its frames' arrays once nothing holds them: the reference slots, and the frames
    /// <see cref="DecodeUnit"/> gives until <see cref="Release"/> is called for each. Off by default, as callers may keep frames.
    /// </summary>
    internal bool Recycle { get; set; }

    /// <summary>Gets or sets whether frames reconstruct their samples, or only parse.</summary>
    internal bool Reconstruct { get; set; } = true;

    /// <summary>Gets or sets whether the in-loop filters run.</summary>
    internal bool Filter { get; set; } = true;

    /// <summary>Gets or sets how many threads tiles and filters may use.</summary>
    internal int Parallelism { get; set; } = 1;

    /// <summary>Gets or sets the source of the frames' scratch buffers.</summary>
    internal IPixelMemorySource MemorySource { get; set; } = PooledPixelMemorySource.Shared;

    /// <summary>
    /// Gets or sets the frame workers that reconstruct and filter frames while the next ones parse, or null to decode each frame
    /// before <see cref="DecodeUnit"/> returns. Frames come out still decoding: <see cref="Av1Frame.Job"/> says when they are done.
    /// </summary>
    internal FrameWorkers? Workers { get; set; }

    /// <summary>Gets or sets how many frames may decode on <see cref="Workers"/> at once.</summary>
    internal int MaxFramesInFlight { get; set; } = 16;

    /// <summary>Gets or sets about how many bytes the frames decoding on <see cref="Workers"/> may hold.</summary>
    internal long MaxBytesInFlight { get; set; } = 200L << 20;

    /// <summary>
    /// Gets the frames the last temporal unit decoded or showed again, in order, with whether each was shown and the work that
    /// decodes it on <see cref="Workers"/>; they are not held. The frames <see cref="DecodeUnit"/> gives are the last of those shown.
    /// </summary>
    internal List<(Av1Frame Frame, bool Shown, FrameWork? Job)> Decoded { get; } = [];

    /// <summary>Gets the most frames that were decoding on <see cref="Workers"/> at once.</summary>
    internal int PeakInFlight { get; private set; }

    /// <summary>Gets or sets the limits a frame's size is checked against, or null.</summary>
    internal SafetyLimits? Limits { get; set; }

    /// <summary>Gets the active sequence header, or null before the first.</summary>
    internal Av1SequenceHeader? Sequence { get; private set; }

    /// <summary>Gets the fields of the sequence and frame headers of the last temporal unit, in order.</summary>
    internal List<KeyValuePair<string, long>> LastHeaders { get; } = [];

    /// <summary>
    /// Gets or sets, for tests, which frames fail as if their reconstruction met broken data, by their number in decode order
    /// from 0: on one thread <see cref="DecodeUnit"/> throws, on frame threads the frame's work does.
    /// </summary>
    internal Func<int, bool>? FailReconstruction { get; set; }

    private int _frameNumber;

    /// <summary>Gets the reference slots.</summary>
    internal Av1Frame?[] Slots { get; } = new Av1Frame?[8];

    /// <summary>Drops the references and the sequence header; the next temporal unit must start a sequence.</summary>
    internal void Reset()
    {
        Array.Clear(Slots);
        SyncSlots();
        Sequence = null;
        _sequenceBytes = [];

        // The next sequence may differ in size and depth: its frames start afresh, and the memory goes back.
        lock (_free)
        {
            _free.Clear();
        }
    }

    /// <summary>Waits until every frame started on the workers is decoded.</summary>
    internal void WaitForJobs()
    {
        while (_jobs.TryDequeue(out (Av1FrameJob Job, long Bytes) job))
        {
            job.Job.WaitDone();
            _bytesInFlight -= job.Bytes;
        }
    }

    /// <summary>Holds a recycled frame, so it is not reused until <see cref="Release"/>.</summary>
    internal static void Hold(Av1Frame frame)
    {
        if (frame.Pool is not null)
        {
            Interlocked.Increment(ref frame.Holds);
        }
    }

    /// <summary>Drops a hold on a frame; a recycled frame nothing holds goes back to its stream for the next frame.</summary>
    internal static void Release(Av1Frame frame)
    {
        if (frame.Pool is { } pool && Interlocked.Decrement(ref frame.Holds) == 0)
        {
            lock (pool._free)
            {
                pool._free.Push(frame);
            }
        }
    }

    /// <summary>Moves the slots' holds to the frames the slots now hold.</summary>
    private void SyncSlots()
    {
        for (int i = 0; i < 8; i++)
        {
            if (Slots[i] is { } now && now != _held[i])
            {
                Hold(now);
            }
        }

        for (int i = 0; i < 8; i++)
        {
            if (_held[i] is { } was && was != Slots[i])
            {
                Release(was);
            }

            _held[i] = Slots[i];
        }
    }

    /// <summary>Gets the state of a new frame: a recycled one when the stream recycles and has one free, else a new one.</summary>
    private Av1Frame NewFrame(Av1FrameHeader header)
    {
        Av1Frame? frame = null;
        if (Recycle)
        {
            lock (_free)
            {
                _free.TryPop(out frame);
            }
        }

        if (frame is null)
        {
            frame = new Av1Frame(header, _formatName, Reconstruct) { Pool = Recycle ? this : null, MemorySource = MemorySource };
        }
        else
        {
            frame.Reuse(header, _formatName, Reconstruct);
        }

        Hold(frame);
        return frame;
    }

    /// <summary>
    /// Decodes a temporal unit of low-overhead OBUs (section 5) and returns the frames it shows, in order: the last one only, unless
    /// <see cref="OutputAllLayers"/>.
    /// </summary>
    internal List<Av1Frame> Decode(byte[] data, int offset, int length, CancellationToken cancellationToken = default) =>
        [.. DecodeUnit(data, offset, length, cancellationToken).Select(o => o.Frame)];

    /// <summary>
    /// Decodes a temporal unit like <see cref="Decode"/>, saying of each frame whether show_existing_frame showed it again.
    /// </summary>
    internal List<(Av1Frame Frame, bool Existing)> DecodeUnit(byte[] data, int offset, int length, CancellationToken cancellationToken = default)
    {
        List<(Av1Frame Frame, bool Existing)> shown = [];
        LastHeaders.Clear();
        Decoded.Clear();
        Av1Frame? frame = null;
        int tilesLeft = 0;
        try
        {
            List<(int Tile, int Offset, int Size)> tiles = [];
            foreach (Av1Obu o in Av1Obu.Split(data.AsSpan(offset, length), _formatName))
            {
                Av1Obu obu = o with { PayloadStart = o.PayloadStart + offset };
                ReadOnlySpan<byte> payload = data.AsSpan(obu.PayloadStart, obu.PayloadLength);
                if (obu.Type is not (Av1ObuType.SequenceHeader or Av1ObuType.TemporalDelimiter) && obu.HasExtension && Sequence is not null)
                {
                    int idc = Sequence.OperatingPoints[Math.Min(OperatingPoint, Sequence.OperatingPoints.Length - 1)].Idc;
                    if (idc != 0 && (((idc >> obu.TemporalId) & 1) == 0 || ((idc >> (obu.SpatialId + 8)) & 1) == 0))
                    {
                        continue;
                    }
                }

                switch (obu.Type)
                {
                    case Av1ObuType.SequenceHeader:
                        if (Sequence is null || !payload.SequenceEqual(_sequenceBytes))
                        {
                            // A new coded video sequence: its first frame is a key frame, which refreshes every slot.
                            Sequence = Av1SequenceHeader.Parse(payload, _formatName);
                            _sequenceBytes = payload.ToArray();
                            Array.Clear(Slots);
                        }

                        Describe(Sequence.Describe());

                        break;
                    case Av1ObuType.FrameHeader or Av1ObuType.Frame when frame is null:
                        if (Sequence is null)
                        {
                            throw new CorruptDataException(_formatName, obu.PayloadStart, "The AV1 stream has a frame before its sequence header.");
                        }

                        Av1FrameHeader header = Av1FrameHeader.Parse(payload, Sequence, obu.TemporalId, obu.SpatialId, _formatName, Slots, Limits);
                        Describe(header.Describe());
                        if (header.ShowExistingFrame)
                        {
                            ShowExisting(header, shown, obu.PayloadStart);
                            break;
                        }

                        Limits?.CheckFrameSize(header.UpscaledWidth, header.FrameHeight);
                        frame = NewFrame(header);
                        frame.Parallelism = Math.Max(1, Parallelism);
                        frame.CancellationToken = cancellationToken;
                        frame.Showable = header.ShowableFrame;
                        frame.TemporalId = obu.TemporalId;
                        frame.SpatialId = obu.SpatialId;
                        if (header.UseRefFrameMvs)
                        {
                            Av1MotionField.Setup(frame);
                        }

                        tilesLeft = header.TileCols * header.TileRows;
                        tiles.Clear();
                        if (obu.Type == Av1ObuType.Frame)
                        {
                            int skip = (header.BitLength + 7) >> 3;
                            tilesLeft -= AddTileGroup(frame, tiles, data, obu.PayloadStart + skip, obu.PayloadLength - skip);
                        }

                        break;
                    case Av1ObuType.TileGroup when frame is not null && tilesLeft > 0:
                        tilesLeft -= AddTileGroup(frame, tiles, data, obu.PayloadStart, obu.PayloadLength);
                        break;
                }

                if (frame is not null && tilesLeft <= 0)
                {
                    Finish(frame, data, tiles, shown);
                    Release(frame);
                    frame = null;
                }
            }
        }
        catch
        {
            foreach ((Av1Frame shownFrame, _) in shown)
            {
                Release(shownFrame);
            }

            throw;
        }
        finally
        {
            if (frame is not null)
            {
                Release(frame);
            }

            SyncSlots();
        }

        if (frame is not null && shown.Count == 0)
        {
            // A unit cut off after a frame it showed gives that frame, as dav1d does; the cut-off frame is dropped.
            throw new CorruptDataException(_formatName, offset + length, "The AV1 temporal unit ends before its frame's last tile.") { IsTruncation = true };
        }

        if (!OutputAllLayers && shown.Count > 1)
        {
            for (int i = 0; i < shown.Count - 1; i++)
            {
                Release(shown[i].Frame);
            }

            shown.RemoveRange(0, shown.Count - 1);
        }

        return shown;
    }

    private void Describe(List<(string Name, long Value)> fields)
    {
        foreach ((string name, long value) in fields)
        {
            LastHeaders.Add(new(name, value));
        }
    }

    private void ShowExisting(Av1FrameHeader header, List<(Av1Frame Frame, bool Existing)> shown, int at)
    {
        Av1Frame existing = Slots[header.FrameToShowMapIdx]
            ?? throw new CorruptDataException(_formatName, at, "An AV1 frame shows an empty reference slot.") { IsMissingReference = true };
        if (!existing.Showable)
        {
            throw new CorruptDataException(_formatName, at, "An AV1 frame shows a frame that is not showable.");
        }

        CheckShown(shown.Count, at);
        shown.Add((existing, true));
        Decoded.Add((existing, true, existing.Job));
        Hold(existing);
        if (existing.Header.FrameType == Av1FrameType.Key)
        {
            // The reference frame loading process, then an update of every slot; a key frame shows this way only once.
            existing.Showable = false;
            Slots.AsSpan().Fill(existing);
        }
    }

    private void CheckShown(int shown, int at)
    {
        if (shown >= MaxShown)
        {
            throw new CorruptDataException(_formatName, at, $"An AV1 temporal unit shows more than {MaxShown} frames.");
        }
    }

    private void Finish(Av1Frame frame, byte[] data, List<(int Tile, int Offset, int Size)> tiles, List<(Av1Frame Frame, bool Existing)> shown)
    {
        bool threaded = Workers is not null && frame.Planes is not null;
        frame.Record = threaded;
        frame.Job = null;
        frame.DecodeTiles(data, tiles);
        bool fail = FailReconstruction?.Invoke(_frameNumber++) == true;
        if (threaded)
        {
            Av1MotionField.Save(frame);
            Start(frame, fail);
        }
        else
        {
            if (fail)
            {
                throw new CorruptDataException(_formatName, -1, "The AV1 frame could not be reconstructed (a test's failure).");
            }

            if (Filter)
            {
                frame.ApplyFilters();
            }

            Av1MotionField.Save(frame);
            frame.Header.ReleaseReferences();
        }

        for (int i = 0; i < 8; i++)
        {
            if (((frame.Header.RefreshFrameFlags >> i) & 1) != 0)
            {
                Slots[i] = frame;
            }
        }

        Decoded.Add((frame, frame.Header.ShowFrame, frame.Job));
        if (frame.Header.ShowFrame)
        {
            CheckShown(shown.Count, -1);
            shown.Add((frame, false));
            Hold(frame);
        }

        SyncSlots();
    }

    /// <summary>
    /// Starts reconstructing and filtering a parsed frame on the workers, holding it and its references until done, once fewer
    /// than <see cref="MaxFramesInFlight"/> frames and <see cref="MaxBytesInFlight"/> bytes are in flight.
    /// </summary>
    private void Start(Av1Frame frame, bool fail)
    {
        long bytes = frame.Bytes;
        while (_jobs.TryPeek(out (Av1FrameJob Job, long Bytes) oldest)
            && (oldest.Job.IsDone || _jobs.Count >= Math.Max(1, MaxFramesInFlight) || _bytesInFlight + bytes > MaxBytesInFlight))
        {
            oldest.Job.WaitDone();
            _jobs.Dequeue();
            _bytesInFlight -= oldest.Bytes;
        }

        (frame.Progress ??= new FrameProgress()).Reset(frame.MiRows * 4, 0);
        Av1FrameJob job = new(frame, Filter, fail ? _formatName : null);
        frame.Job = job;
        _jobs.Enqueue((job, bytes));
        _bytesInFlight += bytes;
        PeakInFlight = Math.Max(PeakInFlight, _jobs.Count);
        Workers!.Start(job);
    }

    /// <summary>A frame's reconstruction and filters on a frame worker.</summary>
    private sealed class Av1FrameJob : FrameWork
    {
        private readonly Av1Frame _frame;
        private readonly bool _filter;
        private readonly List<Av1Frame> _held = [];
        private readonly string? _fail;

        internal Av1FrameJob(Av1Frame frame, bool filter, string? fail)
        {
            _frame = frame;
            _filter = filter;
            _fail = fail;
            Hold(frame);
            foreach (Av1Frame? reference in frame.Header.RefFrames)
            {
                if (reference is not null && reference != frame && !_held.Contains(reference))
                {
                    Hold(reference);
                    _held.Add(reference);
                }
            }
        }

        protected override void Execute()
        {
            try
            {
                if (_fail is not null)
                {
                    throw new CorruptDataException(_fail, -1, "The AV1 frame could not be reconstructed (a test's failure).");
                }

                _frame.Rebuild(_filter);
            }
            catch
            {
                // Later frames that predict from it read mid-gray where it did not finish, the same at any thread count.
                _frame.FillFrom(_frame.Progress!.Rows(0));
                throw;
            }
            finally
            {
                // Readers wake whether the frame decoded or failed; the failure comes out with the frame.
                _frame.Progress!.Release();
                _frame.Header.ReleaseReferences();
                foreach (Av1Frame reference in _held)
                {
                    Release(reference);
                }

                Release(_frame);
            }
        }

        protected override void OnFailed()
        {
        }
    }

    private static int AddTileGroup(Av1Frame frame, List<(int Tile, int Offset, int Size)> tiles, byte[] data, int start, int length)
    {
        List<(int Tile, int Offset, int Size)> group = frame.TileGroupTiles(data, start, length, tiles.Count);
        tiles.AddRange(group);
        return group.Count;
    }
}
