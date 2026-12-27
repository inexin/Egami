# Metadata

`raster.Metadata` holds what a file says beside its pixels. It is kept apart from the pixels, survives operations unless an
operation makes it wrong, and is written back by every format that can carry it.

| Item | Read from | Written to |
| --- | --- | --- |
| `Exif` (`ExifData`) | JPEG, PNG (eXIf, and the legacy "Raw profile type" chunks) | JPEG, PNG |
| `Iptc` (`IptcData`) | JPEG (APP13), PNG ("Raw profile type iptc") | JPEG, PNG |
| `Xmp`, `XmpData` | JPEG (with extended XMP), PNG, GIF | JPEG, PNG, GIF |
| `IccProfile` | JPEG, PNG, GIF, BMP (V5) | JPEG, PNG, GIF, BMP |
| `Text` | PNG text chunks, GIF comments, PNM comments, TGA author and comments | The same |
| `Resolution` | PNG, JPEG, BMP | PNG, JPEG, BMP |
| `ColorSpace`, `Gamma` | PNG, QOI, TGA | PNG, QOI |
| `LoopCount`, frame `Delay` | GIF, APNG | GIF, APNG |
| `FormatDetails` | Every format: what only it has | The same format, for round trips |
| `Warnings` | Every reader: what a lenient read recovered from | Never |

[!code-csharp[](../../../tests/Egami.DocSamples/AnimationAndMetadata.cs#metadata)]

To change a file's metadata without decoding and re-encoding its pixels, see
[Editing metadata without re-encoding](metadata-editing.md).

## EXIF

[!code-csharp[](../../../tests/Egami.DocSamples/AnimationAndMetadata.cs#exif)]

Common values have typed properties (`Orientation`, `DateTaken`, `CameraMake`, `CameraModel`, `Location`); any tag can be read
with `TryGet` and written with `Set`. A block you do not edit is saved back byte for byte; an edited one is laid out again, in
tag order. A damaged block keeps its raw bytes and sets `IsDamaged`, and the pixels still load. `ExifData.Parse` reads a block on
its own, capped by `SafetyLimits.MaxMetadataBytes`.

EXIF 3.0 UTF-8 text (`ExifType.Utf8`) reads through `ExifEntry.AsString` and keeps its type. A value of a type Egami does not
know is not read; an edited block is written without it, and `ExifData.Warnings` says so.

## What operations do to metadata

- Rotating, flipping and `AutoOrient` set the EXIF orientation to `Normal` and drop the embedded thumbnail, which would
  otherwise show sideways.
- Resizing and cropping, including your own operations that change the size, update the EXIF pixel dimensions and drop the
  embedded thumbnail, which no longer matches.
- Every geometry operation moves the EXIF `SubjectArea` and `SubjectLocation` with the picture: shifted by crops and pads,
  scaled by resizes, mirrored and turned with flips and rotations, clipped to a crop and dropped when the subject leaves it.
  Their XMP copies, and the XMP `tiff:Orientation`, `exif:PixelXDimension` and `exif:PixelYDimension`, follow the same rules.
  A tag the file does not have is never added.
- Crops, pads, resizes, flips, quarter turns, transposes and `AutoOrient`, and region and reduced loads, move the
  `GeoReference` so every pixel keeps its place on the Earth; a free-angle rotation, skew, perspective transform or warp drops
  it with `Operation.GeoReferenceDropped` (see [GeoTIFF](../formats/tiff.md#what-operations-do-to-the-placement)).
- Color operations change nothing in the metadata.

## Removing metadata

[!code-csharp[](../../../tests/Egami.DocSamples/AnimationAndMetadata.cs#strip)]

## Typed EXIF values

[!code-csharp[](../../../tests/Egami.DocSamples/ApiExamples.cs#exif-values)]

The IFD1 thumbnail decodes as a raster, and a new one is made from any raster. An uncompressed thumbnail does not decode;
`ExifData.Thumbnail` holds its bytes, and an edit keeps them. Crops, resizes, flips and turns drop the
thumbnail, since it no longer shows the image:

[!code-csharp[](../../../tests/Egami.DocSamples/ApiExamples.cs#exif-thumbnail)]

The Windows XP tags (`ExifKey.XPTitle`, `XPComment`, `XPAuthor`, `XPKeywords`, `XPSubject`) and the encoded strings
(`ExifKey.UserComment`, `GpsProcessingMethod`, `GpsAreaInformation`) read and write as text through `ExifEntry.AsString` and
`ExifData.Set`, in the encodings Windows Explorer and cameras use.

EXIF stored somewhere else, such as a database, parses on its own:

[!code-csharp[](../../../tests/Egami.DocSamples/ApiExamples.cs#exif-parse)]

## IPTC

`IptcData` holds IPTC-IIM datasets, as news agencies, stock libraries and Lightroom write them. Each `IptcEntry` has an
`IptcKey` (record and dataset, such as 2:25 for keywords), and typed getters cover the common ones. Values longer than the
IIM specification allows are refused on `Set` and `Add`; long text belongs in XMP. Text that is not ASCII switches the block
to UTF-8; the rasterized caption (2:125) is a bitmap and stays as it is. A block of more than 65,536 datasets is read up to
there and marked damaged.

[!code-csharp[](../../../tests/Egami.DocSamples/ApiExamples.cs#iptc-values)]

IPTC stored somewhere else parses on its own:

[!code-csharp[](../../../tests/Egami.DocSamples/ApiExamples.cs#iptc-parse)]

## XMP

`XmpData` is a parsed XMP packet. Properties are addressed by `XmpName` (a namespace URI from `XmpNamespaces` and a local
name), never by prefix. A property is a simple value, an `XmpArray` (bag, sequence or language alternatives, an
`XmpArrayKind`) or an `XmpStruct`; typed properties cover the Dublin Core, XMP Basic, Photoshop and TIFF values apps use most.
An edited packet is written as canonical RDF/XML with padding; properties Egami does not know are kept, qualified values
included. A character XML cannot hold, such as a vertical tab or an unpaired surrogate, is written as U+FFFD. A property name
that is not an XML name is refused with `ArgumentException`.

[!code-csharp[](../../../tests/Egami.DocSamples/ApiExamples.cs#xmp-values)]

`RasterMetadata.XmpData` is a live view of `RasterMetadata.Xmp`: it parses the packet on first use, and once edited, the
edit is the packet every format saves. JPEG, PNG (an iTXt chunk) and GIF carry XMP.

[!code-csharp[](../../../tests/Egami.DocSamples/ApiExamples.cs#xmp-live)]

Lightroom, Bridge and Windows read the keywords and rating from XMP. For news and stock workflows, set the same keywords in
[IPTC](#iptc) too.

[!code-csharp[](../../../tests/Egami.DocSamples/ApiExamples.cs#xmp-parse)]

## Color space

`RasterMetadata.ColorSpace` says what the file declared about its colors. Egami keeps the declaration and the profile bytes;
it does not convert between color spaces.

[!code-csharp[](../../../tests/Egami.DocSamples/ApiExamples.cs#color-space-hint)]

## Run it

[`samples/Metadata`](https://github.com/inexin/Egami/tree/main/samples/Metadata) is a console app that does what this guide shows on the bundled
images: `dotnet run --project samples/Metadata` writes its results to `./output`.
