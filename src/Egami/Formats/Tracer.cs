using System.Diagnostics;

namespace Egami.Formats;

/// <summary>
/// Starts the activities of <see cref="EgamiTracing.SourceName"/>. While nobody listens, <see cref="Start"/> checks one flag and
/// returns an empty span, so the I/O entry points pay nothing.
/// </summary>
internal static class Tracer
{
    public const string Load = "Egami.Load";
    public const string Probe = "Egami.Probe";
    public const string Save = "Egami.Save";
    public const string Transcode = "Egami.Transcode";
    public const string Decode = "Egami.Decode";
    public const string Encode = "Egami.Encode";

    internal static readonly ActivitySource Source = new(EgamiTracing.SourceName, typeof(Tracer).Assembly.GetName().Version?.ToString(3));

    /// <summary>
    /// Starts an activity, or returns an empty span when nobody listens or the same operation already runs on this flow (a
    /// Load of a path that loads its stream, or a load that converts its colors by loading again).
    /// </summary>
    /// <param name="name">The activity's name.</param>
    /// <param name="stream">The stream read or written, whose position counts <c>egami.bytes</c> when it can seek.</param>
    public static TraceSpan Start(string name, Stream? stream = null)
    {
        if (!Source.HasListeners() || (Activity.Current is { } current && current.Source == Source && current.OperationName == name))
        {
            return default;
        }

        return new TraceSpan(Source.StartActivity(name, ActivityKind.Internal), stream);
    }
}

/// <summary>One activity of <see cref="Tracer"/>, or none; every member does nothing on an empty span.</summary>
internal readonly struct TraceSpan : IDisposable
{
    private readonly Activity? _activity;
    private readonly Stream? _stream;
    private readonly long _start;

    public TraceSpan(Activity? activity, Stream? stream)
    {
        _activity = activity;
        if (activity is { IsAllDataRequested: true } && stream is { CanSeek: true })
        {
            _stream = stream;
            _start = stream.Position;
        }
    }

    private Activity? Recorded => _activity is { IsAllDataRequested: true } activity ? activity : null;

    /// <summary>Tags the format, size and frame count of a raster loaded or saved.</summary>
    public void Tag(Raster raster, string? format = null)
    {
        if (Recorded is Activity activity)
        {
            activity.SetTag("egami.format", format ?? raster.Metadata.FormatName);
            activity.SetTag("egami.width", raster.Width);
            activity.SetTag("egami.height", raster.Height);
            activity.SetTag("egami.frames", raster.FrameCount);
        }
    }

    /// <summary>Tags what a header says.</summary>
    public void Tag(RasterInfo info)
    {
        if (Recorded is Activity activity)
        {
            activity.SetTag("egami.format", info.Format.Name);
            activity.SetTag("egami.width", info.Width);
            activity.SetTag("egami.height", info.Height);
            if (info.FrameCount is int frames)
            {
                activity.SetTag("egami.frames", frames);
            }
        }
    }

    /// <summary>Tags the format and how many images a LoadAll or SaveAll handled.</summary>
    public void Tag(string? format, int images)
    {
        if (Recorded is Activity activity)
        {
            activity.SetTag("egami.format", format);
            activity.SetTag("egami.images", images);
        }
    }

    /// <summary>Marks the activity failed; returns <see langword="false"/>, for an exception filter that lets the exception pass.</summary>
    public bool Fail(Exception exception)
    {
        if (_activity is Activity activity)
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

    /// <summary>Tags the bytes read or written and stops the activity.</summary>
    public void Dispose()
    {
        if (_activity is null)
        {
            return;
        }

        // A stream the call disposed (or a file it closed) no longer seeks: its bytes are then not known.
        if (_stream is { CanSeek: true } stream)
        {
            _activity.SetTag("egami.bytes", Math.Abs(stream.Position - _start));
        }

        _activity.Dispose();
    }
}

/// <summary>
/// The activity of a <see cref="RasterDecoder"/> or <see cref="RasterEncoder{TPixel}"/> session, from Open to Dispose. It is
/// parented to the activity current at Open but never stays current itself, so the caller's later activities are not nested in
/// an open session. It exists only while somebody listens: a session nobody listens to holds <see langword="null"/>.
/// </summary>
/// <remarks>
/// A session that is never disposed is collected with its decoder or encoder; this object's finalizer then ends the activity as
/// failed with <c>error.type</c> <c>egami.not_disposed</c>. Only sessions somebody listens to have one, so untraced sessions stay
/// free of finalization.
/// </remarks>
internal sealed class TraceSession
{
    /// <summary>The most <c>egami.frame</c> events one session records, as the diagnostics cap their warnings.</summary>
    public const int MaxFrameEvents = 100;

    /// <summary>The <c>error.type</c> of a session that was collected without being disposed.</summary>
    public const string NotDisposed = "egami.not_disposed";

    private readonly Activity _activity;
    private Stream? _stream;
    private long _start;
    private long _last;
    private long _bytes;
    private long _rows;
    private int _frames;
    private int _framesNoted;
    private int _events;
    private bool _ended;
    private Exception? _failed;

    private TraceSession(Activity activity)
    {
        _activity = activity;
        _last = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Starts a session's activity, or returns <see langword="null"/> when nobody listens or the session is part of a traced call
    /// (a Load or Transcode that runs a decoder of its own).
    /// </summary>
    /// <param name="name">The activity's name.</param>
    /// <param name="stream">The stream read or written, whose position counts <c>egami.bytes</c> when it can seek.</param>
    /// <param name="incremental">Tags <c>egami.incremental</c>, for a decoder.</param>
    public static TraceSession? Start(string name, Stream? stream, bool? incremental = null)
    {
        if (!Tracer.Source.HasListeners())
        {
            return null;
        }

        Activity? previous = Activity.Current;
        if (previous is not null && previous.Source == Tracer.Source)
        {
            return null;
        }

        Activity? activity = Tracer.Source.StartActivity(name, ActivityKind.Internal);
        if (activity is null)
        {
            return null;
        }

        // The session outlives this call: it must not become the parent of whatever the caller starts next.
        Activity.Current = previous;
        TraceSession session = new(activity);
        session.Watch(stream);
        if (incremental is bool value && activity.IsAllDataRequested)
        {
            activity.SetTag("egami.incremental", value);
        }

        return session;
    }

    private Activity? Recorded => _activity.IsAllDataRequested ? _activity : null;

    /// <summary>Counts <c>egami.bytes</c> from the stream's position from now on, when it can seek.</summary>
    public void Watch(Stream? stream)
    {
        if (stream is { CanSeek: true })
        {
            _stream = stream;
            _start = stream.Position;
        }
    }

    /// <summary>Tags the format and size, once known.</summary>
    public void Header(string? format, int width, int height)
    {
        if (Recorded is Activity activity)
        {
            activity.SetTag("egami.format", format);
            activity.SetTag("egami.width", width);
            activity.SetTag("egami.height", height);
        }
    }

    /// <summary>Counts bytes given to an incremental decode.</summary>
    public void AddBytes(int count) => _bytes += count;

    /// <summary>Counts rows read, skipped or written.</summary>
    public void AddRows(long count) => _rows += count;

    /// <summary>Counts a frame started.</summary>
    public void FrameStarted() => _frames++;

    /// <summary>Records the end of the frame last started as an <c>egami.frame</c> event, once.</summary>
    public void FrameEnded()
    {
        if (_framesNoted >= _frames)
        {
            return;
        }

        _framesNoted = _frames;
        if (_events < MaxFrameEvents && Recorded is Activity activity)
        {
            long now = Stopwatch.GetTimestamp();
            activity.AddEvent(new ActivityEvent("egami.frame", tags: new ActivityTagsCollection
            {
                { "egami.frame.index", _frames - 1 },
                { "egami.frame.seconds", Stopwatch.GetElapsedTime(_last, now).TotalSeconds },
            }));
            _last = now;
            _events++;
        }
    }

    /// <summary>Marks the session failed; returns <see langword="false"/>, for an exception filter that lets the exception pass.</summary>
    public bool Fail(Exception exception)
    {
        // A call that fails inside another (a read inside ReadFrame) is recorded once.
        if (!_ended && !ReferenceEquals(exception, _failed))
        {
            _failed = exception;
            _activity.SetStatus(ActivityStatusCode.Error, exception.Message);
            if (_activity.IsAllDataRequested)
            {
                _activity.SetTag("error.type", exception.GetType().FullName);
                _activity.AddException(exception);
            }
        }

        return false;
    }

    /// <summary>Tags the frames, rows and bytes and stops the activity, leaving the caller's current activity as it is.</summary>
    /// <param name="frames">The frames to tag, or <see langword="null"/> for the frames counted.</param>
    public void End(int? frames = null)
    {
        if (_ended)
        {
            return;
        }

        _ended = true;
#pragma warning disable CA1816 // The session is not IDisposable: End is its Dispose, called by the decoder's or encoder's.
        GC.SuppressFinalize(this);
#pragma warning restore CA1816
        Stop(frames ?? _frames);
    }

    private void Stop(int frames)
    {
        if (Recorded is Activity activity)
        {
            activity.SetTag("egami.frames", frames);
            activity.SetTag("egami.rows", _rows);
            if (_stream is { CanSeek: true } stream)
            {
                activity.SetTag("egami.bytes", Math.Abs(stream.Position - _start));
            }
            else if (_bytes > 0)
            {
                activity.SetTag("egami.bytes", _bytes);
            }
        }

        Activity? current = Activity.Current;
        _activity.Stop();
        Activity.Current = current == _activity ? _activity.Parent : current;
    }

    ~TraceSession()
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
                _activity.SetTag("error.type", NotDisposed);
            }

            // The stream may be finalized already: its bytes are not read here.
            _stream = null;
            Stop(_frames);
        }
        catch (Exception)
        {
            // A listener that throws on the finalizer thread would end the process; the activity is lost instead.
        }
    }
}
