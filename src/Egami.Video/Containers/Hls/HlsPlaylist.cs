using Egami.Video.Containers.Hls;

namespace Egami.Video.Containers;

/// <summary>Whether a media playlist can change: EXT-X-PLAYLIST-TYPE.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-hls-playlist"/>
/// </example>
public enum HlsPlaylistType
{
    /// <summary>No type: a live playlist, which may drop segments from its start as it grows, unless it has EXT-X-ENDLIST.</summary>
    None,

    /// <summary>VOD: the playlist never changes.</summary>
    Vod,

    /// <summary>EVENT: segments are only added at the end.</summary>
    Event,
}

/// <summary>The TYPE of an EXT-X-MEDIA rendition.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-hls-playlist"/>
/// </example>
public enum HlsRenditionType
{
    /// <summary>Alternate audio.</summary>
    Audio,

    /// <summary>Alternate video, such as another camera angle.</summary>
    Video,

    /// <summary>Subtitles, in WebVTT segments.</summary>
    Subtitles,

    /// <summary>Closed captions carried in the video (CEA-608 or CEA-708); they have no URI.</summary>
    ClosedCaptions,
}

/// <summary>
/// An HLS playlist (draft-pantos-hls-rfc8216bis), read but not changed: a multivariant playlist, with its variant streams and
/// renditions, or a media playlist, with its segments. URIs are resolved against the playlist's location and EXT-X-DEFINE
/// variables are substituted. <see cref="HlsFormat"/> reads the media through it; parse one directly to list what a stream
/// offers.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-hls-playlist"/>
/// </example>
public sealed class HlsPlaylist
{
    internal HlsPlaylist()
    {
    }

    /// <summary>Gets the location the playlist's URIs are resolved against, or <see langword="null"/> when it is unknown.</summary>
    public Uri? BaseUri { get; internal init; }

    /// <summary>Gets whether this is a multivariant playlist (with EXT-X-STREAM-INF or EXT-X-MEDIA), not a media playlist.</summary>
    public bool IsMultivariant { get; internal init; }

    /// <summary>Gets the EXT-X-VERSION, or 1 when there is none.</summary>
    public int Version { get; internal init; } = 1;

    /// <summary>Gets the variant streams (EXT-X-STREAM-INF), in playlist order.</summary>
    public IReadOnlyList<HlsVariant> Variants { get; internal init; } = [];

    /// <summary>Gets the I-frame playlists (EXT-X-I-FRAME-STREAM-INF), in playlist order.</summary>
    public IReadOnlyList<HlsVariant> IFrameVariants { get; internal init; } = [];

    /// <summary>Gets the renditions (EXT-X-MEDIA), in playlist order.</summary>
    public IReadOnlyList<HlsRendition> Renditions { get; internal init; } = [];

    /// <summary>Gets the media segments of a media playlist, in order.</summary>
    public IReadOnlyList<HlsSegment> Segments { get; internal init; } = [];

    /// <summary>Gets the EXT-X-PLAYLIST-TYPE.</summary>
    public HlsPlaylistType PlaylistType { get; internal init; }

    /// <summary>Gets the EXT-X-TARGETDURATION, or <see langword="null"/> when there is none.</summary>
    public MediaTime? TargetDuration { get; internal init; }

    /// <summary>Gets the EXT-X-MEDIA-SEQUENCE: the media sequence number of the first segment.</summary>
    public long MediaSequence { get; internal init; }

    /// <summary>Gets the EXT-X-DISCONTINUITY-SEQUENCE: the discontinuity sequence number of the first segment.</summary>
    public long DiscontinuitySequence { get; internal init; }

    /// <summary>Gets whether the playlist has EXT-X-ENDLIST: no segment will be added.</summary>
    public bool HasEndList { get; internal init; }

    /// <summary>Gets whether each segment is one I-frame (EXT-X-I-FRAMES-ONLY).</summary>
    public bool IsIFramesOnly { get; internal init; }

    /// <summary>Gets whether every segment starts with a keyframe and can be decoded alone (EXT-X-INDEPENDENT-SEGMENTS).</summary>
    public bool IndependentSegments { get; internal init; }

    /// <summary>
    /// Gets the TIME-OFFSET of EXT-X-START: where playback should start, from the start of the playlist when positive or from
    /// its end when negative; <see langword="null"/> when there is none.
    /// </summary>
    public MediaTime? StartOffset { get; internal init; }

    /// <summary>Gets the variables EXT-X-DEFINE set, by name.</summary>
    public IReadOnlyDictionary<string, string> Definitions { get; internal init; } = new Dictionary<string, string>();

    /// <summary>Gets the lines of tags this reader does not know, as they are in the playlist.</summary>
    public IReadOnlyList<string> UnknownTags { get; internal init; } = [];

    /// <summary>Gets the sum of the segments' durations.</summary>
    public MediaTime Duration => new(Segments.Sum(s => s.Duration.Ticks), Rational.Nanosecond);

    /// <summary>Reads a playlist.</summary>
    /// <param name="text">The playlist, which must start with #EXTM3U.</param>
    /// <param name="baseUri">
    /// Where the playlist was read from, such as <c>new Uri(Path.GetFullPath(path))</c> or its URL, to resolve relative URIs
    /// against; or <see langword="null"/> to keep them relative.
    /// </param>
    /// <returns>The playlist.</returns>
    /// <exception cref="CorruptDataException">The text is not an HLS playlist, or a tag breaks its rules.</exception>
    public static HlsPlaylist Parse(string text, Uri? baseUri = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        return HlsPlaylistParser.Parse(text, baseUri, MediaLimits.Default, null);
    }
}

/// <summary>A variant stream: EXT-X-STREAM-INF and the URI after it, or EXT-X-I-FRAME-STREAM-INF.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-hls-playlist"/>
/// </example>
public sealed record HlsVariant
{
    /// <summary>Gets the media playlist's URI.</summary>
    public required Uri Uri { get; init; }

    /// <summary>Gets the BANDWIDTH: the peak bit rate, in bits per second.</summary>
    public long Bandwidth { get; init; }

    /// <summary>Gets the AVERAGE-BANDWIDTH, in bits per second, or <see langword="null"/>.</summary>
    public long? AverageBandwidth { get; init; }

    /// <summary>Gets the CODECS: RFC 6381 codec strings separated by commas, such as "avc1.64001f,mp4a.40.2", or <see langword="null"/>.</summary>
    public string? Codecs { get; init; }

    /// <summary>Gets the width of the RESOLUTION, or <see langword="null"/>.</summary>
    public int? Width { get; init; }

    /// <summary>Gets the height of the RESOLUTION, or <see langword="null"/>.</summary>
    public int? Height { get; init; }

    /// <summary>Gets the FRAME-RATE, or <see langword="null"/>.</summary>
    public double? FrameRate { get; init; }

    /// <summary>Gets the GROUP-ID of the AUDIO renditions to play with it, or <see langword="null"/>.</summary>
    public string? Audio { get; init; }

    /// <summary>Gets the GROUP-ID of the VIDEO renditions, or <see langword="null"/>.</summary>
    public string? Video { get; init; }

    /// <summary>Gets the GROUP-ID of the SUBTITLES renditions, or <see langword="null"/>.</summary>
    public string? Subtitles { get; init; }

    /// <summary>Gets the GROUP-ID of the CLOSED-CAPTIONS renditions, or "NONE", or <see langword="null"/>.</summary>
    public string? ClosedCaptions { get; init; }

    /// <summary>Gets the NAME attribute, or <see langword="null"/>.</summary>
    public string? Name { get; init; }

    /// <summary>Gets every attribute as written, by name, quotes removed.</summary>
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = new Dictionary<string, string>();
}

/// <summary>A rendition: EXT-X-MEDIA.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-hls-playlist"/>
/// </example>
public sealed record HlsRendition
{
    /// <summary>Gets the TYPE.</summary>
    public HlsRenditionType Type { get; init; }

    /// <summary>Gets the GROUP-ID.</summary>
    public required string GroupId { get; init; }

    /// <summary>Gets the NAME.</summary>
    public required string Name { get; init; }

    /// <summary>Gets the LANGUAGE (an RFC 5646 tag), or <see langword="null"/>.</summary>
    public string? Language { get; init; }

    /// <summary>Gets the ASSOC-LANGUAGE, or <see langword="null"/>.</summary>
    public string? AssociatedLanguage { get; init; }

    /// <summary>Gets the media playlist's URI, or <see langword="null"/> when the rendition is in the variant stream itself.</summary>
    public Uri? Uri { get; init; }

    /// <summary>Gets whether DEFAULT=YES.</summary>
    public bool IsDefault { get; init; }

    /// <summary>Gets whether AUTOSELECT=YES (or DEFAULT=YES, which implies it).</summary>
    public bool AutoSelect { get; init; }

    /// <summary>Gets whether FORCED=YES.</summary>
    public bool IsForced { get; init; }

    /// <summary>Gets the INSTREAM-ID of closed captions, such as "CC1", or <see langword="null"/>.</summary>
    public string? InstreamId { get; init; }

    /// <summary>Gets the CHARACTERISTICS, or <see langword="null"/>.</summary>
    public string? Characteristics { get; init; }

    /// <summary>Gets the CHANNELS, such as "2" or "16/JOC", or <see langword="null"/>.</summary>
    public string? Channels { get; init; }
}

/// <summary>A media segment: EXTINF and the tags before it, and its URI.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-hls-playlist"/>
/// </example>
public sealed record HlsSegment
{
    /// <summary>Gets the segment's URI.</summary>
    public required Uri Uri { get; init; }

    /// <summary>Gets the EXTINF duration.</summary>
    public MediaTime Duration { get; init; }

    /// <summary>Gets the EXTINF title, or <see langword="null"/>.</summary>
    public string? Title { get; init; }

    /// <summary>Gets the EXT-X-BYTERANGE, with an omitted offset filled in, or <see langword="null"/> for the whole resource.</summary>
    public HlsByteRange? Range { get; init; }

    /// <summary>Gets the EXT-X-KEY tags in effect, one per KEYFORMAT; empty when the segment is not encrypted.</summary>
    public IReadOnlyList<HlsKey> Keys { get; init; } = [];

    /// <summary>Gets the EXT-X-MAP in effect, or <see langword="null"/>.</summary>
    public HlsMap? Map { get; init; }

    /// <summary>Gets whether EXT-X-DISCONTINUITY comes before the segment.</summary>
    public bool IsDiscontinuity { get; init; }

    /// <summary>Gets the segment's media sequence number.</summary>
    public long MediaSequence { get; init; }

    /// <summary>Gets the segment's discontinuity sequence number.</summary>
    public long DiscontinuitySequence { get; init; }

    /// <summary>Gets the EXT-X-PROGRAM-DATE-TIME of its first sample, or <see langword="null"/>.</summary>
    public DateTimeOffset? ProgramDateTime { get; init; }

    /// <summary>Gets whether EXT-X-GAP marks it as missing.</summary>
    public bool IsGap { get; init; }

    /// <summary>Gets the EXT-X-BITRATE in effect, in kilobits per second, or <see langword="null"/>.</summary>
    public long? Bitrate { get; init; }
}

/// <summary>An encryption key: EXT-X-KEY.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-hls-playlist"/>
/// </example>
public sealed record HlsKey
{
    /// <summary>Gets the METHOD: "AES-128", "SAMPLE-AES" or "SAMPLE-AES-CTR".</summary>
    public required string Method { get; init; }

    /// <summary>Gets the key's URI, or <see langword="null"/>.</summary>
    public Uri? Uri { get; init; }

    /// <summary>Gets the 16-byte IV, or <see langword="null"/> when the media sequence number is the IV.</summary>
    public ReadOnlyMemory<byte>? IV { get; init; }

    /// <summary>Gets the KEYFORMAT, "identity" when there is none.</summary>
    public string KeyFormat { get; init; } = "identity";

    /// <summary>Gets the KEYFORMATVERSIONS, or <see langword="null"/>.</summary>
    public string? KeyFormatVersions { get; init; }
}

/// <summary>A media initialization section: EXT-X-MAP, such as the init segment of fragmented MP4.</summary>
/// <example>
/// <code language="csharp" source="../../../../tests/Egami.DocSamples/Video.cs" region="video-hls-playlist"/>
/// </example>
public sealed record HlsMap
{
    /// <summary>Gets its URI.</summary>
    public required Uri Uri { get; init; }

    /// <summary>Gets its BYTERANGE, or <see langword="null"/> for the whole resource.</summary>
    public HlsByteRange? Range { get; init; }

    /// <summary>Gets the EXT-X-KEY tags in effect where EXT-X-MAP is; empty when it is not encrypted.</summary>
    public IReadOnlyList<HlsKey> Keys { get; init; } = [];
}
