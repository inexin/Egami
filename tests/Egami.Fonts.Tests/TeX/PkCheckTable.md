# PK check table

Every field and check of a PK file and what Egami does with it, with the section of T. G. Rokicki's `pktype.web` (PKtype) it
comes from. Each section number here is cited by at least one test (`// pktype.web:` above it); `TexCheckTableTests` checks
that. The reader is `TexBitmapFont` in `src/Egami.Fonts/TeX`. "Warning" is a `Font.BadPk` diagnostic, an exception with
`Strict`; "refuse" throws `CorruptDataException`.

| Field or rule | Section | What Egami does |
| --- | --- | --- |
| Commands pk_xxx1 to 4, pk_yyy, pk_post, pk_no_op, pk_pre | 16, 17 | `Specials`; other bytes above 245 are refused |
| pre, id byte 89, comment, design size, check sum, pixels per point | 16, 38 | `Comment`, `DesignSize`, `Checksum`, `HorizontalPixelsPerPoint` |
| A character's flag byte: dyn_f, first colour, preamble form | 18, 19, 25 | `TryGetGlyph` |
| Packed numbers: one, two and many nybbles | 20, 21, 22, 23 | Run lengths; more than seven leading zeros is refused |
| Repeat counts (14 and 15) | 20, 23 | A second one in a row, or more rows than the height, is refused |
| dyn_f 14: a bit map with no padding between rows | 24, 49 | The packet must have the length the size needs, else refused |
| Short, extended short and long preambles | 25, 40, 42, 43, 44 | `Width`, `EscapementX`, `EscapementY`, `MaskWidth`, `MaskHeight`, `XOffset`, `YOffset` |
| Run lengths fill the character and end with the packet | 45, 48, 50 | Else refused, at load; `CreateMask` draws |
| Specials and no-ops between characters | 52 | Kept in order |
| Nothing but no-ops after the postamble | 16, 55 | Warning; a file without a postamble too |

Egami also refuses a negative size, a blank character with raster data and a packet past the file's end. A later
character with the same code replaces the earlier one.
