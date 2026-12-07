namespace Egami.FrameThreads;

/// <summary>
/// Pictures in output order whose decoding may still run on frame workers: one leaves only when it is first and its
/// <see cref="FrameProgress"/> is complete, so output order stays as the codec gave it however the workers finish.
/// </summary>
/// <typeparam name="T">What the codec keeps for each picture until it leaves.</typeparam>
internal sealed class FrameOutputQueue<T>
{
    private readonly Queue<(T Item, FrameProgress? Progress)> _queue = new();

    /// <summary>Gets how many pictures wait.</summary>
    internal int Count => _queue.Count;

    /// <summary>Adds a picture after the others; a null progress means it is already decoded.</summary>
    internal void Enqueue(T item, FrameProgress? progress) => _queue.Enqueue((item, progress));

    /// <summary>Takes the first picture when it is decoded, or with <paramref name="wait"/> once it is.</summary>
    internal bool TryDequeue(bool wait, out T item)
    {
        if (!_queue.TryPeek(out (T Item, FrameProgress? Progress) head))
        {
            item = default!;
            return false;
        }

        if (head.Progress is { } progress && !progress.IsComplete)
        {
            if (!wait)
            {
                item = default!;
                return false;
            }

            progress.WaitComplete();
        }

        item = _queue.Dequeue().Item;
        return true;
    }

    /// <summary>Drops every picture, handing each to <paramref name="drop"/>.</summary>
    internal void Clear(Action<T> drop)
    {
        while (_queue.TryDequeue(out (T Item, FrameProgress? Progress) entry))
        {
            drop(entry.Item);
        }
    }
}
