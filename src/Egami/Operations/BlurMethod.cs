namespace Egami.Operations;

/// <summary>How <see cref="RasterOps.Blur(float, ColorSpace, BlurMethod)"/> computes a Gaussian blur.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Filters.cs" region="fast-blur"/>
/// </example>
public enum BlurMethod
{
    /// <summary>
    /// The exact Gaussian kernel, radius ceil(3σ): what <see cref="RasterOps.Blur(float, ColorSpace)"/> does. Its cost grows with σ,
    /// except on opaque 8-bit images blurred on their encoded values from σ = 8 up: those are blurred at a reduced size by a
    /// recursive filter, whose cost does not, within a level of the kernel.
    /// </summary>
    Exact,

    /// <summary>
    /// Three box passes per axis with fractional end weights, whose variance equals σ² exactly (Gwosdek et al., 2011): the cost per
    /// pixel does not grow with σ, and from σ = 3 up the result is within 50 dB PSNR of <see cref="Exact"/>. Below σ = 2 it runs
    /// the exact kernel, which is as cheap there. On 8-bit straight pixel types, from σ = 8 up (24 in linear light) the passes run
    /// on a copy scaled down by 2, 4 or 8, which is faster and stays within a level of the passes at full size.
    /// </summary>
    Fast,
}
