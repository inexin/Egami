# Egami.Fonts: guide for coding agents

Egami.Fonts reads fonts and lays out text in managed code: TrueType, OpenType (CFF), WOFF, WOFF2, variable and color fonts,
OpenType shaping, bidi, font fallback and paragraph layout with wrapping, alignment and hit testing. Egami.Drawing's canvases draw
the result.

Namespaces: `Egami.Fonts` (typefaces, fonts, collections, shaping), `Egami.Fonts.Layout` (paragraphs), with `Egami.Drawing` to
draw.

{{shared}}

## Entry points

- `Typeface.FromFile`, `Typeface.FromMemory`: one face of a font file; `FontLoader.Probe` reads what a file holds.
- `new Font(typeface, size)`: a face at a size in pixels; `font.MeasureText(text)` gives its advance, ascent and height.
- `FontCollection`: faces by family; `AddSystemFonts()` adds the installed fonts, `Match(family, style)` picks a face.
- `canvas.DrawText(text, baseline, font, paint)`: one line, from Egami.Drawing.
- `Paragraph.Create(text, ParagraphStyle)` and `paragraph.Layout(width)`: wrapped lines; `canvas.DrawText(text, rect, style)` and
  `canvas.DrawTextLayout` draw them.
- `ParagraphStyle.TextIndent = new TextIndent(size, Hanging: false, EachLine: false)`: a first-line or hanging indent (CSS
  `text-indent`). Tab stops count from the box's edge, not the indented line; `LineFlow.NextLine` takes the full width.
- `TextShaper.Shape(text, font, ShapingOptions)`: shaped runs with bidi and fallback, for your own layout.
- `FontSubsetter.Subset(face, glyphs, SubsetOptions)`: a font with only some glyphs; `WebFontWriter.Write(face or subset)`
  writes WOFF2 (or WOFF with `WebFontOptions.Format`); `WebFontReader.ToSfnt(data)` turns WOFF or WOFF2 back into TTF, OTF
  or TTC. `SubsetOptions.DropHinting` leaves TrueType hinting out of a subset.
  `FontSubsetter.GlyphsFor(face, codePoints)` gives the glyphs a text needs as the shaper draws it (decompositions, composed forms).
  `SubsetOptions.LayoutClosure` adds the glyphs GSUB can reach and cuts GDEF, GSUB, GPOS, MATH, kern and the vertical
  metrics down to the kept glyphs, so the subset shapes as the full face (a variable face's at its position, baked in);
  `SubsetOptions.LayoutFeatures` names the features it keeps (default: the shaper's defaults); `SubsetOptions.Characters`
  limits the cmap to the text's characters.
- `TeX.TexFontMetrics.Load(stream)`: a TeX font's TFM metrics; `Shape(bytes)` applies its ligatures and kerns to one word.
- `new TeX.DviCommandReader(bytes)`: the commands of a DVI file, with `TryRead(out DviCommand)`.
- `TeX.VirtualFont.Load(bytes)`: a VF file's local fonts and character packets (DVI commands).
- `TexFont.ToTypeface()`: that TeX font as an OpenType `Typeface` (TFM widths, ligatures, kerns) for layout, drawing,
  subsetting and embedding; `TypefaceLimits` says where it differs from TeX.
- `TeX.TexBitmapFont.Load(bytes)`: a PK or GF file; `TryGetGlyph(code, out glyph)` and `glyph.CreateMask()`.
- `TeX.TexFontMap.Load(bytes)` and `TeX.TexEncoding.Load(bytes)`: font map lines and `.enc` vectors.
- `new TeX.TexFontLibrary().TryGetFont("cmr10", out font)`: an installed TeX's font by TFM name: metrics, and an outline,
  virtual or bitmap font (`font.Kind`).
- `Type1Font.Load(bytes)`: a PFB or PFA font's encoding and glyph metrics; `Typeface.FromFile` draws it.
- Egami.Fonts.Substitutes: bundled metric-compatible stand-ins for Arial, Times New Roman, Courier New, Calibri and Cambria.

## Samples

Load a font:

{{sample Text.cs#load}}

A caption on a photo:

{{sample Text.cs#caption}}

Measure text to fit a box:

{{sample Text.cs#measure}}

Paragraphs at any width:

{{sample ParagraphLayout.cs#layout}}

Drawing paragraphs:

{{sample ParagraphLayout.cs#draw}}

Mixed scripts with fallback fonts:

{{sample Shaping.cs#shape}}

A web font with only the characters a page uses:

{{sample Text.cs#webfont-subset}}

## Common mistakes

- Passing the top of the text to `DrawText(text, point, font, paint)`. The point is the start of the baseline; add
  `MeasureText(...).Ascent` to place text by its top. Paragraph layouts are placed by their top-left corner instead.
- Expecting a font file name or family name to work where a `Font` is wanted: load a `Typeface` first, or match one in a
  `FontCollection`.
- Assuming the installed fonts exist on servers and in containers. Linux images often have none: ship the font files, or use
  Egami.Fonts.Substitutes.
- Drawing text in scripts the font lacks (Arabic, Hebrew, CJK, emoji) without fallback. Give `ShapingOptions.Fallback` or the
  paragraph style's `FontFamilies` more than one family.
- Reloading the same font file for every call. A `Typeface` is meant to be loaded once and shared.

## More

- Fonts and text: https://inexin.github.io/Egami/v1/articles/guides/text.html
- Unicode text and shaping: https://inexin.github.io/Egami/v1/articles/guides/unicode-text.html
- Paragraph layout: https://inexin.github.io/Egami/v1/articles/guides/paragraph-layout.html
- Every page in one list: https://inexin.github.io/Egami/v1/llms.txt
- API reference: https://inexin.github.io/Egami/v1/api/Egami.Fonts.html
