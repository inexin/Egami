# Lottie animations

Egami.VectorFormats plays [Lottie](https://lottie.github.io) animations, the JSON files After Effects exporters such as
Bodymovin write, alone or packed: `.json`, [dotLottie](https://dotlottie.io) packages (`.lottie`) and Telegram's animated
stickers (`.tgs`). It draws any moment at any size through Egami.Drawing's canvas, so shapes stay vectors on a PDF page or in SVG
output, and it turns an animation into an animated raster for GIF, APNG or WebP. It only reads and draws, and it is fully
managed. The reader follows the Lottie 1.0.1 specification.

## Loading

`LottieAnimation.Load` reads a file, a stream or bytes in memory. `Size` is in pixels, `FrameRate` and `Duration` come from the
file, `Markers` lists its named moments and `SlotIds` the values it lets a theme or your app replace.

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#lottie)]

An animation does not change once loaded, so threads may draw from one at the same time. A file that is not a Lottie animation
throws a `CorruptDataException`; a file that passes a safety limit (`LottieLoadOptions.Context`) throws a
`LimitExceededException`.

Drawing is limited too. The layers that effects, opacity, masks and precompositions open at one time may hold 64 million
pixels, or 32 times the picture where that is more, a drop shadow's working buffer counted with them, so stacked blurs or
shadows of what lies very far off that would pass it throw a `LimitExceededException` instead of taking the memory. Their
memory together is held to `SafetyLimits.MaxTotalBytes` too, which a very large picture in a deep pixel type reaches first.
A pixel of a layer counts as the raster that holds it: 4 bytes over 8-bit pixels, 16 over deeper ones and in a soft mask or
matte, and twice that and 4 more for a layer merged with a blend mode. On an `InkCanvas` it counts as its plates and the alpha
plane at their depth. Where `Draw` is given a canvas that draws on no raster, a pixel counts as four bytes.

## Packages, themes and slots

A `.tgs` file is gzipped Lottie and loads like any animation. A `.lottie` package is a ZIP of one or more animations with their
pictures, fonts and themes; both its version 1 and version 2 layouts are read. `AnimationIds` and `ThemeIds` list what it holds,
`LottieLoadOptions.AnimationId` and `ThemeId` choose, and without them the manifest's first animation and its starting theme are
used (`ThemeId = ""` applies none). The background colour a manifest may give an animation is not drawn; give one as
`LottieRenderOptions.Background`.

A slot is a named value the animation leaves open: a colour, a number, a pair, a gradient, a text or a picture. A theme gives
slots values, and `LottieLoadOptions.Slots` does the same from your app, for any animation that has them. A value of the app's
that nothing in the file takes is a `Lottie.Slot` warning.

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#lottie-slots)]

A package's fonts are tried before yours and the installed ones. What it unpacks counts together against the context's
`SafetyLimits.MaxTotalBytes`.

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

Image layers usually embed their pictures, or a package holds them. A picture the file only names is opened through
`LottieLoadOptions.Resolver`, and not at all without one. `VectorFormat.Lottie` registers the format, so `Raster.Load` reads
animations: a `.json` file counts as Lottie when its first 4 KB hold Lottie's keys, a gzip file when what it unpacks to does,
and a ZIP when it starts with a dotLottie manifest or animation. Loading this way never opens anything outside the file.

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#lottie-resolver)]

`LottieDecodeOptions` chooses the animation, theme, slot values, scale and frame rate, or one moment:

[!code-csharp[](../../../tests/Egami.DocSamples/VectorFormats.cs#lottie-format)]

The `egami` tool reads the same files: `egami info` lists their animations, themes, slots and markers, and `egami convert`
takes `--animation`, `--theme`, `--slot name=value`, `--at` and `--animate`.

## What is drawn

- Shape, solid, image, text, null and precomposition layers, with parents, time ranges, time stretch and time remap.
- Rectangles, ellipses, stars, polygons and Bézier paths, in groups with their own transforms and opacity.
- Fills and strokes, solid or with linear and radial gradients; line widths, caps, joins, miter limits and dashes.
- Trim paths, repeaters, merge paths, offset paths, zigzags, rounded corners, pucker and bloat.
- Masks (add, subtract, intersect, lighten, darken, difference; inverted, with opacity, expansion and feather) and track
  mattes (alpha and luma, plain and inverted).
- Blend modes on layers and shape groups.
- Keyframes with easing, holds, curved motion paths and auto-orientation.
- Slots, with the values the file, a theme or your app gives them.
- Ten effects: Fill, Tint, Tritone, Stroke (along the layer's masks), Drop Shadow, Gaussian Blur, Levels, Levels
  (Individual Controls), Radial Wipe and Transform.
- The `loopOut` and `loopIn` expressions (cycle, ping-pong, offset and continue, and their `Duration` forms). Egami repeats
  the keyframes itself; no script runs. A shape path only repeats its keyframes: offset and continue are warned of there.

## Text

Text layers draw point and box text, justified, with tracking, line height, baseline shift, fill and stroke, and animators
that move, turn, scale, skew, fade and recolour it letter by letter, word by word or line by line.

A file that carries the outlines of its characters is drawn with them. Otherwise the text is set in the font the file names,
from `LottieLoadOptions.Fonts` when you give a `FontCollection` and from the installed fonts when you do not, with fallback
to installed fonts for characters it lacks.

## What is left out

Each of these is a warning with a `Lottie.*` id in `Warnings` (the [diagnostics catalog](../diagnostics.md) lists them):

- Every other expression, a `loopOut` with more script around it too. Egami never runs a script; the property keeps its
  keyframes. A loop on a layer's text is left out the same way.
- 3D layers are drawn flat, and the 3D turns of letters are left out.
- Text on a path is drawn straight. Characters drawn from pictures or compositions are left out.
- Other effects, twist and layer styles are not drawn. A blur ignores its "repeat edge pixels" setting.
