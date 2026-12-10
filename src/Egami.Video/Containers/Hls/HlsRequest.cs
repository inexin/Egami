namespace Egami.Video.Containers;

/// <summary>What an HLS reader asks for: a playlist, a media segment, a media initialization section or a key.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-hls-open"/>
/// </example>
public enum HlsResourceKind
{
    /// <summary>A multivariant or media playlist.</summary>
    Playlist,

    /// <summary>A media segment.</summary>
    Segment,

    /// <summary>A media initialization section, named by EXT-X-MAP.</summary>
    InitializationSection,

    /// <summary>An AES-128 key, named by EXT-X-KEY.</summary>
    Key,
}

/// <summary>A byte range of a resource: EXT-X-BYTERANGE, or the BYTERANGE attribute of EXT-X-MAP.</summary>
/// <param name="Offset">The first byte, counted from the start of the resource.</param>
/// <param name="Length">How many bytes.</param>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-hls-open"/>
/// </example>
public readonly record struct HlsByteRange(long Offset, long Length)
{
    /// <summary>Gets the offset just past the range.</summary>
    public long End => Offset + Length;
}

/// <summary>One resource an HLS reader needs, given to <see cref="HlsFormat.Open"/>.</summary>
/// <param name="Uri">
/// The resource, resolved against the playlist that names it. It is relative only when the playlist's own location is unknown:
/// a stream opened without <see cref="HlsFormat.BaseUri"/>.
/// </param>
/// <param name="Kind">What the resource is.</param>
/// <param name="Range">The bytes wanted, or <see langword="null"/> for the whole resource.</param>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-hls-open"/>
/// </example>
public sealed record HlsRequest(Uri Uri, HlsResourceKind Kind, HlsByteRange? Range);
