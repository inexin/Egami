# DjVu

DjVu is the format of scanned books and documents. A page keeps its text as a bilevel mask, coded by JB2 (which matches each
mark against a library of shapes it has seen) or by MMR (fax Group 4), over colour layers coded by IW44 wavelets. A document
is one page, a bundle of pages in one file, or an index file whose pages are files of their own beside it. DjVu reads through
the Egami.Formats.Extended package: register it with `WithDjVu()` or `WithExtendedFormats()` ([Extended formats](extended.md)).

| | |
| --- | --- |
| Reads | DjVu v3: single-page files (FORM:DJVU), bundled multi-page documents (FORM:DJVM with its DIRM directory) and indirect ones read from a path, and IW44 photos on their own (FORM:PM44, FORM:BM44); masks coded by JB2, with refinement and shared shape dictionaries (Djbz, through INCL), or by MMR (Smmr, whole or striped); IW44 backgrounds and foregrounds (BG44, FG44: gray or colour, progressive across chunks, any chroma delay, half-resolution chroma); FGbz palettes with a colour per shape; JPEG and JPEG 2000 layers (BGjp, FGjp, BG2k, FG2k); thumbnails (TH44) |
| Also reads | Hidden text (TXTa, TXTz) as `OcrResult`s with `DjVuFormat.ReadText`; the metadata and XMP packet of annotations (ANTa, ANTz, shared ones through INCL); one layer alone (`DjVuReaderOptions.Layer`); a document as its parts with `DjVuBook`: JB2 shapes and blits, layers at their stored size, hyperlinks (mapareas), bookmarks (NAVM) and page titles |
| Skipped | Annotations other than metadata and mapareas: highlights' look, background colour, zoom, mode, alignment, printed headers and footers |
| Writes | Nothing: DjVu is read only |
| Natural pixel type | `Rgb8` for a page with a colour layer; `Gray8` when every layer is gray or bilevel (black 0, white 255) |
| `FormatInfo` | `DjVuFormat.Info`: name `DjVu`, extensions `.djvu` and `.djv`, MIME types `image/vnd.djvu` and `image/x-djvu` |

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#djvu-load)]

## Pages

`RasterInfo.ImageCount` is the document's page count, LoadAll reads every page, and `DjVuReaderOptions.Page` picks one, from 0
in the document's order. `DjVuDetails`, in `RasterMetadata.FormatDetails`, says which page a raster is, its id in the
directory (often the page file's name), the INFO chunk's version and gamma, whether its mask was coded by JB2 or MMR, and how
its background and foreground were coded (IW44, JPEG, JPEG 2000, or an FGbz palette). The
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

A compound page is painted as ddjvu paints it: the background, scaled up to the page from its subsampled size (1 to 12), then
the foreground's colour wherever the mask is black (the foreground image's nearest sample, or the colour the FGbz palette gives
the shape), then the gamma correction the INFO chunk asks for. A page without a background is white, and a mask without a
foreground is black. JPEG layers decode with Egami's own JPEG decoder and JPEG 2000 layers with its JPEG 2000 decoder; ddjvu
3.5.28 itself draws a JPEG 2000 layer white.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#djvu-colour)]

## Hidden text and metadata

A scanned book's DjVu file often carries the text its OCR found, hidden under the page: a tree of zones (page, column,
region, paragraph, line, word, character), each a box and a run of the page's text. `DjVuFormat.ReadText` reads it without
decoding the image, one `OcrResult` per page: the page's lines and their words, boxed in the page's pixels with the origin at
the top left, as Egami's OCR types are (DjVu measures from the bottom left). A line without word zones is one word; zones
that hold no line (a paragraph with only its text) become lines of their own; text with no zones is boxed by the whole page.
`OcrResult.Rotation` is the page's quarter turns from the INFO chunk, and the boxes are on the page as stored, as ddjvu draws
it. So the text can be saved as hOCR or ALTO ([Text recognition](../guides/ocr.md)), or laid over the page as a PDF's text
layer.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#djvu-text)]

The annotations' `(metadata ...)` pairs (title, author, year and whatever keys the file holds, as written) are in
`RasterMetadata.Text`, and an `(xmp ...)` packet is in `RasterMetadata.Xmp`. A bundled document's shared annotations come
first and a page's own replace them key by key. The rest of the annotations (hyperlinks and other mapareas, highlights,
background colour, zoom, mode, alignment, printed headers and footers) describe how a viewer shows the page, not the image,
and a load skips them; `DjVuBook` reads the hyperlinks. `ReaderOptions.ReadMetadata = false` skips the metadata too. A damaged text chunk throws
`CorruptDataException` when strict and keeps what read when lenient; damaged annotations warn (`DjVu.AnnotationsDamaged`).

## Layers

`DjVuReaderOptions.Layer` loads one layer of a page instead of the whole: `Mask` (the text, black on white, as `Gray8`),
`Foreground` (the foreground's colour where the mask is black, white elsewhere) or `Background`. Each is painted at the
page's size, as ddjvu's `-mode` option paints it, so it lines up with the page and with its text boxes, and `MinimumSize` and
`Region` work on it as on the page. A layer the page lacks is white (a mask without a foreground is black). The layer's own
resolution is in the page: a background stored at a third of the page's size is scaled up three times.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#djvu-layers)]

## Pages as parts

`DjVuBook` reads a document as DjVu stores it, for a converter that keeps its layers (to PDF, with the text as JBIG2 symbols
and the background as it was coded, say) rather than painting each page. `DjVuBook.Open` takes a path, a stream or bytes and
reads the directory and the bookmarks (`DjVuBookmark`: title, URL, the page it goes to and the bookmarks under it), and
`ReadPage` decodes one page into a `DjVuPage`:

- its size, resolution, gamma, rotation and directory id and title;
- the mask as `DjVuShape`s (packed rows, 1 for black, each cropped to its black pixels) and `DjVuBlit`s: a shape, its top
  left corner from the page's top left, and its FGbz palette entry. A shared dictionary (Djbz, through INCL) is a
  `DjVuSharedShapes` that every page drawing from it gets as the same object, and blits number its shapes first. An MMR mask
  is one shape the size of the page;
- the FGbz palette (`Rgb8`), and the background and foreground as `DjVuLayerImage`s at their stored size, with their
  subsampling; a JPEG or JPEG 2000 layer also keeps its own bytes;
- the hidden text (`OcrResult`, on the page as stored), the metadata, and the hyperlinks and highlighted areas as `DjVuLink`s,
  their areas (`DjVuLinkShape`) in pixels from the top left and the page a `#` link goes to resolved.

Painting the background, then each blit's shape in its colour (its palette entry, the foreground's colour under it, or
black), then the gamma correction gives the page `Raster.Load` gives, bit for bit: every page of the test corpus is checked
that way. The links, bookmarks and page titles match `djvused print-ant`, `print-outline` and `ls`.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#djvu-book)]

## Smaller pages and thumbnails

With `ReaderOptions.MinimumSize` the page is painted at the largest power-of-two reduction (up to 16) that keeps it at least
that size: the IW44 layers stop their inverse wavelet that many steps short, and each output pixel mixes the foreground and
background by how much of its square the mask covers. When the document holds thumbnails (FORM:THUM, as `djvused
set-thumbnails` makes them) and the page's thumbnail is at least the minimum size, the thumbnail is read instead and
`DjVuDetails.Thumbnail` says so. `Region` turns thumbnails off.

## Damaged files and limits

Every size, shape, dictionary, chunk length, directory offset and INCL depth is checked against the context's
`SafetyLimits` before anything is allocated, and everything a page's decode holds at once (chunks, shapes, wavelet
coefficients and layers) counts against `SafetyLimits.MaxTotalBytes`. A lenient read of a damaged page keeps the shapes that
decoded and warns (`DjVu.MaskDamaged`); a damaged colour layer keeps what decoded, or is left out (`DjVu.LayerDamaged`), and a
layer whose size no subsampling of the page gives is stretched over it (`DjVu.LayerSize`); a bundled document whose directory
points a page outside the file leaves that page out and warns; strict reads throw `CorruptDataException`.

## Conformance

Every page of the test corpus decodes bit for bit as DjVuLibre's ddjvu decodes it, colour pages, each layer on its own
(`ddjvu -mode`) and thumbnails included. Every word's text and box matches `djvutxt -detail=word`, and the metadata matches
`djvused print-meta` and `print-xmp`. The corpus is made from Egami's own test images by DjVuLibre's cjb2 (lossless and lossy), c44, cpaldjvu,
djvumake, djvm, djvmcvt and djvused and by minidjvu (shared dictionaries), run as black-box tools;
`tools/make-djvu-references.py` makes it again. Where the DjVu v3 specification differs from what those encoders write, or
leaves the arithmetic open, Egami follows the files:

- The ZP-coder's MPS branch takes a code value equal to Z and adapts its state only when it renormalizes, and its
  pass-through mode splits the interval at 0x8000 + 3A/8.
- The JB2 number coder's range decision is 0 for "in this range", and the first shape's column offset counts from 0.
- IW44: a coefficient that becomes active takes 1.375 times its step (not 1.5); a refined one keeps its bits above the step,
  then adds the step for a 1 and half the step; the bucket context counts the parent coefficients that are not 0; the
  activation context is split by whether the bucket, not the band, has active coefficients; the four-tap prediction divides by
  16; and in the rows (not the columns) a missing right-hand update tap 5 or 7 takes the row's last odd sample.
- A gray IW44 image is stored as 127 less the sample; colour converts from YCbCr with the shifts
  R = Y + Cr + Cr/2, G = Y − Cb/4 − 3Cr/4, B = Y + 2Cb − Cb/4.
- The background is scaled up in sixteenths, the columns then the rows, each rounded, from the page's bottom; the foreground
  image is taken from its nearest sample; gamma g maps v to 255 (v / 255)^(g / 2.2).
