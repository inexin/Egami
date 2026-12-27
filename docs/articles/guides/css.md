# CSS

Egami.Css parses and applies CSS in managed code, with no dependencies. Egami.Svg uses it for SVG's style sheets, `style`
attributes and presentation attributes; Egap's HTML reader will use it later. It covers the CSS Syntax 3 tokenizer and
parser, Selectors 4 matching, the cascade with custom properties and `var()`, media queries, the box, background, list,
table and page properties documents use, `@page` with its margin boxes, and parsers for colors, lengths, `calc()`,
transforms, fonts and page sizes. Layout and the computed values of each property stay with the consumer: Egami.Css hands
back component values, and the consumer reads them with the value parsers.

Egami.Css is at 1.0 (1.0.0) and its API is stable: 1.x versions add to it without breaking code that uses it.

## Parsing style sheets

`CssStyleSheet.Parse` reads a sheet into rules. Parsing never throws on bad CSS: it recovers as CSS Syntax 3 says, and each
problem goes to `CssParseOptions.Errors` as a `CssParseError` with its line and column. A style rule whose selector does not
parse is dropped, as browsers drop it.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#parse)]

Every rule is a `CssRule`:

- `CssStyleRule`: a selector list and its declarations.
- `CssMediaRule` and `CssSupportsRule`: rules that apply when a media query or a condition holds.
- `CssFontFaceRule`: the descriptors of a web font, parsed as a `CssFontFace`.
- `CssImportRule`: a URL Egami.Css does not fetch. Load the sheet yourself and pass it to the cascade.
- `CssNamespaceRule`: a prefix for selectors; the sheet collects them in `CssStyleSheet.Namespaces`.
- `CssLayerRule`: cascade layers are not implemented, so the rules inside a layer block count as ordinary rules.
- `CssPageRule`: page selectors, the page context's declarations and its `CssPageMarginRule`s (see [Pages](#pages)).
- `CssKeyframesRule`: an `@keyframes` (or `@-webkit-keyframes`) rule's name and its `CssKeyframe`s (see [Animations](#animations)).
- `CssUnknownAtRule`: anything else, such as `@counter-style` or `@property`, kept as component values.

## Declarations

A `CssDeclaration` is a property name, its value and the `!important` flag. `CssDeclaration.ParseList` reads a `style`
attribute; `CssDeclaration.Create` makes one declaration, for example from an SVG presentation attribute. Names are
lowercased, except custom properties such as `--Accent`, which keep their case.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#declarations)]

## Tokens and component values

Values stay close to the syntax. `CssTokenizer` splits text into `CssToken`s of a `CssTokenKind`, each with its line and
column. The parser groups them into component values: a `CssComponentValue` is a `CssTokenValue`, a `CssFunction` or a
`CssSimpleBlock`. `CssComponentValue.Serialize` writes them back as CSS text.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#tokens)]

## Selectors

Selectors match a document tree through `ICssElement`. Egami.Svg's elements implement it, and an HTML DOM will. An element
gives its name and namespace, its parent and siblings, its ID, classes and attributes (as `CssAttribute`s). Optional members
cover HTML's case rules, the language for `:lang()`, the direction for `:dir()` and states such as `:hover` or `:checked`.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#element)]

`CssSelectorList.Parse` reads a selector list; `TryParse` does the same without throwing. Each `CssSelector` has its
`CssSpecificity` and its pseudo-element, if any. Prefixes such as `svg|rect` need a `CssNamespaces`. Matching runs right to
left and does not allocate, so files with thousands of elements stay fast.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#selectors)]

Egami.Css supports the Selectors 4 set: type, universal and namespaces; IDs, classes and every attribute operator with the
`i` and `s` flags; the four combinators; the structural pseudo-classes, including `:nth-child(An+B of S)`; `:not()`, `:is()`,
`:where()` and `:has()`; `:lang()` with wildcards, `:dir()`, `:scope` and `:defined`; and the pseudo-elements. An unknown
pseudo-class makes a selector invalid.

Matching is bounded. A selector that recurses through more than 512 compounds, counting those inside `:not()` and the like,
is invalid. A selector that needs more than about 16 million steps (compounds tested and siblings walked past) on one
element does not match it. A cascade also has an allowance for matches that take many steps; once it is spent, each match
gets at most 65,536.

## The cascade and computed styles

`CssCascade` takes the sheets in document order, each with a `CssOrigin`, and `CssCascadeOptions`: the media context, a
callback for `@supports`, and a `CssPropertyRegistry`. It indexes the rules by ID, class and type, so each element tests
few rules. To style a whole tree, cascade its elements through one `CssCascadePass`: it remembers where siblings stand, so
selectors such as `:nth-child(2n)`, `a ~ b` or `:has(~ x)` stay fast among many siblings. Make a new pass after the tree
changes.

`CssCascade.Cascade` gives an element's `CssCascadedStyle`: the winning declaration of each property, by origin and
importance, the style attribute, specificity and order. Presentation hints count as author declarations of specificity
zero, before every author rule. Shorthands are expanded first, so `font` in a sheet and `font-size` in a hint compete per
longhand.

`CssCascade.Compute` turns it into a `CssComputedStyle`: it resolves `inherit`, `initial`, `unset` and `revert`, applies
inheritance, and substitutes `var()` with fallbacks. Properties in a reference cycle become invalid. A computed style stores
only what its element sets and looks the rest up in its parent.

`var()` substitution is bounded too. Counting every component value inside brackets and functions, one value may hold at
most 65,536 and the substitutions for one element 262,144, nested at most 256 deep. A value past a limit is invalid at
computed-value time.

The registry says which properties inherit and what their initial values are. `CssPropertyRegistry.CreateDefault` knows the
common text properties of CSS. Consumers add their own with a `CssPropertyDefinition`, and shorthands with a
`CssShorthandDefinition`. A definition can validate values, so an invalid declaration is dropped and an earlier one wins.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#cascade)]

## Typed values

`CssComputedStyle` hands out component values, and typed getters read them as one type each. Like `TryGetValue`, each
returns false when the property has no value or the value is not of that type, such as a keyword where a length was expected
or a property whose `var()` failed.

- `TryGetKeyword` gives one identifier, lowercased; `GetKeywords` every identifier, as for `text-decoration-line`.
- `TryGetNumber` and `TryGetInteger` read numbers and compute a `calc()` of numbers; integers round as CSS Values 4 says.
- `TryGetLength` gives one length or percentage with its `CssUnit`; a bare `0` reads as `0px`.
- `TryResolveLength` gives CSS pixels for lengths, percentages and `calc()`, `min()`, `max()` and `clamp()`, with a
  `CssLengthContext`: the element's and the root's font size, the viewport, and the reference length for percentages. A
  percentage without that reference, and a unit the context cannot resolve, give false. Without font data `ex` and `ch` are
  half an `em`. An inherited `em`, `ex`, `ch`, `ic` or `lh` length takes the font of the element that set it, as does a
  percentage `line-height`.
- `TryGetColor` resolves `currentcolor` to the element's `color`; on `color` itself it takes the parent's.
- `TryGetUrl` reads one `url()`, and `TryGetFontFamilies` the `font-family` list.
- `GetFontWeight` resolves `bolder` and `lighter` against the parent with the CSS Fonts 4 table. `GetFontSize` resolves the
  absolute-size keywords from 16px `medium`, `larger` and `smaller`, and `em`, `ex`, `ch` and percentages of the parent's
  size. Both cache their result on the style, so a deep tree walks its parents once.

Plain values allocate nothing; a `calc()` and a color function are parsed on each call. Points and device pixels stay the
consumer's job.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#getters)]

## Box, list and table properties

`CssPropertyRegistry.CreateDefault` also knows the properties a document's boxes need, each with its value grammar, so an
invalid value is dropped and an earlier valid one wins:

- Boxes: `margin`, `padding`, `border` and their sides, `border-width`, `border-style`, `border-color`, `border-radius`,
  the [corner shapes](#corner-shapes),
  `width`, `height` with their `min-` and `max-` forms, and `box-sizing`.
- Backgrounds: the `background-*` longhands, which hold one comma-separated item per layer, and the `background` shorthand.
- Lists: `list-style` and its longhands. Tables: `border-collapse`, `border-spacing`, `caption-side`, `empty-cells`,
  `table-layout` and `vertical-align`.
- Flow: `float`, `clear`, and `overflow` with `overflow-x` and `overflow-y`.
- Fragmentation: `break-before`, `break-after`, `break-inside`, `orphans`, `widows`, `box-decoration-break` and `page`.
  The legacy `page-break-before`, `page-break-after` and `page-break-inside` are shorthands of the `break-*` properties, so
  `always` becomes `page`.
- Generated content: `content`, `counter-reset`, `counter-increment` and `counter-set`, kept as written.

Shorthands expand into longhands; what a shorthand leaves out is reset to its initial value, as CSS says. The HTML default
style sheet and what each property means for layout stay with the consumer.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#box)]

## Corner shapes

The default registry has the `corner-shape` properties of CSS Borders 4: the `corner-top-left-shape` longhands of the four
corners, initially `round` and not inherited, and these shorthands:

| Shorthand | Sets |
| --- | --- |
| `corner-shape` | the four shapes, one to four values from the top-left, clockwise |
| `corner-top-shape`, `-right-`, `-bottom-`, `-left-` | the two shapes of a side, left before right and top before bottom |
| `corner-top-left` and the other corners | a corner's shape and `border-*-radius`, in either order |
| `corner-top`, `-right`, `-bottom`, `-left` | a side's shapes and radii |
| `corner` | all shapes and radii |

A shape or radius left out of a `corner` shorthand is reset to `round` or `0`. `TryGetCornerShape` gives a shape's
superellipse parameter: `round` 1, `squircle` 2, `square` positive infinity, `bevel` 0, `scoop` -1, `notch` negative
infinity, or the argument of `superellipse()`. Values keep the text the style sheet wrote. The flow-relative forms, such as
`corner-start-start-shape`, are not registered.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#corners)]

## Pages

`@page` rules style the pages of paged media (CSS Paged Media 3). A `CssPageRule` has `CssPageSelector`s, each a page type
name and `CssPagePseudoClasses` (`:first`, `:left`, `:right`, `:blank`) with its specificity, the declarations for the page
context, and `CssPageMarginRule`s for the sixteen `CssMarginBox`es around the page, such as `@top-center`.

`CssCascade.CascadePage` takes a `CssPage` (the page type and whether the page is the first, a left or a blank one) and
gives a `CssPageStyle`: the page context's cascaded style and one for each margin box a matching rule styles. Rules compete
by origin and importance, then by page selector specificity and order. Compute the page context with the root element's
computed style as its parent, and each margin box with the page context's. `CssPageSize` reads the `size` descriptor: `auto`,
one or two lengths, or a name such as `A4` or `letter` with `portrait` or `landscape`. The registry also knows
`page-orientation`, `marks` and `bleed`.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#page)]

## Media queries

`CssMediaQueryList` evaluates Media Queries 4 against a `CssMediaContext`: the media type, the viewport, the resolution and
the user's preferences. It knows `not`, `only`, `and` and `or`, `min-` and `max-` prefixes and the range syntax. A query that
does not parse becomes `not all` without affecting the others; a feature the context does not know goes to its hook, or
counts as false.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#media)]

## Value parsers

Each parser has `TryParse` over text and over component values.

`CssColor` reads every CSS Color 4 syntax: the named and system colors, hex, `rgb()`, `hsl()`, `hwb()`, `lab()`, `lch()`,
`oklab()`, `oklch()` and `color()`. `R`, `G`, `B` and `A` give it in sRGB, each channel clipped to the gamut. `Level` says
whether the text used CSS Color 3 or 4 syntax, for consumers that follow an older specification.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#colors)]

A color also keeps the space it was written in, for consumers that can show wide gamut (a PDF with an ICC color space, an
image with a Display P3 profile). `Space` is a `CssColorSpace`: one of the twelve spaces of CSS Color 4, with hex, named
colors, `rgb()`, `hsl()` and `hwb()` as `Srgb`. `C0`, `C1` and `C2` are its components in that space, unclipped.
`ToColorSpace` converts them to any other space and `CssColor.FromColorSpace` builds a color from them. `IsInSrgbGamut` says
whether clipping changed it; `ToSrgbGamutMapped` maps it into sRGB as CSS Color 4 does, lowering its OkLCh chroma until the
clipped color is within a just-noticeable difference. `ToString(keepSpace: true)` writes `color(display-p3 1 0 0)`,
`lab()` or `oklch()` as CSS Color 4 serializes them; `ToString()` still writes clipped `rgb()`. Two colors are equal when
their space, components and alpha are, so `color(display-p3 1 0 0)` is not `rgb(255 0 0)`.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#widegamut)]

`CssLength` is a number with a `CssUnit`. `CssAngle` converts to degrees. `CssUrl` reads `url()` and `src()`. `CssCalc` reads
`calc()`, `min()`, `max()` and `clamp()`; the consumer resolves it by saying what each unit is worth.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#lengths)]

`CssTransformList` reads the CSS `transform` property into `CssTransformFunction`s:
`CssMatrixTransform`, `CssTranslateTransform`, `CssScaleTransform`, `CssRotateTransform` and `CssSkewTransform`. 3D functions
become `CssUnsupportedTransform` and the matrix ignores them. `CssTransformOrigin` reads `transform-origin`.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#transforms)]

`CssFont` reads the `font` shorthand. `CssFontFamilyList` holds `CssFontFamily` names and generic families. `CssFontWeight`
resolves `bolder` and `lighter` against the parent's weight, as its `CssFontWeightKind` says. `CssFontFace` reads
`@font-face`: its `CssFontSource`s, its weight and width as a `CssRange`, and its `CssUnicodeRange`s.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#fonts)]

## Animations

`@keyframes` parses into a `CssKeyframesRule`: its name and its `CssKeyframe`s, each with the offsets its selector names
(`from` is 0, `to` is 1, `50%` is 0.5) and its declarations. Declarations marked `!important` are dropped, as CSS Animations 1
says. Egami.Css does not run animations: a consumer such as Egami.Svg reads `animation-*` from the computed style, computes the
values at a moment and adds them with `CssCascadedStyle.WithAnimationValues`. They go in the `CssOrigin.Animation` origin, above
every normal declaration and below every important one.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#keyframes)]

`CssEasingFunction` reads the easing functions of CSS Easing 2: `linear`, `linear()` with stops, `ease`, `ease-in`, `ease-out`,
`ease-in-out`, `cubic-bezier()`, `step-start`, `step-end` and `steps()` with every jump position. `Evaluate` maps an input
progress to an output progress, extrapolating outside 0 to 1; its before flag makes a step land on its lower side.

[!code-csharp[](../../../tests/Egami.DocSamples/Css.cs#easing)]

## Not supported

- CSS Nesting: rules nested in a style rule are dropped and reported.
- Cascade layers: layer blocks count as ordinary rules.
- `@import` is not fetched. Egami.Css parses `@keyframes` and easing functions but does not run animations or transitions:
  the consumer computes animated values and adds them with `CssCascadedStyle.WithAnimationValues`.
- `@property`, `@container`, `@scope`, `@counter-style` and similar rules are kept as unknown at-rules.
- Logical properties such as `margin-inline-start` and `inset`, and positioning (`position`, `top`, `z-index`), are not in the
  default registry: they cascade as unregistered properties, without a shorthand or a link to the physical sides.
- Page selectors take `:first`, `:left`, `:right` and `:blank`, not `:nth()` or page groups.
- Shadow DOM: `:host` is invalid, and `::part()` and `::slotted()` parse but never match. `:state()` and Selectors 5's
  `:heading` are invalid.
- CSS Color 5: `color-mix()`, relative colors and `device-cmyk()`.
- `calc()` covers lengths, percentages and numbers, not angles or `calc()` inside transforms.
- Selectors keep their text as written, not CSSOM's canonical serialization.
