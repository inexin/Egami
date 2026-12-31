using Egami.FrameThreads;

namespace Egami.Formats.Webp;

/// <summary>
/// The queued side of the stream (<see cref="Send"/> and <see cref="TryReceive"/>), with frame threads: a frame's header is read
/// on the calling thread, which is all the next frame's header needs (the probabilities carry over), and its modes, tokens,
/// reconstruction, loop filter and borders run on a frame worker while the next frames are read. A worker publishes each
/// macroblock row once it is final, and a frame that predicts from it waits for the rows its vectors reach; a frame that reads
/// the segment map waits, row by row, for the modes of the frame that wrote it.
/// </summary>
/// <remarks>
/// libvpx's four buffers and their counts are kept as they are, but a frame decodes into a buffer of its own, which then stands
/// for libvpx's: the one it replaces stays until the frame is done, as libvpx's quirk of predicting no chroma for vectors far
/// past the frame keeps that buffer's pixels. Buffers are counted by their holders (the four slots, frames in flight and frames
/// waiting to be shown) and used again once none is left. FFmpeg's and libvpx's frame threads work this way; only that documented
/// idea is used.
/// </remarks>
internal sealed partial class Vp8VideoDecoder
{
    private readonly List<Vp8FrameJob> _inFlight = [];
    private readonly List<Vp8SegmentMap> _maps = [];
    private Vp8SegmentMap? _currentMap;
    private readonly Stack<Vp8FrameBuffer> _spareBuffers = new();
    private readonly Stack<Vp8FrameSlot> _spareSlots = new();
    private readonly Queue<Vp8QueuedFrame> _queue = new();
    private FrameWorkers? _frameWorkers;
    private bool _queued;
    private bool _direct;

    /// <summary>Gets or sets how many frame workers <see cref="Send"/> may use; 0 or 1 decodes each frame in <see cref="Send"/>.</summary>
    internal int FrameThreads { get; init; }

    /// <summary>Gets or sets the most frames in flight with frame threads; 0 lets the decoder choose.</summary>
    internal int MaxFramesInFlight { get; init; }

    /// <summary>Gets the most frames that were in flight at once, for tests.</summary>
    internal int PeakInFlight { get; private set; }

    /// <summary>Gets how many frames (hidden ones whose damage may throw included) wait for <see cref="TryReceive"/>.</summary>
    internal int Waiting => _queue.Count;

    /// <summary>Marks the decoder as used through <see cref="Decode"/>; the queued calls then throw.</summary>
    internal void UseDirect()
    {
        if (_queued)
        {
            throw new InvalidOperationException("The decoder is used through Send and TryReceiveFrame; Decode and CopyFrameTo cannot be mixed with them.");
        }

        _direct = true;
    }

    /// <summary>
    /// Decodes a frame, or with frame threads starts it, and returns its header with what is known so far: the frame comes out of
    /// <see cref="TryReceive"/> when it is shown. Damage found in the modes or token partitions is concealed or thrown when it comes out.
    /// </summary>
    internal Vp8FrameHeader Send(ReadOnlySpan<byte> frame, out bool shown, out bool concealed)
    {
        if (_direct)
        {
            throw new InvalidOperationException("The decoder is used through Decode and CopyFrameTo; Send and TryReceiveFrame cannot be mixed with them.");
        }

        _queued = true;
        RetireFinished();
        shown = false;
        concealed = false;

        // As Decode: nothing is shown until this frame says so. A new frame size drops the buffer the last one showed.
        Shown = null;
        Vp8FrameHeader header;
        try
        {
            header = Vp8Decoder.ReadVideoHeader(frame, _lastKey);
        }
        catch (CorruptDataException) when (Conceal)
        {
            return QueueRepeat(out shown, out concealed);
        }

        if (!header.KeyFrame && !_haveKeyFrame)
        {
            if (!Conceal)
            {
                throw new CorruptDataException(FormatName, 0, "The VP8 frame is an inter frame with no key frame before it; decoding starts at a key frame.");
            }

            concealed = true;
            if (_buffers[0] is null)
            {
                return header with { Show = false };
            }

            // Only after Reset, when nothing is in flight or waiting: the references turn mid-gray where they are.
            WaitForJobs();
            Reference(Last).Fill(128);
            Reference(Golden).Fill(128);
            Reference(Alternate).Fill(128);
            State.ResetForKeyFrame();
            _haveKeyFrame = true;
        }

        if (header.KeyFrame)
        {
            if (header.Width != Width || header.Height != Height || _buffers[0] is null)
            {
                Allocate(header.Width, header.Height);
            }

            State.ResetForKeyFrame();
            _lastKey = header;
        }

        int limit = FrameLimit();
        while (_inFlight.Count >= Math.Max(1, limit))
        {
            _inFlight[0].WaitDone();
            RetireFinished();
        }


        _new = FreeBuffer();
        Vp8FrameBuffer prior = _buffers[_new]!;
        Vp8FrameBuffer target = TakeBuffer();
        target.Progress ??= new FrameProgress();
        target.Progress.Reset((Height + 15) >> 4, 0);

        // The slot's hold moves to the new buffer; the job holds the old one, and the frames it reads, until it is done.
        Vp8FrameJob job = new(this, TakeSlot(), target, prior, Reference(Last), Reference(Golden), Reference(Alternate), _haveKeyFrame ? Reference(Last) : null, Conceal);
        _buffers[_new] = target;
        Release(prior);
        Vp8Decoder decoder;
        try
        {
            frame.CopyTo(job.Slot.Data(frame.Length));
            decoder = job.Slot.Start(frame.Length, header, this, target);
        }
        catch (Exception e)
        {
            // As Decode: the frame's buffer is free again and the references stay.
            _counts[_new]--;
            _buffers[_new] = prior;
            Hold(prior);
            Release(target);
            target.Progress.Release();
            job.Retire();
            if (e is CorruptDataException && Conceal)
            {
                return QueueRepeat(out shown, out concealed);
            }

            throw;
        }

        decoder.UseReferences(job.Last, job.Golden, job.Alternate, prior);
        decoder.KeepCoefficientProbabilities();
        decoder.KeepModeProbabilities();
        UseSegmentMap(decoder, job);
        if (!decoder.RefreshEntropy)
        {
            State.RestoreEntropy();
        }

        // Frames Decode would refuse decode here, so the error and what the buffer holds afterwards are Decode's.
        bool refused = !header.KeyFrame && (decoder.CopyToAlternate == 3 || decoder.CopyToGolden == 3);
        bool inline = refused || limit <= 1 || FrameThreads <= 1;
        concealed |= refused && Conceal;
        Modes = decoder.ModeInfo;
        _inFlight.Add(job);
        if (inline)
        {
            job.Wavefront = Threads > 1;
            job.RunHere();
            if (job.Damage is { } damage)
            {
                _counts[_new]--;
                RetireFinished();
                throw damage;
            }

            if (job.Error is { } error)
            {
                _counts[_new]--;
                RetireFinished();
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            }

            concealed |= job.Concealed;
        }
        else
        {
            job.Wavefront = InFrameFaster(decoder, limit);
            if (job.Wavefront)
            {
                job.RunHere();
            }
            else
            {
                _frameWorkers ??= new FrameWorkers(FrameThreads, "Egami VP8 frame worker");
                _frameWorkers.Start(job);
                PeakInFlight = Math.Max(PeakInFlight, _inFlight.Count);
            }
        }

        _haveKeyFrame |= header.KeyFrame;
        LastFrame = decoder;
        try
        {
            UpdateReferences(decoder, header.KeyFrame);
        }
        finally
        {
            RetireFinished();
        }

        if (Shown is { } frameShown)
        {
            Hold(frameShown);
            _queue.Enqueue(new Vp8QueuedFrame(frameShown, job, header, concealed));
            shown = true;
        }
        else if (!job.IsDone || job.Damage is not null || job.Error is not null || job.Concealed)
        {
            // A hidden frame still decoding keeps its place, so damage in it comes out in stream order, thrown or concealed, as
            // Decode throws or reports it in its turn; one that is done whole leaves nothing to take.
            Hold(job.Target);
            _queue.Enqueue(new Vp8QueuedFrame(job.Target, job, header, concealed, Hidden: true));
        }

        return header;
    }

    /// <summary>
    /// Takes the next shown frame once it is decoded: its buffer (released with <see cref="Release(Vp8FrameBuffer)"/> after use),
    /// header and whether anything in it was concealed. With <paramref name="wait"/> it waits for the frame; otherwise it returns
    /// false while the frame still decodes. A frame whose damage was not concealed throws and is dropped; so does a hidden frame
    /// in its turn, and a hidden frame whose damage was concealed comes out too (<see cref="Vp8QueuedFrame.Hidden"/>), with no
    /// picture to show.
    /// </summary>
    internal bool TryReceive(bool wait, out Vp8FrameBuffer frame, out Vp8FrameHeader header, out bool concealed)
    {
        frame = null!;
        header = default;
        concealed = false;
        while (true)
        {
            SkipHidden();
            if (!_queue.TryPeek(out Vp8QueuedFrame next))
            {
                return false;
            }

            if (!next.IsReady)
            {
                if (!wait)
                {
                    return false;
                }

                next.Job?.WaitDone();
                next.Frame.Progress?.WaitComplete();
                if (next.Hidden)
                {
                    continue;
                }
            }

            _queue.Dequeue();
            RetireFinished();
            if (next.Job is { } job && (job.Damage ?? job.Error) is { } error)
            {
                Release(next.Frame);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            }

            frame = next.Frame;
            header = next.Header;
            concealed = next.Concealed || next.Job is { Concealed: true };
            return true;
        }
    }

    /// <summary>
    /// Gets the next frame's header and size when it is decoded: a shown frame's, or a damaged hidden frame's
    /// (<paramref name="hidden"/>), which <see cref="TryReceive"/> throws or gives with no picture to show.
    /// </summary>
    internal bool TryPeek(out Vp8FrameHeader header, out int width, out int height, out bool hidden)
    {
        SkipHidden();
        if (_queue.TryPeek(out Vp8QueuedFrame next) && next.IsReady)
        {
            header = next.Header;
            width = next.Frame.Width;
            height = next.Frame.Height;
            hidden = next.Hidden;
            return true;
        }

        header = default;
        width = height = 0;
        hidden = false;
        return false;
    }

    /// <summary>Drops the hidden frames at the front of the queue that are done whole, with nothing concealed.</summary>
    private void SkipHidden()
    {
        while (_queue.TryPeek(out Vp8QueuedFrame next) && next.Hidden && next.IsReady && next.Job is { Damage: null, Error: null, Concealed: false })
        {
            _queue.Dequeue();
            Release(next.Frame);
        }
    }

    /// <summary>Waits until every frame in flight is done.</summary>
    internal void WaitForJobs()
    {
        foreach (Vp8FrameJob job in _inFlight)
        {
            job.WaitDone();
        }

        RetireFinished();
    }

    /// <summary>Lets go of a buffer: once nothing holds it, it is used again (or freed when the frame size has changed).</summary>
    internal void Release(Vp8FrameBuffer buffer)
    {
        if (--buffer.Holds > 0)
        {
            return;
        }

        if (buffer.Width == Width && buffer.Height == Height)
        {
            _spareBuffers.Push(buffer);
        }
        else
        {
            buffer.Dispose();
        }
    }

    internal static void Hold(Vp8FrameBuffer buffer) => buffer.Holds++;

    /// <summary>Repeats the last frame for a frame that could not be read, as <see cref="RepeatLast"/> does.</summary>
    private Vp8FrameHeader QueueRepeat(out bool shown, out bool concealed)
    {
        Vp8FrameHeader header = RepeatLast();
        concealed = true;
        shown = false;
        if (Shown is { } repeat)
        {
            Hold(repeat);
            _queue.Enqueue(new Vp8QueuedFrame(repeat, null, header, true));
            shown = true;
        }

        return header;
    }

    /// <summary>
    /// How many frames may be in flight: up to <see cref="FrameThreads"/>, and as many as fit about 200 MB of extra buffers (a frame
    /// in flight holds about two) and the context's byte limit, at least 2; no more than <see cref="MaxFramesInFlight"/> when set.
    /// </summary>
    private int FrameLimit()
    {
        if (FrameThreads <= 1)
        {
            return 1;
        }

        long bytes = Math.Max(1, Vp8FrameBuffer.BytesFor(Width, Height));
        long limit = Math.Clamp(200_000_000 / (2 * bytes), 2, FrameThreads);
        limit = Math.Min(limit, ((_limits.MaxTotalBytes / bytes) - 4) / 2);
        if (MaxFramesInFlight > 0)
        {
            limit = Math.Min(limit, MaxFramesInFlight);
        }

        return (int)Math.Max(1, limit);
    }

    /// <summary>
    /// Whether a frame with several token partitions decodes faster on the calling thread with its rows in a wavefront on the
    /// decoder's threads than on a frame worker: when the wavefront has more threads than frames fit in flight (large frames,
    /// or <see cref="MaxFramesInFlight"/>). Frames on workers that it predicts from are waited for row by row as on a worker.
    /// </summary>
    private static bool InFrameFaster(Vp8Decoder decoder, int limit) => decoder.WavefrontWorkers > limit;

    /// <summary>Retires the jobs at the front of the flight that are done, in decode order.</summary>
    private void RetireFinished()
    {
        int done = 0;
        while (done < _inFlight.Count && _inFlight[done].IsDone)
        {
            _inFlight[done].Retire();
            done++;
        }

        _inFlight.RemoveRange(0, done);
    }

    /// <summary>A buffer for a new frame: a spare one, or a new one.</summary>
    private Vp8FrameBuffer TakeBuffer()
    {
        Vp8FrameBuffer buffer = _spareBuffers.TryPop(out Vp8FrameBuffer? spare) ? spare : new Vp8FrameBuffer(Width, Height, _memory);
        buffer.Holds = 1;
        return buffer;
    }

    private Vp8FrameSlot TakeSlot()
    {
        int mbw = (Width + 15) >> 4, mbh = (Height + 15) >> 4;
        while (_spareSlots.TryPop(out Vp8FrameSlot? slot))
        {
            if (slot.Modes.MbWidth == mbw && slot.Modes.MbHeight == mbh)
            {
                return slot;
            }
        }

        return new Vp8FrameSlot(new Vp8ModeInfo(mbw, mbh));
    }

    /// <summary>Gives a job's decoder and modes back for the next frame.</summary>
    private void ReturnSlot(Vp8FrameSlot slot) => _spareSlots.Push(slot);

    /// <summary>Lets go of the four slots' buffers and the spare ones, for a new frame size: frames still shown keep theirs.</summary>
    private void DropBuffers()
    {
        _currentMap = null;
        _maps.Clear();
        for (int i = 0; i < 4; i++)
        {
            if (_buffers[i] is { } buffer)
            {
                _buffers[i] = null;
                if (--buffer.Holds <= 0)
                {
                    buffer.Dispose();
                }
            }
        }

        while (_spareBuffers.TryPop(out Vp8FrameBuffer? spare))
        {
            spare.Dispose();
        }

        _spareSlots.Clear();
    }

    /// <summary>Drops the frames waiting to be shown, after the ones in flight are done.</summary>
    private void ResetFrames()
    {
        if (!_queued)
        {
            return;
        }

        WaitForJobs();
        while (_queue.TryDequeue(out Vp8QueuedFrame frame))
        {
            Release(frame.Frame);
        }
    }

    /// <summary>Waits for the frames in flight and lets the frame workers end, before the buffers are freed.</summary>
    private void CloseFrames()
    {
        ResetFrames();
        _frameWorkers?.Dispose();
        _frameWorkers = null;
        while (_spareBuffers.TryPop(out Vp8FrameBuffer? spare))
        {
            spare.Dispose();
        }
    }

    /// <summary>
    /// Gives the frame the segment map its modes read or write. A frame that writes it (a key frame, or one that updates it) takes
    /// a map no frame in flight uses, which becomes the stream's; one that reads it waits for the rows of the frame that wrote it.
    /// </summary>
    private void UseSegmentMap(Vp8Decoder decoder, Vp8FrameJob job)
    {
        if (decoder.WritesSegmentMap)
        {
            Vp8SegmentMap map = TakeMap(decoder.MbWidth * decoder.MbHeight);
            map.Progress.Reset(decoder.MbHeight, 0);
            decoder.UseSegmentMap(map.Map, null, map.Progress);
            State.SegmentMap = map.Map;
            _currentMap = map;
            job.Map = map;
        }
        else if (_currentMap is { } current)
        {
            decoder.UseSegmentMap(current.Map, current.Progress, null);
            job.Map = current;
        }
    }

    private Vp8SegmentMap TakeMap(int length)
    {
        foreach (Vp8SegmentMap map in _maps)
        {
            if (map != _currentMap && map.Map.Length == length && !InUse(map))
            {
                return map;
            }
        }

        Vp8SegmentMap made = new(new byte[length]);
        _maps.Add(made);
        return made;
    }

    private bool InUse(Vp8SegmentMap map)
    {
        foreach (Vp8FrameJob job in _inFlight)
        {
            if (job.Map == map)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A segment map and the progress of the modes of the frame that writes it.</summary>
    private sealed class Vp8SegmentMap(byte[] map)
    {
        internal byte[] Map { get; } = map;

        internal FrameProgress Progress { get; } = new();
    }

    /// <summary>
    /// A frame waiting for <see cref="TryReceive"/>: its buffer, the job decoding it (none for a repeated frame) and its header; a
    /// hidden frame waits only so that damage in it throws in its turn.
    /// </summary>
    private readonly record struct Vp8QueuedFrame(Vp8FrameBuffer Frame, Vp8FrameJob? Job, Vp8FrameHeader Header, bool Concealed, bool Hidden = false)
    {
        internal bool IsReady => (Job is null || Job.IsDone) && Frame.Progress is not { IsComplete: false };
    }

    /// <summary>What a frame in flight works with, used again from frame to frame: its decoder, its modes and a copy of its data.</summary>
    private sealed class Vp8FrameSlot(Vp8ModeInfo modes)
    {
        private byte[] _data = [];

        internal Vp8ModeInfo Modes { get; } = modes;

        internal Vp8Decoder? Decoder { get; private set; }

        internal byte[] Bytes => _data;

        internal Span<byte> Data(int length)
        {
            if (_data.Length < length)
            {
                _data = new byte[Math.Max(length, _data.Length * 2)];
            }

            return _data.AsSpan(0, length);
        }

        internal Vp8Decoder Start(int length, Vp8FrameHeader header, Vp8VideoDecoder video, Vp8FrameBuffer target)
        {
            if (Decoder is null)
            {
                Decoder = Vp8Decoder.CreateVideo(_data, 0, length, header, video, target, Modes);
            }
            else
            {
                Decoder.Restart(_data, 0, length, header, target, Modes);
            }

            return Decoder;
        }
    }

    /// <summary>
    /// A frame's work on a frame worker (or the calling thread): its token rows, reconstruction and loop filter, concealment of
    /// damaged macroblocks, and the borders, with its rows published as they become final.
    /// </summary>
    private sealed class Vp8FrameJob(Vp8VideoDecoder video, Vp8FrameSlot slot, Vp8FrameBuffer target, Vp8FrameBuffer prior, Vp8FrameBuffer last, Vp8FrameBuffer golden, Vp8FrameBuffer alternate, Vp8FrameBuffer? previous, bool conceal) : FrameWork
    {
        private bool _retired;

        internal Vp8FrameSlot Slot { get; } = slot;

        internal Vp8FrameBuffer Last { get; } = Holding(last);

        internal Vp8FrameBuffer Golden { get; } = Holding(golden);

        internal Vp8FrameBuffer Alternate { get; } = Holding(alternate);

        internal Vp8FrameBuffer Prior { get; } = Holding(prior);

        internal Vp8FrameBuffer? Previous { get; } = previous is null ? null : Holding(previous);

        internal Vp8FrameBuffer Target { get; } = Holding(target);

        /// <summary>Gets or sets the segment map the frame's modes read or write, or null.</summary>
        internal Vp8SegmentMap? Map { get; set; }

        /// <summary>Gets or sets whether the rows decode in a wavefront on the decoder's threads (on the calling thread only).</summary>
        internal bool Wavefront { get; set; }

        /// <summary>Gets whether damaged macroblocks were concealed.</summary>
        internal bool Concealed { get; private set; }

        /// <summary>Gets the error for damage that was not concealed, or null.</summary>
        internal CorruptDataException? Damage { get; private set; }

        /// <summary>Runs the work on the calling thread.</summary>
        internal void RunHere()
        {
            Begin();
            Run();
        }

        /// <summary>Lets go of the buffers the frame read and of its slot, once it is done.</summary>
        internal void Retire()
        {
            if (_retired)
            {
                return;
            }

            _retired = true;
            video.Release(Last);
            video.Release(Golden);
            video.Release(Alternate);
            video.Release(Prior);
            if (Previous is not null)
            {
                video.Release(Previous);
            }

            video.Release(Target);
            video.ReturnSlot(Slot);
        }

        protected override void Execute()
        {
            Vp8Decoder decoder = Slot.Decoder!;
            FrameProgress progress = Target.Progress!;
            int final = 0;
            if (Wavefront)
            {
                decoder.ParseFrameModes();
                decoder.DecodeRows();
            }
            else
            {
                final = decoder.DecodeRowsInOrder(progress);
            }

            if (decoder.DamagedCount > 0)
            {
                if (conceal)
                {
                    Previous?.Progress?.WaitComplete();
                    ConcealMacroblocks(decoder, Target, Previous);
                    Concealed = true;
                }
                else
                {
                    Damage = new CorruptDataException(FormatName, 0, $"The VP8 frame's data runs out before {decoder.DamagedCount} of its {decoder.Damaged!.Length} macroblocks are read.");
                }
            }

            Target.ExtendRows(final, decoder.MbHeight);
            progress.Release();
        }

        protected override void OnFailed()
        {
            Target.Progress!.Release();
            Map?.Progress.Release();
        }

        private static Vp8FrameBuffer Holding(Vp8FrameBuffer buffer)
        {
            Hold(buffer);
            return buffer;
        }
    }
}
