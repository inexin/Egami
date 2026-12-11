# HTTP Live Streaming

`HlsFormat` reads HTTP Live Streaming (HLS) presentations: an .m3u8 playlist and the media segments it lists, as written by
streaming servers, encoders and packagers (the spec is RFC 8216 and its successor draft, draft-pantos-hls-rfc8216bis). It is in
`MediaContext.Default`, so `MediaFile.Probe`, `MediaFile.Remux`, `VideoReader` and `AudioReader` open a playlist on disk by its
content or extension and read the segments as one presentation. The `Uri` overloads (`MediaFile.OpenDemuxer`, `MediaFile.Probe`,
their async forms, `VideoReader.Open`, `VideoReader.OpenAsync` and `AudioReader.Open`) read one over http and https, and a live
playlist is reloaded as it grows. `Mp4SegmentWriter` writes HLS: VOD, event and live playlists of fMP4 (CMAF) segments, encrypted
or not, with I-frame playlists and WebVTT subtitles (see [Writing HLS](#writing-hls)); `HlsPackager` writes several renditions
under one multivariant playlist, and `HlsLadder` encodes a bitrate ladder for it in one pass (see
[Bitrate ladders](#bitrate-ladders)).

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
`NotSupportedException`. Without `Open`, file URIs are read from disk and http and https URIs over the network. A playlist that
came from a network address may never name a local file: file URIs are refused when the first playlist's URI is not a file.

`Open` gets an `HlsRequest`: the absolute URI, its `HlsResourceKind` (playlist, segment, initialization section or key) and the
`HlsByteRange` wanted, if any. It returns a stream that starts at the range's first byte; the reader reads no further than the
range's end, and disposes the stream.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-hls-open)]

## HTTP and HTTPS

Give a playlist's URL to a `Uri` overload, or open it with `MediaFile.OpenRead`, which returns the response body as a stream that
remembers its URL: relative URIs resolve against it after any redirect. Playlists, segments, initialization sections and keys
are fetched with GET requests through `HlsFormat.HttpClient`, or a client the process shares (a 15-second connect timeout, a
100-second timeout per request, decompression and up to 10 redirects). Give your own client for a proxy, headers, cookies or
other timeouts; its `Timeout` limits each attempt, the body included. Byte ranges (EXT-X-BYTERANGE and the BYTERANGE of
EXT-X-MAP) are asked for with a Range header; a server that answers with the whole resource is read up to the range.

A request that fails in a way that may pass (a 5xx, 408 or 429 answer, a timeout, a dropped connection or a body cut short) is
sent again up to `HlsFormat.MaxRetries` times (3), after `HlsFormat.RetryDelay` (half a second), twice as long each time and at
most 10 seconds, or as long as the server's Retry-After asks within the same 10 seconds. Other answers, such as 403 and 404,
count at once: a segment that does not arrive is skipped as a missing one, and a playlist that does not throws
`HttpRequestException`. The token given to an async overload or to `MediaFile.OpenRead` cancels every request and wait made for
what is opened, and disposing the demuxer or reader stops them too.

The asynchronous calls await all of it: `MediaFile.OpenDemuxerAsync`, `MediaFile.ProbeAsync`, `MediaFile.OpenReadAsync` and
`VideoReader.OpenAsync` with a `Uri`, then `ReadPacketAsync`, `SeekAsync` and `ReadFrameAsync` on what they opened, await each
request, body read, retry delay, key fetch, live reload and the wait before it, and the tasks that `HlsFormat.Open` and
`HlsFormat.Keys` return, so no thread waits on the network or on your functions. `MediaFile.OpenDemuxerAsync` with a stream
does the same for a playlist read from a stream. The token of each call cancels the request or wait in progress at once; the
next read goes on from where the cancelled one was, fetching again the segment it was reading. The synchronous calls block
their thread on the same requests, as before, and read the same packets.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-hls-http)]

The `Uri` overloads read other media files over HTTP too, such as an .mp4 or .mkv URL, as a stream read forward: it cannot seek,
and an MP4 whose index (moov) comes after its media is read through to it.

## Missing segments and gaps

A segment that cannot be read (missing, cut short or damaged) is skipped with an `hls-segment-missing` or
`hls-segment-corrupt` warning, and reading goes on with the next; with `HlsFormat.MissingSegments` set to
`DecodeErrorMode.Throw` it throws instead. Segments marked EXT-X-GAP are skipped with an `hls-gap` warning.

## Live playlists

A playlist without EXT-X-ENDLIST that is not VOD is live. Reading starts at the segment its EXT-X-START names (a TIME-OFFSET
from its start, or from its end when negative), else `HlsFormat.LiveStartSegments` segments (3) from its end, as players do.
When the reader reaches the last segment it knows it reloads the playlist (draft-pantos-hls-rfc8216bis 6.3.4): a target duration
after the last load began, or half of it when that load brought nothing new. The segments after the last one read, by media
sequence number, are added; discontinuity sequence numbers carry the timeline across reloads as across segments. A segment that
left the window before it was read gives an `hls-live-behind` warning. Reading ends at EXT-X-ENDLIST, at a cancel, or after
`HlsFormat.MaxStalledReloads` reloads in a row (15) that brought nothing, with an `hls-live-stalled` warning; a reload that fails
gives `hls-reload-failed` and counts as one that brought nothing. A live playlist cannot seek and has no duration.

An EVENT playlist without EXT-X-ENDLIST grows too: it is read from its first segment, reloaded the same way, and can seek within
the segments it has listed so far. A live playlist on disk is reloaded from the file, as an encoder writing it would grow it; one
read from a stream with no location is read as it stands.

## Seeking and duration

VOD and EVENT playlists and playlists with EXT-X-ENDLIST can seek: `Seek` finds the segment that holds the time and reads to the
last keyframe at or before it, and the renditions follow from there. `MediaInfo.Duration` is the sum of the segments'
durations when the playlist is complete.

## Writing HLS

`Mp4SegmentWriter` cuts the audio and video tracks into CMAF segments at the first video keyframe after
`Mp4SegmentOptions.SegmentDuration` and writes `master.m3u8` and a media playlist a track (see [Streaming MP4](streaming-mp4.md)).
Without more options the playlists are VOD, written at the end. `Mp4SegmentOptions.Hls` takes an `HlsWriteOptions` for the rest:

- **Event and live.** `PlaylistType = HlsPlaylistType.Event` rewrites each media playlist after every segment and keeps them
  all; `HlsPlaylistType.None` writes a live playlist, a window of the last `WindowSegments` (6) segments, longer when it needs to
  last three target durations, with EXT-X-MEDIA-SEQUENCE moving on. The multivariant playlist is written after the first segment
  and again at the end with the measured bandwidths. When the writer finishes, EVENT playlists and (unless
  `EndListOnFinish` is false) live ones get EXT-X-ENDLIST. A segment that lasts longer than the target duration raises it, with
  an `hls-target-duration` warning: keep keyframes at most `SegmentDuration` apart for a steady live playlist.
- **Rewrites.** In a folder a playlist is written to a temporary file that replaces the old one, so a web server never sends half
  of it. Through a `Func<string, Stream>` the named file is opened again and written whole.
- **Deleting old segments.** `DeleteOldSegments` (live only) deletes a segment once it left the window a window ago, so a
  client that loaded an older playlist can still fetch it. A folder's files are deleted; through a stream function `Delete` is
  called with the name, and without it only the window moves.
- **Program date and time.** `ProgramDateTime` writes EXT-X-PROGRAM-DATE-TIME (UTC, milliseconds) before the first segment each
  playlist lists, counted from that start time.
- **Encryption.** `Encryption = new HlsEncryption()` encrypts every audio and video segment whole with AES-128 (CBC, PKCS7
  padding) under a random key written as `key1.key`; `KeyRotation` starts a new key every so many segments (`key2.key` and so
  on), and `KeyUri` goes before the key files' names in the playlists. A caller's own 16-byte `Key` needs the `KeyUri` players
  fetch it from, and no file is written. `Iv` is `HlsIvMode.Random` (a random IV a segment, in an IV attribute) or
  `HlsIvMode.MediaSequence` (no IV attribute: the media sequence number, as the spec says). The init segments stay clear: their
  EXT-X-MAP comes before the first EXT-X-KEY.
- **Byte ranges.** `ByteRanges` writes each track as one fragmented MP4 file (`video1.mp4`: the init segment, then the
  fragments) that the playlist addresses with EXT-X-BYTERANGE and a byte-range EXT-X-MAP. Encrypted, each range is encrypted on
  its own, as the spec decrypts each segment. The files stay open while the writer writes.
- **I-frame playlists.** `IFramePlaylists` adds `video1-iframes.m3u8` (EXT-X-I-FRAMES-ONLY) for each video track and an
  EXT-X-I-FRAME-STREAM-INF for it. Each entry is the keyframe that starts a segment: a byte range from the segment's start
  through that sample's data, which may leave out the rest of the media data as the spec allows.
- **Subtitles.** Text subtitle tracks (SubRip, WebVTT, ASS, mov_text and MP4 WebVTT) given to the writer with `Hls` set become
  WebVTT segments cut at the same times as the video, a cue that crosses a boundary written in both. Each starts with
  `X-TIMESTAMP-MAP=MPEGTS:0,LOCAL:00:00:00.000`, so cue times are times on the media's time line, and the multivariant playlist
  lists them as an EXT-X-MEDIA TYPE=SUBTITLES group that every variant names.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-hls-live)]

Some combinations are refused with a `NotSupportedException` that says why: DASH with byte ranges, encryption or deleted segments
(DASH cannot describe them; subtitles are left out of DASH with a `segment-subtitles-dash` warning), deleting segments from
byte-range files, and I-frame playlists of encrypted segments. Segments are fMP4 only; MPEG-TS segments, low-latency HLS and
SAMPLE-AES are not written.

## Bitrate ladders

`HlsPackager` writes several renditions of one presentation: each video track a variant, each audio track an alternative audio
rendition and each text subtitle track a WebVTT rendition. Every rendition gets a folder of its own, cut and written as
`Mp4SegmentWriter` cuts and writes a track, with the multivariant playlist (`HlsPackagerOptions.MasterName`, master.m3u8 by
default) at the top:

| Rendition | Folder | Files |
| --- | --- | --- |
| Video variant | Its height: `720p`, and `720p-2` for a second of that height | `video1.m3u8`, `video1-init.mp4`, `video1-00001.m4s` |
| Audio | `audio-` and its language (`audio-en`), or `audio` | `audio1.m3u8`, `audio1-init.mp4`, `audio1-00001.m4s` |
| Subtitles | `subtitles` | `subtitles3.m3u8`, `subtitles3-00001.vtt` |

Through a `Func<string, Stream>` the names come with their folders (`720p/video1-00001.m4s`). The multivariant playlist gives each
variant its BANDWIDTH (the highest segment bitrate plus that of its audio) and AVERAGE-BANDWIDTH, CODECS, RESOLUTION and
FRAME-RATE. Audio renditions with the same codec form one group, GROUP-ID "audio"; with several codecs there is a group each
(`audio-mp4a.40.2`, `audio-opus`) and each variant is listed once with each group, its CODECS naming that group's codec. The first
rendition of a group is the DEFAULT. Every `HlsWriteOptions` setting applies to every rendition: live and event playlists, byte
ranges, I-frame playlists (one for each variant) and program date and time. With random keys each rendition makes its own, in its
folder, and a `KeyUri` prefix is followed by the folder (`https://keys.example/720p/key1.key`); a relative `KeyUri` for a caller's
own key is relative to each rendition's playlist, so a key next to master.m3u8 is `../key.key`. An event or live presentation
gets its multivariant playlist once every rendition has a segment, and again at the end.

Players switch variants at segment boundaries, so every variant needs keyframes at the same times. When the variants' segments
start at different times the packager says so with an `hls-variants-misaligned` warning as it finishes.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-hls-packager)]

`HlsLadder` makes the variants: it decodes a file once, scales each frame to each `HlsRung` (a height and a bitrate; the width
keeps the source's shape, both sides even) and encodes them all in one pass, the rungs side by side on threads. Every rung gets a
keyframe at the first frame a `SegmentDuration` after the last, and at no other frame (scene cuts do not add keyframes), so their
segments line up; the packager then cuts half a frame early, so each forced keyframe starts a segment. A rung taller than the
source is left out with an `hls-rung-skipped` warning: rungs are never enlarged.

- **Rungs.** `HlsLadder.FromSource` takes the `DefaultRungs` (2160p at 16 Mb/s, 1440p at 10, 1080p at 6, 720p at 3, 480p at 1.2
  and 360p at 0.7, loosely after Apple's HLS authoring spec for H.264) no taller than the source, or one rung at the source's
  height for a source under 360 lines. Each rung is encoded at its average `Bitrate` (`RateControlMode.Bitrate`), with
  `MaxBitrate` as its peak when given.
- **Codec.** `HlsLadderOptions.Codec`, or by default H.264 when the context has its encoder (`MediaContext.WithH264()`, from
  Egami.Video.H264), else VP9, AV1 or HEVC, whichever the context encodes first.
- **Audio.** Each audio track is encoded once and shared by every variant: in `HlsLadderOptions.Audio`, AAC by default, at
  `AudioBitrate`. A track already in that codec is copied; one that cannot be decoded is copied when MP4 holds it, else left out
  with an `hls-audio-skipped` warning. Text subtitle tracks become WebVTT renditions.
- **Progress and cancelling.** `IProgress<MediaProgress>` gets reports with the first rung's frames; a cancelled run stops between
  frames, leaving what it wrote and no finished playlists.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-hls-ladder)]

## Limits

Playlists are checked against `MediaLimits.MaxHeaderBytes` (with their variables substituted) and their segments against
`MediaLimits.MaxIndexEntries`; each segment and initialization section against `MediaLimits.MaxPacketBytes`. Each segment is
read whole into memory, one at a time for the variant and each rendition.

## Sources

Written from RFC 8216 and draft-pantos-hls-rfc8216bis-22 (playlists, tags, encryption, the packed audio and WebVTT rules, and
the server rules for live, encrypted, byte-range, I-frame and multivariant playlists), and Apple's HLS authoring spec for the
default ladder,
with the segment formats read by Egami.Video's own MPEG-TS, MP4, ADTS, MP3, AC-3 and WebVTT readers. The test presentations were
made with FFmpeg and checked against ffprobe's packets, and what the writer writes is read back by ffprobe, with FFmpeg as a black
box only.
