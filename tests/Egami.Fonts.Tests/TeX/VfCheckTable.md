# VF check table

Every field and check of a VF file and what Egami does with it, with the section of D. E. Knuth's `vftovp.web` (VFtoVP) it
comes from. Each section number here is cited by at least one test (`// vftovp.web:` above it); `TexCheckTableTests` checks
that. The reader is `VirtualFont` in `src/Egami.Fonts/TeX`. "Repair" is a `Font.BadVf` warning after which the data is changed
as VFtoVP changes it; "warning" leaves the data; "refuse" throws `CorruptDataException`. With `Strict`, both of the former throw.

| Field or rule | Section | What Egami does |
| --- | --- | --- |
| Opcodes: short_char0 to short_char241, long_char, fnt_def1 to 4, pre, post | 6, 7, 8, 9 | `Load` |
| pre, id byte 202, the comment's length, comment, check sum, design size | 31, 32 | `Comment`, `Checksum`, `DesignSize`; a wrong or short preamble is refused |
| The check sum and design size against the TFM file's | 32 | Warning |
| Font definitions come before packets; other opcodes above long_char | 33, 35 | Refuse |
| post, more 248s, nothing after, a length that is a multiple of four | 34 | Warning; a file without a postamble too |
| A local font's scale is not negative and below 16; area and name lengths | 35 | `Fonts`; refuse |
| The local TFM file's check sum and design size against the declaration | 37, 39, 40, 41 | With `localFonts`: warning, and the declaration takes the TFM file's |
| Numbers of one to four bytes; long packets carry signed four-byte codes | 45, 46 | `Fonts`, `CharacterCodes`; a later packet for a code replaces the earlier, with a warning |
| A packet's code is in the TFM file, its width agrees, it fits in the file | 46, 47 | With `metrics`: refuse, or warning for the width |
| The title, area and name are printable and balanced | 118, 119, 122 | Repair; the list leaves them out |
| The list: local fonts after the header | 121, 122, 132, 134 | `ToPropertyList` (internal), compared with VFtoVP's output |
| Characters of the TFM file without a packet | 124 | Repair |
| Opcodes a packet may not hold (bop, eop, fnt_def, pre, post, undefined) | 124 | Repair: the byte is dropped |
| A command cut off by the packet's end | 125 | Repair: the bytes there are, zeros first |
| push and pop balance | 126 | Repair: spare pops dropped, missing ones appended |
| set_rule, put_rule, moves, w, x, y, z | 126, 127 | Kept; listed as VFtoVP lists them |
| A rule or move of 16 design sizes or more | 120, 127 | Repair: it becomes zero |
| fnt_num and fnt name a declared font | 128 | Repair: the command is dropped |
| set and put name a code up to 255 that the local font has | 129 | Repair: the command is dropped; with no local TFM file the second test is not made |
| special: a length that is negative or past the end; text or hexadecimal | 130 | Repair; `SPECIAL` or `SPECIALHEX` |

Not taken over: VFtoVP stops at a stack 50 deep and at a file larger than its arrays; these are capacities, and the
`EgamiContext` limits take their place.
