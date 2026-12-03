# Vector drawings (ODG)

Egami.VectorFormats reads vector drawings from other programs and draws them through Egami.Drawing's canvas, so a page stays
vector on a PDF page or in SVG output and rasterizes the same on any OS. This preview reads OpenDocument drawings, the files
LibreOffice Draw writes: `.odg` packages, `.otg` templates and flat `.fodg` XML files (ODF 1.3 Part 3). It only reads and draws:
it does not write drawings. It is fully managed.

## Loading

`VectorDrawing.Load` reads a file, a stream or bytes in memory and finds the kind from the bytes, never from the extension.
`Kind` says what it holds (a `VectorDrawingKind`: `Odg`, `Otg` or `Fodg`), `Pages` lists the pages in order, and each
`VectorPage` gives its `Name` and its `Size` in points, 72 to the inch. `Thumbnail` is the small preview packages carry, when
there is one.

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#load)]

Loading is lenient. Anything the reader leaves out or draws differently is a warning in `Warnings`, with an `Odg.*` id (the
[diagnostics catalog](../diagnostics.md) lists them): a linked picture, an embedded chart with no replacement picture, a 3D scene,
a form control. A file that is not a drawing or is broken past reading throws an `EgamiException`, and a file of any size or
shape finishes: `VectorLoadOptions.Context` sets the limits (the package's size, what its parts inflate to) and the diagnostics
handler.

## Drawing

`VectorPage.Rasterize` draws a page into a new raster at a DPI (96 by default), or at a `Width` or `Height`, over a
`Background` (white by default, as the page is white in Draw):

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#rasterize)]

`VectorPage.Draw` draws it on any canvas: in points from the canvas's origin, or stretched to a box. On a PDF page or an SVG
canvas it stays vector.

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#draw)]

What a page draws:

- Its master page's shapes first, then its own, in the file's order, clipped to the page.
- Rectangles, ellipses, circles, arcs and segments, lines, polylines, polygons, paths, connectors, measure lines, custom
  shapes (their enhanced geometry evaluated), groups, captions and frames, each with its `draw:transform`.
- Styles with inheritance, from the default style down to the shape's own.
- Fills: solid colours, linear, axial, radial, ellipsoid, square and rectangular gradients (with steps and LibreOffice's
  multi-colour stops), hatches, tiled or stretched bitmaps, opacity and transparency gradients.
- Lines with widths, dashes, joins, caps and line ends (markers); shadows, blurred or not; glow.
- Text in shapes and text boxes: paragraphs, lists with bullets and numbers, spans with fonts, sizes, weights, colours,
  underlines, strike-through, superscript and subscript, set through Egami.Fonts with wrapping and alignment.
- Pictures: PNG, JPEG and every raster format Egami reads, SVG, EMF and WMF, in the package or as `office:binary-data`, with
  cropping, mirroring, opacity and greyscale; an object's replacement picture where the object itself is not drawn.

Not drawn in this preview: Fontwork (laid out as ordinary text), real 3D scenes, tables, form controls and media; each is a
warning.

## Text and fonts

Text names a face, which is looked up in `VectorRenderOptions.Fonts` (the installed fonts by default). A face the fonts lack is
replaced by a metric-compatible open font where one exists (Arial by Liberation Sans or Arimo, Times New Roman by Liberation
Serif or Tinos, Courier New by Liberation Mono or Cousine, Calibri by Carlito, Cambria by Caladea), then by your
`FontSubstitutions`, then by the generic family; each substitution is an `Odg.FontSubstituted` warning. Drawings from
LibreOffice name Liberation and DejaVu faces, which Windows lacks: add Egami.Fonts.Substitutes to `Fonts` on a server.

## Layers

A drawing's layers (`VectorDrawing.Layers`, the same list on every `VectorPage.Layers`) say whether their shapes are
shown, printed and locked. Shapes draw as their layer says unless `LayerVisibility` names it:

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#layers)]

## Encrypted drawings

A drawing saved with a password loads with `VectorLoadOptions.Password`. Every cipher LibreOffice and OpenOffice write is
read: AES-256 in CBC mode with PBKDF2 (the ODF 1.2 default), Blowfish in CFB mode (OpenOffice and older LibreOffice), and
AES-256-GCM with an Argon2id key (newer LibreOffice versions, which encrypt the whole package). Without a password, or with the
wrong one, `Load` throws a `VectorPasswordException`, whose `WrongPassword` says which.

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#password)]

## As an image format

`VectorFormat.Odg` registers drawings as an image format, so `Raster.Load`, `Raster.Probe` and every tool that reads images
read them: a page drawn at `VectorDecodeOptions.Dpi`, picked with `Frames` (page 1 by default). `Probe` reports the page
count as the frame count. `VectorDecodeOptions.Password` opens an encrypted drawing.

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#format)]

The `egami` command reads drawings the same way: `egami convert drawing.odg --page 2 --dpi 150 -o page2.png`.
