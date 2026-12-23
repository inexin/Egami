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
internal static class ExrHtj2k
{
    private const int HeaderBytes = 6;

    public static bool Decompress(in ExrBlock block, ReadOnlySpan<byte> source, Span<byte> destination)
    {
        ExrChannelInfo[] channels = block.Part.Channels;
        if (source.Length < HeaderBytes + 2 || !source.StartsWith("HT"u8))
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
            J2kCodestream stream = J2kCodestream.Parse(copy.AsMemory(0, codestream.Length), block.Limits, openExr: true);
            if (!Fits(stream, block, components))
            {
                return false;
            }

            image = new J2kDecoder(stream, 0, 0, block.Threads, block.CancellationToken).Decode();
            if (image.Truncated || image.MissingTiles > 0)
            {
                return false;
            }

            Assemble(block, image, components, destination);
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

    /// <summary>Whether the codestream holds exactly the block: its size, and each channel's sampling and sample type.</summary>
    private static bool Fits(J2kCodestream stream, in ExrBlock block, int[] components)
    {
        ExrChannelInfo[] channels = block.Part.Channels;
        if (stream.Width != block.Width || stream.Height != block.Height || stream.OffsetX != 0 || stream.OffsetY != 0
            || stream.Components.Length != channels.Length)
        {
            return false;
        }

        for (int c = 0; c < channels.Length; c++)
        {
            J2kComponent component = stream.Components[components[c]];
            ExrChannelInfo channel = channels[c];
            (int width, int height) = J2kDecoder.ComponentSize(stream, components[c], 0);
            int precision = channel.Type == ExrPixelType.Half ? 16 : 32;
            if (component.Precision != precision || component.Signed == (channel.Type == ExrPixelType.UInt) || component.Dx != channel.XSampling || component.Dy != channel.YSampling
                || width != ExrBlock.Sampled(block.X0, block.X1, channel.XSampling)
                || height != ExrBlock.Sampled(block.Y0, block.Y1, channel.YSampling))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Puts the component planes back line by line and channel by channel.</summary>
    private static void Assemble(in ExrBlock block, J2kImage image, int[] components, Span<byte> destination)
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
                int width = image.Widths[component];
                ReadOnlySpan<int> samples = image.Planes[component].AsSpan(rows[c]++ * width, width);
                if (channels[c].Type == ExrPixelType.Half)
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
