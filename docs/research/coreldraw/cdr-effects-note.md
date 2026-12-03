# CorelDRAW CDR and CMX: effects addendum (envelope, perspective, distortion, transparency, PowerClip)

> **Provenance.** Written 2026-12-03 by a research session from libcdr `master` as fetched on 2026-12-03
> from `github.com/LibreOffice/libcdr` (head commit `b5211a57af37dac59a04f6041822a07f4a7cf7d6`, committed
> 2026-11-23; the raw source files and a clone of the repository agree). libcdr is MPL 2.0 and was read for
> its behaviour only, together with the history of the few commits that touch these areas. This note
> contains no libcdr code. Its tables, prose and formulas are this session's own wording.
>
> Sections marked **[model]** are not from libcdr at all. They are this session's own proposal, built from
> general geometry (Coons patches, the projective square-to-quadrilateral map) and from the effect names and
> options that CorelDRAW shows in its user interface. They must be checked against CorelDRAW renderings or
> CorelDRAW's own PDF/SVG export before they are trusted.
>
> **Not reachable from this session:** the Document Foundation bug tracker (the proxy refused the host) and
> the libcdr test files in LibreOffice core (GitHub API access refused). No CDR or CMX sample files were
> available, so nothing here was checked on real files. On purpose, this session did not read sK1,
> UniConvertor, Inkscape, Lazarus fpvectorial, coralcraft, VectorCraft CDR pull requests or
> unfair-codec-cdr.
>
> Conventions (`coord`, `word`, version numbers, "skip n") are those of `cdr-cmx-format-note.md`.
> Section numbers like "CDR §3.3" refer to `cdr-format-note.md`; "CMX §6.3" to `cmx-format-note.md`.

## 0. Summary for the implementer

| Effect | What libcdr reads | What libcdr draws | What this note can give |
|---|---|---|---|
| Envelope | nothing | the object's stored geometry with only its affine matrices | storage unknown; a test plan (§1.3) and a mapping model **[model]** (§1.4) |
| Perspective | nothing | same as above | storage unknown; the exact projective map **[model]** (§2.2) |
| Distortion (push-pull, zipper, twister) | nothing (a layout sketch exists in disabled code) | same as above | a tentative field layout for `trfd` kind 0x10 (§3) |
| Uniform transparency | one `u16` from `loda` argument 0x1F40 | fill (and gradient stops) at that opacity; outline stays opaque | CDR §5.7, restated with libcdr's exact use in §4.1 |
| Fountain / pattern / texture transparency | nothing that is type-aware | whatever `u16` sits at the uniform-value position, as a flat opacity | §4.2: why this is wrong and what to look for |
| CMX transparency | glass lens, tint method 0 only | flat opacity | §4.4 |
| PowerClip | nothing | contents probably drawn unclipped (inference, §5) | `clpt` is **not** PowerClip; test plan (§5.3) |

The key fact for every geometric effect: **libcdr never changes geometry except through the affine
matrices of `trfd` kind 0x08.** Every `trfd` argument of any other kind is read past and dropped, and no
other record or `loda` argument carries effect data that libcdr uses. So libcdr's output of an enveloped,
perspective or distorted object is "the `loda` geometry (argument 0x1E) times the affine matrices". Whether
that output looks right depends entirely on whether CorelDRAW stores the geometry already warped, which
libcdr does not tell us (§1.3).

---

## 1. Envelope

### 1.1 What libcdr knows

- The four-character id **`envd`** appears in libcdr's table of chunk ids (it is in the list of ids the
  parser knows by name). Nothing reads it, and libcdr's source never says what it holds. The name suggests
  "envelope data". Where it sits in the tree (inside an object's `obj` list, in a document-level table, or
  inside a `lnkg` list) is not known.
- No `loda` argument type, `trfd` kind or flag is interpreted as an envelope. The libcdr history has no
  commit that touches envelopes.
- Because libcdr walks every `LIST` it meets (CDR §2.1), an `envd` record inside an object is simply
  skipped as an unknown record. An `envd` *list* would be descended into, and any `loda`/`trfd` inside it
  would be read as if they belonged to the enclosing object (see the warning in §1.3, step 4).

### 1.2 What libcdr does not know

- Whether the object's stored path is the warped result or the original.
- The envelope's control path, its mode (straight line, single arc, double arc, unconstrained), its mapping
  mode (horizontal, vertical, original, putty) and the "keep lines" option.
- How enveloped text (artistic or paragraph) is stored.
- Anything for CMX: the CMX command set (CMX §5) has **no** envelope, perspective or distortion command.
  A CMX writer therefore has to write such objects as plain `PolyCurve` geometry, already warped. This is an
  inference from the command list, not a statement in libcdr, but it means a CMX reader needs nothing
  special for these effects.

### 1.3 How to find the storage (test plan)

CorelDRAW lets the user remove an envelope later ("Clear Envelope"), so the original shape, or enough to
rebuild it, must be in the file. Two layouts are possible, and both may occur in different versions:

- **A. Warped geometry stored, envelope kept as side data.** The `loda` 0x1E geometry is the final curve
  (converted to a curve object, type 0x03 or 0x25, even for a rectangle or ellipse), and the original shape
  plus the envelope sit in extra records (`envd`, extra `trfd` arguments, or extra `loda` arguments). A
  libcdr-style reader that ignores the side data already draws the object correctly.
- **B. Original geometry stored, envelope applied at draw time.** The `loda` geometry is the original shape
  and a non-0x08 `trfd` argument (or `envd`) holds the envelope. A reader must apply it.

Procedure with CorelDRAW (one file per version family: 7–12, X3, X4/X5, X6+):

1. Draw a rectangle; save as file 1. Apply an envelope in each mode, with an obvious bulge; save as
   files 2a–2d. Apply each mapping mode; save as 3a–3d.
2. Dump each object's `loda` argument types (CDR §2.4) and object type, every `trfd` argument's kind and
   length, and every other record inside its `obj` list.
3. If the object type changed from 0x01 (rectangle) to a curve type and the curve's points follow the bulge,
   the file uses layout A. If it stayed 0x01 with the original corner points, it uses layout B.
4. If a second `loda`/`trfd` pair appears inside a nested list of the same object (the original shape kept
   for "clear envelope"), a libcdr-style tree walk draws it **as well**. Check for doubled objects.
5. Diff 2a–2d to find the mode field and the control-path encoding; diff 3a–3d to find the mapping-mode
   field. Compare the control path's points against the envelope handles shown on screen.

### 1.4 Mapping model **[model]**

Use this only for layout B, and verify it against CorelDRAW output.

**Frame.** Let the reference box be the object's bounding box `(x0, y0, w, h)` in the space where the
envelope's control points are given (to be confirmed: probably page space after the object's affine
matrices, because CorelDRAW draws the envelope handles around the on-screen selection box). For a point
`(x, y)` of the original geometry, let `u = (x − x0)/w` and `v = (y − y0)/h`, both in [0, 1].

**Envelope boundary.** Whatever the mode, the envelope is a closed path that splits into four sides at its
four corner nodes: bottom `B(s)` and top `T(s)` running left to right, left `L(t)` and right `R(t)` running
bottom to top, with `s, t` in [0, 1], and shared corners `C00 = B(0) = L(0)`, `C10 = B(1) = R(0)`,
`C01 = T(0) = L(1)`, `C11 = T(1) = R(1)`. The editing modes only restrict how the user may shape each side:

| Envelope mode | Shape of each side (as CorelDRAW's UI presents it) |
|---|---|
| Straight line | straight segments between the side's handles (corner, middle, corner) |
| Single arc | one smooth curve through the side's handles, bowing one way |
| Double arc | an S-shaped curve (two opposite bows) |
| Unconstrained | any Bézier path, any number of nodes |

For drawing, all four modes reduce to the four side curves. Parametrise each side so that `s` (or `t`) runs
evenly with the side's own curve parameter over its segments: segment k of n covers `[k/n, (k+1)/n]`.

**Putty (the general case): a bilinearly blended Coons patch.**

```
P(u, v) = (1 − v)·B(u) + v·T(u) + (1 − u)·L(v) + u·R(v)
          − [ (1 − u)(1 − v)·C00 + u(1 − v)·C10 + (1 − u)v·C01 + u·v·C11 ]
```

At the box edges this reproduces the envelope sides exactly, and with a rectangular envelope equal to the
box it is the identity.

**Original.** CorelDRAW's help describes it as mapping the box corners to the envelope corners and the
other envelope nodes "linearly along the box edges". Model: the same Coons patch, but each side is
re-parametrised piecewise linearly so that envelope node j on that side corresponds to the box-edge
position it had when the envelope was created (for the 8-handle modes: the middle handle at 0.5). With
evenly spaced nodes this equals Putty; the two differ only for unconstrained envelopes with uneven nodes.

**Horizontal.** CorelDRAW's help: the object is first fitted to the envelope's overall size, then
compressed horizontally to the envelope's shape. Model: compute the row's height from the top and bottom
sides at the point's own `u`, then place the point across the row between the left and right sides:

```
y' = (1 − v)·B_y(u) + v·T_y(u)
x' = L_x(t*) + u·(R_x(t**) − L_x(t*))      with t*, t** such that L_y(t*) = R_y(t**) = y'
```

(solve `t*` and `t**` by bisection on the monotone side curves; if a side is not monotone in y, fall back to
`t* = t** = v`). **Vertical** is the same with the roles of x and y, and of B/T and L/R, swapped.

**Applying it to curves.** A warp does not map Bézier control points to Bézier control points. Subdivide
each segment (adaptive: split until the mapped midpoint lies within, say, 0.01 device pixel of the mapped
chord, or flatten to a fixed tolerance), map the resulting points, then refit or emit lines. With **keep
lines** on, straight segments of the original keep only their two mapped end points (they stay straight).
Fills, outlines and text glyph outlines are warped the same way; outline width is not warped (to verify).

---

## 2. Perspective

### 2.1 Storage

libcdr reads nothing for perspective: no chunk id, `trfd` kind or argument type is linked to it, and no
commit mentions it. The test plan of §1.3 applies unchanged (files with one-point and two-point
perspective, with the vanishing points moved). Look in particular for either four corner points or one or
two vanishing points, stored as `coord` pairs or as `f64`s, in a non-0x08 `trfd` argument.

### 2.2 Mapping **[model]**

CorelDRAW's perspective moves the four corners of the object's box to four new points; one-point
perspective keeps one pair of opposite sides parallel, two-point does not. Either way the map is the
projective map from the unit square to the quadrilateral with corners `Q0` (image of `u,v = 0,0`), `Q1`
(1,0), `Q2` (1,1), `Q3` (0,1), with `u, v` as in §1.4:

```
Sx = x0 − x1 + x2 − x3          Sy = y0 − y1 + y2 − y3        (Qi = (xi, yi))
if Sx = Sy = 0 (parallelogram, affine):
    a = x1 − x0   b = x3 − x0   c = x0      d = y1 − y0   e = y3 − y0   f = y0   g = h = 0
else:
    dx1 = x1 − x2   dx2 = x3 − x2   dy1 = y1 − y2   dy2 = y3 − y2
    D = dx1·dy2 − dx2·dy1
    g = (Sx·dy2 − dx2·Sy) / D
    h = (dx1·Sy − Sx·dy1) / D
    a = x1 − x0 + g·x1   b = x3 − x0 + h·x3   c = x0
    d = y1 − y0 + g·y1   e = y3 − y0 + h·y3   f = y0
x' = (a·u + b·v + c) / (g·u + h·v + 1)
y' = (d·u + e·v + f) / (g·u + h·v + 1)
```

If the file stores vanishing points instead of corners, rebuild the corners: each pair of box sides that
converge meets at its vanishing point, so a corner is the intersection of the two lines through the
vanishing points and the neighbouring corners the user did not move. A projective map sends lines to lines,
so straight segments may be mapped by their end points only; Bézier segments must be subdivided (the exact
image of a cubic is a rational cubic, which a non-rational path cannot hold).

---

## 3. Distortion (`trfd` argument kind 0x10)

### 3.1 What libcdr has

libcdr's `trfd` reader recognises kind 0x10 but its handling is compiled out. The disabled part, written in
March 2012 (first under kind 0x0A, renumbered to 0x10 the next day), describes the following layout. It has never been
enabled, so it is a sketch, not a verified format. The option names match the zipper options of
CorelDRAW's Distort tool (smooth, random, local), so kind 0x10 is most likely **interactive distortion**,
not envelope or perspective.

Layout of a kind-0x10 argument, starting right after the `u16` kind (and after the 8-byte prefix that every
`trfd` argument has from v13 on, CDR §3.3):

| Offset | Size | Field (tentative) |
|---|---|---|
| 0 | 6 | skip (the same 6 bytes as kind 0x08 has before its matrix) |
| 6 | `u16` | distortion type (values unknown; presumably push-pull, zipper, twister) |
| 8 | `coord` | centre x (in the 2012 sketch: `s32`/254000 inch, i.e. 32-bit precision) |
| 12 | `coord` | centre y |
| 16 | `u32` | flags: 0x01 smooth, 0x02 random, 0x04 local (zipper options); 0 = none |
| 20 | `u32` | option 1 (presumably amplitude) |
| 24 | `u32` | option 2 (presumably frequency) |

- The sketch does not handle versions below 6 (16-bit precision) or twister rotation units.
- No math is given anywhere in libcdr. The distortion formulas are CorelDRAW-internal and are not modelled
  here; if layout A of §1.3 turns out to hold for distortions (warped curve stored), none is needed.
- Practical rule matching libcdr: skip kind-0x10 arguments, but keep applying the kind-0x08 arguments
  before and after them in stored order.

### 3.2 Other `trfd` kinds

Any kind other than 0x08 and 0x10 is skipped by libcdr without comment. Envelope and perspective may be
such kinds (§1.3 step 2 will show it). An implementation should log unknown kinds with their lengths
(the next argument offset minus this one) so that sample files reveal them.

---

## 4. Transparency

### 4.1 Uniform transparency in CDR (restated precisely)

- Source: `loda` argument type 0x1F40 (CDR §2.4, §5.7). It is present only on objects that have a
  transparency. Layout as libcdr reads it: skip 10 bytes (versions below 13) or 14 bytes (v13+), then one
  `u16`; libcdr takes `value / 1000` as **opacity** (1000 = opaque). Its direction is still unconfirmed.
- libcdr applies it to the **fill only**: the fill area gets that opacity, and for linear gradients every
  stop gets the same stop opacity. The outline is drawn opaque. The value is reset to opaque after each
  object, so it never leaks to the next object or into a group's children (a transparency set on a group,
  if CorelDRAW stores one there, is lost).
- In CorelDRAW the transparency can also apply to the outline ("apply to fill, outline or all"); where that
  choice is stored is unknown (probably in the skipped bytes).

### 4.2 Fountain, pattern and texture transparency in CDR

libcdr has **no** support for them, and it does not check which kind of transparency the 0x1F40 argument
holds: it always reads the `u16` at the fixed position. For a non-uniform transparency that position holds
some other field, so libcdr draws the object with an arbitrary flat opacity. An implementer should:

1. Find the transparency-type field in the skipped 10 or 14 bytes. **Hypothesis:** it is a `u16` type code
   numbered like the fill types of CDR §5.1 (1 uniform, 2 fountain, 7/8 two-colour pattern, 9 bitmap
   pattern, 10 vector pattern, 11 texture), possibly preceded by a `u32` id and, from v13 on, by the same
   8-byte prefix that `fild` has. Verify with sample files of each kind.
2. Treat only the uniform type as "value at the fixed offset". For a fountain transparency, expect the rest
   of the argument to follow the fountain-fill layout of CDR §5.3 (type, angle, edge pad, centre offsets,
   stops), with the stops' colours carrying grey levels or percentages that are the per-stop transparency
   (to be confirmed), or a reference to a `fild` record by id.
3. Until that is known, draw such objects with no transparency rather than libcdr's arbitrary value.

Related places that may hold transparency and that libcdr discards:

- **Fountain stops, v13+:** each stop carries 5 extra bytes (X3, X4) or 26 extra bytes (X5+) that libcdr
  skips (CDR §5.3). Per-stop opacity is one candidate.
- **X6+ colour strings** (CDR §7.6): the last number is an opacity percentage. libcdr parses it and then
  throws it away for text fills and outlines. Using it (as `value / 100`) is a low-risk improvement.

### 4.3 Merge modes and lenses in CDR

Not read by libcdr at all (no field, no chunk id). Unknown.

### 4.4 Transparency in CMX

CMX expresses transparency as a **glass lens** in the rendering attributes (CMX §6.3). libcdr uses it only
when the tint method is 0 and then treats `uniform rate / 1000` as a flat opacity, exactly like CDR. Other
tint methods are ignored; given that the glass record also has a **range procedure reference**, a fountain
transparency is most likely the glass lens with a non-zero tint method whose fountain ramp is defined by the
referenced procedure (CMX `BeginProcedure` sections, which libcdr does not parse). Unverified.

---

## 5. PowerClip

### 5.1 What libcdr has

Nothing. There is no PowerClip handling and no chunk id for it. Two things that look related are not:

- **`clpt` lists** are handled exactly like `vect` lists: they hold the drawing of a full-colour (vector)
  pattern tile (CDR §5.6). The name probably means "clipart" or "clip tile"; it is not a clipping container.
- **Bitmap self-clipping** (added to libcdr in October 2026): a bitmap object whose `loda` also carries a curve (a
  bitmap cropped with the shape tool, or the tile of an imported PDF) is shown only inside that curve. This
  is the bitmap's own outline (CDR §8.3), not a PowerClip.

### 5.2 What libcdr therefore draws

libcdr's tree walk descends into every `LIST` and draws every `obj` list it finds under a page and layer
(except in skipped layers). If CorelDRAW stores the clipped contents as `obj` lists nested inside the
container object or next to it, libcdr draws them **unclipped**, and the container is drawn as an ordinary
shape. This follows from the walk; it was not observed on a file.

### 5.3 How to find the storage (test plan)

1. Save a filled rectangle (container) and an ellipse that sticks out of it; save again after
   PowerClipping the ellipse into the rectangle; save a third time with "lock contents" toggled.
2. Diff the trees: look for a new list type around the ellipse's `obj` list, a nested `obj` inside the
   rectangle's `obj`, new `loda` argument types on the rectangle, or new `flgs` bits.
3. Rendering rule to aim for: draw the container's fill, then its contents clipped to the container's path
   (after the container's matrices), then the container's outline on top. Contents are in page space with
   their own matrices; nested PowerClips clip by the intersection of all ancestors' paths.
4. In CMX, look at the "container" part of the rendering attributes (bit 0x10, CMX §6.4) and the clipping
   commands 88 (add clipping region), 89 (remove last region) and 90 (clear clipping) (CMX §5); libcdr reads
   none of them. Only the tag numbers of command 88 are known (1 region, 2 clip-mode recovery); the
   field layouts are unknown.

---

## 6. Uncertainties, in order of impact

1. **Layout A or B (§1.3)** for envelope, perspective and distortion: this decides whether any warp code is
   needed. If A holds (likely for CMX, unknown for CDR), a reader that ignores effect data is correct. If a
   copy of the original shape is also stored as a nested object, it must be suppressed.
2. Where envelope and perspective parameters live (`envd`, a `trfd` kind, or `loda` arguments) and in which
   space their points are given.
3. The exact formulas CorelDRAW uses for the four envelope mapping modes; §1.4 is a model only.
4. The transparency-type field in `loda` argument 0x1F40, the fountain-transparency layout, the direction
   of the value, and the "apply to outline" choice.
5. The PowerClip container and contents layout in CDR and CMX.
6. The kind-0x10 distortion layout is an unused 2012 sketch; field meanings past the flags are guesses.
