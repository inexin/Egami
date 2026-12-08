# MPEG transport streams

`MpegTsFormat` reads MPEG transport streams (ITU-T H.222.0 | ISO/IEC 13818-1): the .ts, .m2ts, .mts, .m2t and .tp files that
broadcast TV, DVB and ATSC recorders, camcorders (AVCHD) and Blu-ray discs hold. It is in `MediaContext.Default`, so
`MediaFile.Probe`, `MediaFile.Remux`, `VideoReader` and `AudioReader` open these files by their content or extension. Egami.Video
reads transport streams but does not write them.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-mpegts)]

## Packets

- 188-byte packets, 192-byte M2TS packets (a 4-byte arrival time stamp before each, as Blu-ray and AVCHD store them) and
  204-byte packets (with 16 bytes of Reed-Solomon parity after each, as some DVB and ATSC captures keep) are read; the size is
  found from the first bytes. After damaged or stray bytes the reader finds its place again where sync bytes repeat at the
  packet size, and reports a `ts-sync` warning.
- A packet whose continuity counter skips means one was lost: the PES packet it belonged to is dropped, as the decoders could
  not use it, and a `ts-continuity` warning names the track. Duplicate packets are skipped; packets flagged with a transport
  error are left out, and so the loss is found the same way. Scrambled packets are skipped (`ts-scrambled`).
- A stream that cannot seek, such as a pipe or a live capture, is read front to back.

## Programs

A transport stream can carry several programs (TV channels), each with its own streams. The reader reads one:
`MpegTsFormat.ProgramNumber`, when given, picks it by its program_number; otherwise it is the first program in the program
association table that has video, or else the first program. Streams of other programs are not listed. Opening a file
without the program asked for throws `UnsupportedFormatException`.

## Tracks

The program map table lists the program's streams; they become tracks in its order, numbered from 1, with the language of
their ISO 639 descriptor in `TrackInfo.Language`.

| Stream type | Codec | Packets |
| --- | --- | --- |
| 0x1B | H.264 (`CodecIds.Avc`) | One access unit each, in Annex B form as raw .h264 files give them; decode with Egami.Video.H264 |
| 0x24 | HEVC (`CodecIds.Hevc`) | One access unit each, in Annex B form; decode with Egami.Video.Hevc |
| 0x0F | AAC in ADTS (`CodecIds.Aac`) | One frame each without its ADTS header, as MP4 and Matroska store AAC; the AudioSpecificConfig comes from the first header |
| 0x03, 0x04 | MPEG audio layers I, II and III (`CodecIds.Mp1`, `Mp2`, `Mp3`) | One frame each |
| 0x81, or 0x06 with the AC-3 descriptor or the "AC-3" registration | AC-3 (`CodecIds.Ac3`) | One frame each |
| 0x06 with no descriptor naming it | AAC or AC-3 when its first bytes are their frames, as FFmpeg writes AAC in M2TS | As above |

The video track's size, bit depth, chroma format, colour, sample aspect ratio and frame rate come from the first sequence
parameter set. Video keyframes are H.264 IDR pictures and pictures with a recovery point SEI, and HEVC IRAP pictures; the
packets' random access indicator is not trusted. Other streams (MPEG-2 video, E-AC-3, DTS, subtitles, teletext and the like)
are left out with a `ts-stream-unsupported` warning, and a stream that shows no header or timestamp within
`MediaLimits.MaxHeaderBytes` with `ts-stream-skipped`.

## Timestamps

Packet times are in 90 kHz ticks (`TrackInfo.TimeBase` is 1/90000) and start at zero: the program's first presentation time
is subtracted, so trimming and remuxing line up as with MP4, and the file's own start goes in the `start_time` tag of
`MediaInfo.Tags`, in seconds. Times that wrap past 2^33 ticks (about 26.5 hours) go on upwards. When a stream's times jump, as at
a splice or an encoder restart, the times after the jump are moved to follow on from the packets before it, every stream by
the same amount, with a `ts-discontinuity` warning. Each PES packet's presentation time goes to the first audio frame that
starts in it; the frames after it are timed by their sample counts.

## Seeking and duration

`Seek` reads forward from the start once, keeping the keyframes of the first video track (or the first track) it passes, and
goes back to the last one at or before the time. Transport streams have no index, and the reader gives no duration
(`MediaInfo.Duration` is null).

## Limits

PES packets are checked against `MediaLimits.MaxPacketBytes`, sections are at most 4096 bytes, a program's streams at most
`MediaLimits.MaxTracks`, and the tables and first headers must come within `MediaLimits.MaxHeaderBytes` of the start. Reading
allocates for each packet it gives out, never for each transport packet.

## Sources

Written from ITU-T H.222.0 (transport stream packets, PSI sections and PES packets), ETSI EN 300 468 (the AC-3 descriptor),
ATSC A/52 Annex A (AC-3 carriage) and the H.264 and H.265 parameter set syntax. The test clips were made with FFmpeg and checked
against ffprobe's packets, with FFmpeg as a black box only.
