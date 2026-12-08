using Egami.Pixels;
using Egami.Video.Audio;

namespace Egami.Video.Containers.MpegTs;

/// <summary>
/// The frame and header readers for the streams the transport stream reader passes through without a decoder: enough of each
/// header to split the stream into frames, time them and describe the track.
/// </summary>
internal static class TsFrames
{
    // DTS core sample rates by SFREQ (ETSI TS 102 114 Table 5-5) and channels by AMODE (Table 5-4).
    private static ReadOnlySpan<int> DtsRates => [0, 8000, 16000, 32000, 0, 0, 11025, 22050, 44100, 0, 0, 12000, 24000, 48000, 0, 0];

    private static ReadOnlySpan<byte> DtsChannels => [1, 2, 2, 2, 2, 3, 3, 4, 4, 5, 6, 6, 6, 7, 8, 8];

    // MPEG-4 audio sampling frequencies by samplingFrequencyIndex (ISO/IEC 14496-3 Table 1.18).
    private static ReadOnlySpan<int> AacRates => [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];

    /// <summary>
    /// Reads a DTS core frame header (ETSI TS 102 114 5.3.1), 16-bit big-endian: the core's size, its samples, rate and channels.
    /// An extension substream (DTS-HD, 7.4) right after the core belongs to the same frame; <paramref name="frameBytes"/> takes
    /// it in when <paramref name="data"/> holds its header.
    /// </summary>
    public static bool TryReadDts(ReadOnlySpan<byte> data, out int frameBytes, out int samples, out int rate, out int channels)
    {
        frameBytes = samples = rate = channels = 0;
        if (data.Length < 11 || data[0] != 0x7F || data[1] != 0xFE || data[2] != 0x80 || data[3] != 0x01)
        {
            return false;
        }

        BitReader r = new(data[4..11]);
        r.Skip(1 + 5 + 1); // FTYPE, SHORT, CPF
        int blocks = r.Read(7) + 1;
        int core = r.Read(14) + 1;
        int amode = r.Read(6);
        rate = DtsRates[r.Read(4)];
        r.Skip(5 + 1 + 1 + 1 + 1 + 1 + 3 + 1 + 1); // RATE, MIX, DYNF, TIMEF, AUXF, HDCD, EXT_AUDIO_ID, EXT_AUDIO, ASPF
        int lff = r.Read(2);
        if (core < 96 || blocks < 6 || rate == 0)
        {
            return false;
        }

        samples = blocks * 32;
        channels = (amode < 16 ? DtsChannels[amode] : 2) + (lff is 1 or 2 ? 1 : 0);
        frameBytes = core;
        if (data.Length >= core + 10 && data[core] == 0x64 && data[core + 1] == 0x58 && data[core + 2] == 0x20 && data[core + 3] == 0x25)
        {
            // The extension substream header: UserDefinedBits, nExtSSIndex, bHeaderSizeType, then the header and frame sizes.
            BitReader x = new(data.Slice(core + 4, 6));
            x.Skip(8 + 2);
            bool wide = x.Read(1) != 0;
            x.Skip(wide ? 12 : 8);
            frameBytes = core + x.Read(wide ? 20 : 16) + 1;
        }

        return true;
    }

    /// <summary>
    /// Reads a Dolby TrueHD (MLP) access unit's length from its first two bytes, and from a major sync (format_sync 0xF8726FBA) at
    /// byte 4 the sample rate and the channels of its 6-channel presentation.
    /// </summary>
    public static bool TryReadTrueHd(ReadOnlySpan<byte> data, out int unitBytes, out int rate, out int channels)
    {
        unitBytes = rate = channels = 0;
        if (data.Length < 4)
        {
            return false;
        }

        unitBytes = (((data[0] & 0x0F) << 8) | data[1]) * 2;
        if (unitBytes < 4)
        {
            return false;
        }

        if (data.Length >= 12 && data[4] == 0xF8 && data[5] == 0x72 && data[6] == 0x6F && data[7] == 0xBA)
        {
            int code = data[8] >> 4;
            rate = code switch { 0 => 48000, 1 => 96000, 2 => 192000, 8 => 44100, 9 => 88200, 10 => 176400, _ => 0 };

            // format_info: rate (4), multichannel types (2), reserved (2), modifiers (2 + 2), then the 6-channel assignment (5 bits):
            // L/R, C, LFE, Ls/Rs and Tfl/Tfr.
            int assignment = ((data[9] & 0x0F) << 1) | (data[10] >> 7);
            ReadOnlySpan<byte> weights = [2, 1, 1, 2, 2];
            for (int i = 0; i < 5; i++)
            {
                channels += ((assignment >> i) & 1) * weights[i];
            }
        }

        return true;
    }

    /// <summary>Gets a TrueHD access unit's samples per channel: 1/1200 of a second at the 48 kHz rates, 1/1102.5 at the 44.1 kHz ones.</summary>
    public static int TrueHdSamples(int rate) => rate % 44100 == 0 ? 40 * (rate / 44100) : 40 * (rate / 48000);

    /// <summary>
    /// Reads a LOAS AudioSyncStream frame (ISO/IEC 14496-3 1.7.2): its length, and from a StreamMuxConfig in it the AAC rate and
    /// channels of its first AudioSpecificConfig (1.6.2.1). <paramref name="rate"/> stays 0 when the frame carries no
    /// configuration.
    /// </summary>
    public static bool TryReadLoas(ReadOnlySpan<byte> data, out int frameBytes, out int rate, out int channels, out int samples)
    {
        frameBytes = rate = channels = 0;
        samples = 1024;
        if (data.Length < 3 || data[0] != 0x56 || (data[1] & 0xE0) != 0xE0)
        {
            return false;
        }

        frameBytes = 3 + (((data[1] & 0x1F) << 8) | data[2]);
        if (data.Length < Math.Min(frameBytes, 32))
        {
            return true;
        }

        try
        {
            BitReader r = new(data[3..Math.Min(Math.Min(frameBytes, 64), data.Length)]);
            if (r.Read(1) != 0)
            {
                return true; // useSameStreamMux: the configuration came in an earlier frame
            }

            int version = r.Read(1);
            if (version == 1 && r.Read(1) != 0)
            {
                return true; // audioMuxVersionA 1 is reserved
            }

            if (version == 1)
            {
                LatmValue(ref r); // taraBufferFullness
            }

            r.Skip(1 + 6 + 4 + 3); // allStreamsSameTimeFraming, numSubFrames, numProgram, numLayer
            if (version == 1)
            {
                LatmValue(ref r); // ascLen
            }

            int type = r.Read(5);
            if (type == 31)
            {
                type = 32 + r.Read(6);
            }

            int index = r.Read(4);
            rate = index == 15 ? r.Read(24) : index < AacRates.Length ? AacRates[index] : 0;
            int config = r.Read(4);
            channels = config switch { 7 => 8, >= 1 and <= 6 => config, 11 => 7, 12 or 14 => 8, _ => 0 };
            if (type is 5 or 29)
            {
                // Explicit SBR: the output rate is the extension rate, and each frame holds twice the samples.
                int ext = r.Read(4);
                rate = ext == 15 ? r.Read(24) : ext < AacRates.Length ? AacRates[ext] : rate;
                samples = 2048;
            }
        }
        catch (InvalidDataException)
        {
            rate = 0;
        }

        return true;
    }

    private static int LatmValue(ref BitReader r)
    {
        int bytes = r.Read(2) + 1;
        int value = 0;
        for (int i = 0; i < bytes; i++)
        {
            value = (value << 8) | r.Read(8);
        }

        return value;
    }

    /// <summary>
    /// Reads the 4-byte header of a Blu-ray LPCM PES payload: audio_data_payload_size (16 bits), channel_assignment (4),
    /// sampling_frequency (4), bits_per_sample (2) and the rest reserved. Gives the coded channels (an odd count is padded with
    /// one more), the rate, the stored bits per sample (20-bit samples take 24), the layout, and for each channel of the layout
    /// (in its order, as WAVE and Matroska keep them) the coded channel that holds it.
    /// </summary>
    public static bool TryReadLpcm(ReadOnlySpan<byte> data, out int coded, out int rate, out int bits, out ChannelLayout? layout, out byte[] order)
    {
        coded = rate = bits = 0;
        layout = null;
        order = [];
        if (data.Length < 4)
        {
            return false;
        }

        // The coded order, by assignment: L R (C) then the surrounds and LFE last; checked against FFmpeg's pcm_bluray output.
        const Speakers L = Speakers.FrontLeft | Speakers.FrontRight;
        (Speakers speakers, order) = (data[2] >> 4) switch
        {
            1 => (Speakers.FrontCenter, [0]),
            3 => (L, [0, 1]),
            4 => (L | Speakers.FrontCenter, [0, 1, 2]),
            5 => (L | Speakers.BackCenter, [0, 1, 2]),
            6 => (L | Speakers.FrontCenter | Speakers.BackCenter, [0, 1, 2, 3]),
            7 => (L | Speakers.SideLeft | Speakers.SideRight, [0, 1, 2, 3]),
            8 => (L | Speakers.FrontCenter | Speakers.SideLeft | Speakers.SideRight, [0, 1, 2, 3, 4]),
            9 => (L | Speakers.FrontCenter | Speakers.LowFrequency | Speakers.SideLeft | Speakers.SideRight, [0, 1, 2, 5, 3, 4]),
            10 => (L | Speakers.FrontCenter | Speakers.BackLeft | Speakers.BackRight | Speakers.SideLeft | Speakers.SideRight, [0, 1, 2, 4, 5, 3, 6]),
            11 => (L | Speakers.FrontCenter | Speakers.LowFrequency | Speakers.BackLeft | Speakers.BackRight | Speakers.SideLeft | Speakers.SideRight, [0, 1, 2, 7, 4, 5, 3, 6]),
            _ => (Speakers.None, (byte[])[]),
        };
        rate = (data[2] & 0x0F) switch { 1 => 48000, 4 => 96000, 5 => 192000, _ => 0 };
        bits = (data[3] >> 6) switch { 1 => 16, 2 or 3 => 24, _ => 0 };
        if (order.Length == 0 || rate == 0 || bits == 0)
        {
            return false;
        }

        coded = order.Length + (order.Length & 1);
        layout = new ChannelLayout(speakers, order.Length);
        return true;
    }

    /// <summary>
    /// Looks through an MPEG-1 or MPEG-2 video access unit (ISO/IEC 11172-2, 13818-2): whether it is a keyframe (an I picture, or a
    /// sequence header) and, when <paramref name="wantSequence"/>, the sequence header and extension that describe the track.
    /// </summary>
    public static bool ScanMpegVideo(ReadOnlySpan<byte> data, bool wantSequence, out TsVideoHeaders.Sequence? sequence)
    {
        sequence = null;
        bool key = false;
        int width = 0, height = 0, aspect = 0, rateCode = 0, chroma = 1;
        int rateN = 1, rateD = 1;
        bool mpeg2 = false;
        for (int at = 0; at + 4 <= data.Length;)
        {
            int found = data[at..].IndexOf((ReadOnlySpan<byte>)[0, 0, 1]);
            if (found < 0 || at + found + 3 >= data.Length)
            {
                break;
            }

            at += found + 3;
            byte code = data[at];
            ReadOnlySpan<byte> body = data[(at + 1)..];
            if (code == 0xB3 && body.Length >= 4)
            {
                key = true;
                width = (body[0] << 4) | (body[1] >> 4);
                height = ((body[1] & 0x0F) << 8) | body[2];
                aspect = body[3] >> 4;
                rateCode = body[3] & 0x0F;
            }
            else if (code == 0xB5 && body.Length >= 6 && (body[0] >> 4) == 1)
            {
                // sequence_extension: chroma_format, the size extensions and frame_rate_extension_n/_d.
                mpeg2 = true;
                chroma = (body[1] >> 1) & 3;
                width |= (((body[1] & 1) << 1) | (body[2] >> 7)) << 12;
                height |= ((body[2] >> 5) & 3) << 12;
                rateN = ((body[5] >> 5) & 3) + 1;
                rateD = (body[5] & 0x1F) + 1;
            }
            else if (code == 0x00 && body.Length >= 2)
            {
                key |= ((body[1] >> 3) & 7) == 1; // picture_coding_type 1: intra
                if (!wantSequence || width > 0)
                {
                    break; // the picture data follows
                }
            }
        }

        if (wantSequence && width > 0 && height > 0)
        {
            Rational? frameRate = rateCode switch
            {
                1 => new Rational(24000, 1001),
                2 => new Rational(24, 1),
                3 => new Rational(25, 1),
                4 => new Rational(30000, 1001),
                5 => new Rational(30, 1),
                6 => new Rational(50, 1),
                7 => new Rational(60000, 1001),
                8 => new Rational(60, 1),
                _ => null,
            };
            if (frameRate is { } f && (rateN != 1 || rateD != 1))
            {
                frameRate = new Rational(f.Numerator * rateN, f.Denominator * rateD);
            }

            // MPEG-2 gives the display aspect ratio (Table 6-3); MPEG-1's codes are pixel shapes, of which only 1 (square) is kept.
            (int w, int h) = mpeg2 ? aspect switch { 2 => (4, 3), 3 => (16, 9), 4 => (221, 100), _ => (0, 0) } : (0, 0);
            Rational pixel = w > 0 ? new Rational(w * height, h * width) : new Rational(1, 1);
            sequence = new TsVideoHeaders.Sequence(width, height, 8, chroma == 0 ? 1 : chroma, null, null, frameRate, pixel);
        }

        return key;
    }

    /// <summary>Reads bits most significant first; past the end it throws <see cref="InvalidDataException"/>.</summary>
    private ref struct BitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _bit;

        public int Read(int count)
        {
            int value = 0;
            for (int i = 0; i < count; i++)
            {
                if (_bit >> 3 >= _data.Length)
                {
                    throw new InvalidDataException("The header ends early.");
                }

                value = (value << 1) | ((_data[_bit >> 3] >> (7 - (_bit & 7))) & 1);
                _bit++;
            }

            return value;
        }

        public void Skip(int count) => _bit += count;
    }
}
