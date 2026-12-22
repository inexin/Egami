# QuickTime movies

`MovFormat` writes QuickTime movies (Apple's QuickTime File Format), the .mov files that cameras, phones and editing
applications make and read. A .mov or .qt output is a QuickTime movie; reading a .mov is the same as with `Mp4Format`, which
reads both. `MediaContext.Default` lists `MovFormat` ahead of `Mp4Format`, so the extension picks QuickTime, and the name
"MP4" (or a .mp4, .m4v or .m4a output) still writes ISO MP4.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-mov)]

## What it holds

| Kind | Codecs | Stored as |
| --- | --- | --- |
| Video | H.264, HEVC | avc1 with avcC, hvc1 with hvcC; Annex B packets (from a transport stream or a raw file) are made length-prefixed and their parameter sets go into the record, or avc3 and hev1 when the sets change mid-stream |
| Video | Motion JPEG | jpeg (Photo JPEG); a track read from QuickTime keeps its type (mjpa, dmb1, AVDJ) |
| Video | Uncompressed 8-bit 4:2:2 | 2vuy, from UYVY, YUY2 or planar 4:2:2 packets |
| Video | Uncompressed 10-bit 4:2:2 | v210, from v210 or planar 10-bit 4:2:2 packets |
| Video | Uncompressed RGB | raw (24-bit, top-down), from raw, AVI's BI_RGB or planar G, B and R |
| Video | Animation, PNG | rle and png, lossless: `VideoCodecs.QuickTimeAnimation` and `VideoCodecs.QuickTimePng`, in 8-bit gray, RGB or RGB with alpha, as the first frame is |
| Audio | AAC, MP3 | mp4a with the esds in a wave atom |
| Audio | ALAC | alac with its config in a wave atom |
| Audio | AC-3, E-AC-3 | ac-3 with dac3, ec-3 with dec3, from the first frame |
| Audio | PCM | sowt and twos (16-bit), raw (8-bit), in24, in32, fl32 and fl64 with their byte order in a wave atom; lpcm above 65,535 Hz |
| Subtitles | mov_text | tx3g on a subtitle (sbtl) track |
| Timecode | A start timecode (`StartTimecode`), or a timecode track read from MP4 or QuickTime | tmcd on a timecode track the video track refers to |
| Any | A track read from MP4 or QuickTime in another codec | its sample description and samples unchanged |

AV1, VP9, VP8, FFV1, Opus, FLAC, Vorbis, MPEG-2 video and the other codecs throw `NotSupportedException`; its message names MP4 or
Matroska, whichever holds the codec. So does uncompressed video in another layout (4:2:0, say), which Matroska holds.

## What the file looks like

- ftyp with the qt brand, moov, then a wide atom and one mdat. The wide atom becomes the 64-bit size when mdat passes 4 GB.
- Each track has QuickTime's media handler (mhlr) and data handler (dhlr), with counted names, and a data reference to the
  file itself (alis). Tracks that are neither video nor sound have a base media header (gmhd).
- Video descriptions carry colr (nclc; nclx for full range, which nclc cannot say), pasp, fiel for interlaced, Motion JPEG
  and uncompressed tracks, clap for 2vuy and v210, and the HDR boxes. Sound descriptions are version 0, 1 or 2 as QuickTime
  wants for the codec, with the channel layout (chan) when it is known. PCM is stored as QuickTime and FFmpeg store it, a
  sample a frame (the bytes of one instant on every channel, one tick of the sample rate) in chunks of about half a second;
  a PCM track with gaps between its packets keeps a sample a packet, which readers read too.
- Edit lists, the display matrix for `VideoTrackInfo.Orientation`, tags and cover art as iTunes items, and chapters as Nero
  chpl and a QuickTime chapter text track, as in MP4. Tags with a QuickTime name (title as ©nam, artist, comment, date and
  the like) are also written as QuickTime user data text, in UTF-8, and tags with one of Apple's keys as QuickTime meta keys
  (see [Tags](#tags)).
- moov comes before the media, so the movie plays while it downloads: on a stream that can seek and read, the media is moved
  forward at the end; on any other stream it waits in a temporary file. `new MovFormat { MoovAtEnd = true }` writes moov last,
  straight to a seekable stream. QuickTime has no fragmented layout.

Packets of 2vuy, v210 and raw tracks are written as they come; planar 4:2:2, YUY2 and BGR packets are repacked frame by frame.

## Classic QuickTime codecs

The codecs of QuickTime's early years read like any other. The track keeps its codec id (`CodecIds.QuickTimeVideo` or
`CodecIds.QuickTimeAudio`) and its sample description, whose FourCC names the codec, so a remux copies it byte for byte.

| Codec | FourCC | Decodes to | Encodes |
| --- | --- | --- | --- |
| Animation | `rle ` | 1 to 32 bits, gray and alpha included | 8-bit gray, 24-bit and 32-bit with alpha |
| PNG | `png ` | as the PNG is | 8-bit gray, 24-bit and 32-bit with alpha |
| Apple Video | `rpza` | 16-bit color | no |
| Graphics | `smc ` | 8-bit indexed color | no |
| Cinepak | `cvid` | 24-bit color, gray or indexed | no |
| Planar RGB | `8BPS` | 8, 24 and 32 bits | no |
| Raw RGB | `raw ` | 1 to 32 bits, gray and indexed included (24-bit reads as uncompressed video, below) | yes, 24-bit |
| Component Video | `yuv2` | 4:2:2 planes, BT.601 full range | no |
| Intel Raw | `YVU9` | 4:1:0 planes, BT.601 full range | no |
| IMA 4:1 | `ima4` | 16-bit sound | no |
| MACE 3:1 and 6:1 | `MAC3`, `MAC6` | 8-bit sound | no |

`VideoCodecs.QuickTime` decodes the video, with frames as G, B and R planes (the identity matrix) unless the table says
otherwise; [Audio](audio.md) covers IMA 4:1 and MACE. `VideoCodecs.QuickTimeAnimation` and `VideoCodecs.QuickTimePng`
write lossless video, the depth set by the first frame. Sorenson Video and ProRes are not decoded.

`egami-video info` names these codecs, `run` and `encode` write the two lossless ones with `--codec qtrle` or
`--codec png`, and every command that decodes reads all of the table.

## Compressed movie headers

Some .mov files, mostly older ones made for the web, store the movie header compressed (cmov with zlib). They read, seek and
remux like any other; there is nothing to set. The header may inflate to at most `MediaLimits.MaxHeaderBytes` (16 MB by
default), else the open throws `LimitExceededException`; raise it for a very long movie. Another compression than zlib throws
`UnsupportedFormatException`. A remux writes the header uncompressed.

## Reference movies

A reference movie (rmra) is a small .mov that holds no media of its own: it lists other movies, such as one per connection
speed. A movie with tracks of its own plays those, whatever else it refers to.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-reference-movie)]

- Egami.Video never opens a path or a server named in a file. Without `OpenReference` the movie opens with no tracks and
  `MediaInfo.ReferenceMovies` lists the alternatives, best first: by quality, then data rate, then CPU speed. `VideoReader`,
  `AudioReader` and the jobs (remux, transcode, trim, HLS ladder, loudness) throw `UnsupportedFormatException` on it.
- `OpenReference` is asked for one alternative after another until a stream it returns opens with at least one track. That
  movie is then what you opened: its tracks, packets and `MediaInfo`. Return `null` to pass one over, for example to skip a
  data rate that is too high. An alternative that is broken or not media is passed over with a "mov-reference-skipped"
  warning. When none opens, you get the reference movie itself and a "mov-reference-unresolved" warning.
- The URL is untrusted. It may be a file path, a UNC path or an address on your own network: open only what you expect, as the
  sample does. `ReferenceMovie.ResolvedUri` is the URL made absolute against the reference movie's own path or URI, when that
  is known. A Mac OS file alias ("alis") has no URL; `ReferenceMovie.Data` holds its bytes.
- An alternative may be a reference movie too. One open follows at most 8 in a row and calls `OpenReference` at most 64
  times. At most 64 alternatives are listed.
- The system requirements a reference movie can state (QuickTime version and components) are not checked.
- `OpenReference` belongs to `MovFormat`, which reads .mp4 files too. An `Mp4Format` registered ahead of it (for
  `IgnoreEditLists`, say) only lists the alternatives.
- The asynchronous calls (`OpenDemuxerAsync`, `ProbeAsync`, `VideoReader.OpenAsync`, `RemuxAsync` and the others, on a path,
  a stream or a URI) await the task, with their cancellation token. The other calls wait for it.

## Reading uncompressed video

A 2vuy, v210 or 24-bit raw track reads as uncompressed video (`CodecIds.Uncompressed`) with `VideoTrackInfo.FourCC` "UYVY",
"v210" or "raw ", so `VideoReader` and `RawVideoCodec` decode it to frames: 8-bit or 10-bit 4:2:2 planes, or G, B and R planes
(`YuvMatrix.Identity`) for raw. A MOV to MOV (or MP4) remux writes such a track back with its own sample description and
samples, byte for byte. Matroska has no name for raw RGB, so a raw track goes there as a QuickTime track
(`CodecIds.QuickTimeVideo`). raw with a palette or of 16 or 32 bits still reads as a pass-through track.

## Timecode

`new MovFormat { StartTimecode = "01:00:00:00" }` adds a timecode track: a tmcd track with one sample, the frame number of
the start timecode, as long as the first video track, which refers to it (tref tmcd), so the timecode belongs to the
video (FFmpeg reports it on the video stream as well). It counts at that track's `FrameRate`, in its time scale when a frame lasts a whole
number of its ticks; the timecode track is not enabled, as timecode tracks are not played. `MediaInfo.Timecode` reads it
back.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-mov-timecode)]

- The text is `HH:MM:SS:FF`, two digits each, hours below 24 and minutes and seconds below 60. Anything else throws
  `ArgumentException` when it is set.
- `;` before the frames (`01:00:00;00`, SMPTE's notation; `.` is taken too) is drop-frame timecode, for 29.97 and 59.94
  frames a second (30000/1001 and 60000/1001): it skips frame numbers 00 and 01 (00 to 03 at 59.94) at the start of each
  minute but every tenth, so it keeps to the clock. `MediaInfo.Timecode` writes it with `;`.
- `CreateMuxer` throws `ArgumentException` for a timecode the video's rate does not have: a frame number past the last of a
  second (25 at 25 frames a second), drop frame at another rate, or a frame number drop-frame timecode skips (`00:01:00;00`).
  It throws `NotSupportedException` when there is no video track, or its frame rate is unknown.
- A timecode track among the tracks given (read from a .mov or an MP4) gets the new timecode and keeps its place. Without
  `StartTimecode` such a track is written back with its own sample description and samples, and now with the video track's
  reference and the timecode media information (tcmi in gmhd) that QuickTime wants.
- The timecode counts frames from the start; it does not follow the video's timestamps, edits or dropped frames.

## Tags

A QuickTime movie holds tags in three places, and the writer fills each, so old and new readers find them:

- QuickTime meta keys: a meta atom in moov with an mdta handler, the keys and an item list, the form Apple's own
  applications use. Tags with one of Apple's keys go there: TITLE (com.apple.quicktime.title), DATE (creationdate, ISO 8601 such
  as 2026-11-28T10:00:00+0100), LOCATION (location.ISO6709, such as +59.9070+010.7530/), ENCODER (software), MAKE, MODEL,
  ARTIST, ALBUM, COMMENT, DESCRIPTION, COPYRIGHT, GENRE, DIRECTOR, PRODUCER, PUBLISHER and KEYWORDS. A tag named with an
  Apple key, such as com.apple.quicktime.rating.user, is written as that key. The meta atom comes before udta: FFmpeg reads
  the keys only there.
- QuickTime user data text (©nam, ©ART, ©cmt, ©day, ©xyz, ©swr and the like) for the tags with a QuickTime name.
- iTunes items (meta with an mdir handler in udta) for the tags with an item and the others as freeform items, and cover
  art. MAKE, MODEL and tags named with an Apple key are not written as freeform items as well.

Tag names are taken in any case, so FFmpeg's lowercase names (title, comment, make) are TITLE, COMMENT and MAKE. The reader
reads all three back as the same names; keys it does not know keep their key as the name.

Writers report the same warnings as MP4's (`mp4-timestamps`, `metadata-dropped`).
