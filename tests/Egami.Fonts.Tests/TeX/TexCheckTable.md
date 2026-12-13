# TFM check table

Every table and field of a TFM file, and every check, with the section of D. E. Knuth's `tftopl.web` (version 3.3) it comes
from. Each section number here is cited by at least one test (`// tftopl.web:` above it); `TexCheckTableTests` checks that.
The reader is `src/Egami.Fonts/TeX`. "Refused" means `CorruptDataException` whatever the options; "repaired" means a
`Font.BadTfm` warning, or an exception with `FontLoadOptions.Strict`.

## Layout and fields

| Field or table | Section | What Egami does |
| --- | --- | --- |
| Twelve sizes lf, lh, bc, ec, nw, nh, nd, ni, nl, nk, ne, np | 8 | Read big-endian |
| The ten arrays and their order | 9 | Offsets from the sizes (section 23) |
| header[0] check sum | 10 | `Checksum` |
| header[1] design size | 10 | `DesignSize` |
| header[2..11] coding scheme, 40 bytes BCPL | 10 | `CodingScheme` |
| header[12..16] family, 20 bytes BCPL | 10 | `FamilyName` |
| header[17] seven_bit_safe_flag and face | 10 | `SevenBitSafe`, `Face` |
| header[18..] | 10 | Kept, written to the property list (section 56) |
| char_info: width, height, depth, italic indexes, tag, remainder | 11 | `TryGetCharacter` |
| A character exists only with a nonzero width_index | 11 | `HasCharacter` |
| Tags no_tag, lig_tag, list_tag, ext_tag | 12 | Programs, `NextLarger`, `Extensible` |
| lig_kern: skip, next, op, remainder; kern steps; eight ligature kinds | 13 | `Shape` |
| Boundary character (first step, skip 255) and left boundary program (last step) | 13 | `BoundaryCharacter`, `Shape` |
| Restart (first step of a program with skip over 128) and stop commands | 13 | `Shape` |
| Extensible recipe top, mid, bot, rep | 14 | `TexExtensibleRecipe` |
| param: slant, space, stretch, shrink, x-height, quad, extra space; math symbol and extension parameters | 15 | Named properties, `GetParameter` |
| fix_word | 9 | `TexFixWord`, the 32 bits unchanged |

## Checks

| Check | Section | On failure | Test |
| --- | --- | --- | --- |
| First byte at most 127; two bytes present; length not zero and not short | 20 | Refused | `BadSizesAreRefused`, `EveryTruncationIsRefused` |
| Bytes past lf words are ignored | 20 | Ignored | `OnlyTheStatedLengthIsRead` |
| No size is negative | 21 | Refused | `BadSizesAreRefused` |
| lh at least 2 | 21 | Refused | `BadSizesAreRefused` |
| bc-1 ≤ ec ≤ 255 | 21 | Refused | `BadSizesAreRefused`, `AFontMayHaveNoCharacters`, `AllCodesMayBeUsed` |
| nw, nh, nd, ni not zero; ne at most 256 | 21 | Refused | `BadSizesAreRefused` |
| lf is the sum of the parts | 21 | Refused | `BadSizesAreRefused` |
| Design size not negative and at least 1 | 50, 51 | Repaired: 10 points | `ABadDesignSizeBecomesTenPoints` |
| String length below 40 and 20 | 52 | Repaired: cut to 1 | `ATooLongHeaderStringIsCut` |
| No parentheses or non-ASCII bytes in strings | 52 | Repaired: `/`, `?` | `HeaderStringsAreCleaned` |
| Math fonts told by "TEX MATH SY" and "TEX MATH EX", either case | 53 | `FontType` | `MathParametersAreRead` |
| 22 and 13 parameters in math fonts | 59 | Nothing: TFtoPL only remarks on it | `MathParametersAreRead` |
| Parameters but the slant below 16 | 60 | Repaired: zero | `OversizedNumbersBecomeZero` |
| width[0], height[0], depth[0], italic[0] zero | 62 | Reported; index 0 reads as zero | `ANonzeroFirstWidthIsReported` |
| Widths, heights, depths, italics and kerns below 16 | 62 | Repaired: zero | `OversizedNumbersBecomeZero` |
| A program starts inside the table, also after a restart | 67 | Repaired: the tag is removed | `AProgramStartingOutsideTheTableIsRemoved`, `ARestartOutsideTheTableRemovesTheProgram` |
| The left boundary's program starts inside the table | 69 | Repaired: removed | `ALeftBoundaryProgramOutsideTheTableIsRemoved` |
| No skip past the end | 70 | Repaired: stop | `ASkipPastTheEndStops` |
| A stop command's address is inside the table | 74 | Reported | `AStopCommandPastTheTableIsReported` |
| A kern step names a character or the boundary character; its index is below nk | 76 | Repaired: bc; zero | `ALigatureOfMissingCharactersUsesTheFirst`, `AKernPastTheKernsIsZero` |
| A ligature step names a character or the boundary, and produces a character | 77 | Repaired: bc | `ALigatureOfMissingCharactersUsesTheFirst` |
| Ligature code is one of 0, 1, 2, 3, 5, 6, 7, 11 | 77 | Repaired: 0 | `ANonstandardCodeIsAPlainLigature` |
| Width, height, depth and italic indexes inside their tables | 79, 80, 81, 82 | Reported; reads as zero | `AnIndexPastItsTableReadsAsZero` |
| A list's next character exists; no cycle | 84 | Repaired: the list ends there | `AListToAMissingCharacterIsCut`, `ACycleInAListIsCutAtItsLargestCode` |
| A recipe index is below ne | 85 | Repaired: the tag is removed | `ARecipeIndexPastTheRecipesIsDropped` |
| Recipe pieces exist, in unused recipes too; a missing rep is shown as the character | 86, 87 | Repaired: left out | `ARecipeOfMissingPiecesLosesThem` |
| No pair of characters ligates forever | 88, 89, 90, 91, 92, 93, 94 | Refused | `ALigatureLoopIsRefused`, `ALongChainOfPairsIsCheckedWithoutRecursion` |

## Property list

`TexFontMetrics.ToPropertyList` (internal) writes what `tftopl` writes, so that loading can be compared with it text for text.

| Part | Section | Test |
| --- | --- | --- |
| Parentheses, indentation; BCPL strings, octal, characters, face, fix_word decimals | 34, 35, 36, 38, 39, 40, 42, 43 | `TexPropertyListTests` |
| Header: family, face, extra words, scheme, design size, check sum, seven-bit flag | 48, 49, 51, 54, 55, 56, 57 | `TexPropertyListTests` |
| Parameter names | 58, 61 | `TexPropertyListTests` |
| Labels, comments for unused steps, SKIP and STOP | 71, 72, 73, 75 | `TexPropertyListTests` |
| Characters, ligature comments, VARCHAR | 78, 83, 86 | `TexPropertyListTests` |
| The closing comment of a bad file | 99 | `ABadDesignSizeBecomesTenPoints` |
