namespace Egami.Operations;

/// <summary>How <see cref="RasterOps.Inpaint(Mask, InpaintOptions?)"/> fills a hole.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Filters.cs" region="inpaint"/>
/// </example>
public enum InpaintMethod
{
    /// <summary>
    /// Telea's fast marching method: the hole fills from its edge inward, each pixel from the known pixels around it, so lines
    /// and smooth shading carry on into it. Fast, and best for thin holes: scratches, wires, text, dust and small blemishes.
    /// </summary>
    Fast = 0,

    /// <summary>
    /// Criminisi, Pérez and Toyama's exemplar-based method: the hole fills patch by patch, each copied from the best-matching
    /// patch of the known picture, edges first, so texture and structure carry on into it. Slower than <see cref="Fast"/>, and
    /// best for wide holes: removed objects, people, signs and large blemishes.
    /// </summary>
    Patch = 1,
}
