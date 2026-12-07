namespace Egami.FrameThreads;

/// <summary>
/// How far a picture being decoded on a frame worker is finished: rows of samples, in one or two lanes, that are final
/// (decoded, filtered and with their borders filled), so a later picture may read them. A frame has one lane; an interlaced
/// frame has a lane per field, as its fields decode on their own. Rows only grow until <see cref="Reset"/>. A worker that fails
/// calls <see cref="Release"/>, which marks every row final so no reader waits for ever; the codec reports the failure itself.
/// </summary>
internal sealed class FrameProgress
{
    private readonly object _gate = new();
    private int _rows0;
    private int _rows1;
    private int _end0;
    private int _end1;
    private int _waiters;

    /// <summary>Gets whether every row of both lanes is final.</summary>
    internal bool IsComplete => Volatile.Read(ref _rows0) >= _end0 && Volatile.Read(ref _rows1) >= _end1;

    /// <summary>Starts a new picture: <paramref name="lane0"/> and <paramref name="lane1"/> rows, none of them final.</summary>
    /// <remarks>Only while no worker or reader uses the progress.</remarks>
    internal void Reset(int lane0, int lane1)
    {
        _end0 = lane0;
        _end1 = lane1;
        Volatile.Write(ref _rows0, 0);
        Volatile.Write(ref _rows1, 0);
    }

    /// <summary>Gets how many rows of a lane are final.</summary>
    internal int Rows(int lane) => lane == 0 ? Volatile.Read(ref _rows0) : Volatile.Read(ref _rows1);

    /// <summary>Marks the first <paramref name="rows"/> rows of a lane final, and wakes the readers waiting for them.</summary>
    internal void Publish(int lane, int rows)
    {
        ref int target = ref lane == 0 ? ref _rows0 : ref _rows1;
        if (rows <= Volatile.Read(ref target))
        {
            return;
        }

        // A full fence, so the count of waiters below is read after the rows are written: a reader counts itself before it
        // looks at the rows, so one of the two sees the other.
        Interlocked.Exchange(ref target, rows);
        Wake();
    }

    /// <summary>Marks every row final: the picture is done, or its worker failed and readers must not wait.</summary>
    internal void Release()
    {
        Interlocked.Exchange(ref _rows0, Math.Max(_end0, Volatile.Read(ref _rows0)));
        Interlocked.Exchange(ref _rows1, Math.Max(_end1, Volatile.Read(ref _rows1)));
        Wake();
    }

    /// <summary>Waits until the first <paramref name="rows"/> rows of a lane are final (all of them when it has fewer).</summary>
    internal void Wait(int lane, int rows)
    {
        ref int target = ref lane == 0 ? ref _rows0 : ref _rows1;
        rows = Math.Min(rows, lane == 0 ? _end0 : _end1);
        if (Volatile.Read(ref target) >= rows)
        {
            return;
        }

        WaitSlow(ref target, rows);
    }

    /// <summary>Waits until every row of both lanes is final.</summary>
    internal void WaitComplete()
    {
        Wait(0, _end0);
        Wait(1, _end1);
    }

    private void WaitSlow(ref int target, int rows)
    {
        // A short spin first: the row being waited for is often a few macroblocks away.
        SpinWait spin = default;
        for (int i = 0; i < 16; i++)
        {
            spin.SpinOnce(sleep1Threshold: -1);
            if (Volatile.Read(ref target) >= rows)
            {
                return;
            }
        }

        lock (_gate)
        {
            Interlocked.Increment(ref _waiters);
            try
            {
                while (Volatile.Read(ref target) < rows)
                {
                    Monitor.Wait(_gate);
                }
            }
            finally
            {
                Interlocked.Decrement(ref _waiters);
            }
        }
    }

    private void Wake()
    {
        if (Volatile.Read(ref _waiters) != 0)
        {
            lock (_gate)
            {
                Monitor.PulseAll(_gate);
            }
        }
    }
}
