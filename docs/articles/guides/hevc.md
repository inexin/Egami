# HEVC

Egami.Video.Hevc decodes and encodes HEVC (H.265), the codec of iPhone and Android video, GoPro footage, 4K streaming and HDR10. It is a
separate, opt-in package because HEVC is covered by patents (see [Patents](#patents)); Egami.Video itself contains no HEVC
decoder and copies HEVC tracks through untouched when this package is not registered. The decoder is Egami.Heic's, the same one
that reads HEIC photos, so Egami.Video.Hevc depends on Egami.Heic; apps can also drive it directly through Egami.Heic's
`HevcStreamDecoder` (see [HEIC](../formats/heic.md)).

- Profiles: Main, Main 10, Main 12 and the format range extensions up to 12 bits, 4:0:0, 4:2:0, 4:2:2 and 4:4:4. I, P and B
  pictures with merge, AMVP and temporal motion vector prediction, weighted prediction, asymmetric partitions, lossless and
  transform-skip blocks, scaling lists, tiles, wavefronts and several slices per picture.
- Containers: MP4 and MOV (hvc1 and hev1), Matroska through Egami.Video's readers, and raw Annex B `.h265` files through
  `HevcFormat`. Dolby Vision profile 8 files decode as their HEVC base layer, dvh1 and dvhe tracks included.
- Frames equal the reference decoder HM's sample for sample on the JCT-VC conformance bitstreams, and FFmpeg's on every clip
  in the test corpus but one, whose chroma FFmpeg decodes against the stream's own picture hashes there; that clip is checked
  against HM.
- Not decoded: the screen content coding extensions, which give `UnsupportedFormatException`, and layers above the base
  (multi-layer HEVC, Dolby Vision enhancement layers and RPU), which are skipped.

## Registering

`WithHevc()` (from `HevcMediaContextExtensions`) adds the decoder, `HevcCodec`, and the raw stream reader, `HevcFormat`, to a
`MediaContext`. Nothing registers them on its own; set the context as the default with `MediaContext.SetDefault` to use it
everywhere.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoHevc.cs#register)]

## Decoding

Frames come out in display order through `VideoReader`, like any other codec, as `YuvVideoFrame`s with the stream's own
planes (8-bit samples in bytes, 10 and 12-bit in ushorts) or converted to a pixel type. The colour comes from the stream's
VUI, then the container, and otherwise BT.601 for 576 lines and fewer and BT.709 above; HDR10 mastering display and content
light level SEI become the frame's `Hdr`, and HDR10+ user data SEI its `Hdr10Plus`.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoHevc.cs#decode)]

Broken data follows `VideoReaderOptions.Errors` and reports `Hevc.CorruptFrame`. With `Conceal` a picture whose slice data is
damaged keeps what decoded before the damage and comes out; with `Skip`, the default, and when concealing cannot help (a
broken slice header or parameter set), frames are dropped up to the next IRAP picture; `Throw` throws. Decoding that starts
in the middle of a stream waits for the next IRAP picture, and the leading pictures a CRA picture skips there are not output.

With `EgamiContext.MaxParallelism` above 1 (the default is the processor count) the decoder uses frame threads: it reads each
picture's headers, reference picture set and lists on the calling thread and decodes the picture on a worker while it reads
the next ones, up to 16 pictures at once (fewer at 4K, so the extra picture buffers stay near 200 MB). Each worker deblocks and
applies SAO a few CTB rows behind its decoding, and a worker that predicts from a reference picture still being decoded waits
until the rows its motion vectors reach are final, so the frames are the same, bit for bit, on any number of threads.
Where only a few pictures fit, as at 4K, pictures with wavefront rows or tiles decode one at a time with their rows and tiles
on all threads instead, as before frame threads, which is faster there. On a 24-thread PC a single-slice 1080p stream decodes
about 4 times faster than on one thread (20.5 to 5.0 ms a frame) and a wavefront 1080p stream 4 times (20.0 to 5.0 ms,
against 5.6 ms with wavefront rows alone), for about 0.6 to 1 GB more peak memory at 1080p.

A frame then comes out of `TryReceive` a few packets after it was sent. Damaged slice data a worker finds is known when its
frame comes out: `Throw` raises it then and `Skip` drops that frame, while `Conceal` gives it as described above. Set `VideoDecoderOptions.LowDelay` to decode each frame before `Send` returns, for real-time playback and
streaming: tiles, wavefront rows and slices then decode on `EgamiContext.MaxParallelism` threads, and so do the deblocking
filter and SAO, as before frame threads. Set `VideoDecoderOptions.MaxFramesInFlight` to bound the pictures in flight, and
so the memory, below the decoder's own choice (1 is the same as `LowDelay`). Egami.Heic's `HevcStreamDecoder` has frame
threads only with `HevcDecoderOptions.FrameThreads`, and takes `HevcDecoderOptions.MaxFramesInFlight` too.

## Raw .h265 files

`HevcFormat` reads raw Annex B streams (`.h265`, `.265` and `.hevc`), as encoders and `ffmpeg -f hevc` write them. Such a
stream has no timestamps, so frames are timed by the stream's VUI frame rate, or 25 frames a second, unless `FrameRate` is
set. Seeking goes back to the IRAP picture before the target.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoHevc.cs#raw)]

`MediaFile.Remux` copies such a file, or the HEVC of a transport stream, into MP4, QuickTime or Matroska without decoding: the
writers build the hvcC record from the video, sequence and picture parameter sets and store each access unit length-prefixed
(see [MPEG transport streams](mpeg-ts.md#copying-into-mp4-quicktime-and-matroska)). Register the format with `WithHevc()` first.

## Encoding

`HevcCodec.Instance` encodes through `VideoWriter` (or `CreateEncoder` for packets): 4:2:0 progressive frames with an even
width and height, in the Main profile for 8-bit frames and Main 10 for 16-bit planes (other frames are converted). `Quality`
(0 to 100, default 60, on the H.264 encoder's scale: QP 51 - 0.56 × quality) and `Effort` (0 to 10, default 4) work as for
Egami's other encoders. `HevcEncoderOptions` (`VideoWriterOptions.Hevc`, `VideoEncoderOptions.Hevc`) holds the HEVC settings,
each with a default that suits most uses:

- `Profile`: Main or Main 10, by default from the first frame. 8-bit frames coded as Main 10 keep their values.
- `Level`: by default the lowest Main tier level that the frame size, rate and bitrate fit; a stream that does not fit the
  level given is refused when the encoder is made.
- `MinQuantizer` and `MaxQuantizer`: the QP range rate control may use.
- `AdaptiveQuantization` (on): busy areas are coded coarser and flat ones finer, which looks better at the same size but
  lowers PSNR; letterbox bars and blank areas are left out of the picture's mean. Turn it off to measure PSNR.
- `BFrames`: the most B-frames between two reference frames, 3 by default (none at effort 0).
- `AnnexB`: start-code packets with the parameter sets in every keyframe, for raw `.h265` files, MPEG-TS and RTP. By default
  packets are length-prefixed with the parameter sets in the track's hvcC record, which MP4 and MOV write as an hvc1 sample
  entry (the one Apple players need) and Matroska as its codec private data.

Keyframes are IDR pictures, every 10 seconds unless `KeyframeInterval` is set, and at scene cuts unless `SceneCutKeyframes` is
off. P pictures predict from up to three earlier pictures at effort 4 (one at 0 and 1, two at 2 and 3, four from 7), with
motion search to a quarter sample, merge and skip modes, and intra blocks where they pay. B pictures predict from both sides
and take fewer bits; they need `LatencyMode.Quality` (the default), because they are coded out of order and packets carry
decode timestamps. A run of two or three B pictures is a pyramid whose middle picture the others predict from.
`LatencyMode.Realtime` turns B pictures and the lookahead off, so each packet comes out as soon as its frame goes in.

Rate control works as for the H.264 encoder: constant quality (the default), a fixed `Quantizer`, an average `Bitrate` (one
pass, or two with `FirstPassStats`) and `RateControlMode.ConstantBitrate` with a buffer model, whose bitrate and buffer the
level chosen then fits too. From effort 5 a block tree codes the blocks later pictures predict from finer. A frame's `Hdr`
metadata goes into every IDR access unit as mastering display and content light level SEI messages, and MP4 writes it into
mdcv and clli boxes as well.

Each picture's CTB rows are wavefront substreams coded in parallel on `EgamiContext.MaxParallelism` threads, and the
lookahead's analysis runs as a wavefront too; the stream is the same on any number of threads. Every picture decodes in
Egami's decoder, FFmpeg's and the reference decoder HM to the encoder's own reconstruction, sample for sample.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoHevc.cs#encode)]

### Compression and speed

The encoder is measured against x265 3.6's medium preset on four Xiph test clips (crowd_run, ducks_take_off, park_joy and
old_town_cross at 720p, 50 frames a second, 60 frames), both tuned for PSNR. At effort 4 it needs 2.3 % fewer bits than x265
medium for the same PSNR on average (from 8.0 % fewer on old_town_cross to 1.2 % more on park_joy), and with adaptive
quantization on, as both encoders default to, 3.1 % fewer for the same SSIM. At effort 6 it needs 13.1 % fewer for the same
PSNR, and at effort 10 16.9 %. Against Egami's own H.264 encoder at effort 4 it saves about 12 % of the bits on average
(x265 medium saves 10.3 % on the same clips). It is slower: on one thread, with x265 at the CRF that gives the same PSNR-Y and no adaptive quantization,
effort 4 took 1.8 times x265 medium's CPU cycles a frame at quality 50 (1.3 to 2.6 by clip) and 2.2 times at quality 34
(1.9 to 3.0), and 2.8 and 3.1 times its instructions, on a quiet machine. Cycles vary by up to a third between runs on a busy
machine.

#### Speed by effort

Effort trades time for size. BD-rate is against x265 medium on the same four clips over four qualities and 60 frames, on
PSNR-Y (adaptive quantization off) and on SSIM-Y (on): the mean of the clips and, for PSNR, the worst clip. Work is the encoder's
instructions a frame at one thread against effort 4's (quality 50, the first 10 frames of the four clips). Cycles are the
encoder's CPU cycles a frame at one thread against x265 medium's at the same PSNR-Y, at quality 50 and 34 (the mean of the
clips; one run each from effort 5, three before).

| Effort | BD-rate PSNR (mean) | PSNR (worst clip) | BD-rate SSIM (mean) | Work | Cycles vs x265 |
|---:|---:|---:|---:|---:|---:|
| 0 | +108.9 % | +188.7 % | +81.1 % | 0.45 × | 0.9 / 1.0 |
| 1 | +9.0 % | +17.3 % | +4.7 % | 0.58 × | 1.1 / 1.4 |
| 2 | +3.6 % | +9.3 % | +1.4 % | 0.69 × | 1.3 / 1.5 |
| 3 | −1.1 % | +1.9 % | −2.1 % | 0.84 × | 1.6 / 1.8 |
| 4 (default) | −2.3 % | +1.2 % | −3.1 % | 1 | 1.8 / 2.2 |
| 5 | −10.6 % | −1.3 % | −15.3 % | 1.8 × | 3.0 / 3.8 |
| 6 | −13.1 % | −5.7 % | −17.2 % | 2.9 × | 4.7 / 5.7 |
| 7 | −14.5 % | −6.1 % | −18.2 % | 4.5 × | 8.8 / 13 |
| 8 | −15.0 % | −6.4 % | −18.7 % | 5.7 × | 10 / 14 |
| 9 | −16.1 % | −8.9 % | −19.2 % | 10.8 × | 20 / 30 |
| 10 | −16.9 % | −9.4 % | −20.1 % | 12.9 × | 24 / 35 |

What each effort adds:

- **0**: 16x16 and 32x32 coding units, one reference, two merge candidates, no B pictures, motion to half samples only and no SAO.
- **1**: B pictures (three between P pictures, in a pyramid), quarter-sample motion, two references, three merge candidates,
  inter coding units from 16x16 to 64x64, a CTB's units split at least as deep as the co-located ones in the references (to
  effort 6), and the intra search's 8x8 and NxN units with RDOQ and transform skip.
- **2**: inter transform tree splits.
- **3**: 8x8 inter coding units.
- **4** (default): three references, a wider search range, the second candidate coded when it is within 1.25 times the
  best, and in the intra search the most probable mode candidates and 64x64 units only without the adaptive quantizer.
- **5**: Nx2N and 2NxN partitions, the block tree, square sub-sample search, and no early skip: a skipped coding unit is
  still split.
- **6**: RDOQ on every trial, not only on the coding kept.
- **7**: four references, every split tried, at any depth, the halves tried wherever the unit is and searched from every
  start, and the second candidate coded within 2 times the best.
- **8**: asymmetric partitions (2NxnU, 2NxnD, nLx2N and nRx2N), tried where a half or a 2Nx2N unit with a residual is the best
  so far, each part's search started from the motion of the half on its side.
- **9**: effort 7 with intra searched in full in P and B pictures, without the asymmetric partitions.
- **10**: effort 9 with all four asymmetric partitions tried wherever the unit is, and effort 9's intra search.

tools/video/time-hevc-encoder.py and check-hevc-encoder.py in the repository repeat these measurements, and egami-compare's
video/native/hevc-encode-gate.py runs them as release gates.

## Recipes

Short answers to common tasks in this area. Each one compiles and runs in Egami's test run.

### Re-encode an H.264 video as HEVC

[!code-csharp[](../../../tests/Egami.DocSamples/VideoHevc.cs#cookbook-hevc-from-h264)]

The decoder's 4:2:0 planes go to the encoder as they are, without a trip through RGB. Audio tracks are not copied here; see
[Video](video.md) for muxing.

### Make an HDR10 video

[!code-csharp[](../../../tests/Egami.DocSamples/VideoHevc.cs#cookbook-hevc-hdr10)]

16-bit planes holding 10 bits pick Main 10. The PQ transfer and BT.2020 primaries come from the frame's colour code points.

### Send a live stream as raw .h265

[!code-csharp[](../../../tests/Egami.DocSamples/VideoHevc.cs#cookbook-hevc-live)]

Annex B packets can be written back to back; any HEVC decoder, and `HevcFormat`, reads the file.

## Patents

HEVC is covered by patents. Egami's authors grant no patent rights and are not lawyers. Whether you need a patent licence
depends on your country and on how you use and distribute this package; commercial products may need one from the HEVC patent
pools or holders. Egami.Video does not depend on this package.
