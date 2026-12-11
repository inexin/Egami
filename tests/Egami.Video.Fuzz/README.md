# Egami.Video.Fuzz

Fuzzing harnesses for Egami.Video's readers, run with [SharpFuzz](https://github.com/Metalnem/sharpfuzz) and AFL++, as in
Egami. A reader must either read an input or throw an `EgamiException`; any other exception is a crash, and AFL++ also
reports hangs. Limits are lowered so a valid but huge file cannot exhaust memory.

| Target | Input | Seeds |
|---|---|---|
| `avi` | Any container (detected): probed, every packet read and Motion JPEG packets decoded, seeks to 0.5 s and 0, then read again as a non-seekable stream | `tests/video/fuzz-seeds/avi/*` |
| `mkv` | The same path, seeded with Matroska files (seekable, and live with unknown sizes) | `tests/video/fuzz-seeds/mkv/*` |
| `y4m` | The same path, seeded with YUV4MPEG2 files; uncompressed frames decoded through RawVideoCodec | `tests/video/fuzz-seeds/y4m/*` |
| `ivf` | The same path, seeded with VP8 IVF files: packets read, VP8 decoded and headers described | `tests/video/fuzz-seeds/ivf/*` |
| `webm` | The same path, seeded with VP8 WebM files, one with alpha (BlockAdditions) | `tests/video/fuzz-seeds/webm/*` |
| `vp8` | A VP8 IVF or WebM file read through VideoReader with Skip, Conceal and Throw: broken frames must never throw in Skip or Conceal; then an exact seek. Instruments Egami.dll too, where the VP8 decoder is | `tests/video/fuzz-seeds/vp8/*` |
| `vp9` | A VP9 IVF, WebM or Matroska file read through VideoReader with Skip, Conceal and Throw, the first frame converted to RGB; then an exact seek | `tests/video/fuzz-seeds/vp9/*` |
| `vp9raw` | VP9 packets without a container (a CodecPrivate, then length-prefixed packets): each described, split and joined as a superframe, then decoded on one thread and on two | `tests/video/fuzz-seeds/vp9raw/*` |
| `h264` | A raw H.264 stream, MP4 or Matroska file with Egami.Video.H264 registered, read through VideoReader with Skip, Conceal and Throw as for VP9, then again on two threads. Instruments Egami.Video.H264.dll too | `tests/video/fuzz-seeds/h264/*` |
| `h264threads` | The same files decoded in Conceal mode on one thread and with frame threads on 2 and 8 (V10), which must give the same frames, then on 8 in Throw and Skip mode. Instruments Egami.Video.H264.dll too | `tests/video/fuzz-seeds/h264/*` |
| `hevcthreads` | Raw HEVC streams, MP4 and Matroska files decoded in Conceal mode on one thread and with frame threads on 2 and 8 (V10 stage B), which must give the same frames, then on 8 in Throw and Skip mode. Instruments Egami.Video.Hevc.dll and Egami.Heic.dll too | `tests/video/fuzz-seeds/hevc/*` |
| `vp8threads` | VP8 IVF and WebM files (alpha included) decoded in Conceal mode on one thread and with frame threads on 2 and 8 (V10 stage C), which must give the same frames, then on 8 in Throw and Skip mode. Instruments Egami.dll too, where the VP8 decoder is | `tests/video/fuzz-seeds/vp8/*`, two small clips from `tests/images/vp8` |
| `vp9threads` | VP9 IVF, WebM and Matroska files decoded in Conceal mode on one thread and with frame threads on 2 and 8 (V10 stage D), which must give the same frames, then on 8 in Throw and Skip mode | `tests/video/fuzz-seeds/vp9/*` |
| `av1threads` | AV1 IVF, WebM, MP4 and OBU files decoded in Conceal mode on one thread and with frame threads on 2 and 8 (V10 stage E), which must give the same frames, then on 8 in Throw and Skip mode. Instruments Egami.dll too, where the AV1 decoder is | `tests/video/fuzz-seeds/av1/*` |
| `obu` | The container path, seeded with AV1 low-overhead OBU and Annex B files | `tests/video/fuzz-seeds/obu/*` |
| `ac3` | The container path, seeded with raw AC-3 and E-AC-3 streams (sync search, E-AC-3 substreams, the seek index) and AC-3 in MP4 (dac3, dec3) | `tests/video/fuzz-seeds/ac3/*` |
| `adts` | The container path, seeded with raw AAC in ADTS frames (sync search, ID3v2 tags, the seek index), MPEG-2 headers and HE-AAC | `tests/video/fuzz-seeds/adts/*` |
| `ts` | The container path, seeded with the starts of MPEG-TS and M2TS clips (packet sync, PAT and PMT sections, PES reassembly, the SPS and audio headers, timestamps) | `tests/video/fuzz-seeds/ts/*` |
| `demuxasync` | Any container: every packet and a seek to 0.5 s read with `ReadPacketAsync` and `SeekAsync` from a stream that returns short reads, through a 4 KiB read-ahead window, seekable and forward only, which must give the same packets, seek and exception type as `ReadPacket` and `Seek` | the `avi`, `mkv`, `ts`, `adts`, `ac3`, `obu`, `ivf`, `y4m`, `mp4`, `flac` and `mp3` seeds |
| `muxasync` | Any container: up to 200 packets written into each container Egami writes with `WritePacketAsync` and `FinishAsync`, on a seekable and a forward-only output whose asynchronous writes yield and whose synchronous calls fail, which must give the same bytes or exception type as `WritePacket` and `Finish` | the `avi`, `mkv`, `adts`, `ac3`, `obu`, `ivf`, `y4m`, `mp4`, `flac` and `mp3` seeds |
| `remuxasync` | Any container: `MediaFile.RemuxAsync` from a stream that returns short reads, through a 4 KiB read-ahead window, seekable and forward only, into Matroska, MP4 and AVI outputs whose asynchronous writes yield and whose synchronous calls fail, which must give the same bytes or exception type as `MediaFile.Remux` | the `avi`, `mkv`, `adts`, `ac3`, `obu`, `ivf`, `y4m`, `mp4`, `flac` and `mp3` seeds |
| `hls` | An HLS playlist, a zero byte, the media playlist every variant and rendition gets, a zero byte, and the bytes every segment, initialization section and key gets: the playlist parsed, then read through a resolver as from the network (variant choice, byte ranges, AES-128, MPEG-TS, fMP4, packed audio and WebVTT segments, the time line), seeking to 0.5 s | `tests/video/fuzz-seeds/hls/*` |
| `ac3raw` | AC-3 bytes without a container: a flag byte (CRC check, Skip or Conceal, stereo downmix, half dynamic range), then chunks with 16-bit lengths as packets, so frames are cut anywhere; a zero length is a lost packet. With the CRC check off, damaged frames reach the parser, which must never throw | `tests/video/fuzz-seeds/ac3raw/*` |
| `av1` | An AV1 IVF, WebM, Matroska, OBU or Annex B file read through VideoReader with Skip, Conceal and Throw, as for VP9. Instruments Egami.dll too, where the AV1 decoder is | `tests/video/fuzz-seeds/av1/*` |
| `av1raw` | AV1 temporal units without a container (an av1C, then length-prefixed units): each described with and without the references, split into frames and merged back, its av1C extracted, then decoded on one thread and on two | `tests/video/fuzz-seeds/av1raw/*` |
| `opusenc` | Opus encoding: the first bytes pick 1 to 8 channels, the rate (the five Opus rates, or 44.1 kHz through the resampler) and every `OpusEncoderOptions` setting; the rest is 16-bit audio, encoded in odd-sized frames and decoded again. Every packet must parse, and the decoder must give back exactly the samples that went in | `tests/video/fuzz-seeds/opusenc/*` |
| `aiff` | An AIFF or AIFF-C file (PCM, float, sowt, G.711, ima4 pass-through, tags, markers) decoded through AudioReader as 16-bit stereo at 22.05 kHz, seeked, then read again as a non-seekable stream, the path `wav`, `flac` and `ogg` take | `tests/video/fuzz-seeds/aiff/*` |
| `caf` | A CAF file (PCM, G.711, Opus, MP3, AC-3 and ALAC packets cut by the packet table, tags, markers, a data chunk sized -1) read the same way as `aiff` | `tests/video/fuzz-seeds/caf/*` |
| `alac` | ALAC packets without a container (the 24-byte ALACSpecificConfig, then packets with 32-bit little-endian lengths, as `tools/video/make-alac-references.py` writes them), decoded with Skip and Conceal, some packets cut short by their duration | `tests/video/fuzz-seeds/alac/*` |
| `subs` | A subtitle file (SRT, WebVTT, ASS, SSA): read leniently and strictly; a file read without repairs must save back to the same bytes, and retimed must save to a file with as many cues; then converted to every format and read back | `tests/video/fuzz-seeds/subs/*` |
| `subtrack` | A container's text subtitle tracks read into documents, then written as tracks in Matroska, WebM and MP4 and read back | `tests/video/fuzz-seeds/subtrack/*` |
| `burnin` | Subtitle burn-in (Egami.Video.Drawing): an SRT, WebVTT, ASS or SSA file drawn at a few times around its first cues into 8-bit 4:2:0 planes and onto an RGBA raster, at a size its last byte picks, with \pos, \move, \fad, collision stacking, WebVTT cue settings, regions and `::cue` CSS, and full ASS (`\t`, karaoke, clips, 3D turns, blurs, drawings). Nothing may throw. Instruments Egami.Video.Drawing.dll and Egami.Css.dll too | `tests/video/fuzz-seeds/burnin/*`, `tests/video/fuzz-seeds/subs/*` |
| `trim` | `MediaFile.Trim`: the first four bytes pick the mode (smart, keyframe, re-encode), the start and length in 1/64 s and the output container (Matroska, WebM, MP4, IVF); the rest is a VP8, VP9 or AV1 file. It may fail only as the API says: broken data, a start past the end, no keyframe, a track the container cannot hold. Instruments Egami.dll too, where the VP8 and AV1 encoders are | `tests/video/fuzz-seeds/trim/*` |
| `ffv1` | An FFV1 Matroska or AVI file read through VideoReader with Skip, Conceal and Throw (damaged frames must never throw outside Throw), the first frame converted to RGB; then `Ffv1Codec.Verify` and every packet's headers described | `tests/video/fuzz-seeds/ffv1/*` |
| `ffv1raw` | FFV1 frames without a container: the picture size, a configuration record and length-prefixed frames, decoded with Skip and Conceal on one thread and on two, which must give the same frames | `tests/video/fuzz-seeds/ffv1raw/*` |
| `ffv1threads` | FFV1 Matroska and AVI files decoded in Conceal mode on one thread and with frame threads on 2 and 8 (V10 stage F: keyframes decode several at once), which must give the same frames, then on 8 in Throw and Skip mode | `tests/video/fuzz-seeds/ffv1/*` |
| `ffv1enc` | The FFV1 encoder: the first bytes pick the size, layout (every chroma format, RGB, alpha), depth, coder, context model, slices, CRCs and keyframe spacing; the rest fills the frames, which must decode back unchanged | `tests/video/fuzz-seeds/ffv1enc/*` |
| `h264enc` | The H.264 encoder: the first bytes pick an even size, the profile, entropy coder, effort, B-frames, slices, threads, rate control (all four modes), QP limits, Annex B and keyframe spacing; the rest fills the frames, every one of which must decode again at its size. Instruments Egami.Video.H264.dll too | `tests/video/fuzz-seeds/h264enc/*` |
| `hevcenc` | The HEVC encoder: the first bytes pick an even size, the profile (and 8-bit or 10-bit input for Main 10), effort, B-frames, threads, rate control (all four modes), QP limits, adaptive quantization, Annex B and keyframe spacing; the rest fills the frames, every one of which must decode again at its size. Instruments Egami.Video.Hevc.dll and Egami.Heic.dll too | `tests/video/fuzz-seeds/hevcenc/*` |
| `hwdecode` | A raw H.264 or HEVC stream, MP4 or Matroska file decoded on the GPU through `WithHardwareCodecs` (software fallback) and with the hardware codecs alone, as for `h264`. Needs a GPU, so it runs with `mutate` on the host rather than AFL++ in Docker: `dotnet run --project tests/Egami.Video.Fuzz -c Release -- mutate hwdecode 600 .cache/video/hwfuzz tests/video/fuzz-seeds/h264 tests/video/fuzz-seeds/hevc` mutates the seeds for 600 s and saves inputs that crash or hang | `tests/video/fuzz-seeds/h264/*`, `tests/video/fuzz-seeds/hevc/*` |
| `afilters` | V9.1's audio filters: the first 24 bytes pick the rate, the channels and a chain of up to six filters with parameters in their documented ranges; the rest is 16-bit audio, sent in uneven frames with a Reset. Nothing may throw, and every sample out must be finite | `tests/video/fuzz-seeds/afilters/*` |
| `deinterlace` | Video 1.2.0's `Deinterlacer`: the first 16 bytes pick the size, chroma format, depth, alpha, mode, rate, frame selection, field order, each frame's flag, a size change and a Reset; the rest fills the planes. Nothing may throw; frames come out in the input's layout with samples within its depth, one or two per frame in | `tests/video/fuzz-seeds/deinterlace/*` |
| `mjpeg` | One Motion JPEG packet: decoded at full and 1/4 scale (DHT splicing, AVI1 field weaving, junk trimming), converted to RGB, encoded back | `tests/video/fuzz-seeds/mjpeg/*` |

The seeds are written by `dotnet run --project tests/Egami.Video.Fuzz -- seeds tests/video/fuzz-seeds`.

## AFL++ in Docker (any OS)

```sh
docker build -t egami-fuzz -f tests/Egami.Fuzz/Dockerfile tests/Egami.Fuzz
python tools/video/fuzz-afl.py 10m avi mkv y4m mjpeg
```

Findings land in `.cache/video/afl/<target>`. Triage them with
`dotnet run --project tests/Egami.Video.Fuzz -c Release -- replay avi .cache/video/afl/avi/default/crashes`, and reproduce one with
`dotnet run --project tests/Egami.Video.Fuzz -- avi <file>`. Every fixed crash gets a regression test in
`tests/Egami.Video.Tests/FuzzRegressionTests.cs`.
