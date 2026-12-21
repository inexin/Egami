using Egami.Formats.Extended.QuickDraw;

namespace Egami.Formats.Extended.Pict;

/// <summary>
/// Options for reading PICT with <see cref="PictFormat"/>: which QuickDraw to reproduce, the screen it draws on, the fonts
/// its text uses and the size of the result.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="pict-options"/>
/// </example>
public sealed record PictReaderOptions : ReaderOptions
{
    private readonly int _screenDepth = 32;
    private readonly QuickDrawVersion _quickDraw = QuickDrawVersion.MacOS9;
    private readonly PictResolution _resolution = PictResolution.PictureFrame;

    /// <summary>Gets the default options: Mac OS 9's QuickDraw on a 32-bit screen, drawn into the picture's frame at 72 dpi, no fonts.</summary>
    public static new PictReaderOptions Default { get; } = new();

    /// <summary>
    /// Gets which Macintosh QuickDraw to reproduce: <see cref="QuickDrawVersion.MacOS9"/> (the default) or the 68k QuickDraw of
    /// the Macintosh ROM. The two differ in a few rounding and edge rules.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a <see cref="QuickDrawVersion"/>.</exception>
    public QuickDrawVersion QuickDraw
    {
        get => _quickDraw;
        init => _quickDraw = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Not a QuickDraw version.");
    }

    /// <summary>
    /// Gets the depth of the screen the picture is drawn on: 32 (the default) draws in full colour; 1, 2, 4 and 8 draw into an
    /// indexed screen with the Macintosh's default colour table for that depth, and 16 into a 5-5-5 screen, with QuickDraw's own
    /// colour matching and dithering. The result is still RGBA: each pixel has the colour it has on that screen.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not 1, 2, 4, 8, 16 or 32.</exception>
    public int ScreenDepth
    {
        get => _screenDepth;
        init => _screenDepth = value is 1 or 2 or 4 or 8 or 16 or 32
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "The screen depth must be 1, 2, 4, 8, 16 or 32.");
    }

    /// <summary>
    /// Gets the size to draw the picture at: <see cref="PictResolution.PictureFrame"/> (the default) covers the picture's frame at
    /// 72 dpi, as <c>DrawPicture</c> draws it into its frame; <see cref="PictResolution.Native"/> covers the picture's own
    /// resolution, one pixel per unit.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a <see cref="PictResolution"/>.</exception>
    public PictResolution Resolution
    {
        get => _resolution;
        init => _resolution = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Not a PICT resolution.");
    }

    /// <summary>
    /// Gets whether the alpha channel of 32-bit pixel maps that carry one is kept when they are copied with the copy mode.
    /// QuickDraw ignores it and many pictures leave it zero, so the default is <see langword="false"/>.
    /// </summary>
    public bool PreserveAlpha { get; init; }

    /// <summary>
    /// Gets the bitmap fonts text is drawn with, exactly as QuickDraw draws it, or <see langword="null"/> (the default) for none.
    /// No fonts are built in: add the font resources of a Macintosh (a font suitcase or the System file) to a
    /// <see cref="FontLibrary"/>. Text in a family the library lacks goes to <see cref="TextFallback"/>.
    /// </summary>
    public FontLibrary? Fonts { get; init; }

    /// <summary>
    /// Gets what draws text that no bitmap font in <see cref="Fonts"/> can, or <see langword="null"/> (the default) to leave it
    /// out.
    /// </summary>
    public ITextFallback? TextFallback { get; init; }
}
