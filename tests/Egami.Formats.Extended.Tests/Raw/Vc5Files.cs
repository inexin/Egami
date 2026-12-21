using Egami.Formats.Extended.Raw;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>
/// Writes VC-5 streams as GoPro's GPR files hold them (tags and code blocks as GoPro's decoder reads them), for tests: the
/// header, then for each of four channels ten code blocks, one per band of a three-level wavelet pyramid. The bands are chosen,
/// not computed from an image: a smooth low-pass band and sparse small high-pass values give a stream the decoder can run through
/// every level, and the mosaic it decodes to is checked against what GoPro's own decoder writes for the same bytes.
/// </summary>
internal static class Vc5Files
{
    private static readonly int[] Level = [2, 2, 2, 2, 1, 1, 1, 0, 0, 0];

    private static readonly int[] Band = [0, 1, 2, 3, 1, 2, 3, 1, 2, 3];

    /// <summary>The size of each of the three wavelets (largest first) of a channel of the given size.</summary>
    public static (int Width, int Height)[] Levels(int channelWidth, int channelHeight)
    {
        (int, int)[] sizes = new (int, int)[3];
        for (int l = 0; l < 3; l++)
        {
            channelWidth = (channelWidth + 1) / 2;
            channelHeight = (channelHeight + 1) / 2;
            sizes[l] = (channelWidth, channelHeight);
        }

        return sizes;
    }

    /// <summary>Builds the stream of a <paramref name="width"/> × <paramref name="height"/> mosaic.</summary>
    public static byte[] Stream(int width, int height, int seed, int quantizer = 24, int prescale = 0x2800, bool sections = false)
    {
        BitWriter w = new();
        w.Bytes([0x56, 0x43, 0x2D, 0x35]);
        w.Tag(12, 4);
        w.Tag(20, width);
        w.Tag(21, height);
        w.Tag(84, 4);
        w.Tag(106, 2);
        w.Tag(107, 2);
        w.Tag(108, 1);
        w.Tag(102, 12);
        w.Tag(109, prescale);
        (int Width, int Height)[] levels = Levels(width / 2, height / 2);
        Random random = new(seed);
        for (int channel = 0; channel < 4; channel++)
        {
            BitWriter section = sections ? new BitWriter() : w;
            for (int subband = 0; subband < 10; subband++)
            {
                (int bw, int bh) = levels[Level[subband]];
                section.Tag(62, channel);
                section.Tag(48, subband);
                section.Tag(35, 16);
                section.Tag(53, subband == 0 ? 0 : quantizer + (4 * Band[subband]));
                BitWriter block = new();
                if (subband == 0)
                {
                    for (int y = 0; y < bh; y++)
                    {
                        for (int x = 0; x < bw; x++)
                        {
                            block.Bits(Lowpass(channel, x, y, bw, bh, random), 16);
                        }
                    }
                }
                else
                {
                    Runs(block, bw * bh, random);
                }

                block.Align();
                section.Chunk(0x6000, block);
            }

            if (sections)
            {
                // The way real files wrap a channel: an optional section chunk (tag 0x2400, negated) around its blocks.
                w.Chunk(-0x2400, section);
            }
        }

        return w.ToArray();
    }

    /// <summary>A smooth low-pass value: the green sum varies across the image, the colour differences sit near their midpoint.</summary>
    private static int Lowpass(int channel, int x, int y, int width, int height, Random random)
    {
        double u = (double)x / width, v = (double)y / height;
        double value = channel == 0
            ? 4 * (700 + (2200 * ((0.6 * u) + (0.4 * v))))
            : 4 * (2048 + (260 * Math.Sin(6 * u) * Math.Cos(5 * v)) * (channel == 3 ? 0.4 : 1));
        return (int)value + random.Next(-6, 7);
    }

    /// <summary>Writes a high-pass band of <paramref name="count"/> values, mostly zero, as run-length codes, and the band's end marker.</summary>
    private static void Runs(BitWriter block, int count, Random random)
    {
        int[] values = new int[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = random.Next(10) == 0 ? random.Next(1, 7) * (random.Next(2) == 0 ? 1 : -1) : 0;
        }

        // A long gap now and then, so the longest zero runs of the codebook are used too.
        for (int i = count / 3; i < Math.Min(count, (count / 3) + 400) && count > 800; i++)
        {
            values[i] = 0;
        }

        int at = 0;
        while (at < count)
        {
            if (values[at] != 0)
            {
                Code(block, Vc5Codebook.Values.Select((v, i) => (v, i)).First(e => e.v == Math.Abs(values[at]) && Vc5Codebook.Counts[e.i] == 1).i);
                block.Bits(values[at] < 0 ? 1 : 0, 1);
                at++;
                continue;
            }

            int zeros = 0;
            while (at + zeros < count && values[at + zeros] == 0)
            {
                zeros++;
            }

            while (zeros > 0)
            {
                int best = -1;
                for (int i = 0; i < Vc5Codebook.Values.Length; i++)
                {
                    if (Vc5Codebook.Values[i] == 0 && Vc5Codebook.Counts[i] <= zeros && (best < 0 || Vc5Codebook.Counts[i] > Vc5Codebook.Counts[best]))
                    {
                        best = i;
                    }
                }

                Code(block, best);
                zeros -= Vc5Codebook.Counts[best];
                at += Vc5Codebook.Counts[best];
            }
        }

        Code(block, Vc5Codebook.Counts.Select((c, i) => (c, i)).First(e => e.c == 0).i);
    }

    private static void Code(BitWriter block, int index) => block.Bits((long)Vc5Codebook.Bits[index], Vc5Codebook.Sizes[index]);

    /// <summary>Writes bits most significant first.</summary>
    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private ulong _accumulator;
        private int _count;

        public void Bits(long value, int count)
        {
            for (int i = count - 1; i >= 0; i--)
            {
                _accumulator = (_accumulator << 1) | (ulong)((value >> i) & 1);
                if (++_count == 8)
                {
                    _bytes.Add((byte)_accumulator);
                    _accumulator = 0;
                    _count = 0;
                }
            }
        }

        public void Bytes(ReadOnlySpan<byte> bytes)
        {
            foreach (byte b in bytes)
            {
                Bits(b, 8);
            }
        }

        public void Tag(int tag, int value)
        {
            Bits(tag & 0xFFFF, 16);
            Bits(value & 0xFFFF, 16);
        }

        /// <summary>Pads to a whole 32-bit word.</summary>
        public void Align()
        {
            while (_count != 0 || _bytes.Count % 4 != 0)
            {
                Bits(0, 1);
            }
        }

        /// <summary>Writes a chunk: the tag and size (in words), then the payload, which must be a whole number of words.</summary>
        public void Chunk(int tag, BitWriter payload)
        {
            byte[] data = payload.ToArray();
            int words = data.Length / 4;
            bool optional = tag < 0;
            int magnitude = Math.Abs(tag);
            Tag((optional ? -1 : 1) * (magnitude | ((words >> 16) & 0xFF)), words & 0xFFFF);
            Bytes(data);
        }

        public byte[] ToArray()
        {
            BitWriter copy = this;
            if (_count != 0)
            {
                throw new InvalidOperationException("A stream is a whole number of bytes.");
            }

            return [.. copy._bytes];
        }
    }
}
