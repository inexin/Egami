# Transcoding pipelines

A service that turns uploaded videos into web renditions reads each upload once and writes several things from it: the video at
two or three sizes, the sound copied as it is, and a poster image. This page builds that pipeline from Egami.Video's parts, for
streams such as cloud blobs, with no local copy of the input or the outputs.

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
  `TrackNumber` set to match. A writer opens its file at the first frame, which sets the picture size, and `WritePacket` throws
  before that, so the sample holds audio packets in a queue until the first frame is written.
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

## Why not VideoReader or MediaFile.Transcode

`VideoReader` decodes one video track and skips every other packet, so the sound would need a second pass over the input. One
pass over one stream needs the demuxer and decoder loop above. `MediaFile.Transcode` encodes the audio again and copies the
video, so it does not resize or re-encode video.

## Turned and HDR video

Phone videos are often stored sideways, with a display matrix that says how to turn them: `MediaFile.Probe` gives it as
`VideoTrackInfo.Orientation`, and `Width` and `Height` are the coded size, before turning. `VideoReaderOptions.AutoOrient` turns
only the RGB frames of `VideoReader.ReadFrames<TPixel>`; YUV frames, and frames from a decoder you drive yourself, come out as
coded. `VideoWriter` cannot write a rotation flag, so the sample turns such frames upright: it sets the raster's EXIF
orientation from the track and applies `AutoOrient`, as `VideoReader` does.

A 10-bit HDR frame (PQ or HLG) written straight to H.264 is converted to 8-bit SDR without tone mapping, so it looks washed out.
`YuvVideoFrame.ToRaster<Rgb8>(ColorProfile.Srgb)` tone maps it (BT.2390 by default, see
[HDR](video.md#hdr)). The sample takes one RGB step for such frames, and for turned ones: convert, turn, then scale. 8-bit SDR
frames that need no turning stay in YUV.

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
