# GF check table

Every command and check of a GF file and what Egami does with it, with the section of D. R. Fuchs's `gftype.web` (GFtype) it
comes from. Each section number here is cited by at least one test (`// gftype.web:` above it); `TexCheckTableTests` checks
that. The reader is `TexBitmapFont` in `src/Egami.Fonts/TeX`. "Warning" is a `Font.BadGf` diagnostic, an exception with
`Strict`; "refuse" throws `CorruptDataException`.

| Field or rule | Section | What Egami does |
| --- | --- | --- |
| pre, id byte 131, comment | 13, 14, 68 | `Comment` |
| paint, boc, boc1, eoc, skip, new_row, xxx, yyy, no_op | 15, 69, 70 | `TryGetGlyph`, `Specials` |
| post: the pointer, design size, check sum, resolution, bounds | 17, 61, 64 | `DesignSize`, `Checksum`, `HorizontalPixelsPerPoint`; wrong pointer or bounds that do not hold: warning |
| char_loc and char_loc0: residue, escapement, width, pointer | 18, 65 | `Width`, `EscapementX`, `EscapementY`; a wrong, double or missing locator: warning |
| post_post: pointer, id byte, four or more 223s | 19, 64 | Warning |
| Codes that share a residue modulo 256 point back to each other | 46, 47, 71 | Warning for a wrong back pointer |
| Only a character, the postamble, specials and no-ops between characters | 49, 52 | Else refused |
| Painting: black and white runs, rows, columns | 56, 57, 59, 60 | The mask is the box of the black pixels |
| The stated box holds what is painted | 72 | Warning |
| A character with no black pixel | 15, 71 | `CreateMask` returns null |

Egami also refuses a character whose pixels run past 32 bits. A later character with the same code replaces the earlier one.
