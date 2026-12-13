using System.Buffers.Binary;

using Egami.Metadata;

namespace Egami.Formats.Psd;

/// <summary>
/// Rewrites the image resources of a PSD or PSB file (Adobe Photoshop File Formats specification, "Image Resources Section").
/// The header, color mode data, layers and image data are copied as they are, and so is every resource the edit leaves alone.
/// </summary>
internal sealed class PsdRewrite : RangeRewrite
{
    private const int ResolutionId = 1005;
    private const int IptcId = PhotoshopResources.IptcId;
    private const int IccId = 1039;
    private const int UntaggedProfileId = 1041;
    private const int ExifId = 1058;
    private const int Exif3Id = 1059;
    private const int XmpId = 1060;
    private const int IptcDigestId = PhotoshopResources.IptcDigestId;

    private readonly ExifData? _exif;
    private readonly bool _converted;

    private PsdRewrite(EgamiInput input, RasterMetadata metadata, bool converted)
        : base(input, metadata)
    {
        // What the file holds: the caller may change the metadata in place.
        _exif = metadata.Exif?.Copy();
        _converted = converted;
    }

    // A file read into another color model than its own keeps the profile of its own, which the loaded metadata leaves out.
    internal override MetadataBlocks Supported =>
        MetadataBlocks.Exif | MetadataBlocks.Xmp | MetadataBlocks.Iptc | MetadataBlocks.Resolution | (_converted ? MetadataBlocks.None : MetadataBlocks.Icc);

    /// <summary>Opens a file that can seek.</summary>
    internal static PsdRewrite Open(EgamiInput input, ReaderOptions options)
    {
        PsdFile file = PsdFile.Read(input, options, wantsLayers: _ => false);
        bool converted = file.Mode == PsdColorMode.Lab || (file.Mode == PsdColorMode.Cmyk && file.MergedAlpha);
        return new PsdRewrite(input, PsdReader.Metadata(input, file, options), converted);
    }

    internal override (long Before, long After) Write(Stream destination, RasterMetadata target, MetadataBlocks changed, WarningList warnings)
    {
        if (changed == MetadataBlocks.None)
        {
            return (SourceLength, WriteParts(destination, [Part.Source(0, SourceLength)]));
        }

        // The header is 26 bytes, then the color mode data and the image resources, each after its length.
        long section = 30L + UInt32(26);
        long start = section + 4;
        long end = start + UInt32(section);
        List<Resource> resources = Walk(start, end, out long damaged);
        Edit(resources, target, changed, warnings);

        long length = 0;
        List<Part> parts = [Part.Source(0, section), default];
        foreach (Resource resource in resources)
        {
            parts.Add(resource.Part);
            length += resource.Part.Bytes.IsEmpty ? resource.Part.Length : resource.Part.Bytes.Length;
            if ((resource.Part.Length & 1) != 0)
            {
                // The last resource lacked its padding byte.
                parts.Add(Part.New(new byte[1]));
                length++;
            }
        }

        if (damaged < end)
        {
            parts.Add(Part.Source(damaged, end - damaged));
            length += end - damaged;
        }

        if (length > uint.MaxValue)
        {
            throw new InvalidOperationException("The image resources would pass 4 GB, the most a PSD file holds.");
        }

        byte[] size = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(size, (uint)length);
        parts[1] = Part.New(size);
        parts.Add(Part.Source(end, SourceLength - end));
        WarnOfStaleData(target, changed, contentCredentials: false, otherImages: false, warnings);
        return (SourceLength, WriteParts(destination, parts));
    }

    private void Edit(List<Resource> resources, RasterMetadata target, MetadataBlocks changed, WarningList warnings)
    {
        bool Has(MetadataBlocks block) => (changed & block) != 0;
        ExifData? exif = Has(MetadataBlocks.Exif) ? target.Exif : _exif;
        bool writeExif = Has(MetadataBlocks.Exif);
        if (Has(MetadataBlocks.Resolution))
        {
            Resolution? resolution = target.Resolution;
            Resource? old = resources.Find(r => r.Id == ResolutionId);
            byte[] data = PhotoshopResources.ResolutionInfo(old is null ? default : ReadRange(old.DataStart, old.DataLength), resolution);
            Set(resources, ResolutionId, data);
            if (resolution is { Unit: ResolutionUnit.None })
            {
                warnings.Add("Metadata.ResolutionNotStored", "PSD has no place for an aspect ratio without a unit, so no resolution was stored.");
            }

            if (exif is not null && (exif.TryGet(ExifKey.XResolution, out _) || exif.TryGet(ExifKey.YResolution, out _)))
            {
                exif = exif.Copy();
                SetExifResolution(exif, resolution);
                writeExif = true;
            }
        }

        if (writeExif)
        {
            Set(resources, ExifId, MetadataSnapshot.ExifBytes(exif));

            // The other EXIF resource would keep what this edit changed.
            Set(resources, Exif3Id, default);
        }

        if (Has(MetadataBlocks.Xmp))
        {
            Set(resources, XmpId, target.Xmp);
        }

        if (Has(MetadataBlocks.Icc))
        {
            Set(resources, IccId, target.IccProfile);
            if (!target.IccProfile.IsEmpty)
            {
                Set(resources, UntaggedProfileId, default);
            }
        }

        if (Has(MetadataBlocks.Iptc))
        {
            ReadOnlyMemory<byte> iim = target.IptcBytes;
            Set(resources, IptcId, iim);
            Set(resources, IptcDigestId, iim.IsEmpty ? default : PhotoshopResources.Digest(iim.Span));
        }
    }

    // Puts the data where the resource was, or before the first with a higher id; empty data removes it.
    private static void Set(List<Resource> resources, int id, ReadOnlyMemory<byte> data)
    {
        int at = resources.FindIndex(r => r.Id == id);
        ReadOnlyMemory<byte> name = at < 0 ? default : resources[at].Name;
        resources.RemoveAll(r => r.Id == id);
        if (data.IsEmpty)
        {
            return;
        }

        if (at < 0)
        {
            at = resources.FindIndex(r => r.Id > id);
            at = at < 0 ? resources.Count : at;
        }

        byte[] block = PhotoshopResources.Block((ushort)id, data.Span, name.Span);
        resources.Insert(at, new Resource(id, Part.New(block), 0, 0, name));
    }

    // The resources up to the end of the section, or to the first damaged one, where damaged is left.
    private List<Resource> Walk(long start, long end, out long damaged)
    {
        List<Resource> resources = [];
        Span<byte> head = stackalloc byte[7];
        Span<byte> number = stackalloc byte[4];
        long at = start;
        while (at + 12 <= end && TryPeek(at, head))
        {
            if (!head[..4].SequenceEqual("8BIM"u8) && !head[..4].SequenceEqual("MeSa"u8) && !head[..4].SequenceEqual("PHUT"u8)
                && !head[..4].SequenceEqual("AgHg"u8) && !head[..4].SequenceEqual("DCSR"u8))
            {
                break;
            }

            // The name is a Pascal string padded to an even length.
            int name = (head[6] + 2) & ~1;
            long data = at + 6 + name + 4;
            if (data > end || !TryPeek(data - 4, number))
            {
                break;
            }

            long size = BinaryPrimitives.ReadUInt32BigEndian(number);
            if (size > end - data)
            {
                break;
            }

            long next = Math.Min(end, data + size + (size & 1));
            ushort id = BinaryPrimitives.ReadUInt16BigEndian(head[4..]);
            resources.Add(new Resource(id, Part.Source(at, next - at), data, size, ReadRange(at + 6, name)));
            at = next;
        }

        damaged = at;
        return resources;
    }

    private uint UInt32(long offset)
    {
        Span<byte> number = stackalloc byte[4];
        return TryPeek(offset, number) ? BinaryPrimitives.ReadUInt32BigEndian(number) : throw Input.Corrupt(offset, "The file ends early.");
    }

    private sealed record Resource(int Id, Part Part, long DataStart, long DataLength, ReadOnlyMemory<byte> Name);
}
