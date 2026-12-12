using System.Collections.Concurrent;

namespace Egami.Compression;

/// <summary>
/// Compressors to reuse, one set per strategy and level: a compressor owns 0.2 to 9 MB of tables and is not thread-safe, so a
/// caller takes one for the length of a call or a stream and gives it back.
/// </summary>
internal static class DeflateCompressorPool
{
    private const int MaxPerSlot = 16;

    private static readonly ConcurrentQueue<DeflateCompressor>[] Slots = CreateSlots();

    /// <summary>Takes a compressor for <paramref name="level"/> (0 to 12), making one if none is free.</summary>
    internal static DeflateCompressor Rent(int level, DeflateStrategy strategy = DeflateStrategy.Standard)
    {
        if (Slots[Slot(level, strategy)].TryDequeue(out DeflateCompressor? compressor))
        {
            return compressor;
        }

        return strategy switch
        {
            DeflateStrategy.RunLength => DeflateCompressor.CreateRunLength(),
            DeflateStrategy.HuffmanOnly => DeflateCompressor.CreateHuffmanOnly(),
            _ => new DeflateCompressor(level),
        };
    }

    /// <summary>Gives a compressor back.</summary>
    internal static void Return(DeflateCompressor compressor, DeflateStrategy strategy = DeflateStrategy.Standard)
    {
        ConcurrentQueue<DeflateCompressor> slot = Slots[Slot(compressor.Level, strategy)];
        if (slot.Count < MaxPerSlot)
        {
            slot.Enqueue(compressor);
        }
    }

    private static int Slot(int level, DeflateStrategy strategy)
    {
        // The two special strategies have one compressor each, at level 1.
        return strategy == DeflateStrategy.Standard ? level : DeflateCompressor.MaxLevel + (int)strategy;
    }

    private static ConcurrentQueue<DeflateCompressor>[] CreateSlots()
    {
        ConcurrentQueue<DeflateCompressor>[] slots = new ConcurrentQueue<DeflateCompressor>[DeflateCompressor.MaxLevel + 3];
        for (int i = 0; i < slots.Length; i++)
        {
            slots[i] = new();
        }

        return slots;
    }
}
