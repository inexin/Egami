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
