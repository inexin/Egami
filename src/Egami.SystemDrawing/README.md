# Egami.SystemDrawing

Egami.SystemDrawing is a System.Drawing drop-in: System.Drawing.Common's API on every OS, in managed code.

- `Bitmap`, `Image` and `Icon` with all 14 GDI+ pixel formats, `GetPixel`, `SetPixel` and `LockBits`, converted exactly as GDI+
  converts them.
- `Image.FromFile`, `FromStream` and `Save` through Egami's codecs, with GDI+'s pixel formats, palettes, frames, property items,
  `ImageCodecInfo` and encoder parameters.
- `Graphics` with every Draw, Fill and DrawImage overload, transforms, clipping and regions, pens, brushes and `GraphicsPath`,
  measured against GDI+ on Windows.
- Fonts and text: `Font`, `FontFamily`, `StringFormat`, `DrawString` and `MeasureString` laid out as GDI+ lays text out, with
  ClearType. Reference Egami.Fonts.Substitutes and set `SystemDrawingOptions.FontSubstitutes = SubstituteFonts.Find` for
  metric-compatible stand-ins where Windows' fonts are not installed.
- Metafiles: WMF, EMF and EMF+ read and drawn, and EMF and EMF+ recorded with `Graphics.FromImage`. The GDI+ 1.1 effects,
  `BufferedGraphics` and `ImageAnimator`.
- Printing: `PrintDocument`, its settings and print preview, printing to the page writers (PDF or your own) the app names as
  printers at startup, and an image printer that writes PNG, JPEG, BMP, TIFF or EMF pages.
- Swap the package reference: `System.Drawing`, `Egami.SystemDrawing` and `Egami.SystemDrawing.Printing` come in as implicit
  usings. Members that need Windows handles throw `PlatformNotSupportedException` and warn at compile time.

This is a preview (1.0.0-preview.4). See the
[System.Drawing drop-in guide](https://inexin.github.io/Egami/v1/articles/guides/system-drawing.html) for moving code over and
the known differences, and the [migration guide](https://inexin.github.io/Egami/v1/articles/guides/system-drawing-migration.html)
for moving on to Egami's own API.

Egami is MIT-licensed, fully managed C# for .NET 10: no native binaries, no P/Invoke and no third-party dependencies, trimming
and Native AOT clean. Documentation: [inexin.github.io/Egami](https://inexin.github.io/Egami/). Source and changelog:
[github.com/inexin/Egami](https://github.com/inexin/Egami).
