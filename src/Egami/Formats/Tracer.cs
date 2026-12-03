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
        Images = meter.CreateCounter<long>("egami.images", "{image}", "The images Egami's calls loaded, saved and transcoded.");
        meter.CreateObservableGauge("egami.memory.pixels", static () => PooledPixelMemorySource.Shared.Usage.LiveBytes, "By", "The bytes of pixel memory PooledPixelMemorySource.Shared has handed out and not had back.");
    }
#pragma warning restore CA1810

    /// <summary>Gets whether a <see cref="MeterListener"/> listens to any instrument a call records.</summary>
    private static bool Measuring => Duration.Enabled || IoBytes.Enabled || Images.Enabled;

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
    private static string OperationOf(string name) => name switch
    {
        Load => "load",
        Probe => "probe",
        Save => "save",
        _ => "transcode",
    };

    /// <summary>Ends the metrics span of the outermost call, recording its duration, bytes and images.</summary>
    internal static void Record(SpanMetrics metrics, long bytes, string? error)
    {
        Running.Value = null;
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
            IoBytes.Add(bytes, operation, format, new KeyValuePair<string, object?>("egami.direction", metrics.Operation == "save" ? "written" : "read"));
        }

        if (error is null && metrics.Images > 0 && Images.Enabled)
        {
            Images.Add(metrics.Images, operation, format);
        }
    }
}

/// <summary>What the metrics of one outermost call have seen so far.</summary>
internal sealed class SpanMetrics(string operation)
{
    public string Operation { get; } = operation;

    public long Started { get; } = Stopwatch.GetTimestamp();

    public string? Format { get; set; }

    /// <summary>Gets or sets the images the call handled: one for a load, save or transcode until told otherwise, none for a probe.</summary>
    public int Images { get; set; } = operation == "probe" ? 0 : 1;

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
