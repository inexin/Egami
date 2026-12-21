# Extended formats

Egami.Formats.Extended reads and writes image formats that most apps never meet but some still need: PCX, SGI, Sun raster,
XBM, XPM, WBMP, Farbfeld, Sixel, Macintosh PICT pictures (read), JPEG-LS, FITS, DDS and KTX 2 textures and DPX and Cineon film frames, reads KTX 1.1 textures, camera RAW files (DNG, CR2, NEF, PEF, ARW, ORF, RW2 and RAF), DjVu documents, OpenRaster, GIMP XCF and Paint.NET images and Krita files and writes DNG, and has DICOM as a
preview. They are plugins on core Egami's public format API, the one [your own format](custom.md) uses,
so they load, probe, stream and save as the core formats do, inside the same safety limits. The package depends on core
Egami only and ships with every Egami release.

## Registering the formats

Nothing registers them on their own. `WithExtendedFormats()`, an extension method in `ExtendedContextExtensions`, returns a
context with every stable format of the package, detected after core Egami's own; pass it to the calls, or make it the default
once at startup with `EgamiContext.SetDefault(new EgamiContext().WithExtendedFormats())`.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#register)]

Each format also has its own method and its own `FormatInfo`, for an app that wants only one:

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#register-one)]

## The formats

| Format | `FormatInfo` | Reads | Writes |
| --- | --- | --- | --- |
| [PCX](pcx.md) | `PcxFormat` | 1, 2, 4 and 8-bit indexed, 1-bit EGA planes, 24-bit and 32-bit, run-length coded or not | 8-bit gray with a gray palette, or 24-bit RGB, run-length coded |
| [SGI](sgi.md) | `SgiFormat` | 1 to 4 channels of 8 or 16 bits, plain or run-length coded | the raster's channels and depth, run-length coded unless `SgiWriterOptions.Rle` is off |
| [Sun raster](sun-raster.md) | `SunRasterFormat` | 1, 8, 24 and 32 bits, with or without a colormap, plain or run-length coded | 8-bit gray or 24-bit, run-length coded when `SunRasterWriterOptions.Rle` is set |
| [XBM](xbm.md) | `XbmFormat` | X11 files of bytes and X10 files of 16-bit words | X11, black where gray is below half |
| [XPM](xpm.md) | `XpmFormat` | version 3, any number of characters a pixel, None, hex colors and X11 color names | every color of the raster, None below half alpha |
| [WBMP](wbmp.md) | `WbmpFormat` | type 0, extension headers skipped | type 0, white where gray is at least half |
| [Farbfeld](farbfeld.md) | `FarbfeldFormat` | 16-bit RGBA | 16-bit RGBA |
| [PICT](pict.md) | `PictFormat` | Macintosh QuickDraw pictures, version 1, 2 and extended 2, as `.pict` files or bare: shapes, patterns, transfer modes, pixel maps, bitmap-font text and QuickTime still images, drawn exactly as Mac OS 9 or the 68k ROM draws them, through `PictReaderOptions` | — |
| [Sixel](sixel.md) | `SixelFormat` | DEC terminal graphics, with repeats, raster attributes and RGB or HLS registers; several strings as frames | up to 256 color registers, run-length coded, transparent pixels left undrawn |
| [JPEG-LS](jpegls.md) | `JpegLsFormat` | T.87 lossless and near-lossless, 2 to 16 bits, every interleave mode, restart markers, mapping tables, subsampled components and HP colour transforms; detected ahead of JPEG | lossless or near-lossless, 2 to 16 bits, 1 to 4 components, with `JpegLsWriterOptions` |
| [DDS](dds.md) | `DdsFormat` | Legacy and DX10 headers, BC1 to BC7, every DXGI format DirectXTex reads; every surface and mip through `DdsReaderOptions` | Uncompressed formats and BC1 to BC7 with mips, arrays and cube maps |
| [KTX and KTX 2](ktx.md) | `KtxFormat`, `Ktx2Format` | KTX 1.1 and KTX 2.0, Zstandard and zlib supercompression, BC1 to BC7, ETC1, ETC2, EAC, 2D ASTC (LDR and HDR), Basis Universal (ETC1S, UASTC LDR and HDR 4 × 4) and the uncompressed formats; every surface and mip through `KtxReaderOptions` | KTX 2: uncompressed, BC1 to BC7, ETC1, ETC2, EAC, ASTC LDR and Basis Universal ETC1S and UASTC, with mips, arrays, cube maps and supercompression (`Ktx2WriterOptions`) |
| [DPX and Cineon](dpx.md) | `DpxFormat`, `CineonFormat` | DPX 1.0 to 3.0 and Cineon 4.5, either byte order: 1 to 16-bit integer and 32 and 64-bit float samples, every packing, luma, RGB, RGBA and CbYCr, run-length coding; every image element through `DpxReaderOptions`, and log code values linearized on request | DPX: gray, RGB or RGBA at 8, 10, 12 or 16 bits (`DpxWriterOptions`); Cineon: 10-bit RGB |
| [FITS](fits.md) | `FitsFormat` | The FITS Standard 4.0: every image HDU and cube plane, BITPIX 8 to 64 and floats, tile-compressed images (Rice, gzip, PLIO), stretched for viewing through `FitsReaderOptions`; headers through `FitsFile` | BITPIX 8, 16 or -32, gray or a three-plane colour cube, with the header cards |
| [DjVu](djvu.md) | `DjVuFormat` | DjVu v3 single-page, bundled and indirect documents: masks coded by JB2 (refinement, shared dictionaries) or MMR, IW44, palette, JPEG and JPEG 2000 colour layers, thumbnails, every page or one layer through `DjVuReaderOptions`; hidden text through `DjVuFormat.ReadText` and annotation metadata | — |
| [OpenRaster](openraster.md) | `OpenRasterFormat` | `.ora`: the stored picture, else the flattened layers; the layers through `LayeredImage` | — |
| [XCF](xcf.md) | `XcfFormat` | GIMP's `.xcf`, `.xcf.gz` and `.xcf.xz`, versions 0 to 26: the flattened layers; the layers through `LayeredImage` | — |
| [Krita](krita.md) | `KritaFormat` | `.kra`, `.krz`: the stored picture, else the flattened layers; the layers through `LayeredImage` | — |
| [Paint.NET](paint-net.md) | `PdnFormat` | `.pdn` from version 3: the flattened layers; the layers through `LayeredImage` | — |
| [Camera RAW](raw.md) | `RawFormat` | DNG, developed on load or as its previews or mosaic, through `RawReaderOptions`; detected ahead of TIFF | — |
| [DICOM](dicom.md) (preview) | `DicomFormat` | The dataset of PS3.10 files and bare datasets in every native transfer syntax and deflated, sequences, character sets, and compressed pixel data as fragments, through `DicomFile`; and every frame's pixels through the display pipeline (native, RLE, JPEG, JPEG-LS, JPEG 2000, HTJ2K, JPEG XL), when registered with `WithDicom()`, which `WithExtendedFormats()` leaves out | — |

SGI, Farbfeld and JPEG-LS keep 16-bit samples and alpha. PCX, Sun raster and WBMP have no alpha, XPM and Sixel only on or off, and a save that
loses something the raster has says so in the Warnings, as Egami's own writers do. The formats with a run-length option take
it from their writer options:

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#options)]

What a header says that the pixels do not is kept in `RasterMetadata.FormatDetails`: `PcxDetails` (version, planes, palette),
`SgiDetails` (image name, channels, depth), `SunRasterDetails` (depth, colormap, coding), `XbmDetails` and `XpmDetails` (the
C name and the cursor hotspot), `JpegLsDetails` (NEAR, interleave, colour transform, depth), `FitsDetails` (the header cards, HDU, plane and stretch), `DjVuDetails` (page, page id, version, gamma, mask and layer coding, thumbnail), `SixelDetails` (aspect ratio, background, declared size, registers), `DdsDetails` (DXGI format, mips, cube and array layout, alpha mode), `KtxDetails` (Vulkan or OpenGL format, supercompression, layout, orientation, swizzle, key/value data), `DpxDetails` and `CineonDetails` (depth, packing, transfer, and the file, film and television fields, written back), and `RawDetails` (camera, sensor layout, the develop's white balance and colour). The SGI, XBM and XPM writers take the name and hotspot back from them.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#details)]

## Streaming and damaged files

PCX, Sun raster, WBMP, Farbfeld and single-scan JPEG-LS decode their rows from the input as `RasterDecoder` asks for them; an 8-bit PCX first
reads to its end, where its palette is. SGI stores each channel as its own plane of bottom-up rows, and XBM and XPM are C
source, so those three read the file whole, as Sixel does before the first row. DDS and uncompressed KTX skip to the surface they read and decode it a row of
4 × 4 blocks at a time; a supercompressed KTX 2 level is inflated whole first. DPX and Cineon decode their rows as they come,
except a bottom-up or run-length coded element, which reads whole. Camera RAW reads the file whole and develops the image before the first row, FITS reads an image whole to stretch it, and DjVu decodes a page whole. A lenient read of a file that ends early keeps the rows it has and leaves the rest
transparent black, with a `RowsMissing` warning such as `Pcx.RowsMissing`; a strict read throws `CorruptDataException`.

## Formats in preview

The package also holds formats still in development, as previews. A preview is never part of `WithExtendedFormats()`: its own
`With<Format>()` method and its `FormatInfo` carry .NET's `[Experimental]` attribute with a diagnostic id of its own, so a call
to it does not compile until the app suppresses that id, which is the opt-in. A preview may change, change its output or be
removed in any minor release; it becomes stable after an API review, comparison gates and fuzzing, and the attribute comes off.

The ids are `EGAMIX` and three digits, one per format, given out in order from `EGAMIX001` and never reused. Suppress one in the
project file (`<NoWarn>$(NoWarn);EGAMIX001</NoWarn>`) or around the call (`#pragma warning disable EGAMIX001`). DICOM
(`WithDicom()`, `EGAMIX001`) is the one format in preview in this release. The `egami` command reads and writes it only with
`--preview-formats`.
