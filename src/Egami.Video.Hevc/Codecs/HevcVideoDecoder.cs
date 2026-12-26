using System.Diagnostics.CodeAnalysis;

using Egami.Colors;
using Egami.Heic;
using Egami.Nal;
using Egami.Pixels;

namespace Egami.Video.Codecs;

/// <summary>
/// The HEVC codec adapter: Egami.Video's send and receive loop over Egami.Heic's <see cref="HevcStreamDecoder"/>. Packets are
/// access units, length-prefixed after an hvcC record (MP4, Matroska) or Annex B (raw streams). Frames come out in output order,
/// which B-frames make different from decode order, so each frame takes the smallest packet timestamp still waiting, with the
/// HDR10+ metadata its packet carried. A picture is complete when the next access unit starts, so a frame comes out one packet
/// late, and the last ones at <see cref="Flush"/>. With frame threads (the default where <see cref="EgamiContext.MaxParallelism"/>
/// is above 1, unless <see cref="VideoDecoderOptions.LowDelay"/>) frames come out a few packets later, once they are decoded; a
/// broken picture's error in Throw mode is raised when its frame comes out, and Skip mode drops that frame.
/// </summary>
internal sealed class HevcVideoDecoder : IVideoDecoder
{
    private readonly VideoTrackInfo _track;
    private readonly EgamiContext _egami;
    private readonly DecodeErrorMode _errors;
    private readonly HevcStreamDecoder _decoder;
    private readonly int _lengthSize;
    private readonly Queue<YuvVideoFrame> _ready = new();
    private readonly PriorityQueue<(MediaTime Time, MediaTime? Duration, Hdr10PlusMetadata? Hdr10Plus), (int Sequence, MediaTime Time)> _times = new();

#if !EGAMI_RELEASED_DEPENDENCIES
    // The coded video sequence the last picture sent is in, and the HDR10+ metadata waiting for its picture by packet tag: the
    // decoder returns a tag with each frame, so a frame has its own packet's metadata and tells which sequence it is in.
    // Egami.Heic 1.6.0 has no tags: there the metadata goes with the timestamp, and every picture counts as of one sequence.
    private int _sequence;
    private readonly Dictionary<long, Hdr10PlusMetadata> _hdr10Plus = [];
#endif
    private DiagnosticReporter? _diagnostics;
    private HdrMetadata? _hdr;
    private bool _waitingForIrap;

    // As the decoder tracks them (8.1.3): whether no picture was decoded since the start or a reset, whether an end of sequence
    // came, and whether the RASL pictures of the last IRAP picture are skipped, which then give no frame and take no timestamp.
    private bool _first = true;
    private bool _afterEndOfSequence;
    private bool _skipRasl;

    // Per PPS id: 0 when its slices have no pic_output_flag, else 1 more than the extra header bits that come before it.
    private readonly byte[] _outputFlagAfter = new byte[64];
    private bool _outputFlags;
    private int _packet = -1;
    private bool _disposed;

    public HevcVideoDecoder(VideoTrackInfo track, VideoDecoderOptions options, MediaContext context)
    {
        _track = track;
        _egami = context.Egami;
        _errors = options.Errors;
        _decoder = new HevcStreamDecoder(new HevcDecoderOptions { ConcealErrors = _errors == DecodeErrorMode.Conceal, FrameThreads = true, LowDelay = options.LowDelay, MaxFramesInFlight = options.MaxFramesInFlight }, _egami);
        _hdr = track.Hdr;
        ReadOnlyMemory<byte> config = string.Equals(track.CodecId, CodecIds.QuickTimeVideo, StringComparison.Ordinal)
            ? HevcCodec.DolbyVisionConfiguration(track.CodecPrivate)
            : track.CodecPrivate;
        if (!config.IsEmpty)
        {
            try
            {
                _decoder.SetConfiguration(config.Span);
                _lengthSize = (config.Span[21] & 3) + 1;
                ReadConfigurationSets(config.Span);
            }
            catch (CorruptDataException e)
            {
                Report("Hevc.CorruptFrame", $"The track's hvcC record cannot be read ({e.Message}).");
                if (_errors == DecodeErrorMode.Throw)
                {
                    throw;
                }
            }
        }
    }

    public void Send(EncodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _packet++;
        List<ReadOnlyMemory<byte>> units;
        try
        {
            units = _lengthSize == 0 ? NalFraming.SplitAnnexB(packet.Data) : NalFraming.SplitLengthPrefixed(packet.Data, _lengthSize);
        }
        catch (CorruptDataException e) when (_errors != DecodeErrorMode.Throw)
        {
            Report("Hevc.CorruptFrame", $"Packet {_packet} cannot be split into NAL units ({e.Message}).");
            return;
        }

        (int pictures, int sequence, bool irap, Hdr10PlusMetadata? hdr10Plus) = Scan(units);
        if (_waitingForIrap)
        {
            if (!irap)
            {
                return;
            }

            _waitingForIrap = false;
        }

        try
        {
#if EGAMI_RELEASED_DEPENDENCIES
            _decoder.Send(packet.Data.Span);
#else
            // A packet's pictures have one tag: its number, and the sequence its first picture is in.
            long tag = ((long)sequence << 32) | (uint)_packet;
            if (hdr10Plus is not null && pictures > 0)
            {
                _hdr10Plus[tag] = hdr10Plus;
            }

            _decoder.Send(packet.Data.Span, tag);
#endif
        }
        catch (CorruptDataException e) when (_errors != DecodeErrorMode.Throw)
        {
            // Conceal reaches here only for damage it cannot cover, such as a broken slice header; both modes then start again at
            // the next IRAP picture.
            Report("Hevc.CorruptFrame", $"Packet {_packet} cannot be decoded ({e.Message}); frames up to the next IRAP picture are dropped.");
            TakeOutput();
            _decoder.Reset();
            ForgetWaiting();
            _first = true;
            _waitingForIrap = true;
            return;
        }

        for (int i = 0; i < pictures; i++)
        {
            _times.Enqueue((packet.Timestamp, packet.Duration, hdr10Plus), (sequence, packet.Timestamp));
        }

        TakeOutput();
    }

    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        try
        {
            _decoder.Flush();
        }
        catch (CorruptDataException e) when (_errors != DecodeErrorMode.Throw)
        {
            Report("Hevc.CorruptFrame", $"The last picture cannot be decoded ({e.Message}).");
        }

        TakeOutput();
        ForgetWaiting();
    }

    public bool TryReceive([NotNullWhen(true)] out YuvVideoFrame? frame)
    {
        if (_ready.TryDequeue(out frame))
        {
            return true;
        }

        if (_disposed)
        {
            return false;
        }

        // With frame threads a frame may have finished decoding since the last packet.
        TakeOutput();
        return _ready.TryDequeue(out frame);
    }

    public void Reset()
    {
        while (_ready.TryDequeue(out YuvVideoFrame? frame))
        {
            frame.Dispose();
        }

        _decoder.Reset();
        ForgetWaiting();
        _waitingForIrap = false;
        _first = true;
        _afterEndOfSequence = false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        while (_ready.TryDequeue(out YuvVideoFrame? frame))
        {
            frame.Dispose();
        }

        _decoder.Dispose();
        _diagnostics?.Dispose();
    }

    /// <summary>
    /// The frame's color: the VUI's colour description wins over the container's; without either, the matrix is BT.601 for
    /// standard definition and BT.709 above, as players assume (the decoder's own default).
    /// </summary>
    internal static ColorCodePoints ColorOf(ColorCodePoints stream, int height, ColorCodePoints? container)
    {
        bool unspecified = stream.Primaries == 2 && stream.TransferCharacteristics == 2 && stream.MatrixCoefficients == (height <= 576 ? 6 : 1);
        return unspecified && container is { } c ? (stream.FullRange ? c with { FullRange = true } : c) : stream;
    }

    /// <summary>
    /// What an access unit holds: how many pictures start in it that the decoder outputs (VCL units of the base layer with
    /// first_slice_segment_in_pic_flag, but not pictures it skips or whose pic_output_flag is 0), whether one is an IRAP picture,
    /// the coded video sequence the first of them is in, and the HDR10+ metadata and mastering display and content light level of
    /// its prefix SEI.
    /// </summary>
    private (int Pictures, int Sequence, bool Irap, Hdr10PlusMetadata? Hdr10Plus) Scan(List<ReadOnlyMemory<byte>> units)
    {
        int pictures = 0, sequence = 0;
        bool irap = false;
        Hdr10PlusMetadata? hdr10Plus = null;
        foreach (ReadOnlyMemory<byte> memory in units)
        {
            ReadOnlySpan<byte> unit = memory.Span;
            // An end of sequence unit is its 2-byte header alone.
            if (unit.Length < 2)
            {
                continue;
            }

            int type = (unit[0] >> 1) & 63, layer = ((unit[0] & 1) << 5) | (unit[1] >> 3);
            if (layer != 0)
            {
                continue;
            }

            if (type < 32 && unit.Length > 2 && (unit[2] & 0x80) != 0)
            {
                if (type is >= 16 and <= 23)
                {
                    // BLA and IDR pictures, and a CRA picture first in the stream or after an end of sequence, skip their RASL pictures.
                    _skipRasl = _first || _afterEndOfSequence || type <= 20;
#if !EGAMI_RELEASED_DEPENDENCIES
                    if (_skipRasl)
                    {
                        // A new coded video sequence: what the one before still holds comes out first, or is dropped.
                        _sequence++;
                    }

#endif
                    _first = _afterEndOfSequence = false;
                    irap = true;
                }
#if !EGAMI_RELEASED_DEPENDENCIES
                else if (_first)
                {
                    // Before the first IRAP picture, where the decoder starts. Egami.Heic 1.6.0's decodes these pictures.
                    continue;
                }
#endif
                else if (_skipRasl && type is 8 or 9)
                {
                    continue;
                }

                if (!_outputFlags || IsOutput(unit, type))
                {
#if !EGAMI_RELEASED_DEPENDENCIES
                    sequence = pictures == 0 ? _sequence : sequence;
#endif
                    pictures++;
                }
            }
            else if (type == 34)
            {
                ReadPps(unit);
            }
            else if (type == 36)
            {
                _afterEndOfSequence = true;
            }
            else if (type == 39)
            {
                HevcSeiMessages sei = HevcSeiMessages.Read(NalFraming.Unescape(unit), _hdr);
                hdr10Plus ??= sei.Hdr10Plus;
                if (sei.Hdr is { } hdr)
                {
                    _hdr = hdr;
                }
            }
        }

        return (pictures, sequence, irap, hdr10Plus);
    }

    // The PPSs among an hvcC record's parameter set arrays (ISO/IEC 14496-15 8.3.3.1), after its 22 bytes of fields.
    private void ReadConfigurationSets(ReadOnlySpan<byte> config)
    {
        int at = 23;
        for (int array = 0; array < config[22] && at + 3 <= config.Length; array++)
        {
            int count = (config[at + 1] << 8) | config[at + 2];
            at += 3;
            for (int i = 0; i < count && at + 2 <= config.Length; i++)
            {
                int length = Math.Min((config[at] << 8) | config[at + 1], config.Length - at - 2);
                ReadOnlySpan<byte> unit = config.Slice(at + 2, length);
                at += 2 + length;
                if (unit.Length >= 3 && ((unit[0] >> 1) & 63) == 34)
                {
                    ReadPps(unit);
                }
            }
        }
    }

    // A reader past the NAL unit header, over as much of the unit as the first syntax elements take.
    private static NalBitReader Head(ReadOnlySpan<byte> unit) => new(NalFraming.Unescape(unit[..Math.Min(unit.Length, 16)]), 2);

    // Notes whether a PPS's slices have pic_output_flag (7.3.2.3.1). A broken one is left to the decoder to report.
    private void ReadPps(ReadOnlySpan<byte> unit)
    {
        try
        {
            NalBitReader r = Head(unit);
            uint id = r.Ue("pps_pic_parameter_set_id", 63);
            r.Ue("pps_seq_parameter_set_id", 15);
            r.Flag("dependent_slice_segments_enabled_flag");
            bool present = r.Flag("output_flag_present_flag");
            int extra = (int)r.U(3, "num_extra_slice_header_bits");
            _outputFlagAfter[id] = present ? (byte)(1 + extra) : (byte)0;
            _outputFlags |= present;
        }
        catch (CorruptDataException)
        {
        }
    }

    // Whether the picture a first slice segment starts is output (pic_output_flag, 7.3.6.1): one that is not gives no frame.
    private bool IsOutput(ReadOnlySpan<byte> unit, int type)
    {
        try
        {
            NalBitReader r = Head(unit);
            r.Flag("first_slice_segment_in_pic_flag");
            if (type is >= 16 and <= 23)
            {
                r.Flag("no_output_of_prior_pics_flag");
            }

            int after = _outputFlagAfter[r.Ue("slice_pic_parameter_set_id", 63)];
            if (after == 0)
            {
                return true;
            }

            r.U(after - 1, "slice_reserved_flag");
            r.Ue("slice_type", 2);
            return r.Flag("pic_output_flag");
        }
        catch (CorruptDataException)
        {
            return true;
        }
    }

    private void ForgetWaiting()
    {
        _times.Clear();
#if !EGAMI_RELEASED_DEPENDENCIES
        _hdr10Plus.Clear();
#endif
    }

#if !EGAMI_RELEASED_DEPENDENCIES
    // A frame of a later sequence is out: the decoder dropped whatever of earlier ones still waits, so their timestamps and
    // metadata go too.
    private void ForgetSequencesBefore(int sequence)
    {
        bool dropped = false;
        while (_times.TryPeek(out _, out (int Sequence, MediaTime Time) waiting) && waiting.Sequence < sequence)
        {
            _times.Dequeue();
            dropped = true;
        }

        if (!dropped)
        {
            return;
        }

        foreach (long tag in _hdr10Plus.Keys)
        {
            if ((int)(tag >> 32) < sequence)
            {
                _hdr10Plus.Remove(tag);
            }
        }
    }
#endif

    private void TakeOutput()
    {
        while (_decoder.NextFrame is { } next)
        {
#if !EGAMI_RELEASED_DEPENDENCIES
            ForgetSequencesBefore((int)(next.Tag >> 32));
#endif
            (MediaTime time, MediaTime? duration, Hdr10PlusMetadata? hdr10Plus) = _times.TryDequeue(out var t, out _) ? t : (MediaTime.Zero, null, null);
#if !EGAMI_RELEASED_DEPENDENCIES
            // The picture's own, whichever packet the time is from (a raw stream's times are in decoding order).
            _hdr10Plus.Remove(next.Tag, out hdr10Plus);
#endif
            ColorCodePoints color = ColorOf(next.Color, next.Height, _track.Color);
            ChromaSiting siting = _track.ChromaSiting ?? ChromaSiting.Left;
            YuvColor yuvColor = color.TryGetYuvColor(siting, out YuvColor c) ? c
                : new YuvColor(next.Height <= 576 ? YuvMatrix.Bt601 : YuvMatrix.Bt709, color.FullRange ? YuvRange.Full : YuvRange.Limited, siting);
            YuvRaster raster = next.BitDepth == 8
                ? YuvRaster.Create(next.Width, next.Height, next.Chroma, yuvColor, false, _egami)
                : YuvRaster.Create(next.Width, next.Height, next.Chroma, next.BitDepth is 9 or 11 ? next.BitDepth + 1 : next.BitDepth, yuvColor, false, _egami);
            try
            {
                try
                {
                    _decoder.TryReceiveFrame(raster, out _);
                }
                catch (CorruptDataException e) when (_errors != DecodeErrorMode.Throw)
                {
                    // A picture a frame worker found broken: its frame is dropped, and its timestamp with it.
                    Report("Hevc.CorruptFrame", $"The frame with order count {next.Poc} cannot be decoded ({e.Message}); it is dropped.");
                    raster.Dispose();
                    continue;
                }

                raster.Metadata.CodePoints = color;
                raster.Metadata.Hdr = _hdr;
                _ready.Enqueue(new YuvVideoFrame(raster, time, duration, color) { Hdr = _hdr, Hdr10Plus = hdr10Plus });
            }
            catch
            {
                raster.Dispose();
                throw;
            }
        }
    }

    private void Report(string id, string message)
    {
        if (_egami.Diagnostics is null)
        {
            return;
        }

        _diagnostics ??= _egami.StartDiagnostics();
        _diagnostics.Report(DiagnosticLevel.Warning, id, message, frame: _packet);
    }
}
