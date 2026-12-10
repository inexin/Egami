# Transcoding pipelines

A service that turns uploaded videos into web renditions reads each upload once and writes several things from it: the video at
two or three sizes, the sound copied as it is, and a poster image. This page builds that pipeline from Egami.Video's parts, for
streams such as cloud blobs, with no local copy of the input or the outputs.

## In one call

`MediaFile.Transcode` with a list of outputs runs the whole job:

[!code-csharp[](../../../tests/Egami.DocSamples/VideoPipelines.cs#video-transcode-outputs)]

- **One decode.** The input is demuxed once and its video decoded once. Each frame is tone mapped and turned at most once and
  scaled on the planes once per distinct size (`YuvRaster.FitSize` and `ResizeTo`), then handed to every output. For SDR input
  that is not turned, it writes the same bytes as the loop below.
- **Outputs.** `TranscodeOutput.Video` writes a container with a `VideoWriterOptions` codec. `MaxWidth` and `MaxHeight` bound the
  picture as shown, never enlarging it, and both sides are even (`DivisibleBy`). `TranscodeOutput.Still` saves the first frame
  at or after a time as an image, such as a poster; past the end of the video it saves the last frame. Leave
  `VideoWriterOptions.FrameRate` unset: the frames keep the source's timestamps, and setting it throws `ArgumentException`.
- **Audio.** `TranscodeAudio.BrowserSafe`, the default, copies the audio where the container's browsers play it: AAC and MP3 in
  MP4 and QuickTime, Opus and Vorbis in WebM. Other audio is decoded once and encoded once, AAC for MP4 and Opus for WebM, and
  the packets go to every output that needs them. `Copy`, `Encode` (with `TranscodeOptions.AudioCodec`) and `Drop` are the
  other choices.
- **Turned video.** With `TranscodeOrientation.Flag`, the default, MP4 and QuickTime outputs keep the frames as stored and write
  the source's display matrix (`VideoWriterOptions.Orientation`). Other containers and stills get the frames turned upright with
  `YuvRaster.AutoOrient`. `Upright` turns them for every output.
- **HDR.** PQ and HLG frames are tone mapped to 8-bit SDR BT.709 with `YuvRaster.ToneMap` (BT.2390), once for all outputs.
  `ToneMapHdr = false` keeps them for a codec that takes 10 bits.
- **The result.** `TranscodeResult` holds a `TranscodeOutputResult` per output, with its `TranscodeOutputKind`, coded size, frames, packets, bytes written, orientation and written tracks.
  `TranscodeOptions.Progress` gets one `MediaProgress` stream for the whole job.
- **Cancellation.** The token stops the job between packets and inside the encoders. Every stream is then closed as its
  `LeaveOpen` says, and the outputs are left unfinished.

`MediaFile.TranscodeAsync` opens the input as `VideoReader.OpenAsync` does, reading only its headers asynchronously, and then
runs the job on the thread pool:

[!code-csharp[](../../../tests/Egami.DocSamples/VideoPipelines.cs#video-transcode-outputs-async)]

The rest of this page builds the same pipeline from the parts, for jobs the call does not cover.

## The whole pipeline

[!code-csharp[](../../../tests/Egami.DocSamples/VideoPipelines.cs#video-pipeline)]

The steps:

- `MediaFile.OpenDemuxer(Stream)` reads packets from the input, forwards only. A cloud blob's read stream (`OpenRead`) can
  seek, but a stream that cannot works too, except an MP4 file whose moov comes after the media.
- `VideoCodecs.CreateDecoder` decodes the video track. H.264 and HEVC need their packages, registered with `WithH264()` and
  `WithHevc()`; VP8, VP9, AV1 and Motion JPEG need nothing.
- `YuvRaster.ResizeTo` scales each decoded frame's planes into a raster made once per size, with no RGB conversion (see
  [Planar YUV](planar-yuv.md#crop-and-resize)). H.264 needs an even width and height, so the sample computes the height from
  the shown aspect ratio and rounds it to an even number.
- `VideoWriter.Create(Stream, "mp4", ...)` with `H264Codec.Instance` encodes each size. `Quality` 54 is about x264's CRF 21
  (see [H.264](h264.md#quality-and-x264-crf)).
- `OtherTracks` declares the source's audio track in each output, renumbered as 1, and `WritePacket` copies its packets, with
  `TrackNumber` set to match. A writer opens its file at the first frame, which sets the picture size; packets written before it
  are copied and held by the writer until then.
- The poster is the first frame converted with `ToRaster<Rgb8>()` and saved with `Raster.Save(Stream, "png")`.
- Each decoded frame feeds both writers. `WriteFrame` copies the frame into the encoder's own picture before it returns, so the
  same frame, or the same reused raster, can go to any number of writers; dispose the frame after the last `WriteFrame`.
- Progress is the last frame's timestamp over `MediaInfo.Duration`, reported by hand, since only `MediaFile`'s jobs report
  `MediaProgress`.
- `VideoWriterOptions.CancellationToken` stops the H.264 encoder within a row of blocks; the read loop checks it between
  packets. A cancelled writer leaves its output unfinished.

The MP4 format is registered as `new Mp4Format { NonSeekable = Mp4NonSeekableLayout.TempFile }`. An upload stream cannot seek
and read back, so by default Egami writes fragmented MP4 there, with an mp4-fragmented warning (see
[Streaming MP4](streaming-mp4.md#forward-only-streams)). `TempFile` writes flat MP4 with moov first (fast start), which
progressive playback in Safari and some older players wants; the media waits in a temporary file meanwhile.

## Why not VideoReader

`VideoReader` decodes one video track and skips every other packet, so the sound would need a second pass over the input. One
pass over one stream needs the demuxer and decoder loop above, or `MediaFile.Transcode` with outputs. `MediaFile.Transcode`
with a single output stream encodes the audio again and copies the video, so it does not resize or re-encode video.

## Turned and HDR video

Phone videos are often stored sideways, with a display matrix that says how to turn them: `MediaFile.Probe` gives it as
`VideoTrackInfo.Orientation`, and `Width` and `Height` are the coded size, before turning. `VideoReaderOptions.AutoOrient` turns
only the RGB frames of `VideoReader.ReadFrames<TPixel>`; YUV frames, and frames from a decoder you drive yourself, come out as
coded. The loop above turns such frames upright: it sets the raster's EXIF orientation from the track and applies
`AutoOrient`, as `VideoReader` does. `VideoWriterOptions.Orientation` writes the source's display matrix into MP4 and QuickTime
instead, and `YuvRaster.AutoOrient` turns the planes with no RGB step; `MediaFile.Transcode` does one or the other.

A 10-bit HDR frame (PQ or HLG) written straight to H.264 is converted to 8-bit SDR without tone mapping, so it looks washed out.
`YuvVideoFrame.ToRaster<Rgb8>(ColorProfile.Srgb)` tone maps it (BT.2390 by default, see
[HDR](video.md#hdr)). The sample takes one RGB step for such frames, and for turned ones: convert, turn, then scale. 8-bit SDR
frames that need no turning stay in YUV. `YuvRaster.ToneMap` does the same tone mapping on the planes, several times faster
(see [Planar YUV](planar-yuv.md#hdr-to-sdr)), and `MediaFile.Transcode` uses it.

## Timestamps and frame rate

`WriteFrame(raster, timestamp)` keeps each frame's own timestamp, rescaled to a clock of 1/`FrameRate` and rounded to the
nearest tick, so variable frame rate video does not drift: a frame is at most half a tick off. Two frames that round to the same
tick are both written with the same timestamp, and the second is shown for no time. Set `FrameRate` to the source's nominal
rate or higher, such as 60 for phone video that varies up to 60 frames a second.

## Audio in MP4

MP4 holds AAC, MP3, Opus, FLAC, ALAC, AC-3, E-AC-3, Vorbis and PCM, so most sources' audio copies as it is; AAC plays
everywhere. A track MP4 cannot hold throws `NotSupportedException` at the first `WriteFrame`, where the writer opens the file.
To change the codec instead, decode the audio and encode it with `VideoWriterOptions.AudioCodec = AudioCodecs.Aac` and
`WriteAudio` (see [Encoding AAC](aac-encoding.md)).

## Memory and temporary files

- An H.264, HEVC, VP8, VP9 or AV1 encoder in `LatencyMode.Quality`, the default, looks 25 frames ahead (AV1 with `Pyramid`, the default, 40) and holds them as 8-bit
  4:2:0 copies: about 3 MB a frame at 1080p, so roughly 80 MB a 1080p writer, plus the few pictures it predicts from. HEVC
  Main 10 from frames other than 8-bit 4:2:0 planes keeps a 10-bit copy of each as well.
  `Lookahead` holds fewer, 0 to 25, and `LatencyMode.Realtime` holds none, at a cost in compression.
- An MP4 written with `TempFile` keeps its media in a temporary file and only the index in memory. AIFF and CAF written to a
  stream that cannot seek use a temporary file in the same way. The file is made in `Path.GetTempPath()` (`TMPDIR` on Linux and
  macOS, `TEMP` on Windows), or in the folder `MediaContext.WithTempDirectory` sets for the job, grows to the size of the
  encoded media, and is deleted when it is closed.
- `MediaFile.ProbeAsync(Stream)` and `VideoReader.OpenAsync(Stream)` read only the headers of a stream that is not a
  `FileStream` or `MemoryStream`, asynchronously (see [Video](video.md)), so a large cloud input is not held in memory; the
  frames are then read from the stream as they are decoded. A forward-only MP4 with its moov after its media is the exception:
  it is read whole into memory.
