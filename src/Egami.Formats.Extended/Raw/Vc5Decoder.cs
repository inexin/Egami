using System.Buffers;
using System.Buffers.Binary;

namespace Egami.Formats.Extended.Raw;

/// <summary>
/// Decodes the VC-5 (SMPTE ST 2073) raw mosaics GoPro cameras write into GPR files (a DNG with compression 9). It follows GoPro's
/// gpr reference decoder (Apache-2.0 or MIT, see THIRD-PARTY-NOTICES.md): a stream of tag-value pairs and code blocks, each block
/// one band of a three-level wavelet pyramid for one of four channels (green sum, red-green and blue-green differences, green
/// difference). The high-pass bands are run-length coded, scaled back by their quantiser and a companding curve, and inverted
/// level by level with the 2-6 wavelet; the four channels then turn into the mosaic's red, two greens and blue through a log
/// curve. The code blocks decode at the same time, then the levels invert in bands of rows, so a 12-megapixel frame needs the
/// coefficients (about the size of the mosaic) and the mosaic.
/// </summary>
internal static class Vc5Decoder
{
    private const int Channels = 4;
    private const int Subbands = 10;
    private const int RowsPerTask = 24;
    private const int LogCurveLength = 1 << 12;
    private const int MinLevelSize = 3;

    // Which wavelet and band each of a channel's ten code blocks holds, as the VC-5 bitstream orders them.
    private static ReadOnlySpan<byte> SubbandLevel => [2, 2, 2, 2, 1, 1, 1, 0, 0, 0];

    private static ReadOnlySpan<byte> SubbandBand => [0, 1, 2, 3, 1, 2, 3, 1, 2, 3];

    // The 16-bit value each 12-bit log-coded sample stands for: 65535 × (113^(x/4095) − 1) / 112, in the float GoPro's table is.
    private static readonly ushort[] LogCurve = BuildLogCurve();

    // What a coded band value stands for before the quantiser: v + v³ × 768 / 255³, from −32768 to 32767.
    private static readonly int[] Uncompanded = BuildUncompanded();

    /// <summary>
    /// Decodes a VC-5 stream into the mosaic at (<paramref name="x0"/>, <paramref name="y0"/>) of <paramref name="pixels"/>,
    /// <paramref name="cols"/> × <paramref name="rows"/> of it. The values are 14-bit for a red-green-green-blue mosaic and 12-bit for
    /// the other layout (<paramref name="rggb"/> false: green-blue over red-green), as the gpr reference decoder writes them.
    /// </summary>
    public static void Decode(ReadOnlyMemory<byte> data, RawPixels pixels, EgamiInput input, int x0, int y0, int cols, int rows, bool rggb, ParallelOptions options)
    {
        Stream stream = Stream.Read(data.Span);
        if (stream.Width < cols || stream.Height < rows)
        {
            throw new InvalidDataException($"The VC-5 image is {stream.Width} × {stream.Height}, smaller than its {cols} × {rows} strip.");
        }

        Level[][] levels = Plan(stream);
        long bytes = 0;
        foreach (Level[] channel in levels)
        {
            foreach (Level level in channel)
            {
                bytes += (long)level.Width * level.Height * 8;
            }
        }

        input.CheckMemory(bytes);
        try
        {
            foreach (Level[] channel in levels)
            {
                foreach (Level level in channel)
                {
                    level.Rent();
                }
            }

            Run(stream.Blocks.Count, options, i => DecodeBlock(data.Span, levels, stream.Blocks[i]));
            for (int l = 2; l >= 1; l--)
            {
                int level = l;
                int perChannel = (levels[0][level].Height + RowsPerTask - 1) / RowsPerTask;
                Run(Channels * perChannel, options, t =>
                {
                    int channel = t / perChannel;
                    int from = t % perChannel * RowsPerTask;
                    Level source = levels[channel][level];
                    Level target = levels[channel][level - 1];
                    using Inverter inverter = new(source, stream.Prescale[level], target.Width, target.Height);
                    int ow = target.Width;
                    for (int r = from; r < Math.Min(source.Height, from + RowsPerTask); r++)
                    {
                        Span<short> even = target.Bands.AsSpan(2 * r * ow, ow);
                        Span<short> odd = 2 * r + 1 < target.Height ? target.Bands.AsSpan(((2 * r) + 1) * ow, ow) : default;
                        inverter.Row(r, even, odd);
                    }
                });
            }

            Pack(stream, levels, pixels, x0, y0, cols, rows, rggb, options);
        }
        finally
        {
            foreach (Level[] channel in levels)
            {
                foreach (Level level in channel)
                {
                    level.Return();
                }
            }
        }
    }

    private static void Run(int count, ParallelOptions options, Action<int> body)
    {
        try
        {
            RawParallel.For(0, count, options, body);
        }
        catch (AggregateException e) when (e.InnerExceptions.Count > 0)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerExceptions[0]).Throw();
        }
    }

    /// <summary>Lays out the three wavelets of each channel: level 0 is the largest (half the channel's size), level 2 the smallest.</summary>
    private static Level[][] Plan(Stream stream)
    {
        int width = stream.Width / 2;
        int height = stream.Height / 2;
        Level[][] levels = new Level[Channels][];
        for (int c = 0; c < Channels; c++)
        {
            levels[c] = new Level[3];
            int w = width;
            int h = height;
            for (int l = 0; l < 3; l++)
            {
                w = (w + 1) / 2;
                h = (h + 1) / 2;
                if (w < MinLevelSize || h < MinLevelSize)
                {
                    throw new InvalidDataException($"The VC-5 image is {stream.Width} × {stream.Height}, too small for three wavelet levels.");
                }

                levels[c][l] = new Level(w, h);
            }
        }

        return levels;
    }

    // ---- The stream of tag-value pairs ----

    private sealed class Block
    {
        public int Channel;
        public int Subband;
        public int Offset;
        public int Words;
        public int Quantizer;
        public int LowpassBits;
    }

    private sealed class Stream
    {
        public int Width;
        public int Height;
        public readonly int[] Prescale = new int[3];
        public readonly List<Block> Blocks = [];

        /// <summary>Reads the tag-value pairs, noting each code block's place, until every channel has its ten.</summary>
        public static Stream Read(ReadOnlySpan<byte> data)
        {
            Stream s = new();
            if (data.Length < 8 || data[0] != 0x56 || data[1] != 0x43 || data[2] != 0x2D || data[3] != 0x35)
            {
                throw new InvalidDataException("The VC-5 stream does not start with its marker.");
            }

            int pos = 4;
            int channelCount = 0;
            int imageFormat = 0;
            int patternWidth = 0;
            int patternHeight = 0;
            int lowpassBits = 16;
            int quantizer = 0;
            int channel = 0;
            int subband = 0;
            bool headerFinished = false;
            int headerMask = 0;
            int[] done = new int[Channels];
            while (true)
            {
                if (pos + 4 > data.Length)
                {
                    throw new InvalidDataException("The VC-5 stream ends before all its code blocks.");
                }

                int tag = BinaryPrimitives.ReadInt16BigEndian(data[pos..]);
                int value = BinaryPrimitives.ReadInt16BigEndian(data[(pos + 2)..]);
                pos += 4;
                bool optional = tag < 0;
                if (optional)
                {
                    tag = -tag;
                }

                bool header = false;
                bool codeblock = false;
                int words = 0;
                switch (tag)
                {
                    case 12:
                        channelCount = value;
                        header = true;
                        break;
                    case 20:
                        s.Width = value & 0xFFFF;
                        header = true;
                        break;
                    case 21:
                        s.Height = value & 0xFFFF;
                        header = true;
                        break;
                    case 48:
                        subband = value & 0xFFFF;
                        break;
                    case 53:
                        quantizer = value & 0xFFFF;
                        break;
                    case 35:
                        if (value is < 8 or > 32)
                        {
                            throw new InvalidDataException($"The VC-5 low-pass precision {value} is out of range.");
                        }

                        lowpassBits = value;
                        break;
                    case 62:
                        channel = value & 0xFFFF;
                        break;
                    case 109:
                        for (int i = 0; i < 3; i++)
                        {
                            s.Prescale[i] = (value >> (14 - (i * 2))) & 3;
                        }

                        break;
                    case 84:
                        imageFormat = value;
                        header = true;
                        break;
                    case 106:
                        patternWidth = value;
                        header = true;
                        break;
                    case 107:
                        patternHeight = value;
                        header = true;
                        break;
                    case 108:
                    case 102:
                    case 14:
                        header = true;
                        break;
                    case 104:
                    case 105:
                        throw new InvalidDataException("The VC-5 stream gives channel sizes, which a raw image does not.");
                    default:
                        if ((tag & 0x6000) != 0)
                        {
                            words = (tag & 0x2000) != 0 ? (value & 0xFFFF) + ((tag & 0xFF) << 16) : value & 0xFFFF;
                        }

                        if ((tag & 0x6000) == 0x6000)
                        {
                            codeblock = true;
                        }
                        else if (tag == 0x4003)
                        {
                            throw new NotSupportedException("The VC-5 stream has a 16-bit inverse transform, which Egami does not read.");
                        }
                        else if ((tag & 0x2000) != 0)
                        {
                            words = 0;
                        }

                        if (!codeblock)
                        {
                            long end = pos + (4L * words);
                            if (end > data.Length)
                            {
                                throw new InvalidDataException("A VC-5 chunk runs past the end of the stream.");
                            }

                            pos = (int)end;
                        }

                        break;
                }

                if (header)
                {
                    int bit = tag switch { 20 => 1, 21 => 2, 12 => 4, 14 => 8, 84 => 16, 106 => 32, 107 => 64, 108 => 128, _ => 256 };
                    if (optional || headerFinished || (headerMask & bit) != 0)
                    {
                        throw new InvalidDataException("The VC-5 header has a repeated or misplaced parameter.");
                    }

                    headerMask |= bit;
                }
                else
                {
                    headerFinished = true;
                }

                if (codeblock)
                {
                    if (headerMask == 0 || s.Width <= 0 || s.Height <= 0)
                    {
                        throw new InvalidDataException("A VC-5 code block comes before the image's size.");
                    }

                    if (imageFormat != 4 || patternWidth != 2 || patternHeight != 2 || channelCount != Channels)
                    {
                        throw new NotSupportedException("Egami reads VC-5 raw images of four channels and a 2 × 2 pattern.");
                    }

                    if (channel >= Channels || subband >= Subbands)
                    {
                        throw new InvalidDataException("A VC-5 code block is out of the channel or band range.");
                    }

                    long end = pos + (4L * words);
                    if (end > data.Length)
                    {
                        throw new InvalidDataException("A VC-5 code block runs past the end of the stream.");
                    }

                    if ((done[channel] & (1 << subband)) != 0)
                    {
                        throw new InvalidDataException("A VC-5 band is coded twice.");
                    }

                    done[channel] |= 1 << subband;
                    s.Blocks.Add(new Block { Channel = channel, Subband = subband, Offset = pos, Words = words, Quantizer = quantizer, LowpassBits = lowpassBits });
                    pos = (int)end;
                    subband++;
                    if (subband == Subbands)
                    {
                        channel++;
                        subband = 0;
                    }

                    if (done.All(d => d == (1 << Subbands) - 1))
                    {
                        return s;
                    }
                }
            }
        }
    }

    // ---- The wavelet pyramid ----

    /// <summary>One wavelet's four bands (low-low, low-high, high-low, high-high), one after the other.</summary>
    private sealed class Level
    {
        public readonly int Width;
        public readonly int Height;
        public short[] Bands = [];
        public readonly int[] Quantizer = new int[4];

        public Level(int width, int height)
        {
            Width = width;
            Height = height;
        }

        public void Rent() => Bands = ArrayPool<short>.Shared.Rent(Width * Height * 4);

        public void Return()
        {
            if (Bands.Length > 0)
            {
                ArrayPool<short>.Shared.Return(Bands);
                Bands = [];
            }
        }
    }

    private static void DecodeBlock(ReadOnlySpan<byte> data, Level[][] levels, Block block)
    {
        Level level = levels[block.Channel][SubbandLevel[block.Subband]];
        int band = SubbandBand[block.Subband];
        int size = level.Width * level.Height;
        Span<short> target = level.Bands.AsSpan(band * size, size);
        BitReader bits = new(data.Slice(block.Offset, block.Words * 4));
        if (block.Subband == 0)
        {
            for (int i = 0; i < size; i++)
            {
                target[i] = (short)bits.Take(block.LowpassBits);
                if ((i & 1023) == 1023 && bits.Overrun)
                {
                    break;
                }
            }
        }
        else
        {
            level.Quantizer[band] = block.Quantizer;
            DecodeRuns(ref bits, target);
        }

        if (bits.Overrun)
        {
            throw new InvalidDataException("A VC-5 code block ends early.");
        }
    }

    private static void DecodeRuns(ref BitReader bits, Span<short> target)
    {
        ushort[] fast = Vc5Codebook.Fast;
        byte[] sizes = Vc5Codebook.Sizes;
        int[] counts = Vc5Codebook.Counts;
        int[] values = Vc5Codebook.Values;
        int at = 0;
        while (at < target.Length)
        {
            int code = NextCode(ref bits, fast, sizes);
            int count = counts[code];
            if (count == 0 || count > target.Length - at || bits.Overrun)
            {
                throw new InvalidDataException("A VC-5 band's runs do not fit the band.");
            }

            int value = values[code];
            if (value == 0)
            {
                target.Slice(at, count).Clear();
            }
            else
            {
                if (bits.Take(1) != 0)
                {
                    value = -value;
                }

                target.Slice(at, count).Fill((short)value);
            }

            at += count;
        }

        int end = NextCode(ref bits, fast, sizes);
        if (!(counts[end] == 0 || values[end] == Vc5Codebook.BandEndValue) || bits.Overrun)
        {
            throw new InvalidDataException("A VC-5 band does not end with its marker.");
        }
    }

    /// <summary>Reads the next code and returns its index in the codebook.</summary>
    private static int NextCode(ref BitReader bits, ushort[] fast, byte[] sizes)
    {
        uint peek = bits.Peek(Vc5Codebook.MaxBits);
        int hit = fast[peek >> (Vc5Codebook.MaxBits - Vc5Codebook.FastBits)];
        if (hit != 0)
        {
            bits.Skip(sizes[hit - 1]);
            return hit - 1;
        }

        uint[] codes = Vc5Codebook.Bits;
        for (int i = 0; i < codes.Length; i++)
        {
            int size = sizes[i];
            if (size > Vc5Codebook.FastBits && (peek >> (Vc5Codebook.MaxBits - size)) == codes[i])
            {
                bits.Skip(size);
                return i;
            }
        }

        throw new InvalidDataException("A VC-5 band holds a code the codebook does not have.");
    }

    // ---- The inverse wavelet ----

    /// <summary>
    /// Inverts one level for one channel a row at a time. Input row r gives output rows 2r and 2r + 1: the vertical 2-6 filter
    /// runs over the low-low and high-low bands (into the low half) and the low-high and high-high bands (the high half), and
    /// the horizontal filter then joins the halves.
    /// </summary>
    private sealed class Inverter : IDisposable
    {
        private readonly short[] _bands;
        private readonly int _width;
        private readonly int _height;
        private readonly int _outWidth;
        private readonly int[] _quant;
        private readonly int _descale;
        private readonly short[] _scratch;
        private readonly int[] _slots = [0, 1, 2];
        private readonly int[] _lineRows = [-1, -1, -1];

        public Inverter(Level level, int prescale, int outWidth, int outHeight)
        {
            _bands = level.Bands;
            _width = level.Width;
            _height = level.Height;
            _outWidth = outWidth;
            if (_width != (outWidth + 1) / 2 || _height != (outHeight + 1) / 2)
            {
                throw new InvalidDataException("The VC-5 wavelet levels do not match in size.");
            }

            _quant = level.Quantizer;
            // A prescale of 2 means the encoder scaled the level's input down; the decoder scales it back up (as gpr does, once).
            _descale = prescale > 1 ? (prescale == 2 ? 1 : 0) : -1;
            _scratch = ArrayPool<short>.Shared.Rent(_width * 9);
        }

        public void Dispose() => ArrayPool<short>.Shared.Return(_scratch);

        private Span<short> Scratch(int index) => _scratch.AsSpan(index * _width, _width);

        /// <summary>Inverts input row <paramref name="r"/> into two output rows; <paramref name="odd"/> is empty for the last row of an odd-height output.</summary>
        public void Row(int r, Span<short> even, Span<short> odd)
        {
            int w = _width;
            int n = w * _height;
            int last = _height - 1;
            int kind = r == 0 ? 0 : r < last ? 1 : 2;
            int a = kind == 0 ? 0 : kind == 1 ? r - 1 : last - 2;
            ReadOnlySpan<short> lowLow = _bands;
            ReadOnlySpan<short> lowHigh = lowLow.Slice(n, n);
            ReadOnlySpan<short> highLow = lowLow.Slice(2 * n, n);
            ReadOnlySpan<short> highHigh = lowLow.Slice(3 * n, n);
            EnsureLines(lowHigh, a);
            Span<short> highLowLine = Scratch(3);
            Span<short> highHighLine = Scratch(4);
            Dequantize(highLow.Slice(r * w, w), _quant[2], highLowLine);
            Dequantize(highHigh.Slice(r * w, w), _quant[3], highHighLine);
            Span<short> evenLow = Scratch(5);
            Span<short> oddLow = Scratch(6);
            Span<short> evenHigh = Scratch(7);
            Span<short> oddHigh = Scratch(8);
            Vertical(kind, lowLow.Slice(a * w, w), lowLow.Slice((a + 1) * w, w), lowLow.Slice((a + 2) * w, w), highLowLine, evenLow, oddLow);
            Vertical(kind, Scratch(_slots[0]), Scratch(_slots[1]), Scratch(_slots[2]), highHighLine, evenHigh, oddHigh);
            Horizontal(evenLow, evenHigh, even, w, _outWidth, _descale);
            if (!odd.IsEmpty)
            {
                Horizontal(oddLow, oddHigh, odd, w, _outWidth, _descale);
            }
        }

        /// <summary>Holds the dequantized low-high rows <paramref name="a"/>, a + 1 and a + 2, reusing the ones the previous row left.</summary>
        private void EnsureLines(ReadOnlySpan<short> lowHigh, int a)
        {
            int w = _width;
            if (_lineRows[0] == a && _lineRows[1] == a + 1 && _lineRows[2] == a + 2)
            {
                return;
            }

            int from = 0;
            if (_lineRows[1] == a && _lineRows[2] == a + 1)
            {
                (_slots[0], _slots[1], _slots[2]) = (_slots[1], _slots[2], _slots[0]);
                (_lineRows[0], _lineRows[1]) = (_lineRows[1], _lineRows[2]);
                from = 2;
            }

            for (int k = from; k < 3; k++)
            {
                Dequantize(lowHigh.Slice((a + k) * w, w), _quant[1], Scratch(_slots[k]));
                _lineRows[k] = a + k;
            }
        }
    }

    private static void Dequantize(ReadOnlySpan<short> input, int quantizer, Span<short> output)
    {
        int[] table = Uncompanded;
        for (int i = 0; i < input.Length; i++)
        {
            long value = (long)quantizer * table[input[i] + 32768];
            output[i] = (short)Math.Clamp(value, short.MinValue, short.MaxValue);
        }
    }

    /// <summary>The vertical half of the inverse: the three input rows <paramref name="x0"/>, <paramref name="x1"/> and <paramref name="x2"/> and the high-pass row give an even and an odd row.</summary>
    private static void Vertical(int kind, ReadOnlySpan<short> x0, ReadOnlySpan<short> x1, ReadOnlySpan<short> x2, ReadOnlySpan<short> high, Span<short> even, Span<short> odd)
    {
        int n = high.Length;
        for (int i = 0; i < n; i++)
        {
            int p = x0[i];
            int q = x1[i];
            int s = x2[i];
            int e;
            int o;
            switch (kind)
            {
                case 0:
                    e = ((11 * p) - (4 * q) + s + 4) >> 3;
                    o = ((5 * p) + (4 * q) - s + 4) >> 3;
                    break;
                case 1:
                    e = ((p - s + 4) >> 3) + q;
                    o = ((s - p + 4) >> 3) + q;
                    break;
                default:
                    e = ((5 * s) + (4 * q) - p + 4) >> 3;
                    o = ((11 * s) - (4 * q) + p + 4) >> 3;
                    break;
            }

            e = (e + high[i]) >> 1;
            o = (o - high[i]) >> 1;
            even[i] = (short)Math.Clamp(e, short.MinValue, short.MaxValue);
            odd[i] = (short)Math.Clamp(o, short.MinValue, short.MaxValue);
        }
    }

    /// <summary>
    /// The horizontal half: joins a row of low-pass and a row of high-pass values into <paramref name="outWidth"/> samples. A level
    /// the encoder prescaled (<paramref name="descale"/> 0 or more) is shifted up by that and kept in 16 bits; the others are
    /// halved and clamped to 14 bits.
    /// </summary>
    private static void Horizontal(ReadOnlySpan<short> low, ReadOnlySpan<short> high, Span<short> output, int width, int outWidth, int descale)
    {
        int last = width - 1;
        int e = ((11 * low[0]) - (4 * low[1]) + low[2] + 4) >> 3;
        int o = ((5 * low[0]) + (4 * low[1]) - low[2] + 4) >> 3;
        output[0] = Finish(e + high[0], descale);
        output[1] = Finish(o - high[0], descale);
        for (int c = 1; c < last; c++)
        {
            int p = low[c - 1];
            int s = low[c + 1];
            e = ((p - s + 4) >> 3) + low[c];
            o = ((s - p + 4) >> 3) + low[c];
            output[2 * c] = Finish(e + high[c], descale);
            output[(2 * c) + 1] = Finish(o - high[c], descale);
        }

        e = ((5 * low[last]) + (4 * low[last - 1]) - low[last - 2] + 4) >> 3;
        output[2 * last] = Finish(e + high[last], descale);
        if ((2 * last) + 1 < outWidth)
        {
            o = ((11 * low[last]) - (4 * low[last - 1]) + low[last - 2] + 4) >> 3;
            output[(2 * last) + 1] = Finish(o - high[last], descale);
        }
    }

    private static short Finish(int value, int descale)
    {
        return descale < 0
            ? (short)Math.Clamp(value >> 1, 0, 16383)
            : (short)Math.Clamp(value << descale, short.MinValue, short.MaxValue);
    }

    // ---- The packed mosaic ----

    /// <summary>
    /// Inverts the largest level of the four channels and turns them into the mosaic: component row j holds the quad rows 2j and 2j + 1
    /// (green sum, red-green and blue-green differences and green difference become red, green, green and blue).
    /// </summary>
    private static void Pack(Stream stream, Level[][] levels, RawPixels pixels, int x0, int y0, int cols, int rows, bool rggb, ParallelOptions options)
    {
        int cw = stream.Width / 2;
        int ch = stream.Height / 2;
        int usedRows = Math.Min(ch, (rows + 1) / 2);
        int inverterRows = (usedRows + 1) / 2;
        int tasks = (inverterRows + RowsPerTask - 1) / RowsPerTask;
        int shift = rggb ? 2 : 4;
        Run(tasks, options, t =>
        {
            Inverter[] inverters = new Inverter[Channels];
            short[] buffer = ArrayPool<short>.Shared.Rent(Channels * 2 * cw);
            try
            {
                for (int c = 0; c < Channels; c++)
                {
                    inverters[c] = new Inverter(levels[c][0], stream.Prescale[0], cw, ch);
                }

                int from = t * RowsPerTask;
                for (int r = from; r < Math.Min(inverterRows, from + RowsPerTask); r++)
                {
                    bool hasOdd = (2 * r) + 1 < ch;
                    for (int c = 0; c < Channels; c++)
                    {
                        Span<short> even = buffer.AsSpan(c * 2 * cw, cw);
                        Span<short> odd = hasOdd ? buffer.AsSpan(((c * 2) + 1) * cw, cw) : default;
                        inverters[c].Row(r, even, odd);
                    }

                    PackRow(buffer, cw, 0, 2 * r, pixels, x0, y0, cols, rows, rggb, shift);
                    if (hasOdd)
                    {
                        PackRow(buffer, cw, 1, (2 * r) + 1, pixels, x0, y0, cols, rows, rggb, shift);
                    }
                }
            }
            finally
            {
                foreach (Inverter inverter in inverters)
                {
                    inverter?.Dispose();
                }

                ArrayPool<short>.Shared.Return(buffer);
            }
        });
    }

    private static void PackRow(short[] buffer, int cw, int parity, int j, RawPixels pixels, int x0, int y0, int cols, int rows, bool rggb, int shift)
    {
        int top = 2 * j;
        if (top >= rows)
        {
            return;
        }

        ReadOnlySpan<short> sum = buffer.AsSpan(((0 * 2) + parity) * cw, cw);
        ReadOnlySpan<short> redGreen = buffer.AsSpan(((1 * 2) + parity) * cw, cw);
        ReadOnlySpan<short> blueGreen = buffer.AsSpan(((2 * 2) + parity) * cw, cw);
        ReadOnlySpan<short> difference = buffer.AsSpan(((3 * 2) + parity) * cw, cw);
        Span<ushort> row1 = pixels.U16Row(y0 + top).Slice(x0, cols);
        Span<ushort> row2 = top + 1 < rows ? pixels.U16Row(y0 + top + 1).Slice(x0, cols) : default;
        ushort[] curve = LogCurve;
        int pairs = Math.Min(cw, (cols + 1) / 2);
        for (int c = 0; c < pairs; c++)
        {
            int green = sum[c];
            int red = ((redGreen[c] - 2048) << 1) + green;
            int blue = ((blueGreen[c] - 2048) << 1) + green;
            int gd = difference[c] - 2048;
            int g1 = green + gd;
            int g2 = green - gd;
            ushort r = (ushort)(curve[Math.Clamp(red, 0, 4095)] >> shift);
            ushort b = (ushort)(curve[Math.Clamp(blue, 0, 4095)] >> shift);
            ushort v1 = (ushort)(curve[Math.Clamp(g1, 0, 4095)] >> shift);
            ushort v2 = (ushort)(curve[Math.Clamp(g2, 0, 4095)] >> shift);
            int x = 2 * c;
            (ushort a1, ushort b1, ushort a2, ushort b2) = rggb ? (r, v1, v2, b) : (v1, b, r, v2);
            row1[x] = a1;
            if (x + 1 < cols)
            {
                row1[x + 1] = b1;
            }

            if (!row2.IsEmpty)
            {
                row2[x] = a2;
                if (x + 1 < cols)
                {
                    row2[x + 1] = b2;
                }
            }
        }
    }

    private static ushort[] BuildLogCurve()
    {
        ushort[] curve = new ushort[LogCurveLength];
        for (int i = 0; i < curve.Length; i++)
        {
            float output = (float)(65535 * (Math.Pow(113.0, (float)i / 4095.0) - 1.0) / 112.0);
            curve[i] = (ushort)Math.Min((int)output, 65535);
        }

        return curve;
    }

    private static int[] BuildUncompanded()
    {
        int[] table = new int[65536];
        for (int v = -32768; v <= 32767; v++)
        {
            int magnitude = Math.Abs(v);
            double cubic = magnitude;
            cubic *= magnitude;
            cubic *= magnitude;
            cubic *= 768;
            cubic /= 255 * 255 * 255;
            magnitude += (int)cubic;
            table[v + 32768] = v < 0 ? -magnitude : magnitude;
        }

        return table;
    }

    // ---- Bits ----

    /// <summary>Reads bits most significant first from a code block. Past its end it reads zeros, which <see cref="Overrun"/> reports.</summary>
    private ref struct BitReader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _pos;
        private ulong _acc;
        private int _count;
        private int _phantom;

        public BitReader(ReadOnlySpan<byte> data)
        {
            _data = data;
            _pos = 0;
            _acc = 0;
            _count = 0;
            _phantom = 0;
        }

        /// <summary>Gets whether more bits were taken than the block holds.</summary>
        public readonly bool Overrun => _phantom > _count;

        private void Refill()
        {
            while (_count <= 32)
            {
                if (_pos + 4 <= _data.Length)
                {
                    _acc = (_acc << 32) | BinaryPrimitives.ReadUInt32BigEndian(_data[_pos..]);
                    _pos += 4;
                }
                else
                {
                    uint word = 0;
                    for (int i = 0; i < 4; i++)
                    {
                        word <<= 8;
                        if (_pos < _data.Length)
                        {
                            word |= _data[_pos++];
                        }
                        else
                        {
                            _phantom += 8;
                        }
                    }

                    _acc = (_acc << 32) | word;
                }

                _count += 32;
            }
        }

        /// <summary>Returns the next <paramref name="n"/> bits (at most 32) without taking them.</summary>
        public uint Peek(int n)
        {
            if (_count < n)
            {
                Refill();
            }

            return (uint)((_acc >> (_count - n)) & ((1UL << n) - 1));
        }

        public void Skip(int n) => _count -= n;

        public uint Take(int n)
        {
            uint bits = Peek(n);
            _count -= n;
            return bits;
        }
    }
}
