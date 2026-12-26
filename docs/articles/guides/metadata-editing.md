# Editing metadata without re-encoding

`Raster.EditMetadata` changes what a JPEG, PNG, APNG, WebP, GIF, TIFF, DNG, Photoshop (PSD, PSB), AVIF, HEIC or JPEG XL
file says about itself and copies its pixels byte for byte, so nothing is lost to another round of compression. `Raster.ReadMetadata` reads that information, in any format Egami loads, without decoding a pixel. Both
use the same [`RasterMetadata`](metadata.md) as `Raster.Load`.

## Reading

[!code-csharp[](../../../tests/Egami.DocSamples/MetadataEditing.cs#read)]

[!code-csharp[](../../../tests/Egami.DocSamples/MetadataEditing.cs#read-async)]

A few details only a decode finds, such as some formats' comments in `FormatDetails`, may be missing. SVG, metafiles and
other vector formats are not read this way.

## Editing a file

[!code-csharp[](../../../tests/Egami.DocSamples/MetadataEditing.cs#edit-file)]

The file is never changed in place. Egami writes a new file beside it and then puts that file in its place in one step, so a
crash or an exception leaves the original as it was. When nothing changes, the file is not touched.

Blocks you leave alone keep their exact bytes. A block you set to `null` or empty is removed. Edited EXIF is laid out again, with
the camera's maker note at its old offset, so the offsets inside it stay right.

## Setting a value everywhere it belongs

EXIF, XMP and IPTC often have a place for the same value, and programs disagree about which to read. The `Set…` methods on
`RasterMetadata` keep them in step, following the Metadata Working Group's guidelines: they write EXIF and XMP, and IPTC only
when the file already has it. Setting `Exif`, `XmpData` or `Iptc` yourself changes that block alone.

[!code-csharp[](../../../tests/Egami.DocSamples/MetadataEditing.cs#helpers)]

| Method | EXIF | XMP | IPTC, if present |
| --- | --- | --- | --- |
| `SetCopyright` | Copyright | dc:rights | Copyright notice |
| `SetArtist` | Artist (and XPAuthor) | dc:creator | By-line |
| `SetDescription` | ImageDescription | dc:description | Caption |
| `SetKeywords` | XPKeywords, if present | dc:subject | Keywords |
| `SetRating` | Windows rating tags, if present | xmp:Rating | |
| `SetDateTaken` | DateTimeOriginal and its offset | photoshop:DateCreated | Date and time created |
| `SetOrientation` | Orientation | tiff:Orientation, if present | |
| `RemoveGps` | The GPS tags | exif:GPS… | |

The same methods work on a raster you loaded, before you save it.

## Streams

[!code-csharp[](../../../tests/Egami.DocSamples/MetadataEditing.cs#edit-stream)]

Passing a `RasterMetadata` instead of a callback makes the selected blocks say what it says:

[!code-csharp[](../../../tests/Egami.DocSamples/MetadataEditing.cs#copy-metadata)]

## Options and results

[!code-csharp[](../../../tests/Egami.DocSamples/MetadataEditing.cs#options)]

[!code-csharp[](../../../tests/Egami.DocSamples/MetadataEditing.cs#result)]

## From the shell

The [egami command](../cli/index.md#metadata) does the same without any code:

```sh
egami metadata show photo.jpg
egami metadata set photo.jpg --in-place --copyright "Ada Lovelace" --date-taken 2026-05-17T14:30:00+02:00
egami metadata set "photos/*.jpg" -o shared/{name}.jpg --remove-gps
egami metadata strip photo.jpg -o clean.jpg --keep icc
```

`set` takes `--copyright`, `--artist`, `--description`, `--date-taken`, `--keywords`, `--rating`, `--orientation` and
`--remove-gps`. `strip` and `copy` edit the file the same way when the output keeps its format.

## With an AI assistant

[`egami mcp`](../cli/assistants.md) serves the same commands as the tools `metadata_show`, `metadata_set`, `metadata_strip`
and `metadata_copy`, with the options in snake case (`remove_gps`, `date_taken`, `in_place`). Their results hold the lines
and warnings the command prints, and they read and write only the folders the assistant may use.

## What each format holds

| Block | JPEG | PNG, APNG | WebP | GIF | TIFF, DNG | PSD, PSB | AVIF, HEIC | JPEG XL |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| EXIF | yes | yes | yes | no | yes | yes | yes | yes |
| XMP | yes | yes | yes | yes | yes | yes | yes | yes |
| IPTC | yes | as ImageMagick stores it | no | no | yes | yes | no | no |
| ICC profile | yes | yes | yes | yes | yes | yes | yes, not in sequences | read only |
| Text | comments | any key | no | comments | no | no | no | no |
| Orientation | yes | yes | yes | no | yes | yes | yes | read only |
| Resolution | yes | yes | in EXIF | no | yes | yes | no | no |

A block the format has no place for is left out and reported, for example as `Metadata.ExifNotStored` when `SetCopyright`
edits a GIF, which keeps the XMP copy.

## JPEG

- Everything from the first scan to the end of the file is copied byte for byte, including images after the first (HDR gain
  maps, depth maps, motion-photo video). The Multi-Picture Format index is updated to point at them.
- `MetadataEditOptions.KeepOtherData = false` leaves out those images and the segments that are not metadata, such as a
  camera's own, and `DroppedOtherData` says that it did. `egami metadata strip` without `--keep` does this. A strip that
  keeps a block keeps them: a gain map counts as part of the image, but one that is described in XMP may not be applied once
  the XMP is removed (`Metadata.GainMapMetadataRemoved`).
- XMP too big for one segment is split into standard and extended XMP, and read back whole.
- `Resolution` goes into the JFIF segment, and into EXIF's resolution tags when the file has them.
- A comment is the `Text` key `"Comment"`. JPEG has no place for other keys (`Metadata.TextNotStored`).
- A segment holds 64 KB, so a bigger EXIF block is refused with `InvalidOperationException`.

## PNG, WebP and GIF

- Image data and animation frames are copied byte for byte, as is every chunk or block the edit does not replace.
- A PNG's new chunks go where the specification wants them, with their own checksums. A file with a cICP chunk keeps it,
  and readers use it instead of a new ICC profile (`Metadata.IccOverridden`).
- A simple WebP file that gains metadata gets the extended header (VP8X).
- A GIF87a file that gains an extension becomes GIF89a.
- A stream that cannot seek is read into memory first; JPEG needs no seeking.

## TIFF and DNG

- Nothing moves. The changed image directory (IFD) and its new values go at the end of the file, and what the old ones held is
  zeroed unless something else in the file points at it. Strips, tiles, SubIFDs and maker notes keep their offsets.
- Editing a file again reuses the zeroed end of it, so the file does not grow with each edit. Zeros left in the middle stay;
  saving the raster again removes them.
- The page `Load` reads is edited: the first full-resolution page. Other pages keep their own metadata.
- IPTC goes in its own tag, and in the Photoshop block too when the file holds it there.
- Orientation and resolution say how the pixels are shown: removing the EXIF block leaves them.
- A DNG keeps IFD0 near the start of the file, where readers look for it, by moving what follows it (values and sub-IFDs)
  instead. Its raw image data, previews, maker note and private data stay where they are. Other camera RAW files are refused.
- A Cloud Optimized GeoTIFF is a plain TIFF after an edit (`Metadata.CloudOptimizedLayoutLost`); write it again to get the
  layout back.
- A classic TIFF stops at 4 GB; an edit that would pass it is refused with `InvalidOperationException`.

## PSD and PSB

- Only the image resources are rewritten. The header, color mode data, layers and image data are copied byte for byte.
- A Lab file, or a CMYK file with transparency, is read into another color model, and its own ICC profile is kept as it is
  (`Metadata.IccNotStored`).

## AVIF and HEIC

- Coded images and samples are copied byte for byte. The `meta` box is built again, new EXIF and XMP go in an `mdat` box at
  the end of the file, what the old ones held is zeroed, and offsets past the `meta` box move as much as it grew.
- Compressed XMP that cannot be inflated (`Avif.XmpDamaged`, `Heic.XmpDamaged`) shows in an edit as the item's stored bytes:
  removing or setting XMP removes or replaces the item, and leaving it alone keeps the item as it was.
- Orientation is kept in the items' `irot` and `imir` properties, which readers go by. An orientation you set in EXIF is
  written there for the image and its thumbnail, alpha, gain map and sample transform inputs. Removing the EXIF block leaves it.
- A new ICC profile replaces the old `colr` profile. An `nclx` color description is kept, and an image that only shares the
  old profile with the primary image keeps it.
- An image sequence takes EXIF and XMP on its primary image; its color profile is in its track (`Metadata.IccNotStored`).
- A file with a `mini` box, or without a primary image item, is refused with `UnsupportedFormatException`. So is an edit that
  would have to move data the file locates in ways it does not follow: movie fragments, auxiliary sample data, a second
  `meta` box, or item data kept among the `meta` box's own boxes.
- The file is held in memory while it is edited.

## JPEG XL

- The codestream is copied byte for byte. A bare codestream that gains metadata is wrapped in the container.
- EXIF and XMP are written as plain `Exif` and `xml ` boxes, also where the old ones were Brotli compressed.
- Orientation and the color profile are part of the codestream, which is not re-encoded: a changed orientation is not stored
  (`Metadata.OrientationNotStored`), nor is a new profile (`Metadata.IccNotStored`).
- A file recompressed from a JPEG can be turned back into it. When the JPEG had EXIF or XMP and an edit changes them, the data
  that does this no longer fits and is removed (`Metadata.JpegReconstructionDropped`).

## What to watch for

- **Refused files.** Editing throws `UnsupportedFormatException`, and leaves the file as it is, for other formats, for camera
  RAW files other than DNG, and for AVIF and HEIC files with a `mini` box or laid out in movie fragments. In a TIFF, only the
  first full-resolution page is edited.
- **Content Credentials (C2PA)** are kept but no longer verify once a file changes. The warning
  (`Metadata.ContentCredentialsInvalid`) says whether they verified before. `ContentCredentialsEdit.Remove` takes them out;
  see [Content Credentials](content-credentials.md#editing-and-content-credentials). To keep them valid instead, sign the
  edit: `MetadataEditOptions.Sign`, or `--sign` on `egami metadata set`, `strip` and `copy`.
- **Removing a position** cleans the main image's metadata only. Later images and motion-photo video are copied as they are
  and may still hold it (`Metadata.SecondaryImagesKept`).
