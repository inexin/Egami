using System.Diagnostics;

using Egami.Tracing;

namespace Egami.Svg;

/// <summary>
/// Names the <see cref="ActivitySource"/> through which Egami.Svg times its document renders, for OpenTelemetry or any other
/// <see cref="ActivityListener"/>. It is apart from Egami's own source (<see cref="EgamiTracing.SourceName"/>), so a service
/// turns each on alone. Nothing is started, timed or allocated while nobody listens to it.
/// </summary>
/// <remarks>
/// <see cref="SvgDocument.Draw(Drawing.Canvas, Drawing.RectF?, SvgRenderOptions?)"/>, its overload that draws one element and
/// <see cref="SvgDocument.Rasterize{TPixel}(SvgRenderOptions?)"/> are one <c>Egami.Svg.Render</c> activity each. The names and tags
/// are never renamed once shipped; docs/articles/diagnostics.md lists them all.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Diagnostics.cs" region="tracing-packages"/>
/// </example>
public static class SvgTracing
{
    /// <summary>The name of Egami.Svg's activity source, "Egami.Svg": pass it to OpenTelemetry's <c>AddSource</c>.</summary>
    public const string SourceName = "Egami.Svg";
}

/// <summary>Egami.Svg's activity source and the names of its activities.</summary>
internal static class SvgTracer
{
    public const string Render = "Egami.Svg.Render";

    internal static readonly ActivitySource Source = new(SvgTracing.SourceName, typeof(SvgTracer).Assembly.GetName().Version?.ToString(3));

    /// <summary>Starts a render's activity, or returns <see langword="null"/> while nobody listens.</summary>
    public static Activity? Start(int width, int height)
    {
        Activity? activity = PackageTracing.Start(Source, Render);
        if (PackageTracing.Recorded(activity) is { } recorded)
        {
            recorded.SetTag("egami.width", width);
            recorded.SetTag("egami.height", height);
        }

        return activity;
    }
}
