namespace Egami.Operations;

/// <summary>
/// The method, noise and steps of <see cref="RasterOps.Deblur(PointSpread, DeblurOptions?)"/>. The defaults run Wiener's filter in
/// linear light with the noise measured from the picture.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Filters.cs" region="deblur"/>
/// </example>
public sealed record class DeblurOptions
{
    /// <summary>Gets the default options.</summary>
    public static DeblurOptions Default { get; } = new();

    /// <summary>Gets how the blur is undone. Defaults to <see cref="DeblurMethod.Wiener"/>.</summary>
    public DeblurMethod Method { get; init; }

    /// <summary>
    /// Gets the standard deviation of the picture's noise, on the 0..1 scale of its stored values (2 levels of an 8-bit picture
    /// is 2 / 255), or <see langword="null"/>, the default, to measure it from the picture. More noise holds the sharpening back
    /// further; 0 asks for the least holding back, which suits a picture with no noise but its rounding.
    /// </summary>
    public float? Noise { get; init; }

    /// <summary>
    /// Gets how many steps <see cref="DeblurMethod.RichardsonLucy"/> takes, from 1 to 1000; the default is 30. More steps sharpen
    /// further and take longer; Wiener's filter ignores it.
    /// </summary>
    public int Iterations { get; init; } = 30;

    /// <summary>
    /// Gets where the blur is undone. Defaults to <see cref="ColorSpace.Linear"/>, as a lens or a moving camera blurs light; use
    /// <see cref="ColorSpace.Encoded"/> for a blur that was applied to stored values, such as <c>Blur</c>'s default.
    /// </summary>
    public ColorSpace ColorSpace { get; init; } = ColorSpace.Linear;
}
