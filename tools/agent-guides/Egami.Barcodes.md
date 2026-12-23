# Egami.Barcodes: guide for coding agents

Egami.Barcodes writes and reads barcodes: 1D (Code 128, GS1-128, Code 39, Code 93, Codabar, GS1 DataBar, ITF, EAN and UPC) and 2D (QR, Micro QR, Data
Matrix, PDF417, Aztec), and writes the 4-state postal codes of Japan Post (from a prepared postal code and address number), USPS (Intelligent
Mail), Royal Mail (RM4SCC), PostNL (KIX) and Australia Post. It draws them onto Egami.Drawing's canvas, so they stay vectors in PDF and SVG output, or onto rasters, and
reads the 1D and 2D ones from rasters (`BarcodeFormat.All` leaves out `BarcodeFormat.Postal`).

Namespaces: `Egami.Barcodes`, with `Egami`, `Egami.Pixels` and `Egami.Drawing`.

{{shared}}

## Entry points

- `Barcode.Create(format, data)`, or one method per symbology such as `Barcode.Qr`, `Barcode.Code128` and `Barcode.DataMatrix`,
  with its options (`QrOptions` and others); `Gs1.Parse` for GS1 element strings.
- `barcode.ToRaster(pixelsPerModule)`: black on white, quiet zone included.
- `canvas.DrawBarcode(barcode, rect, paint)`, and `barcode.ToPath()`: as vectors.
- `raster.ReadBarcodes(options)` and `raster.ReadBarcode(options)`: find and decode; `BarcodeReaderOptions.Formats` limits what
  is looked for.
- `raster.CheckBarcodePrint(options)`: how well each linear barcode, QR Code, Micro QR Code and Data Matrix is printed, 0.0
  to 4.0. It is Egami's own check, not an ISO/IEC 15416 or 15415 grade, so don't call it one. `Edition` picks the 2016 rules
  (default) or the 2025 ones for linear barcodes; the 2025 ones rest on one published source.

## Samples

From a table of formats and data:

{{sample Barcodes.cs#barcode-create}}

QR codes:

{{sample Barcodes.cs#barcode-qr}}

Micro QR codes, for small marks:

{{sample Barcodes.cs#barcode-micro-qr}}

On a canvas:

{{sample Barcodes.cs#barcode-draw}}

Reading:

{{sample Barcodes.cs#barcode-read}}

Checking a print:

{{sample Barcodes.cs#barcode-print-check}}

A drawn or rendered barcode (pure black on white) needs `AcceptClipped`:

{{sample Barcodes.cs#barcode-print-check-drawing}}

## Common mistakes

- Making a small raster and scaling it up, or scaling a barcode image to a size that is not a whole number of pixels per
  module. Pass `pixelsPerModule` to `ToRaster`, or draw with `DrawBarcode`, where modules snap to whole pixels on rasters.
- Cutting off the quiet zone. `ToRaster` and `DrawBarcode` keep it inside the size you give; don't crop it away.
- Reading for every format when you know which one to expect: set `BarcodeReaderOptions.Formats`, so the reader skips the
  others.
- Judging a print from a soft or small picture: give `CheckBarcodePrint` about 6 pixels a narrow bar (linear) or 4 a module
  (2D). Set `Metadata.ColorSpace` to linear only for values proportional to light, not for ordinary photos, and keep color
  pictures in color (the red channel is measured).
- Putting GS1 data into a plain Code 128 or QR string. Parse it with `Gs1.Parse` so the FNC1 characters are right.

## More

- Barcodes guide: https://inexin.github.io/Egami/v1/articles/guides/barcodes.html
- Reading guide: https://inexin.github.io/Egami/v1/articles/guides/barcode-reading.html
- Every page in one list: https://inexin.github.io/Egami/v1/llms.txt
- API reference: https://inexin.github.io/Egami/v1/api/Egami.Barcodes.html
