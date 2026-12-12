# Editing metadata without re-encoding

`Raster.EditMetadata` changes what a JPEG says about itself and copies its pixels byte for byte, so nothing is lost to another
round of compression. `Raster.ReadMetadata` reads that information, in any format Egami loads, without decoding a pixel. Both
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

## JPEG

- Everything from the first scan to the end of the file is copied byte for byte, including images after the first (HDR gain
  maps, depth maps, motion-photo video). The Multi-Picture Format index is updated to point at them.
- XMP too big for one segment is split into standard and extended XMP, and read back whole.
- `Resolution` goes into the JFIF segment, and into EXIF's resolution tags when the file has them.
- A comment is the `Text` key `"Comment"`. JPEG has no place for other keys (`Metadata.TextNotStored`).
- A segment holds 64 KB, so a bigger EXIF block is refused with `InvalidOperationException`.

## What to watch for

- **Content Credentials (C2PA)** are kept but no longer verify once a file changes
  (`Metadata.ContentCredentialsInvalid`).
- **Removing a position** cleans the main image's metadata only. Later images and motion-photo video are copied as they are
  and may still hold it (`Metadata.SecondaryImagesKept`).
