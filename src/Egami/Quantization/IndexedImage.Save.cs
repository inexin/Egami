using System.Buffers;

using Egami.Formats;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Quantization;

public sealed partial class IndexedImage
{
    /// <summary>
    /// Creates an image from palette indices and the palette they refer to, to save with
    /// <see cref="Save(Stream, FormatInfo, WriterOptions?)"/>. The image has no metadata.
    /// </summary>
    /// <param name="width">The width in pixels, at least 1.</param>
    /// <param name="height">The height in pixels, at least 1.</param>
    /// <param name="palette">The palette. It is kept as it is, entries in order, repeats included.</param>
    /// <param name="indices">The indices, row after row from the top, <paramref name="width"/> per row. They are copied.</param>
    /// <param name="context">The context, or <see langword="null"/> for <see cref="EgamiContext.Default"/>.</param>
    /// <returns>The image. The caller must dispose it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="palette"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is below 1.</exception>
    /// <exception cref="ArgumentException"><paramref name="indices"/> does not hold <paramref name="width"/> × <paramref name="height"/> values.</exception>
    /// <exception cref="LimitExceededException">The image breaks a safety limit of the context.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="create-indexed"/>
    /// </example>
    public static IndexedImage Create(int width, int height, Palette palette, ReadOnlySpan<byte> indices, EgamiContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        context ??= EgamiContext.Default;
        long count = (long)width * height;
        if (indices.Length != count)
        {
            throw new ArgumentException($"A {width} × {height} image holds {count} indices; {indices.Length} were given.", nameof(indices));
        }

        context.Limits.CheckFrameSize(width, height);
        byte[] rented = ArrayPool<byte>.Shared.Rent((int)count);
        indices.CopyTo(rented);
        return new IndexedImage(rented, width, height, palette, BitsFor(palette, indices), new RasterMetadata(), context, new IndexedDisplay(Rgba8.Black, -1, null, null));
    }

    /// <summary>
    /// Encodes the indices and the palette in <paramref name="format"/>, as they are: the entries in order, repeats and unused
    /// ones included. The image is not changed. PNG, GIF, BMP, TGA and TIFF can hold indices; any other format throws.
    /// </summary>
    /// <remarks>
    /// Each index takes the smallest depth the format offers that holds the highest index and every palette entry: 1, 2, 4 or 8 bits
    /// (BMP does not choose 2 bits; TGA and GIF write 8-bit indices), unless the options name another depth
    /// (<see cref="Formats.Png.PngWriterOptions.BitDepth"/>, <see cref="Formats.Bmp.BmpWriterOptions.PixelFormat"/>,
    /// <see cref="Formats.Tga.TgaWriterOptions.PixelFormat"/>); a depth too small for them throws. Alpha is kept where the
    /// format has it: PNG's tRNS, a 32-bit TGA color map, a GIF's transparent index. BMP and TIFF palettes have none and the
    /// loss is reported to <see cref="EgamiContext.Diagnostics"/>. The image's metadata is written as the format's writer writes a
    /// raster's.
    /// </remarks>
    /// <param name="stream">Where to write, from its current position. It is left open.</param>
    /// <param name="format">The format.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <exception cref="NotSupportedException">The format cannot store palette indices, or the options ask for a pixel format that is not indexed. Save <see cref="ToRaster"/> instead.</exception>
    /// <exception cref="UnsupportedFormatException">The format has no writer.</exception>
    /// <exception cref="ArgumentException">The options give a depth below what the indices and palette need, or the palette has more entries than the format holds.</exception>
    /// <exception cref="InvalidOperationException">An index is past the end of the palette.</exception>
    /// <exception cref="ObjectDisposedException">The image has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> or <paramref name="format"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="create-indexed"/>
    /// </example>
    public void Save(Stream stream, FormatInfo format, WriterOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(format);
        IIndexedFormatWriter indexed = CheckSave(format);
        WriterOptions used = options ?? WriterOptions.Default;
        if (used.ContentCredentials is { } signing)
        {
            // Encoded as it would be unsigned, then the file is signed; the claim thumbnail is made from the encoded file.
            Raster.SaveSignedAsync(
                null, _context, stream, signing, encoded =>
                {
                    indexed.WriteIndexed(this, encoded, used);
                    return Task.CompletedTask;
                },
                sync: true, CancellationToken.None).GetAwaiter().GetResult();
            return;
        }

        indexed.WriteIndexed(this, stream, used);
    }

    /// <summary>
    /// Encodes the image to a file, choosing the format from the file extension, as <see cref="Save(Stream, FormatInfo, WriterOptions?)"/>
    /// does. An existing file is replaced; if encoding fails, the partly written file is deleted.
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <param name="options">The format's options, or <see langword="null"/> for its defaults.</param>
    /// <exception cref="NotSupportedException">The format cannot store palette indices, or the options ask for a pixel format that is not indexed.</exception>
    /// <exception cref="UnsupportedFormatException">No registered format uses the extension, or it has no writer.</exception>
    /// <exception cref="ArgumentException">The options give a depth below what the indices and palette need.</exception>
    /// <exception cref="InvalidOperationException">An index is past the end of the palette.</exception>
    /// <exception cref="ObjectDisposedException">The image has been disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="IOException">The file cannot be written.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Palettes.cs" region="create-indexed"/>
    /// </example>
    public void Save(string path, WriterOptions? options = null)
    {
        FormatInfo format = FormatPipeline.FormatForPath(_context, path);
        options = FormatPipeline.OptionsForPath(format, path, options);
        _ = CheckSave(format);
        Raster.WriteFile(path, stream => Save(stream, format, options), options);
    }

    // What a save refuses before it writes anything; a path is checked before its file is opened.
    private IIndexedFormatWriter CheckSave(FormatInfo format)
    {
        IFormatWriter writer = FormatPipeline.WriterFor(format);
        if (writer is not IIndexedFormatWriter indexed)
        {
            throw new NotSupportedException($"{format.Name} cannot store palette indices; save ToRaster() instead. PNG, GIF, BMP, TGA and TIFF can.");
        }

        _ = Indices;
        if (HighestIndex() >= Palette.Count)
        {
            throw new InvalidOperationException($"The image holds index {HighestIndex()}, past the end of its {Palette.Count}-color palette.");
        }

        return indexed;
    }

    /// <summary>Returns the highest index in the image, 0 for an image without pixels.</summary>
    internal int HighestIndex()
    {
        ReadOnlySpan<byte> indices = Indices;
        int highest = 0;
        for (int i = 0; i < indices.Length && highest < 255; i++)
        {
            highest = Math.Max(highest, indices[i]);
        }

        return highest;
    }

    /// <summary>
    /// Returns the smallest depth, 1, 2, 4 or 8 bits, whose indices reach the highest index and every palette entry. A format with
    /// no 2-bit palettes passes <paramref name="skipTwo"/>.
    /// </summary>
    internal int SmallestDepth(bool skipTwo = false)
    {
        int entries = Math.Max(HighestIndex() + 1, Palette.Count);
        int bits = entries <= 2 ? 1 : entries <= 4 ? 2 : entries <= 16 ? 4 : 8;
        return skipTwo && bits == 2 ? 4 : bits;
    }

    private static int BitsFor(Palette palette, ReadOnlySpan<byte> indices)
    {
        int highest = 0;
        foreach (byte index in indices)
        {
            highest = Math.Max(highest, index);
        }

        int entries = Math.Max(highest + 1, palette.Count);
        return entries <= 2 ? 1 : entries <= 4 ? 2 : entries <= 16 ? 4 : 8;
    }

    /// <summary>
    /// Returns the indices as an 8-bit gray raster, one index in each pixel's value, with a copy of the metadata. A writer given
    /// this raster and the image (<see cref="EncodeStart{TPixel}.Indexed"/>) writes the indices, not the grays.
    /// </summary>
    internal Raster<Gray8> ToCarrier()
    {
        PixelPlane<Gray8> plane = PixelPlane.Allocate<Gray8>(Width, Height, _context.Memory, ClearMode.None);
        ReadOnlySpan<byte> indices = Indices;
        for (int y = 0; y < Height; y++)
        {
            indices.Slice(y * Width, Width).CopyTo(System.Runtime.InteropServices.MemoryMarshal.AsBytes(plane.Row(y)));
        }

        return new Raster<Gray8>([new Frame<Gray8>(plane, new FrameMetadata())], Metadata.Copy(), _context);
    }

    /// <summary>
    /// Returns the palette as a writer holds one: the entries as they are, with the transparent index's alpha 0. The palette's own
    /// colors are not changed.
    /// </summary>
    internal BuiltPalette ToBuiltPalette()
    {
        Rgba8[] colors = [.. Palette.Colors];
        if (Palette.TransparentIndex is int clear)
        {
            colors[clear].A = 0;
        }

        return new BuiltPalette(colors, Palette.TransparentIndex ?? -1, false, null);
    }

    /// <summary>Reports that a format's palette has no alpha, when the image's has any; the colors are written opaque.</summary>
    internal static void ReportAlphaDropped(EgamiContext context, string format, IndexedImage image, int keep = -1)
    {
        if (!context.Reports(DiagnosticLevel.Warning))
        {
            return;
        }

        bool dropped = keep < 0 && image.Palette.TransparentIndex is not null;
        IReadOnlyList<Rgba8> colors = image.Palette.Colors;
        for (int i = 0; i < colors.Count && !dropped; i++)
        {
            dropped = colors[i].A != 255 && i != keep;
        }

        if (dropped)
        {
            DiagnosticReporter? diagnostics = null;
            context.Emit(ref diagnostics, DiagnosticLevel.Warning, "Save.AlphaDropped", $"{format} as written here has no alpha in its palette beyond one transparent index; the colors were written opaque.");
        }
    }

    /// <summary>Writes the image through a row writer's own encoder, with the indices standing in for the pixels.</summary>
    internal static void Write(IRowFormatWriter writer, IndexedImage image, Stream output, WriterOptions options)
    {
        using Raster<Gray8> carrier = image.ToCarrier();
        using RowEncoder<Gray8> encoder = writer.Start(output, RowEncoding.Whole(carrier, options, image));
        foreach (int _ in encoder.WriteWhole(carrier))
        {
        }

        encoder.Complete();
    }
}

/// <summary>A format writer that can write palette indices and their palette as they are.</summary>
internal interface IIndexedFormatWriter
{
    /// <summary>Writes <paramref name="image"/>'s indices and palette to <paramref name="output"/>.</summary>
    void WriteIndexed(IndexedImage image, Stream output, WriterOptions options);
}
