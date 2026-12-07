namespace Egami.FrameThreads;

/// <summary>
/// A picture's work on a frame worker. The codec's caller thread fills it, hands it to <see cref="FrameWorkers.Start"/>, and later
/// waits for it with <see cref="WaitDone"/>. An exception the work throws is kept in <see cref="Error"/> for the caller thread,
/// after <see cref="OnFailed"/> has released whatever readers wait on the picture.
/// </summary>
internal abstract class FrameWork
{
    private readonly object _gate = new();
    private volatile bool _done = true;

    /// <summary>Gets whether the work has finished, or was never started.</summary>
    internal bool IsDone => _done;

    /// <summary>Gets the exception the work ended with, or null.</summary>
    internal Exception? Error { get; private set; }

    /// <summary>Waits until the work has finished.</summary>
    internal void WaitDone()
    {
        if (_done)
        {
            return;
        }

        lock (_gate)
        {
            while (!_done)
            {
                Monitor.Wait(_gate);
            }
        }
    }

    /// <summary>Marks the work started, before it is queued.</summary>
    internal void Begin()
    {
        Error = null;
        _done = false;
    }

    /// <summary>Runs the work on the worker thread.</summary>
    internal void Run()
    {
        try
        {
            Execute();
        }
        catch (Exception e)
        {
            Error = e;
            OnFailed();
        }
        finally
        {
            lock (_gate)
            {
                _done = true;
                Monitor.PulseAll(_gate);
            }
        }
    }

    /// <summary>Does the work.</summary>
    protected abstract void Execute();

    /// <summary>Called on the worker thread when <see cref="Execute"/> throws: wakes readers of the picture.</summary>
    protected abstract void OnFailed();
}

/// <summary>
/// Frame workers: up to a fixed number of threads that run <see cref="FrameWork"/> in the order it is started. Threads of their own
/// rather than the thread pool's, as work blocks while it waits for rows of earlier pictures. Work starts in decode order, so the
/// oldest unfinished work always runs and only waits for older work: no work waits for ever. The codec bounds how much work is
/// in flight. Idle threads end after a second, so a decoder that is dropped without disposing leaves no thread behind.
/// </summary>
internal sealed class FrameWorkers : IDisposable
{
    private readonly object _gate = new();
    private readonly Queue<FrameWork> _queue = new();
    private readonly int _maxThreads;
    private readonly string _name;
    private int _threads;
    private int _idle;
    private bool _disposed;

    /// <summary>Makes workers that run on at most <paramref name="threads"/> threads, named after the codec.</summary>
    internal FrameWorkers(int threads, string name)
    {
        _maxThreads = Math.Max(1, threads);
        _name = name;
    }

    /// <summary>Gets the most threads the workers run on.</summary>
    internal int MaxThreads => _maxThreads;

    /// <summary>Queues work; it runs after the work started before it has been taken by a thread.</summary>
    internal void Start(FrameWork work)
    {
        work.Begin();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _queue.Enqueue(work);

            // An idle thread takes the work; a new thread starts when the idle ones already have queued work to take.
            if (_idle > 0)
            {
                Monitor.Pulse(_gate);
            }

            if (_idle < _queue.Count && _threads < _maxThreads)
            {
                _threads++;
                Thread thread = new(Loop) { IsBackground = true, Name = _name };
                thread.Start();
            }
        }
    }

    /// <summary>Lets the threads end once the queue is empty. Work already queued still runs.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            Monitor.PulseAll(_gate);
        }
    }

    private void Loop()
    {
        while (true)
        {
            FrameWork work;
            lock (_gate)
            {
                while (_queue.Count == 0)
                {
                    if (_disposed)
                    {
                        _threads--;
                        return;
                    }

                    _idle++;
                    bool woken = Monitor.Wait(_gate, 1000);
                    _idle--;
                    if (!woken && _queue.Count == 0)
                    {
                        _threads--;
                        return;
                    }
                }

                work = _queue.Dequeue();
            }

            work.Run();
        }
    }
}
