namespace Egami.Video.Audio.Codecs.QuickTime;

/// <summary>
/// MACE 3:1 and 6:1 as the Mac OS Sound Manager expands them, moved from the maintainer's ClassicMac project (MIT), which
/// took the algorithm and tables from a disassembly of the Sound Manager. A MACE 3:1 packet is 2 bytes a channel and a MACE
/// 6:1 packet 1 byte, each giving 6 samples; stereo alternates packets, left first. MACE is an 8-bit format, so the samples
/// come out as unsigned bytes. Each channel's state runs from packet to packet, so the stream is decoded in order.
/// </summary>
internal sealed class MaceDecoder : QuickTimeAudioDecoder
{
    private readonly bool _six;
    private State _left;
    private State _right;

    public MaceDecoder(AudioTrackInfo track, QuickTimeSoundDescription description, AudioDecoderOptions options, MediaContext context)
        : base(track, description, SampleFormat.U8, options, context) => _six = description.Compression == QuickTimeCompression.Mace6;

    public override void Reset()
    {
        _left = default;
        _right = default;
        base.Reset();
    }

    protected override void Decode(ReadOnlySpan<byte> blocks, AudioFrame frame)
    {
        Span<byte> samples = frame.GetSpan<byte>();
        DecodeChannel(blocks, samples, 0, ref _left);
        if (Channels == 2)
        {
            DecodeChannel(blocks, samples, 1, ref _right);
        }
    }

    private void DecodeChannel(ReadOnlySpan<byte> blocks, Span<byte> samples, int channel, ref State state)
    {
        int bytes = _six ? 1 : 2;
        int at = channel;
        for (int packet = channel * bytes; packet < blocks.Length; packet += BlockBytes)
        {
            if (_six)
            {
                // The codes of a MACE 6:1 byte run from its top bits down.
                int b = blocks[packet];
                Six(b >> 5, MaceTables.Adjust3, MaceTables.Values3, 8, samples, ref at, ref state);
                Six((b >> 3) & 3, MaceTables.Adjust2, MaceTables.Values2, 4, samples, ref at, ref state);
                Six(b & 7, MaceTables.Adjust3, MaceTables.Values3, 8, samples, ref at, ref state);
            }
            else
            {
                // Those of a MACE 3:1 byte from its bottom bits up.
                for (int k = 0; k < bytes; k++)
                {
                    int b = blocks[packet + k];
                    Three(b & 7, MaceTables.Adjust3, MaceTables.Values3, 8, samples, ref at, ref state);
                    Three((b >> 3) & 3, MaceTables.Adjust2, MaceTables.Values2, 4, samples, ref at, ref state);
                    Three(b >> 5, MaceTables.Adjust3, MaceTables.Values3, 8, samples, ref at, ref state);
                }
            }
        }
    }

    // The level picks the table row from its value before the update.
    private static int Row(ref State state, ReadOnlySpan<short> adjust, int code)
    {
        int old = state.Level;
        state.Level = Math.Max(0, old + adjust[code] - (old >> 5));
        return (old >> 4) & 0x7F;
    }

    private static int Clamp(int value) => Math.Clamp(value, -32767, 32767);

    private static byte ToByte(int value) => (byte)(((value >> 8) & 0xFF) ^ 0x80);

    private void Three(int code, ReadOnlySpan<short> adjust, ReadOnlySpan<short> values, int columns, Span<byte> samples, ref int at, ref State state)
    {
        int value = Clamp(values[(Row(ref state, adjust, code) * columns) + code] + state.Predictor);
        state.Predictor = value - (value >> 3);
        samples[at] = ToByte(value);
        at += Channels;
    }

    // Each MACE 6:1 code gives a value through an adaptive predictor, and two samples interpolated between it and the two
    // values before.
    private void Six(int code, ReadOnlySpan<short> adjust, ReadOnlySpan<short> values, int columns, Span<byte> samples, ref int at, ref State state)
    {
        int difference = values[(Row(ref state, adjust, code) * columns) + code];
        int value = Clamp(difference + state.Predictor);
        state.Factor = (difference & 0x8000) == (state.Last & 0x8000) ? Math.Min(state.Factor + 506, 32767) : Math.Max(state.Factor - 314, -32767);
        state.Last = value;
        state.Predictor = (value * state.Factor) >> 15;
        samples[at] = ToByte(Clamp(((3 * state.Older) >> 3) + (state.Newer >> 1) + (value >> 3)));
        at += Channels;
        samples[at] = ToByte(Clamp((state.Newer >> 1) + (state.Older >> 3) + ((3 * value) >> 3)));
        at += Channels;
        state.Older = state.Newer;
        state.Newer = value;
    }

    private struct State
    {
        public int Level;
        public int Predictor;
        public int Factor;
        public int Last;
        public int Older;
        public int Newer;
    }
}
