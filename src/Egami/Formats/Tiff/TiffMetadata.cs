using Egami.Metadata;

namespace Egami.Formats.Tiff;

/// <summary>Maps a page's tags onto <see cref="RasterMetadata"/>: format details, resolution, ICC, XMP, IPTC and EXIF.</summary>
internal static class TiffMetadata
{
    public static void Read(TiffContainer image, TiffPage page, RasterMetadata metadata, ReaderOptions options)
    {
        TiffFile file = image.File;
        TiffIfd ifd = page.Ifd;
        metadata.FormatDetails = Details(image, page);
        metadata.ColorSpace = page.Float && page.Compression is not (TiffCodes.SgiLog or TiffCodes.SgiLog24) || page.Photometric is 32844 or 32845
            ? ColorSpaceHint.Linear
            : ColorSpaceHint.Srgb;
        ReadResolution(file, ifd, metadata);
        if (!options.ReadMetadata)
        {
            return;
        }

        long kept = 0;
        ReadPackets(file, ifd, metadata, ref kept);
        if (!metadata.IccProfile.IsEmpty && !page.Float)
        {
            metadata.ColorSpace = ColorSpaceHint.EmbeddedIcc;
        }

        // An overview whose only geo tag is GDAL's no-data takes its full page's reference, scaled, which has that no-data too.
        metadata.GeoReference = (page.IsReduced && TiffGeo.OnlyNoData(ifd) ? FromMainPage(image, page) : null)
            ?? TiffGeo.Read(file, ifd, metadata.WarningList, image.Strict, ref kept) ?? FromMainPage(image, page);
        TiffExif.Read(file, ifd, metadata, ref kept);
    }

    /// <summary>
    /// Reads an IFD's resolution, ICC, XMP, IPTC and EXIF alone, for an edit of a file whose IFD0 need not describe an image
    /// Egami decodes (a DNG's raw image).
    /// </summary>
    public static void ReadBlocks(TiffFile file, TiffIfd ifd, RasterMetadata metadata)
    {
        ReadResolution(file, ifd, metadata);
        long kept = 0;
        ReadPackets(file, ifd, metadata, ref kept);
        TiffExif.Read(file, ifd, metadata, ref kept);
    }

    private static void ReadResolution(TiffFile file, TiffIfd ifd, RasterMetadata metadata)
    {
        if (ifd.TryGet(TiffTags.XResolution, out TiffEntry xEntry) && ifd.TryGet(TiffTags.YResolution, out TiffEntry yEntry)
            && xEntry.ValueAt >= 0 && yEntry.ValueAt >= 0)
        {
            double x = file.Numbers(xEntry, 16)[0];
            double y = file.Numbers(yEntry, 16)[0];
            ResolutionUnit unit = file.Integer(ifd, TiffTags.ResolutionUnit, 2) switch
            {
                1 => ResolutionUnit.None,
                3 => ResolutionUnit.PerCentimeter,
                _ => ResolutionUnit.PerInch,
            };
            if (x > 0 && y > 0 && double.IsFinite(x) && double.IsFinite(y))
            {
                metadata.Resolution = new Resolution(x, y, unit);
            }
        }
    }

    // ICC, XMP and IPTC: whole values of their own tags.
    private static void ReadPackets(TiffFile file, TiffIfd ifd, RasterMetadata metadata, ref long kept)
    {
        long held = kept;
        byte[]? Blob(int tag)
        {
            if (!ifd.TryGet(tag, out TiffEntry entry) || entry.ValueAt < 0)
            {
                return null;
            }

            held += entry.ByteCount;
            file.Input.CheckMetadataBytes(held);
            return file.Bytes(entry);
        }

        if (Blob(TiffTags.IccProfile) is byte[] icc)
        {
            metadata.IccProfile = icc;
        }

        if (Blob(TiffTags.Xmp) is byte[] xmp)
        {
            metadata.Xmp = xmp;
        }

        // IPTC is stored as BYTE, UNDEFINED or (by Photoshop) LONG; the bytes are the IIM records either way.
        if (Blob(TiffTags.Iptc) is byte[] iim)
        {
            metadata.SetIptcSource(iim, file.Input.Limits.MaxMetadataBytes);
        }

        kept = held;
    }

    /// <summary>
    /// Returns the reference of a reduced-resolution page (a SubIFD or a COG overview) that has no geo tags of its own: its full
    /// page's, scaled to its size. Damage in the full page's tags was reported when that page was read, so it is ignored here.
    /// </summary>
    private static GeoReference? FromMainPage(TiffContainer image, TiffPage page)
    {
        if (!page.IsReduced || page.Width <= 0 || page.Height <= 0)
        {
            return null;
        }

        int main = page.Sub >= 0 ? page.Index : -1;
        for (int i = page.Index - 1; main < 0 && i >= 0; i--)
        {
            if (image.IsFullPage(i))
            {
                main = i;
            }
        }

        if (main < 0)
        {
            return null;
        }

        TiffFile file = image.File;
        TiffIfd ifd = image.Chain[main];
        if (!TiffGeo.Has(ifd))
        {
            return null;
        }

        double width = file.Integer(ifd, TiffTags.ImageWidth, 0);
        double height = file.Integer(ifd, TiffTags.ImageLength, 0);
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        long kept = 0;
        GeoReference? geo;
        try
        {
            geo = TiffGeo.Read(file, ifd, new WarningList(), strict: false, ref kept);
        }
        catch (CorruptDataException)
        {
            return null;
        }

        return geo?.Scaled(width / page.Width, height / page.Height);
    }

    private static TiffDetails Details(TiffContainer image, TiffPage page)
    {
        TiffDetails details = new()
        {
            PageIndex = page.Index,
            IsReducedResolution = page.IsReduced,
            ByteOrder = image.File.BigEndian ? TiffByteOrder.BigEndian : TiffByteOrder.LittleEndian,
            Layout = image.File.Big ? TiffLayout.Big : TiffLayout.Classic,
            Compression = (TiffCompression)page.Compression,
            Predictor = (TiffPredictor)page.Predictor,
            Photometric = (TiffPhotometric)page.Photometric,
            BitsPerSample = page.Compression is TiffCodes.SgiLog or TiffCodes.SgiLog24
                ? (int)image.File.Integer(page.Ifd, TiffTags.BitsPerSample, 16)
                : page.Bits,
            SampleFormat = (TiffSampleFormat)(int)image.File.Integer(page.Ifd, TiffTags.SampleFormat, 1) is var format
                && format is TiffSampleFormat.UnsignedInteger or TiffSampleFormat.SignedInteger or TiffSampleFormat.Float
                ? format
                : TiffSampleFormat.UnsignedInteger,
            BandCount = page.Samples,
            Planar = page.Planar,
            TileWidth = page.Tiled ? page.UnitWidth : null,
            TileHeight = page.Tiled ? page.UnitHeight : null,
            RowsPerStrip = page.Tiled ? null : page.UnitHeight,
            IsCloudOptimized = image.CloudOptimized,
            ExtraSamples = [.. page.Extra.Select(e => (TiffExtraSample)e)],
            InkNames = [.. page.InkNames],
            Unchanged = true,
            JpegLossless = page.LosslessJpeg,
            Palette = page.Photometric == 3 && page.Bits <= 8 && page.ColorMap is ushort[] map ? TiffPage.PaletteOf(map) : [],
        };
        return details;
    }
}
