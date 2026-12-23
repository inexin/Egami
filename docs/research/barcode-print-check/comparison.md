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
  is within 5). Modulation and defects both depend on the size of the measuring spot, which the spreadsheet does not name.
  The estimate, 0.8 of the narrowest bar, is wider than the spot GS1 names for EAN/UPC, and a wider spot smooths narrow
  elements.
- **Defects read low** on the spot and void series (UPC#15-17 and #20-22, EAN-13 and EAN128 defects), in order but about
  0.6 of the spreadsheet's values: the same spot. As a check of that cause only, a run with `BarWidthMillimeters = 0.26`
  (spot 0.125 mm, about half a bar) puts 46 of 49 defect values and 17 of 52 modulation values within the bounds. The size of
  these prints is not known, and nothing was changed to use it.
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
