namespace Egami;

/// <summary>
/// Names the <see cref="System.Diagnostics.ActivitySource"/> through which Egami times its loads, probes, saves, transcodes and
/// decoder and encoder sessions and operation chains, for OpenTelemetry or any other
/// <see cref="System.Diagnostics.ActivityListener"/>. Nothing is started, timed or allocated while nobody listens to it.
/// </summary>
/// <remarks>
/// The activities are <c>Egami.Load</c>, <c>Egami.Probe</c>, <c>Egami.Save</c> and <c>Egami.Transcode</c>, with the tags
/// <c>egami.format</c>, <c>egami.width</c>, <c>egami.height</c>, <c>egami.frames</c>, <c>egami.images</c> and <c>egami.bytes</c>
/// where they are known; <c>Egami.Decode</c> and <c>Egami.Encode</c>, which run from a <see cref="RasterDecoder"/>'s open or a
/// <see cref="RasterEncoder"/>'s create to <c>Dispose</c>, add <c>egami.rows</c> and <c>egami.incremental</c> and record each frame
/// as an <c>egami.frame</c> event; and <c>Egami.Apply</c> and <c>Egami.Derive</c>, one per chain, which tag the planned steps
/// (<c>egami.steps</c>, <c>egami.chain</c>), the sizes before and after and the pixel type, and record each step's time as an
/// <c>egami.step</c> event. A session's activity never becomes <see cref="System.Diagnostics.Activity.Current"/>. A call that fails
/// sets the activity's status to <see cref="System.Diagnostics.ActivityStatusCode.Error"/> and its <c>error.type</c> tag to the
/// exception's type. The names and tags are never renamed once shipped, like the public API; docs/articles/diagnostics.md lists
/// them all.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/Diagnostics.cs" region="tracing"/>
/// </example>
public static class EgamiTracing
{
    /// <summary>The name of Egami's activity source, "Egami": pass it to OpenTelemetry's <c>AddSource</c>.</summary>
    public const string SourceName = "Egami";

    /// <summary>
    /// The name of Egami's <see cref="System.Diagnostics.Metrics.Meter"/>, "Egami": pass it to OpenTelemetry's <c>AddMeter</c>. Its
    /// instruments are <c>egami.operation.duration</c>, <c>egami.io.bytes</c>, <c>egami.io.images</c> and
    /// <c>egami.memory.pixels</c>; nothing is recorded or allocated while no <see cref="System.Diagnostics.Metrics.MeterListener"/>
    /// listens to them.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../tests/Egami.DocSamples/Diagnostics.cs" region="metrics"/>
    /// </example>
    public const string MeterName = "Egami";
}
