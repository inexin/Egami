# CorelDRAW CDR versions 3 to 6 (later stage), and detecting versions 1 and 2

> Provenance: see `cdr-cmx-format-note.md`. Written 2026-12 from libcdr master (2026-12-02,
> MPL 2.0, read for behaviour only). Contains no libcdr code. This note lists **what differs** from
> `cdr-format-note.md` (versions 7 and later). Anything not mentioned here works as described there.

## 1. Detection

| Version | Signature |
|---|---|
| 1, 2 ("WL") | Bytes 0 – 1 are `W` `L`. Byte 2 at or below `e` means version 1, otherwise version 2. Not RIFF. |
| 3 | `RIFF`, bytes 8 – 10 `CDR`, byte 11 = space (0x20) |
| 4, 5, 6 | `RIFF`, `CDR4`, `CDR5`, `CDR6` |

There are no ZIP containers and no `cmpr` lists in these versions (as far as is known).

Versions 1 and 2 are out of scope beyond detection. For reference only: libcdr reads a table of 18
`u32` offsets near the start of the file, then lists of (`u8` type, `u32` id, `u32` offset) record
entries, then a tree of linked 24-byte object nodes. Report these files as unsupported.

## 2. Precision and units (versions 3 to 5)

- **16-bit precision:** `coord` = `s16`/1000 inch, `angle` = `s16`/10 degree.
- **`word` fields are `u16`:** argument-list headers, ids read as "word", the ellipse pie flag and
  similar.
- **"Short" fields are `u8`:** in `styd` font arguments, the font id and charset are a single byte each in
  versions 3 to 5 (`u16` in version 6).
- Version 6 already uses 32-bit precision, like version 7.

## 3. Structure differences

| Topic | v3 | v4 | v5 | v6 |
|---|---|---|---|---|
| `loda` header words | `u16` | `u16` | `u16` | `u32` |
| Object type codes | **one lower**: 0 rectangle, 1 ellipse, 2 curve, 3 artistic text, 4 bitmap, 5 paragraph text | as v7 (1 rectangle … 6 paragraph text) | as v7 | as v7, plus 0x0A OLE |
| Fill reference (arg 0x14) | **inline fill** (§5.1) | `u32` id | `u32` id | `u32` id |
| Outline reference (arg 0x0A) | **inline outline** (§6.1) | `u32` id | `u32` id | `u32` id |
| Transform | arg 0x64 inside `loda` (§4.2), and `trfd` | `trfd`, fixed point | `trfd`, doubles in 1/1000 inch | `trfd`, doubles in 1/254000 inch |
| Group `trfd` | **applied** (only the nearest group's) | ignored | ignored | ignored |
| Page `flgs` filter | not applied (no page is skipped) | applied | applied | applied |
| Text styles | — | `styd` | `styd` | `styd` |
| Text body | not supported | inside `loda` (§7.1) | `txsm`, v5 layout (§7.3) | `txsm`, v6 layout (§7.4) |
| Fonts | — | `font`: `u16` id then name | `u16` id, `u16` charset, skip 14, name | same as v5 |
| Arrowheads | — | — | `arrw` with skip 2 after the id | `arrw` with skip 4 |
| `mcfg` | skip 2, then `coord` x0, y0, x1, y1 (page = \|x1−x0\| by \|y1−y0\|) | `coord` width, height | same | skip 0x1C, then width, height |
| Fountain angle | page space | page space | **page space** (not turned with the object) | object space |

## 4. Transforms

### 4.1 `trfd` in versions 3 and 4

As in the main note, but each matrix argument is: `u16` kind (8), fixed 16.16 a, fixed b, `s32` tx
(1/1000 inch), fixed c, fixed d, `s32` ty (1/1000 inch). There is no 6-byte skip.

### 4.2 Version 3 inline transform (`loda` argument 0x64)

From the argument's start: skip 10, then a `u16` offset *o*. At *argument start + o*: fixed a, fixed b,
`s32` tx/1000, fixed c, fixed d, `s32` ty/1000.

### 4.3 Version 5

Each matrix argument is the `u16` kind, then 6 × `f64`: a, b, tx, c, d, ty, with tx and ty in **1/1000
inch**. There is no 6-byte skip.

### 4.4 Group transforms (version 3 only)

A `trfd` that belongs to a group list (outside any `obj`) sets that group's transform. libcdr applies
only the **innermost** group's transform after the object's own transform. Whether nested group
transforms should compose is untested.

## 5. Fills

### 5.1 Version 3 inline fill (argument 0x14)

| `u8` type | Layout after the type |
|---|---|
| 0 | no fill |
| 1 | solid: colour |
| 2 | linear fountain: `angle`, colour 1, colour 2, skip 7, `s16` edge pad, `s16` centre x, `s16` centre y. Two stops: colour 1 at 0, colour 2 at 1. |
| 4 | radial fountain: as 2 (radial kind) |
| 7 | two-colour pattern: `u32` pattern id (`u16` in version 2 and earlier), `coord` width, `coord` height, `u16` tile x %, `u16` tile y %, `u16` row/column %, skip 1, colour 1, colour 2 |
| 10 | full-colour pattern: `u16` id, `coord` width, `coord` height, `u16` tile x %, tile y %, row/column %, skip 1 |

### 5.2 `fild` in versions 4 and 5

These use the "before v6" columns of the main note's §5:

- **Uniform:** skip 2, colour.
- **Fountain:** skip 2, `u8` kind, skip 11, `s16` edge pad, `angle`, `s16` centre x, `s16` centre y,
  `u16` mode, `u8` midpoint, skip 1, `u16` stop count. Each stop: a colour, then a `u16` position.
- **Two-colour pattern (7):** skip 2, `u32` id, `s16` width, `s16` height (1/1000 inch), `u16` tile x %,
  `u16` tile y %, `u16` row/column %, `u8` flags (bit 0x04: relative size, value/100), skip 1, colour 1,
  colour 2.
- **Bitmap (9) and full-colour pattern (10):** **both are treated as full-colour (vector) patterns.**
  Layout: skip 2, `u16` id, `u16` width, `u16` height (1/1000 inch), `u16` tile x %, tile y %,
  row/column %, `u8` flags, skip 21. The id is the first field (no trailing id before v6).
- **Texture (11):** treated as a full-colour pattern. Layout: skip 2, `u32` id. The size is relative,
  1 × 1 (the whole object).

### 5.3 Version 6

Same as the main note's "v6 – v12" columns.

## 6. Outlines

### 6.1 Version 3 inline outline (argument 0x0A)

| Field | |
|---|---|
| `u8` line kind | 0 = no outline; otherwise the line flags are kind × 2 (1 → solid, 2 → dashed) |
| `coord` width | |
| `u16` stretch % | |
| `angle` | |
| colour | |
| skip 7 | |
| `u8` dash count D | then D × `u8` dash lengths; the dash area is a fixed 10 bytes after the count |
| `u16` **join**, `u16` **cap** | note the order: join comes first here |
| `u32` start arrow id, `u32` end arrow id | there are no `arrw` records before v5, so no arrowheads |

### 6.2 `outl` in versions 4 and 5

`u32` id, `u16` flags, `u16` cap, `u16` join, `coord` width, `u16` stretch, `angle`, colour, skip 10,
`u16` dash count, dashes (a fixed area of 20 bytes from the count), `u32` start arrow, `u32` end arrow.

### 6.3 Version 6

As in the main note.

## 7. Colours

| Version | Binary colour |
|---|---|
| 3 | `u8` model, `u32` value (5 bytes) |
| 4 | `u16` model, then `u16` C, `u16` M, `u16` Y, `u16` K (only the low byte of each is used), skip 2 (12 bytes). Packed value: C \| M<<8 \| Y<<16 \| K<<24. |
| 5, 6 | as v7 (12 bytes) |

Model numbers and decoding are the same as in the main note's §7.2.

## 8. Text

### 8.1 Version 4 artistic text (inside `loda`)

When the object type is 4 and argument 0x1E is read, the geometry argument holds the characters:

| Field | |
|---|---|
| skip 2 | |
| `u16` character count C | |
| skip 2 | |
| C × character | `u8` flags, `u8` character (code page of the style's charset), then 1 zero byte; if flags bit 0 is set, a 22-byte per-character style follows (not decoded) |

- CR followed by LF is a single line break.
- The text's style comes from the object's argument 0xC8 (`styd`, §8.2).
- The text sits at the origin of the object transform.
- libcdr gives each v4 text a made-up id, since there is no `txsm`.
- **The object's own fill and outline, when present, colour the text** (they take precedence over the
  style's).

Version 4 paragraph text bodies are not found by libcdr (gap).

### 8.2 `styd` (text and graphic styles, versions 4 to 6)

| Field | |
|---|---|
| `u16` style id | |
| argument list | `word` total length, `word` N, `word` offset-table offset, `word` type-table offset (types stored in reverse order, as in `loda`), `word` parent style id |
| arguments | at `start + offset[i]` |

The argument-list offsets are relative to the position just after the `u16` style id. `word` is `u16` in
v4 and v5, `u32` in v6.

| Arg type | Meaning |
|---|---|
| 0xC8 | name (not decoded) |
| 0xCD | `u32` fill id |
| 0xD2 | `u32` outline id |
| 0xDC | font: v6: skip 4; then font id and charset (`u8` each in v4 and v5, `u16` each in v6); v6: skip 8; `coord` size; v4: `u16` style (1 normal, 2 bold, 4 italic); v5: `u16` style word (0x40 normal, 0x80 italic, 0x1000 bold, 0x2000 bold italic) |
| 0xE1 | `word` alignment (as in the main note) |
| 0xEB | spacing: `s16` character %, `u16` word %, `u16` line %, `u16` space before %, `u16` space after %. Ignore the values when ≥ 10000. Line spacing is used only when it is > 0. |
| 0xE6 bullets, 0xF0 tabs, 0xF5 indents, 0xFA hyphenation, 0xFF "set 5", 0x104 drop caps | not decoded |

Style inheritance through the parent id works as with `stlt`.

### 8.3 Version 5 `txsm`

| Field | |
|---|---|
| skip 2 | |
| `u16` frame count | each frame: `u16` frame id, skip 2. The last frame id is the text id. |
| `u16` paragraph count | |

Each paragraph:

| Field | |
|---|---|
| `u16` style id | a `styd` id |
| `u16` run style count S | |
| S × 36-byte run style | below |
| `u16` character count C | |
| C × 8-byte character | skip 4, `u8` character, skip 1, `u16` descriptor. The run style index is `(descriptor >> 4)`. A character is always 1 byte here; ignore bit 0. CR followed by LF is one line break. |

Each 36-byte run style:

| Field | |
|---|---|
| `u8` flags | |
| skip 1 | |
| if flags & 0x01 | `u8` font id, `u8` charset; else skip 2 |
| if flags & 0x02 | `u16` style word; else skip 2 |
| skip 3 | |
| `u8` placement | 4 = subscript (only when flags & 0x02): half size, shifted down by 0.4 of the reduced em |
| if flags & 0x04 | `coord` size; else skip 2 |
| `s16` rotation | 1/10 degree, used when flags & 0x08 |
| if flags & 0x10 | `u32` fill id; else skip 4 |
| if flags & 0x20 | `u32` outline id; else skip 4 |
| `s16` x shift, `s16` y shift | 1/100 em; used when flags & 0x40 and flags & 0x80 respectively |
| skip 10 | |

**Version 5 charset quirk:** treat charsets 0x80, 0x81, 0x86 and 0x88 as unknown in version 5 files
(font records, `styd` and `txsm`). Such files mark Central European text with them. Guess the code page
from the text instead.

### 8.4 Version 6 `txsm`

| Field | |
|---|---|
| `u32` frame flag | |
| skip 24 | |
| `u32` on-path | if 1, skip 32 |
| `u32` frame count | each frame: `u32` frame id, 48 bytes (matrix); if the frame flag is 0, skip 8 more |
| `u32` paragraph count | |

Each paragraph:

| Field | |
|---|---|
| `u32` style id | |
| `u32` run style count S | |
| S × run style | below |
| `u32` character count C | |
| skip 4 | |
| C × 12-byte character | `u8` character, skip 5, `u8` run style index, skip 5 |

Each run style:

| Field | |
|---|---|
| `u8` flags | |
| skip 3 | |
| if flags & 0x01 | `u16` font id, `u16` charset; else skip 4 |
| skip 4 | |
| if flags & 0x04 | `coord` size; else skip 4 |
| skip 44 | |
| if flags & 0x10 | `u32` fill id |
| if flags & 0x20 | `u32` outline id |

The fill and outline fields are only there when their flags are set.

## 9. Bitmaps

| Version | `bmp ` record | Bitmap object geometry (arg 0x1E) |
|---|---|---|
| 3, 4 | `u16` image id, then a **complete Windows BMP file** (`BM`, `u32` file size, …). Use it as is. | `coord` x2, `coord` y2 (the image spans (0,0)–(x2,y2); x1 > x2 means a 180° turn), skip 2 (v3 only), skip 8, `u16` image id, skip 20. No clip path: the outline is the rectangle. |
| 5 | `u16` image id, skip 14 (the `RI` header), then the raster block as in the main note §8.1 | as v4, without the extra skip 2 |
| 6 | `u32` image id, 32 unknown bytes, `RI` + 12, raster block | as v7, with an 8-byte skip after the image id |

Two-colour pattern bitmaps (`bmpf`) are as in the main note.

## 10. Other geometry

- **Ellipse:** the angles are `s16` tenths of a degree, and the pie flag is `u16`.
- **Rectangle:** one radius for all four corners (versions before 9).
- **Paragraph text frame:** skip 2 (not 4), then `coord` width and height.
- **Arrowheads (`arrw`, v5):** coordinates are `s16`/1000. One arrowhead unit corresponds to 1000 raw
  units, matching 1.0 in later versions.

## 11. Gaps specific to versions 3 to 6

- Version 3 text is not supported by libcdr.
- Version 4 paragraph text is not found.
- The meaning of the v6 `txsm` frame flag and of the 44 skipped bytes in its run styles is unknown.
- Version 3 grouping and the semantics of nested group transforms are unverified.
- Pages are never filtered by flags in version 3, so a master page, if version 3 has one, would be drawn.
