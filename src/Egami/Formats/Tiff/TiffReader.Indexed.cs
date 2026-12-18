using System.Buffers;

using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Tiff;

/// <content>Palette pages of 1, 2, 4 and 8 bits as indices: the same strips and tiles as Load, stopping before the ColorMap.</content>
internal sealed partial class TiffReader : IIndexedFormatReader
{
    public IndexedImage ReadIndexed(EgamiInput input, ReaderOptions options)
    {
        using TiffContainer image = TiffContainer.Open(input, options);
        (int index, int sub) = image.PageToLoad(options);
        TiffPage page = image.Page(index, sub);
        if (!HasIndices(page))
        {
            throw IndexedImage.NotIndexed("TIFF");
        }

        input.Limits.CheckFrameSize(page.Width, page.Height);
        using ITiffIndexRows rows = (ITiffIndexRows)page.WithNaturalType(new OpenRows(input, image, page, options, ownsInput: false));
        byte[] indices = IndexedImage.RentIndices(input, page.Width, page.Height);
        try
        {
            for (int y = 0; y < page.Height; y++)
            {
                rows.ReadIndexRow(y, indices.AsSpan(y * page.Width, page.Width));
            }

            rows.EndFrame();
            RasterMetadata metadata = rows.Metadata.Copy();
            return new IndexedImage(
                indices, page.Width, page.Height, IndexedImage.Opaque(((TiffDetails)metadata.FormatDetails!).Palette.Span), page.Bits, metadata, input.Context,
                new IndexedDisplay(Rgba8.Black, -1, null, null));
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(indices);
            throw;
        }
    }

    private static bool HasIndices(TiffPage page) => page.Photometric == 3 && page.Bits is 1 or 2 or 4 or 8 && page.Samples == 1
        && !page.Encoded && page.Compression != TiffCodes.OldJpeg;
}
