# JPEG XR

Egami reads JPEG XR (ITU-T T.832, also called HD Photo), written from the 2019 edition of T.832 and Microsoft's jxrlib.
`JpegXrFormat.Info` is registered in `EgamiContext.Default`; JPEG XR is never written. The pixels are the ones jxrlib's
`JxrDecApp` decodes, byte for byte.

Every pixel format of T.832 is read, in spatial and frequency order, as is HD Photo 1.0 from before the standard. Tile
threads and SIMD come later.

## Reading files

JXR, WDP and HDP files are recognized by their TIFF-like header, and JPX files that hold JPEG XR (ITU-T T.834) by their
`jxrc` brand, so `Raster.Load`, `Raster.Probe` and `RasterDecoder` read them with no setup. `Probe` reads the headers only.

[!code-csharp[](../../../tests/Egami.DocSamples/JpegXr.cs#jpegxr-load)]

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

Premultiplied alpha loads straight. Alpha is read whether it is interleaved in the image's codestream or in a codestream of its
own. CMYK and n-channel images drop their alpha, which no CMYK pixel holds. YCC images are converted to RGB with the BT.601
matrix at full range.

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
