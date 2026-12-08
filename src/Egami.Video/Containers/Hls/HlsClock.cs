using System.Diagnostics;

namespace Egami.Video.Containers.Hls;

/// <summary>The time a live playlist is reloaded by, and the waits between attempts; tests replace it to run without waiting.</summary>
internal class HlsClock
{
    private readonly long _start = Stopwatch.GetTimestamp();

    /// <summary>Gets the clock the reader uses unless a test gives another.</summary>
    public static HlsClock System { get; } = new();

    /// <summary>Gets the time since the clock started.</summary>
    public virtual TimeSpan Now => Stopwatch.GetElapsedTime(_start);

    /// <summary>Waits, or throws <see cref="OperationCanceledException"/> when <paramref name="cancellation"/> is cancelled first.</summary>
    public virtual void Wait(TimeSpan time, CancellationToken cancellation)
    {
        if (time > TimeSpan.Zero)
        {
            cancellation.WaitHandle.WaitOne(time);
        }

        cancellation.ThrowIfCancellationRequested();
    }
}
