# Lottie animations

Egami.VectorFormats plays [Lottie](https://lottie.github.io) animations, the JSON files After Effects exporters such as
Bodymovin write. It draws any moment at any size through Egami.Drawing's canvas, so shapes stay vectors on a PDF page or in SVG
output, and it turns an animation into an animated raster for GIF, APNG or WebP. It only reads and draws, and it is fully
managed. The reader follows the Lottie 1.0.1 specification.

## Loading

`LottieAnimation.Load` reads a file, a stream or bytes in memory. `Size` is in pixels, `FrameRate` and `Duration` come from the
file, `Markers` lists its named moments and `SlotIds` the values it lets a theme replace.

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#lottie)]

An animation does not change once loaded, so threads may draw from one at the same time. A file that is not a Lottie animation
throws a `CorruptDataException`; a file that passes a safety limit (`LottieLoadOptions.Context`) throws a
`LimitExceededException`.

## Frames

`Rasterize` draws one moment. `RasterizeAnimation` returns a raster with a frame for each moment, its delays and loop count set,
so saving it writes an animation. By default it draws the whole animation at the file's frame rate, 30 a second at most, and
merges frames that look alike into one that shows longer.

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#lottie-animation)]

`RenderFrames` hands the frames over one at a time:

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#lottie-frames)]

`Draw` puts a moment on any canvas:

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#lottie-draw)]

## Pictures outside the file, and `Raster.Load`

Image layers usually embed their pictures. A picture the file only names is opened through `LottieLoadOptions.Resolver`, and not
at all without one. `VectorFormat.Lottie` registers the format, so `Raster.Load` reads `.json` animations; a file counts as
Lottie when its first 4 KB hold Lottie's keys, and loading it this way never opens anything outside it.

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#lottie-resolver)]

## What is drawn

- Shape, solid, image, text, null and precomposition layers, with parents, time ranges, time stretch and time remap.
- Rectangles, ellipses, stars, polygons and Bézier paths, in groups with their own transforms and opacity.
- Fills and strokes, solid or with linear and radial gradients; line widths, caps, joins, miter limits and dashes.
- Trim paths, repeaters, merge paths, offset paths, zigzags, rounded corners, pucker and bloat.
- Masks (add, subtract, intersect, lighten, darken, difference; inverted, with opacity, expansion and feather) and track
  mattes (alpha and luma, plain and inverted).
- Blend modes on layers and shape groups.
- Keyframes with easing, holds, curved motion paths and auto-orientation.
- Slots, with the values the file gives them.
- Ten effects: Fill, Tint, Tritone, Stroke (along the layer's masks), Drop Shadow, Gaussian Blur, Levels, Levels
  (Individual Controls), Radial Wipe and Transform.
- The `loopOut` and `loopIn` expressions (cycle, ping-pong, offset and continue, and their `Duration` forms). Egami repeats
  the keyframes itself; no script runs.

## Text

Text layers draw point and box text, justified, with tracking, line height, baseline shift, fill and stroke, and animators
that move, turn, scale, skew, fade and recolour it letter by letter, word by word or line by line.

A file that carries the outlines of its characters is drawn with them. Otherwise the text is set in the font the file names,
from `LottieLoadOptions.Fonts` when you give a `FontCollection` and from the installed fonts when you do not, with fallback
to installed fonts for characters it lacks.

## What is left out

Each of these is a warning with a `Lottie.*` id in `Warnings` (the [diagnostics catalog](../diagnostics.md) lists them):

- Every other expression, a `loopOut` with more script around it too. Egami never runs a script; the property keeps its
  keyframes.
- 3D layers are drawn flat, and the 3D turns of letters are left out.
- Text on a path is drawn straight. Characters drawn from pictures or compositions are left out.
- Other effects, twist and layer styles are not drawn. A blur ignores its "repeat edge pixels" setting.
