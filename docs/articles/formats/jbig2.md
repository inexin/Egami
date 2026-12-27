# JBIG2

Egami reads JBIG2 (ITU-T T.88 | ISO/IEC 14492), the bi-level format of scanned documents and of the JBIG2Decode images in PDF,
written from the 2018 edition of T.88 and the PDF specification. `Jbig2Format.Info` is registered in `EgamiContext.Default`.
`Jbig2Encoder` writes it losslessly, for PDF and as .jb2 files ([Writing](#writing)). Every page of Egami's corpus (made with jbig2enc in each of its modes), of PDFBox's JBIG2 test streams and
of the T.88 Annex H datastream decodes bit for bit as PDFium and jbig2dec decode it.

## Reading files

A standalone file starts with the T.88 file header, so `Raster.Load` recognizes it. Each page loads as `Gray8`: black 0, white
255, as 1-bit TIFF does. `Load` reads the first page, or the one `Jbig2ReaderOptions.Page` names; `LoadAll` reads every page
at its own size, and `RasterInfo.ImageCount` says how many there are without decoding any.

[!code-csharp[](../../../tests/Egami.DocSamples/Jbig2.cs#jbig2-load)]

## Images from a PDF

A PDF holds JBIG2 in T.88's embedded form: segments without a file header, and often a separate JBIG2Globals stream with the
symbol dictionaries several images share. The embedded form has no signature, so load it with the format named.
`Jbig2Globals.Parse` decodes the globals once; the object is immutable and can be shared by every image of the document, on
any thread.

[!code-csharp[](../../../tests/Egami.DocSamples/Jbig2.cs#jbig2-embedded)]

A PDF image's /Decode array and its color space stay the PDF library's business: Egami returns the page as T.88 defines it.

## What is decoded

| Segment | Read |
| --- | --- |
| Generic regions | Templates 0 to 3 and the extended template, adaptive pixels anywhere, typical prediction, skipped pixels; MMR through Egami's CCITT Group 4 decoder |
| Refinement regions | Templates 0 and 1, typical prediction, against the page or an intermediate region |
| Symbol dictionaries, text regions | Arithmetic and Huffman, refinement and aggregation, every reference corner and transposition, standard tables B.1 to B.15 and code table segments |
| Pattern dictionaries, halftone regions | Arithmetic and MMR gray-scale planes, any grid, skipping |
| Pages | Known and unknown height, striped, every combination operator, intermediate regions; end of file and random-access files |
| Extensions | Comments into `Jbig2Details.Comments`; others skipped unless marked necessary, which throws `UnsupportedFormatException` |
| Colour palettes (T.88 Amendment 3) | Skipped with a warning; the page decodes as bilevel |

`Jbig2Details` reports, per page, the stream's `Jbig2Organization`, whether the page used the globals, its striping, default
pixel and `Jbig2CombinationOperator`, the `Jbig2RegionKinds` it is made of and whether it is eventually lossless. The page
information's resolution goes to `RasterMetadata.Resolution`.

[!code-csharp[](../../../tests/Egami.DocSamples/Jbig2.cs#jbig2-details)]

## Writing

`Jbig2Encoder` codes bilevel pages losslessly with the MQ arithmetic coder, in the two ways that make up most of the JBIG2
images in PDF files:

- **A generic region**: `Jbig2Encoder.Encode(rows, width, height)` codes any page as one region with template 0 and typical
  prediction. The rows are packed eight pixels a byte, most significant bit first, 1 for black, each starting on a whole byte;
  padding bits are ignored. On scanned text pages it comes out 30 to 45 % smaller than CCITT Group 4.
- **Symbols**: a `Jbig2Page` lists `Jbig2Symbol`s (small bitmaps) and `Jbig2Placement`s (a symbol and its top left corner on
  the page), and `Encode(page, shared)` codes them as a symbol dictionary and a text region. Symbols several pages share go
  through `EncodeGlobals` into a PDF's /JBIG2Globals stream, coded once; placements count the shared symbols first, then the
  page's own. Placements may run off the page, and where they overlap their black pixels are combined. Egami does not find
  the symbols itself: they come from a source that has them, such as a DjVu page's JB2 shapes
  ([`DjVuBook`](djvu.md#pages-as-parts)). A `Jbig2Page.Bitmap`, if set, is coded as a generic region under the symbols.

`Encode` returns T.88's embedded form, the bytes of a PDF image with /Filter /JBIG2Decode (and /DecodeParms /JBIG2Globals
for symbol pages that share); `EncodeFile` writes a standalone sequential file of every page, which `Raster.Load` reads. Pages
carry their resolution; no refinement, halftone or Huffman coding is written.

[!code-csharp[](../../../tests/Egami.DocSamples/Jbig2.cs#jbig2-write)]

[!code-csharp[](../../../tests/Egami.DocSamples/Jbig2.cs#jbig2-symbols)]

Every page written decodes bit for bit in Egami's own decoder and in PDFBox's (Egami's DjVu, JBIG2 and CCITT test pages and
a 28-page scanned book, as generic regions and as symbols with globals), and in jbig2dec (through Ghostscript) and Poppler
(the DjVu pages and the book). Totals, the globals counted once:

| 28 scanned pages, 2550×3300 | CCITT G4 | JBIG2 generic | JBIG2 symbols | DjVu JB2 |
| --- | ---: | ---: | ---: | ---: |
| 20 bilevel pages | 1,597 KB | 1,112 KB | 249 KB | 192 KB |
| 8 colour pages' masks | 402 KB | 221 KB | 180 KB | 180 KB |

## Damaged and hostile data

JBIG2 decoders are a long-standing attack surface (FORCEDENTRY, in 2021, was an integer overflow in one), so every size is
checked arithmetic and counted against `SafetyLimits` before memory is taken: page and region sizes against `MaxWidth`,
`MaxHeight` and `MaxPixels`; symbols, patterns, tables and every bitmap together against `MaxTotalBytes`. A segment that refers to
a segment that is not before it, in the stream or in the globals, always throws. What a page decode draws from symbols and
patterns is capped at 64 times `MaxPixels` in all. In lenient mode a damaged region is skipped
with a warning and the rest of the page decodes; strict mode throws `CorruptDataException`.

The ITU's own conformance streams for T.88 mostly break the Recommendation (their text regions refer to no symbol dictionary),
and PDFium and jbig2dec reject them as Egami does; the two that follow it, and the Annex H datastream, decode exactly.
