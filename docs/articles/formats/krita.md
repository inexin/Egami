# Krita

`KritaFormat` in Egami.Formats.Extended reads Krita's `.kra` and `.krz` files and does not write them. Register it with
`WithKrita()`, or with every stable format through `WithExtendedFormats()`.

Krita publishes no full specification of its files. The reader follows the Krita manual, KDE's "Tile Data Format" page, the
LZF block format and public descriptions of the layer tree. It has not yet been checked against files Krita wrote, so treat
it as early: please report a file it reads wrongly.

## Loading

Load gives `mergedimage.png`, the picture Krita stored, so an image looks as it did when it was saved. A `.krz`, or a file
whose picture is damaged, loads as its flattened layers, at the image's depth and color model with alpha: `Rgba8`,
`GrayAlpha8`, `Rgba16`, `GrayAlpha16` or, for half and float images, `RgbaF32`. CMYK, Lab, XYZ and YCbCr documents load only
from the stored picture. Probe reads headers and decodes no pixels.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#krita)]

## Layers

`LayeredImage.ReadLayers` reads the layer tree into a `LayeredDocument` (see [OpenRaster](openraster.md#layers) for the
API): paint layers and groups with their names, opacity, visibility, place, blend mode, pass-through, inherit alpha
(`IsClipped`) and transparency masks. An animated layer gives its first frame. The image's ICC profile is kept in
`Metadata` and not applied.

Filter layers and filter masks are kept in `LayeredLayer.Filters`, each a `LayeredFilter` with its settings, and not applied: a warning names each.

## Blend modes

A `compositeop` whose formula Egami's `BlendMode` has draws with it: `normal`, `multiply`, `screen`, `overlay`, `darken`,
`lighten`, `dodge`, `burn`, `hard_light`, `soft_light_svg`, `diff`, `equivalence`, `exclusion`, `add`, `linear_dodge`,
`subtract`, `divide`, `linear_burn`, `linear light`, `vivid_light`, `pin_light`, `darker color`,
`lighter color`, `dissolve`, `hue`, `saturation`, `color`, `luminize`, `erase`, `behind`, `destination-in`,
`destination-atop` and `copy`. `soft_light` (Photoshop's), `hard_mix_photoshop`, `allanon`, `geometric_mean`, `grain_extract` and `grain_merge`
are drawn too, for Krita files only. Any other draws as Normal; the warning names it. `BlendModeName` keeps Krita's name.

Blending is on the stored values. Krita's "Color" family weighs the channels slightly differently from Egami's.

## What is left out

Loads are lenient unless `RecoveryMode.Strict` is set, and say what they left out in the Warnings:

- Fill, vector, clone and file layers and transform masks are not drawn.
- Filter layers and filter masks are not applied.
- Layers in CMYK, Lab, XYZ or YCbCr have no pixels.
- A layer or mask whose data is missing or damaged is not drawn.

## Untrusted files

Entries are read by name into memory and never written to disk. The image, each entry's size, tile headers, decompressed
tiles, layers and the flattening canvases are checked against `SafetyLimits` before they are allocated. Layers nest at most
64 deep. `maindoc.xml`'s DTD is ignored and nothing outside the file is fetched. The whole file is held in memory while it is
read.
