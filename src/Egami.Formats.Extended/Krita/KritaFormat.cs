namespace Egami.Formats.Extended.Krita;

/// <summary>
/// Krita's .kra and .krz files, read only. Load returns the picture Krita stored (<c>mergedimage.png</c>), or the flattened
/// layers when there is none, as in a .krz; <see cref="Layers.LayeredImage"/> reads the layers.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="krita"/>
/// </example>
public static class KritaFormat
{
    /// <summary>Gets the format's registration: name, MIME type, extensions, signature and reader. It has no writer.</summary>
    public static FormatInfo Info { get; } = new()
    {
        Name = "Krita",
        MimeTypes = ["application/x-krita"],
        Extensions = ["kra", "krz"],
        SignatureLength = 128,
        Matches = Matches,
        Reader = new KritaReader(),
    };

    /// <summary>A ZIP whose first entry is <c>mimetype</c> holding <c>application/x-krita</c>, stored.</summary>
    internal static bool Matches(ReadOnlySpan<byte> header)
    {
        if (header.Length < 57 || !header.StartsWith("PK\u0003\u0004"u8) || header[26] != 8 || header[27] != 0 || !header[30..38].SequenceEqual("mimetype"u8))
        {
            return false;
        }

        int start = 38 + header[28] + (header[29] << 8);
        return start <= header.Length - 19 && header.Slice(start, 19).SequenceEqual("application/x-krita"u8);
    }
}
