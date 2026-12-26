using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Egami.Formats.JpegXr;

/// <summary>
/// Output formatting (T.832 clause 9.10): the color conversion, bias, scaling and clipping that make a row of output samples,
/// and their packing into pixels. Where the specification and jxrlib differ, jxrlib is followed.
/// </summary>
internal sealed partial class JpegXrDecoder
{
    /// <summary>Returns the number of color channels a codestream's output has.</summary>
    public static int ColorChannels(JpegXrImageHeader header) => header.OutputColor switch
    {
        JpegXrOutputColor.YOnly => 1,
        JpegXrOutputColor.Cmyk or JpegXrOutputColor.CmykDirect or JpegXrOutputColor.Rgbe => 4,
        JpegXrOutputColor.NComponent => header.Primary.Channels,
        _ => 3,
    };

    /// <summary>
    /// Writes the output samples of row <paramref name="y"/> of the window, channel after channel and then alpha: integers as the output depth
    /// holds them, floating-point ones as their bits.
    /// </summary>
    public void ReadValues(int y, Span<int> values, CancellationToken cancellationToken)
    {
        int coded = _top + y;
        int mbRow = coded / _samples;
        while (_heldRow < mbRow)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DecodeNext();
        }

        if (_scale > 1)
        {
            ReducedValues((coded % _samples * _lineWidth) + _left, values);
        }
        else
        {
            FullValues((coded % 16 * _lineWidth) + _left, values);
        }

        if (HasAlpha && _alphaImage is not null)
        {
            _alphaImage.ReadValues(y, values.Slice(Channels * _width, _width), cancellationToken);
            Truncated |= _alphaImage.Truncated;
        }
    }

    // The samples of one line, from the column at "at", at full size.
    private void FullValues(int at, Span<int> values)
    {
        int width = _width;
        int stride = _samples * _lineWidth;
        ReadOnlySpan<int> lines = _lines;
        int shift = _primary.Scaled ? 3 : 0;
        JpegXrOutputColor color = _header.OutputColor;
        int bias = Bias(shift);

        switch (color)
        {
            case JpegXrOutputColor.Rgb or JpegXrOutputColor.Rgbe:
                {
                    ReadOnlySpan<int> luma = lines.Slice(at, width);
                    bool gray = _primary.Color == JpegXrInternalColor.YOnly;
                    ReadOnlySpan<int> u = gray ? default : lines.Slice(stride + at, width);
                    ReadOnlySpan<int> v = gray ? default : lines.Slice((2 * stride) + at, width);
                    Span<int> red = values[..width];
                    Span<int> green = values.Slice(width, width);
                    Span<int> blue = values.Slice(2 * width, width);
                    for (int x = gray ? 0 : YCoCgToRgb(luma, u, v, bias, red, green, blue); x < width; x++)
                    {
                        int g = luma[x] + bias;
                        int r = g;
                        int b = g;
                        if (!gray)
                        {
                            r = -u[x];
                            b = v[x];
                            g -= r >> 1;
                            r -= ((b + 1) >> 1) - g;
                            b += r;
                        }

                        red[x] = r;
                        green[x] = g;
                        blue[x] = b;
                    }

                    break;
                }

            case JpegXrOutputColor.Cmyk:
                {
                    // The bias splits between the three inks and black, which also takes the rounding.
                    int inks = _header.Depth switch
                    {
                        JpegXrOutputDepth.Bd8 => 128 << shift,
                        JpegXrOutputDepth.Bd16 => (32768 >> _header.Primary.Shift) << shift,
                        _ => 0,
                    };
                    int black = bias - inks;
                    for (int x = 0; x < width; x++)
                    {
                        int m = -lines[at + x] + inks;
                        int c = lines[stride + at + x];
                        int yellow = -lines[(2 * stride) + at + x];
                        int k = lines[(3 * stride) + at + x] + black;
                        k -= (m + 1) >> 1;
                        m -= (c >> 1) - k;
                        c -= ((yellow + 1) >> 1) - m;
                        yellow += c;
                        values[x] = c;
                        values[width + x] = m;
                        values[(2 * width) + x] = yellow;
                        values[(3 * width) + x] = k;
                    }

                    break;
                }

            default:
                {
                    // Channels as coded; CMYKDIRECT codes black first. A color output of a gray image has neutral chroma.
                    for (int c = 0; c < Channels; c++)
                    {
                        int plane = color == JpegXrOutputColor.CmykDirect ? (c + 1) & 3 : c;
                        Span<int> target = values.Slice(c * width, width);
                        if (plane < _primary.Channels)
                        {
                            ReadOnlySpan<int> source = lines.Slice((plane * stride) + at, width);
                            for (int x = 0; x < width; x++)
                            {
                                target[x] = source[x] + bias;
                            }
                        }
                        else
                        {
                            target.Fill(bias);
                        }
                    }

                    break;
                }
        }

        if (color == JpegXrOutputColor.Rgbe)
        {
            SharedExponent(values, _width, shift);
        }
        else
        {
            for (int c = 0; c < Channels; c++)
            {
                Scale(values.Slice(c * width, width), shift, c == 1);
            }

            SwapPacked(values);
        }

        if (!HasAlpha || _alphaImage is not null)
        {
            return;
        }

        // Interleaved alpha takes the image's scaling, whatever its own plane header says: jxrlib's encoder scales it so and
        // writes SCALED_FLAG false for a lossless alpha beside a scaled image. jxrlib also rounds it half up, unlike the color.
        int half = shift == 0 ? 0 : 1 << (shift - 1);
        int alphaBias = _header.Depth switch
        {
            JpegXrOutputDepth.Bd8 => (128 << shift) + half,
            JpegXrOutputDepth.Bd16 => (1 << (shift + 15)) + half,
            _ => half,
        };
        Span<int> alpha = values.Slice(Channels * width, width);
        ReadOnlySpan<int> coverage = lines.Slice((_primary.Channels * stride) + at, width);
        for (int x = 0; x < width; x++)
        {
            alpha[x] = coverage[x] + alphaBias;
        }

        Scale(alpha, shift, false);
    }

    // The color transform on whole vectors; returns how many samples it took.
    private static int YCoCgToRgb(ReadOnlySpan<int> luma, ReadOnlySpan<int> u, ReadOnlySpan<int> v, int bias, Span<int> red, Span<int> green, Span<int> blue)
    {
        int x = 0;
        Vector<int> offset = new(bias);
        for (; x <= luma.Length - Vector<int>.Count; x += Vector<int>.Count)
        {
            Vector<int> g = new Vector<int>(luma[x..]) + offset;
            Vector<int> r = -new Vector<int>(u[x..]);
            Vector<int> b = new(v[x..]);
            g -= Vector.ShiftRightArithmetic(r, 1);
            r -= Vector.ShiftRightArithmetic(b + Vector<int>.One, 1) - g;
            b += r;
            r.CopyTo(red[x..]);
            g.CopyTo(green[x..]);
            b.CopyTo(blue[x..]);
        }

        return x;
    }

    // The samples of a quarter or sixteenth size line, which jxrlib makes from the lowpass coefficients as its thumbnails: a
    // multiplier stands for the transform and overlap that are not run, and the result is cut off, not rounded. The middle
    // value is added as at full size, where jxrlib's thumbnails differ for CMYK and for sixteen bit samples with SHIFT_BITS.
    private void ReducedValues(int at, Span<int> values)
    {
        int width = _width;
        int stride = _samples * _lineWidth;
        ReadOnlySpan<int> lines = _lines;
        int factor = _scale >= 16
            ? _header.Overlap switch { 0 => 16, 1 => 23, _ => 34 }
            : _header.Overlap == 0 ? 64 : 93;
        int down = 8 + (_primary.Scaled ? 3 : 0);
        bool subsampled = _primary.Color is JpegXrInternalColor.Yuv420 or JpegXrInternalColor.Yuv422;
        int chromaDown = down - (_primary.Scaled && _scale >= 16 ? (subsampled ? 2 : 1) : 0);
        JpegXrOutputColor color = _header.OutputColor;
        int middle = _header.Depth switch
        {
            JpegXrOutputDepth.Bd8 => color == JpegXrOutputColor.Rgbe ? 0 : 128,
            JpegXrOutputDepth.Bd16 => 32768 >> _header.Primary.Shift,
            JpegXrOutputDepth.Bd5 => 16,
            JpegXrOutputDepth.Bd565 => 32,
            JpegXrOutputDepth.Bd10 => 512,
            _ => 0,
        };

        switch (color)
        {
            case JpegXrOutputColor.Rgb or JpegXrOutputColor.Rgbe:
                {
                    int offset = (middle << down) / factor;
                    bool gray = _primary.Color == JpegXrInternalColor.YOnly;
                    for (int x = 0; x < width; x++)
                    {
                        int g = ((lines[at + x] + offset) * factor) >> down;
                        int r = g;
                        int b = g;
                        if (!gray)
                        {
                            // For RGBE alone jxrlib negates after the shift, which rounds the other way.
                            r = color == JpegXrOutputColor.Rgbe
                                ? -((lines[stride + at + x] * factor) >> chromaDown)
                                : -(lines[stride + at + x] * factor) >> chromaDown;
                            b = (lines[(2 * stride) + at + x] * factor) >> chromaDown;
                            g -= r >> 1;
                            r -= ((b + 1) >> 1) - g;
                            b += r;
                        }

                        values[x] = r;
                        values[width + x] = g;
                        values[(2 * width) + x] = b;
                    }

                    break;
                }

            case JpegXrOutputColor.Cmyk:
                {
                    int offset = (middle << down) / factor;
                    for (int x = 0; x < width; x++)
                    {
                        int m = ((offset - lines[at + x]) * factor) >> down;
                        int c = (lines[stride + at + x] * factor) >> chromaDown;
                        int yellow = -(lines[(2 * stride) + at + x] * factor) >> chromaDown;
                        int k = (lines[(3 * stride) + at + x] * factor) >> chromaDown;
                        k -= (m + 1) >> 1;
                        m -= (c >> 1) - k;
                        c -= ((yellow + 1) >> 1) - m;
                        yellow += c;
                        values[x] = c;
                        values[width + x] = m;
                        values[(2 * width) + x] = yellow;
                        values[(3 * width) + x] = k;
                    }

                    break;
                }

            default:
                {
                    int offset = (middle << down) / factor;
                    for (int c = 0; c < Channels; c++)
                    {
                        int plane = color == JpegXrOutputColor.CmykDirect ? (c + 1) & 3 : c;
                        Span<int> target = values.Slice(c * width, width);
                        ReadOnlySpan<int> source = plane < _primary.Channels ? lines.Slice((plane * stride) + at, width) : default;
                        for (int x = 0; x < width; x++)
                        {
                            int value = source.IsEmpty ? 0 : source[x];
                            target[x] = _header.Depth is JpegXrOutputDepth.Bd1White1 or JpegXrOutputDepth.Bd1Black1
                                ? (value > 0 ? 1 : 0)
                                : ((value + offset) * factor) >> down;
                        }
                    }

                    break;
                }
        }

        if (color == JpegXrOutputColor.Rgbe)
        {
            SharedExponent(values, _width, 0);
        }
        else
        {
            for (int c = 0; c < Channels; c++)
            {
                Span<int> channel = values.Slice(c * width, width);
                if (color == JpegXrOutputColor.Cmyk && _header.Depth == JpegXrOutputDepth.Bd16S)
                {
                    // Unlike at full size, jxrlib clips these.
                    Clip(channel, 0, _header.Primary.Shift, short.MinValue, short.MaxValue);
                }
                else
                {
                    Scale(channel, 0, c == 1);
                }
            }

            SwapPacked(values);
        }

        if (!HasAlpha || _alphaImage is not null)
        {
            return;
        }

        // Interleaved alpha's middle is not divided by SHIFT_BITS, at full size either.
        int alphaMiddle = _header.Depth switch
        {
            JpegXrOutputDepth.Bd8 => 128,
            JpegXrOutputDepth.Bd16 => 32768,
            _ => 0,
        };
        int alphaOffset = (alphaMiddle << down) / factor;
        Span<int> alpha = values.Slice(Channels * width, width);
        ReadOnlySpan<int> coverage = lines.Slice((_primary.Channels * stride) + at, width);
        for (int x = 0; x < width; x++)
        {
            alpha[x] = ((coverage[x] + alphaOffset) * factor) >> down;
        }

        if (_header.Depth == JpegXrOutputDepth.Bd16S)
        {
            Clip(alpha, 0, _header.Primary.Shift, short.MinValue, short.MaxValue);
        }
        else
        {
            Scale(alpha, 0, false);
        }
    }

    // Turns three floats' fixed point values into shared exponent samples.
    internal static void SharedExponent(Span<int> values, int width, int shift)
    {
        for (int x = 0; x < width; x++)
        {
            (int r, int er) = Rgbe(values[x] >> shift);
            (int g, int eg) = Rgbe(values[width + x] >> shift);
            (int b, int eb) = Rgbe(values[(2 * width) + x] >> shift);
            int e = Math.Max(Math.Max(er, eg), eb);

            // The exponents can differ by more than a shift count holds; 31 already leaves nothing of a mantissa.
            values[x] = (byte)(e > er ? ((r * 2) + 1) >> Math.Min(e - er + 1, 31) : r);
            values[width + x] = (byte)(e > eg ? ((g * 2) + 1) >> Math.Min(e - eg + 1, 31) : g);
            values[(2 * width) + x] = (byte)(e > eb ? ((b * 2) + 1) >> Math.Min(e - eb + 1, 31) : b);
            values[(3 * width) + x] = e;
        }
    }

    // Packed red and blue are stored swapped unless RED_BLUE_NOT_SWAPPED_FLAG says otherwise.
    private void SwapPacked(Span<int> values)
    {
        if (_header.Depth is JpegXrOutputDepth.Bd5 or JpegXrOutputDepth.Bd565 or JpegXrOutputDepth.Bd10
            && _header.OutputColor == JpegXrOutputColor.Rgb && !_header.RedBlueSwapped)
        {
            Span<int> red = values[.._width];
            Span<int> blue = values.Slice(2 * _width, _width);
            int x = 0;
            for (; x <= red.Length - Vector<int>.Count; x += Vector<int>.Count)
            {
                Vector<int> held = new(red[x..]);
                new Vector<int>(blue[x..]).CopyTo(red[x..]);
                held.CopyTo(blue[x..]);
            }

            for (; x < red.Length; x++)
            {
                (red[x], blue[x]) = (blue[x], red[x]);
            }
        }
    }

    // The middle of the sample range, and the rounding of the scaled arithmetic's three extra bits.
    private int Bias(int shift)
    {
        int round = shift == 0 ? 0 : (1 << (shift - 1)) - 1;
        return _header.Depth switch
        {
            JpegXrOutputDepth.Bd8 => _header.OutputColor == JpegXrOutputColor.Rgbe ? round : (128 << shift) + round,
            JpegXrOutputDepth.Bd16 => (((1 << 15) >> _header.Primary.Shift) << shift) + (shift == 0 ? 0 : 1 << (shift - 1)),
            JpegXrOutputDepth.Bd5 => (16 << shift) + round,
            JpegXrOutputDepth.Bd565 => (32 << shift) + round,
            JpegXrOutputDepth.Bd10 => (512 << shift) + round,
            JpegXrOutputDepth.Bd1White1 or JpegXrOutputDepth.Bd1Black1 => 0,
            _ => round,
        };
    }

    // Takes biased samples to the output depth.
    private void Scale(Span<int> values, int shift, bool green)
    {
        int length = _header.Primary.Shift;
        switch (_header.Depth)
        {
            case JpegXrOutputDepth.Bd8:
                Clip(values, shift, 0, 0, 255);
                break;
            case JpegXrOutputDepth.Bd16:
                Clip(values, shift, length, 0, 65535);
                break;
            case JpegXrOutputDepth.Bd16S:
                if (_header.OutputColor == JpegXrOutputColor.Cmyk)
                {
                    // jxrlib does not clip these: they wrap.
                    for (int x = 0; x < values.Length; x++)
                    {
                        values[x] = (short)((values[x] >> shift) << length);
                    }
                }
                else
                {
                    Clip(values, shift, length, short.MinValue, short.MaxValue);
                }

                break;
            case JpegXrOutputDepth.Bd32S:
                Clip(values, shift, length, int.MinValue, int.MaxValue);
                break;
            case JpegXrOutputDepth.Bd16F:
                // The sign and magnitude of a half, from two's complement.
                for (int x = Halves(values, shift); x < values.Length; x++)
                {
                    int value = values[x] >> shift;
                    int sign = value >> 31;
                    values[x] = (ushort)(((value & 0x7FFF) ^ sign) - sign);
                }

                break;
            case JpegXrOutputDepth.Bd32F:
                for (int x = FloatBitsVectors(values, shift, _header.Primary.ExponentBias, length); x < values.Length; x++)
                {
                    values[x] = FloatBits(values[x] >> shift, _header.Primary.ExponentBias, length);
                }

                break;
            case JpegXrOutputDepth.Bd5:
                Clip(values, shift, 0, 0, 31);
                break;
            case JpegXrOutputDepth.Bd565:
                Clip(values, green ? shift : shift + 1, 0, 0, green ? 63 : 31);
                break;
            case JpegXrOutputDepth.Bd10:
                Clip(values, shift, 0, 0, 1023);
                break;
            default:
                int threshold = shift == 0 ? 1 : 1 << (shift - 1);
                for (int x = 0; x < values.Length; x++)
                {
                    values[x] = values[x] >= threshold ? 1 : 0;
                }

                break;
        }
    }

    // FloatBits on whole vectors; returns how many samples it took. A vector with a value below the smallest normal mantissa,
    // which has to be shifted up, is done one value at a time.
    internal static int FloatBitsVectors(Span<int> values, int shift, int exponentBias, int length)
    {
        int x = 0;
        Vector<int> fraction = new((1 << length) - 1);
        Vector<int> rebias = new(127 - exponentBias);
        Vector<int> signBit = new(int.MinValue);
        for (; x <= values.Length - Vector<int>.Count; x += Vector<int>.Count)
        {
            Vector<int> value = Vector.ShiftRightArithmetic(new Vector<int>(values[x..]), shift);
            Vector<int> sign = Vector.ShiftRightArithmetic(value, 31);
            Vector<int> magnitude = (value ^ sign) - sign;
            Vector<int> exponent = Vector.ShiftRightLogical(magnitude, length);
            Vector<int> zero = Vector.Equals(magnitude, Vector<int>.Zero);
            if (Vector.EqualsAny(Vector.ConditionalSelect(zero, Vector<int>.One, exponent), Vector<int>.Zero))
            {
                for (int i = x; i < x + Vector<int>.Count; i++)
                {
                    values[i] = FloatBits(values[i] >> shift, exponentBias, length);
                }

                continue;
            }

            Vector<int> bits = (sign & signBit) | Vector.ShiftLeft(exponent + rebias, 23) | Vector.ShiftLeft(magnitude & fraction, 23 - length);
            Vector.AndNot(bits, zero).CopyTo(values[x..]);
        }

        return x;
    }

    // The same on whole vectors; returns how many samples it took.
    private static int Halves(Span<int> values, int shift)
    {
        int x = 0;
        Vector<int> magnitude = new(0x7FFF);
        Vector<int> half = new(0xFFFF);
        for (; x <= values.Length - Vector<int>.Count; x += Vector<int>.Count)
        {
            Vector<int> value = Vector.ShiftRightArithmetic(new Vector<int>(values[x..]), shift);
            Vector<int> sign = Vector.ShiftRightArithmetic(value, 31);
            ((((value & magnitude) ^ sign) - sign) & half).CopyTo(values[x..]);
        }

        return x;
    }

    private static void Clip(Span<int> values, int shift, int length, int low, int high)
    {
        int x = 0;
        Vector<int> least = new(low);
        Vector<int> most = new(high);
        for (; x <= values.Length - Vector<int>.Count; x += Vector<int>.Count)
        {
            Vector<int> value = Vector.ShiftLeft(Vector.ShiftRightArithmetic(new Vector<int>(values[x..]), shift), length);
            Vector.Min(Vector.Max(value, least), most).CopyTo(values[x..]);
        }

        for (; x < values.Length; x++)
        {
            values[x] = Math.Clamp((values[x] >> shift) << length, low, high);
        }
    }

    // A float's shared-exponent mantissa and exponent.
    private static (int Mantissa, int Exponent) Rgbe(int value)
    {
        if (value <= 0)
        {
            return (0, 0);
        }

        return (value >> 7) > 1 ? ((value & 0x7F) | 0x80, (byte)(value >> 7)) : ((byte)value, 1);
    }

    // The bits of the float a BD32F sample stands for: an exponent biased by EXP_BIAS over a LEN_MANTISSA bit mantissa.
    internal static int FloatBits(int value, int exponentBias, int length)
    {
        int one = 1 << length;
        int sign = value >> 31;
        int magnitude = (value ^ sign) - sign;
        int exponent = (int)((uint)magnitude >> length);
        int mantissa = (magnitude & (one - 1)) | one;
        if (exponent == 0)
        {
            mantissa ^= one;
            exponent = 1;
        }

        exponent += 127 - exponentBias;
        while (mantissa < one && exponent > 1 && mantissa > 0)
        {
            exponent--;
            mantissa <<= 1;
        }

        if (mantissa < one)
        {
            exponent = 0;
        }
        else
        {
            mantissa ^= one;
        }

        return (sign & int.MinValue) | (exponent << 23) | (mantissa << (23 - length));
    }

    // Puts a row of samples into pixels.
    private void Pack(Span<int> values, Span<byte> row)
    {
        int width = _width;
        bool ycc = !_raw && _header.OutputColor is JpegXrOutputColor.Yuv420 or JpegXrOutputColor.Yuv422 or JpegXrOutputColor.Yuv444;
        if (ycc)
        {
            ToRgb(values);
        }
        else if (_header.Depth == JpegXrOutputDepth.Bd10 && _natural is JpegXrNatural.Rgb16 or JpegXrNatural.Rgba16)
        {
            // Ten bit luma and chroma, spread over sixteen.
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = ((values[i] * 65535) + 511) / 1023;
            }
        }

        ReadOnlySpan<int> first = values[..width];
        switch (_natural)
        {
            case JpegXrNatural.Gray8:
                int white = _header.Depth is JpegXrOutputDepth.Bd1White1 or JpegXrOutputDepth.Bd1Black1 ? 255 : 1;
                for (int x = GrayBytes(first, row, white); x < width; x++)
                {
                    row[x] = (byte)(first[x] * white);
                }

                break;

            case JpegXrNatural.Gray16:
                Span<ushort> gray = MemoryMarshal.Cast<byte, ushort>(row);
                for (int x = GrayWords(first, gray); x < width; x++)
                {
                    gray[x] = (ushort)first[x];
                }

                break;

            case JpegXrNatural.GrayF32:
                ToFloatBits(values[..width]);
                MemoryMarshal.AsBytes(first).CopyTo(row);
                break;

            case JpegXrNatural.Bgr555 or JpegXrNatural.Bgr565:
                Span<ushort> words = MemoryMarshal.Cast<byte, ushort>(row);
                int redAt = _natural == JpegXrNatural.Bgr555 ? 10 : 11;
                for (int x = PackedWords(values, words, redAt); x < width; x++)
                {
                    words[x] = (ushort)((first[x] << redAt) | (values[width + x] << 5) | values[(2 * width) + x]);
                }

                break;

            case JpegXrNatural.Rgb10A2:
                Span<uint> packed = MemoryMarshal.Cast<byte, uint>(row);
                for (int x = PackedTens(values, packed); x < width; x++)
                {
                    packed[x] = (uint)(first[x] | (values[width + x] << 10) | (values[(2 * width) + x] << 20)) | 0xC000_0000u;
                }

                break;

            case JpegXrNatural.Rgb8:
                Rgb(values, row);
                break;

            case JpegXrNatural.Rgba8:
                ReadOnlySpan<int> coverage = HasAlpha ? values.Slice(Channels * width, width) : default;
                Span<uint> pixels = MemoryMarshal.Cast<byte, uint>(row)[..width];
                for (int x = 0; x < pixels.Length; x++)
                {
                    uint alpha = coverage.IsEmpty ? 255u : (byte)coverage[x];
                    pixels[x] = Rgb(values, x) | (alpha << 24);
                }

                break;

            case JpegXrNatural.Cmyk8:
                Bytes(values, row, 4, 4);
                break;

            case JpegXrNatural.Rgb16:
                Words(values, row, 3, 3, 0);
                break;

            case JpegXrNatural.Rgba16:
                Words(values, row, 4, 3, 65535);
                break;

            case JpegXrNatural.RgbaF16:
                // The samples are already halves; 0x3C00 is one.
                Words(values, row, 4, 3, 0x3C00);
                break;

            case JpegXrNatural.Cmyk16:
                Words(values, row, 4, 4, 0);
                break;

            default:
                Floats(values, row, _natural == JpegXrNatural.RgbaF32 ? 4 : 3);
                break;
        }
    }

    // The first three channels of one pixel as the low bytes of a little-endian word.
    private uint Rgb(ReadOnlySpan<int> values, int x) => (byte)values[x] | ((uint)(byte)values[_width + x] << 8) | ((uint)(byte)values[(2 * _width) + x] << 16);

    // Three bytes to a pixel, written four at a time: the fourth is the next pixel's to overwrite.
    private void Rgb(ReadOnlySpan<int> values, Span<byte> row)
    {
        int width = _width;
        for (int x = RgbVectors(values, row); x < width - 1; x++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(row[(x * 3)..], Rgb(values, x));
        }

        uint last = Rgb(values, width - 1);
        Span<byte> end = row.Slice((width - 1) * 3, 3);
        (end[0], end[1], end[2]) = ((byte)last, (byte)(last >> 8), (byte)(last >> 16));
    }

    // Four pixels at a time: twelve bytes of a vector's sixteen, the rest the next four's to overwrite. Returns how many
    // pixels it took.
    private int RgbVectors(ReadOnlySpan<int> values, Span<byte> row)
    {
        if (!Vector128.IsHardwareAccelerated || !BitConverter.IsLittleEndian)
        {
            return 0;
        }

        int width = _width;
        ref int red = ref MemoryMarshal.GetReference(values[..width]);
        ref int green = ref MemoryMarshal.GetReference(values.Slice(width, width));
        ref int blue = ref MemoryMarshal.GetReference(values.Slice(2 * width, width));
        ref byte to = ref MemoryMarshal.GetReference(row[..(3 * width)]);
        Vector128<int> low = Vector128.Create(255);
        int x = 0;
        for (; x <= width - 6; x += 4)
        {
            Vector128<int> pixels = (Vector128.LoadUnsafe(ref red, (nuint)x) & low)
                | ((Vector128.LoadUnsafe(ref green, (nuint)x) & low) << 8)
                | ((Vector128.LoadUnsafe(ref blue, (nuint)x) & low) << 16);
            Vector128.Shuffle(pixels.AsByte(), Vector128.Create((byte)0, 1, 2, 4, 5, 6, 8, 9, 10, 12, 13, 14, 3, 7, 11, 15))
                .StoreUnsafe(ref to, (nuint)(3 * x));
        }

        return x;
    }

    // The packings below work on whole vectors and return how many pixels they took.
    private static int GrayBytes(ReadOnlySpan<int> values, Span<byte> row, int white)
    {
        int x = 0;
        int step = Vector<byte>.Count;
        for (; x <= values.Length - step; x += step)
        {
            Vector<uint> first = (new Vector<int>(values[x..]) * white).As<int, uint>();
            Vector<uint> second = (new Vector<int>(values[(x + Vector<int>.Count)..]) * white).As<int, uint>();
            Vector<uint> third = (new Vector<int>(values[(x + (2 * Vector<int>.Count))..]) * white).As<int, uint>();
            Vector<uint> fourth = (new Vector<int>(values[(x + (3 * Vector<int>.Count))..]) * white).As<int, uint>();
            Vector.Narrow(Vector.Narrow(first, second), Vector.Narrow(third, fourth)).CopyTo(row[x..]);
        }

        return x;
    }

    private static int GrayWords(ReadOnlySpan<int> values, Span<ushort> row)
    {
        int x = 0;
        for (; x <= values.Length - Vector<ushort>.Count; x += Vector<ushort>.Count)
        {
            Vector<uint> first = new Vector<int>(values[x..]).As<int, uint>();
            Vector<uint> second = new Vector<int>(values[(x + Vector<int>.Count)..]).As<int, uint>();
            Vector.Narrow(first, second).CopyTo(row[x..]);
        }

        return x;
    }

    // 5 bits of blue, 5 or 6 of green and 5 of red, each already within its bits.
    private int PackedWords(ReadOnlySpan<int> values, Span<ushort> row, int redAt)
    {
        int width = _width;
        int x = 0;
        for (; x <= width - Vector<ushort>.Count; x += Vector<ushort>.Count)
        {
            Vector.Narrow(Word(values, x, width, redAt), Word(values, x + Vector<int>.Count, width, redAt)).CopyTo(row[x..]);
        }

        return x;

        static Vector<uint> Word(ReadOnlySpan<int> values, int x, int width, int redAt) =>
            (Vector.ShiftLeft(new Vector<int>(values[x..]), redAt) | Vector.ShiftLeft(new Vector<int>(values[(width + x)..]), 5)
                | new Vector<int>(values[((2 * width) + x)..])).As<int, uint>();
    }

    private int PackedTens(ReadOnlySpan<int> values, Span<uint> row)
    {
        int width = _width;
        int x = 0;
        Vector<int> opaque = new(unchecked((int)0xC000_0000u));
        for (; x <= width - Vector<int>.Count; x += Vector<int>.Count)
        {
            (new Vector<int>(values[x..]) | Vector.ShiftLeft(new Vector<int>(values[(width + x)..]), 10)
                | Vector.ShiftLeft(new Vector<int>(values[((2 * width) + x)..]), 20) | opaque).As<int, uint>().CopyTo(row[x..]);
        }

        return x;
    }

    // The first channels of each pixel, as bytes.
    private void Bytes(ReadOnlySpan<int> values, Span<byte> row, int step, int channels)
    {
        int width = _width;
        int first = step == 4 && channels == 4 && BitConverter.IsLittleEndian ? PackedBytes(values, row) : 0;
        for (int c = 0; c < channels; c++)
        {
            // Raw color with alpha reaches here with alpha as its fourth channel.
            ReadOnlySpan<int> source = values.Slice(c * width, width);
            for (int x = first; x < width; x++)
            {
                row[(x * step) + c] = (byte)source[x];
            }
        }
    }

    private int PackedBytes(ReadOnlySpan<int> values, Span<byte> row)
    {
        int width = _width;
        int x = 0;
        Vector<int> low = new(255);
        for (; x <= width - Vector<int>.Count; x += Vector<int>.Count)
        {
            ((new Vector<int>(values[x..]) & low) | Vector.ShiftLeft(new Vector<int>(values[(width + x)..]) & low, 8)
                | Vector.ShiftLeft(new Vector<int>(values[((2 * width) + x)..]) & low, 16)
                | Vector.ShiftLeft(new Vector<int>(values[((3 * width) + x)..]), 24)).As<int, byte>().CopyTo(row[(4 * x)..]);
        }

        return x;
    }

    private void Words(ReadOnlySpan<int> values, Span<byte> row, int step, int channels, int opaque)
    {
        int width = _width;
        Span<ushort> target = MemoryMarshal.Cast<byte, ushort>(row);
        if (channels == 3 && BitConverter.IsLittleEndian)
        {
            Triples(values, row[..(2 * step * width)], step, HasAlpha && step == 4, (ushort)opaque);
            return;
        }

        for (int c = 0; c < channels; c++)
        {
            ReadOnlySpan<int> source = values.Slice(c * width, width);
            for (int x = 0; x < width; x++)
            {
                target[(x * step) + c] = (ushort)source[x];
            }
        }

    }

    // Three channels of 16 bits, and with a step of four a fourth.
    private void Triples(ReadOnlySpan<int> values, Span<byte> row, int step, bool alpha, ushort opaque)
    {
        int width = _width;
        ReadOnlySpan<int> red = values[..width];
        ReadOnlySpan<int> green = values.Slice(width, width);
        ReadOnlySpan<int> blue = values.Slice(2 * width, width);
        ReadOnlySpan<int> coverage = alpha ? values.Slice(Channels * width, width) : default;
        Span<ushort> target = MemoryMarshal.Cast<byte, ushort>(row);
        int x = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            ref int r = ref MemoryMarshal.GetReference(red);
            ref int g = ref MemoryMarshal.GetReference(green);
            ref int b = ref MemoryMarshal.GetReference(blue);
            ref byte to = ref MemoryMarshal.GetReference(row[..(2 * step * width)]);
            Vector128<int> low = Vector128.Create(0xFFFF);
            Vector128<int> fourth = Vector128.Create((int)opaque);

            // Four pixels at a time, two to a vector. With a step of three each vector's last four bytes are the next pixels'
            // to overwrite, so the last pixels are left to the loop below.
            for (; x <= width - 6; x += 4)
            {
                Vector128<int> last = alpha ? Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(coverage[x..])) : fourth;
                Vector128<int> rg = (Vector128.LoadUnsafe(ref r, (nuint)x) & low) | (Vector128.LoadUnsafe(ref g, (nuint)x) << 16);
                Vector128<int> ba = (Vector128.LoadUnsafe(ref b, (nuint)x) & low) | (last << 16);
                Vector128<int> first = Vector128.Shuffle(Vector128.Create(rg.GetLower(), ba.GetLower()), Vector128.Create(0, 2, 1, 3));
                Vector128<int> second = Vector128.Shuffle(Vector128.Create(rg.GetUpper(), ba.GetUpper()), Vector128.Create(0, 2, 1, 3));
                if (step == 4)
                {
                    first.AsByte().StoreUnsafe(ref to, (nuint)(8 * x));
                    second.AsByte().StoreUnsafe(ref to, (nuint)((8 * x) + 16));
                }
                else
                {
                    Vector128<byte> three = Vector128.Create((byte)0, 1, 2, 3, 4, 5, 8, 9, 10, 11, 12, 13, 6, 7, 14, 15);
                    Vector128.Shuffle(first.AsByte(), three).StoreUnsafe(ref to, (nuint)(6 * x));
                    Vector128.Shuffle(second.AsByte(), three).StoreUnsafe(ref to, (nuint)((6 * x) + 12));
                }
            }
        }

        for (; x < width; x++)
        {
            Span<ushort> pixel = target.Slice(x * step, step);
            (pixel[0], pixel[1], pixel[2]) = ((ushort)red[x], (ushort)green[x], (ushort)blue[x]);
            if (step == 4)
            {
                pixel[3] = alpha ? (ushort)coverage[x] : opaque;
            }
        }
    }

    private void Floats(Span<int> values, Span<byte> row, int step)
    {
        int width = _width;
        Span<float> target = MemoryMarshal.Cast<byte, float>(row);
        if (_header.OutputColor == JpegXrOutputColor.Rgbe)
        {
            for (int x = 0; x < width; x++)
            {
                int e = values[(3 * width) + x];
                float scale = e == 0 ? 0 : MathF.ScaleB(1, e - 136);
                for (int c = 0; c < 3; c++)
                {
                    target[(x * step) + c] = values[(c * width) + x] * scale;
                }
            }

            return;
        }

        // Every sample becomes its float's bits first; YCC is converted to RGB floats in place before this.
        if (!IsYccConverted)
        {
            ToFloatBits(values[..(3 * width)]);
        }

        Span<int> alpha = step == 4 && HasAlpha ? values.Slice(Channels * width, width) : default;
        ToFloatBits(alpha);
        ReadOnlySpan<int> red = values[..width];
        ReadOnlySpan<int> green = values.Slice(width, width);
        ReadOnlySpan<int> blue = values.Slice(2 * width, width);
        Span<int> pixels = MemoryMarshal.Cast<byte, int>(row);
        int one = BitConverter.SingleToInt32Bits(1);
        for (int x = 0; x < width; x++)
        {
            Span<int> pixel = pixels.Slice(x * step, step);
            (pixel[0], pixel[1], pixel[2]) = (red[x], green[x], blue[x]);
            if (step == 4)
            {
                pixel[3] = alpha.IsEmpty ? one : alpha[x];
            }
        }
    }

    // Replaces samples by their floats' bits, which BD32F samples are already.
    private void ToFloatBits(Span<int> values)
    {
        switch (_header.Depth)
        {
            case JpegXrOutputDepth.Bd16S:
                FixedToFloatBits(values, 1f / 8192);
                break;
            case JpegXrOutputDepth.Bd32S:
                FixedToFloatBits(values, 1f / 16777216);
                break;
            case JpegXrOutputDepth.Bd16F:
                HalfToFloatBits(values);
                break;
        }
    }

    private static void FixedToFloatBits(Span<int> values, float unit)
    {
        int x = 0;
        Vector<float> scale = new(unit);
        for (; x <= values.Length - Vector<int>.Count; x += Vector<int>.Count)
        {
            Vector.AsVectorInt32(Vector.ConvertToSingle(new Vector<int>(values[x..])) * scale).CopyTo(values[x..]);
        }

        for (; x < values.Length; x++)
        {
            values[x] = BitConverter.SingleToInt32Bits(values[x] * unit);
        }
    }

    // Zeros and normal halves are moved to a float's bits on whole vectors; a vector with another kind, which is rare, is
    // converted one at a time.
    internal static void HalfToFloatBits(Span<int> values)
    {
        int x = 0;
        Vector<int> signBit = new(0x8000);
        Vector<int> magnitudeBits = new(0x7FFF);
        Vector<int> smallest = new(0x0400);
        Vector<int> infinity = new(0x7C00);
        Vector<int> rebias = new((127 - 15) << 23);
        for (; x <= values.Length - Vector<int>.Count; x += Vector<int>.Count)
        {
            Vector<int> value = new(values[x..]);
            Vector<int> magnitude = value & magnitudeBits;
            Vector<int> zero = Vector.Equals(magnitude, Vector<int>.Zero);
            Vector<int> normal = Vector.GreaterThanOrEqual(magnitude, smallest) & Vector.LessThan(magnitude, infinity);
            if (!Vector.EqualsAll(zero | normal, Vector<int>.AllBitsSet))
            {
                for (int i = x; i < x + Vector<int>.Count; i++)
                {
                    values[i] = HalfBits(values[i]);
                }

                continue;
            }

            Vector<int> bits = Vector.ShiftLeft(magnitude, 13) + rebias;
            (Vector.ShiftLeft(value & signBit, 16) | Vector.AndNot(bits, zero)).CopyTo(values[x..]);
        }

        for (; x < values.Length; x++)
        {
            values[x] = HalfBits(values[x]);
        }

        static int HalfBits(int value) => BitConverter.SingleToInt32Bits((float)BitConverter.UInt16BitsToHalf((ushort)value));
    }

    private bool IsYccConverted => !_raw && _header.OutputColor is JpegXrOutputColor.Yuv420 or JpegXrOutputColor.Yuv422 or JpegXrOutputColor.Yuv444;

    /// <summary>
    /// Converts a row of luma and chroma samples to RGB with the weights of ITU-R BT.601 over the full range, in place: integers
    /// to the samples of the natural pixels, fixed point ones to the bits of RGB floats.
    /// </summary>
    private void ToRgb(Span<int> values)
    {
        const float Red = 0.299f;
        const float Blue = 0.114f;
        const float Green = 1 - Red - Blue;
        int width = _width;
        bool fixedPoint = _header.Depth == JpegXrOutputDepth.Bd16S;
        int max = _header.Depth == JpegXrOutputDepth.Bd8 ? 255 : _header.Depth == JpegXrOutputDepth.Bd10 ? 1023 : 65535;
        int top = max == 255 ? 255 : 65535;
        float middle = fixedPoint ? 0 : (max + 1) / 2;
        float spread = fixedPoint ? 1 : (float)top / max;
        for (int x = 0; x < width; x++)
        {
            float luma = values[x];
            float cb = values[width + x] - middle;
            float cr = values[(2 * width) + x] - middle;
            float r = luma + (2 * (1 - Red) * cr);
            float b = luma + (2 * (1 - Blue) * cb);
            float g = (luma - (Red * r) - (Blue * b)) / Green;
            if (fixedPoint)
            {
                values[x] = BitConverter.SingleToInt32Bits(r / 8192f);
                values[width + x] = BitConverter.SingleToInt32Bits(g / 8192f);
                values[(2 * width) + x] = BitConverter.SingleToInt32Bits(b / 8192f);
            }
            else
            {
                values[x] = Math.Clamp((int)((r * spread) + 0.5f), 0, top);
                values[width + x] = Math.Clamp((int)((g * spread) + 0.5f), 0, top);
                values[(2 * width) + x] = Math.Clamp((int)((b * spread) + 0.5f), 0, top);
            }
        }

        if (HasAlpha && max == 1023)
        {
            Span<int> alpha = values.Slice(Channels * width, width);
            for (int x = 0; x < width; x++)
            {
                alpha[x] = ((alpha[x] * 65535) + 511) / 1023;
            }
        }
    }
}
