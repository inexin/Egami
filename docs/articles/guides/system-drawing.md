# System.Drawing drop-in

Egami.SystemDrawing gives code written for System.Drawing.Common its API on every OS, in managed code: `Bitmap`, `Image`,
`Icon`, pixel formats, `LockBits`, the codecs and their encoder parameters, frames and property items. System.Drawing.Common
runs only on Windows since .NET 6; with this package the same code runs on Linux, macOS and in containers, drawn by Egami.

The package is a preview (1.0.0-preview.3). This release has bitmaps, pixel access, codecs, icons, and `Graphics` with pens,
brushes, paths, transforms, clipping, regions and images, fonts and text, metafiles, effects, off-screen buffers, the image
animator and printing.

System.Drawing.Printing was first left out of the drop-in, as printing needs Windows' printers. It is in now: printers are page
writers your app names at startup ([Printing](#printing)), so printing code runs on every OS.

## Moving code over

Replace the System.Drawing.Common package reference with Egami.SystemDrawing. With implicit usings on, the package adds
`System.Drawing`, `Egami.SystemDrawing` and `Egami.SystemDrawing.Printing` as implicit usings, so most files compile unchanged;
files that name `System.Drawing.Imaging` types change that line to `using Egami.SystemDrawing.Imaging;`. Set `EgamiSystemDrawingImplicitUsings`
to `false` in the project file to leave the implicit usings out.

`Color`, `Point`, `Size`, `Rectangle`, their float forms, `KnownColor`, `SystemColors` and `ColorTranslator` are .NET's own
System.Drawing.Primitives types, which every OS has, so values pass between your code, other libraries and Egami unchanged.
Everything else (`Bitmap`, `Image`, `PixelFormat`, `ImageFormat` and the rest) is defined by the package with
System.Drawing's names, members, overloads, defaults and exceptions: `ArgumentException` for "Parameter is not valid",
`ExternalException` for GDI+'s generic error, `OutOfMemoryException` from `Image.FromFile` for a file it cannot read.

The package is source-compatible, not binary-compatible: your code recompiles against it, while a DLL built against
System.Drawing.Common keeps using System.Drawing.Common.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#bitmap)]

`GraphicsUnit` and `RotateFlipType` (with System.Drawing's shared values, such as `RotateNoneFlipY` equal to `Rotate180FlipX`)
live in `Egami.SystemDrawing`, as they do in `System.Drawing`.

## Bitmaps and pixel formats

A `Bitmap` holds its pixels in GDI+'s own memory layout for each `PixelFormat`: rows of the format's bits, each padded to a
multiple of four bytes. The 14 bitmap formats are all there, and pixels convert exactly as GDI+ converts them, measured on
Windows for every 8-bit value and every color and alpha pair:

- 5 and 6-bit channels (`Format16bppRgb555`, `Format16bppRgb565`, `Format16bppArgb1555`) truncate when written and repeat their
  high bits when read; 1555's alpha bit is set from alpha 128.
- `Format32bppPArgb` premultiplies with rounding and divides out through GDI+'s 16-bit reciprocal of alpha.
- `Format32bppRgb` keeps the fourth byte it is given and reads as opaque.
- `Format48bppRgb`, `Format64bppArgb` and `Format64bppPArgb` hold linear light from 0 to 8192 through the sRGB curve, as GDI+
  does, so 8-bit colors round-trip.
- Indexed formats look up their palette; `SetPixel` on them throws `InvalidOperationException`, and `Format16bppGrayScale`
  bitmaps exist but `GetPixel` and `SetPixel` throw, as in GDI+.

`Image.GetPixelFormatSize`, `IsAlphaPixelFormat`, `IsExtendedPixelFormat` and `IsCanonicalPixelFormat` read the format's bits,
and `Image.Flags` holds `ImageFlags` values: alpha, color space, and for a file, read-only and a stated resolution.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#pixel-formats)]

`Clone(rect, format)` copies an area into another format, `ConvertFormat` converts in place, `MakeTransparent` keys out a color
(the bottom-left pixel's by default) into 32-bit ARGB, `RotateFlip` turns and mirrors, and `GetThumbnailImage` makes a 32-bit
premultiplied copy. `new Bitmap(image, size)` draws another image at a size, bilinearly, as GDI+'s DrawImage does. A bitmap made
with `new Bitmap(width, height, stride, format, scan0)` reads and writes the caller's memory in place.

## Locking pixels

`LockBits` with an `ImageLockMode` returns a `BitmapData`: where the first locked row is, the bytes from one row to the next, and
the size and format. Locked in the bitmap's own format, the pointer is into the bitmap's memory. Locked in another format, it is
a converted copy, written back on `UnlockBits` when the lock writes. `ImageLockMode.UserInputBuffer` locks into a buffer the
caller's `BitmapData` points to. While a bitmap is locked, `GetPixel`, `SetPixel` and a second lock throw `ExternalException`, as
in GDI+.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#lockbits)]

## Palettes

Indexed bitmaps start with GDI+'s default palettes: black and white, the 16 VGA colors, or for 8 bits the VGA colors, 24
transparent entries and a 6 by 6 by 6 cube. `Image.Palette` hands out a copy as a `ColorPalette`; set it back to change it. Its
`Flags` hold `PaletteFlags`. `new ColorPalette(PaletteType)` builds GDI+'s fixed halftone palettes, and
`ColorPalette.CreateOptimalPalette` builds one from a bitmap's colors with Egami's palette builder.

Converting to an indexed format maps each color as GDI+ does, through a table of 16 levels a channel: `Clone` uses GDI+'s
halftone palettes (2, 16 or 224 colors), a lock uses the format's default palette, and `ConvertFormat` the palette or
`PaletteType` it is given. Every `DitherType` maps to the nearest color; Egami does not dither yet.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#palettes)]

## Loading and saving

`Image.FromFile`, `Image.FromStream` and the `Bitmap` constructors read through Egami's codecs, which read every format Egami
does, more than GDI+. Images come in the pixel format GDI+ gives each file type: 24-bit PNG and JPEG as `Format24bppRgb`,
palette PNG, GIF and BMP files as their indexed formats with their palettes, gray PNG and 16-bit gray TIFF as `Format32bppArgb`,
gray JPEG and 8-bit gray TIFF as `Format8bppIndexed` with a gray palette, plain 32-bit BMP as `Format32bppRgb`, 16-bit RGB TIFF
as `Format48bppRgb`, icons and animated GIFs as `Format32bppArgb`. The resolution is the file's, computed as GDI+ computes it
(3780 pixels a meter is 96.01199), or 96. `RawFormat` is the file's `ImageFormat`.

`Save` writes BMP, PNG, GIF, TIFF and JPEG, the encoders `ImageCodecInfo.GetImageEncoders` lists with GDI+'s class ids, MIME
types and `ImageCodecFlags`. An `EncoderParameters` holds `EncoderParameter` settings, by `Encoder`: `Encoder.Quality` sets
JPEG quality (75 by default), `Encoder.Compression` with an `EncoderValue` sets TIFF compression (LZW by default),
`Encoder.ColorDepth` writes 1, 4 or 8-bit TIFF, and `Encoder.SaveFlag` with `SaveAdd` writes a multipage TIFF; the color depth
of the first save holds for the pages added after it, and with CCITT compression a page that has colors is written with LZW.
`EncoderParameterValueType` says what type a setting's values have. `GetEncoderParameterList` lists what each encoder takes,
as GDI+ lists it.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#codecs)]

BMP is written as GDI+ writes it, with the bitmap's own rows, so a 32-bit bitmap reads back as `Format32bppRgb`. GIF is written
with the default 8-bit palette.

## Frames and properties

A multipage TIFF counts its pages in `FrameDimension.Page` and an animated GIF its frames in `FrameDimension.Time`;
`GetFrameCount` and `SelectActiveFrame` choose one. `PropertyItems`, `GetPropertyItem`, `SetPropertyItem` and
`RemovePropertyItem` hold what GDI+ reports as `PropertyItem` values: the EXIF tags, every tag of a TIFF's first directory, a
JPEG's quantization tables (0x5090 and 0x5091), a PNG's gamma and pixel size, and a GIF's frame delays, loop count, global
palette, background and transparent index and comment, each with its tag id, type and little-endian bytes. TIFF tags can share
bytes of the file, so the values of a TIFF's tags together are limited to the file's size plus 16 MB; a tag past that is left out.

Saving as JPEG or TIFF writes the EXIF tags the image holds, as GDI+ does, orientation and any camera and GPS data among them;
a TIFF gets them in its first directory. To leave one out of the new file, take it off with `RemovePropertyItem` first.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#frames)]

`GetThumbnailImage` takes an `Image.GetThumbnailImageAbort` callback, which, as in GDI+, is never called.

## Icons

`Icon` loads an ICO file and shows the image nearest the size asked for, 32 by 32 by default, chosen as System.Drawing chooses:
the smallest difference in width plus height, then the most bits a pixel. `ToBitmap` gives it as 32-bit ARGB, and `Save` writes
the file it came from. `Image.FromFile` on an icon takes the last image of the file, as GDI+'s decoder does.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#icon)]

## Drawing with Graphics

`Graphics.FromImage` draws on a bitmap of any pixel format GDI+ draws on; indexed formats throw `ArgumentException`, and 16-bit
gray and 16-bit ARGB 1555 throw `ExternalException`, as in GDI+. Each call draws at once, so `Flush` does nothing, and the bitmap
keeps what was drawn after `Dispose`; `FlushIntention` is accepted and changes nothing. As in GDI+, drawing goes through premultiplied ARGB with GDI+'s rounding, so a
translucent copy onto a format without alpha keeps the premultiplied color.

GDI+'s defaults are kept: shapes are aliased (`SmoothingMode.None`), pixel centers lie on whole coordinates
(`PixelOffsetMode.Default`; `Half` and `HighQuality` move them half a pixel, to Egami's own centers), images are sampled
bilinearly, and drawing blends (`CompositingMode.SourceOver`; `SourceCopy` replaces). `CompositingQuality` and `QualityMode`
values are kept but blend the same way. Settings read back as GDI+ stores them:
`SmoothingMode.HighQuality` reads as `AntiAlias`, `HighSpeed` and `Default` as `None`, `InterpolationMode.Low` as `Bilinear` and
`High` as `HighQualityBicubic`. `PageUnit` and `PageScale` scale page coordinates at the bitmap's resolution, each axis at its
own; with
`GraphicsUnit.Display`, the default, GDI+ ignores the page scale and so does the package.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#graphics)]

### Transforms and states

`Matrix` is a 3 by 2 affine transform with System.Drawing's members; `MatrixOrder.Prepend`, the default, applies a new
transform before the existing one. The world transform takes the same calls on `Graphics`, and `TransformPoints` maps points
between `CoordinateSpace.World`, `Page` and `Device`. `Save` and `Restore` keep the transform, page settings, clip and quality
settings; restoring a state drops every state saved after it. `BeginContainer` returns a `GraphicsContainer` and starts again from the defaults inside the
current transform and clip; with a destination and a source rectangle, the source is in the given unit and the container's own
coordinates are pixels, as in GDI+.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#transforms)]

### Clipping and regions

The clip is kept in device pixels, as GDI+ keeps it, so a later transform does not move it, and it holds the pixels whose
whole coordinates lie inside: closed at the top and left, open at the bottom and right, half a pixel in when the pixel offset is
set. `SetClip` takes a `CombineMode`. `ClipBounds` and `VisibleClipBounds` are its pixels' bounds in world coordinates. A `Region` keeps its shape as given;
`GetRegionScans`, `IsEmpty`, `Equals` and the bounds of a combined region are its pixels, rasterized the same way. `GetRegionData`
writes GDI+'s region format as a `RegionData`, with the checksum left as zero.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#clipping)]

### Shapes

`DrawLine`, `DrawRectangle`, `DrawEllipse`, `DrawArc`, `DrawPie`, `DrawPolygon`, `DrawBezier`, `DrawCurve`, `DrawClosedCurve`,
`DrawRoundedRectangle` and their `Fill` forms take every System.Drawing overload, including the span ones. Arcs are measured on
the ellipse as GDI+ measures them, cardinal splines use GDI+'s tension (0.5 by default), and a pen is never thinner than a
pixel. Polygons and closed curves fill even-odd unless given `FillMode.Winding`. `DrawPath` and `FillPath` draw a
`GraphicsPath`.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#shapes)]

### Pens

A `Pen` has GDI+'s settings and checks: `StartCap` and `EndCap` take every `LineCap`, the anchors centered on the end;
`LineJoin` with `MiterLimit` (at least 1); a `DashStyle` whose `DashPattern` is in multiples of the width, with a `DashCap` and
`DashOffset` (a solid pen's `DashPattern` throws `InvalidOperationException`, and `Custom` keeps the pattern of the style
before it); `CompoundArray` strips; `PenAlignment.Inset`, the only alignment GDI+ draws differently from centered; and a
`Transform` that shapes the nib, so a pen scaled 3 by 1 draws three times as wide across vertical lines. `CustomEndCap` and
`CustomStartCap` take an `AdjustableArrowCap` or a `CustomLineCap` with a stroke path; as in GDI+, a `CustomLineCap` with a fill
path throws `NotImplementedException`. `PenType` says what kind of brush the pen paints with. `Pens` and `SystemPens` hold
one-unit pens of the named and system colors, which cannot be changed or disposed.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#pens)]

### Brushes

`HatchBrush` draws the 53 `HatchStyle` patterns pixel for pixel as GDI+ draws them on a bitmap, from the device origin moved by
`RenderingOrigin`, including GDI+'s smoothed forward, backward and crossed diagonals. `TextureBrush` tiles an image (or part of
it) through its transform, by its `WrapMode`; given `ImageAttributes`, it takes their wrap mode, `Clamp` unless they set one.
`LinearGradientBrush` runs across a rectangle at an angle, a `LinearGradientMode` or between two points, with GDI+'s brush
transform: the far corners lie on the end colors, and the diagonal modes and a scaleable angle work in the rectangle stretched to
a square. Its `Blend` falls off from `SetSigmaBellShape` (511 samples of the normal curve, as GDI+ takes them) or
`SetBlendTriangularShape`, or a `ColorBlend` sets preset colors, after which `Blend` is null. `PathGradientBrush` runs from a
center color at the mean of the boundary's points out to the surrounding colors. `Brushes` and `SystemBrushes` hold solid
brushes of the named and system colors; as in System.Drawing, the color of one of the `Brushes` can be changed. Every brush
derives from `Brush`.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#brushes)]

### Paths

A `GraphicsPath` keeps GDI+'s points and `PathPointType` types, built as GDI+ builds them: lines, arcs, Beziers and curves join
the open figure (a repeated point is dropped), while rectangles, ellipses, pies, polygons and closed curves are figures of their
own. Arcs are cubic Beziers of 90 degrees of the ellipse's own angle from the start, the remainder last. `PathPoints`,
`PathTypes` and `PathData` hand out copies. `Flatten`, `Widen` and `Warp` (a `WarpMode` of perspective or bilinear, from four
points or three) replace the figures; `Reverse` keeps each segment's kind, the closes and the markers. `GetBounds` with a matrix
transforms the bounds' corners and grows them for a pen as GDI+ does, and `IsVisible` and `IsOutlineVisible` test the pixel a
point rounds to. `GraphicsPathIterator` walks figures, runs of one type and markers. A path also makes a `Region`, a clip, and a
path gradient's boundary. A path gradient's mesh has at most 262,144 vertices: past that, boundary points and blend
positions are thinned evenly.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#paths)]

### Images

`DrawImage(image, x, y)` and `DrawImageUnscaled` draw an image at its physical size: its pixels at its resolution, in page
units at the bitmap's resolution. `DrawImage` with an `Effect` does not: as in GDI+, the image, or the part of it, is as many
page units wide and high as it measures in its pixels or source unit. The other overloads stretch an image or part of it into a rectangle or a parallelogram, with
the source in any `GraphicsUnit`. As in GDI+, the edges fade where sampling reaches past the image, unless `ImageAttributes`
sets a wrap mode; `ImageAttributes` also applies color matrices (with a `ColorMatrixFlag` for grays), gamma, thresholds, color
keys, `ColorMap` remap tables (by `ColorMapType`) and `ColorChannelFlag` output channels, each for every `ColorAdjustType` or
one of them. A `DrawImageAbort` callback that returns true stops the draw with `ExternalException`. `DrawIcon` stretches an icon,
and `DrawIconUnstretched` draws it at its size.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#images)]

### Fonts

`FontFamily` finds a family among the installed fonts, scanned without native calls (on Linux the fontconfig folders and the
usual share/fonts folders), or in a `PrivateFontCollection` filled from files or memory; `InstalledFontCollection` and
`FontFamily.Families` list them. `GetEmHeight`, `GetCellAscent`, `GetCellDescent` and `GetLineSpacing` are GDI+'s: the units per
em, the OS/2 Windows ascent and descent, and the hhea ascender, descender and line gap. A `Font` converts its size at 96 dpi for
`SizeInPoints`, `GetHeight()` and `Height` (the line spacing rounded up), at a resolution for `GetHeight(dpi)` and in the page
units for `GetHeight(Graphics)`; sizes of zero and the `Display` unit throw `ArgumentException`. As in System.Drawing, a family
that is not installed makes `new FontFamily(name)` throw and makes a `Font` fall back to the generic sans-serif family, with
`Name` the family used and `OriginalFontName` the one asked for (see [Fonts that are not installed](#fonts-that-are-not-installed)
for stand-ins). Missing bold and italic faces are synthesized. `ToLogFont` and `FromLogFont` read and write the
`Interop.LOGFONT` struct, with no GDI handle; `SystemFonts` gives Windows 10 and 11's interface fonts, `GenericFontFamilies` names
the serif, sans-serif and monospace families, and `FontConverter` converts fonts to and from strings such as "Arial, 10pt,
style=Bold", with `FontConverter.FontNameConverter` and `FontConverter.FontUnitConverter` for the name and unit properties.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#fonts)]

### Text

`DrawString`, `MeasureString`, `MeasureCharacterRanges` and `GraphicsPath.AddString` share one layout, GDI+'s as measured on
Windows. With the default `StringFormat` the text starts 1/6 em in from the origin or the rectangle's side, advances are 3 %
wider than designed, and `MeasureString` adds the padding on both sides and 1/8 em to the height: one line measures the font's
ascent and descent, more lines one line spacing each. `StringFormat.GenericTypographic` drops the padding and the widening and
measures the glyphs alone. In a rectangle, lines break after spaces and hyphens (mid-word when a word is too long), and the last
line that fits takes the rest of its paragraph, cut by `StringTrimming` (at a character or word, with an ellipsis, or keeping a
path's start and end); of the `StringFormatFlags`, `LineLimit` draws only whole lines, `NoClip` draws past the rectangle,
`NoWrap` keeps one line per line break and `MeasureTrailingSpaces` counts trailing spaces. `Alignment` and `LineAlignment`
place the lines, `DirectionVertical` turns them a quarter clockwise (the lines then follow one another left to right, and right
to left with `DirectionRightToLeft`), tab stops default to every four ems, and `HotkeyPrefix` hides ampersands and underlines the marked letters. `MeasureCharacterRanges`
returns whole-pixel regions placed by the glyphs' hinted advances at the device size, as GDI+ places them.
`TextRenderingHint.SingleBitPerPixel` and `SingleBitPerPixelGridFit` draw aliased text, and `AntiAlias` and `AntiAliasGridFit`
grayscale text. `ClearTypeGridFit` and `SystemDefault` (ClearType, as on a Windows desktop) draw a solid brush's text with
Egami.Drawing's GDI+ ClearType preset: the font's hints for GDI+, grid-fitted advances, GDI+'s LCD filter and a gamma of
1 + `TextContrast` / 10; other brushes, rotated or vertical text and translucent pixels fall back to grayscale.
`StringDigitSubstitute` and `StringUnit` are kept and reported; digits are drawn as written.

Hebrew, Arabic and other right-to-left text is drawn in its visual order. As in GDI+, a paragraph runs left to right unless the
format has `DirectionRightToLeft`, which also aligns the lines from the right and counts tab stops from the right.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#text)]

### Fonts that are not installed

Linux and macOS have none of Windows' core fonts, so Arial, Times New Roman and the others fall back to whatever sans-serif font is
installed, and text runs longer or shorter than on Windows. Reference the Egami.Fonts.Substitutes package and register its finder
once at startup: its metric-compatible open fonts (Liberation Sans for Arial and Helvetica, Liberation Serif for Times New Roman,
Liberation Mono for Courier New, Carlito for Calibri, Caladea for Cambria) then stand in under the requested name, so `Font.Name`
reports it and lines break where they do on Windows. Installed fonts always come first. Egami.SystemDrawing itself ships no fonts;
`SystemDrawingOptions.FontSubstitutes` takes any finder of the same shape, from a family name and style to a typeface. The
[Fonts](#fonts) sample above registers it.

### Drawing on 32-bit ARGB bitmaps

`new Bitmap(width, height)` makes a 32-bit ARGB bitmap, and by default a Graphics draws on its pixels in place, blending with
Egami's rounding: many times faster than GDI+'s way, and within a level of GDI+ where colors blend. `ArgbDrawing.Exact` draws
through a premultiplied copy of the area each call touches instead, rounding exactly as GDI+ does; set it for one Graphics with
`Graphics.ArgbDrawing`, or for every Graphics made afterwards with `SystemDrawingOptions.ArgbDrawing`. `SourceCopy` and the
premultiplied, 24-bit, 16-bit and indexed formats always round as GDI+ does.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#graphics)]

## Metafiles

`Metafile` reads WMF, EMF and EMF+ (and `Image.FromFile` returns one for them) through Egami.Metafiles. It is an `Image` sized by
its frame as GDI+ sizes it: an EMF's frame in pixels at the resolution of the device it was made for, one pixel more for the
included edge, and a placeable WMF's box at 96 pixels to the inch; `GetBounds` gives the frame unrounded and
`PhysicalDimension` in hundredths of a millimeter. `GetMetafileHeader` reports the `MetafileType`, version, bounds,
resolutions, size and EMF+ header, and a `MetaHeader` and `WmfPlaceableFileHeader` for WMF. `DrawImage` plays the metafile as
vectors into the destination. `EnumerateMetafile` calls an `EnumerateMetafileProc` back for each record as GDI+ enumerates them, with its
`EmfPlusRecordType`, flags and pinned data: a placeable WMF's records without header and end, an EMF's from header to end, and
for EMF+ the EMF header, the EMF+ records and the end record. Egami plays metafiles whole, so when the callback calls
`PlayRecord`, the metafile is drawn once the walk ends; the `PlayRecordCallback` GDI+ passes for that is always null. As in GDI+, `Graphics.FromImage` on a loaded metafile throws
`ExternalException` and `RotateFlip` throws `NotImplementedException`; saving or copying it into a `Bitmap` rasterizes it.
A compressed metafile (WMZ, EMZ) may inflate to 256 MB at most.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#metafiles)]

### Recording metafiles

The constructors that take a reference device context record a new metafile, into memory, a file or a stream, as GDI+ does.
`Graphics.FromImage` on such a metafile returns a Graphics that writes every call into it through Egami.Metafiles' `EmfCanvas`:
shapes, pens, brushes, images, clips, transforms, containers and compositing, with the smoothing, interpolation, text rendering,
page unit and scale settings taking effect as on a bitmap, and `DrawString` written as glyph records (EMF+ `DrawDriverString`
and GDI `ExtTextOutW` with glyph indices). Measuring works as on a bitmap. The `EmfType` chooses EMF+ dual (the default), EMF+
only or GDI only, and the description goes into the header. Egami records for a 96 DPI screen whatever device context is
given, `IntPtr.Zero` included, so `DpiX` is 96.

Disposing the Graphics finishes the file: a file is written then (it is created, empty, by the constructor, as GDI+ creates
it), and a stream from its position at that moment, left open. The metafile is then that file: its `Size`, header,
`DrawImage`, `EnumerateMetafile` and `Save` (PNG, as GDI+ has no EMF encoder) work as for a loaded one.

The frame is written as GDI+ writes it: in 0.01 mm, from the frame's left and top to its right and bottom less one device pixel
in the pixel, point, inch, document and millimeter units, and as it is in `GdiCompatible`, which the constructors without a
unit use. GDI+ refuses an empty frame in units other than `GdiCompatible` and a negative one in any, with `ExternalException`.
The constructors without a frame make the frame the bounds of what is drawn (the header's bounds, the pixels whose centers the
drawing covers; a `Clear` adds nothing).

As in GDI+, only one Graphics records a metafile: a second `FromImage`, or one after the recording, throws `ExternalException`,
and until the recording ends the metafile's size throws `ArgumentException`. Drawing the metafile onto its own Graphics draws
nothing.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#recording)]

## Printing

`Egami.SystemDrawing.Printing` has all of System.Drawing.Printing: `PrintDocument` with its `BeginPrint`, `QueryPageSettings`,
`PrintPage` and `EndPrint` events, `PrinterSettings` and `PageSettings`, paper sizes, sources and resolutions, `Margins`,
`PrinterUnitConvert`, and the standard and preview print controllers, with System.Drawing's names, defaults, events in their
order and exceptions, measured against System.Drawing with Windows' PDF printer.

There are no real printers. A printer is a name your app gives a page writer (an Egami.Drawing `PageWriter`, such as a PDF
writer) at startup, in `SystemDrawingOptions.Printers`. `AddPdf` names one "Microsoft Print to PDF", with that printer's paper
sizes, so code that prints to it works unchanged, and so does printing to a file whose name ends in `.pdf` (`PrintToFile` keeps
the named printer when it writes that extension, and else picks the writer by it). `Add` names any other, with its `PrinterCapabilities` and file extensions, and `Default`
names the printer code gets when it names none. Until the app sets one, printing to the default printer throws
`InvalidPrinterException`, and so does naming a printer that is not there; the message says how to add one. No file is written
that the app did not ask for.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#printing-printers)]

A writer is opened once per print with a `PrintJob`: the document's name, the printer's, the file name when printing to a
file, and the `PrinterSettings`. The settings read the printer's capabilities as Windows reports them: `PaperSizes`
(`PaperSizeCollection` of `PaperSize`, each with its `PaperKind`), `PaperSources` (`PaperSourceCollection` of `PaperSource` and
`PaperSourceKind`), `PrinterResolutions` (`PrinterResolutionCollection` of `PrinterResolution` and `PrinterResolutionKind`),
`Duplex`, and `InstalledPrinters`, a `StringCollection` of the names added. `PrintRange` and the page numbers are kept for the
app to honour, as in System.Drawing. Sizes and margins are in hundredths of an inch; `PrinterUnitConvert` converts them to
other `PrinterUnit` values, and `MarginsConverter` converts `Margins` to and from text.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#printing-settings)]

The printing code itself is the code written for System.Drawing. Each page's `Graphics` is a printer's: 600 DPI, page units of
a hundredth of an inch, the page's bounds and margins as System.Drawing gives them, and `OriginAtMargins` moving the origin to
the margins. A page goes to the writer once the next page starts or the print ends, so a print cancelled in `PrintPage` aborts
the writer, which can drop the file, as Windows' spooler drops the job.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#printing)]

The events take System.Drawing's delegates and arguments: `PrintEventHandler` with `PrintEventArgs` (whose `PrintAction` says
whether the print goes to a printer, a file or a preview), `QueryPageSettingsEventHandler` with `QueryPageSettingsEventArgs`,
whose page settings the next page prints with, and `PrintPageEventHandler` with `PrintPageEventArgs`. `PrintDocument` prints
with a `StandardPrintController` unless given another; a `PrintController` of the app's own gets the same calls in the same
order as in System.Drawing.

`PreviewPrintController` gives each page as an EMF+ `Metafile` at the printer's resolution, as System.Drawing does, for a
preview window to draw at any size. With `PreviewResolution` (or `SystemDrawingOptions.PreviewResolution` for every preview) it
gives a `Bitmap` at that resolution instead, which skips the metafile. `UseAntiAlias` draws shapes and text antialiased.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#printing-preview)]

### Printing to images

System.Drawing has no printer that writes images; Egami has one. `AddImagePrinter` adds it under `PrinterRegistry.ImagePrinterName`
("Egami Image Printer") or a name of the app's, and for files ending in .png, .jpg, .jpeg, .bmp, .tif, .tiff and .emf, so
printing to such a file (`PrintToFile` with `PrintFileName`) writes that format, whatever printer the code names, unless that
printer writes the extension itself. Each page is
an `ImagePageWriter` page: a PNG, JPEG, BMP or EMF per page, or one multi-page TIFF (Deflate, or CCITT Group 4 in black and
white). A one-page print is the file itself; with more pages each per-page file is numbered (`invoice-1.png`,
`invoice-2.png`). Printed to the printer rather than to a file, the pages go to a file named after the document, in
`ImagePrinterOptions.Directory`.

`ImagePrinterOptions` sets the `ImagePrintFormat` (else the extension's), the resolution (300 DPI unless set), the
`ImageColorMode` (color, gray, or black and white below half gray) and the JPEG quality. A document whose
`DefaultPageSettings.Color` is off prints in gray, and the writer reads it from the `PrintJob`'s `PageSettings`. The
printer has Windows' PDF printer's paper sizes and the chosen resolution, and draws a page as System.Drawing draws it on a
bitmap of that resolution with antialiased shapes and text: its `PrinterCapabilities.Antialias` draws shapes antialiased and
system-default text antialiased and placed by its design advances, where GDI+ draws on a printer aliased with text placed by
its hinted advances. Against System.Drawing drawing the same pages on 150 DPI bitmaps, the image printer's pages have a median
SSIM of 0.985 (lowest 0.959, the text page). Aborting a print deletes what was
written. An `ImagePageWriter` also works on its own, through `Add` or as any `PageWriter`, to files or to streams.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#image-printer)]

`PrintingPermission`, `PrintingPermissionAttribute` and `PrintingPermissionLevel` exist so code compiles; they are obsolete
(SYSLIB0003, as in .NET) and do nothing. The members that take Windows' DEVMODE and DEVNAMES handles throw ([EGSD0001](#egsd0001)).

## Effects

The GDI+ 1.1 effects of `Egami.SystemDrawing.Imaging.Effects` apply to a bitmap with `Bitmap.ApplyEffect`, to an area or the
whole of it, or while drawing with `DrawImage(image, effect)`. `ColorMatrixEffect`, `ColorLookupTableEffect`,
`GrayScaleEffect`, `InvertEffect` and `SepiaEffect` give GDI+'s pixels, and `BrightnessContrastEffect`, `ColorBalanceEffect`,
`LevelsEffect`, `ExposureCurveEffect`, `DensityCurveEffect`, `MidtoneCurveEffect`, `WhiteSaturationCurveEffect` and
`BlackSaturationCurveEffect` follow GDI+'s curves, measured on a gray ramp, to within a level. `HighlightCurveEffect`,
`ShadowCurveEffect` and `ContrastCurveEffect` (all `ColorCurveEffect` with a `CurveChannel`), `TintEffect`, `VividEffect`,
`BlurEffect` and `SharpenEffect` are Egami's own versions of the same adjustments.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#effects)]

## Buffers, cached bitmaps and animation

`BufferedGraphicsManager.Current` and `BufferedGraphicsContext` allocate a `BufferedGraphics`: an off-screen bitmap whose
`Graphics` draws in the target's coordinates, copied onto the target by `Render` as GDI copies it, premultiplied colors made
opaque. A `CachedBitmap` is drawn at device pixels with `DrawCachedBitmap`. `ImageAnimator` steps animated GIFs through their
frames at their delays: `Animate` calls a handler when the next frame is due, and `UpdateFrames` selects it. `Graphics` is an
`IDeviceContext`, whose members throw. `ImageConverter`, `IconConverter` and `ImageFormatConverter` convert for designers and
serializers, `ToolboxBitmapAttribute`, `BitmapSuffixInSameAssemblyAttribute`, `BitmapSuffixInSatelliteAssemblyAttribute` and
`Design.CategoryNameCollection` serve the Windows Forms designer, and `ContentAlignment` and `ColorMode` complete the enums.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#extras)]

## Moving on to Egami

`Bitmap.AsRaster` gives the bitmap's pixels as an Egami raster: a view of the same memory, no copy, for 32-bit ARGB and
premultiplied ARGB, 24-bit RGB and the 16-bit formats, and an 8-bit RGBA copy for the others. `Bitmap.FromRaster` copies a raster
into a bitmap of the matching format. `Graphics.Canvas` is an Egami canvas over a 32-bit bitmap, set to the graphics' transform
and clip, so code can move to Egami's API one call at a time. A bitmap over your own memory with bottom-up rows (a negative
stride), or whose stride times height is over 2 GB, has no view: `AsRaster` gives a copy, so writes to it do not show in the
bitmap, and `Graphics.Canvas` throws `InvalidOperationException`.
[Migrating from System.Drawing to Egami](system-drawing-migration.md) walks through the move step by step.

[!code-csharp[](../../../tests/Egami.DocSamples/SystemDrawingPackage.cs#escape-hatches)]

## What throws on every OS

Members that need Windows handles exist so code compiles, throw `PlatformNotSupportedException` with a message naming what to
use instead, and carry `[Obsolete]` with one diagnostic id per group, so the compiler warns at each use. Suppress an id in the
project file (`<NoWarn>$(NoWarn);EGSD0001</NoWarn>`), around a call (`#pragma warning disable EGSD0001`), or raise it to an
error in `.editorconfig`.

<a id="egsd0001"></a>

- **EGSD0001, Windows handles**: `Bitmap.GetHbitmap`, `GetHicon`, `FromHicon` and `FromResource`, `Image.FromHbitmap`,
  `Icon.Handle` and `Icon.FromHandle`, `Graphics.FromHdc`, `FromHwnd`, `GetHdc`, `ReleaseHdc` and `GetHalftonePalette`, and
  `Region.FromHrgn` and `GetHrgn`, `Font.FromHdc`, `FromHfont`, `ToHfont` and the device-context overloads of `FromLogFont`,
  the `Metafile` handle constructors and `GetHenhmetafile`, and the device-context overloads of
  `BufferedGraphicsContext.Allocate` and `BufferedGraphics.Render`, and the DEVMODE and DEVNAMES members of printing:
  `PrinterSettings.GetHdevmode`, `SetHdevmode`, `GetHdevnames` and `SetHdevnames` and `PageSettings.CopyToHdevmode` and
  `SetHdevmode`. Use `LockBits` for the pixels, `new Icon(path)` for icons, `Graphics.FromImage` to draw and the settings'
  properties for printing.

<a id="egsd0002"></a>

- **EGSD0002, screen capture**: `Graphics.CopyFromScreen`, with or without a `CopyPixelOperation`.

<a id="egsd0003"></a>

- **EGSD0003, Windows' own icons**: `Icon.ExtractAssociatedIcon` and `Icon.ExtractIcon`, and `SystemIcons` with its
  `GetStockIcon` and the `StockIconId` and `StockIconOptions` it takes. Load an icon file instead.

<a id="egsd0004"></a>

- **EGSD0004, metafile recording** (until 1.0.0-preview.4): the `Metafile` constructors that record a new metafile. They record
  now ([Recording metafiles](#recording-metafiles)), and the warning is gone.

## Known differences

The package is measured against System.Drawing on Windows with the same probe programs compiled against both (egami-compare,
`sysdrawing/`). Pixel formats, conversions, palettes, strides, locks and the codec list match GDI+ exactly. Where it differs:

- JPEG and GIF files Egami writes differ from GDI+'s in their pixels: the JPEG encoder and GIF color mapping are Egami's.
- `CreateOptimalPalette` chooses different colors.
- CMYK JPEG and TIFF files load as `Format24bppRgb`; GDI+ gives them a CMYK format System.Drawing has no name for.
- Egami reads BMP files GDI+ rejects (OS/2, 2-bit, RLE24, embedded PNG and JPEG).
- Antialiased edges are Egami's: about 96 percent of the pixels of an antialiased shape match GDI+ within 8 levels, and aliased
  shapes match on about 99.8 percent of their pixels.
- `HighQualityBilinear` and `HighQualityBicubic` sample as plain bilinear and bicubic, without GDI+'s wider filters, and an image
  drawn much smaller is not prefiltered.
- On 32-bit ARGB bitmaps, translucent colors and antialiased edges blend with Egami's rounding, within a level of GDI+'s, unless
  `ArgbDrawing.Exact` is set ([Drawing on 32-bit ARGB bitmaps](#drawing-on-32-bit-argb-bitmaps)).
- Without Egami.Fonts.Substitutes registered, a Windows font that is not installed falls back to the installed sans-serif font,
  so text measures differently from Windows ([Fonts that are not installed](#fonts-that-are-not-installed)).
- Drawing onto 16-bit bitmaps does not dither, and `SourceCopy` with antialiasing blends its edges with what is below instead of
  making them transparent.
- Compound pens draw their strips on both sides of the line, and one of more than 64 strips, too many for its path, or on a
  path that crosses itself too often or whose strips come to more than half a million line segments, draws as one line. `PathGradientBrush.FocusScales` is kept but not drawn.
- A WMF without a placeable header is read as WMF, sized by its first window extent; GDI+ converts it to EMF first, so its
  size, header and records differ. Metafiles are drawn by Egami.Metafiles, which is close to GDI+ but not equal to it.
- A recorded metafile holds Egami's records, not GDI+'s: shapes in device pixels with their pen outlines, a hatch as a hatch
  brush in the EMF+ part and as a pattern image in the GDI copy, translucent colors opaque in the GDI copy. Played by Egami, the EMF+ part of the same calls looks like GDI+'s within a
  mean of 0.005 to 5 levels. The header's bounds are the pixels drawn, where GDI+ adds a margin for pens and antialiasing, so
  a metafile without a frame can be a pixel or more smaller. The description is written; GDI+ leaves it out.
- `BlurEffect`, `SharpenEffect`, `TintEffect`, `VividEffect` and the highlight, shadow and contrast curves are Egami's own
  versions; `PlayRecord` plays the whole metafile, not one record.
- Text is laid out as GDI+ lays it out (line breaks, trimming and alignment match), and `MeasureString` agrees with GDI+ to
  about a hundredth of a pixel for Arial, Times New Roman, Courier New, Segoe UI and Microsoft Sans Serif. Glyphs are Egami's
  outlines: about 96 percent of the pixels of ClearType text and 90 percent of grayscale text match GDI+, and grayscale and
  aliased glyphs are not hinted.
  Characters a font lacks are not taken from fallback fonts, and digits are not substituted. Brackets around right-to-left
  text are ordered by the current Unicode bidirectional algorithm, which pairs them; GDI+ treats each on its own.
- `Flatten` takes as many steps as GDI+ but evaluates the curve exactly, so its points differ from GDI+'s, which are rounded to
  sixteenths of a pixel. Rounded rectangles have no zero-length segments, which GDI+'s float arithmetic adds.
- Printing: there are no real printers, only the page writers an app names (see [Printing](#printing)), and no printer is the
  default until the app names one, where Windows always has one. `PrintingPermission` implements `IPermission` directly, as
  .NET's code-access security classes are not part of .NET 10's own libraries. A preview page's metafile is the paper's size in
  printer pixels at exactly 600 DPI, where GDI+ reports the printer's size in whole millimeters (5099 × 6610 pixels at
  599.7 × 600.9 DPI for US Letter); played back, it is drawn at the same size and scale. Played back, preview pages look like
  System.Drawing's with a median SSIM of 0.988; text differs most (0.80 to 0.91), as glyphs are Egami's. `MeasureString` on a
  printer's graphics is 0.014 percent wider than GDI+'s. Printer text does not match GDI's printer glyph placement: Windows' PDF printer
  sets a font at a whole pixel size and moves each glyph by GDI's black-and-white hinted width, not by GDI+'s layout, which
  Egami follows, so text on its pages sits up to a few pixels from Egami's. Against those pages drawn at 150 DPI, the image
  printer's pages have a median SSIM of 0.825 (shapes, clips and images 0.95 to 0.99).
