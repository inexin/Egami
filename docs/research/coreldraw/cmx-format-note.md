# Corel Presentation Exchange (CMX), 16-bit and 32-bit

> Provenance: see `cdr-cmx-format-note.md`. Written 2026-12 from libcdr master (2026-12-02,
> MPL 2.0, read for behaviour only), with general facts from LEADTOOLS' public CMX page. Contains no
> libcdr code. Corel's original CMX specification was not found in a readable form.

CMX is the exchange format CorelDRAW writes for "presentation" use. CDR files also embed it as
full-colour pattern drawings (`vpat`). Version 5 (CorelDRAW 5) files use 16-bit coordinates and
untagged records. Version 6 and later use 32-bit coordinates and **tagged** records. Which one a file
uses is decided by the header's coordinate-size field, not by a version number.

## 1. Detection and container

| Offset | Size | Value |
|---|---|---|
| 0 | 4 | `RIFF` (little-endian file) or `RIFX` (big-endian file) |
| 4 | 4 | length |
| 8 | 4 | `CMX1` (libcdr checks only `CMX`, in either case) |

- In a `RIFX` file every multi-byte number is big-endian, and that includes the chunk lengths. libcdr
  only switches to big-endian after reading the header's byte-order field. A clean implementation can
  switch on `RIFX`.
- The tree is ordinary RIFF: `LIST`/`RIFF`/`RIFX` chunks have a 4-byte list type followed by children;
  other chunks are leaves. Zero padding bytes may appear between chunks.
- Unlike CDR, most of the content is reached through **absolute file offsets** given in the header and
  the index tables, not by walking the tree.

## 2. Header (`cont` chunk)

Offsets are absolute, for the usual layout in which `cont` is the first chunk (its data starts at 0x14).

| Offset | Size | Field |
|---|---|---|
| 0x14 | 32 | File id (ASCII, for example "Corel Metafile Exchange Image") |
| 0x34 | 16 | Operating system (ASCII) |
| 0x44 | 4 | Byte order, ASCII digit: `2` little-endian, `4` big-endian |
| 0x48 | 2 | Coordinate size, ASCII digit: `2` = 16-bit, `4` = 32-bit |
| 0x4A | 4 | Major version (ASCII) |
| 0x4E | 4 | Minor version (ASCII) |
| 0x52 | 2 | `u16` base unit (libcdr ignores it) |
| 0x54 | 8 | `f64` unit scale (libcdr ignores it) |
| 0x5C | 12 | unknown |
| 0x68 | 4 | `u32` absolute offset of the index section (`ixmr`), or 0xFFFFFFFF |
| 0x6C | 4 | `u32` absolute offset of the info section |
| 0x70 | 4 | `u32` absolute offset of the thumbnail (`DISP`), or 0xFFFFFFFF |
| 0x74 | 4 coords | bounding box of the drawing: x0, y0, x1, y1 |

**Units:**

- 16-bit files: coordinates are `s16`/1000 inch, angles `s16`/10 degree.
- 32-bit files: coordinates are `s32`/254000 inch, angles `s32`/1,000,000 degree.

libcdr hard-codes these units and ignores the base-unit and scale fields. A file whose base unit is not
the usual one would be misread; this has not been seen.

**y axis:** up. The page box of each page (§5) gives the minimum corner and the size. Output with y down:
`x_out = x − minX`, `y_out = height − (y − minY)`.

**Thumbnail:** at the thumbnail offset there is a `DISP` chunk with the same layout as in CDR (a 4-byte
prefix, then a DIB).

## 3. Tagged and untagged records

- **16-bit files:** each table entry and each command has a fixed layout, given below.
- **32-bit files:** the same fields are wrapped in **tags**. A tag is a `u8` tag id, a `u16` tag length
  that **includes these 3 header bytes**, and then the data. Continue at `tag start + tag length`. A tag
  id of **255** (one byte, with no length) ends the list. Treat a tag length below 3 as 3.
- One exception: in the `data` chunk of a 32-bit image (§7.2), tags have a `u32` length (5-byte header).
- Unknown tags can be skipped by their length.

## 4. Index section

### 4.1 Master index (`ixmr`)

| Field | |
|---|---|
| `ixmr` | |
| `u32` length | |
| `u16` master id | |
| `u16` size | |
| `u16` record count N | |
| N × (`u16` id, `u32` absolute offset) | |

| Id | Section | Chunk id at the offset |
|---|---|---|
| 1 | Master index table | |
| 2 | Page index table | `ixpg` |
| 3 | Master layer table | `ixlr` |
| 4 | Procedure index table | `ixpc` |
| 5 | Bitmap index table | `ixtl` |
| 6 | Arrow index table | `ixtl` |
| 7 | Font index table | |
| 8 | Embedded file index table | `ixef` |
| 10 | Thumbnail section | |
| 15 | Outline description section | `rotl` |
| 16 | Line style description section | `rott` |
| 17 | Arrowheads description section | `rarw` |
| 18 | Screen description section | `rscr` (presumably) |
| 19 | Pen description section | `rpen` |
| 20 | Dot-dash description section | `rdot` |
| 21 | Colour description section | `rclr` |
| 22 | Colour correction section | |
| 23 | Preview box section | |

Read the description tables (21, 20, 19, 16, 15) first, then the bitmap and embedded-file indexes (5, 8),
and the page index (2) last. All references in the tables are **1-based** record numbers within their
table.

### 4.2 Description tables

Each table is the chunk id, a `u32` length, a `u16` record count, then the records. In 32-bit files each
record is a list of tags; the tag that holds the fields is named below.

| Table | 16-bit record layout | 32-bit |
|---|---|---|
| `rclr` colours | `u8` colour model, `u8` palette type, then the value (§4.3) | tag 1: model, palette type; tag 2: value |
| `rdot` dash patterns | `u16` count, count × `u16` lengths | tag 1 |
| `rpen` pens | `coord` width, `u16` aspect (percent), `angle` nib angle, skip 2, matrix (§4.4) | tag 1: width, aspect, angle, matrix (no skip) |
| `rott` line styles | `u8` line flags, `u8` cap and join | tag 1 |
| `rotl` outlines | `u16` line style ref, `u16` screen ref, `u16` colour ref, `u16` arrowheads ref, `u16` pen ref, `u16` dash ref | tag 1 |

**Building an outline from an outline reference:**

- **Colour:** the `rclr` entry.
- **Line flags:** the `rott` line flags, with the same bits as CDR outlines (0x01 none, 0x02 solid,
  0x04 dashed, 0x20 scale with object).
- **Cap:** the low nibble of cap-and-join (0 butt, 1 round, 2 square).
- **Join:** the high nibble (0 miter, 1 round, 2 bevel).
- **Width:** pen width × (sx + sy)/2, where sx and sy are the x and y scales of the pen matrix.
- **Nib stretch:** (sx/sy) × aspect/100. **Nib angle:** the pen angle.
- **Dashes:** the `rdot` entry, in units of the line width.
- **Arrowheads:** refer to the arrow index and `rarw`. libcdr does not resolve them for CMX (gap).

### 4.3 Colour values (`rclr`)

| Model | Name | Value bytes |
|---|---|---|
| 0 | invalid | none |
| 1 | Pantone | `u16` Pantone id, `u16` density (percent). Paletted: needs a Pantone table; no fallback in the record. |
| 2 | CMYK | 4 × `u8`: C, M, Y, K in percent (0 – 100) |
| 3 | CMYK 255 | 4 × `u8`: C, M, Y, K in 0 – 255 |
| 4 | CMY | 3 × `u8`: C, M, Y in 0 – 255 |
| 5 | RGB | 3 × `u8`: **R, G, B** (the opposite order from CDR's binary RGB) |
| 6 | HSB | `u16` hue (degrees), `u8` S, `u8` B (0 – 255) |
| 7 | HLS | `u16` hue, `u8` L, `u8` S |
| 8 | Black and white | `u8` (nonzero = black) |
| 9 | Grey | `u8` grey level |
| 10 | YIQ 255 | 3 × `u8`: Y, I, Q (decoding as in the CDR note §7.2) |
| 11 | Lab | 3 × `u8`: L (0 – 255 → 0 – 100), a, b. libcdr reads a and b as signed bytes. |
| 12 | Lab (variant) | as 11 (the difference is unknown) |
| 255 | unknown | 4 bytes |

The `u16` hue is in the file's byte order. Conversions to RGB are as in the CDR note §7.2.

### 4.4 Matrix

| Field | |
|---|---|
| `u16` kind | 0 or 1: identity, no more data. Greater than 1: 6 × `f64` follow. |
| `f64` m11, m12, m21, m22, dx, dy | |

The mapping is `x' = m11·x + m21·y + dx`, `y' = m12·x + m22·y + dy`. dx and dy are in coordinate units
(÷1000 in 16-bit files, ÷254000 in 32-bit files, giving inches). The order differs from CDR's `trfd`,
which stores a, b, tx, c, d, ty row by row.

### 4.5 Bitmap and arrow index (`ixtl`)

| Field | |
|---|---|
| `ixtl` | |
| `u32` length | |
| `u16` record count | |
| 32-bit only: `u16` record size in the file | |
| `u16` table type | 5 = bitmap patterns, 6 = arrows |
| records | each starts with a `u32` absolute offset; in 32-bit files skip `record size − 4` more bytes after it |

- **Type 5:** each offset points to a `LIST` of type `imag` (§7). These are 1-bit pattern bitmaps.
  Record number *j* becomes two-colour pattern id *j*.
- **Type 6:** each offset points to an arrowhead definition. libcdr stores the offsets but never reads
  the shapes (gap).

### 4.6 Embedded file index (`ixef`)

| Field | |
|---|---|
| `ixef` | |
| `u32` length | |
| `u16` record count | |
| each record | 32-bit only: `u16` record size; then `u32` absolute offset, `u16` type; in 32-bit files skip `record size − 6` more |

Type 0x11 is an image: a `LIST imag` at the offset (§7). Record *j* becomes image id *j*, the id that
`DrawImage` and bitmap fills refer to.

### 4.7 Page index (`ixpg`)

| Field | |
|---|---|
| `ixpg` | |
| `u32` length | |
| `u16` record count | |
| each record | 32-bit only: `u16` record size; then `u32` page offset, `u32` layer table offset, `u32` thumbnail offset, `u32` reference list offset; in 32-bit files skip `record size − 16` more |

At the page offset is a `page` chunk: `page`, `u32` length, then a command stream (§5). Read each page
offset only once, even if several records list it.

### 4.8 Procedure index (`ixpc`)

| Field | |
|---|---|
| `ixpc` | |
| `u32` length | |
| `u16` count | |
| each record | 32-bit only: `u16` size; then `u32` reference list offset, `u32` procedure offset |

At the procedure offset is a `proc` chunk: `proc`, `u32` length, then a command stream. Procedures hold
reusable drawings (vector pattern tiles, symbols). libcdr does not use them (gap).

## 5. Command stream

Each instruction:

| Field | |
|---|---|
| `s16` size | if negative, a `s32` size follows and the header is 8 bytes instead of 4 |
| `s16` code | use the absolute value (32-bit files store negative codes, which presumably mark the tagged form) |
| data | 16-bit: fixed layout; 32-bit: tags |

The size counts from the start of the instruction. The next instruction starts at `start + size`, unless
a `JumpAbsolute` gave a new absolute offset. Stop when the size is not positive or the next offset does
not advance.

| Code | Command | libcdr |
|---|---|---|
| 2 | Comment | ignored |
| 9 | BeginPage | read |
| 10 | EndPage | |
| 11 | BeginLayer | no data read |
| 12 | EndLayer | |
| 13 | BeginGroup | read |
| 14 | EndGroup | |
| 17 | BeginProcedure | read, not used |
| 18 | EndSection | |
| 20 | BeginTextStream | not read |
| 21 | EndTextStream | |
| 22 | BeginEmbedded | not read |
| 23 | EndEmbedded | |
| 65 | DrawChars | not read |
| 66 | Ellipse | read |
| 67 | PolyCurve | read |
| 68 | Rectangle | read |
| 69 | DrawImage | read |
| 70 | BeginTextObject | not read |
| 71 | EndTextObject | |
| 72 | BeginTextGroup | not read |
| 73 | EndTextGroup | |
| 85 | SetCharStyle | not read |
| 86 | SimpleWideText | not read |
| 88 | AddClippingRegion | not read |
| 89 | RemoveLastClippingRegion | not read |
| 90 | ClearClipping | not read |
| 91 | PushMappingMode | not read |
| 92 | PopMappingMode | |
| 93 | SetGlobalTransform | not read |
| 94 | AddGlobalTransform | not read |
| 95 | RestoreLastGlobalTransform | |
| 98 | TextFrame | not read |
| 99 | BeginParagraph | not read |
| 100 | EndParagraph | |
| 101 | CharInfo | not read |
| 102 | Characters | not read |
| 103 | PushTint | not read |
| 104 | PopTint | |
| 111 | JumpAbsolute | read |

**Objects are stored back to front** (the first object drawn is the bottom one), unlike CDR.

### 5.1 Command layouts

In the 32-bit column, "tag n" names the tag that holds the fields.

| Command | 16-bit layout | 32-bit |
|---|---|---|
| BeginPage (9) | skip 2 (page number?), `u32` flags, bbox (4 coords) | tag 1: same fields; tag 2: matrix |
| BeginGroup (13) | bbox, `u16` group count, `u32` command count, `u32` end address | tag 1: same |
| BeginProcedure (17) | `u32` flags, bbox, `u32` end offset, `u16` group count, `u32` tally | tag 1: same |
| PolyCurve (67) | rendering attributes (§6), `u16` n, n × (x, y) coords, n × `u8` point types | tag 1: rendering attributes; tag 2: `u16` n, points, types; tag 3: bbox; tag 4: "keep fill for open path" |
| Ellipse (66) | rendering attributes, `coord` cx, `coord` cy, `coord` diameter x, `coord` diameter y, `angle` start, `angle` end, `angle` rotation, `u8` pie | tag 1: attributes; tag 2: the rest |
| Rectangle (68) | rendering attributes, `coord` cx, `coord` cy, `coord` width, `coord` height, `coord` corner radius, `angle` rotation | tag 1: attributes; tag 2: the rest |
| DrawImage (69) | rendering attributes, bbox (placement), bbox (second, probably crop), matrix, `u16` image type, `u16` image ref | tag 1: attributes; tag 2: the rest; tag 3: procedure ref for a soft bitmap |
| JumpAbsolute (111) | `u32` absolute offset of the next instruction | tag 1 |

**Meaning:**

- **Page:** the bbox gives the page size (width, height) and its minimum corner (the origin offset).
  libcdr passes the page flags to the same logic as CDR's page flags (§2.3 of the CDR note): with any
  bit in 0x00FF0000, the page is skipped.
- **PolyCurve:** the point types are the same as CDR's (move, line, Bézier control, Bézier end, close
  bit 0x08).
- **Ellipse:** radii = diameters/2, centre (cx, cy). Equal start and end angles give a full ellipse;
  otherwise an arc from start to end (libcdr uses the same end-point formula as for CDR but the opposite
  sweep flag; verify), closed through the centre if pie ≠ 0. Then rotate the whole shape by the
  rotation angle about (cx, cy), counter-clockwise (y up).
- **Rectangle:** centred on (cx, cy), with the same radius on all corners. Then rotate by the angle about
  the centre.
- **DrawImage:** the image is stretched over the first bbox, then mapped by the matrix. The image ref is
  an `ixef` record number.
- **Group, layer and page** begin/end commands nest. libcdr does not apply any transforms from them (no
  global transform or mapping-mode support).

## 6. Rendering attributes

| Field | |
|---|---|
| `u8` mask | 0x01 fill, 0x02 outline, 0x04 lens, 0x08 canvas, 0x10 container |

The parts follow in that order, each only if its bit is set. In 32-bit files each part is a tag list,
and the useful tag is tag 1 in every case.

### 6.1 Fill

`u16` fill type, then:

| Type | Fill | 16-bit layout | 32-bit (inside the fill tag list) |
|---|---|---|---|
| 0 | none | — | — |
| 1 | Uniform | `u16` colour ref, `u16` screen ref | tag 1: same |
| 2 | Fountain | `u16` kind (0 linear, 1 radial, 2 conical, 3 square), `u16` screen, `u16` edge pad %, `angle`, skip 2, `s16` centre x %, `s16` centre y %, `u16` steps, `u16` mode, `u16` colour count, count × (`u16` colour ref, `u16` position %) | tag 1: kind, screen, pad, `angle`, `s32` centre x, `s32` centre y, steps, mode, `u16` rate method, `u16` rate value; tag 2: `u16` count, count × (colour ref, position) |
| 6 | PostScript | `u32` atom, `u16` n, n × `u16` parameters, string (`u16` length + bytes) | not read |
| 7 | Two-colour pattern | `u16` pattern ref, `u16` width, `u16` height (1/1000 inch), `u16` tile x offset %, `u16` tile y offset %, `u16` row/column offset %, `u16` flags, `u16` foreground colour ref, `u16` background colour ref, `u16` screen | tag 1: `u16` pattern ref, then a nested tiling tag (3-byte header) holding `s32` width, `s32` height (1/254000 inch), the three `u16` offsets and `u16` flags, then its 1-byte end tag; then foreground ref, background ref, screen |
| 8 | Monochrome with transparent bitmap | as 7 | as 7 |
| 9 | Imported bitmap | `u16` image ref, `u16` width, `u16` height, three `u16` offsets, `u16` flags, bbox | tag 1: ref, nested tiling tag as for 7, bbox |
| 10 | Full-colour pattern | as 9 (the ref is a procedure, presumably) | as 9 |
| 11 | Texture | as 9, then `u8` reserved, `u32` resolution, `u16` maximum edge, three strings (library, texture name, style), `u16` n, n × 4 × `u16` parameters | tag 1 contains sub-tags; sub-tag 1 is laid out as for 9 |

- **Flags 0x04:** the tile size is relative, as `value/100` of the object. Otherwise the tile size is
  absolute.
- **Fountain fills:** the kind numbers are one less than CDR's (CMX 0 = CDR 1, linear). Angle, edge pad
  and centre offsets mean the same as in CDR.
- **Pattern refs:** two-colour pattern refs point into the bitmap index (§4.5). Bitmap refs point into
  the embedded file index (§4.6).

### 6.2 Outline

`u16` outline ref (an `rotl` record number; tag 1 in 32-bit files). See §4.2 to resolve it.

### 6.3 Lens

`u8` lens type, then:

| Type | Lens | Layout |
|---|---|---|
| 1 | Glass (transparency) | `u8` tint method, `u16` uniform rate, `u16` colour ref, `u16` range procedure ref |
| 2 | Magnify | `u16` rate, `u16` range procedure ref |
| 3 | Fish-eye | `u16` rate, `u16` range procedure ref |
| 4 | Wireframe | `u8` outline method, `u16` outline colour ref, `u8` fill method, `u16` fill colour ref, `u16` range procedure ref |

- libcdr uses only glass with tint method 0, and takes rate/1000 as the object's **opacity**. Whether the
  rate is really opacity or transparency is unconfirmed, as for CDR. Tint methods other than 0
  (presumably fountain or other transparency) are ignored.
- Other lens tags known by id in 32-bit files: 2 glass extended colour, 3 frozen viewpoint, 5 bitmap lens
  (CorelDRAW 7), 6 raster operation (CorelDRAW 7).
- In 16-bit files, an unknown lens type makes libcdr give up on the object.

### 6.4 Canvas and container

- Their contents are unknown. libcdr skips them by tag in 32-bit files and gives up on the object in
  16-bit files.
- **Container** is presumably how CMX expresses PowerClip (gap).

## 7. Embedded images (`LIST imag`)

The list holds an `info` chunk and a `data` chunk.

### 7.1 `info`

`u16` image type, `u16` compression, `u32` size, `u32` compressed size (tag 1 in 32-bit files).
libcdr ignores the compression field. Compressed images are not supported (gap).

### 7.2 `data`

- If the file is 32-bit and the image type is 0x10, the data is a list of tags with **`u32`** lengths.
  Tag 2 holds the image bytes.
- Otherwise the image bytes start right away.

The image bytes begin with one of two signatures:

- **`BM`:** a 1-bit Windows BMP, used for two-colour patterns. It holds `u32` file size, skip 8, then a
  `BITMAPINFOHEADER` (size 40, bpp 1). The pixel data is the last `biSizeImage` bytes of the
  `fileSize − 14` bytes that follow. Bits are coloured as in CDR (a set bit takes the background
  colour).
- **`RI`:** Corel's raster block, the same as in CDR `bmp ` records: after the 2 signature bytes, skip 12,
  then `u32` colour model, skip 4, `u32` width, `u32` height, skip 4, `u32` bpp, skip 4, `u32` data size,
  skip 32, palette (if bpp < 24 and the model is not 5 or 6: skip 2, `u16` count, count × B,G,R), then the
  pixels. Pixel formats and colour models are as in the CDR note §8.1. In big-endian files the header
  numbers are big-endian.

## 8. Text in CMX

libcdr does not read CMX text. The command codes (§5) and these tag ids are known; their contents are not
documented here.

| Command | Tags |
|---|---|
| BeginParagraph | 1 rendering attributes, 2 font, 3 kerning, 4 justification, 5 spacing, 6 tabs, 7 bullets, 8 indentation, 9 hyphenation, 10 drop cap, 11 – 13 "use font combination" variants, 15 extra tabs |
| BeginTextGroup | 1 rendering attributes, 2 matrix, 3 rectangle |
| TextFrame | 1 columns, 2 height/skew matrix, 3 vertical justification and automatic frame height, 4 points matrix |
| Characters | 1 count and index, 2 fit-text shift |
| CharInfo | 1 anchor hot link, 2 character info, 3 embedded complete CMX |
| SimpleWideText | 1 rendering attributes, 2 specification, 3 character count, 4 bbox |
| SetCharStyle | 1 rendering attributes, 2 specification |
| DrawChars | 1 specification |
| BeginTextStream | 1 specification |

Other known tag ids:

| Command | Tags |
|---|---|
| AddClippingRegion | 1 region, 2 clip-mode recovery |
| Add/SetGlobalTransform | 1 or 2 matrix |
| BeginLayer | 1 layer specification, 2 matrix, 3 mapping mode |
| BeginPage | 3 mapping mode |
| PushTint | 1 |

A CMX text implementation needs sample files and CorelDRAW black-box output.
