# VP8 video frames

`Vp8StreamDecoder` decodes VP8 video frame by frame and `Vp8StreamEncoder` encodes it; both work on frames, and Egami.Video uses
them for WebM, Matroska and IVF files.

## Decoding

`Vp8StreamDecoder` decodes VP8 video (RFC 6386) a frame at a time: key frames and inter frames, motion vectors, the last, golden and
alternate references and hidden frames. Every frame equals libvpx's sample for sample, on libvpx's own test vectors and on clips
made with its encoder, across the four versions, one to eight token partitions, segmentation and odd sizes. It reads frames, not
files: WebM and IVF are read by Egami.Video, which uses this decoder, and frames from any other source decode the same way.

[!code-csharp[](../../../tests/Egami.DocSamples/Vp8.cs#vp8-stream)]

`Decode` takes the frames in stream order and returns a `Vp8FrameInfo`: whether the frame is a key frame and whether it is shown,
the frame size from the last key frame, and the VP8 version. A hidden frame, typically an alternate reference, only updates the
references and has no picture. `CopyFrameTo` copies a shown frame's planes into a 4:2:0 8-bit `YuvRaster` of the frame's size; the
copy belongs to the caller, so it can be changed or kept while later frames decode. VP8 pictures are BT.601, limited range.

### Broken data

Decoding starts at a key frame. By default a broken frame (data that runs out, a header that cannot be read) or an inter frame with
no key frame before it throws `CorruptDataException`, and the decoder carries on from the next frame it is given; `Reset` drops the
references so the next frame must be a key frame again. With `ConcealErrors` set nothing throws for broken data: the macroblocks a
frame could not read are copied from the previous frame (mid-gray when there is none), a frame whose header cannot be read shows the
previous frame again, and an inter frame with no key frame before it predicts from mid-gray. `Vp8FrameInfo.IsConcealed` says which
frames were concealed. A key frame larger than the context's `SafetyLimits` throws `LimitExceededException` either way.

### Memory and threads

The decoder keeps four frame buffers, which the references and the frame being decoded share as libvpx shares them, so a stream
holds four frames however long it is. They come from the context's `IPixelMemorySource` and go back when the decoder is disposed.
A frame's macroblock rows decode in a wavefront on up to `EgamiContext.MaxParallelism` threads, as many as the frame's token
partitions allow (one partition decodes on one thread, as in libvpx); the result does not depend on the thread count. Decoding
takes at most 1.5 times libvpx's time at 720p and 1080p, on one thread and on all cores.

### Frame threads

A stream made with `Vp8DecoderOptions { FrameThreads = true }` decodes several frames at once, as libvpx and FFmpeg do with
frame threads: `Send` reads a frame's header and starts it, and its picture comes out of `TryReceiveFrame` in stream order a few
frames later, once it is done. `NextFrame` says the size of the next picture that is ready, and `Flush` waits for the frames still
decoding. Each frame waits for the rows of its references that its motion vectors reach, and for the segment map of the frame
before, so the pictures are the same as `Decode`'s on any number of threads. At 1080p on a 24-thread machine it decodes about
six times as fast as one thread.

[!code-csharp[](../../../tests/Egami.DocSamples/Vp8.cs#vp8-frame-threads)]

Up to 16 frames decode at once, fewer at large sizes so their extra buffers stay near 200 MB; `MaxFramesInFlight` lowers that,
and `LowDelay` (or a `MaxFramesInFlight` of 1) decodes each frame in `Send` with its rows in a wavefront, as `Decode` does. A
frame with several token partitions also decodes in a wavefront when that is faster than frame threads, at small thread counts.
Broken modes and token data are concealed, or thrown, when the frame comes out of `TryReceiveFrame`; the frames before it are
whole. A broken hidden frame comes out in its turn too, with no picture: `NextFrame` says it is not shown, and
`TryReceiveFrame` throws its error or says it was concealed. Until the next key frame, the frames after a broken one predict
from it, where `Decode` keeps the references it had. Egami.Video's VP8 decoder uses frame threads unless `VideoDecoderOptions.LowDelay` is set or `MaxFramesInFlight` is 1.
`Decode` and `CopyFrameTo` cannot be mixed with `Send` and `TryReceiveFrame` on one decoder.

## Encoding

`Vp8StreamEncoder` encodes 4:2:0 8-bit `YuvRaster` pictures of one size into VP8 frames. Key frames use the lossy WebP encoder;
inter frames search the last, golden and alternate references for motion (whole pixels, then half and quarter pixels with the
six-tap filter), weigh every VP8 vector mode (ZERO, NEAREST, NEAR, NEW and the four SPLIT layouts) against the intra modes by
rate and distortion, and send only the probability updates that save bits. The frames decode in libvpx exactly as in
`Vp8StreamDecoder`.

[!code-csharp[](../../../tests/Egami.DocSamples/Vp8.cs#vp8-encode)]

Each call takes a `Vp8FramePlan`, so the caller decides what the stream looks like:

- `KeyFrame` starts a frame that decodes on its own; the first frame is always one.
- `Quality` (0 to 100, the scale of lossy WebP) or `Quantizer` (VP8's index, 0 to 127, for rate control) sets the frame's
  quantizer, and `Effort` (0 to 10, default 4) how hard the encoder searches: how far it looks for motion, how many candidates it
  codes in full, which split layouts it tries, where it tries the intra modes and the golden and alternate frames, and how many
  loop filter levels it tries.
- `References` (a `Vp8References`) says which references an inter frame may predict from, and `RefreshLast`, `RefreshGolden`,
  `RefreshAlternate`, `CopyToGolden` and `CopyToAlternate` (a `Vp8ReferenceCopy`) what becomes of them. `GoldenSignBias` and `AlternateSignBias` mark a reference that lies in
  the future, as a hidden alternate frame does.
- `Show = false` codes a hidden frame, typically an alternate reference built from frames to come, which only updates the
  references.
- `RefreshEntropy = false` keeps the frame's probability updates from the frames after it, so a lost frame does not spoil the next,
  and `Partitions` splits the coefficients into 2, 4 or 8 parts that decoders can read in parallel: what real-time streams use.
- `FilterLevel` fixes the loop filter level instead of letting the encoder choose.

`Encode` returns a `Vp8EncodedFrame` with the frame's data, its size in bits, its quantizer and filter level, the squared error of
the decoded frame against the picture (`LumaPsnr` from it), and how many macroblocks were intra or had nothing to code: what rate
control needs to plan the next frame.

At the default effort the frames are about as small as libvpx's at `--good --cpu-used=1` for the same luma PSNR, within a few
percent on natural pictures and up to about 10% larger on synthetic test patterns, and higher efforts come out smaller still.
The encoder codes a frame's macroblock rows on the context's `MaxParallelism` threads, each row a little behind the one above
it; its output does not depend on the thread count. It keeps the stream's four frame buffers from the context's memory source.
Lossy WebP stills are not affected: they encode as before.
