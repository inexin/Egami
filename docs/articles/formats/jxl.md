# JPEG XL

Egami reads and writes JPEG XL (ISO/IEC 18181), written from the specification with no native code. `JxlFormat.Info` is
registered in `EgamiContext.Default`, so `Raster.Load` recognizes a bare codestream (FF 0A) or the box format from the first
bytes, and `Save("x.jxl")` picks the writer. `JxlDetails` describes the container.

`Raster.Probe` reads the headers alone: size, sample format, channels, orientation and frame count.

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#probe)]

## Reading

Every kind of still decodes:

- **Lossless Modular**: every predictor, RCT, palette and squeeze, 1 to 31-bit and float samples, alpha.
- **Lossy VarDCT or Modular** in XYB: every transform size, Gaborish, the edge-preserving filter, LF frames, upsampling, patches,
  splines and noise.

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#cookbook-load)]

The natural pixel type follows the bit depth: `Rgb8`, `Rgba8` or `Gray8`, their 16-bit forms, `RgbaF16` for 16-bit float, and
`RgbF32`, `RgbaF32` or `GrayF32` beyond. Gray with alpha in float, over 16 bits or in linear light loads as `RgbaF16` or
`RgbaF32`, so the alpha stays. CMYK loads as `Cmyk8` or `Cmyk16`.

Color: lossy (XYB) files come out in the file's own color space, enumerated (as djxl gives it) or from its ICC profile through
Egami's color pipeline, and that space goes on the raster. PQ and HLG files keep their curve, named by H.273 code points, with
intensity_target as `HdrMetadata.MaxContentLightLevel`; converting to sRGB as they load tone maps them:

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#cookbook-sdr)]

A jhgm gain map loads into `RasterMetadata.GainMap`, and `ReaderOptions.Hdr` renders HDR from it as for Ultra HDR JPEGs (see the
[HDR guide](../guides/hdr.md)); a map whose base is the HDR rendition (its base headroom above the alternate's, as libavif and
Egami write it) applies toward SDR as the headroom drops. Groups decode on several threads (`EgamiContext.MaxParallelism`), and `ReaderOptions.Region` on a still
decodes only the groups it touches.

`JxlReaderOptions` adds three choices on top of the general reader options:

| Option | Default | Does |
| --- | --- | --- |
| `MaxDownscale` | 1 | 8 or more decodes only a lossy still's LF image, an eighth of the size each way and far faster |
| `RenderSpotColors` | `true` | Mixes spot color channels into the color as djxl does; `false` leaves the color as coded |
| `LinearOutput` | `false` | Gives linear light in float, in the file's own primaries, instead of its encoded color space |

`SampleImage.Load` gives an integer image's samples at its own bits per sample, as coded, alpha at its own bits too (see
[Stored samples](index.md#stored-samples)). It throws `NotSupportedException` for integer color whose alpha is float or over
16 bits.

## Animations, layers and previews

Animations load as their blended frames with delays and loop count. `JxlImage.ReadLayers` gives the frames before blending, each
a `JxlLayer` with its offset, duration and `JxlLayerBlend` mode, for an editor; `JxlImage.ReadPreview` gives the preview a file
may carry. Writing them is under [Writing](#animations).

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#layers)]

## Partly downloaded files

While a file arrives through `RasterDecoder.OpenIncremental`, `RenderPreview` draws what libjxl's progressive flush draws of the
bytes so far (djxl `--allow_partial_files`), within one level at 8 bits of it. Nothing shows until a frame's LF global section and
LF groups have arrived. Then a lossy file shows its LF image upsampled 8 times, each 256-pixel group sharpening as its passes
arrive (`Progressive` files in three steps). A lossless file fills in group by group, with the groups still missing black, or
level by level when it is squeezed (cjxl `-R 1`). Rows come out once the last byte has, and are the same pixels as a whole-file
load. Animations show nothing before the end, and neither does any file opened with `MaxDownscale` 8 or more.

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#partial-display)]

## Extra channels

Alpha loads straight (premultiplied color is divided out). `JxlDetails.ExtraChannels` lists every channel as a
`JxlExtraChannel` with its `JxlExtraChannelKind` (alpha, depth, spot color, selection mask and others), and
`JxlImage.ReadExtraChannel` reads any one alone as gray floats.

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#extra-channels)]

## Recompressed JPEGs

JPEG XL can hold a JPEG losslessly, about a fifth smaller. `JxlImage.RecompressJpeg` makes such a file from a JPEG, and
`JxlImage.ReconstructJpeg` gives the original back byte for byte. `JxlDetails.HasJpegReconstruction` says which files can.

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#recompress)]

Baseline and progressive JPEGs with any Huffman tables, restart markers, ICC, Exif and XMP are taken; arithmetic-coded,
lossless, hierarchical, 12-bit and CMYK JPEGs, JPEGs of more than 1,000 scans, and 4:1:1 sampling, are refused.

Such files also load as pixels like any other:

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#reconstruct)]

## Writing

The writer makes lossless Modular files in the raster's own precision, or lossy VarDCT files in XYB, with ICC, EXIF, XMP and
orientation. `JxlWriterOptions` follows cjxl's own knobs, so the same numbers give about the same files:

| Option | Default | Does |
| --- | --- | --- |
| `Lossless` | `null` | `true` writes Modular, `false` VarDCT; `null` keeps the kind of the JPEG XL file the raster came from and writes lossy otherwise |
| `Effort` | 5 | 1 (fastest) to 10 (smallest), cjxl's `-e` |
| `Quality` | 90 | Lossy quality, 0 to 100, cjxl's `-q` scale; 90 is distance 1.0, visually lossless |
| `Distance` | `null` | A distance as cjxl's `-d` instead of a quality, 0.1 to 25 |
| `AlphaDistance` | 0 | Lossy files: 0 keeps alpha exact, larger values code it lossy |
| `KeepTransparentColors` | `true` | Lossy files keep the color under fully transparent pixels; `false` gives smaller files |
| `Progressive` | `false` | Lossy files as cjxl `-p` makes them: a coarse image first that sharpens (not CMYK files) |
| `LossyMode` | `Perceptual` | Lossy files: `Perceptual` (VarDCT in XYB), `Rgb` (VarDCT in the image's own colors) or `Modular` (lossy Modular in the image's own colors); see [lossy without XYB](#lossy-without-xyb) |
| `PhotonNoiseIso` | `null` | Film-like noise the decoder adds, as cjxl's `--photon_noise_iso` |
| `FirstFrameOnly` | `false` | Writes only the first frame of a multi-frame raster, as a still |
| `ExtraChannels` | `null` | Extra channels to write beside the pixels: depth, masks, thermal data, spot colors |
| `GainMap` | `null` | An HDR raster with a gain map to its BT.2390 SDR rendition, in a jhgm box (see [HDR images](../guides/hdr.md)) |

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#save)]

The one raster a lossless file holds in another layout is narrow-range gray (code points with the full-range flag off, as in
broadcast video): JPEG XL cannot say that a gray space is narrow range, so the file holds the samples unchanged as RGB under
the narrow-range RGB profile, and it loads as color.

Lossless files give back every pixel exactly, in the raster's own precision: 8 or 16-bit, half or single float, gray or RGB,
with alpha when it is not opaque everywhere. The effort follows cjxl's: 1 is its fast path, 7 learns a context tree and tries
palettes and color transforms, 8 and 9 learn from more properties, try more color transforms and weighted predictor settings
and find LZ77 copies, and 10 tries every predictor under one context tree for the whole image, for files within a few bytes of
cjxl's at each effort. Effort 10 is slow, as cjxl's is (seconds a megapixel), and keeps the whole image in memory. From
effort 5, shapes that repeat, such as the letters of a screenshot, are coded once as patches, in pictures of any size. The ICC profile (or an
enumerated space: sRGB, linear, HDR, or one named by code points, primaries or gamma), EXIF, XMP and orientation are kept; EXIF and XMP go in Brotli-compressed (`brob`)
boxes, as cjxl writes them, in lossless and lossy files alike. A lossless PQ or HLG file names its peak as
`HdrMetadata.MaxContentLightLevel`, or 10,000 nits (PQ) and 1,000 nits (HLG) without one.

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#save-lossy)]

Lossy files are VarDCT in XYB, as cjxl writes them for PNG input, and come out within 5% of cjxl's size and Butteraugli score at the
same settings (libjxl 0.12.0). Pick either a quality or a distance: `Quality` is cjxl's `-q` (90 by default, 100 lossless) and
`Distance` its `-d`, where 1.0 is visually lossless and each step up gives a smaller file with more visible loss; a distance,
when set, wins. `Effort` 6 adds the full block-size search and a per-block edge-preserving filter strength, 7 patches for
repeated shapes such as text. From effort 8 the encoder decodes its own frame and measures it with Butteraugli, then spends
bits where the distance asked for is exceeded and saves them elsewhere: two rounds at effort 8, four from 9, with slower
entropy coding; effort 10 also tries every 32 × 32 block position and, from distance 10, downsamples iteratively. These
efforts cost several times effort 7, as cjxl's do. Large images are coded in 2048-pixel chunks, as cjxl does, so memory stays
bounded, except at efforts 8 and 9 above distance 0.5 and always at 10, which code the whole image at once.

A CMYK raster (`Cmyk8` or `Cmyk16` with a CMYK ICC profile) is the exception: XYB cannot hold its inks, so a lossy save codes
them as they are, black as an extra channel, as [`LossyMode` `Rgb`](#lossy-without-xyb) does. Such files can be bigger, are
not progressive whatever `Progressive` says, and are coded from the whole raster at once. The CMYK profile is written even
with `StripMetadata`, as the inks mean nothing without it (a lossless or Modular save then converts the raster to RGB).

A lossy save codes an infinite float sample as the brightest value (darkest, if negative) its color space holds.

From effort 8 the encoder also looks for thin curves, such as the strokes of line art, sketches and wires against the sky, and
codes them as JPEG XL splines: a curve through a few control points with its color and width along it, which the decoder
draws over the image. The curves are taken out of the image before the rest is coded, and kept only when the blocks they
cross save more than the splines cost, so photos, where they rarely pay, come out as before. Line art and sketches come out
7 to 32 % smaller at the same Butteraugli distance. libjxl's encoder writes no splines; every JPEG XL decoder draws them.

A JPEG source is better recompressed than re-encoded: [recompressing](#recompressed-jpegs) keeps its pixels exactly and the
original file recoverable, where lossy encoding its decoded pixels loses detail a second time.

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#save-lossy-alpha)]

Alpha is an extra channel coded apart from the color, exact by default, so cut-outs keep their edges (below distance 10;
from there cjxl and Egami code the whole image at half size). `AlphaDistance` above 0 codes it lossy as cjxl's
`--alpha_distance` does. Fully transparent pixels keep their color unless `KeepTransparentColors` is false, which lets the
encoder replace it, as libjxl does by default, for a smaller file.

A frame of more than eight groups (256-pixel squares) is coded group by group at lossless efforts 2, 8 and 9, each group with
its own context model, as libjxl does by default (screenshots and other images with flat areas come out smaller that way);
effort 10 always codes the whole frame at once. Patches are searched across the whole frame whatever its size, so a large
screenshot comes out about as small as with cjxl `--buffering=0`, where cjxl's default leaves them out.

### Lossy without XYB

`Perceptual`, the default, codes in XYB and tunes everything for the eye: errors go where Butteraugli says they show least.
That suits photos, but not data whose values matter as numbers, such as scientific, medical or print images, or images
compared by PSNR. `LossyMode` picks one of two other ways, both coding the samples in the image's own color space, with its
ICC profile kept as it is, gray as gray (narrow-range gray expanded to full range) and CMYK with its black as an extra channel:

- `Rgb` writes VarDCT without XYB and without a color transform, tuned for the mean squared error as cjxl's
  `--disable_perceptual_optimizations` is: flat quantization, no Gaborish or edge-preserving filter, and quantization weights
  that grow with the block size. It reads floating-point rasters too. It is not written progressive.
- `Modular` writes lossy Modular, as cjxl `-m 1` does: a YCoCg color transform, the squeeze transform and quantized residuals,
  with the context tree learned from effort 4. Its files are always progressive: a partial file shows the image at lower
  resolution. It codes integer samples, 8 or 16 bits, so floating-point rasters are refused.

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#save-lossy-rgb)]

`Distance` and `Quality` mean what they do for `Perceptual`, but the files of the three modes differ in size at one distance;
compare them by the measure you care about. Both modes write still images only (an animation throws
`NotSupportedException`; set `FirstFrameOnly` for its first frame; [`WriteLayers`](#layers) takes `Rgb` but not
  `Modular`) and read the whole raster at once rather than row by row.

### Gain maps

A raster loaded from a file with a gain map keeps it, and saving as JPEG XL writes it back in a jhgm box, as libjxl's
`JxlGainMapBundle` holds it (the map as a lossless codestream). `GainMap` makes one for an HDR raster: the raster stays the
base image, written as it would be without the option, and the map takes it down to its BT.2390 tone map for SDR displays, the
SDR rendition's color encoding written beside it. It needs the whole raster, so a streamed encode throws
`NotSupportedException`; `StripMetadata` leaves the map out. libjxl 0.12.0's `JxlGainMapReadBundle` reads every bundle Egami
writes, and djxl decodes the files (egami-compare's JPEG XL gain map gate).

[!code-csharp[](../../../tests/Egami.DocSamples/Hdr.cs#gain-map-write-jxl)]

### Animations

A raster with more than one frame is saved as an animation, through the same `Save`, lossless or lossy, as cjxl makes one from
an APNG or GIF: each frame's `FrameMetadata.Delay` (in ticks of a millisecond, at least one) and the raster's `LoopCount`. Each
frame is cut to the rectangle that changed from the one before. A lossless rectangle whose changed pixels are all opaque is
blended over the canvas, its unchanged pixels made transparent; any other rectangle, and every lossy one, replaces the pixels,
so lossy errors cannot pile up from frame to frame. Effort 1 codes animation frames at effort 2, as cjxl does.
`FirstFrameOnly` writes the first frame alone. An animation is coded a whole frame at a time, so only `Save` writes one, not a
streamed encode.

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#write-animation)]

### Layers

`JxlImage.WriteLayers` writes `JxlLayer`s as one frame each, for an editor: each at its own place on the canvas (offsets can be
negative or reach past it), with its `JxlLayerBlend` mode (replace, blend, add, multiply-add or multiply), duration and name,
blended onto the layers below. `X` and `Y` run from -536,880,256 to 536,880,255. `ReadLayers` gives every field back, and `Load` gives the image they make. All layers take the
first one's pixel format, with alpha when any layer has it, and a layer in another color space is converted to the first
one's; the file is lossless unless the options ask for lossy, and
animated when a layer has a duration.

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#write-layers)]

### Extra channels

`ExtraChannels` writes more channels beside the pixels: a `JxlExtraChannelImage` each, a `JxlExtraChannel` description (kind,
name, 1 to 24 integer bits or a 16 or 32-bit float, subsampling 0 to 3, and a spot color's color) with its samples as a
`Raster<GrayF32>` at the subsampled size. A file holds at most 256, alpha and black among them; more throws
`ArgumentException`. They are coded lossless in lossless and lossy files alike, after the raster's own
alpha, and `ReadExtraChannel` gives them back exactly. Still images only. A CMYK raster (`Cmyk8` or `Cmyk16` with a CMYK ICC
profile) keeps its black channel in lossless files too.

[!code-csharp[](../../../tests/Egami.DocSamples/Jxl.cs#write-extra-channels)]
