# HTTP Live Streaming

`HlsFormat` reads HTTP Live Streaming (HLS) presentations: an .m3u8 playlist and the media segments it lists, as written by
streaming servers, encoders and packagers (the spec is RFC 8216 and its successor draft, draft-pantos-hls-rfc8216bis). It is in
`MediaContext.Default`, so `MediaFile.Probe`, `MediaFile.Remux`, `VideoReader` and `AudioReader` open a playlist on disk by its
content or extension and read the segments as one presentation. This release reads playlists and segments from files, or
through a resolver you give; fetching over HTTP(S) and following live playlists as they grow come later, and writing HLS too.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-hls)]

## Playlists and variants

A media playlist lists segments; a multivariant (master) playlist lists variants, the same presentation at several bitrates,
and renditions: alternative audio, video and subtitle playlists that variants name by group.

- One variant is read. `HlsFormat.Variant` picks it: `HlsVariantSelector.HighestBandwidth` (the default; ties go to the larger
  picture), `Index`, `MaxHeight`, `MaxBandwidth` or `Custom` with your own function.
- The variant's AUDIO and SUBTITLES groups each add one rendition with its own playlist, as tracks after the variant's own: the
  DEFAULT one, else the first with AUTOSELECT, else the first. Their names and languages go to `TrackInfo.Name` and
  `TrackInfo.Language`. A rendition none of whose segments can be read is left out with an `hls-rendition-skipped` warning.
- `MediaInfo.Tags` lists every variant as `hls_variant_0`, `hls_variant_1` and so on (bandwidth, resolution, codecs and URI),
  the one read as `hls_variant`, and `hls_playlist_type` as VOD, EVENT or LIVE.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-hls-variant)]

`HlsPlaylist.Parse` gives the playlist itself, without opening any media: its `HlsPlaylistType`, the variants (`HlsVariant`),
renditions (`HlsRendition`, by `HlsRenditionType`), segments (`HlsSegment`) with their durations, byte ranges
(`HlsByteRange`), keys (`HlsKey`) and initialization sections (`HlsMap`), and the tags it does not know.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-hls-playlist)]

Variables (EXT-X-DEFINE with NAME, QUERYPARAM and IMPORT) are substituted. Low-latency tags (parts, preload hints, rendition
reports, server control) and session data are skipped; other unknown tags give one `hls-unknown-tag` warning each.

## Segments

A segment's kind is found from its content, not its name or the CODECS attribute:

| Segment | Read as |
| --- | --- |
| MPEG transport stream | As by `MpegTsFormat`: H.264, HEVC, AAC, MPEG audio and AC-3 |
| Fragmented MP4 (CMAF) | With the initialization section that EXT-X-MAP names, as by `Mp4Format` |
| Packed audio (AAC in ADTS, MP3, AC-3) | Timed by the ID3 PRIV `com.apple.streaming.transportStreamTimestamp` frame, else by the playlist |
| WebVTT | Cues timed by X-TIMESTAMP-MAP; cues repeated across segments are given once |

EXT-X-BYTERANGE segments and byte-range initialization sections, as in single-file presentations, are read with their ranges.
A segment whose tracks differ from the first segment's gives an `hls-track-changed` warning.

## Timeline

Times start at zero, as with `MpegTsFormat`: the earliest time of the first segments is subtracted, and goes in the `start_time`
tag. Segments are placed where the durations of the segments before them (EXTINF) say. At a discontinuity
(EXT-X-DISCONTINUITY), where the media's own times start again, the segments after it follow on from those before it, every
track by the same amount, so audio and video stay together. MPEG-2 times that wrap past 2^33 ticks go on upwards. Packets of the
variant and its renditions come out in time order.

A WebVTT segment without X-TIMESTAMP-MAP is timed from the presentation's start, as packagers that leave the map out write
them.

## Encryption

AES-128 segments (EXT-X-KEY with METHOD=AES-128) are decrypted with AES-CBC and PKCS7 padding. The IV is the playlist's, or the
segment's media sequence number when the playlist gives none. Keys are read from their URI like segments, or through
`HlsFormat.Keys`, a function that returns the 16-byte key for a key URI, for keys behind a licence server. SAMPLE-AES and
SAMPLE-AES-CTR, and key formats other than "identity" (DRM systems), throw `NotSupportedException` when the playlist is opened.

## Where the files come from

`MediaFile` and the readers that open a path resolve the playlist's relative URIs against its folder. A playlist read from a
stream has no folder: give `HlsFormat.BaseUri`, or `HlsFormat.Open`, a function that opens each playlist, segment, key and
initialization section (with its byte range) from wherever they are. Without either, relative URIs throw
`NotSupportedException`. This release opens file URIs itself; http and https URIs need `Open`. A playlist that came from a
network address may never name a local file: file URIs are refused when the first playlist's URI is not a file.

`Open` gets an `HlsRequest`: the absolute URI, its `HlsResourceKind` (playlist, segment, initialization section or key) and the
`HlsByteRange` wanted, if any. It returns a stream that starts at the range's first byte; the reader reads no further than the
range's end, and disposes the stream.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-hls-open)]

## Missing segments and gaps

A segment that cannot be read (missing, cut short or damaged) is skipped with an `hls-segment-missing` or
`hls-segment-corrupt` warning, and reading goes on with the next; with `HlsFormat.MissingSegments` set to
`DecodeErrorMode.Throw` it throws instead. Segments marked EXT-X-GAP are skipped with an `hls-gap` warning.

## Live playlists

A playlist without EXT-X-ENDLIST that is not VOD is live. It is read as it stands when opened, starting
`HlsFormat.LiveStartSegments` segments (3) from its end, as players do; reloading it as it grows comes in a later release.

## Seeking and duration

VOD and EVENT playlists and playlists with EXT-X-ENDLIST can seek: `Seek` finds the segment that holds the time and reads to the
last keyframe at or before it, and the renditions follow from there. `MediaInfo.Duration` is the sum of the segments'
durations when the playlist is complete.

## Limits

Playlists are checked against `MediaLimits.MaxHeaderBytes` (with their variables substituted) and their segments against
`MediaLimits.MaxIndexEntries`; each segment and initialization section against `MediaLimits.MaxPacketBytes`. Each segment is
read whole into memory, one at a time for the variant and each rendition.

## Sources

Written from RFC 8216 and draft-pantos-hls-rfc8216bis-22 (playlists, tags, encryption and the packed audio and WebVTT rules),
with the segment formats read by Egami.Video's own MPEG-TS, MP4, ADTS, MP3, AC-3 and WebVTT readers. The test presentations were
made with FFmpeg and checked against ffprobe's packets, with FFmpeg as a black box only.
