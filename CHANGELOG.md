# Changelog

All notable changes to Egami are listed here. Egami follows [Semantic Versioning](https://semver.org): from 1.0, public API
changes that break code come only in a new major version.

> From the first pull request after 21 December 2026 this file is no longer edited. The notes of a release are the GitHub
> release notes, generated from the titles of the merged pull requests. What is listed here stays as history.

## Unreleased

- Egami.Formats.Extended: reads Canon CRW raw files (the EOS D30, D60, 10D, 300D and Digital Rebel, and the PowerShot G1 and G6)
  and Minolta MRW (the Dynax, Maxxum and Alpha 5D and 7D, DiMAGE 5 and A2). The CRW mosaics are those craft-raw's decoder
  gives, which match Adobe DNG Converter's bit for bit; so are the MRW ones. The PowerShot G5's coding is refused, and the G1's
  complementary-colour sensor reads as a mosaic but does not develop. The camera table has a line for each body.
- Egami.Formats.Extended: reads Epson ERF (R-D1, R-D1s, R-D1x), Mamiya MEF (ZD, from the layout only: no camera file was
  tested) and Hasselblad 3FR and FFF, including the lossless JPEG with selection value 8. ERF and MEF files record no white
  balance, so a develop measures it from the embedded preview, or uses daylight with a `Raw.WhiteBalanceDaylight` warning.
  `RawFormat.Info.Extensions` gains `erf`, `mef`, `3fr` and `fff`, and the camera table 16 Epson and Hasselblad rows.
- Egami.Formats.Extended: reads GoPro GPR raw files (the HERO5 to HERO11 Black and the Fusion), a DNG whose raw data is VC-5
  (compression 9). Mosaics are bit for bit those GoPro's decoder writes. A zero AsShotNeutral counts as none, and the HERO7 and
  HERO10 develop with Adobe's measured colour matrices.
- Egami.Formats.Extended: Nikon Z 6 and Z 7 raws of the larger sizes (the full-size 3:2 and the DX crop) are cropped as Adobe
  DNG Converter crops them, not 16 to 32 pixels too big, and the camera table keeps a line for each raw size of a body, with
  the bit depth its levels were measured on, so 14-bit NEFs of bodies whose line came from a 12-bit file (D4S, Z 6 and Z 7)
  develop with the right levels, not far from Adobe's. Re-measured: D810, D850, D500, D6, Z 50II, Z 5II and Z 6III.
- Egami.Formats.Extended: reads packed uncompressed Nikon NEFs (12 and 14 bit, which threw `NotSupportedException`) and Nikon's
  small raws (sNEF, of the D810 and D4S, which failed as corrupt). A small raw is LinearRaw, so `RawOutput.Mosaic`
  gives `Rgb16`.
- Egami.Cli: `egami show` draws pictures in the terminal, fitted to the window: Sixel where the terminal says it draws it,
  else Unicode half blocks in 24-bit color (16 colors in a plain Windows console), with `--width`, `--height`, `--protocol`,
  `--frame`, `--play` for animations and `--font-cell` for the shape in terminals that stretch Sixel. Soft transparency is
  blended onto the terminal's background color. It is not an MCP tool. Egami.Cli.Host has the terminal code, for the other tools.
- Egami.Formats.Extended: loading a camera raw uses less memory (a mosaic load of a 60 megapixel file peaks at about
  1 to 1.8 times the mosaic instead of 3.3 to 4.4 times).
- Egami.Formats.Extended: reads Sony ARW6, the Compressed and Compressed (HQ) raw of the ILCE-7RM6 and ILCE-7M5. The
  12-bit Compressed mode is refused.
- Egami.Formats.Extended: a develop and a DNG conversion apply the lens corrections a camera records in the raw file:
  Panasonic's distortion, Fujifilm's distortion and vignetting, and Sony's and Nikon Z's distortion, the last three on checked
  bodies. `RawReaderOptions.LensCorrections` turns them off. They take the place of a matching lens profile, so those files
  develop differently than before.
- Egami.Formats.Extended: reads and writes Sixel (`.six`, `.sixel`), DEC's terminal graphics: `SixelFormat`,
  `SixelReaderOptions`, `SixelWriterOptions`, `SixelDetails` and `WithSixel()`, part of `WithExtendedFormats()`. Several
  sixel strings are frames, `IndexedImage` keeps register numbers, and the writer quantizes to at most 256 colors.
- Egami.Formats.Extended: 14-bit uncompressed RAFs of Fujifilm's Bayer bodies (the X-A5) no longer decode as noise.
- Egami: `RasterInfo.LayerCount`, the number of layers and groups a probe of an XCF, OpenRaster, Krita or Paint.NET file
  finds.
- Egami.Cli: `egami layers` takes XCF, OpenRaster, Krita and Paint.NET files as well as PSD and PSB; `layers.json` gains
  `format`, and `egami info` shows the number of layers.

## Egami.Formats.Extended 1.8.0 (unreleased)

### PICT

- Reads Macintosh PICT pictures (`.pict`, `.pct`, `.pic`; versions 1, 2 and extended 2, with or without the 512-byte file
  header): `PictFormat`, `PictReaderOptions` (`QuickDraw`, `ScreenDepth`, `Resolution`, `Fonts`, `TextFallback`,
  `PreserveAlpha`), `PictResolution`, `QuickDrawVersion`, `FontLibrary`, `ITextFallback` and `WithPict()`, part of
  `WithExtendedFormats()`. Load draws the picture with a software QuickDraw that reproduces Mac OS 9's or the 68k ROM's integer
  behaviour (regions, patterns, transfer modes, CopyBits scaling, pixel maps of every depth, screens of 1 to 16 bits, text from
  the bitmap fonts of a Macintosh you supply) at the picture frame's size and 72 dpi. QuickTime still images inside a picture
  decode with the package's own codecs (Animation, Cinepak, Apple Video, Graphics, Planar RGB, raw, YUV, TGA) and with Egami's
  readers for JPEG, PNG, GIF, TIFF, WebP and BMP. PICT is read only.

### Layered files

- Reads OpenRaster (`.ora`): `OpenRasterFormat` and `WithOpenRaster()`, part of `WithExtendedFormats()`. Load gives the
  picture the app stored (`mergedimage.png`), else the flattened layers.
- `LayeredImage.ReadLayers` reads the layers of OpenRaster, PSD and PSB files as a `LayeredDocument`: each layer's pixels,
  place, mask, group and settings, `Flatten` with changed settings, and the stored picture as `Merged`.
- Reads GIMP's XCF (`.xcf`, `.xcf.gz`, `.xcf.xz`), versions 0 to 26: `XcfFormat` and `WithXcf()`, part of
  `WithExtendedFormats()`. Load flattens the layers with GIMP's layer modes, blend and composite spaces, masks and groups, at
  the image's depth. `ReadLayers` reads XCF too; GIMP 3's filters are listed in `LayeredLayer.Filters`.
- Reads Krita's `.kra` and `.krz`: `KritaFormat` and `WithKrita()`, part of `WithExtendedFormats()`. Load gives the stored
  picture, else the flattened layers. `LayeredImage.ReadLayers` reads layers, groups, transparency masks, inherit alpha and
  blend modes; filter layers and masks are kept in `LayeredLayer.Filters`.
- Reads Paint.NET's `.pdn` (version 3 and later): `PdnFormat` and `WithPaintNet()`, part of `WithExtendedFormats()`. Load
  flattens the layers with Paint.NET's 14 blend modes; `LayeredImage.ReadLayers` reads them.
- Flattening applies GIMP 3's non-destructive filters and Krita's filter layers and masks: Gaussian blur, levels, curves,
  hue-saturation, brightness-contrast, invert, desaturate and drop shadow (Krita has no brightness-contrast or drop shadow
  filter). Any other filter is left out, and a warning names it.

## Egami.Drawing 1.8.0 (unreleased)

### Corner shapes

- `RoundRect` takes `CornerShapes`, CSS's `corner-shape`: each corner round, squircle, square, bevel, scoop, notch or
  `CornerShape.Superellipse(k)`. `CornerShape.Lerp` interpolates as CSS does, and concave corners scale the radii so opposite
  corners do not cross.
- `Path.RoundRectContour` gives CSS's border contour path at any insets or outsets: inner border edges, shadow spread and
  overflow clip edges.
- Raster, PDF, SVG, EMF, ink and recorded output draw shaped corners as paths; `.egdr` files are unchanged in format. Round
  corners draw as before.

### Variable-width strokes

- `Stroke.Widths` takes a `WidthProfile`: widths at positions along each contour, as multiples of `Stroke.Width`, for tapered
  ends, swelling brush lines and pen pressure. The stroke is what a round pen leaves when it grows and shrinks along the path;
  corners take the join and ends the cap at the width there.
- Profiles by fraction of the length (`Create`), by distance from either end (`AtDistances`), by the path's points
  (`PerPoint`, for recorded pen pressure) and tapered ends (`Taper`); `WidthStop` can give each side its own width. Dashes
  take the widths of the stretch they come from.
- The raster canvas, `Stroke.ToPath` and recorded pictures keep the profile; PDF, SVG, EMF and ink canvases get the outline
  as curves to fill. `.egdr` files are now version 1.2: older readers draw the outline.
- Centre-line tracing gives a stroke whose ink changes width a profile (`TracedShape.Widths`), unless
  `TraceOptions.StrokeWidth` sets one width.
- New types `WidthProfile`, `WidthStop`, `WidthInterpolation` and `WidthProfileKind`. Strokes without a profile draw as
  before.

## Egami.Css 1.8.0 (unreleased)

### Corner shapes

- The default registry has CSS Borders 4 `corner-shape`: the four `corner-*-shape` longhands, the shorthands
  `corner-shape`, `corner-top-shape` and the other sides, and `corner`, `corner-top` and `corner-top-left` (and the other
  sides and corners), which set shapes and `border-radius` together.
- `CssComputedStyle.TryGetCornerShape` gives a shape's superellipse parameter. The flow-relative forms are not supported.

## Egami and Egami.Svg 1.8.0 (unreleased)

- Egami: `Raster.ReadContentCredentials` reads the C2PA manifest store (Content Credentials) of JPEG, PNG, TIFF, DNG, GIF, WebP,
  HEIF, HEIC, AVIF and JPEG XL files and of .c2pa sidecars, without decoding pixels or using the network: the manifests,
  claims and standard assertions, and the URI of a remote store. Reading verifies nothing.
- Egami: `C2paManifestStore.VerifySignatures` checks claim signatures (ECDSA, RSA-PSS, Ed25519 and ML-DSA), the signing
  certificate and its path to trust anchors the app gives, RFC 3161 time stamps and OCSP revocation, with the specification's
  status codes. No trust list is included, and the network is used only for online OCSP, when `ContentCredentialsOptions.Http`
  is set.
- Egami: `Raster.VerifyContentCredentials` validates a file against its Content Credentials: assertion hashes and rules,
  ingredient manifests and redactions, and the data, box, BMFF (with Merkle trees), multi-asset and collection hashes. The
  result has the specification's validation state and status codes, and `ToJson` writes it as crJSON.
- Egami.Svg: `SvgDocument.ReadContentCredentials` reads the store an SVG document carries.
- Egami: `C2paTrustAnchor.ReadJson` reads a trust list in JSON (ETSI TS 119 602), such as the C2PA trust list, with the
  periods each authority was trusted in.
- Egami: `MetadataEditOptions.ContentCredentials` can take a file's Content Credentials out (`ContentCredentialsEdit.Remove`),
  and `MetadataEditResult.RemovedContentCredentials` says so. The warning for kept credentials now says whether they verified
  before the edit.
- Egami.Cli: `egami credentials show` and `egami credentials verify` (`--trust`, `--trust-other`, `--tsa-trust`, `--online`,
  `--json` for crJSON), also MCP tools.
- Egami.Cli: `egami metadata strip`, `set` and `copy` take `--remove-credentials`, which takes a file's Content Credentials out.
- Egami: `Raster.SignContentCredentials` (and `SignContentCredentialsAsync`) adds a signed C2PA manifest to a JPEG or PNG
  file, or writes one as a `.c2pa` sidecar for any format. `C2paSigner` signs with .NET's `ECDsa` (ES256, ES384, ES512,
  ESP256, ESP384, ESP512), `RSA` (PS256, PS384, PS512) and `MLDsa` keys, or through a callback (Ed25519, hardware and cloud
  keys). `C2paManifestBuilder` has the title, generator, actions, ingredients and custom assertions; the file's own credentials
  become the parent ingredient, with what a check of them found. No time stamp or OCSP response is added yet: a
  `Signing.NoTimeStamp` warning says so.
- Egami: `Raster.SignContentCredentials` writes the store into TIFF, BigTIFF and DNG, GIF, WebP, JPEG XL (a bare codestream is
  put in a container), HEIF, HEIC and AVIF files too, and into JPEGs with extra pictures (Ultra HDR, MPF), whose picture
  offsets it keeps correct. A HEIF file's store is a `uuid` box after `ftyp` with a BMFF hash (v3, A.5.5) over the whole file,
  and the offsets of `iloc`, `stco` and `co64` follow the box. It refuses fragmented files (`moof`, `sidx`), and writes no box
  hash (`c2pa.hash.boxes`). `MediaType` sniffing of a HEIF file no longer reads the file whole.
- Egami: `MetadataEditOptions.Sign` (`MetadataEditSigning`) signs the file an edit writes: the metadata is written once and the
  manifest once, without decoding a pixel. The file's credentials are checked first and kept as the parent of a standard
  manifest (not an update manifest, which C2PA 2.5 11.3.3 does not allow here) whose actions are `c2pa.opened`, yours and
  `c2pa.edited.metadata`. It replaces the stale-credentials warning (`Metadata.ContentCredentialsInvalid`).
  `MetadataEditResult.Signing` says what was signed.
- Egami.Svg: `SvgDocument.SignContentCredentials` (and `SignContentCredentialsAsync`) signs a finished SVG file: the store is
  the Base64 text of a `c2pa:manifest` element in the `metadata` element (A.3.3), every other byte of the file stays, and a
  data hash covers all of it but the text. `SvgDocument.VerifyContentCredentials` checks a signed file against its hard binding.
- Egami: the fast blur (`BlurMethod.Fast`) is faster at large sigma on 8-bit pixel types, and with it the glow
  effects and Egami.Drawing's mask blurs: from sigma 8 up (24 in linear light) it blurs a scaled-down copy. Results are within
  one 8-bit level of 1.7.0's.
- Egami: `Blur(sigma)` is faster from sigma 8 up on opaque 8-bit images blurred on their encoded values: it runs a
  recursive Gaussian filter (Deriche, 1993) on a scaled-down copy, at a cost that does not grow with sigma. Results are within
  one 8-bit level of 1.7.0's.
- Egami: `Blur(sigma)` is also faster below sigma 8 on opaque 8-bit images blurred on their encoded values: the kernel runs in
  16-bit fixed point, adding the two taps at each distance before one multiply. Results are within one 8-bit level of 1.7.0's.

## Egami train 1.7.0, Egami.Metafiles 1.2.0, Egami.SystemDrawing 1.0.0-preview.6, Egami.VectorFormats 0.1.0-preview.2 (2026-12-18)

The release train (Egami, Egami.Drawing, Egami.Fonts, Egami.Svg, Egami.Css, Egami.Heic, Egami.Formats.Extended and
Egami.Cli) moves to 1.7.0 together. It adds API and removes none, so code built against 1.6.0 keeps working. The sections
below list the changes package by package.

- Highlights: JPEG XR reading; reading and editing metadata without decoding or re-encoding pixels; palette indices of
  indexed files (`IndexedImage.Load`); pixels as machine learning tensors; a managed Deflate encoder (libdeflate 1.27),
  now behind the PNG, TIFF and other writers; Cloud Optimized GeoTIFF writing and `HttpRangeStream`; JBIG2 writing and
  `DjVuBook`; faster JPEG XL and HEVC decoding; Type 1, TeX and Macintosh fonts; paragraph indents and East Asian line
  breaking in Egami.Fonts; and the matching `egami` commands.
- PNG and TIFF writers compress at level 6 by default (it was 5) with the new encoder, so their files differ from 1.6.0's
  byte for byte at default settings; the pixels do not.
- Egami.Metafiles 1.2.0 reads CGM. It needs the 1.7.0 train.
- Egami.SystemDrawing 1.0.0-preview.6 loads indexed PNG, GIF, BMP and TIFF files with the palette indices they store. It stays a
  preview and needs the 1.7.0 train and Egami.Metafiles 1.2.0.
- Egami.VectorFormats 0.1.0-preview.2 draws ODG and CorelDRAW first-line indents. It stays a preview, and needs the 1.7.0
  train and Egami.Metafiles 1.2.0.
- Egami.Svg and Egami.Css have no changes and ship as 1.7.0 to keep the train together. Egami.Heic and
  Egami.Formats.Extended depend on exactly Egami 1.7.0.
- Egami.Video, its codec packages, Egami.Video.Hardware, Egami.Barcodes, Egami.Fonts.Substitutes and Egami.Cli.Host
  are not part of this release. Egami.Css stays unlisted on NuGet.

## Egami and Egami.Formats.Extended 1.7.0 (2026-12-18)

- Egami: `IndexedImage.Create` makes an image from palette indices and a palette, and `IndexedImage.Save` writes it to PNG, GIF,
  BMP, TGA or TIFF with the indices and palette exactly as given, at the smallest bit depth that holds them unless the format's
  options say otherwise. `egami convert` keeps the indices and palette of a palette image written to one of those formats with no
  other step, `egami info` and the MCP `info` tool show the index depth and palette size (`bitsPerIndex` and `paletteColors` in
  `info --json`), and Egami.SystemDrawing loads indexed PNG, GIF, BMP and TIFF files with the indices they store.
- Egami: lossy JPEG XL decodes with less work in its restoration filters: blocks the edge-preserving filter leaves as they
  are are now skipped, and it and Gaborish run faster. The pixels are the same.
- Egami and Egami.Formats.Extended: `IndexedImage.Load` reads the palette indices a PNG, GIF, BMP, TGA, TIFF, ICO, CUR, PSD or
  PCX file stores, without turning them into colors, and
  `IndexedAnimation.Load` every frame of a GIF or palette APNG as stored. `IndexedImage` also gains `BitsPerIndex`,
  `Metadata` and `ToRaster`, `RasterInfo.BitsPerIndex` says how many bits a file's indices take, and `TgaDetails`,
  `TiffDetails`, `IcoDetails` and `PsdDetails` gain `Palette`.
- Egami: `Raster.CopyToTensor` writes a raster, or a batch of them, as the float or `Half` input of a machine learning model
  (planes or interleaved; RGB, BGR, gray or with alpha; a mean and standard deviation per channel, with presets for ImageNet,
  CLIP, -1 to 1 and Caffe). `Raster.FromTensor` turns a model's output back into a raster, and `Raster.FromClassScores` a
  segmentation model's scores into a class map.
- Egami: reads JPEG XR (ITU-T T.832, HD Photo; `.jxr`, `.wdp`, `.hdp`, and JPX files that hold it): every pixel format,
  from black and white to floating point, CMYK and up to eight channels, in spatial and frequency order, with every overlap
  mode and chroma subsampling, tiles and alpha, and HD Photo 1.0 streams, bit for bit as Microsoft's jxrlib decodes them.
  `JpegXrFormat.Info` is in `EgamiContext.Default`; `JpegXrReaderOptions` can ask for the channels as stored. Regions and
  1/4 and 1/16 sizes (`ReaderOptions.Region`, `MinimumSize`) and decodes without the finer bands
  (`JpegXrReaderOptions.Bands`) parse only what they need, several threads decode as one does, and the transforms are
  vectorized.
- Egami: recompressed JPEG frames in JPEG XL files decode with about half the instructions and much less memory, on one
  thread and on several. The pixels are unchanged.
- Egami: `Raster.ReadMetadata` and `ReadMetadataAsync` read a file's metadata without decoding any pixel.
- Egami: `Raster.EditMetadata` changes the EXIF, XMP, IPTC, ICC profile, text and resolution of JPEG, PNG, APNG, WebP,
  GIF, TIFF (BigTIFF too), PSD and PSB files without re-encoding their pixels, replacing a file in one step or copying a
  stream. `MetadataEditOptions` limits what may change, and its `KeepOtherData` can leave out a JPEG's images after the first
  and the segments that are not metadata.
- Egami.Formats.Extended: DNG files can be edited the same way.
- Egami: AVIF, HEIC and JPEG XL files can be edited the same way. Coded images are copied byte for byte.
- Egami: AVIF and HEIC image sequences now give the EXIF and XMP of their primary image.
- Egami: a damaged edit list in an AVIF or HEIC sequence raises `CorruptDataException`, not `IndexOutOfRangeException`.
- Egami: an AVIF or HEIC file whose `iloc` box lists more extents than the file has bytes is refused at once. Before, a
  small hostile file could keep the reader busy for billions of steps.
- Egami: `RasterMetadata.SetCopyright`, `SetArtist`, `SetDescription`, `SetKeywords`, `SetRating`, `SetDateTaken`,
  `SetOrientation` and `RemoveGps` keep EXIF, XMP and IPTC in step.
- Egami: XMP packets padded with zero bytes, as Fujifilm cameras write them, are read. Before, they were reported damaged and
  their properties were not available.
- Egami: an edited EXIF block keeps the maker note at its old offset and lays the rest out around it, so offsets inside the
  note stay right. Before, the note moved once the values before it grew past it.
- Egami.Drawing: `Path.Simplify`, `Op` and `Combine` no longer slow down on curves that lie on top of each other, such as a
  contour drawn many times at one place (100 copies took half a minute), and no longer leave such curves cut into many pieces.
- Egami: `ColorPrimaries.IsValid` also requires the white point inside the primaries' triangle, with positive cone responses.
  Before, a JPEG XL or Radiance XYZE file with the white on an edge or a corner threw `InvalidOperationException` (found by
  fuzzing, #579). Readers now treat such primaries as they do a flat triangle, and `ColorProfile.Create` throws its
  `ArgumentException` for them.
- Egami: `DeflateCompressor`, a managed Deflate encoder ported from libdeflate 1.27, whose output it matches byte for byte at
  every level from 0 (stored) to 12 (near-optimal), raw or framed as zlib or gzip (`DeflateFormat`). A compressor is reused
  across inputs and allocates nothing after it is made.
- Egami: `DeflateWriteStream`, a write-only stream that compresses into another stream with `DeflateCompressor`, raw, zlib or
  gzip. It compresses chunks (64 KiB up to `DeflateWriteStream.WholeStream`, 1 MiB by default), each with the 32 KiB before it
  as history so matches cross chunk edges, and chunks join without padding. A stream of at most one chunk, or one at
  `WholeStream`, is byte for byte libdeflate's output; the bytes never depend on how the data was cut into writes.
- Egami: the PNG and TIFF writers, and the EXR ZIP, KTX 2 zlib, DNG, DICOM Deflated, WOFF 1 and word-dictionary writers, compress
  with this encoder instead of the runtime's zlib. `PngWriterOptions.CompressionLevel` and `TiffWriterOptions.CompressionLevel`
  run from 0 to 12 (they stopped at 9) and default to 6 (they were 5); `PngWriterOptions.CompressionChunkSize` sets how much
  PNG image data is compressed at once. The `HuffmanOnly` and `RunLengthEncoding` PNG strategies are Egami's own parsers (the
  second after fdeflate's run-length mode); `Auto`, `Standard` and `Filtered` use the level's parser. With
  `ParallelCompression` each band now sees the 32 KiB before it as history. Files written are different bytes from 1.6's, and
  usually smaller at the same level: photographs about 1% smaller at about the same speed, flat images such as screenshots
  about 15% smaller but up to 4 times as slow to save, and some noisy images a few percent larger.
  `Ktx2WriterOptions.CompressionLevel` takes zlib levels up to 12.
- Egami: 1-bit TIFF and COG pages are written at Deflate level 7 when `TiffWriterOptions.CompressionLevel` is not set (what
  GDAL's level 6 is in libdeflate), so they are about the size of GDAL's. A set level applies as given.
- Egami: `SafetyLimits.MaxPixels` limits the pixels a load decodes rather than the image's size. A `Region` or `MinimumSize`
  read of a tiled or stripped TIFF decodes only the tiles or strips it touches, in the overview it reads, and counts only
  those, so a 512 × 512 window or an overview of a 20000 × 20000 Cloud Optimized GeoTIFF loads with the default limits;
  loading the whole image still throws. `Raster.Probe` of a TIFF checks `MaxWidth` and `MaxHeight` only. Formats that decode
  the whole image for any read check its whole size as before.
- Egami: Cloud Optimized GeoTIFF writing. `TiffWriterOptions.CloudOptimized` writes GDAL's COG layout: 512-pixel tiles,
  overviews in the main IFD chain (`OverviewFilter`, Bicubic by default; `OverviewCount`, by default until one tile holds the
  smallest), every IFD before the data, the smallest overview's tiles first, and GDAL's structural metadata with each tile's
  size before it and its last 4 bytes after it. The geo reference goes in the full image's IFD only. Overviews are made as rows
  arrive, so Save, SaveAsync, row encoders and `TiffImage.WriteBands` all write COGs, BigTIFF when the file passes 4 GB.
  `TiffImage.CheckCloudOptimized` checks a file's layout as GDAL's validator does (`CloudOptimizedCheck`), and
  `TiffDetails.IsCloudOptimized` says whether a loaded file is one. The full image keeps its EXIF, GPS and Interoperability
  sub-IFDs, placed after the IFDs.
- Egami: reading a TIFF keeps the EXIF Interoperability sub-IFD when its pointer has the type IFD or IFD8, as Egami writes it;
  it was dropped before.
- Egami: Cloud Optimized GeoTIFF overviews leave out no-data. With a `GeoReference.NoData` value, samples equal to it (and NaN)
  weigh nothing in the overviews, for integer and float samples: where a filter reaches one, its positive weights are
  renormalised over the valid samples, so an elevation model's edges do not bleed or overshoot, and an overview pixel with no
  valid sample is the no-data value. Elsewhere the overviews are as before.
- Egami: a COG save holds its compressed tiles in memory up to 256 MB, then in a temporary file deleted when the save ends,
  fails or is cancelled; the file written is the same. With `ParallelCompression` the overviews are filtered on several threads
  too: an 8000 × 8000 RGB COG with Deflate saves in 1.25 s rather than 3.1 s on 24 threads, the same file.
- Egami: COGs as GDAL 3.9 writes them. Overviews halve rounded down (1537 wide gives 768, not 769); `Box` overviews weigh the
  share of each source pixel a pixel's area covers and `Nearest` ones take the pixel under its centre, the top-left of each
  2 × 2; edge tiles are padded with zeros; every overview IFD carries GDAL_NODATA; and an overview pixel whose own 2 × 2 is all
  no-data is no-data. LZW COGs come out the size of GDAL's, and the layout gate's 9 misses pass. A reduced read
  (`MinimumSize`) uses overviews sized either way. Plain TIFFs are written as before.
- Egami: `HttpRangeStream` (Egami.Streaming), a read-only, seekable stream over a file on a web server, read with HTTP range
  requests through System.Net.Http and an optional `HttpClient`. `Raster.Load`, `Raster.Probe`, their asynchronous forms and
  `RasterDecoder` read only what they need from it: a probe of a COG takes one request, a 512 × 512 window two or three (the
  header, then one per row of tiles, a row's tiles joined), and asynchronous loads read it on the thread pool instead of reading
  the whole stream first. A server that ignores Range is read whole up to 16 MB, else `NotSupportedException`; a file changed on
  the server (its ETag) is an `IOException`. `CloudOptimizedCheck.Overviews` gives the overview sizes.

- Egami: JBIG2 writing. `Jbig2Encoder` codes bilevel pages losslessly with the MQ arithmetic coder: `Encode(rows, width,
  height)` as one generic region (template 0, typical prediction), 30 to 45 % smaller than CCITT Group 4 on scanned text;
  `Encode(Jbig2Page, shared)` as a symbol dictionary and a text region from `Jbig2Symbol`s and `Jbig2Placement`s the caller
  has, with shared symbols coded once by `EncodeGlobals` for a PDF's /JBIG2Globals stream. `Encode` gives T.88's embedded form
  (a PDF's /JBIG2Decode stream) and `EncodeFile` a standalone .jb2 file. Every page written decodes bit for bit in Egami,
  PDFBox's decoder, jbig2dec and Poppler.
- Egami.Formats.Extended: `DjVuBook` reads a DjVu document as its parts rather than as pictures, from a path, a stream or
  bytes: per page (`DjVuPage`) the JB2 shapes and blits (`DjVuShape`, `DjVuBlit`, shared dictionaries as one
  `DjVuSharedShapes` per document), the FGbz palette, the background and foreground at their stored size with their
  subsampling and, for JPEG and JPEG 2000 layers, their own bytes (`DjVuLayerImage`), the hidden text, metadata, page title
  and hyperlinks (`DjVuLink`, `DjVuLinkShape`); and the document's bookmarks (`DjVuBookmark`). Painting the parts gives the
  page `Raster.Load` gives, bit for bit, on every corpus page; links, bookmarks and titles match `djvused`.
- Egami: `InpaintMethod.Patch` no longer copies a far-off fragment into a hole that only fits at its edge, such as a balloon into
  the sky or a face into foliage. On its smallest level the match also weighs the copied pixels against a smooth fill of the hole
  and, a little, the distance to the target; each larger level weighs them against the fill one level up; and that smallest level
  is now up to 384 pixels on its longer side (was 256). On the egami-compare gates (Kodak's 24 photos, blob and logo holes) the
  wrong-fragment fills drop from 18 of 48 holes to 1. Patch fills change; the API does not.
- Egami: lossy JPEG XL decodes faster: a one-block colour channel with no detail is filled with its value instead of being
  dequantized and transformed. The pixels are the same.

## Egami.Metafiles 1.2.0 (2026-12-18)

- CGM (ISO/IEC 8632) in the binary and clear text encodings: `Metafile.Load` reads a picture, and the new `Metafile.LoadAll`
  every picture of a file (`MetafileKind.Cgm`). Lines, markers, polygons and polygon sets, rectangles, circles, ellipses and
  their arcs, and text are drawn with their attributes and bundles; so are line and edge types of the file's own, caps and
  joins, hatches, patterns, geometric patterns and gradient interiors, closed figures, compound lines, clipping modes,
  protection regions, segments and the two ESCAPEs of WebCGM (transparent cell colour and alpha); parabolic, hyperbolic, B-spline, NURB and Bezier curves; text on a
  compound text path; cell arrays (packed or run length, with a transparent cell colour) and tile arrays (bitmap, run length,
  CCITT, JPEG and PNG tiles). The cells of a picture are bounded by the context's `SafetyLimits.MaxPixels`. Symbols of
  symbol libraries are not drawn, and every element left out is named in a warning.
- CGM application structures and their WebCGM 2.1 attributes: the new `Metafile.Objects` lists a picture's objects
  (`MetafileObject`: type, identifier, names, links as `MetafileLink`, hotspot region, view context, tool tip, text, layer,
  visibility and interactivity), and what is not visible is not drawn.
- `MetafileFormat` reads CGM: registered in a context, `Raster.Load` and `Raster.Probe` take `.cgm` files (`image/cgm`), and
  so do the `egami` command and its MCP server.
- `EmfCanvas` no longer stalls on a nonzero path with many overlapping parts, such as a glyph run drawn thousands of times at
  one point. Repeated copies of its contours are dropped, groups of contours apart from each other are made overlap-free one
  by one, and a path still past a budget of work is filled as an image in the EMF+ part and as vectors in the GDI part, with a
  `Metafile.FallbackImage` warning. A clip past the budget is written as it is, with its winding flag.
- `EmfCanvas` no longer overflows the stack on a clip made under a transform with no inverse, such as a scale by zero.
- `EmfCanvas` is much faster with many calls that blend with what is beneath them, such as shapes with the Multiply blend mode:
  once drawing what came before again for each has cost enough, it is kept as pixels instead. This takes up
  to 256 MiB for a picture of 16 million pixels at `FallbackScale`; larger pictures, and ones with mask blurs at a scale
  other than 1, are written as before.

## Egami.Heic 1.7.0 (2026-12-18)

- HEVC decoding, for HEIC files and `HevcStreamDecoder`, is a little faster on one thread. Sample adaptive offset no longer
  copies each plane, the parser's and transform's local buffers no longer keep those methods out of the runtime's
  profile-guided compilation, and prediction blocks store their motion in fewer steps. The output is unchanged.
- `HevcStreamDecoder` holds the pictures of 8-bit streams in bytes and interpolates them with byte vector kernels: they take
  about 8 to 20 % less time a frame on one thread on top of the change above, and less memory. 10- and 12-bit streams and
  HEIC images decode as before, and the output is unchanged.
- HEVC decoding on a CPU with AVX2 takes less time again on one thread: the inverse transforms of 8x8 to 32x32 and the
  deblocking filter's boundary strengths are vectorised. The output is unchanged.
- HEVC residual parsing takes fewer branches, so decoding is a little faster on one thread again. The output is unchanged.
- Fixed: a damaged HEVC stream whose pictures change size, chroma format or bit depth without starting a new sequence
  could throw `IndexOutOfRangeException`. Such a reference picture now counts as missing.
- Fixed: `HevcStreamDecoder` with frame threads (`HevcDecoderOptions.FrameThreads`, which Egami.Video.Hevc turns on) could
  give wrong frames, different from run to run, where a block's motion vector pointed above its reference picture: the block
  did not wait for that picture's top rows. One thread was not affected, nor were HEIC images.
- Fixed: the same could happen without SAO where the last row of coding tree blocks is shorter than the others, as at 1080
  lines: a picture's last lines were passed to later pictures before deblocking had finished with them.

## Egami.Cli 1.7.0 (2026-12-18)

- `font info` also describes Type 1 fonts and TeX's TFM, VF, PK, GF, encoding and map files.
- `font convert` also makes OpenType, WOFF2 or WOFF fonts of Type 1 fonts and of TeX fonts given by their TFM file.
- `font convert` and `font info` take font names of an installed TeX Live or MiKTeX with `--tex`. The MCP tools
  `font_convert` and `font_info` follow.
- `egami font convert --loadable` writes a face made loadable as TTF, WOFF or WOFF2 (TTF by default), from a TTF or a
  Macintosh `.dfont` or suitcase; `--face` picks the font of a collection or resource fork, and the command says what it added.
- `egami convert --cog` writes a Cloud Optimized GeoTIFF, as do the other commands that write, the `save` step (`--cog`, `"cog":
  true` in a workflow file) and `egami mcp`'s tools (`cog`); `--set tiff.tile-size`, `tiff.overview-filter`,
  `tiff.overview-count` and `tiff.parallel-compression` choose more. `--cog` with an output that is not TIFF is a usage error.
- `egami info` says whether a TIFF is cloud optimized and lists its overview sizes (a `cog` line, and `cloudOptimized` and
  `overviews` in `--json`), and `egami info --check-cog` checks each file's COG layout as GDAL's validator does, lists every
  error and warning (`cogErrors`, `cogWarnings`), and exits with 1 when a file is not a COG; through MCP that is a result, not
  a failed call.
- `egami metadata set` sets the copyright, artist, description, date taken, keywords, rating and orientation of images, and
  removes their position (`--remove-gps`), without re-encoding them.
- `egami metadata strip` and `copy` edit JPEG, PNG, WebP, GIF, TIFF, DNG, PSD, AVIF, HEIC and JPEG XL files without
  re-encoding, also when blocks are kept, and print what each file got and every warning. A JPEG stripped of everything
  still loses its images after the first (gain maps, depth maps, motion video) and the segments that are not metadata; one
  that keeps a block keeps them. When a position is removed and such images stay, `Metadata.SecondaryImagesKept` says so.
  `--reencode` decodes and writes the image again.
- `egami metadata show` and `copy --from` read metadata without decoding pixels, so files whose pixels Egami.Cli cannot decode
  are read too.
- `egami mcp` has the tool `metadata_set`.

## Egami.SystemDrawing 1.0.0-preview.6 (2026-12-18)

- Indexed PNG, GIF, BMP and TIFF files load with the palette indices they store. Before, the indices were rebuilt by looking
  each pixel's color up in the palette, which gave wrong indices where a palette repeats a color and lost a TIFF palette's
  order. `Bitmap.LockBits` over such an image now gives the file's own indices.

## Egami.VectorFormats 0.1.0-preview.2 (2026-12-18)

- Egami.VectorFormats: ODG and CorelDRAW first-line indents are drawn.

## Egami.Fonts 1.7.0 (2026-12-18)

- Egami.Fonts: paragraph indents. `ParagraphStyle.TextIndent` indents the first line, or with `Hanging` every other line, and
  with `EachLine` the lines after hard breaks too, as CSS `text-indent`; negative sizes outdent. Every line filling, `LineFlow`,
  alignment, justification, ellipsis and intrinsic widths use each line's own room; tab stops stay measured from the box's
  start edge.
- Egami.Fonts: `LoadableFont.Make` makes an OpenType font of a Type 1 font: its CFF conversion with the sfnt tables, a
  character map from its glyph names and encoding, and its widths.
- Egami.Fonts: TeX fonts as typefaces. `TexFont.ToTypeface` makes an OpenType font (CFF) of a TeX font's Type 1, TrueType,
  OpenType, virtual or bitmap glyphs with the TFM file's widths, its ligatures as GSUB and its kerns as GPOS, so text layout,
  drawing, subsetting and embedding can use it; bitmap fonts also get an EBDT strike. `TexFont.TypefaceLimits` says where it
  differs from TeX. Characters go by the Adobe Glyph List names of their glyphs.
- Egami.Fonts: the fonts of a TeX installation. `TexFontLibrary` finds TeX Live and MiKTeX trees and resolves a TFM name to
  a `TexFont` with its outline, virtual or bitmap font; `TexFontMap` reads pdftex, dvips and dvipdfm maps and `TexEncoding`
  `.enc` files (`Font.BadTexMap` and `Font.BadTexEncoding` warnings).
- Egami.Fonts: Type 1 fonts. PFB and PFA files load as a `Typeface` (converted to CFF), and `Type1Font` reads them and the
  charstrings a PostScript interpreter holds (`Font.BadType1` warnings).
- Egami.Fonts: `DviCommandReader` (namespace `Egami.Fonts.TeX`) reads the commands of a DVI file without allocating.
- Egami.Fonts: TeX virtual fonts. `VirtualFont.Load` reads VF files with the checks and repairs of Knuth's VFtoVP: the local
  fonts, and each character's width and packet of DVI commands (`Font.BadVf` warnings).
- Egami.Fonts: TeX bitmap fonts. `TexBitmapFont.Load` reads PK and GF files; each glyph gives its metrics and a
  `Raster<Gray8>` mask of its ink (`Font.BadPk` and `Font.BadGf` warnings).
- Egami.Fonts: TeX font metrics. `TexFontMetrics.Load` (namespace `Egami.Fonts.TeX`) reads TFM files with the checks and repairs of
  Knuth's TFtoPL: header, character sizes, lists and extensible recipes, font parameters (math symbol and extension ones named),
  and the ligature and kern program. `Shape` applies that program to a word as TeX does, with all eight ligature kinds and both
  boundary characters.
- Egami.Fonts: Macintosh script names and character maps. A name record on the Macintosh platform decodes in its script's Mac OS
  encoding (Japanese, Traditional and Simplified Chinese, Korean, Arabic, Hebrew, Greek, Cyrillic, Thai, Central European, and the
  Roman and Cyrillic variants that the record's language picks: Icelandic, Turkish, Croatian, Romanian, Ukrainian), where it was
  skipped unless Roman; so `FamilyName`, `FullName` and `GetNames` of a Japanese or Korean Mac font are their own names. A cmap with
  only Macintosh subtables of those scripts maps Unicode through the script's codes, one- and two-byte (format 0 and format 2), and
  prefers a script's own subtable to Roman. The tables are .NET's Mac code pages with Apple's mapping where the two differ.
  `CharacterMap` still gives the subtable's own codes.
- Egami.Fonts: `LoadableFont.Make` makes a face load on Windows and in other strict loaders. It adds what the face lacks, from what
  it has: a Windows Unicode character map ((3,1), and (3,10) for characters beyond the Basic Multilingual Plane), Windows name
  records for the family, style, unique, full, version and PostScript names, an OS/2 table (version 1) and a post table (version 3),
  and sets the sfnt version of a TrueType font to 0x00010000 (Mac fonts often say `true`); an Apple bitmap-only font's `bhed`,
  `bloc` and `bdat` become `head`, `EBLC` and `EBDT`. Every table the face has is kept, and `LoadableFontResult.Added` lists what
  was made. A Macintosh-only font that Windows' GDI refused (`AddFontResourceEx` adds 0 fonts) loads after it (adds 1). It writes
  one plain font from a collection, a `.dfont` file, a suitcase or a WOFF file too.
- East Asian line breaking and spacing, after CSS Text 4: `LineBreakOptions.NoBreakBefore` and `NoBreakAfter` replace the
  kinsoku rules for wide characters with custom lists, as word processors keep them (an empty list turns the rule off);
  `ParagraphStyle.HangingPunctuation` lets a stop or comma hang past a line's end (`AllowEnd`, `ForceEnd`), with
  `HangingCharacters` for a set of your own; `ParagraphStyle.SpacingTrim` (`TextSpacingTrim`) trims the blank half of
  fullwidth punctuation where it meets more punctuation and at a line's start or end; `ParagraphStyle.Autospace`
  (`TextAutospace`) and `AutospaceSize` put space between ideographs and Latin letters or digits; and
  `ParagraphStyle.CharacterStep` rounds characters' widths up to a character grid; `ParagraphStyle.PunctuationShrink`
  compresses fullwidth punctuation so a justified line fits more. Paragraphs that use none of them lay out as before.
- Fixed: subsets of fonts with huge cmaps are fast and small. A face whose cmap is format 13 (such as AdobeBlank2, which maps
  1.1 million code points to one glyph) keeps format 13, so its subset's cmap takes a few hundred bytes instead of 13 MB, and a
  subset for `SubsetOptions.Characters` looks up only those characters. Format 4 uses the glyph array where that is smaller,
  and is left out (format 12 or 13 alone) when it cannot fit in 64 KB, where it was written damaged before. The characters a
  subset keeps are unchanged.
- Macintosh fonts. `Typeface.FromFile`, `FromStream`, `FromMemory`, `FontLoader.Probe` and `FontLoader.LoadAll` read .dfont files
  and the resource fork of a font suitcase (bytes you pass in, not an HFS fork): each 'sfnt' resource is a face, in the order
  the resource map lists them, picked with `index`, and shares the fork's memory. `FontLoader.Probe` says
  `FontFileKind.ResourceFork` (new), which `Typeface.Container` reports for such a face. `FontCollection.AddFile` and
  `AddDirectory` index .dfont files by extension. Faces that hold only Apple's bitmaps (`bhed`, `bloc` and `bdat`, which have
  the layout of `head`, `EBLC` and `EBDT`) load without a missing-table diagnostic and read through the embedded-bitmap path.
  Bitmap fonts (FONT, NFNT) and QuickDraw are not read.

## Egami.Video 1.5.0 (unreleased)

- Egami.Video.Hevc decodes a little faster on one thread, with unchanged output (the changes of Egami.Heic 1.7.0).
- Egami.Video.H264 decodes a little faster on one thread, with unchanged output.
- Asynchronous packet reading. `IDemuxer.ReadPacketAsync` and `IDemuxer.SeekAsync` read the same packets as `ReadPacket` and
  `Seek`, awaiting the stream instead of blocking a thread on it, and `IDemuxer` is now `IAsyncDisposable`. MP4 and QuickTime
  fetch each packet's exact range from their sample tables; every other container reads ahead by a window of
  `MediaContext.ReadAheadBytes` (1 MiB by default, growing to three times the largest packet seen). A packet larger than what
  was fetched reads the rest with a blocking read, recorded as an `egami.blocking_read` event on the current activity. A seek
  that indexes the file (an AVI without idx1, Matroska without cues, ADTS, MP3, AC-3, FLAC without a seek table, MPEG
  transport streams) awaits that pass too, resuming it where each fetch stopped. A cancelled `ReadPacketAsync` keeps what it
  fetched and returns the same packet when called again; synchronous and asynchronous calls may alternate. The new members are
  default interface members that call the synchronous ones, so a demuxer written outside Egami keeps compiling.
- Asynchronous packet writing. `IMuxer.WritePacketAsync` and `IMuxer.FinishAsync` write the same bytes as `WritePacket` and
  `Finish`, awaiting the output instead of blocking a thread on it, and `IMuxer` is now `IAsyncDisposable`: disposing finishes
  the file as `Dispose` does. Every Egami muxer writes a packet into memory and awaits `WriteAsync` on the output, holding no
  more than it buffered before plus that packet; sizes, durations and indexes patched in place (MP4, Matroska, AVI, WAV, AIFF,
  CAF, FLAC, MP3, IVF) are written by `FinishAsync`, so until then the output is written forward only. MP4 and QuickTime with
  moov first move the media forward with `ReadAsync` and `WriteAsync`, or copy it from their temporary file with
  `CopyToAsync`. `Mp4SegmentWriter` and `HlsPackager` write each segment and playlist through `WriteAsync` and close it with
  `DisposeAsync`. A packet the muxer refuses leaves it as it was; a call that fails or is cancelled after it started writing
  leaves the output part-written and the muxer refusing further calls, and disposing it then only releases it. Synchronous and
  asynchronous calls may alternate. As for demuxers, the new members are default interface members that call the synchronous
  ones.
- Asynchronous frame reading and writing. `VideoReader` and `AudioReader` get `ReadFrameAsync`, `ReadFramesAsync`
  (`VideoReader` also `ReadFramesAsync<TPixel>`) and `SeekAsync`, and are `IAsyncDisposable`; `VideoWriter` gets a
  `WriteFrameAsync` for each `WriteFrame`, `WritePacketAsync`, `WriteAudioAsync` and `FinishAsync`, and `AudioWriter`
  `WriteAsync` and `FinishAsync`, both `IAsyncDisposable`. Only the packet reads and writes are awaited: decoding and encoding
  stay synchronous, on the thread that resumes the call or the codec's own threads, and the frames and bytes are those of the
  synchronous calls. A writer holds the header its container writes at the first frame and awaits it out with that frame's
  packets, so after the open no synchronous write reaches the caller's stream. A cancelled read leaves the reader where it
  was; a cancelled write leaves the file part-written and the writer refusing, and disposing it then closes the output
  without finishing it. Synchronous and asynchronous calls may alternate.
- `MediaFile.RemuxAsync`, for files and for streams, copies packets as `Remux` does, awaiting each read and write, with
  progress and cancellation. `MediaFile.TranscodeAsync`, `AudioFilters.NormalizeLoudnessAsync` and `AudioFilters.ApplyAsync`
  now await their packet I/O instead of running the whole job on the thread pool, and the new `HlsLadder.WriteAsync` (to a
  folder or through a stream function) does the same for a ladder. Their results are those of the synchronous jobs. The
  transcoding pipelines guide has a new section, "Video in servers".
- Asynchronous HTTP and HLS reading. `MediaFile.OpenDemuxerAsync(Uri)`, `MediaFile.ProbeAsync(Uri)` and
  `VideoReader.OpenAsync(Uri)` no longer run the synchronous open on the thread pool: they await the response and the headers,
  and for an HLS playlist every playlist, key and segment request the open makes. `ReadPacketAsync` and `SeekAsync` on an HLS
  demuxer, and `ReadFrameAsync` on a reader over one, await the segment requests and byte-range re-requests, the retry delays,
  AES-128 key fetches, live playlist reloads and the waits between them, and the tasks that `HlsFormat.Open` and
  `HlsFormat.Keys` return, which the synchronous calls still wait on. A media file over HTTP is read with asynchronous reads of
  the response body. The new `MediaFile.OpenReadAsync(Uri)` opens a URL's body without blocking, for `RemuxAsync` and
  `TranscodeAsync`, and the new `MediaFile.OpenDemuxerAsync(Stream)` opens a playlist read from a stream the same way (another
  container in a file or memory stream is opened on the thread pool; in any other stream its headers are read asynchronously).
  Each call's token cancels its pending request or wait at once, and the next read fetches the cancelled segment again. The
  packets are those of the synchronous calls, which are unchanged.
- Fixed: `Seek` on an HLS playlist none of whose segments gave a track threw `ArgumentOutOfRangeException`; it now does
  nothing.
- Fixed: an MP4 or QuickTime file whose Vorbis track gives no sample rate threw `ArgumentOutOfRangeException` from
  `ReadPacket`; its packets keep the durations the file gives.
- Fixed: the MP4 and QuickTime writers took a video or audio codec on a plain `TrackInfo` and threw
  `InvalidCastException` at `Finish`; they now refuse it with `NotSupportedException` when the muxer is made.
- Fixed: a packet whose time overflows the container's time base threw `OverflowException` from `WritePacket`; it is now
  refused with `ArgumentException`, and the muxer takes the next packet.
- Fixed: the AVI writer threw `OverflowException` making a Motion JPEG or uncompressed track whose frame size passes 2 GB,
  and filled a gap of days in the video timestamps with empty frames until memory ran out. The Motion JPEG size hint is
  clamped, an uncompressed track that large is refused with `NotSupportedException`, and a packet that leaves a gap of more
  than 4,194,304 frames is refused with `ArgumentException`.

## Egami.Video 1.4.0 and its packages, Egami.Video.Hardware 0.1.0-preview.1 (2026-12-10)

Egami.Video, Egami.Video.H264, Egami.Video.Hevc and Egami.Video.Cli move to 1.4.0, and two packages are new: Egami.Video.Drawing
1.4.0 and Egami.Video.Hardware 0.1.0-preview.1. Egami.Video adds API and removes none, so code built against 1.3.0 keeps
working; the behaviour changes are listed below (a .mov output is now a QuickTime movie, and `VideoReader.OpenAsync(Stream)`
no longer copies a stream that cannot seek). The sections below list the changes package by package.

- New: an HEVC encoder in Egami.Video.Hevc, MPEG transport stream reading, HTTP Live Streaming reading and writing (live,
  encrypted, byte ranges, bitrate ladders) and media over HTTP(S), QuickTime writing with timecode, `MediaFile.Transcode` for
  several outputs from one decode, frame threads in the H.264, HEVC, VP8, VP9, AV1 and FFV1 decoders, tracing, and subtitle
  burn-in (Egami.Video.Drawing).
- Egami.Video needs Egami 1.6.0 or later, and Egami.Video.Hevc Egami.Heic 1.6.0. Built against them, the packages decode with
  frame threads in the AV1, VP8 and HEVC decoders too, which the 1.6.0 release of Egami and Egami.Heic brought.
- Egami.Video.H264, Egami.Video.Hevc and Egami.Video.Drawing depend on exactly Egami.Video 1.4.0: install the same version of
  each. Egami.Video.Drawing also needs Egami.Fonts, Egami.Drawing and Egami.Css 1.6.0.
- Egami.Video.Hardware 0.1.0-preview.1 is a new package, in preview: H.264 and HEVC decoding and encoding on the GPU through
  Vulkan Video, opt-in with `MediaContext.WithHardwareCodecs`. It is the one Egami package that calls native code (the
  Vulkan loader the GPU driver installs) and it needs Vortice.Vulkan 3.4.0. NuGet installs a preview only when asked
  (`dotnet add package Egami.Video.Hardware --prerelease`).

## Egami.Video, Egami.Video.H264 and Egami.Video.Hevc 1.4.0 (2026-12-10)

- Egami.Video now needs Egami 1.6.0 or later, for `YuvRaster.ToneMap`, which `MediaFile.Transcode` uses for HDR input, and
  Egami.Video.Hevc needs Egami.Heic 1.6.0, since Egami.Heic 1.4.0 pins Egami 1.4.0 exactly.

### Transcoding and writing

- `MediaFile.Transcode(Stream, IReadOnlyList<TranscodeOutput>, ...)` and `TranscodeAsync` read a video once and write several
  outputs from one decode. `TranscodeOutput.Video` writes a codec and container at a size fitted inside `MaxWidth` and
  `MaxHeight`, and `TranscodeOutput.Still` writes a poster image. Each frame is tone mapped and turned at most once and scaled
  once per size, on the planes. `TranscodeOptions` picks:
  - the audio: `BrowserSafe` by default, which copies AAC and MP3 into MP4 and QuickTime and Opus and Vorbis into WebM, and
    encodes the rest once (AAC or Opus) for every output; or `Copy`, `Encode` or `Drop`;
  - the orientation: the display matrix in MP4 and QuickTime (`Flag`), or `Upright`;
  - HDR tone mapping with `YuvRaster.ToneMap`;
  - the tracks;
  - one progress stream for the job.

  `TranscodeResult` gives each output's size, frames, packets, bytes and written tracks. Setting `FrameRate` on an output throws
  `ArgumentException`, since the source's timestamps are kept. For SDR input it writes the same bytes as the hand-written loop
  in the transcoding-pipelines guide.
- Docs: a [Transcoding pipelines](docs/articles/guides/transcoding-pipelines.md) guide (one stream in; H.264 MP4 at several
  sizes, the audio copied and a poster out; turned and HDR video, timestamps, memory and temporary files), the H.264
  `Quality` to x264 CRF mapping, and a fix to the Video guide, which said a forward-only MP4 output is flat: it is fragmented
  unless `Mp4Format.NonSeekable` is `TempFile`.
- `VideoWriterOptions.Lookahead` and `VideoEncoderOptions.Lookahead` set how many frames the VP8, VP9, AV1, H.264 and HEVC
  encoders hold ahead in `LatencyMode.Quality`, 0 to 25 (`null` keeps 25, and 40 for AV1 with `Pyramid`), so many encoders
  at once can use less memory; 0 codes as `LatencyMode.Realtime` does.
- `MediaContext.TempDirectory` and `MediaContext.WithTempDirectory(string)` pick the folder for temporary files: the media of
  flat MP4 and QuickTime written to a stream that cannot seek and read back, AIFF and CAF written to a stream that cannot
  seek, and the copy waveform and spectrogram pictures make of a stream without a duration. `null`, the default, keeps
  `Path.GetTempPath()`.
- `VideoWriterOptions.Progress` reports a `VideoWriter`'s progress as `MediaFile`'s jobs do: a `MediaProgress` when the file
  starts, at most every 250 ms as packets are written, and a final one when `Finish` completes, with frames, packets, bytes
  written, position and speed. `VideoWriterOptions.Duration` is a hint, such as the source's duration, that gives the reports
  a `Fraction`.
- **Behaviour change.** `VideoReader.OpenAsync(Stream)` and `MediaFile.ProbeAsync(Stream)` no longer copy a stream that is
  not a `FileStream` or `MemoryStream` into memory whole. They read only what detection, the headers and the first frame need,
  asynchronously: on a seekable stream just those ranges, even with an MP4's moov after its media; on a forward-only stream up
  to the end of the headers, plus up to a few MB fetched ahead. Opening a 2.8 MB upload now reads about 66 KB. The frames are
  then read from the stream as they are decoded, on the reader's thread, and a reader on a forward-only stream cannot seek. A
  forward-only MP4 with its moov after its media is still read whole into memory. The signatures are unchanged.
- `VideoWriterOptions.Orientation` writes a display orientation for the video track: the tkhd matrix in MP4 and QuickTime,
  flat and fragmented, as `VideoTrackInfo.Orientation` reads it back. Other containers write the frames as they are with an
  orientation-dropped warning.
- `VideoWriter.WritePacket` before the first frame no longer throws `InvalidOperationException`: the packet is copied and
  held until the first frame starts the file, then written ahead of the video, as `WriteAudio` already did. Packets of a
  writer that gets no frame are dropped. `WritePacket` after `Finish` or `Dispose` throws `ObjectDisposedException`.

### MPEG transport streams and HLS

- **MPEG transport streams** (`MpegTsFormat`, in `MediaContext.Default`): .ts, .m2ts, .mts, .m2t and .tp files are read, in
  188-byte, 192-byte (M2TS) and 204-byte packets, finding their place again after damage. One program is read: the first with
  video, or the one `ProgramNumber` names. H.264 and HEVC become tracks with one Annex B access unit a packet, the size,
  colour and frame rate from the first sequence parameter set and keyframes from the pictures themselves; AAC (ADTS), MPEG
  audio and AC-3 with one frame a packet, AAC without its ADTS header; languages from the ISO 639 descriptor. Timestamps are
  in 90 kHz ticks and start at zero, with the file's start in a `start_time` tag; wraps are unwrapped and jumps stitched. A
  skipped continuity counter gives a `ts-continuity` warning: video keeps the access unit gathered so far, as FFmpeg does
  (whole at a splice, where the counters start over), audio its whole frames. See [MPEG transport streams](docs/articles/guides/mpeg-ts.md).
- **MPEG-TS seeking and duration.** `Seek` bisects the file by the track's timestamps and reads on to the last keyframe at or
  before the time (about 13 ms on a 1 GB file), falling back to reading forward where the timestamps fall at a splice;
  `MediaInfo.Duration` comes from the last timestamps near the end of the file.
- **MPEG-TS pass-through streams.** MPEG-1 and MPEG-2 video, E-AC-3, DTS, Dolby TrueHD, AAC in LATM, DVB subtitles, DVB teletext
  and Blu-ray PGS are listed as tracks and copied byte for byte, with new `CodecIds` (`Mpeg1Video`, `Mpeg2Video`, `Dts`,
  `TrueHd`, `AacLatm`, `DvbSubtitle`, `Teletext`, `Pgs`; LATM and teletext are Egami.Video's own ids, which Matroska writers
  refuse). Blu-ray LPCM becomes big-endian PCM in WAVE channel order that the PCM decoder plays. A program map table that
  changes mid-stream keeps the tracks as they are, with a `ts-pmt-changed` warning when streams come, go or change codec.
- **Annex B H.264 and HEVC into MP4, QuickTime and Matroska.** Copies of a transport stream's video, or of a raw .h264 or
  .h265 file, used to keep the start codes and leave the avcC or hvcC record empty, which only lenient players read. The MP4,
  QuickTime, fragmented MP4 and Matroska writers now store each access unit length-prefixed without its access unit
  delimiters, and move the parameter sets into the record; sets that change mid-stream stay in the samples, with the avc3 or
  hev1 sample entry in MP4 and QuickTime. FFmpeg decodes the copies to the same frames as the sources. `MediaFile.Remux`,
  `MediaFile.Trim` and `egami-video remux` all go through these writers.
- **MP4 and QuickTime hold more of what transport streams carry**: MP4 writes MPEG-1 and MPEG-2 video (mp4v with the sequence
  header, and reads it back), and QuickTime writes AC-3 and E-AC-3 (ac-3 with dac3, ec-3 with dec3).
- **HTTP Live Streaming** (`HlsFormat`, in `MediaContext.Default`): .m3u8 playlists are read with their segments as one
  presentation. From a multivariant playlist one variant is read, picked by `HlsFormat.Variant` (`HlsVariantSelector`: highest
  bandwidth by default, or by index, height, bandwidth or your own function), with its default audio and subtitle renditions
  as more tracks; every variant is listed in tags. Segments are MPEG-TS, fragmented MP4 with EXT-X-MAP, packed AAC, MP3 and
  AC-3 (ID3 timestamps) and WebVTT (X-TIMESTAMP-MAP), found by content, with byte ranges. Times start at zero and run across
  discontinuities; AES-128 segments are decrypted, with keys from their URI or `HlsFormat.Keys`. Missing segments and gaps are
  skipped with warnings, VOD and EVENT playlists seek, and live playlists start three segments from their end. Files are read
  from disk, relative to the playlist; `HlsFormat.Open` opens them from anywhere else. `HlsPlaylist.Parse` gives the playlist
  model. Writing comes later. See [HTTP Live Streaming](docs/articles/guides/hls.md).
- **Media over HTTP(S), and live HLS.** `MediaFile.OpenDemuxer`, `MediaFile.OpenDemuxerAsync`, `MediaFile.Probe`,
  `MediaFile.ProbeAsync`, `VideoReader.Open`, `VideoReader.OpenAsync` and `AudioReader.Open` take a `Uri`: a file, or over http
  and https an HLS playlist or another media file, read forward; `MediaFile.OpenRead` gives the stream, which remembers its URL
  after redirects. HLS fetches through `HlsFormat.HttpClient` (or a shared client with timeouts), asks for byte ranges with
  Range headers, retries 5xx, 408, 429, timeouts and cut bodies with back-off (`MaxRetries`, `RetryDelay`) and fetches keys the
  same way; a network playlist still never reaches local files. A live or growing EVENT playlist is reloaded a target duration
  after the last load (half of it after one that brought nothing), from EXT-X-START or three segments from its end, by media
  sequence number, until EXT-X-ENDLIST, a cancel or `MaxStalledReloads` (15) empty reloads, with `hls-live-behind`,
  `hls-live-stalled` and `hls-reload-failed` warnings. The token of an async overload cancels every later request and wait.
- **Live, encrypted and byte-range HLS writing.** `Mp4SegmentOptions.Hls` takes an `HlsWriteOptions`: event playlists and live
  sliding windows (`PlaylistType`, `WindowSegments`, `DeleteOldSegments` with a `Delete` callback for stream functions,
  `EndListOnFinish`) rewritten after each segment, through a temporary file that replaces the old one in a folder;
  EXT-X-PROGRAM-DATE-TIME from `ProgramDateTime`; AES-128 encryption of whole segments (`HlsEncryption`: a random key written as
  a key file, or the caller's key and `KeyUri`, `KeyRotation`, and `HlsIvMode` random IVs or the media sequence number), with the
  init segments left clear; one fMP4 file a track addressed with EXT-X-BYTERANGE (`ByteRanges`); I-frame playlists of each
  segment's keyframe (`IFramePlaylists`); and text subtitle tracks as WebVTT segments with X-TIMESTAMP-MAP in a SUBTITLES group.
  DASH is refused with byte ranges, encryption and deleted segments, and leaves subtitles out. Without `Hls` the output is the
  same, byte for byte.
- **HLS bitrate ladders.** `HlsPackager` writes several renditions under one multivariant playlist: each video track a variant,
  each audio track an alternative audio rendition (grouped by codec), text subtitles as WebVTT, each in a folder of its own
  (`720p/`, `audio-en/`, `subtitles/`), with BANDWIDTH, AVERAGE-BANDWIDTH, CODECS, RESOLUTION, FRAME-RATE, AUDIO and SUBTITLES
  groups and I-frame playlists; every `HlsWriteOptions` setting applies, and variants whose segments start at different times
  raise an `hls-variants-misaligned` warning. `HlsLadder` encodes a ladder of `HlsRung`s in one pass: decoded once, scaled to
  each rung (never enlarged, even sizes, the source's shape) and encoded side by side on threads with keyframes forced at the
  same frames, in H.264 when the context has it (else VP9, AV1 or HEVC); the audio is encoded once in AAC and shared.
  `HlsLadder.FromSource` picks rungs up to the source height, with progress and cancelling. Three rungs in one pass take about
  0.4 of the time of three separate encodes. See [Bitrate ladders](docs/articles/guides/hls.md#bitrate-ladders).

### Decoding on several threads, and speed

- **Frame threads (H.264).** With `EgamiContext.MaxParallelism` above 1 the H.264 decoder decodes up to 16 pictures at once,
  fewer at large sizes (frame buffers near 200 MB), for about 420 MB more peak memory at 1080p and 390 MB at 2160p: each
  picture's slices decode on a frame worker while the next pictures are parsed, and a worker waits only for the rows of its
  reference pictures that its motion vectors reach. The frames are the same, byte for byte, at any thread count, and come out
  in the same order; an error in Throw mode is raised when its frame comes out. A single-slice 1080p stream decodes about 7
  times faster on 24 threads than on one (16.2 to 2.3 ms a frame). `VideoDecoderOptions.LowDelay` turns frame threads off, so
  each frame comes out as soon as its packet is sent, as before. Frame threading follows the idea FFmpeg and dav1d document;
  no code of theirs was read.
- **Frame threads (HEVC).** With `EgamiContext.MaxParallelism` above 1 the HEVC decoder decodes up to 16 pictures at once,
  fewer at large sizes (picture buffers near 200 MB; at 4K, where three fit, pictures with wavefront rows or tiles decode one
  at a time with those on all threads, as before, which is faster there): a picture's slices decode on a frame worker while
  the next pictures' headers are read, the deblocking filter and SAO follow its decoding row by row, and a worker waits only
  for the rows of its reference pictures that its motion vectors reach. The frames are the same, bit for bit, at any thread count, and come out in the same order;
  damaged slice data in Throw mode is raised when its frame comes out, and Skip drops that frame. On 24 threads a
  single-slice 1080p stream decodes about 4 times faster than on one (20.5 to 5.0 ms a frame) and a wavefront 1080p stream
  4 times (20.0 to 5.0 ms, against 5.6 ms with wavefront rows alone), for about 0.6 to 1 GB more peak memory at 1080p.
  `VideoDecoderOptions.LowDelay` turns frame threads off, as for H.264. Egami.Video.Hevc is packed against the released
  Egami.Heic, so its HEVC frame threads arrive once it is packed on an Egami release that has them; until then it decodes
  each frame before `Send` returns, as before. Frame threading follows the idea FFmpeg and dav1d document; no code of theirs
  was read.
- `VideoDecoderOptions.MaxFramesInFlight` bounds how many frames the H.264, HEVC, VP9, AV1 and FFV1 decoders decode at once with frame threads,
  and so their peak memory: `null`, the default, keeps the decoder's own choice (up to 16, buffers near 200 MB), 1 turns
  frame threads off like `LowDelay`, and a number above the decoder's choice changes nothing. The frames are the same.
- **VP8 frame threads**: the VP8 decoder decodes several frames at once where `EgamiContext.MaxParallelism` is above 1, through
  Egami's new `Vp8StreamDecoder.Send` (WebM alpha included), unless `VideoDecoderOptions.LowDelay` is set or
  `MaxFramesInFlight` is 1. The frames are the same, bit for bit, and come out in the same order; damaged modes or token data
  in Throw mode are raised when the frame comes out (a hidden frame's, such as an alternate reference, in its turn), and Skip
  drops the frames up to the next keyframe. 1080p decodes about 6
  times faster on 24 threads than on one. Egami.Video built against the released Egami (`UseReleasedDependencies`) has no
  VP8 frame threads until it is packed on an Egami release that has `Vp8DecoderOptions`; until then it decodes each frame
  before `Send` returns, as before.
- **VP9 frame threads**: the VP9 decoder decodes several frames at once where `EgamiContext.MaxParallelism` is above 1, unless
  `VideoDecoderOptions.LowDelay` is set, `MaxFramesInFlight` is 1 or the stream has WebM alpha. Each frame's header, modes and
  coefficients are read on the caller's thread, where the probability adaptation the next frame needs happens (tile columns
  still in parallel), and its prediction, reconstruction and loop filter run on a frame worker, which waits only for the rows
  of its reference frames, scaled ones included, that its motion vectors reach. Up to 16 frames are in flight, fewer at large
  sizes so their buffers stay near 200 MB. The frames are the same, bit for bit, at any thread count, and come out in the same
  order; damaged data in a hidden frame is raised, skipped or concealed in its turn, as on one thread. A 1080p stream with four
  tile columns decodes about 4.7 times faster on 24 threads than on one (25.9 to 5.5 ms a frame), where tile columns alone gave 8.4 ms,
  and a single-tile one about 1.7 times (26.2 to 15.7 ms), for about 540 and 180 MB more peak memory; single-tile streams are
  bounded by reading on one thread.
  The parse and reconstruct split follows the idea FFmpeg and libvpx document; no code of theirs was read.
- **FFV1 frame threads**: version 3 keyframes decode several at once where `EgamiContext.MaxParallelism` is above the slices a
  frame has, unless `VideoDecoderOptions.LowDelay` is set or `MaxFramesInFlight` is 1: each keyframe, whose slice states start
  afresh, decodes on a frame worker with a decoder of its own and its slices in parallel on the threads left, and what follows
  (damaged slices reported, skipped or concealed, the last good frame kept) happens in stream order on the caller's thread, so
  the frames, warnings and errors are the same, bit for bit and in order, at any thread count. A non-keyframe waits for the
  frames before it and decodes as before. Up to 16 frames, about 200 MB, are in flight. An all-keyframe 1080p file with four
  slices decodes in 4.8 ms a frame on 24 threads, from 77 ms on one (FFmpeg: 7.3 ms); files with more slices than threads
  decode as before. A frame comes out once it is done, so callers that stop sending must call `Flush`, as the decoder
  contract says. The idea follows FFmpeg's documented frame threads; no code of theirs was read.
- **AV1 frame threads**: the AV1 decoder decodes several frames at once where `EgamiContext.MaxParallelism` is above 1, unless
  `VideoDecoderOptions.LowDelay` is set or `MaxFramesInFlight` is 1, through Egami's new `Av1DecoderOptions.FrameThreads`. Each
  frame parses on the caller's thread and is rebuilt and filtered on a frame worker that waits only for the reference rows its
  predictions reach. The frames are the same, bit for bit, and come out in the same order; a broken unit is raised, skipped or
  concealed once the frames before it are out, and an error rebuilding a frame, hidden or shown, in its turn, with the
  frames already sent after it dropped or stood in for up to the next shown key frame, as one thread drops their packets. A frame comes out once it is
  done, so callers that stop sending must call `Flush`, as the decoder contract says. 1080p decodes 1.6 times faster on 24
  threads than on one with one tile, 3.4 times with four (the caller's parse bounds it). Egami.Video built against the
  released Egami (`UseReleasedDependencies`) decodes each frame before `Send` returns, as before.
- **Broken H.264 streams** decode the same whatever the thread count and whatever the decoder decoded before: a macroblock
  that breaks part way, or in MBAFF its pair, is filled from the frame before like the missing ones, an I_PCM macroblock that
  runs past a CABAC slice's data reads zeros, intra prediction from a neighbour a broken stream does not have reads zeros, and
  the picture decoded last is not reused while it may stand in for a missing one. A seek between the two fields of a field
  pair no longer keeps a frame buffer with frame threads. Valid streams decode as before.
- Docs: the Video guide has a section on decoding on several threads (frame threads, `LowDelay`, `MaxFramesInFlight` and
  memory, `Flush`, errors in stream order), and the Benchmarks page a table of one-thread and 24-thread decode times at 1080p
  for each codec against FFmpeg and dav1d.
- **Decoding speed.** The HEVC decoder takes the 128-bit vector forms of Egami.Heic 1.6.0 for its transforms, inter
  prediction, deblocking and SAO, so Arm64 and x86 without AVX2 no longer decode on scalar code: 3.5 to 4.5 times faster
  there, with the same pictures.
- **Speed without AVX2.** The H.264 and VP9 decoders and the H.264, HEVC and VP9 encoders gained 128-bit vector forms of the
  kernels that needed AVX2 (or SSE2, which Arm64 lacks): H.264 8-bit inter prediction and 8x8 inverse transform; VP9 inverse
  transforms, loop filter and compound averaging; the encoders' SAD, SATD, forward transforms, quantization and rate
  tables. On Arm64 and on x86 without AVX2 they run on vectors with the same output, byte for byte; with AVX2 nothing
  changes. With AVX2 turned off, 720p H.264 decodes in about 1.2 times fewer instructions, VP9 in 1.2 times fewer, and the
  H.264, VP9 and HEVC encoders take 1.3, 1.5 and 2.5 times fewer (the HEVC encoder then runs within about 25 % of its AVX2
  speed).
- **AVX-512.** Where the CPU has AVX-512 (Intel since Ice Lake, AMD since Zen 4), the VP9 encoder and decoder and the HEVC
  encoder take 512-bit forms of the kernels that work on wide blocks: VP9 convolution, 16x16 and 32x32 transforms, SAD, SSE,
  residuals and the quantizer's pre-pass; the HEVC encoder's 32x32 forward transform, trial quantization, residuals, SSE and
  SADs. The output is the same, byte for byte. VP9 encoding takes about 5 % fewer instructions and the rest about 1 %:
  most of their time is in entropy coding, which vectors do not help.

### HEVC encoding (Egami.Video.Hevc)

- **Encoding.** `HevcCodec.CanEncode` is true: `VideoWriter` (or `HevcCodec.CreateEncoder` for packets) encodes 4:2:0
  progressive video in the Main and Main 10 profiles, Main 10 by default for 16-bit planes. Quality 0 to 100 is on the H.264
  encoder's scale (default 60), Quantizer 0 to 51, Effort 0 to 10 (default 4). `HevcEncoderOptions` (`VideoEncoderOptions.Hevc`,
  `VideoWriterOptions.Hevc`) sets the `HevcProfile`, the level (else the lowest Main tier level the size, frame rate, bitrate
  and buffer fit), quantizer limits, adaptive quantization, B-frames and Annex B packets. Packets are otherwise
  length-prefixed with the parameter sets in the track's hvcC record (an hvc1 sample entry in MP4 and MOV); the VUI carries
  the colour, range and frame rate.
- **Pictures.** IDR keyframes; P pictures from up to four earlier pictures by effort, with quarter-sample motion search, merge
  and skip, AMVP and temporal vector prediction, 2Nx2N, (from effort 5) Nx2N/2NxN and (from effort 8) asymmetric
  2NxnU/2NxnD/nLx2N/nRx2N partitions, inter transform trees and intra coding units where the residual calls for them; B pictures, three between P pictures by default
  (`HevcEncoderOptions.BFrames`, 0 to 16, in `LatencyMode.Quality`), in a pyramid, with bi-prediction and joint
  refinement. The frame analysis plans B pictures and their quantizers as the H.264 encoder does.
- **Rate control and perceptual tools** as the H.264 encoder's: constant quality, quantizer, one- and two-pass bitrate and
  constant bitrate with the buffer model; adaptive quantization through cu_qp_delta, leaving flat areas (letterbox bars, blank
  areas) out of the picture's mean; the frame tree from effort 1 and the quantizer-aware block tree from effort 5. A frame's
  `VideoFrame.Hdr` goes into each IDR access unit as mastering display colour volume and content light level SEI messages.
- **Threads.** CTB rows are wavefront substreams, and the lookahead's analysis (shared with the other encoders, whose output is
  unchanged) runs as a wavefront too: the same bytes on any number of threads.
- **Conformance.** Egami's decoder, FFmpeg and the HM reference decoder decode every test stream to the encoder's own
  reconstruction, bit for bit (tools/video/check-hevc-encoder.py).
- **Compression and speed** (tools/video/time-hevc-encoder.py, four Xiph clips at 720p against x265 3.6): at effort 4, 2.3 %
  fewer bits than x265 --preset medium for the same PSNR-Y (3.1 % for the same SSIM), 10.6 % fewer at effort 5,
  13.1 % at 6 and 16.9 % at 10, and about 12 % fewer than Egami's H.264 encoder at effort 4; 1.5 times x265 medium's one-thread CPU cycles a frame at quality
  50 and 1.8 times at 34. The efforts form a ladder each step of which needs fewer bits than the one below: effort 0 to 4 keep
  early skip, which from effort 5 is off (a skipped coding unit is still split), and the intra search of video differs from
  HEIC's where that paid (HEIC's output is unchanged). The search prices trial codings from static rate tables and codes only the kept one with RDOQ, and runs AVX2/SSE2/
  Vector128 SAD, SATD, interpolation and quantization kernels; the shared forward transform gained 4x4 and even/odd-split
  16x16/32x32 kernels, which make HEIC encoding a few percent faster with byte-identical output.
- Allocation budget tests guard the encoder's steady state, and the `hevcenc` fuzz target in tests/Egami.Video.Fuzz drives its
  options and input paths.
- **Stopping an encode.** `VideoEncoderOptions.CancellationToken` and `VideoWriterOptions.CancellationToken` stop an encoder:
  once cancelled, `Send` and `Flush` (`WriteFrame` and `Finish`) throw `OperationCanceledException`. The H.264 and HEVC
  encoders stop within a row of blocks of the frame they are coding, VP8, VP9 and AV1 before the next frame they code, and
  the others before the next frame sent. `VideoEdit.Render` and smart trims pass their token to the encoder, so they no
  longer finish the frames the lookahead holds before stopping. A cancelled `VideoWriter` closes the file without finishing it.

### H.264 and HEVC

- Egami.Video.H264: average bitrate (one and two passes) pays an overspend back over a third of a second instead of two.
  With two, 60-frame clips of still 60 fps scenes (johnny, kristen_sara at 2000 and 600 kbit/s) ended 47–57 % over the
  target; now 46 of the 48 runs on the eight clips are within 3.4 % and the other two within 5.0 %. Constant bitrate,
  constant quality and quantizer output is byte-identical.
- Egami.Video.Hevc compiles Egami.Heic's HEVC encoder and decoder files in as internal source, so a Video release does not wait
  for an Egami.Heic release; it installs beside Egami.Heic 1.6.0. HEIC output is unchanged.
- Egami.Video.Hevc: 9-bit and 11-bit streams decode to 10-bit and 12-bit frames, with the samples shifted up one bit;
  they threw `ArgumentOutOfRangeException` (found by fuzzing). `HevcStreamDecoder.TryReceiveFrame` takes such rasters.
- `MediaFile.Probe` reports the bit depth and chroma subsampling of H.264 and HEVC tracks in MP4, MOV and Matroska, read from
  their avcC and hvcC records; a 10-bit HEVC MP4 said 0.

### QuickTime

- **QuickTime output.** A .mov (or .qt) output is now a QuickTime movie, written by the new `MovFormat`, instead of ISO MP4:
  the qt brand, a wide atom before mdat, QuickTime's media and data handlers, sound descriptions of version 0, 1 or 2 (PCM as
  sowt, twos, raw, in24, in32, fl32, fl64 or lpcm, AAC, MP3 and ALAC with a wave atom) with chan layouts, and video
  descriptions with colr (nclc), fiel, pasp and clap; tags are also QuickTime user data text (©nam and the like). It holds H.264, HEVC, Motion JPEG, uncompressed 4:2:2 as 2vuy and v210
  and RGB as raw (planar, YUY2 and AVI BGR packets are repacked), AAC, MP3, ALAC, PCM and mov_text, and writes tracks read from
  a .mov in other codecs (a timecode, say) back byte for byte. Other codecs (AV1, VP9, VP8, FFV1, Opus, FLAC, Vorbis, AC-3)
  throw `NotSupportedException` naming MP4 or Matroska, where .mov used to take them as MP4. `MovFormat` comes before
  `Mp4Format` in `MediaContext.Default`; `Mp4Format` chosen by name still writes MP4.
- **QuickTime timecode and meta keys.** `MovFormat.StartTimecode` ("01:00:00:00", or "01:00:00;00" for drop-frame timecode at
  29.97 and 59.94) adds a timecode (tmcd) track counted at the first video track's frame rate, which the video track refers
  to; it takes the place of a source's timecode track, which is otherwise written back with the video's reference and the
  timecode media information it lacked. Strings that are no timecode throw `ArgumentException` when set; timecodes the frame
  rate does not have (frame 25 at 25, drop frame at 25, a frame number drop-frame timecode skips) throw `ArgumentException`
  from `CreateMuxer`. Tags with one of Apple's keys (TITLE as com.apple.quicktime.title, DATE as creationdate, LOCATION as
  location.ISO6709, ENCODER as software, MAKE, MODEL, COMMENT, ARTIST and the like) are also written as QuickTime meta keys
  (an mdta meta atom in moov), as are tags named with an Apple key; MAKE, MODEL and those named with a key are no longer
  iTunes freeform items too. The MP4 and QuickTime writers take tag names in any case, so FFmpeg's title and comment are
  ©nam and ©cmt.
- QuickTime PCM is written a sample a frame in chunks of about half a second, as QuickTime and FFmpeg write it, instead of a
  sample a packet; the bytes and times are unchanged, and the reader reads both layouts. A PCM track with gaps between its
  packets keeps a sample a packet.
- The MP4 reader reads the QuickTime meta keys com.apple.quicktime.director, producer, publisher and keywords as DIRECTOR,
  PRODUCER, PUBLISHER and KEYWORDS.
- The MP4 reader reads AAC and MP3 whose esds sits in a QuickTime wave atom (as QuickTime and FFmpeg write .mov files) as AAC
  and MP3, not as a pass-through track, and takes in24 and in32's byte order from the wave atom's enda.
- QuickTime's 2vuy, v210 and 24-bit raw video read as uncompressed video (`CodecIds.Uncompressed`, FourCC "UYVY", "v210" or
  "raw ") and decode to frames; they read as `CodecIds.QuickTimeVideo` pass-through tracks before. A MOV or MP4 remux still
  writes their sample descriptions and samples back byte for byte. `RawVideoCodec` decodes and encodes the "raw " layout.
- A Motion JPEG track read from QuickTime as mjpa (or dmb1, AVDJ) keeps that type when written to a QuickTime movie; other
  Motion JPEG tracks are written as jpeg.

### Tracing, subtitles and fixes

- Tracing on an activity source of its own, "Egami.Video" (`VideoTracing.SourceName`). `VideoReader`, `VideoWriter`,
  `AudioReader` and `AudioWriter` are sessions from open or create to `Dispose` (`Egami.Video.Read`, `Write`, `AudioRead`,
  `AudioWrite`), tagged with the container, codec, size or rate and channels and the frames; a reader adds an `egami.frame`
  event per frame and a writer an `egami.packet` event per video packet, up to 100, when the listener asks for all data.
  `MediaFile.Remux` and `Transcode` and `VideoEdit.Render` are one activity each (`Egami.Video.Remux`, `Transcode`, `Render`)
  with an `egami.track` event per track giving its packets. Sessions never become `Activity.Current`; a failure marks the
  activity, and a session never disposed ends as `egami.not_disposed`. Nothing is started or allocated while nobody listens.
- An ASS event that mixes plain `\k` karaoke with `\kf`, `\K` or `\ko` keeps every karaoke tag as written in
  `SubtitleSpan.OtherTags`, with no `Timestamp`: a timestamp keeps when a syllable starts but not how long the last plain one
  lasts, which times the tags after it. It also saves back as written. Events with plain `\k` alone still read as timestamps.
- Fixed: an FFV1 track written from full-range video (Motion JPEG's JFIF planes, yuvj in FFmpeg) lost its range, so players
  and the FFV1 decoder read it back as limited range. FFV1 carries no color (RFC 9043), so the encoder now states the frames'
  color code points in its track (the frame's, else its planes' matrix and range), which Matroska writes in its Colour element.
  AVI has no place for them, so an FFV1 AVI is still read as BT.601 limited range.

## Egami.Video.Drawing 1.4.0 (2026-12-10)

A new package: subtitle burn-in for Egami.Video, at Egami.Video's version.

- `SubtitleRenderer` draws the cues of a `SubtitleDocument` into a `YuvVideoFrame`'s planes, in its own matrix, range and bit
  depth (8 to 16 bits, 4:2:0, 4:2:2 and 4:4:4; PQ and HLG with white at 203 cd/m²), or onto a `Raster<Rgba8>` at a time.
- Laid out with Egami.Fonts as libass lays it out: ASS styles (font, size, bold, italic, underline, strikeout, colors with
  alpha, outline and shadow or the opaque box, `ScaleX` and `ScaleY`, spacing, the nine alignments, margins) scaled from
  `PlayResX` and `PlayResY`, span styles, `\N` breaks and libass's wrapping for each `WrapStyle`. SRT cues look as FFmpeg
  draws them; WebVTT cues get the W3C default look.
- Each cue is drawn once and kept while it shows: frames whose cues have not changed allocate nothing.
- `SubtitleBurnIn` (an `IVideoFilter`) and `SubtitleRenderer.AsEffect` (for `EditEffect.Of`).
- `SubtitleRenderOptions`: `Fonts`, `FontFolders`, `UseSystemFonts`, `Fallback`, `ForceStyle` and `AuthoredSize`. Missing fonts
  and features not drawn yet (vertical WebVTT cues, ruby) are reported through `MediaContext.Warnings`.
- Full ASS override tags, as libass draws them: `\t` animation (with times and acceleration), `\k`, `\K`/`\kf` and `\ko`
  karaoke, rectangle and vector `\clip` and `\iclip`, `\frx`, `\fry` and `\frz` turns in perspective about the alignment's
  point or `\org`, `\fax` and `\fay`, `\blur` and `\be`, `\p` drawings with `\pbo`, `\q`, `\r`, and per-span sizes, scales,
  spacing, weights, colors, alphas, borders and shadows. Animated cues are drawn again only when their look changes.
- `\r` resets only the look: a clip, `\org`, `\q` and karaoke before it in the block still hold, as in libass. A `\t`
  inside a `\t` is skipped (a line of nested ones overflowed the stack while loading).
- Scales (`ScaleX`, `ScaleY`, `\fscx`, `\fscy`) are drawn up to 10000 %: larger ones took minutes to flatten.
- Synthetic bold is grown one glyph at a time and kept per face, so a long bold line lays out in well under a second, not
  several.
- Placement: ASS `\pos`, `\move` and `\fad`/`\fade`, and collision stacking of cues shown together, as libass does them.
  WebVTT cue settings (`line`, `position`, `size`, `align`) with the overlap rule, regions with `scroll:up`, and `::cue` style
  sheets through Egami.Css, as W3C WebVTT gives them.
- Fonts attached to a Matroska file are used before the others, and `SubtitleRenderer.FromTrack` reads a file's subtitle track
  with them.
- With Egami.Fonts.Substitutes as `Fallback`, a missing Arial or Helvetica is drawn in Liberation Sans, Times New Roman in
  Liberation Serif, Courier New in Liberation Mono, Calibri in Carlito and Cambria in Caladea, at the same widths; any other
  missing font in Liberation Sans. Before, every missing font took the collection's first family.
- BorderStyle 3 at Outline 0 draws its shadow box alone, as FFmpeg's subtitles filter does; before, the box in the outline
  color was drawn too.
- An ASS script's colors go into SD and HD frames as its `YCbCr Matrix` line says (TV.601 or PC.601, TV.709 or PC.709, `None`
  for the frame's own; BT.601 when there is none), as FFmpeg's subtitles filter has them. Before, they always took the
  frame's matrix.
- ASS and SRT underlines run straight through descenders (g, j, p, q, y), as FFmpeg's subtitles filter draws them; before,
  they left gaps around the ink. WebVTT keeps CSS's skip-ink.

## Egami.Video.Cli 1.4.0 (2026-12-10)

- Inputs may be http and https URLs: `egami-video info https://host/master.m3u8`, `remux https://host/master.m3u8 -o out.mp4`
  and `ffmpeg -i https://host/live.m3u8 ...` read HLS playlists, live ones too, and other media files over the network.
  `--variant <index|720p|max-bandwidth>` picks an HLS variant, for every command and as the MCP tools' `variant`. Commands that
  read an input twice (`analyze`, `segment --scenes`, `--crop auto`) say they need a file. `info` on an HLS playlist shows the
  variant's BANDWIDTH as its bit rate instead of one from the playlist's own size.
- `segment --hls` takes `--live N` (with `--delete-old`), `--event`, `--encrypt auto|keyfile` (with `--key-uri` and
  `--key-rotation`), `--byte-range`, `--iframes`, `--subs file`, `--program-date-time [time]` and `--master name`, and keeps the
  input's text subtitle tracks as WebVTT renditions; the MCP `segment` tool takes the same. ffmpeg's `-f hls` (or an .m3u8
  output) maps to it with `-hls_time`, `-hls_list_size`, `-hls_playlist_type`, `-hls_flags` (`delete_segments`, `single_file`,
  `iframes_only`, `program_date_time`, `independent_segments`), `-hls_key_info_file`, `-hls_enc` and `-master_pl_name`;
  `-hls_segment_type mpegts` is refused, since the segments are fMP4.
- `hls` encodes a bitrate ladder in one pass and writes it as HLS: `--ladder auto|720:3M,480,...` (`--max-height` caps auto),
  `--codec vp9|av1`, `--every`, `--effort`, `--audio-bitrate`, and `segment --hls`'s `--live`, `--event`, `--delete-old`,
  `--encrypt`, `--key-uri`, `--key-rotation`, `--byte-range`, `--iframes`, `--program-date-time` and `--master`; an `hls` MCP
  tool takes the same. ffmpeg's `-f hls -var_stream_map` with `-s:v:N` and `-b:v:N` (VP9 or AV1, AAC audio) maps to it.
- `--trace <file.json>` writes a timing trace of the command as Chrome Trace Event JSON, as `egami --trace` does; every
  command takes it, `run`, `ffmpeg` and `ffprobe` included, and `egami-video mcp --trace` traces the server's calls.
- Fixed: `egami-video encode` from a video dropped the decoded frames' color code points and HDR metadata, writing only the
  planes; a full-range source encoded to FFV1 came out untagged. They now reach the encoder.
- `egami-video subs burn in.mkv subs.srt out.mkv` draws subtitles into the picture with Egami.Video.Drawing and encodes the
  video again, copying the sound and the subtitle tracks: a subtitle file, or a media file's text subtitle track
  (`--subtitle-track`, the video's own when no file is named) with its attached fonts. It takes `--fonts-dir`,
  `--force-style` (ASS style fields, as ffmpeg's force_style), `--original-size`, `--no-system-fonts`, `--encoding`, and
  the encoder and deinterlace options of `run`. Egami.Fonts.Substitutes stands in for missing common fonts unless
  `--no-substitutes`.
- ffmpeg mode takes `-vf subtitles=` and `-vf ass=` with filename, original_size, fontsdir, charenc, stream_index (si),
  force_style, alpha=0, wrap_unicode and shaping, as `subs burn`; with other filters, or in `-filter_complex`, they are an
  edit with the subtitles effect.
- Edit files take the effect `subtitles file [options]`, which draws subtitles over what it is on, its paths read from the
  edit file's folder.
- A .mov output, and `--format mov` (or qt, quicktime), is a QuickTime movie (`MovFormat`) instead of MP4; `--format mp4`
  still writes MP4 whatever the extension. In ffmpeg mode, `-f mov` writes QuickTime and `-f mp4` MP4. `--fragment` to a
  .mov still writes fragmented MP4, as QuickTime has no fragmented layout.
- `remux`, `encode` and `metadata` take `--timecode HH:MM:SS:FF` (";" before the frames for drop frame) for a QuickTime
  timecode track; without it a .mov input's timecode is kept. In ffmpeg mode, `-timecode` with `-c copy`, `-metadata` or an
  encode of images.
- `egami-video encode` takes an animated SVG and draws it frame by frame at `--rate` (25 by default), for `--duration` or the
  length the document gives, at the size `--size` fits.
- `egami-video mcp` serves four resources: `egami-video://schema/info` and `egami-video://schema/metadata` (the JSON schemas of
  `info` and `metadata`), `egami-video://formats` (what `egami-video formats --json` prints) and `egami-video://guide` (the
  agent guide). It offers four prompts, each one message naming the tools to call: `make_clip`, `make_gif`, `web_video` and
  `extract_audio`. `web_video` copies H.264 and HEVC into MP4 and encodes anything else to AV1, as egami-video encodes
  neither H.264 nor HEVC.
- The package carries `AGENTS.md`, a guide for coding agents that call egami-video from scripts or through `egami-video mcp`.
  Its command lines run with the tests.

## Egami.Video.Hardware 0.1.0-preview.1 (2026-12-10)

A new package, Egami.Video.Hardware: hardware video through Vulkan Video on Windows and Linux (Vulkan Video Build Plan, PR A
of five). This first preview finds the hardware, decodes and encodes H.264 and HEVC, and plugs into `MediaContext`.

- `HardwareVideoCodecs.IsAvailable(codecId, HardwareDirection)` and `HardwareVideoCodecs.GetDevices()` probe the GPUs once per
  process and never throw: `HardwareVideoDevice` (name, kind, PCI ids, Vulkan and driver versions) with its
  `HardwareVideoProfile`s for H.264 (decode High; encode High, Main, Baseline) and HEVC (Main, Main 10): size limits, level,
  references, and for encoders `HardwareRateControl`, quality levels, bit rate and P/B reference counts.
  `HardwareVideoCodecs.UnavailableReason` says why the list is empty. `HardwareVideoException` carries the driver's result.
- The package is the one exception to Egami's no-native-code rule (AGENTS.md, CONTRIBUTING.md): it calls only the Vulkan
  loader the driver installs, through `vkGetInstanceProcAddr`. Its Vulkan bindings are the Vortice.Vulkan package (MIT,
  3.4.0), used internally and kept out of the public API, in place of the bindings Egami generated from the Khronos registry
  before (`tools/video/make-vulkan-bindings.py` is gone). Tests check the sizes and field offsets of the 186 structs it
  passes to the driver and the bit positions of the `StdVideo*Flags` bit-fields against the C headers (Vulkan-Headers
  1.4.309). Decoded frames, encoded streams and speed are the same as with the generated bindings.
- `HardwareVideoCodecs.H264` encodes H.264 on the GPU (PR B): a `VideoCodec` that takes the software encoder's
  `VideoEncoderOptions` and `H264EncoderOptions`, for `VideoWriter` or `CreateEncoder`. 8-bit 4:2:0 in Constrained Baseline,
  Main and High; constant QP from `Quality` or `Quantizer`, the driver's constant and variable bitrate, keyframe interval and
  forced keyframes, levels, CABAC or CAVLC, slices, Annex B or length-prefixed packets, and the VUI with the frames' color.
  `Effort` picks the driver's quality level. B-frames only when `BFrames` asks: a GeForce GTX 1070 predicts B pictures from
  the earlier reference only. On that GPU it encodes about 300 frames per second at 1080p, with files 8 to 17 % smaller than
  the software encoder's at effort 0 and 15 to 70 % bigger than at its default effort 4. No two-pass mode.
- `HardwareVideoCodecs.H264` decodes H.264 on the GPU (PR C): progressive 8-bit 4:2:0 streams, read with Egami's own H.264
  parser (picture order count, frame_num gaps, reference marking with all MMCOs, output order), each picture decoded into a
  Vulkan DPB slot and copied back, up to four in flight. Every such clip of the H.264 test set decodes to the same samples
  and timestamps as Egami's software decoder; field pictures, MBAFF, monochrome, 4:2:2 and 10-bit throw
  `UnsupportedFormatException`. About 200 frames per second at 1080p on a GeForce GTX 1070, against 9 to 21 for the software
  decoder.
- `HardwareVideoCodecs.Hevc` decodes and encodes HEVC on the GPU (PR D). The decoder takes 4:2:0 Main and Main 10 streams,
  read with Egami's own HEVC parser (picture order count, reference picture sets, bumping), and every such clip of the HEVC
  test set decodes to the same samples, timestamps, color and HDR metadata as Egami's software decoder; monochrome, 4:2:2,
  4:4:4 and 12-bit throw `UnsupportedFormatException`. The encoder writes Main and Main 10 with the software encoder's
  `VideoEncoderOptions` and `HevcEncoderOptions`: constant QP, the driver's constant and variable bitrate, keyframes, levels,
  Annex B or length-prefixed packets with an hvcC record. On a GeForce GTX 1070 it encodes about 150 frames per second at
  1080p, with files 25 to 67 % smaller than the software encoder's at effort 0 and up to 25 % bigger than at effort 4, and
  decodes about 430 frames per second at 720p. The shared HEVC parser (Egami.Heic) keeps a few more syntax values for it. Both hardware decoders now copy
  slice data out of the packets they are sent, which callers such as `VideoReader` dispose and reuse at once.
- `MediaContext.WithHardwareCodecs(HardwareUse)` (PR E) wraps the context's H.264 and HEVC codecs: tracks decode on the GPU
  where it can and with the software decoder otherwise (tracks it turns down, scaled decoding, and streams refused at their
  first picture, whose packets are sent again), with the same frames. `HardwareUse.Encode` also encodes on the GPU,
  falling back to software for first-pass statistics and what the GPU cannot code. Without a GPU the context is unchanged.
- `egami-video hwprobe` lists the GPUs and their video profiles, as text or `--json`, and as an MCP tool.
- Tests that need a GPU carry the `Gpu` category and skip where there is none.

## Egami train 1.6.0, Egami.Barcodes and Egami.Metafiles 1.1.0, Egami.SystemDrawing 1.0.0-preview.5, Egami.VectorFormats 0.1.0-preview.1 (2026-12-09)

The release train (Egami, Egami.Drawing, Egami.Fonts, Egami.Svg, Egami.Css, Egami.Heic, Egami.Formats.Extended and
Egami.Cli) moves to 1.6.0 together. It adds API and removes none, so code built against 1.5.0 keeps working; Egami.Css
changes how `CssColor` compares and parses `@keyframes` into a new rule type (see its 1.6.0-preview.1 section). The sections
below list the changes since 1.6.0-preview.1 package by package; the 1.6.0-preview.1 sections after them list the rest.

- Since 1.6.0-preview.1: DjVu reading, GeoTIFF and world files, single TIFF bands, JPEG XL inside TIFF and DNG, deblurring
  and inpainting, turning, tone mapping and fitting `YuvRaster` planes, lossy JPEG XL without XYB, JPEG XL gain maps and
  splines, sentence boundaries, start, middle and path ellipses, smaller font subsets and variable subsets, `PageWriter`,
  tracing and metrics for decoder sessions and operation chains, frame threads in the AV1, VP8 and HEVC stream decoders,
  faster blur, drop shadow and lighting, and the `egami` steps and commands for these.
- Egami.Barcodes 1.1.0 adds Code 93, Codabar, GS1 DataBar, Micro QR and postal barcodes (from its preview), and rMQR,
  MaxiCode, MicroPDF417 and structured append. `BarcodeFormat.Linear`, `Matrix` and `All` now include the new symbologies.
  It needs Egami, Egami.Drawing and Egami.Fonts 1.0.0 or later.
- Egami.Metafiles 1.1.0 adds EMF writing and metafile recording (from its preview) and writes EMF+ hatch brushes. It needs the
  1.6.0 train.
- Egami.SystemDrawing 1.0.0-preview.5 adds System.Drawing.Printing, with page writers as printers. It stays a preview.
- Egami.VectorFormats 0.1.0-preview.1 is a new package, in preview: it reads OpenDocument and CorelDRAW drawings and draws
  them as vectors. It needs the 1.6.0 train and Egami.Metafiles 1.1.0. NuGet installs a preview only when asked
  (`dotnet add package Egami.VectorFormats --prerelease`).
- DICOM stays `[Experimental]` (EGAMIX001), anonymization with it. Egami.Heic and Egami.Formats.Extended depend on exactly
  Egami 1.6.0.
- Egami.Video, its codec packages, Egami.Video.Hardware and Egami.Fonts.Substitutes are not part of this release. Egami.Css
  and Egami.Cli.Host (1.6.0) stay unlisted on NuGet.

## Egami.VectorFormats 0.1.0-preview.1 (2026-12-09)

A new package for vector drawings from other programs (roadmap step 2.6.7). The first preview reads OpenDocument and
CorelDRAW drawings.

- `VectorDrawing.Load` reads LibreOffice Draw's `.odg` packages, `.otg` templates and flat `.fodg` files (ODF 1.3 Part 3):
  pages with their names and sizes, master pages, layers and the package's thumbnail. Anything left out or drawn differently
  is a warning with an `Odg.*` id; broken files throw Egami's usual exceptions.
- `VectorPage.Draw` and `Rasterize` draw a page: every ODF shape with its transform, styles with inheritance, solid,
  gradient (with steps and multi-colour stops), hatch and bitmap fills, opacity and transparency gradients, dashed lines with
  line ends, blurred shadows and glow, text in shapes and text boxes through Egami.Fonts (lists, spans, fields as stored), and
  raster, SVG, EMF and WMF pictures, in the package or inline. `LayerVisibility` shows and hides layers.
- Encrypted drawings open with `VectorLoadOptions.Password`: AES-256-CBC with PBKDF2 (SHA-1 and SHA-256 start keys),
  Blowfish CFB, and AES-256-GCM with Argon2id over the whole package; a missing or wrong password is a
  `VectorPasswordException`.
- `VectorFormat.Odg` registers drawings as an image format: `Raster.Load` draws the page `Frames` picks at
  `VectorDecodeOptions.Dpi`.
- CorelDRAW drawings (`.cdr`, `.cdt`) of CorelDRAW 3 to 2024 load with the same `VectorDrawing.Load`: RIFF files, the X4 and
  X5 ZIPs and the X6 and later ZIPs with their data streams, compressed lists inflated (`VectorDrawingKind.Cdr`). Pages draw
  their layers, groups and transforms; rectangles with corners, ellipses, arcs, pies, curves, polygons, stars and B-splines;
  uniform, fountain (linear, radial, conical, square), two-colour and bitmap pattern fills and uniform transparency;
  outlines with dashes, caps, joins and arrowheads; bitmaps clipped to their outline; artistic and paragraph text with fonts, code pages, styles, sizes, alignment,
  spacing, character outlines, linked frames and text fitted to a path; and the thumbnail. Colours convert from
  RGB, CMYK (through colour management, the file's profile or FOGRA39), grey, HSB, HLS, YIQ and Lab; a palette colour without
  a stored value is drawn black with a warning. Anything left out is a `Cdr.*` warning. CorelDRAW 3 to 6 files are read
  from their older records (16-bit coordinates, looks and text kept in the object, BMP bitmaps), and master page layers draw on
  every page that lists them; CorelDRAW 1 and 2 files throw an `UnsupportedFormatException`. `VectorFormat.Cdr` registers them as an image format, and `egami` reads `.cdr` inputs.
- CMX files (`.cmx`, Corel Presentation Exchange) load with `VectorDrawing.Load` too (`VectorDrawingKind.Cmx`): 16-bit and
  32-bit, little- and big-endian, and CorelDRAW 7's packed clip art (`CDRX`). Pages draw their layers and groups,
  rectangles, ellipses, arcs and curves, uniform, fountain, two-colour and bitmap fills, a uniform transparency lens,
  outlines, bitmaps and the thumbnail; text, clipping and other lenses are warnings. `VectorFormat.Cmx` registers them as an
  image format, and `egami` reads `.cmx` inputs.
- Not in this preview: Fontwork (laid out as plain text), 3D scenes, tables, form controls and writing drawings.

## Egami.Fonts 1.6.0 (2026-12-09)

- Sentence boundaries (UAX #29): `TextSegmenter.Sentences` enumerates sentences through a `SentenceEnumerator` that allocates
  nothing, and `TextSegmenter.IsSentenceBoundary` checks one index. Unicode's SentenceBreakTest.txt passes in full.
- Sentence abbreviations: `SentenceAbbreviations` lists abbreviations after which a full stop does not end a sentence
  ("Mr. Smith", "z. B."). `ForLanguage` gives CLDR 49's sentence break suppressions for de, en, es, fr, it, pt and ru (a
  region falls back to its language), `Create` and `With` make lists of your own. `TextSegmenter.Sentences` and
  `IsSentenceBoundary` take one; null or `None` keep Unicode's default rules.
- `TextLayout.GetSentenceBoundary` and `CaretMove.NextSentence` and `PreviousSentence` move by sentence, keeping the
  abbreviations of the new `ParagraphStyle.SentenceAbbreviations` (null by default) together.
- Tracing on an activity source of its own, "Egami.Fonts" (`FontsTracing.SourceName`): each `Paragraph.Layout` is one
  `Egami.Fonts.Layout` activity, tagged with `egami.characters` and `egami.lines`. Nothing is started or allocated while nobody
  listens.
- `ParagraphStyle.EllipsisPosition` says where the ellipsis cuts the last line kept by `MaxLines` or `MaxHeight`: at its
  `End` (the default, unchanged), at its `Start`, in its `Middle`, or before a path's file name (`Path`, as Windows
  `DT_PATH_ELLIPSIS` cuts). The last three show the end of the text, back to the last hard break at most, and fill the width
  from both ends; the line is ordered as if the ellipsis stood in the text, so a Latin path in a Hebrew paragraph reads in
  order. `HiddenRange` stays one range, now in the middle of the text; carets in it sit at the ellipsis, a hit on the
  ellipsis's trailing half gives its end, and `Canvas.DrawTextLayout` gives the ellipsis the hidden text as its ActualText.
  `egami montage --ellipsis-at end|start|middle|path` picks where long labels are cut (middle, as before).
- `ParagraphStyle.LineHeightStep` rounds every line box up to a whole multiple of the step, the extra split half above and
  half below, as on a word processor's document grid (the idea of CSS Rhythmic Sizing's `line-height-step`). It applies
  after the `Strut` and before `MaxHeight` and `TrimEdges`.
- `TextDecoration.SkipTrailingSpaces` leaves the spaces at the end of a line undecorated, at a wrap or before a forced
  break, as word processors do; no-break spaces and tabs stay decorated. Off by default, so lines are decorated as in
  Chromium.

Smaller font subsets (CFF2 instances and unhinted CFF).

- A variable CFF2 face's static subset rewrites each charstring operator by operator instead of drawing it again: the blends
  resolved at the position and rounded (every point within half a unit), vsindex dropped, the stems and hint masks kept, the
  width against new nominal and default widths, and the shortest operators (hlineto, vhcurveto and the like). Subroutines
  stay, renumbered by use, when every call writes the same charstring; the others are inlined. The Private DICTs' blends are
  resolved too. Source Sans 3 and Source Serif 4 subsets for a Latin page come out at about half their 1.6.0-preview.1 size,
  within 0.3 % of pyftsubset's subsets of fontTools' instances, and smaller for the full fonts.
- `SubsetOptions.DropHinting` now drops CFF and CFF2 hints too (stems, hint masks, blue zones, stem widths and snaps), with
  the outlines unchanged; `egami font subset --no-hinting` follows. For CFF, the stems and masks are taken out of the
  charstrings and subroutines as they are, so it costs little more than a hinted subset.
- A variable face's static subset writes the PairPos format 2 subtables of a GPOS lookup as one where their first glyphs
  don't overlap and the matrix stays within 16-bit offsets, as fontTools does.
- Fixed: a CFF glyph using the random operator drew differently depending on which glyphs were drawn before it; the
  operator's sequence now starts again for each glyph.
- Fixed: a CFF2 face's static subset at the default position (or of a CFF2 face with no axes) rounded fractional operands
  to whole units though no blend moved them; it now keeps every value, and rounds only at another position. And a glyph
  drawn again (a charstring the rewriter does not model) lost a line of no length that ended its contour where it began,
  since readers drop a contour's closing line; it now gets a closing line of its own.

Smaller layout subsets.

- A `LayoutClosure` subset writes features that end up alike (the same tag and kept lookups, no parameters) once, and the
  language systems that listed them point at it, as pyftsubset does: Source Sans 3 kept a feature record per language system
  (78 in GSUB). PairPos format 2 subtables keep only the first classes of their kept first glyphs, and in a static subset
  the first of them becomes class 0, so a matrix loses its unused rows.
- The legacy `kern` table goes beside a GPOS that the shaper reads instead in every case: kern in every language system of
  every script, a DFLT, dflt or latn script for the rest, hebr for Hebrew characters, horizontal subtables only, and GPOS
  pairs for `Typeface.GetKerning`, as pyftsubset and hb-subset drop it beside GPOS (`KeepTables` with kern keeps it). Kept,
  its format 2 subtables are cut to the kept glyphs and renumbered too, rather than left out without `RetainGlyphIds`.
- hmtx and vmtx share the trailing advance: the glyphs at the end with the last advance keep only their bearings
  (numberOfHMetrics and numOfLongVerMetrics), unless only one glyph would.
- The dotted circle (U+25CC) is kept only when `SubsetOptions.Characters` is unset or holds a character of a script whose
  shaper makes broken clusters (Indic, Khmer, Myanmar and the USE scripts), as pyftsubset and hb-subset leave it out. A run of
  the subset that starts with a mark (Thai, or Latin with a combining mark) then shapes as the bare mark;
  `SubsetOptions.KeepDottedCircle` (`egami font subset --keep-dotted-circle`) keeps it always.
- With these, every static TrueType and CFF subset of the roadmap 2.7.10 gate is within 1.10x pyftsubset's: Source Sans 3
  for a Latin page is 1.000x (was 1.146x), Noto Sans Thai 1.012x (1.139x), DejaVu Sans 1.054x (1.123x) and a CJK subset
  1.014x (1.111x).

Variable subsets.

- `SubsetOptions.KeepVariations` keeps a variable face's axes in its subset: fvar, avar, STAT and cvar as they are,
  gvar with the kept glyphs' variation data, HVAR, VVAR and MVAR with their variation stores cut to the rows the subset uses,
  and with `LayoutClosure` GDEF's store cut the same way, the device tables renumbered and the feature variations kept. The
  kept glyphs draw, measure and shape as the full face's at every position; Noto Sans and Noto Serif subsets for a Latin page
  are within 0.2 % of pyftsubset's. `egami font subset --keep-variations` follows.
- CFF2 faces too: the subset is CFF2 with the kept charstrings as they are (blends and `vsindex` included), their subroutines
  renumbered, FDSelect and the font dicts cut, the Private DICTs and the variation store kept, and `DropHinting` strips CFF2
  hints. It needs sfnt output; `SubsetFormat.BareCff` throws `ArgumentException`. Source Sans 3 and Source Serif 4 subsets for
  a Latin page are within 3.5 % of pyftsubset's.
- `SubsetOptions.Variations` with `KeepVariations` pins the axes it names and keeps the others variable, a partial instance:
  the new default is the face at the pins, rounded as a static instance rounds it, and gvar (tuples that become one region
  summed, their points chosen again for the new outlines), cvar, HVAR, VVAR, MVAR, GDEF's store and the device tables, and a
  CFF2 face's blends (its charstrings then call no subroutines) keep the variation over the axes left, scaled at the pins.
  fvar drops the pinned axes and the named instances off the pins, avar (version 2 too, where the mapping allows) and STAT
  drop them as fontTools' instancer does, and the feature variations drop the records whose conditions fail at the pins and
  fold the one that always holds into the features. Pinning every axis gives the static instance; an axis pinned at its
  default goes too. The kept glyphs draw and measure as the full face at the pins within 1.5 units at every position of the
  axes left (CFF2 within 1 unit, where fontTools' instancer is off by up to 6.4), and the subsets of the Noto Sans, Noto
  Serif and Source Serif 4 test fonts for a Latin page come out 0.7 % smaller than fontTools' instancer followed by
  pyftsubset. `egami font subset --keep-variations --variation wght=700` follows. The `ArgumentException` for pins is gone;
  an avar version 2 mapping that a variable font cannot hold at the pins throws `NotSupportedException`.
- Tighter kerning in variable subsets: with `KeepVariations`, PairPos format 2 subtables keep only the first classes their
  kept glyphs have (no row of class 0 that no kept glyph reads), the subtables a font split for its offsets are written as
  one where the matrix and its device tables fit, and GDEF's cut variation store has its rows regrouped (identical rows
  shared, rows grouped by the width each region's column needs and groups merged while that saves bytes, after fontTools'
  VarStore optimize), the device tables renumbered to them. Source Serif 4 for a short kerning text is 30,812 bytes as WOFF2
  (was 31,860; pyftsubset 31,676), with GDEF 3,077 bytes (was 4,947) and GPOS 6,292 (was 7,490). The variable subsets of
  the four variable test fonts, for that text and for Latin-1, are now all at or below pyftsubset's, as sfnt and as WOFF2.
- Smaller subsets: glyphs in a TrueType subset's glyf are padded to 2 bytes where its loca is short, as the short format
  needs, rather than 4 (a long loca keeps 4-byte alignment), and in every subset name records with the same string share
  it. TrueType subsets, static, variable or pinned, are a byte per glyph or so smaller as TTF (Noto Serif's variable subset for Latin-1:
  89,888 bytes, was 90,156; pyftsubset with `--notdef-outline` 90,020); WOFF2 transforms glyf and is unchanged by the
  padding.

## Egami.Drawing and Egami.Svg 1.6.0 (2026-12-09)

- `PageWriter`: a document that takes pages one at a time, each a canvas from `BeginPage` (a size in points, at a resolution
  the canvas's units follow) to `EndPage`, finished by `Close` or dropped by `Abort`. A PDF writer is one; Egami.SystemDrawing
  prints through them.

- Tracing on activity sources of their own, "Egami.Drawing" (`DrawingTracing.SourceName`) and "Egami.Svg"
  (`SvgTracing.SourceName`). A `RasterCanvas` is an `Egami.Drawing.Canvas` session from its creation to `Dispose`, tagged with
  its size, which never becomes `Activity.Current`; `Raster.Trace` and `TraceAsync` are one `Egami.Drawing.Trace` activity
  each, tagged with the size, `egami.trace.mode` and `egami.shapes`; `SvgDocument.Draw` and `Rasterize` are one
  `Egami.Svg.Render` activity each, tagged with the size. Nothing is started or allocated while nobody listens.

## Egami 1.6.0 (2026-12-09)

- `Av1StreamDecoder` decodes several AV1 frames at once with frame threads: made with
  `new Av1StreamDecoder(new Av1DecoderOptions { FrameThreads = true }, context)`, `Send` parses each frame on the caller's
  thread (tiles in parallel), which is where the next frame's probabilities come from, and a frame worker reconstructs it and
  runs deblocking, CDEF and loop restoration a superblock row at a time while the next frames parse. A frame waits only for
  the rows of its references its predictions reach, scaled references, OBMC and warps included, so the frames are the same as
  without frame threads, bit for bit, at any thread count. Frames come out of `TryReceiveFrame` in stream order once done;
  `Flush` waits for the rest, and `PendingFrames` counts the frames waiting. `Av1DecoderOptions.LowDelay` and
  `MaxFramesInFlight` (up to 16 frames, near 200 MB in flight) bound it. A broken unit still throws from `Send`, once the frames
  before it are done; an error rebuilding a frame, hidden or shown, comes in its turn: `NextFrame` gives its information and
  `TryReceiveFrame` throws it. The caller's
  parse bounds the speed: a 1080p stream decodes 1.6 times as fast on 24 threads as on one with one tile (31 to 19.7 ms a
  temporal unit), 3.4 times with four tiles (31 to 9 ms). Without the option nothing changes. The idea follows dav1d's and
  FFmpeg's documented frame threads; no code of theirs was read.
- `Av1StreamDecoder` reuses its frames' buffers: a frame that no reference slot or waiting output holds any longer lends its
  planes, block info, maps, motion field and CDFs to the next frame, and tiles keep their reconstructors and CDFs, loop
  restoration its scratch rows. A 1080p stream allocates about 30 KB a temporal unit once the decoder has warmed up, down
  from about 9 MB, so the garbage collector no longer pauses decoding (2.4 ms a unit before); one thread decodes as fast as
  before or faster. The frames are the same. `Av1StreamDecoder.TryReceiveFrame` gives each frame once, as before.
- `Vp8StreamDecoder` decodes several VP8 frames at once with frame threads: made with
  `new Vp8StreamDecoder(context, new Vp8DecoderOptions { FrameThreads = true })`, `Send` reads a frame's header and starts it
  on a frame worker, and `TryReceiveFrame` gives the pictures in stream order once they are done (`NextFrame`, `Flush`). A
  frame waits only for the rows of its references that its motion vectors reach and for the segment map of the frame before,
  so the pictures are the same as `Decode`'s, bit for bit, at any thread count. `Vp8DecoderOptions.LowDelay` and
  `MaxFramesInFlight` (up to 16 frames by default, buffers near 200 MB) bound it; broken modes and token data are concealed or
  thrown when the frame comes out, a hidden frame's in its turn too (`NextFrame` then says it is not shown). A 1080p clip decodes about 6 times faster on 24 threads than on one (6.3 to 1.1 ms a frame),
  for about 80 MB more peak memory. Without the options nothing changes: `Decode` is as before, and as fast. The idea follows
  FFmpeg's and libvpx's documented frame threads; no code of theirs was read. The shared frame-threading engine now compiles
  into core Egami, and Egami.Heic uses that copy.
- Lossy JPEG XL from effort 8 codes thin curves as splines: dark or light lines in the image (found as ridges of the
  brightness, after Steger) are traced, laid through control points as the centripetal Catmull-Rom splines the format draws,
  their color and width fitted along them, and taken out of the image before VarDCT when the blocks they cross save more than
  the splines cost. Line art, sketches and wires over sky come out 7 to 32 % smaller at the same Butteraugli distance;
  photos, where splines rarely pay, are unchanged. Efforts 1 to 7 write the same files as before.
- `JxlWriterOptions.GainMap` writes an HDR raster to JPEG XL with a gain map to its SDR rendition: the raster stays the base
  image, written as without the option, and `GainMap.Create`'s math, the other way round (`GainMapInfo.BaseRenditionIsHdr`),
  makes a map down to its BT.2390 tone map, stored in a jhgm box with the SDR rendition's color encoding. `GainMapOptions`
  apply as for JPEG, but for `Quality`, since the map is stored lossless. A streamed encode throws `NotSupportedException`,
  and files without the option are unchanged byte for byte. libjxl 0.12.0's `JxlGainMapReadBundle` reads every bundle and
  djxl decodes every file (egami-compare's gate).
- Reading a JPEG XL gain map whose base is the HDR rendition, told by its headrooms as libavif writes it, applies it toward SDR
  as `HdrDecode.Headroom` drops, and keeps the alternate color encoding as `GainMapInfo.AlternateProfile`. A gain map from an
  HDR base saved again as JPEG XL is written the same way (before, its ISO 21496-1 metadata carried Egami's own order).
- `GainMap.Apply` on an HDR base gives the HDR metadata's peak from the base's boost, not 203 cd/m², at full headroom.
- GeoTIFF: TIFF reads and writes the GeoTIFF tags (OGC GeoTIFF 1.1 and 1.0) into the new `RasterMetadata.GeoReference`, and
  `RasterInfo.GeoReference` gives it from `Raster.Probe` without decoding pixels. `GeoReference` holds the `GeoTransform` (from
  a tie point and pixel scale, or ModelTransformation), the `GeoTiePoint`s, the `GeoCrs` (model type, EPSG codes, citations,
  units), the `GeoRasterSpace`, every `GeoKey` (private ones too, named by `GeoKeyIds`), the GeoKey version, GDAL_NODATA as
  `NoData` and GDAL_METADATA as `GdalMetadataItem`s. A load then save keeps the geo tags' values byte for byte; a new file gets
  a tie point and scale when north is up, ModelTransformation otherwise. Reduced-resolution pages and COG overviews without their
  own tags get the full page's reference scaled. Damaged tags are warnings (errors with `RecoveryMode.Strict`). The geo tags no
  longer appear in `TiffDetails.OtherTags`. Saving a geo-referenced raster to another format reports the loss, and
  `SaveKeeps.GeoReference` lets a writer say it keeps it. New `geotiff` fuzz target.
- GeoTIFF coordinates: `GeoReference.PixelToModel`, `ModelToPixel` and `ModelBounds` (pixel coordinates from the image's
  corner, as GDAL counts them, PixelIsPoint handled; ground control points fitted by least squares), `GeoTransform.Apply` and
  `Invert`, and the new `GeoPoint`, `GeoLatLong` and `GeoBounds`. `ToLatLong`, `FromLatLong` and `SupportsLatLong` convert for
  the built-in systems only: WGS 84 (EPSG:4326), Web Mercator (3857), WGS 84 UTM (32601–32660, 32701–32760) and ETRS89 UTM
  (25828–25838), with Krüger's sixth-order series (Karney 2011) for UTM and no datum shifts.
- World files: `WorldFile` reads, parses and writes Esri's six-line sidecars (.tfw, .jgw, .pgw, .gfw, .bpw, the long forms and
  .wld) and converts to and from `GeoTransform`; `GeoReference.FromWorldFile`. Opt-in `ReaderOptions.ReadWorldFile` places an
  image loaded by path from its sidecar (new `WorldFile.Damaged` warning), and `WriterOptions.WriteWorldFile` writes one beside a
  saved image.
- GeoTIFF placement through operations: crops, pads, resizes (`Fit` and `Cover` too), flips, quarter turns, transposes and
  `AutoOrient` move `RasterMetadata.GeoReference` with the pixels, as do `ReaderOptions.Region` and `MinimumSize` (reduced and
  pyramid decodes): the transform is composed with the step, PixelIsArea keeping the image's outer edges on the same ground and
  PixelIsPoint shifting by the half pixel, and ground control points move to their pixels' new positions. Free-angle rotations,
  skews, perspective transforms, warps, `Offset`, `Tile` and custom steps that change the size drop it with a new
  `Operation.GeoReferenceDropped` warning. A turned or mirrored transform is written as ModelTransformation.
- Docs: a [Map images](docs/articles/guides/map-images.md) guide, with recipes for the value under a GPS position, an image's
  corners, cutting out an area by map coordinates, a web preview with a world file and a scanned map made into a GeoTIFF.
- TIFF bands: `TiffImage.ReadBand` reads one sample of every pixel of a page, such as band 3 of a multispectral GeoTIFF or the
  heights of a signed 16-bit elevation model, into a `Raster<GrayF32>` of the values as stored (not scaled, signed values
  negative), with the page's metadata. `TiffImage.WriteBands` writes gray rasters as the bands of one page, as GDAL writes them,
  stored as the new `TiffBandType` says, with the compression, tiles and layout of `TiffWriterOptions` and the first band's
  geo-reference. `TiffDetails.BandCount` gives the samples a pixel has. `Load` still reads such a page's first band as gray; its
  `Tiff.ExtraSamplesDropped` warning now names `ReadBand`.
- TIFF: saving a raster loaded from signed 8 or 16-bit samples (`TiffSampleFormat.SignedInteger`) at that depth with a lossless
  compression writes them signed again (SampleFormat 2), offset back, so a load and save keeps the file's values; before, they
  were written unsigned, shifted by half the range. Setting `TiffDetails.SampleFormat` to `UnsignedInteger` keeps the old output.
- `RasterOps.Deblur(PointSpread, DeblurOptions)` undoes a blur of known shape. `PointSpread.Gaussian`, `Disc` and `Motion` describe
  soft focus, an out-of-focus lens and camera shake along a line; `FromMotionBlur` and `FromKernel` describe exactly what
  `MotionBlur` and `Convolve` did, so Egami can undo its own blurs. `DeblurMethod.Wiener` is Wiener's filter with a 1 / f² model
  of the picture and white noise, its level given in `DeblurOptions.Noise` or measured by Immerkær's method. It runs by FFT on
  tiles whose cost does not grow with the blur, with the same result at any thread count; past the image it reads the image
  mirrored and tapers the edges of a slanted blur, so they don't ring. Two opaque tiles share one transform for their blues,
  and a spread that is its own mirror image keeps a narrower margin, so a 31-pixel streak runs about 1.5 times faster than at
  first. Linear light by default, on premultiplied values. A 12 MP photo takes 0.1 to 0.45 s on 24 threads. The 2D FFT that `LensBlur` shares runs its column pass on strips of 64
  columns from 1024 values up, so large tiles stay in cache; results are unchanged.
- `DeblurMethod.RichardsonLucy` and `DeblurOptions.Iterations` (30 by default): Richardson and Lucy's iterative method, damped
  after White where the picture and the blurred estimate agree within the noise. The blurs run directly, a row times a column in
  two passes, row by row through each tile so a step reads each plane once, and a tile's planes fit the shared array pool's
  8 MB arrays, 24 MB a thread; 30 steps on a 12 MP photo take 1.6 to 3.7 s on 24 threads.
- `YuvRaster.Rotate(int)` (multiples of 90°), `FlipHorizontal()`, `FlipVertical()` and `AutoOrient(ImageOrientation)` turn and
  mirror planar pictures without converting them, as a video pipeline turns a phone's sideways frames before encoding. Luma,
  alpha and 4:2:0, 4:4:4, 4:0:0 and 4:1:0 chroma move exactly; quarter turns resample 4:2:2 and 4:1:1 chroma, since no format
  subsamples down only. EXIF orientation ends Normal and the stored size follows.
- `YuvRaster.ToneMap` turns PQ or HLG planes, such as 10-bit HDR video frames, into 8-bit SDR BT.709 planes at the same
  chroma format with no RGB raster in between: the same steps as `ConvertColor` to sRGB (BT.2390 tone mapping by default, the
  hue-keeping gamut clip), within one level of converting through `Rgba16` and back, and 3.9 to 19 times faster on one thread.
- `YuvRaster.Fit(width, height, filter, enlarge, divisibleBy)` scales planar pictures to fit inside a box with the aspect ratio
  kept, as `RasterOps.Fit` does, with both sides rounded to a multiple video encoders accept; `YuvRaster.FitSize` returns the
  size first, so an encoder can be set up before the first frame. A 1080p 4:2:0 frame fits inside 720p in about half the time
  of converting it to `Rgb8` and fitting that.
- The TIFF writer writes JPEG XL compression (`TiffCompression.JpegXl`, code 50002): each strip or tile a bare JPEG XL
  codestream of gray, RGB or RGBA at 8 or 16 bits or float, lossless by default and lossy at the new
  `TiffWriterOptions.JxlDistance`, at the new `TiffWriterOptions.JxlEffort` (1 to 10, default 5). CMYK is refused and `Reduce`
  writes no palette, as with WebP; a JPEG XL source keeps its compression on a re-save while unchanged. GDAL reads the files
  and Egami reads GDAL's; lossless tiles come out within 1 % of GDAL's size at the same effort.
- `RasterOps.Inpaint(Mask, InpaintOptions)` fills the pixels a mask covers from the pixels around them, so scratches, wires,
  text and blemishes disappear and the lines around them carry on through. `InpaintMethod.Fast` is Telea's fast marching
  method (2004); `InpaintOptions.Radius` sets how far around each pixel it reads and `Grow` widens the hole first. Any coverage
  above 0 is a hole, filled pixels mix with the originals by coverage, and pixels outside the mask never change. Each connected
  part of the hole fills on its own, in parallel, with the same result at any thread count; every pixel type and frame is
  filled, on premultiplied values.
- `InpaintMethod.Patch` fills a hole by copying patches from the rest of the picture, so texture and edges carry on across
  wide holes: Criminisi, Pérez and Toyama's exemplar-based method (2004), its patch search run coarse to fine over an image
  pyramid. `InpaintOptions.PatchSize` (odd, 3 to 31, default 9) is the patch's side and `SearchRadius` limits how far it looks
  (0, the default, looks everywhere). It fills a 1 % hole in a 12 MP photo in about 0.35 s, and gives the same result at any
  thread count.
- The AV1 decoder (AVIF, and AV1 video through Egami.Video) gained 128-bit vector forms of its inverse transforms, inter
  prediction filters and blending, loop restoration (Wiener and self-guided) and film grain, and its warp filter runs on
  Arm64 too, so these no longer fall back to scalar code on Arm64 or on x86 without AVX2. Pictures are unchanged. With AVX2
  turned off, 720p AV1 video decodes 1.3 to 2.4 times faster (most where loop restoration is on); with AVX2 the speed is as
  before.
- The AV1 decoder throws `CorruptDataException` for a tile group that does not start at the frame's next tile, rather than
  a `NullReferenceException` from the loop filter when tile groups skipped or repeated tiles (found by fuzzing).
- Lossless JPEG skips a scan that codes only components an earlier scan coded, with a `Jpeg.ScanRepeated` warning (strict
  mode throws `CorruptDataException`), rather than decoding the whole image again for each such scan: a 332-byte file of
  repeated scans took seconds (found by fuzzing, issue 523). T.81 codes each component of a lossless frame in one scan.
- Tracing covers decoder and encoder sessions: `RasterDecoder.Open`, `OpenAsync` and `OpenIncremental` start an
  `Egami.Decode` activity and `RasterEncoder.Create` an `Egami.Encode` activity on the "Egami" source, each running to
  `Dispose` with the format, size, frames, rows and bytes as tags and one `egami.frame` event per frame (up to 100). A session's
  activity never becomes `Activity.Current`; a call that throws marks it failed, and a session never disposed ends as
  `egami.not_disposed`. The decoders and encoders inside `Load`, `Save` and `Transcode` start none, and nothing is started or
  allocated while nobody listens.
- Tracing covers operation chains: `Apply` and `Derive` start one `Egami.Apply` or `Egami.Derive` activity on the "Egami"
  source per chain, tagged with the planned steps (`egami.steps`, and `egami.chain` such as `Resize Flip`), the size before and
  after, the frames and the pixel type, with an `egami.step` event giving each step's time over every frame. A transcode tags
  its chain on its `Egami.Transcode`. Nothing is timed or allocated while nobody listens.
- Metrics on the "Egami" meter (`EgamiTracing.MeterName`), for OpenTelemetry or any `MeterListener`: the histogram
  `egami.operation.duration` and the counters `egami.io.bytes` and `egami.io.images` for loads, probes, saves, transcodes,
  `Apply` and `Derive` chains and decoder and encoder sessions, tagged with `egami.operation` and `egami.format` (and `error.type` when a call fails), and the
  gauge `egami.memory.pixels` of the pixel memory `PooledPixelMemorySource.Shared` has handed out. Only the outermost call is
  measured, and nothing is measured or allocated while nobody listens.
- Fixed: on Arm64, lossy WebP pictures and VP8 video frames decoded with wrong colours in places, since 1.6.0-preview.1. The
  chroma DC prediction summed eight bytes of the row above with eight bytes of whatever the register held; x86 was not
  affected.
- `JxlWriterOptions.LossyMode` (`JxlLossyMode`) writes lossy JPEG XL without XYB, in the image's own colors: `Rgb` is VarDCT
  tuned for the mean squared error (cjxl's `--disable_perceptual_optimizations`), `Modular` is lossy Modular with the squeeze
  transform (cjxl `-m 1`). Both keep the ICC profile as it is, gray as gray and CMYK with its black; for scientific, medical
  and print data, or wherever PSNR is the measure. `Perceptual`, the default, writes the same files as before. CLI:
  `--set jxl.lossy-mode=rgb`.
- `Lighting` on 8-bit rasters runs 2.5 to 3.9 times faster on one thread: one loop for each kind of light and model, cone and
  shine exponents raised without tables, the half vector from one inverse root, blocks outside a spot light's cone skipped,
  and the normals in one pass. A 2000 × 2000 spot light with a specular shine takes 9.2 ms instead of 36, a distant diffuse
  light 5.9 ms instead of 14.6. Results stay within one level of before and are the same at any thread count.
- `Blur` with `BlurMethod.Fast` on opaque four-byte 8-bit rasters (RGBA, BGRA and the like) runs 1.5 to 1.9 times faster: both
  sweeps keep their window sums in registers, run the three boxes one position apart and scale once at the end, and the vertical
  sweep reads and writes whole rows with no extra plane. A 4000 × 3000 blur at σ 20 takes 55 ms instead of 101 on one thread, 12
  ms instead of 20 on 24; at σ 60, 68 ms instead of 104. `Blur` above σ 100 takes the same path. Results stay within one level
  of before and are the same at any thread count.
- `DropShadow` with the fast blur (the default) on 8-bit rasters runs about twice as fast on one thread: the shadow's alpha is
  blurred by the same register sweeps, read as it is moved instead of from a separate pass, with bands and rows that stay clear
  skipped. A 1000 × 1000 logo's shadow at σ 10 takes 2.8 ms instead of 5.4 on one thread, 0.9 ms instead of 1.5 on 24; at σ 30,
  3.9 ms instead of 7.7. Results stay within one level of before and are the same at any thread count.
- The exact `Blur` gives the same bytes faster. Opaque 8-bit RGBA and BGRA images blur their three colors alone, a quarter less
  arithmetic, and on several threads kernels from about σ 7 work through their rows in runs, strip by strip, so the threads no
  longer wait on memory. A 4000 × 3000 photo at σ 20 takes 406 ms instead of 510 on one thread and 70 ms instead of 197 on 24;
  at σ 5, 138 ms instead of 155 and 22 ms instead of 34.

## Egami.Formats.Extended 1.6.0 (2026-12-09)

- DjVu reading (`WithDjVu()`, also in `WithExtendedFormats()`): single-page files, bundled documents, indirect ones loaded
  from a path, and IW44 photos on their own (FORM:PM44, FORM:BM44). Masks coded by JB2 (with refinement and shared shape
  dictionaries through INCL) or MMR; IW44 backgrounds and foregrounds (gray or colour, progressive, any chroma delay, half
  chroma), FGbz palettes, and JPEG and JPEG 2000 layers through Egami's own decoders, composited and gamma-corrected as ddjvu
  paints them. A page with a colour layer loads as `Rgb8`, one whose layers are all gray or bilevel as `Gray8`.
  `ReaderOptions.MinimumSize` paints the page reduced (up to 1/16, the wavelet stopped short), or reads the document's
  thumbnail when it is big enough. `Raster.Probe` gives the page count, resolution, orientation and pixel type;
  `DjVuReaderOptions.Page` picks a page and `DjVuDetails` describes it and how its layers are coded. Every page of the test
  corpus matches DjVuLibre's ddjvu bit for bit, colour pages, backgrounds on their own and thumbnails included.
- DjVu hidden text, metadata and layers: `DjVuFormat.ReadText` reads each page's text (TXTa, TXTz) as an `OcrResult`, its
  lines and words boxed in page pixels, ready for `Hocr.Write` or `Alto.Write`; every word matches `djvutxt -detail=word`.
  The annotations' metadata (title, author and the rest, shared and per page) loads into `RasterMetadata.Text` and their
  XMP packet into `RasterMetadata.Xmp`, as `djvused print-meta` and `print-xmp` give them; hyperlinks, highlights and view
  settings are skipped. `DjVuReaderOptions.Layer` loads the mask, foreground or background alone at the page's size,
  bit for bit as `ddjvu -mode` paints it.
- Fixed: `Raster.LoadAll` of a multi-image extended format now keeps each image's text metadata and XMP packet.
- DICOM anonymization (preview, `EGAMIX001`): `DicomAnonymizer.Anonymize` returns a de-identified copy of a `DicomFile` by
  the Basic Application Level Confidentiality Profile of PS3.15 annex E. Every row of table E.1-1 (2026e, read from the
  standard's XML by `tools/make-dicom-deidentification.py`) gets its action, inside sequences at any depth and in the 50xx and
  60xx groups; private attributes and group 0004 go; the file meta information is made anew; Patient Identity Removed,
  De-identification Method and its CID 7050 codes record what was done. `DicomAnonymizerOptions` holds every option of the
  table: Retain Safe Private (table E.3.10-1), UIDs, Device Identity, Institution Identity, Patient Characteristics, Full or
  Modified Dates, and Clean Descriptors, Structured Content and Graphics through a caller's cleaner. New UIDs, the Patient ID
  pseudonym and the date shift come from HMAC-SHA256 under a key, so the same key links the files of a study across runs.
  Clean Pixel Data blacks out `DicomPixelRegion` rectangles and codes the frames again losslessly; a
  `Dicom.BurnedInAnnotation` warning says when an image may show burned-in text that was not blacked out. `Attributes` and
  `Keep` set or keep attributes by keyword.
- DICOM reading: a sequence written as UN of defined length (by a writer that did not know the attribute, as gdcmconv does
  for Referenced RT Plan Sequence) is read as the sequence PS3.6 says it is, its items in implicit VR little endian, as one
  of undefined length already was (PS3.5 6.2.2).
- DNG reading: raw data whose rows or columns are stored in fields (RowInterleaveFactor, and DNG 1.7.1's
  ColumnInterleaveFactor) reads in place, whatever its compression. Adobe DNG Converter stores a colour filter array in JPEG
  XL this way (2 × 2 fields, so each tile holds one colour per quarter); its lossless JPEG XL DNGs now read to the same
  mosaic as its lossless JPEG ones, where before the photosites came out shuffled. A DNG written from such a file no longer
  carries the source's interleave factors or JPEG XL settings over.
- DNG reading and writing: CFAPattern starts at the active area's top-left corner, as Adobe DNG Converter reads and writes
  it, not at the image's. Adobe pads a lossy JPEG XL mosaic by an odd number of columns or rows for some cameras (Nikon D90,
  most Samsung NX); those files developed with the colours swapped and now develop within 44 to 58 dB PSNR of Adobe's lossless
  DNG of the same file. A DNG Egami writes from a source with an odd active area origin writes the pattern from that corner.
- DNG writing in JPEG XL follows Adobe DNG Converter's layout (DNG 1.7.1). A colour filter array is stored in fields, one per
  pattern row and column (RowInterleaveFactor and ColumnInterleaveFactor 2 for a Bayer, 6 for X-Trans), each tile one gray
  JPEG XL codestream, bare as DNG recommends for tiles, of about 700 pixels; LinearRaw keeps its three samples in tiles of
  about 400. The files are DNG 1.7.1 (1.7.0 for LinearRaw) and carry JXLDistance and JXLEffort. New
  `DngWriterOptions.JxlDistance`: 0, the default, for lossless, or a distance for lossy data, written as Adobe writes it:
  the active area normalized to its black and white levels and coded through a curve that gives the shadows more codes,
  which a MapPolynomial at the head of OpcodeList2 undoes, a colour filter array padded around it to whole tiles of one
  colour each. X-Trans and other patterns stay lossless, as Adobe keeps them. New `DngWriterOptions.JxlEffort`, 1 to 9 as
  DNG's tag allows, defaults to 7, as Adobe writes.

## Egami.Cli 1.6.0 (2026-12-09)

- `egami ocr` without `--engine-command` reads a DjVu file's hidden text, every page, as plain text, hOCR or ALTO, with no
  OCR program run.
- `--trace <file.json>` writes a timing trace of the command, from an in-process listener on Egami's activity sources, as
  Chrome Trace Event JSON for Perfetto or `chrome://tracing`, whatever the exit code. Every command takes it, `run` included;
  `egami mcp --trace` traces every call until the server stops, and a tool call cannot ask for a trace of its own.
- `egami` reads OpenDocument drawings (`.odg`, `.otg`, `.fodg`) through Egami.VectorFormats. `--page N` picks the page (from
  1) and `--dpi` the resolution, for every command and in `egami mcp`'s tools.
- `egami run` has a `deblur` step: `deblur --gaussian 2`, `--disc 4`, `--motion 15,30` or `--kernel spread.png` (a picture
  of the spread, or a text file of kernel weights) undoes that blur with `RasterOps.Deblur`, with `--noise` in levels of 255
  and `--color-space`, and `--method richardson-lucy` with `--iterations`; `egami mcp`'s run tool lists and runs it with the
  other steps.
- `egami run` has an `inpaint` step: `inpaint mask.png [--radius 5] [--grow 0] [--invert]` fills what the mask image covers
  with `RasterOps.Inpaint`; `egami mcp`'s run tool lists and runs it with the other steps. `--method patch` copies patches
  from the rest of the picture instead, with `--patch-size` and `--search-radius`.
- `egami dicom anonymize` (preview) de-identifies DICOM files with `DicomAnonymizer`: files, globs and folders (with
  `--recursive`, every `.dcm`, `.dicom` or `.dic` file and every file that starts as DICOM does), `--key` or `--save-key` for
  the key that links a study across runs, `--retain`, `--dates`, `--region` for burned-in text, `--set` and `--keep`. Two
  inputs that would write one file stop the command before it writes. `egami mcp` serves it as the `dicom_anonymize` tool.
- `egami info` shows where a map image lies, from the header: the CRS's model type and EPSG codes, the raster space, the
  transform or ground control points, the model bounds, the corners' latitude and longitude when Egami converts the CRS
  itself, the no-data value, the GDAL item count and the GeoKey version. `info --json` has a new `geo` object per file (`null`
  without one; schema 1 is unchanged), with `geoTransform` in GDAL's order; `metadata show` also lists every GeoKey, ground
  control point and GDAL item, and `geo` joins the block names. `egami mcp`'s `info` and `metadata_show` tools return the same.

## Egami.Heic 1.6.0 (2026-12-09)

- The HEVC decoder's inverse transforms, inter prediction (luma and chroma filters, default and weighted averaging),
  deblocking and SAO gained 128-bit vector forms, so they no longer fall back to scalar code on Arm64 or on x86 without
  AVX2. Pictures are unchanged. With AVX2 turned off, a 12-megapixel HEIC photo decodes about 20 % faster and HEVC video
  (through Egami.Video.Hevc) 3.5 to 4.5 times faster; with AVX2 the speed is as before.
- The HEVC encoder's SATD and forward transforms gained 128-bit vector forms too, so HEIC encoding no longer runs them on
  scalar code on Arm64 or on x86 without AVX2. The output is unchanged.
- `HevcDecoderOptions.FrameThreads` (off by default) gives `HevcStreamDecoder` frame threads where
  `EgamiContext.MaxParallelism` is above 1: up to 16 pictures decode at once on threads of the decoder's own (fewer for large
  pictures), each waiting only for the rows of its references that its motion vectors reach, with the deblocking filter and
  SAO following each picture's decoding row by row. The pictures are the same, bit for bit, on any number of threads. A picture
  then comes out of `TryReceiveFrame` a few `Send` calls later, and damage that is not concealed, or a picture hash that does
  not match, throws there. When only a few pictures fit, as at 4K, pictures with wavefront rows or tiles decode one at a time
  with their rows and tiles on all threads, as before. `HevcDecoderOptions.MaxFramesInFlight` bounds the pictures in flight, as
  in Egami.Video. `HevcDecoderOptions.LowDelay` keeps frame threads off even so. Without the option nothing changes.
- With `ConcealErrors`, the coding tree blocks a damaged picture does not decode are now mid-grey, rather than whatever the
  picture's buffer held before, so a broken stream conceals the same way on any number of threads.

## Egami.Barcodes 1.1.0 (2026-12-09)

- `Barcode.Rmqr`, `RmqrOptions` and `RmqrSize` write Rectangular Micro QR Code (rMQR, ISO/IEC 23941) from text, bytes or
  GS1 element strings: all 32 sizes from R7x43 to R17x139, levels M and H, numeric, alphanumeric, byte and Kanji segments and
  ECI. Without a size the symbol is the one of least area that holds the data. The symbols equal zint's. `Barcode.Create`
  makes it.
- rMQR is read, in photos too (turned, in perspective, mirrored, light on dark), with `BarcodeFormat.Rmqr`, which
  `BarcodeFormat.Matrix` and `All` now include, so reads with the default options look for it. A program built against an
  earlier version that names `Matrix` or `All` keeps the earlier value until it is built again.
- `Barcode.MaxiCode` and `MaxiCodeOptions` write MaxiCode (ISO/IEC 16023) from text or bytes: modes 2 and 3 with the
  carrier's postal code, country and class of service, and modes 4, 5 and 6; the Code Sets A to E with the fewest codewords,
  ECI for UTF-8. The symbols equal zint's. `BarcodeModules.IsHexagonal` and `CreateHexagonal` describe its grid of hexagons,
  which `ToPath`, `ToRaster` and the canvas draw with the bullseye. Structured append is not written.
- MaxiCode is read, turned, lightly tilted and mirrored, with `BarcodeFormat.MaxiCode`, which `Matrix` and `All` now
  include, as for rMQR. The result's `Version` is the mode; in modes 2 and 3 the text starts with the postal data.
- `BarcodeResult.Version`, `ErrorLevel` and `SymbolSize` say what kind of 2D symbol was read: the QR, Micro QR or rMQR
  version and level, the PDF417 security level and its data columns and rows, the Aztec layers and share of check
  codewords, and the grid size in modules.
- `Barcode.QrSequence` splits text or bytes over 2 to 16 QR Codes (structured append), each naming its position, the count
  and the message's parity, cut between characters where the parts take about the same number of bits. The symbols equal
  zint's.
- `Barcode.Pdf417Sequence` and `MacroPdf417Options` write Macro PDF417: 2 to 99,999 segments, each with its index, a shared
  file ID, an optional file name and, by default, the segment count.
- Each part of a QR Code sequence or Macro PDF417 file reads as its own result, with `BarcodeResult.StructuredAppend`
  (position, count, ID, last part, file name). `BarcodeResult.Join` puts a complete set back together in order and returns
  `null` for an incomplete or mixed set.
- `Barcode.MicroPdf417` and `MicroPdf417Options` write MicroPDF417 (ISO/IEC 24728) from text or bytes: all 34 sizes in 1 to 4
  columns, PDF417's text, numeric and byte compaction and ECI. Without options the size is the one zint picks. The symbols
  equal zint's. `Barcode.Create` makes it.
- MicroPDF417 is read, in photos too (turned, in slight perspective, light on dark), with `BarcodeFormat.MicroPdf417`, which
  `Matrix` and `All` do not include: reads look for it only when asked. `Version` gives its size (1 to 34), `ErrorLevel` the
  share of check codewords and `SymbolSize` its columns and rows.

## Egami.SystemDrawing 1.0.0-preview.5 (2026-12-09)

Printing. System.Drawing.Printing was left out of the drop-in at first, as it needs Windows' printers; it is in now, with page
writers as printers.

- `Egami.SystemDrawing.Printing` has all 34 public types of System.Drawing.Printing, with System.Drawing's names, members,
  defaults, events and exceptions, and comes in as an implicit using. Measured against System.Drawing with Windows' PDF
  printer, all 2,210 recorded values of events, page geometry and settings match; one more, a `MeasureString` on the printer,
  is 0.014 % wider.
- Printers are page writers the app names at startup in `SystemDrawingOptions.Printers`: `AddPdf` as "Microsoft Print to
  PDF" with that printer's paper sizes, `Add` for others with their `PrinterCapabilities` and file extensions, `Default` for
  code that names no printer. `PrintToFile` picks the writer by the file's extension. With no default set, or a printer name
  not added, printing throws `InvalidPrinterException` with a hint; no file is written unasked.
- Each page's `Graphics` is a printer's (600 DPI, hundredths of an inch, `OriginAtMargins`); a print cancelled mid-way aborts
  the writer, as Windows drops the job.
- `PreviewPrintController` gives each page as an EMF+ `Metafile`, or with `PreviewResolution` (or
  `SystemDrawingOptions.PreviewResolution`) as a `Bitmap`; `UseAntiAlias` is honoured. Played back, the preview pages of six
  test scenes look like System.Drawing's with a median SSIM of 0.988 (text 0.80 to 0.91).
- A page printed to a page writer that draws it on a 96 DPI raster takes 0.4 to 0.9 times as long as drawing it straight on
  a 96 DPI bitmap (the 10-page invoice scene, medians of 7 runs, over several runs).
- `PrintingPermission` and `PrintingPermissionAttribute` are obsolete (SYSLIB0003) and do nothing; the DEVMODE and DEVNAMES
  members throw `PlatformNotSupportedException` (EGSD0001).
- A `HatchBrush` recorded into a metafile is an EMF+ hatch brush, which GDI+ draws at 8 pixels of whatever device plays it,
  where it was a pattern image before.
- An image printer, which System.Drawing has not: `Printers.AddImagePrinter` adds "Egami Image Printer" (or a name of the
  app's), and for .png, .jpg, .bmp, .tif and .emf files. `ImagePageWriter` writes a PNG, JPEG, BMP or EMF per page (numbered
  past one page) or one multi-page TIFF, Group 4 in black and white, at a chosen resolution (300 DPI unless set) and in color,
  gray or black and white (`ImagePrinterOptions`, `ImagePrintFormat`, `ImageColorMode`). Pages are drawn as System.Drawing
  draws them on a bitmap of that resolution, antialiased (`PrinterCapabilities.Antialias`): against System.Drawing on 150 DPI
  bitmaps their median SSIM is 0.985 (lowest 0.959), against the PDF printer's pages 0.825 (it places glyphs by GDI's own
  widths), and a page takes 0.35 times as long as drawing it on a 150 DPI bitmap and saving a PNG.
- `PrintJob.PageSettings` gives a writer the document's default page settings.

## Egami.Metafiles 1.1.0 (2026-12-09)

- `EmfCanvas` writes a `PicturePaint` that repeats one of GDI+'s 53 hatch tiles at a pixel per tile pixel as an EMF+
  HatchBrush, so a player draws it sharp at its own resolution, instead of as a texture.

## Egami train 1.6.0-preview.1, Egami.Metafiles and Egami.Barcodes 1.1.0-preview.1, Egami.SystemDrawing 1.0.0-preview.4 (2026-11-27)

A preview of the next release train (Egami, Egami.Drawing, Egami.Fonts, Egami.Svg, Egami.Css, Egami.Heic,
Egami.Formats.Extended and Egami.Cli), so the work since 1.5.0 can be tried before 1.6.0, with previews of Egami.Metafiles
1.1.0, Egami.Barcodes 1.1.0 and Egami.SystemDrawing. It adds API and removes none. The sections below list the changes: SVG
animation (SMIL and CSS, drawn at any moment, as animated rasters or as frames for video), typed CSS getters and wide-gamut
colors, WOFF and WOFF2 writing, Embedded OpenType, font subsets that keep kerning and ligatures, the `egami font` commands,
line breaking by dictionary for Thai, Lao, Khmer and Myanmar, ruby, emphasis marks and tate-chu-yoko, Word-style justified
lines, bevels and warped paths, EPS previews, EMF writing and metafile recording, Code 93, Codabar, GS1 DataBar, Micro QR and
postal barcodes, MCP prompts and resources in `egami mcp`, faster JPEG XL, and SIMD paths for JPEG, JPEG XL, lossy WebP and
operations on processors without AVX2, Arm64 among them.

- NuGet installs a preview only when asked: `dotnet add package Egami --prerelease`, or the exact version
  (`--version 1.6.0-preview.1`). 1.5.0 (Egami.Metafiles 1.0.2, Egami.Barcodes 1.0.1) stays the default.
- API added since 1.5.0 may still change before 1.6.0. Code built against 1.5.0 keeps working; Egami.Css changes how
  `CssColor` compares and parses `@keyframes` into a new rule type (see its section).
- Egami.Formats.Extended has no changes and ships as 1.6.0-preview.1 to keep the train together. Egami.Heic and
  Egami.Formats.Extended depend on exactly Egami 1.6.0-preview.1; Egami.Metafiles 1.1.0-preview.1 and Egami.SystemDrawing
  1.0.0-preview.4 need the 1.6.0-preview.1 train. Egami.Barcodes 1.1.0-preview.1 needs Egami, Egami.Drawing and Egami.Fonts
  1.0.0 or later, so it installs without the train preview.
- Egami.Video, its codec packages and Egami.Fonts.Substitutes are not part of this preview. Egami.Css and Egami.Cli.Host
  stay unlisted on NuGet.

## Egami 1.6.0-preview.1 (2026-11-27)

EPS previews, faster JPEG XL, and SIMD paths for processors without AVX2.

- EPS is a built-in format (`EpsFormat.Info`, registered in `EgamiContext.Default`, read only): `Raster.Load` returns the
  preview the file carries, never running its PostScript: the TIFF preview behind the DOS binary header, its Windows metafile
  preview drawn at the bounding box size by a metafile format the context has registered (Egami.Metafiles'
  `MetafileFormat.Info`; core Egami does not depend on it), or the EPSI bitmap as `Gray8`. A file with only PostScript probes
  at its bounding box size and fails to load with `UnsupportedFormatException`; plain PostScript is detected so it fails the
  same way rather than as an unknown format.
- `EpsFile` gives an EPS file's parts: the PostScript, the TIFF and metafile previews, the bounding box (`%%HiResBoundingBox`
  first, `(atend)` read from the trailer), creator, title and creation date, Photoshop's ICC profile, XMP packet and image
  resources, and warnings for damage. `EpsDetails` carries the same comments in a loaded raster's metadata.
- Photoshop EPS files load at full resolution: the image Photoshop writes after its `%ImageData` comment (gray, bitmap, RGB
  or CMYK; pixel- or line-interleaved; binary, hex or JPEG) comes before any preview, as `Gray8`, `Rgb8` or `Cmyk8`, with
  `EpsPreviewKind.PhotoshopImage`. Lab and damaged data fall back to the preview with a warning. EPS files placed in
  another (`%%BeginDocument`) are passed over, so a drawing with a placed Photoshop image does not load as that image.
- Up to 64 bytes of spaces, tabs or line breaks before an EPS file's `%!PS` line are skipped, with an
  `Eps.LeadingWhitespace` warning, as PostScript interpreters do; some old files have them.
- The EPS format page, a recipe in the formats guide and a fuzz target (`eps`).
- New diagnostics: `Eps.PreviewLoaded` on every load, and `Eps.*` warnings for damaged headers, sections and previews.
- Faster JPEG XL encoding: the lossless encoder allocates far less and scales better across threads (efforts 5 to 7 learn
  their tree on all threads), and lossy encodes at low efforts allocate about a fifth of what they did. Files are
  byte-identical to 1.5.0's.
- Faster JPEG XL decoding: Modular (lossless) entropy decoding, and VarDCT's render filters, dequantization and inverse
  transforms. VarDCT now uses fused multiply-adds, so a few samples differ from 1.5.0's by one level (0.003 % of 8-bit pixels
  on the test files); every frame of the conformance suite still passes.
- Faster JPEG decoding where AVX2 is missing, Arm64 among them: the inverse DCT, chroma upsampling and YCbCr to RGB
  conversion have 128-bit SIMD paths for x86 and Arm64, giving the same bytes as before; 1.6 to 2.7 times as fast as the
  scalar path on x64 with AVX2 turned off.
- Faster JPEG encoding where AVX2 is missing, Arm64 among them: RGB and RGBA to YCbCr, chroma downsampling, CMYK inks, the
  forward DCT and quantization, and the nonzero-coefficient masks have 128-bit SIMD paths; files are byte-identical to
  before; baseline encodes 3.7 to 4.8 times as fast as the scalar path on x64 with AVX2 turned off.
- Faster JPEG XL VarDCT decoding where AVX2 is missing, Arm64 among them: the DCTs, dequantization, chroma from luma, XYB to
  sRGB and the 8-bit output have 128-bit SIMD paths for x86 and Arm64. Pixels are identical to the scalar path's; the FMA
  kernels run where the processor has FMA, as Arm64 does. 1.4 times as fast as before on x64 with AVX turned off.
- Lossy WebP decoding and encoding use SIMD on Arm64: the VP8 loop filter, transforms, prediction and distortion kernels and
  the YUV to RGB upsampling, which had SSE paths only, now run on 128-bit vectors on x86 and Arm64, giving the same bytes as
  before.
- Faster operations where AVX2 is missing, Arm64 among them: resizing, rotation and transforms, the median, box and Gaussian
  blurs, convolution, emboss, lighting and drop shadows have 128-bit SIMD paths where they had only 256-bit ones, giving the
  same pixels as before; 1.3 to 50 times as fast on x64 with AVX2 turned off.
- Fixed: a WebP file whose EXIF XResolution or YResolution entry holds no values or text threw `ArgumentOutOfRangeException`
  from `Raster.Probe` and `Raster.Load`; such entries now count as missing. An EXIF ColorSpace tag holding text no longer throws
  from `RasterMetadata.GetColorProfile`.

## Egami.Drawing 1.6.0-preview.1 (2026-11-27)

- `Canvas.DrawBevel` draws a `Bevel` over a filled shape: DrawingML's twelve bevel profiles (`BevelProfile`) with a width and
  height, eleven preset materials (`BevelMaterial`) and a `BevelLight` (angle, elevation, intensity; `FromDirection` takes a
  DrawingML rig's `LightDirection`). It is lit in device pixels from the shape's edge distance, which it shares with the PSD
  flattener's bevel and emboss, and drawn as an image on every backend. `Canvas.FillBevel` fills the shape with any paint
  lit as a bevel instead: the paint's own color is lightened and darkened, and a metal's shine takes its hue, closer to
  DrawingML's metal and clear materials. A section in the drawing guide shows both.
- `Path.Warp` sends every point of a path through any function of the plane (a wave, an arch, text bent between two
  curves): lines and curves are split until the result stays within a tolerance, a line whose image stays straight stays a
  line, closed contours stay closed (their closing line bends too) and the fill rule is kept. A recipe in the drawing guide
  bends text into an arch.
- Ruby: `DrawTextLayout` draws each line's `AnnotationRuns` in their ruby style's paint, after the glyphs and before
  line-throughs, with their shadows; `TextLayout.ToPath`, recorded pictures and SVG output hold them too.
- Emphasis marks: `DrawTextLayout` draws `LayoutRunKind.Emphasis` runs in their `TextEmphasis` paint or color, else the
  text's paint; paths, pictures and SVG output hold them. Tate-chu-yoko units draw upright, squashed across the line into
  their em when they are too wide.

## Egami.Metafiles 1.1.0-preview.1 (2026-11-27)

EMF writing: `EmfCanvas` draws Egami's `Canvas` calls into EMF+, EMF or both, checked against GDI, GDI+ and Office.

- `EmfCanvas` is a `Canvas` that writes an EMF to a stream when disposed, leaving the stream open: dual EMF+ by default, or
  EMF+ only or plain EMF (`EmfWriteOptions.Kind`), at a DPI, with a description, or gzipped as EMZ (`Compress`). Paths,
  rectangles, rounded rectangles, ovals and points with solid paints (alpha kept in EMF+), strokes with every `Stroke`
  setting (a hairline as GDI+'s one-pixel pen), transforms, save and restore, rectangle and path clips (intersect and
  difference), the antialias flag, `Clear` and `DrawPaint` are written as EMF+ records and as GDI records (paths,
  `ExtCreatePen`, solid brushes, the world transform, `SaveDC`, clip regions and clip paths). Equal pens, brushes and paths
  are written once; the EMF+ and GDI object tables reuse their slots.
- Paints become brushes:
  - Linear gradients become EMF+ linear gradient brushes with preset colors and the wrap mode for repeat and mirror. A
    clamped gradient gets a brush wide enough to cover the shape. Opaque ones are drawn in the GDI copy exactly too, as
    `EMR_GRADIENTFILL` triangles clipped to the shape.
  - Centered radial gradients become EMF+ path gradient brushes on a circle large enough to hold the shape. Repeating and
    mirrored ones are unrolled into stops.
  - `ImagePaint` and `PicturePaint` become EMF+ texture brushes with the paint's matrix, its wrap mode and the matching
    interpolation mode. A picture paint's tile is drawn at the resolution, as Egami draws picture paints on a raster.
  - Gradients mixed in linear light, or with stops of different alpha, get extra stops so EMF+ readers mix them as Egami
    does.
  - Strokes with these paints are written as their filled outlines.
  - A layer with only an opacity is folded into its shapes' paints when it holds one shape, or shapes whose pixels do not
    meet. A `ColorMatrixPaint` or `BlendPaint` over solid paints becomes the color it draws.
- Images are EMF+ images drawn with `DrawImagePoints`, their source rectangle and interpolation mode, and GDI `AlphaBlend`
  bitmaps of the pixels they use (premultiplied, 32-bit). An `EncodedImage` that is a PNG, or a baseline or progressive
  JPEG, keeps its bytes as they are; other images are written as PNG, with a paint's opacity baked in. `EmfPlusOnly` files
  have no bitmap copy. In the GDI copy, a turned or mirrored image is an image of the call. Lattices and atlases are drawn
  as their images; pictures are played inline, `cacheAsImage` or not.
- `EmfCanvas.DrawImage(image, source, destination, emfPlusImage, emfPlusSource, sampling, paint)` draws one image in the GDI
  part and another (or another rectangle of it) in the EMF+ part, for files that must sample images as GDI+'s own recordings
  do. Egami.SystemDrawing uses it.
- Text is written as outlines by default. `EmfText.Glyphs` (`EmfWriteOptions.Text`) writes glyph runs as text: an EMF+ font
  (the face's family name, the em size, bold and italic) with `DrawDriverString`, and a GDI font with `ExtTextOutW` and glyph
  indices. Synthesized, emboldened and variable faces, turned glyphs, mirrored text and paints other than one color stay
  outlines. Color glyphs are drawn as their layers or images in both modes.
- What EMF cannot hold (sweep and two-point conical gradients, meshes, layers with blending, filters or masks, and
  overlapping shapes in a layer with opacity) is drawn by Egami as an image at `EmfWriteOptions.FallbackScale` and written
  as an EMF+ image and a GDI `AlphaBlend`, with one `Metafile.FallbackImage` warning per kind in `EmfCanvas.Warnings`. In a
  dual file, the GDI copy of what only GDI cannot draw is an image without a warning. A call that blends with what is
  beneath it (a blend mode, a backdrop filter) is drawn by Egami over everything drawn before it, and its image replaces
  those pixels (`CompositingModeSourceCopy`), so raster operations and compositing modes keep their look.
- Files are written as GDI and GDI+ write them: EMR_SETMITERLIMIT holds a whole number, as `SetMiterLimit` writes it; every
  EMF+ record's data size counts its padding; nonzero paths carry GDI+'s winding flag (0x2000). They are still written as
  contours that do not overlap, because LibreOffice fills every EMF+ path even-odd.
- `Metafile.Load(...).Draw(emfCanvas)` writes WMF, EMF and EMF+ files again with the same playback (every file in the test
  corpus).
- Writing 10,000 shapes takes about as long as with `SvgCanvas` (33 ms on average against 28).
- A "Writing EMF" section in the metafiles guide covers the canvas, warnings, `FallbackScale` and EMF+ only files.
- Fixed: Egami's EMF+ player drew path gradients with preset colors mixed from the surrounding and center colors; it now
  uses their own colors. It reads GDI+'s winding flag on paths, and draws images as GDI+ does without
  `PixelOffsetModeHalf`: half a pixel back, inside their rectangle.

## Egami.SystemDrawing 1.0.0-preview.4 (2026-11-27)

Metafiles are recorded.

- The `Metafile` constructors that take a reference device context no longer throw. They record into memory, a file or a
  stream, for a 96 DPI screen whatever handle is given (`IntPtr.Zero` too). `EmfType` chooses EMF+ dual, EMF+ only or GDI
  only, and the description goes into the header. The EGSD0004 warning is gone. The handle constructors and
  `GetHenhmetafile` still throw.
- `Graphics.FromImage` on a recording metafile returns a Graphics that writes every call through Egami.Metafiles'
  `EmfCanvas`: shapes, pens, brushes, images (as image records of the pixels at that moment), clips, transforms, containers
  and compositing, with GDI+'s settings in effect, and text as glyph records. Measuring works as on a bitmap.
- Disposing that Graphics writes the file (a file is created empty by the constructor, as GDI+ does; a stream is written
  from its position and left open). The metafile is then the recorded file: `Size`, `GetMetafileHeader`, `DrawImage`,
  `EnumerateMetafile`, `Clone` and `Save` (PNG) work as for a loaded one.
- Frames are written as GDI+ writes them, measured with System.Drawing: in 0.01 mm, inclusive of the last device pixel in
  the pixel, point, inch, document and millimeter units, as given in `GdiCompatible`. Empty frames in other units and
  negative frames throw `ExternalException`; without a frame, the frame is the bounds of what was drawn.
- As GDI+: a second `FromImage`, or one on a loaded or recorded metafile, throws `ExternalException` (0x8000FFFF); the size
  of a metafile being recorded throws `ArgumentException`; drawing a metafile onto its own recording draws nothing.
- Recorded images sample as GDI+ samples them without `PixelOffsetModeHalf`, with pixel centers on whole coordinates and
  edges fading beyond the image; the GDI copy keeps the image as it is, as GDI+ writes it. GDI+ plays nine recorded test
  scenes within a mean of 0.17 levels of its own recordings of the same calls.
## Egami.Svg and Egami.Css 1.6.0-preview.1 (2026-11-27)

SVG animation: SMIL and CSS animations drawn at any moment, as frames, animated rasters, frozen static copies
and, through Egami.Video, video. Additive to 1.5.0: without a time every document draws as before.

- `SvgRenderOptions.Time` draws a document as it looks at that moment of its SMIL and CSS animations, in `Rasterize`, `Draw` and
  `Draw` by id; `SvgDocument.RenderTreeAt(TimeSpan)` gives the render tree then. With no time set the output is the static
  document, byte for byte the same as 1.5.0.
- `SvgDocument.Animation` (`SvgAnimationInfo`) says whether a document animates, when its last animation ends, the period
  after which it loops (when every animation repeats forever, up to 10 s) and whether some animation waits for a click, key
  or wall-clock time, which never comes.
- Timing per SMIL 3.0 and SVG Animations: begin and end lists with offset, syncbase and repeat values, `dur`, `min`, `max`,
  `restart`, `repeatCount`, `repeatDur` and `fill`. Dependency cycles that never move time forward are cut with an
  `Svg.AnimationCycle` warning; runaway timelines stop at a work limit with `Svg.AnimationLimit`.
- `animate` and `set` change numbers, lengths, lists, colors, paints, path data (morphing when the commands match), keywords
  and references, with `calcMode` (discrete, linear, paced, spline), `keyTimes`, `keySplines`, from, to, by and values,
  `additive` and `accumulate`, in the SMIL sandwich. Animated presentation attributes still lose to CSS rules. Animations in
  error are skipped with `Svg.BadAnimation`. A to animation of a property starts from its computed value, which inherits what
  an ancestor is animated to.
- `animateTransform` animates `transform`, `gradientTransform` and `patternTransform` with translate, scale, rotate (with a
  center), skewX and skewY: replacing the transform list, or appended to it with `additive="sum"`; by and to animations, and
  paced timing by each type's distance.
- `animateMotion` moves its target along a path from an `mpath`, the `path` attribute, or values, from, to and by as coordinate
  pairs: paced by default, or linear, discrete and spline through the path's vertices or `keyPoints`; `rotate` as an angle,
  `auto` or `auto-reverse`; additive and accumulating. The motion comes after the element's own transform, as SVG says.
- `discard` removes its target, and the animations inside it, from its begin time on; a `use` or `url(#…)` reference to a
  discarded element (gradient, pattern, clip path, mask, marker, filter) then acts as a missing one.
- `set` and `animate` can change `class`: style sheet selectors match the classes of that moment, so rules on the element and
  its descendants follow. The `style` attribute cannot be animated, as SVG 2 says; such an animation is reported with
  `Svg.BadAnimation` and has no effect.
- A new fuzz target, `svg-timeline`, builds timelines and draws frames from mutated animated documents.
- CSS animations: `@keyframes` with the `animation-*` properties and the `animation` shorthand run at `SvgRenderOptions.Time`,
  each from when the document loads, with Web Animations timing (delay, iteration count, direction, fill mode, play state),
  per-keyframe easing and `animation-composition` (replace, add, accumulate). Keyframe values are computed in the element's
  context; missing `from` and `to` keyframes take the value below. Numbers, lengths, colors (premultiplied sRGB), transform
  lists (function by function, else matrix decomposition), `translate`, `rotate`, `scale`, `d: path()`, `offset-path`,
  `offset-distance` and `offset-rotate` interpolate; a percentage and a length in another unit interpolate as `calc()`
  mixes them, resolved where the value is used. Other values, custom properties included, change halfway. Animated
  values sit above normal rules and below `!important` ones, and over SMIL's values. `SvgAnimationInfo` counts them.
- The `translate`, `rotate` and `scale` properties and `offset-path: path()` with `offset-distance` and `offset-rotate` now
  move elements, static ones too (CSS Transforms 2, Motion Path 1).
- Lengths in SVG's CSS properties (`stroke-width`, `x`, `r`, `font-size`...) take a `calc()` of percentages and absolute
  lengths, in static style sheets too.
- `SvgDocument.RasterizeAnimation` draws the animations into one animated raster for GIF, APNG, WebP or AVIF, and
  `RenderFrames` hands the same frames over one at a time (`SvgFrame<TPixel>`: raster, time, duration), for a video
  encoder. `SvgAnimationOptions` sets the frame rate (30), start, length and maximum length (10 s): by default one loop
  period, else up to and including the end of the last animation, else the maximum with an `Svg.AnimationLength` warning.
  Still frames merge unless `MergeDuplicates` is off; frames draw on several threads; `MaxFrames` and `MaxTotalBytes` are
  checked before drawing. The raster loops forever when the document loops.
- `SvgDecodeOptions.AnimationFrameRate` makes `Raster.Load` give an animated SVG's frames, as `RasterizeAnimation` draws
  them; `SvgDecodeOptions.Time` draws one moment (or starts the frames there). Without them a load is the static document,
  as before.
- `SvgDocument.Freeze(TimeSpan)` returns a static copy of one moment: animated values written into attributes and `style`,
  motion into the transform, discarded elements and the animations themselves taken out.
- Fixed: `translate()` in the CSS `transform` property now resolves `em`, `rem` and viewport units against the element's font
  size and viewport, as the `translate` property does; they were taken at 16 px and a 100 px viewport.
- Checked against headless Chromium at 5,860 frozen moments of 637 animated files (98.6 % of frames match). Animation
  details that follow from it:
  - An animation with a value that is not legal for its attribute (a misspelt length, color, transform or path; an empty
    `by` path) has no effect, as SMIL says, instead of stepping to the bad value.
  - `currentColor` in a color animation's values interpolates as the element's color at that moment, its animated `color`
    included.
  - An animation that `end` cuts short but `min` extends plays on through the extension until its own repetitions end;
    the fill applies only after that.
  - `animateMotion` with paced timing (the default) follows `keyPoints`, paced by their distances; a motion path of no
    length holds the element at its point; at a corner, `rotate="auto"` turns with the segment that ends there.
  - Animation elements under a failing `systemLanguage`, `requiredExtensions` or `requiredFeatures`, or in a `switch`
    branch that is not chosen, have no effect.
  - An additive sum of path data whose commands differ leaves the value below it.
- Fixed: a rect, circle, ellipse, line, polyline or polygon whose coordinates are too large for a float (such as
  `height="1e48"`) threw an `ArgumentException` while loading; it is now not drawn, with `Svg.BadAttribute` for rects and
  polygons. Found by the svg-timeline fuzz target.
- Animation frames share what does not change from one frame to the next: the parsed style sheets, the cascade of each
  element no animation touches, and each CSS animation's keyframes when their values do not depend on the element. A
  CSS-animated frame costs about what a static draw of the same moment does, with the same output byte for byte.
- The SVG guide's Animation section covers drawing at a time, frames and animated rasters, `Raster.Load` with
  `AnimationFrameRate`, `Freeze`, video, the command line, the limits and the known gaps, with recipes for a GIF and a video
  from an animated SVG.
- Known gaps: a keyframe value of `inherit`, or one holding `var()`, is dropped (animating the custom property itself
  works); `Freeze` writes one set of CSS-animated values for an element that several `use` copies draw with different
  inherited values; the CSS `d` property in a `style` attribute is not read.

Egami.Css:

- Typed getters on `CssComputedStyle`: `TryGetKeyword`, `GetKeywords`, `TryGetNumber`, `TryGetInteger`,
  `TryGetLength`, `TryResolveLength`, `TryGetColor`, `TryGetUrl`, `TryGetFontFamilies`, `GetFontWeight` and `GetFontSize`.
  Each reads one property's computed value as a type and gives false when the value is not of that type. `TryGetColor`
  resolves `currentcolor`, on `color` itself through the parent. `GetFontWeight` resolves `bolder` and `lighter` with the CSS
  Fonts 4 table, and `GetFontSize` the absolute-size keywords (16px `medium`), `larger`, `smaller`, `em` and percentages of
  the parent; both cache their result on the style. Plain values allocate nothing.
- `CssLengthContext` says what relative lengths are worth (font sizes, viewport, the reference length for percentages, and
  optional line height, x-height and `ch` width) and resolves a `CssLength` or a `CssCalc` to CSS pixels with `TryResolve`.
- Wide-gamut colors: a `CssColor` keeps the space it was written in as a `CssColorSpace` (`Space`, one of
  CSS Color 4's twelve, `Srgb` for hex, named colors, `rgb()`, `hsl()` and `hwb()`) and its components there, unclipped
  (`C0`, `C1`, `C2`). `ToColorSpace` converts them to any other space, `CssColor.FromColorSpace` builds a color from them,
  `IsInSrgbGamut` says whether sRGB can show it, and `ToSrgbGamutMapped` maps it into sRGB with CSS Color 4's OkLCh chroma
  reduction (deltaEOK 0.02). `ToString(keepSpace: true)` writes `color(display-p3 ...)`, `lab()`, `lch()`, `oklab()` or
  `oklch()`. `R`, `G`, `B`, `A`, `Level` and `ToString()` are unchanged, so Egami.Svg draws as before.
- Behavior change: `CssColor` equality compares the color space and the unclipped components, so `color(display-p3 1 0 0)`
  no longer equals `rgb(255 0 0)`, and two colors outside the sRGB gamut that clip alike are no longer equal. Colors written
  in sRGB syntaxes inside its gamut compare as before. `CssColor` grows from 20 to 48 bytes.
- `@keyframes` and `@-webkit-keyframes` now parse into a `CssKeyframesRule` (its `Name` and `CssKeyframe`s, each with its
  `Offsets` and `Declarations`, `!important` ones dropped) instead of a `CssUnknownAtRule`. Code that looked for keyframes
  among the unknown at-rules must look for the new type.
- `CssEasingFunction` parses and evaluates CSS Easing 2's easing functions: `linear`, `linear()` with stops, the `ease`
  keywords, `cubic-bezier()`, `step-start`, `step-end` and `steps()` with every jump position, with the before flag.
  Two functions are equal when their form and parameters are, so `ease` equals `cubic-bezier(0.25, 0.1, 0.25, 1)`.
- `CssOrigin.Animation` and `CssCascadedStyle.WithAnimationValues` put animated values in the cascade, above every normal
  declaration and below every important one. A style sheet given the animation origin is refused. Origins are not in
  cascade order as numbers: an important declaration of any origin wins over the animation origin.

## Egami.Heic 1.6.0-preview.1 (2026-11-27)

- A cancelled HEIC save stops within a CTB row of the image it is coding, also on one thread, where it went on to the end
  of the image. Output is unchanged.

## Egami.Fonts 1.6.0-preview.1 (2026-11-27)

WOFF and WOFF2 writing, Embedded OpenType reading and writing, font subsets that keep kerning and ligatures, line breaking
by dictionary for Thai, Lao, Khmer and Myanmar, Word-style justified lines, ruby, emphasis marks and tate-chu-yoko.
Additive to 1.5.0.

Web fonts:

- `WebFontWriter.Write` writes a `Typeface`, a `FontSubset` or sfnt or collection bytes as WOFF2 (the default) or WOFF 1.0
  (`WebFontOptions.Format`), to a byte array or a stream. Every table is kept. WOFF2 stores glyf and loca in the transformed
  form (bounding boxes only where the points do not give them, the overlap bitmap when a glyph needs it) and leaves out the
  hmtx bearings that equal each glyph's xMin; `TransformGlyf` and `TransformHmtx` turn them off. As woff2_compress does,
  WOFF2 sets bit 11 of head's flags (a lossless modifying transform). A WOFF2 file read back gives the same glyf and loca
  bytes as Google's woff2_decompress gives for woff2_compress's file of the same font.
- Collections (TTC and OTC) become WOFF2 collections that share tables as the collection does; WOFF 1.0 holds a single font
  and throws `ArgumentException` for one. A face of a collection is written as a single font.
- The metadata and private data blocks of a WOFF or WOFF2 source are kept unless `WebFontOptions.Metadata` or `PrivateData`
  replace them. The file's version is head's fontRevision; WOFF checksums are computed, whatever the source's directory says.
- Compression is .NET's own Brotli (quality 11, 4 MB window) and zlib (the smallest of levels 9 and 8 with the default and
  filtered strategies, tables stored raw when that is not smaller). WOFF2 files are within 0.5 % of woff2_compress's with
  the hmtx transform off, and WOFF files within 0.5 % of fontTools' at zlib level 9, on the test fonts.
- A glyf table the writer cannot read is stored untransformed with the new `Font.TransformSkipped` warning. A bare CFF font
  throws `ArgumentException`. Input and output are bounded by the context's `SafetyLimits.MaxTotalBytes`.
- `WebFontReader.ToSfnt` turns a WOFF or WOFF2 file back into the TrueType or OpenType font it holds, rebuilding WOFF2's
  transformed glyf, loca and hmtx; a WOFF2 collection becomes a TTC. Bounded by `SafetyLimits.MaxTotalBytes`.
- Embedded OpenType: `Typeface.FromMemory`, `FromFile`, `FromStream` and `FontLoader.LoadAll` read EOT files (versions
  0x00010000, 0x00020001 and 0x00020002), as old Internet Explorer loads them and PowerPoint embeds fonts (.fntdata), with
  XOR-ed data and MicroType Express compression (W3C submission: LZCOMP, then the compact glyf, cvt, hdmx and VDMX tables,
  loca rebuilt). `FontLoader.Probe` reports the new `FontFileKind.Eot`, as does `Typeface.Container`, and font folders index
  .eot files. Every table but glyf and loca comes back as it was; glyphs come back as they were, their push instructions
  written anew and without overlap flags, which MicroType Express does not keep. The root string and embedding bits are not
  enforced; a root string whose checksum is wrong gets a `Font.BadContainer` warning.
- `WebFontFormat.Eot` writes EOT 0x00020001 with the font uncompressed, its header from the OS/2, head and name tables;
  `WebFontOptions.XorFontData` XORs the font data and `WebFontOptions.RootString` sets the root string.

Subsets:

- `FontSubsetter.GlyphsFor` gives the glyphs that draw characters as the shaper does: each one the face maps, the
  decomposition of one it lacks when it draws every part (a missing "ὶ" draws as iota and a combining grave), the
  precomposed characters it maps whose decomposition the text holds (an "e" and a combining acute compose to "é"), and the
  shaper's other stand-ins: the decompositions that Indic, Khmer, Myanmar and Universal Shaping Engine scripts make even of
  characters the face maps (split vowels, Thai and Lao sara am), mirrored brackets for right-to-left text, vertical forms for
  a face without vert, the space for default ignorables and for spaces the face lacks, U+2010 for a missing U+2011, the
  glyphs of the variation sequences the characters make, and the Arabic presentation forms when the shaper would use them
  (for a face with no isol, fina, medi or init feature).
- Subsets that keep kerning and ligatures: `SubsetOptions.LayoutClosure` no longer needs `RetainGlyphIds`. GDEF, GSUB, GPOS
  and MATH are written cut down to the kept glyphs and renumbered through the glyph map, as hb-subset writes them: every
  script and language system stays with the kept features, each feature keeps the lookups that still apply to a kept glyph,
  and each lookup keeps the entries for kept glyphs (coverages and class definitions in their smaller format, classes and
  lookup indexes renumbered, feature variations kept). Lookups that no longer fit 16-bit offsets become extension lookups.
  With `RetainGlyphIds` the same cutting runs without renumbering, so those subsets are smaller too.
- GSUB and GPOS are pruned as hb-subset prunes them: a feature left with no lookup is left out, except one with parameters
  (size, stylistic sets, character variants), one whose feature variations keep a lookup and one a shaper asks for by name
  (frac, numr, dnom, rtlm, vert, kern, vkrn, mark, the Arabic joining forms, rlig, rclt, stch and pref); a language system the
  same as its script's default after the cut is left out, as the shaper falls back to the default.
- The legacy kern table keeps the format 0 pairs of kept glyphs, renumbered and sorted (other formats only with
  `RetainGlyphIds`), and vhea, vmtx and VORG keep the kept glyphs' vertical metrics. The cmap keeps the variation sequences of
  the kept characters and glyphs in format 14.
- A variable face's static subset bakes its layout variations in at its position: GPOS values and anchors, GDEF carets and
  MATH values take their rounded deltas and lose their variation device tables, the feature variations that hold there
  replace their features, GDEF drops its variation store, and vertical advances and origins are written varied.
- `SubsetOptions.LayoutFeatures` sets the features kept and followed by the closure (`OpenTypeLayout.DefaultClosureFeatures`
  by default). `SubsetOptions.Characters` names the characters a subset is for: the cmap then holds only them and the
  shaper's stand-ins for them, not every character of a kept glyph (such as U+FB01 for the fi ligature).
- `SubsetOptions.LayoutClosure` also keeps the dotted circle (U+25CC) the shaper puts before a mark that starts a run, and
  the larger MATH variants and assembly parts of the kept glyphs, so such text draws as with the full face.
- `SubsetOptions.DropHinting` (false by default) leaves TrueType hinting out of a subset: fpgm, prep, cvt and every glyph's
  instructions, with maxp's hinting limits set to none; gasp stays. CFF hints are kept.
- A damaged GDEF, GSUB or GPOS table makes a layout-closure subset throw `CorruptDataException`; one whose major version is
  not 1, which the shaper reads as empty, is left out of the subset.
- Subsets of 5,229 HarfBuzz shaping test cases and of Egami's test fonts in Latin, Arabic, Hebrew, Indic, Southeast Asian,
  CJK and emoji text shape exactly as the full face. One variable case is left out, as its HVAR and gvar give different
  advances and the subset follows gvar as fontTools' instancer does.
- A name-keyed CFF subset keeps only the strings its dicts and glyph names use: the String INDEX held every glyph's name, most
  of a small subset's CFF (a 66-character SourceSans3 subset drops from 28 KB to 6 KB).

Line breaking and justification:

- `WordDictionary` and `WordDictionaries`: word lists by script for breaking text written without spaces between words.
  `WordDictionaries.BuiltIn` holds ICU's word lists for Thai, Lao, Khmer and Myanmar (release 79.1; Unicode License v3, BSD-2
  and BSD-3 notices in THIRD-PARTY-NOTICES.md), about 0.7 MB in all, each loaded on first use in about 2 ms or less. A
  `WordDictionary` comes from a word list (`FromWords`, or `Load` of a UTF-8 list with one word per line), takes user words
  with `WithWords`, and saves to and loads from Egami's compiled form (`.edict`).
- `LineBreaks` and `Paragraph` break Thai, Lao, Khmer and Myanmar between dictionary words, on by default.
  `LineBreakOptions.Dictionaries` picks the set (null for `WordDictionaries.BuiltIn`, `WordDictionaries.None` to break only
  at spaces as before). The segmenter follows ICU's dictionary break engines and gives ICU's word boundaries on the UDHR
  texts of all four scripts; it also never splits a grapheme cluster (ICU does, after a Khmer coeng or Myanmar virama) and
  keeps ໆ and ຯ with the word before them. Thai and Myanmar line starts equal Chromium 129's; Chromium breaks Lao and Khmer
  with older, smaller lists, so it splits some compounds Egami keeps whole. Breaking stays allocation-free, and the
  dictionaries load the first time text of their script is broken.
- `TextSegmenter.Words(text, dictionaries)` returns a `DictionaryWordEnumerator` that splits Thai, Lao, Khmer and Myanmar runs
  into words, counting their letters as ALetter as ICU's word rules do; the old `Words(text)` keeps plain UAX #29.
  `TextLayout.GetWordBoundary` and `CaretMove.NextWord` and `PreviousWord` use the paragraph's `LineBreaking.Dictionaries`.
  Word boundaries equal Chromium 129's `Intl.Segmenter` on the Thai UDHR text and on Myanmar apart from ICU's splits inside a
  grapheme cluster; Lao and Khmer differ where Chromium's older lists do.
- `ParagraphStyle.SpaceShrink` (0 to 1, 0 by default) lets justified lines fit the next word by shrinking their word spaces,
  as Word fills justified paragraphs: by at most that share of the spaces in all, and each space by at most half of what it
  would stretch had the line ended at the break before. The whole word is kept by shrinking before automatic hyphenation is
  tried, and a hyphenated piece may fit by shrinking too. No-break spaces, glyphs and letter spacing keep their widths; last
  lines and lines before a hard break shrink when they must but never stretch; kashida lines that shrink get no tatweels.
  `LineFill.Optimal` uses it as its shrink limit in place of `OptimalLineOptions.ShrinkSpaces`' third. At 0 every layout is
  the same as in 1.5.0.
- `ParagraphStyle.JustifyLineBreaks` (false by default) justifies the lines of a justified paragraph that end in a hard break
  other than U+2029 (LF, CR, CRLF, VT, FF, NEL, U+2028) like wrapped lines, as Word justifies the line before Shift+Enter: they
  stretch to the width, shrink and stretch with `SpaceShrink`, and `LineFill.Optimal` weighs their stretch instead of scoring
  them 0. The paragraph's last line and lines before U+2029 keep `AlignLast`; `TextLine.HardBreak` stays true.
- `ParagraphStyle.StretchNoBreakSpaces` (true by default, as CSS) set to false keeps U+00A0 at its width on justified lines,
  as Word does.
- Fixed: on a justified line with tabs, stretched or shrunk word spaces before a tab moved the text after it off its tab stop.
  Only the justification opportunities after a line's last tab now stretch or shrink, as Word spreads such lines; lines
  without tabs are unchanged.
- Fixed: a line ending inside a run whose shaping is unsafe to break measured a lone mark, such as a Myanmar asat, with a
  dotted circle when the window shaped again began inside a glyph cluster.

East Asian annotations:

- Ruby annotations, after W3C's JLREQ and CSS Ruby Layout: `RubyAnnotation` sets ruby text over, under or (horizontal
  bopomofo) beside a base range, added with `RichTextBuilder.AddRuby` or a new `RichText` constructor and read back from
  `RichText.Ruby`. Mono, group and jukugo ruby (`RubyOptions.Merge`: `Separate`, `Auto`, `Collapse`); ruby wider than its
  base spreads the base 1:2:1 and may overhang kana and punctuation (`RubyOverhang`), narrower ruby spreads by `RubyAlign`.
  Bases never break, in greedy and optimal filling, hyphenation and overflow-wrap; justification leaves them alone; lines grow
  to hold ruby unless their line height does. Vertical lines put over ruby right and under ruby left. Ruby's em box stands
  on its base's (BASE `ideo`/`idtp` em boxes, else centred). `ParagraphStyle.Ruby` sets the options and the size ratio
  (half). Each `TextLine.AnnotationRuns` holds the new `LayoutRunKind.Ruby` runs with `LayoutRun.Annotation`;
  `TextLayout.GetRubyBounds` gives an annotation's box; ink bounds hold ruby, and hit testing and carets stay on the base. A
  section in the paragraph layout guide shows it.
- Emphasis marks, after CSS Text Decoration 3: `TextStyle.Emphasis` takes a `TextEmphasis` (`EmphasisMark` `Dot`, `Circle`,
  `DoubleCircle`, `Triangle`, `Sesame`, `Custom`, or `None` to switch off inherited marks; filled or open;
  `EmphasisPosition` `Over` or `Under`; color or paint). One mark at half size goes centred beside each grapheme cluster but
  spaces, controls and punctuation; marks stand outside ruby on the same side and grow the line; vertical lines put over
  marks right and under marks left. Lines report them as `LayoutRunKind.Emphasis` runs in `TextLine.AnnotationRuns`.
- Tate-chu-yoko, after CSS Writing Modes 3: `TextStyle.CombineUpright` takes a `TextCombine` (`None`, `All` or
  `Digits(2..4)`). In vertical, upright text the combined run is shaped horizontally with `hwid`, `twid` or `qwid` where the
  font has them, squashed to one em across the line when still wider, and breaks, justifies and takes an emphasis mark as
  one ideograph.

## Egami.Barcodes 1.1.0-preview.1 (2026-11-27)

Code 93, Codabar, GS1 DataBar, Micro QR Code and postal barcodes (Japan Post, Intelligent Mail, Royal Mail, KIX and Australia
Post), and faster linear reading.

- `Barcode.Code93` and `Code93Options` write Code 93 (ANSI/AIM BC5) with its two check characters, C and K, and Full ASCII
  when the text needs it; `Barcode.Codabar` and `CodabarOptions` write Codabar (EN 798) with a start and stop character A to
  D, an optional modulo 16 check character and a wide ratio of 2 or 3. `Barcode.Create` makes both.
- Both are read: Code 93 without its check characters and with Full ASCII decoded, Codabar with its start and stop
  characters, as zxing-cpp returns it.
- `BarcodeFormat.Code93` and `BarcodeFormat.Codabar` are new, and `BarcodeFormat.Linear` and `All` include them, so reads
  with the default options look for them too. A program built against 1.0 that names `Linear` or `All` keeps 1.0's value
  until it is built again, as enum values are compiled into it.
- `Barcode.DataBar` and `DataBarOptions` write GS1 DataBar Omnidirectional (ISO/IEC 24724) and its Truncated, Stacked and
  Stacked Omnidirectional forms (`DataBarKind`); `Barcode.DataBarLimited` writes DataBar Limited; `Barcode.DataBarExpanded` and
  `DataBarExpandedOptions` write DataBar Expanded from GS1 element strings, and Expanded Stacked in rows of 2 to 20 symbol
  characters. The symbols equal zint's. `Barcode.Create` makes all three, and `Barcode.FromModules` takes the stacked forms'
  grids.
- All of them are read, as GS1 element strings with `BarcodeResult.Gs1` set: the halves of stacked symbols and the rows of
  Expanded Stacked from different scan lines, joined by their checksum and finder sequence. Expanded symbols made to the
  standard's first edition read too.
- `BarcodeFormat.DataBar`, `DataBarLimited` and `DataBarExpanded` are new and join `Linear` and `All`.
- `Barcode.MicroQr` and `MicroQrOptions` write Micro QR Code (ISO/IEC 18004), versions M1 to M4: the smallest version that
  holds the text at level L (or the level and smallest version asked for), with the level raised while the version holds.
  Segments are numeric, alphanumeric, byte and Kanji as each version allows; there is no ECI. The symbols equal zint's.
  `Barcode.Create` and `Barcode.FromModules` take `BarcodeFormat.MicroQr`, with a quiet zone of 2 modules.
- Micro QR is read at any rotation, in some perspective, mirrored and light on dark, with errors corrected (M1 only detects
  them). The search finds the finder patterns once for QR and Micro QR.
- `BarcodeFormat.MicroQr` is new, and `BarcodeFormat.Matrix` and `All` include it, so reads with the default options look for
  it too.
- `Barcode.JapanPost` and `JapanPostOptions` write the Japan Post customer barcode (カスタマバーコード) from prepared data: the
  7-digit postal code and the address number, letters A to Z as a control code and a digit, padded with CC4 to 20 characters,
  with its modulo 19 check character. An address number too long for the symbol loses its end, as Japan Post's manual says,
  unless `TruncateAddress` is off. The modules are a grid of 6 rows, one dark column per bar; drawn at 0.6 mm per module the
  symbol has the manual's size, 79.8 by 3.6 mm. `Barcode.Create` and `Barcode.FromModules` take `BarcodeFormat.JapanPost`,
  with a quiet zone of 4 modules (2 mm or more).
- `Barcode.IntelligentMail` writes the USPS Intelligent Mail barcode (USPS-B-3200) from the 20-digit tracking code and a
  routing code of 0, 5, 9 or 11 digits: 65 bars with an 11-bit frame check, a grid of 6 rows that gives bars 0.136 inch tall
  at 22 per inch at a 1/44 inch module, with a quiet zone of 6 modules. The spec's examples pass.
- `Barcode.RoyalMail` writes RM4SCC, digits and letters A to Z with start and stop bars and a modulo 6 check character, and
  `Barcode.Kix` PostNL's KIX code, the same characters without them: grids of 8 rows that give Royal Mail's sizes at a 0.6
  mm module, with a quiet zone of 4 modules.
- `Barcode.AustraliaPost` and `AustraliaPostOptions` write the Australia Post 4-State Customer Barcode: the eight-digit DPID
  and, in Customer Barcodes 2 and 3, customer information in the N or C table, with filler bars and four Reed-Solomon check
  symbols over GF(64). `AustraliaPostFormat` names the formats by their FCC (11, 59, 62 and the internal 45, 87 and 92),
  `AustraliaPostEncoding` the tables. The human-readable text is the spec's text representation. A grid of 8 rows gives
  Australia Post's sizes at a 0.55 mm module, with a quiet zone of 11 modules (6 mm). The spec's examples pass.
- The postal symbols equal zint's. `Barcode.Create` and `Barcode.FromModules` take the four formats.
- `BarcodeFormat.JapanPost`, `IntelligentMail`, `RoyalMail`, `Kix` and `AustraliaPost` and the group `BarcodeFormat.Postal`
  are new. Postal barcodes are written, not read, so `Postal` is not in `All` and reads with the default options are
  unchanged.
- Faster linear reading: the scan lines are cut into runs sixteen samples at a time, and each decoder tests the quiet zone
  before its start pattern. A linear read allocates less: no DataBar tables unless DataBar is asked for, and no inverted
  local threshold without 2D formats. Egami's read time as a share of zxing-cpp 3.1.1's, on one thread, went from 0.96 to
  0.64 for Code 128, 0.68 to 0.50 for Code 39, 1.57 to 1.15 for ITF and 0.93 to 0.67 for EAN and UPC; a default read of the
  blackbox and zint test images takes 0.95 of the time it did.

## Egami.Cli 1.6.0-preview.1 (2026-11-27)

MCP prompts and resources, a guide for coding agents, animated SVG input and font commands. Additive to 1.5.0.

- `egami font convert` writes fonts losslessly as WOFF2 (the default) or WOFF, or WOFF and WOFF2 back to TTF, OTF or TTC, by
  `-o`'s extension or `--format`; collections convert to WOFF2 or TTC only. `--no-transform` and `--metadata`.
- `egami font subset` keeps the characters of `--text`, `--text-file` and `--unicodes` (CSS unicode-range syntax). By default
  it keeps the glyphs the layout tables reach and those tables cut down to the kept glyphs, renumbered from 0, so the subset
  shapes as the full font; `--retain-gids` keeps the glyph ids and `--no-layout` gives the smallest file. The cmap maps only
  the asked characters (and the characters the shaper draws in their place), not every character of a kept glyph. Variable
  fonts become static, at `--variation` or the default position. `--no-hinting`, `--name-prefix`, `--face`. It prints the
  glyphs kept, the missing characters and the sizes, and warns about tables it leaves out.
- `egami font info` describes fonts: names, container, outlines, glyphs, units per em, axes, embedding rights, tables and
  Unicode blocks covered; `--json` adds the coverage as a CSS unicode-range. The three are MCP tools (`font_info` read-only).
- Every command takes `--animate [fps]`, which loads an animated SVG input with all its frames (30 a second by default), and
  `--at <time>`, which draws it at one moment (or, with `--animate`, starts the frames there). `egami mcp`'s tools that take
  files take both as `animate` and `at`.
- `egami mcp` serves three resources: `egami://schema/workflow` (the workflow schema, byte for byte), `egami://formats` (what
  `egami formats --json` prints) and `egami://guide` (the agent guide). It offers five prompts, each one message naming the
  tools to call: `thumbnails`, `convert_folder`, `web_images`, `strip_metadata` and `make_workflow`. Both are static: no
  subscriptions or list-changed notices. Egami.Cli.Host 1.6.0-preview.1 serves the resources and prompts a tool declares,
  so other tools built on it can offer their own.
- The package carries `AGENTS.md`, a guide for coding agents that call egami from scripts or through `egami mcp`: commands,
  workflow files, exit codes and common mistakes. Its command lines run with the tests.
## Egami train 1.5.0 (2026-11-23)

The release train (Egami, Egami.Drawing, Egami.Fonts, Egami.Svg, Egami.Css, Egami.Heic, Egami.Formats.Extended and
Egami.Cli) moves to 1.5.0 together. It adds API and removes none, so code built against 1.4.0 keeps working. New since
1.4.0: bitmap tracing into vector shapes (Egami.Drawing, written as SVG by Egami.Svg and as `egami trace`), automatic
hyphenation with built-in dictionaries for 35 languages and optimal (Knuth-Plass) line breaking, math layout data for
equations, faster JPEG and JPEG XL encoding and decoding, KTX and KTX 2 textures, more RAW cameras (CR3, Panasonic, SRW),
PSD flattening extras, JPEG-LS, High-Throughput JPEG 2000, DPX, Cineon and FITS, and DICOM in preview. The sections below
list the changes since 1.5.0-preview.1 package by package; the 1.5.0-preview.1 sections after them list the rest.

- Since 1.5.0-preview.1: bitmap tracing and `egami trace`, the built-in hyphenation dictionaries and optimal line breaking,
  a fix for style changes in the middle of a shaped run, and fixes for damaged files the fuzz runs found. A few members
  added in the preview were renamed or changed before they became stable; each package's section lists them. `.ehyp` files
  that 1.5.0-preview.1 wrote must be compiled again.
- DICOM stays `[Experimental]` (EGAMIX001), and `SampleImage` with it; the `egami` command reads and writes DICOM only with
  `--preview-formats`.
- Egami.Svg has its trace output as the only change, and Egami.Css none; it ships as 1.5.0 to keep the train together.
  Egami.Heic and Egami.Formats.Extended depend on exactly Egami 1.5.0. Egami.Fonts.Substitutes stays at 1.1.0.

## Egami 1.5.0 (2026-11-23)

Changed since 1.5.0-preview.1 (API review before 1.5.0; these members are new in the 1.5 train, so 1.4.0 code is
unaffected):

- `Egami.Compression.Zstandard` is internal again. Egami.Formats.Extended's KTX reader and writer reach it through
  `InternalsVisibleTo`, so Egami.Formats.Extended now depends on exactly the Egami it was built with, as Egami.Heic does.
- Egami.Formats.Extended: `FitsFile.Load` takes `ReaderOptions` (lenient recovery ends the HDU list at a damaged header after
  the primary one, strict throws) and has a `ReadOnlyMemory<byte>` overload. `Texture.Load` takes `ReaderOptions` (also
  `DdsReaderOptions` or `KtxReaderOptions`); options that pick one surface, mip or region are ignored.
- Egami.Formats.Extended renames: `FitsWriterOptions.Keywords` is `Cards`; `Texture.Save`'s stream parameter is `stream`
  (was `output`). `DicomElement.GetStrings` returns `string[]`, as `GetNumbers`, `GetIntegers` and `GetTags` return arrays.

Fixed since 1.5.0-preview.1: damaged files the nightly fuzz runs found (issues 351, 360 to 367 and 380). Every one is
reported as an `EgamiException`, and a Strict incremental decode now succeeds or fails as the whole decode does.

- JPEG XL: a lossless frame with a channel coded smaller than the frame, adaptive LF smoothing on a frame with subsampled
  chroma (skipped now, as libjxl does), and a varblock that does not fit its subsampled chroma group threw
  `ArgumentOutOfRangeException` or `IndexOutOfRangeException`. A lossless Modular frame coded as YCbCr no longer skips its
  color transform. A cropped frame is held to `MaxWidth`, `MaxHeight` and `MaxPixels` like the image: a 122-byte file with a
  2797 × 3156 frame in a 71 × 40 image took seconds to load.
- JPEG 2000: Part 2 features the reader refuses (SIZ Rsiz bit 15, CAP, Part 2 marker segments, arbitrary wavelets, trellis
  quantization, other ROI styles) and components over 30 bits throw `UnsupportedFormatException` instead of
  `NotSupportedException`, so `Raster.Load` callers that catch `EgamiException` see them.
- BMP: an OS/2 Huffman or other whole-read BMP whose header claims more pixel bytes than the file holds was checked against
  `MaxTotalBytes` at the claimed size when the input's length was unknown (an incremental decode), and at the real size when
  known; it is now read in chunks and checked at what arrived.
- GIF: an application extension with an empty identifier block was taken as complete before its sub-blocks had arrived, so a
  Strict incremental decode reported a truncated block.
- TGA: a TGA 2.0 extension area that starts inside the pixel data was used on a seekable input and ignored on one that cannot
  seek, giving different alpha. It is damage now: Strict throws `CorruptDataException`, Lenient warns `Tga.ExtensionInPixels`.
  A footer is one only when it starts after the pixel data, as a stream that cannot seek finds it: a run-length file whose
  pixels reach into what looked like a footer has none (issue 380), and an extension area that starts inside the pixels but
  does not fit before the footer is ignored on both inputs. On a seekable run-length file an alpha type that changes the
  pixels (none, ignore or premultiplied) is applied once the pixels' end is known, so such top-down files decode whole rather
  than a row at a time.

## Egami.Drawing and Egami.Svg 1.5.0 (2026-11-23)

Bitmap tracing, new since 1.5.0-preview.1: black-and-white, grayscale, color, logo and
pixel-art images become vector shapes, and line art becomes stroked centre lines. Additive to 1.4.0.

Changed since 1.5.0-preview.1: `TraceAsync<TPixel>` for a typed raster, beside `TraceAsync` for any raster.

- `raster.Trace(options)` (namespace `Egami.Drawing.Tracing`, also `Trace<TPixel>` and `TraceAsync` with a cancellation
  token) traces a raster's first frame and returns a `TraceResult`: `TracedShape`s back to front (a `Path`, an `Rgba8`
  color, `TracedShapeKind.Fill` or `Stroke`) and their `Palette`, with `Draw(canvas)`, `ToPicture()` and `ToPath(color)`.
  Outer edges run clockwise and holes counter-clockwise, so either fill rule fills the same.
- `TraceMode.BlackAndWhite` splits ink from paper at `Threshold` (Otsu's method when `null`); `TraceMode.Grayscale` and
  `TraceMode.Color` reduce the image to at most `Colors` of its own flat colors (median cut and weighted k-means on a 15-bit
  histogram that leaves out the blends along edges), or to a fixed `Palette`, with optional edge-keeping `Smoothing` for
  photos. Color layers are `TraceLayering.Stacked` (the default: each layer also covers the layers above it, so no gaps
  show) or `TraceLayering.Abutting` (each color only its own area, neighbours sharing one fitted edge).
- Every mode places edges to a fraction of a pixel from antialiased or blurred pixels, reads hard staircases as the line
  through their steps, and fits lines and cubics by least squares after P. J. Schneider, "An algorithm for automatically
  fitting digitized curves" (1990), with corners restored and runs snapped to lines (`SnapToLines`) and circular arcs
  (`SnapToArcs`). `PathFidelity` sets the tolerance, `Corners` the corner angle and `Noise` the smallest region kept;
  `IgnoreWhite` leaves out white. `TraceOptions.BlackAndWhite` is the defaults with `IgnoreWhite`.
- `TraceMode.Logo` traces flat-color art with antialiased edges: each edge pixel is split into the colors it blends, each
  color's coverage becomes a signed edge distance (Gustavson and Strand's antialiased distance transform) interpolated by
  a cubic B-spline, and marching squares on a grid up to 4 × finer places the edges, for rounder curves than color mode
  on small art (synthetic logos: mean edge error 0.06 px, max 0.45 px, at 1 ×). Transparency around the art is left
  out and transparency it encloses traced as white; a photo or gradient throws `ArgumentException`.
- `TraceMode.Centerline` traces line art, sketches and handwriting as stroked open paths along the middle of each line:
  Zhang–Suen thinning, a graph of lines between ends and junctions, spurs and split crossings cleaned up by the
  Felzenszwalb–Huttenlocher distance transform, lines continued straight through junctions, points moved to the middle of
  the ink and each stroke given the width its ink covers (or `TraceOptions.StrokeWidth`). On strokes drawn from known paths
  the centre lines lie within 0.04 to 0.08 px on average and the widths within 4 % from 1 × to 4 ×. `TraceResult.Draw`
  strokes with round caps and joins.
- Presets: `TraceOptions.Logo`, `Poster` (6 colors, smoothed, regions under 16 px merged), `Photo` (16 colors, strongly
  smoothed, looser curves, no snapping), `LineArt` (centerline) and `Sketch` (centerline that drops paper grain), beside
  `Default` and `BlackAndWhite`. On five test photos `Photo` traces draw back within 2.9 % of full scale on average and
  `Poster` traces within 3.5 %.
- Color and grayscale tracing no longer leave slivers of a third color along shallow antialiased edges of large drawings.
- Centerline tracing of an image that is ink everywhere no longer puts points two billion pixels off the image: the image's
  edge counts as paper (found by the new trace fuzz target).
- Egami.Svg writes a trace as SVG through `SvgCanvas`: `result.ToSvg()` and `result.SaveSvg(path)` (or a stream).
- Speed: the distance transforms, region labelling (by runs) and per-pixel passes run in parallel, with
  their buffers pooled, for the same shapes as before. A 3000 × 2400 drawing traces in about 0.15 s in black and white,
  0.24 s in color or grayscale, 0.34 s as centre lines and 0.66 s in logo mode, 1.9 to 3.1 × faster than the first
  version, and no mode allocates more than it did. Stacked color and grayscale layers find the regions that touch by sorting
  instead of hashing, which a noisy image had made very slow: 512 × 512 noise in 16 colors takes 0.39 s instead of 32 s, with
  the same shapes.
- `TraceMode.PixelArt` traces sprites and other pixel art after Kopf and Lischinski, "Depixelizing Pixel
  Art" (2011): a graph joins each pixel to its neighbours of similar color in YUV, crossing diagonals are settled by the
  paper's curves, sparse pixels and islands votes, the cells are reshaped into the simplified Voronoi diagram on quarter
  pixels, and the edges between colors become quadratic B-splines, joined smoothly where three colors meet, that keep
  corners between straight legs of a pixel or more. The paper's spline optimisation then straightens the steps:
  the nodes move, from a fixed seed, to lower the curve's turning plus the fourth power of their distance from where they
  started (in quarter pixels), within half a pixel and never so far that a pixel center comes within 0.15 pixels of the
  curve. One shape per color, stacked or abutting; pixels under half alpha are
  left out, and an image of more than 256 colors throws `ArgumentException`. `TraceOptions.Exact` keeps the pixel squares
  instead, merged into one shape per color, and `TraceOptions.PixelArt` is the preset. A 1000 × 800 sprite sheet traces in
  about 0.1 s.
- Black-and-white tracing is faster, with the same shapes: 8-bit RGB images are read
  in place instead of through a 16-bit copy, noise removal finds its regions' sizes from the labelling's runs, scans for
  neighbours in parallel and hands its regions on, so they are not labelled twice, the boundary scan skips equal rows by
  vector compare, and the levels pass runs in parallel. Path data numbers are written through integers. Native `egami trace`
  on a 12-megapixel drawing takes 0.19 s instead of 0.47 s (1.2 × potrace 1.16), 4 megapixels 0.10 s (1.4 ×).
- Logo mode keeps blunt corners (a bend of half the corner angle or more, all at one point, as on hexagons and octagons)
  and finds sharp tips further out, past where their antialiased sides round off. On the egami-compare gates' 24 synthetic
  logos the edges lie a mean 0.045 pixels from the true outlines (was 0.076), at most 0.44 (was 0.60).
- The palette of a grayscale, color or logo trace is found from the inside of flat areas only, so the colors JPEG noise
  rings around edges no longer take palette entries, and it is cut into more colors than wanted and merged back by least
  added error (Ward), so a noisy large color no longer crowds out a small distinct one. On the egami-compare gates' JPEG
  posters the palettes now match the drawn colors, with 3 to 10 times fewer anchors than before.
- Grayscale and color traces give a soft edge (a blend three or more pixels wide, as JPEG and blur leave) a band of the
  color between its sides, while `Colors` allows, so it fades in a step. On the egami-compare gates' posters the trace
  now has a lower error than VTracer 0.6.5 at no more anchors on 32 of 40 (was 24).
- Pixel-art mode's sparse-pixels window reaches 4 pixels up and left of the crossing and 3 down and right past it (it
  reached 3 and 4), so a dither beside a flat area no longer counts the flat area in. On the egami-compare gates' 13
  sprites the trace keeps the same diagonal as Inkscape 1.4's pixel-art trace at 96.5 % of crossings (was 93.8 %).

## Egami.Fonts 1.5.0 (2026-11-23)

Built-in hyphenation dictionaries and optimal line breaking, new since 1.5.0-preview.1. Additive to 1.4.0. `.ehyp` files
that 1.5.0-preview.1 wrote are version 1 and must be compiled again.

Changed since 1.5.0-preview.1: `Hyphenator.Save`'s parameter is `stream` (was `output`), as in every other `Save`.

- `HyphenationDictionaries.BuiltIn`: hyph-utf8's patterns for 35 languages, compiled into Egami.Fonts (1.3 MB) and each
  loaded the first time it is used, in at most 0.6 ms (German, the largest). They are en-US, en-GB, de-1996, de-1901,
  de-CH-1901, fr, nb, nn, da, es, pt, gl, it, nl, eu, la, ga, cy, pl, sk, sl, hr, bg, uk, be, et, lt, sq, el-monoton, af,
  ka, hi, bn, ta and mn-Cyrl: the languages whose pattern files grant a permissive licence (MIT where they offer several),
  each listed in THIRD-PARTY-NOTICES.md. A lookup falls back a subtag at a time, and `en` finds en-US, `de` de-1996, `no` nb,
  `el` el-monoton and `mn` mn-Cyrl. Other languages (Swedish, Russian, Finnish and more, whose licences are LPPL, copyleft
  or not cleared) load from the user's own pattern files.
- `BuiltIn` is shared and read-only (`IsReadOnly`); `new HyphenationDictionaries(HyphenationDictionaries.BuiltIn)` copies it
  to add to, sharing the built-in hyphenators. `Languages` lists a set's tags.
- `tools/make-hyphenation-patterns.py` fetches the pattern files at a pinned hyph-utf8 commit, checks their SHA-256 and that
  each still grants its licence, compiles them and writes their notices.
- `LineFill.Optimal`: Knuth and Plass's total-fit line breaking, as TeX's, through `Paragraph.Layout` and `LineFlow`. Justified
  lines are weighed by how far their spaces stretch, ragged ones by the squared room they leave (CSS `text-wrap: pretty`), and
  breaks at hyphens, soft or automatic, as penalised candidates; passes at badness 200, 2000, then any line that is not
  overfull. `ParagraphStyle.OptimalLines` (`OptimalLineOptions`) overrides TeX's penalties and the tolerances, and
  `ShrinkSpaces` lets justified spaces shrink by a third. On a 500-paragraph corpus the total demerits are never above greedy
  filling's, and on short paragraphs they match an exhaustive dynamic program.
- `LineFlow.FollowingWidth`: the width optimal filling plans the lines after the next one at (after a first-line indent, say).
  A flow plans the rest of the paragraph and plans again when it is asked for a width the plan did not expect; `Rewind` and
  `Reset` keep the plan.
- `.ehyp` version 2: Norwegian's patterns compile to 137 KB instead of 649 KB and load in about 0.7 ms. The trie stores no
  edge targets, and numbers are varints. Version 1 files are rejected with a clear error.
- Fixed: a color, paint, background, shadow, baseline shift or line height that changes in the middle of a line, in a span that
  shapes like the text before it, took the style of the shaped run's first character, so a red word in a black line was drawn
  black. Lines now cut a `LayoutRun` at every style change, each with its own `StyleIndex`, while the text is still shaped as
  one, so kerning and ligatures across a color change stay; a ligature joining two styles takes its first character's.
  Decorations shared by two spans (one `TextDecoration` instance) now break where the text's color or shadows change.

## Egami.Cli 1.5.0 (2026-11-23)

New since 1.5.0-preview.1:

- `egami trace` traces images into vector shapes with Egami.Drawing's bitmap tracing and writes SVG: `--preset` (`default`,
  `black-and-white`, `logo`, `poster`, `photo`, `line-art`, `sketch`, `pixel-art`) with `--mode`, `--colors`, `--palette`,
  `--layering`, `--threshold`, `--path-fidelity`, `--corners`, `--noise`, `--ignore-white`, `--smoothing`, `--snap-lines`,
  `--snap-arcs`, `--stroke-width`, `--exact` and `--precision`, and `--preview-png` for the trace drawn as a PNG. `egami mcp`
  offers it as the `trace` tool.

## Egami train 1.5.0-preview.1 and Egami.Fonts.Substitutes 1.1.0 (2026-11-13)

A preview of the next release train (Egami, Egami.Drawing, Egami.Fonts, Egami.Svg, Egami.Css, Egami.Heic,
Egami.Formats.Extended and Egami.Cli), so the work since 1.4.0 can be tried before 1.5.0. It adds API and removes none. The
sections below list the changes: faster JPEG and JPEG XL encoding and decoding, KTX and KTX 2 textures, more RAW cameras (CR3,
Panasonic, SRW), PSD flattening extras, JPEG-LS, High-Throughput JPEG 2000, DPX, Cineon and FITS, DICOM in preview, math
layout data for equations and automatic hyphenation. Egami.Svg and Egami.Css have no changes and ship as 1.5.0-preview.1 to
keep the train together.

- NuGet installs a preview only when asked: `dotnet add package Egami --prerelease`, or the exact version
  (`--version 1.5.0-preview.1`). 1.4.0 stays the default.
- API added since 1.4.0 may still change before 1.5.0. Code built against 1.4.0 keeps working.
- DICOM is `[Experimental]` (EGAMIX001); the `egami` command reads and writes it only with `--preview-formats`.
- `Hyphens.Auto` hyphenates only with patterns the caller loads (`Hyphenator.Load`); the built-in dictionaries and optimal
  (Knuth-Plass) line breaking come in a later preview.
- Egami.Fonts.Substitutes 1.1.0 adds STIX Two Math for Cambria Math. It is a stable release that needs Egami.Fonts 1.4.0 or
  later, so it installs without the preview.

## Egami 1.5.0-preview.1 (2026-11-13)

Math layout data for equations (Egami.Fonts) and a Cambria Math stand-in (Egami.Fonts.Substitutes).

- `Typeface.Math` reads a face's OpenType `MATH` table: `MathConstants`, italics corrections, top accent attachments, extended
  shapes, corner kerning, and the variants and assemblies (`MathGlyphVariant`, `MathGlyphAssembly`, `MathGlyphPart`) of
  stretchy glyphs.
- Egami.Fonts.Substitutes bundles STIX Two Math (SIL OFL 1.1) for Cambria Math: `SubstituteFonts.Find("Cambria Math", ...)`
  returns it, and the collection holds it as a sixth family.

Faster JPEG XL lossy and lossless encoding. Files are unchanged byte for byte at every effort.

- The AC strategy search stops an estimate once the channels done so far already make it lose, starting with Y, and keeps
  scratch and estimates per tile. On one thread d1 at effort 5 takes 24–49 % fewer instructions and effort 7 20–45 % fewer.
- 8-bit RGB input with an ICC or parametric profile goes to linear light through a table that gives the same floats as before:
  d1 at effort 3 takes 30–38 % fewer instructions on such files.
- Adaptive quantization, chroma from luma and token context lookup are vectorized; the lossless weighted predictor tokenizes
  in one pass (lossless effort 3: 11–16 % fewer instructions).
- More of the encoder runs on all threads, merged in a fixed order so that files stay the same at every thread count: entropy
  code histograms, clustering and code building; lossless tree learning (samples gathered and deduplicated in parallel); the
  lossless palette, channel palette, RCT and cost estimates; and the 8-bit input conversion at effort 1. On 24 threads lossless
  effort 7 takes 38–48 % less time (flower 1958 → 1021 ms), effort 3 16–62 % less (article-2x 444 → 167 ms) and effort 1 up
  to 19 % less; lossy timings are unchanged within noise. On one thread lossless effort 7 takes 2–27 % fewer instructions and
  effort 3 up to 24 % fewer on screen content.

Faster JPEG XL lossy (VarDCT) decoding. Pixels are unchanged.

- One-thread VarDCT decoding takes 10–12 % fewer instructions (kodim05 d1: 447 → 396 M per megapixel), from the AC
  coefficient loop (one context table, no bounds checks inside a varblock), the edge-preserving filter (factors filled a block
  at a time, no bounds checks), the weighted-predictor LF coefficients decoded with the predictor's state in locals, and the
  last pixels of a row written through the vector sRGB path.

Faster JPEG XL lossless decoding. Pixels are unchanged.

- Lossless and other integer-coded frames loaded as 8-bit or 16-bit pixels go from the decoded samples to the pixels row by row
  on all threads, without a float copy. On 24 threads docs (lossless) loads in 12 ms instead of 39, article-2x in 44 instead of
  152; on one thread lossless decoding takes 8–20 % fewer instructions.

API review of the new formats. These change only API added since 1.4.0, so no released code breaks.

- `JpegLsWriter` is internal: save a raster with `JpegLsFormat.Info` and `JpegLsWriterOptions.BitsPerSample` instead.
- `FitsDetails.Low` and `High` are now `StretchLow` and `StretchHigh`.
- `SampleImage`, `SampleComponent` and `SampleColor` are a preview, like DICOM: `[Experimental]` with the diagnostic `EGAMIX001`.
- DICOM renames:
  - `DicomVoiFunction` is now `DicomWindowFunction`, and `DicomReaderOptions.VoiIndex` is now `WindowIndex`.
  - `DicomWriterOptions.NearLossless` is now `Near`, as on `JpegLsWriterOptions`.
  - `DicomDetails.UsedModalityLut`, `UsedVoiLut` and `UsedMinMax` are now `AppliedModalityLut`, `AppliedVoiLut` and `AppliedMinMax`.
  - `DicomDetails.TransferSyntaxUid` (a string) is now `TransferSyntax` (a `DicomTransferSyntax`).
- DICOM members made internal: `DicomElement.Offset`, `DicomFile.DictionaryEdition`, and the `DicomTag.PixelData`,
  `SpecificCharacterSet` and `TransferSyntaxUid` constants. Use `DicomTag.FromKeyword` or the dataset's keyword indexer instead.
- Docs: `Jpeg2000Details.HighThroughput` says Egami writes no JPEG 2000, and the DPX page says Cineon loads take
  `DpxReaderOptions`.

DICOM and science formats in the `egami` command.

- `--preview-formats` now adds DICOM: `egami info`, `convert`, `run` and the rest read DICOM files as a viewer shows their first
  frame, and save rasters as Secondary Capture. Without the option `egami` neither lists nor reads DICOM. JPEG-LS, DPX,
  Cineon and FITS need no option, as before.
- The Egami.Formats.Extended README, the extended formats page and the CLI guide list DPX, Cineon, FITS and the DICOM preview.

DICOM fixes found by the pydicom and GDCM gates.

- A file whose 128-byte preamble holds a TIFF header (PS3.10 allows it; pydicom's MR_small.dcm has one) loaded as TIFF and
  failed: `WithDicom()` now puts DICOM ahead of the other formats.
- 8-bit and 1-bit samples in OW pixel data of Explicit VR Big Endian files read with each byte pair swapped; OW is 16-bit
  words in the file's byte order, so they are now swapped back.
- Unsigned 32-bit values of 2^31 and up were clamped to 2^31 − 1, so a lossless transcode changed them and 32-bit colour
  showed wrong: they keep their 32 bits, and colour wider than 16 bits shows by its top 16.
- Monochrome JPEG-LS and JPEG 2000 frames, and JPEG frames coded deeper than Bits Stored (GDCM codes 12-bit data as 16-bit
  lossless JPEG), now load through the in-place path JPEG frames of Bits Stored already took, and a frame whose display is
  its decoded values is not mapped at all: a load is within 5 % of the bare codec's.

DICOM writing, a preview. Additive; every new type is `[Experimental]`
(`EGAMIX001`).

- Saving a raster with `DicomFormat.Info` writes a Secondary Capture image: gray as MONOCHROME2, colour as RGB, 8 or 16 bits,
  with new UIDs and the attributes `DicomWriterOptions.Attributes` gives by PS3.6 keyword.
- `DicomFile.Save` writes an opened file again in another transfer syntax, keeping every element: Explicit and Implicit VR
  Little Endian, Deflated Explicit VR Little Endian, RLE Lossless (a new encoder), JPEG Baseline, Extended and Lossless
  (SV1), JPEG-LS lossless and near-lossless, and JPEG XL lossless and lossy. Pixel data already in the target transfer
  syntax is copied as it is; lossy codings record Lossy Image Compression, its ratio and method, and a new SOP Instance UID.
- The writer makes the file meta information with its group length, writes sequences with undefined lengths, swaps the values
  of big-endian files, and gives encapsulated frames the Basic or Extended Offset Table (`DicomOffsetTable`).
- New API: `DicomWriterOptions`, `DicomOffsetTable`, `DicomUid` (`Generate` makes 2.25 UUID-derived UIDs), `DicomFile.Save`,
  and `DicomTransferSyntax.RleLossless`, `JpegBaseline`, `JpegExtended`, `JpegLossless`, `JpegLsLossless`,
  `JpegLsNearLossless`, `JpegXlLossless` and `JpegXl`.

DICOM pixel data, a preview. Additive; every new type is `[Experimental]`
(`EGAMIX001`).

- `Raster.Load` of a DICOM file (registered with `WithDicom()`) decodes a frame: native data at 1, 8, 16 and 32 bits
  allocated, any bits stored and high bit, signed or not, planar or interleaved, in every byte order; RLE Lossless (PS3.5
  annex G); Deflated Image Frame Compression and encapsulated uncompressed frames; JPEG baseline, extended and lossless,
  JPEG-LS, JPEG 2000, High-Throughput JPEG 2000 and JPEG XL. Frames are found by the Extended or Basic Offset Table, or
  from where each codestream starts when the file has neither.
- The load gives what a viewer shows: monochrome images through the Modality LUT or Rescale Slope and Intercept, the VOI
  LUT or window (LINEAR, LINEAR_EXACT, SIGMOID), the frame's own range when the file gives neither, and MONOCHROME1 or
  Presentation LUT Shape inversion, as `Gray8` or `Gray16`; RGB, YBR_FULL, YBR_FULL_422 and YBR_PARTIAL and palette colour
  (segmented palettes too) as `Rgb8` or `Rgb16`. Enhanced multi-frame files take each frame's rescale and window from its
  functional groups.
- `DicomReaderOptions` picks the frame, a window of your own, which window or VOI LUT, and whether to give modality or
  stored values (as `GrayF32`). `DicomDetails` says what was applied, with the cine frame time and rate. Each frame is an
  image for `Raster.LoadAll`, and `DicomFile.LoadFrame` decodes frames of a file already read. MPEG, H.264, HEVC and JPIP
  transfer syntaxes throw `NotSupportedException`.
- The `dicom` fuzz target decodes the first frames every way, with new pixel-data seeds.

High-Throughput JPEG 2000.

- The JPEG 2000 reader decodes HTJ2K (ITU-T T.814 | ISO/IEC 15444-15): the HT block coder's cleanup, SigProp and MagRef
  passes, placeholder passes, HT and Part 1 code-blocks mixed in one tile-component, and the CAP and CPF markers. JPH files,
  raw HT codestreams (.jhc) and HT codestreams in JP2 files load like any JPEG 2000 file, with reductions, regions and
  streaming. The ISO/IEC 15444-4 HTJ2K conformance codestreams decode to the samples of the Part 1 codestreams they were
  transcoded from, and to OpenJPEG 2.5.4's wherever OpenJPEG decodes them (reversible exactly, irreversible within one
  level). An HT photo decodes in about 55 % of the time of the same photo as a Part 1 file; Part 1 decoding is unchanged.
- New API: `Jpeg2000Container.Jph` and `Jpeg2000Details.HighThroughput`. `Jpeg2000Format.Info` adds the jph and jhc
  extensions and the image/jph and image/jphc MIME types.
- Fix: a JPEG 2000 file with subsampled components and tiles, read at a reduction, could throw
  `ArgumentOutOfRangeException` where a component's sample under a tile's first row belongs to the tile above (found by
  fuzzing).

JPEG-LS in Egami.Formats.Extended.

- `JpegLsFormat` reads and writes JPEG-LS (ITU-T T.87, .jls): lossless and near-lossless coding of 2 to 16-bit samples in
  every interleave mode, restart markers, preset coding parameters, mapping tables (palettes), subsampled components, sizes
  from LSE and DNL segments, and HP's colour transforms. `WithJpegLs()` registers it, and `WithExtendedFormats()` now does
  too, ahead of JPEG. Single-scan files stream; a lenient read recovers at the next restart marker.
- `JpegLsWriterOptions` sets NEAR, the interleave mode, the colour transform, the bits of a sample and the restart interval,
  and `JpegLsDetails` keeps what the file said. Files decode exactly in CharLS, and lossless files are the size CharLS writes.

PSD flattening extras, part 1. No API changes.

- `PsdDocument.Flatten`, and Load when it flattens, apply fill opacity inside the formula of Photoshop's eight special modes,
  give Photoshop's Vivid Light and Hard Mix at pure black and white, use the combined mask Photoshop stores for a
  layer with a user and a vector mask, feather masks, and knock out (shallow and deep). The `Psd.MaskFeatherSkipped` and
  `Psd.KnockoutSkipped` warnings are gone.
- Lab documents flatten: their layers blend in Lab as stored (lightness, chroma and hue for the non-separable modes) and the
  result is sRGB. `Psd.FlattenUnsupported` is now only for bitmap, indexed, multichannel and 32-bit Lab files.
- A group's blend mode comes from its section divider when the two disagree, as Photoshop reads it; a pass-through group with
  layers clipped to it blends isolated.
- Against the composites Photoshop stored in 89 public Photoshop-saved files, the Hard Mix and Vivid Light files go from a
  mean error of 30 levels to 0.2, the feathered-mask file from 31 to 0.75, and the knockout file from 12 dB PSNR to 59 dB.
- A Load of the stored composite allocates the same for any height; it allocated about 113 bytes a row (150 for PackBits).

PSD flattening extras, part 2. No API changes.

- Gradient fill layers are drawn: linear, radial, angle, reflected and diamond, with angle, scale, offset, reverse and
  alignment with the layer, color and transparency stops with midpoints, smoothness, and Photoshop 2022's Classic,
  Perceptual, Linear, Smooth and Stripes methods. Pattern fill layers tile the document's patterns (the Patt, Pat2 and Pat3
  tables) with their phase, scale and angle. `Psd.FillSkipped` is now only for noise gradients and missing patterns.
- Adjustment layers: exposure, vibrance, posterize, threshold, photo filter, channel mixer, color balance, black and white,
  selective color, gradient map and color lookup (CUBE tables) apply. `Psd.AdjustmentSkipped` is now only for noise
  gradient maps, color lookups in other forms and version 3 photo filters.
- Against the composites Photoshop stored, the file of 16 stacked adjustment layers goes from 20.6 dB PSNR to 58.5 dB, the
  exposure file from 32.6 dB to 45.7 dB, and a thinned gradient fill from 8.2 dB to 55.3 dB. psd.md lists the settings no
  public Photoshop-saved file checks.

PSD flattening extras, part 3.

- Layer effects are drawn: drop and inner shadow, outer and inner glow, bevel and emboss, satin, color, gradient and pattern
  overlays and strokes (outside, inside or centered; color, gradient or pattern), from the lfx2, lmfx and lfxs descriptors
  and the old lrFX block, with several of a kind, global light, contours, Blend Interior Effects as Group, Transparency
  Shapes Layer and the masks that hide effects. A pass-through group with effects is drawn isolated, as Photoshop does.
  `Psd.EffectsSkipped` is now only for noise gradients, missing patterns, effects on knockout layers and damaged settings.
- New API: `PsdFlattenOptions.ApplyEffects` (on by default) leaves every effect out.
- Against the composites Photoshop stored, the stroke files go from 9 to 30 dB PSNR (two from 10 and 11 dB to exact), the
  group drop shadow file from 18.5 to 55.5 dB, the layer effects file from 6.9 to 28 dB and the multiple strokes file from
  12 to 28.5 dB. psd.md lists the settings no public Photoshop-saved file checks. Files without effects flatten as fast as
  before and allocate no more.

DICOM dataset reading, a preview. Additive; every new type is `[Experimental]`
(`EGAMIX001`).

- `DicomFile.Load` in Egami.Formats.Extended (namespace `Egami.Formats.Extended.Dicom`) reads DICOM PS3.10 files and bare
  datasets: implicit and explicit VR little endian, explicit VR big endian and deflated explicit VR little endian; sequences
  and items of defined and undefined length; encapsulated pixel data as raw fragments with the Basic and Extended Offset
  Tables; text decoded by Specific Character Set, ISO 2022 code extension included. `DicomDataset`, `DicomElement`,
  `DicomTag`, `DicomPersonName`, `DicomFragments` and `DicomTransferSyntax` are the data model.
- The PS3.6 2026d data dictionary and UID registry are embedded, generated by `tools/make-dicom-dictionary.py`.
- `WithDicom()` registers `DicomFormat.Info` (.dcm, `application/dicom`) for detection and `Raster.Probe`; loading the
  pixels throws `NotSupportedException` until the next stage. `WithExtendedFormats()` does not include it.
- Damaged files read leniently with `Dicom.*` warnings, or throw `CorruptDataException` when strict; nesting, memory and
  inflated size are bounded by the safety limits. A `dicom` fuzz target is added.

Stored samples (DICOM and science formats, stage D0). Additive API; loading a `Raster` is unchanged.

- `SampleImage.Load` decodes a JPEG (baseline, extended 12-bit, lossless at 2 to 16 bits; gray or three components), JPEG
  2000 or JPEG XL (integer samples up to 16 bits) to the values its codestream stores, for a container such as DICOM that
  applies its own rescale, window and color rules: one `int` a sample, each component at its own precision and sign
  (`SampleComponent`), with no color conversion (a YCbCr JPEG stays YCbCr, `SampleColor` says so), no widening and no
  offset. JPEG 2000's signed components come back signed, as two's-complement values, not offset by half their range. A
  `FormatInfo` overload reads a codestream taken out of a container without detecting it.

DPX and Cineon. All additive.

- `DpxFormat` and `CineonFormat` in Egami.Formats.Extended, registered by `WithExtendedFormats()`, `WithDpx()` and
  `WithCineon()`, read DPX (SMPTE ST 268, versions 1.0 to 3.0) and Cineon 4.5 in either byte order: 1, 8, 10, 12 and 16-bit
  integer and 32 and 64-bit float samples, packed or filled to 32 bits (methods A and B), luma, depth, RGB, RGBA, ABGR,
  single channels and CbYCr 4:2:2 and 4:4:4, and run-length coded elements. Load gives the stored code values, unchanged;
  `DpxReaderOptions.Linearize` turns printing-density and logarithmic elements into scene-linear float with Kodak's
  conversion, and `DpxReaderOptions.Element` and LoadAll reach every image element. Rows stream unless the element is
  bottom-up or run-length coded.
- Save writes DPX 2.0 (gray, RGB or RGBA at 8, 10, 12 or 16 bits, big endian unless `DpxWriterOptions.BigEndian` is off) and
  Cineon (10-bit RGB). `DpxDetails` and `CineonDetails` keep the transfer, colorimetric and the file, film and television
  fields (timecode, frame rate, slate), and the writers write them back.

FITS. All additive.

- `FitsFormat` in Egami.Formats.Extended, registered by `WithExtendedFormats()` and `WithFits()`, reads FITS (Standard 4.0):
  the primary HDU and every `IMAGE` extension, BITPIX 8, 16, 32, 64, -32 and -64 with BSCALE, BZERO and BLANK, each plane of
  a cube an image of its own, and tile-compressed images (RICE_1, GZIP_1, GZIP_2, PLIO_1, NOCOMPRESS, with quantized floats
  and subtractive dither undone). Load gives `GrayF32` turned upright and stretched into 0 to 1; `FitsReaderOptions.Stretch`
  picks `MinMax` (the default, from DATAMIN and DATAMAX when present), `ZScale`, `Asinh` or `None` for the physical values,
  `Image` picks an image and `Rgb` reads a three-plane cube as one `RgbF32` image. HCOMPRESS is not read.
- `FitsDetails` keeps the whole header as a `FitsHeader` of `FitsCard`s (CONTINUE strings joined, HIERARCH keywords), with
  the HDU, plane, BITPIX, compression and stretch. `FitsFile` lists every HDU (`FitsHdu`, tables included) and reads an
  image's values in file order.
- Save writes one primary HDU at BITPIX 8, 16 (BZERO 32768) or -32 (`FitsWriterOptions.Bitpix`), gray as a 2D image and
  colour as a three-plane cube, with a FITS raster's header cards and `FitsWriterOptions.Keywords`. Files Egami writes read in
  ImageMagick with the same values and orientation, and ImageMagick's read in Egami the same way.

Canon sRAW and Panasonic levels as Adobe's (RAW follow-up). No API changes.

- Canon sRAW and mRAW files take the baseline exposure Adobe DNG Converter gives them, which the camera table now records
  with their white level (the ReducedExposure column). Adobe picks that white level by ISO and moves the exposure with it, so
  the pair gives its brightness at every ISO. The EOS 5D Mark II, 5D Mark IV, 5DS R, 50D, 60D, 6D Mark II, 70D, 7D and
  7D Mark II differ from their full-resolution exposure by -0.25 to +0.35 EV.
- Fix: the hue offset of the sRAW formulas for the EOS 5D Mark II, 7D, 50D, 60D and 1D Mark IV is the one Adobe applies,
  measured on files that differ only in their firmware string. The 7D mRAW's develop loses a 2 % blue cast, and the others
  match Adobe's DNGs within 0.15 % a channel.
- Fix: Panasonic and Leica files with the raw encodings 3 and 4 take the black level Adobe gives them, the file's black tags
  plus 15. The DMC-L10 (whose values Adobe stores with that black subtracted) and the Leica C (Typ 112) sample developed with
  blacks 15 and 4 levels too light.

Faster Fujifilm compressed RAF decoding (RAW follow-up). No API changes; every file decodes bit for bit as before.

- The compressed RAF decoder predicts and codes without branches, reads its bits eight bytes at a time and copies whole
  rows. A 16-bit GFX100S file decodes in 18 % less time with half the allocation, and converts to DNG on one thread in 7.3 s
  (7.8 s before) where Adobe DNG Converter pinned to one core takes 8.2 s.

Smaller DNGs from lossy NEFs (RAW follow-up). No API changes.

- `RawFormat.ConvertToDng` stores a lossy Nikon NEF as Adobe DNG Converter does: the codes before the camera's curve, with
  the curve as the DNG's LinearizationTable (DNG 1.7.1, tag 50712), when the curve rises over the codes the file uses. A
  reader that applies the table gets the same values back, and the develop is the same. The Nikon D90 sample's DNG goes from
  20.9 % larger than Adobe's to 0.7 % smaller, and the corpus's DNGs from 0.7 % to 0.9 % smaller than Adobe's.
- Fix: Panasonic and Leica files whose mapped defective pixels (stored as 0) lie two pixels apart no longer decode
  differently from run to run. Each is filled from the stored samples around it; filling in place on several threads let
  one fill read another's result.

Faster lossless JPEG XL encoding. No API changes; every file is byte for byte the same as before.

- Effort 1 splits planes with vector code and writes its bits two codes at a time without branches.
- The weighted predictor works a row at a time without branches, which removes most of the encoder's branch mispredictions,
  and runs once per channel: tree learning keeps its predictions for coding.
- Tree learning packs each sample's key into one value, counts the properties of large nodes in parallel parts, and learns
  large subtrees at the same time. The RCT search reuses the costs of channels a transform only moves.
- The token writer divides by multiplying, and gradient-only trees (effort 2) code whole rows directly.
- Tree learning sizes its working arrays for each property's values and the tokens in use, reuses them from node to node, and
  learns only as many subtrees at the same time as fit in four times the memory one full set took. Learning subtrees at the
  same time had made effort 10 on 24 threads allocate up to 1.8 times as much as before 2.4.11; the kodim01 photo now
  allocates 1.0 GB instead of 2.1 GB (1.16 GB before 2.4.11) at the same speed, and on one thread efforts 4 to 10 allocate 5
  to 25 % less than before 2.4.11.
- The 0.39-megapixel kodim05 on one thread: effort 1 from 6.8 to 5.3 ms, effort 2 from 61 to 46 ms, effort 3 from 117 to
  76 ms and effort 7 from 945 to 616 ms; on 24 threads effort 7 from 483 to 343 ms, and the 3.4-megapixel flower from 3,350
  to 1,831 ms. Efforts 2 and 3 allocate a third less, effort 7 a fifth less.

Faster JPEG encoding (step 2.4.10). No API changes; every file is byte for byte the same as before, and so the same as
libjpeg-turbo's `cjpeg` with the same settings.

- Huffman coding adds two symbols to its 64-bit buffer per check, writes eight bytes at a time with one test for the 0xFF
  bytes that need stuffing, and finds each value's size without a branch on its sign, which was most of the encoder's branch
  mispredictions (#244). With worker threads, optimized tables count their symbols on the workers while they transform.
- The AVX2 forward DCT works in 16-bit lanes, two blocks per call, with each rotation as paired multiply-adds; the result is
  exactly the scalar transform's (#245).
- RGB to YCbCr with AVX2 uses paired 16-bit multiply-adds instead of 32-bit multiplies, and `Raster<Rgba8>` rows convert
  directly instead of being copied to RGB first (#246).
- The 12-megapixel benchmark photo on one thread: quality 75 4:2:0 from 37.4 to 22.9 ms (from Rgba8, about 41 to 23.5 ms),
  quality 90 4:4:4 from 75.5 to 49.9 ms, and with optimized tables from 106.5 to 72.1 ms. On egami-compare's 24-megapixel gate
  Egami now takes 0.91 to 1.07 times cjpeg's time at quality 75 (1.69 times before) and 0.55 to 0.58 times with optimized
  tables at quality 90 4:4:4.

JPEG XL metadata boxes. No API changes.

- The JPEG XL writer puts Exif and XMP in Brotli-compressed `brob` boxes, at Brotli quality 9 as cjxl does, in lossless and
  lossy files (recompressed JPEGs already used `brob`, at quality 4, and now use 9 too). Pixels and metadata read back as before;
  files without Exif or XMP are byte for byte the same. Photos with camera Exif lose most of their gap to cjxl: egami-compare's
  three wesaturate photos at distance 1 were 6.2 to 7 KB larger than cjxl's and are now within 0.15 % at effort 3, 5 and 7.
  A reader that does not open `brob` boxes no longer sees the Exif and XMP of Egami's files, as with cjxl's.

Faster lossy JPEG XL encoding. No API changes; every file is byte for byte the same as before.

- The vector DCTs keep 4×4, 4×8, 8×8 and 16-point transforms in registers, multiply by 0.5 and 0.25 instead of dividing,
  read each block straight from the plane instead of copying it out first, and start the inverse of a transposed varblock
  from its coefficient layout. The block-size search, which tries every transform on every block, gains most.
- The block-size search and chroma from luma keep their buffers per thread instead of allocating them for every tile.
- One thread, instructions per megapixel: distance 1 at effort 7 about 31 % fewer (2.4 to 2.7 times cjxl's, from 3.6 to
  3.8), effort 5 about 30 % fewer (2.2 to 2.4 times, from 3.1 to 3.4), effort 3 7 to 9 % fewer. flower (3.4 MP) at effort 7
  from 4.10 to 2.98 s on one thread and 609 to 507 ms on 24; it allocates 752 MiB a run instead of 1,036. Lossy decoding
  runs 3 to 8 % fewer instructions from the same DCTs.
- Quantization works on eight coefficients at a time, the bit writer keeps a byte array and writes four bytes at a time,
  and each block's tokens are written through a span: effort 3 runs 12 to 16 % fewer instructions again (2.1 to 3.4 times
  cjxl's, from 2.5 to 3.9), efforts 5 and 7 about 2 to 3 % fewer. Allocation-budget tests now cap what an encode allocates
  per pixel.

Faster JPEG XL decoding of lossy images, group by group. No API changes; decoded pixels are the same as
before.

- A VarDCT frame alone in its file (single-pass or progressive, with or without straight alpha) decodes in libjxl's
  group-local way: each pass group's varblocks are dequantized and transformed as their coefficients are read, then the
  group is filtered (Gaborish, EPF), converted to the output color space and written into the raster from a per-thread
  buffer, and the rows and columns along the group seams are finished from strips once their neighbours are in. A
  single-pass frame no longer has frame-sized coefficient or float planes: decoding allocates about 2 bytes per pixel
  besides the raster, down from about 40.
- 8-bit gray, RGB and RGBA rows are written eight pixels at a time; from XYB to plain sRGB, the color conversion runs in the
  same eight-pixel step.
- Every other lossy frame takes the group pipeline as far as its filters: layers, animation frames, LF frames, frames with
  patches, splines, noise or upsampling, regions and partial files are dequantized, transformed and filtered group by group
  into frame-sized planes, and the steps after the filters work on those. A file with an LF frame (cjxl's progressive DC)
  decodes straight into pixels too, and allocates about 16 bytes a pixel instead of 55. Modular frames and subsampled JPEG
  recompressions run the filters in tiles; the decoder no longer filters a whole frame at once.

Faster JPEG XL decoding of entropy-coded data and Modular images. No API changes; decoded pixels are the
same as before.

- Modular channels decode by the shape of their MA tree, as libjxl's decoder does: a channel with one leaf has no tree walk
  (and the usual gradient leaf a loop with no edge tests), a subtree that tests one property finds its leaf in a table, and
  a subtree whose leaves share the gradient or the weighted predictor runs with that predictor fixed. Other trees walk two
  levels per step on properties worked out first. The weighted predictor runs only for subtrees that use it, inlined, with
  its error rows interleaved.
- The ANS alias table is one 64-bit entry per bucket, and the Modular and HF coefficient loops are compiled for their
  stream's kind (ANS, prefix codes or LZ77), so symbol reads inline without per-symbol checks.
- One thread, instructions per megapixel against main: lossless effort 1 37 % fewer, effort 2 49 %, effort 3 40 %, effort 5
  24 %, effort 7 20 to 27 % and effort 9 27 % (1.6 to 2.6 times djxl's, from 2.1 to 4.9); lossy distance 1 at effort 7 9 to
  20 % fewer (1.8 to 2.6 times djxl's, from 2.2 to 2.8). Allocation-budget tests now cap what a decode allocates per pixel.
- JPEG reconstruction reports a `jbrd` box whose data is not valid Brotli, or whose scan names a missing component, as
  damaged data instead of crashing (found by fuzzing).

KTX and KTX 2 textures: reading. All additive.

- `KtxFormat` (.ktx) and `Ktx2Format` (.ktx2) in Egami.Formats.Extended, registered by `WithExtendedFormats()`, `WithKtx()`
  and `WithKtx2()`, read KTX 1.1 (both byte orders) and KTX 2.0 (uncompressed, or Zstandard and zlib supercompressed): the
  uncompressed Vulkan and OpenGL formats and BC1 to BC7, in the same natural pixel types as DDS. 1D and 2D textures, arrays,
  cube maps and volumes with their mips, through LoadAll and `KtxReaderOptions` (`Surface`, `MipLevel`, `IncludeMipLevels`,
  `ReconstructNormalZ`); `ReaderOptions.MinimumSize` picks the smallest mip that covers it. Load applies `KTXorientation` and
  `KTXswizzle` unless `KtxReaderOptions.KeepStoredLayout` is set. A KTX 2 data format descriptor tags the colour (sRGB,
  linear or H.273 code points) and premultiplied alpha. `KtxDetails` keeps the format, supercompression, layout, mips,
  orientation, swizzle and key/value pairs. ETC, ASTC, PVRTC and Basis Universal throw `UnsupportedFormatException` for now.
- DDS and KTX share their BC1 to BC7 decoders and one texture format table; DDS reads as before.
- `Egami.Compression.Zstandard` in core Egami makes the managed Zstandard codec public: `Compress`, `Decompress` and
  `MaxCompressedLength`.

More RAW cameras. Egami.Formats.Extended adds the `.rwl` extension and its MIME type
(`image/x-leica-rwl`) to `RawFormat.Info`; no other API changes.

- Leica RWL files and Panasonic's older RAW files load: the RW2 reader takes files without a RawFormat tag (0x0118), whose data
  is 12-bit packed with a control byte after every ten values or 16-bit, as for the DMC-FZ8, FZ50 and LX1 and the Leica
  Digilux 3, and the white balance of the oldest files, which give only red and blue (tags 0x0011 and 0x0012, as in the
  Leica Digilux 2). The camera table gains 28 Leica and Panasonic bodies measured from Adobe DNG Converter's DNGs: the Leica
  C (Typ 112), C-Lux, D-Lux 3 to 7, D-Lux (Typ 109), Digilux 2 and 3, V-Lux 1, 4 and 5 and V-Lux (Typ 114), and the
  Panasonic DMC-FZ8, FZ18, FZ30, FZ50, FZ72, G1, GF3, GF5, GX7, L1, L10, LX1, LX2 and LX5. Of these, the 14 bodies whose only
  samples on raw.pixls.us are CC BY-NC-SA were measured from those files locally, and the files were not kept. The DMC-L10
  decodes as Adobe's DNG does, but Adobe stores its values 15 levels lower (a black level it subtracts by a rule not found),
  so Egami's develop of it has slightly lighter blacks.
- A maker file's `ActiveArea` is the sensor's own, from its sensor border tags or the area Adobe gives the camera, instead of
  its crop; the default crop, and so every developed size, is unchanged. Converted DNGs of the Canon EOS 350D and of Panasonic
  and Leica files no longer draw dng_validate's warning about too little padding around the crop.
- Without a NoiseProfile, luminance noise reduction measures the noise from the flattest 8 × 8 blocks at each brightness
  instead of all of them. Over the corpus the measure went from a median 2.2 times the NoiseProfile Adobe DNG Converter writes
  for the same file to 1.2 times (90th percentile from 12 to 4.3 times), so the same setting now reduces about as much as on
  Adobe's DNG of the file.

Canon CR3 develops. No API changes.

- The CRX codec of CR3's sensor data decodes, lossless and C-RAW (quantised 5/3 wavelet, both quantiser versions), its tiles
  and planes in parallel. Over the five corpus CR3s (EOS 250D, M50 C-RAW, R6, 1D X Mark III and PowerShot SX70 HS) the mosaic
  is bit for bit Adobe DNG Converter's inside the active area. Black and white levels, the as-shot white balance, the active
  area and the crop come from the file, and 29 CR3 bodies join the camera table.
- A CR3 now develops, loads as a mosaic and converts to DNG (`RawFormat.ConvertToDng` refused it before). A Dual Pixel RAW
  gives its main image and a RAW burst its first frame. CRX encoding type 1 and the 8-bit single-plane form, which no camera is
  known to write, throw `NotSupportedException`.
- A CR3 of an older body whose white level is not the camera table's (an EOS M50 C-RAW file) gets Adobe's baseline exposure:
  the table's raised by the ratio of the two whites (0.28 EV against 0.02); its develop was 5 CIEDE2000 from Adobe's, now 0.14.
- DNG writing widens BitsPerSample to hold the white level, so a CR3 whose white is 16384 over 14-bit data (EOS R6, R5 crop)
  passes dng_validate.

KTX: ETC, EAC and ASTC. No API changes.

- KTX and KTX 2 read ETC1, ETC2 (RGB8, RGB8A1 and RGBA8, UNORM and sRGB) and EAC R11 and RG11 (unsigned and signed), exactly
  as the Khronos Data Format Specification says, and ASTC in all 14 2D footprints, LDR (UNORM and sRGB, to `Rgba8`) and HDR
  (to `RgbaF16`), bit for bit as ARM's astcenc decodes them. 3D ASTC, PVRTC and Basis Universal are still refused.
- Internal ETC1, ETC2, EAC and ASTC LDR block encoders (effort 0 to 6) for the KTX writer to come; their output does not depend
  on the number of threads.

Samsung SRW. Egami.Formats.Extended adds the `.srw` extension and its MIME type
(`image/x-samsung-srw`) to `RawFormat.Info`; no other API changes.

- SRW files load, develop and convert to DNG: 12-bit packed (both bit orders) and 16-bit uncompressed data, and Samsung's V0,
  V1 and V2 codecs. Over 22 CC0 samples (the NX5, NX10, NX11, NX20, NX200, NX210, NX1000, NX1100, NX300, NX2000, NX30,
  NX3000, NX3300, NX mini, NX1, NX500 in its four modes, Galaxy NX, EX1 and WB2000) the mosaic is bit for bit Adobe DNG
  Converter's inside the active area, and the black levels, white levels, as-shot white balance and crops are Adobe's.
- The black levels and white balance come from the maker note (less its key, tag 0xA020); 22 Samsung bodies join the camera
  table, three of them (NX100, NX300M, EX2F) measured from CC BY-NC-SA samples that were not kept. 12-bit packed data under
  compression 32769, which no sample is known to have, throws `NotSupportedException`.
- DNG writing replaces a ShutterSpeedValue or ApertureValue that contradicts ExposureTime or FNumber with the APEX value (as
  Adobe DNG Converter does; Samsung writes the time and f-number themselves) and ends an EXIF ASCII value without one in NUL,
  so converted SRWs of the NX3000, NX3300, NX mini and NX500 pass dng_validate.

KTX: Basis Universal. No API changes.

- KTX 2 reads Basis Universal: ETC1S (BasisLZ supercompression, with or without an alpha slice, and ETC1S video, whose
  P-frames decode from the last I-frame), UASTC LDR 4 × 4 in all 19 modes (to `Rgba8`, or `Rgb8` when the descriptor has no
  alpha) and UASTC HDR 4 × 4 (as ASTC HDR, to `RgbaF16`). Decoding goes straight to pixels and is bit for bit basisu's own
  unpack. UASTC HDR 6 × 6, XUASTC LDR and XUBC7 are refused by name.
- Internal ETC1S (codebook clustering; quality 1 to 255 sets the codebook size, effort 0 to 6) and UASTC LDR (effort 0 to 6,
  with optional rate-distortion optimization for Zstandard) encoders for the KTX writer to come; their output does not depend
  on the number of threads, and ETC1S files they make pass `ktx validate` and decode the same in libktx.

KTX: writing and whole textures. Additive.

- `Ktx2Format` writes KTX 2.0 through Save and SaveAll with `Ktx2WriterOptions`: `Format` (a `KtxTextureFormat`: the
  uncompressed formats, UINT and SINT, D16 and D32F, BC1 to BC7, ETC1, ETC2, EAC, ASTC LDR in all 14 footprints, ETC1S and
  UASTC LDR), `MipLevels`, `Effort` (0 to 6), `Srgb`, `PremultipliedAlpha`, `Cube`, `Supercompression` (Zstandard or zlib)
  with `CompressionLevel`, `BasisQuality` for ETC1S and `UastcRdo` for UASTC. Left alone it writes the uncompressed format
  nearest the pixel type, or a KTX or DDS source's own format, with the full mip chain. The data format descriptor carries the
  raster's primaries and transfer function. Every file in the test set passes `ktx validate` and decodes the same in libktx
  (`tools/make-ktx-references.py --written`); the output does not depend on the number of threads.
- `Texture` (`Egami.Formats.Extended.Textures`) holds a whole DDS, KTX or KTX 2 texture, every layer, face, depth slice and mip:
  `Load`, `FromSurfaces`, `FromSlices`, `GetImage`, `SetImage`, `GenerateMips`, `TrimMips` and `Save` to DDS or KTX 2 with
  exactly the mips it holds. DDS volume textures are written through it.
- The DDS writer adds the UINT and SINT formats, D16, D24S8, D32F and D32FS8 depth, and NV12, P010 and P016. Integer and depth
  formats, in DDS and KTX 2, write mip 0 alone unless `MipLevels` asks for more.
- Faster, better block encoders, one thread on a 2048² photo: ETC1 and ETC2 at effort 4 about 4.5 times faster with the same
  output (effort 0 is a new fast tier, about 30 megapixels a second), EAC searched in vectors; ASTC at effort 4 0.4 to 0.6 dB
  better and about twice as fast, within 0.25 dB of astcenc `-medium` at 0.5 times its speed or better; ETC1S 1.8 dB better
  and 3.3 times faster; UASTC fills the BC1 and ETC1 bias transcoder hints.

## Egami.Fonts 1.5.0-preview.1 (2026-11-13)

Hyphenation patterns and automatic hyphens. Additive.

- `Hyphenator` (`Egami.Fonts.Layout`) finds where a word may break with a hyphen, by Liang's algorithm (TeX's, LibreOffice's
  and browsers'): patterns in a packed trie, an exception list that wins over them, and `MinBefore` and `MinAfter`. `GetPoints`
  writes UTF-16 offsets and allocates nothing for words up to about 60 characters; no point falls inside a surrogate pair or
  before a combining mark. With hyph-utf8's patterns it breaks "hy-phen-ation" and "al-go-rithm" as TeX does, and every word
  of the English and Norwegian exception lists exactly.
- `Hyphenator.Load` reads hyph-utf8 `.tex` files (`\patterns`, `\hyphenation`, `^^` escapes, the `hyphenmins` header),
  `.pat.txt` lists, LibreOffice `.dic` files (character set, `LEFTHYPHENMIN`, `RIGHTHYPHENMIN`, `NOHYPHEN`, the second
  level after `NEXTLEVEL`; replacement rules throw `NotSupportedException`) and Egami's compiled `.ehyp`, which `Save`
  writes: Norwegian's 27,000 patterns load in about 1 ms from it instead of 100 ms from TeX. `FromPatterns` and
  `WithExceptions` take patterns and `hy-phen-ate` exceptions as text.
- `ParagraphStyle.Hyphens` (CSS `hyphens`: `Manual`, the default, `None` and `Auto`) and `ParagraphStyle.Hyphenation`
  (`HyphenationOptions` with `HyphenationDictionaries` by BCP 47 tag). With `Auto`, greedy filling hyphenates the word that
  crosses a line's end at its last point that fits, in the run's `TextStyle.Language`, within `MinWordLength`, `MinBefore`,
  `MinAfter`, `MaxConsecutiveLines`, `Zone` (applied to justified lines too, as Word does) and `HyphenateCapitalized`. A
  break inside a glyph cluster shapes both pieces again. `None` also ignores soft hyphens.
- Egami.Drawing: `Canvas.DrawTextLayout` draws an automatic hyphen as marked content with an empty ActualText, so text copied
  from a PDF reads the word whole.
- Layout with hyphenation off allocates no more than before: kashida justification's lazy state and the hyphenation state
  share one object made only when used, and a 600-character paragraph's layout allocates 8 bytes less.

## Egami train 1.4.0, Egami.SystemDrawing 1.0.0-preview.3 and Egami.Metafiles 1.0.2 (2026-11-01)

The release train (Egami, Egami.Drawing, Egami.Fonts, Egami.Svg, Egami.Css, Egami.Heic, Egami.Formats.Extended and Egami.Cli)
moves to 1.4.0 together. It adds API and removes none. The sections below list the changes package by package: DDS
textures, PSD layers, RAW camera formats and DNG writing, a HEIC encoder, JPEG XL and AVIF extras, TIFF Zstd and LZMA,
arithmetic and lossless JPEG writing, and speed work in Egami.Drawing and Egami.Fonts. Egami.Svg has no changes and ships as
1.4.0 to keep the train together; Egami.Css and Egami.Cli.Host are unlisted on NuGet from this release on (they still
restore as dependencies). Egami.SystemDrawing 1.0.0-preview.3 and Egami.Metafiles 1.0.2 need Egami 1.4.0.

## Every library package, from the 2026-11-01 releases on

- Each NuGet package carries `AGENTS.md`, a short guide for coding agents next to its readme: Egami's own names, the package's
  entry points, samples from the tested docs samples and common mistakes. The same guides are on the docs site under
  `agents/`, linked from `llms.txt`.
- Each NuGet package carries `THIRD-PARTY-NOTICES.md` at its root, so the notices of the third-party tables, data and code
  Egami uses (libtiff, Unicode, GS1, HarfBuzz and the rest) travel with the package, not only with the repository.

## Egami.Metafiles 1.0.2 (2026-11-01)

- A GDI pen whose dash pattern is shorter than a device pixel (zero-length user-style entries, say) draws solid instead of
  cutting each line into tens of thousands of dashes it could not show: fuzz-found 600-byte EMF files rendered four times at
  128 pixels took 0.9 s and now take 0.09 s. Pens with longer patterns draw as before.

## Egami.Heic 1.4.0 (2026-11-01)

HEIC encoder (HEIC encoder Build Plan tasks 1 to 14). All additive.

- `Save` writes HEIC with Egami.Heic registered (`WithHeic()`), through `HeicWriterOptions`: a managed HEVC intra encoder (CTUs
  of 64, coding units 32 to 8 and 4x4 prediction, the 35 intra modes by SATD then rate-distortion search, transform trees to
  4x4, RDOQ, sign data hiding, transform skip, deblocking, SAO by rate-distortion, an adaptive quantizer, wavefront rows on
  several threads with the same file on any number). `Quality` follows heif-enc's scale, so a quality gives about heif-enc's
  size with x265; at `Effort` 4 the files are about as small as x265's medium preset at the same SSIMULACRA2 score, in about
  its time.
- Lossy files are Main (8-bit) or Main 10 4:2:0; `Chroma` and `BitDepth` ask for 4:4:4, 4:2:2, 4:0:0 and 12 bits (format
  range extensions), and `Lossless` writes 4:4:4 RGB exactly, coded without transform or quantization.
- The file: hvc1 items, or a grid of 512 x 512 cells above 8,912,896 samples (`GridTileSize` for others); alpha as an auxiliary
  Main 4:2:0 image (`AlphaQuality`); nclx color, an ICC profile when needed, `clli` and `mdcv` for HDR; Exif and XMP items,
  `irot` and `imir` for the orientation; an ISO 21496-1 gain map (`GainMapQuality`); a thumbnail (`ThumbnailSize`); and a
  `TargetSize` search. A raster of several frames writes its first, with a warning.
- The patent notice in the README, the NuGet description and the XML docs names encoding too.

2.9.10: HEVC inter frames (H.264 and HEVC Build Plan tasks 19 to 25). All additive.

- Egami.Heic's HEVC decoder decodes inter pictures: reference picture sets and the decoded picture buffer with output in order
  (bumping), merge, AMVP and temporal motion vector prediction, 8-tap and 4-tap interpolation, default and explicit weighted
  prediction, inter residuals and the deblocking filter's motion-based strengths, for Main, Main 10 and the range extensions
  formats to 12 bits. Every frame of the 147 JCT-VC HEVC_v1 and 35 RExt conformance streams in scope equals HM 18.0's and its
  decoded picture hash, on one thread and, for the streams with tiles, wavefronts or slices, on five.
- `HevcStreamDecoder`, `HevcDecoderOptions`, `HevcFrameInfo` and `HevcPictureKind`: a public HEVC video decoder, as
  `Av1StreamDecoder` is for AV1, for Egami.Video's HEVC support and any other source of HEVC access units (Annex B, or an hvcC
  record and length-prefixed samples).
- HEIC image sequences with inter frames (bursts, animations) load every frame, equal to libheif's `heif-dec -S`; a sequence
  with a still image loads as its sequence, as an all-intra one already did, and no longer gives a `Heic.SequenceFirstFrame`
  warning.

Video Build Plan task 31: HEVC decode speed. No API changes.

- HEVC decodes 3.5 times faster at 1080p and 5 times faster at 4K 10-bit on one thread: inter prediction, weighted
  prediction, SAO, the deblocking filter, the inverse transforms and intra prediction run with AVX2 or SSE2 (scalar code
  elsewhere, with the same output), and the merge and AMVP candidate lists stop at the candidate the stream picks. In
  instructions a frame it now takes 1.99 times FFmpeg's at 1080p and 1.73 times at 4K 10-bit, from 13.9 and 19.3 times.

## Egami.Formats.Extended 1.4.0 (2026-11-01)

DNG writing, PR C: gates, fixes and docs.

- DNGs are smaller: rows of a tile past the image's edge code to almost nothing, tiles are sized near 256 pixels per axis to
  leave the least padding, as Adobe sizes them (`DngWriterOptions.TileSize` is now `int?`, `null` by default), and previews are
  JPEG quality 80. Over egami-compare's RAW corpus, a lossless DNG with the medium preview is 0.7 % smaller than Adobe DNG
  Converter's, within 2 % file by file but for a lossy Nikon NEF (21 % larger: Adobe keeps its codes before the tone curve).
- A DNG source's own tag values are kept exactly, not re-encoded from what Egami read, and a measured black level keeps seven
  decimals: every converted file develops as its source does, within a level in 16 bits.
- X-Trans tiles code as one component and an X-Trans DNG holds its active area only, as Adobe stores them, so LibRaw reads them. Adobe's dng_validate finds nothing of
  Egami's own: PreviewColorSpace is LONG, a source's raw tags stay out of a thumbnail IFD0, stale raw digests and malformed
  EXIF resolutions, UserComment and LensSpecification are left out.
- Previews develop faster (half-size ones without colour noise reduction, LinearRaw ones from a 2 × 2 average): on one thread
  the corpus converts in 70 % of the time Adobe DNG Converter takes on one core.

DNG writing, PR B. Additive.

- `RawFormat.ConvertToDng` converts any RAW file Egami reads to DNG with its sensor data as decoded, laid out as Adobe DNG
  Converter does: a 256-pixel thumbnail and the camera tags in IFD0, the raw data in 256 × 256 tiles in a SubIFD, a JPEG preview
  in another. Levels, areas, CFA pattern, linearization and opcode lists come from the file, both illuminants' matrices and the
  baseline exposure from the file or the camera table, and EXIF, XMP and the maker note (in Adobe's MakN form) come along; a DNG
  source keeps every tag. All 38 files of the RAW corpus Egami reads load back with their mosaic bit for bit. CR3 is refused.
- `RawFormat.Info` writes DNG, so `Save` with it, `egami convert x.nef x.dng` and `Raster.Transcode` work: a RAW mosaic raster
  becomes a CFA DNG, any other raster LinearRaw. A transcode from RAW to DNG with no operations keeps the sensor data.
- `DngWriterOptions` with `DngCompression` (lossless JPEG, default, with CFA rows as pairs; Deflate; None; JPEG XL) and
  `DngPreview` (None, Thumbnail, Medium, Full).

Camera RAW. All additive; it ships in one release.

- `RawFormat`, registered by `WithExtendedFormats()` and `WithRaw()` ahead of TIFF, reads DNG 1.0 to 1.7 (colour filter arrays
  of any pattern and LinearRaw; uncompressed, lossless JPEG, Deflate, lossy JPEG and JPEG XL data in strips or tiles; the
  linearization table, black level patterns and deltas, white levels, active area and default crop) and the makers' formats:
  Canon CR2 (with sRAW and mRAW), Nikon NEF and NRW, Pentax PEF, Sony ARW and SR2, Olympus ORF, Panasonic RW2 (RawFormat 4 to
  8) and Fujifilm RAF (uncompressed and compressed, lossless and lossy, X-Trans and Bayer), with each maker's white balance,
  black levels and crops. Decoded mosaics match Adobe DNG Converter's bit for bit on 22 CC0 sample files. Of Canon CR3 it
  reads the previews and metadata; its CRX-coded sensor data is not decoded, so a develop throws `NotSupportedException`.
- Load develops the image (`RawReaderOptions`): white balance as shot, automatic or custom (`Temperature`, `Tint`) with
  dual-illuminant matrix interpolation and ForwardMatrix; bilinear, Malvar-He-Cutler and AHD demosaicing (`Demosaic`, AHD by
  default) and Egami's own X-Trans demosaic; exposure and BaselineExposure; highlights clipped, blended or rebuilt
  (`Highlights`); DNG opcode lists 1 to 3 and camera profiles (HueSatMap, LookTable, ProfileToneCurve), and an opt-in default
  tone curve measured from Adobe Camera Raw's default rendering (`DefaultToneCurve`); raw-domain wavelet luminance noise
  reduction (`LuminanceNoiseReduction`, off by default) and chroma noise reduction (`ColorNoiseReduction`, 25 by default).
  Output is `Rgb16` sRGB, or rendered straight into the RGB space `ConvertColorTo` names, its ICC profile attached.
- Colour for the maker formats comes from a camera table of 556 cameras, measured from Adobe DNG Converter's output as a black
  box, which also gives the levels and crops a file does not.
- Lens corrections (`LensCorrections`): the file's own DNG opcodes, else Lensfun XML and Adobe LCP profiles read at run time from
  `RawReaderOptions.LensProfiles`, a system Lensfun install and the folders Adobe's software installs its profiles in (no
  profile data ships), else, with `AutoChromaticAberration` (off by default), an automatic lateral chromatic aberration
  correction. `RawDetails.LensProfile` names what was applied.
- `RawOutput.Preview`, `HalfSize` and `Mosaic` return an embedded preview, a half-size develop or the untouched sensor data;
  `ReaderOptions.MinimumSize` picks the smallest preview or half-size develop that covers it, and LoadAll gives the develop and
  each preview. `RawDetails` keeps the camera, sensor layout, levels, the develop's white balance and colour matrix, opcodes,
  previews, exposure settings, lens profile and the maker note; EXIF, GPS and XMP come through.
- The `egami` command develops RAW inputs in every command, and its `--raw-*` options set the develop. A "Developing camera RAW"
  guide says which options suit which work.

DDS textures, stage A (reading). All additive; it ships with the rest of DDS in one release.

- `DdsFormat`, registered by `WithExtendedFormats()` and `WithDds()`, reads DDS textures: the legacy header (DXT1 to DXT5,
  ATI1 and ATI2, bit masks, luminance, P8 palettes, YUY2 and UYVY) and the DX10 header's DXGI formats, every one DirectXTex
  reads: BC1 to BC7 with BC6H signed and unsigned, UNORM, SNORM, sRGB, float, UINT and SINT formats, the packed floats and
  packed 565, 5551 and 4444 formats, depth and stencil, and packed and planar video. Each loads as its nearest pixel type,
  BC4, BC5, BC6H and BC7 bit for bit as the Direct3D specification defines them. Premultiplied files are un-premultiplied and
  `_SRGB` formats tagged sRGB.
- Mips, cube faces, array slices and volume depth slices: Load reads mip 0 of the first, LoadAll every surface (and with
  `DdsReaderOptions.IncludeMipLevels` every mip), `DdsReaderOptions.Surface` and `MipLevel` pick one, and
  `ReaderOptions.MinimumSize` picks the smallest mip that covers it. `DdsReaderOptions.ReconstructNormalZ` rebuilds blue for
  two-channel normal maps. `DdsDetails` keeps the DXGI format, mips, dimension, cube flag and alpha mode.

DDS textures, stage B (writing).

- Save writes DDS: the uncompressed formats and BC1 to BC5 (`DdsTextureFormat`), with a full mip chain made by `MipChain`
  (`DdsWriterOptions.MipLevels`), an encoder effort of 0 to 6 (`Effort`), sRGB formats (`Srgb`), premultiplied alpha
  (`PremultipliedAlpha`, DXT2 and DXT4 under the legacy header) and the legacy header whenever the format allows
  (`Dx10Header` forces DX10). SaveAll writes texture arrays and cube maps (`Cube`). A raster loaded at mip 0 and unchanged
  since writes the file's own mips.

DDS textures, stage C (BC7 and BC6H encoders).

- `DdsTextureFormat.Bc7`, `Bc6h` and `Bc6hSigned`: BC7 searches modes, partitions, rotations and p-bits by effort; BC6H fits
  HDR colour in the decoder's domain, with the two-region modes from effort 3. The `egami` command writes them with
  `--set dds.format=bc7` and the other `dds.` keys. A Textures guide says which format suits which content.
- Against texconv 2026.5.8.1: every file it writes decodes to its own decode, on every mip (BC4 and BC5 SNORM within an
  8-bit level, which texconv rounds through R8_SNORM), and at the default effort the encoders reach a higher PSNR on 28 photos:
  BC1 +0.84 dB, BC3 +0.65, BC4 +0.96, BC5 +0.98, BC7 +0.71. BC7 encodes 15.7 times as fast as texconv's CPU path, and BC1 and
  BC3 five times as fast as ImageMagick. Legacy Q8W8V8U8 files as texconv writes them (an alpha mask without the alpha flag)
  now load.

## Egami 1.4.0 (2026-11-01)

HEIC encoder, core side. No public API change.

- Saving to HEIC with core Egami alone says that the Egami.Heic package writes it, rather than that the format has no writer.
  The still image item layout of the AVIF writer is shared with Egami.Heic's HEIC writer; AVIF files are unchanged byte for
  byte.

DNG writing, PR B: what format packages need from core.

- `IFormatConverter`: a writer may convert a file of another format without decoding it to pixels; `Raster.Transcode` asks it
  when there are no operations and the reader options ask for nothing. Egami.Formats.Extended's DNG writer uses it.
- `JpegLosslessWriter.Write` and `WriteCfa` are public, for formats that store lossless JPEG streams (DNG tiles).
- `EgamiInput` has a public constructor and `Dispose`, for a format package that runs a load itself.

DNG writing, PR A: lossless JPEG in TIFF. No public API change.

- TIFF compression 7 at `Quality` 100 writes lossless JPEG (SOF3, T.81 annex H), as `Quality` 100 already does for WebP: 8 and
  16-bit gray, RGB and CMYK, in strips and tiles, each unit a whole stream with its own tables and the predictor that codes it
  smallest, with `ParallelCompression`. RGB stays RGB and inks stay as they are. Other qualities write baseline JPEG as before,
  and a lossless JPEG source keeps its compression on re-save even after an edit.
- The TIFF reader reads lossless JPEG strips and tiles at every depth from 2 to 16 bits (before, compression 7 was read at 8
  bits only), as raw samples without colour conversion, including DNG's layout of a CFA row as two components half as wide.
  8-bit lossless JPEG pages now load their samples as they are, CMYK inks included, instead of through the JPEG colour path.
- The lossless JPEG writer codes rows of samples as well as pixels, internally, for DNG tiles: a CFA mosaic coded as two
  components half as wide, as Adobe DNG Converter writes it, is 20.5 % smaller than one component on 32 corpus mosaics (15 to
  38 % on Bayer sensors, under 2 % on X-Trans). Lossless JPEG encoding of images is as fast as before.

JPEG XL extras, PR D: partial display. No public API change.

- `RasterDecoder.OpenIncremental` opens a JPEG XL file once its image header has arrived, and `RenderPreview` draws what has
  arrived of a still as libjxl's progressive flush does: nothing until a frame's LF sections are in, then the LF image
  upsampled, sharpening group by group and pass by pass; lossless files fill in group by group or, squeezed, level by level. At
  every cut of the test files and the 144 cuts of egami-compare's truncated set it shows a preview exactly when djxl
  `--allow_partial_files` does, within one level at 8 bits of its picture. Rows come out after the last byte, the same pixels as a
  whole-file load.
- JPEG XL files with an LF frame of level 4, or a Modular color channel smaller than its frame, are reported as damaged
  (`CorruptDataException`) instead of crashing the decoder; found by the new jxl-partial fuzz target.

JPEG XL extras, PR C: Butteraugli and lossy efforts 8 to 10. All additive.

- `CompareOptions.Butteraugli` adds libjxl's psychovisual distance to `Raster.Compare`: `CompareResult.Butteraugli` (the
  largest difference anywhere, under about 1 for images that look the same) and `Butteraugli3Norm`. Translated from libjxl
  0.12; within 0.1 % of butteraugli_main on the analysis corpus. Off by default; about half a second a megapixel.
- Lossy JPEG XL takes efforts 8 to 10 as cjxl does: from 8 the encoder decodes its frame, measures it with Butteraugli and
  refines the quantization field (two rounds at 8, four from 9), with slower entropy coding; 10 also tries every 32 × 32 block
  position and downsamples iteratively from distance 10. Efforts 8 and 9 above distance 0.5, and 10 always, code the frame
  whole rather than in chunks. Kodak photos come out within 0.2 % of cjxl's size at distance 1 with the same Butteraugli and
  SSIMULACRA2 scores, at 1.2 to 1.3 times cjxl's time.

JPEG XL extras, PR B: lossless efforts 8 to 10 and patches. All additive.

- `JxlWriterOptions.Effort` takes 1 to 10. Lossless 8 and 9 learn their context tree from more properties, try more color
  transforms and weighted predictor settings, and find LZ77 copies (greedy at 8, optimal at 9 and up); a frame of more than
  eight groups is coded group by group, as libjxl does. Lossless 10 tries every predictor under one tree for the whole image.
  Sizes are within 1 % of cjxl 0.12's at the same effort on photos and smaller on screenshots. Lossy 8 to 10 code as 7 until
  the Butteraugli-driven search comes.
- Lossless JPEG XL finds patches from effort 5, as cjxl does: repeated shapes such as letters are coded once in a reference
  frame. Text screenshots of up to eight groups come out 12 to 57 % smaller at efforts 5 to 7 (600×400 crops of a terminal,
  code and documentation page), within 0.1 % of cjxl's; larger frames find patches at effort 10, as cjxl's do. Photos, and
  efforts 1 to 4, write the same bytes as before.

Arithmetic and lossless JPEG writing, stage C: speed (Build Plan task 8's gate). No API changes; every file is byte for byte
what it was.

- On one thread a 24-megapixel photo now encodes faster than libjpeg-turbo's cjpeg in every mode the gate covers: lossless
  (predictor 1) 2.3 s to 0.93 to 1.06 s (cjpeg 1.46 to 1.59 s), progressive arithmetic 0.66 s to 0.38 to 0.40 s (cjpeg 0.47
  to 0.49 s), sequential arithmetic 0.26 s to 0.22 to 0.28 s (cjpeg 0.25 to 0.31 s). The lossless encoder computes each
  difference once with a loop per predictor and writes the Huffman codes with the bit buffer in registers, and 8-bit pixels
  skip the 16-bit conversion; the arithmetic coder renormalizes with one shift, and progressive arithmetic finds each band's
  coefficients from vector compares; arithmetic lossless (SOF11) codes a row at a time.

Arithmetic and lossless JPEG writing, stage B: lossless. All additive.

- `JpegWriterOptions.Lossless` and `JpegLosslessOptions` write lossless JPEG (T.81 annex H): SOF3, or SOF11 with `Arithmetic`,
  predictors 1 to 7 (`Predictor`, or picked per image when left null), point transform 0 to 15 and 2 to 16 bits (`Precision`,
  from the pixel type when null), gray, RGB (Adobe transform 0) and CMYK, never subsampled or color-converted, so the samples
  load back exactly. Huffman tables are made for the image (annex K.2); every sample is held until the end, counted against
  `SafetyLimits.MaxTotalBytes`. The restart interval is rounded up to whole rows, as T.81 asks. libjpeg-turbo's `djpeg` decodes
  the SOF3 files exactly, within 0.2 % of `cjpeg -lossless`'s size at the same predictor, and Richter's libjpeg decodes the
  SOF11 ones exactly. A point transform or a lower precision is reported as `Save.DepthReduced`; `Progressive` or
  `ColorType = Ycck` with `Lossless` throws `ArgumentException`, and `GainMap` with it `NotSupportedException`.
- The jpeg-write fuzz target also writes arithmetic and lossless files.

Arithmetic and lossless JPEG writing, stage A: arithmetic coding. All additive.

- `JpegWriterOptions.Arithmetic` writes arithmetic-coded JPEG (T.81 annex D's QM-coder with the models of annexes F and G):
  sequential (SOF9) and, with `Progressive`, progressive (SOF10) files, 8 and 12-bit, gray, YCbCr, CMYK and YCCK, any
  subsampling and restart interval, at the default conditioning so no DAC segment is written. Each file decodes, in Egami and
  in libjpeg-turbo's `djpeg`, to exactly the pixels of the Huffman file with the same options, and is no larger than
  `cjpeg -arithmetic`'s file. A sequential arithmetic file streams in one pass at either precision. An Ultra HDR gain map is
  left out with a `Save.GainMapDropped` warning; `GainMap` with `Arithmetic` throws `NotSupportedException`. The Huffman paths
  are unchanged.
- `JpegTransformOptions.Arithmetic` writes the transform's result arithmetic-coded, so a Huffman file can be repacked smaller
  with no change to its pixels, as `jpegtran -arithmetic` does. The default stays Huffman.

TIFF LZMA (Build Plan "Egami TIFF: ZSTD, LZMA and LERC", tasks 5 to 9). All additive.

- TIFF reads LZMA compression (34925), with the horizontal and floating-point predictors, through a fully managed xz and
  LZMA2 decoder written from the xz format specification and the LZMA SDK's (no native code, no packages): every stream the xz
  CLI writes at presets 0 to 9 and -e, with the delta filter and any check (CRC32, CRC64 and SHA-256 verified), decodes byte for
  byte, at about 0.6 times liblzma's speed. Filters other than delta and LZMA2 are refused by name.
- `TiffCompression.Lzma` and `TiffWriterOptions.LzmaPreset` (0 to 9, default 6, as libtiff's): TIFF writes LZMA as libtiff does,
  each strip or tile an xz stream of the delta filter and LZMA2, with a managed encoder on xz's presets (fast mode on hash
  chains, normal mode on binary trees with price-based parsing), within 4 % of liblzma's size and at 0.5 times its speed or
  better. libtiff and GDAL read Egami's LZMA files, and Egami reads theirs, with identical samples. LZMA is slow by nature: the
  default compression stays Deflate.

TIFF ZSTD (Build Plan "Egami TIFF: ZSTD, LZMA and LERC", tasks 1 to 4). All additive.

- TIFF reads ZSTD compression (50000), with the horizontal and floating-point predictors, through a fully managed Zstandard
  decoder written from RFC 8878 (no native code, no packages): every frame the zstd CLI writes at levels 1 to 22, with
  `--long`, with and without the checksum, decodes byte for byte, at about three quarters of libzstd's speed on one thread. A
  damaged strip keeps what decoded before the damage, with the usual short-strip warning.
- `TiffCompression.Zstd` and `TiffWriterOptions.ZstdLevel` (1 to 22, default 9, as libtiff's): TIFF writes ZSTD with a managed
  Zstandard encoder following libzstd's level ladder, within 5 % of libzstd's size at levels 1 to 15 and at 0.6 times its speed
  or better. libtiff and GDAL read Egami's ZSTD files, and Egami reads theirs, with identical samples. The predictor defaults as
  for Deflate; `ParallelCompression` and streamed saves work; `CompressionLevel` stays Deflate's.

AVIF extras (progressive AVIF, sample transforms, mini files, more encode options). All additive; defaults write and read what
they did, except that a layered image now loads its best layer.

- A progressive (layered) AVIF loads its best layer at the image's full size, equal to avifdec, instead of its first layer
  with the `Avif.BaseLayerOnly` warning, which is gone. `AvifReaderOptions.Layer` picks a layer (an lsel property in the file
  is honoured otherwise), and `AvifDetails.Layers` lists each layer's size.
- `RasterDecoder.RenderPreview` draws a progressive AVIF's best layer received so far at full size while its bytes arrive, as
  it draws a progressive JPEG's scans; other AVIF files still decode at the end.
- Sample transforms (sato items, AVIF 1.2): files that combine AV1 images into one of more bits, such as the 16-bit files
  `avifenc --depth 16` writes, load at the transform's depth, every expression the specification allows evaluated over the
  planes; `AvifDetails.HasSampleTransform` says so, and `AvifReaderOptions.SampleTransform = false` loads the fallback image.
- Files with the compact mini box (the mif3 brand of the HEIF amendment draft) load with their alpha, gain map, ICC, Exif and
  XMP; `AvifFormat` recognizes them by their ftyp minor version.
- `AvifWriterOptions.Progressive` writes two layers as `avifenc --progressive` does, and `Layers` up to four `AvifLayer`s, each
  with its quality and scale; `BitDepth = 16` writes 16 bits through a sample transform (8+8 lossless, 12+8 lossy), with the
  8- or 12-bit image as the fallback; `TargetSize` searches the quality for the largest file not above a size
  (`Avif.TargetSizeExceeded` when quality 0 is larger); `GainMapQuality` codes a gain map at its own quality;
  `FilmGrainDenoise` (1 to 50) denoises and writes AV1 film grain parameters that decoders add back. A raster loaded with
  `AvifReaderOptions.FilmGrain = false` gets its grain parameters written back on save. Layered images larger than one AV1
  frame are written in one layer (`Avif.LayersDropped`).
- AVIF extras gates (egami-compare): `TargetSize` then searches the quantizer between quality steps, so files land within 5% under
  the size, and a progressive image's first layer is coded without Variance Boost, which makes it 2 to 6% of the file instead of 4
  to 8%.

For camera RAW (Egami.Formats.Extended). Additive.

- `FormatInfo.ConvertsColor`: a format whose reader renders `ReaderOptions.ConvertColorTo`'s colour space itself (a RAW
  develop) gets the option passed through, instead of Egami converting the pixels after the load. Every other format loads
  as before.

JPEG XL extras, PR A: animations, layers and extra channels written. All additive.

- JPEG XL animations through `Save`: a raster with more than one frame is written as an animation, lossless or lossy, with
  each frame's delay (1 ms ticks) and the loop count, each frame cut to the rectangle that changed and blended or replaced as
  cjxl does from an APNG. Sizes are within 2 % of cjxl 0.12's at efforts 1 to 4 and lossy (at equal Butteraugli and
  SSIMULACRA2), and djxl decodes them to the same frames. `JxlWriterOptions.FirstFrameOnly` writes a still on purpose; before,
  only the first frame was written, with a `Save.FramesDropped` warning.
- `JxlImage.WriteLayers` and a public `JxlLayer` constructor: layers with their place, blend mode, duration and name, which
  `ReadLayers` reads back field for field.
- `JxlWriterOptions.ExtraChannels` and `JxlExtraChannelImage`: depth, selection masks, thermal data, spot colors and other
  extra channels of any bit depth and subsampling, coded lossless in lossless and lossy files. Lossless CMYK keeps its black
  channel instead of being converted to RGB.
- Lossless JPEG XL at effort 2 codes a frame of more than eight groups group by group, each with its own context model, as
  libjxl does: screenshots are up to 20 % smaller and match cjxl -e 2 within 0.01 %. Smaller images are written as before.

2.3.10: PSD layers. All additive.

- `PsdImage.ReadLayers` (and `ReadLayers<TPixel>`) reads every layer of a PSD or PSB with its pixels into a `PsdDocument`:
  `PsdLayerImage`s bottom to top, each in the type Load would use with straight alpha, at its own size and place, with its
  group in `ParentIndex` and its pixel mask as a `PsdMask`; CMYK layers come as an `InkRaster`. The channels are read in file
  order (raw, PackBits, Deflate and Deflate with prediction, 1 to 32 bits, PSD and PSB), so the stream need not seek; damaged
  layer data is a warning outside strict mode. A file without layers reads as one Background layer.
- `PsdDocument.Flatten` composites the layers as Photoshop does, with each layer's `Info` as changed: all of Photoshop's blend
  modes (Soft Light by Photoshop's formula), opacity and fill opacity, pixel masks with density and default color, vector masks
  (filled non-zero, antialiased), clipping, pass-through and isolated groups, blending ranges, solid color fills, and levels,
  curves, hue/saturation, brightness/contrast and invert adjustment layers. 8 and 16-bit documents blend their stored values,
  32-bit ones linear light. Effects, other adjustments, gradient and pattern fills, knockout and mask feathering are left out
  with one warning a kind (`Psd.EffectsSkipped`, `Psd.AdjustmentSkipped`, `Psd.FillSkipped`, `Psd.KnockoutSkipped`,
  `Psd.MaskFeatherSkipped`). `PsdDocument.FlattenInk` flattens CMYK documents onto inks with the ink canvas's math.
  `PsdFlattenOptions.ApplyAdjustments` turns adjustment layers off. On Photoshop-saved files (psd-tools' and ag-psd's test sets)
  the flattening is within a mean half level of Photoshop's own composite.
- `PsdReaderOptions.Composite` (`PsdComposite.Auto`, `Stored`, `Flatten`): by default Load, Probe and the row readers flatten
  the layers of a file saved without Maximize Compatibility, one layer at a time, instead of returning the white placeholder
  with `Psd.NoComposite`; `Stored` keeps the old behavior and `Flatten` flattens any file.
- `PsdLayer.FillOpacity` and `PsdLayer.LayerType` (`PsdLayerType`: pixel, text, shape, smart object, fill, adjustment, group);
  PSD's Linear Dodge and Subtract keys now map to `BlendMode.Add` and `Subtract`.
- `BlendMode` gains Photoshop's other modes: `Divide`, `LinearBurn`, `LinearLight`, `VividLight`, `PinLight`, `HardMix`,
  `DarkerColor`, `LighterColor` and `Dissolve` (values 31 to 39), in DrawImage, BlendColor, Compositor and on inks. Dissolve's
  pattern is a fixed hash of the pixel's place, not Photoshop's.

Small format gaps from the on-demand list. All additive.

- ICNS: Apple icon families read and write, registered in `EgamiContext.Default` next to ICO (`IcnsFormat`,
  `IcnsReaderOptions`, `IcnsWriterOptions`, `IcnsDetails`, `IcnsEntry`, `IcnsEntryEncoding`). Every entry kind reads: PNG,
  JPEG 2000, run-length encoded ARGB, run-length encoded RGB with its 8-bit mask, and the old 1, 4 and 8-bit icons on the
  Mac OS palettes with their 1-bit mask. Load gives the best entry and LoadAll every entry; Save writes 8-bit RGBA PNG
  entries, one a raster or `IcnsWriterOptions.MacSizes` (16 to 1024) resized from one, with a table of contents.
- BMP: `BmpWriterOptions.RunLength` writes `Indexed4` and `Indexed8` as RLE4 and RLE8, which ImageMagick and Pillow read
  with the same pixels. OS/2 Huffman 1D files, which threw `UnsupportedFormatException`, now load, with
  `BmpCompression.Huffman1D` in their details.
- `ColorProfile.ToIccV2` writes a version 2.4 ICC profile for software that reads only version 2: `curv` curves, text tags
  and the encoding's own white point. Little CMS converts through it as through the version 4 profile, within 1 in 255.

- `IMultiImageReader` and `IMultiImageWriter` are public, so a format plugin's files can hold several images that LoadAll
  returns and SaveAll writes, as TIFF pages and DDS surfaces are; `FormatDetails.PixelsChanged` is overridable, so a plugin's
  details can drop what held only for the pixels as loaded. Additive.
- Progress on long saves. All additive. `SaveProgress`, and overloads of `Save`, `SaveAsync`, `SaveAll`, `Transcode` and
  `TranscodeAsync` that take an `IProgress<SaveProgress>` and a `CancellationToken`, shaped like Egami.Video's
  `MediaProgress`: a report as the save starts, at most one every 250 ms, and a final one. Row writers (PNG, JPEG, BMP, TGA,
  TIFF, QOI, Netpbm, Radiance) count rows, GIF and APNG count frames and multi-page TIFF pages; AVIF counts AV1 superblock rows, lossy JPEG XL its
  stages and lossy WebP its macroblock rows. Lossless JPEG XL and WebP and the other formats report only start and end. The
  token now also stops a synchronous save, between bands and inside those codecs, and a canceled file save deletes the file.
  A save without a handler or token runs as before.
- Tracing through `System.Diagnostics.ActivitySource`. All additive. `EgamiTracing.SourceName` ("Egami") names the source;
  loads, probes, saves and transcodes start the activities `Egami.Load`, `Egami.Probe`, `Egami.Save` and `Egami.Transcode`,
  tagged with the format, size, frame or image count and bytes, and marked as errors when they throw. OpenTelemetry picks them
  up with `AddSource("Egami")`. While nobody listens, nothing is started or allocated.
- 8-bit blends through `Compositor` (the Porter–Duff operators and the integer blend modes, with or without coverage) run two
  to three times faster with the same bits: their vector lanes now inline into the kernels, and a solid color loads as one
  splat. A 512-pixel solid source-over row through coverage takes 0.78 µs instead of 2.35 µs; a 10-pixel row 54 ns instead of
  124 ns.

## Egami.Drawing 1.4.0 (2026-11-01)

- The ink canvas blends with core Egami's ink math, which the PSD flattener shares, and takes the new blend modes (Divide to
  Dissolve, 2.3.10); its pixels and speed are unchanged.

- Text on premultiplied 8-bit canvases blends a run's glyphs a row at a time instead of a glyph row at a time, with the same
  pixels (glyphs that would cover the same pixel go one after the other): 20 lines of 16 px text take 0.50 ms instead of
  0.93 ms. With Egami's faster 8-bit blends, Egami.SystemDrawing's `DrawString` of 20 lines takes 0.78 ms instead of
  1.00 ms (GDI+: 0.73 ms).
- Fills without antialiasing allocate nothing per row (about 88 bytes a row before), and thin shapes in a large box, such as
  a one-pixel diagonal line, rasterize on one thread instead of fanning out, with the same pixels: Egami.SystemDrawing's
  100 one-pixel `DrawLine` calls take 1.06 ms instead of 2.06 ms and allocate 287 KB instead of 3 MB (GDI+: 0.49 ms).
- An `ImagePaint` drawn with `GdiPlusHighQualityBicubic` or `GdiPlusHighQualityBilinear` and no rotation or skew sums each
  source row across once per thread instead of once per device pixel, with the same pixels: an EMF+ file of high-quality
  images through Egami.SystemDrawing plays in 5.4 ms instead of 14.4 ms (GDI+: 5.4 ms). Taps inside the image read its rows
  directly.
- Image paints convert their texels row by row straight into the shader, with no converted raster in between and no
  clearing: Egami.SystemDrawing's scaled `DrawImage` of a 640 × 480 photo takes 3.3 ms instead of 3.8 ms (GDI+: 3.5 ms).
- Fills without antialiasing take a shorter path on rows with exactly two edge crossings, as every row of a line, rectangle or
  other convex shape has: the one run between them, with the crossings and pixel columns computed as before, so the pixels are
  the same. Egami.SystemDrawing's 100 one-pixel `DrawLine` calls take about 30 % less time.
- An `ImagePaint` filled straight onto a raster canvas, mapped without rotation or skew and with no mip level, reads its image's
  rows as the shading reaches them instead of converting the whole image to float texels first, when the image is not the
  canvas's own pixels; the pixels are the same. Each shading thread keeps the few rows it read last. Egami.SystemDrawing's
  scaled `DrawImage` of a 640 × 480 photo allocates 6 KB instead of 4.9 MB, and drawing a 64 × 64 part of it takes 0.7 ms
  instead of 2.6 ms.

## Egami.Fonts 1.4.0 (2026-11-01)

- Shaping text for the first time takes about 30 % less: each glyph's GDEF properties are looked up in the class tables once
  per face and kept (the tables are searched for every glyph before, and again after each substitution), code points 0 to 255
  map through a 256-entry table read once from the character map, and `Font.Shape` fills the run's arrays in place instead of
  growing lists and copying them. The glyphs and positions are the same. Egami.SystemDrawing's `MeasureString` of a line it has
  not measured before takes about 8.3 µs instead of 12 µs on a slow cloud machine.

## Egami.SystemDrawing 1.0.0-preview.3 (2026-11-01)

- `Graphics.MeasureString` takes about 0.7 µs instead of 7.1 µs for a 43-character line it has measured before, and allocates
  0.7 KB instead of 13 KB, with the same sizes; GDI+ takes 0.56 µs. Shaped runs of strings up to 256 characters are kept per
  font (up to 1,024, emptied when full), a family's face match is kept per style, and measuring builds no per-character
  list. A string not measured before still costs about 7 µs, the cost of shaping it. `DrawString` gets the same cache and
  allocates half as much (239 KB instead of 451 KB for 20 lines).

## Egami.Cli 1.4.0 (2026-11-01)

- `--lossless` also writes lossless JPEG when the output is JPEG (the predictor picked per image, no point transform;
  `--set jpeg.lossless.predictor=N` and the other `jpeg.lossless.*` settings choose more), and the new `--arithmetic` writes
  arithmetic-coded JPEG on every command that writes. `rotate`, `flip` and `auto-orient` keep their lossless JPEG route with
  `--arithmetic`, repacking the result with arithmetic coding.
- `--progressive`, `--target-size`, `--qgain-map` and `--denoise` on every command that writes, for the AVIF extras (and
  `--progressive` for JPEG and JPEG XL too); 16-bit AVIF is `--bit-depth 16`.
- `egami layers in.psd folder`: each layer of a PSD or PSB as a PNG at its own size, each pixel mask as a gray PNG, and
  `layers.json` with every layer's and group's name, place, size, blend mode, opacity, visibility and group (2.3.10). Also an
  MCP tool.

## Egami 1.3.1 (2026-10-29)

A bug-fix release of the Egami train for GDI+-look text, with Egami.SystemDrawing 1.0.0-preview.2. Egami.Drawing and
Egami.Fonts carry the fixes below; Egami, Egami.Svg, Egami.Css, Egami.Heic, Egami.Cli and Egami.Formats.Extended have no
changes and ship as 1.3.1 to keep the train together. Two members are added (`GdiPlusText.Baseline` and
`Font.GdiPlusAscent`); nothing is removed or changed.
Egami.SystemDrawing 1.0.0-preview.2 needs Egami 1.3.1.

## Egami.Drawing 1.3.1 (2026-10-29)

- `Antialiasing.GdiPlus` draws two to three times faster and allocates nothing per fill once warm, with the same pixels: a
  filled ellipse through Egami.SystemDrawing with `SmoothingMode.AntiAlias` takes 78 µs instead of 255 µs, close to Egami's
  exact coverage.
- `LcdSampling.Gdi` (the GDI+ look's ClearType) keeps a hinted TrueType font's dropout control (SCANCTRL and SCANTYPE), as
  GDI+ does, so thin horizontal strokes no longer vanish: SimSun's bars at 18 to 24 px, about a third of a pixel thick, fell
  between two rows' sample points. With embedded bitmaps off, SimSun at 18, 20 and 24 px now differs from GDI+ by 0.00 to
  0.88 levels per pixel instead of 0.27 to 11.35; Microsoft YaHei, whose dropout leaves out stubs, stays within 0.08. Latin
  text matches GDI+ slightly closer. Egami's own sampling is unchanged. Egami.Fonts' hinter now reports each glyph's scan
  control, internally.

## Egami.Drawing and Egami.Fonts 1.3.1, Egami.SystemDrawing 1.0.0-preview.2 (2026-10-29)

Where GDI+ puts text in a layout box (2.7.6 task 28), measured on Windows. Additive; Egami's own text output is unchanged.

- `GdiPlusText.Baseline(font, box, align, typographic)` (Egami.Drawing) gives the baseline `Graphics.DrawString` puts one line
  on in a box with a line alignment, and `Font.GdiPlusAscent` (Egami.Fonts) the ascent below the line's top it uses: for a
  grid-fitted font, the cell ascent rounded or the VDMX maximum at the size, in whole pixels. All 9,720 baselines probed
  (10 fonts, 11 to 24 px, box heights, fractional positions, both formats, three alignments) equal GDI+'s, and the email
  button of the report matches GDI+ with no vertical shift (mean difference 0.91 levels on black, 0.50 on #0078d4).
- Egami.SystemDrawing's `DrawString` follows the same rule: one line is a cell tall plus 1/8 em with the default format (more
  lines are a line spacing each), and ClearTypeGridFit puts the first baseline that whole-pixel ascent below the rounded line
  top. Of 3,900 single-line ClearType placements probed, 3,899 now equal GDI+'s (1,362 before); AntiAlias placements improve
  from 1,634 to 2,751. With `StringFormatFlags.LineLimit` (as in `GenericTypographic`) text of one line is drawn in a box
  shorter than a line, as GDI+ does. `FontFamily.GetCellAscent` and `GetCellDescent` use the typographic metrics of fonts that
  set USE_TYPO_METRICS, as GDI+ does.

## Egami.Fonts 1.3.1 (2026-10-29)

- A face that `FontFallback` picks now takes all of the font's rendering settings: `EmbeddedBitmaps`, `HintingTarget`,
  `Metrics`, `Embolden`, `StemDarkening` and `ColorGlyphs` were dropped before (the palette stays the face's own). So SimSun
  found by fallback from `Font.WithGdiPlusLook()` text draws its 12 to 17 px bitmaps, as GDI+ font linking does (probed: the
  linked face's aliased bitmaps), and grid-fitted metrics apply to fallback runs too. Fonts that set none of these shape and
  draw as before.

## Egami.Video 1.3.0 (2026-11-17)

With Egami.Video.H264, Egami.Video.Hevc and Egami.Video.Cli 1.3.0, all at Egami.Video's version: an H.264 encoder, AAC LC
decode and encode, and fixes. Additive to 1.2, apart from AAC as the new default audio codec in .aac, .m4a and .mp4 files
(below). Egami.Video needs Egami 1.4.0 or later and Egami.Video.Hevc Egami.Heic 1.4.0 or later, so they install beside
both Egami 1.4.0 and the 1.5 previews. See [Encoding AAC](docs/articles/guides/aac-encoding.md) and
[H.264](docs/articles/guides/h264.md).

- `AdtsFormat` reads and writes raw AAC in ADTS frames (.aac, .adts): one `CodecIds.Aac` packet per frame with the header and
  CRC stripped, the AudioSpecificConfig built from the first header, ID3v2 tags at the start read into the tags, junk between
  frames skipped, and seeks through a frame index built in one pass. Writing adds a header without a CRC to each packet, so AAC
  from MP4, Matroska, CAF or AVI can be extracted to .aac without decoding (HE-AAC as its AAC LC core, as ADTS has no field
  for SBR). Channel configuration 0 (a program config element) is not read yet.
- MP4 audio tracks without an edit list take their priming and length from iTunes's `iTunSMPB` tag, so AAC from Apple's
  encoders and tools starts and ends at the source samples; `Mp4Format.IgnoreEditLists` skips the tag too. Writing an AAC track
  that starts with priming adds the tag beside the edit list, for players that read only one of them.
- `AacCodec` decodes AAC LC (ISO/IEC 14496-3) at 8 to 96 kHz, mono to 7.1, with block switching, TNS, mid/side and
  intensity stereo and noise substitution, into planar float in Egami.Video's channel order; translated from oxideav-aac
  (MIT). HE-AAC decodes its AAC LC core at twice the core rate, without SBR or parametric stereo, with an `aac-sbr-ignored`
  warning. AAC Main, LTP, SSR, the low-delay and error-resilient types, coupling channel elements and program config element
  channel maps are not decoded.
- `AacCodec` encodes AAC LC at 8 to 96 kHz, mono to 5.1 and 7.1, with its own psychoacoustic model, block switching, TNS,
  mid/side and intensity stereo and noise substitution; parts of the bitstream side are translated from oxideav-aac (MIT).
  `AacEncoderOptions` (`AudioEncoderOptions.Aac`, `AudioWriterOptions.Aac`): `Bitrate` (average, 64 kbit/s per channel by
  default, with a bit reservoir), `Quality` 1 to 5 (variable bit rate) and `Bandwidth` (about 20 kHz from 32 kbit/s per
  channel). MP4 records the 1024 samples of priming in its edit list and iTunSMPB tag, and Matroska as CodecDelay with
  DiscardPadding at the end, so both decode to the input's exact length. In ViSQOL on the EBU SQAM recordings it scores above
  FFmpeg's encoder and Fraunhofer FDK AAC at 64 to 192 kbit/s, mostly from its wider band.
- `AudioCodecs.Aac`, beside the other codec shortcuts.
- Matroska writes and reads DiscardPadding for AAC, and the AAC decoder puts a track's first packet on its CodecDelay frame
  grid. `AacConfig` reads the 960-sample frame length flag.
- Internal: a shared MDCT with sine and Kaiser-Bessel-derived windows for the AAC codec; the AC-3 decoder now uses its
  complex FFT and window, at the same speed.
- Behaviour change: AAC is now the default codec in .aac, .m4a and .mp4 files. `AudioWriter` without a `Codec` writes AAC LC
  to ADTS and MP4 (it wrote PCM to MP4), and `egami-video audio` writes AAC to .aac, .m4a, .mp4 and .mov, where .m4a got ALAC
  and .mp4 and .mov got FLAC. ALAC stays available with `--codec alac` (`AudioWriterOptions.Codec = AlacCodec.Instance`).
- The encoder core plans B-frames and runs the macroblock tree for the H.264 encoder; Egami's VP8, VP9 and AV1 streams are
  unchanged byte for byte.

Fixes:

- Edits rendered with FFV1 or uncompressed video no longer fail on a fade (`egami-video fade --codec ffv1`): the renderer sends
  source planes for plain frames and composed RGBA frames for fades, and those encoders refused a frame whose layout differed
  from the first. FFV1 and uncompressed video now convert such a frame to the stream's layout.
- Encoding interlaced frames keeps their field order. The FFV1 encoder codes each frame's order in its slice headers
  (picture_structure) and states the first frame's on its track; the FFV1 decoder reports picture_structure as the frame's
  `FieldOrder`; `VideoWriter` gives the track the first frame's field order when the encoder states none, so Matroska (and
  every other codec) keeps it; `egami-video encode` carries a source's field order, the frame's or else the container's, unless
  it deinterlaces or scales.
- Matroska `FieldOrder` 9 now reads as top field first and 14 as bottom field first, as RFC 9559 defines them (they read
  swapped). FFmpeg writes 9 for top-field-first FFV1, uncompressed and most other video, so those files read with the wrong
  order before.

## Egami.Video.H264 1.3.0 (2026-11-17)

An H.264 encoder. Additive to 1.2: `H264Codec.CanEncode` is now true and `CreateEncoder` returns an encoder. The package now
depends on exactly the Egami.Video version it ships with, as its encoder runs on Egami.Video's encoder core.

- Encodes 8-bit 4:2:0 progressive frames in the Constrained Baseline, Main and High profiles, with CABAC or CAVLC. Keyframes
  are IDR pictures and the frames between them P and B pictures. Every stream decodes in FFmpeg and in the JM reference decoder
  to the encoder's own reconstruction, sample for sample, and is the same at one thread and at all cores.
- Intra: 4x4, 8x8 and 16x16 prediction. P pictures: quarter-sample motion search over up to three references, P_Skip, 16x16,
  16x8, 8x16 and 8x8 partitions (8x4, 4x8 and 4x4 from effort 6 at levels up to 3), the 8x8 transform for inter blocks, and
  explicit weighted prediction for fades (Main and High). B pictures: up to `H264EncoderOptions.BFrames` between references
  (3 by default, none at effort 0 or in Constrained Baseline), L0, L1 and bi-predicted partitions, B_Skip and B_Direct (spatial;
  temporal too from effort 8 where it codes smaller), and from effort 3 B-pyramids whose middle picture is a reference.
  Macroblocks are chosen by squared error plus λ times their bits, with RDOQ from effort 3, and deblocked.
- `H264EncoderOptions` (`VideoEncoderOptions.H264`, `VideoWriterOptions.H264`): `Profile`, `Level` (picked from the frame
  size and rate when unset, and for the bitrate modes the peak bitrate and buffer too, and checked), `Entropy`, `BFrames`,
  `Slices`, `MinQuantizer`, `MaxQuantizer`, `AdaptiveQuantization` (on by default: busy macroblocks get coarser steps, flat
  ones finer; letterbox bars and blank areas are left out of the mean) and `AnnexB`.
- `Quality` 50 is about x264's CRF 23. Effort 0 to 10 (default 4) trades speed for size, each effort from 1 up costing more and
  needing fewer bits than the one below it. A lookahead runs a frame-level macroblock tree, and from effort 5 a block-level one.
- Rate control: one- and two-pass average bitrate and constant bitrate land within 5 % of the target, and constant bitrate
  never runs the decoder buffer dry, also at starved rates (720p at 2.5 Mbit/s).
- Slices: each picture is cut into bands of macroblock rows (by default one per 1800 macroblocks: one below 1280×720, four at
  1920×1080, up to eight), coded on `EgamiContext.MaxParallelism` threads; the stream depends only on the slice count. Tracks
  carry an avcC record, or Annex B packets with the parameter sets in band; HDR metadata goes into mastering display and content
  light level SEI. A macroblock too large for the level is written as I_PCM.
- Against x264 0.164's medium preset on eight 720p test clips at effort 4: about 4.5 % fewer bits for the same SSIM-Y with
  adaptive quantization on (both encoders' default), and a few percent more for the same PSNR-Y with it off; effort 5 needs
  about 11 % fewer for the same SSIM-Y. On one thread effort 4 takes 1.83 times x264 medium's CPU cycles a frame at quality 50
  and 1.66 times at quality 34. The [H.264 guide](docs/articles/guides/h264.md) has the figures for every effort.
- Tools: `tools/video/check-h264-encoder.py`, `time-h264-encoder.py` and `profile-h264-encoder.py` check the streams against
  FFmpeg and JM, measure BD-rate and speed against x264 (black boxes, in Docker) and profile the encoder by stage.

## Egami.Video.Hevc 1.3.0 (2026-11-17)

No changes; it moves to 1.3.0 with Egami.Video.

## Egami.Video.Cli 1.3.0 (2026-11-17)

The `egami-video` command, with Egami.Video 1.3.0's AAC and fixes. It still copies H.264 tracks without decoding or encoding
them.

- ffmpeg mode encodes audio in the codec FFmpeg picks for the output, as FFmpeg does, where it remuxed: `ffmpeg -i in.wav
  out.m4a` writes AAC (it copied the PCM), `.aac` outputs AAC, and `.mp4`, `.mov` and `.webm` outputs with no codec options
  encode the input's audio in AAC or Opus and copy the video, with a warning that ffmpeg would encode the video too. `-vn -c:a
  copy` now copies the audio packets (`remux --track a`, or `trim` with a range) instead of encoding them again. Matroska and
  AVI still copy, as egami-video has no Vorbis or MP3 encoder.
- `audio --codec aac` with `--bitrate` (8k to 1536k for all channels) or `--quality` 1 to 5 (variable bit rate); `run`
  re-encodes filtered audio in MP4 as AAC. ffmpeg mode maps `-c:a aac` and `-c:a libfdk_aac` with `-b:a`, `-q:a` (FFmpeg's
  0.1 to 2 spread over 1 to 5) and `-vbr`; `info --format ffprobe` reports an AAC stream's `profile` (LC, Main, HE-AAC, ...).

## Egami.Video 1.2.0 (2026-11-02)

With Egami.Video.H264, Egami.Video.Hevc (new) and Egami.Video.Cli 1.2.0, all at Egami.Video's version. All additive to 1.1.
Video 1.2.0 extras (#238): all 10 design questions decided as recommended on 2026-11-01.

- Deinterlacing: `Deinterlacer`, the first `IVideoFilter` (a new interface in `Egami.Video.Filters`, shaped like
  `IAudioFilter`: `Send`, `TryReceive`, `Flush`, `Reset`, `Latency`), turns interlaced `YuvVideoFrame`s progressive.
  `DeinterlaceMode.Adaptive` (the default) keeps still parts woven and guesses moving ones along edges, held within what the
  fields before and after allow; `Bob` uses the kept field alone. `DeinterlaceRate.Field` gives one frame per field;
  `DeinterlaceFrames.All` deinterlaces frames that are not flagged; `DeinterlacerOptions.FieldOrder` overrides the order. Every
  planar format from 8 to 16 bits with alpha, chroma per field. On a synthetic woven set its PSNR is within 0.1 dB of
  FFmpeg's yadif, and a 1080i frame takes about 3.3 ms on one thread (yadif -threads 1: 6.1 ms on the same machine).
- `Clip.Deinterlace` and `Clip.Deinterlacing`: an edit deinterlaces a clip as it decodes it; off by default, kept in the
  edit's JSON (`"deinterlace"`).
- `AudioPictures.Waveform(Stream, ...)`, `AudioPictures.Spectrogram(Stream, ...)` and `MediaAnalysis.Run(Stream, ...)`, with the
  path versions' parameters. Unseekable streams are read once; the caller owns the stream.
- `--time-deinterlace` in the video benchmarks, and `tools/video/check-deinterlace.py`, the quality and speed gates against
  yadif.

## Egami.Video.H264 1.2.0 (2026-11-02)

No API changes; the output is bit for bit as before.

- V7.1 task 29 (#184): MBAFF frames decode about 3.3 times faster. A frame macroblock whose neighbours are all frame
  macroblocks decodes straight in the frame, as in a progressive frame; a field macroblock decodes in a window per field
  parity, so only neighbours in frame pairs are copied in and converted; MBAFF deblocking uses vector strengths and the
  progressive filter wherever an edge is not mixed. At 1080i, instructions a frame fell from 7.1x FFmpeg's to 2.0x on a
  progressive source coded MBAFF, and from 6.6x to 2.4x on a woven 50p source.
- Video Build Plan task 30 (#195): H.264 decoding takes about 2% fewer instructions a frame at 1080p, progressive and MBAFF:
  small hot helpers of the deblocking strengths, motion and CABAC syntax inline, the CABAC engine's saved state stays in
  registers, and short row fills are single stores.

## Egami.Video.Hevc 1.2.0 (2026-11-02)

V8: HEVC decode (H.264 and HEVC Build Plan tasks 26 to 28, #189). A new opt-in package at Egami.Video's version; it depends
on Egami.Heic 1.4.0 or later.

- `HevcCodec`, `HevcFormat` and `WithHevc()`: HEVC video in MP4, MOV, Matroska and raw Annex B `.h265` files decodes through
  Egami.Heic's `HevcStreamDecoder`, Main, Main 10, Main 12 and the format range extensions to 12 bits. Frames equal FFmpeg's on
  the 23 clips of the new HEVC test corpus (`tools/video/make-hevc-corpus.py`), and HM's on the one whose chroma FFmpeg 5.1
  and 8.1 decode against its own picture hashes; every corpus picture also matches its MD5 picture hash.
- HDR10 mastering display and content light level SEI fill the frame's `Hdr`, HDR10+ SEI its `Hdr10Plus`; Dolby Vision dvh1
  and dvhe tracks decode as their HEVC base layer.
- Decoding starts at an IRAP picture, after a seek too, and drops the RASL pictures a CRA picture skips there; broken data
  reports `Hevc.CorruptFrame` and follows the error mode.
- Speed (Video task 31, #193, in Egami.Heic 1.4.0): 1.99x FFmpeg's instructions a frame at 1080p and 1.73x at 4K 10-bit,
  from 13.9x and 19.3x.
- An `hevc` fuzz target, and `--time-hevc` in the video benchmarks.

## Egami.Video.Cli 1.2.0 (2026-11-02)

- Deinterlacing (#238): `--deinterlace [adaptive|bob]`, `--deinterlace-rate frame|field`, `--deinterlace-frames
  flagged|all` and `--field-order tff|bff` on `encode`, `run`, `frames` and the editing commands. ffmpeg mode takes `-vf
  yadif` and `-vf bwdif` with their `mode`, `parity` and `deint` options (bwdif runs as the adaptive deinterlacer, with a
  warning).
- `egami-video overlay --key auto` (#187) reads the screen colour from the overlay's first frame: the median of its green or
  blue pixels, whichever covers more of the frame (refused when neither covers 5 %). Without `--blend`, auto also picks a
  softer edge for a pale screen, so grays and whites in front of it stay solid.

## Egami.Video.Cli 1.1.0 (2026-10-29)

- `egami-video remux --fragment` and `encode --fragment` write fragmented MP4 (`--fragment=4s`, `--fragment=keyframe`), and
  `segment --hls --dash` writes CMAF segments with HLS and DASH playlists into a folder. ffmpeg mode takes `-movflags
  faststart`, `frag_keyframe`, `empty_moov` and `default_base_moof`, and `-frag_duration` with frag_keyframe.
- V9.1 stage D (Build Plan tasks 16 to 19): `egami-video audio` and `encode` (for its `--audio`) take `--gain`, `--fade-in`,
  `--fade-out`, `--tempo`, `--normalize` (ebu, atsc, streaming, podcast or LUFS, two passes), `--trim-silence` (refused with
  video) and `--af`, which parses ffmpeg's `-af` syntax for volume, afade, atempo, adelay, apad, atrim, asetpts, highpass,
  lowpass, bandpass, bandreject, allpass, equalizer, bass, treble, acompressor, agate, alimiter, loudnorm and silenceremove;
  `run` takes them all but the silence cut for the audio it copies, and ffmpeg mode turns an `-af` chain of them into
  `audio --af`. A new `afilters` fuzz target runs random chains.
- FFV1 in egami-video: `encode` and `run` take `--codec ffv1` with `--slices`, `--no-slice-crc`, `--coder` and `--context`, and
  `--keyframe-interval` for every codec; `egami-video verify` (also an MCP tool) checks FFV1 files' slice and configuration CRCs
  without decoding; `info` names FFV1 tracks; ffmpeg mode takes `-c:v ffv1` with `-level 3`, `-coder`, `-context`, `-slices`,
  `-slicecrc` and `-g`.
- `egami-video run` reads and writes Egami.Formats.Extended's formats, with `--set sgi.rle=` and `--set sunraster.rle=` for
  their writer options.
- `egami-video subs convert`, `shift`, `sync`, `extract` and `embed` (also MCP tools): SRT, WebVTT and ASS files converted,
  cut to a range, sorted and with overlaps fixed; shifted, scaled (`--fps 23.976:25`) and synced by one or two points; a media
  file's text subtitle tracks written as files; subtitle files added to MKV, WebM or MP4 as tracks with languages, names and a
  default. `info` and `embed --add` take subtitle files as inputs.

## Egami.Video 1.1.0 (2026-10-29)

With Egami.Video.H264 1.1.0. All additive to 1.0. The V9.1 stages B to D API review was accepted on 2026-10-29 (all as
recommended), with no API changes.

MP3 decode speed (the V5.8 speed gate, left for 1.0.x). No API changes.

- `Mp3Codec` decodes 2.3 to 3 times faster and now meets its gate of 1.5 times minimp3's time on one thread: 0.93x on CBR
  128 kbit/s joint stereo, 0.92x on VBR V2, 1.01x on MPEG-2 64 kbit/s mono and 0.86x on Layer II 192 kbit/s (minimp3's SIMD
  build; egami-compare `video/native/mp3-gate.py`, whose timing now warms up for a second so tiered compilation settles).
  The output is bit for bit what 1.0.0 decodes (81 clips and compliance streams compared). The synthesis filterbank, its
  DCT-II, the IMDCT windows, the antialias butterflies and the sign changes run four lanes at a time in the layout of
  minimp3's SIMD build (CC0), with the same products and sums in the same order; Huffman decoding sets signs without
  branches and reads its code tables unchecked; Layers I and II read whole words and divide grouped codes by a reciprocal.

V7.1: interlaced H.264 (Build Plan tasks 16 to 18). All additive.

- Egami.Video.H264 decodes interlaced streams: field pictures (PAFF) with field reference lists, marking and order counts,
  and MBAFF frames, whose macroblock pairs are frame or field macroblocks, with MBAFF neighbours, co-located motion, context
  selection and deblocking. A frame's fields come out woven. All 15 new MBAFF clips of the corpus (x264 interlaced, CAVLC and
  CABAC, P and B slices, spatial and temporal direct, weighted prediction, the 8x8 transform, several slices, High 10 and
  4:2:2) equal FFmpeg's decode frame for frame, and so do all 84 interlaced and FRExt conformance bitstreams of H.264.1
  (`tools/video/make-h264-conformance.py` fetches them into `.cache`; `ConformanceTests` runs them when they are there).
  Progressive decoding is as fast as before (1080p: 60.9 M instructions a frame before and after).
- `VideoFrame.FieldOrder` and `VideoFrame.RepeatFields`: whether a frame is interlaced and which field comes first, and the
  fields it is repeated for, from the picture timing SEI's pic_struct or from how the frame was coded, matching ffprobe's
  interlaced_frame, top_field_first and repeat_pict. `VideoReader.ReadFrames` keeps them.
- A field picture without its second field reports `H264.UnpairedField` and fills the frame from its own rows.

V6 FFV1 API review (Build Plan task 17), accepted 2026-10-28 with every question as recommended: `Ffv1EncoderOptions.BitsPerSample`
is now `BitDepth`, matching `Vp9EncoderOptions` and `Av1EncoderOptions`; everything else stays as built.

V6 FFV1 stage C: the FFV1 encoder (Build Plan tasks 11 to 14). All additive.

- `Ffv1Codec` now encodes (`CanEncode`): version 3 in Matroska and AVI, through `VideoWriter` (`VideoWriterOptions.Ffv1`) or
  `CreateEncoder` (`VideoEncoderOptions.Ffv1`). Planes keep their layout (4:2:0, 4:2:2, 4:4:4, 4:1:1, 4:1:0, gray, with or
  without alpha, 8 to 16 bits); RGB rasters and Identity-tagged 4:4:4 planes are coded as RGB through the reversible color
  transform. Defaults: every frame a keyframe, slice CRCs, the range coder with a custom state table, slices picked from the
  frame size. Slices are coded in parallel with the same file at any thread count.
- `Ffv1EncoderOptions` (`Slices`, `SliceCrc`, `Coder`, `ContextModel`, `BitDepth`) with `Ffv1Coder` and
  `Ffv1ContextModel`. `KeyframeInterval` spaces keyframes; `Effort` 7 and up picks the large context model; `Quality` is
  ignored and reported as `Ffv1.QualityIgnored`.
- Gates: all 51 corpus clips round trip in every coder; FFmpeg decodes 294 re-encoded files (every clip in five or six settings,
  Matroska and AVI) to the same samples (`tools/video/check-ffv1-encoder.py`). At matched settings files are -0.17 % to +0.59 %
  of FFmpeg's size at 1080p and 2160p, 8 and 10 bits; encoding takes 0.94 to 1.26 times FFmpeg's time on one thread and 0.79 to
  1.05 times on all cores (`tools/video/time-ffv1.py`, benchmarks `--encode-ffv1`). Steady-state encoding allocates 168 bytes a
  frame beyond the packet on one thread.
- The decoder's Golomb-Rice parameter is now worked out with a logarithm instead of a loop.

V6 FFV1 stage B: decode speed and fixity checks (Build Plan tasks 9 and 10). All additive.

- FFV1 slices decode in parallel up to `EgamiContext.MaxParallelism`, the same frame at any thread count, and the line decoders
  were reworked (branch-free median and sign, neighbours kept in registers, no bounds checks). On 1080p camera-like clips one
  thread now takes 0.80 to 0.86 times FFmpeg's time with the range coder and 1.18 times with Golomb-Rice (gate: 1.5); on all
  cores 0.62 to 0.83 times. Steady-state decoding allocates 168 bytes a frame beyond the frame itself on one thread.
- `Ffv1Codec.Verify` (a path or a stream) checks the configuration record's CRC and every slice's without decoding pictures, about
  50 times faster than a decode, giving an `Ffv1VerifyResult` with each `Ffv1VerifyError`.
- `tools/video/time-ffv1.py` makes the speed gate's clips and times FFmpeg; the benchmarks' `--time-ffv1` times Egami.Video.

V6 FFV1 stage A: the FFV1 decoder (Build Plan tasks 1 and 3 to 8). All additive; speed, the fixity check, the encoder and the
API review come in later stages.

- `Ffv1Codec` (`VideoCodecs.Ffv1`, `CodecIds.Ffv1`, registered by default) decodes FFV1 (RFC 9043) versions 0, 1 and 3:
  Golomb-Rice and the range coder with the default or a custom state table, both context models, coded initial states and
  quantization tables, non-keyframes, YCbCr 4:2:0, 4:2:2, 4:4:4, 4:1:1, 4:1:0 and gray with or without alpha, and RGB with or
  without alpha through the reversible color transform, at 8 to 16 bits. All 51 clips of the new corpus
  (`tools/video/make-ffv1-references.py`) equal FFmpeg's decode frame for frame. Depths 9, 11, 13, 14 and 15 sit in the next
  supported depth with the samples shifted up; RGB comes out as G, B and R planes with `YuvMatrix.Identity`.
- Slice CRCs are checked: `Ffv1.SliceCrc`, `Ffv1.ConfigCrc`, `Ffv1.CorruptFrame` and `Ffv1.MissingReference` follow
  `DecodeErrorMode`, and `Conceal` fills a damaged slice from the last good frame.
- AVI tracks with FourCC `FFV1` are now `V_FFV1` with the configuration record as `CodecPrivate` (they were
  `V_MS/VFW/FOURCC`), and the AVI writer stores `V_FFV1` tracks, so FFV1 remuxes between Matroska and AVI. Version 3 tracks
  give `BitDepth` and `ChromaFormat` from the record. `CodecHeaders.Describe` lists FFV1 parameters and slice headers.

V9.1 stage C: loudness normalization and silence removal in `Egami.Video.Audio.Filters` (Build Plan tasks 12 to 15). All
additive.

- `LoudnessTarget` (integrated, true peak, range) with the `EbuR128`, `AtscA85`, `Streaming` and `Podcast` presets, and
  `LoudnessNormalizer`: linear from a first pass's `LoudnessReport` (one gain, a true-peak `Limiter` only when the gain would
  take the peaks over the ceiling), or one pass with `LoudnessNormalizer.Dynamic` (1.5 s lookahead, kept within the range).
- `AudioFilters.NormalizeLoudnessAsync` measures and normalizes every audio track of a file, copying the other tracks, and
  returns a `LoudnessNormalization` per track; `AudioFilters.ApplyAsync` runs filters of your own over a file's audio tracks.
- `SilenceRemover` with `SilenceRemoval.Trim` (start and end) and `Shorten` (pauses over 1 s cut to 0.3 s), -50 dBFS RMS over
  20 ms, 10 ms fades and crossfades at the cuts.
- Gates: on the EBU Tech 3341 cases 1 to 5 and Tech 3342 cases 1, 3 and 4 (generated from the specs' descriptions) the linear
  normalizer lands within 0.5 LU of the EBU R 128, streaming and ATSC targets, under their true-peak ceilings, with the range
  kept within 0.2 LU; a tone with clicks lifted 16 dB stays within 0.5 LU and under -0.9 dBTP. The dynamic mode lands within
  0.5 LU on the 3341 cases and 1.5 LU on the 3342 steps, with the range within 1.5 LU of the target's.

V9.1 stage B: EQ and dynamics in `Egami.Video.Audio.Filters` (Build Plan tasks 8 to 11). All additive.

- `Biquad` with the eight Audio EQ Cookbook `BiquadKind`s (low and high pass, band pass, notch, all pass, peaking, low and high
  shelf), its width a Q or, with `Biquad.FromBandwidth`, octaves; `Butterworth` low and high pass of order 2 to 8; and
  `ParametricEqualizer` of `EqualizerBand`s. Transposed direct form II with double state, in place.
- `Compressor` (threshold, ratio, soft knee, attack, release, makeup, `LevelDetection.Rms` or `Peak`) with an optional
  sidechain (`Sidechain`, `SendSidechain`, `CompleteSidechain`) for ducking, and `Gate` (threshold, ratio, range).
- `Limiter` with a 5 ms lookahead that keeps every sample under its ceiling, and optional `TruePeak` detection by 4x
  oversampling (BS.1770).
- Gates: every biquad kind, Butterworth order and the parametric EQ within 0.1 dB of the analytic curve; low and high pass, band
  pass, band reject, all pass, equalizer (Q and octave widths), bass and treble within -90 dBFS RMS of FFmpeg's output (new
  references from `tools/video/make-audio-filter-references.py`; FFmpeg's shelf `w=0.5` is the cookbook's Q of 0.7071). On
  48 kHz stereo a gain, high pass and 3-band EQ chain runs 790 times real time (gate 200), an order 8 Butterworth 800 times, and
  compressor, gate and true-peak limiter 134 times (`AudioFilterBenchmarks`). A steady EQ and dynamics chain allocates only
  the chain's frame object (128 bytes per frame).

V9.1 stage A: streaming audio filters in `Egami.Video.Audio.Filters` (Build Plan tasks 1 to 7). All additive; the stage A
API review was accepted on 2026-10-28 with no API changes, and the docs now say that filter times are the frames' own
timestamps.

- `IAudioFilter` (`Send`, `TryReceive`, `Flush`, `Reset`, `Latency`), the `Resampler` shape, and `AudioFilterChain`, which runs
  filters on one input in one pass. Frames of any format go in, F32 planar frames with exact timestamps come out; filters that
  keep the length work in place, so a steady chain allocates no sample memory (130 bytes of frame object per frame).
- `Gain` (decibels or a factor, 5 ms ramp on changes) with `GainEnvelope`, built of `Keyframe`s with an `Easing`.
- `AudioFade` (named `Fade` before the V9 review) with `FadeDirection` and five `FadeCurve`s, and the two-input `Crossfade`, matching FFmpeg's `afade` and
  `acrossfade` curves.
- `AudioMixer` (per-input weights, `Normalize` off by default, `MixDuration`, inputs placed by timestamp and resampled and
  remixed on entry) and `Pan` (constant-power position, balance, swap, invert).
- `Delay` (per channel), `Pad`, `Trim` and `Retime`.
- `Tempo` (WSOLA, 0.25 to 4, `TempoPreset.Music` and `Speech`, pitch and exact length kept) and `Speed` (resampled, pitch
  follows).
- Gates: gain, fades, crossfades, pan, mix and delay within -144 to -152 dBFS RMS of FFmpeg's output (gate -90 dBFS, references
  from `tools/video/make-audio-filter-references.py`); tempo length exact and pitch within 1 % from 0.25 to 4. On 48 kHz stereo
  a gain, fade, pan and envelope chain runs 520 times real time, `Tempo` 610 times and `Speed` 500 times
  (`AudioFilterBenchmarks`).

V9 Editing API review for stages C and D (task 25), accepted 2026-10-25 (all as recommended), with tasks 21 to 23's gates.

- `StabilizerOptions` is now `MotionAnalysisOptions`, so it no longer reads like `StabilizeOptions`.
- `StabilizeOptions.MaxZoom` (default 1.5, like vidstab's `maxzoom`) caps the zoom that hides the edges; the edit file stores
  it as `maxZoom`.
- Kept as built: `Smoothing` in frames, `FrameMotion` in pixels and radians, `Stabilizer.Analyze` of a whole file,
  `ClipStabilization`'s constructor, smart render off by default with warnings only, and ffmpeg mode's refusals
  (freezeframes, loudnorm, and picture and sound changed apart).

V9 Editing stage D: ffmpeg mode's editing filters, smart render and the editing guide (Build Plan tasks 22 to 24). All
additive; the API review for stages C and D comes next (task 25).

- `egami-video ffmpeg` renders `-vf`, `-af` and `-filter_complex` graphs of fade, setpts, reverse, loop, tpad, fps, scale, xfade,
  concat, overlay, hstack, vstack, xstack, zoompan, chromakey, colorkey, despill, hflip and vflip, with afade, acrossfade,
  amix, atempo, volume, areverse and aloop, as one edit (`--explain` prints the edit file); `enable='between(t,a,b)'` sets a
  layer's or an effect's time window, `-loop 1` takes an image, and deshake and the vidstab pair run `stabilize`. Lines the
  edit cannot match stop with exit code 2 and the reason: freezeframes (it adds no time), loudnorm, setpts without the same
  atempo, and expressions beyond the documented forms.
- Gate: 78 copied ffmpeg lines run on real clips with the right length and, where ffmpeg would write one, a sound track as
  long as the picture, or stop with the right message (`ffmpeg-edit-lines.txt`).
- Smart render (task 23): `EditRenderOptions.SmartRender` and `--smart` on the editing commands copy the untouched parts of
  clips (no transition, fade, layer, effect or change of time, the canvas's size and rate, and a stream that matches the
  encoder's) packet for packet from the first keyframe on, with V5.6's stream checks; the encoder starts again with a keyframe
  after each copied part. Gate: VP8, VP9 and AV1 edits with a fade, a dissolve and a layer decode cleanly to the full render's
  frame count, within 28 dB of it, with 60 to 72 of 90 packets copied byte for byte.
- The editing guide gains plug-in points and a model on every frame: a tested `IRasterOperation` adapter that runs a model
  on a planar float tensor, with a stand-in model, and the ONNX Runtime lines an app would use, marked as untested app code.

V9 Editing stage C: stabilization (Build Plan tasks 20 and 21). All additive; the API review for stages C and D comes after
stage D (task 25).

- `Stabilizer.Analyze` measures a clip's `CameraMotion` (a `FrameMotion` per frame: move, turn and zoom from the frame before)
  with Shi-Tomasi corners, pyramidal Lucas-Kanade tracking and a RANSAC similarity fit on a downscaled luma copy
  (`MotionAnalysisOptions.AnalysisWidth`, 480 by default); it saves as JSON. Known synthetic shakes up to 6 px and 1 degree are
  recovered within 0.18 px at the frame's corners (gate 0.25 px).
- `Clip.Stabilize` with `StabilizeOptions` (`Smoothing`, `Edges`: `StabilizeEdges.Zoom`, `Black` or `Blur`) smooths the camera
  path with a Gaussian and warps each frame onto it; the edit file stores it with the motion.
- egami-video `stabilize` (also an MCP tool), with `--smoothing`, `--edges`, `--zoom auto|none`, `--save-motion` and `--motion`.
- Gate in egami-compare: on 10 shaky clips the shake left is within 1.2 times what FFmpeg's vidstab two passes leave at the
  same smoothing (10 of 10; 0.10 to 1.16 times).

V9 Editing API review for stages A and B (task 19), accepted 2026-10-25 (all as recommended), with task 18's gates.

- The V9.1 audio filter `Fade` is now `AudioFade`, so it no longer clashes with `Egami.Video.Analysis.Fade`.
- `VideoEdit.ReadFrames` renders an edit's pictures as `VideoFrame<Rgba8>`s without encoding, for a preview or an app's own encoder.
- `ChromaKey` defaults to `Similarity` 0.05 and `Blend` 0.35 (they were 0.1 and 0.05), which recovers a synthetic soft-edged
  alpha within 0.75 % instead of 3.9 %; `egami-video overlay --key` and edit files take the same defaults.
- The overlay's speed (2.2 times FFmpeg's at one thread, its plane resize) is accepted below the 1.5x gate for now.

V9 Editing task 18: the gates in egami-compare, and what they needed.

- Edits render cuts, fades, hard wipes and opaque, unkeyed layers straight from the decoded planes when they match the canvas,
  without going through RGBA, as FFmpeg's filters do; a 1080p dissolve renders in 0.31 times FFmpeg's time at one thread.
- `EditRenderOptions.Context` sets the context an edit renders with, such as one with fewer threads.
- A seekable YUV4MPEG2 file of plain FRAME lines now reports its duration (`MediaInfo.Duration` and the track's), and the
  editor counts packets for a source that reports none. `egami-video sheet` of such a file now spaces its frames over that
  duration (its reference picture was made again).

V9 Editing stage B: speed, reverse, loops, freezes, stills and Ken Burns, and time windows on run steps (Build Plan tasks 12
to 17). All additive; the API review for stages A and B comes next (task 19).

- `Clip.Speed` (0.1 to 10, the sound's pitch kept with V9.1's `Tempo` or following it with `Speed`), `Reverse` (one keyframe
  interval decoded at a time, sound reversed in 1 s windows), `Loop`, `Hold` and `Freeze` with `ClipFreeze`.
- `Clip.Still` (a file or a raster), `Clip.Animation` (GIF, WebP, APNG at their delays), `Clip.Color`, `Clip.FromSource` with an
  app's own `IFrameSource`, `Clip.PanZoom` with a `PanZoomPath` drawn by a sub-pixel transform, and `Slideshow.Create` with
  `SlideshowOptions` (seeded pan and zoom).
- egami-video `speed`, `reverse`, `loop`, `freeze` and `slideshow` (also MCP tools), and `@start-end` time windows on `run`
  steps, such as `blur 8 @0:05-0:12`. The edit file stores the new clip settings.
- Gates against FFmpeg on raw clips: `reverse`, `loop`, `tpad`, a freeze (trim, tpad and concat) and `setpts` with `fps` at 2x
  and 0.5x give the same frames; durations are exact from 0.1x to 10x. Frames exactly at an output slot's middle now count as
  before it, as FFmpeg's `fps` filter does.

V9 Editing stage A: joins, fades, transitions, layers, chroma key, stacks and effects in `Egami.Video.Editing` (Build Plan
tasks 3 to 11). All additive; the API review comes after stage B (task 19).

- `VideoEdit` (an `EditCanvas`, an `EditTrack` of `TrackItem`s, `Layers` and `Effects`), `Plan` to an `EditPlan` of
  `PlannedClip`s and `PlannedLayer`s in whole frames with warnings, `Render` to a file or stream, and `ToJson` and `FromJson`
  (the CLI's edit file; effects are stored by `EditEffect.Name`).
- `Clip.Open` (file or seekable stream), `Trim`, `FadeIn`, `FadeOut`, `Volume`, `Muted`, `WithEffect`; clips of any size, rate
  and audio are fitted with `ClipFit`, take the nearest source frame, and have their sound resampled and remixed.
- `Transition` with ten kinds (`TransitionKind`), `TransitionDirection`, soft wipes, easing, `ITransition` for an app's own,
  and an equal-power audio crossfade through V9.1.
- `Layer` with `Place` (a rectangle or an anchor), `Opacity`, `Blend`, `Between`, fades, `HoldLastFrame`, `Animate` over
  `LayerProperty` keyframes, and `Key` with a `ChromaKey` (Egami 2.5.8's chroma key and despill).
- `Stack.Horizontal`, `Vertical` and `Grid` with `StackOptions`; `EditEffect.Apply`, `Of` and `Between`, `IFrameEffect` and
  `FrameEffectContext`.
- egami-video `join`, `fade`, `overlay` (with `--key`), `pip`, `stack` and `edit`, with `--save-edit`, and the same as MCP tools.
- Gates against FFmpeg on raw clips (`tools/video/make-edit-references.py`): join frame counts equal on 10 joins; `fade`,
  `overlay`, `hstack`, `vstack` and `xstack` matched exactly and `xfade=fade` at 51.6 dB (gate 40 dB); wipes within 1 px of
  `xfade`'s edge. The chroma key recovers a synthetic known alpha within 0.75 % (gate 3 %).
- V9.1: an `AudioFade` that starts at `MediaTime.Zero` now lasts its duration (it used to round to a cut, since `MediaTime`'s `+`
  keeps the left side's whole-second time base).

## Egami 1.3.0 (2026-10-29)

The release train: Egami, Egami.Drawing, Egami.Fonts, Egami.Svg, Egami.Css, Egami.Heic, Egami.Formats.Extended and Egami.Cli
move to 1.3.0 together; Egami.Formats.Extended is new. It adds API and removes none.

### Packed 5-5-5 pixel types

Packed 5-5-5 pixel types (step 2.13 task 2), for 16-bit BMP and TGA and the GDI+ 16-bit bitmaps of Egami.SystemDrawing. All
additive.

- `Bgr555` and `Bgra5551`: blue in bits 0 to 4, green in 5 to 9, red in 10 to 14, and in `Bgra5551` a 1-bit alpha in bit 15.
  Every value survives a round trip through `Rgba8` (with the unused top bit clear for `Bgr555`), and converting to and from
  `Rgba8` and `Bgra8` runs eight or sixteen pixels at a time.
- `BmpPixelFormat.Bgr555`, `Bgr565` and `Bgra5551` write 16-bit BMP, and 16-bit files with matching bit fields load straight
  into `Bgr555`, `Bgr565` and `Bgra5551`.
- `TgaPixelFormat.Bgr555` and `Bgra5551` write 16-bit TGA, raw or RLE, and 15 and 16-bit files load straight into the two
  types.

### Plugin helpers

Helpers a format plugin needs, made public for Egami.Formats.Extended. All additive.

- `EgamiInput.CheckFrameSize`, for a row reader that rents its buffers before any raster exists.
- `EgamiInput.Warn(RasterMetadata, ...)`, for warnings from an open `RowReader`.
- `SaveKeeps` and `EncodeStart<TPixel>.ReportLosses`, so a plugin's writer reports what a save loses as Egami's own writers do.

### OCR

- `CommandOcrEngine` hands the program a gray PNG when the image is gray and opaque, and an RGB PNG when it is opaque, instead
  of RGBA. Tesseract reads a scanned page about a quarter faster that way: 100 scanned pages at 4 at a time took 35 s instead
  of 45 to 56 s, with the same words.

### GDI+ image scaling

GDI+'s image scaling (2.7.6 stage 4), recovered from DrawImage's impulse responses on Windows in egami-compare. All additive.

- New `ResampleFilter` members named after GDI+'s interpolation modes, for Resize, Rotate and an `ImagePaint`'s sampling:
  - `GdiPlusBilinear` (Default, Low, Bilinear) is the two-pixel tent at every scale.
  - `GdiPlusBicubic` (Bicubic) is Keys cubic with a = −0.5 at every scale. Neither averages when shrinking, as GDI+'s don't.
  - `GdiPlusHighQualityBilinear` is the tent, widened by the reduction, convolved with a one-pixel box.
  - `GdiPlusHighQualityBicubic` (High, HighQualityBicubic) is the same with Keys cubic, a = −1.
- With `CanvasOptions.PixelOffset.None`, `DrawImage` uses GDI+'s default grid, with source pixel centres on destination pixel
  centres: an image scaled by s moves (1 − s) / 2 pixels, and one drawn 1:1 does not move.
- Against DrawImage at PixelOffsetMode Default and Half, up and down, the mean difference over those modes drops from 2.53 levels
  (Egami's closest filter before) to 0.37. Bilinear and HighQualityBilinear are within 0.2 levels.

## Egami.Fonts and Egami.Drawing 1.3.0 (2026-10-29)

GDI-matching text rendering (2.7.5), measured against GDI and GDI+ on Windows in egami-compare. All additive, and every
default draws exactly what Egami 1.2.0 drew.

- `CanvasOptions.TextGamma` blends glyph coverage per channel through a power law, as GDI ClearType does, and
  `CanvasOptions.TextContrast` boosts coverage as Skia and DirectWrite do. Both apply to glyphs drawn from the glyph cache.
- `CanvasOptions.LcdFilter` (`Default`, `Balanced`, `Light`, `Gdi` or `LcdFilter.Custom`), `CanvasOptions.LcdSampling`
  (`Smooth` or `Gdi`) and `CanvasOptions.ClearTypeLevel` shape LCD text.
- `Font.Embolden` grows outlines on every side, and `Font.StemDarkening` grows thin stems by FreeType's documented default
  CFF darkening curve.
- `FontHinting.Full` runs a TrueType font's own instructions with Egami's interpreter. `Font.HintingTarget` picks
  `TrueTypeTarget.GdiPlus` (the default), `Gdi` (both with Microsoft's ClearType compatibility rules, x on a 1/16-pixel grid)
  or `FreeType`. CFF, uninstructed and variable faces fall back to `FontHinting.Light`.
- `Font.Metrics` takes advances from the design (`FontMetrics.Design`, the default), from the hinted outlines
  (`GridFitted`) or from GDI's compatible widths (`Compatible`, equal to GDI's `GetCharABCWidths` for 9,688 of 9,690 glyph
  sizes of the six Windows UI fonts from 8 to 24 pixels per em). Measured text always matches drawn text.
- `CanvasOptions.GdiPlus` and `Font.WithGdiPlusLook()` set all of it as GDI+'s `ClearTypeGridFit` draws: on Lars's
  button test the mean difference from GDI+ drops from 9.50 levels (light hinting) to 1.92 on black and from 5.36 to 1.06 on
  #0078d4, before the 2.7.6 work below.

Closer GDI+ gradients (2.7.6 stage 3), measured on Windows in egami-compare and opt-in like the rest.

- `InterpolationSpace.GdiPlusGamma` and `GradientInterpolation.GdiPlusGamma` mix as `LinearGradientBrush.GammaCorrection` does.
  Each pair of stops is cut into 16 parts, the 17 colors where they meet are mixed in gamma-2.2 light and rounded to 8 bits,
  and the gradient runs straight through them. On the stage 0 gamma probes the mean difference from GDI+ drops from 0.83 to
  1.04 levels (Egami's closest, `LinearSrgb`) to 0.08 to 0.16.

Closer GDI+ text (2.7.6 stage 1), measured against GDI+ on Windows in egami-compare. Egami's default output does not change.

- `LcdSampling.Gdi` samples as GDI+ does: six on-or-off samples per pixel across the stripes, so each channel is a whole
  number of sixths. With a `TextGamma`, that text blends through GDI+'s 8-bit gamma tables, which reproduce GDI+'s drawn value
  for every coverage on every gray background measured. `CanvasOptions.GdiPlus` gets both.
- The GDI+ hinting target rounds an advance its instructions leave alone up from about 0.458 of a pixel, as GDI+ does.
- `FontMetrics.GridFitted` keeps hinted advances for every run, as `DrawString` does with the default `StringFormat`. The new
  `FontMetrics.GridFittedToDesign` has the 2.1-pixel line rule for `GenericTypographic` lines, with design advances rounded
  up to sixteenths of a pixel.
- Lars's button test against GDI+: a mean difference of 0.67 levels on black and 0.38 on #0078d4, down from 1.92 and 1.06.
  95.8% of glyph sizes in the six-font advance test match GDI+'s drawn widths, up from 90.6%.
- `Font.EmbeddedBitmaps` (2.7.6 task 22) draws a face's EBLC and EBDT strikes as Windows does: at exactly a strike's size, the
  glyphs it holds are drawn from their black-and-white or gray bitmaps (bit depth 1, 2, 4 or 8; image formats 1, 2, 5, 6 and
  7), and grid-fitted layout takes the strike's advances. Off by default; `Font.WithGdiPlusLook()` turns it on. Calibri's
  printable ASCII glyphs at its six strike sizes (12, 13, 15, 16, 17 and 19 pixels) now equal GDI+'s pixel for pixel.

Closer GDI+ shapes (2.7.6 stage 2), measured the same way. These are opt-in too.

- `CanvasOptions.PixelOffset`: `Half` is Egami's grid. `None`, GDI+'s default, puts whole coordinates on pixel centres, so paths,
  their paints, clips and unhinted text move half a pixel, and hinted text stays put, as in GDI+. Images go onto GDI+'s grid,
  source pixel centres on destination pixel centres (2.7.6 stage 4).
- `CanvasOptions.Antialiasing`: `Exact` is Egami's coverage. `GdiPlus` samples as GDI+'s `SmoothingMode.AntiAlias` does,
  with 8 by 4 point samples a pixel and a top-left fill rule. It also draws pens of 1.5 device pixels or less as GDI+'s thin
  lines, one pixel thick with pointed ends. Each row is computed on its own, so the result is the same at any core count.
- `CanvasOptions.GdiPlus` sets `PixelOffset.None` and `Antialiasing.GdiPlus` too.
- Against GDI+ at its defaults (AntiAlias, PixelOffsetMode.None), the stage 0 shape probes' mean difference drops from 1.94
  levels (Egami's closest settings before) to 0.12: rects 1.60 to 0.00, polygons 2.17 to 0.01, ovals 0.85 to 0.32, lines 3.15
  to 0.16.

## Egami.Formats.Extended 1.3.0 (2026-10-29)

A new package of format plugins (Build Plan tasks 1 to 12). It depends on core Egami only and rides the Egami release train.

- PCX, SGI, Sun raster, XBM, XPM, WBMP and Farbfeld, each read and written, registered with `WithExtendedFormats()` or one
  `With<Format>()` each (`WithPcx`, `WithSgi`, `WithSunRaster`, `WithXbm`, `WithXpm`, `WithWbmp`, `WithFarbfeld`).
- Every format probes, streams through `RasterDecoder`, saves through `RasterEncoder` and `Transcode`, keeps the safety limits,
  and in a lenient read of a damaged file keeps what decoded with a warning such as `Pcx.RowsMissing`.
- `PcxDetails`, `SgiDetails`, `SunRasterDetails`, `XbmDetails` and `XpmDetails` keep what the headers say; `SgiWriterOptions.Rle`
  and `SunRasterWriterOptions.Rle` choose run-length coding.
- Egami reads every file ImageMagick 7.1.2 writes in these formats to ImageMagick's pixels, and ImageMagick reads every file
  Egami writes to Egami's; ImageMagick's 1-bit PCX loads inverted, since it sets the bits of black pixels against its own
  palette. Loading and saving the 12-megapixel files is faster than ImageMagick in every case, at 1 thread and on all cores.
- The format's name for Sun raster is `Sun raster` (it was `SUN`), so it matches `SunRasterWriterOptions`.
- A page per format in the docs, a Package column in the formats overview, and the `EGAMIX` diagnostic ids for formats in
  preview (none yet). The package has its own icon and lockups.

## Egami.Cli 1.3.0 (2026-10-29)

- `egami ocr`: the text of images through an OCR program you name with `--engine-command`, such as Tesseract, as plain
  text, hOCR or ALTO (`--as`, or `-o`'s extension), with `--lang`, `--dpi` (the image's own by default) and
  `--engine-timeout`. `egami mcp` does not offer it, since it runs the program a call names.
- `egami` reads and writes Egami.Formats.Extended's formats, with `--set sgi.rle=` and `--set sunraster.rle=` for their
  writer options. `--preview-formats` adds the formats in preview; there are none yet.

## Egami.Svg, Egami.Css and Egami.Heic 1.3.0 (2026-10-29)

- No changes of their own: they move to 1.3.0 with the release train. Egami.Heic depends on exactly Egami 1.3.0.

## Egami.SystemDrawing 1.0.0-preview.1 (2026-10-29)

A new package: System.Drawing.Common's API on every OS, in managed code (step 2.13, stages A, C to F). Bitmaps, pixel access,
codecs, icons, Graphics, pens, brushes, paths, fonts and text, metafiles, effects and the rest of the API.

- `Bitmap`, `Image` and `Icon` in the `Egami.SystemDrawing` namespace, and `PixelFormat`, `BitmapData`, `ColorPalette`,
  `ImageFormat`, `ImageCodecInfo`, `Encoder`, `EncoderParameters`, `FrameDimension` and `PropertyItem` in
  `Egami.SystemDrawing.Imaging`, with System.Drawing's members, defaults and exceptions. Color, Point, Rectangle and the other
  primitives are .NET's own System.Drawing types.
- All 14 pixel formats in GDI+'s memory layout, with GetPixel, SetPixel, LockBits (including user buffers), Clone,
  ConvertFormat, MakeTransparent, RotateFlip and GetThumbnailImage converting exactly as GDI+ does, measured on Windows for
  every 8-bit value and every color and alpha pair; GDI+'s default and halftone palettes and its indexed color mapping.
- Image.FromFile, FromStream and Save through Egami's codecs: GDI+'s pixel format, flags and resolution for each file type,
  multipage TIFF and animated GIF frames, property items (EXIF, TIFF tags, JPEG quantization tables, PNG and GIF fields),
  GDI+'s codec list, JPEG quality, TIFF compression and depth, and SaveAdd.
- Icons choose the image nearest a size as System.Drawing does and save the file they came from.
- `Graphics` on any bitmap GDI+ draws on, with GDI+'s defaults and its rules measured on Windows: page units and scale,
  transforms, `Save`, `Restore` and containers, the clip and `Region` as whole device pixels, quality settings, and every Draw,
  Fill and DrawImage overload for lines, rectangles, ellipses, arcs, pies, polygons, Beziers, cardinal splines, rounded
  rectangles, regions, images and icons; `Matrix`, `Region`, `RegionData`, `ImageAttributes`, `ColorMatrix`, `ColorMap`, `Pen`
  and `SolidBrush`.
- Pens with every cap, join, dash style, compound line, inset alignment, arrow and stroke cap, and a nib-shaping transform;
  `Pens` and `SystemPens`. `HatchBrush` (all 53 styles as GDI+ draws them), `TextureBrush`, `LinearGradientBrush` and
  `PathGradientBrush` with GDI+'s brush transforms, blends, sigma bell and triangular shapes and preset colors; `Brushes` and
  `SystemBrushes`.
- `GraphicsPath` with every builder, GDI+'s point and type arrays, `Flatten`, `Widen`, `Warp`, `Reverse`,
  bounds, hit tests and markers; `GraphicsPathIterator`; regions, clips, `DrawPath` and `FillPath` from paths.
- `FontFamily`, `Font`, `InstalledFontCollection`, `PrivateFontCollection`, `SystemFonts`, `FontConverter` and
  `Interop.LOGFONT`, with GDI+'s metrics; `SystemDrawingOptions.FontSubstitutes` takes Egami.Fonts.Substitutes'
  `SubstituteFonts.Find` for metric-compatible stand-ins where the Windows core fonts are not installed;
  `StringFormat` and `CharacterRange`; `DrawString`, `MeasureString`, `MeasureCharacterRanges` and `GraphicsPath.AddString`
  laid out as GDI+ lays text out (padding, widening, wrapping, trimming, alignment, tabs, hotkeys, vertical text), and
  `Font.ToEgamiFont`.
- `Metafile` over Egami.Metafiles: GDI+'s sizes, headers (`MetafileHeader`, `MetaHeader`, `WmfPlaceableFileHeader`) and
  record enumeration (`EnumerateMetafile`, `EmfPlusRecordType`), drawn as vectors by `DrawImage`; the recording constructors
  throw (EGSD0004).
- The GDI+ 1.1 effects (`Bitmap.ApplyEffect`, `DrawImage(image, effect)`), most of them matching GDI+'s measured results;
  `BufferedGraphics`, `CachedBitmap`, `ImageAnimator`, the type converters and designer attributes, `SystemIcons` (which
  throws, EGSD0003), and the escape hatches `Bitmap.AsRaster`, `Bitmap.FromRaster` and `Graphics.Canvas`.
- Members that need Windows handles throw PlatformNotSupportedException and warn at compile time (EGSD0001 to EGSD0004).
- With implicit usings on, the package adds `System.Drawing` and `Egami.SystemDrawing` as implicit usings.
- `SystemDrawingOptions.ArgbDrawing` and `Graphics.ArgbDrawing` choose between drawing 32-bit ARGB bitmaps in place (the
  default) and through GDI+'s exact premultiplied rounding.
- A migration guide from System.Drawing to Egami's own API, through the escape hatches.
- Measured against native Egami (`benchmarks/Egami.SystemDrawing.Benchmarks`): fills, DrawString and LockBits within 5 % of the
  native calls; a `sysdrawing` fuzz target for `Image.FromStream`; the package icon.
- GDI+'s measured settings from 2.7.6 (task 20): `Graphics.InterpolationMode` takes the `ResampleFilter.GdiPlus*` filters, `SmoothingMode` AntiAlias and
  HighQuality take `Antialiasing.GdiPlus`, `CompositingQuality` HighQuality and GammaCorrected blend in linear light, and
  `LinearGradientBrush.GammaCorrection` mixes with `GradientInterpolation.GdiPlusGamma`. ClearType text keeps its own pixel
  offset instead of the preset's. Against GDI+ in the System.Drawing probes, AntiAlias goes from 94.5% to 96.5% of pixels
  exact, WideAntiAlias from 94.0% to 96.6%, images from 87.8% to 89.9% (99.6% within 8 levels), gradients from 65.8% to 67.9%
  and pen drawing from 95.2% to 96.7%.

## Egami.Metafiles 1.0.1 (2026-10-29)

GDI+'s measured settings from 2.7.6 (task 20). No API changes; the package now needs Egami 1.3.0.

- The EMF+ player takes the `GdiPlus*` filters for each interpolation mode and `GdiPlusGamma` for
  gamma-corrected linear brushes; against GDI+ the gradient brushes' mean goes from 1.15 to 1.11 levels and images' from 3.53
  to 3.39. This changes how such metafiles render with the default options, toward GDI+. With `PixelOffset.None` in
  `MetafileRenderOptions.CanvasOptions`, it leaves the pixel offset to the canvas.
- The shared GDI+ code's approximation of gamma-corrected gradients (eight unrounded stops per pair) is gone.

## Egami.Video 1.0.0 (2026-10-25)

The first release of Egami.Video on NuGet, with Egami.Video.H264 and Egami.Video.Cli at the same version. From 1.0 its
public API follows Semantic Versioning. Every step's API was reviewed; the previews 0.1 to 0.6 were never published, and
their notes are folded in below, newest first. It needs Egami 1.2.0.

- `Hdr10PlusMetadata.Parse` is public, so codec packages such as Egami.Video.H264 read HDR10+ T.35 payloads with Egami.Video's
  parser (internals are made public as outside packages need them).

V4.3: fragmented MP4 writing, and HLS and DASH segments. API reviewed and accepted 2026-10-23 (all as recommended).

- `Mp4Format.Fragments` and `Mp4FragmentOptions`: fragmented MP4 (ISO/IEC 14496-12 8.8), moov with mvex and then a moof and
  mdat pair a fragment as packets come, cut at the first video keyframe after `Duration` (2 s) or at `MaxBytes` (32 MB), with
  mfra at the end. A seekable output gets its durations written back; tags, cover art and Nero chapters are kept (the
  QuickTime chapter track is left out, with an mp4-chapter-track warning). Setting it with `MoovAtEnd` throws.
- `Mp4Format.NonSeekable` and `Mp4NonSeekableLayout`: an output that cannot seek and read back now gets fragmented MP4 with an
  mp4-fragmented warning, so `MediaFile.Remux` and `MediaFile.Transcode` with a `Stream` output use no temporary file;
  `TempFile` keeps the flat layout.
- `Mp4SegmentWriter`, `Mp4SegmentOptions` and `SegmentPlaylists`: CMAF init and media segments a track (styp, sidx, moof and
  mdat), cut at a keyframe after `SegmentDuration` (6 s), to a folder or a `Func<string, Stream>`, with an HLS multivariant
  playlist and media playlists (RFC 8216) and a static DASH MPD (ISO/IEC 23009-1).
- Writing fragmented MP4 takes 0.69 times as long as flat MP4 on 720p Motion JPEG and allocates no memory per packet or
  fragment in steady state; Chromium and Chrome (Media Source Extensions), hls.js, dash.js, ffprobe, MP4Box and Bento4 read
  the files (egami-compare).

V5.2: VP8 encoding, on an encoder core that VP9 and AV1 encoding will share. The V5 encoder steps had one combined API review
after V5.6 (Design Q17), accepted 2026-10-24.

### VP8 encoding

- `Vp8Codec.CreateEncoder` and `VideoWriterOptions.Codec = VideoCodecs.Vp8`: VP8 into WebM, Matroska and IVF through Egami's
  `Vp8StreamEncoder`, with WebM alpha as a second VP8 stream in each packet's addition 1. 8-bit 4:2:0 planes are coded as
  they are; other frames are converted to BT.601 limited range.
- `Vp8EncoderOptions` (`VideoEncoderOptions.Vp8`): quantizer limits, alternate references, golden frame spacing, temporal
  filter frames and strength, token partitions, error resilience, alpha.
- `egami-video encode --codec vp8` with `--effort` and `--bitrate`, and `run` keeps VP8 sources VP8; `egami-video ffmpeg`
  takes `-c:v libvpx`.

### Encoder settings

- `VideoEncoderOptions` (and `VideoWriterOptions`) gain `Effort`, `RateControl` (`RateControlMode.Quality`, the default,
  `Bitrate`, `ConstantBitrate`, `Quantizer`), `Bitrate`, `MaxBitrate`, `BufferSize`, `Quantizer`, `LatencyMode` (`Quality`
  with a 25-frame lookahead, or `Realtime`), `KeyframeInterval` (10 seconds by default), `SceneCutKeyframes` and
  `FirstPassStats`.
- `IVideoEncoder.Send(VideoFrame, EncodeFrameOptions)` with `EncodeFrameOptions.ForceKeyframe`; Motion JPEG and uncompressed
  video treat it as `Send(VideoFrame)`.
- Two passes: `VideoWriter.AnalyzeFirstPass` over frames or a file gives `FirstPassStats`, which `Save` and `Load` keep in a
  file.
- The lookahead places keyframes at scene cuts, plans groups with hidden, temporally filtered alternate references where the
  group's first frame still predicts its last well, and gives each frame its quantizer. Output bytes do not depend on the thread count.

V5.7: Opus encoding, translated from libopus 1.5.2. API reviewed in the combined V5 encoders review, accepted 2026-10-24.

### Opus encoding

- `OpusCodec.CanEncode` and `CreateEncoder`: SILK, CELT and hybrid in every mode, 1 to 8 channels (mapping family 0 for mono
  and stereo, 1 with libopus's surround masking and stream split above), 8, 12, 16, 24 and 48 kHz with other rates resampled
  to 48 kHz and kept in the header. The packets are byte for byte libopus 1.5.2's in 46 reference settings (every application,
  rate mode, frame duration from 2.5 to 120 ms, FEC, DTX, forced modes and bandwidths, multistream up to 7.1).
- `OpusEncoderOptions` (`AudioEncoderOptions.Opus`, `AudioWriterOptions.Opus`): `Bitrate` (64 kbit/s per channel by default),
  `RateMode` (`OpusRateMode.Vbr`, `ConstrainedVbr`, `Cbr`), `Application` (`OpusApplication.Audio`, `Voice`, `LowDelay`),
  `FrameDuration` (20 ms), `Effort` (0 to 10, libopus's complexity, default 10), `Bandwidth` (`OpusBandwidth`), `InbandFec`,
  `ExpectedLoss` and `Dtx`.
- The pre-skip is the encoder's look-ahead (312 samples at 48 kHz) in OpusHead and `CodecDelay`, and the last packet's
  duration trims the end, so .opus, WebM, Matroska and MP4 files decode to exactly the samples written in `AudioReader`,
  opusdec and FFmpeg (which keeps the end padding of MP4).
- `AudioWriter` writes Opus by default for Ogg (.opus, .ogg, .oga) and WebM files, and `MediaFile.Transcode` with no codec
  and a WebM output encodes the audio in Opus unless it is Opus or Vorbis.
- 60 s of stereo at 128 kbit/s encodes in 0.70 s, 1.4 times libopus 1.5.2's plain C build on the same machine, and
  steady-state encoding allocates nothing per packet.

### MP3 (V5.8)

V5.8: MPEG audio decoding and .mp3 files. API reviewed and accepted 2026-10-25 (all as recommended).

- `Mp3Codec` (and `AudioCodecs.Mp3`, decode only), registered by default, translated from minimp3 (CC0): Layers I, II and III
  of MPEG-1, MPEG-2 and MPEG-2.5, 8 to 48 kHz, every channel mode and free-format bit rates, as planar float. It passes the
  ISO/IEC 11172-4 compliance streams at full accuracy (maximum error at most 2^-14, PSNR about 101 dB) and matches FFmpeg's
  float decoder within 2e-7 on LAME files. Frames are found by three matching headers; damaged frames and CRC-16 mismatches
  (`Mp3.CorruptFrame`, `Mp3.BadCrc`) become silence of their own length with `DecodeErrorMode.Conceal`. `CodecIds.Mp1` is new.
- `Mp3Format` (.mp3, .mp2, .mp1, .mpa), registered by default, read and written. ID3v2.2 to 2.4 tags (text frames, APIC cover
  art, CHAP chapters), ID3v1, APEv2 and Lyrics3 tags are read; Xing, Info and VBRI frames give the frame count, and the LAME
  tag's delay and padding become `CodecDelay` and the last packet's duration, so LAME files decode to the source's exact
  sample count. Seeks land on the exact sample (output equals a straight decode); `Mp3Format.FastSeek` seeks by the Xing table.
  The writer stores ID3v2.4 and, on a seekable stream, a Xing header and LAME tag that FFmpeg reads gaplessly.
- MP3 in Matroska gets sample-exact packet durations and its DiscardPadding; WAV's id3 chunk now reads ID3v2.2 too.
- On 37 clips (CBR, VBR and free-format at MPEG-1, 2 and 2.5 rates, Layer II, CRC-protected and damaged files) the decode is
  within 1e-7 of minimp3's, and Chromium plays the .mp3 files Egami.Video writes (egami-compare `video/native/mp3-gate.py`).
  Decoding takes 2.1 to 2.6 times minimp3's time on one thread, short of the 1.5x gate (accepted for 1.0; speed work follows in
  1.0.x).

### Text subtitles (V1.2)

API reviewed and accepted 2026-10-23 (Q1 applies ASS styles in SRT and WebVTT; the rest as recommended).

- `SubtitleDocument` in `Egami.Video.Subtitles` reads and writes SRT, WebVTT and ASS, and reads SSA v4: `Load`, `Parse`,
  `Save`, `ToText` and `DetectFormat`. Cues (`SubtitleCue`) are spans of styled text (`SubtitleSpan`) with exact `MediaTime`
  times, a keypad `SubtitleAlignment` and an exact `SubtitlePosition`; ASS styles, layers, margins, embedded fonts and every
  override tag are kept, and WebVTT cue settings, regions, voices, classes, ruby and karaoke timestamps.
- An unchanged file saved in its own format gives back the same bytes. Reading is lenient, with `Subtitle.Repaired` warnings
  (`SubtitleReaderOptions.Strict` throws instead); encodings are found from the byte order mark and UTF-8, then
  `SubtitleReaderOptions.Encoding`, then a reported guess (`Subtitle.Encoding`). Converting reports what the target cannot
  hold as `Subtitle.Dropped`, once per kind.
- WebVTT is parsed as the W3C spec says and passes the web-platform-tests parsing suite (pinned to a commit by
  tools/video/fetch-webvtt-tests.py), with the full HTML named character references.
- `Shift`, `Scale`, `Sync`, `Clip`, `Sort` and `FixOverlaps` retime without rounding; times are rounded only when written.
- Subtitle tracks: `SubtitleDocument.ReadTrack`, `FromPackets` and `IsTextCodec` read them, and `SubtitleTrackWriter` writes them.
  Matroska takes `S_TEXT/UTF8`, `S_TEXT/WEBVTT` and `S_TEXT/ASS`, and reads `S_TEXT/SSA`. WebM takes `D_WEBVTT/SUBTITLES`.
  MP4 takes mov_text and WebVTT (`wvtt`, ISO/IEC 14496-30, on a `text` track). New `CodecIds` constants name them.
- Matroska subtitle blocks carry their BlockDuration, so cue durations survive a remux. Files from FFmpeg, MKVToolNix and
  MP4Box read back to their source cues (tools/video/make-subtitle-tracks.py). ffprobe, mkvmerge and MP4Box read Egami's
  files cleanly (tools/video/check-subtitle-tracks.py).
- egami-video `trim` keeps subtitle cues shown across the cut, clipped to it (ffmpeg's stream copy drops a cue that starts
  before the cut and lets the last one run past it); `concat` keeps each clip's cues inside the clip; `timestamps --fix`
  leaves cues that start together alone.
- Conversions give FFmpeg's cues on a 50-conversion set (tools/video/make-subtitle-references.py); the guide lists the three
  places where they differ. An ASS style's bold, italics, underline and strikeout show in SRT and WebVTT as tags, as in
  FFmpeg; ASS comment events are left out of them and reported (API review Q1). Reading and writing is 8 to 12 times faster than FFmpeg's (tools/video/time-subtitles.py).
- Fuzz targets `subs` and `subtrack`. Their first runs found times too late to hold, karaoke past them, an ASS file cut off
  in its header saved with a line end added, ASS events after a changed format line, and bad UTF-8 in WebVTT read without a
  report; all fixed, with tests.

V1.4 stage A: scene detection and the analysis pass, in the new `Egami.Video.Analysis` namespace. The API review comes once the
whole step is built (V1.4 Build Plan).

### Scene detection

- `SceneDetector`: cuts from a 16 by 9 grid of mean Y, Cb and Cr and a 64-bin luma histogram per frame, read from the planes
  with no RGB conversion. `SceneMethod.Adaptive` (the default) weighs each frame's change against the frames around it, so
  pans and fast motion are not taken for cuts; `Content` scores against the mean of the last frames, as ffmpeg's scene score
  does; `Histogram` compares luma histograms. A cut within `MinSceneLength` (0.6 s) of the last is not taken, and with
  `FlashMode.Merge` a flash that comes back to the picture before it is no scene.
- Fades: a fade or cut through black (or white, with `FadeToWhite`) starts the next scene inside the dark run (`FadeBias`
  moves it), and `Fades` lists each fade out and fade in.
- `Scenes` (`Scene` with first and last frame, start, end, middle and how it starts), `Cuts`, `Scores` with `KeepSeries`, and
  `SettledFrames` for callers that hold recent frames. No memory is allocated per frame.

### The analysis pass

- `MediaAnalysis.Run` reads a file once and feeds the scene detector and any `IVideoDetector` and `IAudioDetector` of the
  caller's, video and audio interleaved by time, over an optional `Start` and `Duration`, with progress and cancellation.
- `SceneFrames.Read`: the first, middle or last frame of each scene, by seeking.

### Test sources

- `TestSources`: SMPTE RP 219 HD bars (with the -2%, +2% and +4% pluge bars) and SMPTE EG 1 SD bars at their code values in
  any bit depth, a moving pattern with a frame counter, solid colors and gradients as video; sine tones, silence, white and
  pink noise and log sweeps as audio, at a level in dBFS.

V1.4 stage B: the video detectors. Each keeps ffmpeg's documented measure and defaults, with thresholds as fractions of the
stream's range so 8-bit and 10-bit video behave alike; they run in `MediaAnalysis.Run` or on frames of the caller's own.

- `BlackDetector` (as blackdetect: 10 % pixel threshold, 98 % of the picture, 2 s) and `FreezeDetector` (as freezedetect:
  mean absolute difference over Y, Cb and Cr against the frame that froze, -60 dB, 2 s) return `DetectedRange`s.
- `CropDetector` (as cropdetect's black mode, limit 24/255, even sizes): a `CropReport` with the rectangle that keeps every
  frame's picture, the most common one and the runs of frames that share one.
- `InterlaceDetector` (as idet, ratios 1.04, 1.5 and 3): `InterlaceReport` with top field first, bottom field first,
  progressive and undetermined frames, repeated fields and an `InterlaceVerdict` that names 3:2 telecine.
- `DuplicateDetector`: mpdecimate's 8 by 8 block test without dropping, as runs of repeated frames; its thresholds are
  12/255 and 5/255 of the range per sample (mpdecimate's 768 and 320) and 0.33.
- `SignalMeter` (as signalstats and colordetect): `PlaneLevels` for Y, Cb, Cr and saturation, the share of pixels outside
  broadcast range, the `SignalRange` really used and `AlphaUse`; with `Blur` the mean edge width (blurdetect's thresholds) and
  with `Blockiness` how much a block grid stands out (blockdetect's periods). Per-frame `SignalFrame`s with `KeepSeries`.

V1.4 stage C: audio detectors and the loudness meter.

- `SilenceDetector` (as silencedetect: under -60 dBFS for 2 s) returns silent stretches exact to the sample, over all channels
  together or, with `PerChannel`, for each channel.
- `AudioLevelMeter` (as volumedetect and astats): an `AudioLevelReport` with `ChannelLevels` per channel and overall: peak,
  RMS, DC offset, crest factor, clipped samples, peak count, noise floor, zero crossings and a 1 dB histogram.
- `LoudnessMeter` in `Egami.Video.Audio` (ITU-R BS.1770-5, EBU R 128): momentary and short-term loudness every 100 ms, gated
  integrated loudness, loudness range (EBU Tech 3342), 4x oversampled true peak and sample peak, at any rate from 8 to 384 kHz
  with the surround channels weighted and LFE left out. It passes the EBU Tech 3341 and 3342 tone cases, runs about 200 times
  faster than real time on 48 kHz stereo, and is the meter V9.1's loudness normalization will use.
- No detector allocates memory per frame once running.

V1.4 stage D: audio pictures.

- `AudioPictures.Waveform` draws each column's min-to-max outline with the RMS level shaded inside, linear or in dB, with the
  channels together or stacked (`WaveformOptions`); about 800 times faster than real time on 48 kHz stereo.
- `AudioPictures.Spectrogram` draws a Hann-windowed FFT per column (2048 samples by default) from -120 to 0 dBFS in magma or
  grayscale, on a linear or logarithmic frequency axis, mixed or per channel (`SpectrogramOptions`); a row that spans several
  bins shows the strongest, so pure tones never fall between rows. About 400 times faster than real time at 1800 x 512.
- Both read a file or any run of `AudioFrame`s once with constant memory: three hours of audio cost no more than three
  seconds. Both take a cancellation token, and the file overloads report progress. The pictures carry no text; the CLI adds
  axes and legends.

V1.4 stage E: the command line.

- `egami-video analyze`: every detector in one pass (`--detect` or `--all`: scenes, black, freeze, crop, interlace, duplicates,
  signal, blur, blockiness, silence, levels, loudness), with each ffmpeg filter's settings under its own names
  (`--black-min`, `--silence-noise -50dB`, `--crop-limit` …), `--start` and `--duration`, text, `--json` or `--csv`, and
  `--series` for per-frame and per-100 ms values. It is a read-only tool in `egami-video mcp`.
- `scenes`: `--min-length` (`--min-gap` still works), `--fades`, `--flash merge|suppress`, `--frame first|middle|last` and
  `--series`.
- `waveform` and `spectrum` draw audio pictures, with `--legend` for a time axis and level or frequency labels;
  `generate` writes test clips and sounds (pattern, bars, solid, gradient; sine, silence, noise, sweep).
- `segment --scenes` splits at scene changes, each part from the keyframe at or before its scene, reporting the gap and
  warning past a second; `--exact` starts each part on its first frame by smart cut (V5.6). `run --crop auto` crops black bars off before the steps.
- `egami-video ffmpeg`: blackdetect, freezedetect, cropdetect, idet, signalstats, blurdetect, blockdetect, silencedetect,
  volumedetect, astats and ebur128 with `-f null -` run `analyze` and print ffmpeg's log lines (`analyze --ffmpeg-log`);
  `-f lavfi` testsrc, testsrc2, smptebars, smptehdbars, color, sine, anullsrc and anoisesrc run `generate`; showwavespic and
  showspectrumpic run `waveform` and `spectrum`. `-af` is parsed; filters outside these stop with exit code 2.

V1.4 gates (tasks 5, 14 and 21, egami-compare).

- Scenes: on hand-labeled cuts of the first 10 minutes of Big Buck Bunny, Sintel and Tears of Steel, `SceneDetector` scores F1
  0.953 (0.939 with the old FadeLevel), against PySceneDetect 0.7.2's AdaptiveDetector 0.935 and V1.1's detector 0.886.
- Loudness: `LoudnessMeter` passes every EBU Tech 3341 and 3342 case of the EBU test set v05 and matches ffmpeg's ebur128
  within 0.05 LU on 69 of its 70 files; on the 70th (1.78 s long) a plain BS.1770 computation agrees with Egami, 0.5 LU from
  ffmpeg. `MaxMomentary` and `MaxShortTerm` now take every window that starts on a 10 ms boundary, so a burst that starts between
  100 ms steps reads its full level (Tech 3341 cases 10 and 13; ffmpeg's ebur128 reads 0.2 to 0.5 LU low there).
- `SceneOptions.FadeLevel` defaults to 0.02 (was 0.06): dark shots are no longer taken for black, which made fades that were
  not there and hid real cuts. On the scene gate's films F1 goes from 0.939 to 0.953, Sintel's dark scenes from 0.866 to
  0.903.
- `analyze --ffmpeg-log` matches ffmpeg 7.1's log lines: cropdetect lines carry `pts`, a six-decimal `t` and `limit`;
  volumedetect lists its `histogram_<n>db` lines; the ebur128 summary lists both gate thresholds and prefixes only its first
  line. In `egami-video ffmpeg`, cropdetect rounds to 16 by default, as ffmpeg's does.
- Speed: scenes, black and freeze in `MediaAnalysis.Run` cost little next to decoding (the scene grid adds rows column by column
  with vector adds; black and freeze stop measuring a frame once the answer is known, so `BlackDetector.LastRatio` and
  `FreezeDetector.LastDifference` are bounds for such frames; `MediaAnalysis.Run` hands the freeze detector the frame it keeps
  instead of a copy). `InterlaceDetector`, `DuplicateDetector` and `SignalMeter` run 2 to 6 times faster.
- QuickTime files whose user data ends with a 32-bit zero (QuickTime 7 wrote them so) open; they failed as cut off.

V5.3: VP9 encoding. API reviewed in the combined V5 encoders review, accepted 2026-10-24.

### VP9 encoding

- `Vp9Codec.CanEncode` is true and `Vp9Codec.CreateEncoder` encodes VP9 into WebM, Matroska, IVF and MP4, with the encoder
  core's keyframes, groups, hidden alternate references and rate control modes, on VP8's `Quality` (0 to 100, default 60) and
  `Effort` (0 to 10, default 4) scales; `Quantizer` is VP9's 0 to 255 (0 lossless). Hidden frames go out in a superframe with
  the next shown frame, so every packet shows one frame.
- The search: partitions from 64x64 down to 4x4 with libvpx's breakout and a partition range from the previous frame, all ten
  intra modes with ADST and DCT transforms to 32x32 and the transform size chosen by rate and distortion, motion search to 1/8
  pixel, NEARESTMV, NEARMV, ZEROMV and NEWMV from LAST, GOLDEN and ALTREF, compound prediction, the regular, sharp and smooth
  filters, libvpx's trellis, forward probability updates, a loop filter level search, tile columns and adaptive quantization
  by segments. The encoder decodes what it writes, so its references are what every decoder holds.
- Profiles 0 to 3: 8, 10 and 12 bits, 4:2:0, 4:2:2 and 4:4:4, from the frames' planes or `Vp9EncoderOptions.BitDepth`; the
  frames' color code points and static HDR metadata go into the track (WebM and Matroska Colour, MP4 colr, mdcv and clli).
  Frames with alpha get a second VP9 stream in each packet's addition 1, as WebM carries it.
- `egami-video encode --codec vp9` (with `--effort` and `--bitrate`), `run` keeps VP9 sources VP9, and `egami-video ffmpeg`
  takes `-c:v libvpx-vp9`.
- `Vp9EncoderOptions` (`VideoEncoderOptions.Vp9`, `VideoWriterOptions.Vp9`): quantizer limits, alternate references, golden
  frame spacing, temporal filter, tile columns, adaptive quantization, error resilience, bit depth and alpha.
- The output is the same at any thread count and with or without hardware intrinsics: tile columns depend only on the width
  and the options, and superblock rows run as a wavefront. Forward transforms run on Vector128 and Vector256 lanes, sums of
  absolute differences, squared errors and residuals on AVX2.
- libvpx 1.14.1's vpxdec decodes every test stream (33, all profiles and options) exactly as Egami does
  (`tools/video/check-vp9-encoder.py`); 10 minutes of AFL++ on the vp9enc target found nothing.
- Against libvpx 1.14.1 `vpxenc --good` (one-pass VBR, 25 frames of lag, alternate references; `tools/video/time-vp9-encoder.py`),
  at effort 4: one thread at 1080p codes 1.6 to 2.4 s a frame, between `--cpu-used=1` and `=3` (about `=2`); all 24 cores
  0.39 to 0.51 s, about `--cpu-used=1`. BD-rate against `--cpu-used=2` (720p, 60 frames, PSNR-Y / SSIM): crowd_run +6.1 % /
  +19.9 %, ducks_take_off +0.4 % / -9.3 %, park_joy +3.9 % / +10.3 %, old_town_cross +24.5 % / +34.9 %. The +15 % gate is met on
  PSNR-Y by three clips of four and on SSIM by two; static, grainy content (old_town_cross) and SSIM are where libvpx is still
  ahead. Egami matches libvpx's PSNR-Y BD-rate at about `--cpu-used=4` on crowd_run, park_joy and old_town_cross and `=2` on
  ducks_take_off, taking 0.65 to 1.8 times its time there on one thread and 1.1 to 2.0 times on all cores.

V5.9 stage A: AIFF and AIFF-C, and G.711. V5.9 (stages A to D and the CLI) API reviewed and accepted 2026-10-24 (all as
recommended).

### AIFF

- `AiffFormat`: .aif, .aiff and .aifc files. Reads big-endian PCM, AIFF-C's sowt, in24, in32, fl32 and fl64 and G.711 (ulaw,
  alaw), at the sample count COMM gives; other AIFF-C compressions (ima4, MACE, QDesign) pass through as `X_AIFC/<type>`
  packets. NAME, AUTH, "(c) " and ANNO become tags, an ID3 chunk adds tags, cover art and chapters, MARK markers become
  chapters and a CHAN chunk gives the channel layout. Seeking is sample exact.
- Writes integer PCM (8 to 32 bits, either byte order in) as AIFF and float as AIFF-C, with text chunks, ID3, MARK and CHAN,
  through a temporary file when the output cannot seek. `AudioWriter` defaults to big-endian PCM for .aiff, and ffmpeg reads
  the files sample for sample with their layout and tags.

### G.711

- `G711Codec.MuLaw` and `G711Codec.ALaw` (`CodecIds.G711MuLaw`, `CodecIds.G711ALaw`) decode ITU-T G.711 to 16-bit samples, from
  AIFF-C, WAV, AVI (format tags 6 and 7) and MP4 and MOV (ulaw, alaw). Matroska has no G.711 id, so it does not take them.
- Fuzz target `aiff`.

V5.9 stage B: CAF.

### CAF

- `CafFormat`: Apple's Core Audio Format (.caf). Reads PCM (integer and float, either byte order), G.711, ALAC, Opus, AAC, MP3,
  MP2, AC-3 and FLAC; other formats pass through as `X_CAF/<format>` packets. The packet table cuts variable-size packets and
  gives the priming frames (`CodecDelay`) and the end padding (the last packets' durations); the magic cookie becomes
  `CodecPrivate` (ALAC's 24-byte config, AAC's AudioSpecificConfig, FLAC's metadata blocks; Opus gets an OpusHead). The info
  chunk becomes tags, markers and regions (named from strg) become chapters, and chan gives the layout. Sample-exact seeking
  for PCM, packet-exact for the rest.
- Writes one track of any of those codecs. PCM and G.711 stream, with a data chunk sized -1 on a non-seekable output; other
  codecs get their packet table after the samples, or before them through a temporary file on a non-seekable output.
  ffmpeg reads the files with their tags and layout. `CodecIds.Alac` names ALAC tracks (decoding comes in stage C).
- Fuzz target `caf`; `tools/video/fuzz-afl.py` now knows the `aiff` and `caf` targets. A CHAN or chan chunk whose bitmap names
  more or fewer speakers than the file has channels is now ignored instead of throwing (AIFF-C too).

V5.9 stage C: ALAC.

### ALAC

- `AlacCodec` (`AudioCodecs.Alac`): Apple Lossless decoding and encoding, translated from Apple's Apache-2.0 reference codec.
  16, 20, 24 and 32 bits, 1 to 8 channels in ALAC's layouts, partial last frames. The encoder's packets equal Apple's byte for
  byte at level 1 (the default, full stereo and predictor search) and level 0 (Apple's fast mode), with 4096 samples per
  packet unless `FrameSize` is set; the track's `CodecPrivate` is the 24-byte ALACSpecificConfig with the largest packet and
  average bit rate filled in. `tools/video/alacref` builds Apple's code as the reference, and
  `tools/video/make-alac-references.py` makes the gate streams.
- MP4 reads and writes the `alac` sample entry and box, and reads QuickTime's `wave` atom; the rate, channels and bit depth come
  from the config (so 96 kHz and up work). Matroska `A_ALAC` and CAF (already in stage B) decode too. FFmpeg's ALAC files in
  all four decode to FFmpeg's samples.
- `AudioWriter` keeps 20-bit samples at 20 bits for ALAC and writes float as 24-bit ALAC. A track with no layout gets ALAC's
  layout for its channel count. The CLI extracts ALAC tracks to .m4a. ALAC decoding trims a packet to its duration, so
  Matroska DiscardPadding and CAF remainder frames apply, and stays sample exact across Matroska's millisecond block times.
- Fuzz target `alac`.

V5.9 stage D (container part): AC-3 and E-AC-3.

### AC-3 and E-AC-3

- `Ac3Format`: raw AC-3 and E-AC-3 streams (.ac3, .eac3, .ec3). Each packet is one AC-3 frame, or an E-AC-3 independent frame
  with its dependent substreams; rate, channels and layout from the first frame; junk between frames is skipped (a frame found
  after junk must be followed by another); duration from the frame size and seeking through a frame index. Writes the packets
  back to back. New `CodecIds.EAc3` (`A_EAC3`), passed through.
- MP4 reads ac-3 and ec-3 sample entries as `CodecIds.Ac3` and `CodecIds.EAc3` (they used to come through as `A_QUICKTIME`)
  and writes them, with a dac3 or dec3 box made from the first packet's headers; the boxes match FFmpeg's. CAF maps ec-3 too.
- Fuzz target `ac3`.

V5.9 tasks 14, 15 and 17: AC-3 decoding.

### AC-3 decoding

- `Ac3Codec` (`AudioCodecs.Ac3`, registered by default) decodes AC-3, written from ATSC A/52:2018 alone: every channel mode
  (1/0 to 3/2 and dual mono) with or without the LFE, 32, 44.1 and 48 kHz, 32 to 640 kbit/s, coupling, rematrixing, block
  switching, delta bit allocation and dither, with both frame CRCs checked (`Ac3.BadCrc`, `Ac3.CorruptFrame`, handled as
  `AudioDecoderOptions.Errors` says). Frames are 1536 samples of planar float in Egami.Video's channel order, so AudioReader
  reads AC-3 from .ac3 files and from MP4, Matroska, AVI and CAF tracks. E-AC-3 still passes through.
- `AudioDecoderOptions.Ac3` takes an `Ac3DecoderOptions`: `DynamicRange` (1 by default, the stream's dynamic range control in
  full; 0 turns it off) and `Downmix`, a layout to mix to with the stream's center and surround mix levels (A/52's LoRo
  equations, scaled so the mix cannot clip). AudioReader hands out frames in the downmix layout, and an
  `AudioReaderOptions.Layout` of mono or stereo on a wider AC-3 track uses this downmix too unless `Downmix` is set. Dialogue
  normalization is not applied.
- Within 2^-14 and at 90 dB SNR or more of FFmpeg's float decode on 24 FFmpeg-encoded streams (every mode FFmpeg writes, 32 to
  640 kbit/s, LFE and coupling on and off, dual mono), made by `tools/video/make-audio-corpus.py --ac3-decode`.
- Fuzz target `ac3raw`.

V5.9 task 19: the CLI.

### egami-video

- `audio --codec alac` writes Apple Lossless (`--level` 0 or 1) to .m4a, .mov, .mka and .caf; .m4a outputs get ALAC by
  default. `audio` also writes .aiff (PCM) and .caf (PCM by default, or FLAC, ALAC or Opus).
- `extract` writes ALAC tracks to .m4a and AC-3 and E-AC-3 tracks to raw .ac3 and .eac3 files; `remux` writes .ac3, .aiff and .caf.
- ffmpeg mode maps `-c:a alac` and the big-endian `pcm_s16be`, `pcm_s24be` and `pcm_s32be`, and sends .aiff and .caf outputs
  to `audio` unless the audio is copied. `info` and ffprobe mode name ALAC, E-AC-3, G.711, AIFF, CAF and raw AC-3 as ffprobe
  does.

V5.4: AV1 encoding, through Egami's `Av1StreamEncoder` (Egami 2.9.9). API reviewed in the combined V5 encoders review, accepted 2026-10-24.

### AV1 encoding

- `Av1Codec.CanEncode` is true and `Av1Codec.CreateEncoder` encodes AV1 into WebM, Matroska, MP4, IVF, raw OBU and Annex B,
  with the encoder core's keyframes, groups and rate control modes on the shared `Quality` (0 to 100, default 60, the same
  quantizer steps as VP9) and `Effort` (0 to 10, default 4) scales; `Quantizer` is AV1's base_q_idx, 0 to 255 (0 lossless).
  Each packet is a temporal unit; the track's av1C is built from the sequence header.
- Hierarchical groups: each group of 16 frames is a five-layer pyramid (Phase 2.9.11 stage B). Its hidden alternate reference,
  then hidden frames halfway to it, halfway again and down to pairs, are coded ahead, lead the next shown frame's temporal unit,
  and are shown at their own place with `show_existing_frame`, a packet of a few bytes, instead of an overlay frame. The frames
  left between them (the leaves) predict from both sides and refresh no slot. Every frame reads its three nearest past frames as
  LAST to LAST3, the golden frame and the hidden frames ahead as BWDREF, ALTREF2 and ALTREF. Each frame's layer goes to the AV1
  encoder, which weighs rate more the deeper the layer; the steps fall from the leaves' halfway toward the alternate reference's
  at each layer up.
- Before a group is coded, it and the group after it (AV1 looks 40 frames ahead) run through `Av1StreamEncoder.Analyze`: the
  keyframe's and the alternate reference's steps fall with the square root of how much the frames after them reuse them, the
  base frames get superblock quantizers and the frames above them block multipliers from the same analysis. Keyframes and
  alternate references are blended by the temporal filter, whose strength follows each picture's noise and the frame's
  quantizer (`TemporalFilterStrength` null, the default). `AdaptiveQuantization` also gives the other frames Variance Boost.
- Main, High and Professional profiles: 8, 10 and 12 bits, 4:2:0, 4:2:2 and 4:4:4, from the frames' planes or
  `Av1EncoderOptions.BitDepth`. The frames' color code points and 4:2:0 chroma siting go into the sequence header and the
  container; static HDR metadata into content light level and mastering display metadata OBUs on every keyframe and into the
  container (Matroska Colour, MP4 mdcv and clli); HDR10+ from a frame into its temporal unit as an ITU-T T.35 metadata OBU.
  The level is the smallest whose picture size, dimensions and sample rate hold the stream. No alpha (AV1 has no alpha in
  Matroska or MP4; animated AVIF has it).
- `Av1EncoderOptions` (`VideoEncoderOptions.Av1`, `VideoWriterOptions.Av1`): quantizer limits, alternate references and the
  pyramid, golden frame spacing, temporal filter, adaptive quantization (delta q per superblock), screen content tools, error
  resilience and bit depth.
- Rate control plans later groups with their hidden frames, and a real-time constant bitrate stream plans its first inter frame
  from the keyframe probe (both for AV1 only; VP8 and VP9 output is unchanged).
- `egami-video encode --codec av1` (with `--effort` and `--bitrate`), `run --codec av1` (and AV1 sources stay AV1), and
  `egami-video ffmpeg` takes `-c:v libaom-av1`, `libsvtav1`, `librav1e` and `av1`.
- dav1d 1.5.4 and libaom 3.15.2's aomdec decode every test stream (28: every effort from 0 to 8, the pyramid, real time, the
  bitrate modes, keyframes at cuts and the interval, quantizers 0 and 255, error resilience, sizes down to 1x1, all three
  profiles at 8, 10 and 12 bits, HDR metadata) exactly as Egami does (`tools/video/check-av1-encoder.py`); each is the same
  bytes at one thread and at all cores, and with hardware intrinsics off. 10 minutes of AFL++ on the av1enc target found no
  crash (two inputs at effort 10 ran past AFL++'s 5 s limit: 5.5 s each).
- Against libaom 3.15.2 `aomenc --good` (one-pass VBR, 25 frames of lag, alternate references) and SVT-AV1 3.0.2
  (`tools/video/time-av1-encoder.py`), at effort 4, 720p, 60 frames, BD-rate on PSNR-Y / SSIM, with stage B's pyramid,
  temporal model and filters: against `--cpu-used=4` crowd_run +18.4 % / +17.3 %, ducks_take_off +15.4 % / -8.8 %, park_joy
  +21.4 % / +17.0 %, old_town_cross +42.8 % / +13.3 %; against `--cpu-used=5` +16.2 % / +8.3 %, +13.5 % / -10.3 %, +14.2 % /
  +7.1 %, +37.0 % / -1.5 %; against `--cpu-used=6` +7.9 % / +3.4 %, +12.4 % / -11.1 %, +13.8 % / +6.3 %, +25.7 % / -1.5 % (stage
  A: +26.7 % / +7.6 %, +31.9 % / -4.0 %, +34.5 % / +13.8 %, +131 % / -3.5 %). SVT-AV1 preset 6: -9.8 % / -8.0 %, -5.3 % /
  -19.8 %, -4.4 % / -4.4 %, +9.5 % / -6.2 %. The +15 % gate is met on both metrics against `--cpu-used=6` by three clips of
  four and against `=5` by two (crowd_run misses PSNR-Y by 1.2 points); old_town_cross misses PSNR-Y at every setting, and
  against `=4` PSNR-Y is met by none but ducks_take_off's +15.4 % is close.
- Speed (1080p, 10 frames, effort 4, crowd_run and park_joy, best of two runs): one thread 6.3 and 4.9 s a frame (stage A:
  8.3 and 5.4 s), between libaom's `--cpu-used=4` (8.3 and 7.2 s) and `=5` (3.3 and 2.8 s); all 24 cores 1.6 and 1.4 s (stage A
  1.8 and 2.2 s) against 2.5 and 2.3 s at `=4`, 0.76 and 0.66 s at `=5`, 0.63 and 0.55 s at `=6`. So the setting matched by
  time is `=4`, where the BD-rate gate is missed, and the setting matched by BD-rate is faster than `=6`, against which Egami
  takes 2.3 to 2.4 times as long on one thread and 2.5 to 2.6 times on all cores: the 2x speed gate is missed, by much less
  than before stage A (12 to 14 times and 48 to 57 times).
- Rate control (720p, 100 frames, 3 Mbit/s, effort 0): one-pass bitrate +0.8 % to +2.1 % of the target and two-pass +1.0 % to
  +3.1 %, within the 5 % gate; constant bitrate -6.4 % to +2.2 %, its one-second buffer never below 55 %.

V5.6: smart cut. API reviewed in the combined V5 encoders review, accepted 2026-10-24.

### Trimming

- `MediaFile.Trim` (a file or a `Stream` in and out, with progress and a cancellation token) cuts from a start up to an end,
  with timestamps from 0, and returns a `TrimResult`: the mode that ran, where the cut starts in the input, the frames written
  and encoded again, the packets, and the warnings. The first frame is the first at or after the start, within half of the
  container's tick; the video ends after the packet that shows the last frame before the end, and a hidden frame after it
  that nothing shows is dropped.
- `TrimMode.Smart`, the default, is frame-exact: it decodes from the keyframe before the start and encodes the frames up to
  the next keyframe again as a closed group starting with a keyframe, then copies every packet from that keyframe byte for
  byte. VP8, VP9 and AV1; the group matches the stream (codec, profile, size, bit depth, chroma, VP9's color_space and range,
  AV1's sequence header byte for byte through `Av1SequenceOptions.FromSequenceHeader`) and is coded at the average quantizer
  of the packets it replaces. Motion JPEG, uncompressed video and starts on a keyframe are a plain copy. A stream the encoder
  cannot match is encoded again whole (a `trim-reencode` warning); a codec Egami.Video cannot encode, or frames that change
  size, start at the keyframe (`trim-keyframe`).
- `TrimMode.Keyframe` copies from the keyframe at or before the start; `TrimMode.Reencode` encodes the whole cut again at the
  source's quantizer.
- Audio is cut at the sample for PCM (packets sliced), MP4 (the edit list) and Opus in Matroska and WebM (CodecDelay with 80 ms
  of pre-roll, DiscardPadding), else at the nearest packet (`trim-audio-packet`); subtitle cues and chapters are clipped to
  the cut; tags and attachments are kept.
- Matroska writes DiscardPadding as the signed element it is: a padding whose top bit was set (14 ms, for one) read back as
  none, so the last Opus packet kept its padding.
- Matroska reads each Vorbis packet laced in one block at its own time, where the samples before it end: all of them had the
  block's time, so a trimmed or remuxed laced Vorbis track lost about a fifth of its samples.
- vpxdec, dav1d and FFmpeg decode the cuts without errors, to the same frames as Egami (`tools/video/check-smart-cut.py`).
- 10 minutes of AFL++ on the new trim target found no crash once broken timestamps were rejected (two inputs that overflowed
  are regression tests).

V5.0 audio core: decoded audio, PCM and FLAC, WAV and FLAC files, resampling and channel mixing; V5.1: Opus decoding and Ogg;
V5.5: Vorbis decoding. V5 audio API reviewed and accepted 2026-10-22 (all as recommended).

V4.2, API reviewed and accepted 2026-10-22 (all as recommended): AV1 decode, through Egami's AV1 stream decoder (Egami 1.1.0).

### Frames and conversion

- `AudioFrame`: samples for every channel with a timestamp, rate, `ChannelLayout` and `SampleFormat`, from the context's
  memory source. Twelve sample formats: unsigned 8-bit, signed 16, 32 and 64-bit, 32 and 64-bit float, each interleaved or
  planar; `ValidBits` says how many bits an integer sample uses (24-bit audio is `S32` with 24).
- `Convert` and `CopyTo` change the format, with optional triangular dither (`AudioConvertOptions.Dither`).
- `ChannelLayout` and `Speakers`: channels in WAVE_FORMAT_EXTENSIBLE order, presets from mono to 7.1.4, unpositioned channels.
- `ChannelMixer`: ITU-R BS.775 downmix and upmix matrices, or one of your own.
- `Resampler`: polyphase windowed-sinc (Kaiser) between any two rates, `ResamplerQuality.Fast`, `Good` (default: under 0.1 dB
  ripple to 0.9 of Nyquist, 100 dB stopband) and `Best` (140 dB), with exact timestamps.

### Codecs

- `AudioCodec`, `IAudioDecoder` (with `SendLoss`), `IAudioEncoder`, `AudioDecoderOptions`, `AudioEncoderOptions` and
  `AudioCodecs`, registered in `MediaContext.AudioCodecs` with `MediaContext.WithCodec(AudioCodec)`.
- `PcmCodec`: 8 to 32-bit integer PCM, little and big-endian, and 32 and 64-bit float, decoded and encoded.
- `FlacCodec`: all of RFC 9639 decoded, bit-exact with libFLAC on every IETF FLAC test file it decodes, with CRC and MD5
  checks (`Flac.BadCrc`, `Flac.Md5Mismatch`); encoding at levels 0 to 8 (default 5), 4 to 32 bits, 1 to 8 channels, files
  within 1 % of libFLAC's size at every level and accepted by `flac -t`.
- `AudioTrackInfo.Layout` and `AudioTrackInfo.SeekPreRoll`.

### Containers

- `WavFormat`: WAV, RF64 and BW64 (`WavFormat.Instance`) and Sony Wave64 (`WavFormat.Wave64`), read and written:
  WAVE_FORMAT_EXTENSIBLE, streamed files with unfilled sizes, LIST/INFO and id3 tags, cue points as chapters, and RF64 by
  itself past 4 GB.
- `FlacFormat`: native FLAC read and written, with Vorbis comments, pictures as attachments, seek tables and the channel mask.
- FLAC and PCM in Matroska and MP4 decode and encode through the existing containers.

### Reading and writing

- `AudioReader` and `AudioReaderOptions`: the first audio track of any file as planar float, or the format, rate and layout
  asked for; codec delay and edit lists trimmed (`KeepAllSamples` keeps them); sample-exact `Seek`.
- `AudioWriter` and `AudioWriterOptions`: frames of any length and format into WAV, Wave64, FLAC, Matroska or MP4.
- `MediaFile.Transcode`: copies a file and encodes its audio again with another codec, for example FLAC in Matroska. Opus
  sources are encoded at the 48 kHz Opus decodes to, not the source rate its header names.
- `VideoWriterOptions.AudioCodec` (with `AudioSampleRate`, `AudioLayout` and `AudioBitsPerSample`) and
  `VideoWriter.WriteAudio`: an audio track encoded next to the video.
- AFL++ fuzz targets `wav` and `flac`.

### Opus and Ogg (V5.1)

- `OpusCodec` (decode only), registered by default: SILK, CELT and hybrid frames at every bandwidth, mono, stereo and the RFC
  7845 multichannel mappings 0, 1 and 255, translated from libopus 1.5.2. All twelve RFC 8251 test vectors pass opus_compare
  in mono and stereo (96.2 to 100 %), with libopus's final range on every packet; files from opusenc decode within one 16-bit
  step of opusdec. Output is planar float at 48 kHz in the canonical channel order (5.1 and 7.1 remapped from Vorbis order).
- Lost packets, reported with `IAudioDecoder.SendLoss` or seen as a gap in timestamps, are concealed, or recovered from the
  next packet's in-band FEC. Ambisonic mappings (families 2 and 3) are reported as `Opus.UnsupportedMapping`.
- `AudioDecoderOptions.KeepPadding`: end padding past a packet's stated duration is trimmed by default (Ogg's last granule
  position, Matroska's DiscardPadding); `AudioReaderOptions.KeepAllSamples` keeps it.
- `OggFormat`: Ogg (.ogg, .opus, .oga) read and written with Opus, Vorbis and FLAC; CRC-checked pages,
  timestamps from granule positions, seeking from a one-pass index, and chained files joined into one track with each
  link's title as a chapter (`ogg-chained-stream` when a link changes the settings).
- Opus in Matroska and WebM gains SeekPreRoll and DiscardPadding, read and written; Opus in MP4 gets its 80 ms pre-roll.
- Decoding the twelve test vectors in stereo takes 0.72 s on one thread, against 0.89 s for libopus's opus_demo.
- AFL++ fuzz targets `ogg` and `opusraw`.

### Vorbis (V5.5)

- `VorbisCodec` (and `AudioCodecs.Vorbis`, decode only), registered by default, written from the Vorbis I specification:
  1 to 255 channels, floors 0 and 1, residues 0, 1 and 2 (floor 0 untested: no current encoder writes it). On eleven oggenc clips (8 to 48 kHz, mono to 7.1, q-1 to q10) every
  sample is within 2^-22 of libvorbisfile's float output, with the same sample count. Output is planar float in the
  canonical channel order (3 to 8 channels remapped from Vorbis order, as for Opus).
- Packet durations from the setup header's modes, in Ogg, Matroska and WebM, and MP4 (esds object type 0xDD, as FFmpeg
  writes it). The end is trimmed to Ogg's last granule position, Matroska's DiscardPadding (now read and written for Vorbis
  too) or a shorter last MP4 sample; Ogg's granule positions are written in samples when remuxing from Matroska.
- A corrupt packet is reported as `Vorbis.CorruptPacket`; with `DecodeErrorMode.Conceal` it becomes silence.
- Decoding 60 s of stereo 44.1 kHz takes 75 ms on one thread, against 227 ms for a libvorbisfile run (vorbisref, which also
  starts a process and writes its output).
- AFL++ fuzz target `vorbisraw`.

### AV1

- `Av1Codec` (and `VideoCodecs.Av1`), registered in `MediaContext.Codecs` by default: AV1 from WebM, Matroska, MP4 and IVF, 8, 10
  and 12 bit, 4:0:0 to 4:4:4, film grain, every frame equal to libaom's on our clips and libaom's size-changing Matroska vectors.
  Hidden frames give no frame; frames shown with show_existing_frame come out. The sequence header's color wins over the
  container's.
- Exact and keyframe seeks in IVF, WebM, Matroska and raw AV1 land on shown key frames; 100 random exact seeks per container
  match decoding from the start.
- Broken data: `Skip` (the default) reports `Av1.CorruptFrame`, or `Av1.MissingReference` for a unit that needs frames from
  before the first key frame, and resumes at the next shown key frame; `Conceal` repeats the last good frame in between (mid-gray
  before the first); `Throw` throws.
- `VideoDecoderOptions.ApplyFilmGrain` turns film grain off.
- HDR: content light level and mastering display metadata OBUs (in the units, or in av1C's configOBUs) give `VideoFrame.Hdr`,
  equal to ffprobe's side data on an SVT-AV1 HDR10 clip; an ITU-T T.35 metadata OBU with HDR10+ gives `VideoFrame.Hdr10Plus`.
- Keyframes are units that start with a shown key frame (forward key frames are not); `Av1.KeyframeFlagMismatch` when a
  container disagrees. The sequence header comes from the track's av1C when a unit has none.
- IVF AV1 tracks get their bit depth, chroma format and av1C from the first sequence header; the Matroska writer builds av1C
  from the first packet for a track that has none.
- `Av1Packets`: `SplitFrames`, `MergeFrames` and `ExtractConfig` (av1C from a sequence header, equal to FFmpeg's on every clip).
- `CodecHeaders.Describe` for AV1: each OBU, the sequence header, metadata (content light level, mastering display, ITU-T T.35,
  scalability, timecode) and the start of each frame header, under the specification's names. `CodecHeaderReader` reads a
  track's packets in order and lists each frame header whole, as the decoder read it.

### Raw AV1

- `Av1ObuFormat` (.obu, low-overhead OBUs as aomdec and dav1d read them) and `Av1AnnexBFormat` (the specification's Annex B,
  as the conformance streams use), registered by default and detected from their first bytes, read and written. Frames are timed
  at a `FrameRate` you set (30 a second by default). Reading and writing back gives the same bytes; packets match ffprobe's,
  and aomdec and dav1d decode the files the writers make to libaom's frames.

### Progress, cancellation and streams

V1.3, API reviewed and accepted 2026-10-22 (all as recommended).

- `MediaFile.Remux` and `MediaFile.Transcode` take `IProgress<MediaProgress>? progress` and `CancellationToken
  cancellationToken` as their last parameters. Reports come once the output is open, then at most every 250 ms, then a final
  one with `IsFinal` and `Fraction` 1. A cancelled job throws `OperationCanceledException` within a packet, without finishing
  the output, and deletes a file it created. Without a handler and a token the jobs run as before.
- `MediaProgress`: position, duration, fraction (from the time, else the bytes read, else `null`; never backwards), frames,
  packets, bytes read and written, elapsed time and speed.
- `Stream` overloads of `Remux` and `Transcode` with the output container named and `leaveOpen`, to read from and write to
  cloud storage without a local copy. Non-seekable input works (except MP4 with moov at the end); Matroska, WebM, IVF and
  YUV4MPEG2 write to non-seekable output as they go, MP4 through a temporary file, and AVI refuses it.

V4.1, API reviewed and accepted 2026-10-22 (all as recommended): MP4 and QuickTime. Built on Egami's public ISO BMFF box
walker (Egami 1.1.0).

### MP4 and QuickTime

- `Mp4Format` (registered by default) reads .mp4, .m4v, .m4a and .mov files: moov before or after the media, 64-bit sizes and
  chunk offsets, compact sample sizes, composition offsets, several sample descriptions, and fragmented files (moof, traf,
  tfhd, tfdt, trun) read one fragment at a time. Packets, times, flags and bytes equal ffprobe's on the test files.
- Codecs: AV1 (av1C), VP9 and VP8 (vpcC), Motion JPEG (jpeg, mjpa, mp4v 0x6C), Opus (dOps), FLAC (dfLa), PCM (sowt, twos,
  lpcm, ipcm, fpcm), and mov_text map to their codec ids; H.264 and HEVC (`CodecIds.Avc`, `CodecIds.Hevc`), MPEG-4 Part 2, AAC
  and MP3 pass through with the setup Matroska stores; any other sample description passes through whole
  (`CodecIds.QuickTimeVideo`, `QuickTimeAudio`, `QuickTimeOther`).
- Edit lists are applied as FFmpeg shows them; `EncodedPacket.IsDiscardable` marks packets before the shown part, and readers
  drop their frames. `Mp4Format.IgnoreEditLists` turns this off.
- `VideoTrackInfo.Orientation` from the display matrix, and `VideoReaderOptions.AutoOrient` to turn frames upright.
- `MediaInfo.Timecode` from a timecode track; colr, pasp, fiel, clli, mdcv, SmDm and CoLL into the track info.
- Tags (iTunes items, QuickTime keys and udta text), cover art as attachments, and chapters from Nero chpl or a QuickTime chapter
  track.
- `MovTextSample`, `MovTextStyle` and `MovTextFace`: mov_text subtitles read and written with their style runs.
- Writing ISO MP4: half-second chunks interleaved by time, moov first by default (or last with `Mp4Format.MoovAtEnd`), edit
  lists, the display matrix, color and HDR boxes, each codec's config box, tags, cover art, and chapters both as Nero chpl
  and as a QuickTime chapter track. FFmpeg and MP4Box read the files without a warning they do not give for the originals.
- Seeking by sync samples in flat and fragmented files; exact seeks match decoding from the start.
- Broken files are read up to the damage, with `mp4-*` warnings; sample tables count against `MediaLimits.MaxIndexEntries`.
- AFL++ fuzz targets `mp4` (demux, seek, non-seekable) and `mp4mux` (read, write three ways, read back).

Egami.Video now lives in the Egami repository (it was inexin/Egami.Video), built and tested with the other packages; its
version and NuGet package are its own.

V3, API reviewed and accepted 2026-10-22: VP9 decode in all four profiles, equal to libvpx 1.14.1 on the test vectors (the
decoder is translated closely from libvpx, notice in THIRD-PARTY-NOTICES.md); WebM alpha; HDR10 and HDR10+ metadata
(`Hdr10PlusMetadata`, `VideoFrame.Hdr10Plus`); `VideoFrame.RenderSize`; color-managed `YuvVideoFrame.ToRaster`; SIMD kernels
and threads within 1.5x libvpx's decode time.

### VP9 decoding

- `Vp9Codec` (and `VideoCodecs.Vp9`), registered in `MediaContext.Codecs` by default: VP9 from WebM, Matroska and IVF in all four
  profiles, 8, 10 and 12 bit, 4:2:0, 4:2:2, 4:4:4 and RGB, with superframes, hidden frames, show-existing frames, intra-only
  frames, tiles, lossless coding, compound prediction and references of another size. Every frame of libvpx's VP9 test vectors
  equals libvpx 1.14.1's. Frames come out as `YuvRaster<byte>` at 8 bits and `YuvRaster<ushort>` above, at their own coded size.
  4:4:0 streams are reported (`Vp9.UnsupportedSubsampling`) and not decoded.
- WebM VP9 with alpha (AlphaMode 1): the second VP9 stream in each packet's addition 1 decodes into the frame's alpha plane, as
  for VP8, unless `VideoDecoderOptions.DecodeAlpha` is off.
- `CodecHeaders.Describe` lists VP9 header fields: the superframe index, each frame's uncompressed header and the compressed
  header's modes with probability updates as counts.
- Streams that change size come out frame by frame at each frame's coded size; `VideoFrame.RenderSize` reports VP9's
  render_size without scaling to it, as libvpx and FFmpeg do. Exact seeks land on the same frames as decoding from the start,
  over hidden and show-existing frames.
- Broken VP9 data follows `VideoReaderOptions.Errors`: `Throw` throws, `Skip` drops frames up to the next keyframe, and
  `Conceal` repeats the last good frame (mid-gray before the first). Diagnostics: `Vp9.CorruptFrame` (a broken frame or alpha
  frame), `Vp9.MissingReference` (an inter frame with no keyframe before it), `Vp9.UnsupportedSubsampling`,
  `Vp9.KeyframeFlagMismatch` (the container's keyframe flag disagrees with the frame; the frame wins) and
  `Vp9.CodecPrivateMismatch` (the track's CodecPrivate disagrees with the stream; the stream wins).

### Safety

- VP9 frame sizes are checked against `EgamiContext.Limits` (width, height, pixels, and the memory of the nine frame buffers a
  stream can hold) before anything is allocated. A stream holds at most nine frame buffers, eighteen with alpha.
- AFL++ fuzz targets `vp9` (files through VideoReader in each error mode) and `vp9raw` (packets, superframes and CodecPrivate
  straight into the decoder).

### Speed

- VP9 decoding uses SSE2, SSSE3 and AVX2 vectors for the sub-pixel filters, the inverse transforms and the loop filter, at 8 bits
  and above, with the same output. One thread decodes 8-bit 720p, 1080p and 2160p within 1.5 times libvpx 1.14.1's time.
- VP9 frames decode their tile columns in parallel and loop filter their superblock rows as a wavefront, on up to
  `EgamiContext.MaxParallelism` threads, with the same output at any thread count.

### Color and HDR

- VP9 frames carry their color code points (the bitstream's color space and range, or the container's Colour element when it
  says more) and the track's mastering display and light level metadata, on the frame and in the raster's metadata.
- `YuvVideoFrame.ToRaster<TPixel>(ColorProfile, ColorTransformOptions?)` converts a frame to another encoding through Egami's
  color pipeline, tone mapping PQ and HLG to SDR from the static HDR metadata.
- `Hdr10PlusMetadata` and `VideoFrame.Hdr10Plus`: HDR10+ dynamic metadata (SMPTE ST 2094-40) from WebM's BlockAdditional 4,
  read per frame and kept unchanged when remuxing.

### Containers

- WebM and Matroska VP9 tracks take their bit depth and subsampling from the CodecPrivate feature records; IVF VP9 tracks from
  the first keyframe.
- Writing Matroska or WebM joins VP9 hidden frames that arrive as packets of their own into a superframe with the next shown
  frame, as WebM players expect.

Built on the Egami with faster VP8 decoding; no API changes, and every frame is the same as before. Single-thread VP8 decode
through Egami.Video now takes 1.40 times libvpx 1.14.1's time on the 720p grain clip and 1.52 times on the 1080p one, down from
1.60–1.67; all-core decode takes 1.23–1.27 times. Egami's own decoder takes 1.43 times on both; Egami.Video's per-frame copy into
its frames adds the rest.

V2, API reviewed and accepted 2026-10-15: VP8 decode through Egami's Vp8StreamDecoder, equal to libvpx on the test vectors;
WebM alpha (packet additions, DecodeAlpha); IVF read and write; exact seek by default with SeekMode.Keyframe; CodecHeaders.Describe
for VP8 header fields; DecodeErrorMode (Throw, Skip, Conceal) with Skip the reader's default, replacing
VideoReaderOptions.SkipCorruptFrames. Single-thread VP8 decode is 1.6x libvpx's (accepted; an Egami step to speed it up follows).

First release (V1), API reviewed and accepted 2026-10-11: frame and packet model with bit depths to 12, alpha, packed
layouts, HDR and color carried end to end; AVI (with OpenDML), Matroska/WebM and YUV4MPEG2 read and write, and headerless raw
video; Motion JPEG and uncompressed video decode and encode; audio passthrough, keyframe seeking, tags, chapters and
attachments; PSNR, SSIM and framemd5-style hashes.

## Egami.Video.H264 1.0.0 (2026-10-25)

The first release: V7, H.264 decoding, in an opt-in package that ships at Egami.Video's version. API review questions decided 2026-10-23 (all as
recommended): the raw reader is named "H.264 Annex B", `FrameRate` stays nullable, and broken data reports `H264.CorruptFrame`.

- `H264Codec` and `WithH264()`: a managed H.264 decoder written from ITU-T H.264 for progressive Constrained Baseline, Main,
  High, High 10 and High 4:2:2 streams, 8 and 10 bit, 4:0:0, 4:2:0 and 4:2:2, and their Intra profiles: CAVLC and CABAC, B
  slices with spatial and temporal direct prediction, explicit and implicit weighted prediction, the 8x8 transform and scaling
  matrices, long-term references and memory management, and several slices per frame. Frames equal FFmpeg's decode on all 31
  corpus clips. Interlaced streams, 4:4:4, lossless, FMO, ASO, SP and SI slices and data partitions give
  `UnsupportedFormatException`.
- Decoding starts at the first IDR or recovery point; a broken slice reports `H264.CorruptFrame` and its macroblocks are
  concealed from the frame before (`Skip` and `Conceal`) or the frame is finished and the error thrown (`Throw`); a missing
  reference reports `H264.MissingReference`. Colour comes from the VUI, then the container, then BT.601 or BT.709 by size; HDR10
  mastering display and content light level SEI become `Hdr`, HDR10+ (T.35 user data SEI) `Hdr10Plus`.
- Slices of a frame decode in parallel and deblocking runs as a wavefront on `MaxParallelism` threads, with the same frames as
  one thread. Motion compensation, deblocking and the output copy use Vector128 with a scalar reference the tests compare.
- `H264Format`: raw Annex B streams (.h264, .264, .avc), read with a keyframe index for seeking, timed by the VUI frame rate,
  25 fps, or `FrameRate`.
- The CABAC initialisation values and CAVLC tables are transcribed from OpenH264 (BSD-2), see THIRD-PARTY-NOTICES.md.

## Egami.Video.Cli 1.0.0 (2026-10-25)

The first release of the `egami-video` command-line tool (Video V1.1), a .NET tool built on Egami.Video's public API that
carries Egami.Video's version. Command and tool review accepted 2026-10-23 (all as recommended). The subtitle commands
follow in 1.1.

### Package icon

- The package has its own icon on NuGet: a play mark and a prompt on a magenta tile.

### Commands

- `info`: container, duration, tracks, codecs, tags, chapters and attachments from the headers; `--all` adds packet and keyframe
  counts and bit rates, `--headers` the codec headers, `--packets` and `--frames` every packet and decoded frame. `--format`
  writes text, JSON (schema `egami-video-info-1.json`), CSV, XML with the JSON's fields, or JSON with ffprobe's field names.
  Track counts, packet counts and timestamps equal ffprobe's on the corpus.
- Stream copy, never decoding: `remux` (another container, chosen tracks, tags, chapters and attachments kept), `trim` (from the
  keyframe at or before `--from`, exactly to `--to`, reporting the shift), `concat`, `segment` (`--every`, `--at`),
  `timestamps` (`--shift`, `--rate`, `--fix`, `--start-at-zero`), `extract` (a track, attachments or cover art to their own
  files), `embed` (tracks from other files, attachments, cover art, track languages, names and defaults) and `metadata` (tags,
  chapters and track fields as JSON with schema `egami-video-metadata-1.json`, and loading them back).
- Frames: `frames` (every frame, `--every`, `--at`, `--keyframes`, `--count`, ranges; Motion JPEG frames to JPEG byte for byte),
  `encode` (images, image sequences or Y4M into Motion JPEG or uncompressed clips), `run` (egami's steps and `+` syntax on every
  frame, the same pixels as `egami run`), `thumbnail`, `scenes`, `sheet` (a contact sheet with times) and `animate` (GIF, WebP,
  APNG).
- Checks: `hash` (per frame or packet, framemd5's layout and hashes) and `compare` (PSNR and SSIM per plane, within 0.01 dB of
  ffmpeg's psnr filter; `--min-psnr`, `--min-ssim`).
- `audio`: a track to WAV, Wave64, FLAC, Ogg FLAC or Opus with resampling, remixing and sample format conversion, or the audio
  of a video file encoded again while its video is copied. `--codec opus` (the default for .opus and WebM outputs) encodes Opus
  with `--bitrate`; ffmpeg mode maps `-c:a libopus` and `-b:a` onto it.
- `formats`: the containers and codecs this build reads and writes.
- `ffmpeg` and `ffprobe`: a documented subset of their command lines, mapped onto the commands above; anything else stops with
  exit code 2 and names the option. `--explain` prints the native command.
- `mcp`: the commands as tools for AI assistants over the Model Context Protocol, inside the folders allowed, with progress
  notifications and cancellation.

### Conventions

- Tracks with `--track` (`v`, `a:1`, `s:eng`, a track number), `--no-audio` and `--no-subtitles`; times as seconds,
  `[HH:]MM:SS[.mmm]` or `#frame`.
- Globs, batches, output templates and `-` for standard input and output, read and written as they go.
- A live progress line on a terminal; `--progress <file|->` writes ffmpeg's `-progress` keys, or JSON lines with
  `--progress-format json`. Ctrl+C stops between packets, deletes the output it was writing and exits with 130.
- `egami video <command>` runs it from the `egami` tool.
- `scenes` uses Egami.Video's `SceneDetector` (V1.4): `--method adaptive|content|histogram` (adaptive by default), each
  method's own default `--threshold`, and `--min-gap` 0.6 s by default; `ffmpeg -vf select='gt(scene,X)'` maps to
  `--method content`.

### Smart cut (V5.6)

- `trim --smart` cuts on the exact frame, encoding again only the frames from `--from` up to the next keyframe; `trim
  --reencode` encodes the whole cut again. Both read a file, not standard input.
- `segment --scenes --exact` starts every part on its scene's first frame, by smart cut.
- `egami-video ffmpeg` maps a cut that does not copy the video (`ffmpeg -ss 5 -to 9 -i in.webm out.webm`) to `trim --smart`.
- `#n` frame numbers no longer count a VP8 hidden frame, which shares the time of the frame after it.
- `info` names MP1 tracks (`mp1`, MP1 (MPEG audio layer 1)) and gives them the `fltp` sample format, as MP2 and MP3 (V5.8 API
  review Q13).

## Egami 1.2.0 (2026-10-24)

The release train: Egami, Egami.Drawing, Egami.Fonts, Egami.Svg, Egami.Css, Egami.Heic, Egami.Cli and Egami.Cli.Host move
to 1.2.0 together. It adds API and removes none.

### AV1 encoder speed (Phase 2.9.11, stage A)

- `Av1StreamEncoder` decides each tile's superblock rows as a wavefront on up to `EgamiContext.MaxParallelism` threads, so one
  tile uses every core. The output is byte for byte the same at any thread count and without SIMD: rates come from a fixed CDF
  rule (intra frames start a row from the row above's CDFs after its second superblock and blend 3:1 with the above-right
  superblock's; inter frames cost every symbol at the frame's starting CDFs). Still pictures keep their rows in raster order,
  so still AVIF files are byte for byte as before.
- A motion pre-pass searches every reference for every 16x16 cell (quarter, half and full size, rows in parallel). The block
  search starts from its vectors and the vector of the block around it, searches only the references the pre-pass ranks best,
  and does not try a block whole whose cells move apart. Sub-sample refinement uses the decoder's SIMD filters and a pruned
  pattern; vector rates, reference vector stacks and coefficient rates are kept instead of costed again.
- `Av1FramePlan.Referenced` says whether later frames predict from a frame. One that is not is searched without transform size
  search, chroma from luma, inter-intra, overlapped and warped motion, filter choice and global motion.
- At effort 4, inter frames keep 64x64 blocks whole, try no 4x4 blocks and fewer intra modes. On the four derf clips (720p, 60
  frames) the BD-rate (PSNR-Y) is 5.2% higher than 1.1.0's, for 4 to 6 times the speed on one thread and 12 to 20 times on 24 at
  1080p. Encoded bytes of video and AVIF sequences change.

### AV1 encoder compression (Phase 2.9.11, stage B)

- `Av1FramePlan.Tune` chooses a frame's tools: `Av1Tune.Video` (the default) codes one quantizer for luma and chroma, no
  quantization matrices and no loop filter sharpness, without Variance Boost or SSIM-weighted multipliers, and weighs rate by
  the square of the DC quantizer step a little more for key frames and by `Av1FramePlan.Layer`, the frame's pyramid layer, more
  for frames fewer others predict from. `Av1Tune.Image` keeps the still-picture tools of libaom's tune IQ that AVIF uses.
  `Av1FramePlan.VarianceBoost` turns Variance Boost on for video frames too (off by default under `Video`).
- `Av1StreamEncoder.Analyze` runs a temporal dependency model over frames ahead in coding order (`Av1AnalysisFrame` names
  each frame's references): every 16x16 block's intra and inter cost from the motion pre-pass on the source, propagated back
  from the last frame, in a fixed order. `Av1FrameAnalysis.Importance` can set a group's base quantizer, and a plan's
  `Av1FramePlan.Analysis` gives a referenced layer-0 frame superblock quantizers (within nine steps of four) and the other
  frames block multipliers by how much of each block the frames after it reuse.
- Video reference frames search their deblocking levels in one pass over all 64 levels (each line's outcomes and the levels
  where they change, summed as differences), luma across vertical edges then horizontal ones, chroma for both; luma
  loop restoration with a closed-form Wiener filter per 256x256 unit, kept where it pays. Frames nothing predicts from try only
  the CDEF strengths of their nearest references.
- Effort 3 and 4 try 4x4 inter blocks again in the 16x16 cells the motion pre-pass predicts worst.
- Through Egami.Video's pyramid (720p derf clips, 60 frames, effort 4), BD-rate on PSNR-Y / SSIM against libaom 3.15.2
  `--good --cpu-used=6` falls from stage A's +26.7 % / +7.6 % (crowd_run), +31.9 % / -4.0 % (ducks_take_off), +34.5 % /
  +13.8 % (park_joy) and +131 % / -3.5 % (old_town_cross) to +7.9 % / +3.4 %, +12.4 % / -11.1 %, +13.8 % / +6.3 % and
  +25.7 % / -1.5 %. The output is the same at any thread count and without SIMD.
- Video and animated AVIF bytes change (animated AVIF codes its frames with the video tools and Variance Boost); still AVIF
  files are byte for byte as before.

### Chroma key

- `RasterOps.ChromaKey(color, similarity, blend)` keys out a green or blue screen by chroma: the distance between Rec. 709 Cb and
  Cr, leaving luma out, so lighter and darker patches of an unevenly lit screen key with it. `blend` ramps alpha back up for
  soft edges. `MakeTransparent` stays the RGB color key. As the `chroma-key` step in `egami run`.
- `RasterOps.Despill(DespillColor, mix, expand)` takes a screen's green or blue cast off edges and see-through pixels by holding
  that channel down to a limit from the other two. As the `despill` step.

### Command host

- A new package, Egami.Cli.Host: the command host of `egami` as source with internal types, so other command-line tools of the
  family (Egap's `egap`) build on the same exit codes, glob expansion, output templates, batches, folder policy and MCP server.
  It adds no public API and no assembly. `egami` now compiles it in and behaves as before.
- Exit code 130 (`ExitCodes.Cancelled`) for a run stopped with Ctrl+C, and progress from within one file for the MCP server's
  notifications, both for `egami-video`.

### Package icons

- Egami.Cli (`egami`) and Egami.Cli.Host have their own icons on NuGet: a prompt on an indigo tile, and a terminal window on a
  slate tile.

### Icons and cursors

- A 32-bit BMP entry that is wholly transparent is written with black colors, so Windows, which ignores an alpha channel that is
  0 everywhere and draws the colors through the AND mask, draws nothing.

### Text recognition (OCR)

- A new namespace, `Egami.Ocr`: one shape for every OCR engine, so code that needs text from an image works with whichever engine
  is plugged in. Egami ships no engine and links no native code. `IOcrEngine.RecognizeAsync` takes an `OcrRequest` (a
  `Raster<Rgba8>`, its resolution, languages and page index) and returns an `OcrResult`: lines of `OcrWord`s with text, an
  `OcrQuad` box (four corners, so turned and skewed words keep their shape), confidence and language, plus the page rotation the
  engine found. `OcrEngineInfo` gives an engine's languages, largest image and whether calls may overlap.
- `Hocr` and `Alto` read and write hOCR (as browsers read HTML, with `textangle` turns) and ALTO 1 to 4 (pixels, 1/10 mm and
  1/1200 inch, `HYP` hyphens), under `OcrReadOptions` limits and without fetching any DTD or file.
- `CommandOcrEngine` runs any OCR program that writes hOCR or ALTO, such as `tesseract {image} {output} -l {langs} hocr`, without a
  shell, with a timeout and its own temporary folder per run; failures throw `OcrEngineException`.
- Samples (not packed): Tesseract and Azure AI Document Intelligence in `samples/Ocr`, Windows OCR in `samples/OcrWindows`.

### Animated cursors

- Windows animated cursors (.ani) load: `AniFormat.Info` is registered in `EgamiContext.Default`. Load gives one animated raster
  with a frame per step of the `seq ` list, each with its rate as `Delay` and its hotspot in `IcoDetails`, at one size for all
  frames (the largest, or the smallest at least `MinimumSize`); LoadAll gives the animation at every size its frames hold, and
  Probe lists steps and sizes without decoding. `AniDetails` has the title, artist, default delay, stored frames, steps and
  sizes. Cursor, icon and raw-bitmap frames are read; damaged files load in lenient mode with `Ani.*` warnings.
- Animated cursors save too, with `AniWriterOptions`: every frame is a step, repeated frames are stored once with a `seq ` list,
  each stored frame is a cursor at the raster's size or at `Sizes` (`AniWriterOptions.CursorSizes` is 32 to 128), hotspots come
  from the options or each frame, delays are rounded to jiffies, and the title and artist go into the `INFO` list. With several
  sizes every entry has one encoding, 32-bit BMP while each starts within the frame's first 64 KiB and PNG otherwise (so
  `CursorSizes` are PNG), since Windows loads nothing past that and draws another size when BMP and PNG mix; an explicit BMP
  that cannot fit warns with `Save.AniTooLarge`. A GIF converts with `egami convert spinner.gif spinner.ani`.

### Planar YUV

- `ChromaFormat.Yuv411` (chroma at a quarter of the luma width, as NTSC DV stores it) and `ChromaFormat.Yuv410` (a quarter of
  the width and height). `YuvRaster` creates, wraps, crops and resizes them, and `ToRaster`, `CopyTo` and `FromRaster` convert them
  with every siting and the existing upsampling and downsampling options, within one level of the exact reference. Saving them as
  JPEG writes 4:2:2 or 4:2:0; saving as AVIF goes through RGB, and `AvifWriterOptions.Chroma` set to either chooses as if unset.

### VP8 video encoding

- `Vp8StreamEncoder` encodes VP8 video (RFC 6386) a frame at a time from 4:2:0 `YuvRaster` pictures: key frames through the lossy
  WebP encoder, inter frames with motion search against the last, golden and alternate references to quarter pixels, every vector
  mode (ZERO, NEAREST, NEAR, NEW and SPLIT in all four layouts) chosen by rate and distortion against the intra modes, and the
  mode, vector and coefficient probability updates that save bits. libvpx 1.14.1 decodes every test stream exactly as Egami does.
- `Vp8FramePlan` sets each frame's type, `Quality` or `Quantizer`, `Effort` (0 to 10), references and their refreshes and copies,
  sign biases, hidden frames, error resilience and token partitions; `Vp8References` and `Vp8ReferenceCopy` go with it.
  `Vp8EncodedFrame` returns the frame's data with its bits, quantizer, filter level, squared error and macroblock counts.
- At the default effort the frames are within a few percent of libvpx `--good --cpu-used=1` in BD-rate on natural clips (about
  6% larger on test patterns). Lossy WebP stills are unchanged, byte for byte.
- The encoder codes each frame's macroblock rows on `EgamiContext.MaxParallelism` threads with the same output on any number of
  threads, measures loop filter levels on its own reconstruction instead of decoding the frame for each, and gates the golden
  and alternate frame searches and the intra modes where they rarely win. At 1080p and the default effort it takes 0.5 to 1.0
  times libvpx `--good --cpu-used=1`'s time on one thread and 0.6 to 0.8 times on all cores (2.3 to 3.6 times faster than
  before on one thread); the efforts are retuned so that each step buys compression (split vectors from effort 1, 4 × 4 splits
  from 5, the trellis from 6).

### AV1 video encoding

- `Av1StreamEncoder` encodes AV1 video a frame at a time from `YuvRaster` pictures: key and intra-only frames with the AVIF intra
  encoder, and inter frames that predict each block from up to seven references with motion search to an eighth of a pixel from
  the reference vector stack, NEARESTMV, NEARMV, GLOBALMV and NEWMV, the compound pairs (averaged, distance-weighted, wedge and
  difference-weighted), skip mode, inter-intra, overlapped and locally warped motion and dual interpolation filters, chosen by
  rate and distortion against the intra modes as `Effort` allows. From Effort 7 each reference's global motion (translation,
  rotation and zoom, or affine) is estimated. Hidden frames are held for the next temporal unit and shown later with
  `ShowExisting`. libaom 3.15.2 and dav1d 1.5.4 decode every test stream exactly as Egami does, and the output is the same at one
  thread and at all cores.
- `Av1SequenceOptions` sets the stream's size, bit depth, chroma format, color, siting and level, or with `FromSequenceHeader`
  reproduces an existing sequence header byte for byte. `Av1FramePlan` sets each frame's kind, `Quality` or `QIndex`, `Effort`,
  reference slots, refreshes, hidden frames and order hints, error resilience, primary reference, superblock quantizers and screen
  content tools; `Av1References` goes with it. `Av1EncodedFrame` returns the temporal unit with its bits, quantizer, order hint and
  squared error.
- AVIF stills are unchanged, byte for byte.

### Animated AVIF

- A raster with several frames saves as an animated AVIF (avis): one AV1 stream in a color track with each frame's delay, the
  alpha, when any frame is transparent, in an auxiliary track, the loop count in the edit list, and the first frame as the primary
  item. avifdec decodes every frame exactly as Egami does.
- AVIF and HEIC image sequences now load their loop count from the edit list and the track duration (it was 0 or 1).

### AV1 decoding

- 8-bit AV1 decodes about 9 % faster on one thread: 8-bit frames keep their samples as bytes, and the motion filter, the
  loop filter's vertical edges and the warp read them with byte kernels. On 1080p and 720p clips decoding takes about 3.2
  and 3.4 times dav1d's time, from 3.5 and 3.7. Output is unchanged: every frame still equals libaom's.

## Egami.Fonts 1.2.0 (2026-10-24)

### Kashida

- `TextJustify.Kashida` justifies Arabic lines by lengthening joined words with tatweels (U+0640) where shaping marks a
  cluster safe for one: one point per word by the Arabic justification priorities, whole tatweel glyphs of the run's font
  spread over the words up to `ParagraphStyle.Kashida` (`KashidaLevel.Low`, `Medium` or `High`: 1, 2 or 4 per word), and word
  separators take what is left. Vertical lines, scripts that do not join and fonts without a tatweel justify at spaces.
- `GlyphFlags.SafeToInsertTatweel`, produced when `ShapingOptions.ProduceSafeToInsertTatweel` or
  `RunProperties.ProduceSafeToInsertTatweel` is set, marks the clusters a tatweel can go before without changing the
  shaping around it, as HarfBuzz's flag of that name does.

## Egami.Drawing 1.2.0 (2026-10-24)

### Knockout groups

- A layer inside a knockout layer now knocks out as one of its calls, on `RasterCanvas` and `InkCanvas` alike: it composites
  with what the knockout layer started as and replaces what is under it wherever it drew, even where it is translucent, as
  PDF's knockout groups require. A non-isolated layer inside one also starts from that first content. Before, such a layer
  merged over the earlier calls, so they showed through it, and a non-isolated one blended with them.

### Ink drawing

- An image drawn on an `InkCanvas` with overprint off now knocks out every plate it covers, as a solid fill does. Before, the
  plates the image had no ink for (spot plates under an RGB photo, or under an ink image of process plates only) kept what
  was below where the image was opaque, so a spot showed through.

### Kashida

- Tatweels that kashida justification inserts are drawn in a marked-content span with an empty `ActualText`, so text
  extracted from the drawing has none.

## Egami.Svg, Egami.Css, Egami.Heic and Egami.Cli 1.2.0 (2026-10-24)

- No changes of their own beyond Egami 1.2.0: they move to 1.2.0 with the release train. Egami.Heic depends on exactly
  Egami 1.2.0. Egami.Cli gains the `chroma-key` and `despill` steps, reads and writes animated cursors, and compiles in
  Egami.Cli.Host (see Egami 1.2.0).

## Egami.Cli 1.1.0 (2026-10-22)

A new package: the `egami` command-line tool, a .NET tool built on Egami's public API (Roadmap 2.0). It carries its own copy of
Egami, so it shares the Egami release train's version and releases with it. The command review froze its names and options
before this first release. The `cli-native` workflow builds it as a native program for win-x64, linux-x64 and osx-arm64,
which needs no .NET runtime.

### Commands

- `info` (summary, `--all`, `--json` with schema 1), `formats` (what egami reads and writes, and each format's writer settings).
- `convert`, `resize` (the size syntax `W`, `xH`, `WxH`, `P%` with `!`, `^`, `>` and `<`, and `--fit contain|cover|fill|pad`),
  `thumbnail` (upright, shrunk, sRGB, metadata left out), `crop`, `rotate`, `flip` (a direction is required) and `auto-orient`, the last three
  lossless on JPEG.
- `compare` (MAE, MSE, RMSE, PSNR, SSIM, DSSIM, peak and AE, `--threshold`, `--diff`, exit code 1 on a difference) and `stats`.
- `frames split` and `frames join` for GIF, APNG and WebP animations, with their delays.
- `metadata show`, `strip` (lossless for JPEG) and `copy`, which write a lossy format again only with `--reencode`; `color` for ICC conversion and HDR tone mapping.
- `text` (captions and watermarks with the paragraph layout, any font, a bundled default, `--font-size`) and `overlay` (any image, SVG
  included, by anchor, with opacity and blend mode); `montage` contact sheets.

### Pipelines and batches

- `run` chains any steps separated by `+`; every public `RasterOps` method is a step, generated at build time from the
  library, and `save` may come more than once. `--dry-run` prints the plan.
- JSON workflow files with a published schema, `run --workflow` and `run --save-workflow`.
- Every command takes many inputs, with egami's own glob expansion (`*`, `?`, `**`), `--recursive`, output templates (`{name}`,
  `{ext}`, `{dir}`, `{index}`, `{format}`), `--jobs`, `--fail-fast`, and `--in-place` to allow replacing an input.
- Writer settings: `--quality`, `--lossless`, `--effort`, `--bit-depth`, `--strip` (keeps the color profile), and `--set fmt.key=value` for every
  `WriterOptions` property, generated from the library.
- Exit codes 0 to 3, diagnostics on standard error (`-v`, `-vv`, `-q`), safety limits with `--limit` and `EGAMI_LIMITS`.
- `egami mcp` serves every command as a tool to AI assistants over the Model Context Protocol (Roadmap 2.0.1), with the official
  C# SDK (ModelContextProtocol.Core): one tool per command with the command's options and help text, `run` taking a workflow
  object, JSON results with the exit code and the files written, an optional PNG preview of the result, progress and
  cancellation for batches, and a cap of 1,000 inputs per call (`--max-inputs`). Tools read and write only inside the folders the
  assistant opened and those given with `--allow` (the working folder when there are neither), following links, and never
  replace an input without `in_place`. The package is also listed as an MCP server on NuGet, with its `server.json`.
- `egami <name>` runs an `egami-<name>` program from the PATH, so other families' tools join in; `egami formats` names
  `egami-heic` for HEIC, which the tool leaves out.
## Egami.Barcodes 1.0.1 (2026-10-29)

### Package icon

- The package has its own icon on NuGet: a graphite tile with barcode bars, in `branding/` with the other package icons.

### Faster reading

- Reading takes about 0.9 times zxing-cpp 3.1.1's time on one thread over the 817 ZXing test images, each read for its own symbology (3.1 times before), with
  the same symbols read or more. Linear barcodes, PDF417 and QR codes are within 1.5 times zxing-cpp's time; Aztec and Data
  Matrix within about 1.8 times.
- The inverted pass reuses the first pass's thresholds with dark and light swapped, the linear scan reads light-on-dark bars
  from the same scan lines, and inside a symbol the first pass found the inverted pass looks for no other.
- The thresholds, run cutting and Reed-Solomon decoding work on several pixels or values at a time; QR, Data Matrix and
  Aztec check a grid's fixed patterns (timing patterns, the L and clock tracks, the mode message) before sampling and
  decoding it.
- PDF417 rows are read every three quarters of a module instead of every pixel.

### Reading

- From effort 5 the linear scan also reads rows through the local threshold, which keeps bars under glare apart (from effort 6
  before), and scans 29 lines instead of 25, including effort 0 to 2's lines. EAN-13 photos with glare read 16 of 22 ZXing
  test images (11 before).
- QR looks for finder patterns again with more slack when it finds fewer than three, and tries every alignment pattern
  near the expected place, nearest first, then the nearest one nudged by quarter modules, so
  strongly tilted and curled symbols read (ZXing qrcode-3 39 of 42, 37 before; qrcode-4 38 of 48, 35 before).
- PDF417 cut off before its start pattern reads from the stop pattern, using the right row indicators (ZXing pdf417-3 19 of
  19, 16 before).

### Faster writing

- `Barcode.Code128` takes about 0.6 times ZXing.Net 0.16.10's time (1.6 times before): the code set search runs on the
  stack, and the symbol characters and bars are built without lists or copies. Code 128 and Code 39 no longer copy
  text without control characters for the human-readable text.

## Egami.Barcodes 1.0.0 (2026-10-19)

A new package that writes and reads barcodes, drawn through Egami.Drawing.

### Documentation

- A guide to reading barcodes (options, camera frames, GS1 data, what reads well, speed) and cookbook recipes for camera
  frames, pages of barcodes, GS1 labels and SVG output.

### API review changes (breaking against the previews)

- `BarcodeFormat` is a `[Flags]` enum (`Qr = 1` to `UpcE = 1024`, with `None`, `Linear`, `Matrix` and `All`), and
  `BarcodeReaderOptions.Formats` takes it; `BarcodeFormats` is gone. `Barcode.Format` and `BarcodeResult.Format` hold one flag.
- `Barcode.Gs1_128` is now `Barcode.Gs1Code128`.
- `BarcodeResult.AddOn` holds an EAN or UPC add-on; `Text` has the main digits only.
- `BarcodeReader.ReadBarcodes` and `ReadBarcode` also take an 8-bit luminance buffer with its width, height and stride, read in
  place.

### Modules and error correction

- `BarcodeModules` holds a symbol's modules: a grid of dark and light modules for 2D codes, or bar and space widths for linear
  codes. `BarcodeModules.Create` and `CreateLinear` make one from modules you already have.
- Reed-Solomon error correction for every symbology the package will write and read: QR, Data Matrix, PDF417 and Aztec, with
  errors and erasures corrected together.

### Reading

- `ReadBarcodes` and `ReadBarcode` read barcodes from a raster of any pixel type, with `BarcodeReaderOptions` for formats,
  effort, inverted symbols, a region and rendered (pure) barcodes. Each `BarcodeResult` has the format, text, bytes,
  corners, ECI, GS1 element strings and the codewords error correction restored.
- Linear barcodes are found in photos along rows, columns and (from effort 7) diagonals, read both ways with sub-pixel edges
  and two thresholds per line; two lines must agree.
- QR Codes are found by their finder patterns at any rotation and in perspective, corrected by the alignment pattern, several
  per image.
- Data Matrix symbols are found by their L finder and clock tracks, square and rectangular (DMRE too), at any rotation
  and in perspective, several per image.
- PDF417 symbols are found by their start and stop patterns at any rotation and in perspective, compact ones too.
- Aztec Codes are found by their bullseye at any rotation and in perspective: compact, full-range (with the reference grid)
  and runes.
- Read rates on the ZXing blackbox photos at or above zxing-cpp's for most sets, with no false positives; ink spread,
  glare and one-pixel bars handled (Code 128 and EAN edge distances, gray-level PDF417 rows, extra scan lines).
- Many symbols per image, each once and in reading order; inverted and mirrored symbols; large images searched on
  several threads with the same results at any thread count.
- The decoders read every symbology the package writes: QR (mirrored too), Data Matrix (DMRE and 144 x 144 too), PDF417
  (compact too), Aztec (runes too), Code 128 and GS1-128, Code 39 (Full ASCII too), ITF, EAN, UPC and their add-ons.

### QR Code

- `Barcode.Qr` writes QR Codes from text, bytes or GS1 element strings, versions 1 to 40, with the fewest bits over numeric,
  alphanumeric, byte and Kanji segments, and ECI 26 (UTF-8) for text outside ISO 8859-1 and Shift JIS.
- Level M by default, raised to Q or H while the symbol keeps its size; `QrOptions` fixes the level, version or mask.

### Data Matrix

- `Barcode.DataMatrix` writes Data Matrix ECC 200 from text, bytes or GS1 element strings, switching between its six
  encodation modes for the fewest codewords. Square by default; rectangular and DMRE sizes on request
  (`DataMatrixOptions`).

### PDF417

- `Barcode.Pdf417` writes PDF417 and compact PDF417 from text or bytes, with text, numeric and byte compaction, the error
  level from the standard's table and columns for about 3:1; `Pdf417Options` sets columns, level and the compact form.

### Aztec Code

- `Barcode.Aztec` writes compact and full-range Aztec Code from text or bytes, with the fewest bits over its modes and Binary
  Shift and at least 23 % error correction by default (`AztecOptions`); `Barcode.AztecRune` writes Aztec Runes.

### Code 128 and GS1

- `Barcode.Code128` writes Code 128 with the shortest mix of code sets A, B and C.
- `Gs1.Parse` and `Gs1.TryParse` read GS1 element strings such as `(01)09501101530003(17)261231` and check each against the
  GS1 General Specifications (AI, characters, lengths, check digits, dates and times), with messages that say what is wrong.
- `Barcode.Gs1Code128` writes GS1-128, with FNC1 separators only where the AIs need them.

### Code 39 and ITF

- `Barcode.Code39` writes Code 39, with Full ASCII when the text needs it and an optional mod 43 check character.
- `Barcode.Itf` writes Interleaved 2 of 5, and `Barcode.Itf14` writes ITF-14 with its check digit added or checked and bearer
  bars around it.

### EAN and UPC

- `Barcode.Ean13`, `Ean8`, `UpcA` and `UpcE` add the check digit when it is left out and check it when it is given.
  `Barcode.UpcE` also compresses a UPC-A number. `EanUpcOptions.AddOn` adds an EAN-2 or EAN-5 add-on.
- With a font, the digits go between the guard bars, which reach into the text line, and an add-on's digits above it.

### Drawing

- `Barcode` is one symbol: format, modules, the quiet zone of its standard and its human-readable text.
  `Barcode.FromModules` makes one from modules you already have, and `Barcode.Create` makes one of a format chosen at run
  time.
- `DrawBarcode` draws a barcode on any canvas as one path, fitted into a rectangle or at a module size. On raster canvases with
  no rotation or skew, modules snap to whole pixels.
- `ToPath` returns the symbol as one path, and `ToRaster` renders it to a `Raster<Gray8>` with whole-pixel modules.
- `BarcodeDrawOptions` turns the quiet zone off, sets a bar width reduction for ink spread, and gives the font for the
  human-readable text, which is drawn only when a font is given.

## Egami.Heic 1.1.0 (2026-10-22)

### HEIC package

- New opt-in package for HEIC, the HEVC-coded HEIF files phones save photos in. `WithHeic()` registers it in a context; nothing
  registers it on its own, because HEVC is covered by patents (the package's readme and XML docs carry the notice).
- `Raster.Load` and `YuvRaster.Load` read still HEIC images: grids (their tiles decoded in parallel), overlays, alpha, the clean
  aperture, `irot` and `imir` as the orientation, ICC profiles, Exif and XMP, `ReaderOptions.Region` (only the tiles it touches
  are decoded) and streaming rows, under the rules AVIF follows.
- RGB is converted as libheif's heif-dec converts it. Every phone photo and HEVC-coded file of the test corpus equals heif-dec's
  output sample for sample, except a clean aperture at half-sample offsets and one file where heif-dec's HEVC decoder departs
  from HM, the reference.
- An iPhone photo loads in about the time heif-dec takes on one thread, and well under half of it on all threads.

### Gain maps, items and sequences

- iPhone HDR photos: Apple's HDRGainMap auxiliary image and ISO 21496-1 tone-map items load into `RasterMetadata.GainMap`, and
  `ReaderOptions.Hdr` renders them as HDR. Apple's map loads with the same samples as heif-dec's auxiliary image output.
- `HeicDetails` (core) describes a file: brands, HEVC profile, color, grid, and `Items`, every item with its `HeicItemRole`.
  `HeicImage.ReadItem` reads thumbnails, depth maps and mattes on their own.
- Image sequences whose frames are all intra load every frame; others give their still image or first frame.

### HEVC decoder

- A managed HEVC decoder for intra pictures: Main, Main 10, Main Still Picture and the 4:0:0 to 4:4:4 range extensions up to 12
  bits, with tiles, wavefronts, dependent slices, PCM, lossless coding and scaling lists. The intra pictures of the HEVC
  conformance streams in those profiles, and every HEIC test image, decode bit-exact to HM 18.0, the reference decoder.
- Single-threaded it decodes an iPhone photo in about 1.3 times the time of libde265. Tiles, wavefront rows and the loop
  filters run on several threads, with the same output at any thread count.
- Ships at Egami's version and depends on exactly that version of Egami.

## Egami 1.1.0 (2026-10-22)

### AV1 video

API reviewed and accepted 2026-10-22 (all as recommended). Decoding runs at about 3.7 times dav1d's time on one thread.

- `Av1StreamDecoder` (in `Egami.Formats.Av1`) decodes AV1 video a temporal unit at a time: key, inter, intra-only and switch
  frames with every inter tool of the Main, High and Professional profiles, 8 to 12 bits, 4:0:0 to 4:4:4, film grain, scaled
  references, superres and scalable streams (operating point and layer options). Every frame equals libaom's on libaom's test
  vectors and on clips for each tool. `Av1DecoderOptions`, `Av1FrameInfo` and `Av1FrameKind` go with it. Egami.Video uses it for
  AV1 in WebM, Matroska, MP4 and IVF.
- Animated AVIF: `Raster.Load` gives every frame of an image sequence, inter frames included, with each frame's duration, the
  loop count and the alpha track; `Avif.SequenceFirstFrame` is no longer reported. Every frame equals avifdec's.

### ISO BMFF boxes

- `IsoBoxReader`, `IsoBox` and `FourCC` (in `Egami.Formats.Iso`) walk the boxes of MP4, QuickTime, HEIF and AVIF files from
  bytes in memory, one level at a time, with every size checked; `IsoBoxReader.ReadHeader` reads box headers from a stream,
  so a large file's media data can be skipped. This is the walker Egami's AVIF and HEIC readers use, now public for
  Egami.Video's MP4 reader and your own tools. API reviewed and accepted 2026-10-22 (all as recommended).

### HEIC detection

- HEIC files (HEIF with HEVC-coded images, as iPhones and most Android phones save photos) are recognized by their brands.
  `Raster.Probe` reads their container (size after the clean aperture, pixel type by bit depth, alpha, orientation), and
  `Raster.Load` throws an `UnsupportedFormatException` that names the Egami.Heic package. Core Egami holds no HEVC code.
- `HeicDetails`, `HeicItem` and `HeicItemRole` describe a HEIC file's brands, HEVC profile, color, grid and items; Egami.Heic
  fills them when it loads.
- `AvifImage.ReadItem` gives an item's own rotation and mirroring (irot, imir) as its orientation, as `HeicImage.ReadItem` does.

### AVIF writing

- `Save` writes AVIF, coded by Egami's own managed AV1 intra encoder: lossy on avifenc's quality scale (`AvifWriterOptions.Quality`,
  default 60), or lossless as 4:4:4 RGB with the identity matrix (`Lossless`); 8, 10 and 12 bits; 4:2:0, 4:2:2, 4:4:4 and 4:0:0;
  transparency as an alpha item (`AlphaQuality`). Files decode in dav1d and libavif to the same pixels as in Egami.
- `AvifDetails.Lossless` says whether a file's image is coded losslessly, so saving it again writes lossless.
- `AvifWriterOptions.Effort` (0 to 10, default 4) trades time for size, like avifenc's speed. The encoder searches partitions,
  modes and transforms by rate and distortion, quantizes with a trellis, varies the quantizer by superblock as libaom's tune IQ
  does, and picks the loop filters.
- Screen content (text, user interfaces, graphics) is detected and coded with palettes and intra block copy.
- From effort 5, 8-bit 4:2:0 images are converted with sharp RGB to YUV.
- `YuvRaster.Save` writes AVIF from the planes as they are, at 8, 10 or 12 bits, with their matrix, range and chroma siting.
- AVIF files keep EXIF and XMP, the orientation (irot and imir), the ICC profile when the colors need one, HDR luminances
  (clli and mdcv) and gain maps (tmap), which libavif reads and applies.
- Images larger than 8192 x 4352 are written as grids of equal cells (`AvifWriterOptions.GridTileSize` sets the cells); tiles
  and cells are coded in parallel, with the same file at any thread count.

### Faster lossless WebP

- Lossless WebP decodes about 2.4 times faster: a 2048 × 1536 photo in 41 ms instead of 100 ms, against libwebp's 53 ms
  through SkiaSharp, and a 1920 × 1080 screenshot in 2.2 ms instead of 7.2 ms (libwebp 4.8 ms), on one thread. Alpha in
  lossy files, which is coded the same way, gains too.
- The fastest lossless encode (`Effort = 0`) is about 2.3 times faster on screen content: the screenshot in 15 ms instead
  of 35 ms, as fast as libwebp at its defaults, with a 27% smaller file. Higher efforts, and photos at effort 0, gain up to 20%.
  Files are byte for byte the same as before at every effort.

### Faster lossy WebP encoding

- Lossy WebP encodes about 1.5 times faster at the default effort: a 1920 × 1080 screenshot in 190 ms instead of 289 ms on
  one thread, and photos gain as much. Efforts 0 to 5 are 15% to 40% faster, effort 6 about 15%. The 4 × 4 mode search tries
  two modes at once with AVX2, the rate of a mode is only worked out when its distortion leaves it a chance, and the token
  costs and bits are computed with fewer branches. Files are byte for byte the same as before at every effort, with or
  without AVX2.

### Package links

- Every package's NuGet page now links to the documentation at [inexin.github.io/Egami](https://inexin.github.io/Egami/) as its
  project website, and its readme links to the guides there instead of the Markdown sources on GitHub.

## Egami.Fonts 1.1.0 (2026-10-22)

### Speed
- `Paragraph.Create` allocates about a third less for short text: a face's color formats are worked out once, glyph buffers
  are sized to their run, and the GSUB matcher keeps no unused scratch array.

## Egami.Drawing, Egami.Svg and Egami.Css 1.1.0 (2026-10-22)

- No changes of their own. From 1.1.0, Egami, Egami.Drawing, Egami.Fonts, Egami.Svg, Egami.Css, Egami.Heic and Egami.Cli share
  one version and release together, so these three move to 1.1.0 with Egami.

## Egami.Fonts.Substitutes 1.0.0 (2026-10-18)

A new opt-in package with open fonts that stand in for the fonts documents name most, so text keeps its line breaks on
machines that lack them. It replaces Egap.Fonts 1.0.0, which held the same fonts in the Egap repository:
`Egap.Fonts.StandardFonts` is now `Egami.Fonts.Substitutes.SubstituteFonts`, with the same members.

- Liberation Sans, Serif and Mono for Helvetica, Arial, Times, Times New Roman, Courier and Courier New, Carlito for Calibri
  and Caladea for Cambria, each in four styles, under the SIL Open Font License 1.1.
- `SubstituteFonts.Find` finds a face by family name or common alias in the nearest style; `SubstituteFonts.Collection` holds
  all twenty as a `FontCollection`, for text layout, Egami.Metafiles and Egami.Svg.

## Egami 1.0.0 (2026-10-18)

The first public release.

### Formats

- PNG and APNG: every color type and bit depth, interlaced, transparency, text, EXIF, XMP, ICC; writing with adaptive filtering,
  built palettes and changed-rectangle animation.
- JPEG: baseline and progressive, any subsampling, gray, CMYK and YCCK, scaled decode, pixels identical to libjpeg-turbo;
  writing at quality 1 to 100 with optimized Huffman tables, EXIF, XMP and ICC.
- GIF: every disposal, interlaced, transparency, loop count; writing with exact or quantized palettes (Wu's quantizer,
  Floyd–Steinberg or ordered dithering) and frame optimization.
- BMP: every Windows and OS/2 2.x header, 1 to 32 bits, RLE4, RLE8, RLE24, bit fields, embedded PNG and JPEG; writing 24 and
  32-bit and 1, 2, 4 and 8-bit palettes.
- TGA: color-mapped, true-color and gray, raw and RLE, all origins, the TGA 2.0 footer and extension area.
- QOI: the whole format, with output byte-identical to the reference encoder.
- PBM, PGM, PPM and PAM: plain and binary, any maxval.

### Operations

Resize, fit and cover with six filters, in encoded or linear light; crop, pad, flip, rotate, auto-orient; brightness, contrast,
saturation, hue, sepia, grayscale, invert, opacity and color matrices; Gaussian and box blur, unsharp mask and any convolution;
source-over drawing of whole images or areas. Chains are planned before they run and run in parallel bands of rows.

### Core

- Nine pixel types, and outside pixel types through `IPixelType<TSelf>`.
- Editable frames for animations; per-frame delays and loop counts.
- Typed EXIF reading and editing; XMP, ICC, text and resolution kept through edits and saves.
- Safety limits checked before any allocation; lenient or strict recovery from damaged files.
- Pooled pixel memory with live usage counts and opt-in leak tracking.
- Custom operations and formats through public interfaces, including animated formats.

### Diagnostics

- `EgamiContext.Diagnostics` takes an `Action<EgamiDiagnostic>` that receives Egami's warnings and notable decisions, so one line
  sends them to `ILogger`, Serilog or the console; Egami takes no logging dependency. Off by default and free: with no handler
  nothing is built, and a load or save allocates exactly what it would without diagnostics.
- Each `EgamiDiagnostic` has a level (`Warning`, `Info`, `Debug`; `EgamiContext.DiagnosticLevel` sets the lowest delivered), a
  source, a stable id such as `Png.ChecksumMismatch`, a message, and the byte offset and frame when known. Every id is listed in
  the diagnostics article.
- `RasterMetadata.Warnings` is an `IReadOnlyList<EgamiDiagnostic>`: every problem a lenient read recovered from, with its id. One
  id is kept at most 10 times per call, then counted; the handler gets the same list as each call ends.
- Saves report what they lose without being asked (alpha, depth, CMYK inks, frames, metadata the format cannot hold), and Info
  and Debug events say what Egami chose: the format detected, a scaled decode, conversion on load, writer settings, parallel
  bands, chain planning.
- `EgamiContext.StartDiagnostics()` and `EgamiInput.Diagnostics` let format plug-ins and other libraries report through the same
  handler, filter and cap; `EgamiInput.Warn` takes an id.

### Package icons

- Every package has its own icon on NuGet, and the docs site has the Egami logo and favicon. The icons, logos and favicons
  are in `branding/`.

### CCITT fax encoding

- `CcittFax.Encode` writes packed bi-level rows as Group 4 (ITU-T T.6) or one-dimensional Group 3 (T.4) with PDF's
  CCITTFaxDecode parameters, the inverse of `CcittFax.Decode`, so a PDF optimizer can store scans as G4. It is the encoder
  TIFF's compressions 3 and 4 already used; `Decode` gives the rows back bit for bit.

### Faster blur, shadow, lighting and emboss on 8-bit images

- `Blur(σ, …, BlurMethod.Fast)` and `Blur` above σ 100 on 8-bit images (Rgba8, Bgra8, Rgb8, Gray8 and the rest of the
  whole-byte types) run each axis as one streaming sweep, rows in vector lanes, in encoded or linear light: 1.4 to 2.5 times
  faster at one thread (a 4000 × 3000 photo at σ 20 in about 105 ms, at σ 60 about 120 ms). Results move by at most one level
  from 1.x; they are still the same at any thread count.
- `DropShadow` reads alpha from its byte and blurs its alpha plane the same way: σ 10 on a 1000 × 1000 logo in 10 ms at one
  thread, down from 48.
- `Lighting` takes the spot cone and specular shine from a power table and writes Rgba8 and Bgra8 bytes directly: on a
  2000 × 2000 logo a distant light takes 15 ms (was 27) and a specular spot 38 ms (was 70), within a level of before.
- `Emboss` reads and writes Rgba8 and Bgra8 bytes directly, twice as fast with the same pixels.

### FOGRA39 print profile

- `ColorProfile.Fogra39` is a built-in CMYK profile for offset printing on coated paper (FOGRA39L, ISO 12647-2, built for
  a 300% ink limit), so RGB to CMYK and back works without finding an .icc file. It is colord's free profile, built by
  ArgyllCMS from Fogra's data, shipped unchanged from CTAN (121 KB in Egami.dll, read on first use); `ToIcc` gives its bytes
  for embedding. Conversions through it match Little CMS 2 within 0.03% of ink and 0.01 in L*a*b*. CMYK files without a
  profile still convert by the plain formula.

### Printing with inks

- Inks: `Colorant` (process, spot or technical, with an `InkAppearance` in CMYK, sRGB or Lab for where it cannot be printed),
  `InkColor` (PDF's DeviceCMYK, Separation and DeviceN: `Cmyk`, `Spot`, `Mix`) and `InkSet` (a profile's process inks plus
  spots, at most 64; `FromProfile`, `WithSpot`, `WithDisabled`).
- n-colour ICC profiles (2CLR to FCLR) read as `ColorModel.NColor`, with `ChannelCount` and `ColorantNames`;
  `ColorTransform.Apply(ReadOnlySpan<float>, Span<float>)` converts to and from any channel count. Conversions match Little
  CMS 2.19 within 0.4 ΔE2000, its black point rules included.
- `InkRaster`: a page as 8 or 16-bit plates plus alpha (`InkPlate`, each also a gray raster over the same memory), saved and
  loaded as one separated TIFF with InkNames (`InkTiffOptions`); libtiff's tools read the files.
- `InkRaster.Proof` shows the plates on screen (spots add their CMYK equivalent to the process inks, as Ghostscript's and
  MuPDF's overprint simulation; within 1.1 ΔE2000 of Ghostscript's), optionally with the paper's tone (`ProofOptions`);
  `MeasureCoverage` gives the largest total ink, where it is, the share over a limit and each plate's coverage (`InkCoverage`).
- Fixed: a TIFF with an empty Deflate strip threw instead of loading the strip as empty.

### AVIF

- `AvifFormat` reads AVIF (AV1 Image File Format over HEIF) stills, registered by default. The AV1 decoder, written from the
  specification with libaom and dav1d as references, covers every intra coding tool, the loop filter, CDEF, loop restoration,
  superres and film grain at 8, 10 and 12 bits and every chroma format; its output is bit-exact against dav1d on libaom's and
  dav1d's test streams, the Argon conformance suite and the corpus.
- `Raster.Load` converts to RGB as libavif does (equal to avifdec sample for sample) in the natural pixel type: `Rgb8` or
  `Rgba8` for 8-bit files, `Rgb16` or `Rgba16` for 10 and 12 bits, gray types for monochrome. Alpha items (straight or
  premultiplied, which loads straight), grids (alpha grids and per-cell alpha included) and overlays (iovl) are supported;
  the clean aperture is cropped, and `irot` and `imir` become the orientation.
- `YuvRaster.Load` gives the decoded planes. ICC, CICP, HDR metadata (clli, mdcv), Exif and XMP are read; `AvifDetails`
  describes the AV1 configuration, color, alpha, grid and brands, and `AvifFilmGrain` the grain parameters.
  `AvifReaderOptions.FilmGrain` false loads the image without its grain.
- Tiles and the in-loop filters run on up to `MaxParallelism` threads with the same output at every thread count; rows stream,
  and `ReaderOptions.Region` decodes only the grid cells it touches. On all cores Load is faster than libavif with dav1d on
  large photos; on one thread it is about 2 to 3.5 times slower, which a later release works on.
- Gain maps (tmap items) load into `RasterMetadata.GainMap`, and `ReaderOptions.Hdr` renders the other rendition (from an SDR
  or an HDR base) within 2.9.1's tolerance of libavif's.
- `AvifDetails.Items` lists every item with its role (`AvifItem`, `AvifItemRole`), and `AvifImage.ReadItem` decodes thumbnails,
  depth maps and other auxiliary images on their own.
- Image sequences (avis) load every frame as an animation when all are key frames, else the first frame; layered images load
  their base layer. The rest of both waits for inter frames.

### JPEG XL

- `JxlFormat` reads JPEG XL (ISO/IEC 18181) in the box format or as a bare codestream, at Level 5 and 10, registered by
  default. Lossless Modular files (every predictor, the self-correcting one included, RCT, palette and delta palette,
  squeeze, 1 to 31-bit and float samples) decode bit for bit as djxl (libjxl 0.12.0) decodes them; lossy VarDCT files
  (every transform from DCT2x2 to DCT256x256, AFV, Gaborish, the edge-preserving filter, LF frames, upsampling, patches,
  splines and noise) within one 8-bit level of djxl, and every 18181-3 conformance file within its thresholds.
- Lossy color comes out in the file's own color space: enumerated spaces as djxl gives them, ICC profiles through Egami's
  color pipeline (where djxl gives linear sRGB), PQ and HLG kept with intensity_target as `HdrMetadata.MaxContentLightLevel`;
  the space is recorded on the raster. `JxlReaderOptions.LinearOutput` gives linear light in float instead. Pixel types come
  from the declared bit depth.
- Animations load through `Raster.LoadAll` as their blended frames with delays and loop count; `JxlImage.ReadLayers` gives
  the frames before blending (`JxlLayer`, `JxlLayerBlend`), `JxlImage.ReadPreview` the preview, and
  `JxlReaderOptions.MaxDownscale` 8 a lossy still's LF image alone (1:8, much faster).
- Alpha loads straight, CMYK as `Cmyk8` or `Cmyk16`, spot colors are mixed in (`JxlReaderOptions.RenderSpotColors` turns
  that off); `JxlDetails.ExtraChannels` lists every channel (`JxlExtraChannel`, `JxlExtraChannelKind`) and
  `JxlImage.ReadExtraChannel` reads one alone.
- Recompressed JPEGs load as pixels, and `JxlImage.ReconstructJpeg` gives the original JPEG back byte for byte from the jbrd
  box (`JxlDetails.HasJpegReconstruction`). A jhgm gain map loads into `RasterMetadata.GainMap`, and `ReaderOptions.Hdr`
  renders HDR from it as for Ultra HDR JPEGs.
- Exif, XMP and orientation are read, Brotli-compressed (brob) boxes included; JUMBF boxes are kept in `JxlDetails.Jumbf`.
  Damaged metadata or gain map boxes are dropped with a warning (`Jxl.BoxDropped`, `Jxl.BrobDropped`, `Jxl.ExifDropped`,
  `Jxl.GainMapDropped`).
- Groups decode on up to `MaxParallelism` threads with the same output at every thread count; `ReaderOptions.Region` on a
  still decodes only the groups it touches (`Jxl.RegionGroups` at Debug level counts them).
- Speed against djxl, threads matched: lossless within 1.5 times; lossy 1.4 to 2.3 times on one thread and 1.9 to 3 times on
  all cores; recompressed JPEGs further behind.
- `Raster.Save` writes lossless JPEG XL (`JxlWriterOptions`): every sample back exactly in the raster's own precision (8 or
  16-bit, half or single float, gray or RGB, alpha unless opaque everywhere), at `Effort` 1 to 7 on cjxl's scale, with files
  within 0.3% of cjxl's (libjxl 0.12.0) at the same effort and djxl decoding every one bit for bit. Effort 1 is libjxl's fast
  lossless path, 2 and 3 its fixed trees, 4 and up learn the context tree, 5 and up try local palettes and color transforms.
  The color space goes in enumerated when it is sRGB, linear, PQ or HLG, else as the ICC profile; EXIF and XMP go in boxes,
  the orientation in the codestream too. Encoding runs on up to `MaxParallelism` threads with the same file at every count,
  within 1.75 times cjxl's time on one thread and about as fast as cjxl on all cores.
- `Raster.Save` writes lossy JPEG XL too: VarDCT in XYB as libjxl 0.12.0's encoder makes it at efforts 1 to 7, with files
  within 5% of cjxl's size and Butteraugli score at the same settings and decoding in djxl. `JxlWriterOptions.Lossless` picks
  the kind; by default a JPEG XL source keeps its own and anything else is written lossy, as cjxl does for PNG. `Quality` is
  cjxl's `-q` (90, distance 1.0, by default) and `Distance` its `-d` (0.1 to 25); from distance 10 the image is coded at half
  size, as cjxl codes it. Effort 5 and up add adaptive quantization, chroma from luma and Gaborish, 6 the full block-size
  search and per-block edge-preserving filter strength, 7 patches for text and repeated shapes.
- Lossy files keep alpha exact (`AlphaDistance` codes it lossy through squeeze) and the color under transparent pixels
  (`KeepTransparentColors` false lets the encoder replace it, as libjxl does by default); CMYK keeps its black channel. sRGB,
  Display P3, Rec. 2020, PQ and HLG go in as enumerated spaces (HDR with its intensity target), other profiles as ICC, and a
  gain map as a jhgm box. `Progressive` writes cjxl `-p`'s LF frame and three HF passes, `PhotonNoiseIso` its film-like noise.
- Large lossy images are coded in 2048-pixel chunks as cjxl codes them, so a 16,384 × 16,384 image encodes in about 2.5 GB.
  Encoding runs on up to `MaxParallelism` threads with the same file at every count, within 1.9 times cjxl's time on all
  cores and 2.5 times on one thread.
- `JxlImage.RecompressJpeg` recompresses a JPEG into JPEG XL without loss, as cjxl does: the JPEG's coefficients become a
  VarDCT frame with chroma from luma, and a jbrd box keeps what rebuilding the file needs, so `ReconstructJpeg` (and djxl)
  give the original back byte for byte. Files come out 0.82 of the JPEGs' size, within 0.1% of cjxl's (libjxl 0.12.0), and
  decode in djxl to cjxl's pixels exactly. ICC goes in the codestream, Exif and XMP in Brotli-compressed boxes, the Exif
  orientation in the header. Arithmetic-coded, lossless, hierarchical, 12-bit and CMYK JPEGs, 4:1:1 sampling and two DRI
  markers are refused (`UnsupportedFormatException`), as cjxl refuses them. Each file is checked by rebuilding the JPEG from it;
  the few damaged JPEGs whose data does not re-encode exactly (which cjxl recompresses into files djxl cannot rebuild) are
  refused too.
- Fixed: `ReconstructJpeg` failed on scans holding some of the components (such as Cb and Cr together), and rebuilt JPEGs
  whose components all have the same sampling other than 1×1 (such as 1×2) wrongly; those files' pixels also lacked chroma
  from luma. It also wrote padding bits that are not all ones in the wrong order, and named quantization tables by list
  position where the JPEG used other slots.

### Raw CCITT fax data

- `CcittFax.Decode` decodes Group 3 and Group 4 fax data (ITU-T T.4 and T.6) as PDF's CCITTFaxDecode filter does, taking all
  eight of its parameters in `CcittFaxParameters`: K, EndOfLine, EncodedByteAlign (byte-aligned Group 4 included, which a TIFF
  wrapper cannot say), Columns, Rows, EndOfBlock, BlackIs1 and DamagedRowsBeforeError. It returns packed rows in PDF's bit sense.
  Every CCITT stream of a 4,000-file PDF corpus and of a generated matrix of every parameter combination decodes bit for bit as
  PDFium and pdf.js decode it, about six times faster than PDFium and two and a half times faster than PdfPig.
- `CcittFormat` loads the same data as a `Gray8` image with its parameters in `CcittReaderOptions`, with Probe, the row reader,
  regions and reductions. It has no signature, so detection never picks it.
- A damaged row ends decoding: the rows before it are kept, the rest are white, and `Ccitt.Damaged` warns (strict loading
  throws). With EOLs, up to DamagedRowsBeforeError bad rows are skipped first. TIFF and JBIG2's MMR regions use the same decoder.

### VP8 video frames

- `Vp8StreamDecoder` decodes VP8 video (RFC 6386) a frame at a time: inter frames with the last, golden and alternate references,
  motion vectors and split macroblocks, six-tap, bilinear and whole-pixel prediction, hidden frames and probability carry-over.
  Headers, modes, vectors and every frame equal libvpx 1.14.1's on its 59 test vectors and on clips made with its encoder in all
  four versions. `Decode` returns a `Vp8FrameInfo`; `CopyFrameTo` copies a shown frame into a 4:2:0 `YuvRaster` of the caller's.
- `ConcealErrors` fills the macroblocks of a frame whose data runs out from the previous frame and repeats the previous frame for
  one that cannot be read, instead of throwing `CorruptDataException`; `Vp8FrameInfo.IsConcealed` says which frames were.
- Four frame buffers from the context's memory source, macroblock rows in a wavefront on up to `MaxParallelism` threads; decoding
  takes at most 1.5 times libvpx's time at 720p and 1080p on one thread and on all cores.
- Lossy WebP decodes about 30% faster: the VP8 token loop keeps its decoder state in registers and the loop filter works in
  saturating 8-bit lanes, with the same pixels as before.

### VP8 decode speed

No API changes. Every frame decodes as before: equal to libvpx 1.14.1's on its 59 test vectors and the VP8 clips, and lossy WebP
equal to libwebp's.

- One-thread VP8 video decodes about 8% faster on the 1080p speed-gate clips and 20% faster on Egami.Video's film-grain clips.
  Against libvpx 1.14.1 (its SIMD build, one thread) it now takes 1.28–1.40 times libvpx's time on the 720p and 1080p gate clips
  and 1.43 times on the grain clips, down from 1.32–1.50 and 1.53–1.67. All-core decoding is no slower. Intra prediction fills
  whole rows with vector stores; one-thread decoding reconstructs a macroblock row before filtering it, as libvpx does, so
  inter macroblocks no longer keep copies of their edges; residuals are added two blocks at a time in 16-bit lanes; each
  coefficient's sign is decoded without a branch.
- One-thread video decoding allocates nothing per frame after the first key frame: the frame decoder and its arrays are kept
  from frame to frame (they took 85 KB a frame at 720p and 183 KB at 1080p).
- Lossy WebP decodes 9–18% faster from the same changes (a 2048 × 1536 photo in 25 ms instead of 29 ms on one thread).

### Radiance, OpenEXR and HDR gain maps

- `RadianceFormat` reads Radiance pictures (RGBE and XYZE, flat, old and new run-length scanlines, all eight scan orders) to
  linear `RgbF32`, bit for bit what stb_image decodes, and writes RGBE with run-length scanlines. `RadianceDetails` keeps the
  header; the brightest value is measured into `HdrMetadata.MaxContentLightLevel`.
- `ExrFormat` reads OpenEXR scanline, tiled and multi-part files with NONE, RLE, ZIPS, ZIP, PIZ, PXR24, B44, B44A, DWAA and DWAB,
  half, float and uint channels, layers and luminance-chroma images, equal to OpenEXR 3.5.2's decode (DWA within one half-float
  step) on the openexr-images set. `ExrDetails` lists parts, channels, layers, windows and every header attribute;
  `ExrReaderOptions` picks the part, layer and window, and `ExrImage.ReadChannel` loads one channel. A damaged chunk table is
  rebuilt (`Exr.ChunkTableRebuilt`), and blocks that cannot be read are left black (`Exr.BlocksDamaged`). The writer writes
  NONE, RLE, ZIPS, ZIP or PIZ in half or float, read back by OpenEXR to the same values.
- JPEG reads the CIPA Multi-Picture index: `JpegDetails.MultiPicture` lists the images with ExifTool's offsets and sizes,
  `Raster.Probe` counts them and `Raster.LoadAll` loads each.
- Gain maps: Ultra HDR, ISO 21496-1, Adobe hdrgm and Apple JPEGs load with `RasterMetadata.GainMap` (`GainMap`, `GainMapInfo`);
  `ReaderOptions.Hdr` (`HdrDecode`) or `GainMap.Apply` gives the HDR rendition for a display headroom, within about 1% of
  libultrahdr 2.0.2. JPEG saves write the map back with MPF, ISO 21496-1 and hdrgm metadata as Skia and libultrahdr write
  them (`JpegWriterOptions.KeepGainMap`); crops, turns, flips and resizes move it, pixel operations drop it
  (`Operation.GainMapDropped`), as do other formats (`Save.GainMapDropped`). `JpegWriterOptions.GainMap` and `GainMap.Create`
  (`GainMapOptions`, libultrahdr's defaults) write Ultra HDR from an HDR raster; libultrahdr decodes Egami's files to the same
  HDR image.
- Saving a floating-point raster with light above reference white to an 8 or 16-bit format reports `Save.HdrClipped`.
- Speed, single thread on Linux: Radiance decodes and encodes 1.3 to 1.9 times as fast as stb_image; Ultra HDR decodes 2 to 3
  times and encodes 1.1 to 1.7 times as fast as libultrahdr; OpenEXR NONE, RLE, ZIP, ZIPS and PIZ are level with the OpenEXR
  library or faster, PXR24, B44 and DWA 1.2 to 1.6 times slower. With all cores Egami is faster than OpenEXR on every
  compression but DWA.

### ICO and CUR

- `IcoFormat` and `CurFormat` read and write Windows icons and cursors. Entries are PNG files, decoded by Egami's PNG reader, or
  BMPs at 1 to 32 bits with palettes, bit fields and the AND mask, decoded by its BMP reader; a 32-bit entry whose alpha is 0
  everywhere falls back to the mask, as Windows does. Every entry of the corpus equals ImageMagick's and Pillow's decode.
- `Raster.Load` returns the best entry (the largest, then the deepest, as SkiaSharp picks but preferring depth among equal
  sizes); `MinimumSize` picks the smallest entry at least that big before reducing; `IcoReaderOptions.Entry` picks one by index;
  `Raster.LoadAll` returns every entry and `Raster.Probe` lists them (`ImageCount`, `IcoDetails.Entries`) without decoding.
- `IcoWriterOptions`: `Sizes` with `FaviconSizes` and `WindowsSizes`, resized from the largest raster with `Filter` and centred on
  transparency when not square, or taken as drawn; `Encoding` (null: PNG at 256, 32-bit BMP with an AND mask below; or all PNG
  or all BMP); `Hotspot` for cursors, scaled to each entry. Rasters over 256 are fitted with the `Save.IcoFitted` warning. Files
  open in ImageMagick, Pillow, SkiaSharp and Windows' WIC with the same pixels; decoding is 1.1 to 2.2 times SkiaSharp's speed
  and writing Windows' six sizes twice Magick.NET's.

### PSD and PSB

- `PsdFormat` reads the flattened image of Photoshop documents and large documents in every color mode (bitmap, gray, indexed,
  RGB, CMYK, Lab, duotone, multichannel) at 1, 8, 16 and 32 bits, raw, PackBits and Deflate with and without prediction.
  Transparency is divided back out of the white Photoshop flattens onto; CMYK loads as inks, Lab converts to sRGB, 32-bit files
  are linear. A file without a real composite loads its placeholder with the `Psd.NoComposite` warning; Egami does not
  composite layers.
- `PsdDetails`: version, `PsdColorMode`, depth, channels, `PsdCompression`, `HasRealComposite`, extra channel names, the layer
  records as `PsdLayer` (name, bounds, opacity, blend mode, visibility, clipping, `PsdLayerKind` and nesting; no pixels), and
  every image resource Egami does not map as `PsdResource`. ICC, resolution, EXIF, XMP and IPTC map to `RasterMetadata`.
- Rows stream from the channel planes, reading only what a region needs; layers are skipped without being read. Pixels equal
  ImageMagick's in every mode it reads alike and the written values everywhere; layers equal psd-tools', metadata exiftool's.
  12-megapixel files decode three to ten times faster than with Magick.NET.

### Comparing and measuring

- `Raster.Compare` returns MAE, MSE, RMSE, PSNR, peak error and the pixels that differ (ImageMagick's AE, with a fuzz) per
  channel and overall in one pass, on the 0 to 1 scale, with SSIM and DSSIM on request (Wang et al. 2004, 11 × 11 Gaussian).
  Colors are premultiplied by default, as ImageMagick 7's metrics are; `AlphaCompare.Straight` compares stored channels. Every
  metric is within 1e-6 of ImageMagick 7.1, AE identical, SSIM within 1e-4, and results do not depend on the thread count.
- `Raster.Difference` draws ImageMagick compare's highlight picture (identical at 8 bits) or |a − b| per channel.
- `Raster.Statistics` (min, max, mean, sample standard deviation, skewness, kurtosis, entropy per channel and luma, within 1e-6
  of identify -verbose), `Histogram` with `Percentile` and `Median`, `CountColors` (exact, as %k), `GetColors`, and `IsOpaque` and
  `IsGray` with early exit.
- `PerceptualHash.Dct` and `Difference`: 64-bit hashes within 4 bits of Python imagehash, with `Distance`; `Raster.Signature`, a
  SHA-256 of the pixels as 16-bit RGBA, equal for any pixel type of the same picture.

### Palettes and dithering

- The palette machinery behind the GIF, palette PNG, BMP and TGA writers is public: `Palette` (`FromColors`, `Build`,
  `FromRaster`, `Nearest`), `Palettes` (web-safe, black and white, grays, color cubes), `RasterOps.Quantize` and `Remap` keeping the
  pixel type, and `Raster.ToIndexed` returning an `IndexedImage`.
- `DitherMode` adds Atkinson, Burkes, Jarvis–Judice–Ninke, three Sierras, Stevenson–Arce, Stucki, Riemersma and Bayer 2, 4 and 16
  and 3 × 3 patterns; `PaletteOptions` adds `FixedPalette` (honoured by every writer, which throws when it has too many colors),
  `DitherStrength`, `Serpentine`, `RefineIterations` (k-means polish), `ExactMatching` and a custom `ErrorDiffusionKernel`.
  `Posterize` takes every mode. Defaults are unchanged: every file 1.x wrote stays the same byte for byte.
- `Raster.DominantColors`: the main colors with their shares, by k-means in Oklab seeded by Wu's palette, the same on every run.

### Animation tools

- `MergeDuplicates`, `DropZeroDelay`, `Retime`, `ChangeSpeed`, `Reverse` and `DrawAnimation` work on whole animations in `Apply`,
  `Derive` and `Transcode`. The first two equal ImageMagick's -layers RemoveDups and RemoveZero; `Retime` samples fixed ticks as
  ffmpeg's fps filter and keeps the total duration; `DrawAnimation` lays one animation over another by time, with a repeat count
  and start, or by index as -layers Composite (identical), checking `MaxFrames` before drawing.

### Tone and color

- Tone steps with ImageMagick's formulas and values from 0 to 1: `Level` (`-level` and `+level` in one), `Gamma`,
  `SigmoidalContrast`, `Posterize` (with ordered or Floyd–Steinberg dithering), `Solarize`, `Threshold` (luminance, each channel,
  saturation or chroma, with any two colors), `Colorize`, `Tint` and `Duotone`; Skia's `HighContrast`; and
  `SimulateColorBlindness` from Machado, Oliveira and Fernandes (2009) with a severity. Each is within one level of ImageMagick 7
  at 8 bits and two at 16; thresholds are identical. Tone steps, color matrices and filters next to each other run as one pass,
  as exact lookup tables on 8- and 16-bit images.
- `ColorFilter` holds a color adjustment as a value, as Skia's color filters: every tone step and color matrix, `Curves` of
  `ToneCurve`s (monotone curves through points, tables, functions), 3D tables, `Then` and `Lerp`. `RasterOps.ApplyFilter` runs one;
  `Apply` runs one on your own pixels; `ToLut3D` samples one into a table.
- `Lut3D` with tetrahedral (the default), trilinear and nearest reading and a 1D shaper; `CubeFile` reads and writes .cube files
  (Adobe 1.0 and Resolve's 1D-plus-3D form), strictly and within `SafetyLimits`, and has a fuzz target; `Lut3D.FromHald`, `ToHald`
  and `Raster.HaldIdentity` round-trip Hald CLUT images. Trilinear tables equal ImageMagick's `-hald-clut` within a level.
- Adjustments that measure the image first: `AutoLevel`, `ContrastStretch`, `Normalize`, `AutoGamma`, `AutoWhiteBalance`,
  `Equalize` and `AutoThreshold` (Otsu, triangle, Kapur). Inside a chain they measure what the steps before them made; inside
  `Within` and `OnChannels`, only the scope; across an animation, all frames at once unless `perFrame`. Their black and white
  points, gammas and levels equal ImageMagick's. `Raster.MeasureAutoLevel`, `MeasureContrastStretch`, `MeasureAutoGamma`,
  `MeasureWhiteBalance`, `MeasureEqualize` and `FindThreshold` return the filter or level without changing anything.
- `WhiteBalance` by a picked neutral color or by color temperature and tint (Bradford adaptation to D65), also as
  `ColorFilter.WhiteBalance`; `Clahe` (Zuiderveld's
  CLAHE on L*, within the closeness gate of ImageMagick's `-clahe`); `LocalContrast` (ImageMagick's `-local-contrast`, within a
  level); and `AdaptiveThreshold` (Bradley and Roth) for unevenly lit pages.

### TIFF

- `TiffFormat` reads classic TIFF and BigTIFF: strips and tiles, chunky and planar, 1 to 64-bit integer and float samples, in
  gray, palette, RGB, CMYK and other inks, YCbCr, CIELab, ICCLab, ITULab and LogLuv. Codecs: LZW, Deflate, PackBits, CCITT RLE,
  Group 3 and Group 4, JPEG and old-style JPEG, WebP, ThunderScan and SGILog, with both predictors and either fill order. Every
  file in the test corpus and in libtiff's sample images decodes as libtiff does. Damaged files and IFD loops throw
  `CorruptDataException`, within `SafetyLimits`.
- `Raster.Load` reads the first full-resolution page, or `TiffReaderOptions.Page`; a `MinimumSize` read takes a SubIFD or reduced
  page of exactly the right size instead of decoding full size. Rows stream for strip and tile files alike. Exif, GPS, IPTC, XMP,
  ICC and resolution come from the page's tags; tags Egami doesn't model are kept in `TiffDetails.OtherTags` and written back.
- `TiffWriterOptions` writes uncompressed, LZW, Deflate, PackBits, CCITT Group 3 and 4, JPEG (gray and RGB) and WebP, with
  predictors, strips or tiles, classic or BigTIFF (`Layout`), and `Reduce` for the smallest exact form (1-bit, gray, palette).
  Each pixel type is written at its own depth. A TIFF source's compression, predictor, layout and byte order are kept unless set;
  a lossy compression is kept only while the pixels are unchanged. `ParallelCompression` compresses strips and tiles on up to
  `MaxParallelism` threads, with the same bytes. libtiff,
  ImageMagick and Pillow read them all. JPEG compression takes CMYK too, written as libtiff writes separated JPEG.
- JPEG XL strips and tiles (compression 50002, and DNG 1.7's 52546 for previews and other pages that are not camera RAW) are
  read through Egami's JPEG XL decoder: chunky gray, RGB and YCbCr pages of 8 or 16-bit or float samples, lossless or lossy,
  each unit as the same codestream decodes alone (`TiffCompression.JpegXl`, `TiffCompression.DngJpegXl`, read only).

### WebP

- `WebpFormat` reads and writes WebP: lossless (VP8L), lossy (VP8) with or without alpha, and animated, with no native code.
  Lossless files decode to libwebp's pixels exactly; lossy files to libwebp's YUV planes sample for sample and to RGB within one
  level (`YuvRaster.Load` returns the planes); animations compose every frame as libwebp's animation decoder does. Every kind
  streams through `RasterDecoder`, incrementally too, and an animation holds one canvas whatever its frame count.
- `WebpWriterOptions`: `Lossless` (by default a WebP source keeps its kind and anything else is lossy), `Quality` and `Effort` with
  cwebp's meanings, `AlphaQuality`, `KeepTransparentColors`, `SharpYuv`, `NearLossless`, `MixedFrames` and `FirstFrameOnly`.
  Animations store changed rectangles; a GIF or APNG converts with Load and Save.
- `WebpReaderOptions.UseBackgroundColor` starts animations from the ANIM color, and `FastUpsampling` repeats chroma samples.
  `WebpDetails` and `WebpFrameDetails` say what a file held and keep unknown chunks (`WebpChunk`, `WebpChunkPosition`) for round
  trips. ICC, EXIF and XMP are read and written; the resolution travels in EXIF.

### JBIG2

- `Jbig2Format` reads JBIG2 (T.88): generic, refinement, text, symbol dictionary, pattern and halftone segments, arithmetic and
  Huffman coded, with MMR and custom code tables, from standalone files (sequential or random access) and from the embedded
  streams PDF holds, with `Jbig2ReaderOptions.Globals` (`Jbig2Globals.Parse`) and `Page`. Every page in the test corpus decodes
  bit for bit as PDFium and jbig2dec do, two to seventeen times faster than PdfPig. Pages load as `Gray8` and stream a stripe at
  a time; `Jbig2Details` says how a page was coded. Damaged regions are skipped with a warning; decoding stays within
  `SafetyLimits`.
- `Raster.Load`, `LoadAll`, `Probe` and `RasterDecoder.Open` take a `FormatInfo` to read data in a known format without
  detection, as PDF's JBIG2 streams need.

### JPEG 2000

- `Jpeg2000Format` reads all of JPEG 2000 Part 1 (T.800): JP2 and JPX files and raw codestreams, including a PDF's JPXDecode
  streams, which load with plain `Raster.Load`. Every progression order and progression change, every code-block style, tiles,
  tile-parts, precincts, packed headers, ROI, the reversible 5/3 and irreversible 9/7 wavelets, RCT and ICT, subsampled and
  signed components. Every ISO/IEC 15444-4 conformance codestream decodes within its tolerances: reversible ones identical to
  OpenJPEG 2.5.4, irreversible ones within one level, and the same at reduced resolutions.
- Palettes, channel definitions, sYCC and CIELab (converted to sRGB), ICC profiles (kept in the metadata), XMP and resolution are
  read; `Jpeg2000ReaderOptions.Components` returns the codestream's components as stored instead, for a PDF that names its own
  color space; `MaxQualityLayers` decodes the first layers only; `FastUpsampling` repeats subsampled chroma as OpenJPEG does.
  Subsampled sYCC also loads into a `YuvRaster`. `Jpeg2000Details` says how the codestream was coded.
- `MinimumSize` drops whole wavelet levels, `Region` decodes only the tiles and code-blocks it needs, and rows stream a row of
  tiles at a time. Tier 1 runs on every core; at one thread lossy files decode faster than OpenJPEG through Magick.NET, and at
  all cores every file decodes two to four times faster. Part 2 coding tools and High-Throughput code-blocks throw
  `NotSupportedException` naming the feature.

### Several images in one file

- `Raster.LoadAll` and `LoadAllAsync` return a `RasterList` of every image in a file, each at its own size and pixel type;
  single-image formats give a list of one. The list disposes its rasters; `Detach` keeps one. `RasterInfo.ImageCount` says how
  many there are without decoding.
- `Raster.SaveAll` and `SaveAllAsync` write several rasters as one multi-page TIFF; a format that holds one image takes one.

### Geometry

- `Transform` takes an affine `Matrix3x2`, a perspective `Homography` or a `Matrix4x4` projected as CSS `matrix3d` draws a flat
  element; `Skew` and `QuadDistort` build one. `Homography` is a double-precision 3 × 3 matrix with `FromQuad`, the usual factories,
  `TryInvert` and `Map`. `TransformOptions` chooses the filter, the color space, the edges (transparent, clamp, mirror, wrap), the
  background and a viewport; without one the result is the transformed bounding box.
- Where a transform shrinks or tilts the image, each pixel averages the ellipse its footprint covers (elliptical weighted
  averaging, capped at 32 source pixels), within 40 dB of ImageMagick's `-distort`; elsewhere it samples exactly as `Rotate` does.
  A pure scale equals `Resize` and a pure rotation equals `Rotate`, pixel for pixel.
- `Warp` runs any `IWarp` (or `Warp.FromFunction`). `Warps` holds ImageMagick's Barrel, BarrelInverse, Polar, DePolar, Arc, Swirl,
  Wave and Implode, with its parameters, whose points land where ImageMagick's do, and Skia's Magnifier. `Displace`, `Offset` and
  `Tile` move pixels by a map, by whole pixels, and in repeats.
- `Trim` and `EntropyCrop` crop to the content, `Deskew` straightens a page, and `Raster.TrimBounds`, `Raster.EntropyBounds` and
  `Raster.DetectSkew` measure without changing anything. Their size depends on the pixels: the chain runs up to them, measures every
  frame and plans the rest from the real size. Trim's rectangles equal ImageMagick's `-trim -fuzz` at 8 and 16 bits.
- `ResampleFilter` gains `Lanczos2`, `Hermite`, `Gaussian` and `Spline`, with ImageMagick's definitions, everywhere a filter is taken.
- `MipChain` makes many sizes from one image fast, each from the smallest halved level at least twice its size.
- `Raster.Append`, `Raster.Grid` and `SpriteSheet.Pack` build strips, contact sheets and packed sprite sheets.

### Planar YUV

- `YuvRaster<TSample>` holds a picture as Y, U and V planes and an optional alpha plane: 4:2:0, 4:2:2, 4:4:4 and 4:0:0, 8 bits
  in bytes, 10, 12 and 16 bits in `ushort`s. `YuvColor` states the matrix (`YuvMatrix`), range (`YuvRange`) and chroma siting
  (`ChromaSiting`), with presets and ITU-T H.273 codes (`YuvColor.TryFromH273`, `ColorCodePoints.TryGetYuvColor`). `Create` allocates the planes in one block from the memory source;
  `Wrap` takes a decoder's planes with strides, without a copy; `YuvPlane.AsGray8` views an 8-bit plane.
- `ToRaster`, `CopyTo`, `FromRaster` (with an alpha plane only when asked) and `CopyFrom` convert to and from every pixel type, within one level of the exact H.273
  result, with bilinear chroma by siting (or nearest and fast with `YuvConvertOptions`), in SIMD on every core. A repeated
  `CopyTo` or `CopyFrom` allocates nothing. 1080p 4:2:0 to `Rgba8` takes 0.5 ms on 24 cores.
- `CopyFromPacked` and `CopyToPacked` copy NV12, NV21, P010, P016, YUYV and UYVY frames (`YuvPackedFormat`).
- `YuvRaster.Load` and `Probe` give a JPEG's own planes, identical to libjpeg-turbo's raw output, also at reduced scale; saving
  JPEG-colored planes encodes them straight, with libjpeg-turbo's bytes. `Save` writes any other format through a raster.
- `Crop` (on chroma boundaries), `Resize` and `ResizeTo` (into an existing raster) work on the planes.

### Blending

- `BlendMode` names 31 modes: the twelve Porter–Duff operators, Plus, Modulate, the W3C separable and non-separable blend modes
  (Multiply to Luminosity), Add and Subtract. `DrawImage` takes a mode, an opacity and a color space (stored values by default,
  linear light as an option); only the overlap changes. `SourceOver` on stored values gives exactly what 1.0's `DrawImage` gives.
- On 8-bit rasters the Porter–Duff operators, Plus, Modulate and the product-and-sum modes are exact integer math, equal bit for
  bit to the W3C formulas rounded to nearest; ColorDodge, ColorBurn, SoftLight and the non-separable modes are within a level,
  with alpha exact. Every mode is within a level of SkiaSharp (two for Difference and Exclusion, where Skia rounds).
- `BlendColor` blends one color over every pixel (tint with Multiply, colorize with Color). `DrawArithmetic` draws with SVG's
  arithmetic composite, k1·S·D + k2·S + k3·D + k4.
- `Compositor.Blend` blends spans of any pixel type, with per-pixel coverage for antialiased edges or one color through coverage,
  for custom operations and rasterizers. It allocates nothing once warm and runs on many threads at once.
- `Compositor.Blend` also takes an `RgbaF32` color, kept at full precision on float and 16-bit rows. `Raster.Context` is public, so
  code outside Egami (a canvas) uses a raster's memory source and `MaxParallelism`.
- Fixed: a one-pixel straight `Rgba8` or `Bgra8` source row blended as if premultiplied (Multiply of a half-transparent gray gave
  178 where 139 is right).

### Filters

- Fixed: `BoxBlur`, and `Blur` above σ 100, could differ by a level in a few pixels between one thread and many. Their running
  sums now start at fixed rows and columns, so the pixels are the same at any thread count. `Blur` above σ 100 runs its three
  boxes in one pass, without rounding between them: about three times faster on many cores, and a third faster on one.

### Paints and layers in core

- `RasterOps.Reach` and `OperationReach`: how far a chain reads past each pixel (blurs, convolutions, morphology, glows, drop and
  inner shadows; zero for pixel-by-pixel steps; `null` when a step reads the whole image), so a chain can run on a padded part of
  a picture. Egami.Drawing's layers use it to grow before a filter.
- `RasterOps.InnerShadow`: a shadow inside the alpha shape, cast by everything outside it, as an editor's inner shadow layer
  style; exactly the chain written by hand.

### Regions and masks

- `Within(Rect, …)` runs any same-size chain so that only pixels inside the rectangle change. Filters read the real pixels
  around it, so a blurred rectangle has no seam; flips mirror the rectangle; custom operations work unchanged. Steps that change
  the size or the color encoding throw when the chain is recorded, naming the step.
- `Within(Mask, …)` mixes the chain's result with the original by a `Mask`'s coverage: any raster's gray value, alpha or
  luminance (`MaskChannel`), placed at an offset and optionally inverted. Coverage 0 and full are exact; 16-bit masks keep their
  gradient on 16-bit images. Scopes nest.
- `ExtractChannel` returns one channel (`ColorChannel`) as a gray raster and `CombineChannels` builds an image from gray rasters,
  both identical to ImageMagick's -separate and -combine at 8 and 16 bits. `ShuffleChannels` rearranges channels (`ChannelSource`)
  as one color matrix that fuses with the other color steps. `OnChannels` keeps a chain's result only in chosen channels
  (`ColorChannels`), as ImageMagick's -channel does.
- `AlphaToGray`, `LuminanceToAlpha`, `CopyAlpha` and `Flatten` match ImageMagick's -alpha extract, copy and remove; the JPEG
  writer's Background option now runs on Flatten's arithmetic, with unchanged bytes.

### Keying and arithmetic

- `MakeTransparent`, `ReplaceColor` and `FloodFill` equal ImageMagick's -transparent, -opaque and -floodfill with -fuzz at 8 and
  16 bits; the tolerance is ImageMagick's color distance, and `MakeTransparent`'s softness ramps alpha for clean edges. `FloodFill`
  is four-connected by default (`Connectivity`). `ColorMask` and `FloodMask` return selections for `Within(Mask, …)`.
- `Arithmetic` applies a `PixelMath` operator with a constant, identical to ImageMagick's -evaluate at 8 and 16 bits.
  `Raster.Stack` combines several rasters by mean, median, min or max (`StackMode`) a few rows at a time.

### Streaming

- `RasterDecoder`: open an image and read it a band of rows (`ReadRows`) or a frame (`ReadFrame`) at a time, in any pixel
  type. `RasterInfo.Access` says whether a file streams or is decoded into a buffer first, and `WorkingBytes` what it holds.
- `ReaderOptions.Region` decodes only a rectangle, for every format, exactly as Load then Crop gives it.
- `Raster.LoadInto` decodes into a raster the caller already has.
- PNG, APNG, JPEG, GIF, BMP, TGA, PNM and QOI stream: `RasterDecoder` holds a few rows (or, for animations, one canvas) instead
  of the whole image. Interlaced PNG, progressive JPEG and bottom-up BMP and TGA on streams that cannot seek are buffered at the
  cheapest stage.
- `RasterDecoder.OpenIncremental`, `Append` and `EndOfInput` decode while bytes are still arriving; `Status` (`DecodeStatus`) and
  `HeaderRead` say how far it has got, and `RenderPreview` draws an interlaced PNG, a progressive JPEG or a GIF frame as far
  as it has arrived. Every 1.x format decodes as its bytes arrive, except files that are decoded into a buffer first.
- `LoadAsync` from a stream that cannot seek, such as an upload, decodes it in 256 KB chunks as it arrives instead of reading the
  whole file into memory first; results are the same. Seekable streams, plugins, progressive JPEG and files decoded into a buffer
  first keep 1.0's faster buffered path. `RasterDecoder.OpenAsync` with `ReadRowsAsync`, `ReadFrameAsync` and `NextFrameAsync`
  reads rows and frames from an asynchronous stream.
- `RasterEncoder.Create` with `WriteRows`, `WriteFrame` and `Complete` (and their async forms) writes an image a band of rows or
  a frame at a time, with the bytes `Save` writes. Options that need every pixel first throw `NotSupportedException` at
  `Create`. `PngWriterOptions.FrameCount` declares an APNG's frame count for streams that cannot seek. `SaveAsync` now writes
  each band out as it is encoded instead of holding the whole file.
- `Raster.Transcode` and `TranscodeAsync` decode, run a chain of streamable operations (crop, the resize family, horizontal flip,
  per-pixel color adjustments) and encode, a band of rows at a time. A leading resize shrinks on load and a leading crop
  becomes a region; other operations throw `NotSupportedException`. A 20,000 × 20,000 PNG to a 1,024-pixel JPEG peaks at
  0.4 MB of pixels.
- Plugins can stream: `IRowFormatReader` with `RowReader<TNatural>`, and `IRowFormatWriter` with `RowEncoder<TPixel>` and
  `EncodeStart<TPixel>`. Formats without them keep working through the buffered fallback.
- A 32-bit BMP whose alpha byte is zero everywhere now loads into 16-bit and premultiplied pixel types without a lossy round trip
  when the stream can seek.
- Behaviour change: `ReaderOptions.MinimumSize` now reduces every format, by the largest whole factor that keeps the image at
  least that big, averaging blocks of pixels. JPEG keeps its 1/2, 1/4 and 1/8 IDCT scaling and averages blocks beyond 1/8.
  The average is bit-identical to a full decode and a box resize.
- `ConvertColorTo` applies to streamed reads too, with the same HDR tone mapping as `ConvertColor`.

### Metadata

- IPTC: `IptcData`, `IptcEntry` and `IptcKey` read and write IPTC-IIM datasets, with typed getters for keywords, caption,
  headline, bylines, copyright, credit and the creation date. Text follows the coded character set (1:90), and Egami sets it to
  UTF-8 whenever a value is not ASCII; `Set` and `Add` enforce the IIM length caps. `RasterMetadata.Iptc` holds it, parsed on
  first use.
- XMP: `XmpData` parses a packet into properties by namespace URI and local name (`XmpName`, `XmpNamespaces`), each text, an
  `XmpArray` (bag, sequence or language alternatives) or an `XmpStruct`, with typed properties for the common Dublin Core,
  XMP Basic, Photoshop and TIFF values. `RasterMetadata.XmpData` is a live view of `RasterMetadata.Xmp`: an edit is what every
  format saves. DTDs are refused and nothing outside the packet is read.
- EXIF: the Windows XP tags (`ExifKey.XPTitle` and four more) and the encoded strings (`UserComment`, `GpsProcessingMethod`,
  `GpsAreaInformation`) read and write as text. `ExifData.ReadThumbnail` decodes the IFD1 thumbnail; `SetThumbnail` makes one
  from any raster.
- Behaviour change: JPEG keeps APP13 (`JpegDetails.PhotoshopResources`, with the IPTC) through load and save; 1.0 dropped it.
  After an IPTC edit the other Photoshop resources are written back unchanged and the IPTC digest is kept current.
- Behaviour change: PNG reads its XMP iTXt chunk and the legacy "Raw profile type" chunks (exif, APP1, iptc, xmp) into `Xmp`,
  `Exif` and `Iptc` instead of `Text`, and writes `Xmp` (1.0 ignored it) and `Iptc` (as "Raw profile type iptc").
- Behaviour change: flips, turns, rotation and auto-orient drop the IFD1 thumbnail, which would show sideways; crops and resizes
  already did.
- Behaviour change: `ExifEntry.AsString()` returns readable text for the XP tags and encoded strings instead of their raw bytes.
- Behaviour change: geometry operations move EXIF `SubjectArea` and `SubjectLocation` with the picture, and keep the XMP copies
  of the orientation, size and subject in step.

### Color management

- `ColorProfile.FromIcc` reads RGB, gray and CMYK ICC profiles, v2 and v4, matrix-shaper and table based; `ToIcc` writes
  v4.3 (v4.4 with cicp for HDR encodings). `IccData` and `IccTag` read any profile's header and tags.
- `ColorTransform` converts spans of any pixel types between two profiles under the four rendering intents, with black point
  compensation. It is compiled once and cached per `EgamiContext`: a matrix-shaper pair runs as curves, one matrix and curves
  with SIMD, anything else through a 33³ or 17⁴ grid. It matches Little CMS 2 within 0.0005 in float and one level in
  8 bits on 13,040 matrix transforms, and within ΔE2000 0.3 on table and CMYK ones; Display P3 to sRGB runs about 1.8× as
  fast as SkiaSharp.
- `RasterOps.ConvertColor`, `Raster.ConvertColor<TTo>` and `ReaderOptions.ConvertColorTo` convert images, the last while
  decoding, a band of rows at a time. `WriterOptions.OmitSrgbProfile` leaves out an embedded profile that is just sRGB.
- `RasterMetadata.CodePoints`, `Primaries` and `Hdr` (`HdrMetadata`) hold format-neutral color tags: PNG cICP, cHRM, gAMA,
  mDCV and cLLI and BMP endpoints are read into them and written from them. `GetColorProfile` resolves what the pixels mean.
- HDR: PQ and HLG convert to SDR with tone mapping (`ToneMapping.Bt2390` by default, `Reinhard`, `Clip`) and a hue-keeping
  gamut clip; `RasterOps.ToneMap` tone maps in place.
- Color values: `HslColor`, `HsvColor`, `XyzColor`, `LabColor` (with `DeltaE2000`), `LchColor`, `OklabColor`, `OklchColor`,
  `YCbCrColor` and `CmykColor`, all `IColorValue<TSelf>`; `ColorConvert` converts single values and whole rows. `YuvMatrix` and `YuvRange` name the Y'CbCr coefficients.
- Behaviour change: writers now emit the color tags held in `CodePoints`, `Primaries` and `Hdr` (PNG cICP, cHRM, mDCV, cLLI;
  BMP endpoints), which 1.0 left out.
- Behaviour change: operations that work in linear light (`ColorSpace.Linear`) now use the raster's own transfer curve, so a
  gamma 2.2 or Rec. 709 image is linearized with its curve rather than sRGB's.
- New enums: `RenderingIntent`, `IccProfileClass`, `ToneMapping`, `YuvMatrix`, `YuvRange`.

### Pixel types

- `Rgb16` and `GrayAlpha16`: 16-bit color without alpha and 16-bit gray with alpha, with exact conversions and SIMD to and
  from `Rgb8` and `GrayAlpha8`.
- `Argb8` and `Abgr8`: alpha-first byte orders, with SIMD byte shuffles to and from `Rgba8` and `Bgra8`.
- `RgbaF16`, `RgbF32` and `GrayF32`: half-float color, and float color and gray without alpha. Half conversions round as
  `(Half)f` does, with SIMD kernels identical to the casts for every one of the 2^32 float and 65,536 half values.
- `Bgr565`, `Bgra4444` and `Rgb10A2`: packed 16 and 32-bit color in the DXGI and Vulkan layouts. Widening and narrowing both
  round to nearest, so every route gives the same pixel and every packed value round-trips; SIMD kernels convert 5-6-5 to
  and from `Rgba8` and `Bgra8`.
- `Cmyk8` and `Cmyk16`: ink amounts, 0 meaning none, converted to and from RGB with the plain formula until color profiles
  arrive. `Raster.Load<Cmyk8>` of a CMYK or YCCK JPEG returns the file's inks without the RGB step. Resize, blur, sharpen,
  convolution and rotation filter the four inks, so black stays black; `DrawImage` blends inks; color adjustments go through
  RGB and rebuild black.
- `PremulRgba8`, `PremulBgra8` and `PremulRgbaF32`: color stored premultiplied by alpha. Conversions take and return straight
  colors (exact rounding both ways, SIMD for the 8-bit pairs, every stored pixel round-trips); resize, blur, sharpen,
  convolution, rotation and `DrawImage` run on the stored values directly. On translucent images resize is about 30% and
  `DrawImage` about 35% faster than on `Rgba8`.
- `Alpha8`: an alpha-only mask. It reads as black with that alpha; converting a color to it keeps only the alpha.

### PFM and more direct pixel types

- PFM float maps (PF and Pf) in the Netpbm family: both byte orders, loaded as `RgbF32` or `GrayF32` in linear light, written
  little-endian; `.pfm` saves as PFM, and `PnmDetails` gains `Scale` and `LittleEndian`. New enum value `PnmKind.FloatMap`.
- PNG and PNM read and write `Rgb16` and `GrayAlpha16` directly, and BMP reads 5-6-5 and 4-4-4-4 bit fields straight into
  `Bgr565` and `Bgra4444`, with no intermediate type. Natural types (what `Raster.Load` returns without a type) are unchanged.

### PNG writing

- `PngWriterOptions.Interlace` writes Adam7 interlaced PNG and APNG, for every color type, bit depth and palette. Off by default,
  and not taken from an interlaced source. A streamed encode holds the rows until the last one.
- `PngWriterOptions.ParallelCompression` compresses images with more than 4 MiB of image data in fixed 1 MiB bands on up to
  `MaxParallelism` threads. The bytes are the same at any thread count; files were 0.1% to 0.3% larger, and a 24-megapixel
  photo saved 8 times as fast on 12 cores. Off by default; with it off, or below the threshold, files are unchanged.

### JPEG reading

- Arithmetic-coded files (SOF9 and SOF10, sequential and progressive, with DAC conditioning) load like Huffman-coded ones, with
  the same pixels as libjpeg-turbo's djpeg, at every scale and when streamed. `JpegDetails.Arithmetic` says which a file is.
- 12-bit files (extended and progressive, Huffman or arithmetic) load in their natural 16-bit types, `Gray16`, `Rgb16` or
  `Cmyk16`, each sample scaled from 0..4095 to the full range; `Load<Rgba8>` and other 8-bit types round them. Every corpus file
  matches djpeg at 12 bits exactly, including at 1/2, 1/4 and 1/8 scale. `JpegDetails.Precision` gives the bits per sample.
- Lossless files (SOF3, and SOF11 with arithmetic coding) at 2 to 16 bits, every predictor and point transform, decode to
  exactly the samples djpeg gives (Thomas Richter's libjpeg for arithmetic coding, which libjpeg-turbo lacks): up to 8 bits as
  `Gray8` or `Rgb8`, deeper as `Gray16`, `Rgb16` or `Cmyk16`. They have no DCT, so a smaller size comes from the general
  reduction after a full decode. `JpegDetails.Lossless` says so. Hierarchical files are still refused.
- Large files decode on several cores, with the same pixels at every `MaxParallelism`. A sequential file with restart markers is
  split at the markers already in it; the scans of a progressive file run as a pipeline, each refinement scan following the
  scan before it row by row, and the last pass is split by rows. The 4000 × 3000 progressive benchmark photo decodes in half the
  time on 8 cores; the same photo with a marker every MCU row in under half. Files without markers decode as before.

### JPEG writing

- `JpegWriterOptions.Progressive` writes progressive files with libjpeg's standard scan script (ten scans for color, six for
  gray) and Huffman tables optimized per scan. They decode to exactly the baseline file's pixels and are the same bytes as
  libjpeg-turbo's `cjpeg -progressive` at the same quality and sampling. The quantized coefficients are held until the last
  scan, about 2 bytes per sample, within `SafetyLimits.MaxTotalBytes`; a streamed encode buffers. Off by default, and a
  progressive source is re-saved as baseline unless it is set.
- `JpegColorType.Cmyk` and `JpegColorType.Ycck` write four components behind an Adobe marker, inverted as Photoshop writes CMYK;
  `Auto` picks CMYK for `Cmyk8` and `Cmyk16` pixels, which 1.x converted to RGB on save. YCCK subsamples its chroma and keeps
  black at full size. djpeg, ImageMagick and Pillow read every file to within a level of Egami's inks. 12 MP encodes in 95 ms as CMYK
  and 91 ms as YCCK at one thread.
- `JpegWriterOptions.Precision = 12` writes 12-bit files (SOF1, or SOF2 when progressive) that keep the detail of 16-bit and
  float pixels, with optimized Huffman tables and 16-bit quantization tables where quality needs them. djpeg reads them within a
  level of Egami's decode; browsers, Pillow and many ImageMagick builds don't read 12-bit JPEG at all.
- TIFF's JPEG compression takes CMYK pages (see TIFF above).
- Arithmetic and lossless JPEG are still read only.

### Lossless JPEG transforms

- `JpegTransform.Apply` rotates (90, 180, 270), flips, transposes and transverses JPEG files on their DCT coefficients, as
  `jpegtran` does, so nothing is lost; `JpegTransformOperation.AutoOrient` turns a photo upright by its EXIF orientation and
  resets the tag. `Crop` keeps an area (its corner moved to the MCU grid), `Grayscale` keeps luma alone, and `Edges` says what
  happens to partial MCUs at a mirrored edge: `Trim` (the default, `-trim`), `Strict` (`-perfect`) or `Keep` (jpegtran's
  default). Every mode the reader takes works except lossless JPEG; arithmetic sources are written with Huffman coding.
- Results decode to the same pixels as jpegtran 3.0's on every chroma sampling, gray, CMYK, progressive, arithmetic and 12-bit
  sources, with partial MCUs on both edges, for every operation, edge mode, crop and gray conversion.
- Output is sequential with optimized Huffman tables by default, or progressive. EXIF, ICC, XMP, IPTC and comments are copied;
  EXIF's pixel dimensions follow the result and its thumbnail is turned too (dropped after a crop). A file can be transformed in
  place. The coefficients are held while it runs, within `SafetyLimits.MaxTotalBytes`.
- A 12-megapixel photo turns faster than jpegtran: 170 against 305 ms with optimized tables, 130 against 246 ms with standard
  ones, 260 against 458 ms written progressive.

### Pixel layouts

- New enum values, for code that switches on them: `PixelChannelOrder.Argb`, `Abgr`, `Alpha` and `Cmyk`;
  `PixelChannelType.Float16` and `Packed`; `AlphaKind.Premultiplied`.
- `PixelLayoutInfo` describes packed layouts such as 5-6-5: a constructor taking the pixel size and channel widths, and the
  `BitsPerPixel` and `ChannelBits` properties. `BytesPerPixel` and `BitsPerChannel` are unchanged for every 1.0 type.
- `IPixelType` gains `FromRgba16` and `ToRgba16` with default bodies, so types written against 1.0 keep compiling.
  Conversions between integer types wider than 8 bits now go through `Rgba16` and are exact; results for the 1.0 types are
  unchanged.
- Writers and color operations handle unknown, packed and premultiplied layouts: PNG and PNM write 8-bit samples for packed
  types no wider than 8 bits, and an unknown layout without alpha is written as RGB. Color operations never read premultiplied
  bytes as straight values.

## Egami.Drawing 1.0.0 (2026-10-18)

The first public release. The API is frozen (PublicAPI.Shipped.txt): later 1.x versions only add to it.

### Canvas, paths and shapes

Over Egami's public API only, it draws antialiased paths, shapes, strokes, clips and images on a canvas. See the
[Drawing guide](docs/articles/guides/drawing.md). Text comes with Egami.Fonts, below.

- `Canvas` is abstract: public calls are checked and tracked (transform, clip bounds, save stack) and each ends in one protected
  hook, so other backends (a PDF page, a recorder) see shapes and pens as data. `RasterCanvas<TPixel>` draws into any pixel type;
  `raster.CreateCanvas()` and the `Draw` operation step (per frame, inside `Within`) are the ways in.
- `Path` (immutable lines, quadratics and cubics with a `FillRule`) and `PathBuilder` with SVG endpoint arcs, tangent arcs, rectangles,
  round rectangles with per-corner radii (`RoundRect`, scaled as CSS does), ovals and polygons; `Contains`, `TightBounds`,
  `IsConvex`, `Reverse` and `Transform` by a matrix or a homography.
- Exact-area antialiasing: every pixel gets its covered area to 1/255, abutting shapes leave no seams, and results are identical at
  any core count. Fills are within a mean level of SkiaSharp and closer than SkiaSharp to the exact area.
- `Stroke` with butt, round and square caps, miter, round and bevel joins and a miter limit; width 0 is a one-pixel hairline.
- Antialiased clips by rectangle, round rectangle or path, intersecting or cutting out; pixel-aligned rectangles are free, and a
  fill through a mask costs about 1.16 times the plain fill.
- `DrawImage` under the transform and clip with Egami's samplers; at whole-pixel placement it equals `DrawImage` in a chain.
- Speed (ms, 1 thread): 1,000 small shapes 4.0, a 4000×4000 star 19.8 (4.8 on 24 cores), 10,000 icons 109, 200 thick curves
  40, 10,000 hairlines 48.

### Path geometry

Path geometry. See [Path geometry](docs/articles/guides/drawing.md#path-geometry).

- Boolean operations on the curves themselves: `Path.Op` with `PathOp` (`Union`, `Intersect`, `Difference`, `Xor`,
  `ReverseDifference`) and shortcuts, `Path.Simplify`, and `PathOps.Combine` for many paths in one pass. Results keep the inputs'
  lines, quadratics and cubics, cut exactly where outlines cross, with outer contours clockwise and holes counterclockwise. Each
  input keeps its fill rule. Area identities hold on 100,000 random cases and 10,000 nearly parallel ones, and results are within
  a mean level of SkiaSharp's PathOps on the 2.6.2 corpus.
- `Stroke.ToPath`: the outline a pen draws, which fills to exactly the stroke's pixels; `simplify: true` removes its overlaps.
  `Path.Offset` grows or shrinks an area with a join.
- `Stroke.Dash` with `DashPattern` (absolute lengths and a phase, as PDF, SVG and Skia; `Scaled` for width-relative patterns),
  received by backends as data and cut along the curves by the raster backend.
- `PathMeasure` and `ContourMeasure`: lengths by adaptive Gauss–Legendre quadrature (within 1e-4 units, and 1e-3 of SkiaSharp's
  PathMeasure), positions, tangents, placing matrices and curve-keeping pieces.
- `PathEffect`: `Dash`, `Corner`, `Trim`, `Jitter` (seeded, the same on every thread and machine), `Stamp` with `StampStyle`,
  `Hatch` and `HatchPath`, combined with `Then` and `Plus`; `path.Apply` or `Stroke.Effect`. Within a mean level of SkiaSharp's
  matching effects.
- SVG path data: `Path.ParseSvg` (every command of SVG 1.1 and 2, compact numbers, arc flags without separators; throws
  `SvgPathException` with the character position, or keeps what comes before an error with `lenient: true`), `TryParseSvg`, and
  `ToSvg` with `SvgPathFormat` (absolute or relative, compact, a precision; relative offsets never drift). Fuzzed for 20 minutes.
- Boolean speed (ms, 1 thread, best of 7): 100 random 12-gon pairs under four operations 28 against SkiaSharp's 39;
  50 curved pairs 12.5 against 4.7; 200 letters unioned 24 against 503.

### Paints and layers

Paints and layers. See [Gradients](docs/articles/guides/drawing.md#gradients),
[Layers](docs/articles/guides/drawing.md#layers) and [Blurs and shadows](docs/articles/guides/drawing.md#blurs-and-shadows).

- Gradients: `LinearGradient`, `RadialGradient`, `ConicalGradient` (two circles, as the HTML canvas, Skia and PDF) and
  `SweepGradient`, with `GradientStop`s, `TileMode` (`Clamp`, `Repeat`, `Mirror`, `Decal`), PDF's one-sided extend
  (`ExtendStart`, `ExtendEnd`), mixing in encoded sRGB, linear sRGB, Oklab or Oklch with CSS Color 4's hue methods
  (`GradientInterpolation`), premultiplied by default, and ordered `Dither` (off by default). Every paint has a `LocalMatrix`.
  Within a mean level of SkiaSharp's gradients on every kind and tile mode.
- `ImagePaint`: an image as a paint, tiled per axis, sampled with Egami's filters and from a `MipChain` level when shrunk; a
  whole-pixel shift copies rows. Within a mean level of SkiaSharp's image shaders.
- `NoisePaint`: SVG feTurbulence's `Fractal` and `Turbulence` (within a mean level of SkiaSharp's noise shaders unstitched) and
  `Simplex`, smoother and exactly tileable.
- `BlendPaint` (two paints with any blend mode), `Paint.WithColorMatrix` (`ColorMatrixPaint`) and `CustomPaint` (rows from C#,
  the same at any core count; vector backends use the raster fallback).
- Layers: `SaveLayer` with `LayerOptions` (`Bounds`, `Opacity`, `BlendMode`, `Filter` as any chain of Egami operations,
  `Backdrop`, `Mask`, `Isolated`) and `SaveLayer(opacity)`; backends get `OnSaveLayer` and `OnRestoreLayer`. Layers are
  premultiplied in the canvas's class and cover only their bounds in the clip, grown by the filter's reach. `SoftMask` with
  `SoftMaskKind.Alpha` or `Luminosity`, a backdrop color and a transfer curve, as PDF soft masks. Within a mean level of SkiaSharp's
  saveLayer with alpha and blend modes.
- `Paint.Blur` with `MaskBlur` and `BlurStyle` (`Normal`, `Solid`, `Outer`, `Inner`), on Egami's fast blur, as Skia's blur mask
  filter (within a mean level of SkiaSharp's in every style); axis-aligned rectangles are blurred exactly from the error
  function. `DrawShadow` with `ShadowOptions`: ambient and spot shadows after Skia's shadow model.
- Speed (ms, 2048 × 2048, 1 thread and 24 cores): a full-frame linear gradient 26 and 3.8;
  radial 22 and 2.9; a tiled image brush 5.6 and 0.8. A full-frame half-opacity
  layer costs 1.38 times the drawing inside it at 1 thread and 1.14 at 24.

### Advanced drawing

Advanced drawing. See [Nine-patches and lattices](docs/articles/guides/drawing.md#nine-patches-and-lattices),
[Meshes and patches](docs/articles/guides/drawing.md#meshes-and-patches), [Recorded drawings](docs/articles/guides/drawing.md#recorded-drawings)
and [the .egdr format](docs/articles/guides/egdr-format.md).

- `DrawImageNinePatch` and `DrawImageLattice` with `Lattice` (x and y divisions, bounds, `LatticeCellKind` and cell colors), as
  Skia's; fixed spans shrink in proportion when the destination is small. The raster backend draws the cells as one mesh, so they
  meet without seams, each sampled inside its own part of the image. `NinePatch.FromAndroid` reads .9.png markers into the
  image, its lattice and its content padding. Within a mean level of SkiaSharp's drawImageNine and drawImageLattice.
- `DrawAtlas` with `SpriteTransform` (Skia's RSXform) and optional colors combined by a blend mode; each sprite blends on its own.
  Within a mean level of SkiaSharp's drawAtlas. 10,000 16-pixel sprites draw in 23 ms.
- `Mesh` (`MeshMode` `Triangles`, `Strip` or `Fan`, with colors, texture coordinates, values and indices) and `DrawMesh`: the
  triangles' union is filled once, antialiased on its outer edge only, so meshes have no cracks; Gouraud colors in the canvas's
  color space, textures mapped through any paint, and per-vertex values mapped through gradient stops for PDF's mesh shadings.
  Within a mean level of SkiaSharp's drawVertices.
- `Patch.Coons` and `Patch.Tensor` with corner colors, values or texture coordinates and `DrawPatch`, cut into triangles until
  they stray less than a quarter of a device pixel, later parts covering earlier ones where a patch folds, as PDF requires.
  Within a mean level of SkiaSharp's drawPatch.
- `PictureRecorder` records any canvas code into an immutable `Picture`: `DrawPicture` replays it under a matrix, with a paint
  that merges it as one layer or as an image cached at the current scale; `Playback`, `ToRaster`. `PicturePaint` tiles a
  drawing as a pattern rendered at the device scale. Within a mean level of SkiaSharp's drawPicture and picture shaders.
- `Picture.Save` and `Picture.Load`: Egami's own documented binary format, .egdr, versioned and chunked, with images as PNG;
  loading checks every count and number, honors `SafetyLimits` and bounds nesting and replay, and has a fuzz target (`egdr`).
- For document backends: `DrawImage` with an `EncodedImage` (a file's bytes, probed and decoded only when needed, so a PDF page
  can embed a JPEG as it is), `DrawAnnotation` with `Annotation` links and destinations as Skia's drawAnnotation, and
  `BeginMarkedContent` and `EndMarkedContent` with `MarkedContent` tags for tagged PDF; hooks `OnDrawEncodedImage` (decodes by
  default), `OnDrawAnnotation`, `OnBeginMarkedContent` and `OnEndMarkedContent` (nothing by default). Pictures and .egdr keep
  them.
- Backends get `OnDrawLattice`, `OnDrawAtlas`, `OnDrawMesh`, `OnDrawPatch` and `OnDrawPicture`, with defaults: images per cell or
  sprite, meshes through the raster fallback, patches as meshes, drawings replayed.
- Fixed: `DrawImage` under a transform that collapses the image threw; it draws nothing. Scaling overlapping `RoundRect` radii
  was not idempotent; scaled radii now round down.

### Text quality, text on a path and color glyphs

Text quality, text on a path and color glyphs. See [Rendering quality](docs/articles/guides/text.md#rendering-quality),
[Text on a path](docs/articles/guides/text.md#text-on-a-path) and [Color fonts](docs/articles/guides/text.md#color-fonts).

- The raster canvas draws `Font.Hinting`, `Subpixel` and `Edging`: each subpixel phase, edging and hinting gets its own cached
  mask; LCD edging renders at three times the resolution along `CanvasOptions.PixelGeometry` with a 5-tap filter, and falls back to
  grayscale with the `Text.LcdFallback` warning where it cannot be drawn (no geometry, a layer, a paint other than solid
  source-over). Synthetic bold and italic draw on every backend. Glyphs whose contours overlap (variable fonts, and instances
  marked so) are merged before rasterizing, so overlaps do not darken their edges.
- `DrawTextOnPath` and `Font.ShapeOnPath` with `TextOnPathOptions` (start offset or fraction, anchor, baseline shift, side,
  wrapping on closed paths), by SVG's textPath rules; the result is a transformed glyph run, so a PDF backend keeps it as text.
  Transformed runs draw on the raster canvas through paths for turned glyphs and masks for the rest.
- Color glyphs draw in color through ordinary canvas calls (clips by glyph outlines, solid and gradient fills, transforms and
  layers with blend modes; images for sbix and CBDT), so every backend gets them; on a raster they are cached as premultiplied
  images per palette and color. The glyph is one group under the paint's alpha; the paint's color fills foreground entries.
  `PictureRecorder` and .egdr files keep color glyphs as the calls they draw with.
- Gates against SkiaSharp 4.153: variable text at 12 to 48 pixels in five fonts and subpixel-positioned text at 9 to 24 pixels in
  four within a mean level of SkiaSharp filling the same glyphs and closer than it to the exact area; COLR v0 and v1 glyphs within
  a mean level of SkiaSharp's own drawing at 24 to 96 pixels, sbix and CBDT within 2. Aliased, LCD, light-hinted and synthetic text
  are recorded against SkiaSharp's nearest settings.
- Speed (ms, 1 thread): a 2,000-word page in Roboto Flex at 16 pixels draws in 20 at its default and at weight 700, width 75 alike;
  a page of 500 COLR v0 emoji in 2.7 cold and 1.6 warm, and of COLR v1 emoji in 15 cold and
  2.1 warm; plain text is within 10% of 2.7.1 (11.0 against 10.7 at 12 pixels).
- Fixed: a curve under a transform so large that rounding split it again and again overflowed the stack.

### Shaped text

- `Canvas.DrawText` takes `ShapingOptions` and draws shaped text (with fallback fonts when the options list them);
  `Canvas.DrawShapedText` draws a `ShapedText` shaped once. Latin text draws as before, at the same speed.

### Paragraphs

- `Canvas.DrawTextLayout` draws a laid-out paragraph in CSS's order (shadows, backgrounds, underlines, glyphs and placeholders,
  line-throughs), skipping lines outside the clip; an ellipsis or a soft hyphen's hyphen is marked content with ActualText.
  `Canvas.DrawText` into a `RectF` with `VerticalAlign` lays out and draws in one call, and `TextLayout.ToPath(origin)` gives a
  `Path`. Drawn paragraphs are within 2 levels of the exact coverage on over 99% of pixels, closer than SkiaSharp, and drawing
  costs at most 10% over drawing the glyph runs alone.

### Document backends

- `LayerOptions.Knockout` for PDF's knockout groups and `DrawImageMask` (hook `OnDrawImageMask`) for its stencil masks, drawn
  exactly by the raster backend; pictures and .egdr keep them (for Egap's PDF renderer).
- `Canvas.RasterizeFallback` scales a paint's mask blur with the raster, so a blur drawn through a PDF page's fallback at
  300 dpi keeps its size; layer filter and backdrop chains run on the raster's pixels as they are (found by Egap's PDF canvas).

### Printing with inks

- `InkCanvas` draws on an `InkRaster` with every `Canvas` call (`InkCanvasOptions`: what RGB means, intent, black point
  compensation): RGB colours, gradients and images convert into the process inks; ink colours print their plates.
  `Clear(InkColor)` and `DrawImage(InkRaster)` are its own. Blend modes, groups (isolated, non-isolated, knockout) and soft
  masks follow ISO 32000-2 plate by plate; every plate is within 2 levels of Ghostscript 10.05's tiffsep on the gate scenes.
- Ink paints: `SolidPaint(InkColor)`, `GradientStop(offset, InkColor)`, `Mesh.WithInks` and `Patch.WithInks`. Every other
  backend draws their appearance.
- `Paint.Overprint` (`Off`, `On`, `NonZero`, PDF's overprint and overprint mode 1): plates a fill does not paint keep what is
  under them. RGB canvases ignore it, as PDF viewers do by default.
- `LayerOptions.ColorSpace`: a layer blends in an RGB or gray space and converts into the inks as it merges; spots stay plates.
- Pictures keep ink paints, overprint and layer colour spaces; .egdr 1.1 holds them in an INKS chunk, which 1.0 readers skip
  to draw the appearances.

### Changes from the previews

Renamed or changed in the 1.0 API review, for code written against the previews:

- `CanvasOptions.ColorGlyphs` is `ColorGlyphRenderer`; `Canvas.ColorGlyphRenderer`, `DrawColorGlyphs` and `DrawRendererGlyphs`
  are `protected`, so other backends draw color glyphs as the raster backend does.
- `OnDrawLattice` is `OnDrawImageLattice`; `OnDrawImageMask` takes its arguments in `DrawImageMask`'s order.
- `EncodedImage.FromBytes` and `FromFile` are `EncodedImage.Load`, from a path, a stream or bytes, as `Raster.Load`.
- `PathOps.Combine` is `Path.Combine`; `Path.Offset` is `Path.Inflate`.
- `Patch.Coons` and `Patch.Tensor` take corner texture coordinates before values, as `Mesh` does; `Patch.ToTensorNet` returns
  read-only memory; `DrawMesh`'s paint is optional, as `DrawPatch`'s.
- `NoiseType` is `NoisePaintKind` (`Fractal`, `Turbulence`, `Simplex`), `NoisePaint.Type` is `Kind`, and the tile parameter is
  `tileSize` everywhere.
- `TextAnchor.Middle` and `VerticalAlign.Middle` are `Center`.
- New hook `OnClear`, so a document backend can write a clear; `GlyphCache.ByteLimit` is documented as process-wide.
- Fixed: a non-isolated layer merged with a blend mode other than source-over blended the backdrop it started from with itself;
  the backdrop's part is now removed first, as PDF's non-isolated groups require (ISO 32000 11.4.8). Found by Egap's renderer.

## Egami.Fonts 1.0.0 (2026-10-18)

The first public release. The API is frozen (PublicAPI.Shipped.txt): later 1.x versions only add to it. Glyph ids stay
`ushort` for all of 1.x.

### Fonts and text on the canvas

A new package, over Egami's public API only, that reads TrueType and OpenType fonts in managed code; Egami.Drawing uses it to draw
text. See the [Fonts and text guide](docs/articles/guides/text.md).

- `Typeface` loads TrueType, OpenType CFF (CID-keyed too), collections and bare CFF streams as PDF embeds them, lazily from one
  block of memory; leniently by default, with `Font.*` diagnostics and documented defaults for missing or damaged tables, or
  strictly. Names in every language, `FontStyle`, `FontEmbedding` (reported, never enforced), cmap formats 0, 4, 6, 10, 12, 13 and
  14 with symbol and Mac Roman fonts, glyph outlines through `IGlyphOutlineSink` (TrueType quadratics, a Type 2 charstring
  interpreter with subroutines, flex and seac), advances, glyph bounds, `FontExtents` by the browsers' vertical-metrics rule, and
  GPOS pair kerning (or the kern table). Every table field, mapped code point, outline point, bound and sampled kerning pair of
  the test fonts equals fontTools'.
- `FontCollection` with `FontCollection.System`, found without native calls (503 installed faces indexed in 152 ms on first use),
  names in any language, CSS Fonts 4 style matching with the synthesis a lighter or upright face wants, and generic families.
- `FontSubsetter` writes TrueType, OpenType CFF or bare CID-keyed CFF subsets with composite and seac closure, dense or kept glyph
  ids and unused CFF subroutines dropped; every subset re-loads with its glyphs unchanged and opens in fontTools and FreeType;
  200 glyphs from a 16 MB CJK font in about 2 ms.
- `Font` (a typeface at an em size in canvas units), `Font.Shape` (cmap, pair kerning, newlines) and `MeasureText`; `GlyphRun`
  keeps the source text and a cluster per glyph. `Canvas.DrawText`, `DrawGlyphRun` and the `OnDrawGlyphRun` hook; small glyphs
  are drawn from `GlyphCache` masks at whole pixels, which changes speed, not pixels; `GetGlyphPath`, `GetTextPath` and
  `GlyphRun.ToPath`. Drawn text is within a mean level of SkiaSharp filling the same glyphs and closer than it to the exact area.
- Speed: nine fonts load in 0.18 ms, 1,000 strings match and measure in 3.3 ms, and a 2,000-word page draws in 15 ms at 12
  pixels.
- Fuzz targets `font`, `cff` and `subset`.

### Web, variable and color fonts

Web, variable and color fonts. See [Variable fonts](docs/articles/guides/text.md#variable-fonts),
[Color fonts](docs/articles/guides/text.md#color-fonts) and [Faces](docs/articles/guides/text.md#faces).

- WOFF and WOFF2 load wherever TrueType and OpenType do (`Typeface.FromFile`, `FromMemory`, `FontLoader`, `FontCollection`
  directory scans): WOFF with the BCL's zlib, WOFF2 with its Brotli decoder and the glyf, loca and hmtx transforms, WOFF2
  collections too. `Typeface.Container` says which container a face came in; `GetWoffMetadata` and `GetWoffPrivateData` return the
  extra blocks. Every decoded table equals fontTools' and the reference woff2 decoder's. Four WOFF2 files load in 15 to 21 ms.
- Variable fonts: `Typeface.VariationAxes` (`VariationAxis`), `NamedInstances` (`NamedInstance`), `IsVariable`, `Variations`, and
  `WithVariations` and `WithNamedInstance`, which return a face at a position sharing the font's memory (positions are cached).
  `FontVariation` with `Weight`, `Width`, `Slant`, `Italic` and `OpticalSize`; avar 1 and 2; gvar with shared and private points,
  intermediate regions, IUP, composites and phantom points; CFF2 with blend and vsindex; HVAR, MVAR and GDEF variation deltas, so
  outlines, advances, extents, kerning and font metrics all vary. Each equals fontTools at 25 positions of five variable fonts.
  Names and PostScript names follow the position.
- `FontCollection` matching picks a position inside a variable family's weight, width and slant ranges by CSS Fonts 4 rules, as
  well as its named instances. `Font.OpticalSizing` (Auto by default) sets the opsz axis to the font size;
  `Font.EffectiveTypeface` is the face drawn.
- Static instances: `SubsetOptions.Variations`, or subsetting a face at a position, writes a static TrueType or CFF font with the
  outlines, advances and metrics at that position and no variation tables, equal to fontTools' instancer; glyphs keep their
  overlaps and are marked OVERLAP_SIMPLE or OVERLAP_COMPOUND as fontTools marks them. They open in fontTools and FreeType. An
  instance subset to 200 glyphs takes under 1 ms.
- Color fonts: `Typeface.ColorFormats`, `Palettes` (`FontPaletteInfo`, from CPAL), `HasColorGlyph`, `TryGetColorGlyph` and
  `TryGetSvgDocument`. COLR v0 layers and the full COLR v1 paint graph (solid, linear, radial and sweep gradients with their color
  lines, glyph and color-glyph references, transforms, composites, clip boxes, variable paints) come as `ColorGlyph` trees with a
  visitor; sbix and CBDT images as `BitmapColorGlyph` with the strike nearest the size. `FontPalette` (Default, Light, Dark, an
  index and color overrides) and `Font.Palette`; `Font.ColorGlyphs` turns color off. Paint trees, colors, clips and images equal
  fontTools'; cycles and graphs deeper than 64 paints are cut with the `Font.BadColorGlyph` warning.
- Rendering settings for canvases: `Font.Hinting` (`FontHinting.Light`: vertical-only snapping to blue zones from CFF or measured
  from TrueType outlines, up to 48 pixels per em; no x value or advance moves), `Font.Subpixel` (quarter-pixel glyph origins, on
  by default), `Font.Edging` (`FontEdging.Antialias`, `Alias`, `Lcd`), `Font.AllowSynthesis` with synthetic bold (an outset by
  the size) and italic (a 14-degree slant), in outlines and bounds too.
- `GlyphRun.CreateTransformed` and `GlyphRun.Transforms` (`GlyphTransform`, Skia's RSXform): a run whose glyphs each have their
  own turn and scale, kept as text.
- `FontOutlines.None` for bitmap-only faces. New warnings `Font.BadContainer` and `Font.BadColorGlyph`.
- Fuzz targets `woff2`, `gvar`, `cff2`, `colr` and `instance`; their first 10-minute runs found five crashes, all fixed and kept as
  regressions, and the reruns were clean.

### Text shaping

OpenType shaping in managed code, a translation of HarfBuzz 14.5.1's. See
[Unicode text and shaping](docs/articles/guides/unicode-text.md).

- Unicode 17.0 in `Egami.Fonts.Unicode`, from Egami's own tables (never the runtime's): `UnicodeData` (categories, scripts and
  script extensions, bidi, joining, combining, Indic, vertical orientation, East Asian width, emoji properties), `Bidi.Resolve`
  (UAX #9 with isolates, brackets and mirroring; `BidiResult.Reorder` for a line), `TextSegmenter` graphemes and words (UAX #29)
  and `Script` with its OpenType tags. Unicode's BidiTest, BidiCharacterTest, GraphemeBreakTest and WordBreakTest pass in full.
- `TextShaper.ShapeRun` shapes one run into a reusable `GlyphBuffer` (glyph ids, UTF-16 clusters, `GlyphFlags`, positions) with
  every GSUB and GPOS lookup type, FeatureVariations, the variation deltas of variable fonts, vertical runs (vmtx, VORG, VVAR) and
  HarfBuzz's script shapers: Arabic and its family (with fallback shaping from the presentation forms), Hebrew, the nine Indic
  scripts, Khmer, Myanmar, Thai and Lao, Hangul and the Universal Shaping Engine. `RunProperties` give the script, BCP 47 language,
  direction, `FontFeature`s (HarfBuzz's syntax: `FontFeature.Parse("liga=0")`) and `ClusterLevel`.
- `TextShaper.Shape` shapes whole text: lines at hard breaks, bidi, script and span runs (`ShapingOptions`, `TextSpan`) and font
  fallback per grapheme cluster (`FontFallback`, `IFontFallbackResolver`, the opt-in `SystemFontFallback`), returning `ShapedText`.
- `Font.Shape` and `Font.MeasureText` take `ShapingOptions` and shape with all of the font's features; text without ligature or
  mark rules gives 2.7.1's glyphs and positions. `GlyphRun` gains `BidiLevel`, `Script` and `Language`.
- `Typeface.Layout` lists scripts, language systems and features and gives `GetClosure`, hb-subset's GSUB closure;
  `SubsetOptions.LayoutClosure` keeps it and the layout tables, for subsets that are shaped again.
- Gates: glyphs, clusters, positions and flags equal hb-shape 14.5.1's on all 276 AOTS tests, 4,974 of HarfBuzz's 4,987
  in-house tests (the rest test fonts without outlines, the Zawgyi encoding, repeated axis tags, other shapers and output Egami
  leaves out) and 24 corpus runs in 15 scripts; the closure equals HarfBuzz's on 1,116 cases. Shaping English, Arabic and
  Hindi pages takes 3.7, 7.5 and 13.4 ms, about half HarfBuzzSharp's speed.
- Fuzz targets `shaping` and `bidi`.
- From the API review: a font with no glyph data (a subset made for shaping) loads with empty glyphs and a `Font.MissingTable`
  warning; `WithVariations` sets every axis of a repeated tag; the cmap subtable is chosen as HarfBuzz chooses it (a symbol
  subtable first, Windows 3.1 Arabic font pages through their private use characters), for drawing and shaping alike.

### Paragraph layout

Wrapped, aligned and interactive text in `Egami.Fonts.Layout`. See
[Paragraph layout](docs/articles/guides/paragraph-layout.md).

- `LineBreaks.Enumerate`: UAX #14 break opportunities (Unicode 17) with CSS's `word-break`, `overflow-wrap` and `line-break`
  strictness and the Chinese, Japanese and Korean rules; LineBreakTest.txt passes in full.
- `Paragraph.Create` takes a string or `RichText` (`RichTextBuilder`: nested `TextStyle` spans and inline `Placeholder` boxes)
  and a `ParagraphStyle`; `Layout(width)` gives a `TextLayout` of `TextLine`s and `LayoutRun`s with shaped glyph runs, per
  character font fallback in CSS's order, bidi per line, alignment and justification (`TextJustify`), tabs and tab stops,
  line heights and struts, soft hyphens, balanced filling, `MaxLines` and `MaxHeight` with an ellipsis, and vertical writing
  (`WritingMode`, `TextOrientation`). `LineFlow` lays out a line at a time at changing widths, for columns and wrap-around.
- Interaction: `HitTest`, `GetCaret` (with a second caret at bidi boundaries and GDEF ligature carets), `MoveCaret`,
  `GetSelectionRects`, word and line boundaries; min-content and max-content widths, ink bounds and placeholder boxes.
- Decorations: underline, overline and line-through, solid, double, dotted, dashed or wavy, with skip-ink, as
  `TextLayout.Decorations`; `TextLayout.ToPath` writes glyphs and decorations to an outline sink.
- Gates: line breaks, line boxes, glyph origins, intrinsic widths, ellipses, hit tests, carets, selections and decoration ink
  equal headless Chromium 129's on a corpus of eleven scripts at five widths and the feature cases (the few differences are
  Chromium's own, listed in the tests). Breaking 1 MB of mixed text takes 17 ms;
  a 2,000-word page at three widths 7.8 ms; 10,000 hit tests 19 ms.
- Fuzz target `paragraph`, and a robustness suite on the same harness.

### Font data for PDF

What a PDF font needs to reach its glyphs, public before Egami.Fonts 1.0. See [Font data for PDF](docs/articles/guides/text.md#font-data-for-pdf).

- `Typeface.GetGlyphName` and `TryGetGlyphByName`: names from a name-keyed CFF font's charset (the Expert and ExpertSubset
  charsets included) or the post table, versions 1, 2 and 2.5.
- `Typeface.CidSystemInfo` (`CidSystemInfo`), `GetCid` and `TryGetGlyphByCid` for CID-keyed CFF, bare or in OpenType.
- `Typeface.CharacterMaps` and `FindCharacterMap`: every cmap subtable as stored (`CharacterMap`, `CharacterMapping`), with
  format 2 newly read; `Typeface.BuiltInEncoding`, a CFF font's own encoding as a platform 7 map, as FreeType gives it.
- `CffStandardStrings`: the 391 CFF standard strings and the Standard and Expert encodings.
- On the 1,723 font programs embedded in Egap's PDF corpus, names, CIDs, subtables and built-in encodings equal FreeType's and
  fontTools' (FreeType's where they differ: the first of overlapping format 4 segments wins, and a code past the font's glyphs
  maps to 0). The Expert Encoding gives code 175 Macronsmall, as pdf.js does, where FreeType repeats Dotaccentsmall.
- Fixes: a CID-keyed CFF font's Font DICT FontMatrix now applies before the Top DICT's, so a font whose Font DICTs scale by
  1/2048 (pdf.js's text_clip_cff_cid.pdf) draws its glyphs at their size rather than about twice it; outlines and advances
  equal FreeType's on every CID-keyed CFF in the corpus. A CFF DICT with a reserved operator (pdf.js's bug1308536.pdf) loads,
  the operator skipped as FreeType, PDFium and pdf.js skip it. A cmap format 6 subtable whose count runs past the table keeps
  the entries there are.
- A `fontdata` fuzz target reads every name, CID, subtable and encoding of what loads; the font targets do too.

### Changes from the previews

Renamed or changed in the 1.0 API review, for code written against the previews:

- Fixed: shaping a run longer than 65,536 characters threw on a thread that had shaped a short run before, because the shaper
  kept the short run's limits. Each run now gets limits from its own length.
- Breaking: `FontCollection.System` is read-only; `Add`, `AddFile` and `AddDirectory` on it throw `InvalidOperationException`.
  To match your own fonts beside the installed ones, call the new `FontCollection.AddSystemFonts` on a collection of your own:
  it copies the installed-font index, and the faces load with that collection's options.
- Breaking: `IndicSyllabicCategory`, `IndicPositionalCategory` and `UnicodeData.GetIndicSyllabicCategory` and
  `GetIndicPositionalCategory` are internal. The shaper still uses them; they were shaping data rather than a public feature.
- `default(Font)` has no typeface: its metrics, advances, `Shape` and `MeasureText` now throw `InvalidOperationException`
  instead of a `NullReferenceException` or `ArgumentNullException` from deeper in.
- `Font.MeasureText(ReadOnlySpan<char>, ShapingOptions?)` measures a slice of a longer text or a reused buffer without making a
  string of it. Measuring a string allocates about 8% less than before.
- `IGlyphOutlineSink`, `IColorPaintVisitor`, `IFontFallbackResolver` and `ITextPaint` are frozen as they are; a member added
  in 1.x comes as a default interface method, so your implementations keep compiling.
- `FontCollection.Families` and `Count` keep the grouped families until the next `Add` or `Refresh`, instead of grouping every
  face on each call.

## Egami.Svg 1.0.0 (2026-10-18)

The first public release. The API is frozen: 1.x versions add to it without breaking your code. See [SVG](docs/articles/guides/svg.md).

- `SvgDocument` loads SVG and SVGZ into an editable tree of `SvgElement`, `SvgAttribute` and text, with a locked-down XML reader:
  internal DTD entities are capped, nothing outside the file is opened unless an `SvgLoadOptions.Resolver` allows it
  (`SvgResolvers.SameDirectory`), and element, depth and size limits come from `SafetyLimits`. A lenient load reports what it
  skips as `Svg.*` warnings; a strict one throws `SvgException` with the line and column. `Save` writes the tree back with its
  declaration, DOCTYPE, comments and foreign namespaces, numbers set in code at `SvgSaveOptions.Precision`.
- Styles cascade with Egami.Css: `style` elements with media queries, the `style` attribute and presentation attributes.
- Drawing follows resvg where SVG leaves a choice: shapes, fills, strokes, paint-order, markers, nested svg, use and symbol,
  linear and radial gradients, patterns, Inkscape's mesh gradients, clip paths, masks, opacity, blend modes, raster and SVG
  images and switch. `Rasterize` draws into a new raster at the document's size, a scale or a target size; `Draw` draws on any
  Egami.Drawing canvas, the whole document or one element by id; `RenderTree` exposes the resolved `SvgNode` tree.
- Text: x, y, dx, dy and rotate lists, tspan, tref and textPath, text-anchor, the baseline properties, letter-spacing,
  word-spacing, textLength and lengthAdjust, decorations, vertical writing and font variations, laid out as resvg lays text
  out and drawn as `SvgTextRun` glyph runs (`SvgRenderOptions.TextAsPaths` draws outlines). `SvgLoadOptions.Fonts`
  (`SvgFontOptions`) gives the fonts: the caller's collection, the document's `@font-face` rules, then the machine's unless
  turned off. SVG 2's wrapped text: `inline-size` lines as 2.8.2's paragraph layout fills them, and `shape-inside` text flowed
  into shapes as Inkscape flows it (16 of 20 samples match Inkscape's export).
- OpenType SVG glyphs: `SvgGlyphRenderer.Instance` draws an SVG table's glyphs in color. Egami.Drawing gains the hook it
  plugs into, `IColorGlyphRenderer` on `CanvasOptions.ColorGlyphs`, asked after COLR version 1 and before COLR version 0,
  sbix and CBDT.
- Filters: every SVG 1.1 primitive, feDropShadow and the CSS filter functions, in linearRGB or sRGB, run in a raster lined up
  with the device pixels (`SvgRenderOptions.FilterScale` sets its resolution on vector canvases). feGaussianBlur is SVG's three
  box blurs on premultiplied colors; feConvolveMatrix and the lighting primitives follow the specification's kernels.
- `SvgCanvas` writes any Egami.Drawing canvas drawing as SVG: paths, strokes and dashes, gradients, patterns, pictures,
  clips, layers with opacity, CSS blend modes and masks, images and text as glyph outlines or `text` elements, with shared
  `defs` (`SvgWriteOptions`). What SVG cannot express is drawn by Egami into an embedded PNG and reported as
  `Svg.FallbackImage`. Read back by Egami.Svg its files draw like the canvas calls, and Chromium and Inkscape open them cleanly.
- `SvgFormat.Info` registers SVG and SVGZ as an Egami format with `EgamiContext.WithFormat`, so `Raster.Load` draws a file at
  its own size (times `SvgDecodeOptions.Scale`) and `Raster.Probe` gives the size without drawing. It is found by its `svg`
  root, opens nothing outside the file, and only reads. Detection now passes data shorter than the longest registered
  signature to every format, as `SignatureMatcher` describes, so short SVG files are found.
- Gates: on resvg's own test suite, 94 to 100% of the shapes, painting, structure, paint-server and masking tests match resvg's
  reference renders (at most 0.5% of pixels differ, allowing a one-pixel shift; deviations are listed with reasons in
  egami-compare), 99% of the filter tests and 98.7% of the text tests (78% of the text tests are also close to
  Chromium's renders); 196 of the 200 corpus files
  match resvg's CLI. Seven of eight mesh samples match Inkscape's export.
- Speed, one thread, on 200 real files: loading and drawing them takes 0.92 s, against 2.0 s for Svg.Skia, 3.1 s for the resvg
  CLI (which also writes PNG; Egami does that in 1.4 s) and 9.5 s for resvg's library with text on (0.69 s with text off).
  resvg's text chapter takes 0.12 s against Svg.Skia's 0.45 s and resvg's 26 s; its filter chapter 0.91 s against 1.25 s and
  12 s.
- A fuzz target for Load, Rasterize and Save (`svg` in tests/Egami.Fuzz); its first runs found image data that was damaged
  after its header made drawing throw, and images are now decoded when the document is read.

## Egami.Css 1.0.0 (2026-10-18)

The first public release. The API is frozen: 1.x versions add to it without breaking your code. See [CSS](docs/articles/guides/css.md).

- Egami.Css parses CSS Syntax 3, matches Selectors 4 over any `ICssElement` tree, cascades with specificity, `!important`,
  custom properties and `var()`, evaluates media queries, and parses colors, lengths, transforms and fonts.

### Pages, boxes and the document properties

- `CssPropertyRegistry.CreateDefault` knows the box properties (`margin`, `padding`, `border` with its sides and
  `border-radius`, `width` and `height` with their `min-` and `max-` forms, `box-sizing`), backgrounds (the `background-*`
  layers and the `background` shorthand), `list-style`, the table properties, `float`, `clear`, `overflow`, the
  fragmentation properties (`break-*`, `orphans`, `widows`, `page` and the legacy `page-break-*` as shorthands) and
  `content` with the counters, each with its value grammar, so invalid declarations are dropped as browsers drop them.
- `@page` is interpreted: `CssPageRule` with `CssPageSelector`s (page type names and `:first`, `:left`, `:right`,
  `:blank`, with their specificity) and `CssPageMarginRule`s for the sixteen `CssMarginBox`es. `CssCascade.CascadePage`
  cascades them for a `CssPage` into a `CssPageStyle`, and `CssPageSize` reads `size`, page size names included.
- `overflow` is now a shorthand of `overflow-x` and `overflow-y`; Egami.Svg reads the two longhands and draws as before.

### Changes from the previews

- `CssAttribute`, `CssPage`, `CssRange` and `CssTransformOrigin` declare their `ToString`, so it is annotated as returning a
  non-null string. The text is the same as before.
- `ICssElement` is frozen as it is; a member added in 1.x comes as a default interface method, as `MatchesPseudoClass` already
  is, so your element trees keep compiling.

## Egami.Metafiles 1.0.0 (2026-10-18)

The API is frozen (PublicAPI.Shipped.txt): later 1.x versions only add to it. It is 0.1.1's API plus one overload; nothing
was removed or renamed.

- `Metafile.Load(ReadOnlyMemory<byte>)` reads a picture already in memory, such as one taken out of a Word or PowerPoint
  file, without wrapping it in a stream.

## Egami.Metafiles 0.1.1 (2026-10-18)

The first release; its API may still change while it is 0.x.

- `Metafile` reads WMF (placeable or not), EMF and EMF+ files and their gzip forms WMZ and EMZ, and plays them onto any
  Egami.Drawing canvas, so pictures from Word, Excel and Visio stay vectors in PDF and SVG output and rasterize on any OS.
  `Draw` stretches the picture's frame to a box as Word does; `Rasterize` draws at a DPI or a size. Kind, size, frame,
  DPI and description come from the header, matching GDI+ and Pillow on 2,106 of 2,111 corpus files (the other five are WMFs
  without a placeable header, sized by their window extent).
- The GDI records play as GDI does: map modes, world transform, pens, brushes, hatches and pattern brushes, paths, clip
  regions, bitmaps and raster operations, gradients and text. Drawn aliased, the test files match Windows GDI within a mean of
  one level and 99% of pixels within 16 levels; text within a looser bound. Text keeps the file's glyph positions in a
  substitute face (Carlito for Calibri, Liberation for Arial, Times New Roman and Courier New, and your own substitutions).
- EMF+ records play as GDI+ plays them: transforms and containers, clips, gradients (path gradients as meshes), pens with
  dashes, compound lines and caps, images (JPEG and PNG passed to PDF unchanged, nested metafiles as vectors), image
  effects, `DrawString` and `DrawDriverString`; dual files draw their EMF+ records, or their GDI part with
  `MetafilePlayback.Gdi`.
- `MetafileFormat` lets `Raster.Load` and `Raster.Probe` read metafiles (opt-in, as SVG). Drawing the 2,111-file corpus
  takes 0.74 times what GDI+ takes.
