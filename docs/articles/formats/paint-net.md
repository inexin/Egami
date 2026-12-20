# Paint.NET

`PdnFormat` in Egami.Formats.Extended reads Paint.NET's own format, `.pdn`, as versions 3 and later write it. It does not
write. Register it with `WithPaintNet()`, or with every stable format through `WithExtendedFormats()`.

## Loading

A `.pdn` file stores layers and only a small thumbnail of the whole, so Load flattens the layers into `Rgba8`. Probe reads the
XML header alone.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#pdn)]

## Layers

`LayeredImage.ReadLayers` reads every layer with its pixels, name, opacity, visibility and blend mode; see the
[layered files guide](../guides/layered-files.md) for the `LayeredDocument` they share. Every layer has the canvas's size; `.pdn` has no
groups or masks. `BlendModeName` is Paint.NET's name (`Additive`, `ColorBurn`, `Xor`), and `BlendMode` is Egami's mode of the
same formula, or `null` for `Reflect`, `Glow`, `Negation` and `Xor`, which flattening draws anyway. Changing such a layer's
`BlendMode` or `BlendModeName` draws it with Egami's mode instead. A mode Egami does not know draws as Normal, with a warning.

## What is not read

- Metadata: resolution and EXIF tags stay unread.
- Files from before version 3, which are one gzip stream without the header, and documents whose serialized data is
  compressed.
- A damaged layer: a lenient load (the default) leaves it out with a warning, and also the layers stored after damaged data
  whose end cannot be found.

## Safety

The serialized data is .NET's binary format. Egami reads its records into numbers, strings and arrays and never creates a type
that the file names, so a file cannot run code. Nesting, record counts, sizes and chunk counts are checked against the file's
length and the context's [limits](../memory-and-security.md) before memory is allocated.

## Sources

Paint.NET publishes no specification. The layout follows [pypdn](https://github.com/addisonElliott/pypdn) (MIT) and
Microsoft's [MS-NRBF]; the flattening is checked against pypdn's files and pictures made with Paint.NET 4.
