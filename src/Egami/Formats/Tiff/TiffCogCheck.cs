using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Egami.Formats.Tiff;

/// <summary>
/// What <see cref="TiffImage.CheckCloudOptimized(string)"/> found: whether the file is laid out as a Cloud Optimized GeoTIFF,
/// and each problem, as errors (the file is not one) and warnings (it is, but a reader may not get the best of it).
/// </summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/MapImages.cs" region="map-cog"/>
/// </example>
public sealed class CloudOptimizedCheck
{
    internal CloudOptimizedCheck(List<string> errors, List<string> warnings, List<Size> overviews)
    {
        Errors = errors;
        Warnings = warnings;
        Overviews = overviews;
    }

    /// <summary>Gets whether the file is a Cloud Optimized GeoTIFF: no errors were found.</summary>
    public bool IsCloudOptimized => Errors.Count == 0;

    /// <summary>Gets each way the file breaks the layout, in plain words.</summary>
    public IReadOnlyList<string> Errors { get; }

    /// <summary>Gets each way the file keeps the layout but could serve readers better, such as a large image without overviews.</summary>
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>
    /// Gets the sizes of the overviews, the reduced-resolution images in the main chain of IFDs after the full image, in the
    /// file's order (largest first in a COG); empty when there are none.
    /// </summary>
    public IReadOnlyList<Size> Overviews { get; }
}

/// <summary>
/// Checks the layout of a Cloud Optimized GeoTIFF, from the OGC COG standard and GDAL's COG driver documentation: the image
/// tiled, its overviews in the main chain after it each smaller than the last, every IFD before the pixel data, the data of the
/// smallest overview first and of the full image last with each level's tiles in row order, and, where GDAL's structural
/// metadata (the "ghost area" after the header) declares them, each tile's size before it and its last four bytes after it.
/// </summary>
internal static class TiffCogCheck
{
    /// <summary>The most tiles whose leader and trailer are read; past it a check reads the first and last of each level only.</summary>
    private const int MaxTilesRead = 1 << 20;

    /// <summary>Returns the ghost area's lines as keys and values, or <see langword="null"/> when the file has none.</summary>
    public static Dictionary<string, string>? Ghost(TiffContainer image)
    {
        long at = image.File.Big ? 16 : 8;
        Span<byte> line = stackalloc byte[43];
        if (image.Source.Read(at, line) < line.Length || !line.StartsWith(Encoding.ASCII.GetBytes(TiffCog.SizeKey))
            || !int.TryParse(line.Slice(TiffCog.SizeKey.Length, 6), NumberStyles.None, CultureInfo.InvariantCulture, out int size)
            || !line[(TiffCog.SizeKey.Length + 6)..].SequenceEqual(" bytes\n"u8) || size > 65536)
        {
            return null;
        }

        byte[] text = new byte[size];
        int read = image.Source.Read(at + line.Length, text);
        Dictionary<string, string> fields = [];
        foreach (string entry in Encoding.ASCII.GetString(text, 0, read).Split('\n'))
        {
            int equals = entry.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0)
            {
                fields[entry[..equals]] = entry[(equals + 1)..];
            }
        }

        return fields;
    }

    /// <summary>
    /// Returns whether the file declares itself a COG and its IFDs bear it out, reading no more than the IFDs already read and one
    /// tile offset: the ghost area says LAYOUT=IFDS_BEFORE_DATA, every IFD of the main chain is tiled, their offsets ascend, and
    /// the last one lies before the first tile of the last level, whose data comes first.
    /// </summary>
    public static bool Declared(TiffContainer image)
    {
        IReadOnlyList<TiffIfd> chain = image.Chain;
        if (chain.Count == 0 || Ghost(image) is not { } ghost || !ghost.TryGetValue("LAYOUT", out string? layout) || layout != "IFDS_BEFORE_DATA")
        {
            return false;
        }

        for (int i = 0; i < chain.Count; i++)
        {
            if (!chain[i].Has(TiffTags.TileOffsets) || (i > 0 && chain[i].Offset <= chain[i - 1].Offset))
            {
                return false;
            }
        }

        try
        {
            return chain[^1].TryGet(TiffTags.TileOffsets, out TiffEntry offsets) && offsets.Count > 0
                && (ulong)chain[^1].Offset < image.File.Integer(offsets, 0);
        }
        catch (CorruptDataException)
        {
            return false;
        }
    }

    public static CloudOptimizedCheck Check(TiffContainer image)
    {
        List<string> errors = [];
        List<string> warnings = [];
        TiffFile file = image.File;
        IReadOnlyList<TiffIfd> chain = image.Chain;
        Dictionary<string, string>? ghost = Ghost(image);
        if (ghost is null)
        {
            warnings.Add("No GDAL structural metadata follows the header, so readers cannot tell the layout from the file's first bytes.");
        }
        else if (!ghost.TryGetValue("LAYOUT", out string? layout) || layout != "IFDS_BEFORE_DATA")
        {
            errors.Add("The GDAL structural metadata does not say LAYOUT=IFDS_BEFORE_DATA.");
        }

        // The levels: the full image first, then the reduced pages of the main chain; transparency masks are left aside.
        List<(TiffIfd Ifd, int Index, long Width, long Height)> levels = [];
        for (int i = 0; i < chain.Count; i++)
        {
            (uint subfile, int photometric) = TiffPage.Kind(file, chain[i]);
            if ((subfile & 4) != 0 || photometric == 4)
            {
                continue;
            }

            long width = (long)file.Integer(chain[i], TiffTags.ImageWidth, 0);
            long height = (long)file.Integer(chain[i], TiffTags.ImageLength, 0);
            if (levels.Count == 0 && (subfile & 1) != 0)
            {
                errors.Add($"The first image (IFD {i}) is a reduced-resolution one; the full-resolution image must come first.");
            }
            else if (levels.Count > 0 && (subfile & 1) == 0)
            {
                errors.Add($"IFD {i} is a second full-resolution image; a Cloud Optimized GeoTIFF holds one, and its overviews.");
                continue;
            }

            levels.Add((chain[i], i, width, height));
        }

        if (levels.Count == 0)
        {
            errors.Add("The file holds no image.");
            return new CloudOptimizedCheck(errors, warnings, []);
        }

        for (int i = 1; i < chain.Count; i++)
        {
            if (chain[i].Offset <= chain[i - 1].Offset)
            {
                errors.Add($"IFD {i} lies at {chain[i].Offset}, before IFD {i - 1} at {chain[i - 1].Offset}; the IFDs must come in order.");
            }
        }

        (TiffIfd _, int _, long fullWidth, long fullHeight) = levels[0];
        if (levels.Count == 1 && (fullWidth > 512 || fullHeight > 512))
        {
            warnings.Add($"The image is {fullWidth} × {fullHeight} and has no overviews, so a reader must read it all to show it small.");
        }

        for (int l = 1; l < levels.Count; l++)
        {
            (_, int index, long width, long height) = levels[l];
            (_, int aboveIndex, long aboveWidth, long aboveHeight) = levels[l - 1];
            if (width > aboveWidth || height > aboveHeight || (width == aboveWidth && height == aboveHeight))
            {
                errors.Add($"The overview in IFD {index} ({width} × {height}) is not smaller than the image in IFD {aboveIndex} ({aboveWidth} × {aboveHeight}).");
            }
        }

        // Each level's tiles: present, and where their data lies.
        long lastIfd = chain.Max(ifd => ifd.Offset);
        bool leaders = ghost is not null && ghost.TryGetValue("BLOCK_LEADER", out string? leader) && leader == "SIZE_AS_UINT4";
        bool trailers = ghost is not null && ghost.TryGetValue("BLOCK_TRAILER", out string? trailer) && trailer == "LAST_4_BYTES_REPEATED";
        List<(ulong First, ulong Last)> spans = [];
        long tilesRead = 0;
        long arrayBytes = 0;
        foreach ((TiffIfd ifd, int index, long width, long height) in levels)
        {
            file.Input.CancellationToken.ThrowIfCancellationRequested();
            if (!ifd.TryGet(TiffTags.TileOffsets, out TiffEntry offsetsEntry) || !ifd.TryGet(TiffTags.TileByteCounts, out TiffEntry countsEntry))
            {
                errors.Add($"The image in IFD {index} is not tiled.");
                spans.Add((0, 0));
                continue;
            }

            // A level is read for as many tiles as its size needs, whatever its arrays declare.
            long expected = Tiles(file, ifd, width, height);
            if (offsetsEntry.Count != expected || countsEntry.Count != expected)
            {
                errors.Add($"IFD {index} declares {offsetsEntry.Count} tile offsets and {countsEntry.Count} byte counts; its size needs {expected}.");
            }

            offsetsEntry = offsetsEntry with { Count = Math.Min(offsetsEntry.Count, expected) };
            countsEntry = countsEntry with { Count = Math.Min(countsEntry.Count, expected) };

            // Each level's arrays are its own, so together they are no longer than the file.
            arrayBytes += (offsetsEntry.Count * offsetsEntry.ValueSize) + (countsEntry.Count * countsEntry.ValueSize);
            if (arrayBytes > image.Source.Length)
            {
                errors.Add($"The tile offsets and byte counts up to IFD {index} are longer than the file, so levels share them.");
                spans.Add((0, 0));
                continue;
            }

            ulong[] offsets;
            ulong[] counts;
            try
            {
                offsets = file.Integers(offsetsEntry, expected);
                counts = file.Integers(countsEntry, expected);
            }
            catch (CorruptDataException e)
            {
                errors.Add($"The tile offsets or byte counts of IFD {index} cannot be read: {e.Message}");
                spans.Add((0, 0));
                continue;
            }

            ulong first = ulong.MaxValue;
            ulong last = 0;
            ulong previous = 0;
            bool ordered = true;
            int badLeaders = 0;
            int badTrailers = 0;
            for (int t = 0; t < offsets.Length && t < counts.Length; t++)
            {
                if (offsets[t] == 0 || counts[t] == 0)
                {
                    // A sparse tile, which has no data.
                    continue;
                }

                ordered &= offsets[t] >= previous;
                previous = offsets[t];
                first = Math.Min(first, offsets[t]);
                last = Math.Max(last, offsets[t]);
                bool read = tilesRead++ < MaxTilesRead || t == 0 || t == offsets.Length - 1;
                if (read && leaders && !LeaderMatches(image, offsets[t], counts[t]))
                {
                    badLeaders++;
                }

                if (read && trailers && !TrailerMatches(image, offsets[t], counts[t]))
                {
                    badTrailers++;
                }
            }

            if (!ordered)
            {
                errors.Add($"The tiles of IFD {index} are not stored in row order.");
            }

            if (badLeaders > 0)
            {
                errors.Add($"{badLeaders} tile{(badLeaders == 1 ? string.Empty : "s")} of IFD {index} lack the byte count BLOCK_LEADER=SIZE_AS_UINT4 says comes before each.");
            }

            if (badTrailers > 0)
            {
                errors.Add($"{badTrailers} tile{(badTrailers == 1 ? string.Empty : "s")} of IFD {index} lack the repeat of their last 4 bytes BLOCK_TRAILER=LAST_4_BYTES_REPEATED says follows each.");
            }

            if (first != ulong.MaxValue && first <= (ulong)lastIfd)
            {
                errors.Add($"The data of IFD {index} starts at {first}, before the IFD at {lastIfd}; every IFD must come before the data.");
            }

            spans.Add((first, last));
        }

        // The smallest overview's data first and the full image's last.
        for (int l = 0; l + 1 < levels.Count; l++)
        {
            (ulong first, _) = spans[l];
            (ulong smallerFirst, ulong smallerLast) = spans[l + 1];
            if (first != ulong.MaxValue && smallerFirst != ulong.MaxValue && first != 0 && smallerLast != 0 && first <= smallerLast)
            {
                errors.Add($"The data of IFD {levels[l].Index} does not all follow that of the smaller IFD {levels[l + 1].Index}; the smallest overview's data must come first.");
            }
        }

        return new CloudOptimizedCheck(errors, warnings, [.. levels.Skip(1).Select(l => new Size((int)Math.Min(l.Width, int.MaxValue), (int)Math.Min(l.Height, int.MaxValue)))]);
    }

    // The tiles a level of the given size holds, one set per plane.
    private static long Tiles(TiffFile file, TiffIfd ifd, long width, long height)
    {
        long tileWidth = (long)Math.Min(file.Integer(ifd, TiffTags.TileWidth, 0), int.MaxValue);
        long tileHeight = (long)Math.Min(file.Integer(ifd, TiffTags.TileLength, 0), int.MaxValue);
        if (tileWidth <= 0 || tileHeight <= 0 || width <= 0 || height <= 0)
        {
            return 0;
        }

        long planes = file.Integer(ifd, TiffTags.PlanarConfiguration, 1) == 2
            ? (long)Math.Min(file.Integer(ifd, TiffTags.SamplesPerPixel, 1), ushort.MaxValue)
            : 1;
        double tiles = (double)((Math.Min(width, uint.MaxValue) + tileWidth - 1) / tileWidth)
            * ((Math.Min(height, uint.MaxValue) + tileHeight - 1) / tileHeight) * planes;
        return (long)Math.Min(tiles, int.MaxValue);
    }

    private static bool LeaderMatches(TiffContainer image, ulong offset, ulong count)
    {
        Span<byte> four = stackalloc byte[4];
        return offset >= 4 && image.Source.Read((long)offset - 4, four) == 4 && BinaryPrimitives.ReadUInt32LittleEndian(four) == count;
    }

    private static bool TrailerMatches(TiffContainer image, ulong offset, ulong count)
    {
        if (count < 4)
        {
            return true;
        }

        Span<byte> eight = stackalloc byte[8];
        return image.Source.Read((long)(offset + count - 4), eight) == 8 && eight[..4].SequenceEqual(eight[4..]);
    }
}
