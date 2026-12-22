# Command reference

Every egami command with its arguments and options, as `egami <command> --help` prints them. The options of all commands
(`-v`, `-vv`, `-q`, `--limit`, `--raw-*`) are listed once, at the top. [The egami command](index.md) explains the conventions they share.

```text
Description:
  Convert, inspect, resize and edit images with Egami, a fully managed imaging library.

Usage:
  egami [command] [options]

Options:
  -v, --verbose                        Write information to standard error.
  -vv, --debug                         Write debugging detail to standard error.
  -q, --quiet                          Write only errors to standard error.
  --limit <name=value,...>             Safety limits, such as pixels=100M,memory=2GB,frames=500 (names: pixels, width, height, frames, memory, metadata). EGAMI_LIMITS sets them too.
  --preview-formats                    Also read and write the formats in preview (DICOM in this release); they may change or go in any minor release.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --raw-output <value>                 What a camera RAW input loads as: developed (default), half-size, preview or mosaic.
  --raw-preview <value>                Which embedded preview --raw-output preview loads, 0 for the largest.
  --raw-white-balance <value>          White balance of a RAW develop: as-shot (default), auto or custom (with --raw-temperature and --raw-tint).
  --raw-temperature <value>            Color temperature in kelvin for --raw-white-balance custom.
  --raw-tint <value>                   Tint for --raw-white-balance custom, positive toward magenta.
  --raw-exposure <value>               Exposure of a RAW develop in stops, such as +0.5 or -1.
  --raw-demosaic <value>               Demosaic method: ahd (default), malvar or bilinear.
  --raw-highlights <value>             Clipped highlights: clip (default), blend or rebuild.
  --raw-noise-reduction <value>        Luminance noise reduction of a RAW develop, 0 to 100 (default 0).
  --raw-color-noise-reduction <value>  Color noise reduction of a RAW develop, 0 to 100 (default 25).
  --raw-lens-profiles <value>          Folders of Lensfun (.xml) and Adobe (.lcp) lens profiles, separated by the system's path separator.
  --raw-no-lens-corrections            Apply no lens corrections.
  --raw-auto-ca                        Measure and correct lateral chromatic aberration when no lens profile covers the file.
  --raw-tone-curve                     Give a develop without a profile tone curve the default contrast curve.
  --raw-no-profile                     Leave out the camera profile's look (HueSatMap, LookTable and tone curve).
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
  -?, -h, --help                       Show help and usage information
  --version                            Show version information

Commands:
  info <inputs>                     Show what images are: format, size, frames, pixel layout, orientation, where a map image lies, whether a TIFF is cloud optimized and its overviews; with --all, their metadata. Pixels are not decoded.
  convert <inputs>                  Convert images to another format, or write them again with other settings.
  resize <inputs>                   Resize images: to a width, a height, a box, a percentage, filling or padding a box.
  thumbnail <inputs>                Make thumbnails for the web: turned upright, shrunk (never enlarged) to fit --size (256 by default), converted to sRGB, metadata left out.
  crop <inputs>                     Crop images to a rectangle.
  rotate <inputs>                   Rotate images clockwise. A JPEG turned by a multiple of 90 degrees into a JPEG is rotated losslessly.
  flip <inputs>                     Mirror images left to right (horizontal), top to bottom (vertical) or both. A JPEG flipped into a JPEG is flipped losslessly.
  auto-orient, autoorient <inputs>  Turn images upright from their EXIF orientation and reset it. A JPEG into a JPEG is turned losslessly.
  run <inputs-and-steps>            Run steps over images, separated by +: 'egami run in.jpg auto-orient + resize 1200x + sharpen 0.6 + save out.webp --quality 82'. Every Egami operation is a step ('egami run --list'); save writes, and may come more than once.
  compare <image> <other>           Compare two images: print a metric and exit with 1 when they differ more than --threshold.
  stats <inputs>                    Measure images: per-channel minimum, maximum, mean, deviation, skewness, kurtosis and entropy, as ImageMagick's identify -verbose.
  ocr <inputs>                      Read the text of images with an OCR program (Tesseract or any that writes hOCR or ALTO), or a DjVu file's hidden text, as plain text, hOCR or ALTO.
  frames                            Split an animation (GIF, APNG, WebP) into still images, or join stills into one.
  show <inputs>                     Draw pictures in the terminal, fitted to the window, each under its name.
  layers <input> <folder>           Write each layer of a PSD, PSB, XCF, OpenRaster, Krita or Paint.NET file as a PNG at its own size, its mask as a gray PNG, and layers.json listing every layer and group: name, place, size, blend mode as the file's app names it, opacity, visibility and group.
  metadata                          Show, set, strip or copy metadata: color profile, EXIF, XMP, IPTC, text and resolution.
  color <inputs>                    Convert images to another color profile (ICC, 2.1.2), tone mapping HDR to SDR where needed (2.9.1).
  credentials                       Show, verify or sign Content Credentials (C2PA): who says a file was made and changed how.
  text <inputs>                     Draw a caption or watermark on images, with any font and script, wrapped to fit (2.8.2 layout).
  overlay <inputs>                  Lay an image (a logo, a watermark, an SVG) on images, placed by anchor, with opacity and a blend mode.
  montage <inputs>                  Lay images out on a contact sheet: a grid of tiles, optionally labeled with their file names.
  trace <inputs>                    Trace images into vector shapes (logos, line art, scans, posters, photos, pixel art) and write them as SVG.
  font                              Convert fonts to WOFF2, WOFF or back to TTF/OTF, subset them to the characters a page uses, and describe them.
  dicom                             Work on DICOM files (in preview: the command and its options may change in any minor release).
  formats <format>                  List the formats egami reads and writes, or one format's writer settings for --set.
  mcp                               Serve egami's commands as tools to an AI assistant over the Model Context Protocol, on standard input and output. Tools read and write only inside the folders the assistant opened and those given with --allow, and never replace an input unless asked. Signing is off unless --sign-cert gives the server a key.
```

## info

```text
Description:
  Show what images are: format, size, frames, pixel layout, orientation, where a map image lies, whether a TIFF is cloud optimized and its overviews; with --all, their metadata. Pixels are not decoded.

Usage:
  egami info <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                          Stop at the first file that fails.
  -a, --all                            Also read the metadata: color profile, EXIF, XMP, IPTC, text, resolution.
  --json                               Write JSON (schema 1, see the command reference) instead of text.
  --check-cog                          Check that each file is a Cloud Optimized GeoTIFF, as GDAL's validator does, and list every error and warning; exits with 1 when one is not.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## convert

```text
Description:
  Convert images to another format, or write them again with other settings.

Usage:
  egami convert <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  -f, --format <format>                The output format by name or extension, when -o's extension does not say (and always for -o -).
  --quality <0-100>                    Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL, TIFF's JPEG).
  --lossless                           Lossless encoding (WebP, AVIF, JPEG XL, and lossless JPEG with the predictor picked per image).
  --effort <level>                     Encoder effort: higher is smaller and slower (WebP, AVIF, JPEG XL).
  --bit-depth <bits>                   Bits per channel to write (PNG, AVIF).
  --progressive                        Write the image so viewers show it coarse first, then sharper as it arrives (AVIF layers, JPEG and JPEG XL progressive).
  --arithmetic                         Arithmetic coding instead of Huffman: smaller files with the same pixels, which browsers do not read (JPEG).
  --target-size <bytes>                Search the quality for the largest file not above this many bytes (AVIF).
  --qgain-map <0-100>                  Quality of the gain map from 0 to 100, as avifenc's --qgain-map (AVIF).
  --denoise <0-50>                     Take film grain out before coding and write it as AV1 film grain, 0 to 50 (AVIF).
  --cog                                Write a Cloud Optimized GeoTIFF: tiled, with overviews, in GDAL's COG layout, for map servers and web maps (TIFF only; --set tiff.tile-size, tiff.overview-filter, tiff.overview-count and tiff.parallel-compression choose more).
  --strip                              Leave out metadata (EXIF, XMP, IPTC, text, resolution) but keep the color profile, so colors stay right.
  --set <fmt.key=value>                Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.
  --auto-orient                        Turn the image upright from its EXIF orientation first.
  --to <profile>                       Convert colors to this profile while reading: srgb, display-p3, adobe-rgb, rec2020, ... or an ICC file.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## resize

```text
Description:
  Resize images: to a width, a height, a box, a percentage, filling or padding a box.

Usage:
  egami resize <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  -f, --format <format>                The output format by name or extension, when -o's extension does not say (and always for -o -).
  --quality <0-100>                    Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL, TIFF's JPEG).
  --lossless                           Lossless encoding (WebP, AVIF, JPEG XL, and lossless JPEG with the predictor picked per image).
  --effort <level>                     Encoder effort: higher is smaller and slower (WebP, AVIF, JPEG XL).
  --bit-depth <bits>                   Bits per channel to write (PNG, AVIF).
  --progressive                        Write the image so viewers show it coarse first, then sharper as it arrives (AVIF layers, JPEG and JPEG XL progressive).
  --arithmetic                         Arithmetic coding instead of Huffman: smaller files with the same pixels, which browsers do not read (JPEG).
  --target-size <bytes>                Search the quality for the largest file not above this many bytes (AVIF).
  --qgain-map <0-100>                  Quality of the gain map from 0 to 100, as avifenc's --qgain-map (AVIF).
  --denoise <0-50>                     Take film grain out before coding and write it as AV1 film grain, 0 to 50 (AVIF).
  --cog                                Write a Cloud Optimized GeoTIFF: tiled, with overviews, in GDAL's COG layout, for map servers and web maps (TIFF only; --set tiff.tile-size, tiff.overview-filter, tiff.overview-count and tiff.parallel-compression choose more).
  --strip                              Leave out metadata (EXIF, XMP, IPTC, text, resolution) but keep the color profile, so colors stay right.
  --set <fmt.key=value>                Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.
  --auto-orient                        Turn the image upright from its EXIF orientation first.
  --to <profile>                       Convert colors to this profile while reading: srgb, display-p3, adobe-rgb, rec2020, ... or an ICC file.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  -s, --size <size> (REQUIRED)         The size: W, xH, WxH or P%, then optionally ! (ignore the aspect ratio), ^ (fill the box), > (only shrink) or < (only enlarge).
  --fit <mode>                         How a WxH box is filled: contain (inside, the default), cover (filled and cropped), fill (stretched) or pad.
  --gravity <anchor>                   What cover keeps and where pad places the image: center (the default), top, top-left, ...
  --filter <filter>                    The resampling kernel: bicubic (Catmull-Rom, the default), lanczos3, mitchell, bilinear, nearest, ...
  --linear                             Blend in linear light rather than in the encoded values.
  --background <color>                 The color --fit pad fills with (transparent by default).
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## thumbnail

```text
Description:
  Make thumbnails for the web: turned upright, shrunk (never enlarged) to fit --size (256 by default), converted to sRGB, metadata left out.

Usage:
  egami thumbnail <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  -f, --format <format>                The output format by name or extension, when -o's extension does not say (and always for -o -).
  --quality <0-100>                    Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL, TIFF's JPEG).
  --lossless                           Lossless encoding (WebP, AVIF, JPEG XL, and lossless JPEG with the predictor picked per image).
  --effort <level>                     Encoder effort: higher is smaller and slower (WebP, AVIF, JPEG XL).
  --bit-depth <bits>                   Bits per channel to write (PNG, AVIF).
  --progressive                        Write the image so viewers show it coarse first, then sharper as it arrives (AVIF layers, JPEG and JPEG XL progressive).
  --arithmetic                         Arithmetic coding instead of Huffman: smaller files with the same pixels, which browsers do not read (JPEG).
  --target-size <bytes>                Search the quality for the largest file not above this many bytes (AVIF).
  --qgain-map <0-100>                  Quality of the gain map from 0 to 100, as avifenc's --qgain-map (AVIF).
  --denoise <0-50>                     Take film grain out before coding and write it as AV1 film grain, 0 to 50 (AVIF).
  --cog                                Write a Cloud Optimized GeoTIFF: tiled, with overviews, in GDAL's COG layout, for map servers and web maps (TIFF only; --set tiff.tile-size, tiff.overview-filter, tiff.overview-count and tiff.parallel-compression choose more).
  --strip                              Leave out metadata (EXIF, XMP, IPTC, text, resolution) but keep the color profile, so colors stay right.
  --set <fmt.key=value>                Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.
  --auto-orient                        Turn the image upright from its EXIF orientation first.
  --to <profile>                       Convert colors to this profile while reading: srgb, display-p3, adobe-rgb, rec2020, ... or an ICC file.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  -s, --size <size>                    The size: W, xH, WxH or P%, then optionally ! (ignore the aspect ratio), ^ (fill the box), > (only shrink) or < (only enlarge).
  --fit <mode>                         How a WxH box is filled: contain (inside, the default), cover (filled and cropped), fill (stretched) or pad.
  --gravity <anchor>                   What cover keeps and where pad places the image: center (the default), top, top-left, ...
  --filter <filter>                    The resampling kernel: bicubic (Catmull-Rom, the default), lanczos3, mitchell, bilinear, nearest, ...
  --linear                             Blend in linear light rather than in the encoded values.
  --background <color>                 The color --fit pad fills with (transparent by default).
  --keep-metadata                      Keep EXIF, XMP, IPTC and text, which thumbnails leave out by default.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## crop

```text
Description:
  Crop images to a rectangle.

Usage:
  egami crop <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  -f, --format <format>                The output format by name or extension, when -o's extension does not say (and always for -o -).
  --quality <0-100>                    Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL, TIFF's JPEG).
  --lossless                           Lossless encoding (WebP, AVIF, JPEG XL, and lossless JPEG with the predictor picked per image).
  --effort <level>                     Encoder effort: higher is smaller and slower (WebP, AVIF, JPEG XL).
  --bit-depth <bits>                   Bits per channel to write (PNG, AVIF).
  --progressive                        Write the image so viewers show it coarse first, then sharper as it arrives (AVIF layers, JPEG and JPEG XL progressive).
  --arithmetic                         Arithmetic coding instead of Huffman: smaller files with the same pixels, which browsers do not read (JPEG).
  --target-size <bytes>                Search the quality for the largest file not above this many bytes (AVIF).
  --qgain-map <0-100>                  Quality of the gain map from 0 to 100, as avifenc's --qgain-map (AVIF).
  --denoise <0-50>                     Take film grain out before coding and write it as AV1 film grain, 0 to 50 (AVIF).
  --cog                                Write a Cloud Optimized GeoTIFF: tiled, with overviews, in GDAL's COG layout, for map servers and web maps (TIFF only; --set tiff.tile-size, tiff.overview-filter, tiff.overview-count and tiff.parallel-compression choose more).
  --strip                              Leave out metadata (EXIF, XMP, IPTC, text, resolution) but keep the color profile, so colors stay right.
  --set <fmt.key=value>                Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.
  --auto-orient                        Turn the image upright from its EXIF orientation first.
  --to <profile>                       Convert colors to this profile while reading: srgb, display-p3, adobe-rgb, rec2020, ... or an ICC file.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  --rect <x,y,w,h> (REQUIRED)          The area to keep: x,y,width,height in pixels.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## rotate

```text
Description:
  Rotate images clockwise. A JPEG turned by a multiple of 90 degrees into a JPEG is rotated losslessly.

Usage:
  egami rotate <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  -f, --format <format>                The output format by name or extension, when -o's extension does not say (and always for -o -).
  --quality <0-100>                    Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL, TIFF's JPEG).
  --lossless                           Lossless encoding (WebP, AVIF, JPEG XL, and lossless JPEG with the predictor picked per image).
  --effort <level>                     Encoder effort: higher is smaller and slower (WebP, AVIF, JPEG XL).
  --bit-depth <bits>                   Bits per channel to write (PNG, AVIF).
  --progressive                        Write the image so viewers show it coarse first, then sharper as it arrives (AVIF layers, JPEG and JPEG XL progressive).
  --arithmetic                         Arithmetic coding instead of Huffman: smaller files with the same pixels, which browsers do not read (JPEG).
  --target-size <bytes>                Search the quality for the largest file not above this many bytes (AVIF).
  --qgain-map <0-100>                  Quality of the gain map from 0 to 100, as avifenc's --qgain-map (AVIF).
  --denoise <0-50>                     Take film grain out before coding and write it as AV1 film grain, 0 to 50 (AVIF).
  --cog                                Write a Cloud Optimized GeoTIFF: tiled, with overviews, in GDAL's COG layout, for map servers and web maps (TIFF only; --set tiff.tile-size, tiff.overview-filter, tiff.overview-count and tiff.parallel-compression choose more).
  --strip                              Leave out metadata (EXIF, XMP, IPTC, text, resolution) but keep the color profile, so colors stay right.
  --set <fmt.key=value>                Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.
  --auto-orient                        Turn the image upright from its EXIF orientation first.
  --to <profile>                       Convert colors to this profile while reading: srgb, display-p3, adobe-rgb, rec2020, ... or an ICC file.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  -a, --angle <degrees>                Degrees clockwise; the last input may give it instead, as in 'egami rotate in.jpg 90 -o out.jpg'.
  --filter <filter>                    The resampling kernel for angles that are not a multiple of 90.
  --background <color>                 The color of the corners an angle uncovers (transparent by default).
  --reencode                           Decode and encode a JPEG even when a lossless rotation is possible.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## flip

```text
Description:
  Mirror images left to right (horizontal), top to bottom (vertical) or both. A JPEG flipped into a JPEG is flipped losslessly.

Usage:
  egami flip <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  -f, --format <format>                The output format by name or extension, when -o's extension does not say (and always for -o -).
  --quality <0-100>                    Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL, TIFF's JPEG).
  --lossless                           Lossless encoding (WebP, AVIF, JPEG XL, and lossless JPEG with the predictor picked per image).
  --effort <level>                     Encoder effort: higher is smaller and slower (WebP, AVIF, JPEG XL).
  --bit-depth <bits>                   Bits per channel to write (PNG, AVIF).
  --progressive                        Write the image so viewers show it coarse first, then sharper as it arrives (AVIF layers, JPEG and JPEG XL progressive).
  --arithmetic                         Arithmetic coding instead of Huffman: smaller files with the same pixels, which browsers do not read (JPEG).
  --target-size <bytes>                Search the quality for the largest file not above this many bytes (AVIF).
  --qgain-map <0-100>                  Quality of the gain map from 0 to 100, as avifenc's --qgain-map (AVIF).
  --denoise <0-50>                     Take film grain out before coding and write it as AV1 film grain, 0 to 50 (AVIF).
  --cog                                Write a Cloud Optimized GeoTIFF: tiled, with overviews, in GDAL's COG layout, for map servers and web maps (TIFF only; --set tiff.tile-size, tiff.overview-filter, tiff.overview-count and tiff.parallel-compression choose more).
  --strip                              Leave out metadata (EXIF, XMP, IPTC, text, resolution) but keep the color profile, so colors stay right.
  --set <fmt.key=value>                Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.
  --auto-orient                        Turn the image upright from its EXIF orientation first.
  --to <profile>                       Convert colors to this profile while reading: srgb, display-p3, adobe-rgb, rec2020, ... or an ICC file.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  -d, --direction <direction>          horizontal (mirror left to right), vertical (top to bottom) or both; the last input may give it instead.
  --reencode                           Decode and encode a JPEG even when a lossless flip is possible.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## auto-orient

```text
Description:
  Turn images upright from their EXIF orientation and reset it. A JPEG into a JPEG is turned losslessly.

Usage:
  egami auto-orient <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  -f, --format <format>                The output format by name or extension, when -o's extension does not say (and always for -o -).
  --quality <0-100>                    Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL, TIFF's JPEG).
  --lossless                           Lossless encoding (WebP, AVIF, JPEG XL, and lossless JPEG with the predictor picked per image).
  --effort <level>                     Encoder effort: higher is smaller and slower (WebP, AVIF, JPEG XL).
  --bit-depth <bits>                   Bits per channel to write (PNG, AVIF).
  --progressive                        Write the image so viewers show it coarse first, then sharper as it arrives (AVIF layers, JPEG and JPEG XL progressive).
  --arithmetic                         Arithmetic coding instead of Huffman: smaller files with the same pixels, which browsers do not read (JPEG).
  --target-size <bytes>                Search the quality for the largest file not above this many bytes (AVIF).
  --qgain-map <0-100>                  Quality of the gain map from 0 to 100, as avifenc's --qgain-map (AVIF).
  --denoise <0-50>                     Take film grain out before coding and write it as AV1 film grain, 0 to 50 (AVIF).
  --cog                                Write a Cloud Optimized GeoTIFF: tiled, with overviews, in GDAL's COG layout, for map servers and web maps (TIFF only; --set tiff.tile-size, tiff.overview-filter, tiff.overview-count and tiff.parallel-compression choose more).
  --strip                              Leave out metadata (EXIF, XMP, IPTC, text, resolution) but keep the color profile, so colors stay right.
  --set <fmt.key=value>                Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  --to <profile>                       Convert colors to this profile while reading: srgb, display-p3, adobe-rgb, rec2020, ... or an ICC file.
  --reencode                           Decode and encode a JPEG even when a lossless turn is possible.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## run

```text
Description:
  Run steps over images, separated by +: 'egami run in.jpg auto-orient + resize 1200x + sharpen 0.6 + save out.webp --quality 82'. Every Egami operation is a step ('egami run --list'); save writes, and may come more than once.

Usage:
  egami run [<inputs-and-steps>...] [options] [[--] <additional arguments>...]]

Arguments:
  <inputs-and-steps>  Inputs (files, globs, -), then steps separated by +.

Options:
  -o, --output <path>                  Where a save without a path writes, and where the plan writes when it has no save: a file, folder, template or -.
  -w, --workflow <file>                Take the steps from a JSON workflow file.
  --save-workflow <file>               Write the steps to a JSON workflow file (then run them, unless --dry-run).
  --dry-run                            Print the steps and the files each input would write, and stop.
  --list                               List every step with its arguments.
  --to <profile>                       Convert colors to this profile while reading.
  -r, --recursive                      Take every image in folders given as inputs.
  -j, --jobs <count>                   How many files to work on at once; 0 for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).

Additional Arguments:
  Arguments passed to the application that is being run.
```

## compare

```text
Description:
  Compare two images: print a metric and exit with 1 when they differ more than --threshold.

Usage:
  egami compare <image> <other> [options]

Arguments:
  <image>  The first image.
  <other>  The image to compare it with, the same size.

Options:
  -m, --metric <metric>                The number to print and test: ae (pixels that differ), mae, mse, rmse (the default), peak, psnr, ssim or dssim. [default: rmse]
  -t, --threshold <value>              Exit with 1 when the metric is worse than this (above it, or below it for psnr and ssim); without it, any difference exits with 1.
  --fuzz <0-1>                         How far apart two values may be and still count as equal, from 0 to 1, for ae and the exit code.
  -d, --diff <path>                    Write a picture of the differences.
  --diff-style <style>                 highlight (differing pixels in red, as ImageMagick's compare) or absolute (|a - b|). [default: highlight]
  --json                               Write every metric per channel as JSON.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## stats

```text
Description:
  Measure images: per-channel minimum, maximum, mean, deviation, skewness, kurtosis and entropy, as ImageMagick's identify -verbose.

Usage:
  egami stats <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                          Stop at the first file that fails.
  --json                               Write JSON instead of text.
  --frame <index>                      The frame to measure, from 0.
  -a, --all                            Also count the colors and give perceptual hashes and the pixel signature.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## ocr

```text
Description:
  Read the text of images with an OCR program (Tesseract or any that writes hOCR or ALTO), or a DjVu file's hidden text, as plain text, hOCR or ALTO.

Usage:
  egami ocr <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  --engine-command <command>           The OCR program and its arguments, run once per image: {image} is the image (PNG), {output} the result file without extension, {langs} the languages, {dpi} the resolution. It must write hOCR or ALTO, such as "tesseract {image} {output} -l {langs} --dpi {dpi} hocr". Without it, DjVu files give the text they hide under their pages.
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir} and {index}, or - (the default) for standard output.
  --as <text|hocr|alto>                text, hocr or alto; by default from -o's extension (.txt, .hocr or .html, .xml), else text.
  -l, --lang <languages>               The languages to read, as the program names them, joined by + or commas, such as eng+nor.
  --engine-timeout <seconds>           Seconds one run of the program may take; 300 by default.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                          Stop at the first file that fails.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## frames

```text
Description:
  Split an animation (GIF, APNG, WebP) into still images, or join stills into one.

Usage:
  egami frames [command] [options]

Options:
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).

Commands:
  split <input>  Write every frame of an animation as its own image, each a full picture as the animation shows it.
  join <inputs>  Join still images, all the same size, into an animation.
```

### frames split

```text
Description:
  Write every frame of an animation as its own image, each a full picture as the animation shows it.

Usage:
  egami frames split <input> [options]

Arguments:
  <input>  The animation, or - for standard input.

Options:
  -o, --output <template> (REQUIRED)   A template for each frame's file: {frame} or {index} is the frame number from 0, padded as in {frame:000}; {name} is the input's name.
  -f, --format <format>                The output format, when the template's extension does not say.
  --set <fmt.key=value>                Writer settings as fmt.key=value.
  --delays <path>                      Also write each frame's delay in milliseconds, one per line, to this file, so 'frames join --delays' can restore the timing.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

### frames join

```text
Description:
  Join still images, all the same size, into an animation.

Usage:
  egami frames join <inputs>... [options]

Arguments:
  <inputs>  The frames in order: files or globs (sorted by name).

Options:
  -o, --output <path> (REQUIRED)       The animation to write: .gif, .png (APNG) or .webp.
  -f, --format <format>                The output format, when the extension does not say.
  --delay <time>                       How long each frame shows: 40ms, 0.04s or 40 (milliseconds). 100ms by default.
  --delays <path>                      A file of delays in milliseconds, one per frame, as 'frames split --delays' writes.
  --fps <rate>                         Frames per second, instead of --delay.
  --loop <count>                       How many times the animation plays; 0 (the default) loops forever.
  --set <fmt.key=value>                Writer settings as fmt.key=value.
  --quality <0-100>                    Lossy quality for WebP.
  --lossless                           Lossless WebP.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## show

```text
Description:
  Draw pictures in the terminal, fitted to the window, each under its name.

Usage:
  egami show <inputs>... [options]

Arguments:
  <inputs>  Files or globs, or - for standard input.

Options:
  --width <cells>                      Fit the picture into this many character columns instead of the window's.
  --height <cells>                     Fit the picture into this many lines instead of the window's.
  --protocol <auto|sixel|blocks>       How to draw: auto (Sixel where the terminal says it can, else half blocks), sixel or blocks. [default: auto]
  --font-cell <WxH>                    The font's character cell in pixels, to correct the shape where the terminal reports another size (Windows Terminal reports 10x20 for Sixel).
  --frame <number>                     Show this frame of an animation, from 0.
  --play                               Play an animation in place, until a key or its last loop.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## layers

```text
Description:
  Write each layer of a PSD, PSB, XCF, OpenRaster, Krita or Paint.NET file as a PNG at its own size, its mask as a gray PNG, and layers.json listing every layer and group: name, place, size, blend mode as the file's app names it, opacity, visibility and group.

Usage:
  egami layers <input> <folder> [options]

Arguments:
  <input>   The PSD, PSB, XCF, OpenRaster, Krita or Paint.NET file, or - for standard input.
  <folder>  The folder to write the layers and layers.json into; made when missing.

Options:
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## metadata

```text
Description:
  Show, set, strip or copy metadata: color profile, EXIF, XMP, IPTC, text and resolution.

Usage:
  egami metadata [command] [options]

Options:
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).

Commands:
  show <inputs>   Show every piece of metadata an image holds.
  set <inputs>    Set metadata values in image files without re-encoding them, in EXIF, XMP and IPTC alike.
  strip <inputs>  Remove metadata. JPEG, PNG, WebP, GIF, TIFF, DNG, PSD, AVIF, HEIC and JPEG XL files are edited without re-encoding; other formats, or an output in another format, are written again, which a lossy format allows only with --reencode. Without --keep, an edited JPEG also loses its images after the first (gain maps, depth maps, motion video) and segments that are not metadata.
  copy <inputs>   Copy metadata from one image to others. A file whose format can be edited keeps its pixels as they are; other formats, or an output in another format, are written again, which a lossy format allows only with --reencode.
```

### metadata show

```text
Description:
  Show every piece of metadata an image holds.

Usage:
  egami metadata show <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                          Stop at the first file that fails.
  --json                               Write JSON, with every EXIF entry, IPTC dataset, text entry and the XMP packet.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

### metadata set

```text
Description:
  Set metadata values in image files without re-encoding them, in EXIF, XMP and IPTC alike.

Usage:
  egami metadata set <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                          Stop at the first file that fails.
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  --in-place                           Allow outputs to replace their inputs.
  --copyright <text>                   The copyright notice; an empty value removes it.
  --artist <name>                      Who made the image; give it again for more names. An empty value removes them.
  --description <text>                 The description or caption; an empty value removes it.
  --date-taken <time>                  When the picture was taken, such as 2026-05-17T14:30:00 or 2026-05-17T14:30:00+02:00; an empty value removes it.
  --keywords <words>                   The keywords, comma-separated, replacing those the file has; an empty value removes them.
  --rating <-1-5>                      -1 (rejected), 0 (unrated) or 1 to 5 stars; an empty value removes it.
  --orientation <value>                How the stored pixels are turned for display: 1 to 8, or normal, rotate90, rotate180, ... This changes the tag, not the pixels.
  --remove-gps                         Remove the position from EXIF and XMP.
  --remove-credentials                 Remove Content Credentials (C2PA). An edit otherwise keeps them, though they no longer verify.
  --sign                               Sign the result with Content Credentials (C2PA), recording the edit: the file's credentials become the parent, and the new ones verify. Needs --cert (and --key); without --sign an edit leaves old credentials in place, no longer valid.
  --cert <file>                        The signer's certificate and the certificate authorities above it: a .pfx or .p12 file holding the key as well, or a PEM file (signer first, the key in it unless --key names a file). A self-signed root is left out of what is written, as C2PA asks.
  --key <file>                         The signer's private key as PEM (PKCS #8, PKCS #1 or SEC1; encrypted PKCS #8 too), when --cert is a PEM file without it.
  --password-env <name>                The name of an environment variable that holds the password of the key or .pfx file. Without it a password that is needed is asked for at the terminal. A password is never taken from the command line, where other programs can read it.
  --tsa <url>                          The address of an RFC 3161 time stamping authority, which lets the credentials keep verifying after the certificate expires. It is sent a hash of the signature and nothing of the file. Redirects are not followed.
  --require-tsa                        Refuse to sign when --tsa gives no valid time stamp, instead of signing without one and warning.
  --ocsp                               Ask the certificate authority's OCSP responder whether the certificates are good and keep its answer in the signature, so a viewer can check revocation offline. This tells the responder which certificate signs.
  --claim-generator <name[/version]>   The name, and after a slash the version, of the software the manifest names as its maker, such as MyApp/2.1.
  --update-room <bytes>                With --sign: leave this many bytes in the store, so that credentials update can later add an update manifest to it.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

### metadata strip

```text
Description:
  Remove metadata. JPEG, PNG, WebP, GIF, TIFF, DNG, PSD, AVIF, HEIC and JPEG XL files are edited without re-encoding; other formats, or an output in another format, are written again, which a lossy format allows only with --reencode. Without --keep, an edited JPEG also loses its images after the first (gain maps, depth maps, motion video) and segments that are not metadata.

Usage:
  egami metadata strip <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  -f, --format <format>                The output format by name or extension, when -o's extension does not say (and always for -o -).
  --quality <0-100>                    Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL, TIFF's JPEG).
  --lossless                           Lossless encoding (WebP, AVIF, JPEG XL, and lossless JPEG with the predictor picked per image).
  --effort <level>                     Encoder effort: higher is smaller and slower (WebP, AVIF, JPEG XL).
  --bit-depth <bits>                   Bits per channel to write (PNG, AVIF).
  --progressive                        Write the image so viewers show it coarse first, then sharper as it arrives (AVIF layers, JPEG and JPEG XL progressive).
  --arithmetic                         Arithmetic coding instead of Huffman: smaller files with the same pixels, which browsers do not read (JPEG).
  --target-size <bytes>                Search the quality for the largest file not above this many bytes (AVIF).
  --qgain-map <0-100>                  Quality of the gain map from 0 to 100, as avifenc's --qgain-map (AVIF).
  --denoise <0-50>                     Take film grain out before coding and write it as AV1 film grain, 0 to 50 (AVIF).
  --cog                                Write a Cloud Optimized GeoTIFF: tiled, with overviews, in GDAL's COG layout, for map servers and web maps (TIFF only; --set tiff.tile-size, tiff.overview-filter, tiff.overview-count and tiff.parallel-compression choose more).
  --strip                              Leave out metadata (EXIF, XMP, IPTC, text, resolution) but keep the color profile, so colors stay right.
  --set <fmt.key=value>                Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  --keep <blocks>                      Blocks to keep, comma-separated: icc, exif, xmp, iptc, text, resolution.
  --remove-credentials                 Remove Content Credentials (C2PA). An edit otherwise keeps them, though they no longer verify.
  --reencode                           Decode and write the image again instead of editing the file, also into a lossy format, which costs a generation.
  --sign                               Sign the result with Content Credentials (C2PA), recording the edit: the file's credentials become the parent, and the new ones verify. Needs --cert (and --key); without --sign an edit leaves old credentials in place, no longer valid.
  --cert <file>                        The signer's certificate and the certificate authorities above it: a .pfx or .p12 file holding the key as well, or a PEM file (signer first, the key in it unless --key names a file). A self-signed root is left out of what is written, as C2PA asks.
  --key <file>                         The signer's private key as PEM (PKCS #8, PKCS #1 or SEC1; encrypted PKCS #8 too), when --cert is a PEM file without it.
  --password-env <name>                The name of an environment variable that holds the password of the key or .pfx file. Without it a password that is needed is asked for at the terminal. A password is never taken from the command line, where other programs can read it.
  --tsa <url>                          The address of an RFC 3161 time stamping authority, which lets the credentials keep verifying after the certificate expires. It is sent a hash of the signature and nothing of the file. Redirects are not followed.
  --require-tsa                        Refuse to sign when --tsa gives no valid time stamp, instead of signing without one and warning.
  --ocsp                               Ask the certificate authority's OCSP responder whether the certificates are good and keep its answer in the signature, so a viewer can check revocation offline. This tells the responder which certificate signs.
  --claim-generator <name[/version]>   The name, and after a slash the version, of the software the manifest names as its maker, such as MyApp/2.1.
  --update-room <bytes>                With --sign: leave this many bytes in the store, so that credentials update can later add an update manifest to it.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

### metadata copy

```text
Description:
  Copy metadata from one image to others. A file whose format can be edited keeps its pixels as they are; other formats, or an output in another format, are written again, which a lossy format allows only with --reencode.

Usage:
  egami metadata copy <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  -f, --format <format>                The output format by name or extension, when -o's extension does not say (and always for -o -).
  --quality <0-100>                    Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL, TIFF's JPEG).
  --lossless                           Lossless encoding (WebP, AVIF, JPEG XL, and lossless JPEG with the predictor picked per image).
  --effort <level>                     Encoder effort: higher is smaller and slower (WebP, AVIF, JPEG XL).
  --bit-depth <bits>                   Bits per channel to write (PNG, AVIF).
  --progressive                        Write the image so viewers show it coarse first, then sharper as it arrives (AVIF layers, JPEG and JPEG XL progressive).
  --arithmetic                         Arithmetic coding instead of Huffman: smaller files with the same pixels, which browsers do not read (JPEG).
  --target-size <bytes>                Search the quality for the largest file not above this many bytes (AVIF).
  --qgain-map <0-100>                  Quality of the gain map from 0 to 100, as avifenc's --qgain-map (AVIF).
  --denoise <0-50>                     Take film grain out before coding and write it as AV1 film grain, 0 to 50 (AVIF).
  --cog                                Write a Cloud Optimized GeoTIFF: tiled, with overviews, in GDAL's COG layout, for map servers and web maps (TIFF only; --set tiff.tile-size, tiff.overview-filter, tiff.overview-count and tiff.parallel-compression choose more).
  --strip                              Leave out metadata (EXIF, XMP, IPTC, text, resolution) but keep the color profile, so colors stay right.
  --set <fmt.key=value>                Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  --from <image> (REQUIRED)            The image to copy metadata from.
  --only <blocks>                      Blocks to copy, comma-separated: icc, exif, xmp, iptc, text, resolution; all by default.
  --remove-credentials                 Remove Content Credentials (C2PA). An edit otherwise keeps them, though they no longer verify.
  --reencode                           Decode and write the image again instead of editing the file, also into a lossy format, which costs a generation.
  --sign                               Sign the result with Content Credentials (C2PA), recording the edit: the file's credentials become the parent, and the new ones verify. Needs --cert (and --key); without --sign an edit leaves old credentials in place, no longer valid.
  --cert <file>                        The signer's certificate and the certificate authorities above it: a .pfx or .p12 file holding the key as well, or a PEM file (signer first, the key in it unless --key names a file). A self-signed root is left out of what is written, as C2PA asks.
  --key <file>                         The signer's private key as PEM (PKCS #8, PKCS #1 or SEC1; encrypted PKCS #8 too), when --cert is a PEM file without it.
  --password-env <name>                The name of an environment variable that holds the password of the key or .pfx file. Without it a password that is needed is asked for at the terminal. A password is never taken from the command line, where other programs can read it.
  --tsa <url>                          The address of an RFC 3161 time stamping authority, which lets the credentials keep verifying after the certificate expires. It is sent a hash of the signature and nothing of the file. Redirects are not followed.
  --require-tsa                        Refuse to sign when --tsa gives no valid time stamp, instead of signing without one and warning.
  --ocsp                               Ask the certificate authority's OCSP responder whether the certificates are good and keep its answer in the signature, so a viewer can check revocation offline. This tells the responder which certificate signs.
  --claim-generator <name[/version]>   The name, and after a slash the version, of the software the manifest names as its maker, such as MyApp/2.1.
  --update-room <bytes>                With --sign: leave this many bytes in the store, so that credentials update can later add an update manifest to it.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## color

```text
Description:
  Convert images to another color profile (ICC, 2.1.2), tone mapping HDR to SDR where needed (2.9.1).

Usage:
  egami color <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  -f, --format <format>                The output format by name or extension, when -o's extension does not say (and always for -o -).
  --quality <0-100>                    Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL, TIFF's JPEG).
  --lossless                           Lossless encoding (WebP, AVIF, JPEG XL, and lossless JPEG with the predictor picked per image).
  --effort <level>                     Encoder effort: higher is smaller and slower (WebP, AVIF, JPEG XL).
  --bit-depth <bits>                   Bits per channel to write (PNG, AVIF).
  --progressive                        Write the image so viewers show it coarse first, then sharper as it arrives (AVIF layers, JPEG and JPEG XL progressive).
  --arithmetic                         Arithmetic coding instead of Huffman: smaller files with the same pixels, which browsers do not read (JPEG).
  --target-size <bytes>                Search the quality for the largest file not above this many bytes (AVIF).
  --qgain-map <0-100>                  Quality of the gain map from 0 to 100, as avifenc's --qgain-map (AVIF).
  --denoise <0-50>                     Take film grain out before coding and write it as AV1 film grain, 0 to 50 (AVIF).
  --cog                                Write a Cloud Optimized GeoTIFF: tiled, with overviews, in GDAL's COG layout, for map servers and web maps (TIFF only; --set tiff.tile-size, tiff.overview-filter, tiff.overview-count and tiff.parallel-compression choose more).
  --strip                              Leave out metadata (EXIF, XMP, IPTC, text, resolution) but keep the color profile, so colors stay right.
  --set <fmt.key=value>                Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  --auto-orient                        Turn the image upright from its EXIF orientation first.
  --to <profile> (REQUIRED)            The profile to convert to: srgb, display-p3, adobe-rgb, rec2020, rec2100-pq, ... or an ICC file.
  --intent <intent>                    perceptual (the default), relative-colorimetric, saturation or absolute-colorimetric.
  --black-point-compensation           Map black to black between profiles with different black points.
  --tone-map <method>                  How HDR is brought into a standard range: bt2390 (the default), reinhard or clip.
  --peak <nits>                        The HDR source's peak brightness in nits, when the file does not say.
  --reference-white <nits>             The brightness of SDR white in nits (203 by default).
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## credentials

```text
Description:
  Show, verify or sign Content Credentials (C2PA): who says a file was made and changed how.

Usage:
  egami credentials [command] [options]

Options:
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).

Commands:
  show <input>     Show what a file's Content Credentials claim. Nothing is checked, and anyone can write a claim: run credentials verify before relying on one.
  verify <input>   Check a file's Content Credentials: signatures, trust, and that the file is the one they describe. Exit code 0: trusted and the content matches; 4: the content matches but the signer is not trusted; 5: the file has none; 1: they are not valid.
  sign <inputs>    Sign image files with Content Credentials (C2PA): a manifest that says how they were made and changed, signed with your key. The pixels are not changed, and the credentials of a file that has them become its parent. Signing does not make them trusted: a viewer trusts a signer whose certificate chains to its trust list.
  update <inputs>  Add an update manifest to files that have Content Credentials, for a change that leaves the content as it is, such as new metadata or publishing. It needs room in the credentials: sign the file with credentials sign --update-room first.
```

### credentials show

```text
Description:
  Show what a file's Content Credentials claim. Nothing is checked, and anyone can write a claim: run credentials verify before relying on one.

Usage:
  egami credentials show <input> [options]

Arguments:
  <input>  The image or .c2pa file, or - for standard input.

Options:
  --json                               Write JSON.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

### credentials verify

```text
Description:
  Check a file's Content Credentials: signatures, trust, and that the file is the one they describe. Exit code 0: trusted and the content matches; 4: the content matches but the signer is not trusted; 5: the file has none; 1: they are not valid.

Usage:
  egami credentials verify <input> [options]

Arguments:
  <input>  The image or .c2pa file, or - for standard input.

Options:
  --trust <file>                       Trust anchors for claim signing certificates, such as the C2PA trust list: a PEM file, or the list in JSON. May be repeated. Without any, no signer is trusted.
  --trust-other <file>                 Trust anchors, in the same forms, for signers whose certificate is for e-mail protection or document signing instead, as older ones are. May be repeated.
  --tsa-trust <file>                   Time stamping authority trust anchors, in the same forms. May be repeated.
  --online                             Ask the certificate authority whether a trusted certificate was revoked (OCSP), which tells it what is being checked.
  --json                               Write the result as crJSON.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

### credentials sign

```text
Description:
  Sign image files with Content Credentials (C2PA): a manifest that says how they were made and changed, signed with your key. The pixels are not changed, and the credentials of a file that has them become its parent. Signing does not make them trusted: a viewer trusts a signer whose certificate chains to its trust list.

Usage:
  egami credentials sign <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                          Stop at the first file that fails.
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  --in-place                           Allow outputs to replace their inputs.
  --cert <file>                        The signer's certificate and the certificate authorities above it: a .pfx or .p12 file holding the key as well, or a PEM file (signer first, the key in it unless --key names a file). A self-signed root is left out of what is written, as C2PA asks.
  --key <file>                         The signer's private key as PEM (PKCS #8, PKCS #1 or SEC1; encrypted PKCS #8 too), when --cert is a PEM file without it.
  --password-env <name>                The name of an environment variable that holds the password of the key or .pfx file. Without it a password that is needed is asked for at the terminal. A password is never taken from the command line, where other programs can read it.
  --tsa <url>                          The address of an RFC 3161 time stamping authority, which lets the credentials keep verifying after the certificate expires. It is sent a hash of the signature and nothing of the file. Redirects are not followed.
  --require-tsa                        Refuse to sign when --tsa gives no valid time stamp, instead of signing without one and warning.
  --ocsp                               Ask the certificate authority's OCSP responder whether the certificates are good and keep its answer in the signature, so a viewer can check revocation offline. This tells the responder which certificate signs.
  --claim-generator <name[/version]>   The name, and after a slash the version, of the software the manifest names as its maker, such as MyApp/2.1.
  --action <name>                      An action the manifest records, such as c2pa.edited, c2pa.cropped or c2pa.color_adjustments; give it again for more. 'c2pa.opened' is written for you.
  --title <text>                       The title of the signed asset, which the manifest records.
  --parent-title <text>                The title the file's earlier self gets as the parent ingredient; its file name by default.
  --digital-source-type <type>         How the content came to be, declaring a new creation: digitalCapture, trainedAlgorithmicMedia (made by AI), compositeSynthetic, screenCapture, digitalCreation and the others C2PA lists, or the address of one. Only for a file without Content Credentials.
  --thumbnails                         Add thumbnails of the signed file and of its parent to the manifest (each decodes the file once).
  --update-room <bytes>                Leave this many bytes in the store, so that credentials update can later add an update manifest without moving a byte the signature covers. About 10000 fit one action signed with an ES256 key and a short chain; a longer chain needs its size more, and credentials update says how much it needs when the room is too small.
  --require-valid-parent               Refuse a file whose Content Credentials do not verify, instead of signing it and recording what failed in the parent ingredient.
  --sidecar                            Leave the image as it is and write the manifest to a .c2pa file (named by -o, or the file's name with .c2pa added). Any format can be signed this way.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

### credentials update

```text
Description:
  Add an update manifest to files that have Content Credentials, for a change that leaves the content as it is, such as new metadata or publishing. It needs room in the credentials: sign the file with credentials sign --update-room first.

Usage:
  egami credentials update <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --fail-fast                          Stop at the first file that fails.
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  --in-place                           Allow outputs to replace their inputs.
  --cert <file>                        The signer's certificate and the certificate authorities above it: a .pfx or .p12 file holding the key as well, or a PEM file (signer first, the key in it unless --key names a file). A self-signed root is left out of what is written, as C2PA asks.
  --key <file>                         The signer's private key as PEM (PKCS #8, PKCS #1 or SEC1; encrypted PKCS #8 too), when --cert is a PEM file without it.
  --password-env <name>                The name of an environment variable that holds the password of the key or .pfx file. Without it a password that is needed is asked for at the terminal. A password is never taken from the command line, where other programs can read it.
  --tsa <url>                          The address of an RFC 3161 time stamping authority, which lets the credentials keep verifying after the certificate expires. It is sent a hash of the signature and nothing of the file. Redirects are not followed.
  --require-tsa                        Refuse to sign when --tsa gives no valid time stamp, instead of signing without one and warning.
  --ocsp                               Ask the certificate authority's OCSP responder whether the certificates are good and keep its answer in the signature, so a viewer can check revocation offline. This tells the responder which certificate signs.
  --claim-generator <name[/version]>   The name, and after a slash the version, of the software the manifest names as its maker, such as MyApp/2.1.
  --action <name> (REQUIRED)           What the update records; give it again for more: c2pa.edited.metadata, c2pa.published or c2pa.redacted.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## text

```text
Description:
  Draw a caption or watermark on images, with any font and script, wrapped to fit (2.8.2 layout).

Usage:
  egami text <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  -f, --format <format>                The output format by name or extension, when -o's extension does not say (and always for -o -).
  --quality <0-100>                    Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL, TIFF's JPEG).
  --lossless                           Lossless encoding (WebP, AVIF, JPEG XL, and lossless JPEG with the predictor picked per image).
  --effort <level>                     Encoder effort: higher is smaller and slower (WebP, AVIF, JPEG XL).
  --bit-depth <bits>                   Bits per channel to write (PNG, AVIF).
  --progressive                        Write the image so viewers show it coarse first, then sharper as it arrives (AVIF layers, JPEG and JPEG XL progressive).
  --arithmetic                         Arithmetic coding instead of Huffman: smaller files with the same pixels, which browsers do not read (JPEG).
  --target-size <bytes>                Search the quality for the largest file not above this many bytes (AVIF).
  --qgain-map <0-100>                  Quality of the gain map from 0 to 100, as avifenc's --qgain-map (AVIF).
  --denoise <0-50>                     Take film grain out before coding and write it as AV1 film grain, 0 to 50 (AVIF).
  --cog                                Write a Cloud Optimized GeoTIFF: tiled, with overviews, in GDAL's COG layout, for map servers and web maps (TIFF only; --set tiff.tile-size, tiff.overview-filter, tiff.overview-count and tiff.parallel-compression choose more).
  --strip                              Leave out metadata (EXIF, XMP, IPTC, text, resolution) but keep the color profile, so colors stay right.
  --set <fmt.key=value>                Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.
  --auto-orient                        Turn the image upright from its EXIF orientation first.
  --to <profile>                       Convert colors to this profile while reading: srgb, display-p3, adobe-rgb, rec2020, ... or an ICC file.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  -t, --text <text>                    The text; the last input may give it instead: egami text in.png "(c) 2026" -o out.png.
  --font <font>                        A font file, an installed family name, or sans-serif, serif or monospace. Liberation Sans (bundled) by default.
  --font-size <pixels>                 The font size in pixels. [default: 24]
  --color <color>                      The text color, a CSS color (white by default).
  --anchor <anchor>                    Where the text sits: bottom-right (the default), bottom, center, top-left, ...
  --margin <pixels>                    The distance from the image's edges in pixels. [default: 16]
  --offset <x,y>                       A further shift of the text in pixels, x,y.
  --rotate <degrees>                   Degrees clockwise to turn the text around its center.
  --opacity <0-1>                      From 0 (invisible) to 1 (the default). [default: 1]
  --width <pixels>                     The width to wrap lines at, in pixels; the image's width less the margins by default.
  --shadow <color>                     A drop shadow in this color, offset by a tenth of the size.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## overlay

```text
Description:
  Lay an image (a logo, a watermark, an SVG) on images, placed by anchor, with opacity and a blend mode.

Usage:
  egami overlay <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output.
  -f, --format <format>                The output format by name or extension, when -o's extension does not say (and always for -o -).
  --quality <0-100>                    Lossy quality from 0 to 100 (JPEG, WebP, AVIF, JPEG XL, TIFF's JPEG).
  --lossless                           Lossless encoding (WebP, AVIF, JPEG XL, and lossless JPEG with the predictor picked per image).
  --effort <level>                     Encoder effort: higher is smaller and slower (WebP, AVIF, JPEG XL).
  --bit-depth <bits>                   Bits per channel to write (PNG, AVIF).
  --progressive                        Write the image so viewers show it coarse first, then sharper as it arrives (AVIF layers, JPEG and JPEG XL progressive).
  --arithmetic                         Arithmetic coding instead of Huffman: smaller files with the same pixels, which browsers do not read (JPEG).
  --target-size <bytes>                Search the quality for the largest file not above this many bytes (AVIF).
  --qgain-map <0-100>                  Quality of the gain map from 0 to 100, as avifenc's --qgain-map (AVIF).
  --denoise <0-50>                     Take film grain out before coding and write it as AV1 film grain, 0 to 50 (AVIF).
  --cog                                Write a Cloud Optimized GeoTIFF: tiled, with overviews, in GDAL's COG layout, for map servers and web maps (TIFF only; --set tiff.tile-size, tiff.overview-filter, tiff.overview-count and tiff.parallel-compression choose more).
  --strip                              Leave out metadata (EXIF, XMP, IPTC, text, resolution) but keep the color profile, so colors stay right.
  --set <fmt.key=value>                Any writer setting as fmt.key=value, such as png.compression-level=9; 'egami formats png' lists the keys.
  --auto-orient                        Turn the image upright from its EXIF orientation first.
  --to <profile>                       Convert colors to this profile while reading: srgb, display-p3, adobe-rgb, rec2020, ... or an ICC file.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  -i, --image <image>                  The image to lay on top (SVG too); the last input may give it instead: egami overlay in.png logo.svg -o out.png.
  --anchor <anchor>                    Where it sits: bottom-right (the default), center, top-left, ...
  --margin <pixels>                    The distance from the image's edges in pixels.
  --offset <x,y>                       A further shift in pixels, x,y.
  --opacity <0-1>                      From 0 (invisible) to 1 (the default). [default: 1]
  --blend <mode>                       The blend mode: normal (the default), multiply, screen, overlay, darken, lighten, ...
  -s, --size <size>                    Resize the overlay first, in the size syntax (W, xH, WxH, P%).
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## montage

```text
Description:
  Lay images out on a contact sheet: a grid of tiles, optionally labeled with their file names.

Usage:
  egami montage <inputs>... [options]

Arguments:
  <inputs>  The images, in order: files or globs (sorted by name).

Options:
  -o, --output <path> (REQUIRED)         The contact sheet to write.
  -f, --format <format>                  The output format, when the extension does not say.
  -c, --columns <count>                  Images per row; enough for a square sheet by default.
  --tile <WxH>                           Each image's box; images are shrunk to fit it, never enlarged. [default: 200x200]
  --spacing <pixels>                     The gap between tiles, in pixels. [default: 8]
  --background <color>                   The sheet's color (white by default).
  --labels                               Write each file's name under its image.
  --font <font>                          The label font: a file, an installed family, or sans-serif, serif or monospace.
  --label-size <pixels>                  The label size in pixels. [default: 13]
  --ellipsis-at <end|start|middle|path>  Where a label too wide for its tile is cut with "...": middle (the default), end, start, or path (the part after the last / or \ stays whole). [default: middle]
  --set <fmt.key=value>                  Writer settings as fmt.key=value.
  --quality <0-100>                      Lossy quality from 0 to 100.
  --trace <file.json>                    Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                        Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                            Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                             The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                            The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## trace

```text
Description:
  Trace images into vector shapes (logos, line art, scans, posters, photos, pixel art) and write them as SVG.

Usage:
  egami trace <inputs>... [options]

Arguments:
  <inputs>  Image files, globs (*, ?, **) expanded the same way in every shell, folders with --recursive, or - for standard input.

Options:
  -o, --output <path>                  Where to write the SVG: a file, a folder, a template with {name}, {ext}, {dir} and {index}, or - (the default for one input) for standard output.
  -p, --preset <preset>                The starting settings: default, black-and-white, logo, poster, photo, line-art, sketch, pixel-art. default (black and white with a white background) by default; the options below change it.
  -m, --mode <mode>                    How pixels become shapes: black-and-white, grayscale, color, logo, centerline (strokes along the middle of lines) or pixel-art (smooth shapes from sprites and other pixel art).
  -c, --colors <count>                 The most colors (gray levels in grayscale) to reduce the image to, 2 to 256 (grayscale, color, logo).
  --palette <colors>                   Fixed colors instead, CSS colors separated by commas or spaces, such as "black, #c00, white" (grayscale, color, logo).
  --layering <stacked|abutting>        stacked (each color layer covers those above it, the default) or abutting (each color only its own area).
  -t, --threshold <0-1>                The level that splits ink from paper, 0 (black) to 1 (white); found by Otsu's method by default (black-and-white, centerline).
  --path-fidelity <0-1>                How closely curves follow the pixels, 0 (fewest curves) to 1 (tightest).
  --corners <0-1>                      How readily corners stay sharp, 0 (round every corner) to 1 (a polygon).
  --noise <pixels>                     The smallest region kept, in pixels; smaller ones merge into those around them.
  --ignore-white                       Leave out white: no white background shape, and no white color layer.
  --smoothing <0-1>                    Edge-keeping smoothing before the colors are found, 0 to 1, for photos (grayscale, color).
  --snap-lines                         Make straight runs lines (grayscale, color, logo; on by default).
  --snap-arcs                          Make runs on a circle arcs, and round outlines circles (grayscale, color, logo; on by default).
  --stroke-width <pixels>              One pen width in pixels for every stroke, instead of the width each stroke's ink covers (centerline).
  --exact                              Keep the pixel squares, one shape per color with straight edges, instead of smoothing them (pixel-art).
  --precision <digits>                 Decimal places of the SVG's coordinates.
  --preview-png <path>                 Also write the trace drawn as a PNG, the image's size: a file, a folder or a template with {name}.
  -r, --recursive                      Take every image in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## font

```text
Description:
  Convert fonts to WOFF2, WOFF or back to TTF/OTF, subset them to the characters a page uses, and describe them.

Usage:
  egami font [command] [options]

Options:
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).

Commands:
  convert <inputs>  Convert fonts losslessly: to WOFF2 (the default) or WOFF for the web, or from WOFF and WOFF2 back to TTF, OTF or a TTC collection. Collections convert to WOFF2 or TTC only. --loadable also reads Macintosh .dfont and suitcase files and adds what Windows needs. Type 1 fonts (PFB, PFA) and TeX fonts (a TFM file, or a name with --tex) become OpenType, WOFF2 or WOFF fonts.
  subset <inputs>   Subset fonts to the characters a page uses and write WOFF2 (the default), WOFF, TTF or OTF. By default the subset keeps every glyph the layout tables can substitute and those tables cut down to the kept glyphs, renumbered from 0, so it shapes the text as the full font does; prints the glyphs kept, the characters the font lacks and the sizes.
  info <inputs>     Describe fonts: names, container, outlines, glyphs, units per em, variation axes, embedding rights, tables and the Unicode blocks covered. Also Type 1 fonts and TeX's TFM, VF, PK, GF, encoding and map files, and with --tex what an installed TeX has for a font name.
```

### font convert

```text
Description:
  Convert fonts losslessly: to WOFF2 (the default) or WOFF for the web, or from WOFF and WOFF2 back to TTF, OTF or a TTC collection. Collections convert to WOFF2 or TTC only. --loadable also reads Macintosh .dfont and suitcase files and adds what Windows needs. Type 1 fonts (PFB, PFA) and TeX fonts (a TFM file, or a name with --tex) become OpenType, WOFF2 or WOFF fonts.

Usage:
  egami font convert <inputs>... [options]

Arguments:
  <inputs>  Font files (TTF, OTF, TTC, WOFF, WOFF2; convert and info also PFB, PFA and TeX's TFM, info also VF, PK, GF, ENC and MAP), globs (*, ?, **) expanded the same way in every shell, folders with --recursive, - for standard input, or TeX font names with --tex.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output. The extension picks the format.
  -f, --format <format>                The output format, when -o's extension does not say: woff2 (the default), woff, ttf, otf or ttc.
  --no-transform                       Store WOFF2's glyf, loca and hmtx as they are, without the transforms that make TrueType outlines smaller.
  --metadata <file>                    An XML file to store as the WOFF or WOFF2 extended metadata block, replacing the source's.
  --loadable                           Make the font loadable by Windows and other loaders: add a Windows Unicode character map, Windows names, OS/2 and post tables where the font lacks them (Macintosh fonts often do), and write TTF, WOFF or WOFF2 (TTF by default). Reads Macintosh .dfont files and suitcases too.
  --face <index>                       With --loadable, which font of a collection or a .dfont file or suitcase to write, from 0; needed when the input has more than one. [default: -1]
  --tex                                The inputs are names of fonts of the installed TeX Live or MiKTeX, such as cmr10 or ptmr8t, not files.
  -r, --recursive                      Take every font in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs; without -o, each input is written over in its own format.
  --fail-fast                          Stop at the first file that fails.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

### font subset

```text
Description:
  Subset fonts to the characters a page uses and write WOFF2 (the default), WOFF, TTF or OTF. By default the subset keeps every glyph the layout tables can substitute and those tables cut down to the kept glyphs, renumbered from 0, so it shapes the text as the full font does; prints the glyphs kept, the characters the font lacks and the sizes.

Usage:
  egami font subset <inputs>... [options]

Arguments:
  <inputs>  Font files (TTF, OTF, TTC, WOFF, WOFF2; convert and info also PFB, PFA and TeX's TFM, info also VF, PK, GF, ENC and MAP), globs (*, ?, **) expanded the same way in every shell, folders with --recursive, - for standard input, or TeX font names with --tex.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir}, {index} and {format}, or - for standard output. The extension picks the format.
  -f, --format <format>                The output format, when -o's extension does not say: woff2 (the default), woff, ttf or otf.
  --text <text>                        Characters to keep. Repeat it, and combine it with --text-file and --unicodes; together they say what to keep.
  --text-file <file>                   Files or globs whose characters to keep, read as UTF-8 text (HTML and all: tags add only ASCII).
  --unicodes <ranges>                  Code points to keep in CSS unicode-range syntax, such as U+0020-007E,U+00E5,U+4??.
  --no-layout                          Keep only the glyphs the characters map to, without GSUB, GPOS, GDEF and MATH: the smallest file, shaped without ligatures, kerning or contextual forms.
  --retain-gids                        Keep every glyph's id, with empty glyphs in the gaps, for a tool that refers to glyphs by id; by default the kept glyphs are renumbered from 0.
  --variation <axis=value,...>         Where a variable font is instanced, such as wght=700,wdth=90; the subset is a static font, by default at the font's default position.
  --keep-variations                    Keep a variable font's axes: the subset is a variable font with every axis, for pages that vary it; with --variation, the axes it names are pinned and the others kept.
  --no-hinting                         Leave out hinting: TrueType's fpgm, prep, cvt and glyph instructions, and CFF's stems, hint masks and blue zones.
  --keep-dotted-circle                 Keep the dotted circle (U+25CC) the shaper puts before a mark that starts a run, which is kept by itself only for scripts with broken clusters (Indic, Khmer, Myanmar).
  --name-prefix <prefix>               Put this before the PostScript and CFF font names, such as ABCDEF+.
  --face <index>                       Which font of a collection to subset, from 0.
  -r, --recursive                      Take every font in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs; without -o, each input is written over in its own format.
  --fail-fast                          Stop at the first file that fails.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

### font info

```text
Description:
  Describe fonts: names, container, outlines, glyphs, units per em, variation axes, embedding rights, tables and the Unicode blocks covered. Also Type 1 fonts and TeX's TFM, VF, PK, GF, encoding and map files, and with --tex what an installed TeX has for a font name.

Usage:
  egami font info <inputs>... [options]

Arguments:
  <inputs>  Font files (TTF, OTF, TTC, WOFF, WOFF2; convert and info also PFB, PFA and TeX's TFM, info also VF, PK, GF, ENC and MAP), globs (*, ?, **) expanded the same way in every shell, folders with --recursive, - for standard input, or TeX font names with --tex.

Options:
  --json                               Write JSON, with every name, table and block, and the coverage as a CSS unicode-range.
  -r, --recursive                      Take every font in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to read at once; 0 (the default) for one per processor.
  --fail-fast                          Stop at the first file that fails.
  --tex                                The inputs are names of fonts of the installed TeX Live or MiKTeX, such as cmr10 or ptmr8t, not files.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## dicom

```text
Description:
  Work on DICOM files (in preview: the command and its options may change in any minor release).

Usage:
  egami dicom [command] [options]

Options:
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).

Commands:
  anonymize <inputs>  De-identify DICOM files under the PS3.15 Basic Application Level Confidentiality Profile and the options asked for: identifying attributes go or get dummy values, UIDs map to new ones from the key, and the file records what was done. Text in descriptions and burned into pixels is not read: give --region for burned-in text.
```

### dicom anonymize

```text
Description:
  De-identify DICOM files under the PS3.15 Basic Application Level Confidentiality Profile and the options asked for: identifying attributes go or get dummy values, UIDs map to new ones from the key, and the file records what was done. Text in descriptions and burned into pixels is not read: give --region for burned-in text.

Usage:
  egami dicom anonymize <inputs>... [options]

Arguments:
  <inputs>  DICOM files, globs (*, ?, **), folders with --recursive (every .dcm, .dicom or .dic file, and every file that starts as DICOM does), or - for standard input.

Options:
  -o, --output <path>                  Where to write: a file, a folder, a template with {name}, {ext}, {dir} and {index} (out/{dir}/{name}.dcm keeps a tree's folders), or - for standard output.
  --key <file>                         A file whose bytes (at least 16) are the key: the same key maps every UID and shifts every date the same way in every run, so a study anonymized in parts stays linked. Keep it secret.
  --save-key <file>                    Without --key, write the random key this run used to this file, to anonymize more of the same study later.
  --retain <options>                   Profile options that keep more, comma-separated: safe-private, uids, device-identity, institution-identity, patient-characteristics.
  --dates <how>                        remove (the default: dates and times go, as the basic profile says), full (keep them), or modified (shift them all by the same whole days, from the key and the patient).
  --region <x,y,w,h[@frame]>           A rectangle of burned-in text to black out, as x,y,width,height, on every frame or on one frame as x,y,width,height@frame (from 0); the pixels are written again losslessly and Burned In Annotation becomes NO. Repeat for more.
  --set <Keyword=value>                Give an attribute a value after the profile, by its PS3.6 keyword, such as PatientID=TRIAL-007. Repeat for more.
  --keep <keywords>                    Keep attributes as they are, by PS3.6 keyword, comma-separated or repeated, such as --keep StudyDescription,BodyPartExamined.
  -r, --recursive                      Take every DICOM file in folders given as inputs, at any depth.
  -j, --jobs <count>                   How many files to work on at once; 0 (the default) for one per processor.
  --in-place                           Allow outputs to replace their inputs.
  --fail-fast                          Stop at the first file that fails.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## formats

```text
Description:
  List the formats egami reads and writes, or one format's writer settings for --set.

Usage:
  egami formats [<format>] [options]

Arguments:
  <format>  A format name or extension, to list its writer settings.

Options:
  --json                               Write JSON instead of text.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```

## mcp

```text
Description:
  Serve egami's commands as tools to an AI assistant over the Model Context Protocol, on standard input and output. Tools read and write only inside the folders the assistant opened and those given with --allow, and never replace an input unless asked. Signing is off unless --sign-cert gives the server a key.

Usage:
  egami mcp [options]

Options:
  --allow <folder>                     A folder the tools may read and write, besides the folders the assistant opened; give it once per folder. With neither, the working folder.
  --max-inputs <count>                 The most files one tool call may take; 1000 by default. [default: 1000]
  --sign-cert <file>                   Let the tools sign with Content Credentials (C2PA), with this certificate: a .pfx file, or a PEM file with the chain, signer first. Without it the signing tools (credentials_sign, credentials_update) are not offered and the --sign of the metadata tools refuses. A call can never give a key, a password or a time stamp address: the server holds them.
  --sign-key <file>                    The private key as PEM, when --sign-cert is a PEM file without it.
  --sign-password-env <name>           The name of an environment variable that holds the password of the signing key or .pfx file. A server has no terminal to ask at.
  --sign-tsa <url>                     The address of an RFC 3161 time stamping authority every signature asks for a time stamp.
  --trace <file.json>                  Write a trace of Egami's work to a Chrome Trace Event JSON file, for Perfetto or chrome://tracing.
  --animate <fps>                      Load an animated SVG input as all its frames, this many a second (30 when no rate is given): one loop, or up to the end of its last animation, at most 10 seconds.
  --at <time>                          Draw an SVG input as it looks this long after it loads, such as 1.5s, 1500ms or 1.5 (seconds); with --animate, the first frame's moment.
  --page <n>                           The page of a drawing input (.odg, .otg, .fodg, .cdr, .cmx) to draw, from 1 (the first by default).
  --dpi <dpi>                          The resolution a drawing input (.odg, .otg, .fodg, .cdr, .cmx) is drawn at, 96 by default; for ocr, the image's resolution, which programs use to judge text size (by default the image's own, else 300).
```
