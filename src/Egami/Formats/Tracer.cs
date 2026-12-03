using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Egami.Formats;

/// <summary>
/// Starts the activities of <see cref="EgamiTracing.SourceName"/> and records the instruments of <see cref="EgamiTracing.MeterName"/>.
/// While nobody listens to either, <see cref="Start"/> checks two flags and returns an empty span, so the I/O entry points pay
/// nothing.
/// </summary>
internal static class Tracer
{
    public const string Load = "Egami.Load";
    public const string Probe = "Egami.Probe";
    public const string Save = "Egami.Save";
    public const string Transcode = "Egami.Transcode";
    public const string Decode = "Egami.Decode";
    public const string Encode = "Egami.Encode";
    public const string Apply = "Egami.Apply";
    public const string Derive = "Egami.Derive";

    /// <summary>The most <c>egami.step</c> events one chain records.</summary>
    public const int MaxStepEvents = 100;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, string> StepNames = new();

    internal static readonly ActivitySource Source = new(EgamiTracing.SourceName, typeof(Tracer).Assembly.GetName().Version?.ToString(3));

    /// <summary>Records how long each outermost Egami call took.</summary>
    internal static readonly Histogram<double> Duration;

    /// <summary>Counts the bytes Egami's calls read and wrote.</summary>
    internal static readonly Counter<long> IoBytes;

    /// <summary>Counts the images loaded, saved and transcoded.</summary>
    internal static readonly Counter<long> Images;

    /// <summary>The metrics span of the outermost Egami call on this flow: calls inside it are not counted again.</summary>
    private static readonly AsyncLocal<SpanMetrics?> Running = new();

#pragma warning disable CA1810 // The instruments need the meter, created first.
    static Tracer()
    {
        Meter meter = new(EgamiTracing.MeterName, typeof(Tracer).Assembly.GetName().Version?.ToString(3));
        Duration = meter.CreateHistogram<double>("egami.operation.duration", "s", "How long an Egami call took.");
        IoBytes = meter.CreateCounter<long>("egami.io.bytes", "By", "The bytes Egami's calls read and wrote.");
        Images = meter.CreateCounter<long>("egami.io.images", "{image}", "The images Egami's calls read and wrote.");
        meter.CreateObservableGauge("egami.memory.pixels", static () => PooledPixelMemorySource.Shared.Usage.LiveBytes, "By", "The bytes of pixel memory PooledPixelMemorySource.Shared has handed out and not had back.");
    }
#pragma warning restore CA1810

    /// <summary>Gets whether a <see cref="MeterListener"/> listens to any instrument a call records.</summary>
    internal static bool Measuring => Duration.Enabled || IoBytes.Enabled || Images.Enabled;

    /// <summary>Gets whether no Egami call's metrics are running on this flow, so a new one is the outermost.</summary>
    internal static bool Outermost => Running.Value is null;

    /// <summary>
    /// Starts an activity, or returns an empty span when nobody listens or the same operation already runs on this flow (a
    /// Load of a path that loads its stream, or a load that converts its colors by loading again).
    /// </summary>
    /// <param name="name">The activity's name.</param>
    /// <param name="stream">The stream read or written, whose position counts <c>egami.bytes</c> when it can seek.</param>
    public static TraceSpan Start(string name, Stream? stream = null)
    {
        bool tracing = Source.HasListeners();
        if (!tracing && !Measuring)
        {
            return default;
        }

        Activity? activity = null;
        if (tracing && !(Activity.Current is { } current && current.Source == Source && current.OperationName == name))
        {
            activity = Source.StartActivity(name, ActivityKind.Internal);
        }

        SpanMetrics? metrics = null;
        if (Measuring && Running.Value is null)
        {
            metrics = new SpanMetrics(OperationOf(name));
            Running.Value = metrics;
        }

        return activity is null && metrics is null ? default : new TraceSpan(activity, metrics, stream);
    }

    /// <summary>Gets the <c>egami.operation</c> value of an activity name.</summary>
    internal static string OperationOf(string name) => name switch
    {
        Load => "load",
        Probe => "probe",
        Save => "save",
        Decode => "decode",
        Encode => "encode",
        Apply => "apply",
        Derive => "derive",
        _ => "transcode",
    };

    /// <summary>Ends the metrics span of the outermost call, recording its duration, bytes and images.</summary>
    /// <param name="metrics">What the call saw.</param>
    /// <param name="bytes">The bytes it read or wrote.</param>
    /// <param name="error">The <c>error.type</c> it failed with, or <see langword="null"/>.</param>
    /// <param name="outermost">Whether the call held <see cref="Outermost"/>, which ends with it; a session does not.</param>
    internal static void Record(SpanMetrics metrics, long bytes, string? error, bool outermost = true)
    {
        if (outermost)
        {
            Running.Value = null;
        }

        KeyValuePair<string, object?> operation = new("egami.operation", metrics.Operation);
        KeyValuePair<string, object?> format = new("egami.format", metrics.Format);
        if (Duration.Enabled)
        {
            double seconds = Stopwatch.GetElapsedTime(metrics.Started).TotalSeconds;
            if (error is null)
            {
                Duration.Record(seconds, operation, format);
            }
            else
            {
                Duration.Record(seconds, operation, format, new KeyValuePair<string, object?>("error.type", error));
            }
        }

        if (bytes > 0 && IoBytes.Enabled)
        {
            IoBytes.Add(bytes, operation, format, new KeyValuePair<string, object?>("egami.direction", metrics.Operation is "save" or "encode" ? "written" : "read"));
        }

        if (error is null && metrics.Images > 0 && Images.Enabled)
        {
            Images.Add(metrics.Images, operation, format);
        }
    }

    /// <summary>
    /// Starts an <see cref="Apply"/> or <see cref="Derive"/>, or returns an empty span when nobody listens or another Egami call
    /// already runs on this flow (an operation that runs a chain of its own, a load that converts its colors with one).
    /// </summary>
    public static TraceSpan StartChain(string name)
    {
        bool tracing = Source.HasListeners();
        if (!tracing && !Measuring)
        {
            return default;
        }

        Activity? activity = tracing && !(Activity.Current is { } current && current.Source == Source)
            ? Source.StartActivity(name, ActivityKind.Internal)
            : null;
        SpanMetrics? metrics = null;
        if (Measuring && Running.Value is null)
        {
            metrics = new SpanMetrics(OperationOf(name));
            Running.Value = metrics;
        }

        return activity is null && metrics is null ? default : new TraceSpan(activity, metrics, null);
    }

    /// <summary>Gets a step's name: its type's name without <c>Operation</c> at the end, such as <c>Resize</c>.</summary>
    public static string StepName(Operations.IRasterOperation step)
    {
        return StepNames.GetOrAdd(step.GetType(), static type =>
        {
            string name = type.Name;
            int tick = name.IndexOf('`', StringComparison.Ordinal);
            name = tick > 0 ? name[..tick] : name;
            return name.Length > "Operation".Length && name.EndsWith("Operation", StringComparison.Ordinal) ? name[..^"Operation".Length] : name;
        });
    }

    /// <summary>Gets the steps' names, space-separated.</summary>
    public static string ChainName(IReadOnlyList<Operations.IRasterOperation> steps)
    {
        return string.Join(' ', steps.Select(StepName));
    }
}

/// <summary>What the metrics of one outermost call have seen so far.</summary>
internal sealed class SpanMetrics(string operation)
{
    public string Operation { get; } = operation;

    public long Started { get; } = Stopwatch.GetTimestamp();

    public string? Format { get; set; }

    /// <summary>Gets or sets the images the call read or wrote: one for a load, save or transcode until told otherwise, none for a probe or an operation chain.</summary>
    public int Images { get; set; } = operation is "probe" or "apply" or "derive" ? 0 : 1;

    public string? Error { get; set; }
}

/// <summary>One activity of <see cref="Tracer"/> and the metrics of its call, or neither; every member does nothing on an empty span.</summary>
internal readonly struct TraceSpan : IDisposable
{
    private readonly Activity? _activity;
    private readonly SpanMetrics? _metrics;
    private readonly Stream? _stream;
    private readonly long _start;

    public TraceSpan(Activity? activity, SpanMetrics? metrics, Stream? stream)
    {
        _activity = activity;
        _metrics = metrics;
        if ((activity is { IsAllDataRequested: true } || metrics is not null) && stream is { CanSeek: true })
        {
            _stream = stream;
            _start = stream.Position;
        }
    }

    private Activity? Recorded => _activity is { IsAllDataRequested: true } activity ? activity : null;

    /// <summary>Tags the format, size and frame count of a raster loaded or saved.</summary>
    public void Tag(Raster raster, string? format = null)
    {
        _metrics?.Format = format ?? raster.Metadata.FormatName;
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
        _metrics?.Format = info.Format.Name;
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
        if (_metrics is SpanMetrics metrics)
        {
            metrics.Format = format;
            metrics.Images = images;
        }

        if (Recorded is Activity activity)
        {
            activity.SetTag("egami.format", format);
            activity.SetTag("egami.images", images);
        }
    }

    /// <summary>Returns a counter of the time each of <paramref name="steps"/> steps takes, or <see langword="null"/> when nothing is recorded.</summary>
    public long[]? StepTimes(int steps) => Recorded is null ? null : new long[steps];

    /// <summary>Returns the steps' names, or <see langword="null"/> when nothing is recorded.</summary>
    public string[]? Names(IReadOnlyList<Operations.IRasterOperation> steps) => Recorded is null ? null : [.. steps.Select(Tracer.StepName)];

    /// <summary>Tags the planned chain, as names, and its step count.</summary>
    public void Tag(IReadOnlyList<Operations.IRasterOperation> steps)
    {
        if (Recorded is Activity activity)
        {
            activity.SetTag("egami.steps", steps.Count);
            activity.SetTag("egami.chain", Tracer.ChainName(steps));
        }
    }

    /// <summary>Tags what a chain ran on and made, and adds an <c>egami.step</c> event with each step's time.</summary>
    /// <param name="names">The planned steps' names.</param>
    /// <param name="ticks">The <see cref="Stopwatch"/> ticks each step took, over every frame.</param>
    /// <param name="input">The size before the chain.</param>
    /// <param name="output">The size after it.</param>
    /// <param name="frames">The frames after it.</param>
    /// <param name="pixelType">The pixel type's name.</param>
    public void Chain(string[]? names, long[]? ticks, Size input, Size output, int frames, string pixelType)
    {
        if (Recorded is not Activity activity || names is null)
        {
            return;
        }

        activity.SetTag("egami.steps", names.Length);
        activity.SetTag("egami.chain", string.Join(' ', names));
        activity.SetTag("egami.width", input.Width);
        activity.SetTag("egami.height", input.Height);
        activity.SetTag("egami.output.width", output.Width);
        activity.SetTag("egami.output.height", output.Height);
        activity.SetTag("egami.frames", frames);
        activity.SetTag("egami.pixel_type", pixelType);
        if (ticks is null)
        {
            return;
        }

        for (int i = 0; i < names.Length && i < Tracer.MaxStepEvents; i++)
        {
            activity.AddEvent(new ActivityEvent("egami.step", tags: new ActivityTagsCollection
            {
                { "egami.step.index", i },
                { "egami.step.name", names[i] },
                { "egami.step.seconds", (double)ticks[i] / Stopwatch.Frequency },
            }));
        }
    }

    /// <summary>Marks the activity failed; returns <see langword="false"/>, for an exception filter that lets the exception pass.</summary>
    public bool Fail(Exception exception)
    {
        _metrics?.Error = exception.GetType().FullName;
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
        // A stream the call disposed (or a file it closed) no longer seeks: its bytes are then not known.
        long bytes = _stream is { CanSeek: true } stream ? Math.Abs(stream.Position - _start) : 0;
        if (_metrics is SpanMetrics metrics)
        {
            Tracer.Record(metrics, bytes, metrics.Error);
        }

        if (_activity is null)
        {
            return;
        }

        if (_stream is { CanSeek: true } && _activity.IsAllDataRequested)
        {
            _activity.SetTag("egami.bytes", bytes);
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

    private readonly Activity? _activity;
    private readonly SpanMetrics? _metrics;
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

    private TraceSession(Activity? activity, SpanMetrics? metrics)
    {
        _activity = activity;
        _metrics = metrics;
        _last = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Starts a session's activity and metrics, or returns <see langword="null"/> when nobody listens to either or the session is
    /// part of another Egami call (a Load or Transcode that runs a decoder of its own).
    /// </summary>
    /// <param name="name">The activity's name.</param>
    /// <param name="stream">The stream read or written, whose position counts <c>egami.bytes</c> when it can seek.</param>
    /// <param name="incremental">Tags <c>egami.incremental</c>, for a decoder.</param>
    public static TraceSession? Start(string name, Stream? stream, bool? incremental = null)
    {
        bool tracing = Tracer.Source.HasListeners();
        if (!tracing && !Tracer.Measuring)
        {
            return null;
        }

        Activity? previous = Activity.Current;
        if ((previous is not null && previous.Source == Tracer.Source) || !Tracer.Outermost)
        {
            return null;
        }

        Activity? activity = tracing ? Tracer.Source.StartActivity(name, ActivityKind.Internal) : null;
        if (activity is not null)
        {
            // The session outlives this call: it must not become the parent of whatever the caller starts next.
            Activity.Current = previous;
            if (incremental is bool value && activity.IsAllDataRequested)
            {
                activity.SetTag("egami.incremental", value);
            }
        }

        SpanMetrics? metrics = Tracer.Measuring ? new SpanMetrics(Tracer.OperationOf(name)) : null;
        if (activity is null && metrics is null)
        {
            return null;
        }

        TraceSession session = new(activity, metrics);
        session.Watch(stream);
        return session;
    }

    private Activity? Recorded => _activity is { IsAllDataRequested: true } activity ? activity : null;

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
        _metrics?.Format = format;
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
            _metrics?.Error = exception.GetType().FullName;
            if (_activity is Activity activity)
            {
                activity.SetStatus(ActivityStatusCode.Error, exception.Message);
                if (activity.IsAllDataRequested)
                {
                    activity.SetTag("error.type", exception.GetType().FullName);
                    activity.AddException(exception);
                }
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
        long bytes = _stream is { CanSeek: true } stream ? Math.Abs(stream.Position - _start) : _bytes;
        if (_metrics is SpanMetrics metrics)
        {
            metrics.Images = frames;
            Tracer.Record(metrics, bytes, metrics.Error, outermost: false);
        }

        if (_activity is null)
        {
            return;
        }

        if (_activity.IsAllDataRequested)
        {
            _activity.SetTag("egami.frames", frames);
            _activity.SetTag("egami.rows", _rows);
            if (_stream is { CanSeek: true } || _bytes > 0)
            {
                _activity.SetTag("egami.bytes", bytes);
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
            _metrics?.Error = NotDisposed;
            _activity?.SetStatus(ActivityStatusCode.Error, "The session was not disposed.");
            if (_activity is { IsAllDataRequested: true })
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
