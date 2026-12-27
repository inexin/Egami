# HDR images

HDR images hold light brighter than SDR white. Egami loads HDR pixels as linear light in floating point, unclamped, with 1.0 as
reference white (203 cd/m²), the same scale the [color management](color-management.md) guide's tone mapping and HDR metadata
use. Radiance (.hdr) and OpenEXR (.exr) files hold such pixels directly; see the [Radiance](../formats/radiance.md) and
[OpenEXR](../formats/openexr.md) pages. Phone photos carry HDR as a gain map beside an SDR picture, which this guide covers. PQ and
HLG images are covered with their formats: [AVIF](../formats/avif.md), [HEIC](../formats/heic.md) and [JPEG XL](../formats/jxl.md).

## Gain maps

An Ultra HDR JPEG, as Android phones, Chrome and Photoshop write it, is an SDR picture any viewer shows, followed (through
[MPF](../formats/jpeg.md#multi-picture-jpeg-files)) by a gain map: how much brighter each part of the picture is in the HDR rendition. ISO 21496-1, Adobe's hdrgm XMP (Ultra
HDR 1.0) and Apple's HDRGainMap are three ways of writing the same idea down; `GainMapFormat` says which a file used, and
`GainMapInfo` holds its values, in log2 units as the standards give them. A load gives the SDR picture as stored, with the map in
`RasterMetadata.GainMap` as a `GainMap` (`GainMapValues` per channel); a damaged map is dropped with `Jpeg.GainMapDropped`.

`ReaderOptions.Hdr` asks for the HDR rendition instead: `HdrDecode.Headroom` is how much brighter than SDR white the display can
go (or the map's full capacity), and the load gives linear `RgbaF16`, within about 1% of libultrahdr's decode.
`GainMap.Apply` does the same for a raster in hand. Both keep the picture's alpha, and work in the alternate picture's primaries
where the map says so.

[!code-csharp[](../../../tests/Egami.DocSamples/Hdr.cs#gain-map)]

Saving as JPEG writes the map back, in both metadata forms, as Skia and libultrahdr write them. Crops, turns, flips and resizes
move the map with the picture; operations that change pixel values drop it (`Operation.GainMapDropped`), as do other formats
(`Save.GainMapDropped`) and `JpegWriterOptions.KeepGainMap = false`.

[!code-csharp[](../../../tests/Egami.DocSamples/Hdr.cs#gain-map-keep)]

To write an HDR raster as Ultra HDR, set `JpegWriterOptions.GainMap`: the raster is tone mapped to the SDR picture and
`GainMap.Create` makes the map that brings it back. `GainMapOptions` has libultrahdr's defaults (a full-size, color map, gamma 1,
quality 95; `Offset` is zero or more) and each can be changed; `Create` also takes an SDR rendition you graded yourself.

[!code-csharp[](../../../tests/Egami.DocSamples/Hdr.cs#gain-map-write)]

JPEG XL holds HDR pixels itself, so `JxlWriterOptions.GainMap` turns the map around: the HDR raster stays the base image, written
as it would be without the option, and the map (`GainMapInfo.BaseRenditionIsHdr`) takes it down to its BT.2390 tone map, the
SDR rendition, whose color encoding goes in the jhgm box with it. HDR displays show the base; `HdrDecode.Headroom = 1` gives
the SDR rendition, and headrooms in between a mix. The map is stored lossless, so `GainMapOptions.Quality` does not apply; the
other options do. A plain load gives the HDR base with the map in `RasterMetadata.GainMap`.

[!code-csharp[](../../../tests/Egami.DocSamples/Hdr.cs#gain-map-write-jxl)]

## Adaptive HDR metadata (SMPTE ST 2094-50)

An HDR picture can carry a small curve, chosen by its maker, that says how to show it on a screen with less or more room above
white. `HdrMetadata.AdaptiveToneMap` holds it: `AdaptiveToneMap` reads and writes the standard's bytes, and its
`HeadroomCurve` tone maps a linear color to a screen's headroom (in stops above reference white: 0 is SDR). The curve is built
from up to four `HeadroomAlternate` renderings, or is the standard's ready-made one (`HeadroomCurve.Standard`).
Each rendering's gain is a `GainCurve` through `GainCurvePoint` values (a position, a gain in stops and a slope);
`GainCurve.WithAutomaticSlopes` works the slopes out.

JPEG, PNG, WebP, TIFF, JPEG XL, AVIF and HEIC files carry the curve in their ICC profile, in the `HAGC` tag of the ICC.1
amendment "Headroom Adaptive Gain Curve Tag and Type". Loading puts it in `Metadata.Hdr.AdaptiveToneMap`; saving writes what is
there into the profile, so setting it adds a curve and clearing it removes one, with `Save` or `Raster.EditMetadata`.

- A raster with a curve and no ICC profile gets one made from its colors when saved. Only RGB profiles hold the tag, so a gray
  or CMYK picture is saved without the curve.
- A profile holding a curve is marked as embedded and tied to its picture, and `OmitSrgbProfile` does not drop it.
- A curve that is broken or needs a newer version is ignored; the profile keeps its bytes.
- Crop, resize and color conversion keep the curve. Converting HDR to SDR, tone mapping and applying the curve remove it.
- From PNG, Egami also reads the `haTM` chunk (the curve on its own, which wins over the profile's), `hRWL`
  (`HdrMetadata.ReferenceWhiteLevel`) and signed `cHRM` values. It writes none of the three.

[!code-csharp[](../../../tests/Egami.DocSamples/ColorManagement.cs#adaptive-tone-map-file)]

### Following the curve

Color conversion (`ConvertColor`, `ColorTransformOptions`), `ToneMap` and `YuvRaster.ToneMap` follow a picture's curve by
default. Loading and saving leave the pixels as they are.

- `ColorTransformOptions.TargetHeadroom` is the screen converted for, in stops. Not set, it is 0 for an SDR target, and an
  HDR target keeps the picture as stored, curve and all. A picture coded for SDR keeps its pixels and its curve too, unless a
  headroom is given; linear light with a baseline headroom above 0 is brought down on its way to a coded SDR encoding.
- The curve replaces `ToneMapping`: at a headroom the gains of the renderings around it are blended, and what is still above
  it is clipped toward its luminance. `FollowHeadroomCurve = false`, or `ToneMapping.Clip`, turns the curve off.
- The curve works around its own reference white. An HLG picture takes the BT.2100 system gamma on luminance on this path,
  as the standard asks; without a curve Egami applies it to each channel.
- `ToneMap` follows it where the pixels are linear light, such as after a conversion from PQ or HLG to a linear encoding with
  `ToneMapping.Clip`, which keeps the curve.
- `YuvRaster.ToneMap` follows it through the same steps; its result is SDR, so it takes no headroom.
- A picture without a curve converts as before. `TargetHeadroom` tone maps an HDR one to that headroom.

[!code-csharp[](../../../tests/Egami.DocSamples/ColorManagement.cs#follow-headroom-curve)]

### The curve itself

Its bytes and its maths:

[!code-csharp[](../../../tests/Egami.DocSamples/ColorManagement.cs#adaptive-tone-map)]

## Saving HDR to an SDR format

PNG, JPEG and the other 8 and 16-bit formats hold 0 to 1. Saving a floating-point raster to them clamps, as other libraries do;
when the raster holds light above reference white, the save also reports `Save.HdrClipped`, naming `ToneMap`, which rolls the
highlights off instead of cutting them.

## Recipes

Short answers to common tasks in this area. Each one compiles and runs in Egami's test run.

### Show an Ultra HDR photo as HDR

[!code-csharp[](../../../tests/Egami.DocSamples/Hdr.cs#cookbook-ultrahdr-view)]

The gain map is applied for the display's headroom: 1 gives the SDR picture, and the map's own capacity (leave `Headroom` null)
the full HDR rendition.

### Make an Ultra HDR JPEG from an OpenEXR render

[!code-csharp[](../../../tests/Egami.DocSamples/Hdr.cs#cookbook-exr-to-ultrahdr)]

The SDR picture is the render tone mapped with BT.2390; the gain map, half the size here, brings the HDR render back.
