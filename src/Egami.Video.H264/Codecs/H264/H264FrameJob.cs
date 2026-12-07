using Egami.FrameThreads;

namespace Egami.Video.Codecs.H264;

/// <summary>
/// A picture decoded on a frame worker (V10 stage A): the slices the caller's thread parsed the headers and built the reference
/// lists of, decoded in order with the deblocking filter close behind, then the concealment of what no slice covered, the rest
/// of the filter and the border. Rows are published to the frame's <see cref="FrameProgress"/> as they become final, so later
/// pictures that read them start before this one ends. The diagnostics are kept here until <see cref="H264Decoder"/> retires the
/// job in decode order; damage and the first error go on the frame, which carries them out. Jobs and their buffers are reused.
/// </summary>
internal sealed class H264FrameJob : FrameWork
{
    private readonly List<byte[]> _padded = [];
    private H264MbState? _frameMb;
    private H264MbState? _fieldMb;
    private Action<int>? _behind;

    // Macroblock rows decoded from the top without a gap, deblocked, and published (final, border filled).
    private int _decodedRows;
    private int _deblockedRows;
    private int _published;
    private bool _topDone;
    private int _publishLimit;

    internal H264SliceDecoder Slices { get; } = new();

    internal H264Deblock Deblock { get; } = new();

    /// <summary>Gets the deblocking parameters of each slice, by slice number.</summary>
    internal List<H264FilterParams> SliceParams { get; } = [];

    /// <summary>Gets the slices, in the order they came.</summary>
    internal List<H264Decoder.SliceJob> Jobs { get; } = [];

    /// <summary>Gets the diagnostics the job made, given to the decoder's report when it retires.</summary>
    internal List<(string Id, string Message)> Reports { get; } = [];

    /// <summary>Gets the frames whose <see cref="H264Picture.UseCount"/> the job holds.</summary>
    internal List<H264Picture> Uses { get; } = [];

    /// <summary>Gets or sets the frame decoded into.</summary>
    internal H264Picture Frame { get; set; } = null!;

    /// <summary>Gets or sets the picture decoded: the frame, or the view of the field.</summary>
    internal H264Picture Picture { get; set; } = null!;

    /// <summary>Gets or sets the macroblock state of the picture.</summary>
    internal H264MbState Mb { get; set; } = null!;

    /// <summary>Gets or sets the first slice header of the picture.</summary>
    internal H264SliceHeader First { get; set; } = null!;

    /// <summary>Gets or sets the frame or field missing macroblocks are copied from, or null for gray.</summary>
    internal H264Picture? ConcealSource { get; set; }

    /// <summary>Gets or sets the packet the picture came in, for diagnostics.</summary>
    internal int Packet { get; set; }

    /// <summary>Gets whether a slice was broken or macroblocks were missing.</summary>
    internal bool Damaged { get; private set; }

    /// <summary>Gets the first error a slice or missing macroblocks gave, which Throw mode raises when the frame comes out.</summary>
    internal CorruptDataException? Corrupt { get; private set; }

    /// <summary>Gets ready for a new picture of a frame of the SPS: a cleared macroblock state of the picture's kind.</summary>
    internal void Prepare(H264Sps sps, bool fieldPicture)
    {
        ref H264MbState? state = ref fieldPicture ? ref _fieldMb : ref _frameMb;
        int heightMbs = fieldPicture ? sps.HeightInMbs / 2 : sps.HeightInMbs;
        if (state is null || state.WidthMbs != sps.WidthInMbs || state.HeightMbs != heightMbs || state.ChromaW4 != (sps.ChromaFormatIdc == 0 ? 0 : sps.WidthInMbs * 2)
            || state.ChromaH4 != ChromaH4(sps, heightMbs))
        {
            state = new H264MbState(sps.WidthInMbs, heightMbs, sps.ChromaFormatIdc, fieldPicture);
        }

        Mb = state;
        Mb.Clear();
        SliceParams.Clear();
        Jobs.Clear();
        Reports.Clear();
        Uses.Clear();
        ConcealSource = null;
        Damaged = false;
        Corrupt = null;
        _decodedRows = _deblockedRows = _published = 0;
        _topDone = false;

        static int ChromaH4(H264Sps sps, int heightMbs) => sps.ChromaFormatIdc switch { 0 => 0, 1 => heightMbs * 2, _ => heightMbs * 4 };
    }

    /// <summary>Copies a slice's RBSP into reused buffer <paramref name="index"/> with 16 zero bytes after it for the bit reader.</summary>
    internal byte[] Pad(int index, byte[] rbsp)
    {
        while (_padded.Count <= index)
        {
            _padded.Add([]);
        }

        byte[] padded = _padded[index];
        if (padded.Length < rbsp.Length + 16)
        {
            padded = _padded[index] = new byte[rbsp.Length + 1024];
        }

        rbsp.CopyTo(padded, 0);
        padded.AsSpan(rbsp.Length, 16).Clear();
        return padded;
    }

    /// <inheritdoc/>
    protected override void Execute()
    {
        H264Sps sps = First.Sps;
        H264Picture pic = Picture;
        H264MbState mb = Mb;
        for (int j = 0; j < Jobs.Count; j++)
        {
            H264Decoder.SliceJob job = Jobs[j];

            // A later slice of a broken stream may start above where this one ends and decode those macroblocks again, so
            // only the rows above every later slice's first macroblock are published while this one decodes.
            int next = int.MaxValue;
            for (int k = j + 1; k < Jobs.Count; k++)
            {
                next = Math.Min(next, Jobs[k].Header.FirstMb);
            }

            _publishLimit = next == int.MaxValue ? int.MaxValue : (next / mb.WidthMbs) - 1;
            // An MBAFF frame is deblocked once it is decoded, pair by pair.
            Slices.RowFinished = First.Mbaff ? null : _behind ??= DeblockBehind;
            try
            {
                Slices.Decode(job.Header, job.Data, job.Length, pic, mb, job.SliceNum, job.List0, job.List1, job.ImplicitWeights);
            }
            catch (CorruptDataException e)
            {
                Damaged = true;
                Reports.Add(("H264.CorruptFrame", $"A slice of frame_num {job.Header.FrameNum} cannot be decoded ({e.Message})."));
                Corrupt ??= e;
            }
            finally
            {
                Slices.RowFinished = null;
            }
        }

        int missing = 0;
        foreach (int slice in mb.Slice)
        {
            missing += slice < 0 ? 1 : 0;
        }

        if (missing > 0)
        {
            Damaged = true;
            string problem = $"{missing} of {mb.Slice.Length} macroblocks of frame_num {First.FrameNum} are missing";
            Reports.Add(("H264.CorruptFrame", problem + "; they are filled from the frame before."));
            ConcealSource?.WaitRows(int.MaxValue);
            H264Decoder.Conceal(pic, mb, sps, ConcealSource);
            Corrupt ??= H264Errors.Corrupt(problem + ".");
        }

        if (First.Mbaff)
        {
            // Direct prediction of later pictures reads which pairs are fields.
            bool[] pairs = Frame.FieldPairs is { } kept && kept.Length == mb.FieldMb.Length ? kept : new bool[mb.FieldMb.Length];
            mb.FieldMb.CopyTo(pairs, 0);
            Frame.FieldPairs = pairs;
            Deblock.FilterMbaff(pic, mb, SliceParams, sps.BitDepthLuma, sps.BitDepthChroma);
        }
        else
        {
            Deblock.Filter(pic, mb, SliceParams, sps.BitDepthLuma, sps.BitDepthChroma, _deblockedRows, mb.HeightMbs);
        }

        if (Damaged)
        {
            Frame.Damaged = true;
            Frame.Error ??= Corrupt;
        }

        // The rest of the border, then every row of the picture is final.
        pic.ExtendSides(_published * 16, pic.Height);
        if (!_topDone && pic.Parity <= 0)
        {
            pic.ExtendTop();
        }

        if (pic.Parity != 0)
        {
            pic.ExtendBottom();
        }

        FrameProgress progress = Frame.Progress!;
        if (pic.Parity < 0)
        {
            progress.Release();
        }
        else
        {
            progress.Publish(pic.Parity, pic.Height);
        }
    }

    /// <inheritdoc/>
    protected override void OnFailed()
    {
        // Before the rows are released, so the frame carries the error when it comes out.
        Frame.Error ??= Error;
        Frame.Progress?.Release();
    }

    /// <summary>
    /// Deblocks the rows decoded so far as decoding goes, as <see cref="H264Decoder"/> does on one thread: a row once the row
    /// below it is decoded. A row's filter changes up to three rows of the row above, so the rows above that are final, and are
    /// published with their border.
    /// </summary>
    private void DeblockBehind(int row)
    {
        H264MbState mb = Mb;
        int cols = mb.WidthMbs;
        int[] slice = mb.Slice;
        while (_decodedRows <= row && slice.AsSpan(_decodedRows * cols, cols).IndexOf(-1) < 0)
        {
            _decodedRows++;
        }

        if (_deblockedRows < _decodedRows - 1)
        {
            H264Sps sps = First.Sps;
            Deblock.Filter(Picture, mb, SliceParams, sps.BitDepthLuma, sps.BitDepthChroma, _deblockedRows, _decodedRows - 1);
            _deblockedRows = _decodedRows - 1;
            Publish(_deblockedRows - 1);
        }
    }

    /// <summary>Fills the border of macroblock rows up to <paramref name="rows"/> and publishes them.</summary>
    private void Publish(int rows)
    {
        rows = Math.Min(rows, _publishLimit);
        if (rows <= _published)
        {
            return;
        }

        H264Picture pic = Picture;
        pic.ExtendSides(_published * 16, rows * 16);
        if (!_topDone && pic.Parity <= 0)
        {
            pic.ExtendTop();
            _topDone = true;
        }

        _published = rows;
        FrameProgress progress = Frame.Progress!;
        if (pic.Parity < 0)
        {
            progress.Publish(0, rows * 8);
            progress.Publish(1, rows * 8);
        }
        else
        {
            progress.Publish(pic.Parity, rows * 16);
        }
    }
}
