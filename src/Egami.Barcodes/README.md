# Egami.Barcodes

Egami.Barcodes writes and reads barcodes.

- Writes 1D, 2D and postal (Japan Post, USPS Intelligent Mail, Royal Mail, KIX and Australia Post) barcodes and draws them onto Egami.Drawing's canvas, so they stay vectors in PDF and SVG output, or onto
  rasters.
- Writes and reads QR Code, Micro QR Code, Rectangular Micro QR Code (rMQR), Data Matrix, PDF417, MicroPDF417, Aztec Code,
  MaxiCode and the common linear symbologies.
- Reads 1D and 2D barcodes from rasters, in photos too, with the symbol's version, level and size.
- Checks how well a linear barcode, QR Code, Micro QR Code or Data Matrix is printed, scoring it from 0.0 to 4.0 (Egami's
  own check, not an ISO grade; it proves no compliance).
- Splits a message over QR Code and Macro PDF417 sequences (structured append) and joins the parts it reads.

See the [barcodes guide](https://inexin.github.io/Egami/v1/articles/guides/barcodes.html), and the
[reading guide](https://inexin.github.io/Egami/v1/articles/guides/barcode-reading.html).

Egami is MIT-licensed, fully managed C# for .NET 10: no native binaries, no P/Invoke and no third-party dependencies, trimming
and Native AOT clean. Documentation: [inexin.github.io/Egami](https://inexin.github.io/Egami/). Source and changelog:
[github.com/inexin/Egami](https://github.com/inexin/Egami).
