# Filters

[!code-csharp[](../../../tests/Egami.DocSamples/Effects.cs#filters)]

| Operation | Does |
| --- | --- |
| `Blur(sigma, colorSpace)` | Gaussian blur, separable; exact up to sigma 100, three box passes above |
| `Blur(sigma, colorSpace, BlurMethod.Fast)` | Gaussian blur in constant time per pixel at any sigma, for shadows, glows and large blurs |
| `BoxBlur(radius)` | Mean of a square, in constant time per pixel whatever the radius |
| `Sharpen(amount, sigma)` | Unsharp mask: adds `amount` times the difference from a Gaussian blur |
| `Convolve(kernel, edge, preserveAlpha)` | Any `ConvolutionKernel`, separable ones in two passes |
| `Median(radius, includeAlpha)` | The median of each channel over a square: removes salt-and-pepper noise, keeps edges |
| `LensBlur(radius, options)` | An out-of-focus lens: points become discs or polygons |
| `BilateralBlur(spatialSigma, rangeSigma)` | Smooths flat areas, keeps edges |
| `MotionBlur(radius, sigma, angle)` | A streak in one direction, as ImageMagick's -motion-blur |
| `RotationalBlur(degrees, center)` | A spin around a point, as ImageMagick's -rotational-blur |
| `ZoomBlur(amount, center)` | Streaks along rays from a point |
| `AddNoise(kind, amount, monochrome, seed)` | ImageMagick's six noise kinds, the same for a seed at any thread count |
| `Despeckle()` | Crimmins' speckle removal, as ImageMagick's -despeckle |
| `Deblur(psf, options)` | Undoes a blur of known shape: soft focus, an out-of-focus lens, camera shake, or a blur Egami applied |
| `Inpaint(mask, options)` | Fills the pixels a mask covers from those around them (scratches, wires, text, blemishes), or with patches of the picture (objects) |

## Large blurs

`Blur(sigma)` computes the exact Gaussian, at a cost that grows with sigma. An opaque 8-bit image blurred on its encoded
values takes faster paths, within a level of the kernel: below sigma 8 the kernel runs in 16-bit fixed point, and from sigma 8
the image is scaled down by 2, 4 or 8, blurred there by Deriche's recursive filter (1993) and scaled back up, whose cost does
not grow with sigma.
`BlurMethod.Fast` runs three box passes per axis whose widths and fractional end weights give exactly the Gaussian's variance
(Gwosdek et al., 2011): its cost does not grow with sigma, and it stays within 50 dB PSNR of the exact blur from sigma 3 up. On
8-bit straight pixel types it runs the passes on a copy scaled down by 2, 4 or 8 from sigma 8, 16 and 32 (24, 48 and 72 in
linear light), which stays within a level of the passes at full size. The glow effects and Egami.Drawing's mask blurs use it too.
In float rasters it counts a NaN sample as 0, and others no further from 0 than 65,504, as `BoxBlur` does.

[!code-csharp[](../../../tests/Egami.DocSamples/Filters.cs#fast-blur)]

## Median and despeckle

`Median` works on the stored values, so 8 and 16-bit results are exactly ImageMagick's `-statistic Median`. Its cost per pixel
does not grow with the radius. `Despeckle` is gentler: it nudges values a level at a time toward their neighbours and leaves edges
alone, exactly as ImageMagick's `-despeckle`.

[!code-csharp[](../../../tests/Egami.DocSamples/Filters.cs#median)]

[!code-csharp[](../../../tests/Egami.DocSamples/Filters.cs#despeckle)]

For heavy salt-and-pepper noise use `Median(1)` or `Median(2)` instead; both keep edges, and both give ImageMagick's pixels.

## Lens and bilateral blur

`LensBlur` convolves with an aperture: a disc, or a polygon of 5 to 12 blades turned by `Rotation`. It works in linear light,
since a lens adds light, and `HighlightGain` brightens light above `HighlightThreshold` before the blur, so small lights bloom into
bright discs; on CMYK the gain applies to the light each ink leaves. It runs by FFT on tiles, so its cost does not grow with the
radius.

[!code-csharp[](../../../tests/Egami.DocSamples/Filters.cs#lens-blur)]

`LensBlur` works in linear light, so bright points stay bright discs instead of gray smudges; `Within` with a mask feathers the
edge between the sharp subject and the blurred background.

`BilateralBlur` weighs each neighbour by its distance and by how different its color is, so noise flattens and edges stay. The
color difference is the root-mean-square difference of red, green and blue on 0..1; on gray images the sigmas mean what
ImageMagick's `-bilateral-blur` means, with its intensity sigma 255 times `rangeSigma`. On CMYK black's squared difference
counts too.

[!code-csharp[](../../../tests/Egami.DocSamples/Filters.cs#bilateral)]

## Deblurring

`Deblur` undoes a blur whose shape is known: its `PointSpread`, where the light of one point landed. `PointSpread.Gaussian(sigma)`
is soft focus and the very kernel `Blur(sigma)` uses; `Disc(radius, blades, rotation)` is an out-of-focus lens, the aperture
`LensBlur` uses; `Motion(length, angle)` is camera shake along a line, a streak through the point with `MotionBlur`'s angles
(clockwise from the x axis, y down); and `FromMotionBlur` and `FromKernel` give exactly what `MotionBlur` and `Convolve` did, so
Egami can undo its own blurs. A spread reaches at most 40 pixels from its point. Deblurring does not find the blur for you, and a
blur that changes across the picture is undone as one blur everywhere.

[!code-csharp[](../../../tests/Egami.DocSamples/Filters.cs#deblur)]

`DeblurMethod.Wiener` is Wiener's filter (1949): it divides the picture's spectrum by the blur's, and holds back where the blur
left less detail than there is noise, so noise is not amplified without bound. It takes the sharp picture's spectrum to fall as
1 / f², as photographs' do, at the level the blurred picture's own gradients imply, and the noise as even across frequencies, its
standard deviation `DeblurOptions.Noise` on the 0..1 scale of the stored values, or measured from the picture by Immerkær's
method (1996) when left `null`. Giving more noise than there is holds the result back toward the blurred picture's own detail;
giving less sharpens more and lets noise and ringing through.

`DeblurMethod.RichardsonLucy` is Richardson's (1972) and Lucy's (1974) method: from the picture itself as the first estimate,
each step blurs the estimate by the spread, divides the picture by it, and multiplies the estimate by that ratio blurred back by
the spread turned around, so the estimate stays non-negative and keeps the picture's sum. `DeblurOptions.Iterations` steps it
takes, 30 by default; more sharpen further and, past a point, fit the noise. After White (1994) each step holds the ratio toward
1 where the picture and the blurred estimate already agree within half the noise. It rings less than Wiener's filter at hard
edges. It runs the blurs directly, in two passes for a spread that is a row times a column such as a Gaussian, so its cost grows
with the spread's size and the steps: on a 12 MP photo, 30 steps of a Gaussian of σ 2 take about 1.6 s on 24 threads.

Wiener's filter runs by FFT on tiles of 64 to 1024 values, laid out from the picture's corner, so its cost does not grow with the blur and the
result is the same on any number of threads. Past the picture's edges each tile reads the picture mirrored; for a spread that is
not its own mirror image, such as a slanted streak, the band along the edges blends toward the picture blurred once more, so the
edges don't ring. Like `LensBlur` it works in linear light by default, as lenses and moving cameras blur light; use
`ColorSpace.Encoded` to undo a blur that was applied to stored values, such as `Blur`'s default. Values are premultiplied, alpha
included, and the result is clamped. On the command line it is the `deblur` step: `egami run in.jpg deblur --motion 15,30 + save
out.jpg`, with `--gaussian`, `--disc`, or `--kernel` and a picture or text file of the spread, `--noise` in levels of 255, and `--method richardson-lucy --iterations 30`.

## Inpainting

`Inpaint` fills the pixels a `Mask` covers from the pixels around them, so a scratch, a wire, a date stamp or a blemish
disappears and the lines and shading around it carry on through. `InpaintMethod.Fast` is Telea's fast marching method (2004): the
hole fills from its edge inward, each pixel from the known pixels within `Radius`, weighted toward those nearest it and along the
direction the fill travels. It suits thin holes best; on a wide one, textures give way to smooth shading.

[!code-csharp[](../../../tests/Egami.DocSamples/Filters.cs#inpaint)]

`InpaintMethod.Patch` is Criminisi, Pérez and Toyama's exemplar-based method (2004), for wider holes: removing a person, a
sign or a logo. The hole fills from its edge inward, one patch of `PatchSize` pixels square at a time, the edge pixel first where
a strong line meets the hole and where more of the patch is known, and each patch copies the unknown part from the wholly known
patch whose known part matches it best. The match also weighs what it would copy against a smooth guess at the hole and, a
little, how far away it lies, so a fragment from elsewhere in the picture (a balloon in the sky, a face in the leaves) does not
end up in the hole just because its edge happens to fit. Texture repeats and lines carry on into the hole, where the fast method
would smooth them away. The search runs coarse to fine: on a small copy of the picture it compares every patch (or those within `SearchRadius`),
and on each larger copy only a few pixels around the match found on the smaller one, so a 1 % hole in a 12 MP photo fills in
well under a second. A larger patch keeps bigger structures together; a smaller one follows detail. Where no patch of the
picture is wholly known, the fast method fills instead.

[!code-csharp[](../../../tests/Egami.DocSamples/Filters.cs#inpaint-patch)]

Any coverage above 0 makes a pixel part of the hole; once filled, each pixel is mixed with its original by its coverage, so a
soft mask edge blends, and pixels the mask does not cover never change. `Grow` widens the hole first, to take in the fringe a
mask drawn tight to an object leaves. With the fast method each connected part of the hole fills on its own from what is around
it, so parts fill in parallel and the result is the same at any thread count. Filling works on premultiplied values, alpha
included, so transparent surroundings don't bleed their hidden color in. A mask over the whole picture leaves it unchanged, as
nothing is known to fill from. On the command line it is the `inpaint` step: `egami run in.jpg inpaint mask.png --radius 5 +
save out.jpg`, or `--method patch --patch-size 9` for the patch method.

## Directional blurs

`MotionBlur` takes ImageMagick's parameters: 2⌈radius⌉ + 1 samples along `angle` (clockwise, y down), weighted by a Gaussian of
`sigma`. Egami reads between pixels bilinearly where ImageMagick rounds to the nearest pixel, so diagonal streaks are smoother.
`RotationalBlur` and `ZoomBlur` take about one sample per pixel of path; their center is in pixels, with pixel centers at +0.5.

[!code-csharp[](../../../tests/Egami.DocSamples/Filters.cs#directional)]

## Noise

`AddNoise` adds ImageMagick's `+noise` kinds to red, green and blue, never alpha, with `amount` as ImageMagick's `-attenuate`.
Each value's noise is a hash of the seed, frame and position, so the same seed gives the same pixels at any thread count, and
inside `Within` an area gets the noise the whole image would get there. A gray value gets one noise, as with `monochrome`.

[!code-csharp[](../../../tests/Egami.DocSamples/Filters.cs#noise)]

The grain depends only on the seed and the pixel's position, so a batch of frames with the same seed grains alike.

## Edges

`EdgeMode` says what a kernel sees past the border: `Clamp` repeats the edge pixel (the default), `Mirror` reflects the image,
`Wrap` tiles it, and `Transparent` treats it as transparent black. The filters above repeat the edge pixel, as ImageMagick's
default virtual pixel does.

## Alpha

Blurs work on premultiplied values internally, so transparent pixels do not bleed their color into opaque ones.
`preserveAlpha: true` keeps the alpha channel as it was, for effects that should only change color. `Median` and `Despeckle`
keep alpha unless asked; `AddNoise` never touches it.

## Run it

[`samples/Filters`](https://github.com/inexin/Egami/tree/main/samples/Filters) is a console app that does what this guide shows on the bundled
images: `dotnet run --project samples/Filters` writes its results to `./output`.
