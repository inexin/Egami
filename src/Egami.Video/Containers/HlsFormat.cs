using Egami.Video.Containers.Hls;

namespace Egami.Video.Containers;

/// <summary>
/// HTTP Live Streaming playlists (.m3u8; draft-pantos-hls-rfc8216bis-22): a multivariant or media playlist and the segments it
/// lists, read as one file. Reading only, from local files or through <see cref="Open"/>.
/// </summary>
/// <remarks>
/// <para>
/// A multivariant playlist gives one variant stream, chosen by <see cref="Variant"/> (the highest BANDWIDTH by default), plus one
/// rendition of each AUDIO and SUBTITLES group the variant names that has its own playlist: the DEFAULT=YES one, else the
/// first AUTOSELECT=YES one, else the first. Each becomes tracks of its own, with the rendition's NAME and LANGUAGE.
/// <see cref="MediaInfo.Tags"/> lists every variant ("hls_variant_0" and on: bandwidth, resolution, codecs and URI) and the one
/// read ("hls_variant").
/// </para>
/// <para>
/// Segments may be MPEG-TS, fragmented MP4 with an EXT-X-MAP initialization section, packed audio (ADTS AAC, MP3, AC-3 or E-AC-3,
/// placed by the ID3 PRIV timestamp of com.apple.streaming.transportStreamTimestamp) or WebVTT (placed by X-TIMESTAMP-MAP, or
/// counted from the start of the presentation when there is none); the format is found from each segment's bytes, not its
/// name. EXT-X-BYTERANGE and byte ranges of EXT-X-MAP are read. Segments encrypted whole with METHOD=AES-128 are decrypted, the
/// key read from its URI or given by <see cref="Keys"/>; SAMPLE-AES, SAMPLE-AES-CTR and any KEYFORMAT but "identity" throw
/// <see cref="NotSupportedException"/>.
/// </para>
/// <para>
/// Timestamps start at zero, shared by all tracks: the earliest first timestamp is subtracted and kept in the "start_time" tag,
/// in seconds. At EXT-X-DISCONTINUITY the new timestamps continue where the EXTINF durations so far end, so they keep rising.
/// A segment that cannot be read is skipped with an "hls-segment-missing" or "hls-segment-corrupt" <see cref="MediaWarning"/>,
/// or throws, as <see cref="MissingSegments"/> says; EXT-X-GAP segments are skipped with "hls-gap"; tags this reader does not
/// know are reported once each as "hls-unknown-tag".
/// </para>
/// <para>
/// A playlist with EXT-X-ENDLIST, or of type VOD or EVENT, can seek: to the segment the EXTINF durations place the time in,
/// then to the keyframe. A live playlist, without them, is read from <see cref="LiveStartSegments"/> before its end, as it is.
/// </para>
/// <para>
/// <see cref="MediaFile.OpenDemuxer(string, MediaContext?)"/>, <see cref="VideoReader"/> and the other path entry points resolve
/// relative URIs against the playlist's folder. A stream has no location: set <see cref="BaseUri"/> or <see cref="Open"/>
/// unless every URI is absolute.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls"/>
/// </example>
public sealed class HlsFormat : ContainerFormat
{
    /// <summary>Gets the HLS format with the default options.</summary>
    public static HlsFormat Instance { get; } = new();

    /// <inheritdoc/>
    public override string Name => "HLS";

    /// <inheritdoc/>
    public override IReadOnlyList<string> Extensions { get; } = [".m3u8", ".m3u"];

    /// <inheritdoc/>
    public override int SignatureLength => 1024;

    /// <summary>Gets which variant stream of a multivariant playlist is read. Default <see cref="HlsVariantSelector.HighestBandwidth"/>.</summary>
    public HlsVariantSelector Variant { get; init; } = HlsVariantSelector.HighestBandwidth;

    /// <summary>
    /// Gets the callback that fetches playlists, segments, initialization sections and keys, or <see langword="null"/> (the
    /// default) to read file URIs from disk. Use it for blob storage, a server that needs headers, or files kept in memory. When a
    /// request has a <see cref="HlsRequest.Range"/>, return a stream that starts at the range's first byte; bytes past its end are
    /// not read. The reader disposes the stream.
    /// </summary>
    public Func<HlsRequest, CancellationToken, Task<Stream>>? Open { get; init; }

    /// <summary>
    /// Gets the callback that gives the 16-byte AES-128 key for a key URI, or <see langword="null"/> (the default) to read the
    /// key from the URI like a segment. Each key URI is asked for once.
    /// </summary>
    public Func<Uri, CancellationToken, Task<byte[]>>? Keys { get; init; }

    /// <summary>
    /// Gets the playlist's own location, which relative URIs are resolved against when it is opened from a stream, or
    /// <see langword="null"/>. Path entry points use the file's path.
    /// </summary>
    public Uri? BaseUri { get; init; }

    /// <summary>
    /// Gets how many segments before the end of a live playlist (one without EXT-X-ENDLIST, of no type) reading starts. Default
    /// 3, as players do.
    /// </summary>
    public int LiveStartSegments { get; init; } = 3;

    /// <summary>
    /// Gets the client that fetches http and https URIs when <see cref="Open"/> is not set, or <see langword="null"/> (the default)
    /// for one shared client with a 15-second connect timeout and a 100-second timeout per request. Give your own for proxies,
    /// headers, cookies or other timeouts; its <see cref="HttpClient.Timeout"/> limits each attempt, the body included.
    /// </summary>
    public HttpClient? HttpClient { get; init; }

    /// <summary>
    /// Gets how many times a request that failed in a way that may pass (a 5xx, 408 or 429 answer, a timeout, a dropped
    /// connection or a body cut short) is sent again before the failure counts. Default 3.
    /// </summary>
    public int MaxRetries { get; init; } = 3;

    /// <summary>
    /// Gets the wait before the first retry; each retry after it waits twice as long, at most 10 seconds, or longer when the
    /// server's Retry-After asks (up to the same 10 seconds). Default half a second.
    /// </summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Gets how many reloads in a row of a live playlist may bring no new segment before reading ends with an "hls-live-stalled"
    /// warning, as when an encoder stops without writing EXT-X-ENDLIST. Default 15: with the half target duration waited after an
    /// unchanged reload, about 45 seconds of a playlist with 6-second segments.
    /// </summary>
    public int MaxStalledReloads { get; init; } = 15;

    /// <summary>Gets the clock reloads and retries wait by.</summary>
    internal HlsClock Clock { get; init; } = HlsClock.System;

    /// <summary>
    /// Gets what a segment that cannot be fetched or read does: <see cref="DecodeErrorMode.Skip"/> (the default) and
    /// <see cref="DecodeErrorMode.Conceal"/> skip it with a warning, <see cref="DecodeErrorMode.Throw"/> throws.
    /// </summary>
    public DecodeErrorMode MissingSegments { get; init; } = DecodeErrorMode.Skip;

    /// <summary>
    /// Returns whether the data is an HLS playlist: #EXTM3U on the first line (after a byte order mark) and an #EXT-X- tag in the
    /// bytes given, which a plain M3U music playlist lacks.
    /// </summary>
    /// <param name="header">The leading bytes.</param>
    /// <returns>Whether the format matches.</returns>
    public override bool IsMatch(ReadOnlySpan<byte> header)
    {
        if (header is [0xEF, 0xBB, 0xBF, ..])
        {
            header = header[3..];
        }

        return header.StartsWith("#EXTM3U"u8) && (header.Length == 7 || header[7] is (byte)'\r' or (byte)'\n' or (byte)' ' or (byte)'\t')
            && header.IndexOf("#EXT-X-"u8) > 0;
    }

    /// <summary>
    /// Opens a demuxer for the playlist in <paramref name="stream"/>. A <see cref="FileStream"/> resolves relative URIs against its
    /// file's folder, unless <see cref="BaseUri"/> is set.
    /// </summary>
    /// <param name="stream">The playlist.</param>
    /// <param name="context">The limits and registered codecs.</param>
    /// <param name="leaveOpen">Whether disposing the demuxer leaves the stream open; the playlist is read whole while opening.</param>
    /// <returns>The demuxer, with its tracks read.</returns>
    /// <exception cref="CorruptDataException">The playlist or a first segment breaks the format's rules.</exception>
    /// <exception cref="LimitExceededException">The playlist breaks a limit in <see cref="MediaContext.Limits"/>.</exception>
    /// <exception cref="NotSupportedException">
    /// A URI is relative and the playlist's location is unknown, a URI needs fetching over the network without <see cref="Open"/>,
    /// or the segments use SAMPLE-AES or DRM.
    /// </exception>
    public override IDemuxer OpenDemuxer(Stream stream, MediaContext context, bool leaveOpen)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(context);
        Uri? baseUri = BaseUri ?? MediaSource.UriOf(stream);
        try
        {
            return HlsDemuxer.Open(this, stream, baseUri, context, MediaSource.CancellationOf(stream));
        }
        finally
        {
            if (!leaveOpen)
            {
                stream.Dispose();
            }
        }
    }

    /// <summary>
    /// Opens a demuxer for the playlist as <see cref="OpenDemuxer"/> does, awaiting every request, read, retry wait and
    /// <see cref="Open"/> or <see cref="Keys"/> callback. The token cancels the open, and with <paramref name="keepToken"/> the
    /// demuxer's later requests and live reloads too.
    /// </summary>
    internal async Task<IDemuxer> OpenDemuxerAsync(Stream stream, MediaContext context, bool leaveOpen, CancellationToken cancellationToken, bool keepToken = false)
    {
        Uri? baseUri = BaseUri ?? MediaSource.UriOf(stream);
        try
        {
            return await HlsDemuxer.OpenAsync(this, stream, baseUri, context, async: true, MediaSource.CancellationOf(stream), cancellationToken, keepToken).ConfigureAwait(false);
        }
        finally
        {
            if (!leaveOpen)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
