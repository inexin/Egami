using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Egami.Formats.JpegXr;

/// <summary>Entropy decoding of the lowpass and highpass bands (T.832's MB_LP, MB_CBPHP and MB_HP_FLEX).</summary>
internal sealed partial class JpegXrPlane
{
    // The two subsampled chroma channels' lowpass values, decoded as one list.
    private readonly int[] _joint = new int[16];

    private static ReadOnlySpan<byte> RunBin => [0, 0, 0, 0, 0, 2, 2, 1, 1, 1, 1, 0, 0, 0, 0, 0];

    private static ReadOnlySpan<byte> RunRemap => [1, 2, 3, 5, 7, 1, 2, 3, 5, 7, 1, 2, 3, 4, 5];

    private static ReadOnlySpan<byte> RunLength => [0, 0, 1, 1, 3, 0, 0, 1, 1, 2, 0, 0, 0, 0, 1];

    // The luma block patterns: further bits, start in PatternValue, and the patterns, by NUM_BLKCBPHP's class.
    private static ReadOnlySpan<byte> PatternBits => [0, 2, 1, 2, 2, 0];

    private static ReadOnlySpan<byte> PatternStart => [0, 4, 2, 8, 12, 1];

    private static ReadOnlySpan<byte> PatternValue => [0, 15, 3, 12, 1, 2, 4, 8, 5, 6, 9, 10, 7, 11, 13, 14];

    private readonly int[] _runs = new int[32];

    private static int DecodeRun(JpegXrBitReader bits, JpegXrContext context, int maxRun) => DecodeRun(bits, ref bits.State, context, maxRun);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int DecodeRun(JpegXrBitReader reader, ref JpegXrBits bits, JpegXrContext context, int maxRun)
    {
        if (maxRun < 5)
        {
            if (maxRun == 1 || Read(reader, ref bits, 1) != 0)
            {
                return 1;
            }

            if (maxRun == 2 || Read(reader, ref bits, 1) != 0)
            {
                return 2;
            }

            return maxRun == 3 || Read(reader, ref bits, 1) != 0 ? 3 : 4;
        }

        int index = context.Run.DecodeFixed(reader, ref bits) + (RunBin[maxRun] * 5);
        int run = RunRemap[index];
        return RunLength[index] != 0 ? run + (int)Read(reader, ref bits, RunLength[index]) : run;
    }

    // Up to 32 bits from a local copy of a reader's state.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Read(JpegXrBitReader reader, ref JpegXrBits bits, int count)
    {
        if (bits.Count < count)
        {
            reader.Refill(ref bits);
        }

        uint value = bits.Top(count);
        bits.Skip(count);
        return value;
    }

    private static int DecodeIndex(JpegXrBitReader bits, JpegXrAdaptiveCode code, int location) => DecodeIndex(bits, ref bits.State, code, location);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int DecodeIndex(JpegXrBitReader reader, ref JpegXrBits bits, JpegXrAdaptiveCode code, int location)
    {
        if (location < 15)
        {
            return code.Decode(reader, ref bits);
        }

        if (location == 15)
        {
            if (Read(reader, ref bits, 1) == 0)
            {
                return 0;
            }

            if (Read(reader, ref bits, 1) == 0)
            {
                return 2;
            }

            return Read(reader, ref bits, 1) != 0 ? 3 : 1;
        }

        return (int)Read(reader, ref bits, 1);
    }

    /// <summary>Reads DECODE_BLOCK into (run, level) pairs in <see cref="_runs"/> and returns their number.</summary>
    private int DecodeBlock(JpegXrBitReader bits, JpegXrContext context, int chroma, int location)
    {
        int[] runs = _runs;
        JpegXrAdaptiveCode[] codes = context.LowpassIndex;
        int first = codes[chroma * 3].Decode(bits);
        int significantRun = first & 1;
        int next = first >> 2;
        int continued = significantRun & next;
        int sign = bits.ReadBit() ? -1 : 0;
        int level = (first & 2) != 0 ? DecodeAbsoluteLevel(bits, context.LowpassLevel[continued]) : 1;
        runs[0] = significantRun != 0 ? 0 : DecodeRun(bits, context, 15 - location);
        runs[1] = (level ^ sign) - sign;
        location += runs[0] + 1;
        int count = 1;

        while (next != 0)
        {
            if (count == 16)
            {
                throw new InvalidDataException("A lowpass block holds more than sixteen coefficients.");
            }

            significantRun = next & 1;
            int run = significantRun != 0 ? 0 : DecodeRun(bits, context, 15 - location);
            location += run + 1;
            int index = DecodeIndex(bits, codes[(chroma * 3) + continued + 1], location);
            next = index >> 1;
            continued &= next;
            sign = bits.ReadBit() ? -1 : 0;
            level = (index & 1) != 0 ? DecodeAbsoluteLevel(bits, context.LowpassLevel[continued]) : 1;
            runs[2 * count] = run;
            runs[(2 * count) + 1] = (level ^ sign) - sign;
            count++;
        }

        return count;
    }

    /// <summary>Reads MB_LP.</summary>
    private void DecodeLowpass(JpegXrBitReader bits, JpegXrContext context)
    {
        bool subsampled = Color is JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422;
        int planes = subsampled ? 2 : Channels;
        int pattern = 0;
        if (subsampled || Color == JpegXrInternalColor.Yuv444)
        {
            int countZero = context.CbpCountZero;
            int countMax = context.CbpCountMax;
            int max = (planes * 4) - 5;
            if (countZero <= 0 || countMax < 0)
            {
                if (bits.ReadBit())
                {
                    pattern = 1;
                    int k = (int)bits.Read(planes - 1);
                    if (k != 0)
                    {
                        pattern = (k * 2) + (int)bits.Read(1);
                    }
                }

                if (countMax < countZero)
                {
                    pattern = max - pattern;
                }
            }
            else
            {
                pattern = (int)bits.Read(planes);
            }

            context.CbpCountMax = Math.Clamp(countMax + 1 - (pattern == max ? 4 : 0), -8, 7);
            context.CbpCountZero = Math.Clamp(countZero + 1 - (pattern == 0 ? 4 : 0), -8, 7);
        }
        else
        {
            for (int c = 0; c < Channels; c++)
            {
                pattern |= (int)bits.Read(1) << c;
            }
        }

        int luma = 0;
        int chroma = 0;
        int modelBits = context.LowpassModel.Bits0;
        JpegXrScan scan = context.LowpassScan;
        int[] runs = _runs;
        for (int plane = 0; plane < planes; plane++)
        {
            bool joint = subsampled && plane != 0;
            if ((pattern & 1) != 0)
            {
                int count = DecodeBlock(bits, context, plane > 0 ? 1 : 0, 1 + (joint ? (Color == JpegXrInternalColor.Yuv420 ? 9 : 1) : 0));
                if (plane == 0)
                {
                    luma += count;
                }
                else
                {
                    chroma += count;
                }

                if (joint)
                {
                    // U and V are coded as one list, alternating.
                    int length = Color == JpegXrInternalColor.Yuv420 ? 6 : 14;
                    int skip = Color == JpegXrInternalColor.Yuv420 ? 1 : 0;
                    Span<int> values = _joint;
                    values.Clear();
                    int index = 0;
                    for (int k = 0; k < count; k++)
                    {
                        index += runs[2 * k];
                        values[index & 15] = runs[(2 * k) + 1];
                        index++;
                    }

                    ReadOnlySpan<byte> remap = [4, 1, 2, 3, 5, 6, 7];
                    for (int k = 0; k < length; k++)
                    {
                        _dc[(k & 1) + 1][remap[skip + (k >> 1)]] = values[k];
                    }
                }
                else
                {
                    int index = 1;
                    int[] target = _dc[plane];
                    for (int k = 0; k < count; k++)
                    {
                        index += runs[2 * k];
                        if (index > 15)
                        {
                            throw new InvalidDataException("A lowpass block's runs pass its last coefficient.");
                        }

                        target[scan.Take(index)] = runs[(2 * k) + 1];
                        index++;
                    }
                }
            }

            if (modelBits != 0)
            {
                if (joint)
                {
                    int last = Color == JpegXrInternalColor.Yuv420 ? 4 : 8;
                    for (int k = 1; k < last; k++)
                    {
                        _dc[1][k] = Refine(bits, _dc[1][k], modelBits);
                        _dc[2][k] = Refine(bits, _dc[2][k], modelBits);
                    }
                }
                else
                {
                    int[] target = _dc[plane];
                    for (int k = 1; k < 16; k++)
                    {
                        target[k] = Refine(bits, target[k], modelBits);
                    }
                }
            }

            modelBits = context.LowpassModel.Bits1;
            pattern >>= 1;
        }

        context.LowpassModel.Update(luma, chroma, 1, Color, Channels);
    }

    /// <summary>Appends a coefficient's fixed length bits (and, for a zero that becomes nonzero, its sign).</summary>
    private static int Refine(JpegXrBitReader bits, int value, int modelBits)
    {
        if (value > 0)
        {
            return (value << modelBits) + (int)bits.Read(modelBits);
        }

        if (value < 0)
        {
            return (value << modelBits) - (int)bits.Read(modelBits);
        }

        return bits.ReadSigned(modelBits);
    }

    /// <summary>Reads MB_CBPHP: each channel's coded block pattern difference.</summary>
    private void DecodeBlockPatterns(JpegXrBitReader bits, JpegXrContext context)
    {
        int planes = Color is JpegXrInternalColor.NComponent or JpegXrInternalColor.YuvK ? Channels : 1;
        for (int plane = 0; plane < planes; plane++)
        {
            int luma = 0;
            int u = 0;
            int v = 0;
            int number = context.BlockPatternCount.Decode(bits);
            int blocks = Expand(bits, number);
            for (int block = 0; block < 4; block++)
            {
                if ((blocks & (1 << block)) == 0)
                {
                    continue;
                }

                int symbol = context.BlockPattern.Decode(bits);
                int kind = symbol + 1;
                int present = 0;
                if (kind >= 6)
                {
                    present = bits.ReadBit() ? 0x10 : bits.ReadBit() ? 0x20 : 0x30;
                    if (kind == 9 && !bits.ReadBit())
                    {
                        kind = bits.ReadBit() ? 10 : 11;
                    }

                    kind -= 6;
                }

                int code = PatternStart[kind];
                if (PatternBits[kind] != 0)
                {
                    code += (int)bits.Read(PatternBits[kind]);
                }

                present += PatternValue[code];
                switch (Color)
                {
                    case JpegXrInternalColor.Yuv444:
                        luma |= (present & 15) << (block * 4);
                        if ((present & 0x10) != 0)
                        {
                            u |= DecodeChromaPattern(bits, context) << (block * 4);
                        }

                        if ((present & 0x20) != 0)
                        {
                            v |= DecodeChromaPattern(bits, context) << (block * 4);
                        }

                        break;

                    case JpegXrInternalColor.Yuv420:
                        luma |= (present & 15) << (block * 4);
                        u |= ((present >> 4) & 1) << block;
                        v |= ((present >> 5) & 1) << block;
                        break;

                    case JpegXrInternalColor.Yuv422:
                        luma |= (present & 15) << (block * 4);
                        int shift = block < 2 ? block : block + 2;
                        if ((present & 0x10) != 0)
                        {
                            u |= (bits.ReadBit() ? 1 : bits.ReadBit() ? 4 : 5) << shift;
                        }

                        if ((present & 0x20) != 0)
                        {
                            v |= (bits.ReadBit() ? 1 : bits.ReadBit() ? 4 : 5) << shift;
                        }

                        break;

                    default:
                        luma |= present << (block * 4);
                        break;
                }
            }

            _cbpDifference[plane] = luma;
            if (Color is JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422 or JpegXrInternalColor.Yuv444)
            {
                _cbpDifference[1] = u;
                _cbpDifference[2] = v;
            }
        }
    }

    /// <summary>Turns a count class (none, one, two, three or all four set) into a pattern, reading which.</summary>
    private static int Expand(JpegXrBitReader bits, int count)
    {
        switch (count)
        {
            case 1:
                return 1 << (int)bits.Read(2);
            case 2:
                int which = (int)bits.Read(2);
                if (which == 0)
                {
                    return 3;
                }

                if (which == 1)
                {
                    return 5;
                }

                ReadOnlySpan<byte> pairs = [6, 9, 10, 12];
                return pairs[(which * 2) + (int)bits.Read(1) - 4];
            case 3:
                return 0xF ^ (1 << (int)bits.Read(2));
            case 4:
                return 0xF;
            default:
                return 0;
        }
    }

    /// <summary>Reads NUM_CH_BLKCBPHP and its refinement: which of a chroma 4x4's blocks are coded.</summary>
    private static int DecodeChromaPattern(JpegXrBitReader bits, JpegXrContext context)
    {
        // The symbols of this code are one, two, three and four blocks.
        int count = context.ChromaPattern.DecodeFixed(bits) switch { 0 => 1, 1 => 2, 2 => 3, _ => 4 };
        return Expand(bits, count);
    }

    /// <summary>Reads MB_HP_FLEX for every block of the macroblock into the current row, dequantized.</summary>
    private void DecodeHighpass(JpegXrBitReader bits, JpegXrBitReader? flexbits, JpegXrContext context, int mbX, JpegXrTileSteps steps)
    {
        bool subsampled = Color is JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422;
        int planes = subsampled ? 1 : Channels;
        int blocks = Color == JpegXrInternalColor.Yuv420 ? 6 : Color == JpegXrInternalColor.Yuv422 ? 8 : 4;
        int modelBits = context.HighpassModel.Bits0;
        JpegXrScan scan = _orientation == 1 ? context.VerticalScan : context.HorizontalScan;
        int luma = 0;
        int chroma = 0;
        int[] quantizer = steps.Highpass[_qpHighpass];
        // Spatial order interleaves the flexbits with what follows, so unwanted ones are still read, onto a copy.
        bool refine = _plane.Bands == 0 && flexbits is not null && (_keep == 0 || _discard is not null);
        for (int plane = 0; plane < planes; plane++)
        {
            long pattern = _cbp[plane];
            if (Color == JpegXrInternalColor.Yuv420)
            {
                pattern += ((long)_cbp[1] << 16) + ((long)_cbp[2] << 20);
            }
            else if (Color == JpegXrInternalColor.Yuv422)
            {
                pattern += ((long)_cbp[1] << 16) + ((long)_cbp[2] << 24);
            }

            bool isChroma = plane > 0;
            for (int block = 0; block < blocks; block++)
            {
                int channel = plane;
                if (planes == 1 && block > 3)
                {
                    channel = Color == JpegXrInternalColor.Yuv420 ? block - 3 : (block / 2) - 1;
                }

                int step = quantizer[channel];
                int[] row = Current[channel];
                int origin = (mbX + 1) * BlockSize(channel);
                for (int sub = 0; sub < 4; sub++, pattern >>= 1)
                {
                    int at = origin;
                    if (block < 4 || !subsampled)
                    {
                        at += BlockOffset[(block * 4) + sub];
                    }
                    else if (Color == JpegXrInternalColor.Yuv420)
                    {
                        at += BlockOffset420[sub];
                    }
                    else
                    {
                        at += ((block & 1) * 32) + BlockOffset422[sub];
                    }

                    Span<int> target = row.AsSpan(at, 16);
                    int count = 0;
                    if ((pattern & 1) != 0)
                    {
                        count = DecodeHighpassBlock(bits, context, isChroma ? 1 : 0, step << modelBits, target, scan);
                    }

                    int flex = refine ? modelBits - context.TrimFlexbits : 0;
                    if (flex > 0)
                    {
                        Span<int> refined = target;
                        if (_discard is not null)
                        {
                            target.CopyTo(_discard);
                            refined = _discard;
                        }

                        RefineBlock(flexbits!, refined, flex, step << context.TrimFlexbits);
                    }

                    if (isChroma)
                    {
                        chroma += count;
                    }
                    else
                    {
                        luma += count;
                    }
                }

                if (block == 3)
                {
                    modelBits = context.HighpassModel.Bits1;
                    isChroma = true;
                }
            }
        }

        context.HighpassModel.Update(luma, chroma, 2, Color, Channels);
    }

    // Appends the flexbits of a block's fifteen highpass coefficients: to one that is not zero a magnitude with its sign, and
    // to a zero one a magnitude and, when that is not zero, a sign. Without branches on the coefficients, which are unpredictable.
    private static void RefineBlock(JpegXrBitReader reader, Span<int> block, int flex, int step)
    {
        JpegXrBits bits = reader.State;
        ref int first = ref MemoryMarshal.GetReference(block[..16]);
        ReadOnlySpan<byte> positions = CoefficientPosition[..16];
        for (int k = 1; k < 16; k++)
        {
            if (bits.Count <= flex)
            {
                reader.Refill(ref bits);
            }

            ref int value = ref Unsafe.Add(ref first, positions[k]);
            int held = value;
            int nonzero = (held | -held) >> 31;
            int magnitude = (int)bits.Top(flex);

            // All ones for a value to take away: by the coefficient's sign, or for a zero one by the bit after the magnitude.
            int negative = (held >> 31) | (~nonzero & (int)((long)(bits.Cache << flex) >> 63));
            value = held + (step * ((magnitude ^ negative) - negative));
            bits.Skip(flex + (~nonzero & ((magnitude | -magnitude) >>> 31)));
        }

        reader.State = bits;
    }

    private static int DecodeHighpassBlock(JpegXrBitReader reader, JpegXrContext context, int chroma, int step, Span<int> block, JpegXrScan scan)
    {
        JpegXrBits bits = reader.State;
        JpegXrAdaptiveCode[] codes = context.HighpassIndex;
        int first = codes[chroma * 3].Decode(reader, ref bits);
        int significantRun = first & 1;
        int next = first >> 2;
        int continued = significantRun & next;
        int sign = -(int)Read(reader, ref bits, 1);
        int level = (step ^ sign) - sign;
        if ((first & 2) != 0)
        {
            reader.State = bits;
            level *= DecodeAbsoluteLevel(reader, context.HighpassLevel[continued]);
            bits = reader.State;
        }

        int location = 1;
        if (significantRun == 0)
        {
            location += DecodeRun(reader, ref bits, context, 15 - location);
        }

        location &= 15;
        block[scan.Take(location)] = level;
        location = (location + 1) & 15;
        int count = 1;
        while (next != 0)
        {
            if ((next & 1) == 0)
            {
                location += DecodeRun(reader, ref bits, context, 15 - location);
                if (location >= 16)
                {
                    throw new InvalidDataException("A highpass block's runs pass its last coefficient.");
                }
            }

            int index = DecodeIndex(reader, ref bits, codes[(chroma * 3) + continued + 1], location + 1);
            next = index >> 1;
            continued &= next;
            sign = -(int)Read(reader, ref bits, 1);
            level = (step ^ sign) - sign;
            if ((index & 1) != 0)
            {
                reader.State = bits;
                level *= DecodeAbsoluteLevel(reader, context.HighpassLevel[continued]);
                bits = reader.State;
            }

            block[scan.Take(location)] = level;
            location = (location + 1) & 15;
            if (++count > 16)
            {
                throw new InvalidDataException("A highpass block holds more than sixteen coefficients.");
            }
        }

        reader.State = bits;
        return count;
    }
}
