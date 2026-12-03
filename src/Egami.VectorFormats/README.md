# Egami.VectorFormats

Egami.VectorFormats reads vector drawings from other programs. This preview reads OpenDocument drawings, CorelDRAW drawings (CorelDRAW 7 to 2024) and CMX files.

- Reads LibreOffice Draw's `.odg` packages, `.otg` templates and flat `.fodg` files, password-protected ones too (AES and
  Blowfish, PBKDF2 and Argon2id keys).
- Draws their pages onto Egami.Drawing's canvas: shapes, gradients, hatches, bitmaps, line ends, shadows, text set through
  Egami.Fonts, and raster, SVG, EMF and WMF pictures. They stay vectors in PDF and SVG output and rasterize on any OS.
- Registered in a context (`WithFormat(VectorFormat.Odg)`, `WithFormat(VectorFormat.Cdr)`, `WithFormat(VectorFormat.Cmx)`), loads drawings as images through `Raster.Load`, a page at a DPI.

See the [vector drawings guide](https://inexin.github.io/Egami/v1/articles/guides/vector-formats.html).

Egami is MIT-licensed, fully managed C# for .NET 10: no native binaries, no P/Invoke and no third-party dependencies, trimming
and Native AOT clean. Documentation: [inexin.github.io/Egami](https://inexin.github.io/Egami/). Source and changelog:
[github.com/inexin/Egami](https://github.com/inexin/Egami).
