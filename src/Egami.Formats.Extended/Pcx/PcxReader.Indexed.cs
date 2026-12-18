using System.Buffers;

using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Extended.Pcx;

/// <content>Images of 8 bits a pixel or fewer, in one plane or several, as indices: the same scanlines and palette as Load.</content>
internal sealed partial class PcxReader : IIndexedFormatReader
{
    public IndexedImage ReadIndexed(EgamiInput input, ReaderOptions options)
    {
        using RowReader rows = Open(input, options);
        IPcxRows pcx = (IPcxRows)rows;
        Header header = pcx.Header;
        int bits = header.Bits * header.Planes;
        if (BitsPerIndex(header) is not int stored)
        {
            throw IndexedImage.NotIndexed("PCX");
        }

        int width = header.Width;
        byte[] indices = IndexedImage.RentIndices(input, width, header.Height);
        try
        {
            byte[]? missing = null;
            for (int y = 0; y < header.Height; y++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                if (!pcx.ReadIndices(y, indices.AsSpan(y * width, width)))
                {
                    // As Load: the row the data ends in is kept, the rows after it are transparent black.
                    missing = new byte[width * header.Height];
                    missing.AsSpan((y + 1) * width).Fill(IndexedDisplay.Unwritten);
                    indices.AsSpan((y + 1) * width, (header.Height - y - 1) * width).Clear();
                    break;
                }
            }

            Palette palette = IndexedImage.Opaque(pcx.Palette.AsSpan(0, Math.Min(pcx.Palette.Length, 1 << bits)));
            return new IndexedImage(
                indices, width, header.Height, palette, stored, rows.Metadata, input.Context,
                new IndexedDisplay(Rgba8.Black, -1, missing, null));
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(indices);
            throw;
        }
    }

    /// <summary>The bits of a pixel's index over every plane, 3 planes counting as 4, or <see langword="null"/> for true color.</summary>
    private static int? BitsPerIndex(Header header) => (header.Bits * header.Planes) switch
    {
        3 => 4,
        int bits and <= 8 => bits,
        _ => null,
    };
}
