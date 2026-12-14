# Type 1 check table

Every part of a Type 1 font program that Egami reads, and what it does with it, with the section of the Adobe Type 1 Font
Format (version 1.1) it comes from. Each section number here is cited by at least one test (`// type1:` above it);
`Type1CheckTableTests` checks that. The reader is `Type1Font` in `src/Egami.Fonts/Type1`. "Warning" is a `Font.BadType1`
diagnostic (an exception with `Strict`); "refuse" throws.

| Field or rule | Section | What Egami does |
| --- | --- | --- |
| The first comment (%!FontType1 or %!PS-AdobeFont) | 2.3 | `FontLoader.Probe`; a PFB file's first segment byte, 0x80 0x01, too |
| PFB segments (not in the specification; Adobe Technical Note #5040) | 2.3 | `JoinPfbSegments`; a cut segment gives what there is |
| /FontInfo: FullName, FamilyName, Weight, ItalicAngle, isFixedPitch | 2.2, 2.3 | Properties, the CFF Top DICT and the face's names and style; Notice and underline entries are not read |
| /FontName | 2.2, 2.3 | `FontName`; the face's PostScript name |
| /FontType | 2.2, 2.3 | Another type than 1 is refused |
| /FontMatrix | 2.3 | `FontMatrix`; the face's units per em, and slant or uneven scale applied to outlines; unusable: warning, 1000 units |
| /FontBBox | 2.3, 3.1 | `FontBox` |
| /Encoding: StandardEncoding or "dup code /name put" | 2.2, 2.3 | `Encoding`, `BuiltInEncoding`; code PostScript other than the put entries is not run |
| /PaintType, /StrokeWidth, /UniqueID, /Metrics | 2.2 | Not read |
| eexec: key 55665, four bytes, binary or hexadecimal | 2.4, 7.2 | Decrypted |
| Charstring encryption: key 4330, /lenIV bytes | 7.1, 7.3 | Decrypted; lenIV -1 is taken as unencrypted |
| /Subrs and /CharStrings entries, RD, ND and NP under any names | 2.4 | Read; of two charstrings of a name the later counts |
| .notdef | 2.4 | Glyph 0; added empty, with a warning, when missing |
| Hint zones and other Private entries (BlueValues, StdHW, ForceBold and the like) | 5 | Not read: outlines are written without hints |
| Numbers: one, two and five bytes | 6.2 | Read |
| hsbw, sbw | 6.4 | `TryGetMetrics`, advance and outline origin; vertical widths are not kept |
| Path commands, closepath, endchar | 6.4 | Type 2 charstrings |
| hstem, vstem, hstem3, vstem3, dotsection | 6.4, 6.5, 8.2 | Dropped |
| div | 6.4 | Division; by zero gives zero |
| seac | 6.4 | Base and accent by StandardEncoding code, the accent moved by adx + the accented glyph's side bearing - asb; missing part: warning |
| callsubr, return: 10 deep | 6.4 | Run; deeper or a missing subroutine: warning |
| callothersubr, pop, setcurrentpoint | 6.4, 8.1 | OtherSubrs 0 to 3 as below; another entry's arguments come back with pop, first argument first |
| Hint replacement (OtherSubrs 3) | 8.1 | The subroutine number is popped and called; its hints are dropped |
| Flex (OtherSubrs 0 to 2, Subrs 0 to 2) | 8.3, 8.4 | Always the two curves, never the straight line |
| A damaged charstring (too few operands, unknown command, cut number, stack overflow) | 6.4 | Warning; the glyph keeps what it drew |
| Multiple master fonts (OtherSubrs 14 to 18) | 10.3 | Not supported: blends pass the first arguments through |
| Synthetic and hybrid fonts | 2.4 | Not supported beyond what reads as a plain font |

Limits: 65,535 glyphs and subroutines, 32 million charstring operators and numbers per font, 65,535 bytes per converted
glyph, 64 MiB of converted outlines, and `SafetyLimits.MaxTotalBytes` for the file. The operand stack holds 64 entries (the
format's holds 24).
