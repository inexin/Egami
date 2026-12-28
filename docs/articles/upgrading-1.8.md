# Upgrading to 1.8

This page lists what behaves differently when you move from Egami 1.7 to 1.8. It covers the release train at 1.8.0 and the
packages released with it: Egami.Cli.Host 1.8.0, Egami.Barcodes 1.2.0, Egami.Metafiles 1.2.1, Egami.SystemDrawing
1.0.0-preview.7 and Egami.VectorFormats 0.1.0-preview.3.

1.8 fixes a large number of bugs. Where a fix changes pixels, bytes or exceptions that your code may depend on, it is listed
here. The numbers link to the pull requests, which have the full details. The
[release notes](https://github.com/inexin/Egami/releases) list the new features.

## One breaking change

`ExrCompression` now has the numbers that OpenEXR writes ([#704](https://github.com/inexin/Egami/pull/704)):

| Value | 1.7 | 1.8 |
| --- | --- | --- |
| `Htj2k256` | 11 | 10 |
| `Htj2k32` | 12 | 11 |
| `Lj2k` | not there | 12 |
| `Zstd` | 10 | 13 |

Recompile code that uses these names. If you stored the numbers, convert them.

## Check these first

- **Transparent OpenEXR files** ([#723](https://github.com/inexin/Egami/pull/723)). OpenEXR color is premultiplied by
  alpha. A load now divides color by alpha and a save multiplies it. Transparent files saved by 1.7 load differently. A pixel
  with alpha 0 is saved as black.
- **Camera RAW lens corrections** ([#635](https://github.com/inexin/Egami/pull/635),
  [#637](https://github.com/inexin/Egami/pull/637)). Files from Panasonic cameras, and from some Fujifilm, Sony and Nikon Z
  bodies, are now corrected for the lens by default where they record how. Pixels change, and Fujifilm and Panasonic files
  take longer to load. Set `RawReaderOptions.LensCorrections = false` to turn every lens correction off.
- **Radiance saves** ([#716](https://github.com/inexin/Egami/pull/716)). A raster that is not linear is converted to linear
  light on save.
- **Stricter limits** ([#715](https://github.com/inexin/Egami/pull/715) to
  [#733](https://github.com/inexin/Egami/pull/733), [#736](https://github.com/inexin/Egami/pull/736) to
  [#741](https://github.com/inexin/Egami/pull/741)). Readers, drawing and text layout now hold more of what a file asks for to
  `SafetyLimits`. A very large or unusual file that loaded before can now throw `LimitExceededException`, and a damaged one
  `CorruptDataException`. Raise the limits for input you trust.
- **A stream longer than `MaxTotalBytes`** throws instead of being cut ([#751](https://github.com/inexin/Egami/pull/751)).

## Loading and saving

- **JPEG XL** ([#721](https://github.com/inexin/Egami/pull/721), [#748](https://github.com/inexin/Egami/pull/748)). Layers
  with another color profile are converted to the first layer's colors on save. Gray with alpha in float, over 16 bits or in
  linear light loads as RGB with alpha. The default 2 GB memory limit now counts all decoding memory, so lossy progressive
  files from about 170 megapixels need a higher limit. A lossy `Perceptual` save of CMYK codes the inks directly and can be
  bigger.
- **AVIF, HEIF, HEIC, AV1 and HEVC** ([#722](https://github.com/inexin/Egami/pull/722),
  [#747](https://github.com/inexin/Egami/pull/747)). Premultiplied HEIC alpha loads as straight alpha. Limited-range identity
  and YCgCo are expanded to full range. HEVC decoding starts at a random access picture. A 16-bit AVIF animation is written at
  12 bits with a warning. Planar YUV saved to AVIF can go through RGB to honor options that were ignored before
  ([#761](https://github.com/inexin/Egami/pull/761)).
- **TIFF, fax and JBIG2** ([#744](https://github.com/inexin/Egami/pull/744)). JPEG on palette or Lab TIFF pages is refused, as
  are metadata over `MaxMetadataBytes` across a `LoadAll` and some damage that strict mode used to let through. A TIFF
  `TileSize` too large to buffer throws `ArgumentException`. A JBIG2 page that needs an unsupported extension throws
  `UnsupportedFormatException`, not `NotSupportedException`.
- **JPEG, JPEG 2000 and JPEG XR** ([#719](https://github.com/inexin/Egami/pull/719),
  [#743](https://github.com/inexin/Egami/pull/743)). A CMYK JPEG 2000 image with alpha loads without the alpha, with a
  warning. A JPEG XR CMYK image loaded at 1/4 or 1/16 has the colors of the whole picture.
- **PNG and Deflate at levels 10 to 12** with parallel compression write other bytes than before, now the same on every run
  ([#746](https://github.com/inexin/Egami/pull/746)).
- **Lossy WebP** with more tokens than one array holds throws `NotSupportedException`
  ([#745](https://github.com/inexin/Egami/pull/745)).
- **Metadata** ([#746](https://github.com/inexin/Egami/pull/746)). XMP text that XML cannot hold is saved as U+FFFD. An XMP
  property name that is not valid throws `ArgumentException`.
- **Colors** ([#749](https://github.com/inexin/Egami/pull/749)). Narrow-range PNGs convert with the right blacks and whites.
  A negative or non-finite `GainMapOptions.Offset` throws.
- **Camera RAW and DNG** ([#728](https://github.com/inexin/Egami/pull/728),
  [#753](https://github.com/inexin/Egami/pull/753)). Lensfun lens corrections enlarge the picture to fill the frame. Clipped
  highlights rebuild to white. A mosaic that was cropped, resized, rotated or flipped saves to DNG as LinearRaw, with a
  warning.
- **More limits and one fix in pixels** ([#776](https://github.com/inexin/Egami/pull/776)). A HEIF or HEIC image whose grid
  cells, overlay layers or alpha images decode to more than four times `MaxPixels` throws `LimitExceededException`. Extreme
  JPEG 2000 progression changes, JBIG2 symbol dictionaries, JPEG XL splines and PSD masks are refused. A region of a
  subsampled color JPEG 2000 at a tile border now matches a full decode. A progressive AVIF with overlapping extents gives no
  early header or preview.
- **Icons** ([#751](https://github.com/inexin/Egami/pull/751)). PNG entries in ICO and ICNS hold the first frame only.
- **PSD, PCX, XCF, Krita and PICT** ([#723](https://github.com/inexin/Egami/pull/723),
  [#754](https://github.com/inexin/Egami/pull/754)). An empty PSD mask that hides everything now hides its layer. PCX versions
  0 and 3 use EGA colors. Some flattened layers change, and Krita corner curves are skipped with a warning.
- **DICOM, FITS, DPX, Cineon, DDS and KTX** ([#724](https://github.com/inexin/Egami/pull/724),
  [#752](https://github.com/inexin/Egami/pull/752)). Several loads and saves write or read other values, for example a linear
  raster saved to Cineon is converted to printing density.

## Operations

- **Large blurs** (sigma 8 and up) on 8-bit pictures run at a reduced size. Results stay within 1 level, a blurred crop can
  differ by up to 2 levels from the whole picture, and `Reach` is a few pixels larger
  ([#647](https://github.com/inexin/Egami/pull/647), [#655](https://github.com/inexin/Egami/pull/655)).
- **Resize and geometry** ([#761](https://github.com/inexin/Egami/pull/761)). Float resizes keep values above 1, very large
  reductions give other pixels, YUV resize follows chroma siting, and `AutoOrient` after a turn in the same chain does
  nothing. `ToneMap` keeps alpha and drops the ICC profile and gain map.
- **`ConvertColor<T>` and `Raster.Stack`** drop the gain map ([#746](https://github.com/inexin/Egami/pull/746)).
- **Butteraugli** gives a real score for pictures under 8 pixels, where `butteraugli_main` gives 0
  ([#740](https://github.com/inexin/Egami/pull/740)).
- **`Bgra8` pictures** keep red and blue in place in `Flatten`, `Vignette`, `DropShadow` and other operations that swapped
  them ([#740](https://github.com/inexin/Egami/pull/740)).

## Drawing, text and fonts

- **Drawing** ([#738](https://github.com/inexin/Egami/pull/738), [#764](https://github.com/inexin/Egami/pull/764)). Images
  with transparency drawn onto canvases without alpha are now blended. Pictures with CMYK images are saved in `.egdr` 1.3,
  which Egami.Drawing 1.7 and older cannot open. Setting `SolidPaint.Color` drops the paint's inks. Some gradients, noise,
  shadows, thin lines and text draw different pixels.
- **Fonts** ([#731](https://github.com/inexin/Egami/pull/731), [#756](https://github.com/inexin/Egami/pull/756)). Static CFF
  subsets throw `NotSupportedException` past 256 differing font dicts. `.edict` word lists over 16 MiB are refused. Some
  hinted pixels, italic matching and vertical advances differ.
- **Paragraph layout** ([#765](https://github.com/inexin/Egami/pull/765)). Line breaks and widths change for hanging
  punctuation, lines that start with an opening mark, justified Chinese and Japanese and very long paragraphs.

## SVG, CSS and vector drawings

- **CSS and SVG** ([#732](https://github.com/inexin/Egami/pull/732), [#757](https://github.com/inexin/Egami/pull/757),
  [#762](https://github.com/inexin/Egami/pull/762)). Invalid CSS declarations are dropped. CSS `width`, `height`, `x`, `y`,
  `r` and `d` win over the attributes. Right-to-left text moves to the other side of its anchor. `blur()` and `drop-shadow()`
  reach past the box. Saved SVG has more decimals on scaled canvases, and embedded images lose their metadata.
- **Metafiles** ([#730](https://github.com/inexin/Egami/pull/730), [#759](https://github.com/inexin/Egami/pull/759)).
  `MaxTotalBytes` caps all bitmaps of one playback. `EmfCanvas` draws images that hold a filtered layer at one pixel per unit
  and writes some other records.
- **OpenDocument, CorelDRAW and Lottie** ([#729](https://github.com/inexin/Egami/pull/729),
  [#739](https://github.com/inexin/Egami/pull/739), [#758](https://github.com/inexin/Egami/pull/758)). Several things draw
  closer to LibreOffice and CorelDRAW, such as automatic text color, arrowheads and stretched SVG pictures.
- **More SVG and OpenDocument fixes** ([#775](https://github.com/inexin/Egami/pull/775)). SVG `Freeze` also writes an
  animated `r`, `width`, `d` and similar into `style` where a style sheet or `style` attribute sets it. Letters that went
  missing where ligatures of two fonts overlap are now drawn. `hue-rotate()` angles beyond 1e15 degrees either way are
  clamped. Some content that threw `ArgumentException` now draws, without the stroke or paint it could not use.

## Barcodes, OCR and tracing

- **Code 39** reads as printed. Set `BarcodeReaderOptions.Code39FullAscii` to decode the pairs
  ([#734](https://github.com/inexin/Egami/pull/734)).
- **Micro QR** refuses Japanese text that Kanji mode cannot hold ([#734](https://github.com/inexin/Egami/pull/734)).
- A linear barcode seen on only one scan line of a searched picture is no longer returned. A few damaged PDF417 symbols no
  longer read. Tracing very large pixel art can throw `LimitExceededException`
  ([#734](https://github.com/inexin/Egami/pull/734), [#760](https://github.com/inexin/Egami/pull/760)).

## The egami command

([#735](https://github.com/inexin/Egami/pull/735), [#763](https://github.com/inexin/Egami/pull/763))

- No command writes over a file it reads without `--in-place`.
- `font convert` and `font subset` exit 2 for an output name without a font extension, unless you give `--format`.
- `dicom anonymize --key` needs 16 bytes.
- `run` refuses several inputs to standard output.
- `compare` exits 1 when later frames or frame counts differ.
- `--strip` also removes the map position and other TIFF tags.
- Editing a block-compressed DDS or KTX 2 asks for `--reencode`.

## Egami.SystemDrawing

([#736](https://github.com/inexin/Egami/pull/736), [#766](https://github.com/inexin/Egami/pull/766))

- Saved JPEG and TIFF files now carry the EXIF property items, **the GPS position included**.
- `AsRaster()` of a bottom-up bitmap is a copy, and `Graphics.Canvas` throws for one.
- `DrawImage` with an effect uses the pixel size, as GDI+ does.
- Right-to-left text is drawn in visual order.
- Too long palettes, unknown `ColorAdjustType` values and too many `SurroundColors` throw `ArgumentException`.
