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
    public const string Apply = "Egami.Apply";
    public const string Derive = "Egami.Derive";

    /// <summary>The most <c>egami.step</c> events one chain records.</summary>
    public const int MaxStepEvents = 100;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, string> StepNames = new();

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

    /// <summary>
    /// Starts an <see cref="Apply"/> or <see cref="Derive"/>, or returns an empty span when nobody listens or another Egami call
    /// already runs on this flow (an operation that runs a chain of its own, a load that converts its colors with one).
    /// </summary>
    public static TraceSpan StartChain(string name)
    {
        if (!Source.HasListeners() || (Activity.Current is { } current && current.Source == Source))
        {
            return default;
        }

        return new TraceSpan(Source.StartActivity(name, ActivityKind.Internal), null);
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
