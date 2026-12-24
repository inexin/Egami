using System.Buffers.Binary;

namespace Egami.ContentCredentials;

/// <summary>
/// A manifest store in a TIFF, BigTIFF or DNG file (C2PA A.3.8): the data of the tag 0xCD41, type 7, in the last directory of the
/// main chain, and at the end of the file. Nothing is moved: a directory that has to change is copied to the end of the file with
/// its new entry and the pointer to it is changed, so every offset of the file stays as it was. The entry's count field, which is the
/// store's length, is left out of the hard binding with the store (16.3.1.5).
/// </summary>
internal sealed class TiffEmbedding : StoreEmbedding
{
    private const ushort Tag = 0xCD41;
    private const int MaxDirectories = 65_536;

    private readonly bool _little;
    private readonly bool _big;
    private readonly long _keptLength;
    private readonly (long At, long Count)? _blank;
    private readonly Directory? _existing;
    private readonly Directory? _copied;
    private readonly long _pointerAt;
    private readonly byte[]? _directoryBytes;

    private TiffEmbedding(
        long length, bool little, bool big, long keptLength, (long, long)? blank, Directory? existing, Directory? copied, long pointerAt,
        byte[]? directoryBytes)
        : base(length)
    {
        _little = little;
        _big = big;
        _keptLength = keptLength;
        _blank = blank;
        _existing = existing;
        _copied = copied;
        _pointerAt = pointerAt;
        _directoryBytes = directoryBytes;
    }

    private int Word => _big ? 8 : 4;

    private int EntrySize => _big ? 20 : 12;

    internal override long WrappedLength(int storeLength) => storeLength;

    private protected override void WriteWrapped(Stream destination, ReadOnlySpan<byte> store) => destination.Write(store);

    internal override IReadOnlyList<Part> Parts(int storeLength)
    {
        List<Patch> patches = [];
        long end = _keptLength + (_keptLength & 1);
        List<Part> tail = [];
        if (_keptLength != end)
        {
            tail.Add(Part.Inline([0]));
        }

        long dataAt;
        if (_existing is { } existing)
        {
            // In place: the entry names the new data and its length.
            dataAt = end;
            patches.Add(new Patch(existing.EntryAt + 4, Number(storeLength), Excluded: true));
            patches.Add(new Patch(existing.EntryAt + 4 + Word, Number(dataAt)));
        }
        else
        {
            // A directory copied to the end, or a new one of its own, then the data after it.
            long directoryAt = end;
            dataAt = directoryAt + _directoryBytes!.Length;
            patches.Add(new Patch(_pointerAt, Number(directoryAt)));
            int countSize = _big ? 8 : 2;
            int entryAt = countSize + ((_copied?.NewEntryIndex ?? 0) * EntrySize);
            byte[] directory = [.. _directoryBytes];
            Number(dataAt).CopyTo(directory, entryAt + 4 + Word);
            tail.Add(Part.Inline(directory[..(entryAt + 4)]));
            tail.Add(Part.Inline(Number(storeLength), excluded: true));
            tail.Add(Part.Inline(directory[(entryAt + 4 + Word)..]));
        }

        if (dataAt + storeLength > (_big ? long.MaxValue : uint.MaxValue))
        {
            throw new UnsupportedFormatException("A TIFF file's offsets are 4 bytes: the file is too large to hold the store (convert it to BigTIFF).");
        }

        tail.Add(Part.Wrapped(storeLength));
        patches.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        List<(long Offset, long Length)> kept = Kept(_keptLength, _blank is { } b ? [(b.At, b.Count)] : []);
        List<Part> parts = Splice(kept, _blank?.At ?? long.MaxValue, p =>
        {
            if (_blank is { } blank)
            {
                p.Add(Part.Blank(blank.Count));
            }
        }, patches);
        parts.AddRange(tail);
        return parts;
    }

    // A number of the width of the file's offsets, in its byte order.
    private byte[] Number(long value)
    {
        byte[] bytes = new byte[Word];
        WriteNumber(bytes, value, _little);
        return bytes;
    }

    private sealed class Directory
    {
        internal long At { get; init; }

        internal long Entries { get; init; }

        internal long EntryAt { get; init; } = -1;

        internal long NextAt { get; init; }

        internal long Next { get; init; }

        internal long DataAt { get; init; }

        internal long DataCount { get; init; }

        internal int NewEntryIndex { get; set; }
    }

    internal static new TiffEmbedding Plan(Stream stream, long start, long length, ContentCredentialsLocator.Found? old)
    {
        Span<byte> head = stackalloc byte[16];
        if (ReadAt(stream, start, length, 0, head) < 8)
        {
            throw new CorruptDataException("TIFF", 0, "The file ends inside its header.");
        }

        bool little = head[0] == 'I';
        bool big = (little ? head[2] : head[3]) == 43;
        int word = big ? 8 : 4;
        int entrySize = big ? 20 : 12;
        int countSize = big ? 8 : 2;
        if (big && (ReadAt(stream, start, length, 0, head) != 16 || (little ? head[4] : head[5]) != 8))
        {
            throw new CorruptDataException("TIFF", 0, "The BigTIFF header is not one this reads.");
        }

        ulong Read(ReadOnlySpan<byte> bytes, int size)
        {
            ulong value = 0;
            for (int i = 0; i < size; i++)
            {
                value = (value << 8) | bytes[little ? size - 1 - i : i];
            }

            return value;
        }

        long pointerAt = big ? 8 : 4;
        long next = (long)Read(head[(int)pointerAt..], word);
        List<Directory> directories = [];
        HashSet<long> visited = [];
        long previousNextAt = pointerAt;

        // Directories that do not overlap hold no more entries than fit the file.
        long entriesLeft = Math.Min(length / entrySize, ContentCredentialsLocator.MaxTiffEntries);
        Span<byte> entry = stackalloc byte[20];
        while (next != 0 && next < length && visited.Add(next) && directories.Count < MaxDirectories)
        {
            if (ReadAt(stream, start, length, next, entry[..countSize]) != countSize)
            {
                break;
            }

            ulong stated = Read(entry, countSize);
            long entriesAt = next + countSize;
            if (stated > (ulong)((length - entriesAt) / entrySize))
            {
                break;
            }

            long entries = (long)stated;
            if (entries > entriesLeft)
            {
                throw new CorruptDataException("TIFF", next, "The directories hold more entries than the file has room for.");
            }

            entriesLeft -= entries;

            long found = -1;
            long dataAt = 0;
            long dataCount = 0;
            for (long i = 0; i < entries; i++)
            {
                long at = entriesAt + (i * entrySize);
                if (ReadAt(stream, start, length, at, entry[..entrySize]) != entrySize)
                {
                    throw new CorruptDataException("TIFF", at, "The file ends inside a directory.");
                }

                if (Read(entry, 2) == Tag && Read(entry[2..], 2) is 1 or 7)
                {
                    found = at;
                    dataCount = (long)Math.Min(Read(entry[4..], word), long.MaxValue / 2);
                    dataAt = dataCount <= word ? at + 4 + word : (long)Math.Min(Read(entry[(4 + word)..], word), long.MaxValue / 2);
                }
            }

            long nextAt = entriesAt + (entries * entrySize);
            if (ReadAt(stream, start, length, nextAt, entry[..word]) != word)
            {
                throw new CorruptDataException("TIFF", nextAt, "The file ends inside a directory.");
            }

            directories.Add(new Directory
            {
                At = next,
                Entries = entries,
                EntryAt = found,
                NextAt = nextAt,
                Next = (long)Read(entry, word),
                DataAt = dataAt,
                DataCount = dataCount,
            });
            next = directories[^1].Next;
            previousNextAt = nextAt;
        }

        if (directories.Count == 0)
        {
            throw new CorruptDataException("TIFF", pointerAt, "The file has no directory to put Content Credentials in.");
        }

        Directory first = directories[0];
        Directory last = directories[^1];
        int withStore = directories.Count(d => d.EntryAt >= 0);
        if (withStore > 1 && (directories.Count == 1 || first.EntryAt >= 0 && last.EntryAt >= 0 || withStore > 2))
        {
            throw new CorruptDataException("TIFF", 0, "The TIFF holds more than one manifest store, so its Content Credentials cannot be kept.");
        }

        Directory? existing = last.EntryAt >= 0 ? last : first.EntryAt >= 0 ? first : null;
        if (withStore > (existing is null ? 0 : 1))
        {
            throw new CorruptDataException("TIFF", 0, "The TIFF holds a manifest store in a directory that is neither the first nor the last.");
        }

        long keptLength = length;
        (long, long)? blank = null;
        if (existing is not null)
        {
            // The old store goes: off the end of the file when it is the last thing in it, else blanked where it stands.
            long dataEnd = existing.DataAt + existing.DataCount;
            if (existing.DataCount > word && dataEnd >= length - 1 && existing.DataAt <= length)
            {
                keptLength = existing.DataAt;
            }
            else if (existing.DataCount > word)
            {
                blank = (existing.DataAt, existing.DataCount);
            }

            return new TiffEmbedding(length, little, big, keptLength, blank, existing, null, 0, null);
        }

        // No store yet. One directory gets the entry; several leave it to a directory of its own at the end of the chain.
        byte[] directory;
        Directory? copied = null;
        long pointer;
        if (directories.Count == 1)
        {
            byte[] old1 = ReadBytes(stream, start, length, first.At, (int)(countSize + (first.Entries * entrySize) + word));
            int insert = 0;
            while (insert < first.Entries && Read(old1.AsSpan(countSize + (insert * entrySize)), 2) < Tag)
            {
                insert++;
            }

            directory = new byte[old1.Length + entrySize];
            old1.AsSpan(0, countSize + (insert * entrySize)).CopyTo(directory);
            old1.AsSpan(countSize + (insert * entrySize)).CopyTo(directory.AsSpan(countSize + ((insert + 1) * entrySize)));
            WriteNumber(directory.AsSpan(0, countSize), first.Entries + 1, little);
            Span<byte> mine = directory.AsSpan(countSize + (insert * entrySize), entrySize);
            WriteNumber(mine, Tag, little, 2);
            WriteNumber(mine[2..], 7, little, 2);
            copied = first;
            copied.NewEntryIndex = insert;
            pointer = pointerAt;
        }
        else
        {
            directory = new byte[countSize + entrySize + word];
            WriteNumber(directory.AsSpan(0, countSize), 1, little);
            Span<byte> mine = directory.AsSpan(countSize, entrySize);
            WriteNumber(mine, Tag, little, 2);
            WriteNumber(mine[2..], 7, little, 2);
            pointer = last.NextAt;
        }

        return new TiffEmbedding(length, little, big, length, null, null, copied, pointer, directory);
    }

    private static void WriteNumber(Span<byte> target, long value, bool little, int size = -1)
    {
        size = size < 0 ? target.Length : size;
        for (int i = 0; i < size; i++)
        {
            target[little ? i : size - 1 - i] = (byte)(value >> (8 * i));
        }
    }
}
