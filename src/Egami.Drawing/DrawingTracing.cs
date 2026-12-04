using System.Diagnostics;

using Egami.Tracing;

namespace Egami.Drawing;

/// <summary>
/// Names the <see cref="ActivitySource"/> through which Egami.Drawing times its canvases and bitmap tracing, for OpenTelemetry or
/// any other <see cref="ActivityListener"/>. It is apart from Egami's own source (<see cref="EgamiTracing.SourceName"/>), so a
/// service turns each on alone. Nothing is started, timed or allocated while nobody listens to it.
/// </summary>
/// <remarks>
/// A <see cref="RasterCanvas{TPixel}"/> is one <c>Egami.Drawing.Canvas</c> activity from its creation to <c>Dispose</c>, which
/// never becomes <see cref="Activity.Current"/>; <c>Raster.Trace</c> and <c>TraceAsync</c> are one <c>Egami.Drawing.Trace</c>
/// activity each. The names and tags are never renamed once shipped; docs/articles/diagnostics.md lists them all.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Diagnostics.cs" region="tracing-packages"/>
/// </example>
public static class DrawingTracing
{
    /// <summary>The name of Egami.Drawing's activity source, "Egami.Drawing": pass it to OpenTelemetry's <c>AddSource</c>.</summary>
    public const string SourceName = "Egami.Drawing";
}

/// <summary>Egami.Drawing's activity source and the names of its activities.</summary>
internal static class DrawingTracer
{
    public const string Canvas = "Egami.Drawing.Canvas";
    public const string Trace = "Egami.Drawing.Trace";

    internal static readonly ActivitySource Source = new(DrawingTracing.SourceName, typeof(DrawingTracer).Assembly.GetName().Version?.ToString(3));
}
