# Formats

Egami reads and writes PNG, APNG, JPEG, GIF, WebP, BMP, TGA, QOI and the Netpbm formats (PBM, PGM, PPM, PAM and the PFM float
map), TIFF, Radiance .hdr, OpenEXR, JPEG XL, AVIF, and Windows icons and cursors, and reads JBIG2, raw CCITT fax data, JPEG
2000, JPEG XR, Windows animated cursors (ANI), Photoshop's PSD and PSB, layers included, and EPS files by their previews or Photoshop's own image. HEIC phone photos load and save through the
separate, opt-in Egami.Heic package; core Egami detects and probes them. SVG and metafiles (WMF, EMF, CGM) load through the separate
[Egami.Svg](../guides/svg.md) and [Egami.Metafiles](../guides/metafiles.md) packages, and PCX, SGI, Sun raster, XBM, XPM, WBMP
Farbfeld, Sixel, PICT, JPEG-LS, DDS and KTX textures, DPX and Cineon film frames, FITS, DjVu, OpenRaster, XCF, Krita, Paint.NET, camera RAW (DNG and the camera makers' formats, with DNG written) and, as a preview, DICOM images and datasets through
[Egami.Formats.Extended](extended.md). The Package column says which package holds each format. Every reader checks sizes against the
safety limits before it allocates, and every reader has been fuzzed.

Each format has its own page with its options and what it keeps from the file; the table below links them. VP8 and AV1 video frames decode
through [`Vp8StreamDecoder`](vp8.md) and [`Av1StreamDecoder`](av1.md), VP8 and AV1 frames encode through [`Vp8StreamEncoder`](vp8.md#encoding) and [`Av1StreamEncoder`](av1.md#encoding), and the boxes of MP4, QuickTime and HEIF files can be walked with [`IsoBoxReader`](iso-boxes.md). This page covers what all formats share: natural pixel types, detection, files with several images, and what writers drop.

## At a glance

| Format | Reads | Writes | Natural pixel type | Package |
| --- | --- | --- | --- | --- |
| [PNG](png.md) | Every color type and bit depth, interlaced, transparency, text, EXIF, XMP, ICC | Every color type and bit depth, adaptive filtering, built palettes, Adam7 interlacing, compression on several cores | The file's own: `Gray8`, `Gray16`, `GrayAlpha8`, `Rgb8`, `Rgba8` or `Rgba16` | Egami |
| [APNG](png.md) | Every PNG color type and depth, every disposal and blend | Any raster with more than one frame, changed rectangles only | `Rgba8`, or `Rgba16` for 16-bit | Egami |
| [JPEG](jpeg.md) | Baseline, extended and progressive, Huffman or arithmetic, 8 and 12-bit, lossless at 2 to 16 bits, any subsampling, gray, CMYK, YCCK, scaled decode, EXIF, XMP, ICC | Baseline or progressive, 8 or 12-bit, quality 1 to 100, 4:4:4, 4:2:2, 4:2:0, gray, CMYK or YCCK, optimized Huffman tables or arithmetic coding; lossless at 2 to 16 bits | `Gray8` or `Rgb8`; `Gray16`, `Rgb16` or `Cmyk16` above 8 bits | Egami |
| [GIF](gif.md) | 87a and 89a, every disposal, interlaced, transparency, loop count, comments, XMP, ICC | 89a, exact or quantized palettes, global or per frame, dithering, frame optimization | `Rgba8` | Egami |
| [WebP](webp.md) | Lossless (VP8L) with every transform; lossy (VP8) with alpha, as RGB or as YUV planes; ICC, EXIF, XMP | Lossless at effort 0 to 6, exact transparent colors; ICC, EXIF with resolution, XMP | `Rgb8`, or `Rgba8` with alpha | Egami |
| [BMP](bmp.md) | Core, info, V2 to V5 and OS/2 2.x headers; 1 to 32 bits; RLE4, RLE8, RLE24, OS/2 Huffman 1D; bit fields; embedded PNG and JPEG; V5 ICC | 24-bit, 32-bit with alpha, 1, 2, 4 or 8-bit palettes, RLE4 and RLE8; resolution and ICC | `Bgr8`, or `Bgra8` with alpha | Egami |
| [TGA](tga.md) | Color-mapped, true-color and gray, raw and RLE, 8 to 32 bits, all origins, TGA 2.0 footer and extension area | 8-bit gray, 24 and 32-bit, 8-bit palette, raw or RLE, TGA 2.0 footer | `Bgr8`, `Bgra8`, `Gray8` or `GrayAlpha8` | Egami |
| [QOI](qoi.md) | The whole format, 3 or 4 channels, both colorspaces | 3 or 4 channels, byte-identical to the reference encoder | `Rgb8` or `Rgba8` | Egami |
| [TIFF](tiff.md) | Every page, strips and tiles, chunky and planar, classic and BigTIFF; None, LZW, Deflate, PackBits, CCITT G3 and G4, JPEG, old-style JPEG, ThunderScan, SGILog, WebP, JPEG XL, Zstd, LZMA, lossless JPEG at 2 to 16 bits; gray, palette, RGB, CMYK, YCbCr, Lab and LogLuv at 1 to 64 bits | Every pixel type at its own depth, strips or tiles, classic or BigTIFF; None, LZW, Deflate, Zstd, LZMA, PackBits, CCITT G3 and G4, JPEG (lossless at `Quality` 100), WebP, JPEG XL (lossless or lossy) | The page's own: `Gray8`, `Gray16`, `Rgb8`, `Rgb16`, `Cmyk8`, `Cmyk16`, float types and more | Egami |
| [CCITT](ccitt.md) | Raw Group 3 and Group 4 data (T.4, T.6) with PDF's eight CCITTFaxDecode parameters, byte-aligned rows included | No | `Gray8`, black 0 and white 255 | Egami |
| [EPS](eps.md) | Photoshop's full image (`%ImageData`: gray, bitmap, RGB or CMYK, binary, hex or JPEG), else the preview an EPS file carries: a TIFF or Windows metafile preview behind the DOS binary header, or an EPSI bitmap; bounding box, creator, title, date, XMP, ICC and IPTC. PostScript is not run | No | Photoshop's: `Gray8`, `Rgb8` or `Cmyk8`; a preview's own: the TIFF's, `Rgba8` for a metafile, `Gray8` for EPSI | Egami |
| [JBIG2](jbig2.md) | Every T.88 region and dictionary but the colour extension; standalone files (sequential and random-access, many pages) and the embedded form a PDF holds, with its globals | No | `Gray8`, black 0 and white 255 | Egami |
| [JPEG 2000](jpeg2000.md) | All of Part 1 (T.800): every progression order, code-block style, tiling and precinct size, reversible and irreversible; JP2 and JPX boxes, palettes, channel definitions, sYCC, CIELab, ICC; reduced and region decodes | No | `Gray8`, `Rgb8`, `Rgba8`, `Cmyk8` or their 16-bit forms, by depth and color space | Egami |
| [JPEG XR](jpegxr.md) | HD Photo (T.832, and 1.0), also in JPX: every pixel format, spatial and frequency order, tiles, interleaved and separate alpha, ICC, EXIF, XMP and IPTC | No | By the pixel format: gray, RGB, RGBA or CMYK, 8-bit to floating point | Egami |
| [ICO, CUR](ico.md) | Every entry: PNG, and BMP at 1 to 32 bits with the AND mask; the best entry, or one by `MinimumSize` or index; cursor hotspots | One entry a raster, or sets resized to favicon or Windows sizes; PNG at 256 and 32-bit BMP below; hotspots | `Rgba8` | Egami |
| [ICNS](icns.md) | Every entry: PNG, JPEG 2000, RLE ARGB, RLE RGB with its 8-bit mask, and the old 1, 4 and 8-bit icons with their 1-bit mask; the best entry, or one by `MinimumSize` or index | One PNG entry a raster, or sets resized to the macOS sizes 16 to 1024 | `Rgba8` | Egami |
| [ANI](ani.md) | Animated cursors: every step as a frame with its delay, one size for all frames or every size with LoadAll; cursor, icon and raw-bitmap frames; hotspots, title and artist | Yes: frames stored once as cursors, at their own size or a set of sizes, with hotspots, delays, title and artist | `Rgba8` | Egami |
| [PSD, PSB](psd.md) | The flattened image in every color mode (bitmap, gray, indexed, RGB, CMYK, Lab, duotone, multichannel) at 1 to 32 bits, raw, PackBits and Deflate; every layer with its pixels and mask (`PsdImage.ReadLayers`); resources as metadata | No | By mode and depth: `Gray8`, `Rgb8`, `Rgba8`, `Cmyk8`, their 16-bit forms, float types | Egami |
| [Radiance](radiance.md) | RGBE and XYZE, every scan order, flat, old repeat-pixel and per-channel run-length scanlines | RGBE, run-length encoded or flat, optional EXPOSURE line | `RgbF32`, linear | Egami |
| [OpenEXR](openexr.md) | Scanline and tiled, single and multi-part, every OpenEXR 3 compression (HTJ2K with half channels only), half, float and uint channels, luminance-chroma; any part, layer or channel | One scanline part, R, G, B and A, ZIP, ZIPS, RLE, PIZ or none, in half or float | `RgbaF16` when the channels are half, `RgbaF32` otherwise, `GrayF32` for luminance alone; linear | Egami |
| [JPEG XL](jxl.md) | Every still, lossless Modular and lossy VarDCT or Modular, at 1 to 31 bits and float, with alpha, CMYK, extra channels, animations and layers, previews, PQ and HLG, gain maps, and recompressed JPEGs (given back byte for byte) | Lossless in the raster's own precision, or lossy VarDCT in XYB, at cjxl's effort and quality scales; JPEGs recompressed losslessly | By bit depth: `Rgb8`, `Rgba8`, `Gray8`, their 16-bit forms, `RgbaF16` for 16-bit float, `RgbF32`, `RgbaF32` or `GrayF32` beyond | Egami |
| [AVIF](avif.md) | Still images: AV1 intra frames with every coding tool, equal to dav1d's decode and converted to RGB as libavif does; alpha, grids, overlays, clean aperture, orientation, ICC, CICP, HDR, gain maps, every item, and animated sequences | Yes: lossy and lossless still images and animations with alpha, 8, 10 and 12 bits, 4:2:0, 4:2:2, 4:4:4 and 4:0:0 | By bit depth: `Rgb8` or `Rgba8` for 8-bit files, `Rgb16` or `Rgba16` for 10 and 12 bits, `Gray8` or `Gray16` (with alpha, `GrayAlpha8` or `GrayAlpha16`) for monochrome | Egami |
| [HEIC](heic.md) | With Egami.Heic: HEVC pictures up to 12 bits, grids, alpha, gain maps, depth maps, mattes and image sequences with inter frames; core Egami probes them | With Egami.Heic: lossy and lossless stills, 8 to 12 bits, 4:0:0 to 4:4:4, alpha, grids, gain maps, thumbnails | `Rgb8` for 8-bit files, `Rgb16` for 10 and 12 bits, with alpha when the file has it, gray for monochrome | Egami.Heic |
| [PNM](pnm.md) | P1 to P6 plain and binary, maxval 1 to 65,535, P7 PAM with alpha, PF and Pf float maps | P1 to P7, plain or binary; PF and Pf | `Gray8`, `Gray16`, `GrayAlpha8`, `Rgb8`, `Rgba8` or `Rgba16`; `RgbF32` or `GrayF32` for PFM | Egami |
| [PCX](pcx.md) | 1 to 8-bit indexed, EGA planes, 24 and 32-bit, coded or not | 8-bit gray or 24-bit, run-length coded | `Gray8`, `Rgb8` or `Rgba8` | Egami.Formats.Extended |
| [SGI](sgi.md) | 1 to 4 channels of 8 or 16 bits, plain or run-length coded | The raster's channels and depth, coded or not | `Gray8`, `GrayAlpha8`, `Rgb8`, `Rgba8` or their 16-bit forms | Egami.Formats.Extended |
| [Sun raster](sun-raster.md) | 1, 8, 24 and 32 bits, colormaps, byte-encoded | 8-bit gray or 24-bit, plain or byte-encoded | `Gray8` or `Rgb8` | Egami.Formats.Extended |
| [XBM](xbm.md) | X11 and X10 bitmaps | X11 bitmaps | `Gray8`, black 0 and white 255 | Egami.Formats.Extended |
| [XPM](xpm.md) | Version 3, any color keys, None, hex colors and X11 names | Version 3 with every color of the raster | `Rgba8` | Egami.Formats.Extended |
| [WBMP](wbmp.md) | Type 0 | Type 0 | `Gray8`, black 0 and white 255 | Egami.Formats.Extended |
| [Farbfeld](farbfeld.md) | The whole format | 16-bit RGBA | `Rgba16` | Egami.Formats.Extended |
| [PICT](pict.md) | Macintosh pictures: version 1, 2 and extended 2, drawn as QuickDraw draws them, with QuickTime still images | — | `Rgba8` | Egami.Formats.Extended |
| [Sixel](sixel.md) | DEC terminal graphics, 7 or 8-bit, several strings as frames | Up to 256 colors, run-length coded | `Rgba8` | Egami.Formats.Extended |
| [OpenRaster](openraster.md) | The stored picture or the flattened layers | No | As the stored PNG, else `Rgba8` or `Rgba16` | Egami.Formats.Extended |
| [XCF](xcf.md) | GIMP's format, versions 0 to 26, also gzip or xz compressed; the flattened layers | No | `Rgba8`, `GrayAlpha8`, their 16-bit forms or `RgbaF32` | Egami.Formats.Extended |
| [Krita](krita.md) | The stored picture or the flattened layers | No | As the stored PNG, else the image's depth with alpha | Egami.Formats.Extended |
| [Paint.NET](paint-net.md) | Version 3 and later; the flattened layers | No | `Rgba8` | Egami.Formats.Extended |
| [JPEG-LS](jpegls.md) | T.87 lossless and near-lossless, 2 to 16 bits, every interleave mode, restart markers, mapping tables, subsampling and HP colour transforms | Lossless and near-lossless, 2 to 16 bits, 1 to 4 components, HP colour transforms | `Gray8`, `GrayAlpha8`, `Rgb8`, `Rgba8` or their 16-bit forms | Egami.Formats.Extended |
| [DDS](dds.md) | Legacy and DX10 headers, BC1 to BC7, every DXGI format DirectXTex reads; mips, cube maps, arrays and volumes | Uncompressed formats and BC1 to BC7, with mips, arrays and cube maps | The nearest to the stored format: `Rgba8`, `Gray8`, `Rgb8`, `Rgba16`, `RgbaF16`, `RgbaF32` and others | Egami.Formats.Extended |
| [KTX](ktx.md) | KTX 1.1 and KTX 2.0, uncompressed or Zstandard and zlib supercompressed; BC1 to BC7 and the uncompressed Vulkan and OpenGL formats; mips, cube maps, arrays and volumes | No | As DDS: `Rgba8`, `Gray8`, `Rgb8`, `Rgba16`, `RgbaF16`, `RgbaF32` and others | Egami.Formats.Extended |
| [DPX and Cineon](dpx.md) | DPX 1.0 to 3.0 and Cineon 4.5: 1 to 16-bit integer and 32 and 64-bit float samples, every packing and byte order, luma, RGB, RGBA and CbYCr, run-length coding; every image element; log to linear on request | DPX: gray, RGB or RGBA at 8, 10, 12 or 16 bits; Cineon: 10-bit RGB | The stored code values: `Rgb16`, `Rgba16`, `Gray16` or their 8-bit forms; `RgbF32` and others for float or linearized | Egami.Formats.Extended |
| [FITS](fits.md) | Image HDUs and cube planes, BITPIX 8 to 64 and floats, BSCALE, BZERO and BLANK, tile-compressed images (Rice, gzip, PLIO); stretched for viewing or as physical values | BITPIX 8, 16 or -32, gray or a three-plane colour cube, with the header cards | `GrayF32`, or `RgbF32` for a colour cube | Egami.Formats.Extended |
| [DjVu](djvu.md) | DjVu v3 single-page, bundled and indirect documents; JB2 and MMR masks, IW44, palette, JPEG and JPEG 2000 colour layers | No | `Rgb8`, `Gray8` | Egami.Formats.Extended |
| [Camera RAW](raw.md) | DNG 1.0 to 1.7, Canon CR2, Nikon NEF and NRW, Pentax PEF, Sony ARW and SR2, Olympus ORF, Panasonic RW2 and Fujifilm RAF, developed on load (white balance, demosaicing, noise reduction, opcodes, camera profiles, lens corrections), or their previews or sensor mosaic; CR3 previews and metadata | DNG: any RAW file converted with its sensor data unchanged (`RawFormat.ConvertToDng`), or any raster | `Rgb16` sRGB when developed; `Gray16` for the mosaic | Egami.Formats.Extended |
| [DICOM](dicom.md) | Preview: the dataset of PS3.10 files (`DicomFile`), every native transfer syntax and deflated, sequences, character sets, frames decoded as a viewer shows them (rescale, window, VOI LUT, palette, YBR) from native, RLE, JPEG, JPEG-LS, JPEG 2000, HTJ2K and JPEG XL pixel data | Preview: Secondary Capture from rasters; files saved again in native, RLE, JPEG, JPEG-LS or JPEG XL | — | Egami.Formats.Extended |

`Raster.Load` returns the natural type; `Raster.Load<TPixel>` decodes straight into the type you ask for, converting row by row.

[!code-csharp[](../../../tests/Egami.DocSamples/Formats.cs#natural-types)]

## Detection

Loading never trusts the file extension: the format comes from the first bytes, in the order PNG, JPEG, GIF, WebP, BMP, QOI, PNM,
TIFF, JBIG2, JPEG 2000, JPEG XR (a TIFF-like header, or a JPX file holding it), ICO, CUR, ANI, ICNS, PSD, Radiance, OpenEXR, JPEG XL (FF 0A or its signature box), AVIF (an ftyp box with the avif or avis brand), HEIC (an ftyp box with a HEVC brand such as heic or heix), then TGA, then the formats a plugin package registers, such as Egami.Formats.Extended's. TGA has no signature, so it is matched only when its whole 18-byte header is consistent. No file of another format in
Egami's test corpora is taken for TGA, and neither is any of a million random headers. When you know the format, register only
that one:

[!code-csharp[](../../../tests/Egami.DocSamples/Formats.cs#one-format)]

Data without a signature of its own, such as the JBIG2 or CCITT stream of a PDF image, loads with its format named, which skips detection.
`Load`, `LoadAll`, `Probe` and `RasterDecoder.Open` all take the format this way; naming the wrong one throws
`CorruptDataException`, as damaged data of that format would.

[!code-csharp[](../../../tests/Egami.DocSamples/Formats.cs#named-format)]

Saving to a path picks the writer from the extension; an animated raster saved as `.png` writes an APNG. Saving to a stream
takes the format's `Info`.

## Several images in one file

Frames are animation and share one size. A TIFF's pages are separate images, each with its own size and pixel type, so they come
as a `RasterList` from `Raster.LoadAll`, which owns them; `RasterInfo.ImageCount` says how many there are. Every other format
gives its one image, so `LoadAll` works on any file. `Raster.SaveAll` writes several rasters to a format that holds several, and
one raster to any format.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-pages)]

## What each writer drops

Writers never change the raster. When a format cannot hold something, it is left out:

- **Alpha**: JPEG (unless `JpegWriterOptions.Background` blends it onto a color), BMP and TGA with `Bgr24`, PPM, QOI with
  `IncludeAlpha = false`.
- **Frames after the first**: JPEG, BMP, TGA, QOI, PNM and HEIC.
- **Metadata**: every writer keeps what its format can carry; `StripMetadata = true` on any writer options drops it all.

See the [API reference](../../api/Egami.Formats.yml) for every option.

## What the file said

Every reader fills `RasterMetadata.FormatDetails` with the header's own terms: `PngDetails`, `JpegDetails`, `GifDetails`,
`BmpDetails`, `TgaDetails`, `QoiDetails` or `PnmDetails`. A writer of the same format uses them to keep what it can, and ignores
another format's details.

[!code-csharp[](../../../tests/Egami.DocSamples/ApiExamples.cs#format-details)]

Each format is described by a `FormatInfo`: its name, extensions, MIME types, and how to recognize it from its first bytes.

[!code-csharp[](../../../tests/Egami.DocSamples/ApiExamples.cs#format-info)]

## Stored samples

A container that keeps its own pixel description, such as DICOM, needs the values a codestream stores rather than pixels.
`SampleImage.Load` decodes JPEG (baseline, extended 12-bit and lossless at 2 to 16 bits), JPEG 2000 and JPEG XL (integer
samples up to 16 bits) that way: one `int` a sample, interleaved, at each component's own precision and sign
(`SampleComponent`), with no color conversion (`SampleColor` says what the components are), no widening and no offset. Other
formats throw `NotSupportedException`, as do `Region`, `MinimumSize` and `ConvertColorTo`. Chroma at less than full resolution
is brought to the image's size.

`SampleImage`, `SampleComponent` and `SampleColor` are a preview, like DICOM, which uses them: they carry .NET's
`[Experimental]` attribute with the diagnostic `EGAMIX001`, so suppress that id to call them, and they may change in any minor
release.

[!code-csharp[](../../../tests/Egami.DocSamples/StoredSamples.cs#sample-image)]

A codestream taken out of a container is read as the format the container names, without detection:

[!code-csharp[](../../../tests/Egami.DocSamples/StoredSamples.cs#sample-image-format)]

## Recipes

Short answers to common tasks in this area. Each one compiles and runs in Egami's test run.

### Batch convert a folder

[!code-csharp[](../../../tests/Egami.DocSamples/Cookbook.cs#batch-convert)]

### Read the size without decoding

[!code-csharp[](../../../tests/Egami.DocSamples/Cookbook.cs#read-size)]

`Probe` reads only the header, and reports the EXIF orientation, so you know how the image will be shown.

### Show an EPS file

Egami never runs PostScript, so an EPS file loads only by an image it carries. Register Egami.Metafiles so Windows metafile
previews draw too, and fall back to the bounding box for files with only PostScript. [EPS](eps.md) has the details.

[!code-csharp[](../../../tests/Egami.DocSamples/Eps.cs#eps-recipe)]

### Get the text layer of a scanned DjVu book

Scanned books in DjVu usually keep their OCR text under the page. Read it as Egami's OCR results and save it as hOCR, ALTO
or plain text, with no OCR engine. [DjVu](djvu.md#hidden-text-and-metadata) has the details.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#djvu-text-recipe)]

## Run it

[`samples/Formats`](https://github.com/inexin/Egami/tree/main/samples/Formats) is a console app that does what this guide shows on the bundled
images: `dotnet run --project samples/Formats` writes its results to `./output`.
