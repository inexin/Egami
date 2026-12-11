using System.Diagnostics;

using Egami.Tracing;

namespace Egami.Video;

/// <summary>
/// Names the <see cref="ActivitySource"/> through which Egami.Video times its readers, writers, transcodes and edit renders, for
/// OpenTelemetry or any other <see cref="ActivityListener"/>. It is apart from Egami's own source
/// (<see cref="EgamiTracing.SourceName"/>), so a service turns each on alone. Nothing is started, timed or allocated while nobody
/// listens to it.
/// </summary>
/// <remarks>
/// <see cref="VideoReader"/>, <see cref="VideoWriter"/>, <see cref="AudioReader"/> and <see cref="AudioWriter"/> each start one
/// activity at open or create that runs to <c>Dispose</c> and never becomes <see cref="Activity.Current"/>;
/// <see cref="MediaFile"/>'s remuxes and transcodes and <c>VideoEdit.Render</c> are one activity each, with an
/// <c>egami.track</c> event per track. The names and tags are never renamed once shipped; docs/articles/diagnostics.md lists them
/// all.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Diagnostics.cs" region="tracing-packages"/>
/// </example>
public static class VideoTracing
{
    /// <summary>The name of Egami.Video's activity source, "Egami.Video": pass it to OpenTelemetry's <c>AddSource</c>.</summary>
    public const string SourceName = "Egami.Video";
}

/// <summary>Egami.Video's activity source and the names of its activities.</summary>
internal static class VideoTracer
{
    public const string Read = "Egami.Video.Read";
    public const string Write = "Egami.Video.Write";
    public const string AudioRead = "Egami.Video.AudioRead";
    public const string AudioWrite = "Egami.Video.AudioWrite";
    public const string Remux = "Egami.Video.Remux";
    public const string Transcode = "Egami.Video.Transcode";
    public const string Render = "Egami.Video.Render";

    internal static readonly ActivitySource Source = new(VideoTracing.SourceName, typeof(VideoTracer).Assembly.GetName().Version?.ToString(3));

    /// <summary>Starts a reader's or writer's session, or returns <see langword="null"/>.</summary>
    public static PackageSession? Session(string name) => PackageSession.Start(Source, name);

    /// <summary>Starts a call's activity, or returns <see langword="null"/>.</summary>
    public static Activity? Start(string name) => PackageTracing.Start(Source, name);

    /// <summary>Tags a video track: its codec and size.</summary>
    public static void Tag(Activity? activity, VideoTrackInfo track)
    {
        if (PackageTracing.Recorded(activity) is Activity a)
        {
            a.SetTag("egami.codec", track.CodecId);
            a.SetTag("egami.width", track.Width);
            a.SetTag("egami.height", track.Height);
        }
    }

    /// <summary>Tags an audio track: its codec, rate and channels.</summary>
    public static void Tag(Activity? activity, AudioTrackInfo track)
    {
        if (PackageTracing.Recorded(activity) is Activity a)
        {
            a.SetTag("egami.codec", track.CodecId);
            a.SetTag("egami.sample_rate", track.SampleRate);
            a.SetTag("egami.channels", track.Channels);
        }
    }

    /// <summary>Adds one <c>egami.track</c> event per track, with the packets written to it.</summary>
    public static void Tracks(Activity? activity, IEnumerable<TrackInfo> tracks, Dictionary<int, long>? packets)
    {
        if (PackageTracing.Recorded(activity) is not Activity a)
        {
            return;
        }

        foreach (TrackInfo track in tracks)
        {
            a.AddEvent(new ActivityEvent("egami.track", tags: new ActivityTagsCollection
            {
                ["egami.track.number"] = track.Number,
                ["egami.track.kind"] = KindName(track.Kind),
                ["egami.codec"] = track.CodecId,
                ["egami.packets"] = packets is not null && packets.TryGetValue(track.Number, out long n) ? n : 0L,
            }));
        }
    }

    /// <summary>
    /// Adds an <c>egami.blocking_read</c> event to the current activity: an asynchronous packet call read the stream synchronously,
    /// because the packet was larger than the bytes fetched ahead.
    /// </summary>
    public static void BlockingRead(string format, int bytes)
    {
        if (PackageTracing.Recorded(Activity.Current) is Activity a)
        {
            a.AddEvent(new ActivityEvent("egami.blocking_read", tags: new ActivityTagsCollection
            {
                ["egami.format"] = format,
                ["egami.bytes"] = (long)Math.Max(bytes, 0),
            }));
        }
    }

    private static string KindName(TrackKind kind) => kind switch
    {
        TrackKind.Video => "video",
        TrackKind.Audio => "audio",
        TrackKind.Subtitle => "subtitle",
        _ => "other",
    };
}
