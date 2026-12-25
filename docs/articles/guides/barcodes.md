# Barcodes

Egami.Barcodes writes and reads barcodes. It draws them through Egami.Drawing's canvas, so a barcode stays vector on a PDF page
or in SVG output, and reads them from rasters. It is fully managed.

It writes and reads QR Code, Micro QR Code, Rectangular Micro QR Code (rMQR), Data Matrix, PDF417, MicroPDF417, Aztec Code and MaxiCode, and the linear Code 128 (with GS1-128), Code 39, Code 93,
Codabar, GS1 DataBar (Omnidirectional, Truncated, Stacked, Stacked Omnidirectional, Limited, Expanded and Expanded Stacked),
ITF and ITF-14, EAN-13, EAN-8, UPC-A and UPC-E. It also writes the 4-state postal codes of Japan Post, USPS (Intelligent Mail), Royal Mail
(RM4SCC), PostNL (KIX) and Australia Post, which it does not read. Each has its own factory on `Barcode` with typed options; `Barcode.Create` takes a
format chosen at run time with the default options.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-create)]


## QR Code

`Barcode.Qr` writes a QR Code from text, bytes or GS1 element strings. Text is split into numeric, alphanumeric, byte and
Kanji segments that give the fewest bits. Text in ISO 8859-1 is written as it is, text that Shift JIS holds is written in
Shift JIS (its kanji in Kanji mode), and anything else as UTF-8 with an ECI that tells readers so. Shift JIS text with
characters that Kanji mode cannot hold, such as half-width katakana, has those in bytes and an ECI that names Shift JIS.

By default the symbol is the smallest that holds the data at level M, and the level is then raised to Q or H while the
symbol stays the same size, so spare room goes to error correction. `QrOptions` fixes the level, the version (1 to 40) or the
mask instead.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-qr)]

### Micro QR Code

`Barcode.MicroQr` writes a Micro QR Code, the small form of QR Code with one finder pattern: versions M1 to M4, 11 x 11 to
17 x 17 modules, for marks on parts and small labels. It holds at most 35 digits, 21 alphanumeric characters or 15 bytes (M4
at level L). Segments are chosen as for QR Code, as far as the version has the mode: M1 holds digits only, M2 adds
alphanumeric, M3 and M4 bytes and Kanji. Micro QR has no ECI, so the text must be ISO 8859-1 or Japanese text that Kanji
mode holds throughout: half-width katakana and other characters outside it are refused, and go in a QR Code or rMQR symbol.

By default the symbol is the smallest version that holds the data at level L, and the level is raised to M and then Q while
the symbol stays the same version. `MicroQrOptions` sets the level (L, M from M2, Q in M4 only; M1 only detects errors), the
smallest version and whether the level is raised. The quiet zone is 2 modules.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-micro-qr)]

### Rectangular Micro QR Code

`Barcode.Rmqr` writes a Rectangular Micro QR Code (rMQR, ISO/IEC 23941), a QR Code stretched into a strip for narrow labels,
cables and the edges of packs: 32 sizes, `RmqrSize.R7x43` to `RmqrSize.R17x139`, 7 to 17 modules high and 27 to 139 wide. It
holds at most 361 digits, 219 alphanumeric characters or 150 bytes (R17x139 at level M). It takes text, bytes or GS1
element strings, and splits text into segments and picks its character set as `Barcode.Qr` does, with an ECI for UTF-8.

`RmqrOptions` sets the level, M (the default) or H, the two that rMQR has, and the size. Without a size, the symbol is the
one of least area that holds the data at that level. The quiet zone is 2 modules.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-rmqr)]

### QR Code sequences

`Barcode.QrSequence` splits a message too long for one QR Code, or one to print as several small symbols, over 2 to 16
QR Codes (structured append, ISO/IEC 18004 8.2). Each symbol names its position, the number of symbols and the parity of the
whole message, so that a reader can put the parts back in order and see that they belong together. The text is written as
`Barcode.Qr` writes it and cut between characters where the parts take about the same number of bits; `QrOptions` applies
to every part. A reader gives each part as its own result (see
[reading a sequence](barcode-reading.md#structured-append-sequences)).

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-qr-sequence)]

## Data Matrix

`Barcode.DataMatrix` writes Data Matrix ECC 200 from text, bytes or GS1 element strings. The six encodation modes (ASCII,
C40, Text, X12, EDIFACT and Base 256) are switched for the fewest codewords, and the symbol is the smallest that holds them.
Text in ISO 8859-1 is written as it is, anything else as UTF-8 with an ECI.

Symbols are square by default. `DataMatrixOptions.Shape` allows rectangular symbols, or the smallest of either, and
`AllowDmre` adds the rectangular sizes of ISO/IEC 21471 (DMRE), which older readers may not read.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-datamatrix)]

## PDF417

`Barcode.Pdf417` writes PDF417 from text or bytes, as on boarding passes and driving licences. Text, numeric and byte
compaction are chosen run by run. The error correction level follows the standard's recommended minimum for the amount of
data, and the columns are picked so the symbol is about three times as wide as tall; `Pdf417Options` sets either, or asks for
compact PDF417, which leaves out the right row indicators for a narrower symbol. Rows are 3 modules tall. A symbol holds at
most 928 codewords, rows times columns; data that the columns asked for cannot hold within that is refused.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-pdf417)]

`Barcode.Pdf417Sequence` splits data over 2 to 99,999 Macro PDF417 segments (ISO/IEC 15438 Annex H). Each segment carries a
control block with its index, a file ID the segments share and, by default, the number of segments; the last one is marked as
such. `MacroPdf417Options` sets the file ID (by default 6 digits from a hash of the message), a file name, and whether the
count is written. `Pdf417Options` applies to every segment.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-pdf417-sequence)]

## MicroPDF417

`Barcode.MicroPdf417` writes MicroPDF417 (ISO/IEC 24728) from text or bytes, for small items where PDF417 would be too
large: PDF417's codewords and compaction in 1 to 4 data columns, without start and stop patterns. Row address patterns on
the left and right (and in the middle of 3 and 4 columns) tell a reader where each row is. There are 34 sizes, 38 to 99
modules wide, with a fixed number of check codewords each. Without options the size is the one zint picks for the amount of
data; `MicroPdf417Options` fixes the columns, and the rows then grow to hold the data. Rows are 2 modules tall. Text outside
ISO 8859-1 is written as UTF-8 with ECI 26.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-micro-pdf417)]

## Aztec Code

`Barcode.Aztec` writes Aztec Code from text or bytes, as on rail and airline tickets. The text is written in the Upper,
Lower, Mixed, Punctuation and Digit modes and Binary Shift, switched for the fewest bits. The symbol is the smallest compact
(up to 4 layers) or full-range (up to 32 layers) one that leaves at least 23 % of its codewords, plus 3, for error correction;
`AztecOptions` raises that share or fixes the form and layers. Aztec Code finds itself by its bullseye, so it needs no quiet
zone. `Barcode.AztecRune` makes an Aztec Rune, an 11 x 11 core that holds one value from 0 to 255.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-aztec)]

## MaxiCode

`Barcode.MaxiCode` writes MaxiCode (ISO/IEC 16023), the symbol that UPS prints on parcels: 33 rows of 30 hexagonal modules
around a bullseye, always the same size, about an inch square at its nominal module of 0.88 mm. It holds up to 93 characters
of text or 138 digits. The text is written in the Code Sets A to E that give the fewest codewords; text in ISO 8859-1 is
written as it is, anything else as UTF-8 with an ECI.

`MaxiCodeOptions.Mode` picks the mode. Modes 2 and 3 are the carriers' structured messages: a primary message holds the
postal code (`PostalCode`, up to 9 digits in mode 2, up to 6 characters in mode 3), the ISO 3166 country (`CountryCode`) and
the class of service (`ServiceClass`), with stronger error correction than the rest. Mode 4 (the default without a postal
code) is for any data, mode 5 trades capacity (77 characters) for enhanced error correction, and mode 6 programs a reader.
Without a mode, a postal code picks 2 or 3. A carrier's message usually starts with the `[)>` RS `01` GS header of ANSI
MH10.8.3 and two digits; it is written as it is.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-maxicode)]

## Linear barcodes

### Code 128

`Barcode.Code128` writes any text of characters 0 to 255. It picks the code sets A, B and C, and the changes and shifts
between them, that give the shortest symbol, so runs of digits go in pairs. `Code128Options.Height` sets the bar height in
modules when the barcode is drawn at a module size; drawn into a rectangle, the bars fill it.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-code128)]

### GS1-128 and GS1 element strings

`Gs1.Parse` reads GS1 element strings written with each Application Identifier in parentheses, such as
`(01)09501101530003(17)261231`, and checks each one against the GS1 General Specifications: the AI is defined, the
characters and lengths fit it, and check digits, dates and times are right. A bad field throws a `FormatException` that says
which AI is wrong and how; `Gs1.TryParse` returns `false` instead. Each `Gs1ElementString` has its `Ai`, `Value` and GS1's
`Title` for the AI. A parenthesis inside a value is written `\(`.

`Barcode.Gs1Code128` encodes element strings as Code 128 with FNC1 first, and an FNC1 after each field whose AI has no
predefined length, unless it is the last.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-gs1)]

The checks come from the GS1 Barcode Syntax Dictionary. Checks that need outside lists (country and currency codes, company
prefixes) and the rules about which AIs go together are not applied.

### Code 39

`Barcode.Code39` writes digits, capital letters, space and `- . $ / + %`. Text with other ASCII characters, such as
lowercase letters, is written as Full ASCII, which spells them as pairs; `Code39Options.FullAscii` forces it on or off. A
reader has to be set to Full ASCII, with `BarcodeReaderOptions.Code39FullAscii`, to read such text back; without it the
characters come back as printed, `+A+B` for `ab`. `Code39Options.CheckDigit` adds the mod 43 check character, and
`WideRatio` makes wide elements 2 (the default) or 3 times as wide as narrow ones.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-code39)]

### Code 93

`Barcode.Code93` writes digits, capital letters, space and `- . $ / + %`, in a symbol shorter than Code 39's for the same
text. Two check characters, C and K, are always added; they are not part of the human-readable text. Text with other ASCII
characters, such as lowercase letters, is written as Full ASCII, a shift character and a letter for each; Code 93's shift
characters are characters of their own, so readers decode Full ASCII without being told. `Code93Options.FullAscii` set to
`false` rejects such text instead.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-code93)]

### Codabar

`Barcode.Codabar` writes digits and `- $ : / . +` between a start and a stop character, A, B, C or D, as libraries, blood
banks and parcel services use it. Text that begins and ends with A to D keeps those; other text gets `CodabarOptions.Start`
and `Stop`, A by default. `CheckDigit` adds a modulo 16 check character before the stop character, and `WideRatio` makes wide
elements 2 (the default) or 3 times as wide as narrow ones. The human-readable text is every character of the symbol, start,
stop and any check character included, as a reader returns it. A symbol needs two characters between start and stop, or one
and the check character: readers ignore shorter ones.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-codabar)]

### GS1 DataBar

GS1 DataBar (ISO/IEC 24724) holds GS1 data in symbols smaller than EAN's, for fresh foods, small items and coupons.
`Barcode.DataBar` writes a GTIN-14 as DataBar Omnidirectional: 13 digits get their check digit added, 14 are checked, and
shorter GTINs take leading zeros. `DataBarOptions.Kind` picks the form: `Omnidirectional` (the default, 33 modules tall, for
scanners at any angle), `Truncated` (13 modules tall), `Stacked` (the two halves over each other, 5 and 7 modules tall) or
`StackedOmnidirectional` (the halves each 33 modules tall). `Barcode.DataBarLimited` writes a GTIN-14 that starts with 0 or 1
in a shorter symbol, 79 modules wide. The human-readable text is the AI and the GTIN-14, such as `(01)09501101530003`.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-databar)]

`Barcode.DataBarExpanded` writes GS1 element strings, from `Gs1.Parse` or as text with each AI in parentheses, in up to 74
digits or 41 letters: a GTIN with a weight, a price, a batch or a date, for variable-measure goods. A GTIN with an indicator
digit 9 and a weight in kilograms or pounds, or a price, is compressed, as the standard lays out.
`DataBarExpandedOptions.SegmentsPerRow` set to an even number 2 to 20 writes DataBar Expanded Stacked: the symbol in rows of
that many symbol characters, which suits narrow labels. The stacked forms are grids of their rows (`Modules.IsLinear` is
`false`), each row repeated for its height.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-databar-expanded)]

### ITF and ITF-14

`Barcode.Itf` writes Interleaved 2 of 5 from digits; an odd number of digits gets a leading zero. `Barcode.Itf14` writes a
GTIN-14 for cartons: 13 digits get their check digit added, 14 are checked, and bearer bars 5 modules thick frame the symbol
and its quiet zone. `ItfOptions` sets the wide ratio (3 by default), the bearer bars and the height.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-itf)]

### EAN and UPC

`Barcode.Ean13`, `Barcode.Ean8`, `Barcode.UpcA` and `Barcode.UpcE` write retail barcodes. The check digit is added when it is
left out and checked when it is given; a wrong one throws. `Barcode.UpcE` also takes a UPC-A number and writes its
zero-suppressed form, or throws when the number has too few zeros. `EanUpcOptions.AddOn` adds a 2-digit or 5-digit add-on to
the right, such as a magazine's issue or a book's price.

With a font, the digits are drawn as on a product: EAN-13's first digit left of the symbol and the others between the guard
bars, which reach down into the text line, and an add-on's digits above its bars. Bar heights default to the standards'
nominal heights.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-ean)]

## Postal barcodes

Postal barcodes are 4-state codes: each bar is a tracker, the short middle third, or reaches up, down or both ways from it.
Egami writes them as grids with one dark column per bar and a light column between bars, the rows sized so that each
symbology's module gives its spec's bar heights (6 rows for Japan Post and Intelligent Mail, 8 for the others), so they draw,
render and turn into paths like any 2D symbol. It does not read them: `BarcodeFormat.Postal` holds them, and `BarcodeFormat.All` leaves them out.

### Japan Post

`Barcode.JapanPost` writes the Japan Post customer barcode (カスタマバーコード) that mailers print under the address for a
discount. It takes prepared data, not an address: the 7-digit postal code, with or without its hyphen, then the address number
that the rules of Japan Post's postal code manual extract from the address (`1-3-2-503` from 1丁目3番2号 郵便プラザ503室).
Spaces or one hyphen between the two are dropped, and lowercase letters are made uppercase. The symbol holds 20 characters:
the postal code takes 7, a digit or hyphen 1, and a letter 2 (a control code and a digit); CC4 pads the rest, and a check
character follows. An address number that does not fit loses its end, as the manual says, a letter cut in two keeping its
control code; `JapanPostOptions.TruncateAddress` set to `false` throws instead. The human-readable text is the postal code and
the whole address number. At the manual's module of 0.6 mm (`moduleSize: 0.6f` in millimetres) the symbol is 79.8 by 3.6 mm,
and its quiet zone of 4 modules gives the 2 mm the manual asks for around it.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-japan-post)]

### USPS Intelligent Mail

`Barcode.IntelligentMail` writes the USPS Intelligent Mail barcode (USPS-B-3200): the 20-digit tracking code (barcode
identifier, service type, mailer identifier and serial number; the second digit is 0 to 4) and a routing code of 0, 5, 9 or 11
digits, the ZIP Code, ZIP+4 or delivery point. The 65 bars carry an 11-bit frame check. The human-readable text is the tracking
code and, after a space, the routing code. At a module of 1/44 inch the bars are 0.136 inch tall at 22 per inch, mid USPS's
ranges, and the quiet zone of 6 modules gives the 0.125 inch clear zone at each end. `Barcode.Create` takes the two codes as
one text, the routing code after the 20th digit, a space or hyphen between them or none.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-intelligent-mail)]

### Royal Mail and KIX

`Barcode.RoyalMail` writes the Royal Mail 4-State Customer Code (RM4SCC, the CBC of Royal Mail's mailing services): digits and
letters A to Z, usually the postcode without its space and the two-character Delivery Point Suffix. A start bar, a modulo 6
check character and a stop bar are added. `Barcode.Kix` writes PostNL's KIX code (Klantindex) with the same characters and
none of the extras, usually the postcode, the house number and, after an X, its addition. Lowercase letters are made
uppercase, and the human-readable text is the characters without the check character. At a module of 0.6 mm the bars are 4.8
mm tall at 21.2 per inch, Royal Mail's sizes, and the quiet zone of 4 modules gives the 2 mm clear zone.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-royal-mail)]
[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-kix)]

### Australia Post

`Barcode.AustraliaPost` writes the Australia Post 4-State Customer Barcode: the eight-digit Delivery Point Identifier (DPID) and,
for Customer Barcodes 2 and 3, the customer information after it. The Format Control Code, filler bars and four Reed-Solomon
check symbols are added. By default the DPID alone makes the Standard Customer Barcode (FCC 11, 37 bars) and customer
information the shorter of Customer Barcode 2 (FCC 59, 52 bars) and 3 (FCC 62, 67 bars) that holds it, digits in the N table
(2 bars each) and other text in the C table (letters, digits, space and `#`, 3 bars each). `AustraliaPostOptions.Format`
chooses the format (an `AustraliaPostFormat`), the internal Reply Paid (45), Routing (87) and Redirection (92) too, and
`Encoding` the table (`AustraliaPostEncoding.N` or `C`). The
human-readable text is Australia Post's text representation: the FCC, the DPID, the customer information and the check symbols,
such as `11 39549554 54 17 53 58`. At a module of 0.55 mm the bars are 4.4 mm tall at 23 per 25.4 mm, and the quiet zone of 11
modules gives the 6 mm at each end that Australia Post asks for.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-australia-post)]

## Reading barcodes

`raster.ReadBarcodes()` finds every barcode in an image and `raster.ReadBarcode()` the first. [Reading barcodes](barcode-reading.md)
covers the options, photos, camera frames, GS1 data and speed.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-read)]

## Drawing on a canvas

`DrawBarcode`, an extension method in `CanvasBarcodeExtensions`, draws on any canvas: a raster, a PDF or SVG page, a
recording. The whole symbol is one filled path, a rectangle for each run of dark modules in a row, so a QR code is a few
hundred rectangles rather than one per module, and neighbouring rectangles leave no seams.

Given a rectangle, the barcode is fitted into it and centered, with its quiet zone kept clear inside it. 2D symbols keep square
modules; linear bars fill the rectangle's height. On a raster canvas with no rotation or skew, the module size snaps to whole
pixels, the largest that still fits, so every edge is sharp.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-draw)]

Given a point and a module size instead, the barcode is drawn at that size, the X dimension of the standards, with the top-left
corner of its quiet zone at the point. Linear bars are then `BarcodeModules.Height` modules tall.

`BarcodeDrawOptions` changes how it is drawn:

- `QuietZone` keeps the quiet zone clear; it is on by default. Turn it off only when the space around the symbol is blank anyway.
- `BarWidthReduction` draws each dark bar or module narrower by that much, half from each side, to make up for ink spreading on
  a printer. It changes drawing only, never the modules.
- `Font` draws the human-readable text under the bars, centered, in that font and size. Without a font no text is drawn;
  Egami.Barcodes ships no font of its own.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-print)]

## Paths and rasters

`ToPath` returns the symbol as one path, with the quiet zone's top-left corner at the origin, ready for `Path.ToSvg` or your own
drawing. It holds no text.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-path)]

`ToRaster` renders black on white into a `Raster<Gray8>`, each module a square of whole pixels, with the quiet zone and, with a
font, the text.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-raster)]

## Barcodes from modules

A `Barcode` is one symbol: its `BarcodeFormat`, its `Modules`, the `QuietZone` its standard asks for in modules (4 for QR, 2 for
Micro QR and rMQR, 1 for Data Matrix, MicroPDF417 and MaxiCode, 2 for PDF417, none for Aztec; at each end of a linear symbol, 10 for Code 128, Code 39, Code 93, Codabar and ITF, 11 for EAN-13, 7
for EAN-8, 9 for UPC, 1 for GS1 DataBar and DataBar Expanded and 5 for DataBar Limited; 4 around a Japan Post, Royal Mail or KIX barcode, 6 around an Intelligent Mail barcode and 11 around an Australia Post one) and the `HumanReadableText` printed under a linear symbol. `Barcode.FromModules` makes one from
modules you already have, such as from another encoder.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-from-modules)]

## Modules

Every symbol is a `BarcodeModules`: a grid of dark and light modules for a 2D code, or a row of bars and spaces for a linear
one. `Width` and `Height` are in modules, the indexer says whether a module is dark, and a linear symbol also lists its bar and
space widths in `Runs`. A grid holds the symbol only, without its quiet zone. MaxiCode's grid is hexagonal (`IsHexagonal`):
its odd rows sit half a module to the right and rows are 0.866 modules apart, so each module is drawn as a hexagon, with the
bullseye in the middle.

`BarcodeModules.Create`, `BarcodeModules.CreateLinear` and `BarcodeModules.CreateHexagonal` make one from modules you already
have, for example from another encoder.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-modules)]

## Recipes

Short answers to common tasks in this area. Each one compiles and runs in Egami's test run.

### Put a QR code on a label

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-label)]

On a raster, the QR code's modules snap to whole pixels, so its edges stay sharp at any size.

### Put an rMQR code on a narrow label

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-rmqr-label)]

A 7-module-high rMQR code fits a strip where a square code would have to shrink until a scanner could not read it.

### Save a barcode as SVG

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-svg)]

`Barcode.ToPath` gives the whole symbol as one path, so any canvas can take it; Egami.Svg's `SvgCanvas` writes it as one SVG
`<path>`. Egami.Barcodes itself does not depend on Egami.Svg.

### Print a GS1 shipping label

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-shipping)]

At a module size in points, the barcode has the X dimension a scanner expects, on a PDF page or any other canvas.
