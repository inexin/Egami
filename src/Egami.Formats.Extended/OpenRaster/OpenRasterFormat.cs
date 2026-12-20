namespace Egami.Formats.Extended.OpenRaster;

/// <summary>
/// OpenRaster (.ora), the layered format MyPaint, Krita and GIMP write, read only. Load returns the picture the app stored
/// (<c>mergedimage.png</c>), or the flattened layers when there is none; <see cref="Layers.LayeredImage"/> reads the layers.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="openraster-load"/>
/// </example>
public static class OpenRasterFormat
{
    /// <summary>Gets the format's registration: name, MIME type, extension, signature and reader. It has no writer.</summary>
    public static FormatInfo Info { get; } = new()
    {
        Name = "OpenRaster",
        MimeTypes = ["image/openraster"],
        Extensions = ["ora"],
        SignatureLength = 128,
        Matches = Matches,
        Reader = new OraReader(),
    };

    /// <summary>
    /// A ZIP whose first entry is <c>mimetype</c> holding <c>image/openraster</c>, stored: the local header's name length at 26,
    /// its extra field length at 28, the name at 30 and the content after them.
    /// </summary>
    internal static bool Matches(ReadOnlySpan<byte> header)
    {
        if (header.Length < 54 || !header.StartsWith("PK\u0003\u0004"u8) || header[26] != 8 || header[27] != 0 || !header[30..38].SequenceEqual("mimetype"u8))
        {
            return false;
        }

        int start = 38 + header[28] + (header[29] << 8);
        return start <= header.Length - 16 && header.Slice(start, 16).SequenceEqual("image/openraster"u8);
    }
}
