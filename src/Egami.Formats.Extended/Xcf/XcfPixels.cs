using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

using Egami.Pixels;

namespace Egami.Formats.Extended.Xcf;

/// <summary>Decodes an XCF hierarchy (level 0 of its tiles) into a raster of its own kind.</summary>
internal static class XcfPixels
{
    private const int TileSize = 64;

    /// <summary>Gets the pixel layout of a layer of <paramref name="type"/>, or of a mask.</summary>
    public static PixelLayoutInfo Layout(XcfDocument document, int type, bool mask = false)
    {
        int depth = mask || document.BaseType != XcfBaseType.Indexed ? document.Precision.Depth : 8;
        bool alpha = type % 2 == 1;
        bool gray = mask || type is 2 or 3;
        return (depth, gray, alpha) switch
        {
            (8, false, false) => Rgb8.Layout,
            (8, false, true) => Rgba8.Layout,
            (8, true, false) => Gray8.Layout,
            (8, true, true) => GrayAlpha8.Layout,
            (16, false, false) => Rgb16.Layout,
            (16, false, true) => Rgba16.Layout,
            (16, true, false) => Gray16.Layout,
            (16, true, true) => GrayAlpha16.Layout,
            (_, false, false) => RgbF32.Layout,
            (_, true, false) => GrayF32.Layout,
            _ => RgbaF32.Layout,
        };
    }

    /// <summary>Returns a layer's pixels; a mask is read as a channel, one value a pixel.</summary>
    public static Raster Read(XcfDocument document, XcfSource source, XcfLayer layer, long hierarchy, bool mask, EgamiInput input)
    {
        int type = mask ? 2 : layer.Type;
        if (!mask && type / 2 != (int)document.BaseType)
        {
            throw new CorruptDataException("XCF", layer.Offset, $"the layer '{layer.Name}' has a type the image's color mode does not allow.");
        }

        input.CheckFrameSize(layer.Width, layer.Height);
        document.Decoded.Add((long)layer.Width * layer.Height);
        PixelLayoutInfo layout = Layout(document, type, mask);
        return (layout.ChannelType, layout.ChannelCount) switch
        {
            (PixelChannelType.Unorm8, 1) => Read<Gray8>(document, source, layer, hierarchy, type, input),
            (PixelChannelType.Unorm8, 2) => Read<GrayAlpha8>(document, source, layer, hierarchy, type, input),
            (PixelChannelType.Unorm8, 3) => Read<Rgb8>(document, source, layer, hierarchy, type, input),
            (PixelChannelType.Unorm8, _) => Read<Rgba8>(document, source, layer, hierarchy, type, input),
            (PixelChannelType.Unorm16, 1) => Read<Gray16>(document, source, layer, hierarchy, type, input),
            (PixelChannelType.Unorm16, 2) => Read<GrayAlpha16>(document, source, layer, hierarchy, type, input),
            (PixelChannelType.Unorm16, 3) => Read<Rgb16>(document, source, layer, hierarchy, type, input),
            (PixelChannelType.Unorm16, _) => Read<Rgba16>(document, source, layer, hierarchy, type, input),
            (_, 1) => Read<GrayF32>(document, source, layer, hierarchy, type, input),
            (_, 3) => Read<RgbF32>(document, source, layer, hierarchy, type, input),
            _ => Read<RgbaF32>(document, source, layer, hierarchy, type, input),
        };
    }

    private static Raster<TPixel> Read<TPixel>(XcfDocument document, XcfSource source, XcfLayer layer, long hierarchy, int type, EgamiInput input)
        where TPixel : unmanaged, IPixelType<TPixel>
    {
        int width = layer.Width, height = layer.Height;
        bool indexed = type >= 4;
        int channels = type switch { 0 => 3, 1 => 4, 2 => 1, 3 => 2, 4 => 1, _ => 2 };
        int stored = channels * (indexed ? 1 : document.Precision.Bytes);
        int pointerSize = document.Version >= 11 ? 8 : 4;
        ReadOnlySpan<byte> header = source.Bytes(hierarchy, 12 + pointerSize);
        if (BinaryPrimitives.ReadUInt32BigEndian(header) != (uint)width
            || BinaryPrimitives.ReadUInt32BigEndian(header[4..]) != (uint)height
            || BinaryPrimitives.ReadUInt32BigEndian(header[8..]) != (uint)stored)
        {
            throw new CorruptDataException("XCF", hierarchy, $"the pixels of '{layer.Name}' do not have the layer's size or depth.");
        }

        long level = Pointer(header[12..]);
        ReadOnlySpan<byte> size = source.Bytes(level, 8);
        if (BinaryPrimitives.ReadUInt32BigEndian(size) != (uint)width || BinaryPrimitives.ReadUInt32BigEndian(size[4..]) != (uint)height)
        {
            throw new CorruptDataException("XCF", level, $"the first level of '{layer.Name}' does not have the layer's size.");
        }

        int across = (int)((width + (TileSize - 1L)) / TileSize), down = (int)((height + (TileSize - 1L)) / TileSize);
        long table = level + 8;

        // The tile table and at least a byte or two of data must be there before the raster is made.
        source.Bytes(table, checked((across * down) * pointerSize));
        // Before version 12, values of more than a byte are in the byte order of the machine that wrote them, little-endian
        // for all but a few; the specification says so of versions 7 to 11, and 4 to 6 wrote them the same way.
        int swapped = document.Version <= 11 && !indexed ? document.Precision.Bytes : 1;
        Raster<TPixel> raster = input.CreateRaster<TPixel>(width, height);
        byte[] tile = ArrayPool<byte>.Shared.Rent(TileSize * TileSize * stored);
        bool done = false;
        try
        {
            for (int ty = 0; ty < down; ty++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                for (int tx = 0; tx < across; tx++)
                {
                    long offset = Pointer(source.Bytes(table + ((long)((ty * across) + tx) * pointerSize), pointerSize));
                    int w = Math.Min(TileSize, width - (tx * TileSize)), h = Math.Min(TileSize, height - (ty * TileSize));
                    Span<byte> pixels = tile.AsSpan(0, w * h * stored);
                    Tile(document.Compression, source, offset, pixels, stored);
                    if (swapped > 1)
                    {
                        Swap(pixels, swapped);
                    }

                    for (int y = 0; y < h; y++)
                    {
                        ReadOnlySpan<byte> row = pixels.Slice(y * w * stored, w * stored);
                        Span<byte> target = MemoryMarshal.AsBytes(raster.Row((ty * TileSize) + y).Slice(tx * TileSize, w));
                        if (indexed)
                        {
                            Expand(row, target, document.ColorMap, channels == 2);
                        }
                        else
                        {
                            Convert(row, target, document.Precision, channels);
                        }
                    }
                }
            }

            done = true;
            return raster;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(tile);
            if (!done)
            {
                raster.Dispose();
            }
        }

        long Pointer(ReadOnlySpan<byte> bytes)
        {
            long value = pointerSize == 8 ? BinaryPrimitives.ReadInt64BigEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);
            return value > 0 ? value : throw new CorruptDataException("XCF", hierarchy, $"the pixels of '{layer.Name}' have a missing or bad pointer.");
        }
    }

    /// <summary>Decompresses the tile at <paramref name="offset"/> into <paramref name="pixels"/>, whole pixels in order.</summary>
    private static void Tile(int compression, XcfSource source, long offset, Span<byte> pixels, int stored)
    {
        if (compression == 0)
        {
            source.Bytes(offset, pixels.Length).CopyTo(pixels);
            return;
        }

        if (compression == 1)
        {
            // Run-length data never needs more than two bytes a byte it gives.
            Unpack(source.UpTo(offset, (2 * pixels.Length) + (4 * stored)), pixels, stored, offset);
            return;
        }

        using ZLibStream inflate = new(source.StreamAt(offset, pixels.Length + (pixels.Length >> 2) + 128), CompressionMode.Decompress);
        try
        {
            inflate.ReadExactly(pixels);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
        {
            throw new CorruptDataException("XCF", offset, "a tile's zlib data is damaged or ends early.");
        }
    }

    /// <summary>
    /// Undoes the run-length encoding: one stream for each byte of a pixel, the first bytes of all pixels, then the second
    /// bytes, and so on.
    /// </summary>
    private static void Unpack(ReadOnlySpan<byte> data, Span<byte> pixels, int stored, long offset)
    {
        int count = pixels.Length / stored;
        int at = 0;
        for (int stream = 0; stream < stored; stream++)
        {
            int done = 0;
            while (done < count)
            {
                if (at + 1 >= data.Length)
                {
                    throw Bad("ends early");
                }

                int opcode = data[at++];
                int length;
                bool literal = opcode >= 128;
                if (opcode is 127 or 128)
                {
                    if (at + 2 >= data.Length)
                    {
                        throw Bad("ends early");
                    }

                    length = (data[at] << 8) | data[at + 1];
                    at += 2;
                }
                else
                {
                    length = literal ? 256 - opcode : opcode + 1;
                }

                if (length > count - done)
                {
                    throw Bad("has a run past the tile's end");
                }

                if (literal)
                {
                    if (length > data.Length - at)
                    {
                        throw Bad("ends early");
                    }

                    for (int i = 0, to = (done * stored) + stream; i < length; i++, to += stored)
                    {
                        pixels[to] = data[at + i];
                    }

                    at += length;
                }
                else
                {
                    if (at >= data.Length)
                    {
                        throw Bad("ends early");
                    }

                    byte value = data[at++];
                    if (stored == 1)
                    {
                        pixels.Slice(done, length).Fill(value);
                    }
                    else
                    {
                        for (int i = 0, to = (done * stored) + stream; i < length; i++, to += stored)
                        {
                            pixels[to] = value;
                        }
                    }
                }

                done += length;
            }
        }

        CorruptDataException Bad(string problem) => new("XCF", offset, $"a tile's run-length data {problem}.");
    }

    /// <summary>Puts a row of indexed pixels through the color map; alpha is all or nothing, from 128 up.</summary>
    private static void Expand(ReadOnlySpan<byte> row, Span<byte> target, ReadOnlySpan<byte> colorMap, bool alpha)
    {
        int step = alpha ? 2 : 1, out4 = alpha ? 4 : 3;
        for (int i = 0, to = 0; i < row.Length; i += step, to += out4)
        {
            int entry = row[i] * 3;
            if (entry + 2 < colorMap.Length)
            {
                target[to] = colorMap[entry];
                target[to + 1] = colorMap[entry + 1];
                target[to + 2] = colorMap[entry + 2];
            }
            else
            {
                target.Slice(to, 3).Clear();
            }

            if (alpha)
            {
                target[to + 3] = row[i + 1] >= 128 ? (byte)255 : (byte)0;
            }
        }
    }

    /// <summary>Reverses the bytes of each value of <paramref name="size"/> bytes.</summary>
    private static void Swap(Span<byte> pixels, int size)
    {
        switch (size)
        {
            case 2:
                Span<ushort> words = MemoryMarshal.Cast<byte, ushort>(pixels);
                BinaryPrimitives.ReverseEndianness(words, words);
                break;
            case 4:
                Span<uint> longs = MemoryMarshal.Cast<byte, uint>(pixels);
                BinaryPrimitives.ReverseEndianness(longs, longs);
                break;
            default:
                Span<ulong> doubles = MemoryMarshal.Cast<byte, ulong>(pixels);
                BinaryPrimitives.ReverseEndianness(doubles, doubles);
                break;
        }
    }

    /// <summary>Converts a row of big-endian channel values to the raster's.</summary>
    private static void Convert(ReadOnlySpan<byte> row, Span<byte> target, XcfPrecision precision, int channels)
    {
        if (precision is { IsFloat: false, Bytes: 1 })
        {
            row.CopyTo(target);
            return;
        }

        if (precision is { IsFloat: false, Bytes: 2 })
        {
            ReadOnlySpan<ushort> from = MemoryMarshal.Cast<byte, ushort>(row);
            Span<ushort> to = MemoryMarshal.Cast<byte, ushort>(target);
            if (BitConverter.IsLittleEndian)
            {
                BinaryPrimitives.ReverseEndianness(from, to);
            }
            else
            {
                from.CopyTo(to);
            }

            return;
        }

        Span<float> values = MemoryMarshal.Cast<byte, float>(target);
        if (precision is { IsFloat: true, Bytes: 4 } && channels != 2 && BitConverter.IsLittleEndian)
        {
            BinaryPrimitives.ReverseEndianness(MemoryMarshal.Cast<byte, uint>(row), MemoryMarshal.Cast<byte, uint>(target));
            return;
        }

        int count = row.Length / precision.Bytes;
        for (int i = 0, to = 0; i < count; i++)
        {
            ReadOnlySpan<byte> at = row[(i * precision.Bytes)..];
            float value = (precision.IsFloat, precision.Bytes) switch
            {
                (false, _) => (float)(BinaryPrimitives.ReadUInt32BigEndian(at) / (double)uint.MaxValue),
                (true, 2) => (float)BinaryPrimitives.ReadHalfBigEndian(at),
                (true, 4) => BinaryPrimitives.ReadSingleBigEndian(at),
                _ => (float)BinaryPrimitives.ReadDoubleBigEndian(at),
            };

            // Gray with alpha has no float pixel type, so it becomes RGBA.
            if (channels != 2)
            {
                values[to++] = value;
            }
            else if (i % 2 == 0)
            {
                values[to] = values[to + 1] = values[to + 2] = value;
                to += 3;
            }
            else
            {
                values[to++] = value;
            }
        }
    }
}
