using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Egami.Tracing;

/// <summary>
/// The spans of a package's own activity source, built the way Egami's core traces its calls: nothing is started while nobody
/// listens, a call inside another call of the same source is part of it, and a failure sets status <c>Error</c>,
/// <c>error.type</c> and an exception event. Linked into each package that traces, with its own source.
/// </summary>
internal static class PackageTracing
{
    /// <summary>The <c>error.type</c> of a session that was collected without being disposed.</summary>
    public const string NotDisposed = "egami.not_disposed";

    /// <summary>
    /// Starts a call's activity, or returns <see langword="null"/> when nobody listens or an activity of the same source is
    /// current (a call made inside another of the package's calls).
    /// </summary>
    /// <param name="source">The package's source.</param>
    /// <param name="name">The activity's name.</param>
    public static Activity? Start(ActivitySource source, string name)
    {
        if (!source.HasListeners() || Activity.Current is { } current && current.Source == source)
        {
            return null;
        }

        return source.StartActivity(name, ActivityKind.Internal);
    }

    /// <summary>Gets the activity when its listener asked for tags and events, or <see langword="null"/>.</summary>
    public static Activity? Recorded(Activity? activity) => activity is { IsAllDataRequested: true } ? activity : null;

    /// <summary>Marks the activity failed; returns <see langword="false"/>, for an exception filter that lets the exception pass.</summary>
    public static bool Fail(Activity? activity, Exception exception)
    {
        if (activity is not null && activity.Status != ActivityStatusCode.Error)
        {
            activity.SetStatus(ActivityStatusCode.Error, exception.Message);
            if (activity.IsAllDataRequested)
            {
                activity.SetTag("error.type", exception.GetType().FullName);
                activity.AddException(exception);
            }
        }

        return false;
    }
}

/// <summary>
/// The activity of a session (a reader, writer or canvas) from its creation to <c>Dispose</c>. It is parented to the activity
/// current at creation but never stays current, so what the caller starts while the session is open is not nested in it. It
/// exists only while somebody listens; one never disposed ends from its finalizer with <c>error.type</c>
/// <see cref="PackageTracing.NotDisposed"/>.
/// </summary>
internal sealed class PackageSession
{
    /// <summary>The most frame events one session records.</summary>
    public const int MaxEvents = 100;

    private readonly Activity _activity;
    private long _last;
    private int _events;
    private bool _ended;

    private PackageSession(Activity activity)
    {
        _activity = activity;
        _last = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Starts a session, or returns <see langword="null"/> when nobody listens or the session is part of another call of the same
    /// source.
    /// </summary>
    /// <param name="source">The package's source.</param>
    /// <param name="name">The activity's name.</param>
    public static PackageSession? Start(ActivitySource source, string name)
    {
        if (!source.HasListeners())
        {
            return null;
        }

        Activity? previous = Activity.Current;
        if (previous is not null && previous.Source == source)
        {
            return null;
        }

        Activity? activity = source.StartActivity(name, ActivityKind.Internal);
        if (activity is null)
        {
            return null;
        }

        // The session outlives this call: it must not become the parent of whatever the caller starts next.
        Activity.Current = previous;
        return new PackageSession(activity);
    }

    /// <summary>Gets the activity when its listener asked for tags and events, or <see langword="null"/>.</summary>
    public Activity? Recorded => _ended ? null : PackageTracing.Recorded(_activity);

    /// <summary>Sets a tag, when the listener asked for tags.</summary>
    public void Tag(string name, object? value) => Recorded?.SetTag(name, value);

    /// <summary>
    /// Gets the activity for one more event and the seconds since the session started or its last event, or
    /// <see langword="false"/> once <see cref="MaxEvents"/> are recorded or the listener asked for no events.
    /// </summary>
    public bool NextEvent([NotNullWhen(true)] out Activity? activity, out double seconds)
    {
        activity = Recorded;
        seconds = 0;
        if (activity is null || _events >= MaxEvents)
        {
            activity = null;
            return false;
        }

        long now = Stopwatch.GetTimestamp();
        seconds = Stopwatch.GetElapsedTime(_last, now).TotalSeconds;
        _last = now;
        _events++;
        return true;
    }

    /// <summary>Marks the session failed; returns <see langword="false"/>, for an exception filter.</summary>
    public bool Fail(Exception exception) => !_ended && PackageTracing.Fail(_activity, exception);

    /// <summary>Stops the session's activity.</summary>
    public void End()
    {
        if (_ended)
        {
            return;
        }

        _ended = true;
#pragma warning disable CA1816 // The session is not IDisposable: End is its Dispose, called by its reader's or writer's.
        GC.SuppressFinalize(this);
#pragma warning restore CA1816
        Stop();
    }

    private void Stop()
    {
        Activity? current = Activity.Current;
        _activity.Stop();
        Activity.Current = current == _activity ? _activity.Parent : current;
    }

    /// <summary>Ends a session never disposed as failed.</summary>
    ~PackageSession()
    {
        if (_ended)
        {
            return;
        }

        _ended = true;
        try
        {
            _activity.SetStatus(ActivityStatusCode.Error, "The session was not disposed.");
            if (_activity.IsAllDataRequested)
            {
                _activity.SetTag("error.type", PackageTracing.NotDisposed);
            }

            Stop();
        }
        catch (Exception)
        {
            // A listener that throws on the finalizer thread would end the process; the activity is lost instead.
        }
    }
}
