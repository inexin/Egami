using System.Buffers.Binary;

namespace Egami.Video.Containers.Ivf;

/// <summary>
/// Writes IVF from one VP8, VP9 or AV1 track: the 32-byte file header, then each packet behind its 12-byte frame header, with
/// the timestamp in the track's time base. The frame count is patched at the end when the stream can seek.
/// </summary>
internal sealed class IvfMuxer : SpooledMuxer
{
    private readonly Stream _stream;
    private Stream _out;
    private readonly bool _leaveOpen;
    private readonly int _inputNumber;
    private readonly Rational _timeBase;
    private readonly long _start;
    private uint _frames;
    private bool _finished;

    public IvfMuxer(Stream stream, IReadOnlyList<TrackInfo> tracks, bool leaveOpen)
    {
        if (tracks is not [VideoTrackInfo track] || IvfCodecs.FourCC(track.CodecId) is not { } fourCC)
        {
            throw new NotSupportedException("IVF holds one VP8, VP9 or AV1 video track.");
        }

        if (track.Width is < 0 or > ushort.MaxValue || track.Height is < 0 or > ushort.MaxValue)
        {
            throw new NotSupportedException($"IVF holds sizes up to {ushort.MaxValue} pixels; the track is {track.Width}×{track.Height}.");
        }

        if (track.TimeBase.Numerator is <= 0 or > uint.MaxValue || track.TimeBase.Denominator > uint.MaxValue)
        {
            throw new NotSupportedException($"IVF cannot store the time base {track.TimeBase}.");
        }

        _stream = stream;
        _out = stream;
        _leaveOpen = leaveOpen;
        _inputNumber = track.Number;
        _timeBase = track.TimeBase;
        _start = stream.CanSeek ? stream.Position : 0;
        Tracks = [track with { Number = 1 }];

        Span<byte> header = stackalloc byte[IvfDemuxer.FileHeaderSize];
        "DKIF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], IvfDemuxer.FileHeaderSize);
        System.Text.Encoding.ASCII.GetBytes(fourCC, header[8..12]);
        BinaryPrimitives.WriteUInt16LittleEndian(header[12..], (ushort)track.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(header[14..], (ushort)track.Height);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], (uint)track.TimeBase.Denominator);
        BinaryPrimitives.WriteUInt32LittleEndian(header[20..], (uint)track.TimeBase.Numerator);
        _out.Write(header);
    }

    public override IReadOnlyList<TrackInfo> Tracks { get; }

    protected override async ValueTask SpoolAsync(MuxSpools spools, CancellationToken cancellationToken) =>
        _out = await spools.AddAsync(_out, cancellationToken).ConfigureAwait(false);

    protected override void Write(EncodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (_finished)
        {
            throw new InvalidOperationException("The muxer was finished.");
        }

        if (packet.TrackNumber != _inputNumber)
        {
            throw new ArgumentException($"Track {packet.TrackNumber} was not given to the muxer.", nameof(packet));
        }

        Span<byte> header = stackalloc byte[IvfDemuxer.FrameHeaderSize];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)packet.Data.Length);
        BinaryPrimitives.WriteInt64LittleEndian(header[4..], packet.Timestamp.Rescale(_timeBase).Ticks);
        _out.Write(header);
        _out.Write(packet.Data.Span);
        _frames++;
    }

    protected override void Complete()
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        if (_out.CanSeek)
        {
            long end = _out.Position;
            Span<byte> count = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(count, _frames);
            _out.Position = _start + 24;
            _out.Write(count);
            _out.Position = end;
        }

        _out.Flush();
    }

    protected override void Close()
    {
        if (!_leaveOpen)
        {
            _stream.Dispose();
        }
    }
}
