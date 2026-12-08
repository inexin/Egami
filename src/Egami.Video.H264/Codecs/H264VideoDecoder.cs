using System.Diagnostics.CodeAnalysis;
using System.Runtime.Intrinsics;

using Egami.Colors;
using Egami.FrameThreads;
using Egami.Pixels;
using Egami.Video.Codecs.H264;

namespace Egami.Video.Codecs;

/// <summary>
/// The H.264 codec adapter: the send and receive loop over <see cref="H264Decoder"/>. Packets are access units, length-prefixed
/// after an avcC record (MP4, Matroska) or Annex B (raw streams, AVI, MPEG-TS). Frames come out in output order, which B-frames
/// make different from decode order, so each frame takes the smallest packet timestamp still waiting. Frames come out at their
/// cropped size, as YuvRaster&lt;byte&gt; at 8 bits and YuvRaster&lt;ushort&gt; above. With frame threads (the default where
/// <see cref="EgamiContext.MaxParallelism"/> is above 1, unless <see cref="VideoDecoderOptions.LowDelay"/>) a frame the decoder
/// outputs may still be decoding: it waits, in output order, until it is whole and is copied then, so frames come out a few
/// packets later. A broken picture's error in Throw mode is raised when its frame comes out, and Skip mode drops a frame its
/// worker found broken then.
/// </summary>
internal sealed class H264VideoDecoder : IVideoDecoder
{
    private readonly VideoTrackInfo _track;
    private readonly EgamiContext _egami;
    private readonly DecodeErrorMode _errors;
    private readonly H264Decoder _decoder;
    private readonly Queue<YuvVideoFrame> _ready = new();
    private readonly FrameOutputQueue<(H264Picture Picture, MediaTime Time, MediaTime? Duration)> _decoding = new();
    private readonly PriorityQueue<(MediaTime Time, MediaTime? Duration), MediaTime> _times = new();
    private DiagnosticReporter? _diagnostics;
    private HdrMetadata? _hdr;

    // Whether the frame before was interlaced, which pic_struct 3 to 6 of a frame picture keeps (as FFmpeg reports it).
    private bool _prevInterlaced;
    private int _packet = -1;
    private bool _disposed;

    public H264VideoDecoder(VideoTrackInfo track, VideoDecoderOptions options, MediaContext context)
    {
        _track = track;
        _egami = context.Egami;
        _errors = options.Errors;
        _decoder = new H264Decoder(_egami.Limits, _errors)
        {
            MaxParallelism = Math.Max(1, _egami.MaxParallelism),
            FrameThreads = H264Decoder.DefaultFrameThreads(_egami.MaxParallelism, options.LowDelay || options.MaxFramesInFlight == 1),
            MaxFramesInFlight = options.MaxFramesInFlight ?? 0,
            Packet = _packet,
            Report = (id, message, packet) => Report(DiagnosticLevel.Warning, id, message, packet),
        };
        _hdr = track.Hdr;
        if (!track.CodecPrivate.IsEmpty)
        {
            try
            {
                if (H264Config.Parse(track.CodecPrivate) is { } config)
                {
                    _decoder.Configure(config);
                }
            }
            catch (CorruptDataException e)
            {
                Report(DiagnosticLevel.Warning, "H264.CorruptFrame", $"The track's avcC record cannot be read ({e.Message}).", _packet);
                if (_errors == DecodeErrorMode.Throw)
                {
                    throw;
                }
            }
        }
    }

    /// <summary>Gets how many frame buffers the decoder holds.</summary>
    internal int FrameBuffers => _decoder.FrameBuffers;

    /// <summary>Gets the most pictures that were in flight at once, for tests.</summary>
    internal int PeakInFlight => _decoder.PeakInFlight;

    public void Send(EncodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _packet++;
        _decoder.Packet = _packet;
        int started = _decoder.PicturesStarted;
        try
        {
            _decoder.Decode(packet.Data, null);
        }
        catch (CorruptDataException e) when (_errors != DecodeErrorMode.Throw)
        {
            Report(DiagnosticLevel.Warning, "H264.CorruptFrame", $"Packet {_packet} cannot be decoded ({e.Message}).", _packet);
        }
        finally
        {
            for (int i = started; i < _decoder.PicturesStarted; i++)
            {
                _times.Enqueue((packet.Timestamp, packet.Duration), packet.Timestamp);
            }
        }

        _decoder.CollectFinished();
        TakeOutput();
    }

    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _decoder.Flush();
        _decoder.CollectFinished();
        TakeOutput();
        _times.Clear();
        Copy(wait: true);
    }

    public bool TryReceive([NotNullWhen(true)] out YuvVideoFrame? frame)
    {
        if (_ready.TryDequeue(out frame))
        {
            return true;
        }

        if (_decoding.Count == 0 || _disposed)
        {
            return false;
        }

        _decoder.CollectFinished();
        Copy(wait: false);
        return _ready.TryDequeue(out frame);
    }

    public void Reset()
    {
        while (_ready.TryDequeue(out YuvVideoFrame? frame))
        {
            frame.Dispose();
        }

        _decoder.Reset();
        _decoding.Clear(static entry => entry.Picture.UseCount--);
        _times.Clear();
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

        _decoder.Close();
        _decoding.Clear(static entry => entry.Picture.UseCount--);
        _diagnostics?.Dispose();
    }

    /// <summary>Gets the chroma siting of an H.264 chroma_sample_loc_type (E.2.1, Figure E-1), or null when absent.</summary>
    internal static ChromaSiting? SitingOf(int chromaSampleLocation) => chromaSampleLocation switch
    {
        0 => ChromaSiting.Left,
        1 => ChromaSiting.Center,
        2 => ChromaSiting.TopLeft,
        _ => null,
    };

    /// <summary>
    /// The frame's color: the VUI's colour description wins over the container's; without either, the matrix is BT.601 for
    /// standard definition and BT.709 above, as players assume.
    /// </summary>
    internal static ColorCodePoints ColorOf(H264Sps sps, ColorCodePoints? container)
    {
        H264Vui? vui = sps.Vui;
        if (vui is not null && (vui.ColourPrimaries != 2 || vui.TransferCharacteristics != 2 || vui.MatrixCoefficients != 2))
        {
            return new ColorCodePoints((byte)vui.ColourPrimaries, (byte)vui.TransferCharacteristics, (byte)vui.MatrixCoefficients, vui.FullRange);
        }

        if (container is { } c)
        {
            return vui is not null && vui.FullRange ? c with { FullRange = true } : c;
        }

        return new ColorCodePoints(2, 2, (byte)(sps.CroppedHeight <= 576 ? 6 : 1), vui?.FullRange ?? false);
    }

    private void TakeOutput()
    {
        foreach (H264Picture picture in _decoder.Output)
        {
            (MediaTime time, MediaTime? duration) = _times.TryDequeue(out var t, out _) ? t : (MediaTime.Zero, null);
            if (picture.Progress is { } progress)
            {
                // Decoding on frame workers: kept, in output order, until it is whole.
                picture.UseCount++;
                _decoding.Enqueue((picture, time, duration), progress);
                continue;
            }

            if (picture.Sei?.Hdr is { } hdr)
            {
                _hdr = hdr;
            }

            _ready.Enqueue(MakeFrame(picture, time, duration));
        }

        _decoder.Output.Clear();
        if (_decoding.Count > 0)
        {
            Copy(wait: false);
        }
    }

    /// <summary>Copies out the frames decoded on frame workers that are whole, in output order; all of them with <paramref name="wait"/>.</summary>
    private void Copy(bool wait)
    {
        while (_decoding.TryDequeue(wait, out (H264Picture Picture, MediaTime Time, MediaTime? Duration) entry))
        {
            H264Picture picture = entry.Picture;
            picture.UseCount--;
            Exception? error = picture.Error;
            picture.Error = null;
            if (picture.Damaged && _errors == DecodeErrorMode.Skip)
            {
                // A worker found it broken: Skip mode drops it, as the decoder drops a frame it knows is broken when it stores it.
                if (error is null or CorruptDataException)
                {
                    continue;
                }
            }
            else
            {
                if (picture.Sei?.Hdr is { } hdr)
                {
                    _hdr = hdr;
                }

                _ready.Enqueue(MakeFrame(picture, entry.Time, entry.Duration));
            }

            if (error is not null && (_errors == DecodeErrorMode.Throw || error is not CorruptDataException))
            {
                // Raised as the frame comes out; the frame itself comes from the next TryReceive, as without frame threads.
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            }
        }
    }

    private YuvVideoFrame MakeFrame(H264Picture picture, MediaTime time, MediaTime? duration)
    {
        H264Sps sps = picture.Sps!;
        ColorCodePoints color = ColorOf(sps, _track.Color);
        ChromaSiting siting = _track.ChromaSiting ?? (sps.Vui is { } vui ? SitingOf(vui.ChromaSampleLocation) : null) ?? ChromaSiting.Left;
        YuvColor yuvColor = color.TryGetYuvColor(siting, out YuvColor c) ? c
            : new YuvColor(sps.CroppedHeight <= 576 ? YuvMatrix.Bt601 : YuvMatrix.Bt709, color.FullRange ? YuvRange.Full : YuvRange.Limited, siting);
        ChromaFormat chroma = sps.ChromaFormatIdc switch
        {
            0 => ChromaFormat.Yuv400,
            1 => ChromaFormat.Yuv420,
            _ => ChromaFormat.Yuv422,
        };

        int width = sps.CroppedWidth, height = sps.CroppedHeight;
        YuvRaster raster;
        if (sps.BitDepthLuma == 8 && sps.BitDepthChroma == 8)
        {
            YuvRaster<byte> r8 = YuvRaster.Create(width, height, chroma, yuvColor, false, _egami);
            Copy(picture, sps, r8);
            raster = r8;
        }
        else
        {
            YuvRaster<ushort> r16 = YuvRaster.Create(width, height, chroma, Math.Max(sps.BitDepthLuma, sps.BitDepthChroma), yuvColor, false, _egami);
            Copy(picture, sps, r16);
            raster = r16;
        }

        raster.Metadata.CodePoints = color;
        raster.Metadata.Hdr = _hdr;
        (FieldOrder order, int repeat) = FieldsOf(picture, ref _prevInterlaced);
        return new YuvVideoFrame(raster, time, duration, color) { Hdr = _hdr, Hdr10Plus = picture.Sei?.Hdr10Plus, FieldOrder = order, RepeatFields = repeat };
    }

    /// <summary>
    /// The frame's field order and repeated fields: from pic_struct (Table D-1) when a picture timing SEI gives it, else from how
    /// the frame was coded, two field pictures or an MBAFF frame being interlaced. The field with the smaller order count comes
    /// first; with equal counts pic_struct decides, and an interlaced frame without it is top field first, as FFmpeg reports it.
    /// </summary>
    internal static (FieldOrder Order, int Repeat) FieldsOf(H264Picture picture, ref bool prevInterlaced)
    {
        int ps = picture.Sei?.PicStruct ?? -1;
        bool coded = picture.CodedAs != H264Coding.Frame;
        bool interlaced = ps switch
        {
            < 0 => coded,
            1 or 2 => true,
            >= 3 and <= 6 => coded || prevInterlaced,
            _ => false,
        };
        prevInterlaced = interlaced;
        int repeat = ps switch { 5 or 6 => 1, 7 => 2, 8 => 4, _ => 0 };
        if (!interlaced)
        {
            return (FieldOrder.Progressive, repeat);
        }

        bool topFirst = picture.DecodedFields != 3 ? picture.DecodedFields == 1
            : picture.TopPoc != picture.BottomPoc ? picture.TopPoc < picture.BottomPoc
            : ps < 0 || ps is 3 or 5;
        return (topFirst ? FieldOrder.TopFieldFirst : FieldOrder.BottomFieldFirst, repeat);
    }

    private static void Copy(H264Picture picture, H264Sps sps, YuvRaster<byte> target) => Copy<byte>(picture, sps, target.Y, target.U, target.V);

    private static void Copy(H264Picture picture, H264Sps sps, YuvRaster<ushort> target) => Copy<ushort>(picture, sps, target.Y, target.U, target.V);

    private static void Copy<T>(H264Picture picture, H264Sps sps, YuvPlane<T> y, YuvPlane<T>? u, YuvPlane<T>? v)
        where T : unmanaged
    {
        int left = sps.CropLeft * sps.CropUnitX, top = sps.CropTop * sps.CropUnitY;
        CopyPlane(picture.Y<T>(), picture.Origin + (top * picture.Stride) + left, picture.Stride, y);
        if (u is not null)
        {
            int at = picture.ChromaOrigin + (top / sps.SubHeightC * picture.ChromaStride) + (left / sps.SubWidthC);
            CopyPlane(picture.Cb<T>(), at, picture.ChromaStride, u);
            CopyPlane(picture.Cr<T>(), at, picture.ChromaStride, v!);
        }
    }

    private static void CopyPlane<T>(T[] source, int at, int stride, YuvPlane<T> target)
        where T : unmanaged
    {
        for (int y = 0; y < target.Height; y++)
        {
            source.AsSpan(at + (y * stride), target.Width).CopyTo(target.Row(y));
        }
    }

    private void Report(DiagnosticLevel level, string id, string message, int packet)
    {
        if (_egami.Diagnostics is null)
        {
            return;
        }

        _diagnostics ??= _egami.StartDiagnostics();
        _diagnostics.Report(level, id, message, frame: packet);
    }
}
