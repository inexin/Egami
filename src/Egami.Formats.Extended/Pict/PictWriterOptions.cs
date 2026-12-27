using Egami.Pixels;

namespace Egami.Formats.Extended.Pict;

/// <summary>The pixel format <see cref="PictFormat"/> stores a raster in.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="pict-save"/>
/// </example>
public enum PictPixelFormat
{
    /// <summary>
    /// Chooses by the pixels: 1, 2, 4 or 8-bit indexed when the image has few enough colors to store them exactly, a 32-bit pixel
    /// map with an alpha plane when any pixel is not opaque, and 32-bit RGB otherwise.
    /// </summary>
    Auto,

    /// <summary>1-bit indexed. A white and black palette is stored as a plain BitMap, as classic QuickDraw writes one.</summary>
    Indexed1,

    /// <summary>2-bit indexed: a PixMap with a color table of up to 4 colors.</summary>
    Indexed2,

    /// <summary>4-bit indexed: a PixMap with a color table of up to 16 colors.</summary>
    Indexed4,

    /// <summary>8-bit indexed: a PixMap with a color table of up to 256 colors.</summary>
    Indexed8,

    /// <summary>16-bit direct, 5 bits per component, packed by words. The low 3 bits of each 8-bit component are lost.</summary>
    Rgb555,

    /// <summary>32-bit direct without alpha: the red, green and blue planes, run-length packed.</summary>
    Rgb888,

    /// <summary>
    /// 32-bit direct with an alpha plane stored as a fourth component. QuickDraw ignores it and so do readers by default
    /// (<see cref="PictReaderOptions.PreserveAlpha"/> keeps it).
    /// </summary>
    Argb8888,
}

/// <summary>
/// Options for writing PICT with <see cref="PictFormat"/>: the stored pixel format, the palette of an indexed one, how transparency
/// is handled, and whether the file starts with the 512-byte application header.
/// </summary>
/// <remarks>
/// A picture is written as version 2 with the extended header, at the raster's resolution (72 dpi when it has none) and with its
/// ICC profile as picture comment 224; <see cref="WriterOptions.StripMetadata"/> writes 72 dpi and no profile, also when the
/// options are plain <see cref="WriterOptions"/>. An image wider than one bitmap opcode holds is stored as vertical strips.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="pict-save"/>
/// </example>
public sealed class PictWriterOptions : WriterOptions
{
    /// <summary>Gets the default options: the pixel format chosen by the pixels, with the file header.</summary>
    public static new PictWriterOptions Default { get; } = new();

    /// <summary>Gets the pixel format to store. Defaults to <see cref="PictPixelFormat.Auto"/>.</summary>
    public PictPixelFormat PixelFormat { get; init; }

    /// <summary>
    /// Gets the palette of an indexed <see cref="PixelFormat"/>, at most 2, 4, 16 or 256 colors for 1, 2, 4 or 8 bits: each pixel
    /// takes the nearest color. <see langword="null"/> (the default) builds one from the image's own colors, which must fit.
    /// Ignored by the other formats. Alpha is ignored.
    /// </summary>
    public IReadOnlyList<Rgba8>? Palette { get; init; }

    /// <summary>
    /// Gets a color to composite pixels that are not opaque onto before they are written, or <see langword="null"/> (the default)
    /// to keep them as they are. With a color, the picture is opaque and <see cref="PictPixelFormat.Auto"/> never stores an alpha
    /// plane. Without one, only <see cref="PictPixelFormat.Argb8888"/> keeps alpha: the other formats store the color channels
    /// of a transparent pixel unchanged.
    /// </summary>
    public Rgba8? FlattenOnto { get; init; }

    /// <summary>
    /// Gets whether the file starts with the 512 zero bytes of a <c>.pict</c> file (the default), or holds the bare picture a
    /// <c>PICT</c> resource holds.
    /// </summary>
    public bool FileHeader { get; init; } = true;
}
