using System.Buffers;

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
public sealed partial class IndexedImage : IDisposable
{
    private readonly IndexedFrame _frame;
    private readonly EgamiContext _context;
    private IndexedDisplay _display;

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

    /// <summary>Gets the context the image was loaded or made with, for a plugin's indexed writer.</summary>
    internal EgamiContext Context => _context;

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
    /// Reads the palette indices an image file stores, without turning them into colors: PNG, GIF, BMP, TGA, TIFF, ICO, CUR and
    /// PSD files with a palette of 1 to 8-bit indices, and PCX files from Egami.Formats.Extended. Rows run from the top,
    /// interlacing is undone and the EXIF orientation is reported, not applied, as for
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

        // As Save writes it.
        if (Palette.TransparentIndex is int transparent)
        {
            table[transparent].A = 0;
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
                    switch (missing[(y * Width) + x])
                    {
                        case IndexedDisplay.Unwritten:
                            row[x] = default;
                            break;
                        case IndexedDisplay.Blank:
                            row[x] = _display.Outside;
                            break;
                        case IndexedDisplay.Masked:
                            row[x].A = 0;
                            break;
                    }
                }
            }
        }

        FrameMetadata frame = _display.Frame?.Copy() ?? new FrameMetadata();
        return new Raster<Rgba8>([new Frame<Rgba8>(plane, frame)], Metadata.Copy(), _context);
    }

    /// <summary>
    /// Hides the pixels a 1-bit mask marks, as <see cref="ToRaster"/> shows them, and makes every other pixel opaque; an icon's
    /// AND mask. The indices and palette stay as they are. Rows run bottom-up in <paramref name="bits"/>, <paramref name="stride"/>
    /// bytes each; rows past its end hide nothing.
    /// </summary>
    /// <returns>The number of rows <paramref name="bits"/> does not hold.</returns>
    internal int ApplyMask(ReadOnlySpan<byte> bits, long stride)
    {
        byte[] missing = _display.Missing ?? new byte[Width * Height];
        int rowBytes = (Width + 7) / 8;
        int shortRows = 0;
        for (int fileRow = 0; fileRow < Height; fileRow++)
        {
            long at = fileRow * stride;
            ReadOnlySpan<byte> mask = at + rowBytes <= bits.Length ? bits.Slice((int)at, rowBytes) : default;
            shortRows += mask.IsEmpty ? 1 : 0;
            Span<byte> row = missing.AsSpan((Height - 1 - fileRow) * Width, Width);
            for (int x = 0; x < row.Length; x++)
            {
                bool hide = !mask.IsEmpty && (mask[x >> 3] & (0x80 >> (x & 7))) != 0;
                row[x] = row[x] switch
                {
                    0 => hide ? IndexedDisplay.Masked : (byte)0,
                    _ => hide ? IndexedDisplay.Unwritten : IndexedDisplay.Blank,
                };
            }
        }

        _display = _display with { Missing = missing };
        return shortRows;
    }

    /// <summary>Whether <see cref="ToRaster"/> shows any pixel as other than its index's palette color.</summary>
    internal bool HasHiddenPixels => _display.Missing is { } missing && missing.AsSpan(0, Width * Height).ContainsAnyExcept((byte)0);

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

    /// <summary>Rents the indices of one image, checked against the limits with the <paramref name="held"/> bytes of earlier frames.</summary>
    internal static byte[] RentIndices(EgamiInput input, int width, int height, long held = 0)
    {
        input.CheckFrameSize(width, height);
        long count = (long)width * height;
        input.CheckMemory(held + count);
        if (count > Array.MaxLength)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxPixels), Array.MaxLength, count);
        }

        return ArrayPool<byte>.Shared.Rent((int)count);
    }

    /// <summary>Returns a file's palette of up to 256 opaque colors.</summary>
    internal static Palette Opaque(ReadOnlySpan<Rgb8> colors)
    {
        Span<Rgba8> entries = stackalloc Rgba8[colors.Length];
        for (int i = 0; i < colors.Length; i++)
        {
            entries[i] = new Rgba8(colors[i].R, colors[i].G, colors[i].B, 255);
        }

        return Palette.FromColors(entries);
    }

    /// <summary>
    /// Unpacks indices of 1, 2, 4 or 8 bits, the first pixel in the highest bits of its byte, from pixel <paramref name="first"/> of
    /// <paramref name="packed"/> on, one into each byte of <paramref name="indices"/>.
    /// </summary>
    internal static void Unpack(ReadOnlySpan<byte> packed, int bits, int first, Span<byte> indices)
    {
        if (bits == 8)
        {
            packed.Slice(first, indices.Length).CopyTo(indices);
            return;
        }

        int mask = (1 << bits) - 1;
        for (int i = 0; i < indices.Length; i++)
        {
            int bit = (first + i) * bits;
            indices[i] = (byte)((packed[bit >> 3] >> (8 - bits - (bit & 7))) & mask);
        }
    }

    private static IIndexedFormatReader Reader(FormatInfo format) =>
        format.Reader as IIndexedFormatReader ?? throw NotIndexed(format.Name);
}

/// <summary>What <see cref="IndexedImage.ToRaster"/> needs besides the indices and palette to give Load's pixels.</summary>
/// <param name="Outside">The color of an index past the palette's end.</param>
/// <param name="ClearIndex">The index shown as transparent black, or -1.</param>
/// <param name="Missing">
/// For each pixel, 0 or what <see cref="IndexedImage.ToRaster"/> shows instead of the palette's color (<see cref="Unwritten"/>,
/// <see cref="Blank"/> or <see cref="Masked"/>); <see langword="null"/> when every pixel is 0.
/// </param>
/// <param name="Frame">The frame metadata Load gives, or <see langword="null"/> for the default.</param>
internal readonly record struct IndexedDisplay(Rgba8 Outside, int ClearIndex, byte[]? Missing, FrameMetadata? Frame)
{
    /// <summary>A pixel the file never gave: transparent black.</summary>
    public const byte Unwritten = 1;

    /// <summary>A pixel the file skips, drawn as <see cref="Outside"/>.</summary>
    public const byte Blank = 2;

    /// <summary>A pixel a mask hides: its color with alpha 0.</summary>
    public const byte Masked = 3;
}
