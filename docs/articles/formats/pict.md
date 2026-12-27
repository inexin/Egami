# PICT

PICT is the Macintosh's picture format: a list of QuickDraw drawing commands (shapes, patterns, text, bitmaps and QuickTime
images), not a grid of pixels. Egami reads it through the Egami.Formats.Extended package by drawing the commands the way a
Macintosh does, writes a raster as a version 2 picture, and gives applications the QuickDraw calls themselves (`QuickDrawPort`) with
a recorder that turns them into a picture. Register it with `WithPict()` or `WithExtendedFormats()` ([Extended formats](extended.md)).
`WithExtendedFormats()` also registers MacPaint documents (`MacPaintFormat`) and QuickTime image files (`QuickTimeImageFormat`),
both read only.

| | |
| --- | --- |
| Reads | Version 1, version 2 and extended version 2 pictures, as `.pict` files (512-byte header first) or bare as a `PICT` resource holds them |
| Writes | Version 2 pictures with an extended header and a pixel map: 1, 2, 4 and 8-bit indexed, 16-bit, 24-bit and 32-bit with an alpha plane |
| Natural pixel type | `Rgba8` |
| `FormatInfo` | `PictFormat.Info`: name `PICT`, extensions `.pict`, `.pct` and `.pic`, MIME type `image/x-pict` |

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#pict-load)]

## Writing

`Save` to `.pict` or `.pct` writes a version 2 picture of the raster: an extended header with the raster's resolution (72 dpi when
it has none), the clip, the ICC profile as picture comments when the raster has one, and the pixels as `PackBitsRect` or
`DirectBitsRect` opcodes, packed the way QuickDraw's reader expects. An image wider than one opcode holds is split into vertical
strips. Rows are taken from the raster one at a time, so the writer needs a few buffers, not a copy of the image.
`StripMetadata` writes 72 dpi and no profile.

`PictWriterOptions.PixelFormat` picks what is stored. `Auto` (the default) follows the pixels: a white and black image is a plain
1-bit BitMap, an image with up to 256 colours is indexed at the depth that holds them (2, 4 or 8 bits), and anything else is 24-bit
color, or 32-bit with an alpha plane when any pixel is not opaque. The other values force a format: `Rgb555` is lossy (5 bits per
component), and the indexed ones take the image's colours or a `Palette` and map each pixel to the nearest entry.

PICT has no alpha channel. An alpha plane is stored as a fourth component, which QuickDraw ignores and Egami's reader drops unless
`PictReaderOptions.PreserveAlpha` is set; `PictWriterOptions.FlattenOnto` composites transparent pixels onto a color instead, so a
plain picture stays opaque. Reading a picture written at a resolution other than 72 dpi gives its frame size (the image scaled to
72 dpi) unless `PictReaderOptions.Resolution` is `PictResolution.Native`. Images over 32,767 pixels on a side cannot be stored
(`NotSupportedException`), and a palette that does not fit the depth, or an image with more colours than the chosen indexed
format holds, is an `ArgumentException`.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#pict-save)]

## Drawing with QuickDraw calls

`QuickDrawPort` is a canvas you draw on with the Macintosh's QuickDraw calls, pixel for pixel as the chosen QuickDraw draws them:
a pen (location, size, pattern, transfer mode), `MoveTo` and `LineTo`, and `DrawRect`, `DrawOval`, `DrawRoundRect`, `DrawArc`,
`DrawPolygon` and `DrawRegion`, each with a `QuickDrawVerb` (`Frame`, `Paint`, `Erase`, `Invert` or `Fill` with a pattern).
Transfer modes are `TransferMode`, text styles `QuickDrawStyle`, and `GetFontInfo` gives a `QuickDrawFontInfo`. Colors are `Rgba8` and rectangles `Rect`; coordinates are QuickDraw's 16 bits, and a value outside them is an
`ArgumentOutOfRangeException`. Patterns are `QuickDrawPattern` (the 8 by 8 bit patterns, and `Gray`, `LightGray`, `DarkGray`),
clipping and fills take a `QuickDrawRegion` (shapes combined with `Union`, `Intersect`, `Difference` and `Xor`), text uses the
bitmap fonts of `QuickDrawOptions.Fonts` as above, and `CopyBits` draws a raster, scaled, through any transfer mode and a mask. A
new port is transparent: erase it first for the white of a Macintosh window. `ToRaster` gives the canvas as a raster of any pixel
type.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#quickdraw-port)]

### Recording a picture

`PictureRecorder.Open` (a frame) or `OpenWithResolution` (a rectangle at a resolution) starts a picture on a port, as `OpenPicture`
and `OpenCPicture` do; every drawing call made until `Close` becomes the opcodes QuickDraw writes for it, with the state they need,
and `Close` returns the picture's bytes, with the 512-byte file header on request. The pen is hidden while a picture is open, so
the canvas is not drawn on. `DrawPicture` (in `PictPortExtensions`, an extension of `QuickDrawPort`) plays a picture into a port; played into a recording
port, it is recorded again. A recording grows in memory up to the canvas budget (256 MiB): past it a drawing call throws
`LimitExceededException`. A picture cannot hold a region or polygon whose data is over 64 KB, or a pixel row over 16,382 bytes
(`NotSupportedException`).

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#pict-record)]

## Reading

Load draws the picture into a raster the size of its frame, at 72 dpi, as `DrawPicture` draws it into its own frame. A picture
that carries a higher resolution (extended version 2) is scaled into the frame; `PictReaderOptions.Resolution` set to
`PictResolution.Native` draws it at its own resolution instead, one pixel per unit, and `Metadata.Resolution` says which. Pixels
the picture never draws stay transparent. Probe reads the size from the header without drawing.

Every opcode of *Inside Macintosh: Imaging With QuickDraw*, Appendix A, is parsed or skipped by its operand size. The renderer
reproduces QuickDraw's integer behaviour exactly: regions and the scan conversion of ovals, round rectangles, arcs and polygons,
pen sizes and patterns, all transfer modes (Boolean, arithmetic and hilite), CopyBits and StretchBits with QuickDraw's row and
column scaling, colorizing of 1-bit sources, and pixel maps of 1 to 32 bits, indexed, direct, packed or planar, with PackBits
rows. Two QuickDraws differ in rounding and edge rules, and `PictReaderOptions.QuickDraw` picks one: `QuickDrawVersion.MacOS9`
(the default) or the 68k ROM's `QuickDrawVersion.MacRom`. `PictReaderOptions.ScreenDepth` draws as a screen of 1, 2, 4, 8 or 16
bits would, with the Macintosh's default colour tables, QuickDraw's colour matching and its dithering; the result is still RGBA.

### Text

QuickDraw draws text with bitmap fonts, and no fonts are built in. Add the resource forks of a font suitcase, the System file or
an application to a `FontLibrary` (`AddResourceFork`, or `AddFamily`, `AddNfnt` and `AddFont` for single resources) and pass it
as `PictReaderOptions.Fonts`: the Font Manager's choice of strike, scaling and style, and the character generator, then place
every pixel as the Macintosh does. Text in a family the library lacks goes to `PictReaderOptions.TextFallback`, an
`ITextFallback` that rasterizes a run (a `TextFallbackStyle`: font, face and size) into a `TextFallbackMask` (TrueType-only
families, for one); with neither, the text is left out and the
pen does not move.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#pict-options)]

### QuickTime images

A picture can hold QuickTime-compressed images. Egami decodes the still-image codecs of the era itself: Animation (`rle `),
Cinepak (`cvid`), Apple Video (`rpza`), Graphics (`smc `), Planar RGB (`8BPS`), raw (`raw `), YUV (`yuv2` and `YVU9`), TGA
(`tga `) and MacPaint (`PNTG`). JPEG, PNG, GIF, TIFF, WebP and Windows BMP images go through Egami's own readers. An image in
another codec is not drawn; the picture's own fallback drawing shows, as on a Macintosh without that decompressor.

### Damaged and hostile files

Truncated or invalid data is `CorruptDataException`, and a pixel format or codec the reader does not draw is
`NotSupportedException`. The size is checked against the context's [safety limits](../guides/untrusted-input.md) before anything
is drawn, so a picture cannot ask for a canvas the limits forbid. The buffers its data sizes before it supplies the bytes (a pixel map's rows from `rowBytes` and the bounds, the bitmap of a QuickTime image from its description) are checked as well: each is refused with `LimitExceededException` when it is over `MaxTotalBytes`, `MaxPixels` or what is left of the memory budget, and rows the data cannot hold are `CorruptDataException`, before anything is allocated. The renderer allocates per picture, not per pixel.

### MacPaint and QuickTime image files

`MacPaintFormat` reads MacPaint documents (`.mac`, `.pntg`, `.pnt`), 576 by 720 black and white, with or without a MacBinary
wrapper; a document with rows missing is white there. MacPaint has no magic number, so detection checks the header and the first
packed row. `QuickTimeImageFormat` reads QuickTime image files (`.qtif`, `.qti`) with the codecs listed above and the file's ICC
profile. Both are registered by `WithMacPaint()` and `WithQuickTimeImage()`, and by `WithExtendedFormats()`.

### Detection

PICT has no magic number. Detection finds a `.pict` file (the picture's version and header opcodes follow the 512-byte header,
zero or not) and a bare version 2 picture, whose frame, version opcode and header opcode are a signature. A bare version 1
picture has only a two-byte version opcode, too weak to detect: it loads when the format is named (`Raster.Load(path, PictFormat.Info)`),
or in a `.pict` file with an all-zero header.

## Checking against a Macintosh

The renderer is checked pixel for pixel against pictures drawn by Mac OS 9 and ROM-era Macintosh emulators. The test pictures
(`tests/images/pict/golden`) cover shapes, pen modes, lines, CopyBits in every mode and depth, colours, text, a 144 dpi picture
and origin and clip changes. The screenshots and Apple's fonts are not in the repository, so that comparison runs only where you
have them: capture each picture in SimpleText at 100% on a screen of millions of colours, save the screenshots as
`screens/<name>.png` and the font resource forks in `fonts/` in a folder, and set `EGAMI_PICT_GOLDEN` to it before running the
tests of `Egami.Formats.Extended.Tests` (`Pict.GoldenTests`).

The code was written from Apple's documentation and from the behaviour of Mac OS 9 and the 68k ROM. Where Apple's opcode table (*Imaging With QuickDraw*, Appendix A) and the Macintosh differ, the reader does what the Macintosh does: the reserved opcodes `$00D0` to `$00DF` carry a 2-byte length, not the table's 4. Comments in the source cite
sections of the notes it was written from, ClassicMac's `docs/formats/graphics/pict.md`, `quickdraw.md` and `quicktime.md`
(<https://github.com/inexin/ClassicMac>).
