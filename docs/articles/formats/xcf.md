# XCF

`XcfFormat` in Egami.Formats.Extended reads GIMP's own format, `.xcf`, versions 0 to 26 (GIMP 1.x to 3.2), and the compressed
`.xcf.gz` and `.xcf.xz`. It does not write. Register it with `WithXcf()`, or with every stable format through
`WithExtendedFormats()`.

## Loading

An XCF file stores layers and no picture of the whole, so Load flattens them. The result keeps the image's depth and color
model and always has alpha:

| Image | Load gives |
| --- | --- |
| RGB, 8 or 16 bits | `Rgba8`, `Rgba16` |
| Gray, 8 or 16 bits | `GrayAlpha8`, `GrayAlpha16` |
| Indexed | `Rgba8` |
| 32-bit integer or floating point | `RgbaF32` |

A linear-light image keeps its values and has `ColorSpaceHint.Linear`. The ICC profile and resolution are kept. Probe reads
the image's header and decodes no pixels; a compressed file is decompressed whole.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#xcf)]

## Layers

`LayeredImage.ReadLayers` reads every layer and group with its pixels, mask, place and settings; see
[OpenRaster](openraster.md#layers) for the `LayeredDocument` they share. A layer's pixels are of the image's own kind (`Rgb8`,
`Gray16`, `RgbF32` and so on; indexed layers as `Rgb8` or `Rgba8`). `BlendModeName` is GIMP's name, such as `grain-merge`,
and `BlendMode` is Egami's mode of the same formula, or `null`. `Filters` holds GIMP 3's non-destructive filters: the GEGL
operation and its settings.

## Flattening

Layers composite as GIMP's documents describe: every layer mode (the legacy ones of GIMP 2.8 too), each layer's blend space,
composite space (linear light, the stored encoding, perceptual or CIELAB) and composite mode (union, clip to backdrop, clip to
layer, intersection), opacity, masks, groups and pass-through. The lowest layer of an image or of an isolated group draws as
Normal. Changing a layer's `BlendMode` or `BlendModeName` draws it with Egami's mode on the stored values instead.

The files are written from the published formulas, so a flattening can differ from GIMP's by rounding, and by more where the
documents do not fix a formula. Color conversions assume sRGB primaries and the sRGB curve: a different ICC profile is kept and
not applied.

## What is left out

Loads are lenient unless `RecoveryMode.Strict` is set, and say what they left out in the Warnings:

- Filters are read and kept, not applied.
- Vector and link layers are not drawn.
- A floating selection is not drawn: anchor it in GIMP to keep it.
- Channels other than layer masks, paths, guides and selections are not read.
- A layer mode newer than the reader draws as Normal; the warning names it.
- A damaged layer is not drawn. A file of a newer version than 26 is tried.

bzip2-compressed files (`.xcf.bz2`) and fractal tile compression are not read.

## Untrusted files

Sizes, counts, offsets and decompressed lengths are checked against `SafetyLimits` and the file before anything is allocated.
Groups nest at most 64 deep. The whole file is read into memory.
