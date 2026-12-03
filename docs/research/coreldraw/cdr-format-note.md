# CorelDRAW CDR, versions 7 to 2025

> Provenance: see `cdr-cmx-format-note.md`. Written 2026-12 from libcdr master (2026-12-02,
> MPL 2.0, read for behaviour only). Contains no libcdr code. Conventions (`coord`, `angle`, `word`,
> version numbers) are defined in the index file. In this file, precision is 32-bit unless a version
> below 600 is named, so `coord` = `s32`/254000 inch and `angle` = `s32`/1,000,000 degree.

---

## 1. Detection and containers

### 1.1 Plain RIFF (CorelDRAW 3 to X3, and the inner stream of later versions)

| Offset | Size | Value |
|---|---|---|
| 0 | 4 | `RIFF` |
| 4 | 4 | `u32` length of the rest |
| 8 | 3 | `CDR` or `cdr` (accept either case) |
| 11 | 1 | Version char (see the version map in the index) |

The whole file is a RIFF tree:

- A **chunk** is a 4-byte id, a `u32` length, then `length` bytes of data.
- A **list** has the id `RIFF` or `LIST`. Its first 4 data bytes are the list type, and the rest are
  child chunks.
- Zero bytes may appear between chunks (RIFF padding to even offsets). Skip any `0x00` bytes before
  reading the next chunk id.
- After a chunk, always continue at `chunk data start + length`, whatever the record reader consumed.

libcdr does not depend on where lists sit in the tree. It reacts to list **types** and record ids
wherever they are. A robust reader should do the same: keep a stack of open list types and interpret
records in the context of the nearest enclosing `page`, `layr`, `grp`/`lnkg`, `obj` or `vect`/`clpt`.

Two list types are special:

- **`stlt` (v7+):** a `LIST` of type `stlt` is not a list of chunks. Its data (from just after the 4-byte
  type) is one style-table record; see §9.3.
- **`sytr` (X6+):** symbol definitions. libcdr skips the whole list, because drawing it produced an extra
  page. Symbol instances are not resolved (gap).

### 1.2 Compressed lists (`cmpr`)

A `LIST` of type `cmpr` holds zlib-compressed children. It is used by some versions between 8 and X3
(not verified which; check samples). Layout after the list type:

| Size | Field |
|---|---|
| 4 | `u32` size of the compressed child data (A) |
| 12 | unknown (probably the uncompressed size and the sizes of the second block) |
| 4 | `CPng` |
| 2 | `u16` = 1 |
| 2 | `u16` = 4 |
| A | zlib stream (with zlib header) → the child chunks |
| rest of list | zlib stream → a table of `u32` values ("block lengths") |

Inside the decompressed children, **every chunk length field is an index** into the block-length table
whenever the value is smaller than the table's size: the real length is `table[value]`. This applies to
all chunks nested at any depth inside the `cmpr` list, lists included. If either inflate fails, treat the
list as empty.

### 1.3 X4 and X5: ZIP with a single RIFF stream

The file is a ZIP archive. `content/riffData.cdr` is a complete RIFF CDR file (version letter `E` or `F`).
Read it as in §1.1.

### 1.4 X6 and later: ZIP with a root stream and data streams

| ZIP entry | Contents |
|---|---|
| `content/root.dat` | The RIFF tree (header as in §1.1, letter `G` or later) |
| `content/dataFileList.dat` | Names of the data streams, one per line, separated by `0x0A` (the last line may have no newline). The line number, counted from 0, is the **stream number**. |
| `content/data/<name>` | Data stream number *n* is the file named on line *n* |
| `color/profiles/cmyk/<file>` | ICC profile for CMYK conversion (libcdr takes the first file in the folder) |
| `color/profiles/rgb/<file>` | ICC profile for RGB colours |
| `metadata/thumbnails/thumbnail.png` | Thumbnail (believed; libcdr does not read it) |

The X4/X5 and X6+ ZIPs are recognised by the presence of `content/riffData.cdr` or `content/root.dat`.

**Redirected records (version ≥ 1600).** Many leaf records in `root.dat` do not hold their data. When
the version is 1600 or more and a record's length is **exactly 16**, its data is:

| Offset | Size | Field |
|---|---|---|
| 0 | 4 | `u32` stream number |
| 4 | 4 | `u32` real length of the record data |
| 8 | 4 | `u32` byte offset of the data inside that stream |
| 12 | 4 | unknown |

Read the record from `content/data/<name of stream N>` at that offset, with the real length. If the
stream number is `0xFFFFFFFF`, libcdr keeps reading the 16-byte record itself, right after the first
8 bytes, and takes the second field as the length. This case is not understood. Any other stream number
outside the list is an error.

libcdr redirects these records: `DISP`, `loda`/`lobj`, `vrsn`, `trfd`, `outl`, `fild`/`fill`, `arrw`, `flgs`,
`mcfg`, `bmp `, `bmpf`, `ppdt`, `ftil`, `iccd`, `bbox`, `spnd`, `uidr`, `vpat`, `font`, `stlt`, `txsm`, `ole2`
and `olel`. It does not redirect `udta` or `styd` (neither matters for v16+).

### 1.5 Version number

1. Take the letter at byte 11 of the RIFF header (index table).
2. When the walker meets a list whose type has `CDR`/`cdr` in its low three bytes (the RIFF form type
   itself), set the version from its fourth byte the same way.
3. A `vrsn` record holds a `u16` version (for example 1300 or 1500) and overrides both. It can be
   redirected in X6+.

Precision is 16-bit when the version is below 600 and 32-bit otherwise.

### 1.6 Thumbnail (`DISP`)

`DISP` data is a 4-byte unknown prefix followed by a Windows DIB: `BITMAPINFOHEADER`, colour table, then
pixels. To make a `.bmp` file, put a 14-byte `BM` file header in front of the DIB (without the 4-byte
prefix). The pixel offset is `14 + (length − 4) − biSizeImage`, where `biSizeImage` is the
`BITMAPINFOHEADER` field at DIB offset 20 (record offset 0x18). In X4+ the ZIP thumbnail is likely the
better preview.

---

## 2. Document structure

### 2.1 Chunk ids

These are the ids libcdr knows. The ones marked **read** are interpreted. The others are known names
whose contents libcdr ignores; the descriptions in brackets are guesses from the name.

| Id | Kind | Use |
|---|---|---|
| `vrsn` | record | **read**: `u16` version |
| `DISP` | record | **read**: thumbnail DIB |
| `mcfg` | record | **read**: document/page setup (default page size) |
| `page` | list | **read**: one page (the first is the master page, see §2.3) |
| `layr` | list | **read**: one layer |
| `grp ` | list | **read**: group |
| `lnkg` | list | **read**: treated like a group (linked group: blends, contours, …) |
| `obj ` | list | **read**: one object |
| `vect`, `clpt` | list | **read**: drawing of a full-colour (vector) pattern; see §5.6 |
| `sytr` | list | X6+ symbol definitions (skip) |
| `cmpr` | list | compressed children (§1.2) |
| `stlt` | list (v7+) | **read**: style table (§9.3) |
| `loda`, `lobj` | record | **read**: object data: geometry and style references (§2.4) |
| `trfd` | record | **read**: transform (§3.3) |
| `flgs` | record | **read**: `u32` flags (pages and layers, §2.3) |
| `bbox` | record | **read**: 4 `coord`s: x0, y0, x1, y1 |
| `spnd` | record | **read**: `word` id that links an object to its text (§9) or names a vector pattern |
| `fild`, `fill` | record | **read**: fill definition (§5) |
| `outl` | record | **read**: outline definition (§6) |
| `arrw` | record | **read**: arrowhead shape (§6.3) |
| `font` | record | **read**: font (§9.1) |
| `txsm` | record | **read**: text body (§9.4) |
| `styd` | record | styles, versions < 7 only (see the v3–v6 note) |
| `bmp ` | record | **read**: raster image (§8) |
| `bmpf` | record | **read**: two-colour pattern bitmap (§5.4) |
| `vpat` | record | **read**: full-colour pattern as an embedded CMX file (§5.6) |
| `ppdt` | record | **read**: spline control points (§4.5) |
| `ftil` | record | **read**: fill transform (§5.8) |
| `uidr` | record | **read**: document palette colour (§7.4) |
| `iccd` | record | **read**: ICC profile bytes (§7.5) |
| `ole2`, `olel` | record | **read**: OLE storage and OLE object link (§8.4) |
| `udta` | record | user data (X3 to X5: a UTF-16 field name; ignored) |
| `arrt`, `bmpt`, `bpft`, `filc`, `fntt`, `otlt`, `styl`, `filt`, `doc `, `lgob`, `gobj`, `trfl`, `obbx`, `usdn`, `envd`, `rlst`, `ptrt`, `pref`, `ppid`, `pfrd`, `npps`, `osfp`, `mask`, `info`, `INFO`, `ICMT`, `IKEY`, `ccmm`, `bcfg`, `bmkt`, `bmrk`, `digk`, `fver`, `guid`, `imag`, `indx`, `iccp`, `rota`, `sumi`, `summ`, `ttil`, `txtj`, `uil `, `url `, `urll`, `urls`, `user`, `usft`, `lnkt`, `arrx`, `bmpx`, `clo `, `cloa`, `clof`, `clol`, `cloo`, `cont`, `data` | various | not interpreted. Guesses: `arrt` arrowhead table, `bmpt` bitmap table, `bpft` bitmap-pattern table, `filc` fill collection, `fntt` font table, `otlt` outline table, `lgob` layer's object list, `trfl` transform list, `obbx` object bounding box, `envd` envelope data |

### 2.2 Typical nesting

This nesting is inferred from the list types. Verify it on samples, and don't rely on it in the reader:

```
RIFF "CDRx"
  vrsn
  DISP
  LIST doc   (mcfg, LIST filc{fild…}, LIST otlt{outl…}, LIST fntt{font…}, LIST stlt, LIST arrt{arrw…},
              LIST bmpt{bmp…}, LIST bpft{bmpf…}, vpat…, uidr…, iccd…)
  LIST page              ← first page: master page
    flgs, loda (page size), …
    LIST layr
      flgs
      LIST lgob
        LIST obj  { loda, LIST trfl{trfd}, flgs, bbox, spnd, ppdt, ftil, … }
        LIST grp  { (group records) LIST obj …, LIST grp … }
  LIST page …
```

### 2.3 Pages, master page and layers

- Each `page` list starts a page. Its first `flgs` record decides whether the page is drawn. If
  `(flags & 0x00FF0000) == 0`, it is a normal page. Otherwise (version 4 and later) libcdr skips the
  page. The master page, which holds the master layers (guides, desktop, grid and master content
  layers), falls into the second group.
- Each `layr` list is a layer. Its first `flgs` record: when `(flags & 0x00FF0000) == 0` and
  `(flags & 0x100) != 0`, libcdr treats the layer as neither visible nor printable and skips all its
  objects (seen on layers of PDF imports). The meaning of the other bits is unknown. In particular, how
  the guides, desktop and grid layers and the "master layer" bit are marked is not established here; use
  sample files.
- Master-layer content is not repeated on each page by libcdr (gap).
- **Page size:** `mcfg` gives the document's default page size (§3.2). A page can override it with a
  `loda` record inside the page list that has argument type `0x4aba`, holding two `coord`s: width and
  height.

### 2.4 Object records (`loda`, `lobj`)

A `loda` is an **argument list**. Offsets inside it are relative to the start of the record data.

| Offset | Size | Field |
|---|---|---|
| 0 | word | total length of the argument list |
| +1 word | word | N = number of arguments |
| +2 words | word | offset of the argument-offset table |
| +3 words | word | offset of the argument-type table |
| +4 words | word | object type |

`word` is `u32` from version 6 on (`u16` before). The offset table holds N words, argument 0 first. The
type table also holds N words, but **in reverse order**: its first word is the type of argument N−1, and
its last word is the type of argument 0. Each argument's data starts at `record start + offset[i]`.

**Object types (v4 and later):**

| Type | Object |
|---|---|
| 0x01 | Rectangle |
| 0x02 | Ellipse, arc or pie |
| 0x03 | Curve (lines and Béziers) |
| 0x04 | Artistic text |
| 0x05 | Bitmap |
| 0x06 | Paragraph text |
| 0x0A | OLE object (v6+) |
| 0x14 | Polygon or star |
| 0x25 | Path (newer curve form) |
| 0x26 | Spline (control points in a `ppdt` record) |

**Argument types:**

| Arg type | Meaning (v4+) |
|---|---|
| 0x1E | Geometry of the object (layout by object type, §4) |
| 0x14 | Fill: `u32` fill id (0 = no fill reference) |
| 0x0A | Outline: `u32` outline id (0 = none given) |
| 0xC8 | Style: `word` id of a text or graphic style (`stlt`/`styd`) |
| 0x2AF8 | Polygon parameters (§4.4) |
| 0x1F40 | Uniform transparency (§5.7) |
| 0x4ABA | Page size: width and height (`coord`), when the record sits in a page list |
| 0x64 | Inline transform (only in versions < 4) |

**Resolving an object's fill and outline:** if the `loda` gives a fill id, use that fill. If it gives none
and a style id (0xC8) is present, take the fill from the style, following its parent chain (§9.3). If
neither gives one, the object has **no fill**. Outlines work the same way: no outline id and no style
outline means **no outline**.

### 2.5 Groups and drawing order

- `grp ` and `lnkg` lists are groups. Children are `obj` lists and nested groups.
- Paint order within a page, a layer and a group is the **reverse** of storage order: the first stored
  item is on top. This holds for layers inside a page too.
- From version 4 on, a `trfd` that belongs to a group (not inside an `obj` list) is ignored. Each
  object's own `trfd` already places it on the page (see §3.4).

---

## 3. Units, coordinates and transforms

### 3.1 Units

| Version | Coordinate unit | Angle unit | Transform translation unit |
|---|---|---|---|
| ≥ 6 | `s32` / 254000 inch | `s32` / 1,000,000 degree | `f64` / 254000 inch |
| 5 | `s16` / 1000 inch | `s16` / 10 degree | `f64` / 1000 inch |
| < 5 | `s16` / 1000 inch | `s16` / 10 degree | `s32` / 1000 inch |

X5 and later rectangles also use `f64` values in 1/254000 inch (§4.1).

### 3.2 Page space

- y points **up**. The origin is the **centre of the page**: a page of width W and height H spans
  x ∈ [−W/2, W/2] and y ∈ [−H/2, H/2].
- `mcfg` layout (default page size):

| Version | Before the size | Then |
|---|---|---|
| ≥ 13 | skip 12 | `coord` width, `coord` height |
| 9 – 12 | skip 4 | same |
| 7 – 8 | nothing | same |
| 6 | skip 0x1C | same |
| 4 – 5 | nothing | same (`s16` coords) |

- To get a y-down output with the origin at the top left, in inches:
  `x_out = x + W/2`, `y_out = H − (y + H/2) = H/2 − y`.

### 3.3 `trfd` records

`trfd` is an argument list like `loda`, with a header of three words: the total length, N, and the
offset of the offset table. It has no type table and no object type. Each argument at
`record start + offset[i]` is:

| Version | Layout |
|---|---|
| ≥ 13 | skip 8, `u16` kind, then as below |
| < 13 | `u16` kind, then as below |

**Kind 0x08 (affine matrix):**

| Version | Layout after the kind |
|---|---|
| ≥ 6 | skip 6, then 6 × `f64`: a, b, tx, c, d, ty; tx and ty in 1/254000 inch |
| 5 | 6 × `f64`: a, b, tx, c, d, ty; tx and ty in 1/1000 inch |
| 4 | fixed 16.16 a, fixed b, `s32` tx/1000, fixed c, fixed d, `s32` ty/1000 |

The matrix maps object space to page space:
`x' = a·x + b·y + tx`, `y' = c·x + d·y + ty`.

**Kind 0x10:** probably an envelope, perspective or distortion. libcdr ignores it (gap).

If a `trfd` holds several matrix arguments, apply them in stored order: argument 0 first, then argument
1 to its result, and so on.

### 3.4 Composing transforms

- Version 4 and later: the full transform of an object is its own `trfd` (inside its `obj` list). Group
  `trfd`s are not applied.
- Versions below 4: see the v3–v6 note (there, only the innermost group's transform is applied).
- Pipeline for every point: object space → the object's `trfd` matrices → page space (y up, centred) →
  the conversion in §3.2.
- Text, bitmaps and arrowheads use the same object matrix. To get the rotation, scale and mirroring of
  a frame, map three corners and derive them; mapping two opposite corners loses the rotation.

---

## 4. Geometry (argument 0x1E of `loda`)

### 4.1 Rectangle (type 0x01)

The rectangle spans from the origin (0,0) to (W,H), where W and H are the first two values. In practice
W > 0 and H < 0: the rectangle hangs down from the origin. Corner radii: **r0** at (0,0), **r1** at (0,H),
**r2** at (W,H), **r3** at (W,0).

**Versions < 15:**

| Version | Layout |
|---|---|
| 9 – 14 | `coord` W, `coord` H, `coord` r3, `coord` r2, `coord` r1, `coord` r0 |
| < 9 | `coord` W, `coord` H, `coord` r (all four corners) |

All corners are round.

**Version ≥ 15 (X5 and later):**

| Field | Notes |
|---|---|
| `f64` W, `f64` H | in 1/254000 inch |
| `f64` scaleX, `f64` scaleY | a value of 0 means 1 |
| `u8` mode | 0: radii are relative; nonzero: radii are absolute lengths |
| skip 7 | |
| R3 | `f64` |
| `u8` corner kind | 0 round, 1 scalloped (concave arc), 2 chamfer (straight cut) |
| skip 15 | |
| R2 | `f64` |
| skip 16 | |
| R1 | `f64` |
| skip 16 | |
| R0 | `f64` |

- Relative mode (0): each radius is a fraction. Multiply it by `min(|W·scaleX|/2, |H·scaleY|/2)`.
- Absolute mode: each radius is `f64`/254000 inch.
- The radii are lengths **after** the object transform. When building the path in object space, divide
  each radius by scaleX for its x extent and by scaleY for its y extent, because the object's `trfd`
  scales the path again.
- libcdr uses one corner kind for all four corners.

Path (in object space; rx_i = r_i/scaleX, ry_i = r_i/scaleY): start at (0, −ry0). Go down the left edge
to (0, H + ry1), make corner 1 to (rx1, H), go along the bottom to (W − rx2, H), corner 2 to
(W, H + ry2), up to (W, −ry3), corner 3 to (W − rx3, 0), along the top to (rx0, 0), corner 0 back to the
start, then close. A corner with radius 0 is a sharp vertex. Corner shapes: **round** is a quarter
ellipse through the corner region (libcdr uses a quadratic Bézier with the control point at the
rectangle's corner; a true elliptical arc is better). **Scalloped** is the same quarter curve bent inward,
centred on the corner (libcdr puts the control point at the inner point, corner + (±rx, ±ry)).
**Chamfer** is a straight line.

### 4.2 Ellipse, arc and pie (type 0x02)

| Field | |
|---|---|
| `coord` X, `coord` Y | the bounding box runs from (0,0) to (X,Y) |
| `angle` a1, `angle` a2 | start and end angle |
| `word` pie | nonzero = pie (closed through the centre); 0 = open arc |

- Centre: (X/2, Y/2). Radii: rx = |X/2|, ry = |Y/2|.
- Normalise both angles into [0, 2π). If they are (almost) equal, the object is a **full ellipse**.
- Otherwise, if a2 < a1, add 2π to a2. libcdr puts the point at angle t at
  `(cx + rx·cos t, cy − ry·sin t)` and draws an elliptical arc from t = a1 to t = a2, using the large-arc
  flag when a2 − a1 > π. A pie then adds lines to the centre and back to the start, and closes. **The
  sign convention and sweep direction are uncertain**: libcdr's CDR and CMX readers disagree on the sweep
  flag, so verify with a sample (a 90° pie drawn in CorelDRAW).

### 4.3 Curve (type 0x03)

| Field | |
|---|---|
| `u16` n | number of points |
| skip 2 | |
| n × (`coord` x, `coord` y) | points |
| n × `u8` | point types |

**Point type byte** (the same in curves, paths, polygons, bitmap clip paths, arrowheads and CMX):

| Bits | Meaning |
|---|---|
| 0x40 and 0x80 both clear | Start of a subpath (move-to) |
| 0x40 set, 0x80 clear | Line-to this point |
| 0x80 set, 0x40 clear | End point of a cubic Bézier. The two preceding control points are its handles. With fewer than two pending control points, draw a line. |
| 0x40 and 0x80 both set | Bézier control point (pending) |
| 0x08 | On a segment end point: close the subpath after this point. libcdr also treats it on a move-to as closing the previous subpath. |
| 0x10 / 0x20 | Node continuity (smooth / symmetrical). Editing information only; ignore it for rendering. |

Filling rules that match what CorelDRAW shows:

- Every fill uses the **even-odd** rule.
- A subpath counts as closed if it has an explicit close or if its last point equals its first.
- An object with **no closed subpath is not filled** (only its outline is drawn).

### 4.4 Polygon and star (type 0x14 plus argument 0x2AF8)

Geometry argument: `u16` n, skip 2, n points, n type bytes (as for a curve). This is the **base
segment** of the polygon in a unit space.

Parameter argument 0x2AF8:

| Version | Layout |
|---|---|
| < 13 | skip 4, `u32` N (corner count), `u32` k, `u32` k2, then `f64` rx, `f64` ry, `coord` cx, `coord` cy |
| ≥ 13 | `u32` N, `u32` k, `u32` k2, skip 4, then `f64` rx, `f64` ry, `coord` cx, `coord` cy |

The step value is k, unless k ≤ 1, in which case it is k2.

To build the outline, let step = 2π/N and let R(θ) be the rotation `x' = cos θ·x + sin θ·y`,
`y' = −sin θ·x + cos θ·y` (clockwise in y-up space):

- If k ≠ 0 and N mod k ≠ 0: start with the base segment, then append N−1 copies, each turned by R(k·step)
  more than the one before. This makes one closed star.
- Otherwise (k divides N): build k loops. Loop 0 starts with the base segment. Each later loop starts
  with the previous loop's segment turned by R(step). Each loop appends N/k − 1 further copies, each
  turned by R(k·step), then closes.
- Close the whole path. Scale it by (rx, ry) and translate it by (cx, cy). Then apply the object's
  `trfd`.

When concatenating copies, leave out a move-to that lands on the previous end point. libcdr limits the
total element count to 16384.

### 4.5 Spline (type 0x26 plus `ppdt`)

`ppdt`: `u16` n, skip 4, n × (`coord` x, `coord` y), n × `u32` knot flags.

The curve starts at point 0. Points accumulate. At each point i ≥ 1 whose knot flag is nonzero, the
accumulated run (from the last knot to i) becomes:

- 2 points: a line.
- 3 points: a quadratic Bézier.
- More than 3 points: a cubic uniform B-spline with clamped end knots (knot vector 0,0,0,0,1,2,…,m,m,m,m),
  converted to Béziers.

The run then restarts at point i. The remainder after the last knot is handled the same way.

### 4.6 Path (type 0x25)

skip 4, `u16` n1, `u16` n2 (point count n = n1 + n2), skip 16, then n points and n type bytes as for a
curve.

### 4.7 Paragraph text frame (type 0x06)

skip 4 (skip 2 before version 6), `coord` width, `coord` height. The frame spans from (0,0) to
(width, −height) in object space, then the object `trfd` applies.

### 4.8 Artistic text anchor (type 0x04)

`coord` x, `coord` y. In practice the text's anchor is the origin of the object's transform: the
baseline of the first line, at the alignment point. Its rotation, scale and mirroring come from the
`trfd` (see §9.6).

### 4.9 Bitmap object (type 0x05)

| Version | Layout |
|---|---|
| ≥ 6 | `coord` x1, y1, x2, y2 (two opposite corners of the image), skip 32, `u32` image id, skip (v6 – v7: 8, v8: 12, v9+: 20), `u16` n, skip 2, n points, n type bytes |

- The image is stretched over the rectangle (x1,y1)–(x2,y2) in object space. No aspect ratio is kept.
  Then the object `trfd` applies. Mirroring in the matrix flips the image.
- The point list is the bitmap's **outline**. If it is closed, it clips the image (a bitmap cropped with
  the Shape tool, or a pattern tile from a PDF import). The object's fill and outline also apply to this
  path.
- **1-bit images** (colour model 6, §8) take their colours from the object: black pixels use the outline
  colour (black if there is no outline), and white pixels use the uniform fill colour (transparent if
  there is no uniform fill).

### 4.10 OLE object (type 0x0A, v6+)

Geometry argument: `coord` width, `coord` height, then `coord` x1, y1, x2, y2 (two corners). The object
refers to an embedded object through its `olel` record (§8.4) and is drawn in that box.

### 4.11 PowerClip

libcdr does not handle it. Its storage is unknown here (gap).

---

## 5. Fills (`fild`, `fill`)

### 5.1 Header

| Version | Layout |
|---|---|
| ≥ 13 | `u32` fill id, skip 8, `u16` fill type |
| < 13 | `u32` fill id, `u16` fill type |

| Fill type | Meaning |
|---|---|
| 0 | No fill |
| 1 | Uniform |
| 2 | Fountain |
| 6 | PostScript (libcdr does not handle it) |
| 7 | Two-colour bitmap pattern |
| 8 | Pattern (treated like 7) |
| 9 | Bitmap pattern (full-colour image tiles) |
| 10 | Full-colour (vector) pattern |
| 11 | Texture (stored as a rendered bitmap) |

Other values are unknown (mesh and hatch fills in newer versions are not covered).

### 5.2 Uniform (1)

skip 13 (v13+) or skip 2 (< v13), then a colour (§7).

### 5.3 Fountain (2)

| Step | v13+ | v6 – v12 | v5 |
|---|---|---|---|
| 1 | skip 8 | skip 2 | skip 2 |
| 2 | `u8` kind | `u8` kind | `u8` kind |
| 3 | skip 17, `s16` edge pad | skip 19, `s32` edge pad | skip 11, `s16` edge pad |
| 4 | `angle` | `angle` | `angle` |
| 5 | `s32` centre x offset, `s32` centre y offset | same | `s16`, `s16` |
| 6 | skip 2 | skip 2 | — |
| 7 | `u32` mode (low byte used) | `u32` | `u16` |
| 8 | `u8` midpoint (percent) | same | same |
| 9 | skip 1 | skip 1 | skip 1 |
| 10 | `u32` stop count (low 16 bits used) | `u32` | `u16` |
| 11 | skip 3 | — | — |
| 12 | stops | stops | stops |

Each **stop**: a colour (§7); then skip 26 (v15+) or skip 5 (v13 – v14); then a `word` position (low 16
bits, in percent: 0 to 100); then skip 3 (v13+).

Meaning:

- **Kind:** 1 linear, 2 radial, 3 conical, 4 square (rectangular).
- **Angle:** the direction of the colour change from the first stop to the last, counter-clockwise. From
  v6 on the angle is in the object's own space, so turn and mirror it with the object transform (map
  the unit vector (cos a, sin a) through the matrix). In v5 it is in page space.
- **Edge pad:** a percentage. Both ends of the colour run are held flat for that share of the length.
  For radial and square fills libcdr counts it twice, because it is taken off the radius from both
  sides.
- **Centre offsets** (radial, conical, square): percent of the object's bounding box, measured from the
  box centre, with y up. The centre is at
  `(0.5 + cx/100, 0.5 − cy/100)` of the box in y-down box fractions.
- **Radius** (radial, square): the start colour (offset 0) is at the centre. The end colour reaches the
  bounding box corner farthest from the centre, reduced by the edge pad:
  `r = sqrt(dx² + dy²) · max(0, 1 − 2·pad/100)`, where dx and dy are the larger of the distances from
  the centre to the box sides, in box fractions.
- **Midpoint** (two-colour fills, v7+): the position between the two stops where the colours are mixed
  half and half. libcdr adds an extra stop there with the average colour, but only when the midpoint is
  not 50.
- **Mode** (probably the blend: direct, or HSB clockwise or counter-clockwise) and the **step count**
  are not interpreted. Render a smooth direct blend.

### 5.4 Two-colour pattern (7, 8)

| Field | v13+ | v9 – v12 | v6 – v8 |
|---|---|---|---|
| lead skip | 8 | 2 | 2 |
| `u32` pattern id | yes | yes | yes |
| `s32` tile width, `s32` tile height | in 1/254000 inch (v5: `s16`/1000) | | |
| tile x offset, tile y offset | skip 4 | skip 4 | `u16` each, in percent of the tile |
| `u16` row/column offset | percent | | |
| `u8` flags | | | |
| skip | 6 | 1 | 1 |
| colour 1 (foreground) | | | |
| skip | 31 (v16+), 10 (v13 – v15) | — | — |
| colour 2 (background) | | | |

- **Flags bit 0x04:** before v9 it means the tile size is **relative**: width and height are then
  `value/100`, a share of the object's size. From v9 on, the same bit means "scale the fill with the
  object" (multiply the tile size by the object transform's x and y scale).
- **Pattern bits** come from the `bmpf` record with the same id: `u32` id, then a 1-bit DIB. Its 40-byte
  `BITMAPINFOHEADER` must have bpp = 1. The pixel data is the **last** `biSizeImage` bytes of the record.
  Rows are padded to whole bytes. **A set bit takes colour 2 (background) and a clear bit takes colour 1
  (foreground).** libcdr reads the stored rows as if the first row were the top of the tile. Check this
  against a sample, because DIB data is usually bottom-up.
- Tiles repeat from the object's bounding box origin, bottom-left, shifted by the fill transform (§5.8).
- If the pattern bits are missing, libcdr fills with colour 2.

### 5.5 Bitmap pattern (9) and texture (11)

| Field | v13+ | v6 – v12 |
|---|---|---|
| lead | zero or more optional tagged blocks (see below) | skip 2, `u32` (ignored) |
| `u32` tile width, `u32` tile height | 1/254000 inch | |
| tile offsets | skip 4 (v9+) / `u16` x%, `u16` y% (< v9) | |
| `u16` row/column offset % | | |
| `u8` flags | as for two-colour patterns | |
| skip | 17 | 21 |
| `u32` image id | refers to a `bmp ` record (§8) | |

**Optional tagged blocks (v13+):** read a `u32` tag. If it is 0x640, a `u32` length follows, then that many
bytes; skip them. If it is 0x514, skip the 4 bytes that follow. Any other value is not a tag: it is the
tile width.

Texture (11) has the same layout from v6 on. Before v6, texture and bitmap fills are both treated as
full-colour patterns of relative size 1 × 1 (see the v3–v6 note).

### 5.6 Full-colour (vector) pattern (10)

Same layout as §5.5, except for the 21-byte skip in v6 – v12. Those bytes are: skip 1, `coord` x0, y0, x1,
y1 (the **tile rectangle** in the pattern drawing's own space), skip 4. The final `u32` is the pattern id.

The pattern drawing can come in either of two forms:

1. A **`vpat`** record: `u32` id, then a complete embedded **CMX** file (`RIFF … CMX1`; see the CMX note).
   Draw it into a tile. The CMX header's bounding box is the drawing's page. When the fill gives a tile
   rectangle, cut the tile to that rectangle (objects can reach outside the tile).
2. A **`vect`** (or `clpt`) list holding ordinary CDR objects. Its id is the **first `spnd`** record inside
   the list. The drawing's page is the **first `bbox`** record inside it: width, height and minimum
   corner. Its objects are drawn in the same front-to-back order as page objects.

Images inside a pattern are stretched to their boxes.

### 5.7 Uniform transparency (`loda` argument 0x1F40)

skip 10 (< v13) or skip 14 (v13+), then `u16` value; value / 1000 is used as the object's fill opacity
(1000 = opaque). Whether this field is really opacity, or transparency (1000 = fully transparent), is
**not confirmed**. Test with a 25 % transparent object. Fountain transparency and the other lens types
are unknown.

### 5.8 Fill transform (`ftil`)

6 × `f64`: a, b, tx, c, d, ty, with tx and ty in 1/254000 inch. libcdr uses only the translation, as the
tile origin offset: `(tx / tileWidth) mod 1` and `1 − (ty / tileHeight) mod 1` as fractions of a tile,
measured from the bottom-left reference point. The full matrix presumably also rotates and skews the
pattern (gap).

---

## 6. Outlines

### 6.1 `outl` record

| Step | v13+ | v6 – v12 | v5 |
|---|---|---|---|
| 1 | `u32` outline id | same | same |
| 2 | tagged blocks: repeat { `u32` tag, `u32` length; stop when tag = 1; otherwise skip length bytes }. The fields below follow the header of block 1. | — | — |
| 3 | `u16` line flags, `u16` cap, `u16` join | same | same |
| 4 | — | skip 2 | — |
| 5 | `coord` width | same | `s16`/1000 |
| 6 | `u16` stretch (percent) | same | same |
| 7 | skip 2 | skip 2 | — |
| 8 | `angle` (nib angle) | same | same |
| 9 | skip 46 | skip 52 | — |
| 10 | colour (§7) | same | same |
| 11 | skip 16 | skip 16 | skip 10 |
| 12 | `u16` dash count D, then D × `u16` dash values; the dash area has a fixed size of 22 bytes from the count (20 in v5) | same | same |
| 13 | `u32` start arrowhead id, `u32` end arrowhead id | same | same |

### 6.2 Meaning

- **Line flags:**
  - 0x01: no outline.
  - 0x02: solid line.
  - 0x04: dashed line (use the dash array).
  - 0x20: scale the outline with the object. Multiply the width by max(sx, sy) of the object transform.
  - Behind fill is probably another bit (0x10 is an unconfirmed guess).
  - If neither 0x02 nor 0x04 is set (and 0x01 is clear), libcdr draws a black hairline.
- **Cap:** 0 butt, 1 round, 2 square.
- **Join:** 0 miter, 1 round, 2 bevel.
- **Width** is in inches. Width 0 is a hairline.
- **Stretch and angle:** the calligraphic nib's aspect (percent) and rotation. The real stroke uses an
  elliptical nib; libcdr only multiplies the width by stretch/100.
- **Dashes:** alternating dash and gap lengths, in units of the line width (multiply by the effective
  width).

### 6.3 Arrowheads (`arrw`, v5+)

| Field | |
|---|---|
| `u32` arrow id | referenced by the outline's start and end ids |
| skip 4 (v5: skip 2) | |
| `u16` n | |
| skip 4 | |
| n × `u8` | point types (they come **before** the points here) |
| skip 1 | |
| n × (`coord`, `coord`) | each pair is stored as (y, x); swap them |

The path uses the point-type rules of §4.3. Placement and size, from libcdr's comparison with CorelDRAW 9
PDF exports:

- The arrowhead's own unit equals **twice the effective line width, but at least 0.028 inch**.
- The tip goes at the line's end, with the arrowhead's axis along the line direction.
- The start arrowhead is mirrored on the opposite end.

Check the orientation on samples.

---

## 7. Colours

### 7.1 Binary colour (v5 and later; 12 bytes)

| Field | |
|---|---|
| `u16` model | |
| `u16` palette id | |
| skip 4 | |
| `u32` value | |

Exceptions:

- From v13, model 0x01 means **0x19** (palette/spot colour).
- A model of **0x1E** is a known CorelDRAW X7 bug. It means model 0x19 with palette 0x1E, and the record
  then has **no palette id and no 4-byte skip**: the `u32` value follows the model directly (6 bytes in
  all).

### 7.2 Models and value encodings

Bytes are named b0 (lowest) to b3.

| Model | Name | Encoding → RGB |
|---|---|---|
| 0x01, 0x02, 0x15 | CMYK (0 – 100 %) | b0 C, b1 M, b2 Y, b3 K, in percent. Convert through a CMYK profile (embedded, or generic). |
| 0x03, 0x11 | CMYK 255 | as above, each 0 – 255 (multiply by 100/255) |
| 0x04 | CMY | b0 C, b1 M, b2 Y (0 – 255); R = 255 − C, G = 255 − M, B = 255 − Y |
| 0x05 | RGB | **b0 = B, b1 = G, b2 = R** (sRGB, or the embedded RGB profile) |
| 0x06 | HSB | hue = b0 \| b1<<8 (degrees, wrapped to 0 – 360), S = b2/255, V = b3/255; standard HSV to RGB |
| 0x07 | HLS | hue = b0 \| b1<<8, L = b2/255, S = b3/255; standard HSL to RGB |
| 0x08 | Black and white | b0 ≠ 0 → black, else white |
| 0x09 | Greyscale | R = G = B = b0 |
| 0x0B | YIQ 255 | Y, I and Q bytes centred on 100: for each, v = b − 100, divided by 100 if negative or by 155 if positive. Y = 0.5 + 0.5·v, I = 0.5957·v, Q = 0.5226·v. Then R = Y + 0.9563 I + 0.6210 Q, G = Y − 0.2127 I − 0.6474 Q, B = Y − 1.1070 I + 1.7046 Q, clamped to [0,1]. |
| 0x0C | Lab (signed) | L = b0·100/255, a = signed b1, b = signed b2 (D50 Lab → sRGB) |
| 0x12 | Lab (offset) | L = b0·100/255, a = b1 − 128, b = b2 − 128 |
| 0x14 | Registration | libcdr: grey of b0 percent. It probably should be black. |
| 0x19 | Palette / spot | value low 16 bits = colour index, high 16 bits = tint (percent); see §7.3 |
| 0x0E | Pantone hex palette | index and tint as for 0x19 |
| 0x00 | CorelDRAW 1 Pantone | index = b0 \| b1<<8, saturation = (b2 \| b3<<8)/100 (only in old files) |

### 7.3 Palette colours

A palette colour stores only a **palette id, an index into that palette and a tint**. The colour values
live in Corel's palette files, not in the drawing. libcdr carries tables extracted from Corel palettes
(this note does not reproduce them) for these ids:

| Model | Palette id | Palette (libcdr's naming) | Table space |
|---|---|---|---|
| 0x19 | 0x03 | a Pantone palette of CorelDRAW 8 | CMYK, 1-based index |
| 0x19 | 0x08 | Focoltone | CMYK, 1-based |
| 0x19 | 0x09 | SpectraMaster | Lab, 1-based |
| 0x19 | 0x0A | Toyo | CMYK, 1-based |
| 0x19 | 0x0B | DIC | CMYK, 1-based |
| 0x19 | 0x11 | Pantone Matching System coated (CorelDRAW 10) | CMYK, 1-based |
| 0x19 | 0x12 | Pantone Matching System uncoated (CorelDRAW 10) | CMYK, 1-based |
| 0x19 | 0x14 | Pantone metallic (CorelDRAW 10) | CMYK, 1-based |
| 0x19 | 0x15 | Pantone pastel coated (CorelDRAW 10) | CMYK, 1-based |
| 0x19 | 0x16 | Pantone pastel uncoated (CorelDRAW 10) | CMYK, 1-based |
| 0x19 | 0x17 | HKS | CMYK, 1-based |
| 0x19 | 0x1A, 0x1B, 0x1C, 0x1D | HKS K, HKS N, HKS Z, HKS E | CMYK, **0-based** |
| 0x19 | 0x1E | Pantone metallic coated | RGB, 1-based |
| 0x19 | 0x1F | Pantone pastel coated | RGB, 1-based |
| 0x19 | 0x20 | Pantone pastel uncoated | RGB, 1-based |
| 0x19 | 0x23 | Pantone solid matte | CMYK, 1-based |
| 0x19 | 0x24 | Pantone solid coated | CMYK, 1-based |
| 0x19 | 0x25 | Pantone solid uncoated | CMYK, 1-based |
| 0x0E | 0x0C, 0x18, 0x21, 0x22 | Pantone (hex/Lab palettes) | Lab, 1-based |

Tint rules:

- CMYK tables: each ink is multiplied by tint/100.
- RGB tables: mix with white, `(tint·c + (100 − tint)·255)/100`.
- Lab tables: the tint is ignored.

Fallbacks, in order:

1. In X6+ the colour strings carry explicit fallback colours (§7.6). Use them.
2. The document palette (§7.4): look up the index (low 16 bits) and use its stored colour. libcdr ignores
   the tint here.
3. Otherwise there is no colour. libcdr leaves CMYK at 0,0,0,100 % (black) for an unknown palette with a
   CMYK table, and makes the colour black in general.

For Egami, the practical approach is: use the fallbacks, and treat a palette colour that cannot be
resolved as a reported limitation. Shipping Corel palette data raises licensing questions.

### 7.4 Document palette (`uidr`)

`u32` colour index, `u32` user id, skip 36, colour (§7.1). The colour index is the key that model 0x19
values refer to through their low 16 bits.

### 7.5 Colour profiles

- The `iccd` record holds the raw bytes of an ICC profile. Use it for CMYK when its colour space is CMYK,
  or for RGB when it is RGB.
- X4+ ZIPs can also carry `color/profiles/cmyk/*` and `color/profiles/rgb/*` (§1.4).
- Without a profile, libcdr uses a generic public-domain CMYK profile (Argyll "GenericCMYK") with
  perceptual intent to sRGB. Egami can use its own CMYK-to-RGB conversion.

### 7.6 Colour strings (X6+ style JSON)

Text styles in X6+ give colours as strings:

```
MODEL,PALETTE,v1,v2,...,vn,GUID[,~,name,number,FALLBACK1,~,FALLBACK2,~,...]
```

- MODEL names map to model numbers: `CMYK` or `CMYK100` → 2, `CMYK255` → 3, `RGB255` → 5, `HSB` → 6,
  `HLS` → 7, `GRAY255` → 9, `YIQ255` → 11, `LAB` → 12, `PANTONEHX` → 14, `LAB255` → 18, `REGCOLOR` → 20,
  `SPOT` → 25. Other names: unknown model.
- PALETTE names map to palette ids: `USER` 5, `FOCTONE` 8, `DUPONT` 9, `TOYO` 10, `DIC` 11, `PAN_HEX` 12,
  `HKS` 0x17, `HKS_K` 0x1A, `HKS_N` 0x1B, `HKS_Z` 0x1C, `HKS_E` 0x1D.
- The numbers, by how many there are:
  - 5 or more: v1 → b0, v2 → b1, v3 → b2, v4 → b3; v5 = opacity percent.
  - 4: for RGB, R = v1, G = v2, B = v3 (pack them as b2, b1, b0); for HSB and HLS, hue = v1, then v2 → b2
    and v3 → b3; for other models v1, v2, v3 → b0, b1, b2. v4 = opacity percent.
  - 2: for SPOT and PANTONEHX, index = v1 and tint = v2. For others, value = v1 and v2 = opacity percent.
  - 1: value = v1.
- The GUID has the form 8-4-4-4-12 hex digits.
- After `,~,` come a name, a number, then one or more fallback colour strings, each followed by `,~,`.
  **Use the first fallback** (parse it with the same grammar) in preference to the paletted colour.

---

## 8. Bitmaps

### 8.1 `bmp ` record (v6+)

| Field | v7+ | v6 |
|---|---|---|
| `u32` image id | | |
| unknown | 36 bytes | 32 bytes |
| image header | 14 bytes: `RI` + 12 unknown bytes | same |
| `u32` colour model | | |
| skip 4 | | |
| `u32` width, `u32` height | | |
| skip 4 | | |
| `u32` bits per pixel | | |
| skip 4 | | |
| `u32` pixel data size S | | |
| skip 32 | | |
| palette | only when bpp < 24 and the model is not 5 or 6: skip 2, `u16` count P, P × 3 bytes **B, G, R** | |
| S bytes of pixels | uncompressed | |
| optional alpha mask | see below | |

**Pixel layout.** The row stride is S / height. The first stored row is the **bottom** row, as in a DIB.

| Case | Pixel format |
|---|---|
| Model 6 | 1 bit per pixel, most significant bit first; 1 = white, 0 = black (see §4.9 for colouring) |
| Model 5 | 8-bit greyscale (byte = grey level) |
| Palette present | 8-bit indices into the palette (an out-of-range index uses the last entry). Each entry is converted through the image's colour model as for 24-bit pixels. |
| bpp 24 | 3 bytes per pixel. For RGB: B, G, R. |
| bpp 32 | 4 bytes per pixel. For CMYK: C, M, Y, K (0 – 255). |
| Other bpp | not supported by libcdr (1-bit and 4-bit paletted, 16-bit per channel) |

**Image colour model → colour interpretation of each pixel value** (pixel bytes packed as
b0 | b1<<8 | b2<<16 | b3<<24 and read with the §7.2 rules):

| Image model | Interpreted as |
|---|---|
| 1 | RGB (0x05) |
| 2 | CMY (0x04) |
| 3 | CMYK 255 (0x03) |
| 4 | HSB (0x06) |
| 5 | Grey (0x09) |
| 6 | Black and white (1-bit) |
| 7 | HLS (0x07) |
| 8, 9 | value used as RGB directly (probably paletted or duotone: unclear) |
| 10 | RGB (0x05) |
| 11 | Lab (0x12) |

**Alpha mask:** if more than 78 bytes remain in the record after the pixels and the next two bytes are
`RI`, a second image block follows: `RI` plus 12 bytes, skip 8, `u32` width, `u32` height, skip 4,
`u32` bpp (8), skip 4, `u32` size, skip 32, then the data. It has no palette. When its size matches the
image, each byte is that pixel's **alpha** (0 = transparent). An image that is fully transparent should
be dropped.

### 8.2 References

The image id is referred to by bitmap objects (§4.9) and by bitmap and texture fills (§5.5).

### 8.3 Bitmap placement and cropping

See §4.9.

### 8.4 OLE objects (`ole2`, `olel`)

- `ole2` holds a whole OLE compound file. Look for storages named `Embedding <n>` that contain a
  `CONTENTS` stream. When that stream starts with a known image signature (`8BPS`, `\x89PNG`, `FF D8 FF`,
  `BM`, `GIF8`), it is image number *n*.
- `olel`: skip 4, `u32` n. It links the current OLE object (§4.10) to image *n*, which is drawn in the box
  given by the object's geometry.
- Other embedded objects (with WMF previews in `OlePres000`) are not drawn by libcdr.

---

## 9. Text

### 9.1 Fonts (`font`)

| Version | Layout |
|---|---|
| ≥ 12 | `u16` font id, `u16` charset, skip 14, name in UTF-16LE ending in a 0 code unit |
| 5 – 11 | `u16` font id, `u16` charset, skip 14, 8-bit name ending in 0, in the charset's code page |

- **Charset → code page:** 0 ANSI (1252), 2 Symbol, 0x80 Shift-JIS (932), 0x81 Hangul (949),
  0x86 GB2312 (936), 0x88 Big5 (950), 0xA1 Greek (1253), 0xA2 Turkish (1254), 0xA3 Vietnamese (1258),
  0xB1 Hebrew (1255), 0xB2 Arabic (1256), 0xBA Baltic (1257), 0xCC Cyrillic (1251), 0xDE Thai (874),
  0xEE Central European (1250). Any other value: 1252.
- When the charset is 0, the font name can carry the code page as a suffix: ` CE` → 0xEE; ` Cyrillic`,
  ` Cyr` or ` CYR` → 0xCC; ` Baltic` → 0xBA; ` Greek` → 0xA1; ` Tur` or ` TUR` → 0xA2; ` Hebrew` → 0xB1;
  ` Arabic` → 0xB2; ` Thai` → 0xDE. Strip the suffix from the name. Names starting with `GOST` → 0xCC.
- A font named `Symbol` always uses the symbol encoding. Map its bytes with the standard Adobe Symbol
  encoding to Unicode.
- If the same font id appears more than once, **the first record wins** (the later ones are presumably
  substitutions).

### 9.2 Character data

- Text is stored per paragraph. Each character has a descriptor: bit 0 set means a 2-byte UTF-16LE
  code unit, clear means a 1-byte character in the code page of its style's charset.
- Byte 0x0D (or the code unit 0x000D) is a line break or paragraph end. A **leading** 0x0D in a paragraph
  makes no line in CorelDRAW; drop it.
- With charset 0 and no other hint, libcdr guesses: text with ő/ű bytes (0xD5, 0xDB, 0xF5, 0xFB) and no
  French or Portuguese letters is 1250, otherwise 1252. It also detects Mac Central European text. These
  are heuristics, not format facts.

### 9.3 Style table (`stlt`, v7+)

The data follows the list type directly. All counts are `u32`. If a count would run past the end of the
data, cap it.

| # | Section | Entry layout |
|---|---|---|
| 1 | `u32` style count R | (the styles themselves come last, item 14) |
| 2 | `u32` fill count, then fill entries | `u32` ref id, skip 4, `u32` fill id (a `fild` id); v13+: then skip 48. Entry size 12 (v13+: 60). |
| 3 | `u32` outline count, entries | `u32` ref id, skip 4, `u32` outline id (`outl`). 12 bytes. |
| 4 | `u32` font count, entries | `u32` ref id; skip 12 (v < 10) or 20; `u16` font id; `u16` charset; skip 8; `coord` size; v10+: skip 8; `u32` font style (low 16 bits); skip 8 |
| 5 | `u32` alignment count, entries | `u32` ref id, skip 4, `u32` alignment. 12 bytes. |
| 6 | `u32` spacing count, entries | 52 bytes: `u32` ref id, skip 8, `s32` character spacing, skip 4, `s32` word spacing, `s32` line spacing, `s32` space before, `s32` space after, skip 12, `u32` unit |
| 7 | `u32` count, entries | "set 5": 152 bytes each, unknown |
| 8 | `u32` tab count, entries | 784 bytes each, not decoded |
| 9 | `u32` bullet count, entries | variable: 40 bytes; then for v > 13 another 4. For v13+: a `u32` flag, then 68 bytes if the flag is nonzero or 12 bytes if it is zero. For v < 13: 20 bytes, plus 8 for v10+, then a `u32` flag, plus 8 if the flag is nonzero, then 8. |
| 10 | `u32` indent count, entries | `u32` ref id, skip 12, `coord` right, `coord` first line, `coord` left |
| 11 | `u32` hyphenation count | 32 bytes each (36 in v13+) |
| 12 | `u32` drop-cap count | 28 bytes each |
| 13 | v9+ only: `u32` "set 11" count | 12 bytes each (some v8 files have it too: try without it, then retry with it if the data runs out) |
| 14 | R styles | see below |

**Each style:**

| Field | |
|---|---|
| `u32` group count g | 1, 2 or 3 |
| `u32` style id | |
| `u32` parent style id | 0 = none |
| skip 8 | |
| `u32` name length | in characters; the name is UTF-16 (2 bytes per character) from v12, 1 byte per character before |
| name | |
| `u32` fill ref, `u32` outline ref | refer to sections 2 and 3 |
| if g > 1 | `u32` font ref, `u32` alignment ref, `u32` spacing ref, `u32` set-5 ref, and (v9+) `u32` set-11 ref |
| if g > 2 | `u32` tab ref, `u32` bullet ref, `u32` indent ref, `u32` hyphenation ref, `u32` drop-cap ref |

**Values:**

- **Font style word:** 0x40 normal, 0x80 italic, 0x1000 bold, 0x2000 bold italic. Other values: leave the
  style unchanged.
- **Font size:** a `coord`, so in inches. Multiply by 72 for points.
- **Alignment:** 0 none, 1 left, 2 centre, 3 right, 4 full justify, 5 force justify.
- **Spacing**, when unit = 0:
  - Line spacing, space before and space after are shares of the character height, in millionths
    (1,000,000 = 100 %).
  - Character spacing is a share of a space's width, in millionths (0 = normal).
  - Word spacing is a share of a space's width, in millionths (1,000,000 = normal; negative means
    normal).
- **Spacing**, when unit = 1 (v14+): line spacing, space before and space after are **lengths** in
  1/254000 inch (points = value / 254000 · 72). libcdr only uses the paragraph spacings when unit ≤ 1,
  line > 0, before ≥ 0 and after ≥ 0.
- **Inheritance:** a style's effective value comes from its own field if set, otherwise from its parent
  chain. Walk from the root ancestor down to the style, letting each level override. Stop on a cycle.
- An object's text style (argument 0xC8) gives the paragraph's default character style. Its fill and
  outline are also the text's colour and character outline unless the run overrides them.

### 9.4 Text body (`txsm`), versions 7 to 15

| Step | Field |
|---|---|
| 1 | `u32` frame flag (meaning unclear) |
| 2 | skip 32; v15: skip 1 more |
| 3 | **v7 only:** `u32` on-path; if it is 1, skip 32 and mark the text as **fitted to a path** |
| 4 | `u32` frame count F |
| 5 | F × frame (below) |
| 6 | `u32` paragraph count P |
| 7 | P × paragraph (below) |

**Frame:**

| Field | |
|---|---|
| `u32` frame id | the text's id; it matches the `spnd` value of the text object |
| 48 bytes | presumably 6 × `f64` (a matrix) |
| v8+: `u32` on-path | if 1: fitted. Then skip 4; v13+: skip 8 more (orientation, unknown); then skip 28 (offset, distance, mirror flags, unknowns); v15+: skip 8 more. If 0 and v15+: skip 8. |
| when the frame flag is 0 | skip 40 (v15+), 36 (v14), 34 (v9 – v13), 32 (v8), 36 (v7) |
| when the frame flag is nonzero and v15+ | skip 4 |

If there are several frames, the last frame id is used for the whole text.

**Paragraph:**

| Field | |
|---|---|
| `u32` style id | a `stlt` style: the paragraph's base style |
| skip 1; plus skip 1 if v13+ and the frame flag is nonzero | |
| `u32` run style count S | |
| S × run style | below |
| `u32` character count C | |
| C × descriptor | `u64` (v12+) or `u32`. Bits 16 – 23, masked with 0xFE, give 2 × the run style index. Bit 0 set means a UTF-16 character. |
| v12+: `u32` byte count B; before v12, B = C | |
| B bytes of text | |
| 1 zero byte | |
| if fitted | C × 24 bytes: `s32` x shift, `s32` y shift (both 1/100 em, y up), `s32` rotation (1/1,000,000 degree, counter-clockwise), 12 unknown bytes |

**Run style:** `u16` character count; `u8` flags A; v8+: `u8` flags B. Then the fields present according
to the flags, in this order:

| Flag | Field |
|---|---|
| A & 0x01 | `u16` font id, `u16` charset (0 = use the font's) |
| A & 0x02 | `u32` font style (low 16 bits; see the style word) |
| A & 0x04 | `coord` font size |
| A & 0x08 | `s32` character rotation (1/1,000,000 degree, counter-clockwise) |
| A & 0x10 | `s32` x shift (1/100 em) |
| A & 0x20 | `s32` y shift (1/100 em, up) |
| A & 0x40 | `u32` fill id (text colour, a `fild` id); v13+: then skip 48 |
| A & 0x80 | `u32` outline id (character outline) |
| B & 0x08 | encoding: v13+: `u32` n, then n × 2 bytes (UTF-16 name); before v13: skip 4 |
| B & 0x20 | `u8` x. If x is 0, that is all. Otherwise the field is a `u32` fill id starting at x's byte; v15+: skip 48 more. |

A run style overrides only the fields it has. Everything else comes from the paragraph's `stlt` style and
its parents.

**Fitted text (text on a path):** libcdr does not use the path itself. It places each character with the
per-character shift and rotation that follow the text, relative to the text's origin with left alignment.
These values come from CorelDRAW's own layout of the text along the path.

### 9.5 Text body, X6 and later (version ≥ 1600)

| Step | Field |
|---|---|
| 1 | `u32` frame flag, skip 37 |
| 2 | `u32` frame count; each frame: `u32` frame id, 48 bytes, `u32` on-path (1 → fitted, skip 48; otherwise skip 8); if the frame flag is 0: skip 16, `u32` n, skip n bytes (v17+) or n × 2 bytes (v16) |
| 3 | `u32` paragraph count; each paragraph: |
| 3a | `u32` style id; skip 1; plus skip 1 if the frame flag is nonzero |
| 3b | `u32` n, then the paragraph's **default style string**: n × 2 bytes UTF-16LE (v16) or n bytes UTF-8 (v17+), JSON |
| 3c | `u32` run count; each run: skip 2, `u16` flag1, `u16` flag2; if flag2 & 0x04: `u32` m, skip m × 2 bytes (an encoding name); if flag1 ≠ 0 or flag2 & 0x04: `u32` n, then a JSON style string (sizes as in 3b) that overrides the default for that run |
| 3d | `u32` character count, × 8-byte descriptors (as in §9.4), `u32` byte count, the text bytes, 1 zero byte, then the fitted positions if fitted |

**JSON style keys** used by libcdr (unknown keys can be ignored):

| Key | Meaning |
|---|---|
| `character.latin.font` | font name (may end in a charset suffix, see §9.1) |
| `character.latin.charset` | charset number |
| `character.latin.size` | size in 1/254000 inch |
| `character.latin.weight` | 64 normal; bit 0x1000 (4096) bold |
| `character.latin.italic` | nonzero = italic |
| `character.h_shift`, `character.v_shift` | shift in 1/100 em |
| `character.outline.type`, `.width`, `.color` | character outline: shown only when the type is present and the width is nonzero; width in 1/254000 inch; colour string §7.6 |
| `character.fill.type`, `.primaryColor`, `.secondaryColor` | text fill: type as in §5.1; colours as strings (libcdr wrongly reads `primaryColor` for both) |
| `paragraph.justify` | alignment as in §9.3 |

There are presumably keys for non-Latin script fonts (East Asian, complex scripts) beside `latin`; they
were not studied.

### 9.6 Linking and placing text

- A text object (type 0x04 or 0x06) has a `spnd` record in its `obj` list. Its value equals the
  `txsm` frame id, and all paragraphs with that id form the text, in order.
- **Paragraph text:** the frame spans (0,0)–(width, −height) in object space (§4.7). Map three corners
  through the object matrix to get the frame's position, size and rotation. Lines flow from the top of
  the frame.
- **Artistic text:** the origin of the object matrix is the first baseline at the alignment point (left,
  centre or right end, by the paragraph alignment). The rotation is the angle of the matrix's x axis. If
  the matrix scales x and y differently, keep the font size times the y scale and stretch the glyphs
  horizontally by sx/sy. If the matrix mirrors, draw the glyphs unmirrored at mirrored positions (and
  negate the y shifts).
- **Line height:** spacing share × font size, or points when the unit is 1. A line break run uses the
  paragraph's base font size, not the break character's own size. That is how CorelDRAW sizes empty
  lines.
- **Character outline:** shown when the outline is drawn (flags not 0x01, and 0x02 or 0x04 set). Its
  width is width × stretch, times max(sx, sy) when "scale with object" is set.
- **Known gaps:** kerning (not found in the records), tabs, bullets, drop caps, columns, vertical and
  right-to-left text, hyphenation, linked frames and overflow.
