# Print check: rules and sources

`CheckBarcodePrint` in Egami.Barcodes is Egami's own print check, built from published descriptions of how barcode verifiers
work. It is **not** an ISO/IEC 15416 or 15415 grade, uses no verifier report format or letter grades and proves no compliance. No code
or text was copied from any source; only facts and limits were taken.

## Sources

| Short name | Source |
| --- | --- |
| GS1 | GS1 General Specifications, release 26.0 (January 2026), <https://ref.gs1.org/standards/genspecs> |
| Axicon | Fractional grading, <https://axicon.com/fractional-grading> |
| Cognex | ISO/IEC 15416 parameters, <https://docs.cognex.com/is_630/web/EN/ise/Content/Reference/iso-iec-15416.htm> |
| Keyence | Barcode verification guide, <https://www.keyence.com/resources/barcode-2d-code-verification-guide_689418001.jsp> |
| Preview | ISO/IEC 15416:2025, the free preview, <https://standards.iteh.ai/catalog/standards/iso/e8905f73-7cc2-40c2-96e3-26e0c27717c1/iso-iec-15416-2025> |

## The two editions

`BarcodePrintCheckOptions.Edition` picks the rules: **2016**, the default (the maintainer's decision, 2026-12-23), or **2025**.

- **2016** is ISO/IEC 15416:2016 as Axicon and Cognex describe it: the threshold halfway between the lightest and darkest
  reflectance, symbol contrast as their difference, and straight lines between the limits (fractional grading, Axicon).
- **2025** rests on **one source**: Keyence, a verifier maker's guide. The free preview of the standard confirms that the
  threshold, the highest and lowest reflectance and the grading changed, but gives no numbers for them.

| 2025 rule | What Egami does | Basis |
| --- | --- | --- |
| Threshold | The value leaving the least variance within the light and within the dark samples of a scan line, each weighted by their number | Keyence: least sum of the variances within the two groups. The weighting is Egami's reading. |
| Highest and lowest reflectance | The averages of the highest and lowest 3% of a scan line's samples, quiet zones included | Keyence: 3% of the code area. Taking the scan line with its quiet zones as that area is Egami's. |
| Where those are used | Symbol contrast, modulation, defects, minimum reflectance | Egami: they are what the highest and lowest reflectance are. |
| Grades of symbol contrast | 3.5, 2.5, 1.5, 0.5 reached at 62.5, 47.5, 30, 17.5 % | Keyence |
| Grades of modulation | the same at 65, 55, 45, 35 % | Keyence |
| Grades of defects | the same at 17.5, 22.5, 27.5 %; over 30 % scores 0 | Keyence, which puts exactly 30 % in its lowest grade; Egami scores it 1.0 as in 2016. |
| Scores | Values are not rounded first; scores are rounded down to a tenth | Keyence's example (50 % contrast scores 2.6) and its boundaries, which only come out exactly so |

Keyence's boundaries lie halfway between the 2016 limits: they are where the same straight lines between the same limits
reach each half grade. So the limits themselves do not differ between the editions.

**Keyence says nothing about these, so 2025 keeps the 2016 rule**: decodability and its limits, decode, minimum reflectance
(at most half), minimum edge contrast (15), quiet zones, the ten scan lines, the spot sizes, defects and modulation as
measurements, and averaging the lines. Finding the bars and their height also stays as it is: the edition decides only how the
measured lines are cut and scored.

## Rules

Sample tests are in `tests/Egami.Barcodes.Tests/PrintCheckTests.cs`.

| Rule | Value | Source | Test |
| --- | --- | --- | --- |
| Red light, 660 nm: the red channel is measured | | GS1 (symbol quality, wavelength) | `RedInkIsInvisibleToTheCheck` |
| sRGB to linear reflectance, unless the picture says linear | | IEC 61966-2-1 | all drawn pictures |
| Ten scan lines over the middle 80% of the bar height | | Axicon, Cognex, Preview | `CleanDrawnBarcodesScoreFour` |
| One threshold, halfway between lightest and darkest (2016) | | Cognex, Axicon (2016) | `Decodability` |
| Symbol contrast, score 4/3/2/1 | 70/55/40/20 %, 0 at 15 | Axicon, Cognex | `SymbolContrast` |
| Modulation: weakest edge contrast over symbol contrast | 70/60/50/40 %, 0 at 30 | Axicon, Cognex | `Modulation` |
| Defects: largest peak-to-valley in an element or quiet zone over symbol contrast | 15/20/25/30 %, 0 above 30 | Axicon; definitions from Preview | `Defects` |
| Decodability | 62/50/37/25 %, 0 at 20 | Axicon, Cognex | `Decodability` |
| Values are rounded to whole percent before scoring (2016) | | Axicon | the limit tests |
| Minimum reflectance: darkest at most half the lightest | pass/fail | Cognex, Axicon | `MinimumReflectance` |
| Minimum edge contrast | 15 %, pass/fail | Cognex, Axicon | `MinimumEdgeContrast` |
| Decode | pass/fail | Cognex, Axicon | `ClippedPictureHasNoScoreUnlessAccepted` and the others |
| A line's score is its lowest measurement; the symbol's is the lines' average | | Axicon | |
| Spot diameter by bar width X | 0.100-0.180 mm: 0.075; to 0.330: 0.125; to 0.635: 0.250; over: 0.500 | Preview, table of apertures | `SpotComesFromTheRealSizeOrIsAnEstimate` |
| EAN/UPC decodability: reference decode and its thresholds | | GS1 5.2.4 | `Decodability`, `MovedEdgeLowersDecodability` |
| Code 128 decodability, V1 (edge distances) and V2 (bar total); stop checked both ways | | GS1 5.4.5, 5.4.6 | `Decodability` |
| ITF-14 decodability, V1 to V3 per digit pair | | GS1 5.3.2.3 | `MovedEdgeLowersDecodability` |
| Quiet zones: EAN-13 10/6.2 X, EAN-8 6.2/6.2, UPC-A 8/8, UPC-E 8/6.2, add-on right 4.2 | | GS1 table 5-63 | `QuietZone` |
| Quiet zones: GS1-128 and ITF-14 10 X; DataBar none | | GS1 table 5-63 | `QuietZone` |

## Egami's own rules

No source Egami uses states these.

- **Score from 0.0 to 4.0 in steps of 0.1** (2016 rounds to the nearest, 2025 down), and each measurement of a symbol is the average of its lines.
- **Straight lines between the limits** also for defects and decodability.
- **Two-width symbologies** (Code 39, Codabar, ITF other than 14 digits, and the start and stop of ITF-14): decodability is how
  far each element is from the point halfway between the symbol's average narrow and wide widths, as a share of half their
  difference (half a narrow width at the least). The same point tells narrow from wide in Code 39 and Codabar.
- **Code 93**: the edge distances of its nine-module characters, as GS1 does for Code 128's eleven.
- **DataBar**: the edge distances against whole modules of the width that fits the line best; the reader's decoder must read it.
- **EAN/UPC 1, 2, 7 and 8**: the bar total's distance to the point between the two digits, as a share of that room.
- **Quiet zones of 10 X** for Code 39, Code 93, Codabar, ITF of other lengths and Code 128 without GS1 data (as GS1-128).
- **Half a pixel of room** on a quiet zone, for where an edge falls.
- **Spot size without a real size**: 0.8 of the narrowest bar, and the result says so. The narrowest bar is the width an
  eighth of the elements stay under, so that a sliver from a void does not set it.
- **No score under 2 pixels a narrow bar.** Measured with drawn EAN-13, Code 128, Code 39, ITF and DataBar at eight phases:
  from 1.8 pixels up every score is 4.0; at 1.6 it falls to 3.9; at 1.4 to 3.2; at 1.2 to 0. Those were sharp drawings: a
  blurred picture of small bars reads lower in modulation than a larger one (see [comparison.md](comparison.md)).
- **Clipped** (paper 255 and ink 0) gives no score unless `AcceptClipped` is set.
- **Light bars on a dark background** give no score.
- The bar direction is straightened from the edges of nearby lines, and the bar height found where lines stop matching; the
  picture is not resampled.

## 2D symbols: QR Code, Micro QR Code, Data Matrix

Sample tests are in `tests/Egami.Barcodes.Tests/MatrixPrintCheckTests.cs`. The rules follow ISO/IEC 15415:2024 as far as
these pages describe it; the edition option of linear barcodes does not change them.

| Short name | Source |
| --- | --- |
| Axicon 2D | <https://axicon.com/iso-2d> |
| Keyence 2D | <https://www.keyence.com/resources/barcode-2d-code-verification-guide_689418002.jsp> |
| Cognex DM | <https://docs.cognex.com/dmst_619/web/EN/DM475V_Manual/Content/Topics/DM475V/TruCheck/ISO_IEC15415.htm> |
| Cognex QR | <https://www.cognex.com/blogs/barcode-verification/how-to-perfect-qr-code-quality> |

| Rule | Value (score 4/3/2/1) | Source |
| --- | --- | --- |
| Symbol contrast: mean of the lightest 1% less that of the darkest 1%, symbol and quiet zone | 70/55/40/20 %, 0 at 15 | Axicon 2D, Keyence 2D |
| Modulation: twice a module's distance from the threshold over the symbol contrast; a codeword has its weakest module's; the grade is the highest one that the error correction still earns with every codeword below it counted as an error | 50/40/30/20 %, 0 at 17.5 | Axicon 2D (limits), Cognex DM (method) |
| Unused error correction, of the worst block | 62/50/37/25 %, 0 at 20 | Axicon 2D |
| Axial nonuniformity | 6/8/10/12 %, 0 at 14 | Axicon 2D |
| Grid nonuniformity | 38/50/63/75 % of a module, 0 above 75 | Axicon 2D |
| Print growth, the worse of across and down | 10/28/34/40 %, 0 at 60 | Axicon 2D, Keyence 2D |
| Decode with the one threshold | pass/fail | Keyence 2D, Cognex DM |
| QR finder pattern, each | 0/1/2/3 wrong modules | Cognex QR |
| QR timing pattern, each | 0/7/11/14 % wrong | Cognex QR |
| QR alignment patterns damaged | 0/10/20/30 % of the patterns | Cognex QR |
| QR format and version information, the average of the two copies | 0/1/2/3 wrong modules | Cognex QR |
| Data Matrix solid sides and quiet zones | 0/9/13/17 % wrong; four wrong in a row score 0 | Cognex DM |
| Data Matrix clock tracks | three of every five modules in a row right | Cognex DM |
| Data Matrix transition ratio, quiet zone over clock track | 6/8/10/12 % | Cognex DM |
| Data Matrix average of the parts | 4/3.5/3/2.5 | Cognex DM |
| The symbol's score is its lowest measurement | | Axicon 2D |
| Spot: 80% of the smallest module allowed | | GS1 |

### Egami's own rules

No source Egami uses states these.

- **Threshold halfway** between the two 1% means. Keyence 2D alone says the 2024 edition chooses it from the values' spread.
- **Unused error correction** counts every check codeword as usable. Small QR versions and Micro QR keep some back to detect
  errors, so the value can read high there.
- **The grid** is fitted by least squares to the edges between light and dark modules (position, size, lean and print growth),
  starting from the reader's corners. Grid nonuniformity is the largest distance from it, averaged over cells of 4 by 4
  modules.
- **Print growth** uses every edge between a light and a dark module. No source here says which part of the symbol it is
  measured on.
- **Fixed pattern parts**: a QR finder's part is the pattern, its separator and four modules of quiet zone outside; Micro QR
  takes the finder, timing and format rules with two modules of quiet zone. The lines inside a Data Matrix of several data
  regions are scored like its sides and tracks.
- **Scores between the limits** are straight lines.
- **Spot without a real size**: 80% of the measured module, and the result says so.
- **No score under 2 pixels a module**, or for light on dark, or for a clipped picture without `AcceptClipped`. Measured with
  drawn QR, Micro QR and Data Matrix at eight phases: sharp drawings score 4.0 from 2 pixels up (now and then 3.9). Drawings
  blurred by 0.2 of a module read down to 2.9 at 2 to 2.2 pixels a module, 3.5 at 2.5 to 3, and 4.0 from 4: use 4 pixels a
  module or more for a soft picture.
- A symbol whose content does not read back from its modules, at the threshold or near it, has only decode and symbol
  contrast.

## Comparison

See [comparison.md](comparison.md).
