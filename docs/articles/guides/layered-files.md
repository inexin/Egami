# Layered files

`LayeredImage` in Egami.Formats.Extended reads the layers of [GIMP](../formats/xcf.md), [OpenRaster](../formats/openraster.md),
[Krita](../formats/krita.md), [Paint.NET](../formats/paint-net.md) and [Photoshop](../formats/psd.md) files through one API.
A `LayeredDocument` has the layers bottom to top, a group after its contents, which name it in `ParentIndex`. Each
`LayeredLayer` has its `Pixels` at its own size, its place, its mask, the filters kept on it and its `Info`: name, opacity,
blend mode, visibility, clipping, pass-through and kind. The package reads these files and does not write them.

When you need only the picture, load the file as any image; see each format's page for whether that is the picture the app
stored or the flattened layers. Register the formats first, with `WithExtendedFormats()` or one format's own method.

## Flattening

`Flatten` draws the layers as the file's app does, with each layer's `Info` as it is now. Set a changed copy (with `with`) to
draw the document differently. A layer keeps the app's way of compositing while its `BlendMode` and `BlendModeName` are left
as read; a changed `BlendMode` draws with Egami's mode. What Egami cannot draw is named in the result's warnings. The format
pages say how close a flattening comes to each app's own.

## Recipes

### Count the layers

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#layers-count)]

`LayerCount` is `null` for PSD, whose probe does not read the layer records.

### Hide a layer

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#layers-hide)]

### Change opacity or blend mode

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#layers-opacity)]

### Save every layer

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#layers-each)]

From the command line, `egami layers drawing.xcf out` writes the same: a PNG a layer, the masks, and `layers.json` with each
layer's name, place, blend mode as the app names it, opacity, visibility, group and filters.

### Read GIMP's filters

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#layers-filters)]

A flattening applies the common ones; see [XCF's filters](../formats/xcf.md#filters) and
[Krita's](../formats/krita.md#filters).

## Untrusted files

Layer counts, sizes and the canvases of a flattening are checked against the context's
[limits](security.md) before memory is allocated. The whole file is held in memory while it is read.
