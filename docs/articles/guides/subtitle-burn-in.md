# Burning in subtitles

Egami.Video.Drawing draws subtitles into video frames: the cues of a `SubtitleDocument` (SRT, WebVTT, ASS or SSA, see
[Subtitles](subtitles.md)) become pixels of the picture, as FFmpeg's `subtitles` filter burns them in, and so do
[Blu-ray, DVD and DVB picture subtitles](#picture-subtitles). It is fully managed:
the text is laid out with Egami.Fonts (shaping, bidi, UAX #14 line breaking, per-character font fallback) and drawn with
Egami.Drawing. The package ships with Egami.Video, at its version; `egami-video subs burn` does the same from a shell.

- `SubtitleRenderer` draws into a `YuvVideoFrame`'s planes, in the frame's own matrix, range and bit depth (8 to 16 bits,
  4:2:0, 4:2:2 and 4:4:4), or onto a `Raster<Rgba8>`. PQ and HLG frames get white at 203 cd/m², as BT.2408 says. On SD and
  HD frames an ASS script's colors go in as its `YCbCr Matrix` line says (BT.601 when it has none, `None` for the frame's own),
  as FFmpeg's subtitles filter has them.
- Each cue is drawn once, when it first shows, and kept while it stays on screen. A frame whose cues have not changed only
  blends them in, and allocates nothing.
- `SubtitleBurnIn` is the same as a video filter (`IVideoFilter`), and `AsEffect` as an effect for a `VideoEdit`.

```sh
dotnet add package Egami.Video.Drawing
```

## What it draws

ASS and SSA styles: the font, size, bold, italic, underline and strikeout, the colors with their alpha, the outline and shadow
(`BorderStyle` 1) or the opaque box (`BorderStyle` 3), `ScaleX` and `ScaleY`, spacing, the nine alignments and the margins,
all scaled from the script's `PlayResX` and `PlayResY` to the frame. Spans inside a cue change bold, italic, underline,
strikeout, color, font and size, and `\N` breaks lines. Lines wrap at the margins as libass wraps them for the script's
`WrapStyle` (an ASS script at spaces only, SRT at every Unicode line break opportunity, as FFmpeg has libass do), and the
layout follows libass's: a font size is the height of the font's line, there is no kerning, a missing `ScaledBorderAndShadow`
means the outline is not scaled, and a family with no bold or italic face gets libass's synthetic bold and slant.

SRT cues get the look FFmpeg gives them: Arial 16 at a 384×288 script, a thin black outline, at the bottom. WebVTT cues get the
W3C default look: white sans-serif text 5% of the frame's height, on a box of 80% black, centered at the bottom.

Not drawn yet: vertical WebVTT cues, ruby and override tags libass does not know either. Each is reported once through
`MediaContext.Warnings` as `subtitle-not-drawn`.

## Full ASS

The override tags are drawn as libass draws them, span by span, each span starting from the look the one before it left:

- Looks: `\fs` and `\fs+`/`\fs-`, `\fscx`, `\fscy` and `\fsc`, `\fsp`, `\b` with a weight, `\c` and `\1c` to `\4c`, `\alpha`
  and `\1a` to `\4a`, `\bord`, `\xbord`, `\ybord`, `\shad`, `\xshad`, `\yshad`, `\blur` (a Gaussian) and `\be` (passes of
  libass's edge blur), and `\r` back to the event's style or `\rName` to another.
- Turns and shears: `\frz` (or `\fr`), `\frx` and `\fry` in 3D, seen in perspective, about the alignment's point or
  `\org(x,y)`; `\fax` and `\fay` shear the text first.
- `\t([t1,t2,][accel,]tags)` moves the tags it holds from where they are to its values over its time (the whole event when it
  has none), with `accel` as the curve's power.
- Karaoke: `\k` and `\K`/`\kf` color a syllable from the secondary color to the primary when it is sung (`\kf` sweeps
  across it), and `\ko` shows its outline only then.
- `\clip(x1,y1,x2,y2)` and `\clip([scale,]drawing)` keep what is inside a rectangle or a shape, `\iclip` what is outside.
- `\p` draws ASS drawings (`m`, `n`, `l`, `b`, `s`, `p`, `c`) in the text, scaled by `\p`'s level and moved down by `\pbo`.
- `\q` sets the event's wrap style.

A cue whose tags change over time (`\t`, karaoke) is drawn again when its look changes; while it does not, its drawing is kept
and a frame allocates nothing.

[!code-csharp[](../../../tests/Egami.DocSamples/SubtitleBurnIn.cs#burnin-full-ass)]

## Placement

ASS cues are placed as libass places them:

- `\pos(x,y)` puts the alignment's point of the text at a point of the script; `\move(x1,y1,x2,y2[,t1,t2])` moves it there
  over the cue's time, or between `t1` and `t2` milliseconds into it. The first `\pos` or `\move` of a cue counts.
- `\fad(in,out)` fades the cue in and out over those milliseconds, and `\fade(a1,a2,a3,t1,t2,t3,t4)` goes through three
  transparencies.
- Cues shown together that would overlap are stacked, as libass stacks them: a cue keeps its place while it shows, and a new
  one moves up from a bottom alignment or down from the others, layer by layer. Positioned cues are not moved.

WebVTT cues are placed as W3C WebVTT says:

- The cue settings `line`, `position`, `size` and `align`; with `line` a number (or none), a cue that overlaps another moves a
  line at a time, and one that fits nowhere is not shown.
- Regions: their width, lines and anchors, and `scroll:up`, which slides the lines up as a new one comes in.
- `::cue` style sheets, through Egami.Css: `color`, `background-color`, `opacity`, `visibility`, `font-family`, `font-size`,
  `font-weight`, `font-style` and `text-decoration-line`, on `::cue`, `::cue(#id)` and selectors of the cue's `c`, `v`,
  `lang`, `b`, `i` and `u` elements and their classes. The default color classes (`.yellow`, `.bg_blue` and the others) work
  too. Properties the renderer does not draw are reported once.

[!code-csharp[](../../../tests/Egami.DocSamples/SubtitleBurnIn.cs#burnin-placement)]

## Fonts

`SubtitleRenderOptions` says where fonts come from: `Fonts` (a `FontCollection` the app made), then `FontFolders`, then the
system's fonts unless `UseSystemFonts` is off. A family no source has is replaced by the default one with a
`subtitle-font-missing` warning. `Fallback` adds families for characters the style's font lacks; `ForceStyle` changes every
style, as FFmpeg's `force_style` does, and `AuthoredSize` is the size the subtitles were made for when the file does not say.

[!code-csharp[](../../../tests/Egami.DocSamples/SubtitleBurnIn.cs#burnin-options)]

Egami.Fonts.Substitutes is a separate package of open fonts with the widths of the ones scripts name most: Liberation Sans for
Arial and Helvetica, Liberation Serif for Times New Roman, Liberation Mono for Courier New, Carlito for Calibri and Caladea for
Cambria. Given as `Fallback`, it stands in for those fonts where they are not installed, so a Linux server breaks the lines of
a script written for Arial where Windows breaks them; the warning names the font drawn instead.

[!code-csharp[](../../../tests/Egami.DocSamples/SubtitleBurnIn.cs#burnin-fallback)]

Fonts attached to a Matroska file come first, as libass takes them. `SubtitleRenderer.FromTrack` reads a file's subtitle track
with them:

[!code-csharp[](../../../tests/Egami.DocSamples/SubtitleBurnIn.cs#burnin-track)]

## Picture subtitles

Blu-ray (PGS), DVD (VobSub) and DVB subtitles are pictures, read by Egami.Video's `PictureSubtitles` (see
[Subtitles](subtitles.md#picture-subtitles)). `SubtitleRenderer` takes them in place of a document, and
`FromTrack` takes a picture track, so `SubtitleBurnIn`, `AsEffect` and `subs burn` work with them unchanged. A picture is
decoded when it first shows, blended in the frame's own matrix, range and bit depth (HDR white at 203 cd/m²) and kept while
it stays on screen. The font and style options do not apply.

A UHD DVB stream may send its colours for HDR video too (EN 300 743's alternative CLUT). A PQ frame takes the stream's PQ
colours and an HLG frame its HLG ones, as they are; without them, and in SDR video, the standard colours are used.

[!code-csharp[](../../../tests/Egami.DocSamples/SubtitleBurnIn.cs#burnin-pictures)]

The disc or broadcast placed each subtitle on its own frame (`PictureSubtitles.Canvas`). A video of another size, cropped or resized
since, gets that frame scaled to the video's width and centred, and `PictureFit` says what happens to a subtitle that then
falls outside:

| `PictureFit` | `--picture-fit` | What it does |
|---|---|---|
| `Inside` (default) | `inside` | Moves it back into the video |
| `Keep` | `keep` | Leaves it where the disc put it; what falls outside is cut off |
| `Squeeze` | `squeeze` | Scales the disc's frame to the video's height too: letters change shape, nothing falls outside |

`ForcedOnly` (`--forced-only`) draws only what the disc shows even when subtitles are off, such as translations of signs.

```sh
egami-video subs burn film.mkv film.sup burned.mkv
egami-video subs burn film.mkv -o burned.mkv --subtitle-track 2 --forced-only
egami-video subs burn cropped.mkv movie.idx burned.mkv --picture-fit keep
```

## Frames

[!code-csharp[](../../../tests/Egami.DocSamples/SubtitleBurnIn.cs#burnin-frames)]

On an RGBA raster, at a time on the subtitles' clock:

[!code-csharp[](../../../tests/Egami.DocSamples/SubtitleBurnIn.cs#burnin-raster)]

## Edits and filters

[!code-csharp[](../../../tests/Egami.DocSamples/SubtitleBurnIn.cs#burnin-edit)]

[!code-csharp[](../../../tests/Egami.DocSamples/SubtitleBurnIn.cs#burnin-filter)]

## From the command line

`egami-video subs burn` decodes a video, draws the subtitles into its frames and encodes it again, copying the sound and the
subtitle tracks; `egami-video ffmpeg` takes FFmpeg's `-vf subtitles=` and `-vf ass=` lines, and for picture subtitles
`-filter_complex "[0:v][0:s]overlay"`, and runs the same command. The CLI
turns Egami.Fonts.Substitutes on (`--no-substitutes` leaves it out).

```sh
egami-video subs burn film.mkv film.srt burned.mkv --fonts-dir fonts
egami-video subs burn film.mkv -o burned.mkv --subtitle-track 1
egami-video ffmpeg -i film.mkv -vf "subtitles=film.ass:fontsdir=fonts:force_style='FontSize=24'" burned.mkv
```

In an edit file, the effect `subtitles film.srt` draws them over the edit; it takes the command's options after the file.
[Video CLI](../video-cli/index.md) has the details.

## Coming from FFmpeg

| FFmpeg | Egami.Video.Drawing | egami-video |
|---|---|---|
| `subtitles=film.srt`, `ass=film.ass` | `new SubtitleRenderer(SubtitleDocument.Load("film.srt"))` | `subs burn in.mkv film.srt out.mkv` |
| `subtitles=in.mkv:si=1` | `SubtitleRenderer.FromTrack("in.mkv", track: 1)` | `subs burn in.mkv -o out.mkv --subtitle-track 1` |
| `fontsdir=fonts` | `FontFolders = ["fonts"]` | `--fonts-dir fonts` |
| `force_style='FontSize=24'` | `ForceStyle = s => s with { FontSize = 24 }` | `--force-style FontSize=24` |
| `original_size=1280x720` | `AuthoredSize = new Size(1280, 720)` | `--original-size 1280x720` |
| `charenc=windows-1250` | `SubtitleReaderOptions.Encoding` | `--encoding windows-1250` |
| `-filter_complex "[0:v][0:s]overlay"` | `SubtitleRenderer.FromTrack("in.mkv")` | `subs burn in.mkv -o out.mkv` |
| `-i in.mkv -i film.sup -filter_complex "[0:v][1:s]overlay"` | `new SubtitleRenderer(PictureSubtitles.Load("film.sup"))` | `subs burn in.mkv film.sup out.mkv` |
| `-forced_subs_only 1` | `ForcedOnly = true` | `--forced-only` |
| `-vf scale=1280:-2,subtitles=…` | `VideoEdit` with `EditEffect.Of(renderer.AsEffect())` | an edit with the `subtitles` effect |

`alpha=1` (drawing into a picture with transparency) is not taken: video frames carry no alpha. libass's `shaping=simple` and
`wrap_unicode=0` have no counterpart; text is always shaped in full and broken by the Unicode rules.

## Matching FFmpeg

The layout is checked against `ffmpeg -vf subtitles` (libass) on a corpus of 60 SRT, WebVTT and ASS files at 720p and 1080p:
the line breaks and the subtitles' boxes, and the pixels inside them. Two more sets of 12 ASS files check placement and the
full override tags the same way. Give the renderer the same font files FFmpeg finds, or
the text differs where the fonts do. The same gates time the burn-in of a 1080p frame against FFmpeg's (it must be no slower),
count its allocations while the cues stay on screen (none) and fuzz the renderer with SRT, WebVTT and ASS input; `egami-video
subs burn` is checked against `ffmpeg -vf subtitles` end to end.
