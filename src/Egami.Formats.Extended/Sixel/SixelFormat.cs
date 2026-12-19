using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Extended.Sixel;

/// <summary>
/// Sixel, DEC's bitmap graphics that terminals draw: a device control string of characters, each a column of six pixels, with
/// up to 256 or more color registers. Written from the DEC VT330/VT340 Programmer Reference Manual and the Level 2 Sixel
/// Programming Reference. Registered with <see cref="ExtendedContextExtensions.WithSixel"/>.
/// </summary>
/// <remarks>
/// Pixels are the raw sixel grid: the pixel aspect ratio is in <see cref="SixelDetails.PixelAspectRatio"/> and stretches nothing
/// unless <see cref="SixelReaderOptions.ApplyAspectRatio"/> asks. Several sixel strings in one file are frames.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="sixel"/>
/// </example>
public static class SixelFormat
{
    /// <summary>Gets the format's registration: name, MIME type, extensions, signature, reader and writer.</summary>
    public static FormatInfo Info { get; } = new()
    {
        Name = "Sixel",
        MimeTypes = ["image/x-sixel"],
        Extensions = ["six", "sixel"],
        SignatureLength = SixelSignature.Length,
        Matches = SixelSignature.Matches,
        Reader = new SixelReader(),
        Writer = new SixelWriter(),
    };
}

/// <summary>How a Sixel image is read.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="sixel"/>
/// </example>
public sealed record SixelReaderOptions : ReaderOptions
{
    /// <summary>Gets the default options.</summary>
    public static new SixelReaderOptions Default { get; } = new();

    /// <summary>
    /// Gets whether tall pixels (an aspect ratio above 1:1) are stretched to square by repeating rows, so the picture has the
    /// shape a terminal shows. Defaults to <see langword="false"/>: the pixels are the sixel grid.
    /// </summary>
    public bool ApplyAspectRatio { get; init; }

    /// <summary>
    /// Gets the color of the pixels no sixel set, in an image whose background is filled (P2 = 0 or 2), or
    /// <see langword="null"/> (the default) for color register 0's. Ignored when the file leaves them transparent (P2 = 1).
    /// </summary>
    public Rgba8? Background { get; init; }
}

/// <summary>How a Sixel image is written.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="sixel"/>
/// </example>
public sealed class SixelWriterOptions : WriterOptions
{
    /// <summary>Gets the default options.</summary>
    public static new SixelWriterOptions Default { get; } = new();

    /// <summary>
    /// Gets how the color registers are chosen. Defaults to <see cref="PaletteOptions.Default"/>: at most 256, Floyd–Steinberg
    /// dithering. Each color is rounded to Sixel's steps of one percent before the pixels are mapped to it.
    /// </summary>
    public PaletteOptions Palette { get; init; } = PaletteOptions.Default;

    /// <summary>
    /// Gets whether the string starts and ends with the single bytes 0x90 and 0x9C instead of <c>ESC P</c> and <c>ESC \</c>.
    /// Defaults to <see langword="false"/>, which every terminal reads.
    /// </summary>
    public bool EightBitControls { get; init; }
}

/// <summary>Details only Sixel has, kept in <see cref="RasterMetadata.FormatDetails"/>. They describe the first image.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="sixel"/>
/// </example>
public sealed class SixelDetails : FormatDetails
{
    /// <summary>
    /// Gets or sets the pixel aspect ratio (width over height), 1 for square pixels, or <see langword="null"/> if not known. A
    /// Sixel file that says nothing has tall pixels, 0.5. The writer writes it in the raster attributes.
    /// </summary>
    public double? PixelAspectRatio { get; set; }

    /// <summary>Gets or sets the background parameter P2: 0 or 2 fill unset pixels with the background color, 1 leaves them transparent.</summary>
    public int BackgroundMode { get; set; }

    /// <summary>Gets or sets the parameter P3, the horizontal grid size, which terminals ignore.</summary>
    public int GridSize { get; set; }

    /// <summary>Gets or sets the width the raster attributes declare, or <see langword="null"/> if they declare none.</summary>
    public int? DeclaredWidth { get; set; }

    /// <summary>Gets or sets the height the raster attributes declare, or <see langword="null"/> if they declare none.</summary>
    public int? DeclaredHeight { get; set; }

    /// <summary>Gets or sets the number of color registers the image draws with.</summary>
    public int ColorRegistersUsed { get; set; }

    /// <summary>
    /// Gets or sets the colors of the registers the image draws with, in register order, or empty when there are more than 256.
    /// </summary>
    public ReadOnlyMemory<Rgb8> Palette { get; set; }

    /// <inheritdoc/>
    public override FormatDetails Copy()
    {
        return new SixelDetails
        {
            PixelAspectRatio = PixelAspectRatio,
            BackgroundMode = BackgroundMode,
            GridSize = GridSize,
            DeclaredWidth = DeclaredWidth,
            DeclaredHeight = DeclaredHeight,
            ColorRegistersUsed = ColorRegistersUsed,
            Palette = Palette.ToArray(),
        };
    }
}
