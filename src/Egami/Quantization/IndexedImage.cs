using Egami.Formats;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Quantization;

/// <summary>
/// An image as palette indices: one byte per pixel and the palette they index. <see cref="Load(Stream, EgamiContext?, ReaderOptions?)"/>
/// reads the indices a file stores, and <see cref="Raster.ToIndexed"/> makes them from any image. The indices are pooled; dispose
/// the image to return them.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="indexed"/>
/// </example>
public sealed class IndexedImage : IDisposable
{
    private readonly IndexedFrame _frame;
    private readonly EgamiContext _context;
    private readonly IndexedDisplay _display;

    internal IndexedImage(IndexedFrame frame, int width, int height, EgamiContext context)
    {
        _frame = frame;
        _context = context;
        _display = new IndexedDisplay(Rgba8.Black, -1, null, null);
        Width = width;
        Height = height;
        BitsPerIndex = 8;
        Metadata = new RasterMetadata();
        Palette = Palette.FromColors(frame.Colors, frame.TransparentIndex >= 0 ? frame.TransparentIndex : null);
    }

    /// <summary>Creates an image a reader decoded. <paramref name="indices"/> is rented from the shared pool and becomes the image's.</summary>
    internal IndexedImage(byte[] indices, int width, int height, Palette palette, int bitsPerIndex, RasterMetadata metadata, EgamiContext context, IndexedDisplay display)
    {
        _frame = new IndexedFrame([], -1, false, indices, width);
        _context = context;
        _display = display;
        Width = width;
        Height = height;
        BitsPerIndex = bitsPerIndex;
        Metadata = metadata;
        Palette = palette;
    }

    /// <summary>Gets the width in pixels.</summary>
    public int Width { get; }

    /// <summary>Gets the height in pixels.</summary>
    public int Height { get; }

    /// <summary>Gets the palette the indices refer to. A loaded image has the file's entries, in the file's order.</summary>
    public Palette Palette { get; }

    /// <summary>
    /// Gets the bits each index takes in the file: 1, 2, 4 or 8. It is 8 for an image <see cref="Raster.ToIndexed"/> made. The
    /// indices here always take one byte each.
    /// </summary>
    public int BitsPerIndex { get; }

    /// <summary>
    /// Gets the metadata the file holds, with any warnings from a lenient read. It is empty for an image
    /// <see cref="Raster.ToIndexed"/> made.
    /// </summary>
    public RasterMetadata Metadata { get; }

    /// <summary>
    /// Gets every index, row after row, <see cref="Width"/> per row. A damaged file can hold an index past the end of the palette;
    /// it is kept as stored.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The image has been disposed.</exception>
    public ReadOnlySpan<byte> Indices => _frame.Indices.AsSpan(0, Width * Height);

    /// <summary>
    /// Reads the palette indices an image file stores, without turning them into colors: PNG and GIF files with a palette. Rows run
    /// from the top, interlacing is undone and the EXIF orientation is reported, not applied, as for
    /// <see cref="Raster.Load(Stream, EgamiContext?, ReaderOptions?)"/>. An animation gives its first frame on the whole canvas
    /// (an APNG its default image); <see cref="IndexedAnimation"/> gives every frame.
    /// </summary>
    /// <param name="stream">The encoded image. It is read from its current position and left open.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The indexed image. The caller must dispose it.</returns>
    /// <exception cref="NotSupportedException">
    /// The image is not stored as palette indices of 8 bits or fewer; load it with <see cref="Raster.Load(Stream, EgamiContext?, ReaderOptions?)"/>
    /// and call <see cref="Raster.ToIndexed"/>. Also thrown for <see cref="ReaderOptions.Region"/>, <see cref="ReaderOptions.MinimumSize"/>,
    /// <see cref="ReaderOptions.ConvertColorTo"/> and <see cref="ReaderOptions.Frames"/> starting after the first frame.
    /// </exception>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="load-indexed"/>
    /// </example>
    public static IndexedImage Load(Stream stream, EgamiContext? context = null, ReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= ReaderOptions.Default;
        CheckOptions(options);
        if (options.Frames.Start.IsFromEnd || options.Frames.Start.Value != 0)
        {
            throw new NotSupportedException("IndexedImage.Load reads the first frame; use IndexedAnimation.Load for the others.");
        }

        return FormatPipeline.Run(stream, context ?? EgamiContext.Default, options, (format, input) =>
        {
            IndexedImage image = Reader(format).ReadIndexed(input, options);
            input.Watch(image.Metadata);
            return image;
        }, CancellationToken.None);
    }

    /// <summary>Reads the palette indices of an image file. See <see cref="Load(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The indexed image. The caller must dispose it.</returns>
    /// <exception cref="NotSupportedException">The image is not stored as palette indices.</exception>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="FileNotFoundException">The file does not exist.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="load-indexed"/>
    /// </example>
    public static IndexedImage Load(string path, EgamiContext? context = null, ReaderOptions? options = null)
    {
        using FileStream stream = Raster.OpenRead(path);
        return Load(stream, context, options);
    }

    /// <summary>Reads the palette indices of an image in memory. See <see cref="Load(Stream, EgamiContext?, ReaderOptions?)"/>.</summary>
    /// <param name="data">The encoded image.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The indexed image. The caller must dispose it.</returns>
    /// <exception cref="NotSupportedException">The image is not stored as palette indices.</exception>
    /// <exception cref="UnsupportedFormatException">No registered format matches the data.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="load-indexed"/>
    /// </example>
    public static IndexedImage Load(ReadOnlyMemory<byte> data, EgamiContext? context = null, ReaderOptions? options = null)
    {
        using MemoryStream stream = Raster.AsStream(data);
        return Load(stream, context, options);
    }

    /// <summary>
    /// Reads the palette indices of an image of a known format, without detecting it. See <see cref="Load(Stream, EgamiContext?, ReaderOptions?)"/>.
    /// </summary>
    /// <param name="data">The encoded image.</param>
    /// <param name="format">The format to read with, such as <see cref="Formats.Png.PngFormat.Info"/>. It need not be registered in the context.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <param name="options">How to read, or <see langword="null"/> for <see cref="ReaderOptions.Default"/>.</param>
    /// <returns>The indexed image. The caller must dispose it.</returns>
    /// <exception cref="NotSupportedException">The image is not stored as palette indices.</exception>
    /// <exception cref="UnsupportedFormatException"><paramref name="format"/> has no reader.</exception>
    /// <exception cref="CorruptDataException">The data breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="format"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="load-indexed"/>
    /// </example>
    public static IndexedImage Load(ReadOnlyMemory<byte> data, FormatInfo format, EgamiContext? context = null, ReaderOptions? options = null)
    {
        return Load(data, context, Raster.WithFormat(format, options));
    }

    /// <summary>Returns the indices of one row.</summary>
    /// <param name="y">The row.</param>
    /// <returns>The row's <see cref="Width"/> indices.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="y"/> is outside the image.</exception>
    /// <exception cref="ObjectDisposedException">The image has been disposed.</exception>
    public ReadOnlySpan<byte> Row(int y)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, Height);
        return _frame.Row(y);
    }

    /// <summary>
    /// Returns the image as colors: the pixels <see cref="Raster.Load(Stream, EgamiContext?, ReaderOptions?)"/> gives for the file
    /// it was loaded from, with a copy of the metadata.
    /// </summary>
    /// <returns>The raster. The caller must dispose it.</returns>
    /// <exception cref="ObjectDisposedException">The image has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The image is an animation frame with no pixels.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="load-indexed"/>
    /// </example>
    public Raster<Rgba8> ToRaster()
    {
        ReadOnlySpan<byte> indices = Indices;
        if (indices.IsEmpty)
        {
            throw new InvalidOperationException("The frame has no pixels.");
        }

        Span<Rgba8> table = stackalloc Rgba8[256];
        table.Fill(_display.Outside);
        for (int i = 0; i < Palette.Count; i++)
        {
            table[i] = Palette.Colors[i];
        }

        if (_display.ClearIndex >= 0)
        {
            table[_display.ClearIndex] = default;
        }

        PixelPlane<Rgba8> plane = PixelPlane.Allocate<Rgba8>(Width, Height, _context.Memory, ClearMode.None);
        byte[]? missing = _display.Missing;
        for (int y = 0; y < Height; y++)
        {
            Span<Rgba8> row = plane.Row(y);
            ReadOnlySpan<byte> source = indices.Slice(y * Width, Width);
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = table[source[x]];
            }

            if (missing is not null)
            {
                for (int x = 0; x < row.Length; x++)
                {
                    if (missing[(y * Width) + x] != 0)
                    {
                        row[x] = default;
                    }
                }
            }
        }

        FrameMetadata frame = _display.Frame?.Copy() ?? new FrameMetadata();
        return new Raster<Rgba8>([new Frame<Rgba8>(plane, frame)], Metadata.Copy(), _context);
    }

    /// <summary>Returns the pooled indices.</summary>
    public void Dispose() => _frame.Dispose();

    internal static void CheckOptions(ReaderOptions options)
    {
        if (options.Region is not null || options.MinimumSize is not null || options.ConvertColorTo is not null)
        {
            throw new NotSupportedException("Palette indices are the whole image as stored; load a Raster to crop, scale or convert color.");
        }
    }

    /// <summary>The error for a file that is not stored as palette indices.</summary>
    internal static NotSupportedException NotIndexed(string format) =>
        new($"This {format} image is not stored as palette indices; load it with Raster.Load and call Raster.ToIndexed.");

    private static IIndexedFormatReader Reader(FormatInfo format) =>
        format.Reader as IIndexedFormatReader ?? throw NotIndexed(format.Name);
}

/// <summary>What <see cref="IndexedImage.ToRaster"/> needs besides the indices and palette to give Load's pixels.</summary>
/// <param name="Outside">The color of an index past the palette's end.</param>
/// <param name="ClearIndex">The index shown as transparent black, or -1.</param>
/// <param name="Missing">Non-zero for each pixel the file never gave, shown as transparent black; <see langword="null"/> when there are none.</param>
/// <param name="Frame">The frame metadata Load gives, or <see langword="null"/> for the default.</param>
internal readonly record struct IndexedDisplay(Rgba8 Outside, int ClearIndex, byte[]? Missing, FrameMetadata? Frame);
