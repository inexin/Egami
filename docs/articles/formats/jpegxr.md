# JPEG XR

Egami reads JPEG XR (ITU-T T.832, also called HD Photo), written from the 2019 edition of T.832 and Microsoft's jxrlib.
`JpegXrFormat.Info` is registered in `EgamiContext.Default`; JPEG XR is never written. The pixels are the ones jxrlib's
`JxrDecApp` decodes, byte for byte.

Every pixel format of T.832 is read, in spatial and frequency order, as is HD Photo 1.0 from before the standard. A region,
a quarter or sixteenth size and a decode without the finer bands read only what they need.

## Reading files

JXR, WDP and HDP files are recognized by their TIFF-like header, and JPX files that hold JPEG XR (ITU-T T.834) by their
`jxrc` brand, so `Raster.Load`, `Raster.Probe` and `RasterDecoder` read them with no setup. `Probe` reads the headers only.

[!code-csharp[](../../../tests/Egami.DocSamples/JpegXr.cs#jpegxr-load)]

## Regions, reduced sizes and previews

`ReaderOptions.Region` decodes a rectangle and `ReaderOptions.MinimumSize` a smaller image, in `Load`, `Probe` and
`RasterDecoder` alike. JPEG XR codes each picture as three resolutions, so both save real work:

- **Reduced sizes.** 1/4 is made from the DC and lowpass bands and 1/16 from the DC band alone, as jxrlib's thumbnails are
  (except as [Limits](#limits) says). The size is the stored size divided and rounded up. `MinimumSize` picks the smallest of 1, 1/4 and 1/16 that covers it and
  averages further by a whole factor.
- **Regions.** Only the tile columns the region touches are parsed, from the top of the tile row that holds its first
  macroblock, plus the two macroblocks around it that the overlap filters and chroma interpolation reach. A file of one tile
  is parsed from the top down to the region. The pixels are those of the whole decode, cut out.
- **Bands.** `JpegXrReaderOptions.Bands` set to `NoFlexbits`, `NoHighpass` or `DcOnly` keeps the full size and leaves the
  finer bands out. In frequency order their packets are never read.

[!code-csharp[](../../../tests/Egami.DocSamples/JpegXr.cs#jpegxr-partial)]

A scaled decode interpolates 4:2:0 and 4:2:2 chroma within a macroblock, as jxrlib's thumbnails do.

## Threads

With `EgamiContext.MaxParallelism` above 1, an image of 256 x 256 pixels or more is parsed a few macroblock rows ahead on
pool threads while the calling thread transforms and converts, and the tile columns of a tiled file are parsed side by side.
The pixels do not depend on the number of threads. HD Photo 1.0 streams decode on one thread. The transforms, the overlap
filter and the color conversion use the processor's vector instructions where it has them.

## What it loads as

| Pixel format in the file | Loads as |
| --- | --- |
| BlackWhite, 8bppGray | `Gray8` |
| 16bppGray | `Gray16` |
| 16bppGrayFixedPoint, 16bppGrayHalf, 32bppGrayFixedPoint, 32bppGrayFloat | `GrayF32` |
| 16bppBGR555, 16bppBGR565 | `Bgr555`, `Bgr565` |
| 32bppRGB101010 | `Rgb10A2` |
| 24bppBGR, 24bppRGB, 32bppBGR, 32bppRGB | `Rgb8` |
| 32bppBGRA, 32bppPBGRA, 32bppRGBA, 32bppPRGBA | `Rgba8` |
| 48bppRGB | `Rgb16` |
| 64bppRGBA, 64bppPRGBA | `Rgba16` |
| 48bppRGBHalf, 64bppRGBHalf, 64bppRGBAHalf | `RgbaF16` |
| RGB fixed point, RGB float, 32bppRGBE | `RgbF32` |
| RGBA fixed point, RGBA float | `RgbaF32` |
| CMYK and CMYKDIRECT, 8 and 16-bit | `Cmyk8`, `Cmyk16` |
| 3 channels | `Rgb8` or `Rgb16`; `Rgba8` or `Rgba16` with alpha |
| 4 to 8 channels | `Cmyk8` or `Cmyk16`, from the first four |
| YCC 4:2:0, 4:2:2 and 4:4:4 | `Rgb8`, `Rgba8`, `Rgb16`, `Rgba16`, `RgbF32` or `RgbaF32`, by depth |

Fixed point, half, float and RGBE images are scRGB: linear light with sRGB's primaries, and values that may go beyond 0 and 1.
Their `RasterMetadata.ColorSpace` is `ColorSpaceHint.Linear`.

The container's color description tag (`PTM_COLOR_INFO`) becomes `RasterMetadata.CodePoints` when there is no ICC profile.
It says what the pixels mean and changes none of them.

Premultiplied alpha loads straight. Alpha is read whether it is interleaved in the image's codestream or in a codestream of its
own. CMYK and n-channel images drop their alpha, which no CMYK pixel holds. YCC images are converted to RGB with the BT.601
matrix at full range, whatever matrix the color description names. A file whose YCC samples are JPEG XR's own reversible
transform under a YCC pixel format, as some conformance files are, looks wrong that way; `Raw` returns its samples.

### Stored channels

`JpegXrReaderOptions.Components` set to `JpegXrComponents.Raw` returns the channels as the file stores them: Y, Cb and Cr of a
YCC image as R, G and B, premultiplied color still premultiplied, and four channels as `Cmyk8` or `Cmyk16`. An image of more
channels than a pixel holds, such as CMYK with alpha, and integer images in general load with `SampleImage.Load`, every
channel with its own precision. Floating point, RGBE and 32-bit fixed point images have no integer samples.

[!code-csharp[](../../../tests/Egami.DocSamples/JpegXr.cs#jpegxr-options)]

## Metadata and damaged files

The file's ICC profile goes to `RasterMetadata.IccProfile` and the pixels stay as stored; EXIF, GPS, XMP, IPTC and the
resolution are read, and the container's rotation is reported as the orientation (apply it with `ApplyOrientation`). Of a JPX
file, the ICC profile, XMP and resolution are read.

A codestream that ends early fails a strict read; a lenient one keeps the macroblocks decoded and adds the `JpegXr.Truncated`
warning.

## Limits

- `JpegXrFormat` reads and does not write.
- Of a file holding several images, the first is read.
- `SampleImage.Load` reads the whole image, whatever `Region` and `MinimumSize` say.
- Reduced sizes are made as jxrlib makes its thumbnails; T.832 does not say how. For CMYK, and for 16-bit samples whose
  SHIFT_BITS is not 0, Egami keeps the colors of the whole image, where jxrlib's thumbnails do not.

## What is decoded

| Part | Read |
| --- | --- |
| Container | T.832 Annex A, and JPX files (T.834): pixel format, image and alpha codestreams, rotation, resolution and metadata |
| Codestream | Spatial and frequency order; every band set; flexbits and trimmed flexbits; tiles with or without an index table; windowing; quantizers per image, tile and macroblock |
| Transform | All three overlap modes, soft and hard tile boundaries; HD Photo 1.0's filters |
| Color | Every output color format and bit depth of T.832 |

`JpegXrDetails` describes the file: the pixel format, how the samples are coded (`JpegXrInternalColor`), the overlap mode, the
bands (`JpegXrBands`), the tiling, and where the alpha is kept (`JpegXrAlphaStorage`).

[!code-csharp[](../../../tests/Egami.DocSamples/JpegXr.cs#jpegxr-details)]
