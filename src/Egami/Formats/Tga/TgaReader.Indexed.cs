using System.Buffers;

using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Tga;

/// <content>Color-mapped TGA files with 8-bit pixels as indices: the same rows and packets as Load, stopping before the color map.</content>
internal sealed partial class TgaReader : IIndexedFormatReader
{
    public IndexedImage ReadIndexed(EgamiInput input, ReaderOptions options)
    {
        Header header = ReadHeader(input, options, probe: false);
        if (!HasIndices(header))
        {
            throw IndexedImage.NotIndexed("TGA");
        }

        byte[] indices = IndexedImage.RentIndices(input, header.Width, header.Height);
        try
        {
            byte[]? missing = DecodeIndices(input, header, indices, options.Recovery == RecoveryMode.Strict);
            RasterMetadata metadata = new() { FormatName = TgaFormat.Info.Name };
            ApplyMetadata(header, metadata, options);
            return new IndexedImage(
                indices, header.Width, header.Height, IndexedPalette(header), 8, metadata, input.Context,
                new IndexedDisplay(Rgba8.Black, -1, missing, null));
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(indices);
            throw;
        }
    }

    private static bool HasIndices(Header header) => header.Mapped && header.Depth == 8;

    /// <summary>Decodes the indices as Decode does the pixels; returns a mask of the rows a cut-short file never gave, or null.</summary>
    private static byte[]? DecodeIndices(EgamiInput input, Header header, byte[] indices, bool strict)
    {
        using Decoder<Rgba8> decoder = new(input, header, strict);
        int width = header.Width;
        byte[]? missing = null;

        // As in Decode: an extension area inside what looked like run-length packets is none.
        byte[]? deferred = header.Rle && header.AlphaChangesPixels ? header.Extension : null;
        if (deferred is not null)
        {
            header.Extension = null;
        }

        int row = 0;
        try
        {
            for (; row < header.Height; row++)
            {
                input.CancellationToken.ThrowIfCancellationRequested();
                Span<byte> target = indices.AsSpan(Y(row) * width, width);
                decoder.ReadStored(target);
                if (header.RightToLeft)
                {
                    target.Reverse();
                }
            }

            decoder.FinishRows();
            WarnOutsideMap(header, indices.AsSpan(0, width * header.Height));
        }
        catch (CorruptDataException e) when (!strict)
        {
            missing = new byte[width * header.Height];
            for (int rest = row; rest < header.Height; rest++)
            {
                indices.AsSpan(Y(rest) * width, width).Clear();
                missing.AsSpan(Y(rest) * width, width).Fill(IndexedDisplay.Unwritten);
            }

            decoder.Damaged(e, row);
        }
        finally
        {
            decoder.FinishBytes();
        }

        if (header.FooterAfterPixels)
        {
            ReadTrailingFooter(input, header, strict);
        }
        else if (deferred is not null && !decoder.IsDamaged)
        {
            header.Extension = deferred;
            decoder.CheckExtension(input.Position);
        }
        else
        {
            decoder.CheckExtension(input.Position);
        }

        return missing;

        int Y(int fileRow) => header.TopDown ? fileRow : header.Height - 1 - fileRow;
    }

    private static void WarnOutsideMap(Header header, ReadOnlySpan<byte> indices)
    {
        int first = header.MapFirst;
        int last = Math.Min(first + header.Palette.Length - 1, 255);
        if (first > 255 || indices.ContainsAnyExceptInRange((byte)first, (byte)last))
        {
            header.Warnings.Add("Tga.IndexOutOfRange", "Some pixels use indices outside the color map; they are drawn black.");
        }
    }

    /// <summary>
    /// Returns the color map as the pixel values index it, black before its first index, with the alpha Load shows. It is at most
    /// 256 entries: an 8-bit pixel reaches no further.
    /// </summary>
    private static Palette IndexedPalette(Header header)
    {
        int count = Math.Min(header.MapFirst + header.Palette.Length, 256);
        Span<Rgba8> colors = stackalloc Rgba8[count];
        colors.Fill(Rgba8.Black);
        bool alpha = header.UsesAlpha;
        bool premultiplied = alpha && header.AlphaType == TgaAlphaType.Premultiplied;
        Span<Bgra8> color = stackalloc Bgra8[1];
        for (int i = header.MapFirst; i < count; i++)
        {
            color[0] = header.Palette[i - header.MapFirst];
            if (!alpha)
            {
                color[0].A = 255;
            }
            else if (premultiplied)
            {
                Decoder<Rgba8>.Unpremultiply(color);
            }

            colors[i] = new Rgba8(color[0].R, color[0].G, color[0].B, color[0].A);
        }

        return Palette.FromColors(colors);
    }
}
