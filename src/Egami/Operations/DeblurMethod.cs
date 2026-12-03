namespace Egami.Operations;

/// <summary>How <see cref="RasterOps.Deblur(PointSpread, DeblurOptions?)"/> undoes a blur.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Filters.cs" region="deblur"/>
/// </example>
public enum DeblurMethod
{
    /// <summary>
    /// Wiener's filter: one pass that divides the picture's spectrum by the blur's, holding back where the blur left less detail
    /// than there is noise, so noise is not amplified without bound. Fast, and the cost does not grow with the blur.
    /// </summary>
    Wiener = 0,

    /// <summary>
    /// The Richardson-Lucy method, damped after White: <see cref="DeblurOptions.Iterations"/> steps that each blur the estimate,
    /// compare it with the picture and correct it, keeping it non-negative and holding back where the two agree within the noise.
    /// Slower than Wiener's filter, its cost growing with the blur's size and the steps, and it rings less at hard edges.
    /// </summary>
    RichardsonLucy = 1,
}
