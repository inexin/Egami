# The egami command

`egami` converts, inspects, resizes and edits images from a shell or a build script, with no C# to write. It is the
`Egami.Cli` package, a .NET tool built on Egami's public API, and reads every format Egami and its packages read: SVG,
WMF, EMF and [Egami.Formats.Extended](../formats/extended.md)'s PCX, SGI, Sun raster, XBM, XPM, WBMP, Farbfeld, Sixel, JPEG-LS, DDS,
KTX, DPX, Cineon, FITS and camera RAW included. It has three layers:

- **Single commands** for everyday jobs: `info`, `convert`, `resize`, `thumbnail`, `crop`, `rotate`, `flip`, `auto-orient`,
  `compare`, `stats`, `show`, `frames`, `metadata`, `color`, `text`, `overlay`, `montage`, `trace`, `font`, `dicom` and `formats`.
- **`run`**, which chains any number of steps over each image. Every Egami operation is a step, and the same steps can be
  saved as a JSON workflow file.
- **Batches**: every command takes many files, globs and folders, and works on several at once.

The [command reference](commands.md) lists every option, and [steps for run](steps.md) every step. `egami mcp` serves the same
commands to an AI assistant: see [egami for AI assistants](assistants.md).

```sh
egami info photo.jpg
egami convert in.png -o out.webp --quality 80
egami resize in.jpg -o out.jpg --size 800x600
egami thumbnail "photos/*.jpg" -o thumbs/{name}.webp --size 256
egami run in.jpg auto-orient + resize 1200x + sharpen 0.6 + save out.webp --quality 82
cat in.png | egami convert - -o - --format qoi > out.qoi
```

## Installing

Egami.Cli is a .NET tool, so it needs the .NET 10 runtime:

```sh
dotnet tool install --global Egami.Cli
```

`dnx Egami.Cli info photo.jpg` runs it once without installing. The tool is built free of reflection, with the trimming and
Native AOT analyzers on, so it also publishes as a standalone native program (see [Native binaries](#native-binaries)).

## Inputs

Inputs are files, globs or `-` for standard input. egami expands globs itself, so they work the same in bash, zsh, cmd and
PowerShell: `*` and `?` match within a name, `[abc]` a set, and `**` any depth of folders. Quote them so the shell leaves them
alone. A name that exists is taken as it is, brackets and all (`scan[1].png`). A folder needs `--recursive`, and then means
every image below it. `**` and `--recursive` follow links to folders, and visit a folder reached twice only once. Files come
in sorted order, so `{index}` and the order of a batch never depend on the file system.

## Outputs

`-o` names where to write:

| `-o` | Writes |
| --- | --- |
| `out.png` | That file. The format comes from the extension, or `--format`. |
| `out/` or an existing folder | `out/<name>.<ext>`, keeping each input's name. A folder that ends in `/` may use the placeholders below (`web/{dir}/`). |
| `web/{dir}/{name}.webp` | A template: `{name}` (the input's name without extension), `{ext}` (its extension), `{dir}` (its folder below the glob's start), `{index}` (its position from 0, padded with `{index:000}`), `{format}` (the output format's extension). `{{` and `}}` write braces. |
| `-` | Standard output. The format is `--format`, or the input's. |

With several inputs, `-o` must be a folder or a template that names each input. An output never replaces an input, its own or
another, unless `--in-place` is given; `--in-place` without `-o` writes each file over itself. Two inputs never write one
file: egami refuses such a batch before it writes anything. Files are written to a temporary name first and replace the target
only when complete.

On a command line, `@args.rsp` reads more arguments from the file `args.rsp`. An argument that names a file as
written, such as `@2x.png`, has a wildcard or names an output (the value of `-o`) is taken as it stands. A call to the `mcp` server reads no such files.

## Formats and writer settings

The output format comes from the extension or `--format`. The common settings have flags: `--quality`, `--lossless`, `--effort`,
`--bit-depth` and `--strip`, which leaves out EXIF, XMP, IPTC, text, resolution, map position, other TIFF tags, other PNG and
WebP chunks, GIF extensions, the TGA image ID, Radiance's software line, JPEG's Photoshop resources and ANI's title and artist,
but keeps the color profile, so colors stay right (ImageMagick's `-strip` drops the profile too). The header text of DPX and
Cineon, FITS header cards and the SGI image name stay. A flag the format does not have is skipped with a warning. Every other writer
setting is `--set fmt.key=value`, where the keys are the format's `WriterOptions` properties in kebab case:

```sh
egami formats png        # lists png.compression-level, png.filter, png.palette.max-colors, ...
egami convert in.tif -o out.png --set png.compression-level=9 --set png.filter=paeth
```

`egami formats` lists what egami reads and writes. The keys come straight from the library, so the tool never lags it. HEIC is
not part of the tool, since HEVC is covered by patents. Formats Egami.Formats.Extended has in preview are read and written only
with `--preview-formats`, which every command takes; they may change or go in any minor release. In this release that is
[DICOM](../formats/dicom.md): `egami info scan.dcm --preview-formats` shows a file, and `egami convert scan.dcm -o scan.png
--preview-formats` saves its first frame as a viewer shows it.

Camera RAW files (DNG, CR2, NEF, ARW, RAF and the rest; [Camera RAW](../formats/raw.md)) are developed as they load, and the
`--raw-*` options, which every command takes, set how: `--raw-output preview` (or `half-size`, `mosaic`) loads something other
than a full develop, `--raw-white-balance auto`, `--raw-exposure +0.5`, `--raw-demosaic malvar`, `--raw-highlights rebuild`,
`--raw-noise-reduction 30`, `--raw-tone-curve`, `--raw-lens-profiles <folders>` and the rest map to `RawReaderOptions`. They
change nothing for other inputs.

```text
egami convert IMG_0001.CR2 -o photo.jpg --raw-exposure +0.5 --raw-tone-curve
egami convert IMG_0002.CR3 -o preview.jpg --raw-output preview
```

An SVG input loads as its static picture. With `--animate [fps]`, which every command takes, an animated SVG (SMIL or CSS
animations) loads with all its frames instead, 30 a second unless you give a rate: one loop, or up to the end of its last
animation, at most 10 seconds, with frames that look alike merged ([SVG](../guides/svg.md#frames-files-and-frozen-moments)).
The frames go through the same steps as a GIF's. `--at <time>` (`1.5s`, `1500ms` or `1.5`) draws the SVG as it looks that
long after it loads; with `--animate` it is where the frames start. Neither changes other inputs.

```text
egami convert spinner.svg -o spinner.gif --animate 25
egami resize "icons/*.svg" --size 64x64 --animate -o "anim/{name}.webp"
egami convert spinner.svg --at 0.5s -o still.png
```

[Lottie](../guides/lottie.md) animations (`.json`, `.lottie` and `.tgs`) load as all their frames, at the file's rate and 30 a
second at most; `--animate` sets another rate and `--at` draws one moment. A folder gives only the `.json` files that start as
Lottie does. From a `.lottie` package `--animation <id>` picks the animation and `--theme <id>` a theme (`--theme ""` applies
none). `--slot name=value`, repeated for more slots, gives a slot a value: a colour (`#ff8800`), a number, a pair (`50,20`),
`@logo.png` for a picture, or text (`text:12` for text that looks like a number). `info` lists an animation's duration,
animations, themes, slots, markers and warnings, under `lottie` with `--json`.

```text
egami info sticker.tgs
egami convert loader.lottie --theme night --slot "title=text:Hello" -o loader.gif
egami convert loader.json --at 1s --slot brand=#0a7 -o poster.png
```

## Sizes

`resize`, `thumbnail` and the `resize` step take the size syntax, the common subset of ImageMagick's geometry:

| Size | Means |
| --- | --- |
| `800` | 800 wide, height in proportion |
| `x600` | 600 high, width in proportion |
| `800x600` | Fit inside 800 × 600, aspect ratio kept |
| `50%`, `50%x25%` | A percentage of the size |
| `800x600!` | Exactly 800 × 600, aspect ratio ignored |
| `800x600^` | At least 800 × 600, aspect ratio kept (fills the box, nothing cropped) |
| `800x600>` | Only shrink: images already smaller are left alone |
| `800x600<` | Only enlarge |

`--fit` says how a box is filled: `contain` (inside it, the default), `cover` (filled and cropped, with `--gravity` choosing what
stays), `fill` (stretched) or `pad` (inside, then padded with `--background`). `--filter` picks the resampling kernel (`bicubic`,
Catmull-Rom, by default, as in the library) and `--linear` blends in linear light. With `cover` or `pad`, `^` changes nothing
and `<` leaves a picture that is already large enough as it is.

## Defaults

Every command keeps the library's defaults, except `thumbnail`, which is the web-image shortcut: it turns the image upright from
its EXIF orientation, shrinks it (never enlarges) to fit `--size` (256 by default), converts it to sRGB and leaves out
metadata. The other commands do those only when asked: `--auto-orient`, `--to srgb` and `--strip`.

`rotate`, `flip` and `auto-orient` turn a JPEG written as JPEG without decoding it, so no quality is lost, when the angle
allows; `--reencode` decodes instead. `flip` has no default direction: give `horizontal`, `vertical` or `both`, since
ImageMagick's `-flip` and a photo app's flip mirror opposite ways.

## Metadata

`metadata show` reads a file's color profile, EXIF, XMP, IPTC, text and resolution without decoding its pixels. `metadata set`,
`strip` and `copy` change them and copy the coded pixels byte for byte in JPEG, PNG, WebP, GIF, TIFF, DNG, PSD, AVIF, HEIC and
JPEG XL files ([what each format holds](../guides/metadata-editing.md#what-each-format-holds)):

```sh
egami metadata set photo.jpg --in-place --copyright "Ada Lovelace" --keywords "sea,sky" --rating 4
egami metadata set "photos/*.heic" -o shared/{name}.heic --remove-gps
egami metadata strip photo.png -o clean.png --keep icc
egami metadata copy edited.jpg --from original.jpg --only exif,xmp --in-place
```

- `set` writes each value to EXIF, XMP and IPTC [as they belong](../guides/metadata-editing.md#setting-a-value-everywhere-it-belongs).
  An empty value removes it. It does not convert: the output has the input's format.
- `strip` removes every block but those `--keep` names. To remove only the position, use `set --remove-gps`.
- Without `--keep`, an edited JPEG also loses the images after its first one (HDR gain maps, depth maps, motion video) and
  the segments that are not metadata, such as a camera's own. With `--keep`, and in `set` and `copy`, they stay; a gain map
  counts as part of the image, but one that is described in XMP may not be applied when XMP is not kept
  (`Metadata.GainMapMetadataRemoved`). `--reencode` writes a new file from what Egami reads, a gain map included.
- Each file gets a line saying whether it was edited or re-encoded, which blocks changed and its size before and after, and
  then every warning, such as `Metadata.SecondaryImagesKept`.
- `--in-place` replaces the file in one step, so a failure leaves the original; a file with nothing to change is not touched.
- `strip` and `copy` to another format, with a writer option such as `--quality`, or with `--reencode`, decode the image and
  write it again; a lossy format (JPEG, lossy WebP, AVIF, JPEG XL) or a block-compressed texture (DDS, KTX 2) then asks for
  `--reencode`, since it loses quality.

`compare` looks at every frame of an animation: the numbers are those of the frame that differs most, and images with
different frame counts differ.

## Chaining steps with run

```sh
egami run in.jpg auto-orient + resize 1200x + sharpen 0.6 + save out.webp --quality 82
egami run in.jpg save full.png + resize 256x256 + save thumb.webp
egami run "photos/**/*.jpg" grayscale + contrast 1.2 -o gray/{dir}/{name}.jpg --jobs 8
```

Steps are separated by a bare `+`, which no shell treats specially. Each step's options follow its name: positional values fill
the parameters in order, `--name value` sets one by name. `save` writes the image as it is at that point, and may come more than
once; a plan without a save writes to `-o`. Writer flags outside a `save` apply to every save; `--strip` on one `save` is
that save's alone. `--dry-run` prints the steps and
the files each input would write.

Every single command is turned into the same kind of plan, so `egami resize --size 800x` and `egami run resize 800x` give the
same bytes. A plan of steps that can stream (crop, resize and the per-pixel color steps) runs through `Raster.Transcode`, a
band of rows at a time; anything else loads the image, runs the steps and saves. When a plan starts with a resize, the image
is decoded at no less than one and a half times the result (`ReaderOptions.MinimumSize`), so a large JPEG is decoded at a half,
a quarter or an eighth of its size and the resize filter still has real work to do. Either way the result is what the same
`RasterOps` chain with the same reader options gives in C#.

## Workflow files

A workflow file holds the steps of `run` as JSON, one object per step with the step's options as properties. It is checked
against [the published schema](https://raw.githubusercontent.com/inexin/Egami/main/docs/schemas/egami-workflow-1.json):

```json
{
  "egami": 1,
  "steps": [
    { "op": "auto-orient" },
    { "op": "resize", "size": "1200x", "filter": "lanczos3" },
    { "op": "sharpen", "sigma": 0.6 },
    { "op": "save", "format": "webp", "quality": 82, "set": { "webp.effort": 5 } }
  ]
}
```

```sh
egami run in.jpg resize 1200x + sharpen 0.6 -o web/{name}.webp --save-workflow web.json --dry-run   # write the file from a command line
egami run "photos/*.jpg" --workflow web.json -o web/{name}.webp
```

A `save` in a workflow may give a `path`; one without writes to `-o`. Branching and conditions stay out: a script is the right
tool for logic.

## Batches

Every command takes many inputs. `--jobs` sets how many files run at once (one per processor by default); each image is then
worked on by one core, and since Egami gives the same bytes at any core count, `--jobs` never changes an output. A file that
fails is reported and the rest carry on; `--fail-fast` stops at the first. A summary goes to standard error when anything failed.

## Exit codes, messages and limits

| Code | Means |
| --- | --- |
| 0 | Everything worked |
| 1 | A file failed (missing, corrupt, unwritable), or `compare` found a difference above `--threshold` |
| 2 | The command line is wrong: an unknown command, option or value |
| 3 | An input exceeded a safety limit |

Messages and Egami's own diagnostics go to standard error: warnings by default, `-v` adds information, `-vv` debugging detail,
and `-q` keeps only errors. Results (`info`, `stats`, `compare`) go to standard output, so they can be piped.

The library's safety limits apply to every input. `--limit` raises or lowers them, and the `EGAMI_LIMITS` environment variable
sets them for a service:

```sh
egami convert big.tif -o big.png --limit pixels=400M,memory=4GB
EGAMI_LIMITS=pixels=20M,frames=100 egami thumbnail uploads/* -o thumbs/
```

Names: `pixels` (a count such as `50M`, or `WxH`), `width`, `height`, `frames`, `memory` and `metadata` (bytes, such as `512MB`).

## Timing traces

`--trace <file.json>` records where a command spends its time: the activities Egami and its packages start (loads, saves,
transcodes, operation chains, decoder and encoder sessions and, where the packages trace, video readers and writers, SVG
renders, canvases and paragraph layouts) are written to the file as Chrome Trace Event JSON when the command ends, whatever its
exit code. Open the file in [Perfetto](https://ui.perfetto.dev) or `chrome://tracing`. Each activity is a slice on the
thread that started it, with its tags (format, size, frames, chain) as arguments; its events, such as each frame or step, are
instant marks. Exception events keep the type and message but not the stack trace.

```sh
egami run in.jpg auto-orient + resize 1600x + sharpen 0.6 + save out.webp --trace out.trace.json
egami-video encode clip.mkv -o clip.mp4 --trace encode.json
```

`egami-video` takes the same switch, and so does the MCP server (`egami mcp --trace server.json`), which then traces every
call until it stops. A tool call cannot ask for a trace of its own. The trace holds formats, sizes, counts and step names, never
file names or metadata, though an exception's message may name a file. See [Diagnostics](../diagnostics.md#tracing) for every name.

## JSON output

`info --json`, `stats --json`, `compare --json`, `metadata show --json` and `formats --json` write JSON for scripts. `info`'s
has a version, `"schema": 1`, which changes only when a field changes meaning or goes away; new fields may be added:

```json
{
  "schema": 1,
  "files": [
    {
      "path": "photo.jpg", "format": "JPEG", "mimeType": "image/jpeg", "width": 4032, "height": 3024,
      "frames": 1, "images": 1, "loopCount": null, "orientation": "rotate90",
      "pixels": { "channels": "rgb", "channelCount": 3, "bitsPerChannel": 8, "channelType": "unorm8", "alpha": "none" },
      "hasMetadata": true, "estimatedBytes": 36578304, "streams": true
    }
  ]
}
```

With `--all`, each file also has `metadata`: the blocks it holds (`icc`, `exif`, `xmp`, `iptc`, `text`, `gain-map`), the color
profile's name and size, resolution, gamma, EXIF's camera, date, orientation and location, the XMP size, IPTC datasets and
text entries. `info` never decodes pixels; `--all` reads the metadata, which may decode a pixel.

A file stored as palette indices (PNG, GIF, BMP, TGA, TIFF, ICO, PSD, PCX) also has `bitsPerIndex`, the bits each index takes, and
`paletteColors`, the entries in its palette (`null` when the format does not give them without decoding pixels); other files have neither. The text output says the same
(`4-bit palette indices, 15 colors`). `convert` keeps the indices and palette of such a file written to PNG, GIF, BMP, TGA or TIFF
with no step or setting that needs colors, instead of turning them into colors and quantizing them again.

Each file also has `geo`, where a map image lies, or `null`: the CRS's model type, EPSG codes, citations and units, the raster
space, the stored transform and `geoTransform` (GDAL's six numbers, as `gdalinfo -json` gives them), ground control points, the
model bounds, the latitude and longitude of the corners when Egami converts the CRS itself, the no-data value and the GeoKey and
GDAL item counts. `metadata show --json` adds every GeoKey and GDAL item. [Map images](../guides/map-images.md#from-the-command-line)
has an example.

A TIFF also has `cloudOptimized`, whether it is laid out as a Cloud Optimized GeoTIFF (COG), and `overviews`, the width and
height of each reduced-resolution image after the full one. `info --check-cog` adds `cogErrors` and `cogWarnings` to every file,
gives `cloudOptimized` to files that are not TIFF (as `false`), lists the problems in the text output, and exits with 1 when any
file is not a COG; `convert --cog` writes one ([Map images](../guides/map-images.md#save-a-cloud-optimized-geotiff)).

## Text in images

`ocr` reads the text of images through an OCR program you install, such as Tesseract, run once per image as
`CommandOcrEngine` runs it ([OCR](../guides/ocr.md)). It writes plain text to standard output by default, or text, hOCR or
ALTO files by `-o`'s extension (`.txt`, `.hocr`, `.xml`) or `--as`. `egami mcp` does not offer it, since it runs the program
the call names. Several images read to standard output as hOCR or ALTO make one document, a page for each.

```sh
egami ocr scan.png --engine-command "tesseract {image} {output} -l {langs} --dpi {dpi} hocr" --lang eng
egami ocr "scans/*.png" --engine-command "tesseract {image} {output} -l {langs} hocr" --lang eng+nor -o "text/{name}.hocr"
```

Without `--engine-command`, a DjVu file gives the text its scanner's OCR hid under its pages, every page, with no program
run ([DjVu](../formats/djvu.md#hidden-text-and-metadata)):

```sh
egami ocr book.djvu -o book.hocr
```

## Pictures in the terminal

`show` draws pictures in the terminal, fitted into the window, each under its name. It reads whatever egami reads, turned
upright and in sRGB.

```sh
egami show photo.jpg
egami show "scans/*.tif" --width 40 --height 12
egami show animation.gif --play
egami show logo.png --protocol sixel > logo.six
```

A terminal that says it draws [Sixel](../formats/sixel.md) (Windows Terminal from 1.22, WezTerm, foot, mlterm, xterm set up
for it) gets the picture's own pixels in 256 dithered colors. Every other terminal gets Unicode half blocks in 24-bit color,
two pixels to a character cell, and a plain Windows console, which prints escape sequences as text, gets half blocks in its
16 colors. `--protocol sixel` or `--protocol blocks` chooses without asking; `egami` waits at most 200 milliseconds for the
terminal's answer.

A picture is shrunk to fit the window, never enlarged; `--width` and `--height`, in character cells, give the box to fill
instead. Half blocks are coarse, so there a small picture is drawn 40 columns wide, or one half block a pixel when it has fewer
than 40 pixels across. Fully transparent pixels keep the terminal's background, and soft ones are blended onto the background
color the terminal reports (black when it does not say). `--frame 3` shows one frame of an animation, and `--play` plays it
in place, as many times as the file says or until a key is pressed (Ctrl+C included); without either, the first frame shows.

Windows Terminal lays Sixel out on a cell of 10×20 pixels, reports only that cell, and stretches it to the font's own, so a
Sixel picture can be a few percent narrower or wider than it should be. `show` cannot learn the font's cell there: give it
with `--font-cell`, such as `--font-cell 9x19`, to keep circles round.

Written to a file or a pipe, `show` asks nothing and draws half blocks, and Sixel only with `--protocol sixel`; a single Sixel
picture is then a Sixel file, with no name above it. `egami mcp` does not offer `show`, which needs a terminal.

## Tracing to SVG

`trace` traces images into vector shapes ([Bitmap tracing](../guides/tracing.md)) and writes them as SVG: to standard output
by default, or to `-o`'s file, folder or template. `--preset` starts from one of the `TraceOptions` presets (`default`,
`black-and-white`, `logo`, `poster`, `photo`, `line-art`, `sketch`), and each setting has an option that changes it:
`--mode`, `--colors`, `--palette`, `--layering`, `--threshold`, `--path-fidelity`, `--corners`, `--noise`, `--ignore-white`,
`--smoothing`, `--snap-lines`, `--snap-arcs` and `--stroke-width`. `--preview-png` also writes the trace drawn as a PNG the
image's size, and `--precision` sets the SVG's decimal places.

```sh
egami trace logo.png --preset logo --colors 4 -o logo.svg --preview-png logo-trace.png
egami trace signature.png --preset black-and-white > signature.svg
egami trace "scans/*.png" --preset sketch -o "svg/{name}.svg" --preview-png "previews/{name}.png"
```

## Fonts

`font` works on font files rather than images, with [Egami.Fonts](../guides/text.md) (TTF, OTF, TTC, WOFF and WOFF2 in,
and Type 1 and TeX fonts, below;
every command takes many files, globs and folders with `--recursive` as the image commands do):

- `font convert` writes fonts losslessly: WOFF2 by default, or WOFF, or a WOFF or WOFF2 file back to TTF, OTF or, for a
  collection, TTC, by `-o`'s extension or `--format`. An `-o` file name
  that ends in no font extension (`out.fnt`, `out`) needs `--format`, here and in `font subset`. A collection converts to WOFF2 or TTC only. `--no-transform` stores
  WOFF2's glyf, loca and hmtx untransformed; `--metadata` stores an XML file as the WOFF or WOFF2 metadata block.
  `--loadable` makes a font load on Windows: it adds a Windows Unicode character map, Windows names, OS/2 and post tables where
  the font has none (Macintosh fonts often have none) and writes TTF, WOFF or WOFF2, from a TTF or a Macintosh `.dfont` or
  suitcase, whose font `--face` picks.
- `font subset` keeps the characters of `--text`, `--text-file` (files or globs, read as UTF-8 text, HTML and all) and
  `--unicodes` (CSS unicode-range syntax: `U+0020-007E`, `U+00E5`, `U+4??`), which add up, with the glyphs the shaper draws
  them with: the decomposition of a character the font lacks, and the precomposed form of a base and mark. By default it keeps
  every glyph GSUB can substitute for the kept ones and the dotted circle, and GSUB, GPOS, GDEF and MATH cut down to the kept
  glyphs, which are renumbered from 0, so the text shapes as with the full font (ligatures, kerning, contextual forms, math);
  `--no-layout` keeps only the mapped glyphs, without those tables, for the smallest file. `--retain-gids` keeps every glyph's
  id, with empty glyphs in the gaps, for a tool that refers to glyphs by id. A variable font becomes a static font at its
  default position, or at `--variation wght=700,wdth=90`; `--keep-variations` keeps a variable font's axes, so the
  subset is a variable font, and with `--variation` pins the axes it names and keeps the others. `--no-hinting` leaves out TrueType and CFF hinting, `--keep-dotted-circle` keeps U+25CC for text that may start a run with a mark, `--name-prefix` prefixes
  the PostScript name and `--face` picks a font of a collection. It prints one line per font: the glyphs kept of the total,
  the asked characters the font lacks (characters in `--unicodes` ranges keep whatever the font has) and the sizes, and warns
  when the subset leaves out color or bitmap tables, or (with `--no-layout`) vertical, kern or MATH tables.
- `font info` prints each font's names, container, outlines, glyph count, units per em, variation axes, embedding rights,
  tables and the Unicode blocks it covers; `--json` adds every name and table and the coverage as a CSS `unicode-range`.

`font convert` and `font info` also read the fonts of TeX (see [TeX fonts](../guides/text.md#tex-fonts-as-typefaces)):

- `font info` describes a `.tfm` (design size, coding scheme, characters, ligature and kern pairs), a `.vf` (the fonts it
  uses), a `.pk` or `.gf` (resolution and glyphs), a `.pfb` or `.pfa` (names and glyphs), an `.enc` (glyph names) and a `.map`
  (its entries); `--json` lists whole what text cuts short.
- `font convert` makes an OpenType, WOFF2 or WOFF font of a Type 1 font, with a character map from its glyph names and no
  kerning, or of a TeX font given by its `.tfm`, with TeX's kerns and ligatures. The TeX font's glyphs come from the files
  beside the `.tfm` first, then from the installed TeX Live or MiKTeX. It prints where the result differs from TeX.
- `--tex` takes font names such as `cmr10` instead of files, and finds them in the installed TeX Live or MiKTeX.

```sh
egami font convert NotoSans-Regular.ttf -o web/
egami font convert "fonts/*.woff2" -o "ttf/{name}.ttf"
egami font convert Chicago.dfont --loadable --face 0 -o Chicago.ttf
egami font subset NotoSans-Regular.ttf --text-file "site/**/*.html" -o web/NotoSans-subset.woff2
egami font subset NotoSans-Regular.ttf --unicodes U+0020-007E,U+00A0-00FF --no-layout -o latin1.woff2
egami font subset RobotoFlex.ttf --text "Headline" --variation wght=800 -o headline.woff2
egami font info NotoSans-Regular.ttf --json
egami font info cmr10.tfm utmr8a.pfb
egami font convert utmr8a.pfb -o Times.woff2
egami font convert --tex cmr10 ptmr8t -o "web/{name}.woff2"
```

## DICOM anonymization

`dicom anonymize` (in preview, like DICOM itself) de-identifies DICOM files with
[DicomAnonymizer](../formats/dicom.md#anonymization): the PS3.15 basic profile, with the profile's options as flags. It takes
files, globs and folders; with `--recursive` a folder gives every `.dcm`, `.dicom` or `.dic` file and every file that starts as
DICOM does, whatever its name, but not `DICOMDIR`.

- `--key` names a file whose bytes (16 or more) are the key; `--save-key` writes the random key a run drew. The same key maps
  every UID, the Patient ID pseudonym and the date shift the same way, so files of one study anonymized in several runs stay
  linked. Without either, every run draws a new key.
- `--retain safe-private,uids,device-identity,institution-identity,patient-characteristics` keeps what those options keep, and
  `--dates full` or `--dates modified` keeps dates or shifts them all by whole days.
- `--region x,y,width,height` (with `@frame` for one frame) blacks out burned-in text and writes the pixels again losslessly.
  A warning names each file whose pixels may still show burned-in text.
- `--set PatientID=TRIAL-007` gives an attribute a value after the profile; `--keep StudyDescription` keeps one as it is.

The Clean options (descriptors, structured content, graphics) need code that reads the text, so they are the library's, not
the command's. Series often name their files alike, so `-o "anon/{dir}/{name}.dcm"` keeps the folders; egami refuses outputs
that would clash.

```sh
egami dicom anonymize study/ -r -o "anon/{dir}/{name}.dcm" --save-key study.key --dates modified
egami dicom anonymize "more/*.dcm" -o anon-more/ --key study.key --dates modified --set PatientID=TRIAL-007
```

## Other tools

A command egami does not know runs the program `egami-<name>` from the PATH with the rest of the arguments, as git does, so
`egami video info clip.webm` starts `egami-video` once Egami.Video's tool is installed. Egap (documents) has its own `egap` tool
with the same conventions.

## Native binaries

Egami.Cli publishes as a single native program that needs no .NET runtime. It answers `egami info` in about 14 ms, where the
dotnet tool takes about 140 ms, most of it starting the runtime:

```sh
dotnet publish src/Egami.Cli -c Release -r linux-x64 -p:EgamiNativeAot=true
```

The `cli-native` workflow builds and checks these for win-x64, linux-x64 and osx-arm64 on every change to the tool, and
keeps them as the run's artifacts. Each release puts them on the [releases page](https://github.com/inexin/Egami/releases).
