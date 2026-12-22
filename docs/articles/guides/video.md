# Video

Egami.Video reads and writes video with Egami rasters as frames, so resizing, color and drawing from Egami work on video with
no copying. It is fully managed and ships only royalty-free codecs:

- Containers: WebM and Matroska, AVI (with OpenDML for files over 1 GB), IVF and YUV4MPEG2, read and written, and headerless raw
  frames.
- Codecs: AV1 (8, 10 and 12 bit, 4:0:0 to 4:4:4, film grain, equal to libaom frame for frame), VP9 (all four profiles, 8,
  10 and 12 bit, equal to libvpx frame for frame), VP8 (with WebM alpha) and Motion JPEG decode; VP8 (see
  [Encoding video](video-encoding.md)), Motion JPEG and uncompressed encode. Audio codecs such as FLAC, Opus, ALAC and AC-3
  (see [Audio](audio.md)); other tracks are copied through untouched. H.264 decodes with the opt-in Egami.Video.H264
  package (see [H.264](h264.md)).

## Probing a file

`MediaFile.Probe` reads the headers and returns a `MediaInfo`: the container's `FormatName`, the `Duration`, and the
`Tracks`. A `TrackInfo` gives a track's `Number`, `Kind` (a `TrackKind`) and `CodecId` (see `CodecIds`); a `VideoTrackInfo`
adds its size, bit depth, chroma format, `FieldOrder`, frame rate, color and HDR metadata, and an `AudioTrackInfo` its sample
rate and channels. `MediaMetadata` holds the tags, the chapters (`ChapterInfo`) and the attachments (`AttachmentInfo`).

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-probe)]

## Reading frames

`VideoReader` opens a file and decodes its first video track. `ReadFrames<TPixel>` gives `VideoFrame<TPixel>` frames of RGB
pixels, each with its timestamp, duration and color; dispose each frame when done with it.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-read)]

`VideoReader.Open(Stream)` and `MediaFile.Probe(Stream)` read a stream that cannot seek too, forwards only; `Seek` needs one
that can. `VideoReader.OpenAsync(Stream)` and `MediaFile.ProbeAsync(Stream)` first copy a stream that is not a `FileStream` or
`MemoryStream` whole into memory, so for a large cloud input run the synchronous forms with `Task.Run` instead.

`ReadFrame` and `ReadFrames` without a pixel type give a `YuvVideoFrame`: the codec's own planes as a `YuvRaster`, at the
stream's subsampling and bit depth, with no conversion. Both kinds of frame are a `VideoFrame`, which is what encoders and
writers take.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-planes)]

`VideoReaderOptions` picks the track, the codec's `VideoDecoderOptions` (such as `DecodeAlpha` for WebM alpha), and what a
broken frame does, as a `DecodeErrorMode`: `Skip` (the default) reports it and drops frames up to the next keyframe, `Conceal`
repeats the last good frame, and `Throw` throws.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-options)]

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-open-async)]

`VideoReader.OpenAsync` and `MediaFile.ProbeAsync` take any stream. A `FileStream` or `MemoryStream` is opened on the thread
pool. Any other stream, such as an upload or a network response, has its headers read asynchronously and only as far as
detection, the headers and the first frame need, so no thread blocks on the network while it opens and a large file is not held
in memory. On a seekable stream only those ranges are read, even when an MP4's moov follows its media. A forward-only stream is
read up to the end of its headers, plus up to a few MB fetched ahead. After the open, `ReadFrame` and `ReadFrames` read the
frames from the stream on their own thread, as the synchronous `Open` does.

A forward-only MP4 whose moov follows its media cannot be read without seeking, so it is read whole into memory first, as
every stream was before Egami.Video 1.4. To read any stream whole before decoding, copy it into a `MemoryStream` or a
temporary file yourself and open that.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-open-async-stream)]

## Seeking

`Seek` takes a `MediaTime` and lands on the frame shown at that time, decoding from the keyframe before it; it is exact over
VP9's hidden and show-existing frames too. `SeekMode.Keyframe` stops at the keyframe instead, which is faster.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-seek)]

## Writing a clip

`VideoWriter` encodes images or frames into a file or stream; `VideoWriterOptions` sets the codec, the frame rate (a
`Rational`), the quality, the chroma format, the metadata and other tracks to copy in. `WritePacket` writes the packets of
those other tracks, such as sound copied from a source; the file starts at the first frame, so packets written before it are
copied and held until then. The picture size comes from the first frame: a later frame of another size throws
`ArgumentException`, and H.264 and HEVC need an even width and height. To scale decoded frames to one size without converting
them to RGB, use `YuvRaster.Resize` or `ResizeTo` (see [Planar YUV](planar-yuv.md#crop-and-resize)). `WriteFrame` copies the
frame into the encoder before it returns, so one decoded frame can go to several writers; dispose it after the last.
[Transcoding pipelines](transcoding-pipelines.md) puts these together.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-write)]

## Remuxing

`MediaFile.Remux` copies a file's packets into another container without decoding. For more control, an `IDemuxer` reads
`EncodedPacket`s (data, timestamps, the keyframe flag and `PacketAddition`s such as WebM alpha) and an `IMuxer` writes them.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-remux)]

`ReadPacketAsync` and `SeekAsync` read the same packets without blocking a thread on the stream: a server reading many files or
network streams at once holds no thread per file while it waits. MP4 and QuickTime fetch each packet's exact bytes from their
sample tables; the other containers read ahead by `MediaContext.ReadAheadBytes`, 1 MiB by default. A packet larger than that
window is finished with a blocking read and recorded as an `egami.blocking_read` event (see [diagnostics](../diagnostics.md)).
A cancelled `ReadPacketAsync` gives the same packet when called again.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-read-packets-async)]

For a source with high latency, a larger window covers more packets per read:

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-read-ahead)]

`WritePacketAsync` and `FinishAsync` write the same bytes as `WritePacket` and `Finish` without blocking a thread on the output.
A muxer writes each packet into memory and awaits the output's `WriteAsync`; the sizes, durations and indexes it fills in
afterwards are written by `FinishAsync`, so until then the output is written forward only. MP4 and QuickTime with moov first
move the media forward with `ReadAsync` and `WriteAsync`, or copy it from their temporary file with `CopyToAsync`.
`Mp4SegmentWriter` and `HlsPackager` write each segment and playlist to the stream their `open` function returns the same way.
A call that fails or is cancelled after it started writing leaves the output part-written, and the muxer refuses further
packets; disposing it then only releases it.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-write-packets-async)]

## Trimming

`MediaFile.Trim` cuts the part of a file from a start up to an end into a new file whose timestamps start at 0. The cut's first
frame is the first at or after the start, and it ends after the last frame that starts before the end; a time within half a
tick of a frame, such as the millisecond Matroska keeps, counts as that frame's. `TrimMode` says what happens when the start
falls between keyframes:

- `TrimMode.Smart`, the default, is frame-exact and encodes as little as it can. It decodes from the keyframe before the start
  and encodes the frames from the start up to the next keyframe again, as a new group that starts with a keyframe; every
  packet from that keyframe on is copied byte for byte. The new group matches the stream (codec, profile, size, bit depth,
  chroma format and color, and for AV1 the sequence header byte for byte, as MP4 and Matroska keep it in the track header) and
  is coded at the average quantizer of the packets it replaces, so the quality does not jump. A start on a keyframe, and Motion
  JPEG or uncompressed video, are a plain copy.
- `TrimMode.Keyframe` decodes nothing: the cut starts at the keyframe at or before the start, as `ffmpeg -ss -c copy` does.
- `TrimMode.Reencode` encodes every frame of the cut again, with the same codec at the source's quantizer.

The end needs no encoding: VP8, VP9 and AV1 decode in packet order and code a hidden frame before the frames that show it, so
the cut keeps every packet up to the one that shows its last frame and drops a hidden frame after it that nothing shows.

Smart cut falls back where it must and says so in a `MediaWarning`, in `TrimResult.Warnings` and through
`MediaContext.Warnings`: a codec smart cut cannot match (H.264, HEVC) starts at the keyframe (`trim-keyframe`), as do
frames that change size, and a stream the encoder cannot match (a VP8 version other than 0, 4:4:0 or monochrome AV1, an AV1
sequence header with frame ids or a decoder model) is encoded again whole (`trim-reencode`). `TrimResult` tells where the cut
starts in the input, how many frames it holds and how many were encoded again.

Audio and subtitles are copied. Audio is cut at the sample where the format can say so: PCM by slicing its packets, MP4 by its
edit list, and Opus in Matroska and WebM by CodecDelay (with 80 ms of pre-roll) and DiscardPadding. Other audio is cut at the
packet whose middle is nearest (`trim-audio-packet`). Subtitle cues shown across the cut are clipped to it, and so are
chapters; tags and attachments are kept. A seekable input is read from a few seconds before the start. Trim takes a
`Stream` in and out, progress and a token as the other jobs do.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoTrim.cs#video-trim)]

[!code-csharp[](../../../tests/Egami.DocSamples/VideoTrim.cs#video-trim-streams)]

On the command line, `egami-video trim --smart` cuts this way, and `segment --scenes --exact` starts every part on its scene.

## Progress, cancellation and streams

`MediaFile.Remux` and `MediaFile.Transcode` take an `IProgress<MediaProgress>` and a `CancellationToken` as their last
parameters. A `MediaProgress` report carries the position, the duration, a 0 to 1 `Fraction`, frames, packets, bytes read and
written, the elapsed time and the speed (media seconds per second, like FFmpeg's `speed=`). Reports come once the output is
open, then at most every 250 ms, then once more with `IsFinal` set and `Fraction` 1. The fraction comes from the time when the
input has a duration, else from the bytes read over the input's length, else it is `null`; it never goes backwards. The
handler runs on the job's thread; `Progress<T>` moves it to the UI thread. If the handler throws, the job stops with that
exception. Without a handler, nothing is built or timed.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-progress)]

The token is checked before each packet. A cancelled job throws `OperationCanceledException` and does not finish the
output: a file the job created is deleted, and a stream you passed in keeps what was written so far.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-cancel)]

Both jobs also take a `Stream` in and a `Stream` out, with the output container named, so they can read from and write to
cloud storage without a local copy. The input may be non-seekable; only MP4 files with moov after the media need a seekable
one. Matroska, WebM, IVF and YUV4MPEG2 write to a non-seekable stream as they go, and AVI needs a seekable stream
(`NotSupportedException` otherwise). MP4 is written fragmented there, with an mp4-fragmented warning; for flat MP4 with moov
first (fast start), as progressive playback in Safari wants, register `new Mp4Format { NonSeekable = Mp4NonSeekableLayout.TempFile }`
with `MediaContext.WithContainer`, which keeps the media in a temporary file until the end (see
[Streaming MP4](streaming-mp4.md#forward-only-streams)); `MediaContext.WithTempDirectory` picks the folder for it. `leaveOpen`
keeps both streams open.
The jobs are synchronous and block a thread while the network is slow; run them with `Task.Run` to keep a UI responsive.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-streams)]

## Deinterlacing

Broadcast and camcorder video is often interlaced: each frame holds two fields, the even lines and the odd lines, shown a
field apart in time. `Deinterlacer` turns such frames into progressive ones: each frame it hands out keeps one field's lines
and makes the other's. `DeinterlaceMode.Adaptive`, the default, keeps the other field's lines where the picture holds still,
so fine detail stays sharp, and where it moves guesses each missing pixel along the edge through it, held within what the
fields before and after allow, as the published yadif method does. `DeinterlaceMode.Bob` guesses from the kept field alone:
it never combs, but halves the vertical detail of still parts.

`DeinterlaceRate.Frame`, the default, gives one frame per frame from the first field in time, so 50i becomes 25p;
`DeinterlaceRate.Field` gives one per field, at twice the rate and half the duration each, so motion stays as smooth as it was
shot. `DeinterlaceFrames.Flagged`, the default, deinterlaces the frames that say they are interlaced (H.264 flags each frame;
for other codecs the track's field order counts) and passes the rest unchanged; `All` deinterlaces every frame. The field
order comes from the frame, then the track, then top field first; `DeinterlacerOptions.FieldOrder` overrides it.

The deinterlacer is an `IVideoFilter`: frames go in with `Send` and come out with `TryReceive`, like a decoder, and it holds one
frame back to look at the next, so call `Flush` at the end. It works on the decoder's planes: 8 to 16 bits, any chroma format,
with alpha, each plane on its own lines, so a 4:2:0 field keeps its own chroma rows. On one thread it deinterlaces a 1080i
frame in about 3.3 ms, and it allocates no pixel memory per frame once running.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoFilters.cs#deinterlace)]

An edit deinterlaces a clip with `Clip.Deinterlace`, which is off by default; see [Video editing](video-editing.md).

## Codecs by hand

`VideoCodecs` finds the codec for a track and creates an `IVideoDecoder`: send packets, receive frames. `VideoCodecs.CreateDecoder<TPixel>`
gives an `IVideoDecoder<TPixel>` that hands out RGB frames.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-decode)]

Each codec is a `VideoCodec`: `Av1Codec`, `Vp9Codec`, `Vp8Codec`, `Ffv1Codec`, `MotionJpegCodec` and `RawVideoCodec`.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-codecs)]

An `IVideoEncoder` takes frames and gives packets, with `VideoEncoderOptions` for the size, frame rate and quality.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-encode)]

`CodecHeaders.Describe` lists a packet's header fields as `CodecHeaderField`s under the codec's own names, for VP8, VP9, AV1,
FFV1 and Motion JPEG.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-headers)]

## AV1

`Av1Codec` decodes AV1 from WebM, Matroska, MP4 and IVF with Egami's AV1 decoder: every profile, 8, 10 and 12 bit, 4:0:0, 4:2:0,
4:2:2 and 4:4:4, film grain, scaled references and scalable streams. Every frame equals libaom's. A packet is a temporal unit;
hidden frames give no frame, and a frame shown later with show_existing_frame comes out then. Frames come out at their own size,
8-bit planes for 8-bit streams and 16-bit planes above, 4:0:0 for monochrome.

- The color comes from the sequence header; the container's fills only what the header leaves unspecified. HDR metadata OBUs
  give the frames' `Hdr` and `Hdr10Plus` (see [HDR](#hdr)).
- `VideoDecoderOptions.ApplyFilmGrain = false` gives the frames as coded, without the film grain the stream asks for.
- A keyframe is a temporal unit that starts with a shown key frame. A forward key frame, hidden and shown later, is not one, as
  FFmpeg flags them too. When a container's keyframe flag disagrees, the stream wins and `Av1.KeyframeFlagMismatch` is reported.
- A track's av1C (its `CodecPrivate`) gives the sequence header when the first unit has none. The IVF reader builds av1C from the
  first sequence header, and so does the Matroska writer for a track that has none, so IVF files remux to WebM, Matroska and MP4.
- Seeking decodes from the shown key frame at or before the time, so exact seeks give the frame decoding from the start gives.
- Broken data follows `VideoReaderOptions.Errors`: `Skip` (the default) reports `Av1.CorruptFrame`, or `Av1.MissingReference` for
  a unit that needs frames from before the first key frame, and resumes at the next shown key frame; `Conceal` repeats the last
  good frame in between.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-av1)]

Raw AV1 streams are containers of their own: `Av1ObuFormat` reads and writes low-overhead OBU files (.obu, as aomenc `--obu`
writes and aomdec and dav1d read), and `Av1AnnexBFormat` the length-delimited files of the specification's Annex B (as the
conformance streams and aomenc `--annexb=1` write). Both are detected from their first bytes; neither has timestamps, so frames are
timed at the format's `FrameRate`, 30 a second unless you register one with another rate. Reading a file and writing it back gives
the same bytes, and IVF, WebM, Matroska and MP4 tracks write to them.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-av1-raw)]

`Av1Packets` splits a temporal unit into its frames and merges them back, and builds the av1C record from a sequence header.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-av1-packets)]

`CodecHeaders.Describe` lists an AV1 packet's OBUs, its sequence header and metadata fields, and the start of each frame header
(up to `error_resilient_mode`). The rest of a frame header depends on the frames before it, so a `CodecHeaderReader` reads a track's
packets in order, decoding them, and lists each frame header whole.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-av1-headers)]

## FFV1

`Ffv1Codec` decodes FFV1, the lossless codec archives use (RFC 9043), from Matroska (`V_FFV1`) and AVI (FourCC `FFV1`):
versions 0, 1 and 3, Golomb-Rice and the range coder, YCbCr 4:2:0, 4:2:2, 4:4:4, 4:1:1, 4:1:0 and gray, RGB, each with or
without alpha, at 8 to 16 bits. Every frame equals FFmpeg's sample for sample.

- Frames keep their planes: 8-bit planes, or 16-bit planes holding 10, 12 or 16 bits. Depths 9, 11, 13, 14 and 15 sit in the
  next of those with their samples shifted up, so nothing is lost; the track's `BitDepth` gives the source depth. RGB comes out
  as G, B and R planes tagged `YuvMatrix.Identity`, which `ToRaster` turns back into RGB exactly.
- A version 3 track's configuration record (its `CodecPrivate`) gives the depth and subsampling before any frame is decoded.
- Every slice CRC is checked. Broken data follows `VideoReaderOptions.Errors`: a damaged slice is reported as `Ffv1.SliceCrc`
  (or `Ffv1.CorruptFrame` when it cannot be read), a frame with no keyframe before it as `Ffv1.MissingReference` and a damaged
  configuration record as `Ffv1.ConfigCrc`. `Skip` drops the frame, `Conceal` shows the last good frame where the slice was.
- `CodecHeaders.Describe` lists the parameters, the keyframe flag and each slice's header and footer.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-ffv1)]

Slices decode in parallel up to `EgamiContext.MaxParallelism`, with the same frame at any thread count. Where a version 3 file's
frames have fewer slices than there are threads, its keyframes also decode several at once, each with its slices in parallel
on the threads left: an all-keyframe 1080p file with four slices decodes about 16 times as fast on 24 threads as on one. A
frame then comes out a few packets after it was sent, or at `Flush`, and damaged slices and broken frames are reported,
skipped or concealed in stream order, as on one thread. A non-keyframe waits for the frames before it, as it needs their
states. `VideoDecoderOptions.LowDelay` or a `MaxFramesInFlight` of 1 decodes each frame in `Send`; up to 16 frames, about
200 MB of them, are in flight otherwise.

`Ffv1Codec.Verify` checks a file's fixity without decoding pictures: the configuration record's CRC and every slice's, far faster
than a decode. The `Ffv1VerifyResult` says how many frames and slices it checked and lists each `Ffv1VerifyError`; a version 0 or 1
file, or one written without slice CRCs, has `HasSliceCrcs` false.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-ffv1-verify)]

Writing FFV1 is in [Encoding video](video-encoding.md#writing-ffv1); [Lossless archiving with FFV1](lossless-archiving.md) puts
writing, fixity checks and restores together.

## HDR

A frame's `Color` and `Hdr` carry its color code points and static HDR metadata. `YuvVideoFrame.ToRaster` with a target
`ColorProfile` converts through Egami's color pipeline and tone maps PQ and HLG to SDR. VP9 frames in WebM carry HDR10+
dynamic metadata as `Hdr10PlusMetadata`, with its `Hdr10PlusPercentile` distribution and `Hdr10PlusToneCurve`. AV1 frames take
`Hdr` from the stream's content light level and mastering display metadata OBUs (or the track's av1C), and `Hdr10Plus` from an
ITU-T T.35 metadata OBU.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-hdr)]

## Measuring quality

`VideoQuality` sums PSNR and SSIM over frames, plane by plane, as `PlaneScores`, and hashes frames the way libvpx's tests do.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-quality)]

## Scenes and analysis

`MediaAnalysis.Run` reads a file once and hands every frame to its detectors: the `SceneDetector` by default, and any
`IVideoDetector` or `IAudioDetector` you add. Each `Scene` has its first and last frame, its start and end time and how it
starts (`SceneStart`): at the first frame, at a cut, or inside a fade through black. `Cuts` lists each `SceneCut` and `Fades`
each fade out and fade in (`FadeKind`).

[!code-csharp[](../../../tests/Egami.DocSamples/VideoAnalysis.cs#analysis-run)]

`SceneOptions` picks the method and its threshold. `SceneMethod.Adaptive` weighs each frame's change against the frames
around it, so a fast pan is not taken for a cut; `Content` compares with the frames just before, as ffmpeg's scene score does;
`Histogram` compares luma histograms, which ignores motion inside a steady picture. A cut closer than `MinSceneLength` to the
last is dropped, and with `FlashMode.Merge` a flash that comes back to the picture before it is no scene. A frame counts as black
for fades when its mean luma is at or under `FadeLevel` (2 % of the range, so dark scenes keep their cuts). `KeepSeries` keeps
every frame's score.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoAnalysis.cs#analysis-scene-options)]

A detector of your own takes frames in time order, and the `SceneDetector` runs on its own too:

[!code-csharp[](../../../tests/Egami.DocSamples/VideoAnalysis.cs#analysis-detectors)]

[!code-csharp[](../../../tests/Egami.DocSamples/VideoAnalysis.cs#analysis-audio-detector)]

`SceneFrames.Read` seeks to the first, middle or last frame of each scene, for thumbnails or a shot list:

[!code-csharp[](../../../tests/Egami.DocSamples/VideoAnalysis.cs#analysis-scene-frames)]

`TestSources` makes pictures and sounds to test with: SMPTE color bars at their code values in any bit depth, a moving pattern
with a frame counter, solid colors, gradients, tones, white or pink noise (`NoiseColor`) and sweeps. `TestVideoFormat` and
`TestAudioFormat` set the size, rate and sample layout; `ColorBarsStyle` picks HD or SD bars.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoAnalysis.cs#analysis-test-sources)]

More detectors run in the same pass, each keeping ffmpeg's documented measure and defaults with thresholds as fractions of
the stream's range: `BlackDetector` (blackdetect) and `FreezeDetector` (freezedetect) return `DetectedRange`s,
`CropDetector` (cropdetect) a `CropReport` with the rectangle that keeps every frame's picture, `InterlaceDetector` (idet)
an `InterlaceReport` with field order counts, repeated fields and an `InterlaceVerdict` that spots 3:2 telecine, and
`DuplicateDetector` (mpdecimate's test) runs of repeated frames. Each takes its own options record (`BlackOptions`,
`FreezeOptions`, `CropOptions` with the runs of frames as `CropRun`s, `InterlaceOptions`, `DuplicateOptions`), and the black
detector keeps every frame's ratio as a `FrameValue` series on request.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoAnalysis.cs#analysis-video-detectors)]

`SignalMeter` reports what signalstats and colordetect do: the lowest, 10 %, mean, 90 % and highest code values of each plane
as `PlaneLevels`, saturation, the share of pixels outside broadcast range, the `SignalRange` the samples really use and the
`AlphaUse` of an alpha plane. With `Blur` and `Blockiness` on it also scores edge width and coding blocks, and `KeepSeries`
keeps a `SignalFrame` per frame.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoAnalysis.cs#analysis-signal)]

On the audio side, `SilenceDetector` finds silent stretches as silencedetect does, over all channels or each one, with its
`SilenceOptions`; `AudioLevelMeter` returns an `AudioLevelReport` with `ChannelLevels` for each channel and overall: peak,
RMS, DC offset, crest factor, clipped samples, noise floor, zero crossings and a 1 dB histogram, as volumedetect and astats
report them.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoAnalysis.cs#analysis-audio-detectors)]

`LoudnessMeter` measures loudness as ITU-R BS.1770 and EBU R 128 define it, at any rate from 8 to 384 kHz: momentary and
short-term loudness while audio comes in, and a `LoudnessReport` with the gated integrated loudness, the loudness range
(EBU Tech 3342) and the true peak. `LoudnessOptions` turns the true peak off or keeps a `LoudnessValue` every 100 ms.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoAnalysis.cs#analysis-loudness)]

`AudioPictures` draws audio as a `Raster<Rgba8>`, reading it once with constant memory however long it runs. `Waveform`
shows each column's min-to-max outline with the RMS level shaded inside, linear or in dB (`WaveformScale`), with the
channels together or stacked (`AudioPictureChannels`); `WaveformOptions` sets the size and colors. `Spectrogram` shows
frequency over time with a Hann-windowed FFT per column, on a linear or logarithmic `FrequencyScale`, colored by level from
`Floor` to `Ceiling` with magma or grayscale (`SpectrogramColors`); `SpectrogramOptions` sets the window length too. The
pictures carry no text: add axes and labels with Egami.Drawing.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoAnalysis.cs#analysis-pictures)]

`MediaAnalysis.Run`, `AudioPictures.Waveform` and `AudioPictures.Spectrogram` also take a `Stream`, with the same options, for
an upload or a download. A seekable stream is read from its position as a file would be. A stream that cannot seek is read
once: the analysis shares its video and audio packets out as they come and decodes up to `Start` instead of seeking, and the
pictures draw in the same pass when the container gives the duration, or else copy the stream to a temporary file on the
way (in `MediaContext.TempDirectory` when it is set), deleted after. The caller owns the stream; it is never disposed.

[!code-csharp[](../../../tests/Egami.DocSamples/VideoAnalysis.cs#analysis-stream)]

## Decoding on several threads

Where `EgamiContext.MaxParallelism` is above 1 (the processor count unless you set it), the H.264, HEVC, VP8, VP9, AV1 and FFV1
decoders use frame threads: they decode several frames at once on worker threads, each frame waiting only for the rows of its
reference frames it reads, and still split each frame's slices, tiles or rows over the threads left. The frames are the same,
bit for bit, at any number of threads. On a 24-thread PC 1080p decodes about 4 to 7 times faster than on one thread (FFV1 12 to 15 times)
([Benchmarks](../benchmarks.md#video-decoding-on-several-threads) has the numbers); single-tile VP9 and AV1 gain less, as each
frame's parse runs on the calling thread.

- **Memory.** Up to 16 frames are in flight, fewer at large sizes, so the extra frame buffers stay near 200 MB; with each
  decoder's own working memory, 1080p takes about 100 MB to 1 GB more at peak than on one thread, the most for HEVC and tiled
  AV1. `VideoDecoderOptions.MaxFramesInFlight` caps the frames in flight, and with them the memory.
- **Latency.** A frame comes out a few packets after it was sent. `VideoReader` handles this; with an `IVideoDecoder`, call
  `Flush` after the last packet to get the frames still decoding. `VideoDecoderOptions.LowDelay` decodes each frame before
  `Send` returns, for real-time playback and streaming, with threads used only inside a frame.
- **Errors.** Damage a worker finds is reported, raised, skipped or concealed in stream order, as on one thread: the frames
  before it come out first, and the same frames come out in `Skip` and `Conceal` mode at any thread count.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-threads)]

## Limits and warnings

A `MediaContext` holds the containers and codecs, the Egami context (memory, threads, safety limits), the `MediaLimits` for
files from outside (packet, header and index sizes, tracks, nesting) and a handler for `MediaWarning`s: what a reader
recovered from. VP9 decodes several frames at once on up to `MaxParallelism` threads, and tile columns and loop filter rows within each;
`VideoDecoderOptions.LowDelay` or a `MaxFramesInFlight` of 1 keeps it to one frame at a time.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-limits)]

## MP4 and QuickTime

`Mp4Format` reads .mp4, .m4v, .m4a and .mov files, flat or fragmented (CMAF and DASH segments, phone recordings), and writes
ISO MP4; a .mov output is written as QuickTime by `MovFormat` (see [QuickTime movies](quicktime.md)). QuickTime's compressed
movie headers are read, and [reference movies](quicktime.md#reference-movies) are followed when you say how. Every track is
read: AV1, VP9, VP8, Motion JPEG, Opus, FLAC, PCM and mov_text with their settings, and H.264, HEVC,
AAC or any other codec passed through, so a remux keeps them byte for byte. Opening a long file reads only its index. Writing
also takes MPEG-1 and MPEG-2 video (mp4v), AC-3 and E-AC-3, and H.264 and HEVC in Annex B form, which it makes length-prefixed
with an avcC or hvcC record (see [MPEG transport streams](mpeg-ts.md#copying-into-mp4-quicktime-and-matroska)).

- Classic QuickTime video decodes too: Animation (`rle `), Apple Video (`rpza`), Graphics (`smc `), Cinepak (`cvid`),
  Planar RGB (`8BPS`), PNG (`png `), Component Video (`yuv2`), Intel Raw (`YVU9`) and raw RGB at 1 to 32 bits, gray and
  indexed included (`VideoCodecs.QuickTime`). Frames are G, B and R planes (the identity matrix), with alpha at 32 bits
  where the codec has it; Component Video and Intel Raw keep their own 4:2:2 and 4:1:0 planes (BT.601, full range). The
  track stays `CodecIds.QuickTimeVideo` with its sample description, so a remux keeps it byte for byte. A delta frame changes the picture before it. A seek decodes from the sync sample before the time, but some files mark
  sync samples that are not (FFmpeg's Apple Video and Graphics encoders do): an exact seek then starts at an earlier frame
  that repaints the whole picture (Apple Video) or at the first frame (Graphics). `SeekMode.Keyframe` and cuts that copy
  packets trust the file's marks. Animation and PNG also encode, without loss (`VideoCodecs.QuickTimeAnimation`,
  `VideoCodecs.QuickTimePng`); see [QuickTime movies](quicktime.md).
- Edit lists are applied, as FFmpeg shows them: a delayed track starts later, and packets before the start are marked
  `EncodedPacket.IsDiscardable` (the reader decodes them and drops their frames). `new Mp4Format { IgnoreEditLists = true }`
  gives the media's own times.
- The display matrix is `VideoTrackInfo.Orientation`. Frames come out as coded; `VideoReaderOptions.AutoOrient` turns them.
  `VideoWriterOptions.Orientation` writes one, so a re-encoded phone video can stay sideways and still show upright; only MP4
  and QuickTime hold it, and other containers report an orientation-dropped warning.
- A timecode track gives `MediaInfo.Timecode`. Tags, cover art (as an attachment named cover.jpg or cover.png) and chapters
  (Nero chpl or a QuickTime chapter track) are read, and written back.
- `MovTextSample` reads and writes mov_text subtitles with their style runs (`MovTextStyle`: the characters each covers, `MovTextFace` bold, italic or underline, size and color).
- Writing puts moov before the media, so the file plays while it downloads. On a stream that can seek and read the media is
  moved forward at the end; on any other stream the file is written fragmented (see [Streaming MP4](streaming-mp4.md), which
  also covers HLS and DASH segments). `new Mp4Format { MoovAtEnd = true }` writes moov last, straight to a seekable stream. A
  .mov output is a QuickTime movie; name "MP4" to write a QuickTime file's tracks as MP4.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-mp4)]

Broken files are read up to the damage, with a warning through `MediaContext.Warnings`: `mp4-truncated` (the file was cut
off), `mp4-bad-track`, `mp4-bad-box` and `mp4-bad-fragment` (broken boxes, skipped), `mp4-sample-table` (tables that disagree),
`mp4-edit-list` (an edit list with several media edits or another rate, not applied), `mp4-sample-descriptions` (a track that
changes its sample description), `mp4-fragment-track` and `mp4-track-id`. Writers report `mp4-timestamps` (a packet decoding
before the one before it), `metadata-dropped`, and for fragmented files `mp4-fragmented` and `mp4-chapter-track`. A file whose moov follows its media needs a stream that can seek.

## Containers

Each container is a `ContainerFormat`: `MatroskaFormat` (WebM and Matroska), `Mp4Format` (MP4, and reading QuickTime), `MovFormat` (writing QuickTime), `AviFormat`,
`IvfFormat`, `Y4mFormat`, `Av1ObuFormat` and `Av1AnnexBFormat` for raw AV1, `MpegTsFormat` (reading MPEG transport streams; see
[MPEG transport streams](mpeg-ts.md)), `HlsFormat` (reading HLS playlists and their segments; see
[HTTP Live Streaming](hls.md)), and for audio `WavFormat` and `FlacFormat`.
`RawVideo` reads and writes headerless frames in a layout you give.

[!code-csharp[](../../../tests/Egami.DocSamples/Video.cs#video-containers)]
