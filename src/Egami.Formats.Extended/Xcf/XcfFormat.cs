using System.IO.Compression;

using Egami.Compression.Lzma;

namespace Egami.Formats.Extended.Xcf;

/// <summary>GIMP's XCF files (.xcf), also compressed with gzip or xz (.xcf.gz, .xcf.xz).</summary>
/// <remarks>
/// An XCF file stores layers and no picture of the whole, so a load flattens them. See
/// <see cref="Layers.LayeredImage.ReadLayers(string, ReaderOptions?, EgamiContext?)"/> for the layers themselves.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="xcf"/>
/// </example>
public static class XcfFormat
{
    /// <summary>How many leading bytes detection looks at: a compressed file gives its first bytes only after some of its own.</summary>
    private const int HeaderLength = 512;

    /// <summary>Gets the XCF format: detected by <c>gimp xcf </c>, at the start of the file or of its gzip or xz data.</summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/FormatsExtended.cs" region="xcf"/>
    /// </example>
    public static FormatInfo Info { get; } = new()
    {
        Name = "XCF",
        MimeTypes = ["image/x-xcf"],
        Extensions = ["xcf", "xcf.gz", "xcf.xz"],
        SignatureLength = HeaderLength,
        Matches = Matches,
        Reader = new XcfReader(),
    };

    /// <summary>Gets the bytes an XCF file starts with.</summary>
    internal static ReadOnlySpan<byte> Magic => "gimp xcf "u8;

    /// <summary>Returns whether the data starts like an XCF file, or is compressed data that does once decompressed.</summary>
    internal static bool Matches(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith(Magic))
        {
            return true;
        }

        Span<byte> start = stackalloc byte[9];
        start.Clear();
        if (header.Length > 18 && header[0] == 0x1F && header[1] == 0x8B && header[2] == 8)
        {
            Gunzip(header[..Math.Min(header.Length, HeaderLength)], start);
        }
        else if (header.Length > 12 && header[0] == 0xFD && header[1] == (byte)'7')
        {
            XzDecoder.Peek(header, start);
        }

        return start.SequenceEqual(Magic);
    }

    /// <summary>Inflates as much of a gzip stream's start as <paramref name="output"/> holds.</summary>
    private static void Gunzip(ReadOnlySpan<byte> gzip, Span<byte> output)
    {
        using MemoryStream source = new(gzip.ToArray(), writable: false);
        using GZipStream inflate = new(source, CompressionMode.Decompress);
        try
        {
            int total = 0;
            int read;
            while (total < output.Length && (read = inflate.Read(output[total..])) > 0)
            {
                total += read;
            }
        }
        catch (InvalidDataException)
        {
            // The bytes end inside the stream: what inflated so far is enough.
        }
    }
}
