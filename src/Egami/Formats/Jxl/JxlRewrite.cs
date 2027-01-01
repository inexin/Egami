using System.Buffers.Binary;

using Egami.ContentCredentials;
using Egami.Metadata;

namespace Egami.Formats.Jxl;

/// <summary>
/// Rewrites a JPEG XL file's Exif and xml boxes (ISO/IEC 18181-2). The codestream and every other box are copied byte for byte,
/// also the xml boxes after the first when the XMP is changed (removing it removes them too); a bare codestream that gains
/// metadata is wrapped in a container, unchanged, in a jxlc box. The color profile and the orientation are part of the
/// codestream, which is not re-encoded.
/// </summary>
internal sealed class JxlRewrite : RangeRewrite
{
    private const uint Jxlc = 0x6A786C63;
    private const uint Jxlp = 0x6A786C70;
    private const uint ExifBox = 0x45786966;
    private const uint XmlBox = 0x786D6C20;
    private const uint Brob = 0x62726F62;
    private const uint Jbrd = 0x6A627264;
    private const uint Jumb = 0x6A756D62;
    private const uint Jhgm = 0x6A68676D;

    private readonly List<Box> _boxes = [];
    private readonly long _end;
    private readonly bool _bare;
    private readonly ImageOrientation _orientation;

    private JxlRewrite(EgamiInput input, RasterMetadata metadata)
        : base(input, metadata)
    {
        _orientation = metadata.Exif?.Orientation ?? ImageOrientation.Normal;
        Span<byte> header = stackalloc byte[16];
        _bare = TryPeek(0, header[..2]) && header[0] == 0xFF && header[1] == 0x0A;
        long at = 0;
        while (!_bare && TryPeek(at, header[..8]))
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            uint type = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
            int head = 8;
            if (size == 1)
            {
                if (!TryPeek(at, header))
                {
                    break;
                }

                ulong large = BinaryPrimitives.ReadUInt64BigEndian(header[8..]);
                size = large > long.MaxValue ? long.MaxValue : (long)large;
                head = 16;
            }
            else if (size == 0)
            {
                size = SourceLength - at;
            }

            if (size < head || size > SourceLength - at)
            {
                break;
            }

            // A brob box starts with the type of the box it compresses.
            uint inner = type == Brob && size >= head + 4 && TryPeek(at + head, header[..4]) ? BinaryPrimitives.ReadUInt32BigEndian(header) : type;
            _boxes.Add(new Box(type, inner, at, head, size));
            at += size;
        }

        _end = at;
    }

    // Resolution, IPTC and text have no place; the ICC profile is in the codestream.
    internal override MetadataBlocks Supported => MetadataBlocks.Exif | MetadataBlocks.Xmp;

    private readonly record struct Box(uint Type, uint Inner, long Offset, int Head, long Length);

    internal static JxlRewrite Open(EgamiInput input, ReaderOptions options) =>
        new(input, JxlImageDecoder.ReadMetadata(input, options));

    internal override string WhyNotStored(MetadataBlocks block, string format, string what) => block == MetadataBlocks.Icc
        ? "A JPEG XL file keeps its color profile in the codestream, which an edit does not re-encode; the profile was kept."
        : base.WhyNotStored(block, format, what);

    internal override (long Before, long After) Write(Stream destination, RasterMetadata target, MetadataBlocks changed, WarningList warnings)
    {
        bool hasExif = _boxes.Any(b => b.Inner == ExifBox), hasXmp = _boxes.Any(b => b.Inner == XmlBox);
        List<Part>? exif = null, xmp = null;
        if ((changed & MetadataBlocks.Exif) != 0)
        {
            ExifData? data = target.Exif;
            if (data is not null && data.TryGet(ExifKey.Orientation, out _) && data.Orientation != _orientation)
            {
                warnings.Add("Metadata.OrientationNotStored",
                    "A JPEG XL file keeps its orientation in the codestream, which an edit does not re-encode; the orientation was kept.");
                data = data.Copy();
                data.Orientation = _orientation;
            }

            ReadOnlyMemory<byte> tiff = MetadataSnapshot.ExifBytes(data);
            exif = tiff.IsEmpty ? [] : NewBox(ExifBox, 4, tiff);
        }

        if ((changed & MetadataBlocks.Xmp) != 0)
        {
            xmp = target.Xmp.IsEmpty ? [] : NewBox(XmlBox, 0, target.Xmp);
        }

        HashSet<long> stores = RemoveContentCredentials ? Stores() : [];
        RemovedContentCredentials = stores.Count > 0;

        // Reconstruction data may hold the original JPEG's APP11 segments, so it goes with the store.
        bool reconstruction = BreaksReconstruction(exif is not null, xmp is not null)
            || (RemovedContentCredentials && _boxes.Any(b => b.Type == Jbrd));
        List<Part> output = [];
        if (_bare)
        {
            if (exif is { Count: > 0 } || xmp is { Count: > 0 })
            {
                byte[] start = [.. JxlContainer.Signature, 0, 0, 0, 20, .. "ftypjxl "u8, 0, 0, 0, 0, .. "jxl "u8];
                output.Add(Part.New(start));
                output.AddRange(exif ?? []);
                output.AddRange(xmp ?? []);
                output.Add(Part.New(Header(Jxlc, SourceLength)));
            }

            output.Add(Part.Source(0, SourceLength));
        }
        else
        {
            bool exifPlaced = false, xmpPlaced = false;
            foreach (Box box in _boxes)
            {
                if (box.Type is Jxlc or Jxlp)
                {
                    // New boxes go before the codestream, where a reader finds them without reading past it.
                    if (!hasExif && !exifPlaced)
                    {
                        output.AddRange(exif ?? []);
                        exifPlaced = true;
                    }

                    if (!hasXmp && !xmpPlaced)
                    {
                        output.AddRange(xmp ?? []);
                        xmpPlaced = true;
                    }
                }

                if (box.Inner == ExifBox && exif is not null)
                {
                    output.AddRange(exifPlaced ? [] : exif);
                    exifPlaced = true;
                }
                // The first xml box is the XMP a reader takes; others hold other documents. Taking the XMP out takes them all, or the
                // next one would be read as XMP.
                else if (box.Inner == XmlBox && xmp is not null && (!xmpPlaced || xmp.Count == 0))
                {
                    output.AddRange(xmpPlaced ? [] : xmp);
                    xmpPlaced = true;
                }
                else if ((box.Type != Jbrd || !reconstruction) && !stores.Contains(box.Offset))
                {
                    output.Add(Part.Source(box.Offset, box.Length));
                }
            }

            if (_end < SourceLength)
            {
                output.Add(Part.Source(_end, SourceLength - _end));
            }
        }

        if (changed != MetadataBlocks.None || RemovedContentCredentials)
        {
            if (reconstruction)
            {
                warnings.Add("Metadata.JpegReconstructionDropped",
                    "The data that rebuilt the original JPEG file no longer fits the edited metadata and was removed; the pixels are unchanged.");
            }

        }

        if (changed != MetadataBlocks.None)
        {
            WarnOfStaleData(target, changed, _boxes.Any(b => b.Inner == Jumb), _boxes.Any(b => b.Inner == Jhgm), warnings);
        }

        return (SourceLength, WriteParts(destination, output));
    }

    // Where the boxes that hold a C2PA manifest store start (C2PA, A.3.7).
    private HashSet<long> Stores()
    {
        HashSet<long> stores = [];
        Span<byte> description = stackalloc byte[24];
        foreach (Box box in _boxes)
        {
            if (box.Type == Jumb && TryPeek(box.Offset + box.Head, description) && ContentCredentialsLocator.IsStoreDescription(description))
            {
                stores.Add(box.Offset);
            }
        }

        return stores;
    }

    // JPEG reconstruction data takes the original file's Exif and XMP from these boxes, if the JPEG had them, so it no longer
    // fits once they change.
    private bool BreaksReconstruction(bool exif, bool xmp)
    {
        int at = _boxes.FindIndex(b => b.Type == Jbrd);
        if (at < 0 || !(exif || xmp))
        {
            return false;
        }

        Box box = _boxes[at];
        try
        {
            JxlJbrd data = JxlJbrd.Parse(ReadRange(box.Offset + box.Head, box.Length - box.Head), Input.Limits);
            return (exif && data.ExifLength > 0) || (xmp && data.XmpLength > 0);
        }
        catch (CorruptDataException)
        {
            // It rebuilds nothing as it is, so it stays as it was.
            return false;
        }
    }

    // A box's header and its contents, after zeroed leading bytes (the Exif box's TIFF header offset).
    private static List<Part> NewBox(uint type, int zeros, ReadOnlyMemory<byte> content)
    {
        byte[] header = Header(type, zeros + (long)content.Length);
        if (zeros > 0)
        {
            Array.Resize(ref header, header.Length + zeros);
        }

        return [Part.New(header), Part.New(content)];
    }

    private static byte[] Header(uint type, long content)
    {
        bool large = content > uint.MaxValue - 8;
        byte[] header = new byte[large ? 16 : 8];
        BinaryPrimitives.WriteUInt32BigEndian(header, large ? 1 : (uint)(content + 8));
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), type);
        if (large)
        {
            BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(8), (ulong)content + 16);
        }

        return header;
    }
}
