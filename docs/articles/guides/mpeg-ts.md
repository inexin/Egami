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
- A packet whose continuity counter skips means one was lost, or that two recordings were joined and the counters started
  over. A `ts-continuity` warning names the track. Video gives the access unit gathered up to the gap, as FFmpeg does: at a
  join it is whole, and where data was lost the decoder conceals the damage. Audio gives the whole frames before the gap and
  drops the one it cut into; an LPCM or subtitle PES packet is dropped. The data after the gap waits for the next PES packet.
  Duplicate packets are skipped; packets flagged with a transport error are left out, and so the loss is found the same way.
  Scrambled packets are skipped (`ts-scrambled`).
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
| 0x1B | H.264 (`CodecIds.Avc`) | One access unit each, in Annex B form as raw .h264 files give them; decode with Egami.Video.H264. Copies into MP4, QuickTime and Matroska are converted (see below) |
| 0x24 | HEVC (`CodecIds.Hevc`) | One access unit each, in Annex B form; decode with Egami.Video.Hevc. Copies are converted as for H.264 |
| 0x0F | AAC in ADTS (`CodecIds.Aac`) | One frame each without its ADTS header, as MP4 and Matroska store AAC; the AudioSpecificConfig comes from the first header |
| 0x03, 0x04 | MPEG audio layers I, II and III (`CodecIds.Mp1`, `Mp2`, `Mp3`) | One frame each |
| 0x81, or 0x06 with the AC-3 descriptor or the "AC-3" registration | AC-3 (`CodecIds.Ac3`) | One frame each |
| 0x06 with no descriptor naming it | AAC or AC-3 when its first bytes are their frames, as FFmpeg writes AAC in M2TS | As above |
| 0x80 in Blu-ray streams | LPCM (`CodecIds.PcmBigEndian`) | One PES packet each, as big-endian PCM without its 4-byte header or padding channel, in WAVE channel order; decodes with the PCM decoder |

The video track's size, bit depth, chroma format, colour, sample aspect ratio and frame rate come from the first sequence
parameter set. Video keyframes are H.264 IDR pictures and pictures with a recovery point SEI, and HEVC IRAP pictures; the
packets' random access indicator is not trusted.

Streams Egami.Video has no decoder for are listed too and passed through byte for byte, so that `MediaFile.Remux` copies them:

| Stream type | Codec | Packets |
| --- | --- | --- |
| 0x01, 0x02 | MPEG-1 and MPEG-2 video (`CodecIds.Mpeg1Video`, `Mpeg2Video`) | One picture each with the headers before it; keyframes are I pictures; size, frame rate and aspect ratio from the sequence header |
| 0x87, or 0x06 with the E-AC-3 descriptor or "EAC3" registration; 0x84 and 0xA1 in Blu-ray streams | E-AC-3 (`CodecIds.EAc3`) | An independent frame and its dependent substreams each |
| 0x82; 0x85, 0x86 and 0xA2 in Blu-ray streams; 0x06 with the DTS descriptor or a "DTS1" to "DTS3" registration | DTS (`CodecIds.Dts`) | A core frame and the extension substream after it each |
| 0x83 | Dolby TrueHD (`CodecIds.TrueHd`) | One access unit each; keyframes are those with a major sync. The AC-3 that Blu-ray interleaves on the same PID (stream_id_extension 0x76) is left out |
| 0x11 | AAC in LATM (`CodecIds.AacLatm`) | One LOAS frame each. Matroska has no id for it and refuses it |
| 0x06 with the subtitling descriptor | DVB subtitles (`CodecIds.DvbSubtitle`) | The segments of one PES packet each; `TrackInfo.CodecPrivate` holds the page ids and subtitling type as Matroska stores them |
| 0x06 with the teletext descriptor | DVB teletext (`CodecIds.Teletext`) | One PES data field each. Matroska has no id for it and refuses it |
| 0x90 | Blu-ray PGS subtitles (`CodecIds.Pgs`) | One PES packet (a segment) each |

Stream types 0x80 to 0x90 mean other things in ATSC streams (0x86 is SCTE-35 cues there), so their Blu-ray meanings are
taken only in M2TS files and programs with the "HDMV" registration. SCTE-35, ID3 and other private data are left out with a
`ts-stream-unsupported` warning, and a stream that shows no header or timestamp within `MediaLimits.MaxHeaderBytes` with
`ts-stream-skipped`. Subtitle tracks are listed even when their first packet comes later than that.

The tracks are fixed once the file is open. When the program map table changes mid-stream, a stream that keeps its PID and
codec reads on (its codec data comes in its own headers), one that left gives no more packets and a new one is not read; a
change other than a new version of the same streams is reported as `ts-pmt-changed`.

## Timestamps

Packet times are in 90 kHz ticks (`TrackInfo.TimeBase` is 1/90000) and start at zero: the program's first presentation time
is subtracted, so trimming and remuxing line up as with MP4, and the file's own start goes in the `start_time` tag of
`MediaInfo.Tags`, in seconds. Times that wrap past 2^33 ticks (about 26.5 hours) go on upwards. When a stream's times jump, as at
a splice or an encoder restart, the times after the jump are moved to follow on from the packets before it, every stream by
the same amount, with a `ts-discontinuity` warning. Each PES packet's presentation time goes to the first audio frame that
starts in it; the frames after it are timed by their sample counts.

## Seeking and duration

Transport streams have no index. `Seek` bisects the file by the presentation times of the track asked for (the first video
track by default; a subtitle track uses that one), then reads on from the place found until the track's decoding times pass
the target, and goes to the last keyframe at or before it; when there is none in between it looks further back, twice as far
each time. A time before the first keyframe goes to the start. The other tracks follow from the same place in the file. On a
1 GB, 280-second file a seek takes about 13 ms (the median of 50; the most was 98 ms).

Bisection needs times that rise through the file. Before the first seek the times are sampled at 16 places; when they fall
somewhere (a splice, or an encoder restarted mid-file), seeking instead reads forward from the start, keeping the keyframes
it passes, as far as each seek needs. A splice between two of the sampled places is not seen.

`MediaInfo.Duration`, for a stream that can seek, is the last presentation time near the end of the file (and its packet's
length) minus the first, over the program's streams; it counts 33-bit wraps once and does not see splices. A stream that cannot
seek has no duration.

## Copying into MP4, QuickTime and Matroska

`MediaFile.Remux` and `egami-video remux` copy a transport stream's packets into another container without decoding. The
H.264 and HEVC packets come in Annex B form (start codes, with the parameter sets and access unit delimiters in each keyframe),
which MP4, QuickTime and Matroska do not store: their writers make each packet a length-prefixed sample, leave out the
delimiters, and move the parameter sets into the track's avcC or hvcC record. Sets that repeat unchanged are dropped; when they
change mid-stream (a new resolution after a splice) they stay in the samples from there on, and MP4 and QuickTime name the
track avc3 or hev1 instead of avc1 or hvc1. Raw .h264 and .h265 files copy the same way.

MP4 holds AC-3, E-AC-3 (dac3 and dec3 from the first frame) and MPEG-1 and MPEG-2 video (with the sequence header as decoder
specific info), and QuickTime holds AC-3 and E-AC-3 too. MPEG audio layer II, DTS, TrueHD, LATM and the subtitle streams go to
Matroska only (LATM and teletext not even there), and writing them elsewhere throws `NotSupportedException` naming the
codec; pick the tracks to copy, or write .mkv.

## Recipes

### Convert a .ts recording to MP4 without re-encoding

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-mpegts-to-mp4)]

From the command line, `egami-video remux recording.ts -o recording.mp4` does the same; `-t v,a:0` picks tracks when the
recording has some MP4 cannot hold.

## Limits

PES packets are checked against `MediaLimits.MaxPacketBytes`, sections are at most 4096 bytes, a program's streams at most
`MediaLimits.MaxTracks`, and the tables and first headers must come within `MediaLimits.MaxHeaderBytes` of the start. Reading
allocates for each packet it gives out, never for each transport packet.

## Sources

Written from ITU-T H.222.0 (transport stream packets, PSI sections and PES packets), ETSI EN 300 468 (the AC-3, E-AC-3, DTS,
subtitling and teletext descriptors), ETSI EN 300 743 (DVB subtitle PES packets), ATSC A/52 Annex A and E (AC-3 and E-AC-3 carriage
and frames), ETSI TS 102 114 (DTS frames), ISO/IEC 14496-3 (LOAS and LATM), ISO/IEC 13818-2 (MPEG-2 video headers), the Matroska
codec mappings, public descriptions of the Blu-ray LPCM header and of TrueHD access units, the H.264 and H.265 parameter
set syntax, and ISO/IEC 14496-15 (the avcC and hvcC records and the avc3 and hev1 sample entries). Blu-ray LPCM's channel order was checked against FFmpeg's pcm_bluray output. The test clips were made with FFmpeg and checked
against ffprobe's packets, with FFmpeg as a black box only.
