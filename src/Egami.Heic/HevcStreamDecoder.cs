using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

using Egami.Colors;
using Egami.Heic.Hevc;
using Egami.Nal;
using Egami.Pixels;

namespace Egami.Heic;

/// <summary>
/// Decodes an HEVC (H.265) video stream an access unit at a time, as MP4, Matroska and raw .h265 files carry it: intra and inter
/// pictures of the Main, Main 10, Main Still Picture, Main 12 and range extensions profiles to 12 bits, 4:0:0 to 4:4:4, with
/// tiles, wavefronts and every inter tool. The pictures equal the HEVC reference decoder's (HM) sample for sample. Containers are
/// not read here: Egami.Video reads them and uses this decoder, and any other source of HEVC access units can too.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Send(ReadOnlySpan{byte})"/> takes the NAL units of one access unit or more: an Annex B byte stream (start codes), or after
/// <see cref="SetConfiguration"/> with an MP4 or Matroska hvcC record, NAL units each after a size field. Pictures come out in output
/// order once the stream's reordering allows, through <see cref="TryReceiveFrame"/>; <see cref="Flush"/> lets the rest out at
/// the end of the stream.
/// </para>
/// <para>
/// Decoding starts at an IRAP picture (IDR, CRA or BLA): pictures before the first one are left out, and so are the leading
/// pictures of a CRA or BLA picture that starts the stream that need pictures before it (RASL), as the specification says. Only
/// the base layer of a layered stream (Dolby Vision's enhancement layer, MV-HEVC) decodes. The decoder checks each picture's size against the context's <see cref="EgamiContext.Limits"/>. An instance is not
/// thread-safe.
/// </para>
/// <para>
/// With <see cref="HevcDecoderOptions.FrameThreads"/>, where <see cref="EgamiContext.MaxParallelism"/> is above 1, the decoder has
/// frame threads: it decodes up to 16 pictures at once
/// (fewer for large pictures) on threads of its own, each as soon as the rows its motion vectors reach in its references are
/// done. A picture then comes out of <see cref="TryReceiveFrame"/> once it is whole, a few calls to <see cref="Send(ReadOnlySpan{byte})"/> later, or
/// at <see cref="Flush"/>; the pictures are the same as on one thread. Damaged slice data that <see cref="HevcDecoderOptions.ConcealErrors"/>
/// does not conceal is then raised by <see cref="TryReceiveFrame"/> when its picture comes out, and so is a picture hash that does
/// not match. Without frame threads (the default), with <see cref="HevcDecoderOptions.LowDelay"/>, or on one thread, each picture
/// decodes in <see cref="Send(ReadOnlySpan{byte})"/>, its tiles and wavefront rows on up to <see cref="EgamiContext.MaxParallelism"/> threads, comes
/// out as soon as the stream's order allows, and <see cref="Send(ReadOnlySpan{byte})"/> throws for its damage.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Heic.cs" region="stream"/>
/// </example>
public sealed class HevcStreamDecoder : IDisposable
{
    private readonly HevcSequenceDecoder _decoder;
    private readonly HevcDecoderOptions _options;
    private readonly List<(HevcDpbPicture Picture, int Poc)> _output = [];
    private readonly Queue<(HevcDpbPicture Picture, int Poc)> _frames = new();
    private int _lengthSize;
    private int? _mismatch;
    private byte[] _input = [];
    private bool _disposed;

    /// <summary>Starts a stream.</summary>
    /// <param name="options">How to decode; <see cref="HevcDecoderOptions.Default"/> when null.</param>
    /// <param name="context">The threads and limits to use; <see cref="EgamiContext.Default"/> when null.</param>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Heic.cs" region="stream"/>
    /// </example>
    public HevcStreamDecoder(HevcDecoderOptions? options = null, EgamiContext? context = null)
    {
        _options = options ?? HevcDecoderOptions.Default;
        EgamiContext c = context ?? EgamiContext.Default;
        _decoder = new HevcSequenceDecoder(c.Limits, Math.Max(1, c.MaxParallelism))
        {
            ConcealErrors = _options.ConcealErrors,
            FrameThreads = _options.FrameThreads ? HevcSequenceDecoder.DefaultFrameThreads(c.MaxParallelism, _options.LowDelay || _options.MaxFramesInFlight == 1) : 0,
            MaxFramesInFlight = _options.MaxFramesInFlight ?? 0,
        };
    }

    /// <summary>Gets the most pictures that were in flight at once, for tests.</summary>
    internal int PeakInFlight => _decoder.PeakInFlight;

    /// <summary>Copies the window of a plane of bytes, its first row at <paramref name="at"/>, into component <paramref name="c"/>.</summary>
    private static void Copy8(byte[] plane, int at, int stride, int width, int height, YuvRaster destination, int c)
    {
        if (destination is YuvRaster<byte> bytes)
        {
            YuvPlane<byte> target = c == 0 ? bytes.Y : c == 1 ? bytes.U! : bytes.V!;
            for (int y = 0; y < height; y++)
            {
                plane.AsSpan(at + (y * stride), width).CopyTo(target.Row(y));
            }
        }
        else if (destination is YuvRaster<ushort> words)
        {
            YuvPlane<ushort> target = c == 0 ? words.Y : c == 1 ? words.U! : words.V!;
            for (int y = 0; y < height; y++)
            {
                Widen(plane.AsSpan(at + (y * stride), width), target.Row(y));
            }
        }
        else
        {
            throw new ArgumentException("The destination must have byte or ushort samples.", nameof(destination));
        }
    }

    /// <summary>Copies bytes into 16-bit samples.</summary>
    private static void Widen(ReadOnlySpan<byte> source, Span<ushort> destination)
    {
        for (int x = 0; x < source.Length; x++)
        {
            destination[x] = source[x];
        }
    }

    /// <summary>Copies 8-bit samples from 16-bit storage into bytes.</summary>
    private static void Narrow(ReadOnlySpan<ushort> source, Span<byte> destination)
    {
        int x = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            ref ushort s = ref MemoryMarshal.GetReference(source);
            ref byte d = ref MemoryMarshal.GetReference(destination);
            for (; x <= source.Length - 32; x += 32)
            {
                Vector256.Narrow(Vector256.LoadUnsafe(ref s, (nuint)x), Vector256.LoadUnsafe(ref s, (nuint)x + 16)).StoreUnsafe(ref d, (nuint)x);
            }
        }
        else if (Vector128.IsHardwareAccelerated)
        {
            ref ushort s = ref MemoryMarshal.GetReference(source);
            ref byte d = ref MemoryMarshal.GetReference(destination);
            for (; x <= source.Length - 16; x += 16)
            {
                Vector128.Narrow(Vector128.LoadUnsafe(ref s, (nuint)x), Vector128.LoadUnsafe(ref s, (nuint)x + 8)).StoreUnsafe(ref d, (nuint)x);
            }
        }

        for (; x < source.Length; x++)
        {
            destination[x] = (byte)source[x];
        }
    }

    /// <summary>Gets the information of the next frame <see cref="TryReceiveFrame"/> gives, to size its raster, or null when there is none.</summary>
    /// <remarks>With frame threads it is null while the next picture still decodes.</remarks>
    public HevcFrameInfo? NextFrame => _frames.TryPeek(out (HevcDpbPicture Picture, int Poc) next) && Whole(next.Picture) ? Info(next.Picture) : null;

    /// <summary>
    /// Takes an MP4 or Matroska codec configuration record (hvcC, ISO/IEC 14496-15 8.3.3): its parameter sets, and the size of
    /// the NAL unit size fields that <see cref="Send(ReadOnlySpan{byte})"/> then expects.
    /// </summary>
    /// <param name="hvcC">The record's bytes, from configurationVersion on.</param>
    /// <exception cref="CorruptDataException">The record is broken.</exception>
    public void SetConfiguration(ReadOnlySpan<byte> hvcC)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (hvcC.Length < 23 || hvcC[0] != 1)
        {
            throw HevcErrors.Corrupt("The hvcC record is cut off or not version 1.");
        }

        int lengthSize = (hvcC[21] & 3) + 1;
        if (lengthSize == 3)
        {
            throw HevcErrors.Corrupt("The hvcC record's lengthSizeMinusOne is 2; NAL unit sizes take 1, 2 or 4 bytes.");
        }

        int at = 23;
        for (int array = 0; array < hvcC[22]; array++)
        {
            if (at + 3 > hvcC.Length)
            {
                throw HevcErrors.Corrupt("The hvcC record's NAL unit arrays are cut off.");
            }

            int count = BinaryPrimitives.ReadUInt16BigEndian(hvcC[(at + 1)..]);
            at += 3;
            for (int i = 0; i < count; i++)
            {
                if (at + 2 > hvcC.Length || at + 2 + BinaryPrimitives.ReadUInt16BigEndian(hvcC[at..]) > hvcC.Length)
                {
                    throw HevcErrors.Corrupt("An hvcC NAL unit is cut off.");
                }

                int length = BinaryPrimitives.ReadUInt16BigEndian(hvcC[at..]);
                Take(HevcNal.Parse(hvcC.Slice(at + 2, length)));
                at += 2 + length;
            }
        }

        _lengthSize = lengthSize;
    }

    /// <summary>
    /// Decodes NAL units: an Annex B byte stream, or after <see cref="SetConfiguration"/> NAL units after size fields. Pictures that
    /// are ready in output order wait for <see cref="TryReceiveFrame"/>.
    /// </summary>
    /// <param name="data">Whole NAL units, of one access unit or more.</param>
    /// <exception cref="CorruptDataException">The data is broken.</exception>
    /// <exception cref="UnsupportedFormatException">The stream uses a profile the decoder does not have (16-bit, High Throughput bypass alignment, separate colour planes, screen content coding tools).</exception>
    /// <exception cref="LimitExceededException">A picture's size breaks the context's safety limits.</exception>
    public void Send(ReadOnlySpan<byte> data) => Send(data, 0);

    /// <summary>
    /// Decodes NAL units as <see cref="Send(ReadOnlySpan{byte})"/> does, and tags them: each picture whose first slice segment is
    /// in <paramref name="data"/> comes out with <paramref name="tag"/> in its <see cref="HevcFrameInfo.Tag"/>. Frames come out in
    /// output order, some calls later, and some pictures never do (pic_output_flag 0, or dropped where a new coded video sequence
    /// starts), so the tag is how a caller tells which of its access units a frame is, to give it the unit's timestamp.
    /// </summary>
    /// <param name="data">Whole NAL units, of one access unit or more.</param>
    /// <param name="tag">Any number of the caller's, such as the access unit's index.</param>
    /// <exception cref="CorruptDataException">The data is broken.</exception>
    /// <exception cref="UnsupportedFormatException">The stream uses a profile the decoder does not have.</exception>
    /// <exception cref="LimitExceededException">A picture's size breaks the context's safety limits.</exception>
    public void Send(ReadOnlySpan<byte> data, long tag)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _decoder.Tag = tag;
        // Into a buffer used again for every call: parsing copies each NAL unit out of it.
        if (_input.Length < data.Length)
        {
            _input = new byte[Math.Max(data.Length, _input.Length * 2)];
        }

        data.CopyTo(_input);
        ReadOnlyMemory<byte> copy = _input.AsMemory(0, data.Length);
        try
        {
            List<ReadOnlyMemory<byte>> units = _lengthSize == 0 ? NalFraming.SplitAnnexB(copy) : NalFraming.SplitLengthPrefixed(copy, _lengthSize);
            foreach (ReadOnlyMemory<byte> unit in units)
            {
                Take(HevcNal.Parse(unit.Span));
            }

            ThrowMismatch();
        }
        catch (CorruptDataException)
        {
            // With frame threads, the pictures already out are whole when the error is seen, as on one thread, so a caller that
            // takes them and starts again gets the same frames.
            _decoder.WaitForJobs();
            throw;
        }
    }

    /// <summary>Ends the stream: the last picture completes and every picture still waiting comes out, with frame threads once they are decoded.</summary>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _decoder.Flush(_output);
        Collect();
        ThrowMismatch();
    }

    /// <summary>Copies the next picture in output order into <paramref name="destination"/>, cropped to its conformance window.</summary>
    /// <param name="destination">
    /// A raster of the frame's size (<see cref="NextFrame"/>) and chroma format: 8-bit for an 8-bit stream, else 16-bit of the
    /// stream's bit depth, or for a 9-bit or 11-bit stream (bit depths a <see cref="YuvRaster{T}"/> does not have) of 10 or 12
    /// bits, with the samples shifted up one bit. Where luma and chroma are coded at different depths, the one of fewer bits is
    /// shifted up to the frame's. Its color is left as it is.
    /// </param>
    /// <param name="info">What the frame was.</param>
    /// <returns>True when a frame was copied; false when none is ready.</returns>
    /// <exception cref="ArgumentException"><paramref name="destination"/> does not match the frame.</exception>
    /// <exception cref="CorruptDataException">
    /// With frame threads, the picture's slice data is damaged and errors are not concealed, or it does not match its decoded
    /// picture hash: the picture is dropped, and the next call goes on with the one after it.
    /// </exception>
    public bool TryReceiveFrame(YuvRaster destination, out HevcFrameInfo info)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_frames.TryPeek(out (HevcDpbPicture Picture, int Poc) next) || !Whole(next.Picture))
        {
            info = default;
            return false;
        }

        if (next.Picture.Picture.Progress is not null)
        {
            // Decoded on a frame worker: its damage and its hash are known now.
            Exception? error = next.Picture.Error is { } e && (!_options.ConcealErrors || e is not CorruptDataException) ? e
                : _options.CheckPictureHashes && next.Picture.Hash is { } hash && !HevcDecoder.Matches(next.Picture.Picture, hash)
                    ? HevcErrors.Corrupt($"The picture with order count {next.Poc} does not match its decoded picture hash.")
                    : null;
            if (error is not null)
            {
                _frames.Dequeue();
                HevcSequenceDecoder.Release(next.Picture);
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            }
        }

        info = Info(next.Picture);
        int shift = destination.BitDepth - info.BitDepth;
        if (destination.Width != info.Width || destination.Height != info.Height || destination.ChromaFormat != info.Chroma
            || (shift != 0 && !(shift == 1 && info.BitDepth is 9 or 11 && destination is YuvRaster<ushort>)))
        {
            throw new ArgumentException($"The destination must be {info.BitDepth}-bit {info.Chroma} at {info.Width}×{info.Height}; it is "
                + $"{destination.BitDepth}-bit {destination.ChromaFormat} at {destination.Width}×{destination.Height}.", nameof(destination));
        }

        _frames.Dequeue();
        HevcPicture picture = next.Picture.Picture;
        try
        {
            HevcSps sps = picture.Sps;
            for (int c = 0; c < picture.Components; c++)
            {
                int sx = c == 0 ? 1 : sps.SubWidthC, sy = c == 0 ? 1 : sps.SubHeightC;
                int left = sps.Conformance.Left / sx, top = sps.Conformance.Top / sy, width = info.Width / sx, height = info.Height / sy;
                int stride = picture.Widths[c];
                if (picture.Narrow)
                {
                    Copy8(picture.Bytes[c], (top * stride) + left, stride, width, height, destination, c);
                    continue;
                }

                ushort[] plane = picture.Planes[c];
                // A component coded at fewer bits than the frame is shifted up to it.
                int up = destination.BitDepth - (c == 0 ? sps.BitDepthLuma : sps.BitDepthChroma);
                if (destination is YuvRaster<byte> bytes)
                {
                    YuvPlane<byte> target = c == 0 ? bytes.Y : c == 1 ? bytes.U! : bytes.V!;
                    for (int y = 0; y < height; y++)
                    {
                        Narrow(plane.AsSpan(((top + y) * stride) + left, width), target.Row(y));
                    }
                }
                else if (destination is YuvRaster<ushort> words)
                {
                    YuvPlane<ushort> target = c == 0 ? words.Y : c == 1 ? words.U! : words.V!;
                    for (int y = 0; y < height; y++)
                    {
                        ReadOnlySpan<ushort> source = plane.AsSpan(((top + y) * stride) + left, width);
                        if (up == 0)
                        {
                            source.CopyTo(target.Row(y));
                        }
                        else
                        {
                            Span<ushort> row = target.Row(y);
                            for (int x = 0; x < source.Length; x++)
                            {
                                row[x] = (ushort)(source[x] << up);
                            }
                        }
                    }
                }
                else
                {
                    throw new ArgumentException("The destination must have byte or ushort samples.", nameof(destination));
                }
            }
        }
        finally
        {
            HevcSequenceDecoder.Release(next.Picture);
        }

        return true;
    }

    /// <summary>Drops the pictures, decoded and waiting, and the parameter sets' pictures; the next data must start at an IRAP picture.</summary>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _decoder.WaitForJobs();
        _frames.Clear();
        _output.Clear();
        _mismatch = null;
        _decoder.Reset();
    }

    /// <summary>Drops the pictures.</summary>
    public void Dispose()
    {
        if (!_disposed)
        {
            _frames.Clear();
            _decoder.Reset();
            _decoder.Close();
            _disposed = true;
        }
    }

    private void Take(HevcNal nal)
    {
        _decoder.Send(nal, _output);
        Collect();
    }

    /// <summary>Gets whether a picture is decoded: on the caller's thread, or by a frame worker that has finished it.</summary>
    private static bool Whole(HevcDpbPicture picture) => picture.Picture.Progress is not { IsComplete: false };

    private void Collect()
    {
        foreach ((HevcDpbPicture picture, int poc) in _output)
        {
            // With frame threads the picture may still be decoding; TryReceiveFrame checks it once it is whole.
            if (_options.CheckPictureHashes && picture.Picture.Progress is null && picture.Hash is { } hash && !HevcDecoder.Matches(picture.Picture, hash))
            {
                // Dropped; the error waits until the call has taken all of its units.
                _mismatch ??= poc;
                HevcSequenceDecoder.Release(picture);
                continue;
            }

            _frames.Enqueue((picture, poc));
        }

        _output.Clear();
    }

    /// <summary>Throws for a picture that <see cref="Collect"/> dropped because it does not match its hash.</summary>
    private void ThrowMismatch()
    {
        if (_mismatch is int poc)
        {
            _mismatch = null;
            throw HevcErrors.Corrupt($"The picture with order count {poc} does not match its decoded picture hash.");
        }
    }

    private static HevcFrameInfo Info(HevcDpbPicture p)
    {
        HevcSps sps = p.Picture.Sps;
        HevcVui? vui = sps.Vui;
        ColorCodePoints color = vui is not null && (vui.ColourPrimaries != 2 || vui.TransferCharacteristics != 2 || vui.MatrixCoefficients != 2)
            ? new ColorCodePoints((byte)vui.ColourPrimaries, (byte)vui.TransferCharacteristics, (byte)vui.MatrixCoefficients, vui.FullRange)
            : new ColorCodePoints(2, 2, (byte)(sps.OutputHeight <= 576 ? 6 : 1), vui?.FullRange ?? false);
        ChromaFormat chroma = sps.ChromaFormatIdc switch { 0 => ChromaFormat.Yuv400, 2 => ChromaFormat.Yuv422, 3 => ChromaFormat.Yuv444, _ => ChromaFormat.Yuv420 };
        return new HevcFrameInfo(p.Kind, p.Kind is HevcPictureKind.Idr or HevcPictureKind.Cra or HevcPictureKind.Bla, p.Poc, sps.OutputWidth, sps.OutputHeight, Math.Max(sps.BitDepthLuma, sps.BitDepthChroma), chroma, p.TemporalId, color) { Tag = p.Tag };
    }
}

/// <summary>How an <see cref="HevcStreamDecoder"/> decodes.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Heic.cs" region="stream"/>
/// </example>
public sealed record HevcDecoderOptions
{
    /// <summary>Gets the default options.</summary>
    public static HevcDecoderOptions Default { get; } = new();

    /// <summary>
    /// Gets a value indicating whether damaged slice data is concealed rather than thrown: the picture keeps what decoded before
    /// the damage, stays a reference and comes out; damaged parameter sets and slice headers still throw. Defaults to false.
    /// </summary>
    public bool ConcealErrors { get; init; }

    /// <summary>
    /// Gets a value indicating whether each picture is checked against its decoded picture hash SEI message, when it has one: a
    /// picture that does not match throws <see cref="CorruptDataException"/>. Defaults to false.
    /// </summary>
    public bool CheckPictureHashes { get; init; }

    /// <summary>
    /// Gets a value indicating whether the decoder uses frame threads where <see cref="EgamiContext.MaxParallelism"/> is above 1:
    /// several pictures decode at once on threads of their own, so a picture comes out of
    /// <see cref="HevcStreamDecoder.TryReceiveFrame"/> a few access units later, and damage that is not concealed, or a picture
    /// hash that does not match, throws there rather than from <see cref="HevcStreamDecoder.Send(ReadOnlySpan{byte})"/>. The pictures are the same
    /// either way. Defaults to false; Egami.Video's HEVC decoder turns it on.
    /// </summary>
    public bool FrameThreads { get; init; }

    /// <summary>
    /// Gets a value indicating whether each picture decodes as soon as its access unit is complete and comes out as soon as the
    /// stream's order allows, even with <see cref="FrameThreads"/>: frame threads are then off, and tiles and wavefront rows still
    /// decode in parallel. The pictures are the same either way. Defaults to false.
    /// </summary>
    public bool LowDelay { get; init; }

    /// <summary>
    /// Gets how many pictures may decode at once with <see cref="FrameThreads"/>, at most, which bounds the memory their buffers
    /// take; <see langword="null"/>, the default, lets the decoder choose (up to 16, fewer at large sizes, so the extra picture
    /// buffers stay near 200 MB). 1 turns frame threads off, as <see cref="LowDelay"/> does; a number above the decoder's own
    /// choice changes nothing. The pictures are the same either way.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int? MaxFramesInFlight
    {
        get;
        init => field = value is < 1 ? throw new ArgumentOutOfRangeException(nameof(value), value, "At least one picture must be in flight.") : value;
    }
}

/// <summary>What an HEVC picture's coded slice NAL units are (nal_unit_type, H.265 Table 7-1).</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Heic.cs" region="stream"/>
/// </example>
public enum HevcPictureKind
{
    /// <summary>An IDR picture: decodes on its own and starts a coded video sequence.</summary>
    Idr,

    /// <summary>A CRA picture: decodes on its own; its leading pictures may refer to pictures before it.</summary>
    Cra,

    /// <summary>A BLA picture: a CRA picture where a stream was spliced, whose skipped leading pictures are left out.</summary>
    Bla,

    /// <summary>A trailing picture (TRAIL, TSA or STSA): after the IRAP picture before it in both decoding and output order.</summary>
    Trailing,

    /// <summary>A leading picture that decodes from the IRAP picture before it on (RADL).</summary>
    DecodableLeading,

    /// <summary>A leading picture that may refer to pictures before the IRAP picture (RASL).</summary>
    SkippedLeading,
}

/// <summary>What an HEVC picture was, as <see cref="HevcStreamDecoder.TryReceiveFrame"/> gives it.</summary>
/// <param name="Kind">The type of its NAL units.</param>
/// <param name="IsIrap">Whether it is an IRAP picture (IDR, CRA or BLA), where decoding can start.</param>
/// <param name="Poc">PicOrderCntVal: its place in output order within its coded video sequence.</param>
/// <param name="Width">The width of its conformance window, the picture as shown.</param>
/// <param name="Height">The height of its conformance window.</param>
/// <param name="BitDepth">The bit depth of its samples (the larger of luma's and chroma's).</param>
/// <param name="Chroma">Its chroma format.</param>
/// <param name="TemporalId">Its temporal sub-layer (TemporalId).</param>
/// <param name="Color">Its colour from the sequence's VUI, or the HD or SD default when the VUI leaves it unspecified.</param>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Heic.cs" region="stream"/>
/// </example>
public readonly record struct HevcFrameInfo(HevcPictureKind Kind, bool IsIrap, int Poc, int Width, int Height, int BitDepth, ChromaFormat Chroma,
    int TemporalId, ColorCodePoints Color)
{
    /// <summary>
    /// Gets the tag given to the <see cref="HevcStreamDecoder.Send(ReadOnlySpan{byte}, long)"/> call whose data started the
    /// picture; 0 when the call gave none.
    /// </summary>
    public long Tag { get; init; }
}
