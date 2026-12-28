# Planar YUV

A `YuvRaster` holds a picture as separate luma (Y) and chroma (U, V) planes, plus an optional alpha plane: the way video codecs,
AVIF, lossy WebP and JPEG store it. Use it to take frames from a decoder or a camera, to scale video before converting it, and to
read and write JPEG and AVIF without the RGB step. Everything else is done on a `Raster` after conversion.

## Creating and wrapping

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#create)]

Each plane is a `YuvPlane<TSample>`. `YuvRaster<byte>` holds 8-bit samples; `YuvRaster<ushort>` holds 10-, 12- or 16-bit samples, stored low-bit aligned (a 10-bit
sample is 0 to 1023), as libvpx, dav1d and libavif hand them out. Chroma planes are half the luma width (4:2:0 and 4:2:2) and half
the height (4:2:0), rounded up; 4:0:0 has no chroma at all. 4:1:1 (NTSC DV) has chroma at a quarter of the width, and 4:1:0 at a
quarter of the width and height, also rounded up. The planes come from the context's memory source in one block, so pooling,
`SafetyLimits` and the usage counters cover them.

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#planes)]

Frames a decoder or the operating system already holds are wrapped without a copy:

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#wrap)]

4:1:1 and 4:1:0 planes wrap, crop, resize and convert like the others:

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#quarter)]

## What the samples mean

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#color)]

| Part | Values | Notes |
| --- | --- | --- |
| `YuvMatrix` | `Bt601`, `Bt709`, `Bt2020Ncl`, `Identity` | Kr and Kb from ITU-T H.273. `Identity` stores G, B, R as Y, U, V (AV1 lossless) |
| `YuvRange` | `Full`, `Limited` | Limited is luma 16 to 235 and chroma 16 to 240 at 8 bits, scaled for more |
| `ChromaSiting` | `Center`, `Left`, `TopLeft` | JPEG and WebP center chroma; BT.601 and BT.709 video put it on the left column; BT.2020 on the top-left sample |

There is no default guess: every load, wrap and conversion states a `YuvColor`. `YuvColor.TryFromH273` reads the
`matrix_coefficients` code and full-range flag that AV1, VP9, HEVC and CICP boxes carry, and refuses codes Egami does not know;
`ColorCodePoints.TryGetYuvColor` does the same from code points already read.

## Converting

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#convert)]

`FromRaster` drops alpha unless asked: pass `alpha: true` for an alpha plane, opaque when the source has none.

Conversion is within one level of an exact double-precision implementation of H.273, at every depth, and identical for at least
99% of samples. RGB comes out in the picture's own transfer function: BT.709 video gives BT.709-encoded RGB, PQ gives PQ-encoded
RGB. Linearizing or tone mapping is a separate step (see [color management](color-management.md)).

Chroma is filtered by its siting both ways: bilinear upsampling (the 3:1 triangle filter for centered chroma, the average between
co-sited samples otherwise), and averaging that matches the siting on the way back. 4:1:1 and 4:1:0 use the same rules over four
luma samples: bilinear weights in eighths, and a box of four (centered) or a 1-2-3-4-3-2-1 triangle (co-sited) on the way back. The fast options repeat or pick samples instead:

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#options)]

A player converts every frame into the same raster; after the first frame nothing is allocated:

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#reuse)]

Decoder frames in NV12 or P010 copy into the planes first; see [Interleaved layouts](#interleaved-layouts).

## Interleaved layouts

Media Foundation, MediaCodec, GPU decoders and webcams hand out NV12, NV21, P010, P016, YUYV or UYVY. One SIMD pass copies them
to and from the planes:

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#packed)]

## JPEG without the RGB step

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#jpeg)]

`YuvRaster.Load` gives a YCbCr JPEG's planes exactly as libjpeg-turbo's raw output does: 4:2:0, 4:2:2 or 4:4:4 at the file's own
sampling (other samplings are replicated to 4:4:4), gray as 4:0:0, also at reduced scale. CMYK, YCCK and RGB JPEGs, and formats
without planes, throw `NotSupportedException`: load those with `Raster.Load`. Saving 8-bit BT.601 full-range planes as JPEG
encodes them straight, with the same bytes as libjpeg-turbo's encoder from planes; 4:1:1 is written as 4:2:2 and 4:1:0 as 4:2:0.
Planes with alpha saved with `JpegWriterOptions.Background` are put on that color first, through RGB.
Saving planes as AVIF encodes them straight too, at 8, 10 or 12 bits with any matrix, range and siting (see the
[AVIF guide](../formats/avif.md)); AV1 has no 4:1:1 or 4:1:0, and codes the identity matrix at 4:4:4 only, so those are saved from
RGB. So are planes saved with AVIF options that need pixels, such as a target size; the file then has the writer's own matrix,
range and siting.

Loading planes skips chroma upsampling and color conversion, so it is faster than `Raster.Load` on one thread. On several
threads both are limited by the same Huffman decoding and take about the same time.

Converting loaded planes with `ToRaster` may differ by one level, in a small share of pixels, from `Raster.Load`, which keeps the
JPEG decoder's own libjpeg-turbo color code.

## Crop and resize

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#operations)]

`Resize` runs each plane through the same filters as `RasterOps.Resize` and clamps to the bit depth; the chroma format, siting and
color stay. Chroma is resampled so each sample stays where the siting puts it on the luma, so colors do not move against edges,
also at odd sizes. For now it is somewhat slower than resizing the same picture as `Rgba8`, whose resize has a faster horizontal
pass. `ResizeTo` does the same into a raster you already have, so a player scales every frame into one raster. `Crop`
must start on a chroma sample, so chroma is copied exactly. Both move the metadata that points at pixels (EXIF subject area,
gain map, geo-reference) with the picture.

## Turn and mirror

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#orient)]

`Rotate` turns clockwise by multiples of 90° (negative turns counter-clockwise), `FlipHorizontal` and `FlipVertical` mirror,
and `AutoOrient` turns a picture upright from the `ImageOrientation` it was stored with, as `RasterOps.AutoOrient` does for a
`Raster`; pass a video track's `VideoTrackInfo.Orientation` to turn a phone's sideways frames before encoding. Each returns a
new raster with the metadata's EXIF orientation set to Normal and its stored size updated.

Luma and alpha move sample for sample, as do chroma for every flip and for quarter turns at 4:2:0, 4:4:4, 4:0:0 and 4:1:0.
4:2:2 and 4:1:1 subsample across only, and no chroma format subsamples down only, so a quarter turn or transpose turns their
chroma and then resamples it to the new size with `ResampleFilter.Bicubic`. Chroma siting is not changed and chroma samples are
not filtered, so chroma can move against luma: by half a chroma sample along a mirrored axis where centered chroma has an odd
width or height, or where co-sited chroma (`Left` across, `TopLeft` both ways) has an even one, and by a quarter turn of `Left`
planes. A 1080p 4:2:0 frame turns a quarter in about 1.1 ms on one machine, against
about 6.5 ms to convert it to `Rgb8` and turn that; a 4:2:2 frame takes about 4.7 ms with the chroma resample, as long as the
trip through `Rgb8` and back.

## HDR to SDR

`ToneMap` turns a PQ or HLG picture, such as a frame of 10-bit HDR video, into 8-bit SDR in BT.709 at the same chroma format,
on the planes:

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#tone-map)]

Each pixel takes the same steps as converting to RGB and calling `ConvertColor` to `ColorProfile.Srgb` (see
[color management](color-management.md)): decoded, tone mapped on max(R, G, B) with `ColorTransformOptions.ToneMapping` (BT.2390
by default), converted to BT.709 with the hue-keeping gamut clip, and encoded. The source peak comes from `HdrMetadata`
(MaxCLL, then the mastering peak, then 1000 nits) unless `ColorTransformOptions.SourcePeakNits` says. Chroma is upsampled by
its siting and filtered back as `ToRaster` and `FromRaster` do, so the result is within one level of that path. It runs through
tables, eight pixels at a time: on a 1080p 4:2:0 frame, about 34 ms on one thread against 131 ms for HLG through `Rgba16`, and
against 660 ms for PQ. The primaries and transfer come from the raster's `Metadata.CodePoints` or the `source` argument; the
result's say BT.709 and sRGB, and its `Hdr`, ICC profile and gain map are cleared, since they describe the HDR picture. An
alpha plane is kept, at 8 bits. 4:2:0, 4:2:2 and 4:4:4 are supported.

## Fit inside a box

[!code-csharp[](../../../tests/Egami.DocSamples/PlanarYuv.cs#fit)]

`Fit` scales the planes to fit inside a box with the aspect ratio kept, as `RasterOps.Fit` does, and `FitSize` returns the
size it picks, so a pipeline can create its encoder before the first frame. `enlarge: false` only scales down, and
`divisibleBy` rounds both sides to the nearest multiple inside the box (2 for 4:2:0 H.264 and HEVC, 16 for encoders that want
whole macroblocks). When the size comes out unchanged the planes are copied exactly. Fitting a 1080p 4:2:0 frame inside
1280 × 720 takes about 10.8 ms on one thread and 1.4 ms on 24 on one machine, against 20.8 ms and 2.3 ms to convert it to
`Rgb8` and fit that.
