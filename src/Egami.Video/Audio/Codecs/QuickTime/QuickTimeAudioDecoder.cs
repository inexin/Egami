using System.Diagnostics.CodeAnalysis;

namespace Egami.Video.Audio.Codecs.QuickTime;

/// <summary>
/// The send and receive loop of the fixed-ratio QuickTime decoders: a packet holds whole blocks of
/// <see cref="QuickTimeSoundDescription.BytesPerPacket"/> bytes a channel, in channel order, and becomes one frame.
/// </summary>
internal abstract class QuickTimeAudioDecoder : IAudioDecoder
{
    private readonly MediaContext _context;
    private readonly bool _keepPadding;
    private readonly SampleFormat _format;
    private readonly ChannelLayout _layout;
    private readonly int _sampleRate;
    private readonly int _samplesPerBlock;
    private readonly Queue<AudioFrame> _ready = new();
    private DiagnosticReporter? _diagnostics;
    private MediaTime? _next;
    private int _packet = -1;

    protected QuickTimeAudioDecoder(AudioTrackInfo track, QuickTimeSoundDescription description, SampleFormat format, AudioDecoderOptions options, MediaContext context)
    {
        if (track.Channels is not (1 or 2) || track.SampleRate < 1)
        {
            throw new UnsupportedFormatException($"{description.Compression} track {track.Number} has {track.Channels} channels at {track.SampleRate} Hz; it must be mono or stereo with a sample rate.");
        }

        _context = context;
        _keepPadding = options.KeepPadding;
        _format = format;
        _layout = track.EffectiveLayout;
        _sampleRate = track.SampleRate;
        _samplesPerBlock = description.SamplesPerPacket;
        Channels = track.Channels;
        BlockBytes = description.BytesPerPacket * track.Channels;
    }

    /// <summary>Gets the number of channels, 1 or 2.</summary>
    protected int Channels { get; }

    /// <summary>Gets the bytes of a block of every channel.</summary>
    protected int BlockBytes { get; }

    public void Send(EncodedPacket packet)
    {
        ArgumentNullException.ThrowIfNull(packet);
        _packet++;
        ReadOnlySpan<byte> data = packet.Data.Span;
        int blocks = data.Length / BlockBytes;
        if (data.Length % BlockBytes != 0)
        {
            Report("Audio.PartialSample", $"Packet {_packet} ends {data.Length % BlockBytes} bytes into a block; those bytes were dropped.");
        }

        long count = (long)blocks * _samplesPerBlock;
        if (count == 0)
        {
            return;
        }

        if (count * Channels * _format.BytesPerSample() > int.MaxValue)
        {
            throw new CorruptDataException("QuickTime audio", -1, $"Packet {_packet} holds {data.Length} bytes, more than one frame can take.");
        }

        AudioFrame frame = new(_format, _layout, _sampleRate, (int)count, Snap(packet.Timestamp), _context);
        Decode(data[..(blocks * BlockBytes)], frame);
        _next = frame.Timestamp + frame.Duration;
        if (!_keepPadding && packet.Duration is { } duration && Shown(duration, (int)count) is var shown && shown < count)
        {
            frame.Resize(shown);
        }

        if (frame.SampleCount > 0)
        {
            _ready.Enqueue(frame);
        }
        else
        {
            frame.Dispose();
        }
    }

    public void SendLoss(MediaTime duration)
    {
        long count = duration.Rescale(new Rational(1, _sampleRate)).Ticks;
        if (count > 0 && _next is { } next)
        {
            AudioFrame frame = new(_format, _layout, _sampleRate, (int)Math.Min(count, _sampleRate * 60L), next, _context);
            _next = next + frame.Duration;
            _ready.Enqueue(frame);
        }
    }

    public void Flush()
    {
    }

    public bool TryReceive([NotNullWhen(true)] out AudioFrame? frame) => _ready.TryDequeue(out frame);

    public virtual void Reset()
    {
        _next = null;
        while (_ready.TryDequeue(out AudioFrame? frame))
        {
            frame.Dispose();
        }
    }

    public void Dispose()
    {
        Reset();
        _diagnostics?.Dispose();
    }

    /// <summary>Decodes whole blocks into the frame's interleaved samples.</summary>
    protected abstract void Decode(ReadOnlySpan<byte> blocks, AudioFrame frame);

    // The samples of a packet the container shows: it says so where the stream ends inside the packet (an edit list's end,
    // a last sample shorter than a block). A container whose ticks are longer than a sample (Matroska's milliseconds) rounds,
    // so a shortfall of less than a tick is not one.
    private int Shown(MediaTime duration, int count)
    {
        Rational sample = new(1, _sampleRate);
        long said = duration.Rescale(sample).Ticks;
        long tick = new MediaTime(1, duration.TimeBase).Rescale(sample).Ticks;
        return said >= 0 && said + (tick > 1 ? tick : 0) < count ? (int)said : count;
    }

    // The packet's time, or the end of the frame before when it is within a millisecond of it.
    private MediaTime Snap(MediaTime time) =>
        _next is { } next && Math.Abs(time.Seconds - next.Seconds) < 0.001 ? next : time;

    private void Report(string id, string message)
    {
        if (_context.Egami.Diagnostics is null)
        {
            return;
        }

        _diagnostics ??= _context.Egami.StartDiagnostics();
        _diagnostics.Report(DiagnosticLevel.Warning, id, message, frame: _packet);
    }
}
