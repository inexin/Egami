using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

using Egami.Formats.Jpeg2000;

namespace Egami.Formats.Exr;

/// <summary>
/// HTJ2K blocks (OpenEXR 3.4): <c>HT</c>, a big-endian header length, the number of channels and the channel of each JPEG 2000
/// component, then one High-Throughput JPEG 2000 codestream (T.814) of the block's samples. Half samples are coded as 16-bit
/// signed integers, float ones as 32-bit signed and uint ones as 32-bit unsigned; half and float channels carry an NLT marker
/// of type 3 (T.801), which the codestream reader accepts only here.
/// </summary>
/// <remarks>
/// LJ2K blocks (OpenEXR 3.5) start with <c>HL</c>. R, G and B are lossy: the irreversible wavelet, and an NLT table (type 4)
/// back to linear light; the codestream is padded right and below. OpenEXR 3.5.0 and 3.5.1 wrote <c>HT</c> and no table, so
/// their lossy channels go back through a fixed curve here.
/// </remarks>
internal static class ExrHtj2k
{
    private const int HeaderBytes = 6;

    /// <summary>The most levels OpenEXR pads for.</summary>
    private const int MaxPaddedLevels = 5;

    // 32,767 / (ln(65,504) / 2.2 + 1) and the same for int and float's largest values (OpenEXR 3.5.0).
    private const double LegacyHalfScale = 5424.23808866629;
    private const double LegacyFloatScale = 51961246.180338;

    public static bool Decompress(in ExrBlock block, ReadOnlySpan<byte> source, Span<byte> destination)
    {
        ExrChannelInfo[] channels = block.Part.Channels;
        bool lossy = block.Part.Compression == ExrCompression.Lj2k;
        if (source.Length < HeaderBytes + 2 || !(source.StartsWith("HT"u8) || (lossy && source.StartsWith("HL"u8))))
        {
            return false;
        }

        uint length = BinaryPrimitives.ReadUInt32BigEndian(source[2..]);
        if (length < 2 + (2 * channels.Length) || length >= (uint)(source.Length - HeaderBytes)
            || BinaryPrimitives.ReadUInt16BigEndian(source[HeaderBytes..]) != channels.Length)
        {
            return false;
        }

        // The component that holds each channel; every channel once.
        int[] components = new int[channels.Length];
        Array.Fill(components, -1);
        for (int i = 0; i < channels.Length; i++)
        {
            int channel = BinaryPrimitives.ReadUInt16BigEndian(source[(HeaderBytes + 2 + (2 * i))..]);
            if (channel >= channels.Length || components[channel] >= 0)
            {
                return false;
            }

            components[channel] = i;
        }

        ReadOnlySpan<byte> codestream = source[(HeaderBytes + (int)length)..];
        byte[] copy = ArrayPool<byte>.Shared.Rent(codestream.Length);
        J2kImage? image = null;
        try
        {
            codestream.CopyTo(copy);
            SafetyLimits limits = block.Limits;
            if (lossy)
            {
                // The padding is not part of the picture, whose size the limits were checked against.
                int width = block.Width + (1 << MaxPaddedLevels) - 1;
                int height = block.Height + (1 << MaxPaddedLevels) - 1;
                limits = limits with { MaxWidth = width, MaxHeight = height, MaxPixels = (long)width * height };
            }

            J2kCodestream stream = J2kCodestream.Parse(copy.AsMemory(0, codestream.Length), limits, openExr: true);
            if (!Fits(stream, block, components))
            {
                return false;
            }

            image = new J2kDecoder(stream, 0, 0, block.Threads, block.CancellationToken).Decode();
            if (image.Truncated || image.MissingTiles > 0)
            {
                return false;
            }

            Assemble(block, stream, image, components, destination, legacy: lossy && source.StartsWith("HT"u8));
            return true;
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException or UnsupportedFormatException or LimitExceededException)
        {
            return false;
        }
        finally
        {
            image?.Release();
            ArrayPool<byte>.Shared.Return(copy);
        }
    }

    /// <summary>
    /// Whether the codestream holds the block: its size, or for LJ2K its padded size, and each channel's sampling and sample type.
    /// </summary>
    private static bool Fits(J2kCodestream stream, in ExrBlock block, int[] components)
    {
        ExrChannelInfo[] channels = block.Part.Channels;
        if (stream.OffsetX != 0 || stream.OffsetY != 0 || stream.Components.Length != channels.Length)
        {
            return false;
        }

        // OpenEXR pads lossy blocks without subsampled channels so that every wavelet level halves an odd length.
        bool padded = stream.Width != block.Width || stream.Height != block.Height;
        if (padded)
        {
            int levels = stream.MainCod.Levels;
            if (block.Part.Compression != ExrCompression.Lj2k || stream.MainCod.Reversible || levels > MaxPaddedLevels
                || stream.Width != Padded(block.Width, levels) || stream.Height != Padded(block.Height, levels))
            {
                return false;
            }
        }

        for (int c = 0; c < channels.Length; c++)
        {
            J2kComponent component = stream.Components[components[c]];
            ExrChannelInfo channel = channels[c];
            (int width, int height) = J2kDecoder.ComponentSize(stream, components[c], 0);
            int precision = channel.Type == ExrPixelType.Half ? 16 : 32;
            if (component.Precision != precision || component.Signed == (channel.Type == ExrPixelType.UInt) || component.Dx != channel.XSampling || component.Dy != channel.YSampling
                || width != (padded ? stream.Width : ExrBlock.Sampled(block.X0, block.X1, channel.XSampling))
                || height != (padded ? stream.Height : ExrBlock.Sampled(block.Y0, block.Y1, channel.YSampling))
                || (padded && (channel.XSampling != 1 || channel.YSampling != 1)))
            {
                return false;
            }
        }

        return true;
    }

    private static int Padded(int length, int levels) => length + ((1 - length) & ((1 << levels) - 1));

    /// <summary>Puts the component planes back line by line and channel by channel, without the padding.</summary>
    private static void Assemble(in ExrBlock block, J2kCodestream stream, J2kImage image, int[] components, Span<byte> destination, bool legacy)
    {
        ExrChannelInfo[] channels = block.Part.Channels;
        int[] rows = new int[channels.Length];
        int pos = 0;
        for (int y = block.Y0; y <= block.Y1; y++)
        {
            for (int c = 0; c < channels.Length; c++)
            {
                if (y % channels[c].YSampling != 0)
                {
                    continue;
                }

                int component = components[c];
                int width = ExrBlock.Sampled(block.X0, block.X1, channels[c].XSampling);
                ReadOnlySpan<int> samples = image.Planes[component].AsSpan(rows[c]++ * image.Widths[component], width);
                if (legacy && !(stream.MainCoc[component] ?? stream.MainCod).Reversible)
                {
                    LegacyLine(samples, channels[c].Type, destination[pos..]);
                    pos += width * channels[c].Bytes;
                }
                else if (channels[c].Type == ExrPixelType.Half)
                {
                    Narrow(samples, MemoryMarshal.Cast<byte, short>(destination.Slice(pos, width * 2)));
                    pos += width * 2;
                }
                else
                {
                    MemoryMarshal.AsBytes(samples).CopyTo(destination[pos..]);
                    pos += width * 4;
                }
            }
        }
    }

    /// <summary>Takes a line of OpenEXR 3.5.0's lossy samples back to linear light.</summary>
    private static void LegacyLine(ReadOnlySpan<int> source, ExrPixelType type, Span<byte> destination)
    {
        for (int x = 0; x < source.Length; x++)
        {
            if (type == ExrPixelType.Half)
            {
                Half value = (Half)(float)ToLinear(Math.Clamp(source[x], -32767, 32767) / LegacyHalfScale);
                BinaryPrimitives.WriteHalfLittleEndian(destination[(2 * x)..], value);
            }
            else
            {
                double value = Math.Clamp(ToLinear(source[x] / LegacyFloatScale), -float.MaxValue, float.MaxValue);
                BinaryPrimitives.WriteSingleLittleEndian(destination[(4 * x)..], (float)value);
            }
        }
    }

    /// <summary>A power of 2.2 up to one, exponential above, the same for negative values.</summary>
    private static double ToLinear(double x)
    {
        double v = Math.Abs(x);
        double y = v <= 1 ? Math.Pow(v, 2.2f) : Math.Exp(2.2f * (v - 1));
        return x < 0 ? -y : y;
    }

    private static void Narrow(ReadOnlySpan<int> source, Span<short> destination)
    {
        int x = 0;
        if (Vector.IsHardwareAccelerated)
        {
            for (; x <= source.Length - (2 * Vector<int>.Count); x += 2 * Vector<int>.Count)
            {
                Vector.Narrow(new Vector<int>(source[x..]), new Vector<int>(source[(x + Vector<int>.Count)..])).CopyTo(destination[x..]);
            }
        }

        for (; x < source.Length; x++)
        {
            destination[x] = (short)source[x];
        }
    }
}
