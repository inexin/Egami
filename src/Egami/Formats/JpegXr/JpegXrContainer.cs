using System.Buffers.Binary;
using System.Runtime.InteropServices;

using Egami.Formats.Jpeg2000;
using Egami.Formats.Tiff;
using Egami.Metadata;

namespace Egami.Formats.JpegXr;

/// <summary>
/// The file format of T.832 Annex A: a little-endian TIFF-like header and one image file directory, which names the pixel
/// format and locates the image codestream, a separate alpha codestream and the metadata. Or the boxes of a JPX file
/// (T.834), whose codestream boxes hold the image and, second, its alpha, and which name no pixel format.
/// </summary>
internal sealed class JpegXrContainer
{
    private const int TagPixelFormat = 0xBC01;
    private const int TagTransformation = 0xBC02;
    public const int TagColorInfo = 0xBC05;
    private const int TagImageWidth = 0xBC80;
    private const int TagImageHeight = 0xBC81;
    private const int TagWidthResolution = 0xBC82;
    private const int TagHeightResolution = 0xBC83;
    private const int TagImageOffset = 0xBCC0;
    private const int TagImageByteCount = 0xBCC1;
    private const int TagAlphaOffset = 0xBCC2;
    private const int TagAlphaByteCount = 0xBCC3;

    // SPATIAL_XFRM 0 to 7 as EXIF orientations.
    private static ReadOnlySpan<byte> Orientations => [1, 4, 2, 3, 6, 7, 5, 8];

    /// <summary>Gets the container's TIFF structure, or null for a JPX file.</summary>
    public TiffFile? File { get; init; }

    public TiffIfd? Ifd { get; init; }

    /// <summary>Gets the boxes of a JPX file, or null for a TIFF-like one.</summary>
    public Jp2File? Boxes { get; init; }

    /// <summary>Gets the file's pixel format; a JPX file's is read from its codestream headers.</summary>
    public JpegXrPixelFormat PixelFormat { get; set; } = null!;

    /// <summary>Gets the image codestream's offset in the file.</summary>
    public required int ImageOffset { get; init; }

    /// <summary>Gets the separate alpha codestream's offset, or 0 without one.</summary>
    public required int AlphaOffset { get; init; }

    /// <summary>Gets the container's transform, or null when it does not say.</summary>
    public int? Transform { get; init; }

    public double HorizontalResolution { get; init; }

    public double VerticalResolution { get; init; }

    /// <summary>Gets whether <paramref name="header"/> starts a JPEG XR file.</summary>
    public static bool Matches(ReadOnlySpan<byte> header) => header.Length >= 4 && header[0] == 'I' && header[1] == 'I' && header[2] == 0xBC && header[3] <= 1;

    /// <summary>Gets whether <paramref name="header"/> starts a JPX file that says it is compatible with JPEG XR ('jxrc').</summary>
    public static bool MatchesBoxed(ReadOnlySpan<byte> header)
    {
        if (header.Length < 24 || !header.StartsWith(Jp2File.Signature) || !header[16..20].SequenceEqual("ftyp"u8))
        {
            return false;
        }

        // The brand, the minor version and the compatible brands follow the box header.
        int end = (int)Math.Min(12 + (long)BinaryPrimitives.ReadUInt32BigEndian(header[12..]), header.Length);
        for (int at = 20; at + 4 <= end; at += 4)
        {
            if (at != 24 && header[at..(at + 4)].SequenceEqual("jxrc"u8))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns the EXIF orientation of a SPATIAL_XFRM value.</summary>
    public static ImageOrientation Orientation(int transform) => (ImageOrientation)Orientations[transform & 7];

    public static JpegXrContainer Parse(byte[] data, int length, EgamiInput input)
    {
        if (data.AsSpan(0, length).StartsWith(Jp2File.Signature))
        {
            return ParseBoxed(data, length);
        }

        if (length < 8 || !Matches(data.AsSpan(0, length)))
        {
            throw input.Corrupt(0, "The JPEG XR header is wrong.");
        }

        TiffSource source = TiffSource.Over(data, length);
        uint first = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
        TiffFile file = TiffFile.OverIfd(source, input, first);
        TiffIfd ifd = file.ReadIfd(first);

        if (!ifd.TryGet(TagPixelFormat, out TiffEntry formatEntry) || formatEntry.ValueAt < 0 || formatEntry.ByteCount != 16)
        {
            throw input.Corrupt(first, "The file does not say what its pixel format is.");
        }

        Guid id = new(data.AsSpan((int)formatEntry.ValueAt, 16));
        JpegXrPixelFormat format = JpegXrPixelFormat.Find(id)
            ?? throw new UnsupportedFormatException($"The JPEG XR pixel format {id} is not one T.832 lists.");

        ulong image = file.Integer(ifd, TagImageOffset, 0);
        if (image < 8 || image >= (ulong)length)
        {
            throw new CorruptDataException(input.FormatName, -1, "The image codestream lies outside the file.") { IsTruncation = image >= (ulong)length };
        }

        // A separate alpha image needs a format with alpha, an offset and a size. Byte counts are otherwise only advice: some
        // writers count a byte past the end of the file.
        ulong alpha = format.HasAlpha && file.Integer(ifd, TagAlphaByteCount, 0) != 0 ? file.Integer(ifd, TagAlphaOffset, 0) : 0;
        if (alpha >= (ulong)length)
        {
            throw new CorruptDataException(input.FormatName, -1, "The alpha codestream lies outside the file.") { IsTruncation = true };
        }

        int? transform = null;
        if (ifd.TryGet(TagTransformation, out TiffEntry entry) && entry.ValueAt >= 0)
        {
            ulong value = file.Integer(entry, 0);
            transform = value < 8 ? (int)value : null;
        }

        return new JpegXrContainer
        {
            File = file,
            Ifd = ifd,
            PixelFormat = format,
            ImageOffset = (int)image,
            AlphaOffset = (int)alpha,
            Transform = transform,
            HorizontalResolution = Resolution(file, ifd, TagWidthResolution),
            VerticalResolution = Resolution(file, ifd, TagHeightResolution),
        };
    }

    private static JpegXrContainer ParseBoxed(byte[] data, int length)
    {
        Jp2File boxes = Jp2File.Parse(data.AsMemory(0, length));
        return new JpegXrContainer
        {
            Boxes = boxes,
            ImageOffset = Offset(boxes.Codestream),
            AlphaOffset = boxes.SecondCodestream.IsEmpty ? 0 : Offset(boxes.SecondCodestream),
        };

        static int Offset(ReadOnlyMemory<byte> box) =>
            MemoryMarshal.TryGetArray(box, out ArraySegment<byte> segment) && segment.Count > 0
                ? segment.Offset
                : throw new EndOfStreamException("A codestream box is empty.");
    }

    // The resolutions are FLOAT values, in pixels per inch.
    private static double Resolution(TiffFile file, TiffIfd ifd, int tag)
    {
        if (!ifd.TryGet(tag, out TiffEntry entry) || entry.ValueAt < 0 || entry.ByteCount != 4)
        {
            return 0;
        }

        float value = BinaryPrimitives.ReadSingleLittleEndian(file.LittleEndianBytes(entry));
        return float.IsFinite(value) && value > 0 ? value : 0;
    }

    /// <summary>Gets whether a tag is one of the container's own, which names no metadata.</summary>
    public static bool IsLayout(int tag) => tag is TagPixelFormat or TagTransformation or TagColorInfo or TagImageWidth or TagImageHeight or TagWidthResolution
        or TagHeightResolution or TagImageOffset or TagImageByteCount or TagAlphaOffset or TagAlphaByteCount;
}
