# Egami.Css

Egami.Css parses and applies CSS, with no dependencies.

- The CSS Syntax 3 tokenizer and parser, Selectors 4 matching over any element tree, and the cascade with custom properties
  and `var()`.
- `CssCascadePass` styles a whole tree and remembers where siblings stand, for sibling selectors among many siblings.
- Media queries, the box, background, list, table and page properties, `@page` with its margin boxes.
- Value parsers for colors, lengths, `calc()`, transforms, fonts and page sizes.
- `@keyframes` rules, CSS Easing's timing functions, and an animation origin in the cascade for animated values.

See the [CSS guide](https://inexin.github.io/Egami/v1/articles/guides/css.html).

Egami is MIT-licensed, fully managed C# for .NET 10: no native binaries, no P/Invoke and no third-party dependencies, trimming
and Native AOT clean. Documentation: [inexin.github.io/Egami](https://inexin.github.io/Egami/). Source and changelog:
[github.com/inexin/Egami](https://github.com/inexin/Egami).
