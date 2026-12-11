namespace Egami.Compression;

/// <summary>The container a <see cref="DeflateCompressor"/> wraps its DEFLATE stream in.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/CompressionSamples.cs" region="deflate-compress"/>
/// </example>
public enum DeflateFormat
{
    /// <summary>A bare DEFLATE stream (RFC 1951), as in ZIP entries.</summary>
    Raw,

    /// <summary>A zlib stream (RFC 1950): a 2-byte header, DEFLATE data and an Adler-32 checksum, as in PNG and TIFF.</summary>
    ZLib,

    /// <summary>A gzip member (RFC 1952): a 10-byte header, DEFLATE data, a CRC-32 and the input length.</summary>
    Gzip,
}
