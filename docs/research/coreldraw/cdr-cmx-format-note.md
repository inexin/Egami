# CorelDRAW CDR and CMX: format notes (index)

> **Provenance.** Written 2026-12 by a research session from libcdr `master` as fetched on 2026-12-02
> from `github.com/LibreOffice/libcdr` (configure.ac says 0.1.10, after the 0.1.9 release; the GitHub
> commit API was not reachable from this session, so no commit hash is available). libcdr is MPL 2.0
> and was read for its behaviour only. Other sources: LEADTOOLS' public CMX format page (general facts
> only: RIFF or RIFX, versions 5 to 8, layers). This note contains no libcdr code. Its tables, prose and
> the procedures it describes are this session's own wording of the file layout.
>
> **Not found or not readable:** the Document Liberation Project wiki (the proxy refused the host).
> Corel's 1990s CMX documentation (the CorelDRAW SDK "CMX format" document) was not found online in a
> readable form. No "Photopea CDR format" note was found. On purpose, this session did not read
> Lazarus fpvectorial's `cdrspecification.txt` (modified LGPL), sK1, UniConvertor, Inkscape or any
> Rust project derived from libcdr.

## Files

| File | Contents |
|---|---|
| `cdr-cmx-format-note.md` (this file) | Provenance, conventions, version map, reading strategy, known gaps |
| `cdr-format-note.md` | CDR version 7 to 2025 (X4/X5 ZIP and X6+ multi-stream ZIP included): containers, structure, units, geometry, fills, outlines, colours, bitmaps and text |
| `cmx-format-note.md` | CMX (Corel Presentation Exchange), 16-bit and 32-bit |
| `cdr-v3-v6-note.md` | What differs in CDR versions 3 to 6, and how to detect versions 1 and 2 (WL) |
| `cdr-effects-note.md` | Addendum (libcdr master 2026-12-03): envelope, perspective, distortion (`trfd` kind 0x10), uniform and fountain transparency, PowerClip: what libcdr reads, test plans, mapping models |

## Conventions used in all notes

- Integers are little-endian unless the note says otherwise (CMX RIFX files are big-endian).
- `u8/u16/u32/u64`: unsigned. `s16/s32`: signed two's complement. `f64`: IEEE 754 double.
- "skip n" means n bytes whose meaning is unknown. They are not known to be zero.
- **Coordinate (`coord`)**: an `s16` in 1/1000 inch when the file uses 16-bit precision, an `s32` in
  1/254000 inch (0.1 µm) when it uses 32-bit precision. Every length in the notes is given in inches
  once decoded.
- **Angle (`angle`)**: an `s16` in 1/10 degree with 16-bit precision, an `s32` in 1/1,000,000 degree
  with 32-bit precision. Positive angles turn counter-clockwise in the y-up drawing space.
- **Word (`word`)**: an unsigned field that is `u16` with 16-bit precision and `u32` with 32-bit
  precision. Signed counterpart: `sword`.
- **Fixed 16.16**: a `u32` whose high 16 bits are a signed integer part and whose low 16 bits are the
  fraction (libcdr divides the fraction by 65535; 65536 is the usual value and the difference does not
  matter in practice).
- Version numbers are written the way libcdr writes them: 100 × the CorelDRAW major version (700 =
  CorelDRAW 7, 1300 = X3, 1600 = X6). Where this note says "v13+" it means 1300 and above.
- CDR precision: versions below 600 use 16-bit coordinates, 600 and later use 32-bit coordinates.

## Version map

| Version char (byte 11 of the RIFF header) | libcdr version | Product |
|---|---|---|
| `WL` at byte 0 (not RIFF) | 100 / 200 | CorelDRAW 1 / 2 |
| space (0x20) | 300 | CorelDRAW 3 |
| `4` … `9` | 400 … 900 | CorelDRAW 4 … 9 |
| `A` | 1000 | CorelDRAW 10 |
| `B` | 1100 | CorelDRAW 11 |
| `C` | 1200 | CorelDRAW 12 |
| `D` | 1300 | X3 |
| `E` | 1400 | X4 (usually inside a ZIP) |
| `F` | 1500 | X5 (ZIP) |
| `G` | 1600 | X6 (multi-stream ZIP) |
| `H` … | 1700 … | X7, X8, 2017, 2018, … (each new major version is the next letter: the char minus 0x37, times 100) |

The product names past X6 are this session's belief (X7 = 17, X8 = 18, 2017 = 19, 2018 = 20, 2019 = 21,
2020 = 22, 2021 = 23, 2022 = 24, 2023 = 25, 2024 = 26, 2025 = 27). libcdr treats all versions from 1700
upwards the same way, except that it reads style strings as UTF-8 from 1700 on. A `vrsn` record inside
the file gives the exact version (for example 1300 or 1500) and overrides the header letter.

## Reading strategy that matches libcdr's behaviour

1. Detect the container (`cdr-format-note.md` §1) and find the main RIFF stream.
2. **Pass 1 (resources):** walk every chunk of the whole RIFF tree and collect page sizes, fills, outlines,
   arrowheads, fonts, text styles, text bodies (`txsm`), bitmaps, bitmap patterns, vector patterns,
   palette entries and ICC profiles. They are scattered over the file, and objects refer to them by id,
   sometimes before they appear.
3. **Pass 2 (content):** walk the tree again and build pages, layers, groups and objects. Resolve the
   references with the tables from pass 1.
4. Objects in a CDR page are stored **front to back**: the first object (and the first layer) is the
   topmost one, so paint in reverse order. CMX stores them **back to front**.

## Known gaps and uncertainties (consolidated)

These are places where libcdr guesses, skips data or gets things visibly wrong. Implementers have to fill
them from sample files and black-box tools (CorelDRAW's own PDF/SVG export, or rendering in CorelDRAW).

1. **PowerClip** is not handled at all by libcdr in CDR. Its record or list layout is unknown here. In CMX
   it is presumably the "container" part of the rendering attributes (bit 0x10), which libcdr skips.
2. **Transparency:** libcdr only reads a uniform value from object argument 0x1f40 (one `u16` divided by
   1000). It is not confirmed whether that value is opacity or transparency. Fountain, pattern and texture
   transparency, merge modes, and every lens except CMX "glass" are ignored.
3. **Envelope, perspective and distortion** (transform argument type 0x10) are ignored. **Extrude, blend,
   contour and drop shadow** groups are drawn only as the objects that happen to be stored. How
   CorelDRAW stores their generated parts (for example shadow bitmaps) is not documented here.
4. **Master page and special layers** (guides, desktop, grid): libcdr skips any page whose first `flgs`
   has a bit in 0x00ff0000 set, and skips layers whose flags have 0x100 set but nothing in 0x00ff0000.
   It never repeats master-layer content on each page. The meaning of the individual flag bits is not
   known.
5. **Text layout** is approximate: kerning, tabs, bullets, drop caps, columns, vertical text,
   right-to-left text, linked frames, frame overflow and hyphenation are not read. The text record's
   first field ("frame flag") has an unknown meaning, and many fixed-size skips in `txsm` and `stlt` are
   unexplained. Fit-text-to-path is only available through the per-character positions that follow the
   text (see the CDR note); the path link and baseline geometry are unknown.
6. **Fountain fills:** the step count and the colour-blend mode (direct, rainbow clockwise or
   counter-clockwise) are not interpreted. In X5 and later each stop carries 26 extra bytes, and in X3
   and X4 it carries 5 extra bytes; their meaning is unknown (possibly per-stop transparency and midpoint).
   The two-colour midpoint is only approximated.
7. **Corner shapes:** libcdr draws rounded corners as quadratic Béziers. CorelDRAW presumably uses
   circular arcs. Scalloped corners are approximated the same way.
8. **Ellipse arc direction:** libcdr computes the arc end points the same way for CDR and CMX but uses
   opposite sweep directions for them. Verify the direction against CorelDRAW renderings.
9. **Calligraphic outlines:** libcdr multiplies the outline width by the nib stretch and ignores the nib
   angle. The real nib is an ellipse.
10. **Outline flags:** only bit 0x01 (none), 0x02/0x04 (drawn; 0x04 dashed) and 0x20 (scale with object) are
    used. "Behind fill" is believed to be another bit of the same word (0x10 is a guess).
11. **Colours:** palette colours (model 0x19 and 0x0e) can only be converted with Corel's palette tables,
    which this note does not reproduce. Use the fallback colours where the file has them (X6+ style
    strings, `uidr` document palette entries). Tints of document spot colours are ignored by libcdr.
    libcdr renders the registration colour as a grey level, which is probably wrong (it should print as
    black on every plate). CMYK is converted through a generic CMYK ICC profile unless the file embeds
    one (`iccd` record, or the `color/profiles/` folders of a ZIP).
12. **X6+ redirection:** a record whose length is exactly 16 is taken to point into a data stream. A
    real 16-byte record in an X6+ file would be misread. The stream number 0xFFFFFFFF case is handled
    oddly (see the CDR note).
13. **Compressed lists (`cmpr`):** 12 header bytes are unexplained.
14. **CorelDRAW 8 style table:** some version-8 files have the extra "set 11" table and some do not. libcdr
    tries without it, then retries with it when it runs past the end.
15. **Bitmaps:** 1-bit and 4-bit paletted images, 16-bit-per-channel images and CMX image compression are
    not handled. The 36 unknown bytes before the image header of a `bmp` record (probably name or
    resolution) are not read. The direction of rows in two-colour pattern bitmaps should be checked
    (see the CDR note).
16. **Symbols** (X6+ `sytr` list) are skipped, so symbol instances are not drawn. **OLE objects** are drawn
    only when the embedded stream is a common image format.
17. **CMX:** text commands, procedures (vector pattern and symbol definitions), the layer table and
    clipping commands are not parsed. In the 16-bit form libcdr gives up on an object whose attributes
    contain a canvas or container part.
18. **Arrowheads:** the size rule (1 arrowhead unit = twice the line width, at least 0.028 inch) comes
    from libcdr's comparison with CorelDRAW 9 PDF exports. It is not a documented format fact.
19. **Hatch, PostScript and mesh fills:** not supported (PostScript is skipped, mesh is unknown).
20. **Thumbnails in ZIP containers** (`metadata/thumbnails/thumbnail.png`) are not read by libcdr. Their
    path is this session's belief and should be checked on samples.
