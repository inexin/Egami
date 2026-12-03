using System.Diagnostics;

namespace Egami.Fonts;

/// <summary>
/// Names the <see cref="ActivitySource"/> through which Egami.Fonts times its paragraph layouts, for OpenTelemetry or any other
/// <see cref="ActivityListener"/>. It is apart from Egami's own source (<see cref="EgamiTracing.SourceName"/>), so a service turns
/// each on alone. Nothing is started, timed or allocated while nobody listens to it.
/// </summary>
/// <remarks>
/// Each <see cref="Layout.Paragraph.Layout(float)"/> is one <c>Egami.Fonts.Layout</c> activity, tagged with the characters and
/// lines; single glyphs and shaping runs are not traced. The names and tags are never renamed once shipped;
/// docs/articles/diagnostics.md lists them all.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Diagnostics.cs" region="tracing-packages"/>
/// </example>
public static class FontsTracing
{
    /// <summary>The name of Egami.Fonts' activity source, "Egami.Fonts": pass it to OpenTelemetry's <c>AddSource</c>.</summary>
    public const string SourceName = "Egami.Fonts";
}

/// <summary>Egami.Fonts' activity source and the names of its activities.</summary>
internal static class FontsTracer
{
    public const string Layout = "Egami.Fonts.Layout";

    internal static readonly ActivitySource Source = new(FontsTracing.SourceName, typeof(FontsTracer).Assembly.GetName().Version?.ToString(3));

    /// <summary>Starts a layout's activity, or returns <see langword="null"/> while nobody listens or a layout is running.</summary>
    public static Activity? Start()
    {
        if (!Source.HasListeners() || Activity.Current is { } current && current.Source == Source)
        {
            return null;
        }

        return Source.StartActivity(Layout, ActivityKind.Internal);
    }

    /// <summary>Marks the activity failed; returns <see langword="false"/>, for an exception filter that lets the exception pass.</summary>
    public static bool Fail(Activity activity, Exception exception)
    {
        activity.SetStatus(ActivityStatusCode.Error, exception.Message);
        if (activity.IsAllDataRequested)
        {
            activity.SetTag("error.type", exception.GetType().FullName);
            activity.AddException(exception);
        }

        return false;
    }
}
