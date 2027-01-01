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
the image's header and decodes no pixels; a compressed file is decompressed only as far as that.

Values of more than 8 bits in files before version 12 are read as little-endian, the byte order of the machines that wrote
nearly all of them; from version 12 they are big-endian.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#xcf)]

## Layers

`LayeredImage.ReadLayers` reads every layer and group with its pixels, mask, place and settings; see the
[layered files guide](../guides/layered-files.md) for the `LayeredDocument` they share. A layer's pixels are of the image's own kind (`Rgb8`,
`Gray16`, `RgbF32` and so on; indexed layers as `Rgb8` or `Rgba8`). `BlendModeName` is GIMP's name, such as `grain-merge`,
and `BlendMode` is Egami's mode of the same formula, or `null`. `Filters` holds GIMP 3's non-destructive filters in the order
GIMP applies them: the GEGL operation and its settings.

## Flattening

Layers composite as GIMP's documents describe: every layer mode (the legacy ones of GIMP 2.8 too), each layer's blend space,
composite space (linear light, the stored encoding, perceptual or CIELAB) and composite mode (union, clip to backdrop, clip to
layer, intersection), opacity, masks, groups and pass-through. The lowest layer of an image or of an isolated group draws as
Normal. Changing a layer's `BlendMode` or `BlendModeName` draws it with Egami's mode on the stored values instead.

The files are written from the published formulas, so a flattening can differ from GIMP's by rounding, and by more where the
documents do not fix a formula. Against GIMP 3.2's exports of test files, modes and spaces match within 1 in 255, except
Dissolve (another random pattern), LCh hue over gray layer pixels, and a few pixels far out of gamut in Multiply blended in
CIELAB. Color conversions assume sRGB primaries and the sRGB curve: a different ICC profile is kept and
not applied.

## Filters

A flattening applies these filters of layers and groups, with their opacity and the selection they were added with, in the
space GIMP works in for each:

| Filter | Operation | Works on |
| --- | --- | --- |
| Gaussian blur | `gegl:gaussian-blur` | linear light |
| Drop shadow | `gegl:dropshadow` (grown as a circle) | linear light |
| Levels | `gimp:levels` | linear light or sRGB values, as its setting says |
| Curves | `gimp:curves` | linear light or sRGB values, as its setting says |
| Hue-saturation | `gimp:hue-saturation` | sRGB values |
| Brightness-contrast | `gimp:brightness-contrast` | linear light |
| Invert | `gegl:invert-linear`, `gegl:invert-gamma` | the space the name says |
| Desaturate | `gimp:desaturate` | as its mode says |

Color filters match GIMP 3.2's export within 1 in 255. A blur or a drop shadow differs more at edges, by 45 dB PSNR or
better in the test files. Any other filter, and a filter given a blend mode, is left out and named in a warning.

## What is left out

Loads are lenient unless `RecoveryMode.Strict` is set, and say what they left out in the Warnings:

- Filters other than those [above](#filters) are not applied.
- Vector and link layers are not drawn.
- A floating selection is not drawn: anchor it in GIMP to keep it.
- Channels other than layer masks, paths, guides and selections are not read.
- A layer mode newer than the reader draws as Normal; the warning names it.
- A damaged layer is not drawn. A file of a newer version than 26 is tried.

bzip2-compressed files (`.xcf.bz2`) and fractal tile compression are not read.

## Untrusted files

Sizes, counts, offsets and decompressed lengths are checked against `SafetyLimits` and the file before anything is allocated.
Groups nest at most 64 deep. The whole file is read into memory, and what a compressed file decompresses to counts against
`MaxTotalBytes`, as do the canvases and the buffers filters work in. The pixels layers' filters work through are limited to 64 times `MaxPixels`, a filter that does more for a pixel (a
blur's taps, the rows of a grown shadow) counting for more; past it the load throws `LimitExceededException`.
