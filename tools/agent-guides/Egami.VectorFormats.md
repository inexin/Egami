# Egami.VectorFormats: guide for coding agents

Egami.VectorFormats reads vector drawings from other programs and draws them onto Egami.Drawing's canvas. This preview reads
OpenDocument drawings (LibreOffice Draw's `.odg` packages, `.otg` templates and flat `.fodg` files, encrypted ones too) and
CorelDRAW drawings (`.cdr` and `.cdt` from CorelDRAW 3 to 2024) and CMX files (`.cmx`, and CorelDRAW 7 clip art). Pages
stay vectors in PDF and SVG output and rasterize on any OS, at a DPI or a size. It also plays Lottie animations (.json, .lottie, .tgs).

Namespaces: `Egami.VectorFormats`, with `Egami`, `Egami.Pixels`, `Egami.Drawing` and `Egami.Fonts`.

{{shared}}

## Entry points

- `VectorDrawing.Load(path)` (also streams and bytes): `Kind`, `Pages`, `Layers`, `Thumbnail` and `Warnings`.
- `page.Size` is in points, 72 to the inch; `page.Name` is the page's name in Draw.
- `page.Rasterize<TPixel>(VectorRenderOptions)`: a raster at a `Dpi` (96 by default), or a `Width` or `Height`, over white.
- `page.Draw(canvas, box)`: on any canvas, raster or PDF page, stretched to a box when one is given.
- `VectorRenderOptions.Fonts` and `FontSubstitutions`: the fonts text is set in. `LayerVisibility` shows or hides layers.
- `VectorLoadOptions.Password`: opens an encrypted drawing; without it `Load` throws `VectorPasswordException`.
- `EgamiContext.WithFormat(VectorFormat.Odg)`, `WithFormat(VectorFormat.Cdr)` and `WithFormat(VectorFormat.Cmx)`: drawings load through `Raster.Load`, a page picked with `Frames` and drawn at
  `VectorDecodeOptions.Dpi`.

- `LottieAnimation.Load(path)` (also streams and bytes): `Size`, `FrameRate`, `Duration`, `Markers`, `SlotIds` and `Warnings`.
- `animation.Rasterize<TPixel>(time)`, `RasterizeAnimation<TPixel>()`, `RenderFrames<TPixel>()` and `Draw(canvas, box, time)`.
- `LottieLoadOptions.Fonts`: a `FontCollection` for text whose outlines the file does not carry (default: installed fonts).
- `LottieLoadOptions.Resolver`: opens pictures outside the file (`Egami.Svg.SvgResolvers.SameDirectory`).
- `LottieLoadOptions.AnimationId`, `ThemeId` and `Slots` (`LottieSlotValue.FromColor`, `FromText`, ...): choose from a `.lottie`
  package and fill slots; `animation.AnimationIds`, `ThemeIds` and `SlotIds` list them.
- `EgamiContext.WithFormat(VectorFormat.Lottie)`: animations load through `Raster.Load`, every frame; `LottieDecodeOptions`
  chooses the animation, theme, slots, scale, frame rate or one moment.

## Samples

Load a drawing:

{{sample VectorFormats.cs#load}}

Page to PNG:

{{sample VectorFormats.cs#rasterize}}

Draw on a canvas:

{{sample VectorFormats.cs#draw}}

Through `Raster.Load`:

{{sample VectorFormats.cs#format}}

A CorelDRAW drawing:

{{sample VectorFormats.cs#cdr}}

An encrypted drawing:

{{sample VectorFormats.cs#password}}

A Lottie animation:

{{sample VectorFormats.cs#lottie}}

As an animated GIF:

{{sample VectorFormats.cs#lottie-animation}}

With pictures beside it, and through `Raster.Load`:

{{sample VectorFormats.cs#lottie-resolver}}

A `.lottie` package, its themes and slots:

{{sample VectorFormats.cs#lottie-slots}}

{{sample VectorFormats.cs#lottie-format}}

## Common mistakes

- Expecting LibreOffice's fonts on Windows or a server. Drawings name Liberation and DejaVu faces; metric-compatible faces are
  used when installed, else the generic family, with an `Odg.FontSubstituted` warning. Add Egami.Fonts.Substitutes to `Fonts`.
- Rasterizing a page to put it into a PDF or SVG. `Draw` it on that canvas instead, so it stays vector.
- Treating `Size` as pixels. It is in points; `Rasterize` turns it into pixels at the `Dpi`.
- Reading `Pages[n]` with a page number from a user: pages count from 0, as `Frames` does.
- Registering only `VectorFormat.Odg` and expecting `.cdr` files to load through `Raster.Load`: register `VectorFormat.Cdr`
  (and `VectorFormat.Cmx` for `.cmx`) too. `VectorDrawing.Load` reads them all without registering anything.
- Expecting Pantone and other palette colours from a CorelDRAW file that stores no value for them: they are drawn black, with
  a `Cdr.PaletteColor` warning.
- Expecting text in CMX files: it is not drawn, with a `Cdr.TextSkipped` warning.
- Expecting every Lottie expression or effect to draw: only `loopIn`, `loopOut` and ten effects do; the rest is left out with a `Lottie.*` warning.
- Ignoring `Warnings`. Linked pictures, charts without a replacement picture, 3D scenes and form controls are left out there.

## More

- Vector drawings guide: https://inexin.github.io/Egami/v1/articles/guides/vector-formats.html
- Lottie guide: https://inexin.github.io/Egami/v1/articles/guides/lottie.html
- Every page in one list: https://inexin.github.io/Egami/v1/llms.txt
- API reference: https://inexin.github.io/Egami/v1/api/Egami.VectorFormats.html
