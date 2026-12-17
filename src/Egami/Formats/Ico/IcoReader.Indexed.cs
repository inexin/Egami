using Egami.Formats.Bmp;
using Egami.Formats.Png;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Formats.Ico;

/// <content>
/// The entry Load picks as indices: a palette PNG, or a BMP of 1, 4 or 8 bits, whose AND mask changes what
/// <see cref="IndexedImage.ToRaster"/> shows and neither the indices nor the palette.
/// </content>
internal sealed partial class IcoReader : IIndexedFormatReader
{
    public IndexedImage ReadIndexed(EgamiInput input, ReaderOptions options)
    {
        return Run(input, options, (directory, data) =>
        {
            bool strict = options.Recovery == RecoveryMode.Strict;
            IReadOnlyList<IcoDirectory.Entry> candidates = directory.Candidates(options);
            WarningList skipped = new();
            for (int i = 0; ; i++)
            {
                IcoDirectory.Entry entry = candidates[i];
                IndexedImage image;
                try
                {
                    image = DecodeIndexed(input, data.Slice(entry.Offset, entry.Size), entry, options);
                }
                catch (CorruptDataException e) when (!strict && i + 1 < candidates.Count && options is not IcoReaderOptions { Entry: not null })
                {
                    skipped.Add("Ico.EntryDamaged", $"Entry {entry.Index} could not be decoded ({e.Message}); entry {candidates[i + 1].Index} was loaded instead.", e);
                    continue;
                }

                ReadOnlyMemory<Rgb8> palette = entry.Encoding == IcoEntryEncoding.Bmp ? Colors(data.Span.Slice(entry.Offset, entry.Size), entry.Dib!)
                    : Colors(image.Metadata.FormatDetails as PngDetails);
                Describe(image.Metadata, directory, entry, palette, skipped);
                image.Metadata.FormatName = Format.Name;
                return image;
            }
        });
    }

    /// <summary>The bits of an entry's indices: a BMP's up to 8, or a palette PNG's depth from its header.</summary>
    private static int? BitsPerIndex(ReadOnlySpan<byte> bytes, IcoDirectory.Entry entry) =>
        entry.Encoding == IcoEntryEncoding.Bmp ? (entry.Bits <= 8 ? entry.Bits : null)
        : bytes.Length > 25 && bytes[25] == (byte)PngColorType.Palette ? bytes[24] : null;

    private static IndexedImage DecodeIndexed(EgamiInput input, ReadOnlyMemory<byte> bytes, IcoDirectory.Entry entry, ReaderOptions options)
    {
        input.Limits.CheckFrameSize(entry.Width, entry.Height);
        if (entry.Encoding == IcoEntryEncoding.Png)
        {
            return WithInput(input, bytes, sub => PngReader.Instance.ReadIndexed(sub, Inner(options)));
        }

        DibLayout dib = entry.Dib!;
        if (dib.Bits > 8)
        {
            throw IndexedImage.NotIndexed("icon");
        }

        IndexedImage image = WithInput(input, BmpFile(bytes.Span, dib), sub => BmpReader.Instance.ReadIndexed(sub, Inner(options)));
        try
        {
            int missing = image.ApplyMask(bytes.Span[(int)Math.Min(dib.MaskOffset, bytes.Length)..], dib.MaskStride);
            if (missing > 0)
            {
                if (options.Recovery == RecoveryMode.Strict)
                {
                    throw new CorruptDataException(IcoFormat.Info.Name, dib.MaskOffset, $"The entry ends before {missing} rows of its AND mask.") { IsTruncation = true };
                }

                image.Metadata.WarningList.Add("Ico.MaskMissing", $"The entry ends before {missing} rows of its AND mask; those rows are opaque.");
            }

            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }
}
