using System.Buffers.Binary;

namespace Egami.Video.Audio.Codecs.QuickTime;

/// <summary>
/// IMA 4:1 as QuickTime packs it (Technical Note TN1081): a block of 34 bytes holds 64 samples of one channel. Its first two
/// bytes are the state the block starts from, big-endian: the top 9 bits of the predictor, then the 7-bit step index. The 32
/// bytes after hold a 4-bit code a sample, the low half of each byte first, decoded by the IMA ADPCM algorithm. Stereo
/// alternates blocks, left first.
/// <para>
/// The header lets decoding begin at any block, but holds only the top of the predictor. A decoder that has decoded the block
/// before has all 16 bits: when its state agrees with the header (the same step index, the same top 9 bits) it goes on from
/// that state, else it starts from the header. Decoding begun at a later block, after a seek, so differs from decoding from the
/// start by less than 128 in a sample.
/// </para>
/// </summary>
internal sealed class Ima4Decoder(AudioTrackInfo track, QuickTimeSoundDescription description, AudioDecoderOptions options, MediaContext context)
    : QuickTimeAudioDecoder(track, description, SampleFormat.S16, options, context)
{
    private const int MaxIndex = 88;

    // The IMA ADPCM step sizes and the step index changes of the codes (the sign bit does not move the index).
    private static readonly short[] Steps =
    [
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130,
        143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282,
        1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630,
        9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
    ];

    private static ReadOnlySpan<sbyte> IndexChanges => [-1, -1, -1, -1, 2, 4, 6, 8];

    private State _left;
    private State _right;

    public override void Reset()
    {
        _left = default;
        _right = default;
        base.Reset();
    }

    protected override void Decode(ReadOnlySpan<byte> blocks, AudioFrame frame)
    {
        Span<short> samples = frame.GetSpan<short>();
        int channels = Channels;
        for (int at = 0, block = 0; at < blocks.Length; at += 34, block++)
        {
            // Block n belongs to channel n mod channels and starts 64 samples after that channel's block before.
            int target = (block / channels * 64 * channels) + (block % channels);
            DecodeBlock(blocks.Slice(at, 34), samples[target..], channels, ref block % channels == 0 ? ref _left : ref _right);
        }
    }

    private static void DecodeBlock(ReadOnlySpan<byte> block, Span<short> samples, int stride, ref State state)
    {
        int header = BinaryPrimitives.ReadUInt16BigEndian(block);
        int start = (short)(header & 0xFF80);
        int predictor = state.Predictor;
        int index = state.Index;
        if (!state.Running || index != Math.Min(header & 0x7F, MaxIndex) || (short)(predictor & 0xFF80) != start)
        {
            predictor = start;
            index = Math.Min(header & 0x7F, MaxIndex);
        }

        for (int i = 0; i < 64; i++)
        {
            int code = (block[2 + (i >> 1)] >> ((i & 1) * 4)) & 15;
            int step = Steps[index];
            int difference = step >> 3;
            if ((code & 4) != 0)
            {
                difference += step;
            }

            if ((code & 2) != 0)
            {
                difference += step >> 1;
            }

            if ((code & 1) != 0)
            {
                difference += step >> 2;
            }

            predictor = Math.Clamp((code & 8) != 0 ? predictor - difference : predictor + difference, short.MinValue, short.MaxValue);
            index = Math.Clamp(index + IndexChanges[code & 7], 0, MaxIndex);
            samples[i * stride] = (short)predictor;
        }

        state = new State { Predictor = predictor, Index = index, Running = true };
    }

    private struct State
    {
        public int Predictor;
        public int Index;
        public bool Running;
    }
}
