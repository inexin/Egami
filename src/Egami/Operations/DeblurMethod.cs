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
}
