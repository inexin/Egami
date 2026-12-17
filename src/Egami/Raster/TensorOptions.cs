namespace Egami;

/// <summary>The order of a tensor's dimensions.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tensors.cs" region="layouts"/>
/// </example>
public enum TensorLayout
{
    /// <summary>One plane per channel (channels, height, width), as PyTorch and most ONNX models take it.</summary>
    Chw = 0,

    /// <summary>Interleaved (height, width, channels), as TensorFlow and TFLite models take it.</summary>
    Hwc = 1,
}

/// <summary>The channels of a tensor, in order.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tensors.cs" region="layouts"/>
/// </example>
public enum TensorChannels
{
    /// <summary>Red, green, blue; alpha is dropped.</summary>
    Rgb = 0,

    /// <summary>Blue, green, red; alpha is dropped.</summary>
    Bgr = 1,

    /// <summary>One gray channel: a gray raster's value, or 0.299 R + 0.587 G + 0.114 B (BT.601) of a color raster's.</summary>
    Gray = 2,

    /// <summary>Red, green, blue, alpha.</summary>
    Rgba = 3,

    /// <summary>Blue, green, red, alpha.</summary>
    Bgra = 4,
}

/// <summary>
/// How pixels become a model's input, and a model's output pixels: the dimension order, the channels, and the normalization
/// <c>out = (v × Scale − Mean[c]) / Std[c]</c>, where v is the stored value on the pixel type's own 0 to 1 scale (an 8-bit value
/// / 255, a 16-bit one / 65535, a float as it is, not clamped). Change a preset with a <c>with</c> expression.
/// </summary>
/// <remarks><see cref="Mean"/> and <see cref="Std"/> are in the order of <see cref="Channels"/>.</remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tensors.cs" region="options"/>
/// </example>
public sealed record class TensorOptions
{
    /// <summary>Gets the defaults: <see cref="TensorLayout.Chw"/>, <see cref="TensorChannels.Rgb"/>, values from 0 to 1.</summary>
    public static TensorOptions Default { get; } = new();

    /// <summary>Gets the normalization of ImageNet models: mean 0.485, 0.456, 0.406 and standard deviation 0.229, 0.224, 0.225.</summary>
    public static TensorOptions ImageNet { get; } = new()
    {
        Mean = new float[] { 0.485f, 0.456f, 0.406f },
        Std = new float[] { 0.229f, 0.224f, 0.225f },
    };

    /// <summary>Gets the normalization of CLIP models: their mean and standard deviation.</summary>
    public static TensorOptions Clip { get; } = new()
    {
        Mean = new float[] { 0.48145466f, 0.4578275f, 0.40821073f },
        Std = new float[] { 0.26862954f, 0.26130258f, 0.27577711f },
    };

    /// <summary>Gets values from -1 to 1 (mean 0.5, standard deviation 0.5), as Inception, MobileNet and many TensorFlow exports take.</summary>
    public static TensorOptions MinusOneToOne { get; } = new()
    {
        Mean = new float[] { 0.5f },
        Std = new float[] { 0.5f },
    };

    /// <summary>Gets what Caffe-style models take: BGR from 0 to 255 with 103.94, 116.78 and 123.68 subtracted.</summary>
    public static TensorOptions Caffe { get; } = new()
    {
        Channels = TensorChannels.Bgr,
        Scale = 255f,
        Mean = new float[] { 103.94f, 116.78f, 123.68f },
    };

    /// <summary>Gets the dimension order. The default is <see cref="TensorLayout.Chw"/>.</summary>
    public TensorLayout Layout { get; init; } = TensorLayout.Chw;

    /// <summary>Gets the channels. The default is <see cref="TensorChannels.Rgb"/>.</summary>
    public TensorChannels Channels { get; init; } = TensorChannels.Rgb;

    /// <summary>Gets what the stored 0 to 1 value is multiplied by before the mean is subtracted: 255 for Caffe-style models. The default is 1.</summary>
    public float Scale { get; init; } = 1f;

    /// <summary>Gets what is subtracted: one value, or one per channel. Empty, the default, means 0.</summary>
    public ReadOnlyMemory<float> Mean { get; init; }

    /// <summary>Gets what the result is divided by: one value, or one per channel. Empty, the default, means 1.</summary>
    public ReadOnlyMemory<float> Std { get; init; }

    /// <summary>Gets the number of channels <see cref="Channels"/> names: 1, 3 or 4.</summary>
    public int ChannelCount => Channels switch
    {
        TensorChannels.Gray => 1,
        TensorChannels.Rgba or TensorChannels.Bgra => 4,
        _ => 3,
    };

    /// <summary>Returns the number of values one image takes: <see cref="ChannelCount"/> × width × height.</summary>
    /// <param name="width">The image width, at least 1.</param>
    /// <param name="height">The image height, at least 1.</param>
    /// <returns>The length of the tensor.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A size is less than 1.</exception>
    /// <exception cref="OverflowException">The length does not fit in an <see cref="int"/>.</exception>
    public int LengthFor(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        return checked((int)((long)ChannelCount * width * height));
    }

    /// <summary>Returns the shape of one image's tensor, such as 1×3×224×224, for messages.</summary>
    internal string Shape(int count, int width, int height) => Layout == TensorLayout.Chw
        ? $"{count}×{ChannelCount}×{height}×{width}"
        : $"{count}×{height}×{width}×{ChannelCount}";

    /// <summary>Throws when a property holds a value the formula cannot use.</summary>
    internal void Validate(string paramName)
    {
        if (!Enum.IsDefined(Layout))
        {
            throw new ArgumentException($"The layout {Layout} is not defined.", paramName);
        }

        if (!Enum.IsDefined(Channels))
        {
            throw new ArgumentException($"The channels {Channels} are not defined.", paramName);
        }

        if (!float.IsFinite(Scale) || Scale == 0)
        {
            throw new ArgumentException($"Scale must be a finite number other than 0; it is {Scale}.", paramName);
        }

        Check(Mean.Span, nameof(Mean), allowZero: true, paramName);
        Check(Std.Span, nameof(Std), allowZero: false, paramName);
    }

    /// <summary>Returns <see cref="Mean"/> for one channel.</summary>
    internal float MeanOf(int channel) => Mean.IsEmpty ? 0f : Mean.Span[Mean.Length == 1 ? 0 : channel];

    /// <summary>Returns <see cref="Std"/> for one channel.</summary>
    internal float StdOf(int channel) => Std.IsEmpty ? 1f : Std.Span[Std.Length == 1 ? 0 : channel];

    private void Check(ReadOnlySpan<float> values, string name, bool allowZero, string paramName)
    {
        if (values.Length > 1 && values.Length != ChannelCount)
        {
            throw new ArgumentException(
                $"{name} has {values.Length} values; {Channels} has {ChannelCount} channels, so it takes one value, {ChannelCount} or none.",
                paramName);
        }

        foreach (float value in values)
        {
            if (!float.IsFinite(value) || (!allowZero && value == 0))
            {
                throw new ArgumentException($"{name} must hold finite numbers{(allowZero ? "" : " other than 0")}; it holds {value}.", paramName);
            }
        }
    }
}
