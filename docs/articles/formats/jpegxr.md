# JPEG XR

Egami reads JPEG XR (ITU-T T.832, also called HD Photo), written from the 2019 edition of T.832 and Microsoft's jxrlib.
`JpegXrFormat.Info` is registered in `EgamiContext.Default`; JPEG XR is never written. The pixels are the ones jxrlib's
`JxrDecApp` decodes, byte for byte.

This is a first stage: 8 and 16-bit gray, RGB and RGBA images in spatial order. The rest is refused by name, as below.

## Reading files

JXR, WDP and HDP files are recognized by their TIFF-like header, so `Raster.Load`, `Raster.Probe` and `RasterDecoder` read them
with no setup. `Probe` reads the headers only and reports the images Egami cannot decode yet too.

[!code-csharp[](../../../tests/Egami.DocSamples/JpegXr.cs#jpegxr-load)]

## What it loads as

| Pixel format in the file | Loads as |
| --- | --- |
| 8bppGray | `Gray8` |
| 16bppGray | `Gray16` |
| 24bppBGR, 24bppRGB, 32bppBGR | `Rgb8` |
| 32bppBGRA, 32bppPBGRA, 32bppRGBA, 32bppPRGBA | `Rgba8` |
| 48bppRGB | `Rgb16` |
| 64bppRGBA, 64bppPRGBA | `Rgba16` |

Premultiplied alpha loads straight. Alpha is read whether it is interleaved in the image's codestream or in a codestream of its
own. The file's ICC profile goes to `RasterMetadata.IccProfile` and the pixels stay as stored; EXIF, GPS, XMP, IPTC and the
resolution are read, and the container's rotation is reported as the orientation (apply it with `ApplyOrientation`).

A codestream that ends early fails a strict read; a lenient one keeps the macroblocks decoded and adds the `JpegXr.Truncated`
warning.

## What is decoded

| Part | Read |
| --- | --- |
| Container | T.832 Annex A: pixel format, image and alpha codestreams, rotation, resolution and metadata |
| Codestream | Spatial order; every band set; flexbits and trimmed flexbits; tiles with or without an index table; windowing; quantizers per image, tile and macroblock |
| Transform | All three overlap modes, soft and hard tile boundaries |
| Color | Gray, YUV 4:4:4, 4:2:2 and 4:2:0 |
| Refused | Frequency order, 1-bit, 16 and 30-bit packed RGB, fixed point, floating point and RGBE, CMYK, n-channel and YCC pixel formats, and HD Photo codestreams from before T.832 throw `UnsupportedFormatException` |

`JpegXrDetails` describes the file: the pixel format, how the samples are coded (`JpegXrInternalColor`), the overlap mode, the
bands (`JpegXrBands`), the tiling, and where the alpha is kept (`JpegXrAlphaStorage`).

[!code-csharp[](../../../tests/Egami.DocSamples/JpegXr.cs#jpegxr-details)]
