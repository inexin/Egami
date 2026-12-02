namespace Egami.Operations;

/// <summary>
/// How <see cref="RasterOps.Inpaint(Mask, InpaintOptions?)"/> fills a hole. The defaults, the fast method with a radius of 5,
/// suit scratches, wires and text a few pixels wide; <see cref="InpaintMethod.Patch"/> suits removed objects.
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

    /// <summary>
    /// Gets the side of the square patches <see cref="InpaintMethod.Patch"/> copies, in pixels: odd, 3 to 31, 9 by default. Make it a
    /// little larger than the texture's repeating element. <see cref="InpaintMethod.Fast"/> ignores it.
    /// </summary>
    public int PatchSize { get; init; } = 9;

    /// <summary>
    /// Gets how far from each patch, in pixels of the picture, <see cref="InpaintMethod.Patch"/> looks for one to copy: 0, the
    /// default, searches the whole picture. A limit keeps the fill to what lies nearby and saves time on large pictures.
    /// <see cref="InpaintMethod.Fast"/> ignores it.
    /// </summary>
    public int SearchRadius { get; init; }
}
