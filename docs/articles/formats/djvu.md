# DjVu

DjVu is the format of scanned books and documents. A page keeps its text as a bilevel mask, coded by JB2 (which matches each
mark against a library of shapes it has seen) or by MMR (fax Group 4), over colour layers coded by IW44 wavelets. A document
is one page, a bundle of pages in one file, or an index file whose pages are files of their own beside it. DjVu reads through
the Egami.Formats.Extended package: register it with `WithDjVu()` or `WithExtendedFormats()` ([Extended formats](extended.md)).

| | |
| --- | --- |
| Reads | DjVu v3: single-page files (FORM:DJVU), bundled multi-page documents (FORM:DJVM with its DIRM directory) and indirect ones read from a path; bilevel pages coded by JB2, with refinement and shared shape dictionaries (Djbz, through INCL), or by MMR (Smmr, whole or striped) |
| Not yet | The colour layers: IW44 (BG44, FG44), JPEG and JPEG 2000 backgrounds and foregrounds, and the FGbz palette. Text (TXTa, TXTz) and annotations (ANTa, ANTz) are skipped |
| Writes | Nothing: DjVu is read only |
| Natural pixel type | `Gray8`: black 0, white 255 |
| `FormatInfo` | `DjVuFormat.Info`: name `DjVu`, extensions `.djvu` and `.djv`, MIME types `image/vnd.djvu` and `image/x-djvu` |

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#djvu-load)]

## Pages

`RasterInfo.ImageCount` is the document's page count, LoadAll reads every page, and `DjVuReaderOptions.Page` picks one, from 0
in the document's order. `DjVuDetails`, in `RasterMetadata.FormatDetails`, says which page a raster is, its id in the
directory (often the page file's name), the INFO chunk's version and gamma, and whether its mask was coded by JB2 or MMR. The
page's resolution is in `RasterMetadata.Resolution`.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#djvu-pages)]

An indirect document's pages are files beside its index. Load the index from its path and Egami reads them from the same
folder (only from that folder: a name with a path in it is not followed). From a stream there is no folder, and the load
throws `UnsupportedFormatException` naming the page files; from a path whose page files are gone, it throws
`FileNotFoundException` naming them. A page file is read when its page is asked for, and never held, however many
directory entries name it.

## Rotation

The INFO chunk can say the page is turned a quarter or half turn. Egami reports that as `RasterInfo.Orientation` and keeps it
in the metadata, but does not turn the pixels: `AutoOrient` does, as it does for a JPEG's EXIF orientation. That is what
ddjvu shows.

## Colour pages

Stage A of DjVu reading reads the mask. A page with colour layers throws `UnsupportedFormatException`; a lenient read
(`RecoveryMode.Lenient`) of a page that also has a mask loads the mask, black on white, with a `DjVu.ColorLayersSkipped`
warning. A photo page with no mask throws in either mode.

## Damaged files and limits

Every size, shape, dictionary, chunk length, directory offset and INCL depth is checked against the context's
`SafetyLimits` before anything is allocated. A lenient read of a damaged page keeps the shapes that decoded and warns
(`DjVu.MaskDamaged`); a bundled document whose directory points a page outside the file leaves that page out and warns; strict
reads throw `CorruptDataException`.

## Conformance

Every page of the test corpus decodes bit for bit as DjVuLibre's ddjvu decodes it. The corpus is made from Egami's own test
images by DjVuLibre's cjb2 (lossless and lossy), djvumake, djvm and djvmcvt and by minidjvu (shared dictionaries), run as
black-box tools; `tools/make-djvu-references.py` makes it again. Three details of the DjVu v3 specification differ from what
those encoders write, and Egami follows the files: the ZP-coder's MPS branch takes a code value equal to Z and adapts its
state only when it renormalizes, the JB2 number coder's range decision is 0 for "in this range", and the first shape's column
offset counts from 0.
