# Comparison with the Datalogic pictures

The only outside results found for linear barcodes: pictures with quality values, "provided by DATALOGIC" according to the
README of [EnricoPittini/Barcodes-verification](https://github.com/EnricoPittini/Barcodes-verification) (MIT licence,
"Copyright (c) 2022 Enrico Pittini"). The pictures are used for local testing only and are never committed, nor is any
crop of them.

**Licence.** The MIT licence is the student project's. Nothing in it or its README says that Datalogic licensed the
pictures or the spreadsheet under it, so treat both as Datalogic's, with no licence of their own.

**What measured the values.** Neither the README nor the spreadsheet names a device, software, edition, wavelength or
aperture. The spreadsheet's column header is "TestChart", its file was first saved in 1996 and last in 2008, so the
values predate ISO/IEC 15416:2016 and 2025.

## What the spreadsheet holds

Per picture: decodability, symbol contrast, modulation and defects, in percent. No grades, no minimum reflectance, no
minimum edge contrast, no overall score. The interleaved 2 of 5 rows have two decodability columns. The four C128 rows
labelled "Code39" repeat the C39 rows value for value (a copy in the spreadsheet), and the rows naming files C39_* twice
carry "Code128" labels the second time; the C128 pictures are compared with the rows labelled Code128, the C39 pictures
with the rows labelled Code39. UPC#02 has no values and no picture.

## How close Egami must be

Written after reading the spreadsheet and **before** Egami was run on any of the pictures. These are Egami's own bounds:
the device, its aperture and its calibration are unknown, and no free source publishes verifier tolerances.

| Measurement | Egami's value must be within |
| --- | --- |
| Symbol contrast | 8 percentage points |
| Modulation | 10 percentage points |
| Defects | 8 percentage points |
| Decodability | 12 percentage points |

And, whatever the values:

- In each series graded A to F (contrast UPC#03-07, modulation UPC#08-12, spots UPC#13-17, voids UPC#18-22, edge
  decodability UPC#23-27, bar decodability UPC#28-32), Egami's value for that measurement never moves the better way
  from A to F.
- For the picture's faulted measurement, Egami's score is within 1.0 of the score the spreadsheet's value gets under the
  same limits.

A difference outside these bounds is listed below with its cause if one is found. No rule is changed to fit these
pictures without a source.

## Results

Run 2026-12-23 with no options (spot estimated as 80% of the narrowest bar, no calibration).

The pictures are a camera's frames whose values are proportional to light, but a BMP does not say so, and Egami takes a
picture that says nothing as sRGB (IEC 61966-2-1). Run that way, the measured contrast falls far under the spreadsheet's and
many pictures do not decode at one threshold. With `raster.Metadata.ColorSpace = ColorSpaceHint.Linear` it follows them
closely. Both runs are counted below; the linear one is the comparison, and the gap is why the method's documentation tells a
caller with linear camera frames to say so.

| Within the bounds | Linear | Taken as sRGB |
| --- | --- | --- |
| Symbol contrast | 51 of 52 | 28 of 52 |
| Modulation | 12 of 52 | 4 of 52 |
| Defects | 41 of 49 | 29 of 49 |
| Decodability | 38 of 52 | 16 of 52 |
| Faulted measurement's score within 1.0 | 35 of 47 | 22 of 47 |

All six series A to F run the right way in the linear run; in the sRGB run modulation and voids do not.

### Differences and their causes

- **Modulation reads about 13 points low** wherever the print is not faulted in modulation (the series that is, UPC#08-12,
  is within 5). See [Why modulation reads low](#why-modulation-reads-low): most of it is in the pictures themselves.
- **Defects read low** on the spot and void series (UPC#15-17 and #20-22, EAN-13 and EAN128 defects), in order but about
  0.6 of the spreadsheet's values. The likely cause is the measuring spot, which the spreadsheet does not name: the estimate,
  0.8 of the narrowest bar, is wide. With a spot of 0.35 to 0.5 of the narrowest bar 46 or 47 of 49 are within the bounds.
  Nothing was changed to use this.
- **Code 39 decodability** (three of four) reads 22 to 31 points low, and **interleaved 2 of 5** reads 19 to 23 points low on
  the master, defects and contrast pictures and 17 high on the low-decodability one. Egami measures two-width symbologies by
  its own rule (see the checklist); the spreadsheet's formula is not published in a source Egami uses.
- **Code 128 and EAN128 decodability** reads 19 to 28 points low except on the low-decodability pictures. In EAN128-MASTER
  the lowest value is the stop character's bar total (GS1's V2): its bars measure about a quarter module wide each, against
  under a tenth in most of the symbol. A likely cause, not tested, is uneven light across the picture against the one
  threshold; the other Code 128 pictures were not traced.
- **UPC#11 and #12 decodability** reads 23 to 25 points low: pictures with very weak narrow elements. Cause not traced.
- **Quiet zone** (not in the spreadsheet): the master charts print their alignment marks 5.5 to 8 modules from the symbol,
  inside the quiet zone GS1 asks for, so the EAN-13, UPC-A, EAN128 and I25 masters lose the lines that cross a mark, and
  UPC#01 sits at the limit of 8. These measured values are Egami's; the marks are visible in the pictures.

The spreadsheet's values are not repeated here: like the pictures, they are for local testing only.

## Why modulation reads low

Measured 2026-12-23, all pictures taken as linear.

**Not the measuring spot.** Modulation with the spot set to each share of the narrowest bar (by a temporary change, not an
option):

| Spot | 0.02 | 0.2 | 0.35 | 0.5 | 0.65 | 0.8 |
| --- | --- | --- | --- | --- | --- | --- |
| Mean, Egami minus spreadsheet, points | -11.5 | -10.6 | -10.4 | -10.1 | -11.2 | -13.0 |
| Within 10 points, of 52 | 17 | 20 | 21 | 17 | 16 | 12 |

**The pictures do not hold the values.** A separate script, with none of Egami's code and no spot, took modulation from the
raw values along single rows (51 pictures; UPC#07 is too faint for it). On the 46 not faulted in modulation the raw pixels
are on average 11 points under the spreadsheet, 29 of them more than 10 under, and one above. Egami with almost no spot
agrees with the script within a point on eight of nine pictures tried (4 points on the ninth). Any spot only lowers the
value, so no setting of this check could reach the spreadsheet's from these pixels. In the pictures a narrow space does not
return to the level of the paper: blur of the camera's optics, or of the print as photographed. The spreadsheet's column is
headed "TestChart", so its values probably describe the printed chart, measured with other optics.

Also ruled out:

- **Too few pixels.** The pictures have about 4 to 9 pixels a narrow bar, and the gap does not shrink with more of them
  (correlation -0.37 the other way).
- **A wrong edge.** On 456 of 520 scan lines the weakest edge is a narrow space beside its bar; on 50 a wider space; on 14 a
  space under 0.6 of a bar, all in the two Code 39 pictures with faults, where the spaces really are that narrow. None is a
  quiet zone or an alignment mark.

**What pixels cost.** Drawn EAN-13 and Code 128 with a known Gaussian blur match, within 1.5 points, a round spot laid over
the drawing blurred by two one-pixel squares: the camera's pixel, and the square Egami takes each pixel to be. The second is
Egami's own. It lowers modulation by about 3.5 points at 3 pixels a narrow bar, 2 at 4, 1 at 6 and 0.5 at 8. Against an
instrument with no pixels at all the whole loss is up to 8, 4, 2 and 1 points. At the size of these pictures it explains
about 1 of the 13. It is left as it is: no source Egami uses says how to take it out.

## When to trust the modulation score

It is the modulation of the **picture**, which is the print's less what the camera lost. It can be trusted as a measure of
the print when the picture is sharp, is linear or says so, and has about 6 pixels or more a narrow bar. A soft picture, or a
small one, reads low: a score can then be a grade's width (1.0) under what a verifier would give the same print. In these
pictures the error is nearly always on the strict side.

