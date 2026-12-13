using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Egami.Formats.JpegXr;
using Egami.Pixels;

namespace Egami.Tests.Formats.JpegXr;

/// <summary>The samples of a TIFF as JxrDecApp writes it (uncompressed, interleaved, red first), and how a decode compares.</summary>
internal sealed class JpegXrReference
{
    public required int Width { get; init; }

    public required int Height { get; init; }

    public required int Channels { get; init; }

    public required int Bits { get; init; }

    public required int Format { get; init; }

    public required long[] Samples { get; init; }

    /// <summary>Returns the reference with each pixel's first <paramref name="channels"/> samples only.</summary>
    public JpegXrReference First(int channels) => new()
    {
        Width = Width,
        Height = Height,
        Channels = channels,
        Bits = Bits,
        Format = Format,
        Samples = [.. Samples.Where((_, i) => i % Channels < channels)],
    };

    // What a fixed point or floating point sample stands for.
    public double Value(long sample) => (Format, Bits) switch
    {
        (3, 16) => (double)BitConverter.UInt16BitsToHalf((ushort)sample),
        (3, _) => BitConverter.Int32BitsToSingle((int)sample),
        (2, 16) => sample / 8192f,
        (2, _) => (int)sample / 16777216f,
        _ => sample,
    };

    public static JpegXrReference Read(byte[] tiff)
    {
        int ifd = BinaryPrimitives.ReadInt32LittleEndian(tiff.AsSpan(4));
        Dictionary<int, long[]> tags = [];
        for (int i = 0; i < BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(ifd)); i++)
        {
            ReadOnlySpan<byte> entry = tiff.AsSpan(ifd + 2 + (12 * i), 12);
            int unit = BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]) == 3 ? 2 : 4;
            long[] values = new long[BinaryPrimitives.ReadInt32LittleEndian(entry[4..])];
            ReadOnlySpan<byte> at = values.Length * unit <= 4 ? entry[8..] : tiff.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(entry[8..]));
            for (int v = 0; v < values.Length; v++)
            {
                values[v] = unit == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(at[(v * 2)..]) : BinaryPrimitives.ReadUInt32LittleEndian(at[(v * 4)..]);
            }

            tags[BinaryPrimitives.ReadUInt16LittleEndian(entry)] = values;
        }

        int width = (int)tags[256][0];
        int height = (int)tags[257][0];
        int channels = tags.TryGetValue(277, out long[]? spp) ? (int)spp[0] : 1;
        int bits = (int)tags[258][0];
        int format = tags.TryGetValue(339, out long[]? kind) ? (int)kind[0] : 1;
        int offset = (int)tags[273][0];
        long length = tags[279].Sum();
        long[] samples = new long[width * height * channels];
        if (bits is 5 or 10)
        {
            // Packed pixels in words: 555, 565 or 101010, red in the highest bits.
            int word = bits == 10 ? 4 : 2;
            bool green6 = tags[258].Length > 1 && tags[258][1] == 6;
            for (int i = 0; i < width * height; i++)
            {
                long w = word == 4 ? BinaryPrimitives.ReadUInt32LittleEndian(tiff.AsSpan(offset + (i * 4))) : BinaryPrimitives.ReadUInt16LittleEndian(tiff.AsSpan(offset + (i * 2)));
                (samples[i * 3], samples[(i * 3) + 1], samples[(i * 3) + 2]) = bits == 10 ? ((w >> 20) & 1023, (w >> 10) & 1023, w & 1023)
                    : green6 ? ((w >> 11) & 31, (w >> 5) & 63, w & 31)
                    : ((w >> 10) & 31, (w >> 5) & 31, w & 31);
            }
        }
        else if (bits == 1)
        {
            bool zeroIsWhite = tags[262][0] == 0;
            int stride = (width + 7) / 8;
            for (int i = 0; i < width * height; i++)
            {
                int bit = (tiff[offset + (i / width * stride) + (i % width / 8)] >> (7 - (i % width % 8))) & 1;
                samples[i] = zeroIsWhite ? 1 - bit : bit;
            }
        }
        else if (bits == 8 && channels == 3 && length == (long)width * height * 4)
        {
            // For 32bppBGR, JxrDecApp writes blue, green, red and padding, and says the TIFF has three samples.
            for (int i = 0; i < width * height; i++)
            {
                (samples[i * 3], samples[(i * 3) + 1], samples[(i * 3) + 2]) = (tiff[offset + (i * 4) + 2], tiff[offset + (i * 4) + 1], tiff[offset + (i * 4)]);
            }
        }
        else
        {
            // For 128bppRGBFloat and its like, JxrDecApp writes a padding sample a pixel and says there are three.
            bool padded = channels == 3 && length == (long)width * height * 4 * (bits / 8);
            for (int i = 0; i < samples.Length; i++)
            {
                int index = padded ? (i / 3 * 4) + (i % 3) : i;
                ReadOnlySpan<byte> at = tiff.AsSpan(offset + (index * (bits / 8)));
                samples[i] = bits switch
                {
                    8 => at[0],
                    16 => format == 2 ? BinaryPrimitives.ReadInt16LittleEndian(at) : BinaryPrimitives.ReadUInt16LittleEndian(at),
                    _ => BinaryPrimitives.ReadInt32LittleEndian(at),
                };
            }
        }

        return new JpegXrReference { Width = width, Height = height, Channels = channels, Bits = bits, Format = format, Samples = samples };
    }

    public static string? Compare(Raster decoded, JpegXrReference reference, JpegXrDetails details, out int compared, out int channels)
    {
        (compared, channels) = (0, 0);

        // JxrDecApp leaves YCC as it is, so only the stored samples compare.
        if (details.PixelFormat.Contains("YCC", StringComparison.Ordinal))
        {
            (compared, channels) = (Math.Min(3, reference.Channels), 3);
            return null;
        }

        if ((decoded.Width, decoded.Height) != (reference.Width, reference.Height))
        {
            return $"size {decoded.Width}x{decoded.Height}, expected {reference.Width}x{reference.Height}";
        }

        return decoded switch
        {
            Raster<Gray8> r => Typed(r, reference, details, out compared, out channels),
            Raster<Gray16> r => Typed(r, reference, details, out compared, out channels),
            Raster<GrayF32> r => Typed(r, reference, details, out compared, out channels),
            Raster<Bgr555> r => Typed(r, reference, details, out compared, out channels),
            Raster<Bgr565> r => Typed(r, reference, details, out compared, out channels),
            Raster<Rgb10A2> r => Typed(r, reference, details, out compared, out channels),
            Raster<Rgb8> r => Typed(r, reference, details, out compared, out channels),
            Raster<Rgba8> r => Typed(r, reference, details, out compared, out channels),
            Raster<Rgb16> r => Typed(r, reference, details, out compared, out channels),
            Raster<Rgba16> r => Typed(r, reference, details, out compared, out channels),
            Raster<RgbaF16> r => Typed(r, reference, details, out compared, out channels),
            Raster<RgbF32> r => Typed(r, reference, details, out compared, out channels),
            Raster<RgbaF32> r => Typed(r, reference, details, out compared, out channels),
            Raster<Cmyk8> r => Typed(r, reference, details, out compared, out channels),
            Raster<Cmyk16> r => Typed(r, reference, details, out compared, out channels),
            _ => $"decoded as {decoded.GetType().GenericTypeArguments[0].Name}",
        };
    }

    // Puts the reference's samples into the pixel type the image decoded to and compares the channels it has.
    private static string? Typed<TPixel>(Raster<TPixel> decoded, JpegXrReference reference, JpegXrDetails details, out int compared, out int channels)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        Type type = typeof(TPixel);
        int size = Unsafe.SizeOf<TPixel>();
        bool floats = type == typeof(GrayF32) || type == typeof(RgbF32) || type == typeof(RgbaF32);
        bool packed = type == typeof(Bgr555) || type == typeof(Bgr565) || type == typeof(Rgb10A2);
        int sample = floats ? 4 : type == typeof(Gray8) || type == typeof(Rgb8) || type == typeof(Rgba8) || type == typeof(Cmyk8) ? 1 : 2;
        channels = packed || (type == typeof(RgbaF16) && details.AlphaStorage == JpegXrAlphaStorage.None) ? 3 : size / sample;
        bool rgbe = details.PixelFormat == "32bppRGBE";
        compared = rgbe ? channels : Math.Min(channels, reference.Channels);
        byte[] expected = new byte[size];
        for (int y = 0; y < decoded.Height; y++)
        {
            ReadOnlySpan<byte> row = MemoryMarshal.AsBytes(decoded.Row(y));
            for (int x = 0; x < decoded.Width; x++)
            {
                ReadOnlySpan<long> s = reference.Samples.AsSpan(((y * reference.Width) + x) * reference.Channels, reference.Channels);
                ReadOnlySpan<byte> actual = row.Slice(x * size, size);
                actual.CopyTo(expected);
                if (packed)
                {
                    uint word = type == typeof(Rgb10A2) ? (uint)(s[0] | (s[1] << 10) | (s[2] << 20)) | 0xC000_0000u
                        : (uint)((s[0] << (type == typeof(Bgr555) ? 10 : 11)) | (s[1] << 5) | s[2]);
                    for (int i = 0; i < size; i++)
                    {
                        expected[i] = (byte)(word >> (8 * i));
                    }
                }
                else
                {
                    double alpha = details.IsPremultiplied && reference.Channels == 4 ? reference.Value(s[3]) : 1;
                    for (int c = 0; c < compared; c++)
                    {
                        Span<byte> at = expected.AsSpan(c * sample, sample);
                        long value = rgbe ? 0 : s[c];
                        if (floats)
                        {
                            float f = rgbe ? (s[3] == 0 ? 0 : s[c] * MathF.ScaleB(1, (int)s[3] - 136)) : (float)reference.Value(value);
                            if (details.IsPremultiplied && c < 3)
                            {
                                f = alpha == 0 ? 0 : f / (float)alpha;
                            }

                            BinaryPrimitives.WriteSingleLittleEndian(at, f);
                        }
                        else
                        {
                            long max = sample == 1 ? 255 : 65535;
                            if (reference.Bits == 1)
                            {
                                value *= 255;
                            }

                            if (details.IsPremultiplied && c < 3 && s[3] < max)
                            {
                                value = s[3] == 0 ? 0 : Math.Min(max, ((value * 2 * max) + s[3]) / (2 * s[3]));
                            }

                            for (int i = 0; i < sample; i++)
                            {
                                at[i] = (byte)(value >> (8 * i));
                            }
                        }
                    }
                }

                if (!actual.SequenceEqual(expected))
                {
                    return $"{type.Name} at {x},{y}: {Convert.ToHexString(actual)} for {Convert.ToHexString(expected)}";
                }
            }
        }

        return null;
    }
}
