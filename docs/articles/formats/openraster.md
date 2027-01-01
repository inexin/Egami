# OpenRaster

`OpenRasterFormat` in Egami.Formats.Extended reads OpenRaster (`.ora`), the layered format MyPaint, Krita and GIMP write. It
follows the OpenRaster file layout and layer stack specifications 0.0.6 and does not write. Register it with
`WithOpenRaster()`, or with every stable format through `WithExtendedFormats()`.

## Loading

Load gives `mergedimage.png`, the picture the app stored, so an image looks as it did when it was saved. A file without one, or
with a damaged one, loads as its flattened layers: `Rgba8`, or `Rgba16` when a layer has 16 bits a channel. The resolution is
the file's `xres` and `yres`. Probe reads the file and its headers and decodes no pixels.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#openraster-load)]

## Layers

`LayeredImage.ReadLayers` reads every layer with its pixels, at the layer's own size and place. It reads OpenRaster, PSD, PSB
[XCF](xcf.md), [Krita](krita.md) and [Paint.NET](paint-net.md) files and needs no registration (the
[layered files guide](../guides/layered-files.md) has recipes). `Layers` runs bottom to top, a group after its contents, which name it in `ParentIndex`.
Each layer's `Info`, a `LayeredLayerInfo`, has its name, opacity, blend mode (Egami's and the app's own name), visibility,
clipping, pass-through and `LayeredLayerKind`: layer, group, filter, fill, vector or text. A PSD layer can have a
`LayeredMask`. Set a changed copy of `Info` and `Flatten` draws the document that way. `LayeredFlattenOptions` turns a PSD's
adjustments and effects off. `Merged` is the picture the app stored.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#layered-read)]

A PSD flattens as [PsdDocument](psd.md#flattening) does, with its effects and adjustments. A CMYK layer has no `Pixels` here;
use `PsdImage.ReadLayers` for its inks.

## Flattening

OpenRaster layers composite by the W3C Compositing and Blending specification on their stored values, onto a transparent
canvas. All of the specification's `composite-op` values apply: the blend modes, `svg:plus`, and the `svg:dst-in`,
`svg:dst-out`, `svg:src-atop` and `svg:dst-atop` operators. `svg:exclusion` and `svg:plus-lighter` are read too. A stack is
isolated unless it says `isolation="auto"`. An `auto` stack passes through: its layers blend with what is under it, each
with the stack's opacity, and the stack's `composite-op` is ignored. Krita's own modes (`krita:behind`, `krita:allanon` and
so on) draw as in [Krita files](krita.md#blend-modes).

The stored picture can differ from the layers flattened, since each app composites its own way. GIMP composites in linear
light and clips most modes to the backdrop. Krita writes its Add as `svg:plus`, and weighs colors by other weights than the
specification's in `svg:color`, `svg:hue`, `svg:saturation` and `svg:luminosity`. Load and `Merged` give the app's picture.

## What is left out

Loads are lenient unless `RecoveryMode.Strict` is set, and say what they left out in the Warnings:

- SVG layers, `text` and `filter` elements are not part of the baseline and are not drawn.
- A layer whose PNG is missing or damaged is not drawn.
- A `composite-op` Egami does not have draws as Normal; the warning names it.

## Untrusted files

Entries are read by name into memory and never written to disk. The canvas, each entry's size, each layer and the flattening
canvases are checked against `SafetyLimits` before they are allocated. Stacks nest at most 64 deep, and `stack.xml` may not
have a DTD. What one load decompresses, an entry counted again each time it is read, is limited to 32 times
`MaxTotalBytes`. The whole file is held in memory while it is read.
