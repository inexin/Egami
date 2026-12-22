# Egami.Video.Drawing: guide for coding agents

Egami.Video.Drawing burns subtitles into video: it draws the cues of an Egami.Video `SubtitleDocument` (SRT, WebVTT, ASS, SSA)
and Blu-ray, DVD and DVB picture subtitles (`PictureSubtitles`), into `YuvVideoFrame` planes in the frame's own matrix and bit depth, HDR included, or onto a `Raster<Rgba8>`, laid out with
Egami.Fonts as libass lays them out, with ASS `\pos`, `\move`, `\fad` and collision stacking, and WebVTT cue settings,
regions and `::cue` CSS. Full ASS override tags are drawn as libass draws them: `\t`, karaoke, clips, 3D turns and `\org`,
shears, blur and drawings. It is in preview: vertical WebVTT cues and ruby come later, and are reported as warnings meanwhile.

Namespaces: `Egami.Video.Subtitles.Rendering` (`SubtitleRenderer`, `SubtitleRenderOptions`, `PictureFit`, `SubtitleBurnIn`), with
`Egami.Video`, `Egami.Video.Subtitles` and `Egami.Pixels`.

{{shared}}

## Entry points

- `new SubtitleRenderer(document, options, context)`: draws with `Draw(YuvVideoFrame)` (at the frame's time) or
  `Draw(Raster<Rgba8>, MediaTime)`. Dispose it. Not thread safe.
- `new SubtitleRenderer(PictureSubtitles.Load("movie.sup"), ...)`: the same for picture subtitles (`.sup`, `.idx`/`.sub`).
- `SubtitleRenderOptions`: `Fonts`, `FontFolders`, `UseSystemFonts` (true), `Fallback`, `ForceStyle`, `AuthoredSize`; for
  pictures `ForcedOnly` and `PictureFit` (`Inside`, `Keep`, `Squeeze`: where they go on a cropped or resized video).
- `SubtitleRenderer.FromTrack(path, track, options, context)`: a file's subtitle track (text, with the fonts attached to
  it, or PGS, VobSub or DVB pictures).
- `new SubtitleBurnIn(...)`: the same as an `IVideoFilter`; it copies the frames sent to it.
- `renderer.AsEffect()` with `EditEffect.Of`: burn subtitles into a `VideoEdit`.
- From a shell: `egami-video subs burn in.mkv subs.srt out.mkv` (Egami.Video.Cli), and `-vf subtitles=` in its ffmpeg mode.

## Samples

Options and fonts:

{{sample SubtitleBurnIn.cs#burnin-options}}

Into a file's frames:

{{sample SubtitleBurnIn.cs#burnin-frames}}

Onto an RGBA raster:

{{sample SubtitleBurnIn.cs#burnin-raster}}

In an edit:

{{sample SubtitleBurnIn.cs#burnin-edit}}

As a filter:

{{sample SubtitleBurnIn.cs#burnin-filter}}

Egami.Fonts.Substitutes for Arial, Times New Roman and the other common fonts on a server without them:

{{sample SubtitleBurnIn.cs#burnin-fallback}}

Blu-ray, DVD or DVB picture subtitles:

{{sample SubtitleBurnIn.cs#burnin-pictures}}

A Matroska file's track and its attached fonts:

{{sample SubtitleBurnIn.cs#burnin-track}}

WebVTT placement, regions and CSS:

{{sample SubtitleBurnIn.cs#burnin-placement}}

Full ASS (turns, blur, `\t`, karaoke, a clipped drawing):

{{sample SubtitleBurnIn.cs#burnin-full-ass}}

## Common mistakes

- Relying on system fonts on a server. Containers often have none: pass `FontFolders` or `Fonts` (or Egami.Fonts.Substitutes
  as `Fallback`), and watch `MediaContext.Warnings` for `subtitle-font-missing`.
- Making a renderer per frame. Cues are drawn once and kept; a new renderer draws them again each time.
- Sharing one renderer between threads. Use one per thread, or lock (the edit effect locks for you).
- Expecting vertical WebVTT cues or ruby to apply. They are not drawn yet; each warns once as `subtitle-not-drawn`.
- Expecting an animated cue (`\t`, karaoke) to cost nothing per frame: it is drawn again whenever its look changes.
- Loading a Matroska track with `SubtitleDocument` and then a renderer: the attached fonts are lost. Use `FromTrack`.
- Disposing the frame `Draw` drew into before writing it. `Draw` changes the frame in place.
- Expecting ASS colors in the frame's matrix. A script without a `YCbCr Matrix` line has them in BT.601, as FFmpeg does; write
  `YCbCr Matrix: TV.709`, or `None` for the frame's own.

## More

- Burning in subtitles: https://inexin.github.io/Egami/v1/articles/guides/subtitle-burn-in.html
- Subtitles: https://inexin.github.io/Egami/v1/articles/guides/subtitles.html
- Every page in one list: https://inexin.github.io/Egami/v1/llms.txt
