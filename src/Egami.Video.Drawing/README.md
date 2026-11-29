# Egami.Video.Drawing

Egami.Video.Drawing burns subtitles into video for Egami.Video, in managed code, as FFmpeg's `subtitles` filter does.

- `SubtitleRenderer` draws the cues of a `SubtitleDocument` (SRT, WebVTT, ASS, SSA) into a `YuvVideoFrame`'s planes, in its
  own matrix, range and bit depth (8 to 16 bits, 4:2:0, 4:2:2 and 4:4:4, PQ and HLG with white at 203 cd/m²), or onto a
  `Raster<Rgba8>`. An ASS script's colors follow its `YCbCr Matrix` line, as in FFmpeg.
- Text is laid out with Egami.Fonts (shaping, bidi, UAX #14 line breaking, per-character font fallback) as libass lays it
  out: ASS styles, outlines, shadows and boxes, scaling, spacing, the nine alignments, margins, span styles and wrapping.
- Placement: ASS `\pos`, `\move`, `\fad` and collision stacking as libass does them; WebVTT cue settings, overlap, regions
  with scroll-up and `::cue` CSS (through Egami.Css) as W3C WebVTT says.
- Each cue is drawn once and kept while it shows: a frame whose cues have not changed allocates nothing.
- `SubtitleBurnIn` is the same as a video filter, and `AsEffect()` as an effect for a `VideoEdit`.
- Fonts attached to a Matroska file, an app's `FontCollection`, font folders and the system; `SubtitleRenderer.FromTrack`
  reads a file's subtitle track with its fonts. Missing fonts are reported through `MediaContext.Warnings`; with
  Egami.Fonts.Substitutes as `Fallback`, Arial, Times New Roman and the other common fonts are drawn at their widths.
- `egami-video subs burn` (Egami.Video.Cli) does the same from a shell, and takes FFmpeg's `-vf subtitles=` lines.
- Full ASS override tags as libass draws them: `\t` animation, `\k`, `\kf` and `\ko` karaoke, `\clip` and `\iclip`
  (rectangles and drawings), `\frx`, `\fry`, `\frz` and `\org`, `\fax` and `\fay`, `\blur` and `\be`, `\p` drawings, `\q`,
  `\r` and per-span colors, alphas, borders, shadows and scales.

Preview: vertical WebVTT cues and ruby are not drawn yet, and are reported as warnings.

Egami is MIT-licensed, fully managed C# for .NET 10: no native binaries, no P/Invoke and no third-party dependencies, trimming
and Native AOT clean. Documentation: [inexin.github.io/Egami](https://inexin.github.io/Egami/). Source and changelog:
[github.com/inexin/Egami](https://github.com/inexin/Egami).
