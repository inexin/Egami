using Egami.FrameThreads;

namespace Egami.Heic.Hevc;

/// <summary>
/// Decodes a sequence of HEVC pictures from their NAL units, in decoding order, and gives them back in output order: picture
/// boundaries (7.4.2.4.4), the decoded picture buffer with its reference picture sets (<see cref="HevcDpb"/>), and each picture's
/// slice segments, then its in-loop filters. With <see cref="FrameThreads"/> above 1 the caller's thread does the headers, the
/// buffer and the reference lists, and each picture's samples decode on frame workers (<see cref="HevcFrameJob"/>), several
/// pictures at once: a picture that comes out may still be decoding until its <see cref="HevcPicture.Progress"/> is complete.
/// The idea is the one FFmpeg and dav1d document (pictures in flight that wait for the rows of their references); the code is
/// Egami's own.
/// </summary>
internal sealed class HevcSequenceDecoder(SafetyLimits limits, int parallelism = 1)
{
    private readonly HevcParameterSetStore _store = new();
    private readonly HevcDpb _dpb = new();
    private List<HevcSegment> _segments = [];
    private readonly List<HevcFrameJob> _inFlight = [];
    private readonly Stack<HevcFrameJob> _spareJobs = new();
    private FrameWorkers? _workers;
    private int _frameLimit = 2;
    private HevcPicture? _picture;
    private HevcDpbPicture? _current;
    private HevcSliceHeader? _slice;
    private int _sliceAddrRs;
    private bool _picOutput;
    private bool _skipping;
    private HevcSliceRefs? _refs;

    // The pictures handed out that may come back once released and out of the buffer, and the pictures ready to be used again.
    private readonly List<HevcDpbPicture> _live = [];
    private readonly List<HevcPicture> _pool = [];

    /// <summary>Gets how many pictures are held until their output is released, for tests.</summary>
    internal int LivePictures => _live.Count;

    /// <summary>
    /// Gets or sets whether samples are decoded. Without, only headers, order counts, reference marking and output order are
    /// worked out, as a test of those against a reference decoder's trace.
    /// </summary>
    internal bool DecodeSamples { get; set; } = true;

    /// <summary>
    /// Gets or sets whether the pictures of 8-bit streams hold bytes. The HEIF codec turns it off: its planes are ushorts, so
    /// bytes would only have to be widened again.
    /// </summary>
    internal bool BytePlanes { get; set; } = true;

    /// <summary>Gets or sets what runs when a picture starts, after its reference picture set; for tests.</summary>
    internal Action<HevcDpbPicture>? PictureStarted { get; set; }

    /// <summary>Gets or sets what runs on a frame worker after it publishes a picture's rows of final samples; for tests.</summary>
    internal Action<HevcPicture, int>? RowsPublished { get; set; }

    /// <summary>Gets or sets whether damaged slice data leaves the picture as far as it decoded instead of throwing.</summary>
    internal bool ConcealErrors { get; set; }

    /// <summary>Gets the decoded picture buffer.</summary>
    internal HevcDpb Dpb => _dpb;

    /// <summary>
    /// Gets or sets how many pictures may decode at once on frame workers: 0 or 1 decodes each on the caller's thread, with
    /// its tiles and wavefront rows on up to the parallelism's threads, as before frame threads.
    /// </summary>
    internal int FrameThreads { get; set; }

    /// <summary>Gets or sets the number pictures that start from now on carry (<see cref="HevcDpbPicture.Tag"/>).</summary>
    internal long Tag { get; set; }

    /// <summary>
    /// Gets or sets how many pictures may be in flight at most, below the number the picture size allows (about 200 MB of
    /// buffers); 0 leaves that number.
    /// </summary>
    internal int MaxFramesInFlight { get; set; }

    /// <summary>Gets the most pictures that were in flight at once, for tests.</summary>
    internal int PeakInFlight { get; private set; }

    private bool Threaded => FrameThreads > 1 && DecodeSamples;

    /// <summary>The frame threads to use by default: none for low delay or one thread, else up to 16.</summary>
    internal static int DefaultFrameThreads(int maxParallelism, bool lowDelay) => lowDelay || maxParallelism <= 1 ? 0 : Math.Min(16, maxParallelism);

    /// <summary>Takes the next NAL unit; pictures that leave the decoded picture buffer go to <paramref name="output"/>.</summary>
    internal void Send(HevcNal nal, List<(HevcDpbPicture Picture, int Poc)> output, CancellationToken cancellationToken = default)
    {
        if (!nal.IsSlice)
        {
            if (nal.Type is HevcNal.Aud or HevcNal.Eos or HevcNal.Eob)
            {
                // The current picture is complete. Parameter sets and prefix SEI messages may also stand between its slice
                // segments (7.4.2.4.4), so they leave it open: the next picture's first slice segment completes it.
                FinishPicture(output, cancellationToken);
            }

            if (nal.Type is HevcNal.Eos or HevcNal.Eob)
            {
                _dpb.EndOfSequence();
            }

            _store.Parse(nal, out HevcPictureHash? hash);
            if (hash is not null && _current is not null && nal.Type == HevcNal.SuffixSei)
            {
                // The decoded picture hash of the picture whose slices came before (D.3.19).
                _current.Hash = hash;
            }

            return;
        }

        if (nal.LayerId != 0)
        {
            // A layer above the base (Dolby Vision's enhancement layer, MV-HEVC): the base layer is decoded alone.
            return;
        }

        if (nal.StartsPicture)
        {
            // Before its header is parsed, so that the picture before is complete even when this one's header is broken.
            FinishPicture(output, cancellationToken);
        }

        if (_dpb.AwaitsIrap && !nal.IsIrap)
        {
            // Left out without reading its header: the parameter sets it names may come only with the first IRAP picture.
            _skipping = true;
            return;
        }

        HevcSliceHeader? header = _store.Parse(nal, out _);
        if (header is null)
        {
            return;
        }

        if (header.FirstSliceSegmentInPic)
        {
            _skipping = _dpb.Skips(nal);
            if (_skipping)
            {
                return;
            }

            (HevcSps sps, HevcPps pps) = _store.Active(header.PpsId);
            sps.CheckSupported();
            limits.CheckFrameSize(sps.Width, sps.Height);
            _picture = NewPicture(sps, pps);
            _current = _dpb.Start(nal, header, _picture, output);
            _current.Tag = Tag;
            _live.Add(_current);
            PictureStarted?.Invoke(_current);
            _picOutput = header.PicOutput;
        }
        else if (_skipping)
        {
            return;
        }
        else if (_picture is null)
        {
            throw HevcErrors.Corrupt("The first slice segment of a picture is missing.");
        }
        else if (_segments.Count == 0)
        {
            // The first slice segment failed after its picture started.
            throw HevcErrors.Corrupt("The first slice segment of a picture is missing.");
        }
        else if (_store.Active(header.PpsId) is var (activeSps, activePps) && (activeSps != _picture.Sps || activePps != _picture.Pps))
        {
            throw HevcErrors.Corrupt("The slice segments of a picture name different parameter sets.");
        }

        if (!header.Dependent)
        {
            _slice = header;
            _sliceAddrRs = header.SegmentAddress;
            _dpb.BuildLists(header);
            _refs = header.SliceType == HevcSliceHeader.I ? null
                : new HevcSliceRefs(_dpb.List0, _dpb.List1, _dpb.LongTerm0, _dpb.LongTerm1, _current!.Poc);
        }

        int firstTs = _picture.Layout.RsToTs[header.SegmentAddress];
        if (_segments.Count > 0)
        {
            if (firstTs <= _segments[^1].FirstTs)
            {
                throw HevcErrors.Corrupt("The slice segments of the picture are out of order.");
            }

            _segments[^1].EndTs = firstTs;
        }

        _segments.Add(new HevcSegment(nal, header, _slice ?? header, _sliceAddrRs, HevcSliceDecoder.SubstreamStarts(nal, header), firstTs) { Refs = _refs });
    }

    /// <summary>
    /// Notes that whoever took a picture from the output is done with its samples, so the picture can be used again for a later
    /// one once it has left the buffer. Pictures never released are never used again.
    /// </summary>
    internal static void Release(HevcDpbPicture picture) => picture.Released = true;

    /// <summary>A picture to decode into: a recycled one of the same parameter sets, else a new one.</summary>
    private HevcPicture NewPicture(HevcSps sps, HevcPps pps)
    {
        foreach (HevcDpbPicture p in _live)
        {
            p.InBuffer = false;
        }

        foreach (HevcDpbPicture p in _dpb.Pictures)
        {
            p.InBuffer = true;
        }

        for (int i = _live.Count - 1; i >= 0; i--)
        {
            HevcDpbPicture p = _live[i];
            if (!p.InBuffer && (p.Released || !p.PicOutput) && p.Picture.UseCount == 0 && p.Picture.Progress is not { IsComplete: false })
            {
                _pool.Add(p.Picture);
                _live.RemoveAt(i);
            }
        }

        for (int i = 0; i < _pool.Count; i++)
        {
            HevcPicture recycled = _pool[i];
            if (recycled.Fits(sps, pps, BytePlanes))
            {
                _pool.RemoveAt(i);
                recycled.Clear(sps, pps);
                return recycled;
            }
        }

        if (_pool.Count > 16)
        {
            // Pictures of parameter sets no longer used. With frame threads many pictures of the same ones may be free at
            // once, and stay for the next ones.
            _pool.RemoveAll(p => !p.Fits(sps, pps, BytePlanes));
        }

        return new HevcPicture(sps, pps, BytePlanes);
    }

    /// <summary>Completes the last picture and outputs every picture still waiting, at the end of the stream.</summary>
    internal void Flush(List<(HevcDpbPicture Picture, int Poc)> output, CancellationToken cancellationToken = default)
    {
        FinishPicture(output, cancellationToken);
        _dpb.Flush(output);
        WaitForJobs();
    }

    /// <summary>Waits until every picture on the frame workers is decoded.</summary>
    internal void WaitForJobs()
    {
        foreach (HevcFrameJob job in _inFlight)
        {
            job.WaitDone();
        }

        RetireFinished();
    }

    /// <summary>Waits for the frame workers and lets their threads end (idle ones end on their own after a second).</summary>
    internal void Close()
    {
        WaitForJobs();
        _workers?.Dispose();
        _workers = null;
    }

    /// <summary>Drops the picture being decoded and empties the buffer, for a seek; decoding starts again at an IRAP picture.</summary>
    internal void Reset()
    {
        WaitForJobs();
        _segments.Clear();
        _picture = null;
        _current = null;
        _dpb.Clear();
        _live.Clear();
    }

    private void FinishPicture(List<(HevcDpbPicture Picture, int Poc)> output, CancellationToken cancellationToken)
    {
        if (_picture is null || _current is null)
        {
            return;
        }

        HevcPicture picture = _picture;
        HevcDpbPicture current = _current;
        _picture = null;
        _current = null;
        if (_segments.Count == 0)
        {
            // No slice segment was taken (the first one failed): the picture is dropped.
            current.PicOutput = false;
            return;
        }

        if (Threaded && !InFrameFaster(picture))
        {
            StartJob(current);
            _dpb.Finish(current, _picOutput, output);
            return;
        }

        // Decoded here, the picture is whole when it leaves: readers need not wait for it.
        picture.Progress = null;
        try
        {
            if (DecodeSamples)
            {
                _segments[^1].EndTs = picture.Layout.TsToRs.Length;
                HevcChainSet set = new(HevcDecoder.Chains(picture, _segments), parallelism, cancellationToken);
                try
                {
                    set.Decode(picture);
                }
                catch (CorruptDataException) when (ConcealErrors)
                {
                    if (set.Shared)
                    {
                        // Chains on several threads stop wherever they were: decoded again one after another, the picture
                        // keeps what a single thread decodes, the same on any number of threads.
                        set = new HevcChainSet(HevcDecoder.Chains(picture, _segments), 1, cancellationToken);
                        try
                        {
                            set.Decode(picture);
                        }
                        catch (CorruptDataException)
                        {
                        }
                    }

                    // The coding tree blocks before the damage stay; the rest are concealed.
                    HevcDecoder.Conceal(picture, set.Decoded);
                }

                HevcLoopFilter.Apply(picture, parallelism, cancellationToken);
                if (picture.ColMotion is null)
                {
                    picture.ColMotion = new HevcColMotion(picture);
                }
                else
                {
                    picture.ColMotion.Update(picture);
                }
            }
        }
        finally
        {
            _segments.Clear();
        }

        _dpb.Finish(current, _picOutput, output);
    }

    /// <summary>Hands the picture to a frame worker, once fewer than the limit are in flight.</summary>
    private void StartJob(HevcDpbPicture current)
    {
        HevcPicture picture = current.Picture;
        HevcSps sps = picture.Sps;
        RetireFinished();
        _frameLimit = FrameLimit(sps);
        while (_inFlight.Count >= _frameLimit)
        {
            _inFlight[0].WaitDone();
            RetireFinished();
        }

        picture.Progress ??= new FrameProgress();
        picture.Progress.Reset(sps.Height, sps.Height);
        if (picture.ColMotion is null || picture.ColMotion.Width16 != (sps.Width + 15) >> 4 || picture.ColMotion.Height16 != (sps.Height + 15) >> 4)
        {
            picture.ColMotion = new HevcColMotion(sps);
        }

        current.Error = null;
        HevcFrameJob job = _spareJobs.TryPop(out HevcFrameJob? spare) ? spare : new HevcFrameJob();
        job.RowsPublished = RowsPublished;
        _segments = job.Prepare(current, _segments);
        _inFlight.Add(job);
        PeakInFlight = Math.Max(PeakInFlight, _inFlight.Count);
        _workers ??= new FrameWorkers(FrameThreads, "Egami HEVC frame worker");
        _workers.Start(job);
    }

    /// <summary>
    /// Whether a picture with wavefront rows or tiles decodes faster on the calling thread with its rows and tiles on the
    /// parallelism's threads than on a frame worker: when only a few pictures fit in flight, as at 4K. Pictures on frame workers
    /// that it predicts from are waited for row by row as on a worker.
    /// </summary>
    private bool InFrameFaster(HevcPicture picture) =>
        parallelism > 1 && (picture.Pps.EntropyCodingSync || picture.Pps.TilesEnabled) && FrameLimit(picture.Sps) <= 4;

    /// <summary>Retires the jobs at the front of the flight that have finished, in decode order.</summary>
    private void RetireFinished()
    {
        int done = 0;
        while (done < _inFlight.Count && _inFlight[done].IsDone)
        {
            _inFlight[done].Retire();
            _spareJobs.Push(_inFlight[done]);
            done++;
        }

        _inFlight.RemoveRange(0, done);
    }

    /// <summary>
    /// How many pictures may be in flight at the SPS's size: up to <see cref="FrameThreads"/>, and as many as fit about 200 MB of
    /// samples, SAO copies and block maps, at least 2; no more than <see cref="MaxFramesInFlight"/> when it is set.
    /// </summary>
    private int FrameLimit(HevcSps sps)
    {
        long samples = (long)sps.Width * sps.Height;
        long chroma = sps.ChromaFormatIdc switch { 0 => 0, 1 => samples / 2, 2 => samples, _ => 2 * samples };
        long bytes = ((samples + chroma) * 2 * 2) + (samples / 16 * 30);
        int limit = (int)Math.Clamp(200_000_000 / Math.Max(1, bytes), 2, Math.Max(2, FrameThreads));
        return MaxFramesInFlight > 0 ? Math.Min(limit, MaxFramesInFlight) : limit;
    }
}
