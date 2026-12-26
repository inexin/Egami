using System.Buffers.Binary;

using Egami.Metadata;

namespace Egami.Formats.Webp;

/// <summary>
/// Rewrites a WebP file's ICCP, EXIF and XMP chunks (RFC 9649 section 2). The image data, animation frames and unknown chunks are
/// copied byte for byte. A file in the simple form that gains metadata gets a VP8X chunk. WebP keeps a resolution only in EXIF.
/// </summary>
internal sealed class WebpRewrite : RangeRewrite
{
    private const uint ContentCredentials = 0x41503243; // C2PA

    private const byte IccFlag = 0x20;
    private const byte AlphaFlag = 0x10;
    private const byte ExifFlag = 0x08;
    private const byte XmpFlag = 0x04;

    private readonly List<Chunk> _chunks = [];
    private readonly long _end;
    private readonly int _width;
    private readonly int _height;
    private readonly bool _hasAlpha;

    private WebpRewrite(EgamiInput input, RasterMetadata metadata, WebpParser parser)
        : base(input, metadata)
    {
        _width = parser.CanvasWidth;
        _height = parser.CanvasHeight;
        _hasAlpha = parser.HasAlpha;

        // The chunks up to the end the RIFF size gives, or the file's end where that comes first.
        Span<byte> header = stackalloc byte[8];
        long end = TryPeek(0, header) ? Math.Min(SourceLength, 8L + BinaryPrimitives.ReadUInt32LittleEndian(header[4..])) : SourceLength;
        long at = 12;
        while (at + 8 <= end && TryPeek(at, header))
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(header);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
            long total = Math.Min(8 + size + (size & 1), end - at);
            _chunks.Add(new Chunk(type, at, total));
            at += total;
        }

        _end = at;
    }

    internal override MetadataBlocks Supported => MetadataBlocks.Exif | MetadataBlocks.Xmp | MetadataBlocks.Icc | MetadataBlocks.Resolution;

    private readonly record struct Chunk(uint Type, long Offset, long Length);

    internal static WebpRewrite Open(EgamiInput input, ReaderOptions options)
    {
        // Read as a load reads it: the header, then the chunks after the image data.
        WebpParser parser = WebpParser.Open(input, options);
        if (parser.Animated)
        {
            parser.CountFrames();
        }
        else
        {
            parser.ReadToEnd(0);
        }

        RasterMetadata metadata = new();
        WebpReader.CopyMetadata(parser.Metadata, metadata);
        return new WebpRewrite(input, metadata, parser);
    }

    internal override (long Before, long After) Write(Stream destination, RasterMetadata target, MetadataBlocks changed, WarningList warnings)
    {
        bool Has(MetadataBlocks block) => (changed & block) != 0;

        List<Part>? icc = null, exifChunk = null, xmp = null;
        if (Has(MetadataBlocks.Icc))
        {
            icc = target.IccProfile.IsEmpty ? [] : NewChunk(WebpContainer.Iccp, target.IccProfile);
        }

        // An edit can change Metadata in place, so EXIF left out of the edit comes from the file's own chunk.
        ExifData? exif = Has(MetadataBlocks.Exif) ? target.Exif : FileExif();
        bool rewriteExif = Has(MetadataBlocks.Exif);
        if (Has(MetadataBlocks.Resolution))
        {
            if (target.Resolution is Resolution resolution)
            {
                exif = exif?.Copy() ?? new ExifData();
                SetExifResolution(exif, resolution);
                rewriteExif = true;
            }
            else if (exif is not null)
            {
                exif = exif.Copy();
                SetExifResolution(exif, null);
                rewriteExif = true;
            }
        }

        if (rewriteExif)
        {
            ReadOnlyMemory<byte> tiff = MetadataSnapshot.ExifBytes(exif);
            exifChunk = tiff.IsEmpty ? [] : NewChunk(WebpContainer.Exif, tiff);
        }

        if (Has(MetadataBlocks.Xmp))
        {
            xmp = target.Xmp.IsEmpty ? [] : NewChunk(WebpContainer.Xmp, target.Xmp);
        }

        byte flags = 0;
        flags |= (icc?.Count > 0 || (icc is null && Find(WebpContainer.Iccp))) ? IccFlag : (byte)0;
        flags |= (exifChunk?.Count > 0 || (exifChunk is null && Find(WebpContainer.Exif))) ? ExifFlag : (byte)0;
        flags |= (xmp?.Count > 0 || (xmp is null && Find(WebpContainer.Xmp))) ? XmpFlag : (byte)0;

        List<Part> body = [];
        int vp8x = _chunks.FindIndex(c => c.Type == WebpContainer.Vp8X);
        bool added = vp8x < 0 && changed != MetadataBlocks.None && (icc?.Count > 0 || exifChunk?.Count > 0 || xmp?.Count > 0);
        if (added)
        {
            body.AddRange(Vp8X((byte)(flags | (_hasAlpha ? AlphaFlag : 0))));
            body.AddRange(icc ?? []);
        }

        bool exifPlaced = false, xmpPlaced = false;
        int lastKept = -1; // Where the file's last chunk went, when it is copied as it is.
        foreach (Chunk chunk in _chunks)
        {
            if (chunk.Type == ContentCredentials && RemoveContentCredentials)
            {
                RemovedContentCredentials = true;
            }
            else if (chunk.Type == WebpContainer.Vp8X)
            {
                byte old = (byte)Math.Max(0, ByteAt(chunk.Offset + 8));
                byte updated = (byte)((old & ~(IccFlag | ExifFlag | XmpFlag)) | flags);
                if (changed == MetadataBlocks.None || updated == old)
                {
                    body.Add(Part.Source(chunk.Offset, chunk.Length));
                }
                else
                {
                    // Only the flags change; the canvas and whatever a later version adds stay as they were.
                    body.Add(Part.Source(chunk.Offset, 8));
                    body.Add(Part.New(new byte[] { updated }));
                    body.Add(Part.Source(chunk.Offset + 9, chunk.Length - 9));
                }

                // A new profile goes right after VP8X, before the animation and image chunks.
                body.AddRange(icc ?? []);
            }
            else if (chunk.Type == WebpContainer.Iccp && icc is not null)
            {
            }
            else if (chunk.Type == WebpContainer.Exif && exifChunk is not null)
            {
                body.AddRange(exifPlaced ? [] : exifChunk);
                exifPlaced = true;
            }
            else if (chunk.Type == WebpContainer.Xmp && xmp is not null)
            {
                body.AddRange(xmpPlaced ? [] : xmp);
                xmpPlaced = true;
            }
            else
            {
                lastKept = chunk.Offset == _chunks[^1].Offset ? body.Count : -1;
                body.Add(Part.Source(chunk.Offset, chunk.Length));
            }
        }

        List<Part> appended = [];
        appended.AddRange(exifPlaced ? [] : exifChunk ?? []);
        appended.AddRange(xmpPlaced ? [] : xmp ?? []);
        if (appended.Count > 0)
        {
            // A last chunk that was cut short gets the size of what is there, and its padding byte back, so what follows
            // starts where readers look.
            if (lastKept >= 0)
            {
                Chunk last = _chunks[^1];
                long held = last.Length - 8;
                if (BinaryPrimitives.ReadUInt32LittleEndian(ReadRange(last.Offset + 4, 4)) > held)
                {
                    byte[] size32 = new byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(size32, (uint)held);
                    body[lastKept] = Part.Source(last.Offset, 4);
                    body.InsertRange(lastKept + 1, [Part.New(size32), Part.Source(last.Offset + 8, held)]);
                }
            }

            if ((Size(body) & 1) != 0)
            {
                body.Add(Part.New(new byte[1]));
            }

            body.AddRange(appended);
        }

        byte[] riff = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(riff, WebpContainer.Riff);
        long size = 4 + Size(body);
        if (size > uint.MaxValue - 1)
        {
            throw new InvalidOperationException("The file would be larger than a RIFF container holds.");
        }

        BinaryPrimitives.WriteUInt32LittleEndian(riff.AsSpan(4), (uint)size);
        BinaryPrimitives.WriteUInt32LittleEndian(riff.AsSpan(8), WebpContainer.Webp);

        List<Part> output = changed == MetadataBlocks.None && !RemovedContentCredentials ? [Part.Source(0, 12)] : [Part.New(riff)];
        output.AddRange(body);
        if (_end < SourceLength)
        {
            output.Add(Part.Source(_end, SourceLength - _end));
        }

        if (changed != MetadataBlocks.None)
        {
            WarnOfStaleData(target, changed, Find(ContentCredentials), otherImages: false, warnings);
        }

        return (SourceLength, WriteParts(destination, output));
    }

    private static long Size(List<Part> parts) => parts.Sum(p => p.Bytes.IsEmpty ? p.Length : p.Bytes.Length);

    // A chunk as parts, so its data is not copied: FourCC and size, the data, then a padding byte when the size is odd.
    private static List<Part> NewChunk(uint type, ReadOnlyMemory<byte> data)
    {
        byte[] head = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(head, type);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), (uint)data.Length);
        return (data.Length & 1) == 0 ? [Part.New(head), Part.New(data)] : [Part.New(head), Part.New(data), Part.New(new byte[1])];
    }

    private List<Part> Vp8X(byte flags)
    {
        byte[] data = new byte[10];
        data[0] = flags;
        for (int i = 0; i < 3; i++)
        {
            data[4 + i] = (byte)((_width - 1) >> (8 * i));
            data[7 + i] = (byte)((_height - 1) >> (8 * i));
        }

        return NewChunk(WebpContainer.Vp8X, data);
    }

    private bool Find(uint type) => _chunks.Exists(c => c.Type == type);

    private ExifData? FileExif()
    {
        int at = _chunks.FindIndex(c => c.Type == WebpContainer.Exif);
        if (at < 0)
        {
            return null;
        }

        byte[] size = ReadRange(_chunks[at].Offset + 4, 4);
        byte[] data = ReadRange(_chunks[at].Offset + 8, Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(size), _chunks[at].Length - 8));
        return ExifData.Parse(RawProfiles.WithoutExifHeader(data), Input.Limits.MaxMetadataBytes);
    }
}
