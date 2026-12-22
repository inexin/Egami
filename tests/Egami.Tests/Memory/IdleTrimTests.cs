using System.Runtime.CompilerServices;

namespace Egami.Tests.Memory;

/// <summary>The pixel memory cache frees what it keeps once it has not been used for a while.</summary>
public class IdleTrimTests
{
    private const int Block = 4 * 1024 * 1024;

    [Fact]
    public void FreesKeptBlocksAfterTheIdleLimit()
    {
        ManualTime time = new();
        PooledPixelMemorySource source = new() { Time = time };
        source.Allocate(Block, ClearMode.None).Dispose();
        source.Allocate(2 * Block, ClearMode.None).Dispose();
        Assert.Equal(3L * Block, source.RetainedBytes);
        Assert.Equal(1, time.ActiveTimers);

        time.Advance(TimeSpan.FromSeconds(9));
        Assert.Equal(3L * Block, source.RetainedBytes);

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(0, source.RetainedBytes);
        Assert.Equal(0, source.Cache.LiveBytes);
        Assert.Equal(0, time.ActiveTimers);
    }

    [Fact]
    public void WaitsAgainAfterEveryUse()
    {
        ManualTime time = new();
        PooledPixelMemorySource source = new() { Time = time };
        source.Allocate(Block, ClearMode.None).Dispose();
        time.Advance(TimeSpan.FromSeconds(6));
        source.Allocate(Block, ClearMode.None).Dispose();
        time.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(Block, source.RetainedBytes);

        time.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal(0, source.RetainedBytes);

        // It watches again once something is kept again.
        source.Allocate(Block, ClearMode.None).Dispose();
        Assert.Equal(1, time.ActiveTimers);
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(0, source.RetainedBytes);
    }

    [Fact]
    public void KeepsABlockRentedPastTheIdleLimitUntilItIsIdleAgain()
    {
        ManualTime time = new();
        PooledPixelMemorySource source = new() { Time = time };
        source.Allocate(Block, ClearMode.None).Dispose();
        using (source.Allocate(Block, ClearMode.None))
        {
            time.Advance(TimeSpan.FromSeconds(30));
            Assert.Equal(0, time.ActiveTimers);
        }

        Assert.Equal(Block, source.RetainedBytes);
        time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(0, source.RetainedBytes);
    }

    [Fact]
    public void RunsNoTimerWhileNothingIsKept()
    {
        ManualTime time = new();
        PooledPixelMemorySource none = new() { Time = time, MaxRetainedBytes = 0 };
        none.Allocate(Block, ClearMode.None).Dispose();
        Assert.Equal(0, time.ActiveTimers);

        PooledPixelMemorySource source = new() { Time = time };
        using (source.Allocate(Block, ClearMode.None))
        {
            Assert.Equal(0, time.ActiveTimers);
        }

        source.Trim();
        Assert.Equal(0, source.RetainedBytes);
        Assert.Equal(0, time.ActiveTimers);
    }

    [Fact]
    public void DoesNotKeepTheCacheAlive()
    {
        ManualTime time = new();
        WeakReference cache = Forget(time);
        for (int i = 0; i < 10 && cache.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(cache.IsAlive);
        time.Advance(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void SurvivesTrimmingWhileThreadsAllocate()
    {
        ManualTime time = new();
        PooledPixelMemorySource source = new() { Time = time };
        using CancellationTokenSource done = new();
        Thread clock = new(() =>
        {
            while (!done.IsCancellationRequested)
            {
                time.Advance(TimeSpan.FromSeconds(10));
            }
        });
        clock.Start();
        Parallel.For(0, 2000, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            using (source.Allocate((1 + (i % 3)) * 2 * 1024 * 1024, ClearMode.None))
            {
            }

            if (i % 97 == 0)
            {
                source.Trim();
            }
        });
        done.Cancel();
        clock.Join();

        time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(0, source.RetainedBytes);
        Assert.Equal(0, source.Cache.LiveBytes);
        Assert.Equal(0, time.ActiveTimers);
    }

    /// <summary>Leaves a source with a kept block behind, used on a thread that has ended.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Forget(ManualTime time)
    {
        WeakReference? cache = null;
        Thread thread = new(() =>
        {
            PooledPixelMemorySource source = new() { Time = time };
            source.Allocate(Block, ClearMode.None).Dispose();
            cache = new WeakReference(source.Cache);
        });
        thread.Start();
        thread.Join();
        return cache!;
    }

    /// <summary>A clock that moves only when told to, firing the timers that come due.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private readonly Lock _lock = new();
        private readonly List<ManualTimer> _timers = [];
        private long _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public int ActiveTimers
        {
            get
            {
                lock (_lock)
                {
                    return _timers.Count;
                }
            }
        }

        public override long GetTimestamp() => Interlocked.Read(ref _now);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ManualTimer timer = new(this, callback, state);
            lock (_lock)
            {
                timer.Due = _now + dueTime.Ticks;
                _timers.Add(timer);
            }

            return timer;
        }

        public void Advance(TimeSpan by)
        {
            ManualTimer[] due;
            lock (_lock)
            {
                Interlocked.Add(ref _now, by.Ticks);
                due = [.. _timers.Where(t => t.Due <= _now)];
                foreach (ManualTimer timer in due)
                {
                    timer.Due = long.MaxValue;
                }
            }

            foreach (ManualTimer timer in due)
            {
                timer.Fire();
            }
        }

        private sealed class ManualTimer(ManualTime time, TimerCallback callback, object? state) : ITimer
        {
            public long Due { get; set; }

            public void Fire() => callback(state);

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (time._lock)
                {
                    Due = time._now + dueTime.Ticks;
                    return time._timers.Contains(this);
                }
            }

            public void Dispose()
            {
                lock (time._lock)
                {
                    time._timers.Remove(this);
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
