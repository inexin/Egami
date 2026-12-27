# Reading barcodes

Egami.Barcodes reads every symbology it writes but the postal ones (Japan Post, Intelligent Mail, Royal Mail, KIX and Australia Post): QR Code, Micro QR Code, Rectangular Micro QR Code (rMQR), Data Matrix (DMRE too), PDF417 (compact too), MicroPDF417, Aztec Code (runes too), MaxiCode,
Code 128 and GS1-128, Code 39, Code 93, Codabar, GS1 DataBar (every form, stacked and Expanded Stacked too), ITF and ITF-14, EAN-13, EAN-8, UPC-A and UPC-E with their add-ons. It reads rendered barcodes,
scans and photos: turned, in perspective, blurred, noisy, light on dark or mirrored, several in one image.

## Reading an image

`ReadBarcodes`, an extension method in `BarcodeReader`, finds every barcode in a raster of any pixel type and returns a
`BarcodeResult` for each: its `Format`, its `Text`, the `Bytes` it holds, the `Corners` it was found at, its `Eci`, its GS1
element strings in `Gs1`, and how many codewords error correction restored. `ReadBarcode` returns the first one, or `null`.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-read)]

A 2D result also says what kind of symbol it was. `Version` is the QR, Micro QR or rMQR version (an rMQR version is its
`RmqrSize`, 1 to 32), the MicroPDF417 size (1 to 34, in the order of ISO/IEC 24728's table) or the Aztec layer count;
`ErrorLevel` is the QR, Micro QR or rMQR level (`"L"`, `"M"`, `"Q"` or `"H"`; `null` for M1, which only detects errors), the
PDF417 security level (`"0"` to `"8"`) or the share of MicroPDF417 or Aztec check codewords (such as `"23%"`); `SymbolSize` is
the grid in modules, or for PDF417 and MicroPDF417 the data columns and rows in codewords. Linear results
leave all three `null`.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-read-details)]

Text is decoded with the symbol's ECI; without one, as ISO 8859-1, or as UTF-8 or Shift JIS when the bytes clearly are. GS1
data comes back in its human-readable form, such as `(01)09501101530003(10)AB12`. For EAN and UPC, `Text` holds the main
digits and `AddOn` the digits of an EAN-2 or EAN-5 add-on, or `null`.

`BarcodeReaderOptions` narrows or widens the search. `Formats` names the symbologies to look for, as `BarcodeFormat` flags
(`BarcodeFormat.Qr | BarcodeFormat.DataMatrix`, or `Linear`, `Matrix` and `All`); fewer read faster.
`Effort`, 0 to 10, decides how many binarizations, scan lines and rotations are tried, never what counts as a valid read;
from effort 5 light symbols on a dark background are tried too (`TryInverted`). `Region` limits the search to part of the
image. `PureBarcode` reads an image that holds one upright symbol and its quiet zone, such as a rendered barcode, without
searching.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-read-options)]

## Camera frames

A camera frame's 8-bit luminance (the Y plane of a YUV frame) reads in place, without a copy: `BarcodeReader.ReadBarcodes`
and `ReadBarcode` take the bytes with the width, height and stride. The buffer is only read, and only during the call.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-read-luminance)]

The Y plane is read where it is, so a frame from a camera API needs no conversion or copy.

## How each symbology is found

Linear barcodes are found along scan lines: rows, columns from effort 3 and diagonals from effort 7, each read in both
directions with its edges placed between pixels, so low-resolution and blurred photos read. From effort 5 rows are also read
through the local threshold, which keeps bars under glare apart. A linear barcode counts once two scan lines agree on it.
ITF, whose check is weakest, is read from 4 digits on; one with no light after its stop pattern, at the image's edge, must reach the edge before its start pattern too.

Code 39 comes back as printed, with any check character. A symbol does not say whether it was written as Full ASCII, so set
`BarcodeReaderOptions.Code39FullAscii` to read the pairs that start with `$ % / +` as one character each.

Code 93 comes back without its check characters C and K, which are verified, and with Full ASCII decoded. Codabar comes back
with its start and stop characters, A to D, as zxing-cpp returns it, and with any check character, as a reader cannot tell
whether a symbol has one; it is read from four characters on, start and stop included, with its quiet zones, as bars in
noise look like Codabar easily.

GS1 DataBar comes back as GS1 element strings, such as `(01)09501101530003`, with `BarcodeResult.Gs1` set. A DataBar symbol
is found by its finder patterns, one half or one segment at a time, so the halves of a Stacked symbol and the rows of an
Expanded Stacked one are read on different scan lines and joined by their checksum and finder sequence. Ink spread is
measured on the finders and taken off the characters. DataBar Expanded made to the standard's first edition, where the
alphanumeric mode carries on after an FNC1, reads too; element strings that do not pass GS1's checks come back as they are,
without `Gs1`, as other readers return them.

QR Codes are found by their three finder patterns, at any rotation and in perspective; from version 2 the alignment pattern
corrects the perspective (each one near the expected place is tried, nearest first), and a mirrored symbol reads too.

Micro QR Codes are found by their one finder pattern, whose corners come from the edges of its outer ring; the timing
patterns along the two sides that leave the finder give the symbol's size and how far it reaches, so they read turned, in
some perspective and mirrored. A symbol needs most of its quiet zone of 2 modules. M1 symbols are read only when nothing
needs correcting, as their two check codewords only detect errors.

Rectangular Micro QR Codes are found by their finder pattern, which looks like a QR finder; the timing pattern that
leaves it along the top edge tells which corner is which, and the format word beside it gives the symbol's size. The mapping
is then carried along the strip from one known pattern to the next (the timing every few modules, the alignment patterns at
the top and bottom, the corner pattern and the sub-finder at the far end), so a long symbol reads turned, in perspective and
mirrored.

Data Matrix symbols are found by their L-shaped finder, square and rectangular (DMRE too), at any rotation and in
perspective, on a label lighter than its background or not; the clock tracks count the modules.

PDF417 symbols are found by their start and stop patterns at any rotation and in perspective; a compact symbol, which has
no stop pattern, is read from its start pattern on, and one cut off before its start pattern from its stop pattern back.
Rows and columns that cannot be read are filled in by error correction.

MicroPDF417 symbols are found by their left and right row address patterns, turned up to any angle and in slight
perspective. Their rows are only two modules tall, so each row is read along the line between where it meets the two edges.
MicroPDF417 is read only when `Formats` names `BarcodeFormat.MicroPdf417`: it is not in `Matrix` or `All`, as looking for it
would slow every default read.

Aztec Codes are found by their bullseye at any rotation and in perspective, compact, full-range and runes; on larger
full-range symbols the reference grid places the modules out to the edge.

MaxiCodes are found by their bullseye: the middles of its
rings, in 24 directions, give the center and the symbol's shape, the orientation modules beside the bullseye the rotation
(mirrored too), and the hexagons are sampled at their centers. Turned and lightly tilted symbols read; strong perspective
does not, as MaxiCode has no pattern that tracks it. `Version` is the mode, 2 to 6. In modes 2 and 3 the text starts with
the postal code, the country and the class of service, each followed by GS (after the `[)>` header when the message has one),
as other readers return them.

## Many symbols, inverted and mirrored

Every symbol in the image comes back once, in reading order: top to bottom, then left to right. A linear read inside a 2D
symbol is dropped as part of it. `Inverted` tells which symbols were light on dark, `Mirrored` which were read from behind
or flipped. Large images are searched on several threads, up to the `MaxParallelism` of the options' `Context`; the
results are the same at any thread count.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-read-many)]

## Structured append sequences

A QR Code part of a sequence or a Macro PDF417 segment reads as its own result, with its own text, and
`BarcodeResult.StructuredAppend` says where it stands: its position from 0, the number of parts (always for QR Code; for
Macro PDF417 when the segment names it), the ID the parts share (the QR parity, or the PDF417 file ID), whether it is the last
part and any file name. `BarcodeResult.Join` takes the parts in any order, from one image or several, and returns one result
with the whole message, or `null` while a part is missing or the parts come from different sequences. A part read twice is
used once.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-read-sequence)]

## GS1 data, ECI and add-ons

GS1 symbols (GS1-128, GS1 QR Code, GS1 Data Matrix) come back with their element strings in `Gs1`, each with its AI, title and
value, and `Text` in the human-readable form with the AIs in parentheses. A symbol that names an Extended Channel
Interpretation has it in `Eci`, and its text is decoded with that character set. `Bytes` holds what the symbol carries before
any character set is applied.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-read-gs1)]

## What reads well

- Two pixels or more per module. Linear barcodes read down to about one pixel per narrow bar, as their edges are placed between
  pixels.
- The quiet zone the symbology asks for, or most of it: 10 modules beside Code 128, Code 39, Code 93 and Codabar, 4 around a
  QR code, 2 around a Micro QR or rMQR code.
- Contrast between bars and background; uneven light is fine, as each part of the image gets its own threshold.
- A sharp image. Blur that merges neighbouring modules cannot be undone, although error correction fills in damaged parts of
  2D symbols.

## Checking a print

`BarcodePrintChecker`'s `CheckBarcodePrint` scores how well a barcode in a picture is printed, from 0.0 (worst) to 4.0. It
checks EAN and UPC, Code 128 and GS1-128, ITF, Code 39, Code 93, Codabar, one-row GS1 DataBar, QR Code, Micro QR Code and
Data Matrix. It is Egami's own print check, built from published descriptions of how verifiers work: it is **not** an
ISO/IEC 15416 or 15415 grade and proves no compliance.
[How it measures](https://github.com/inexin/Egami/blob/main/docs/research/barcode-print-check/checklist.md) lists each rule.

It finds the barcodes as `ReadBarcodes` does and returns a `BarcodePrintCheck` for each it can check. A barcode that does
not read at all is not in the list, so treat a missing one as a failed print. Other symbologies are left out, rMQR, PDF417,
Aztec Code and MaxiCode among them.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-print-check)]

### Getting a result you can trust

The check measures the picture, not the label, so everything that spoils the picture counts against the print.

- **Sharp and large enough.** Give a linear barcode about 6 pixels or more a narrow bar, as its modulation reads low on
  fewer, and a 2D symbol 4 pixels or more a module, more than ever when the picture is a little soft. Under 2 pixels there
  is no score.
- **The right light scale.** Picture values are taken as sRGB, which is right for an ordinary photo or scan. A camera frame
  whose values are proportional to light must say so (`Metadata.ColorSpace = ColorSpaceHint.Linear`), or its contrast is
  measured far too low; an ordinary photo must not. The two give very different scores for the same file.
- **Color as it is.** The red channel is measured, as retail scanners read with red light. Keep a color picture in color: a
  grayscale copy holds brightness, not red.
- **Even light, the whole symbol and its quiet zone in the picture**, and no resampling or heavy compression first.
- **Not clipped.** Paper at 255 and ink at 0 means the real reflectance is lost, so there is no score
  (`BarcodePrintIssue.Clipped`). Expose the photo so that it keeps both. A barcode drawn or rendered by software is pure
  black and white on purpose; set `AcceptClipped` to score it:

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-print-check-drawing)]

### Reading the result

`Score` is the whole barcode's score. A linear barcode is measured along ten scan lines: each line's score is its lowest
measurement, and the barcode's is the lines' average. A 2D symbol is measured once, as a whole, and its score is its lowest
measurement.

`Lowest` names the measurement that pulled the score down (`null` at 4.0). `Measurements` holds each one's `Value` and
`Score`, and a linear barcode's `ScanLines`, each a `BarcodePrintScanLine` with its own measurements, show where on the bars it ran, to
find a local flaw. Look a measurement
up by `Parameter`, as the two kinds of barcode have different ones:

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-print-check-2d)]

| Measurement | For | A low score usually means |
| --- | --- | --- |
| `Decode` | all | the content does not read with one fixed threshold: uneven light, or a badly damaged print |
| `SymbolContrast` | all | pale ink or dark paper |
| `Modulation` | all | some bars or modules are much weaker than the rest: blur, ink spread or loss |
| `MinimumReflectance`, `MinimumEdgeContrast` | linear | bars too light, or an edge too faint |
| `QuietZone` | linear | too little empty space before or after the bars |
| `Defects` | linear | spots in the spaces or voids in the bars |
| `Decodability` | linear | bar and space widths are off |
| `UnusedErrorCorrection` | 2D | much of the error correction is already used up |
| `FixedPatternDamage` | 2D | damage to the finder, timing, alignment or format patterns, the solid sides, clock tracks or quiet zone |
| `AxialNonuniformity` | 2D | the symbol is stretched in one direction |
| `GridNonuniformity` | 2D | the modules are unevenly spaced |
| `PrintGrowth` | 2D | dark modules printed too large (positive value) or too small (negative) |

Without a score, `Issue` says why: `LightOnDark` (light bars on a dark background are not scored), `TooFewPixels`,
`Clipped`, or `NotMeasurable` (for example a barcode that leaves the picture, or a stacked DataBar). A 2D symbol whose
content cannot be read back from its modules has only `Decode` and `SymbolContrast`.

`BarWidth` is the measured width of a narrow bar or module in pixels, and `SpotDiameter` the round spot the picture was read
through.

### Real size and calibration

Verifiers read through a spot sized to the barcode's real bar width. Egami takes that width from
`BarWidthMillimeters`, or works it out from the picture's resolution (`DotsPerInch`, or the metadata's). Without either,
the spot is 80% of the measured narrow bar or module and `SpotEstimated` is true. For a 2D symbol, give both to size the
spot from the smallest module an application allows.

Contrast is only as true as the picture's values. With a white and a black patch of known reflectance in the same light,
such as a gray card's, a `BarcodePrintCalibration` turns values into reflectance; `Calibrated` says one was used.

[!code-csharp[](../../../tests/Egami.DocSamples/Barcodes.cs#barcode-print-check-options)]

### 2016 or 2025

`Edition` picks the rules of ISO/IEC 15416:2016 (the default) or 2025 for **linear barcodes**, and each result says which
were used. 2D symbols are checked the same way whatever it says. The 2025 rules set the threshold where it best separates
light from dark, average the lightest and darkest 3% of a scan line, and round grades down. They rest on **one** published
source, a verifier maker's guide. Either way the score is not an ISO grade.

## Speed

The reader allocates per call only and can run on many threads at once. On one thread it reads the ZXing test images in
about the time zxing-cpp takes (0.9 times over 817 images, each read for its own symbology). These settle how long a call takes:

- `Formats`: only the symbologies you expect. Each detector skipped saves its time.
- `Effort`: 5 is the default. Lower efforts try fewer scan lines and rotations and no inverted image; higher ones try more.
- `Region`: only the part of the image where the symbol is.
- `PureBarcode` for a rendered symbol with nothing else in the image: it reads without searching.
- Images of a quarter of a megapixel or more are searched on several threads, up to the `Context`'s `MaxParallelism`.
