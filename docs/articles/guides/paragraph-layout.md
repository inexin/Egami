# Paragraph layout

Egami.Fonts lays out paragraphs in the `Egami.Fonts.Layout` namespace: it finds where lines may break (UAX #14), turns styled
text into shaped runs with the shaper from [Unicode text and shaping](unicode-text.md), and builds lines at a width, with
alignment and justification, line height, spacing, tabs, max lines and ellipsis, inline placeholders, vertical lines,
decorations and shadows, and carets and selection for editors. The result is plain geometry (lines of `GlyphRun`s and
decoration shapes), so Egami.Drawing's canvas, a PDF canvas and SVG draw it the same way.

## Line breaking

`LineBreaks.Enumerate` walks a text's break opportunities through a `LineBreakEnumerator` that allocates nothing. Each
`LineBreak` gives the index the next line would start at, whether the line must end there (after a newline, CR LF, NEL, VT,
FF, U+2028 or U+2029) and whether the break follows a soft hyphen (U+00AD), which shows a hyphen when a line ends there. The
last break is always at the end of the text.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#line-breaks)]

The rules are Unicode's line breaking algorithm (UAX #14) from Egami's own Unicode 17.0 tables, with each character's
`LineBreakClass` from `UnicodeData.GetLineBreakClass`. `LineBreakOptions` adds CSS Text 3's switches:

- `WordBreak.BreakAll` lets letters and digits of any script break like ideographs; `WordBreak.KeepAll` keeps ideographs,
  kana and Hangul together like the letters of a word, for Korean text with spaces.
- `LineBreakStrictness` sets how Chinese and Japanese text breaks. `Auto` is CSS's default and the same as `Normal`: a line may
  start with a small kana, and in Chinese and Japanese (`Language` "zh" or "ja") with the hyphens U+2010, U+2013, U+301C and
  U+30A0. `Loose` also lets iteration marks, centred punctuation, wide prefixes and suffixes and inseparable characters
  break in Chinese and Japanese. `Strict` is UAX #14's own rules, which pass Unicode's LineBreakTest.txt in full. `Anywhere`
  breaks between any two grapheme clusters.
- `OverflowWrap` says whether a piece too wide for its line may break between grapheme clusters; line filling uses it.
- `NoBreakBefore` and `NoBreakAfter` replace those rules for East Asian wide, fullwidth and halfwidth characters with lists
  of your own, as Japanese kinsoku shori and word processors set them: a character in `NoBreakBefore` never starts a line and
  one in `NoBreakAfter` never ends one, and a wide character the list leaves out breaks like an ideograph. An empty list
  turns the rule off. Other characters keep Unicode's rules.

Thai, Lao, Khmer and Myanmar leave no spaces between words, so inside a run of their letters a line also breaks where a word
dictionary finds a word end, as browsers break them (see Word dictionaries below). An object replacement character (U+FFFC,
as placeholders use) breaks before and after.

### Word dictionaries

Egami.Fonts ships ICU's word lists for Thai, Lao, Khmer and Myanmar, the ones browsers break these scripts with, as
`WordDictionaries.BuiltIn`: a `WordDictionary` per `Script`, each loaded the first time a lookup asks for it. A dictionary
answers `Contains` for a word, spelled exactly; `WordDictionary.FromWords` makes one from your own words, `WithWords` adds
names and terms to a copy, and `Load` reads a UTF-8 list with one word per line (lines starting with `#` are comments) or the
compiled `.edict` form `Save` writes. That form holds a word graph of at most 16 MiB: `Save` throws
`InvalidOperationException` for a larger dictionary, which still works in memory.
`new WordDictionaries(WordDictionaries.BuiltIn)` copies the set to add a script Egami ships no list for, such as Tai Tham, or
to replace one; `WordDictionaries.None` is the empty set.

Line breaking uses the built-in set unless `LineBreakOptions.Dictionaries` names another, and `WordDictionaries.None` turns
dictionary breaks off. Inside each run of one script's complex-context (line breaking class SA) letters the segmenter matches
words as ICU's dictionary break engines do: it prefers the word that two more words follow, lets letters no word fits run on
to where the next word can begin, keeps combining marks and the repetition and abbreviation marks (ๆ, ฯ, ໆ, ຯ) with the word
before them, and never breaks inside a grapheme cluster. UAX #14 still decides at the run's edges, and `WordBreak.BreakAll`
breaks between any two letters without a dictionary. Chromium breaks Lao and Khmer with older, smaller lists than ICU's
current ones, so it splits some compounds Egami keeps whole. `GetWordBoundary` and the `CaretMove.NextWord` and
`PreviousWord` moves use the paragraph's dictionaries too, so a double-click selects one Thai word.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#word-dictionaries)]

### Hyphenation points

A `Hyphenator` finds where a word may break with a hyphen, by Liang's pattern algorithm as TeX, LibreOffice and browsers use
it. `Hyphenator.Load` (with a `HyphenationFormat`, or `Auto` to tell it from the data) reads hyph-utf8's `hyph-xx.tex` files
(with the minimums from their `hyphenmins` header), plain `.pat.txt` pattern lists, LibreOffice's `hyph_xx_YY.dic` files
(their spelling-change rules are not supported yet and throw `NotSupportedException`) and Egami's compiled `.ehyp` form,
which `Save` writes and which loads in under a millisecond (Norwegian's patterns compile to about 140 KB).
`Hyphenator.FromPatterns` takes patterns and `hy-phen-ate` exceptions as text, and `WithExceptions` adds more.

`GetPoints` writes UTF-16 offsets, ascending, and allocates nothing for ordinary words. Exceptions win over the patterns;
no break leaves fewer than `MinBefore` characters before it or `MinAfter` after it, and none falls inside a surrogate pair or
before a combining mark.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#hyphenation)]

### Automatic hyphens

`ParagraphStyle.Hyphens` is CSS's `hyphens`: `Manual` (the default) breaks words only at soft hyphens (U+00AD), `None` not
even there, and `Auto` also where a dictionary allows. `ParagraphStyle.Hyphenation` gives `Auto` its `HyphenationDictionaries`
(hyphenators by BCP 47 tag, falling back a subtag at a time) and limits; each run's `TextStyle.Language` picks the dictionary,
and text in a language without one is not hyphenated, as CSS requires. `HyphenationDictionaries.BuiltIn` holds the 35
languages Egami.Fonts ships (see [Hyphenation languages](#hyphenation-languages)).

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#auto-hyphens)]

Greedy filling looks up only the word that crosses each line's end, as browsers do, and takes its last point at which the line
with its hyphen still fits. `HyphenationOptions` holds the limits word processors and CSS share:

- `MinWordLength` (5 by default) leaves shorter words whole; `MinBefore` and `MinAfter` override the dictionary's minimums.
- `MaxConsecutiveLines` stops automatic hyphens after that many lines in a row ending with a hyphen (soft hyphens count).
- `Zone` hyphenates a word only when the line without it would leave more than that much space; Word applies its zone to
  justified lines too, and so does Egami. A word that does not fit on a line of its own is hyphenated whatever the zone.
- `HyphenateCapitalized = false` leaves words in capitals whole, as Word's "Hyphenate words in CAPS" switched off.

Words next to a digit or a hyphen, and pieces that have a soft hyphen, keep the breaks they have. A break inside a glyph cluster,
such as a ligature, shapes both pieces again. The hyphen drawn is `ParagraphStyle.Hyphen`, and `Canvas.DrawTextLayout` marks
it with an empty ActualText, so text copied from a PDF reads the word whole. Optimal filling (below) looks up every word once
and weighs each point against the others; balanced filling breaks only where the text allows.

### Hyphenation languages

`HyphenationDictionaries.BuiltIn` is compiled from the hyph-utf8 package's patterns: the languages whose pattern files grant a
permissive licence, under MIT where a file offers several (THIRD-PARTY-NOTICES.md lists each notice). Each loads the first time
a lookup needs it, in well under a millisecond, and the 35 add 1.3 MB to Egami.Fonts. Besides the subtag fallback (`nb-NO`
finds `nb`), `en` finds en-US, `de` de-1996, `no` nb, `el` el-monoton and `mn` mn-Cyrl.

| Language | Tags | Licence taken |
| --- | --- | --- |
| English (US) | en-US, en | Permissive notice (Kuiken) |
| English (UK) | en-GB | MIT |
| German, reformed spelling | de-1996, de | MIT |
| German, traditional spelling | de-1901 | MIT |
| Swiss German, traditional spelling | de-CH-1901 | MIT |
| French | fr | MIT |
| Norwegian Bokmål, Nynorsk | nb, no; nn | Permissive notice (Kleveland, Selberg, Hufthammer) |
| Danish | da | MIT (or LPPL) |
| Spanish | es | MIT |
| Portuguese | pt | BSD 3-clause |
| Galician | gl | Unlicense |
| Italian | it | MIT (or LPPL) |
| Dutch | nl | MIT |
| Basque | eu | Permissive notice |
| Latin | la | MIT |
| Irish | ga | MIT (or GPL) |
| Welsh | cy | MIT (or LPPL) |
| Polish | pl | MIT |
| Slovak | sk | MIT |
| Slovenian | sl | MIT (or LPPL) |
| Croatian | hr | Permissive notice (or LPPL) |
| Bulgarian | bg | Permissive notice |
| Ukrainian | uk | MIT (or LPPL) |
| Belarusian | be | MIT |
| Estonian | et | MIT |
| Lithuanian | lt | MIT |
| Albanian | sq | MIT |
| Greek, monotonic | el-monoton, el | MIT (or LPPL) |
| Afrikaans | af | MIT |
| Georgian | ka | MIT |
| Hindi | hi | MIT |
| Bengali | bn | MIT |
| Tamil | ta | MIT |
| Mongolian, Cyrillic | mn-Cyrl, mn | MIT (or LPPL) |

Other hyph-utf8 languages are not built in because their licences don't allow it in an MIT package. Load them from your
own copy of the pattern file, as the sample below does:

| Languages | Tags | Licence |
| --- | --- | --- |
| Swedish, Russian, Catalan, Icelandic, Turkish, Thai, Serbo-Croatian (Latin and Cyrillic) | sv, ru, ca, is, tr, th, sh-Latn, sh-Cyrl | LPPL only |
| Hungarian, Latvian, Czech, Serbian (Cyrillic), Armenian | hu, lv, cs, sr-Cyrl, hy | Copyleft (GPL, LGPL or MPL) |
| Finnish, Romanian | fi, ro | Notices of their own, not cleared for shipping |

`BuiltIn` is shared and read-only; `new HyphenationDictionaries(HyphenationDictionaries.BuiltIn)` copies it, sharing its
hyphenators, so you can add to it or replace a language with your own patterns. `Hyphenator.Load` reads hyph-utf8 `.tex`
files, LibreOffice `hyph_xx_YY.dic` files and compiled `.ehyp` files; compile a large `.tex` file once with `Save` to load it
faster.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#built-in-hyphenation)]

## Rich text and paragraphs

A `RichText` is a string with `StyleSpan`s over it (start and length in UTF-16 units, never overlapping) and a `Placeholder`
for each object replacement character (U+FFFC). `RichTextBuilder` builds one: `Push` a `TextStyle`, `Append` text,
`AddPlaceholder` for an inline box, `Pop` back. Pushed styles nest, and the result has one flat span per stretch of equal style.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#rich-text)]

Every `TextStyle` field is optional. An unset field takes the enclosing builder style's, then the `ParagraphStyle`'s
`DefaultStyle`, then Egami's default (16 units, black, normal line height):

- Fonts: `FontFamilies` in order of preference (later families and the paragraph's `Fallback` cover what the first lacks,
  per grapheme cluster), `Size`, `FontStyle`, `Variations`, `Language` and OpenType `Features`
  (a span's features add to those of the styles around it).
- Paint: `Color` (an `Rgba8`), or a `Paint`, which is any `ITextPaint`; Egami.Drawing's `Paint` is one, so gradients and image
  paints reach text. `Background` or `BackgroundPaint` fill behind the text, `Decoration` adds a `TextDecoration` (its
  `TextDecorationLines`, `TextDecorationStyle` and `TextDecorationSkipInk`), and `Shadows` a list of `TextShadow`s.
- Spacing: `LetterSpacing` after each grapheme cluster (which turns optional ligatures off), `WordSpacing`, a `LineHeight`
  (`Normal`, a `Multiple` of the font size or an `Absolute` height, by its `LineHeightKind`) and a `BaselineShift`.

A `Placeholder` has a width, a height and a `PlaceholderAlignment`: on the baseline at a given offset, above or below it, or at
the line box's top, bottom or middle. Bidi, line breaking and indexes treat it as one character.

`ParagraphStyle` holds the rest: the `DefaultStyle`, the paragraph `Direction`, `TextAlign`, `TextAlignLast` and `TextJustify`,
the `LineBreakOptions` in `LineBreaking`, `LineFill` (greedy or balanced), the `Hyphen` and `Ellipsis` strings, `MaxLines` and
`MaxHeight`, a `Strut`, a `LineHeightStep`, `TrimEdges`, `TabSize` or `TabStop`s with their `TabAlignment`, the `WritingMode` and
`TextOrientation`, and the font `Fallback`.

`Paragraph.Create` prepares the text once: it resolves the styles, finds the bidi levels and break opportunities, splits the text
into runs where the bidi level, script, font or a shaping field changes, and shapes each run. Paint fields never split a run, so
a color change inside a ligature keeps the ligature. A paragraph is immutable and safe to share between threads.

## Laying out lines

`Paragraph.Layout` lays a paragraph out at a width and returns a `TextLayout`: its `Width` and `Height`, the `LongestLine`, and
its `Lines`. Each `TextLine` has its text range (`Start`, `Length`), its line box (`Top`, `Ascent`, `Descent`, `Baseline`), its
content's `Left` and `Width` (trailing spaces hang outside it), whether it ends at a `HardBreak`, and its `LayoutRun`s in visual
order. A run is glyphs (`Glyphs`, a `GlyphRun` already at its layout position), a placeholder's box, a tab or a break, by its
`LayoutRunKind`, with its `BidiLevel` and `StyleIndex`.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#layout)]

- Lines fill greedily, as browsers do: each takes the text up to the last break opportunity that fits. A taken soft hyphen
  shows the `Hyphen` string, counted in the line's width; one at the end of the text shows none. A piece too wide for any line overflows, or with `OverflowWrap`
  breaks between grapheme clusters.
- Where a line breaks inside a shaped run at a point the shaper marks unsafe (an Arabic join, a contextual substitution),
  the pieces on each side are shaped again, so a line has the glyphs it would have on its own.
- Each line reorders its own bidi runs (UAX #9 rules L1 and L2): trailing spaces take the paragraph's direction.
- `LineFill.Balanced` evens the lines of a short paragraph (up to 6 lines): of the breaks that fit, the ones that leave the
  least squared space on every line, the last included, as Chromium's `text-wrap: balance` does.
- `LineFill.Optimal` chooses all the breaks at once, as TeX does (below).
- `float.PositiveInfinity` lays the paragraph out without wrapping; the box is then as wide as the longest line, its indent
  included.

### Indents

`ParagraphStyle.TextIndent` indents lines at their start edge, as CSS `text-indent` does: left in left-to-right paragraphs,
right in right-to-left ones, the top in vertical lines. `new TextIndent(24)` indents the first line by 24 units;
`Hanging: true` indents every other line instead; `EachLine: true` treats each line after a hard break as a first line too. A
negative size moves the line out past the start edge. Percentages and ems are yours to resolve, and margins on both sides
belong to the box: make it narrower and draw it further in.

- An indented line has the width less the indent to fill. Alignment, justification, filling and the ellipsis work in that room,
  so a centred first line is centred in what is left.
- Tab stops are measured from the box's start edge, not from the indented line, so one list of stops serves every line.
- `TextLine.Left` includes the indent and `Width` does not, so carets, hit testing, selections and drawing need nothing more.
- Without wrapping the box is as wide as the widest indent and line together, as are `MinIntrinsicWidth` and
  `MaxIntrinsicWidth`. A negative indent hangs past the box's start edge.
- `LineFlow.NextLine` takes each line's full width and takes the indent off itself. A flow knows a first line from where it
  is, so `Rewind` and `Reset` keep the indents right.

### Optimal lines

`LineFill.Optimal` breaks a paragraph as TeX does, by Knuth and Plass's total-fit algorithm: of all the ways to break it, the
one whose lines cost least in total. A justified line costs more the further its word spaces stretch (up to half a space each
counts as acceptable); a ragged one (start, end or centred) costs more the more room it leaves, which evens the ragged edge as
CSS `text-wrap: pretty` does. Breaks at hyphens cost extra, two hyphenated lines in a row more, a hyphen on the last line but
one more still, and so does a tight line next to a loose one. With `Hyphens.Auto`, every eligible word's hyphenation points
are candidates, and `MaxConsecutiveLines` still holds; `Zone` is for greedy filling only.

`OptimalLineOptions` sets the penalties and tolerances (TeX's line penalty 10 and hyphen penalty 50 by default) and
`ShrinkSpaces`, which lets justified spaces shrink to two thirds, as TeX does; browsers only stretch them, so it is off by
default, and `ParagraphStyle.SpaceShrink`, when set, takes its place as the limit. If no set of breaks keeps every line within the tolerance (badness 200, then 2000), the last pass takes any
line that is not overfull, and a word too wide for any line gets a line of its own, as with greedy filling. Mandatory breaks
split the paragraph into parts broken on their own. Where a pass settles for breaks that cost more than greedy filling's (whose
lines may pass the tolerance), the greedy breaks are taken, so optimal filling never costs more. Planning a paragraph costs a
few greedy fills.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#optimal-lines)]

A `LineFlow` plans the rest of the paragraph when it lays out a line: at the width it is given for that line, and at
`LineFlow.FollowingWidth` (the next line's width when null) for the rest. A later call with the width the plan expects takes
the planned line; a different width, for lines beside a float or a narrower column, plans again from there. `Rewind` and
`Reset` keep the plan, so a line carried to the next column comes back the same.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#optimal-flow)]

### Line boxes and spacing

Line boxes follow CSS Inline Layout 3, with the numbers browsers use:

- Each run's inline box is its font's ascent and descent, rounded to whole units as browsers round them, plus the leading
  its `LineHeight` adds: `Normal` adds the font's line gap, `Multiple` and `Absolute` set the height (a computed height is
  floored to 1/64 unit, browsers' layout unit, so stacked lines do not drift). The leading is split half above and half below,
  the top half rounded down. A `BaselineShift` moves the box down (or up, when negative).
- Every line also holds the root inline box, from the paragraph's `DefaultStyle`, as CSS's strut does; a `Strut` adds a
  minimum box of its own, and with `Force` it alone sets every line box, for line grids.
- `LineHeightStep` rounds each line box up to a whole multiple of the step (the idea of CSS Rhythmic Sizing's
  `line-height-step`), the extra split half above and half below, so text sits centred in its rows as on a word processor's
  document grid. It applies after the strut, forced or not, and before `MaxHeight` and `TrimEdges`; in vertical text it
  rounds the column width.
- Placeholders sit by their alignment: on the baseline at an offset, above or below it, or at the middle (half the default
  font's x-height above the baseline, as CSS's `middle`); boxes aligned to the line's top or bottom stretch it last.
- `TrimEdges` drops the space above the first line's text and below the last one's (CSS `text-box-trim`).
- Letter spacing follows each grapheme cluster and word spacing each word separator; tabs advance to the next of the
  `TabStops`, which align the text after them at their start, end, centre or first decimal separator, or else to the next
  multiple of `TabSize` spaces, at least half a space on.
- Characters take the first family that has them, as CSS matches fonts, so spaces and punctuation between words of another
  script stay in the first family.

Line boxes equal Chromium's within 0.01 unit on every line-height, strut, spacing, tab, placeholder and mixed-font case, and
glyph positions equal its within 0.01 once its 1/64 layout unit is allowed for.

### Alignment and justification

`TextAlign` places each line: `Start` and `End` follow the paragraph's direction, `Left`, `Right` and `Center` do not, and
`Justify` stretches lines to the full width. The last line, and lines before a hard break, use `TextAlignLast`, whose `Auto`
is the start for justified paragraphs. Trailing spaces hang past the line's end and never count for alignment.

`ParagraphStyle.SpaceShrink` lets justified lines shrink as well, the way Word fills them: a line that overflows by a little
still takes the next word when its word spaces need to shrink by no more than that share of their width in all (0.25 is a
quarter), and each by no more than half of what it would stretch had the line ended a word earlier, so a short word is not
squeezed in at any cost. Filling tries to keep the next word whole by shrinking before it tries automatic hyphens, and a
hyphenated piece may fit by shrinking too. The shrink is spread evenly over the word spaces; no-break spaces (U+00A0), glyphs
and letter spacing keep their widths, and a kashida line that shrinks gets no tatweels. The last line and lines before a hard
break shrink when they must but never stretch. It is 0 by default, so lines only stretch, as in browsers.
`LineFill.Optimal` takes it as its shrink limit in place of `OptimalLineOptions.ShrinkSpaces`' third.

`ParagraphStyle.JustifyLineBreaks` justifies the lines before a hard break too, as Word justifies the line before a manual
line break (Shift+Enter): in a justified paragraph, a line that ends in LF, CR, CRLF, VT, FF, NEL or U+2028 stretches to the
width like a wrapped line (and with `SpaceShrink` shrinks and stretches like one), and `LineFill.Optimal` weighs its stretch
rather than letting it be as loose as it likes. A line without justification opportunities, such as one word, stays at the
start. The paragraph's last line and a line before U+2029 PARAGRAPH SEPARATOR keep `AlignLast`, so a caller picks per break
which lines stretch; a break at the very end of the text adds no empty line, so the line before it is the last line.
`TextLine.HardBreak` is still true for such lines.

On a line with tabs, only the justification opportunities after its last tab stretch or shrink, so text after each tab stays
on its tab stop, as in Word. No-break spaces (U+00A0) stretch, as CSS makes them word separators;
`ParagraphStyle.StretchNoBreakSpaces = false` keeps them at their width, as Word does.

`TextJustify` says where justified lines stretch: `InterWord` at word separators, `InterCharacter` between any two grapheme
clusters except inside cursive scripts such as Arabic, and `Auto` (the default) at word separators and around Chinese,
Japanese and Korean characters, as browsers justify. `None` leaves justified lines at the start.

`Kashida` justifies Arabic the way Word and Arabic typesetting do: words grow with tatweels (U+0640, kashida) before the
spaces widen. Each word gets one point, the best one the shaping marks safe for a tatweel (after Seen or Sad, before a final
Heh, Alef or Lam, and so on), and whole tatweel glyphs of the run's font go there; `ParagraphStyle.Kashida` caps them at one
(`Low`), two (`Medium`, the default) or four (`High`) per word, and word spaces take the rest. Lines break as they would
without kashida, text in other scripts and fonts without a tatweel justify at spaces, and vertical lines never get kashida.
The tatweels join the character before them, so carets, selections and hit tests stay on character boundaries, and
`DrawTextLayout` marks them with an empty ActualText so extracted text keeps the paragraph's words.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#kashida)]

### Line limits and the ellipsis

`MaxLines` and `MaxHeight` stop the lines: at the limit, or before the line whose bottom would pass the height. When text is
cut, `TextLayout.DidExceed` is true and `HiddenRange` says what was hidden; the last kept line drops whole grapheme clusters
from its end until its text and the `Ellipsis` (U+2026 by default, shaped in the style of the last kept character) fit, and
the ellipsis ends the line in the paragraph's direction, flagged `Ellipsized`; a line with room keeps its trailing space before
it, as Chromium's line clamp does. A null `Ellipsis` cuts at the line's end. Ellipses sit where Chromium's `-webkit-line-clamp`
puts them in Latin, Arabic and Chinese.

`EllipsisPosition` moves the cut. `End`, the default, is the cut above. `Start` puts the ellipsis first and the end of the
text after it, the mirror of `End`; `Middle` keeps the line's start and the end of the text with the ellipsis between them,
the tail taking at most half the room and the head the rest; `Path` keeps the text from its last `/` or `\` (the file
name, with its separator) whole and gives the line's start the rest, as Windows `DT_PATH_ELLIPSIS` does, and cuts as
`Middle` when the file name alone is too wide. These three cut only the last kept line, ignore where it would have wrapped
and fill the width from both ends, in whole grapheme clusters, placeholders, ruby bases and tate-chu-yoko units; the tail
goes back to the last hard break at most and leaves out the text's trailing breaks and spaces. The ellipsis takes the style
of the last kept character before it (for `Start`, the first after it) and is ordered as if it stood in the text, a neutral
to the bidi algorithm, so a Latin path in a Hebrew paragraph still reads `C:\Users…\report.pdf`. `HiddenRange` is the one
range the ellipsis stands for and the cut line's `End` is the end of the text: carets in the hidden range sit at the
ellipsis, a hit on its leading half gives the range's start and on its trailing half its end, selections skip it, and a
justified paragraph never stretches the cut line.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#ellipsis-position)]

### Metrics

A `TextLayout` also answers how big its text is: `MinIntrinsicWidth` (CSS min-content, the widest piece that cannot break;
`OverflowWrap.Anywhere` lowers it to the widest grapheme cluster) and `MaxIntrinsicWidth` (max-content, the widest line
without wrapping), equal to Chromium's; `FirstBaseline` and `LastBaseline` for aligning boxes on text; `InkBounds`, the union
of the glyphs' ink and placeholder boxes, which can reach past the layout box; `PlaceholderRects`, one `TextBounds` per
placeholder in order, where the caller draws them; and `GetLineAt` and `GetLineAtY` to find the line holding a character or
a height.

### Hit testing, carets and selection

Editors and selectable text build on four queries, all read-only and safe from any thread:

- `HitTest` turns a point into the nearest `TextPosition`: a UTF-16 index at a grapheme cluster boundary and a `TextAffinity`
  that says which side it belongs to where an index has two places (the end of one line and the start of the next, or a
  direction change). Points outside the lines go to the nearest one; at a direction change, the position is the one the
  surrounding text gives the edge, as browsers resolve it.
- `GetCaret` says where to draw a `Caret`: its primary `CaretLine`, and at a bidi boundary a secondary one at the other
  direction's edge. Inside a ligature, carets use the font's GDEF caret values, or split the ligature evenly by grapheme.
- `MoveCaret` steps by `CaretMove`: grapheme, word, sentence, line start and end, paragraph start and end, and line up and
  down keeping a preferred x across short lines.
- `GetSelectionRects` covers a range with rectangles, one per visually contiguous piece on each line, as tall as the line box
  or, with `SelectionHeight.Tight`, the fonts' ascent and descent. `GetWordBoundary`, `GetSentenceBoundary` and `GetLineBoundary` give
  the word, sentence and line around an index.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#carets)]

Sentences follow Unicode's default rules unless `ParagraphStyle.SentenceAbbreviations` lists abbreviations that do not end
one, such as `SentenceAbbreviations.ForLanguage("en")`; it changes no line breaks, only `GetSentenceBoundary` and the
`CaretMove.NextSentence` and `PreviousSentence` moves.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#sentence-carets)]

Hit tests, carets and selection rectangles equal Chromium's (`caretPositionFromPoint`, collapsed ranges and
`Range.getClientRects`) on Latin with ligatures, mixed bidi, Arabic, a right-to-left paragraph, emoji, hard breaks and a
clamped paragraph.

### Decorations

A `TextDecoration` on a `TextStyle` draws underlines, overlines and line-throughs, solid, double, dotted, dashed or wavy.
`TextLayout.Decorations` gives each as a `DecorationShape` per decorated stretch of a line: one position and thickness for the
stretch, and its `Segments` (each a `DecorationSegment` from left to right), with gaps cut where glyph ink crosses an underline
or overline (`SkipInk.Auto`, the default; Chinese, Japanese and Korean glyphs never cut). `AddTo` writes a shape's outline, and `TextLayout.ToPath` writes the whole layout,
glyphs then decorations, to any `IGlyphOutlineSink`.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#decorations)]

Positions follow Chromium's `text-decoration` rules rather than the font's underline values: the thickness is a tenth of the
font size, floored to whole pixels; the underline sits half a thickness below the baseline (or `UnderlineOffset` below it);
the overline on the ascent; the line-through a third of the ascent up. Thicknesses, positions and skip-ink gaps equal
Chromium's ink within half a pixel on sans and serif text. Decorations move with the style's `BaselineShift`. A dotted, dashed
or wavy stretch is at most 1,048,576 dots, dashes or waves. Vertical layouts have no decorations yet.

Like Chromium, lines are decorated up to the end of a line, spaces included; only the line break itself is left out. With
`SkipTrailingSpaces`, a decoration leaves out the spaces at the end of a line, at a wrap or before a forced break, as word
processors do. No-break spaces and tabs stay decorated, so an underlined tab still draws a signature line.

### Drawing paragraphs

`Canvas.DrawTextLayout` (Egami.Drawing) draws a layout with its top-left corner at a point, line by line in CSS's order: text
shadows, run backgrounds, underlines and overlines, glyphs and placeholders, then line-throughs. A run's paint is its style's
`Paint` (an Egami.Drawing `Paint`) or `Color`; shadows blur with a standard deviation of half their blur radius, as CSS. Lines
outside the clip or the optional visible rectangle are skipped, and a `PlaceholderPainter` draws each placeholder in its box.
`Canvas.DrawText` into a `RectF` lays out and draws in one call, placing the lines by `VerticalAlign`, and
`TextLayout.ToPath(origin)` gives glyphs and decorations as one `Path`. On a PDF canvas the glyph runs keep their text, and an
ellipsis or a soft hyphen's hyphen is marked content whose ActualText is the text it stands for (for an ellipsis at
the start or inside the line, exactly the `HiddenRange`).

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#draw)]

### Vertical lines

`WritingMode.VerticalRl` stacks top-to-bottom lines from right to left, as Chinese and Japanese books, and `VerticalLr` from
left to right. `TextOrientation.Mixed` (the default) stands each character as UAX #50's Vertical_Orientation says: Chinese,
Japanese and Korean upright, shaped top to bottom with the font's vertical metrics and alternates, and Latin turned a quarter
clockwise on the central baseline; `Upright` stands everything upright and `Sideways` turns whole lines. The width given to
`Layout` is the lines' length; the layout's `Height` is that length and its `Width` the columns added up. Along a line,
positions are y (a line's `Left` and `Width`, a run's `X`, a caret's `X`), across the lines x (a line's `Top`, `Baseline` and
`Bottom`); glyph runs and rectangles stay in x and y. Line breaks, line boxes, positions, hit tests, carets and selections equal
Chromium's `writing-mode` output on Japanese, Chinese and mixed Latin.

`LineFlow` lays a paragraph out one line at a time, each at its own width, to flow text across columns and pages or around
images: `Paragraph.CreateFlow`, then `NextLine` until it returns null. Each line's top is 0; place it where it goes, and
`Rewind` to a line's start to take back a line that does not fit.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#flow)]

Line breaks equal headless Chromium's on a corpus of eleven scripts at five widths each, and on the feature cases; the few
differences are Chromium's own (its older quotation mark rule, no break at U+2028, no break after a slash in URLs, letter
spacing in Arabic).

### Ruby

Ruby annotations set a small reading beside its base text, as furigana over kanji or bopomofo beside Chinese, following W3C's
Requirements for Japanese Text Layout and CSS Ruby Layout. A `RubyAnnotation` names its base by UTF-16 start and length in
the rich text and gives the ruby text; add it with `RichTextBuilder.AddRuby` or the `RichText` constructor. Annotations never
overlap, and their bases never split a surrogate pair.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#ruby)]

- **Placement.** `Position` puts ruby `Over` the base (right of it in vertical lines), `Under` it (left in vertical lines) or
  `InterCharacter`, in a column right of a horizontal base as Taiwanese bopomofo stands, and over it in vertical lines.
  The ruby's ideographic em box stands on its base's, as JLREQ and CSS Ruby place it: each font's em box comes from its BASE
  table's `ideo` and `idtp` baselines, else it is centred between the ascent and descent, and in vertical lines it is
  centred on the central baseline. `Offset` moves ruby further from its base. Lines grow to hold ruby unless their line
  height already does.
- **Width.** A base never breaks across lines. When ruby is wider than its base, the base spreads (1:2:1 between and around
  its characters, nothing at a line edge) and, with `RubyOverhang.Auto`, ruby may hang up to half a ruby character over kana
  or punctuation beside it, never over kanji or other ruby. When ruby is narrower, `Align` (a `RubyAlign`) spreads it over
  the base: `SpaceAround` (1:2:1, the default), `SpaceBetween`, `Center`, `Start` or `End`.
- **Jukugo.** Adjacent annotations on the same side form jukugo ruby. `RubyMerge.Separate` (the default) keeps each over its
  own base; `Auto` joins them into one group when any reading is wider than its base, and still lets the line break between
  them, each part keeping its own reading; `Collapse` always joins them and never breaks.
- **Style.** Ruby takes its base's style at `RubyOptions.SizeRatio` (half) of its size; an annotation's `Style` sets its own
  fields. Backgrounds, decorations, spacing and baseline shifts stay with the base.
- **Results.** Each line's `AnnotationRuns` holds `LayoutRunKind.Ruby` runs: their glyphs, the base's range, the annotation's
  index and the ruby style's index for `Paragraph.GetStyle`. `TextLayout.GetRubyBounds` gives an annotation's box. Hit
  testing, carets and selections work on the base text alone. `DrawTextLayout`, `ToPath`, pictures and SVG output draw ruby.

Ruby text is shaped left to right on its own; a base inside right-to-left text keeps its characters together in one run, at
the level of its first character.

### Emphasis marks

Emphasis marks stress East Asian text with a small mark beside each character, as CSS `text-emphasis` and Word's emphasis
marks do. Set `TextStyle.Emphasis` to a `TextEmphasis`.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#emphasis)]

- **Marks.** `Mark` is `Dot` (the default), `Circle`, `DoubleCircle`, `Triangle` or `Sesame`, `Filled` (the default) or
  open, or `Custom` with its first grapheme cluster of `Custom`; `None` lets a span switch off the marks it inherits. Marks
  are half the text's size, in the font fallback picks for them, and take `Color` or `Paint`, else the text's paint.
- **Which characters.** One mark goes beside each grapheme cluster, centred on its advance before justification moves it;
  spaces, control characters and punctuation get none, as CSS Text Decoration 3 says, except the symbols it excepts, such
  as %, &, @, § and ‰.
- **Placement.** `Position` puts marks `Over` the text (right of it in vertical lines) or `Under` it (left). They stand
  outside ruby on the same side, and lines grow to hold them unless their line height already does.
- **Results.** Each line's `AnnotationRuns` holds `LayoutRunKind.Emphasis` runs after its ruby runs, one per piece of the
  line, with the piece's range and style index. `DrawTextLayout`, `ToPath`, pictures and SVG output draw them.

### Tate-chu-yoko

Tate-chu-yoko sets short horizontal text, such as a two-digit number or "!?", upright in one em of a vertical line, as CSS
`text-combine-upright` does. Set `TextStyle.CombineUpright`: `TextCombine.All` combines each stretch of the style's text,
`TextCombine.Digits(n)` each run of up to `n` (2 to 4) ASCII digits; its `Kind` (a `TextCombineKind`) says which.

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#tate-chu-yoko)]

The text is shaped horizontally with the font's `hwid`, `twid` or `qwid` feature for two, three or four characters where the
font has it, then squashed across the line, keeping its height, if it is still wider than one em. The combined text breaks, justifies
and takes an emphasis mark as one ideograph. Horizontal lines and `TextOrientation.Sideways` ignore it.

## Recipes

Short answers to common tasks in this area. Each one compiles and runs in Egami's test run.

### A caption in a box

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#caption-box)]

The layout's height is known before drawing, so the band behind the text fits the lines exactly; `MaxLines` stops a long
caption from climbing up the photo.

### A justified article column

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#article-column)]

Balanced filling evens out line lengths, so justified lines stretch less; soft hyphens break long words only where a line
needs them.

### Justified lines filled as Word fills them

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#space-shrink)]

With `SpaceShrink`, a line that would overflow by a little shrinks its word spaces and keeps the next word, so justified text
takes fewer lines and its spaces vary less between loose and tight lines.

### East Asian spacing

`ParagraphStyle` sets the spacing Chinese and Japanese typography adjusts, after CSS Text 4. All of it is off by default.

- `HangingPunctuation` lets a stop or comma at a line's end hang past it (`hanging-punctuation`): `AllowEnd` when the line
  does not fit otherwise, `ForceEnd` always. A hanging mark is left out of the line's width, so alignment and justification
  ignore it. `HangingCharacters` replaces CSS's stops and commas with your own set.
- `SpacingTrim` takes the blank half off fullwidth brackets and punctuation (`text-spacing-trim`): `TrimAdjacent` where
  punctuation meets punctuation, `TrimStart` (or `SpaceFirst`, which spares the paragraph's first line) at a line's start,
  `TrimEnd` at its end, `AllowEnd` at its end when the line does not fit otherwise, and `TrimAll` everywhere. Only marks whose
  glyphs are at least 0.9 em wide are trimmed.
- `Autospace` puts `AutospaceSize` em (CSS's eighth of an em by default) between ideographs and Latin letters or digits
  (`text-autospace`); a line that ends between them drops it.
- `CharacterStep` rounds each wide character's width, and each run of other characters as a whole, up to whole steps, the
  extra half before and half after, as a word processor's character grid does; it is the inline counterpart of
  `LineHeightStep`.
- `PunctuationShrink` lets a justified line fit more text by taking up to half of each fullwidth bracket, stop, comma and
  middle dot from its blank side (JLREQ's reduction of punctuation spacing, Word's punctuation compression). A line that
  overflows its width fits when its punctuation, with any word spaces `SpaceShrink` lets shrink, can give up the overflow.
  `PunctuationShrinkCharacters` limits it to a set of marks (Word compresses only the ideographic commas and full stops).

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#east-asian-spacing)]

### Lines on a document grid

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#line-grid)]

The 24-point heading takes two 18-point rows and the body line one, each centred in its rows; the heading's underline stops
at its last letter.

### Justified lines before a line break, as in Word

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#justify-line-breaks)]

The line before `\n` stretches to the width like a wrapped line; the paragraph's last line stays at the start, and the
no-break space keeps "10 kg" at its natural width.

### First-line and hanging indents

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#text-indent)]

A hanging indent with a tab stop at the same position makes a list item: the marker sits at the edge, and the text after its
tab and every wrapped line start together.

### A chat bubble with an emoji

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#chat-bubble)]

`LongestLine` is the width the lines actually use, which is what a bubble should wrap; `DidExceed` and `HiddenRange` say what
the ellipsis cut.

### Japanese vertical text

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#vertical-japanese)]

Kana and kanji stand upright and Latin turns sideways, as `TextOrientation.Mixed` says; hit tests, carets and selections work
along the columns.

### Text flowing across two columns

[!code-csharp[](../../../tests/Egami.DocSamples/ParagraphLayout.cs#two-columns)]

Each line's top is 0, so the caller places it; a line that does not fit goes back with `Rewind` and starts the next column.
