namespace Egami.Video.Containers;

/// <summary>
/// How <see cref="Mp4SegmentWriter"/> writes HLS beyond a plain VOD playlist (draft-pantos-hls-rfc8216bis): live and event
/// playlists rewritten after each segment, AES-128 encryption, one file a track with byte ranges, I-frame playlists and
/// WebVTT subtitle renditions. Set it on <see cref="Mp4SegmentOptions.Hls"/>; left <see langword="null"/>, the writer writes
/// what it always has.
/// </summary>
/// <remarks>
/// Playlists are rewritten whole: into a folder through a temporary file that replaces the old one, so a server never sends
/// half a playlist; through a stream function by opening the named file again. Subtitle tracks (text codecs, see
/// <see cref="Subtitles.SubtitleDocument.IsTextCodec"/>) become WebVTT segments cut at the same times as the video, each with an
/// X-TIMESTAMP-MAP that maps cue time 0 to media time 0.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-live"/>
/// </example>
public sealed record HlsWriteOptions
{
    /// <summary>
    /// Gets the playlist type: <see cref="HlsPlaylistType.Vod"/> (the default) writes the playlists once, at the end;
    /// <see cref="HlsPlaylistType.Event"/> rewrites them after each segment, keeping every segment; <see cref="HlsPlaylistType.None"/>
    /// writes a live playlist: a sliding window of the last <see cref="WindowSegments"/> segments, rewritten after each one.
    /// </summary>
    public HlsPlaylistType PlaylistType { get; init; } = HlsPlaylistType.Vod;

    /// <summary>
    /// Gets how many segments a live playlist lists. Default 6. The window grows past it when needed to last three target
    /// durations, as the spec requires (6.2.2).
    /// </summary>
    public int WindowSegments { get; init; } = 6;

    /// <summary>
    /// Gets whether a live playlist deletes the segments that left its window, once another window's worth has passed, so clients
    /// that loaded an older playlist can still fetch them. In a folder the files are deleted; through a stream function,
    /// <see cref="Delete"/> is called, and without it only the window moves.
    /// </summary>
    public bool DeleteOldSegments { get; init; }

    /// <summary>Gets what deletes a file by name when <see cref="DeleteOldSegments"/> is set and the writer writes through a stream function.</summary>
    public Action<string>? Delete { get; init; }

    /// <summary>Gets whether a live playlist gets EXT-X-ENDLIST when the writer finishes, so players stop cleanly. Default true. VOD and event playlists always do.</summary>
    public bool EndListOnFinish { get; init; } = true;

    /// <summary>
    /// Gets the wall-clock time of the first segment's start, written as EXT-X-PROGRAM-DATE-TIME before the first segment each
    /// playlist lists; <see langword="null"/> (the default) for none.
    /// </summary>
    public DateTimeOffset? ProgramDateTime { get; init; }

    /// <summary>Gets how the audio and video segments are encrypted, or <see langword="null"/> (the default) for none.</summary>
    public HlsEncryption? Encryption { get; init; }

    /// <summary>
    /// Gets whether each track goes in one file (video1.mp4: the init segment, then every fragment) that its playlist addresses
    /// with EXT-X-BYTERANGE, instead of a file a segment. The files stay open while the writer writes; DASH cannot be written in
    /// this mode, nor can old segments be deleted.
    /// </summary>
    public bool ByteRanges { get; init; }

    /// <summary>
    /// Gets whether each video track gets an I-frame playlist (video1-iframes.m3u8, EXT-X-I-FRAMES-ONLY) listed in the
    /// multivariant playlist with EXT-X-I-FRAME-STREAM-INF. Each entry is the keyframe that starts a segment: a byte range from the
    /// segment's start through that sample's data. Not written with <see cref="Encryption"/>.
    /// </summary>
    public bool IFramePlaylists { get; init; }
}

/// <summary>AES-128 encryption of HLS segments (METHOD=AES-128: whole segments, CBC with PKCS7 padding).</summary>
/// <remarks>
/// The init segments stay clear: EXT-X-MAP comes before the first EXT-X-KEY. Subtitle segments are not encrypted.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-live"/>
/// </example>
public sealed record HlsEncryption
{
    /// <summary>
    /// Gets the 16-byte key, which the caller serves at <see cref="KeyUri"/>; <see langword="null"/> (the default) for a random key,
    /// written as a key file (key1.key, key2.key after a rotation) next to the segments.
    /// </summary>
    public ReadOnlyMemory<byte>? Key { get; init; }

    /// <summary>
    /// Gets the key's URI as the playlists give it. With <see cref="Key"/> it is required; with random keys it is put before each
    /// key file's name, such as https://keys.example.com/ (default: none, so the playlists name the files next to them).
    /// </summary>
    public string? KeyUri { get; init; }

    /// <summary>Gets after how many segments a new random key starts; 0 (the default) keeps one key. Needs random keys.</summary>
    public int KeyRotation { get; init; }

    /// <summary>Gets where each segment's initialization vector comes from. Default <see cref="HlsIvMode.Random"/>.</summary>
    public HlsIvMode Iv { get; init; } = HlsIvMode.Random;
}

/// <summary>Where the initialization vector of an encrypted HLS segment comes from.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Video.cs" region="video-hls-live"/>
/// </example>
public enum HlsIvMode
{
    /// <summary>A random IV for each segment, written in an IV attribute of the EXT-X-KEY tag before it.</summary>
    Random,

    /// <summary>No IV attribute: the segment's media sequence number, big-endian in 16 bytes, as the spec says when IV is absent (5.2).</summary>
    MediaSequence,
}
