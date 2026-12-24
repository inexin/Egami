using System.Buffers;

using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Bmp;

/// <content>1, 2, 4 and 8-bit BMP files as indices: the same rows, runs and Huffman codes as Load, stopping before the color table.</content>
internal sealed partial class BmpReader : IIndexedFormatReader
{
    public IndexedImage ReadIndexed(EgamiInput input, ReaderOptions options)
    {
        Header header = ReadHeader(input, options);
        if (!HasIndices(header))
        {
            throw IndexedImage.NotIndexed("BMP");
        }

        SkipToPixels(input, header);
        byte[] indices = IndexedImage.RentIndices(input, header.Width, header.Height);
        try
        {
            indices.AsSpan(0, header.Width * header.Height).Clear();
            IndexDecode decode = new(header, indices, options.Recovery == RecoveryMode.Strict);
            RasterMetadata metadata = new() { FormatName = BmpFormat.Info.Name };
            if (header.Compression is BmpCompression.Rle4 or BmpCompression.Rle8)
            {
                decode.Runs(input, metadata);
            }
            else if (header.Compression == BmpCompression.Huffman1D)
            {
                decode.Huffman(input, metadata);
            }
            else
            {
                decode.Rows(input, metadata);
            }

            ApplyMetadata(input, header, metadata, options);
            return new IndexedImage(
                indices, header.Width, header.Height, IndexedImage.Opaque(header.Palette), header.Bits, metadata, input.Context,
                new IndexedDisplay(Rgba8.Black, -1, decode.Missing, null));
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(indices);
            throw;
        }
    }

    /// <summary>Whether the pixels are indices into the color table.</summary>
    private static bool HasIndices(Header header) =>
        header.Bits <= 8 && !header.Embedded && header.Compression is not (BmpCompression.Bitfields or BmpCompression.AlphaBitfields);

    /// <summary>One image's indices as they decode.</summary>
    private sealed class IndexDecode(Header header, byte[] indices, bool strict)
    {
        /// <summary>Gets the mask of the pixels the data skipped or never reached, or <see langword="null"/>.</summary>
        public byte[]? Missing { get; private set; }

        public void Rows(EgamiInput input, RasterMetadata metadata)
        {
            int width = header.Width;
            int stride = checked((int)Stride(header));
            int used = checked((int)((((long)width * header.Bits) + 7) / 8));
            byte[] packed = ArrayPool<byte>.Shared.Rent(stride);
            int fileRow = 0;
            try
            {
                for (; fileRow < header.Height; fileRow++)
                {
                    input.CancellationToken.ThrowIfCancellationRequested();
                    Span<byte> target = Row(header.RowOf(fileRow));
                    if (header.Bits == 8)
                    {
                        input.ReadExactly(target);
                        input.Skip(stride - used);
                    }
                    else
                    {
                        input.ReadExactly(packed.AsSpan(0, stride));
                        IndexedImage.Unpack(packed, header.Bits, 0, target);
                    }
                }

                WarnPastPalette(metadata);
            }
            catch (CorruptDataException e)
            {
                Damaged(metadata, fileRow, e);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(packed);
            }
        }

        public void Huffman(EgamiInput input, RasterMetadata metadata)
        {
            HuffmanIndices sink = new(indices, header.Width);
            (int done, string reason) = HuffmanRows(input, header, ref sink);
            if (done < header.Height)
            {
                Damaged(metadata, done, new CorruptDataException(BmpFormat.Info.Name, input.Position, reason));
            }
        }

        /// <summary>RLE8 and RLE4: the runs, literal runs and escapes Load follows. A pixel no run reaches keeps index 0.</summary>
        public void Runs(EgamiInput input, RasterMetadata metadata)
        {
            int count = header.Width * header.Height;
            byte[] missing = new byte[count];
            missing.AsSpan().Fill(IndexedDisplay.Blank);
            Missing = missing;
            ByteReader bytes = new(input);
            bool nibbles = header.Compression == BmpCompression.Rle4;
            int fileRow = 0;
            int x = 0;
            bool clipped = false;
            try
            {
                while (fileRow < header.Height)
                {
                    input.CancellationToken.ThrowIfCancellationRequested();
                    int run = bytes.Next();
                    int value = bytes.Next();
                    if (run > 0)
                    {
                        for (int i = 0; i < run; i++)
                        {
                            Put(nibbles ? ((i & 1) == 0 ? value >> 4 : value & 0x0F) : value);
                        }

                        continue;
                    }

                    switch (value)
                    {
                        case 0:
                            fileRow++;
                            x = 0;
                            break;
                        case 1:
                            fileRow = header.Height;
                            break;
                        case 2:
                            // Held to the row's end, past which nothing is drawn.
                            x = Math.Min(header.Width, x + bytes.Next());
                            fileRow += bytes.Next();
                            break;
                        default:
                            Literal(value);
                            break;
                    }
                }

                if (clipped)
                {
                    metadata.WarningList.Add("Bmp.RunPastRow", "Some runs go past the end of a row; the extra pixels were dropped.");
                }

                WarnPastPalette(metadata);
            }
            catch (CorruptDataException e)
            {
                // The part of the row decoded before the data ended is kept, its other pixels blank.
                Damaged(metadata, Math.Min(fileRow + 1, header.Height), e);
            }
            finally
            {
                bytes.Finish();
                bytes.Release();
            }

            if (!missing.AsSpan().ContainsAnyExcept((byte)0))
            {
                Missing = null;
            }

            void Put(int index)
            {
                if (x < header.Width)
                {
                    int at = (header.RowOf(fileRow) * header.Width) + x;
                    indices[at] = (byte)index;
                    missing[at] = 0;
                    x++;
                }
                else
                {
                    clipped = true;
                }
            }

            void Literal(int length)
            {
                if (!nibbles)
                {
                    ReadOnlySpan<byte> values = bytes.Take(length + (length & 1));
                    for (int i = 0; i < length; i++)
                    {
                        Put(values[i]);
                    }

                    return;
                }

                int packed = (length + 1) / 2;
                for (int i = 0; i < packed; i++)
                {
                    int pair = bytes.Next();
                    Put(pair >> 4);
                    if ((2 * i) + 1 < length)
                    {
                        Put(pair & 0x0F);
                    }
                }

                if ((packed & 1) != 0)
                {
                    bytes.Next();
                }
            }
        }

        private Span<byte> Row(int y) => indices.AsSpan(y * header.Width, header.Width);

        private void WarnPastPalette(RasterMetadata metadata)
        {
            int colors = header.Palette.Length;
            if (colors < 256 && indices.AsSpan(0, header.Width * header.Height).ContainsAnyExceptInRange((byte)0, (byte)(colors - 1)))
            {
                metadata.WarningList.Add("Bmp.IndexOutOfRange", $"Some pixels use indices past the {colors}-color palette; they are drawn black.");
            }
        }

        /// <summary>Marks the rows from <paramref name="fileRow"/> on as never given, or throws in strict mode.</summary>
        private void Damaged(RasterMetadata metadata, int fileRow, CorruptDataException e)
        {
            if (strict)
            {
                throw e;
            }

            if (fileRow < header.Height)
            {
                Missing ??= new byte[header.Width * header.Height];
                for (int i = fileRow; i < header.Height; i++)
                {
                    int y = header.RowOf(i);
                    Row(y).Clear();
                    Missing.AsSpan(y * header.Width, header.Width).Fill(IndexedDisplay.Unwritten);
                }
            }

            metadata.WarningList.Add("Bmp.RowsMissing", $"{e.Message} The {header.Height - fileRow} rows not decoded are left black.", e);
        }
    }

    private readonly struct HuffmanIndices(byte[] indices, int width) : IHuffmanRows
    {
        public void Row(ReadOnlySpan<byte> bits, int y) => IndexedImage.Unpack(bits, 1, 0, indices.AsSpan(y * width, width));
    }
}
