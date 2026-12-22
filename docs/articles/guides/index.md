# Guides

Each guide covers one area of Egami: what it does, the options and their defaults, and the limits. Many guides end with
**Recipes**, short answers to common tasks such as making a favicon or blurring a face, with code you can copy. Every code sample
compiles and runs in Egami's test run.

The guides are grouped by package, and within Egami the groups go from the basics to the specialized. Within a group, pages are
in alphabetical order. Each file format has its own
page in [Formats](../formats/index.md). If you are new, read [Getting started](../getting-started.md) first.

## Egami: basics

What every user meets: pixel types, metadata, and how Egami uses memory and handles untrusted files; and map images.

- [Benchmarks](../benchmarks.md): Egami's speed next to ImageSharp, SkiaSharp and Magick.NET.
- [Comparison with other libraries](../compare.md): licences, platforms, formats and features next to ImageSharp, SkiaSharp,
  Magick.NET, NetVips and System.Drawing.
- [Compression (Deflate)](compression.md): DEFLATE, zlib and gzip data, byte for byte as libdeflate writes it, whole or as a stream; what Egami's writers use.
- [Diagnostics](../diagnostics.md): warnings about damaged or unusual files, and how to log or reject them.
- [Map images (GeoTIFF)](map-images.md): where a GeoTIFF or world-file image lies, pixels to map coordinates and latitude
  and longitude, and what edits do to it.
- [Memory and threading](memory-and-threading.md): pooled memory, streaming decode and parallel work.
- [Metadata](metadata.md): EXIF, IPTC and XMP, kept, edited or stripped.
- [Editing metadata without re-encoding](metadata-editing.md): read and change a file's metadata; its pixels are copied as they are.
- [Content Credentials](content-credentials.md): read and verify C2PA credentials, and show them with the right warnings.
- [Performance](../performance.md): what keeps loading, editing and saving fast.
- [Pixel types](pixel-types.md): how pixels are stored, and which type to pick.
- [Security](security.md): the limits that make untrusted files safe to load.

## Formats

The [overview](../formats/index.md) says what each format reads and writes and how a format is detected; then one page per
format, with its options:

- [AVIF](../formats/avif.md)
- [BMP](../formats/bmp.md)
- [CCITT fax](../formats/ccitt.md)
- [GIF](../formats/gif.md)
- [HEIC](../formats/heic.md) (in the Egami.Heic package)
- [ICO and CUR](../formats/ico.md)
- [JBIG2](../formats/jbig2.md)
- [JPEG](../formats/jpeg.md)
- [JPEG 2000](../formats/jpeg2000.md)
- [JPEG XL](../formats/jxl.md)
- [JPEG XR](../formats/jpegxr.md)
- [Netpbm](../formats/pnm.md)
- [OpenEXR](../formats/openexr.md)
- [OpenRaster](../formats/openraster.md) (in the Egami.Formats.Extended package)
- [Krita](../formats/krita.md) (in the Egami.Formats.Extended package)
- [PNG and APNG](../formats/png.md)
- [PSD and PSB](../formats/psd.md)
- [QOI](../formats/qoi.md)
- [Radiance](../formats/radiance.md)
- [TGA](../formats/tga.md)
- [TIFF](../formats/tiff.md)
- [VP8 video frames](../formats/vp8.md)
- [WebP](../formats/webp.md)
- [XCF](../formats/xcf.md) (in the Egami.Formats.Extended package)
- [Paint.NET](../formats/paint-net.md) (in the Egami.Formats.Extended package)
- [Your own format](../formats/custom.md): plug in a reader and writer for a format Egami does not have

## Egami: editing images

Operations that run on a raster through `Apply` and `Derive`.

- [Color](color.md): brightness, contrast, saturation and other CSS-style color filters.
- [Compositing](compositing.md): blend modes and drawing one image over another.
- [Edges and morphology](edges-and-morphology.md): edge detection, Canny, and dilate, erode, open and close.
- [Effects and shadows](effects.md): vignette, glow, pixelate, oil paint and shadows.
- [Filters](filters.md): blurs, sharpening, convolution, noise and median.
- [Keying and arithmetic](keying-and-arithmetic.md): transparent colors, flood fill and arithmetic between images.
- [Lighting and relief](lighting-and-relief.md): bevels, embossing and lighting from a height map.
- [Pixels for machine learning](machine-learning.md): rasters to a model's float tensor, and its output back to a picture.
- [Regions, masks and channels](regions-and-masks.md): edit part of an image, and move channels around.
- [Resizing and geometry](resizing-and-geometry.md): resize, crop, rotate, warp and combine images.
- [Tone and color](tone-and-color.md): levels, curves, grading, auto fixes and thresholds.

## Egami: color and HDR

- [Color management](color-management.md): ICC profiles, converting between color spaces, CMYK.
- [HDR images](hdr.md): HDR pixels, gain maps and Ultra HDR photos.
- [Planar YUV](planar-yuv.md): video-style YUV planes in and out of JPEG, AVIF and video frames.

## Egami: analysis, palettes and animation

- [Animation](animation.md): frames, timing and animated GIF, APNG and WebP.
- [Comparing and measuring](analysis.md): differences, statistics, hashes and visual regression tests.
- [Palettes and dithering](palettes.md): reducing colors and indexed images.
- [Text recognition (OCR)](ocr.md): one shape for every OCR engine, any OCR program as an engine, and hOCR and ALTO files.

## Egami: extending

- [Custom operations and formats](extending.md): write your own operation or pixel type, or wrap your own memory.

## Egami.Drawing

- [Drawing](drawing.md): paths, shapes, strokes, paints, layers and recorded drawings on a canvas.
- [Drawing files (.egdr)](egdr-format.md): the file format for recorded drawings.

## Egami.Fonts

- [Fonts and text](text.md): loading fonts, drawing text and preparing fonts for PDF.
- [Paragraph layout](paragraph-layout.md): line breaking, justification, columns and vertical text.
- [Unicode text and shaping](unicode-text.md): complex scripts, bidirectional text and emoji.
- [Matching System.Drawing](system-drawing-text.md): drawing UI text, shapes, gradients and scaled images as GDI+ and GDI do on Windows.

## Egami.Svg and Egami.Css

- [CSS](css.md): parse style sheets, match selectors and run the cascade.
- [SVG](svg.md): read, edit, save and draw SVG.
- [Lottie animations](lottie.md): load, draw and convert Lottie animations.

## Egami.Metafiles

- [Windows metafiles](metafiles.md): play WMF, EMF and EMF+ pictures onto a canvas.

## Egami.Formats.Extended

- [Developing camera RAW](camera-raw.md): develop DNG and maker RAW files: what to load, white balance, exposure and contrast, noise, lenses and batches.
- [Layered files](layered-files.md): the layers of XCF, OpenRaster, Krita, Paint.NET and PSD files: read, change and flatten them.
- [Textures](textures.md): read and write DDS textures: block formats, mips, cube maps, normal maps and HDR.

## Egami.SystemDrawing

- [Migrating from System.Drawing to Egami](system-drawing-migration.md): move drop-in code to Egami's own API one piece at a time.
- [System.Drawing drop-in](system-drawing.md): System.Drawing's API on every OS: bitmaps, codecs, Graphics, fonts and text.

## Egami.Video

- [Video](video.md): probe, read, write and remux video, with Egami rasters as frames.
- [Streaming MP4](streaming-mp4.md): fragmented MP4 for forward-only streams, and HLS and DASH segments.
- [Transcoding pipelines](transcoding-pipelines.md): one upload in, renditions at several sizes, the sound and a poster out,
  stream to stream.
- [QuickTime movies](quicktime.md): .mov files written as QuickTime, with its sound, video and uncompressed layouts.
- [MPEG transport streams](mpeg-ts.md): .ts and .m2ts recordings read, one program at a time.
- [HTTP Live Streaming](hls.md): .m3u8 playlists and their segments read as one presentation, with variants, renditions and AES-128.
- [Audio](audio.md): decode, encode, resample and mix audio.
- [Encoding Opus](opus-encoding.md): Opus files, settings and WebM audio.
- [Encoding AAC](aac-encoding.md): .m4a and .aac files, bitrate, quality and bandwidth, and transcoding to M4A.
- [Subtitles](subtitles.md): read, edit, retime and convert SRT, WebVTT and ASS subtitle files.
- [Burning in subtitles](subtitle-burn-in.md): draw SRT, WebVTT and ASS subtitles into video frames with Egami.Video.Drawing.
- [Hardware video](video-hardware.md): find the GPU's H.264 and HEVC decoders and encoders through Vulkan Video (preview).

## Egami.Barcodes

- [Barcodes](barcodes.md): write 1D and 2D barcodes.
- [Reading barcodes](barcode-reading.md): find and decode barcodes in images.
