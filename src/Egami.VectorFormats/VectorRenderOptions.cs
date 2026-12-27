using Egami.Drawing;
using Egami.Fonts;
using Egami.Pixels;

namespace Egami.VectorFormats;

/// <summary>How <see cref="VectorPage.Draw(Canvas, RectF?, VectorRenderOptions?)"/> and <see cref="VectorPage.Rasterize{TPixel}(VectorRenderOptions?)"/> draw a page.</summary>
/// <example>
/// <code language="csharp" source="../../tests/Egami.DocSamples/VectorFormats.cs" region="rasterize"/>
/// </example>
public sealed record class VectorRenderOptions
{
    private readonly int? _width;
    private readonly int? _height;

    /// <summary>Gets the defaults: 96 DPI, white, the installed fonts, the file's own layer visibility.</summary>
    public static VectorRenderOptions Default { get; } = new();

    /// <summary>
    /// Gets the resolution <see cref="VectorPage.Rasterize{TPixel}(VectorRenderOptions?)"/> draws the page's
    /// <see cref="VectorPage.Size"/> at when neither <see cref="Width"/> nor <see cref="Height"/> is set; 96 by default.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive and finite.</exception>
    public float Dpi
    {
        get;
        init => field = value > 0 && float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Dpi must be positive and finite.");
    } = 96;

    /// <summary>Gets the raster's width in pixels, or <see langword="null"/> to take it from <see cref="Height"/> and the aspect ratio, or from <see cref="Dpi"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public int? Width
    {
        get => _width;
        init => _width = value is null or > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The width must be positive.");
    }

    /// <summary>
    /// Gets the raster's height in pixels, or <see langword="null"/> to take it from <see cref="Width"/> and the aspect ratio, or
    /// from <see cref="Dpi"/>. With both set, the page is stretched to fill.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public int? Height
    {
        get => _height;
        init => _height = value is null or > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The height must be positive.");
    }

    /// <summary>Gets the colour the raster starts with, under the page's own background; white by default, as paper.</summary>
    public RgbaF32 Background { get; init; } = new(1, 1, 1, 1);

    /// <summary>
    /// Gets the fonts text is laid out with, text inside SVG pictures too, or <see langword="null"/>, the default, for
    /// <see cref="FontCollection.System"/>.
    /// </summary>
    public FontCollection? Fonts { get; init; }

    /// <summary>
    /// Gets faces to use for faces the fonts lack, by name (case-insensitive), tried after the built-in table of
    /// metric-compatible open fonts (Arial to Liberation Sans, Calibri to Carlito and so on). Text inside SVG pictures does not
    /// use them.
    /// </summary>
    public IReadOnlyDictionary<string, string>? FontSubstitutions { get; init; }

    /// <summary>
    /// Gets layers to show or hide by name, over the file's own visibility (<see cref="VectorLayer.Visible"/>); layers not named
    /// keep it. <see langword="null"/> by default.
    /// </summary>
    public IReadOnlyDictionary<string, bool>? LayerVisibility { get; init; }

    /// <summary>Gets the options of the raster canvas <see cref="VectorPage.Rasterize{TPixel}(VectorRenderOptions?)"/> draws on, or <see langword="null"/> for the defaults.</summary>
    public CanvasOptions? CanvasOptions { get; init; }

    /// <summary>
    /// Gets the context of the raster <see cref="VectorPage.Rasterize{TPixel}(VectorRenderOptions?)"/> creates, for its limits and
    /// memory, and the diagnostics drawing reports to, or <see langword="null"/> for the drawing's.
    /// </summary>
    public EgamiContext? Context { get; init; }
}
