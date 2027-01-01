# Vector drawings (ODG, CDR, CMX)

Egami.VectorFormats reads vector drawings from other programs and draws them through Egami.Drawing's canvas, so a page stays
vector on a PDF page or in SVG output and rasterizes the same on any OS. This preview reads OpenDocument drawings, the files
LibreOffice Draw writes: `.odg` packages, `.otg` templates and flat `.fodg` XML files (ODF 1.3 Part 3), and CorelDRAW drawings
from CorelDRAW 3 to 2024 and Corel Presentation Exchange (CMX) files (see [CorelDRAW drawings](#coreldraw-drawings) and
[CMX drawings](#cmx-drawings)). It only reads and draws:
it does not write drawings. It is fully managed. The package also plays [Lottie animations](lottie.md).

## Loading

`VectorDrawing.Load` reads a file, a stream or bytes in memory and finds the kind from the bytes, never from the extension.
`Kind` says what it holds (a `VectorDrawingKind`: `Odg`, `Otg`, `Fodg`, `Cdr` or `Cmx`), `Pages` lists the pages in order, and each
`VectorPage` gives its `Name` and its `Size` in points, 72 to the inch. `Thumbnail` is the small preview packages carry, when
there is one.

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#load)]

Loading is lenient. Anything the reader leaves out or draws differently is a warning in `Warnings`, with an `Odg.*` id, or a `Cdr.*` id for CorelDRAW and CMX (the
[diagnostics catalog](../diagnostics.md) lists them): a linked picture, an embedded chart with no replacement picture, a 3D scene,
a form control. A file that is not a drawing or is broken past reading throws an `EgamiException`, and a file of any size or
shape finishes: `VectorLoadOptions.Context` sets the limits (the package's size, what its parts inflate to) and the diagnostics
handler. A package whose entries' headers claim more than `MaxTotalBytes` together is refused before any is read; the same
goes for the ZIP files of CorelDRAW. What a CorelDRAW or CMX load keeps (what it inflates, its pictures and text, and the
arrowheads, dashes and gradient stops it makes for its shapes) counts against `MaxTotalBytes` too. An OpenDocument drawing's XML nodes, style properties, path points, text and pictures are also limited as a whole, the
first four in proportion to `MaxTotalBytes`: past a limit `Load` throws a `LimitExceededException`, except that further
pictures are left out with an `Odg.PictureSkipped` warning.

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
  underlines, strike-through, superscript and subscript, set through Egami.Fonts with wrapping and alignment; exact,
  proportional and minimum line heights and space between lines; lists that start at a number, show the numbers of the
  levels above or go on from the list before; page number, page count and page name fields.
- Pictures: PNG, JPEG and every raster format Egami reads, SVG, EMF and WMF, in the package or as `office:binary-data`,
  stretched to their frame, with cropping, mirroring, opacity and greyscale (black and white draws in greys); an object's
  replacement picture where the object itself is not drawn.

Not drawn in this preview: Fontwork (laid out as ordinary text), real 3D scenes, tables, form controls and media; each is a
warning.

## Text and fonts

Text names a face, which is looked up in `VectorRenderOptions.Fonts` (the installed fonts by default). A face the fonts lack is
replaced by a metric-compatible open font where one exists (Arial by Liberation Sans or Arimo, Times New Roman by Liberation
Serif or Tinos, Courier New by Liberation Mono or Cousine, Calibri by Carlito, Cambria by Caladea), then by your
`FontSubstitutions`, then by the generic family; each substitution is an `Odg.FontSubstituted` warning. Drawings from
LibreOffice name Liberation and DejaVu faces, which Windows lacks: add Egami.Fonts.Substitutes to `Fonts` on a server.
Text inside an SVG picture uses `Fonts` too, when you give them, but not `FontSubstitutions`.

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

## CorelDRAW drawings

`VectorDrawing.Load` reads CorelDRAW drawings (`.cdr`, and `.cdt` templates) of CorelDRAW 3 to CorelDRAW 2024: the RIFF files
of versions 3 to X3, the ZIP files of X4 and X5, and the ZIP files of X6 and later, whose records sit in separate data streams.
Compressed lists are inflated. Files of CorelDRAW 1 and 2 throw an `UnsupportedFormatException` that names the version.

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#cdr)]

What a page draws:

- Its layers, back to front, without the guides, desktop and grid layers or hidden ones; the master page's own setup layers
  are not drawn, and its content layers are drawn on every page that lists them. Groups keep their order, and each object its
  transform.
- Rectangles with round, scalloped or chamfered corners, ellipses, arcs and pies, curves, polygons and stars, and
  B-spline curves.
- Fills: uniform colours; linear, radial, conical and square fountains with their stops, pad and centre; two-colour and
  full-colour bitmap patterns and textures, tiled at their size; uniform transparency.
- Outlines with widths, dashes, caps, joins, arrowheads and the scale-with-object setting.
- Colours in RGB, CMYK (through Egami's colour management, with the file's CMYK profile or FOGRA39), CMY, grey, HSB, HLS, YIQ
  and Lab. A palette colour, such as Pantone, is drawn from the value the file stores; one with no stored value is drawn black
  with a `Cdr.PaletteColor` warning, as Corel's palette tables are not shipped.
- Bitmaps, in colour, grey or 1-bit, clipped to their outline.
- Artistic and paragraph text through Egami.Fonts: fonts with their charsets (8-bit text in its code page, the Symbol font
  as Greek and signs), sizes, bold and italic, colours (text with no fill is not filled), character outlines, raised and lowered runs, alignment, line and
  paragraph spacing and indents, from the runs and the style table. Paragraph text wraps in its frame, and linked frames
  draw their text in the last one; text fitted to a path keeps each character's place and angle.
- The thumbnail the file keeps, as `Thumbnail`.

CorelDRAW 3 to 6 files draw the same things, read from their older records: 16-bit coordinates before version 6, version 3's
fills, outlines and transforms kept in the object, version 4's artistic text kept in the object, and bitmaps stored as BMP
files (versions 3 and 4). A paragraph frame shaped by an envelope in a CorelDRAW 6 template is laid out as a rectangle.

Not drawn in this preview: symbols, envelopes and perspective (drawn undistorted, text too), vector patterns, PostScript
fills, fountain transparency, text filled with a fountain (drawn in its first colour) and OLE objects; each is a warning.

## CMX drawings

`VectorDrawing.Load` reads Corel Presentation Exchange files (`.cmx`), which CorelDRAW 5 and later export and which clip-art
collections ship: 16-bit and 32-bit files, little-endian (`RIFF`) and big-endian (`RIFX`), and CorelDRAW 7's packed clip art,
`.cdr` files whose `CDRX` body is a deflated CMX file. `Kind` is `Cmx`.

What a page draws:

- Its layers and groups, back to front, with the page's own size.
- Rectangles with round corners, ellipses, arcs and pies, and curves.
- Fills: uniform colours; linear, radial, conical and square fountains with their stops, pad and centre; two-colour bitmap
  patterns and full-colour bitmap fills, tiled at their size; a uniform transparency lens.
- Outlines with widths, dashes, caps and joins; colours as in CorelDRAW files.
- Bitmaps, in colour, grey or 1-bit, and the thumbnail the file keeps.

Not drawn in this preview: text, clipping regions and PowerClip containers (what they clip is drawn whole), and lenses other
than a uniform transparency; each is a warning.

## As an image format

`VectorFormat.Odg`, `VectorFormat.Cdr` and `VectorFormat.Cmx` register drawings as image formats, so `Raster.Load`, `Raster.Probe` and every tool that reads images
read them: a page drawn at `VectorDecodeOptions.Dpi`, picked with `Frames` (page 1 by default). `Probe` reports the page
count as the frame count. `VectorDecodeOptions.Password` opens an encrypted drawing.

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#format)]

The `egami` command reads drawings the same way: `egami convert drawing.odg --page 2 --dpi 150 -o page2.png`, or
`egami convert logo.cdr -o logo.png`.
