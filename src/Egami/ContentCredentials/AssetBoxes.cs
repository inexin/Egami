using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace Egami.ContentCredentials;

/// <summary>
/// One box of an asset as a general box hash names it (C2PA 16.3.3). <see cref="Skip"/> is how many leading bytes of asset
/// metadata a hash may not leave out, or 0 when no part of the box may be left out.
/// </summary>
internal readonly record struct AssetBox(string Name, long Start, long Length, int Skip = 0)
{
    internal long End => Start + Length;
}

/// <summary>
/// Lists the boxes of the formats that a general box hash covers: JPEG, PNG, GIF, RIFF (WebP) and JPEG XL containers.
/// Bytes after the last box are not listed; the hash calls them <c>c2pa.after</c>.
/// </summary>
internal static class AssetBoxes
{
    internal const string Store = "C2PA";
    internal const string After = "c2pa.after";

    private const int MaxBoxes = 100_000;

    // A JPEG may have a restart marker after every MCU, each a box of its own: 187,500 at 48 megapixels. They have a limit apart.
    private const int MaxRestartBoxes = 2_000_000;
    private const int ScanSize = 65_536;

    private static readonly string[] RestartNames = ["RST0", "RST1", "RST2", "RST3", "RST4", "RST5", "RST6", "RST7"];

    /// <summary>Returns the boxes, or <see langword="null"/> for a format that has none of this kind.</summary>
    internal static List<AssetBox>? Read(AssetReader asset, ContentCredentialsLocator.Found? found)
    {
        Span<byte> head = stackalloc byte[12];
        head = head[..asset.Read(0, head)];
        List<AssetBox> boxes = [];
        switch (head)
        {
            case [0xFF, 0xD8, ..]:
                Jpeg(asset, found?.Ranges ?? [], boxes);
                return boxes;
            case [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, ..]:
                Png(asset, boxes);
                return boxes;
            case [(byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'7' or (byte)'9', (byte)'a', ..]:
                Gif(asset, boxes);
                return boxes;
            case [0, 0, 0, 12, (byte)'J', (byte)'X', (byte)'L', (byte)' ', 13, 10, 0x87, 10]:
                Jxl(asset, found?.Ranges ?? [], boxes);
                return boxes;
            case [(byte)'R', (byte)'I', (byte)'F', (byte)'F', ..]:
                Riff(asset, boxes);
                return boxes;
            default:
                return null;
        }
    }

    private static void Add(List<AssetBox> boxes, string name, long start, long length, int skip = 0, int limit = MaxBoxes)
    {
        if (boxes.Count >= limit)
        {
            throw new CorruptDataException("C2PA", start, $"The file holds more than {limit} boxes.");
        }

        boxes.Add(new AssetBox(name, start, length, skip));
    }

    private static string JpegName(byte code) => code switch
    {
        0xC4 => "DHT",
        0xC8 => "JPG",
        0xCC => "DAC",
        >= 0xC0 and <= 0xCF => "SOF" + (code - 0xC0),
        >= 0xD0 and <= 0xD7 => RestartNames[code - 0xD0],
        0xD8 => "SOI",
        0xD9 => "EOI",
        0xDA => "SOS",
        0xDB => "DQT",
        0xDC => "DNL",
        0xDD => "DRI",
        0xDE => "DHP",
        0xDF => "EXP",
        >= 0xE0 and <= 0xEF => "APP" + (code - 0xE0),
        >= 0xF0 and <= 0xFD => "JPG" + (code - 0xF0),
        0xFE => "COM",
        0x01 => "TEM",
        _ => "RES",
    };

    // Every image of the file, one after another (16.3.3.3.1). The segments of the store are one box.
    private static void Jpeg(AssetReader asset, IReadOnlyList<(long Offset, long Length)> store, List<AssetBox> boxes)
    {
        Span<byte> head = stackalloc byte[40];
        long storeStart = store.Count > 0 ? store[0].Offset : -1;
        long storeLength = store.Count > 0 ? store[^1].Offset + store[^1].Length - storeStart : 0;
        long position = 0;
        int restarts = 0;
        using ScanWindow window = new();

        // Fill bytes before a marker belong to a box like every other byte: to the segment they precede, or to the one before
        // them when what follows is the store, which no hash covers.
        void AddSegment(string name, long length, int skip = 0)
        {
            long from = boxes.Count > 0 ? boxes[^1].End : position;
            // Restart boxes do not count toward the limit of the others, up to their own.
            Add(boxes, name, from, position - from + length, skip == 0 ? 0 : skip + (int)Math.Min(position - from, int.MaxValue / 2), MaxBoxes + restarts);
        }

        while (asset.TryRead(position, head[..2]) && head[0] == 0xFF)
        {
            byte code = head[1];
            if (code == 0xFF)
            {
                position++;
                continue;
            }

            if (position == storeStart)
            {
                if (boxes.Count > 0)
                {
                    boxes[^1] = boxes[^1] with { Length = position - boxes[^1].Start };
                }

                Add(boxes, Store, position, storeLength);
                position += storeLength;
                continue;
            }

            string name = JpegName(code);
            if (code is 0xD8 or 0x01)
            {
                AddSegment(name, 2);
                position += 2;
            }
            else if (code == 0xD9)
            {
                AddSegment(name, 2);
                position += 2;

                // Another image of a multi-picture file starts right here; anything else is data after the last box.
                if (!asset.TryRead(position, head[..2]) || head[0] != 0xFF || head[1] != 0xD8)
                {
                    break;
                }
            }
            else if (code is >= 0xD0 and <= 0xD7)
            {
                long end = EndOfScan(asset, position + 2, window);
                restarts = Math.Min(restarts + 1, MaxRestartBoxes);
                AddSegment(name, end - position);
                position = end;
            }
            else
            {
                if (!asset.TryRead(position + 2, head[..2]))
                {
                    break;
                }

                long length = 2 + BinaryPrimitives.ReadUInt16BigEndian(head);
                if (length < 4 || !asset.Fits(position, length))
                {
                    break;
                }

                int skip = 0;
                if (code == 0xFE || code == 0xED)
                {
                    skip = 4;
                }
                else if (code == 0xE1)
                {
                    int read = asset.Read(position + 4, head[..(int)Math.Min(head.Length, length - 4)]);
                    ReadOnlySpan<byte> start = head[..read];
                    if (start.StartsWith("Exif\0"u8) || start.StartsWith("http://ns.adobe.com/xap/1.0/\0"u8)
                        || start.StartsWith("http://ns.adobe.com/xmp/extension/\0"u8))
                    {
                        skip = 4;
                    }
                }

                long end = code == 0xDA ? EndOfScan(asset, position + length, window) : position + length;
                AddSegment(name, end - position, skip);
                position = end;
            }
        }
    }

    // Where the entropy-coded data that starts here ends: at the next marker, restart markers included.
    private static long EndOfScan(AssetReader asset, long position, ScanWindow window)
    {
        while (position < asset.Length)
        {
            ReadOnlySpan<byte> bytes = window.From(asset, position);
            if (bytes.Length < 2)
            {
                return asset.Length;
            }

            int at = 0;
            while (at < bytes.Length - 1)
            {
                int found = bytes[at..^1].IndexOf((byte)0xFF);
                if (found < 0)
                {
                    break;
                }

                at += found;
                if (bytes[at + 1] is not (0 or 0xFF))
                {
                    return position + at;
                }

                at++;
            }

            position += bytes.Length - 1;
        }

        return asset.Length;
    }

    // The last block read of the entropy-coded data, kept from one restart marker to the next so that each byte is read once.
    private sealed class ScanWindow : IDisposable
    {
        private readonly byte[] _buffer = ArrayPool<byte>.Shared.Rent(ScanSize);
        private long _start;
        private int _count;

        internal ReadOnlySpan<byte> From(AssetReader asset, long position)
        {
            long offset = position - _start;
            if (offset < 0 || offset > _count - 2)
            {
                _start = position;
                _count = asset.Read(position, _buffer.AsSpan(0, ScanSize));
                offset = 0;
            }

            return _buffer.AsSpan((int)offset, _count - (int)offset);
        }

        public void Dispose() => ArrayPool<byte>.Shared.Return(_buffer);
    }

    private static void Png(AssetReader asset, List<AssetBox> boxes)
    {
        Add(boxes, "PNGh", 0, 8);
        Span<byte> head = stackalloc byte[8];
        long position = 8;
        while (asset.TryRead(position, head))
        {
            long length = 12L + BinaryPrimitives.ReadUInt32BigEndian(head);
            if (!asset.Fits(position, length))
            {
                break;
            }

            string name = Encoding.Latin1.GetString(head[4..]);
            Add(boxes, name == "caBX" ? Store : name, position, length, name is "eXIf" or "iTXt" or "tEXt" or "zTXt" ? 8 : 0);
            position += length;
            if (name == "IEND")
            {
                break;
            }
        }
    }

    private static long EndOfSubBlocks(AssetReader asset, long position)
    {
        Span<byte> size = stackalloc byte[1];
        while (asset.TryRead(position, size))
        {
            position += 1 + size[0];
            if (size[0] == 0)
            {
                return position;
            }
        }

        return asset.Length;
    }

    // 16.3.3.3.4: the colour tables belong to the block whose packed fields announce them.
    private static void Gif(AssetReader asset, List<AssetBox> boxes)
    {
        Span<byte> head = stackalloc byte[14];
        if (!asset.TryRead(0, head[..13]))
        {
            return;
        }

        Add(boxes, Encoding.Latin1.GetString(head[..6]), 0, 6);
        long position = 13 + ((head[10] & 0x80) != 0 ? 3L << ((head[10] & 7) + 1) : 0);
        Add(boxes, "LSD", 6, Math.Min(position, asset.Length) - 6);
        while (asset.TryRead(position, head[..1]))
        {
            if (head[0] == 0x3B)
            {
                Add(boxes, "3B", position, 1);
                return;
            }

            if (head[0] == 0x2C)
            {
                if (!asset.TryRead(position, head[..10]))
                {
                    return;
                }

                long table = (head[9] & 0x80) != 0 ? 3L << ((head[9] & 7) + 1) : 0;
                if (!asset.Fits(position, 10 + table))
                {
                    return;
                }

                Add(boxes, "2C", position, 10 + table);
                position += 10 + table;

                // The LZW minimum code size, then the data sub-blocks.
                long end = Math.Min(EndOfSubBlocks(asset, position + 1), asset.Length);
                if (end <= position)
                {
                    return;
                }

                Add(boxes, "TBID", position, end - position);
                position = end;
            }
            else if (head[0] == 0x21 && asset.TryRead(position, head[..2]))
            {
                long end = Math.Min(EndOfSubBlocks(asset, position + 2), asset.Length);
                string name = "21" + head[1].ToString("X2", System.Globalization.CultureInfo.InvariantCulture);
                int skip = head[1] == 0xFE ? 2 : 0;
                if (head[1] == 0xFF && asset.TryRead(position, head) && head[2] == 11)
                {
                    if (head[3..11].SequenceEqual("C2PA_GIF"u8))
                    {
                        name = Store;
                    }
                    else if (head[3..11].SequenceEqual("XMP Data"u8))
                    {
                        skip = 14;
                    }
                }

                Add(boxes, name, position, end - position, skip);
                position = end;
            }
            else
            {
                return;
            }
        }
    }

    // 16.3.3.3.5: the RIFF header is a box of 12 bytes named by its form, each chunk below it a box with its padding byte.
    private static void Riff(AssetReader asset, List<AssetBox> boxes)
    {
        Span<byte> head = stackalloc byte[12];
        long position = 0;
        while (asset.TryRead(position, head) && head.StartsWith("RIFF"u8))
        {
            long end = position + 8 + BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);

            // Bytes between the last chunk and this RIFF go with this RIFF's header.
            long from = boxes.Count > 0 ? boxes[^1].End : position;
            Add(boxes, Encoding.Latin1.GetString(head[8..]), from, position - from + 12);
            position += 12;
            while (position + 8 <= end && asset.Read(position, head) >= 8)
            {
                long size = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
                long length = 8 + size + (size & 1);

                // A missing pad byte at the end of the file is not part of the chunk.
                length = Math.Min(length, asset.Length - position);
                if (length < 8 + size)
                {
                    return;
                }

                string name = Encoding.Latin1.GetString(head[..4]);
                if (name == "LIST" && size >= 4)
                {
                    name = Encoding.Latin1.GetString(head[8..]);
                }

                Add(boxes, name, position, length, name is "EXIF" or "XMP " ? 8 : 0);
                position += length;
            }

            position = Math.Max(position, end + (end & 1));
        }
    }

    private static void Jxl(AssetReader asset, IReadOnlyList<(long Offset, long Length)> store, List<AssetBox> boxes)
    {
        Span<byte> head = stackalloc byte[16];
        long position = 0;
        while (asset.Read(position, head) >= 8)
        {
            long length = BinaryPrimitives.ReadUInt32BigEndian(head);
            int header = 8;
            if (length == 1)
            {
                length = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(head[8..]), long.MaxValue / 2);
                header = 16;
            }
            else if (length == 0)
            {
                length = asset.Length - position;
            }

            if (length < header || !asset.Fits(position, length))
            {
                return;
            }

            string name = Encoding.Latin1.GetString(head.Slice(4, 4));
            int skip = name is "Exif" or "xml " ? header : 0;
            if (store.Count > 0 && store[0].Offset == position)
            {
                name = Store;
            }

            Add(boxes, name, position, length, skip);
            position += length;
        }
    }
}
