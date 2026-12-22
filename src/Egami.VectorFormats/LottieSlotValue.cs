using System.Numerics;

using Egami.Pixels;

namespace Egami.VectorFormats;

/// <summary>
/// A value for one of an animation's slots, given by name in <see cref="LottieLoadOptions.Slots"/>: the file says which
/// properties take it. A value replaces the file's and a theme's.
/// </summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie-slots"/>
/// </example>
public sealed class LottieSlotValue
{
    private LottieSlotValue()
    {
    }

    internal RgbaF32? ColorValue { get; private init; }

    internal float? NumberValue { get; private init; }

    internal Vector2? VectorValue { get; private init; }

    internal string? TextValue { get; private init; }

    internal ReadOnlyMemory<byte>? ImageValue { get; private init; }

    /// <summary>A colour, for a slot that fills or strokes. Lottie's colours have no alpha, so it is not used.</summary>
    /// <param name="color">The colour.</param>
    /// <returns>The value.</returns>
    public static LottieSlotValue FromColor(RgbaF32 color) => new() { ColorValue = color };

    /// <summary>A number, such as an opacity from 0 to 100, a rotation in degrees or a stroke's width.</summary>
    /// <param name="value">The number.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The number is not finite.</exception>
    public static LottieSlotValue FromNumber(float value)
        => float.IsFinite(value) ? new() { NumberValue = value } : throw new ArgumentOutOfRangeException(nameof(value), value, "The number must be finite.");

    /// <summary>A pair of numbers, such as a position, a size or a scale in percent.</summary>
    /// <param name="value">The pair.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A number is not finite.</exception>
    public static LottieSlotValue FromVector(Vector2 value)
        => float.IsFinite(value.X) && float.IsFinite(value.Y) ? new() { VectorValue = value } : throw new ArgumentOutOfRangeException(nameof(value), value, "Both numbers must be finite.");

    /// <summary>The text of a text layer; its font, size and colours stay the file's.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static LottieSlotValue FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return new() { TextValue = text };
    }

    /// <summary>A picture for an image layer, which keeps the layer's size.</summary>
    /// <param name="file">The bytes of a picture file, such as a PNG or JPEG; they are read when the animation is loaded.</param>
    /// <returns>The value.</returns>
    public static LottieSlotValue FromImage(ReadOnlyMemory<byte> file) => new() { ImageValue = file };
}
