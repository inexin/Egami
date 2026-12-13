# DVI check table

Every DVI command and its operands, with the section of D. E. Knuth's `tex.web` ("Device-independent file format", sections
583 to 591) it comes from. Each section number here is cited by at least one test (`// tex.web:` above it);
`TexCheckTableTests` checks that. The reader is `DviCommandReader` in `src/Egami.Fonts/TeX`; it decodes single commands and
leaves the page's state and the order of commands to its caller. The same description opens
`dvitype.web`; the reader was checked against it too, and its commands compared with DVItype's over files from TeX.

| Command or rule | Section | What Egami does |
| --- | --- | --- |
| Commands are an opcode and big-endian operands | 584, 585 | `TryRead`; nothing is allocated |
| set_char_0 to set_char_127, set1 to set4, put1 to put4 | 585, 586 | `SetCharacter`, `PutCharacter`; `Value` is the code |
| set_rule, put_rule: a[4], b[4] | 585 | `Height`, `Width` |
| nop, bop (c0 to c9, p), eop, push, pop | 585 | `GetCount`, `Target` |
| right1 to 4, w0 to w4, x0 to x4, down1 to 4, y0 to y4, z0 to z4 | 585 | `Value`, `HasDistance` |
| fnt_num_0 to fnt_num_63, fnt1 to fnt4 | 585 | `SelectFont` |
| xxx1 to xxx4: k, then k bytes | 585 | `Data`; a length past the end is refused |
| Numbers: four bytes and distances are signed, other shorter numbers are not | 585 | `Value` |
| Opcodes 250 to 255 are undefined | 585 | `Undefined`, one byte; the caller decides |
| fnt_def1 to fnt_def4: k, c, s, d, a, l, the area and name | 585, 588 | `Value`, `Checksum`, `Scale`, `DesignSize`, `AreaLength`, `Data` |
| pre: i, num, den, mag, k, comment | 587 | `Identification`, `Numerator`, `Denominator`, `Magnification`, `Data` |
| Rules line up with characters | 589 | A rule for the caller that draws; nothing to decode |
| post: p, num, den, mag, l, u, s, t | 590 | `Target`, `MaxPageHeight`, `MaxPageWidth`, `MaxStackDepth`, `PageCount` |
| post_post: q, i, four or more bytes of 223 | 591 | `Target`, `Identification`; the 223s are the command's `Data` |
