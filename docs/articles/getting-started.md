# Getting started

Egami loads, edits and saves images in .NET 10, in fully managed code. This page takes you from install to a saved file.

## Install

```sh
dotnet add package Egami
```

One package holds everything: every format, operation and pixel type. It has no dependencies and works with trimming and
Native AOT.

## Load, edit, save

[!code-csharp[](../../tests/Egami.DocSamples/GettingStarted.cs#load-edit-save)]

`Raster.Load` detects the format from the file's first bytes and returns a `Raster` in the pixel type that holds the file without
loss. `Apply` runs a chain of operations in place. `Save` picks the writer from the file extension; to save to a stream, name
the format, as in `image.Save(stream, "png")` (see [Choosing a format](#choosing-a-format)).

## Pixel types

A raster is a grid of one pixel type, such as `Rgba8` (8-bit red, green, blue and alpha) or `Gray16`. Ask for the type you want
to work in, and rows come back as spans of it.

[!code-csharp[](../../tests/Egami.DocSamples/GettingStarted.cs#pixel-types)]

| Type | Channels | Typical use |
| --- | --- | --- |
| `Rgba8`, `Bgra8` | 8-bit color with alpha | The default working type; interop with Windows and GPU buffers |
| `Rgb8`, `Bgr8` | 8-bit color | Photos without alpha |
| `Argb8`, `Abgr8` | 8-bit color with alpha first | Interop with alpha-first buffers |
| `Alpha8` | Alpha only | Masks and glyph coverage |
| `Gray8`, `Gray16`, `GrayAlpha8`, `GrayAlpha16` | Gray | Grayscale images and masks |
| `Rgba16`, `Rgb16` | 16-bit color, with or without alpha | 16-bit PNG and PPM |
| `RgbaF32`, `RgbF32`, `GrayF32` | 32-bit float color or gray | High-precision processing, PFM, depth maps |
| `RgbaF16` | 16-bit half-float color with alpha | HDR and GPU textures |
| `Bgr565`, `Bgra4444`, `Rgb10A2` | Packed 16 and 32-bit color | Embedded displays, legacy textures, 10-bit displays |
| `Bgr555`, `Bgra5551` | Packed 5-5-5 color, with a 1-bit alpha | 16-bit BMP and TGA, GDI+ 16-bit bitmaps |
| `Cmyk8`, `Cmyk16` | Cyan, magenta, yellow and black ink | CMYK JPEG, TIFF and PSD |
| `PremulRgba8`, `PremulBgra8`, `PremulRgbaF32` | Color premultiplied by alpha | Compositing; Windows and GPU surfaces |

Values are sRGB-encoded with straight (not premultiplied) alpha, except in the `Premul` types, which store color multiplied by
alpha; their conversions still take and return straight colors, and resize, blur, rotation and `DrawImage` run on them without
multiplying first. `raster.As<TPixel>()` converts a whole raster;
`PixelConvert.Convert` converts a span.

## Disposal

[!code-csharp[](../../tests/Egami.DocSamples/GettingStarted.cs#disposal)]

Pixel memory comes from a pool, not the garbage-collected heap, so a raster you forget to dispose holds its memory until the next
collection. A row span does not keep its raster alive: while you use one, hold the raster in a `using`, or call
`GC.KeepAlive(raster)` after the last use. Methods that return a new raster say so in their name: `Copy`, `As` and `Derive`.

## Sync and async

[!code-csharp[](../../tests/Egami.DocSamples/GettingStarted.cs#async)]

`Save`, `SaveAsync`, `SaveAll` and `Transcode` also take an `IProgress<SaveProgress>` and a `CancellationToken`, in the same
shape as Egami.Video's `MediaProgress`: a report as the save starts, at most one every 250 ms, then a final one with
`IsFinal` set and a `Fraction` of 1. Row-by-row formats count the rows they have written; AVIF, lossy JPEG XL and lossy WebP
count their own work; the rest report only as they start and end.

[!code-csharp[](../../tests/Egami.DocSamples/GettingStarted.cs#save-progress)]

## Choosing a format

[!code-csharp[](../../tests/Egami.DocSamples/GettingStarted.cs#choosing-a-format)]

| Use | Format |
| --- | --- |
| Photos for the web | JPEG (or PNG when you need alpha) |
| Screenshots, diagrams, anything with sharp edges or alpha | PNG |
| Short animations | GIF for reach, APNG for full color and alpha |
| Fast lossless storage | QOI |
| Interchange with older tools | BMP, TGA, PNM |

Next: the [guides](guides/index.md) explain each area in order, starting with [pixel types](guides/pixel-types.md) and
[formats](formats/index.md), many ending with recipes for common tasks.
