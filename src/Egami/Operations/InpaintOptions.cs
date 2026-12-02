namespace Egami.Operations;

/// <summary>
/// How <see cref="RasterOps.Inpaint(Mask, InpaintOptions?)"/> fills a hole. The defaults suit scratches, wires and text a few
/// pixels wide.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Filters.cs" region="inpaint"/>
/// </example>
public sealed record class InpaintOptions
{
    /// <summary>Gets the default options.</summary>
    public static InpaintOptions Default { get; } = new();

    /// <summary>Gets how the hole is filled. Defaults to <see cref="InpaintMethod.Fast"/>.</summary>
    public InpaintMethod Method { get; init; } = InpaintMethod.Fast;

    /// <summary>
    /// Gets how far around each hole pixel, in pixels, the known pixels it is filled from lie: 1 to 50, 5 by default. A larger
    /// radius smooths more and costs more, as the square of the radius.
    /// </summary>
    public int Radius { get; init; } = 5;

    /// <summary>
    /// Gets how many pixels the hole grows by, 0 to 100, before it is filled: each pixel takes the highest coverage within that
    /// distance. Growing by a pixel or two takes in the soft or bright fringe a mask drawn tight to an object misses. Defaults to 0.
    /// </summary>
    public int Grow { get; init; }
}
