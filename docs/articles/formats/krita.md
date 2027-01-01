# Krita

`KritaFormat` in Egami.Formats.Extended reads Krita's `.kra` and `.krz` files and does not write them. Register it with
`WithKrita()`, or with every stable format through `WithExtendedFormats()`.

Krita publishes no full specification of its files. The reader follows the Krita manual, KDE's "Tile Data Format" page, the
LZF block format and public descriptions of the layer tree, and is checked against files Krita 5.3 wrote.

## Loading

Load gives `mergedimage.png`, the picture Krita stored, so an image looks as it did when it was saved. A `.krz`, or a file
whose picture is damaged, loads as its flattened layers, at the image's depth and color model with alpha: `Rgba8`,
`GrayAlpha8`, `Rgba16`, `GrayAlpha16` or, for half and float images, `RgbaF32`. CMYK, Lab, XYZ and YCbCr documents load only
from the stored picture. Probe reads headers and decodes no pixels.

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#krita)]

## Layers

`LayeredImage.ReadLayers` reads the layer tree into a `LayeredDocument` (see [OpenRaster](openraster.md#layers) for the
API): paint layers and groups with their names, opacity, visibility, place, blend mode, pass-through, inherit alpha
(`IsClipped`) and transparency masks (see the [layered files guide](../guides/layered-files.md)). An animated layer gives its first frame. The image's ICC profile is kept in
`Metadata` and not applied.

Filter layers and filter masks are kept in `LayeredLayer.Filters`, each a `LayeredFilter` with its settings.

## Filters

A flattening of the layers applies these filter masks and filter layers, on the stored values of the layer's color space,
with their selections:

| Filter | `filtername` | Settings applied |
| --- | --- | --- |
| Gaussian blur | `gaussian blur` | both radii |
| Levels | `levels` | lightness, or each channel |
| Curves | `perchannel` | red, green, blue, alpha and all colors; a curve with a corner point is not applied |
| Hue-saturation | `hsvadjustment` | HSV and HSL, and colorize |
| Invert | `invert` | |
| Desaturate | `desaturate` | all six types |

Krita 5.3 has no brightness-contrast filter, and its drop shadow is a layer style, which is not applied. Levels, curves and
hue-saturation of gray images are not applied. A filter layer must use the `copy` or `normal` mode.

The results match Krita 5.3's export within 2 in 255, except levels on lightness in 8-bit images, where Krita's conversion
differs: by up to 32 in 255 on saturated colors with moderate settings, and far more where a setting is extreme. Any other
filter is left out and named in a warning. A load that has the stored picture does not flatten, and needs none of this.

## Blend modes

A `compositeop` whose formula Egami's `BlendMode` has draws with it: `normal`, `multiply`, `screen`, `overlay`, `darken`,
`lighten`, `dodge`, `burn`, `hard_light`, `soft_light_svg`, `diff`, `equivalence`, `exclusion`, `add`, `linear_dodge`,
`subtract`, `divide`, `linear_burn`, `linear light`, `vivid_light`, `pin_light`, `darker color`,
`lighter color`, `dissolve`, `hue`, `saturation`, `color`, `luminize`, `erase`, `behind`, `destination-in`,
`destination-atop` and `copy`. `soft_light` (Photoshop's), `hard_mix_photoshop`, `allanon`, `geometric_mean`, `grain_extract` and `grain_merge`
are drawn too, for Krita files only. Any other draws as Normal; the warning names it. `BlendModeName` keeps Krita's name.

Blending is on the stored values. The color modes (`hue`, `saturation`, `color`, `luminize`, `darker color`,
`lighter color`) weigh channels by Rec. 601's luma, as Krita does. In float documents `add`, `subtract` and `linear light`
are not cut off at 0 and 1 before compositing. A pass-through group's layers draw as if there were no group: each takes its
opacity and inherit alpha, and its masks and filter masks do nothing.

Against the pictures Krita 5.3 stored, 16-bit and float documents match within a step of 8 bits, and 8-bit ones too where
pixels are opaque, give or take 2. Where they are partly transparent, Krita's integer rounding can put a color a few steps
off (more at an alpha near 0). Dissolve's random pattern is Egami's own.

## What is left out

Loads are lenient unless `RecoveryMode.Strict` is set, and say what they left out in the Warnings:

- Fill, vector, clone and file layers and transform masks are not drawn.
- Filters other than those [above](#filters) are not applied.
- Layers in CMYK, Lab, XYZ or YCbCr have no pixels.
- A layer or mask whose data is missing or damaged is not drawn.
- A damaged ICC profile is left out.

## Untrusted files

Entries are read by name into memory and never written to disk. The image, each entry's size, tile headers, decompressed
tiles, layers and the flattening canvases are checked against `SafetyLimits` before they are allocated. Layers nest at most
64 deep. The buffers filters work in count against `MaxTotalBytes` with the canvases. The pixels layers' filters work through are limited to 64 times `MaxPixels`, a filter that does more for a pixel (a
blur's taps, the rows of a grown shadow) counting for more; past it the load throws `LimitExceededException`. What one load decompresses, an entry counted again each time it is read, is limited to 32
times `MaxTotalBytes`. `maindoc.xml`'s DTD is ignored and nothing outside the file is fetched. The whole file is held in memory while it is
read.
