using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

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
            SharedExponent(values, shift);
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
    // multiplier stands for the transform and overlap that are not run, and the result is cut off, not rounded.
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
            JpegXrOutputDepth.Bd16 => 32768,
            JpegXrOutputDepth.Bd5 => 16,
            JpegXrOutputDepth.Bd565 => 32,
            JpegXrOutputDepth.Bd10 => 512,
            _ => 0,
        };

        switch (color)
        {
            case JpegXrOutputColor.Rgb or JpegXrOutputColor.Rgbe:
                {
                    // jxrlib divides the sixteen bit middle by the mantissa shift for RGB, but not for other channels.
                    int offset = ((_header.Depth == JpegXrOutputDepth.Bd16 ? middle >> _header.Primary.Shift : middle) << down) / factor;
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
                    int blackOffset = ((middle << chromaDown) / factor) >> 1;
                    for (int x = 0; x < width; x++)
                    {
                        int m = ((offset - lines[at + x]) * factor) >> down;
                        int c = (lines[stride + at + x] * factor) >> chromaDown;
                        int yellow = -(lines[(2 * stride) + at + x] * factor) >> chromaDown;
                        int k = ((lines[(3 * stride) + at + x] + blackOffset) * factor) >> chromaDown;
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
            SharedExponent(values, 0);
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

        int alphaOffset = (_header.Depth is JpegXrOutputDepth.Bd8 or JpegXrOutputDepth.Bd16 ? middle << down : 0) / factor;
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
    private void SharedExponent(Span<int> values, int shift)
    {
        int width = _width;
        for (int x = 0; x < width; x++)
        {
            (int r, int er) = Rgbe(values[x] >> shift);
            (int g, int eg) = Rgbe(values[width + x] >> shift);
            (int b, int eb) = Rgbe(values[(2 * width) + x] >> shift);
            int e = Math.Max(Math.Max(er, eg), eb);
            values[x] = (byte)(e > er ? ((r * 2) + 1) >> (e - er + 1) : r);
            values[width + x] = (byte)(e > eg ? ((g * 2) + 1) >> (e - eg + 1) : g);
            values[(2 * width) + x] = (byte)(e > eb ? ((b * 2) + 1) >> (e - eb + 1) : b);
            values[(3 * width) + x] = e;
        }
    }

    // Packed red and blue are stored swapped unless RED_BLUE_NOT_SWAPPED_FLAG says otherwise.
    private void SwapPacked(Span<int> values)
    {
        if (_header.Depth is JpegXrOutputDepth.Bd5 or JpegXrOutputDepth.Bd565 or JpegXrOutputDepth.Bd10
            && _header.OutputColor == JpegXrOutputColor.Rgb && !_header.RedBlueSwapped)
        {
            for (int x = 0; x < _width; x++)
            {
                (values[x], values[(2 * _width) + x]) = (values[(2 * _width) + x], values[x]);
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
                for (int x = 0; x < values.Length; x++)
                {
                    values[x] = (values[x] >> shift) << length;
                }

                break;
            case JpegXrOutputDepth.Bd16F:
                // The sign and magnitude of a half, from two's complement.
                for (int x = 0; x < values.Length; x++)
                {
                    int value = values[x] >> shift;
                    int sign = value >> 31;
                    values[x] = (ushort)(((value & 0x7FFF) ^ sign) - sign);
                }

                break;
            case JpegXrOutputDepth.Bd32F:
                for (int x = 0; x < values.Length; x++)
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
    private static int FloatBits(int value, int exponentBias, int length)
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

    private float Float(int value) => _header.Depth switch
    {
        JpegXrOutputDepth.Bd16S => value / 8192f,
        JpegXrOutputDepth.Bd32S => value / 16777216f,
        JpegXrOutputDepth.Bd16F => (float)BitConverter.UInt16BitsToHalf((ushort)value),
        _ => BitConverter.Int32BitsToSingle(value),
    };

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
                for (int x = 0; x < width; x++)
                {
                    row[x] = (byte)(first[x] * white);
                }

                break;

            case JpegXrNatural.Gray16:
                Span<ushort> gray = MemoryMarshal.Cast<byte, ushort>(row);
                for (int x = 0; x < width; x++)
                {
                    gray[x] = (ushort)first[x];
                }

                break;

            case JpegXrNatural.GrayF32:
                Span<float> luminance = MemoryMarshal.Cast<byte, float>(row);
                for (int x = 0; x < width; x++)
                {
                    luminance[x] = Float(first[x]);
                }

                break;

            case JpegXrNatural.Bgr555 or JpegXrNatural.Bgr565:
                Span<ushort> words = MemoryMarshal.Cast<byte, ushort>(row);
                int redAt = _natural == JpegXrNatural.Bgr555 ? 10 : 11;
                for (int x = 0; x < width; x++)
                {
                    words[x] = (ushort)((first[x] << redAt) | (values[width + x] << 5) | values[(2 * width) + x]);
                }

                break;

            case JpegXrNatural.Rgb10A2:
                Span<uint> packed = MemoryMarshal.Cast<byte, uint>(row);
                for (int x = 0; x < width; x++)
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
        for (int x = 0; x < width - 1; x++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(row[(x * 3)..], Rgb(values, x));
        }

        uint last = Rgb(values, width - 1);
        Span<byte> end = row.Slice((width - 1) * 3, 3);
        (end[0], end[1], end[2]) = ((byte)last, (byte)(last >> 8), (byte)(last >> 16));
    }

    // The first channels of each pixel, as bytes.
    private void Bytes(ReadOnlySpan<int> values, Span<byte> row, int step, int channels)
    {
        int width = _width;
        for (int c = 0; c < channels; c++)
        {
            // Raw color with alpha reaches here with alpha as its fourth channel.
            ReadOnlySpan<int> source = values.Slice(c * width, width);
            for (int x = 0; x < width; x++)
            {
                row[(x * step) + c] = (byte)source[x];
            }
        }
    }

    private void Words(ReadOnlySpan<int> values, Span<byte> row, int step, int channels, int opaque)
    {
        int width = _width;
        Span<ushort> target = MemoryMarshal.Cast<byte, ushort>(row);
        for (int c = 0; c < channels; c++)
        {
            ReadOnlySpan<int> source = values.Slice(c * width, width);
            for (int x = 0; x < width; x++)
            {
                target[(x * step) + c] = (ushort)source[x];
            }
        }

        if (channels == 3 && step == 4)
        {
            ReadOnlySpan<int> alpha = HasAlpha ? values.Slice(Channels * width, width) : default;
            for (int x = 0; x < width; x++)
            {
                target[(x * 4) + 3] = (ushort)(HasAlpha ? alpha[x] : opaque);
            }
        }
    }

    private void Floats(ReadOnlySpan<int> values, Span<byte> row, int step)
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

        for (int c = 0; c < 3; c++)
        {
            ReadOnlySpan<int> source = values.Slice(c * width, width);
            for (int x = 0; x < width; x++)
            {
                // YCC is converted to RGB floats in place.
                target[(x * step) + c] = IsYccConverted ? BitConverter.Int32BitsToSingle(source[x]) : Float(source[x]);
            }
        }

        if (step == 4)
        {
            ReadOnlySpan<int> alpha = HasAlpha ? values.Slice(Channels * width, width) : default;
            for (int x = 0; x < width; x++)
            {
                target[(x * 4) + 3] = HasAlpha ? Float(alpha[x]) : 1;
            }
        }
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
