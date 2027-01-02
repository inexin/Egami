# TIFF

Egami reads and writes TIFF and BigTIFF, written from the TIFF 6.0 specification, Adobe's technical notes and supplements and the BigTIFF
design note, starting from the reader in Lars's ClassicMac. `TiffFormat.Info` is registered in `EgamiContext.Default`, so
`Raster.Load` recognizes TIFF from its first bytes and `Save("x.tif")` picks the writer. Every page of libtiff's own sample images and of Egami's corpus decodes to the
samples libtiff gives.

`IndexedImage.Load` reads the indices of palette pages of 1, 2, 4 and 8 bits (`TiffReaderOptions.Page` picks the page). The
ColorMap's 16-bit values are rounded to 8 bits. See [Indices a file stores](../guides/palettes.md#indices-a-file-stores).

## Reading

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-load)]

`Load` reads one page: the first full-resolution page, or the one `TiffReaderOptions.Page` names. Reduced-resolution pages,
SubIFD previews and transparency masks are never counted as pages.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-page)]

`LoadAll` returns every full-resolution page, each at its own size and pixel type; with `IncludeReducedPages` the
reduced-resolution pages and SubIFDs come too, each after the page it belongs to.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-pages)]

| Compression | Read |
| --- | --- |
| None, LZW (and TIFF 5.0's bit-reversed LZW), Deflate, PackBits, ZSTD, LZMA | Yes, with the horizontal and floating-point predictors |
| CCITT modified Huffman, Group 3 (1-D and 2-D), Group 4 | 1-bit pages |
| JPEG, old-style JPEG | 8-bit pages, through Egami's JPEG decoder; old-style JPEG is best effort |
| Lossless JPEG (code 7 with SOF3 or SOF11 units) | Gray, RGB and CMYK pages of 2 to 16 bits, each strip or tile decoded to its samples as they are, including DNG's layout of a row as two components half as wide |
| ThunderScan | 4-bit gray |
| SGILog, SGILog24 | LogL and LogLuv pages, as linear `GrayF32` or `RgbF32` |
| WebP | Lossless and lossy, through Egami's WebP decoder |
| JPEG XL (50002, and DNG 1.7's 52546) | Chunky gray, RGB and YCbCr pages of 8 or 16-bit or float samples, lossless and lossy, through Egami's JPEG XL decoder; each strip or tile as its codestream decodes alone. DNG's camera RAW pages (CFA, LinearRaw) are not read |
| LERC | Not yet: `NotSupportedException` names the code. Added on real demand |

Each page loads in the pixel type that fits it. Depths Egami has no type for widen to the next: 2 and 4 bits to 8, 10 to 14 bits
to 16, scaled so the maximum stays the maximum; 24 and 32-bit integers and 16 to 64-bit floats load as float types.

| Photometric | 1 to 8 bits | 9 to 16 bits | Wider or float |
| --- | --- | --- | --- |
| Gray (either polarity) | `Gray8`, `GrayAlpha8` | `Gray16`, `GrayAlpha16` | `GrayF32`; `RgbaF32` with alpha |
| RGB | `Rgb8`, `Rgba8` | `Rgb16`, `Rgba16` | `RgbF32`, `RgbaF32`; `RgbaF16` for 16-bit float |
| Palette | `Rgb8`, or `Rgb16` when the color map needs 16 bits | | |
| CMYK | `Cmyk8`; `Rgba8` with alpha | `Cmyk16`; `Rgba16` with alpha | `RgbaF32` |
| YCbCr, at any subsampling | `Rgb8` | `Rgb16` | |
| CIE Lab, ICC Lab, ITU Lab | `Rgb8` | `Rgb16` | `RgbF32` |

Associated (premultiplied) alpha loads as straight alpha, and `TiffDetails.ExtraSamples` says which kind the file had; extra
samples that are not alpha are dropped with a warning that names `TiffImage.ReadBand`. Signed samples are offset so 0 becomes the
middle value. Lab is relative
to the page's white point, D50 when the file gives none (as Adobe's note and libtiff have it), and converted to sRGB with
Bradford adaptation, as ICC does. Float pages are linear light. CMYK pages keep their ICC profile, so `ConvertColorTo` converts
them through it. JPEG units are read for gray, WhiteIsZero, RGB, YCbCr and CMYK pages; a palette or Lab page with them
throws `NotSupportedException`.

### Bands and signed samples

A page can hold samples that are data rather than color: the bands of a multispectral GeoTIFF, which GDAL writes as a gray page
whose samples past the first are extra samples of unspecified meaning, or an elevation model of signed 16-bit heights. `Load`
reads such a page by its photometric tag, as libtiff's RGBA reader does: the first band as gray, the rest dropped with
`Tiff.ExtraSamplesDropped`. `TiffDetails.BandCount` says how many samples each pixel has, and `TiffImage.ReadBand` reads any one
of them, 0 for the first (GDAL's band 1), into a `Raster<GrayF32>` of the values as stored: not scaled, signed values negative,
floats as they are. 8, 16 and 24-bit integers are exact; 32-bit integers above 2²⁴ in magnitude round to the nearest float.
Chunky and planar pages, strips and tiles and every compression whose samples are stored as values are read; JPEG, WebP and JPEG
XL units, subsampled YCbCr and SGILog are not. The raster carries the page's metadata, so it saves back placed.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-bands)]

`TiffImage.WriteBands` writes gray rasters as the bands of one page, the way GDAL writes them, stored as `TiffBandType` says:
`UInt8`, `Int8`, `UInt16`, `Int16`, `UInt32`, `Int32` or `Float32`. Integer types round to the nearest (halves away from zero) and
clamp to their range, NaN as 0; with no type, the first band's `TiffDetails` decides, so bands read with `ReadBand` go back as
they came. The compression, predictor, tiles and layout come from `TiffWriterOptions`, among the compressions that keep values
exactly; the geo-reference, no-data value and GDAL metadata come from the first band.

`Load` offsets signed samples so 0 is the middle value, which keeps every operation working. When a raster loaded from signed 8
or 16-bit gray, RGB or CMYK samples is saved at that depth with a lossless compression, the writer offsets them back and writes
SampleFormat 2, so a load and save keeps the file's meaning. JPEG, WebP and JPEG XL pages, palettes and other depths are written
unsigned. Setting `TiffDetails.SampleFormat` to `UnsignedInteger` writes the offset values unsigned instead.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-signed)]

## Writing

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-save)]

| Option | Default | Does |
| --- | --- | --- |
| `Compression` | the TIFF source's, else `Deflate` | `None`, `Lzw`, `Deflate`, `Zstd`, `Lzma`, `PackBits`, `CcittGroup3` and `CcittGroup4` (1-bit), `Jpeg` (8-bit gray, RGB and CMYK; lossless JPEG at `Quality` 100, 8 and 16-bit), `Webp` (lossless at `Quality` 100, else lossy), `JpegXl` (gray, RGB and RGBA at 8 or 16 bits or float; lossless unless `JxlDistance` is set) |
| `CompressionLevel` | 6 (1-bit: 7) | Deflate level, 0 to 12, written by Egami's own encoder (a libdeflate port). Left unset, 1-bit pages use 7, which is what GDAL's default level 6 is in libdeflate: at 6 they come out noticeably larger than GDAL's |
| `ZstdLevel` | 9 | Zstandard level, 1 to 22, as libtiff's `ZSTD_LEVEL` |
| `LzmaPreset` | 6 | LZMA preset, 0 to 9, with xz's meanings, as libtiff's `LZMA_PRESET` |
| `Predictor` | the source's, else `Horizontal` for integers and `FloatingPoint` for floats | For LZW, Deflate, Zstd and LZMA; `None` turns it off |
| `Quality` | 75 | JPEG and lossy WebP quality; 100 writes lossless JPEG or lossless WebP |
| `JxlDistance` | `null` (lossless) | JPEG XL distance of lossy units, 0.1 to 25, as cjxl's `-d` and GDAL's `JXL_DISTANCE`; 1.0 is visually lossless |
| `JxlEffort` | 5 | JPEG XL effort, 1 (fastest) to 10 (smallest), as cjxl's `-e` and GDAL's `JXL_EFFORT` |
| `TileSize` | the source's, else strips of about 64 KB (1 MB for JPEG XL) | A multiple of 16, up to 65,536, writes square tiles; 0 forces strips. A tile row over about 2 GB throws `ArgumentException` |
| `Layout` | `Classic` | `Big` writes BigTIFF; `Auto` switches when the pixels pass 4 GB; `Classic` throws before writing when they would |
| `Reduce` | `false` | Writes the smallest exact form: 1 bit, gray, a palette of up to 256 colors, or 8 bits from 16 |
| `AssociatedAlpha` | `false` | Writes straight alpha premultiplied (ExtraSamples 1) |
| `ParallelCompression` | `false` | Compresses strips and tiles on several threads; the file is the same |
| `CloudOptimized` | `false` | Writes a Cloud Optimized GeoTIFF; see [Cloud Optimized GeoTIFF](#cloud-optimized-geotiff) |
| `OverviewFilter` | `null` (`Bicubic`) | The filter each COG overview is made with; palette and 1-bit pages always pick with `Nearest` |
| `OverviewCount` | `null` (halve until one tile holds it) | How many COG overviews to write; 0 writes none |

Every pixel type is written at its own depth: gray and RGB at 8 and 16 bits with or without alpha, `GrayF32`, `RgbF32`,
`RgbaF32` and `RgbaF16` as floats, `Cmyk8` and `Cmyk16` as separated, premultiplied types as associated alpha; packed types widen
to 8 or 16 bits. The writer is deterministic and little-endian, except that re-saving a big-endian TIFF keeps its byte order, as
it keeps the source's compression, predictor and tiling. A JPEG, WebP, JPEG XL or CCITT source keeps its compression only while no
operation has changed the pixels, so a lossy file is never compressed twice by accident; a lossless JPEG source keeps it always. `Raster.SaveAll` writes several rasters
as pages.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-fax)]

Group 4 is the usual choice for scanned text; it takes 1-bit pages only, so threshold first or set `Reduce`.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-zstd)]

ZSTD (code 50000, libtiff's and GDAL's) is lossless like Deflate. In Egami's benchmarks a TIFF loads about as fast as with
Deflate (the predictor and the pixel conversion take most of the time); level 3 writes about as fast as Deflate's default and
level 9 (the default) a little smaller than it, while on flat images such as screenshots the files are a third smaller. Higher
levels write smaller and slower. Egami's
Zstandard codec is its own managed code from RFC 8878: one frame a strip or tile, with the content size and no checksum, as
libtiff writes. Up to level 15 it follows libzstd's settings and stays within 5 % of its size; from 16, where libzstd switches to
optimal parsing, Egami's files are a few percent larger. libtiff and GDAL read Egami's ZSTD files and Egami reads theirs.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-lossless-jpeg)]

Lossless JPEG (ITU-T T.81 annex H) keeps 8 and 16-bit gray, RGB and CMYK as they are: RGB is not turned into YCbCr, and inks are
stored as they are, not inverted. Each strip or tile is a whole SOF3 stream with its own Huffman tables and the predictor that
codes it smallest, so `ParallelCompression` applies and there are no JPEGTables. It is the coding DNG uses for camera RAW data;
libtiff's JPEG codec does not read it, so choose Deflate, ZSTD or LZMA for files other TIFF readers must open. Float pages are
written at 16 bits and alpha is refused, as with baseline JPEG.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-lzma)]

LZMA (code 34925) writes the smallest lossless files, at a cost: on Egami's 2048 by 1536 photo benchmark, preset 6 is 18 %
smaller than Deflate and 16 % smaller than ZSTD 19, but loads about eight times slower and writes about twenty times slower than
Deflate. It suits archives that are written once and read rarely. Each strip or tile is an xz stream, as libtiff writes it: the
delta filter over whole samples, then LZMA2, with no check; Egami's codec is its own managed code from the xz format
specification. Presets 0 to 9 follow xz, with the dictionary cut to the strip, so a 64 KB strip never asks for a 64 MB
dictionary; Egami's files are within 4 % of liblzma's size at every preset. libtiff and GDAL read Egami's LZMA files and Egami
reads theirs. Some libtiff builds (Alpine's, for one) leave LZMA out and cannot open them.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-jxl)]

JPEG XL (code 50002, GDAL's) stores each strip or tile as a bare JPEG XL codestream, coded by Egami's own JPEG XL encoder:
lossless (Modular) by default, so every sample comes back exact, or lossy (VarDCT) at `JxlDistance`, with alpha kept exact. It
takes gray, RGB and RGBA at 8 or 16 bits or float; half floats are written as single floats and premultiplied pixels as straight
alpha. CMYK is refused, and `Reduce` writes no palette or 1-bit page, as with WebP. Each unit is a codestream of its own, so
strips hold about 1 MB of rows and tiles of 256 or more code best; `ParallelCompression` encodes several units at once. On
Egami's test photos, lossless tiles of 256 at effort 5 come out within 1 % of GDAL's (libjxl's) size at the same effort. GDAL
reads Egami's JPEG XL TIFFs and Egami reads GDAL's; libtiff alone does not read JPEG XL, so most other TIFF readers cannot open
them.

Files are checked against libtiff (no tiffinfo warnings, identical samples), ImageMagick and Pillow, and open in Windows' WIC
except for BigTIFF and tiled gray-with-alpha or 16-bit CMYK, which WIC does not read from any writer.

## Format details and metadata

The tags EXIF defines (ImageDescription, Make, Model, Orientation, Software, DateTime, Artist, Copyright and the rest) and the
EXIF, GPS and Interoperability sub-IFDs become `RasterMetadata.Exif`, so converting a TIFF to JPEG keeps them. ICC profiles, XMP,
IPTC (or the IPTC in Photoshop's resources) and the resolution are read too. `TiffDetails` describes each page: its
`TiffCompression`, `TiffPredictor`, `TiffPhotometric`, `TiffSampleFormat`, `TiffByteOrder` and `TiffLayout`, strips or tiles, and
`TiffExtraSample` kinds. GeoTIFF's tags become `RasterMetadata.GeoReference` (below). Tags Egami does not map, such as DNG's and
private ones, are kept as `TiffTag` values in `OtherTags` and written back by the TIFF writer, except tags that hold offsets to
structures Egami cannot move.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-details)]

## GeoTIFF

A GeoTIFF says where the raster lies on the Earth. Egami reads it as OGC GeoTIFF 1.1 (OGC 19-008r4) defines it, 1.0 files
included, into `RasterMetadata.GeoReference`, and `Raster.Probe` gives the same `GeoReference` in `RasterInfo` without decoding
pixels. `GeoReference.Transform` is a `GeoTransform`, the six numbers that map a pixel's column and row to model X and Y: from a
tie point and ModelPixelScale, or from ModelTransformation when the raster is rotated. `TiePoints` keeps every `GeoTiePoint` as
read; several with no scale are ground control points and leave `Transform` empty. `GeoReference.Crs` is a `GeoCrs`: the
`GeoModelType` and the EPSG codes of the projected, geodetic and vertical CRS, their citations and units. `RasterSpace` says
whether a pixel is an area or a point (`GeoRasterSpace`). `Keys` holds every `GeoKey` (codes, numbers or text, by
`GeoKeyType`), user-defined and private keys included, so nothing is lost; `GeoKeyIds` names the keys the standard defines, and
`Crs` and `RasterSpace` read and write those keys. GDAL's `GDAL_NODATA` becomes `NoData` (NaN and infinities included), and
`GDAL_METADATA` becomes `GdalMetadataItem` values in `GdalMetadata`. [Map images](../guides/map-images.md) is a guide to using them, from code and from
`egami info`.

Egami has no EPSG database: codes are kept and written as they are, and `GeoCrs.FromEpsg` tells geographic codes (4001 to 4999,
but for the projected ones EPSG numbers there, such as 4647) from projected ones by number; `GeoCrs.Geographic` and `GeoCrs.Projected` say it outright. A reduced-resolution page or COG
overview without tags of its own gets its full page's reference, scaled to its size.

The TIFF writer writes the reference back: a tie point and pixel scale when north is up, ModelTransformation otherwise, the
keys sorted by id with their double and ASCII pools, and GDAL's tags. A loaded file keeps its GeoKey version, and its tags'
values come back byte for byte; a new one is written as 1.0, or 1.1 when it has a vertical CRS. Saving to a format without geo
support reports the loss as `Save.MetadataDropped`. Damaged geo tags are a warning that skips the damaged part
(`RecoveryMode.Strict` throws), and they count against `SafetyLimits.MaxMetadataBytes`.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#geotiff-write)]

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#geotiff-read)]

### Cloud Optimized GeoTIFF

`TiffWriterOptions.CloudOptimized` writes a Cloud Optimized GeoTIFF (COG), laid out as GDAL's COG driver lays one out, so a
reader that fetches byte ranges over HTTP reads any area at any zoom level with a few requests:

- tiles of 512 pixels unless `TileSize` says otherwise (0, strips, throws);
- overviews in the main chain of IFDs right after the full image, each half the one before, rounded down as GDAL's COG driver
  does, until one tile holds it, or `OverviewCount` of them, with the full image's pixel type, samples and compression, made
  from the level above with `OverviewFilter` (Catmull-Rom `Bicubic` by default, straight alpha weighing the colors as a resize
  does; `Box` weighs the share of each source pixel a pixel's area covers; `Nearest`, and palette and 1-bit pages, take the
  pixel under each pixel's centre, the top-left of each 2 × 2), leaving out the samples equal to the `GeoReference`'s
  `NoData` value (see below);
- every IFD and its values before any pixel data, the full image's EXIF, GPS and Interoperability sub-IFDs after them, then
  the tile offset and byte count arrays, then the tiles: the smallest overview's first and the full image's last, each level in
  row order;
- GDAL's structural metadata after the header (LAYOUT=IFDS_BEFORE_DATA, BLOCK_ORDER=ROW_MAJOR, BLOCK_LEADER=SIZE_AS_UINT4,
  BLOCK_TRAILER=LAST_4_BYTES_REPEATED), each tile's byte count before it and its last 4 bytes after it;
- the `GeoReference` and the other metadata in the full image's IFD only, as OGC's COG standard asks, but for GDAL_NODATA,
  which each overview carries too, as GDAL writes it; each overview is a reduced-resolution page (NewSubfileType 1) whose
  reference a reader scales from the full image's;
- edge tiles padded with zeros past the image, as GDAL pads them (a plain tiled TIFF repeats the last column and row).

The file is BigTIFF when `Layout` is `Big`, or when it would pass 4 GB; `Classic` acts as `Auto` here. A COG holds one image,
so `Raster.SaveAll` with more than one throws. Overviews are made as rows arrive, each from the level above, so `Save`,
`SaveAsync`, a `RasterEncoder` and `TiffImage.WriteBands` all write COGs. The compressed tiles wait until the image ends, since
only then is every offset known: in memory up to 256 MB, then in a temporary file in the system's temp folder, opened to be
deleted when it is closed, so it goes when the save ends, fails or is cancelled. The file written is the same either way.
Nothing is patched afterwards, so a stream that cannot seek is written straight through. With `ParallelCompression` the
overviews are filtered on several threads as well as every level's tiles compressed, and the file is again the same.

With a no-data value (`GeoReference.NoData`, GDAL_NODATA), samples equal to it weigh nothing in the overviews, and neither does
NaN; integer and float samples alike, the value compared in the stored precision. An overview pixel whose filter reaches no
no-data sample is weighed as without one. One whose filter does takes only the filter's positive weights, renormalised over the
valid samples, so an elevation model's edge neither bleeds the no-data value into the valleys nor overshoots; one with no valid
sample under those weights, or none among the source pixels it covers itself (its 2 × 2), is the no-data value, as GDAL makes
it. A pixel made from valid samples that would be stored as the no-data value takes the nearest other value of the sample
type, so it stays valid. Alpha is never a no-data sample and weighs the colors as before. `Nearest` picks samples, no-data or
not.

Reading a COG needs nothing special: `ReaderOptions.MinimumSize` picks the overview that serves it (sized rounded up or
down, so GDAL's COGs and older Egami ones alike; a level a pixel short of the reduced size repeats its last column and row) and `ReaderOptions.Region`
reads only the tiles it touches. `TiffDetails.IsCloudOptimized` says whether a loaded file declared itself a COG and its IFDs
bear that out, and `TiffImage.CheckCloudOptimized` checks a file's whole layout, every tile's leader and trailer included, as
GDAL's validate_cloud_optimized_geotiff.py does: `CloudOptimizedCheck` lists the errors and warnings and the sizes of the
overviews.

[!code-csharp[](../../../tests/Egami.DocSamples/MapImages.cs#map-cog)]

#### Reading a COG over HTTP

`HttpRangeStream` (in `Egami.Streaming`) is a read-only, seekable stream over a file on a web server, read with HTTP range
requests through `System.Net.Http`; give it an `HttpClient` of your own for headers, a proxy or timeouts. `Raster.Load`,
`Raster.Probe`, their asynchronous forms and `RasterDecoder` read only the bytes they need from it, so a window or an overview
of a large COG comes in a few requests:

| Read | Requests | Bytes |
| --- | --- | --- |
| `Raster.Probe` | 1 | 64 KB |
| a 512 × 512 `Region` on tile boundaries | 2 | 64 KB and the one tile |
| a 512 × 512 `Region` across four tiles | 3 | 64 KB and two rows of two tiles |
| `MinimumSize` that picks a small overview | 1 or 2 | 64 KB, and its tiles when they lie past it |
| `MinimumSize` that picks an overview of n rows of tiles | n + 1 | 64 KB and the overview's tiles |

Measured on a 20000 × 20000 RGB COG with Deflate (517 MB, 512-pixel tiles). The first request asks for 64 KB, what Egami reads
first to tell a file's format: a COG's header, IFDs and tile arrays fit in it up to a few thousand tiles, and the smallest
overviews often do too; the response's Content-Range gives the file's length. A load asks for all the tiles of a row of tiles
it needs at once (tiles less than 64 KB apart join), one request per row of tiles; every other read that misses the cache asks
for at least 16 KB, and a read from start to end (a PNG, say) doubles its requests up to 4 MB. Up to 64 MB of fetched bytes stay
cached. A server that answers a range request with the whole file is read whole up to 16 MB, else the stream throws
`NotSupportedException`; a file whose strong ETag changes while it is read gives an `IOException`. `RequestCount` and
`BytesReceived` say what a read cost.

`SafetyLimits.MaxPixels` limits the pixels a read decodes: for a `Region` or `MinimumSize` read of a tiled or stripped TIFF,
the tiles or strips the read touches in the page it reads, so a 512 × 512 window or an overview of a 20000 × 20000 COG loads
with the default limits, while loading the whole of it breaks the limit. `MaxWidth` and `MaxHeight` apply to the whole image,
and `Raster.Probe` checks only those.

[!code-csharp[](../../../tests/Egami.DocSamples/MapImages.cs#map-remote-window)]

### What operations do to the placement

Operations keep every pixel where it lies on the Earth. A step that keeps rows and columns along the axes changes the transform
to match: a crop or `ReaderOptions.Region` moves the origin to the new first pixel, a pad moves it out by the anchor's offset,
a resize, `Fit`, `Cover` or `ReaderOptions.MinimumSize` (a reduced or pyramid decode) scales the pixel size while the image's
outer edges stay on the same ground, and flips, quarter turns, transposes and `AutoOrient` turn or mirror the transform. A
PixelIsPoint raster's first pixel centre moves by the half pixel a resize brings. Ground control points move to their pixels'
new raster positions. A turned or mirrored image is no longer north up, so the TIFF writer stores it as ModelTransformation.

A free-angle `Rotate`, `Skew`, `Transform` other than a scale, `QuadDistort`, `Warp`, `Offset`, `Tile` and your own operations
that change the size cannot be followed: the reference is dropped and the chain reports `Operation.GeoReferenceDropped`. Color,
tone and filter operations leave it as it is. Each page of `LoadAll` has its own reference and moves it with its own pixels.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#geotiff-operations)]

### Coordinates, latitude and longitude

`GeoReference.PixelToModel` and `ModelToPixel` convert between pixel and model coordinates. Pixel coordinates count from the
image's top-left corner, so pixel (i, j) covers (i, j) to (i + 1, j + 1) and its centre is (i + 0.5, j + 0.5), as GDAL counts
them; a PixelIsPoint raster's half pixel is applied for you. `ModelBounds` gives the model rectangle of the four corners, and
`GeoTransform.Apply` and `Invert` work on raster space as the file defines it. A file with ground control points and no
transform is fitted by least squares to an affine map (exact for three points, approximate between more); fewer than three, or
points on one line, give `null`. A transform that cannot be inverted gives `null` from `ModelToPixel`.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#geotiff-coordinates)]

`ToLatLong` and `FromLatLong` convert to and from latitude and longitude for the coordinate systems Egami knows without an EPSG
database (`SupportsLatLong` says whether the reference uses one); for any other CRS they return `null`:

| EPSG | System | How |
|---|---|---|
| 4326 | WGS 84 geographic (model X is longitude, Y latitude, in degrees) | as is |
| 3857 | Web Mercator | spherical Mercator on WGS 84's semi-major axis (Snyder 1987); latitudes clamped to ±85.0511° |
| 32601–32660, 32701–32760 | WGS 84 / UTM zones 1–60 north and south | transverse Mercator, Krüger's series to sixth order (Karney 2011) |
| 25828–25838 | ETRS89 / UTM zones 28–38 north | the same on the GRS 80 ellipsoid |

Units must be metres (projected) or degrees (geographic). No datum shift is made: ETRS89 is taken as WGS 84, which it is to
under a metre in Europe. Krüger's series is accurate to a few nanometres within 3,900 km of the central meridian, and a round
trip from latitude and longitude to UTM and back is within 5 nm.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#geotiff-latlong)]

`NoData` and the `GdalMetadataItem`s keep everything GDAL writes: dataset and per-band items (`Band`), their `Role` (GDAL's
`offset`, `scale`, `unittype`, `description` and others) and `Domain`. They are written as XML, which cannot hold control
characters other than tabs and line breaks: saving an item with another one in its name, value, role or domain throws
`ArgumentException`.

### World files

A world file is an Esri sidecar of six numbers that places an image without geo tags: scan.tfw beside scan.tif, photo.jgw beside
photo.jpg, map.pgw beside map.png, or a .wld. `WorldFile` reads, parses and writes one (`ToGeoTransform`, `FromGeoTransform`,
`FromGeoReference`, `SidecarPaths`, `FindSidecar`); numbers use the invariant culture, blank lines and spaces are ignored, and
anything but six finite numbers is a `CorruptDataException`. A world file names no CRS, so `GeoReference.FromWorldFile` gives a
reference without one. Both directions are opt-in: `ReaderOptions.ReadWorldFile` makes `Load`, `LoadAll` and `Probe` with a path
use the sidecar when the image has no reference of its own (a GeoTIFF's tags win; a damaged sidecar is a `WorldFile.Damaged`
warning, an error with `RecoveryMode.Strict`), and `WriterOptions.WriteWorldFile` makes `Save` to a path write one.

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#world-files)]

## Memory and damaged files

Only the strips or tiles a read touches are decoded, a band at a time, and rows are converted from the band as they are asked
for, so a region or a reduced decode of a large tiled file reads only the tiles it needs. Uncompressed strips in memory are read
where they lie. A stream that cannot seek is read whole first, since a TIFF's index often comes last; the bytes count against
`SafetyLimits.MaxTotalBytes`. Every IFD offset is checked against the file and against loops, and a strip or tile that decodes
short is padded with zero samples and noted in one warning per page (`RecoveryMode.Strict` throws instead). A page of more than 32
samples a pixel decodes all of them whichever are kept, so those bytes too must fit `SafetyLimits.MaxTotalBytes`: the whole
page's when it is chunky, those of the strips or tiles a read touches when it is planar. `TiffImage.ReadBand` reads one band of
a planar page without the others.

## Recipes

Short answers to common tasks in this area. Each one compiles and runs in Egami's test run.

### Split a multi-page scan into PNGs

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-split)]

Each page keeps its own size and pixel type; see [Reading](#reading).

### Read and write the bands of a multi-band GeoTIFF

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-bands)]

Each band is a `Raster<GrayF32>` of the values as stored; see [Bands and signed samples](#bands-and-signed-samples).

### Combine pages into one TIFF

[!code-csharp[](../../../tests/Egami.DocSamples/Tiff.cs#tiff-save-all)]
