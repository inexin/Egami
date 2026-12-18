using System.Buffers;

using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Psd;

/// <content>Indexed color mode as indices: the composite's one channel, stopping before the color table.</content>
internal sealed partial class PsdReader : IIndexedFormatReader
{
    private static bool HasIndices(PsdFile file) => file.Mode == PsdColorMode.Indexed && !file.MergedAlpha;

    public IndexedImage ReadIndexed(EgamiInput input, ReaderOptions options)
    {
        PsdFile file = PsdFile.Read(input, options, wantsLayers: _ => false);
        if (file.Mode != PsdColorMode.Indexed)
        {
            throw IndexedImage.NotIndexed("PSD");
        }

        if (file.MergedAlpha)
        {
            throw new NotSupportedException("This PSD image has an alpha channel besides its palette indices; load it with Raster.Load.");
        }

        RasterMetadata metadata = Metadata(input, file, options);
        using PsdPlanes planes = PsdPlanes.Open(input, file, Needed(file), options, metadata.WarningList);
        byte[] indices = IndexedImage.RentIndices(input, file.Width, file.Height);
        try
        {
            for (int y = 0; y < file.Height; y++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                planes.ReadRow(0, y, indices.AsSpan(y * file.Width, file.Width));
            }

            Rgb8[] table = ColorTable(file);
            Span<Rgba8> colors = stackalloc Rgba8[256];
            for (int i = 0; i < colors.Length; i++)
            {
                colors[i] = new Rgba8(table[i].R, table[i].G, table[i].B, i == file.TransparentIndex ? (byte)0 : (byte)255);
            }

            int? transparent = file.TransparentIndex is int index && index < 256 ? index : null;
            return new IndexedImage(
                indices, file.Width, file.Height, Palette.FromColors(colors, transparent), 8, metadata, input.Context,
                new IndexedDisplay(Rgba8.Black, -1, null, null));
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(indices);
            throw;
        }
    }
}
