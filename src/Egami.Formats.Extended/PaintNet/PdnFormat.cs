namespace Egami.Formats.Extended.PaintNet;

/// <summary>Paint.NET's own files (.pdn), as version 3 and later write them.</summary>
/// <remarks>
/// A .pdn file stores layers and only a small thumbnail of the whole, so a load flattens them. See
/// <see cref="Layers.LayeredImage.ReadLayers(string, ReaderOptions?, EgamiContext?)"/> for the layers themselves.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="pdn"/>
/// </example>
public static class PdnFormat
{
    /// <summary>Gets the Paint.NET format, detected by <c>PDN3</c>.</summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="pdn"/>
    /// </example>
    public static FormatInfo Info { get; } = new()
    {
        Name = "Paint.NET",
        MimeTypes = ["image/x-paintnet"],
        Extensions = ["pdn"],
        SignatureLength = 4,
        Matches = Matches,
        Reader = new PdnReader(),
    };

    /// <summary>Returns whether the data starts like a .pdn file.</summary>
    internal static bool Matches(ReadOnlySpan<byte> header) => header.StartsWith("PDN3"u8);
}
