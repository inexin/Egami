using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;

namespace Egami.VectorFormats;

/// <summary>How <see cref="LottieAnimation"/> reads a file: what it may open outside it, the limits and diagnostics.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie-resolver"/>
/// </example>
public sealed record class LottieLoadOptions
{
    /// <summary>Gets the defaults: nothing outside the file is opened, the default context.</summary>
    public static LottieLoadOptions Default { get; } = new();

    /// <summary>
    /// Gets what opens a picture the file names but does not hold, or <see langword="null"/>, the default, to open nothing.
    /// <c>Egami.Svg.SvgResolvers.SameDirectory</c> allows the files of one folder.
    /// </summary>
    public Func<Uri, Stream?>? Resolver { get; init; }

    /// <summary>
    /// Gets the fonts text is set in where the file does not hold its characters' outlines, or <see langword="null"/>, the
    /// default, for <see cref="FontCollection.System"/>.
    /// </summary>
    public FontCollection? Fonts { get; init; }

    /// <summary>
    /// Gets the id of the animation to load from a .lottie package (<see cref="LottieAnimation.AnimationIds"/>), or
    /// <see langword="null"/> (default) for the one the package starts with.
    /// </summary>
    public string? AnimationId { get; init; }

    /// <summary>
    /// Gets the id of the theme of a .lottie package to apply (<see cref="LottieAnimation.ThemeIds"/>): <see langword="null"/>
    /// (default) for the one the package starts the animation with, if any, and the empty string for none.
    /// </summary>
    public string? ThemeId { get; init; }

    /// <summary>Gets values for the animation's slots by name (<see cref="LottieAnimation.SlotIds"/>), or <see langword="null"/>.</summary>
    public IReadOnlyDictionary<string, LottieSlotValue>? Slots { get; init; }

    /// <summary>Gets the address relative picture names are resolved against; <see cref="LottieAnimation.Load(string, LottieLoadOptions?)"/> sets the file's own.</summary>
    public Uri? BaseUri { get; init; }

    /// <summary>
    /// Gets the context whose limits bound the load, whose formats read the pictures an animation holds, and whose diagnostics
    /// receive what the load skipped, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.
    /// </summary>
    public EgamiContext? Context { get; init; }

    internal EgamiContext EffectiveContext => Context ?? EgamiContext.Default;
}

/// <summary>How a frame of a <see cref="LottieAnimation"/> is rasterized.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie"/>
/// </example>
public sealed record class LottieRenderOptions
{
    private readonly int? _width;
    private readonly int? _height;

    /// <summary>Gets the defaults: the animation's own size, a transparent background.</summary>
    public static LottieRenderOptions Default { get; } = new();

    /// <summary>Gets the raster's width in pixels, or <see langword="null"/> to take it from <see cref="Height"/> and the aspect ratio, or from the animation.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public int? Width
    {
        get => _width;
        init => _width = value is null or > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The width must be positive.");
    }

    /// <summary>
    /// Gets the raster's height in pixels, or <see langword="null"/> to take it from <see cref="Width"/> and the aspect ratio, or
    /// from the animation. With both set, the animation is stretched to fill.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public int? Height
    {
        get => _height;
        init => _height = value is null or > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The height must be positive.");
    }

    /// <summary>Gets the colour each frame starts with; transparent by default.</summary>
    public RgbaF32 Background { get; init; }

    /// <summary>Gets the options of the raster canvas frames are drawn on, or <see langword="null"/> for the defaults.</summary>
    public CanvasOptions? CanvasOptions { get; init; }

    /// <summary>
    /// Gets the context of the raster that is created, for its limits, memory and threads, or <see langword="null"/> for the
    /// animation's.
    /// </summary>
    public EgamiContext? Context { get; init; }
}

/// <summary>Which frames <see cref="LottieAnimation.RasterizeAnimation{TPixel}(LottieAnimationOptions?)"/> draws.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie-animation"/>
/// </example>
public sealed record class LottieAnimationOptions
{
    private readonly double? _frameRate;
    private readonly TimeSpan _start;
    private readonly TimeSpan? _length;

    /// <summary>Gets the defaults: the whole animation at its own rate, 30 frames a second at most.</summary>
    public static LottieAnimationOptions Default { get; } = new();

    /// <summary>Gets the frames drawn each second, up to 1000, or <see langword="null"/>, the default, for the file's rate capped at 30.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not above 0 and at most 1000.</exception>
    public double? FrameRate
    {
        get => _frameRate;
        init => _frameRate = value is null or (> 0 and <= 1000) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The frame rate must be above 0 and at most 1000.");
    }

    /// <summary>Gets the moment of the first frame; the start by default.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public TimeSpan Start
    {
        get => _start;
        init => _start = value >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The start must not be negative.");
    }

    /// <summary>Gets how much of the animation is drawn, or <see langword="null"/>, the default, for all that follows <see cref="Start"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public TimeSpan? Length
    {
        get => _length;
        init => _length = value is not TimeSpan given || given >= TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The length must not be negative.");
    }

    /// <summary>Gets whether a frame equal to the one before it lengthens that one instead; on by default.</summary>
    public bool MergeDuplicates { get; init; } = true;

    /// <summary>Gets how each frame is rasterized, or <see langword="null"/> for the defaults.</summary>
    public LottieRenderOptions? Render { get; init; }
}

/// <summary>One frame of an animation.</summary>
/// <param name="Raster">The picture; the receiver disposes it.</param>
/// <param name="Time">The moment of the animation it shows.</param>
/// <param name="Duration">How long it shows.</param>
/// <typeparam name="TPixel">The pixel type.</typeparam>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie-frames"/>
/// </example>
public readonly record struct LottieFrame<TPixel>(Raster<TPixel> Raster, TimeSpan Time, TimeSpan Duration)
    where TPixel : unmanaged, IPixelType<TPixel>;

/// <summary>A named moment of an animation.</summary>
/// <param name="Name">The marker's name, its comment in After Effects.</param>
/// <param name="Time">When it starts, from the start of the animation.</param>
/// <param name="Duration">How long it spans, zero for a single moment.</param>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="lottie"/>
/// </example>
public readonly record struct LottieMarker(string Name, TimeSpan Time, TimeSpan Duration);
