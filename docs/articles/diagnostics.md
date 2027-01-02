# Diagnostics

Egami can tell an app what it recovered from, what it lost on purpose and what it decided on the caller's behalf, through one
optional handler on `EgamiContext`. Egami has no logging dependency: the handler is a plain delegate, so one line sends the events
to `ILogger`, Serilog or the console.

[!code-csharp[](../../tests/Egami.DocSamples/Diagnostics.cs#logger)]

Set it once at startup; every call that passes no context then reports to the log.

## The handler

`EgamiContext.Diagnostics` is an `Action<EgamiDiagnostic>`, `null` by default. With no handler, nothing is built and nothing is
allocated. Each `EgamiDiagnostic` carries:

| Member | What it holds |
| --- | --- |
| `Level` | `Warning`, `Info` or `Debug`, mapping onto the log levels Warning, Information and Debug |
| `Source` | The part of Egami that found it: `Png`, `Tiff`, `Exif`, `Limits` and so on (the id up to its first dot) |
| `Id` | A stable id such as `Png.ChecksumMismatch`, to filter and count on without parsing text |
| `Message` | What happened and what Egami did, as a sentence |
| `Offset` | The byte offset in the input, when known |
| `Frame` | The frame or page index, when known |

Ids are listed below and are never renamed or reused once shipped, like the public API.

- **Levels.** `EgamiContext.DiagnosticLevel` is the lowest level delivered, `Warning` by default. Events below it are never even
  formatted.

  [!code-csharp[](../../tests/Egami.DocSamples/Diagnostics.cs#level)]

- **Threads.** The handler runs inline, on whichever thread found the event, possibly on several decode threads at once, so it
  must be quick and thread-safe. Egami takes no lock around it.
- **When Warnings arrive.** The Warnings a load raises arrive as the call ends, in the order of `Metadata.Warnings`, on the
  calling thread; a `RasterDecoder` session sends them when it is disposed. A reader that waits for more input can take a warning
  back and read it again, so nothing is sent until it is final. Info and Debug events arrive as they happen. A load that throws
  sends no Warnings: the exception says what went wrong.
- **Errors.** An exception from the handler fails the call with that exception, which turns warnings into errors. Nothing the call
  allocated is leaked.

  [!code-csharp[](../../tests/Egami.DocSamples/Diagnostics.cs#errors)]

A handler that throws turns every warning into an error; `RecoveryMode.Strict` does the same for damage alone, without a handler.

- **Repeats.** One id is delivered at most 10 times per call, then once more as "The same problem came up N more times".
  `Metadata.Warnings` holds the same capped list, so the two always agree. A hostile file cannot flood a log.
- **Per file.** Contexts are cheap records, so a context per file, whose handler's closure carries the path, scopes the events to
  that file.

  [!code-csharp[](../../tests/Egami.DocSamples/Diagnostics.cs#per-file)]

## Metadata.Warnings

Every Warning a load raises is also in `RasterMetadata.Warnings`, an `IReadOnlyList<EgamiDiagnostic>`, with or without a handler.
Info and Debug events never are. Metadata parsed on first use (XMP, IPTC, ICC) adds its warnings then, and sends them to the handler
of the context the raster was loaded with.

[!code-csharp[](../../tests/Egami.DocSamples/Diagnostics.cs#warnings)]

## Reporting from your own code

A format plug-in notes a recovery with `EgamiInput.Warn(raster, id, message)`, which lists it in `Metadata.Warnings` and sends it to
the handler as Egami's own readers do; `EgamiInput.Diagnostics` takes its Info and Debug events. Code with no `EgamiInput`, such
as a video demuxer, starts a `DiagnosticReporter` for the call with `EgamiContext.StartDiagnostics()`, which applies the same level
filter and cap; disposing it sends the counts of capped ids. Use your own source name in ids (`Avi.IndexRebuilt`), never one of
Egami's.

[!code-csharp[](../../tests/Egami.DocSamples/Diagnostics.cs#plugin)]

## Logging libraries

`ILogger` takes the mapping in the first example. Serilog's static `Log` is the same one line:

[!code-csharp[](../../tests/Egami.DocSamples/Diagnostics.cs#serilog)]

Memory leaks are reported by `PixelMemoryUsage.LeakDetected` instead, because they belong to a memory source rather than a call and
are found on the finalizer thread after the call has ended; see [Memory and threading](guides/memory-and-threading.md#finding-leaks).

## Tracing

Egami times its loads, probes, saves, transcodes, decoder and encoder sessions and operation chains as
`System.Diagnostics.Activity` spans on the activity source named by `EgamiTracing.SourceName` ("Egami"), so they show up in
OpenTelemetry traces and in any `ActivityListener`. While nobody listens, nothing is started or allocated.

[!code-csharp[](../../tests/Egami.DocSamples/Diagnostics.cs#tracing)]

| Started by | Activity | Tags |
| --- | --- | --- |
| `Load`, `LoadAsync`, `LoadInto`, `LoadAll` and `LoadAllAsync` | `Egami.Load` | `egami.format`, `egami.width`, `egami.height`, `egami.frames`; `egami.images` for `LoadAll` |
| `Probe` and `ProbeAsync` | `Egami.Probe` | `egami.format`, `egami.width`, `egami.height`, `egami.frames` when the header says |
| `Save`, `SaveAsync`, `SaveAll` and `SaveAllAsync` | `Egami.Save` | `egami.format`, `egami.width`, `egami.height`, `egami.frames`; `egami.images` for `SaveAll` |
| `Transcode` and `TranscodeAsync` | `Egami.Transcode` | The input's `egami.format`, `egami.width`, `egami.height`, `egami.frames` when the header says; `egami.steps` and `egami.chain` |
| `Apply` | `Egami.Apply` | `egami.steps`, `egami.chain`, `egami.width` and `egami.height` before, `egami.output.width` and `egami.output.height` after, `egami.frames`, `egami.pixel_type` |
| `Derive` | `Egami.Derive` | As `Egami.Apply` |
| `RasterDecoder.Open`, `OpenAsync` and `OpenIncremental`, until `Dispose` | `Egami.Decode` | `egami.format`, `egami.width`, `egami.height` (as decoded), `egami.frames` started, `egami.rows` read or skipped, `egami.incremental` |
| `RasterEncoder.Create`, until `Dispose` | `Egami.Encode` | `egami.format`, `egami.width`, `egami.height`, `egami.frames` and `egami.rows` written |

- **Bytes.** `egami.bytes` is the bytes read (loads, probes, transcodes, decoders) or written (saves, encoders), when the stream
  can seek; for an incremental decoder, the bytes appended.
- **Errors.** A call that throws sets the activity's status to `Error`, its `error.type` tag to the exception's type and adds the
  exception as an event, as OpenTelemetry's conventions ask. In a session, any call that throws (a `ReadRows`, an `Append`, a
  `WriteFrame`) marks the session's activity.
- **One span per call.** A call that runs another of the same kind (a `Load` of a path loading its stream, a `LoadAll` loading
  each page, a `ConvertColorTo` load) is one activity. A transcode that has to load the whole image (for `Trim`, say) holds an
  `Egami.Load` and an `Egami.Save` inside its `Egami.Transcode`. The decoders and encoders that `Load`, `Save` and `Transcode`
  use inside start no `Egami.Decode` or `Egami.Encode` of their own.
- **Sessions.** A decoder's or encoder's activity starts at `Open` or `Create`, under the activity current then, and stops at
  `Dispose`. It never becomes `Activity.Current`, so what the app starts while the session is open is not nested in it. Each
  frame finished adds an `egami.frame` event with its `egami.frame.index` and `egami.frame.seconds` (the time since the session
  opened or the last frame ended), up to 100 events per session; `egami.frames` still counts them all. A session that is never
  disposed is ended when the garbage collector finds it, with status `Error` and `error.type` `egami.not_disposed`.
- **Chains.** `egami.chain` names the steps as planned, space-separated, such as `AutoOrient Resize Sharpen`: after the planner
  has merged, dropped or moved steps, so a crop and the resize after it show as one `Resize`. Each planned step adds an
  `egami.step` event with its `egami.step.index`, `egami.step.name` and `egami.step.seconds`, the time it took over every frame
  (up to 100 events). A chain that Egami runs inside another call (an operation's own chain, a `ConvertColorTo` load's
  conversion, a transcode that needs the whole image) is part of that call's activity. A transcode tags the chain on its
  `Egami.Transcode`, including the crop or resize the decoder takes over; its rows run inside it, so it records no step events.
- **Not traced.** The methods that run no chain start no activity: `Raster.Append`, `Grid`, `Stack`, `CombineChannels`,
  `ExtractChannel`, `ColorMask`, `FloodMask`, `ToIndexed`, `DominantColors`, `As` and `ConvertColor<TTo>` on a raster, the
  measures and analyses (`Histogram`, `Statistics`, `Compare`, `TrimBounds` and the like) and `Compositor.Blend`, which works on
  spans. Time them in your own span.

[!code-csharp[](../../tests/Egami.DocSamples/Diagnostics.cs#tracing-sessions)]

[!code-csharp[](../../tests/Egami.DocSamples/Diagnostics.cs#tracing-chains)]

These are all the names, never renamed once shipped, like the diagnostic ids:

| Kind | Name | Meaning |
| --- | --- | --- |
| Activity | `Egami.Load` | A load |
| Activity | `Egami.Probe` | A probe |
| Activity | `Egami.Save` | A save |
| Activity | `Egami.Transcode` | A transcode |
| Activity | `Egami.Decode` | A `RasterDecoder` session |
| Activity | `Egami.Encode` | A `RasterEncoder` session |
| Activity | `Egami.Apply` | An `Apply` chain |
| Activity | `Egami.Derive` | A `Derive` chain |
| Tag | `egami.format` | The format's name, such as `PNG` |
| Tag | `egami.width` | The width in pixels (before a chain) |
| Tag | `egami.height` | The height in pixels (before a chain) |
| Tag | `egami.frames` | The frames loaded, saved, started, written or after a chain |
| Tag | `egami.images` | The images of a `LoadAll` or `SaveAll` |
| Tag | `egami.bytes` | The bytes read or written |
| Tag | `egami.rows` | The rows a session read, skipped or wrote |
| Tag | `egami.incremental` | Whether a decoder takes its bytes by `Append` |
| Tag | `error.type` | The exception's type, or `egami.not_disposed` |
| Tag | `egami.steps` | The steps of a chain, as planned |
| Tag | `egami.chain` | The steps' names, space-separated |
| Tag | `egami.output.width` | The width after a chain |
| Tag | `egami.output.height` | The height after a chain |
| Tag | `egami.pixel_type` | The pixel type a chain ran on, such as `Rgba8` |
| Event | `egami.frame` | A session's frame ended |
| Event | `egami.step` | A step of a chain ran |
| Event tag | `egami.frame.index` | The frame's index, from 0 |
| Event tag | `egami.frame.seconds` | The seconds since the session opened or the last frame ended |
| Event tag | `egami.step.index` | The step's index, from 0 |
| Event tag | `egami.step.name` | The step's name |
| Event tag | `egami.step.seconds` | The seconds the step took over every frame |
| Value | `egami.not_disposed` | The `error.type` of a session never disposed |
| Instrument | `egami.operation.duration` | Histogram of the seconds an outermost call took |
| Instrument | `egami.io.bytes` | Counter of the bytes calls read and wrote |
| Instrument | `egami.io.images` | Counter of the images calls read and wrote |
| Instrument | `egami.memory.pixels` | Gauge of the pixel bytes `PooledPixelMemorySource.Shared` has out |
| Metric tag | `egami.operation` | `load`, `probe`, `save`, `transcode`, `decode`, `encode`, `apply` or `derive` |
| Metric tag | `egami.direction` | `read` or `written` |

The metrics also carry `egami.format`, and a failed call's duration `error.type`, as the activities do.

## Metrics

Egami records what its calls cost on the meter named by `EgamiTracing.MeterName` ("Egami"), for OpenTelemetry's metrics or any
`MeterListener`. While nobody listens to an instrument, nothing is measured or allocated.

[!code-csharp[](../../tests/Egami.DocSamples/Diagnostics.cs#metrics)]

| Instrument | Kind | Unit | Tags | Recorded |
| --- | --- | --- | --- | --- |
| `egami.operation.duration` | Histogram | s | `egami.operation`, `egami.format`, `error.type` on failure | When a call or session ends |
| `egami.io.bytes` | Counter | By | `egami.operation`, `egami.format`, `egami.direction` | When a call or session ends, if the bytes are known |
| `egami.io.images` | Counter | {image} | `egami.operation`, `egami.format` | When a call or session ends without failing |
| `egami.memory.pixels` | Gauge | By | none | Whenever the listener collects |

- **Operations.** Loads, probes, saves, transcodes and `Apply` and `Derive` chains are measured as they return; `RasterDecoder`
  and `RasterEncoder` sessions at `Dispose`, as `decode` and `encode`. A probe or a chain reads no image; a session counts the
  frames it decoded or wrote.
- **Outermost call only.** A call made inside another Egami call (a `Load` of a path loading its stream, the decoder inside a
  `Transcode`) is part of that call's measurements, so the bytes and images are counted once.
- **Bytes.** As for `egami.bytes`: when the stream can seek, or the bytes appended to an incremental decoder.
- **Pixel memory.** `egami.memory.pixels` is `PooledPixelMemorySource.Shared.Usage.LiveBytes`, the pixel memory of the rasters
  alive now; rasters from another `MemorySource` are not in it.

## Tracing in other packages

Egami.Video, Egami.Svg, Egami.Drawing and Egami.Fonts each trace on a source of their own, so a service turns each on alone:
add `VideoTracing.SourceName`, `SvgTracing.SourceName`, `DrawingTracing.SourceName` or `FontsTracing.SourceName` beside
`EgamiTracing.SourceName`. They follow the same rules: nothing is started or allocated while nobody listens, a call made inside
another call of the same source is part of it, sessions never become `Activity.Current`, a failure sets status `Error`,
`error.type` and an exception event, and a session never disposed ends as `egami.not_disposed`. An Egami activity started
inside one of theirs (the `Egami.Apply` of a frame, say) is its child.

[!code-csharp[](../../tests/Egami.DocSamples/Diagnostics.cs#tracing-packages)]

### Egami.Video

`VideoReader`, `VideoWriter`, `AudioReader` and `AudioWriter` are sessions from `Open` or `Create` to `Dispose`. `MediaFile.Remux`
and `Transcode` (the audio filters' jobs included) and `VideoEdit.Render` are one activity each, with an `egami.track` event per
track; the readers and writers they use inside start none. Packet events are recorded only when the listener asks for all data,
up to 100 per writer.

| Kind | Name | Meaning |
| --- | --- | --- |
| Activity | `Egami.Video.Read` | A `VideoReader` session |
| Activity | `Egami.Video.Write` | A `VideoWriter` session |
| Activity | `Egami.Video.AudioRead` | An `AudioReader` session |
| Activity | `Egami.Video.AudioWrite` | An `AudioWriter` session |
| Activity | `Egami.Video.Remux` | A `MediaFile.Remux` |
| Activity | `Egami.Video.Transcode` | A `MediaFile.Transcode` or audio filter job |
| Activity | `Egami.Video.Render` | A `VideoEdit.Render` |
| Tag | `egami.format` | The container's name, such as `Matroska` (the input's, for a remux or transcode) |
| Tag | `egami.codec` | The codec id of the track read or written |
| Tag | `egami.width` | The picture's width in pixels |
| Tag | `egami.height` | The picture's height in pixels |
| Tag | `egami.sample_rate` | The audio's samples per second |
| Tag | `egami.channels` | The audio's channels |
| Tag | `egami.frames` | The frames read or written |
| Tag | `egami.packets` | The packets a remux or transcode wrote; on an `egami.track` event, the packets of that track |
| Tag | `error.type` | The exception's type, or `egami.not_disposed` |
| Event | `egami.frame` | A `VideoReader` handed out a frame |
| Event tag | `egami.frame.index` | The frame's index, from 0 |
| Event tag | `egami.frame.seconds` | The seconds since the session opened or its last event |
| Event | `egami.packet` | A `VideoWriter`'s encoder made a video packet |
| Event tag | `egami.packet.index` | The packet's index, from 0 |
| Event tag | `egami.packet.bytes` | The packet's size |
| Event tag | `egami.packet.keyframe` | Whether the packet starts a keyframe |
| Event tag | `egami.packet.seconds` | The seconds since the session opened or its last event |
| Event | `egami.blocking_read` | An `IDemuxer.ReadPacketAsync` or `SeekAsync` read the stream synchronously: the packet was larger than the bytes fetched ahead. It goes on the caller's current activity, with the container's `egami.format` |
| Event tag | `egami.bytes` | The bytes the blocking read returned |
| Event | `egami.track` | One track of a remux, transcode or render |
| Event tag | `egami.track.number` | The track's number |
| Event tag | `egami.track.kind` | `video`, `audio`, `subtitle` or `other` |
| Value | `egami.not_disposed` | The `error.type` of a session never disposed |

### Egami.Svg

`SvgDocument.Draw` (both overloads) and `Rasterize` are one activity each.

| Kind | Name | Meaning |
| --- | --- | --- |
| Activity | `Egami.Svg.Render` | A document or element drawn or rasterized |
| Tag | `egami.width` | The canvas's or raster's width in pixels |
| Tag | `egami.height` | The canvas's or raster's height in pixels |
| Tag | `error.type` | The exception's type |

### Egami.Drawing

A `RasterCanvas` is a session from its creation to `Dispose`; draws that throw do not mark it. `Raster.Trace` and `TraceAsync`
are one activity each.

| Kind | Name | Meaning |
| --- | --- | --- |
| Activity | `Egami.Drawing.Canvas` | A `RasterCanvas` session |
| Activity | `Egami.Drawing.Trace` | A bitmap trace |
| Tag | `egami.width` | The canvas's or raster's width in pixels |
| Tag | `egami.height` | The canvas's or raster's height in pixels |
| Tag | `egami.trace.mode` | The `TraceMode`, such as `Color` |
| Tag | `egami.shapes` | The shapes a trace made |
| Tag | `error.type` | The exception's type, or `egami.not_disposed` |
| Value | `egami.not_disposed` | The `error.type` of a canvas never disposed |

### Egami.Fonts

Each `Paragraph.Layout` is one activity; shaping and single glyphs are not traced.

| Kind | Name | Meaning |
| --- | --- | --- |
| Activity | `Egami.Fonts.Layout` | A paragraph laid out |
| Tag | `egami.characters` | The paragraph's length in UTF-16 characters |
| Tag | `egami.lines` | The lines laid out |
| Tag | `error.type` | The exception's type |

## Catalog

<!-- tests/Egami.Tests/DiagnosticsCatalogTests.cs checks this table against the ids in src/Egami, one to one. -->

| Id | Level | Meaning |
| --- | --- | --- |
| `Ani.ChunkPastEnd` | Warning | An animated cursor's chunk, or a frame in its `fram` list, runs past the end of the file or the list; the bytes that are there were read |
| `Ani.ChunkRepeated` | Warning | An animated cursor has a second `anih` header or `fram` list; the first was used |
| `Ani.ColorMismatch` | Warning | A frame of an animated cursor has another color profile or color space than the first; the animation carries the first frame's |
| `Ani.FrameCount` | Warning | An animated cursor's header gives a frame count its `fram` list contradicts; the frames in the list were used |
| `Ani.FrameDamaged` | Warning | A frame of an animated cursor cannot be read or decoded; the steps that show it were left out |
| `Ani.HeaderSize` | Warning | An animated cursor's `anih` header is not 36 bytes, or says it is not; its first 36 bytes were read |
| `Ani.IconInRawFile` | Warning | An animated cursor's header says its frames are raw bitmaps, but a frame is an icon; it was read as one |
| `Ani.ListSize` | Warning | An animated cursor's `rate` or `seq ` chunk is not a whole number of 4-byte entries; the extra bytes were ignored |
| `Ani.RateCount` | Warning | An animated cursor's `rate` chunk has a different number of entries than it has steps; steps without one use the default rate |
| `Ani.RiffSize` | Warning | An animated cursor's RIFF header gives a size past the end of the file; the chunks that are there were read |
| `Ani.SequenceFlag` | Warning | An animated cursor's header flag for a `seq ` chunk disagrees with whether there is one; the chunk, if any, was used |
| `Ani.SequenceIndex` | Warning | A step of an animated cursor shows a frame the file does not store; the step was left out |
| `Ani.SizeMissing` | Warning | A frame of an animated cursor has no image at the size loaded; its nearest image was resized, hotspot and all |
| `Ani.StepCount` | Warning | An animated cursor's header gives a step count its `seq ` chunk or frames contradict; theirs was used |
| `Ani.ZeroRate` | Warning | An animated cursor's default rate, or a step's rate, is 0; the step uses the default rate, or one jiffy (1/60 s) when that is 0 too |
| `Avif.AlternateColorNotWritten` | Warning | A gain map's alternate color space has no H.273 primaries; the AVIF file names the base's for it |
| `Avif.BitDepthReduced` | Warning | An AVIF animation asked for 16 bits a sample was written at 12, the most AV1 codes; only stills are written with a sample transform |
| `Avif.ExifDamaged` | Warning | An AVIF Exif item's TIFF header offset points past its end; the item was skipped |
| `Avif.FramesDropped` | Warning | A frame of an AVIF sequence after the first cannot be decoded; a lenient load keeps the frames before it |
| `Avif.GainMapDropped` | Warning | An AVIF gain map (tmap item) has metadata or an image that cannot be read, or a version Egami does not know; the image loads as SDR only |
| `Avif.LayersDropped` | Warning | An AVIF image asked to be written in layers is larger than one AV1 frame and is written as a grid, which Egami writes in one layer |
| `Avif.MatrixApproximated` | Warning | An AVIF image's matrix coefficients are ones libavif does not convert (reserved, constant luminance, or YCgCo at limited range); the nearest matrix it has was used |
| `Avif.MatrixUnknown` | Warning | An AVIF image's matrix coefficients have no YuvMatrix; YuvRaster.Load marks the planes BT.601 |
| `Avif.SequenceFirstFrame` | Warning | No longer reported: AVIF sequences decode every frame, inter frames included (Egami 1.1) |
| `Avif.TargetSizeExceeded` | Warning | An AVIF image is larger than AvifWriterOptions.TargetSize even at quality 0; it was written at quality 0 |
| `Avif.XmpDamaged` | Warning | An AVIF XMP item has a content encoding other than deflate, gzip or br, or compressed data that is damaged; the item was skipped |
| `Bmp.DataOffsetInHeaders` | Warning | The pixel data offset points into the headers; the pixels are read from where the headers end |
| `Bmp.EmbeddedSizeMismatch` | Warning | An embedded PNG or JPEG is not the size the BMP header gives |
| `Bmp.IndexOutOfRange` | Warning | Pixels use indices past the palette; they are drawn black |
| `Bmp.PlanesInvalid` | Warning | The header gives a plane count other than 1; it was ignored |
| `Bmp.ProfileLinked` | Warning | The color profile is linked by file name, which Egami does not open |
| `Bmp.ProfileTruncated` | Warning | The file ends before the embedded ICC profile; it was dropped |
| `Bmp.RowsMissing` | Warning | The pixel data ends or is damaged; the rows not decoded are black |
| `Bmp.RunPastRow` | Warning | RLE runs go past the end of a row; the extra pixels were dropped |
| `Ccitt.Damaged` | Warning | A row of CCITT data is damaged and could not be skipped; the rows before it were kept and the rest are white |
| `Ccitt.RowsSkipped` | Warning | Damaged CCITT rows were skipped to the next EOL, as DamagedRowsBeforeError allows; each repeats the row before it |
| `Ccitt.Truncated` | Warning | The CCITT data ends before the rows its parameters give; the rest are white |
| `Cdr.ClipSkipped` | Warning | A CMX drawing has clipping regions; they are not applied, so what they clip is drawn whole (Egami.VectorFormats) |
| `Cdr.ColorModel` | Warning | A CorelDRAW colour uses a colour model the reader does not know; it is drawn black (Egami.VectorFormats) |
| `Cdr.ColorProfile` | Warning | A CorelDRAW drawing's CMYK profile cannot be read or cannot convert; FOGRA39, or the plain formula, converts CMYK instead (Egami.VectorFormats) |
| `Cdr.CompressedSkipped` | Warning | A CorelDRAW compressed list (`cmpr`) is too short or does not inflate; what it held was left out (Egami.VectorFormats) |
| `Cdr.Envelope` | Warning | A CorelDRAW object has an envelope, perspective or distortion transform; a shape is drawn undistorted and an enveloped paragraph frame is laid out as its rectangle (Egami.VectorFormats) |
| `Cdr.FillSkipped` | Warning | A CorelDRAW fill is a PostScript fill or of an unknown kind; the object is left unfilled (Egami.VectorFormats) |
| `Cdr.ImageMissing` | Warning | A CorelDRAW bitmap object's image is not in the file; the object was left out (Egami.VectorFormats) |
| `Cdr.LensSkipped` | Warning | A CMX object has a lens other than a uniform transparency (magnify, fish-eye, wireframe or a non-uniform tint); it is drawn without it (Egami.VectorFormats) |
| `Cdr.ObjectSkipped` | Warning | A CorelDRAW object is of an unknown kind and was left out, or a CMX object's canvas or container part (presumably PowerClip) is not drawn (Egami.VectorFormats) |
| `Cdr.OleSkipped` | Warning | A CorelDRAW drawing embeds an OLE object; it is not drawn (Egami.VectorFormats) |
| `Cdr.PageSkipped` | Warning | A CorelDRAW or CMX page other than the master page is marked as special; it was left out (Egami.VectorFormats) |
| `Cdr.PaletteColor` | Warning | A CorelDRAW colour comes from a palette (such as Pantone) and the file stores no value for it; it is drawn black, as Corel's palette tables are not shipped (Egami.VectorFormats) |
| `Cdr.PatternSkipped` | Warning | A CorelDRAW pattern or texture fill has no image or drawing in the file, or is a vector pattern; the object is left unfilled (Egami.VectorFormats) |
| `Cdr.RecordSkipped` | Warning | A CorelDRAW record ends early or holds values out of range; the record, or the object it belongs to, was left out (Egami.VectorFormats) |
| `Cdr.StreamMissing` | Warning | A record of a CorelDRAW X6 or later file points into a data stream that is missing or too short; what is there was read (Egami.VectorFormats) |
| `Cdr.SymbolSkipped` | Warning | A CorelDRAW drawing holds symbols; their definitions and instances are not drawn (Egami.VectorFormats) |
| `Cdr.TextFill` | Warning | CorelDRAW text is filled with a fountain or pattern; it is drawn in one colour, the fountain's first (Egami.VectorFormats) |
| `Cdr.TextOutline` | Warning | The runs of one CorelDRAW paragraph have different character outlines; all are drawn with the first run's (Egami.VectorFormats) |
| `Cdr.TextSkipped` | Warning | A CMX drawing holds text; CMX text is not drawn and was left out (Egami.VectorFormats) |
| `Cdr.ThumbnailSkipped` | Warning | A CorelDRAW drawing's thumbnail (`DISP`) cannot be read; the drawing has no thumbnail (Egami.VectorFormats) |
| `Cdr.TileOffset` | Warning | A CorelDRAW pattern fill's offset rows or columns are tiled in a plain grid (Egami.VectorFormats) |
| `Cdr.TooDeep` | Warning | A CorelDRAW drawing nests lists or groups deeper than 96 (64 in CMX); what is below was left out (Egami.VectorFormats) |
| `Cdr.Truncated` | Warning | A CorelDRAW file ends inside a chunk; the chunk was read as far as it goes (Egami.VectorFormats) |
| `Color.ConvertedOnLoad` | Info | `ReaderOptions.ConvertColorTo` converted the pixels; from which encoding to which |
| `Decode.FramesSelected` | Info | `ReaderOptions.Frames` chose some frames; how many were read |
| `Decode.ScaleChosen` | Info | For `ReaderOptions.MinimumSize`, the 1/N scale the reader decodes at and the box factor after it |
| `Detect.Format` | Info | The format detected, and how |
| `Eps.BoundingBoxInvalid` | Warning | An EPS file's `%%BoundingBox` is not four numbers enclosing an area, or says `(atend)` with none in the trailer; the file has no bounding box |
| `Eps.ChecksumMismatch` | Warning | An EPS binary header's checksum does not match the header; its offsets were used anyway |
| `Eps.ImageDataDamaged` | Warning | Photoshop's image in an EPS file could not be decoded; the file's TIFF, metafile or EPSI preview was loaded instead |
| `Eps.ImageDataInvalid` | Warning | An EPS file's `%ImageData` comment is not a size, a depth of 1 or 8, a mode from 1 to 4, a block size and an encoding; Photoshop's image was left out |
| `Eps.ImageDataSkipped` | Warning | Photoshop's image in an EPS file is Lab, which Egami does not decode from EPS; the file's preview was loaded instead |
| `Eps.ImageDataTruncated` | Warning | Photoshop's image data in an EPS file ends before its last row; the missing samples are 0 |
| `Eps.LeadingWhitespace` | Warning | An EPS file has up to 64 bytes of spaces, tabs or line breaks before its `%!` line, which EPS does not allow; they were skipped |
| `Eps.MetafileSkipped` | Warning | An EPS file's metafile preview was not drawn because no format in the context reads metafiles; its EPSI preview was loaded instead |
| `Eps.NoPreview` | Debug | An EPS or PostScript file has no preview Egami can show, and PostScript is not run; the load fails with UnsupportedFormatException |
| `Eps.NotPostScript` | Warning | The PostScript section an EPS binary header points at does not start with `%!`; its comments were not read |
| `Eps.PreviewInvalid` | Warning | An EPS file's `%%BeginPreview` comment does not give a size and a depth of 1, 2, 4 or 8 bits; the EPSI preview was left out |
| `Eps.PreviewLoaded` | Warning | The image loaded is an EPS file's preview, not the drawing its PostScript makes, which Egami does not run |
| `Eps.PreviewTruncated` | Warning | An EPSI preview has fewer hex digits than its size needs; the missing pixels are white |
| `Eps.ProfileDamaged` | Warning | An EPS file's ICC profile section runs past the end of the file or the metadata limit, or its hex is broken; it was left out |
| `Eps.SectionPastEnd` | Warning | An EPS binary header puts a section past the end of the file; it was cut to the file, or left out when it starts past the end |
| `Eps.SectionsOverlap` | Warning | Two sections an EPS binary header points at overlap; each was read as the header gives it |
| `Eps.XmpDamaged` | Warning | An EPS file's XMP packet has no end marker or is larger than the metadata limit; it was left out |
| `Exif.Damaged` | Warning | The EXIF block would not parse in full; it is kept as bytes |
| `Exr.BlocksDamaged` | Warning | Blocks of an OpenEXR part cannot be read or decompressed; their pixels are zero |
| `Exr.ChunkTableRebuilt` | Warning | An OpenEXR part's chunk offset table is incomplete or damaged; it was rebuilt by walking the chunks |
| `Font.BadColorGlyph` | Warning | A glyph's color data (COLR, sbix, CBDT or SVG) is damaged, cyclic or deeper than 64 paints; the part that cannot be drawn is left out, or the glyph draws as its outline (Egami.Fonts) |
| `Font.BadContainer` | Warning | A WOFF, WOFF2 or EOT file's header or blocks disagree with its data (a wrong length, a misplaced metadata block, an EOT root string checksum that does not match); the tables are still read (Egami.Fonts) |
| `Font.BadDirectory` | Warning | A font's table directory lists a table outside the file; it was dropped or cut short (Egami.Fonts) |
| `Font.BadGf` | Warning | A TeX GF font file breaks a rule GFtype checks (a pointer, bound, locator or ending byte); its characters are still read (Egami.Fonts) |
| `Font.BadGlyph` | Warning | A glyph's data cannot be read; it draws empty (Egami.Fonts) |
| `Font.BadPk` | Warning | A TeX PK font file does not end as it should; its characters are still read (Egami.Fonts) |
| `Font.BadTexEncoding` | Warning | A TeX encoding file does not list 256 names; it is filled with .notdef or cut (Egami.Fonts) |
| `Font.BadTexMap` | Warning | A font map line cannot be read, or has a slant or extension out of range (Egami.Fonts) |
| `Font.BadTfm` | Warning | A TeX font metrics file has a field TFtoPL calls bad (a size, index, character or ligature step that is wrong); it is repaired as TFtoPL repairs it (Egami.Fonts) |
| `Font.BadTable` | Warning | A font table is damaged; its documented default is used (Egami.Fonts) |
| `Font.BadType1` | Warning | A Type 1 font has a damaged charstring, matrix or encoding, or no .notdef glyph; a glyph keeps what it drew before the fault (Egami.Fonts) |
| `Font.BadVf` | Warning | A TeX virtual font file has something VFtoVP calls bad; it is repaired as VFtoVP repairs it (Egami.Fonts) |
| `Font.FileSkipped` | Warning | A file in a font folder cannot be indexed; it is left out of the collection (Egami.Fonts) |
| `Font.MissingTable` | Warning | A font lacks a table; its documented default is used (Egami.Fonts) |
| `Font.ShapingLimit` | Warning | A font's layout tables drove shaping past its operation or length limits, as a hostile font can; the text is shaped as far as the limits allow (Egami.Fonts) |
| `Font.TransformSkipped` | Warning | `WebFontWriter` could not apply a WOFF2 transform (a glyf table it cannot read, a rebuilt glyf too long for the short loca format, faces sharing glyf but not loca); the tables are stored untransformed (Egami.Fonts) |
| `Gif.BlockTruncated` | Warning | The file ends inside a block |
| `Gif.ColorTableMissing` | Warning | A frame has no color table; it is drawn transparent |
| `Gif.ControlExtensionShort` | Warning | A graphic control extension is shorter than 4 bytes |
| `Gif.DisposalUndefined` | Warning | A frame's disposal method is undefined; it is read as none |
| `Gif.FrameOutsideScreen` | Warning | A frame sticks out of the logical screen |
| `Gif.ImageDataShort` | Warning | A frame's image data ends early |
| `Gif.ImageDataTruncated` | Warning | The file ends inside a frame's image data |
| `Gif.ImageTruncated` | Warning | The file ends inside a frame's header |
| `Gif.IndexOutOfRange` | Warning | A frame uses indices past its color table; they are drawn transparent |
| `Gif.LzwCodeSizeOne` | Warning | An LZW minimum code size of 1, outside the specification |
| `Gif.TrailerMissing` | Warning | The file ends without a trailer |
| `Gif.UnknownBlock` | Warning | An unknown block where a block introducer was expected |
| `Gif.XmpTrailerMissing` | Warning | The XMP application extension lacks its magic trailer |
| `Heic.AlternateColorNotWritten` | Warning | A gain map's alternate color space has no H.273 primaries; the HEIC file names the base's for it |
| `Heic.ExifDamaged` | Warning | A HEIC Exif item's TIFF header offset points past its end; the item was skipped |
| `Heic.FramesDropped` | Warning | A frame of a HEIC image sequence after the first could not be decoded; the frames before it were loaded |
| `Heic.GainMapDropped` | Warning | A HEIC gain map (tmap item) has metadata or an image that cannot be read, or a version Egami does not know; the image loads as SDR only |
| `Heic.MatrixApproximated` | Warning | A HEIC image's matrix coefficients are reserved or constant luminance, which heif-dec does not convert; BT.601's were used |
| `Heic.MatrixUnknown` | Warning | A HEIC image's matrix coefficients have no YuvMatrix; YuvRaster.Load marks the planes BT.601 |
| `Heic.SequenceFirstFrame` | Warning | A HEIC image sequence has inter frames, which Egami.Heic does not decode; its first frame was loaded |
| `Heic.XmpDamaged` | Warning | A HEIC XMP item has a content encoding other than deflate, gzip or br, or compressed data that is damaged; the item was skipped |
| `Heif.ItemCount` | Warning | A HEIF (AVIF) iinf box's entry count differs from the infe boxes it holds; the boxes found are read |
| `Heif.ItemEntryVersion` | Warning | A HEIF (AVIF) infe box has an unknown version; the item was skipped |
| `Heif.OldItemEntry` | Warning | A HEIF (AVIF) infe box of version 0 or 1 has no item type; the item was skipped |
| `Heif.PrimaryItemMissing` | Warning | A HEIF (AVIF) pitm box names an item that has no iinf entry |
| `Heif.PropertiesOfUnknownItem` | Warning | A HEIF (AVIF) ipma box associates properties with an item that has no iinf entry; they were ignored |
| `Heif.ReferenceFromUnknownItem` | Warning | A HEIF (AVIF) iref box has a reference from an item that has no iinf entry; it was ignored |
| `Heif.SecondMeta` | Warning | A HEIF (AVIF) file has a second meta box at the top level; it was ignored |
| `Heif.TrailingData` | Warning | A HEIF (AVIF) file has data after its last whole top-level box that does not form a box; it was ignored |
| `Heif.UnknownLocatedItem` | Warning | A HEIF (AVIF) iloc box locates an item that has no iinf entry; it was ignored |
| `Icc.Unusable` | Warning | The embedded ICC profile is damaged or of a kind Egami cannot use; colors are read as if it were absent |
| `Icns.ElementCut` | Warning | An ICNS element's length runs past the end of the file, so it and the elements after it were skipped; or a PNG element's header gives no usable size, so it was skipped |
| `Icns.EntryDamaged` | Warning | The ICNS entry Load picked could not be decoded; the next best was loaded |
| `Icns.Truncated` | Warning | An ICNS file is shorter than its header says |
| `Ico.DirectoryMismatch` | Warning | An icon's directory gives a size its entry's own header contradicts; the header's was used |
| `Ico.EntryDamaged` | Warning | The entry Load picked could not be decoded; the next best was loaded |
| `Ico.EntrySkipped` | Warning | An icon entry lies outside the file, overlaps another or is neither PNG nor BMP; it was skipped |
| `Ico.MaskMissing` | Warning | A BMP entry ends before its AND mask; the rows without one are opaque |
| `Iptc.Damaged` | Warning | The IPTC datasets would not parse in full; the block is kept as bytes |
| `Iptc.ResourceBlockDamaged` | Warning | The Photoshop resource block that holds IPTC is damaged; it is kept as bytes |
| `Iptc.ValueTooLong` | Warning | An IPTC value is longer than the IIM specification allows; it was kept |
| `Jbig2.ColourExtension` | Warning | A region uses the colour extension (T.88 Amendment 3); it was decoded as bilevel |
| `Jbig2.ColourPaletteSkipped` | Warning | A colour palette segment was skipped; the page decodes as bilevel |
| `Jbig2.RegionClipped` | Warning | A region lies partly outside its page; the part outside was dropped |
| `Jbig2.RegionDamaged` | Warning | A region segment is damaged; it was skipped and the rest of the page decoded |
| `Jbig2.RegionDataShort` | Warning | A region's arithmetic-coded data ends early (the rest of it is what the decoder makes of 1-bits), or MMR data ends early or is damaged (the rows it does not give are white) |
| `Jbig2.ReservedSegment` | Warning | A segment has a type T.88 reserves; it was skipped |
| `Jbig2.Truncated` | Warning | The data ends inside a segment; what it holds was decoded |
| `Jpeg.ArithmeticDamaged` | Warning | Arithmetic-coded data is damaged; the rest of the image is gray |
| `Jpeg.DataEnded` | Warning | The entropy-coded data ends early; the rest is gray or has less detail |
| `Jpeg.EncodingChosen` | Info | The color space, chroma sampling and quality a JPEG save used, with `ColorType` left at Auto |
| `Jpeg.EoiMissing` | Warning | The file ends before its end-of-image marker; the scans so far were decoded |
| `Jpeg.ExtendedXmpIncomplete` | Warning | The extended XMP packet is missing parts; it was dropped |
| `Jpeg.ExtendedXmpOverLimit` | Warning | The extended XMP packet is over the metadata limit; it was dropped |
| `Jpeg.GainMapDropped` | Warning | A gain map was found but its metadata or image cannot be read; the SDR image loads without it |
| `Jpeg.IccIncomplete` | Warning | Parts of the ICC profile are missing; it was dropped |
| `Jpeg.MpfDamaged` | Warning | The Multi-Picture Format index is damaged; only the primary image is listed and loaded |
| `Jpeg.PhotoshopOverLimit` | Warning | The Photoshop resource block is over the metadata limit; it was dropped |
| `Jpeg.RestartResync` | Warning | A restart marker is missing or out of order; decoding picked up at the next one |
| `Jpeg.ScanRepeated` | Warning | A lossless scan codes only components earlier scans coded; it was skipped |
| `Jpeg.SegmentTruncated` | Warning | A segment between scans is cut off |
| `Jpeg.StrayBytes` | Warning | Stray bytes between segments after a scan were skipped |
| `Jpeg.ThumbnailDropped` | Warning | A lossless transform could not turn the EXIF thumbnail with the image (it is not a JPEG, or is damaged); it was left out |
| `Jpeg.TransformSkipped` | Warning | A lossless transform had no whole MCU to mirror on an edge, so it left that edge, or the whole image for auto-orientation, as it was |
| `Jpeg2000.ChannelsDropped` | Warning | Channels that are neither color nor alpha (by the channel definitions, or beyond the color space's count), or the alpha of a CMYK image, were not loaded |
| `Jpeg2000.ExtraCodestreams` | Warning | A JPX file holds several codestreams; only the first was read |
| `Jpeg2000.MissingTiles` | Warning | Tiles have no data in the codestream; they were left black |
| `Jpeg2000.SignedSamples` | Warning | Signed samples were offset by half their range to load as unsigned |
| `Jpeg2000.Truncated` | Warning | The codestream ends before its last packet; what it holds was decoded |
| `Jxl.BoxDropped` | Warning | A JPEG XL metadata box (Exif, xml, jumb, jhgm, jbrd, jxli or brob) is over SafetyLimits.MaxMetadataBytes, or opens to more; it was skipped. After many dropped `brob` boxes the rest are not opened |
| `Jxl.BrobDropped` | Warning | A JPEG XL brob box is too small, compresses a box that must not be compressed, or holds broken Brotli data; it was dropped |
| `Jxl.ExifDropped` | Warning | A JPEG XL Exif box's TIFF header offset is missing or points past the box; the box was dropped |
| `Jxl.GainMapDropped` | Warning | A JPEG XL jhgm gain map box is damaged, or its metadata or map cannot be read; the SDR image loads without it |
| `Jxl.IccProfileIgnored` | Warning | A JPEG XL ICC profile is for neither RGB nor gray and the image has no black channel; it was left aside |
| `Jxl.IccProfileUnusable` | Warning | A JPEG XL ICC profile cannot be used to convert colors, and the pixels need no conversion; it was kept as it is |
| `Jxl.LevelInvalid` | Warning | A JPEG XL jxll box holds a level other than 5 or 10; it is ignored |
| `Jxl.RegionGroups` | Debug | How many of a JPEG XL frame's pass groups ReaderOptions.Region needed; the others were not decoded |
| `Jxl.TrailingData` | Warning | A JPEG XL file ends with bytes after its last box that do not make a whole box; they were ignored |
| `Limits.Exceeded` | Debug | A safety limit is about to fail the load: its name, the limit and the value found |
| `Lottie.Cycle` | Warning | Layers, mattes or precompositions of a Lottie animation hold each other; the cycle was cut (Egami.VectorFormats) |
| `Lottie.Expression` | Warning | A Lottie property has an expression other than `loopIn` or `loopOut`; scripts are never run, so the property keeps its keyframes (Egami.VectorFormats) |
| `Lottie.Image` | Warning | A picture of a Lottie animation cannot be read, or is outside the file with no resolver allowing it; it was left out (Egami.VectorFormats) |
| `Lottie.MissingAsset` | Warning | A Lottie layer names a precomposition or image asset that is not there (Egami.VectorFormats) |
| `Lottie.MissingLayer` | Warning | A Lottie layer names a parent or matte source that is not there (Egami.VectorFormats) |
| `Lottie.Slot` | Warning | A value was given for a Lottie slot that nothing in the animation takes: an unknown name, or a value of another kind (Egami.VectorFormats) |
| `Lottie.Theme` | Warning | A theme of a .lottie package, or a rule of one, could not be applied (Egami.VectorFormats) |
| `Lottie.ThreeD` | Warning | A Lottie animation has 3D layers, which are drawn flat, or letters turned in 3D, which stay flat (Egami.VectorFormats) |
| `Lottie.TooDeep` | Warning | Lottie precompositions or shape groups nest more than 32 deep; the deeper ones were left out (Egami.VectorFormats) |
| `Lottie.Unsupported` | Warning | A feature of a Lottie animation is not drawn (the message says which) (Egami.VectorFormats) |
| `Lottie.Version` | Warning | A Lottie file states a newer specification version than 1.0.1 (Egami.VectorFormats) |
| `Metafile.BadBitmap` | Warning | A bitmap in a record or a pattern brush cannot be decoded, or the bitmaps of one playback are past `SafetyLimits.MaxTotalBytes` in all; it is not drawn, or the brush draws black (Egami.Metafiles) |
| `Metafile.BadChecksum` | Warning | A placeable WMF header's checksum does not match; the header is used anyway, as Windows does (Egami.Metafiles) |
| `Metafile.BadHeader` | Warning | A header field cannot be used (0 units per inch, a description outside the header); a default is used or the field ignored (Egami.Metafiles) |
| `Metafile.BadObject` | Warning | An EMF+ object split over several records is broken (no size, interrupted, larger than the file); it is skipped (Egami.Metafiles) |
| `Metafile.BadRecord` | Warning | A record's fields do not fit its size, or describe geometry that cannot be drawn, or clip outlines cross too often to combine; that record is skipped, or the clip applied a part at a time, or a compound pen too costly for its path is drawn as one line, and playback goes on (Egami.Metafiles) |
| `Metafile.CgmApplicationData` | Warning | A CGM holds application data, which draws nothing (Egami.Metafiles) |
| `Metafile.CgmCorruptElement` | Warning | A CGM element is broken (it ends before its parameters do); it is left out (Egami.Metafiles) |
| `Metafile.CgmElementNotDrawn` | Warning | A CGM element this version does not draw or apply, such as a symbol of a library or a generalized drawing primitive; it is left out, and the warning names it once (Egami.Metafiles) |
| `Metafile.CgmEscape` | Warning | A CGM ESCAPE element, private to a device or a registry, is not applied; the message gives its number (Egami.Metafiles) |
| `Metafile.CgmMessage` | Warning | A CGM holds a MESSAGE element; the warning quotes it (Egami.Metafiles) |
| `Metafile.CgmPictureCount` | Warning | A CGM holds several pictures and `Metafile.Load` read the first; `Metafile.LoadAll` reads them all (Egami.Metafiles) |
| `Metafile.CgmUnknownElement` | Warning | A CGM element the standard does not define; it is left out (Egami.Metafiles) |
| `Metafile.CgmValueNotApplied` | Warning | A value of a CGM element cannot be applied, such as an unknown hatch style, an undefined line type or an application structure attribute that is not WebCGM's; the nearest thing is drawn, or the value ignored (Egami.Metafiles) |
| `Metafile.FallbackImage` | Warning | `EmfCanvas` drew something EMF has no record for in this version (a sweep or two-point conical gradient, a clamped image paint, a blend mode or blur, an image mask, a mesh, a layer whose shapes overlap with opacity, or one with blending, a filter or a mask; in a GDI-only file, also a turned or mirrored image) as an image; one warning per kind (Egami.Metafiles) |
| `Metafile.FontSubstituted` | Warning | A text record names a face that is not installed; a metric-compatible or generic face is used (in WMF and EMF with the record's own advances), or, with no font at all, the text is not drawn (design question 8) (Egami.Metafiles) |
| `Metafile.GlyphIndices` | Warning | Text given as glyph indices of a face that is not installed is skipped, since the indices would show wrong letters in another face (design question 9) (Egami.Metafiles) |
| `Metafile.NoEndRecord` | Warning | The file ends without its end-of-file record; the records before the end are played (Egami.Metafiles) |
| `Metafile.NoPlaceableHeader` | Warning | A WMF has no placeable header; it is sized by its window extent at 96 DPI (design question 10) (Egami.Metafiles) |
| `Metafile.RasterOperation` | Warning | A mix mode or raster operation has no Egami equivalent; it is drawn as a copy (design question 7) (Egami.Metafiles) |
| `Metafile.SkippedRecord` | Warning | Records Egami.Metafiles does not draw (flood fills, OpenGL, escapes, unknown types); they are skipped, once reported per kind (Egami.Metafiles) |
| `Metafile.TextApproximated` | Warning | An EMF+ DrawString has no layout width; its text is aligned from its origin instead (Egami.Metafiles) |
| `Metafile.TooDeep` | Warning | A metafile inside a metafile is nested deeper than 8 levels, or metafiles inside one are drawn more often than one playback allows; it is not drawn (design question 12) (Egami.Metafiles) |
| `Metafile.TruncatedRecord` | Warning | A record claims more bytes than the file or its EMF+ comment holds, or a CGM ends before END METAFILE; reading stops there and what came before is kept (Egami.Metafiles) |
| `Odg.ConnectorRoute` | Warning | A connector stores no route (`svg:d`); it is drawn as a straight line between its ends (Egami.VectorFormats) |
| `Odg.ControlSkipped` | Warning | A form control is not drawn; it was left out (Egami.VectorFormats) |
| `Odg.CustomShapeFallback` | Warning | A custom shape's enhanced geometry has no path that can be evaluated; it is drawn as its box (Egami.VectorFormats) |
| `Odg.EmptyShape` | Warning | A polyline, polygon or path has too few points or no path data that reads; it was left out (Egami.VectorFormats) |
| `Odg.ExternalPicture` | Warning | A picture is linked from outside the drawing; linked files are never read, so it was left out (Egami.VectorFormats) |
| `Odg.ExtrusionSkipped` | Warning | A custom shape's 3D extrusion is not drawn; the shape is drawn flat (Egami.VectorFormats) |
| `Odg.FillFallback` | Warning | A gradient, hatch or bitmap fill names a definition that is missing or broken; the shape is filled with its fill colour (Egami.VectorFormats) |
| `Odg.FillUnknown` | Warning | A fill kind (`draw:fill`) is not one ODF defines; the shape is not filled (Egami.VectorFormats) |
| `Odg.FloatingFrameSkipped` | Warning | A floating frame (a linked document) is not drawn; it was left out (Egami.VectorFormats) |
| `Odg.FontSubstituted` | Warning | A font face is not installed; a metric-compatible or generic face was used, or, with no font at all, its text was not drawn (Egami.VectorFormats) |
| `Odg.FontworkSkipped` | Warning | Fontwork (text set on a custom shape's path) is laid out as ordinary text (Egami.VectorFormats) |
| `Odg.FormsSkipped` | Warning | A page's form definitions are not drawn; their controls were left out (Egami.VectorFormats) |
| `Odg.ImageBullet` | Warning | A list uses picture bullets; they are drawn as round bullets (Egami.VectorFormats) |
| `Odg.MarkerMissing` | Warning | A line end (`draw:marker`) is not in the styles or cannot be read; the line has no end there (Egami.VectorFormats) |
| `Odg.MediaSkipped` | Warning | Media (`draw:plugin`) without a picture of it was left out (Egami.VectorFormats) |
| `Odg.MonoPicture` | Warning | A black and white picture (`draw:color-mode` mono) is drawn in greys (Egami.VectorFormats) |
| `Odg.ObjectSkipped` | Warning | An embedded object (a chart, a formula) has no replacement picture in the file; it was left out (Egami.VectorFormats) |
| `Odg.PageSize` | Warning | A page layout gives no usable page size; the page is A4 (Egami.VectorFormats) |
| `Odg.PictureAdjustment` | Warning | A picture's luminance, contrast, colour or gamma adjustment is not applied; the picture is drawn as stored (Egami.VectorFormats) |
| `Odg.PictureMissing` | Warning | A picture the drawing names is not in the package; it was left out (Egami.VectorFormats) |
| `Odg.PictureSkipped` | Warning | A picture could not be read (broken data, an unknown format); it was left out (Egami.VectorFormats) |
| `Odg.Scene3dSkipped` | Warning | A 3D scene is not drawn, as the file stores no picture of it; it was left out (Egami.VectorFormats) |
| `Odg.ShapeSkipped` | Warning | A shape of a kind this package does not draw was left out (Egami.VectorFormats) |
| `Odg.SoftEdgeSkipped` | Warning | A soft edge (`loext:softedge-radius`) is not drawn; the shape keeps its hard edge (Egami.VectorFormats) |
| `Odg.StyleMissing` | Warning | A dash or transparency gradient a style names is not in the styles; the line is drawn solid, or the fill without it (Egami.VectorFormats) |
| `Odg.TableSkipped` | Warning | A table in a drawing is not drawn; it was left out (Egami.VectorFormats) |
| `Odg.TextOutline` | Warning | Outlined text (`style:text-outline`) is drawn filled (Egami.VectorFormats) |
| `Odg.TextScale` | Warning | Runs of one paragraph with different character widths (`style:text-scale`) are drawn at the first run's width (Egami.VectorFormats) |
| `Odg.ThumbnailShapeSkipped` | Warning | A page thumbnail shape (handout and notes views) was left out (Egami.VectorFormats) |
| `Odg.ThumbnailSkipped` | Warning | The package's thumbnail could not be read; `VectorDrawing.Thumbnail` is null (Egami.VectorFormats) |
| `Odg.TileOffset` | Warning | A bitmap fill's offset rows or columns (`draw:tile-repeat-offset`) are tiled in a plain grid (Egami.VectorFormats) |
| `Odg.TooDeep` | Warning | Groups nest deeper than 64; the shapes below were left out (Egami.VectorFormats) |
| `Odg.VerticalText` | Warning | Vertical text (`style:writing-mode` tb-rl) is laid out horizontally (Egami.VectorFormats) |
| `Operation.ChainPlanned` | Info | The planner changed a chain: a crop fused into a resize, color steps fused, a no-op draw dropped |
| `Operation.GainMapDropped` | Warning | A step changed pixel values, or moved them in a way the gain map cannot follow; the gain map was dropped and the image saves as SDR only |
| `Operation.GeoReferenceDropped` | Warning | A step moved pixels in a way the geo-reference cannot follow (a free-angle rotation, skew, perspective transform, warp or custom step that changes the size); the `GeoReference` was dropped |
| `Parallel.Bands` | Debug | How many bands and threads a parallel decode or encode uses |
| `Png.ActlAfterData` | Warning | The acTL chunk comes after the image data; the file is read as a still PNG |
| `Png.ActlFrameCount` | Warning | The acTL chunk gives an impossible frame count; the file is read as a still PNG |
| `Png.ActlLength` | Warning | The acTL chunk has the wrong length; the file is read as a still PNG |
| `Png.ActlRepeated` | Warning | A second acTL chunk was ignored |
| `Png.AdlerMismatch` | Warning | The image data's Adler-32 checksum is wrong |
| `Png.AnimationTruncated` | Warning | The file ends inside the animation; the frames before are kept |
| `Png.ChecksumMismatch` | Warning | An ancillary chunk's CRC is wrong; the chunk was ignored |
| `Png.ChunkMalformed` | Warning | An ancillary chunk is malformed; it was ignored |
| `Png.ChunkOutOfOrder` | Warning | A chunk breaks an ordering rule; it was ignored |
| `Png.ChunkOutOfPlace` | Warning | A chunk appears where it may not; it was ignored |
| `Png.ChunksNotRead` | Warning | A chunk after the frames a range asks for is damaged; it and what follows were not read |
| `Png.ChunkTruncated` | Warning | The file ends inside a chunk after the image data |
| `Png.ColorTypeChosen` | Info | The color type, bit depth and palette a PNG save chose, with `ColorType` left unset |
| `Png.DamageAfterLastRow` | Warning | The compressed data is damaged after the last row |
| `Png.DataAfterLastRow` | Warning | The image data has extra bytes after the last row |
| `Png.DataEmpty` | Warning | The image data ends before any row; the image is transparent black |
| `Png.DataTruncated` | Warning | The file ends inside the image data |
| `Png.ExifDuplicate` | Warning | EXIF is given twice (eXIf and a raw profile); the first is used |
| `Png.FctlUnknownOps` | Warning | An fcTL chunk has unknown disposal or blend values; they are read as 0 |
| `Png.FdatMissing` | Warning | An fcTL chunk is not followed by fdAT; the animation ends there |
| `Png.FramesExtra` | Warning | There are more frames than acTL gives; the rest were ignored |
| `Png.FramesMissing` | Warning | There are fewer frames than acTL gives |
| `Png.IendData` | Warning | The IEND chunk has data |
| `Png.IendMissing` | Warning | The file ends without an IEND chunk |
| `Png.IndexOutOfRange` | Warning | Pixels use palette indices past the palette; they were made black |
| `Png.PaletteTooLong` | Warning | The palette has more entries than the bit depth can index |
| `Png.RawProfileInvalid` | Warning | A "Raw profile type" text chunk cannot be decoded; it is kept as text |
| `Png.RowsMissing` | Warning | The image data ends early; the rows not decoded are transparent black |
| `Png.SequenceError` | Warning | An APNG sequence number is out of order |
| `Png.TrnsInvalid` | Warning | The tRNS chunk does not fit the color type; it was ignored |
| `Png.XmpDuplicate` | Warning | XMP is given twice (iTXt and a raw profile); the iTXt chunk is used |
| `Pnm.DataAfterImage` | Warning | More data follows the image; only the first image is read |
| `Pnm.RowsMissing` | Warning | The pixel data ends or is damaged; the rows not decoded are black |
| `Pnm.SamplesClamped` | Warning | Samples above the maxval were clamped |
| `Pnm.TupleTypeMismatch` | Warning | The PAM tuple type does not fit the depth; the image is read by its depth |
| `Pnm.UnknownHeaderLine` | Warning | An unknown PAM header line was ignored |
| `Psd.AdjustmentSkipped` | Warning | Flattening left out adjustment layers of a kind Egami does not apply (noise gradient maps, color lookups that are not CUBE tables, version 3 photo filters); the warning names them |
| `Psd.BlendModeUnknown` | Warning | Flattening blended layers with a blend mode Egami does not know as Normal; the warning names them |
| `Psd.ChannelsDropped` | Warning | A multichannel file has no color model; its first channel was loaded as gray and the rest were not |
| `Psd.ClippingBlendSkipped` | Warning | Clipped layers set to blend with the layers under their base were blended with the base alone |
| `Psd.DataTruncated` | Warning | The file ends inside the flattened image; the missing pixels are 0 |
| `Psd.EffectsSkipped` | Warning | Flattening left out layer effects it cannot draw (noise gradients, missing patterns, effects on knockout layers, damaged settings); the warning names the layers |
| `Psd.FillSkipped` | Warning | Flattening left out fill layers it cannot draw (noise gradients, patterns the document does not hold); the warning names them |
| `Psd.FlattenUnsupported` | Warning | Load was asked to flatten a bitmap, indexed, multichannel or 32-bit Lab file; the stored composite was loaded |
| `Psd.LayerDataDamaged` | Warning | A layer channel's data is damaged or uses an unknown compression; its missing pixels are 0 |
| `Psd.LayerDataTruncated` | Warning | A layer channel's data ends early; its missing pixels are 0 |
| `Psd.LayersDamaged` | Warning | A layer record is damaged; the records after it were not read, which the flattened image does not need |
| `Psd.NoComposite` | Warning | The file was saved without Maximize Compatibility and `PsdComposite.Stored` was asked for; its stored placeholder was loaded |
| `Psd.ProfileUnreadable` | Warning | The embedded ICC profile of a CMYK file could not be read; its layers use FOGRA39's inks |
| `Psd.ResourcesDamaged` | Warning | An image resource is damaged; the resources after it were skipped |
| `Psd.RowShort` | Warning | A PackBits row decodes short; the rest of it is 0 |
| `Qoi.DataAfterEnd` | Warning | Data follows the last pixel where the end marker should be |
| `Qoi.EndMarkerMissing` | Warning | The file ends without the QOI end marker |
| `Qoi.RowsMissing` | Warning | The file ends early; the rows not decoded are transparent black |
| `Radiance.RowsMissing` | Warning | The file ends early; the scanlines not decoded are black |
| `Save.AlphaDropped` | Warning | The format, as written with these options, has no alpha; translucent pixels were written opaque |
| `Save.AniDelayRaised` | Warning | ANI frames shown for less than 20 ms were written as 100 ms, as browsers play such GIF frames |
| `Save.AniLoops` | Warning | The raster's LoopCount was not 0; ANI animations always loop, so it was not written |
| `Save.AniTooLarge` | Warning | `AniWriterOptions.Encoding` is BMP at sizes whose entries do not all start within a frame's first 64 KiB, so Windows will not load the cursor |
| `Save.ColorsQuantized` | Warning | The image has more colors than the palette holds; it was reduced |
| `Save.ConvertedToRgb` | Warning | The format holds no CMYK; the inks were converted to RGB |
| `Save.DepthReduced` | Warning | Samples deeper than the format holds were rounded, or floating-point samples clipped to integers |
| `Save.FramesDropped` | Warning | The format holds one image here; only the first frame was written |
| `Save.GainMapDropped` | Warning | The format holds no gain map, or the map no longer fits the image; the SDR base was written without it |
| `Save.HdrClipped` | Warning | An HDR raster with light above reference white was saved to a format that holds 0 to 1; the highlights were clipped and ToneMap would have kept them |
| `Save.IcnsFitted` | Warning | A raster that is not one of ICNS's entry sizes was fitted to the largest one it fills |
| `Save.IcoFitted` | Warning | A raster larger than an icon entry's 256 × 256 was fitted to 256 |
| `Save.MetadataDropped` | Warning | Metadata the format cannot hold, or that is too large for it, was not written |
| `Save.OptionIgnored` | Warning | An option the format cannot honor for this save was not applied |
| `Streaming.BufferGrown` | Debug | An incremental decode's buffer grew past its first size to hold bytes not yet decoded |
| `Streaming.ReadWhole` | Debug | A stream that cannot seek was read into memory whole, to find every image |
| `Streaming.Replayed` | Debug | A transcode of a stream that cannot seek kept the bytes it read to plan, and read them again |
| `Svg.AnimationCycle` | Warning | The begin values of SMIL animations depend on each other in a loop that never moves time forward; those dependencies are ignored, as SMIL breaks cyclic dependencies (Egami.Svg) |
| `Svg.AnimationLimit` | Warning | The SMIL animations' timing needs more interval steps than the timeline allows before the time asked for; later intervals are missing (Egami.Svg) |
| `Svg.AnimationLength` | Warning | An animation drawn as frames (`RasterizeAnimation`, `RenderFrames`, or `Raster.Load` with `SvgDecodeOptions.AnimationFrameRate`) runs forever without a common loop period, or ends after `SvgAnimationOptions.MaxLength`; frames are drawn for that long (Egami.Svg) |
| `Svg.Approximated` | Warning | A blend mode or call SVG cannot express was written as the nearest SVG can draw, or left out (Egami.Svg's SvgCanvas) |
| `Svg.BadAnimation` | Warning | An animation element's attribute cannot be read (begin, end, dur, repeatCount, keyTimes, keySplines, values) or names no target; the value is ignored, or the animation has no effect (Egami.Svg) |
| `Svg.BadAttribute` | Warning | An attribute's value cannot be read (a length, number, list, viewBox or keyword); it is ignored, as browsers ignore it (Egami.Svg) |
| `Svg.BadPathData` | Warning | Path data breaks the grammar; the path is drawn up to the error, as SVG says (Egami.Svg) |
| `Svg.BadReference` | Warning | A reference (href, url(#id) in fill, stroke, clip-path, mask, marker) names no element of the right kind, forms a cycle, or nests too deep; what refers to it draws as SVG says for a missing reference (Egami.Svg) |
| `Svg.BadStyle` | Warning | A property's value cannot be used where it is applied; the inherited or initial value is used (Egami.Svg) |
| `Svg.BadStyleSheet` | Warning | A style sheet or style attribute has a CSS syntax error; the declaration or rule is dropped and the rest applies, as CSS says (Egami.Svg) |
| `Svg.DefaultSize` | Warning | The root has no width, height or viewBox to size it; it is drawn at 100 by 100 pixels, as resvg does (Egami.Svg) |
| `Svg.FallbackImage` | Info | A drawing call SVG cannot express was drawn by Egami and embedded as a PNG image (Egami.Svg's SvgCanvas) |
| `Svg.FilterLimit` | Warning | The filtered images a canvas keeps, such as a `PictureRecorder`, reached `MaxTotalBytes`; later filters are drawn smaller or left out (Egami.Svg) |
| `Svg.FontNotEmbedded` | Warning | A font's license forbids embedding a subset, or it could not be subset; its text names the font only (Egami.Svg's SvgCanvas) |
| `Svg.FontNotFound` | Warning | A font-family names a family no font has, or no font is available at all; the next family, the serif family or no text is drawn (Egami.Svg) |
| `Svg.FontNotLoaded` | Warning | An @font-face rule has no single family, or none of its sources could be read; the family falls back (Egami.Svg) |
| `Svg.ImageNotLoaded` | Warning | An image was not loaded: no resolver allows its URI, the resolver refused it, or it cannot be decoded; it draws nothing (Egami.Svg) |
| `Svg.NoNamespace` | Warning | The root svg element has no namespace; its elements are read as SVG anyway (Egami.Svg) |
| `Svg.Unsupported` | Warning | An element Egami.Svg does not draw (foreignObject, and text until stage C); it is skipped (Egami.Svg) |
| `Svg.UnsupportedColor` | Warning | A color uses CSS Color 4 syntax, which SVG here does not read (question 5); the initial value is used (Egami.Svg) |
| `Svg.WarningsLeftOut` | Warning | A load had more than 1,000 warnings; this one stands for the rest (Egami.Svg) |
| `Text.LcdFallback` | Warning | LCD text edging could not be drawn (no pixel geometry, a canvas without 8-bit RGB, a layer, or a paint other than solid source-over); the text was drawn with grayscale antialiasing, reported once per canvas (Egami.Drawing) |
| `Tga.ExtensionInPixels` | Warning | The TGA 2.0 extension area starts inside the image data, which is damage |
| `Tga.IndexOutOfRange` | Warning | Pixels use indices outside the color map; they are drawn black |
| `Tga.RowsMissing` | Warning | The pixel data ends or is damaged; the rows not decoded are black |
| `Tga.RunPastImage` | Warning | An RLE packet goes past the end of the image; the rest of it was ignored |
| `Tiff.ByteCountsMissing` | Warning | A page has no usable byte counts; they were worked out |
| `Tiff.ColorMap8Bit` | Warning | The ColorMap holds 8-bit values, not the 16-bit values TIFF 6.0 asks for; they were read as 8-bit colors |
| `Tiff.ExtraSamplesDropped` | Warning | Extra samples that are not alpha were dropped; `TiffImage.ReadBand` reads them |
| `Tiff.Float64Narrowed` | Warning | 64-bit floating-point samples were read as 32-bit |
| `Tiff.GdalMetadataDamaged` | Warning | GDAL_METADATA is not well-formed XML; it was skipped |
| `Tiff.GdalNoDataDamaged` | Warning | GDAL_NODATA is not a number; it was skipped |
| `Tiff.GeoKeyDamaged` | Warning | A GeoKey's value lies outside its pool; the key was skipped |
| `Tiff.GeoKeyRepeated` | Warning | A GeoKey appears twice; the first was kept |
| `Tiff.GeoKeysDamaged` | Warning | The GeoKey directory is damaged; the keys it holds were read, or none |
| `Tiff.GeoScaleDamaged` | Warning | ModelPixelScale does not have 3 values; it was skipped |
| `Tiff.GeoTagDamaged` | Warning | A GeoTIFF or GDAL tag has the wrong type or count, or lies outside the file; it was skipped |
| `Tiff.GeoTagsConflict` | Warning | A page has both ModelTransformation and ModelPixelScale; the transformation was used |
| `Tiff.GeoTiepointDamaged` | Warning | ModelTiepoint's values are not whole tie points; the whole ones were kept |
| `Tiff.GeoTiepointMissing` | Warning | ModelPixelScale has no tie point to anchor it; it was skipped |
| `Tiff.GeoTransformationDamaged` | Warning | ModelTransformation does not have 16 values; it was skipped |
| `Tiff.GeoTransformInvalid` | Warning | The geo tags give a transform that is not finite; it was skipped |
| `Tiff.IfdDamaged` | Warning | An IFD in the chain is damaged; the pages before it were read |
| `Tiff.IfdLoop` | Warning | The IFD chain loops; it was read up to there |
| `Tiff.IfdOutside` | Warning | The next IFD lies outside the file; the pages before it were read |
| `Tiff.IfdOverlap` | Warning | The chain's IFDs overlap and together are longer than the file; it was read up to there |
| `Tiff.InksNotCmyk` | Warning | A page has inks that are not CMYK; only the first was read, as gray |
| `Tiff.OffsetsMissing` | Warning | A page has fewer strip or tile offsets than it needs; the rest is black |
| `Tiff.PhotometricMissing` | Warning | A page has no PhotometricInterpretation; it was read as RGB or gray |
| `Tiff.PredictorIgnored` | Warning | A predictor with a compression it means nothing to was ignored |
| `Tiff.RowsPerStripZero` | Warning | RowsPerStrip is 0; the page was read as one strip |
| `Tiff.SignedSamples` | Warning | Signed samples were offset so 0 is the middle value |
| `Tiff.SubIfdDamaged` | Warning | An EXIF, GPS or other sub-IFD is damaged; it was skipped |
| `Tiff.TileSizeOdd` | Warning | Tiles are not multiples of 16, as TIFF 6.0 requires; they were read as they are |
| `Tiff.UnitsShort` | Warning | Strips or tiles decode to fewer bytes than their rows; the rest is zero |
| `Webp.AlphaDamaged` | Warning | The alpha data is short or damaged; the missing rows are opaque or transparent |
| `Webp.AlphaEmpty` | Warning | The ALPH chunk is empty; the image is read as opaque |
| `Webp.AlphaRepeated` | Warning | A second ALPH chunk was ignored |
| `Webp.AnimationFlagWithoutFrames` | Warning | The header says animated, but the file holds a still image |
| `Webp.AnimInvalid` | Warning | The ANIM chunk has the wrong size; it was ignored |
| `Webp.AnmfShort` | Warning | An ANMF chunk is too short for its header; the frame was skipped |
| `Webp.ChunkBetweenFrames` | Warning | A chunk lies between the frames of an animation; it was ignored |
| `Webp.ChunkHeaderTruncated` | Warning | The file ends inside a chunk header |
| `Webp.ChunkPastRiff` | Warning | A chunk's size runs past the RIFF data |
| `Webp.ChunkTruncated` | Warning | The file ends inside a chunk |
| `Webp.EncodingChosen` | Info | Lossless or lossy, and the quality, a WebP save used with `Lossless` left unset |
| `Webp.ExifRepeated` | Warning | A second EXIF chunk was ignored |
| `Webp.FileTruncated` | Warning | The file ends early, or before the end the RIFF size gives |
| `Webp.FrameChunkPastAnmf` | Warning | A frame's image chunk runs past its ANMF chunk |
| `Webp.FrameOutsideCanvas` | Warning | A frame reaches past the canvas; it was clipped |
| `Webp.FramesWithoutAnimationFlag` | Warning | The file holds ANMF frames, but the header does not say it is animated |
| `Webp.IccAfterImage` | Warning | The ICCP chunk comes after the image data; it was read anyway |
| `Webp.LossyDataEnded` | Warning | The lossy image data ends early; the rest is decoded from zeros |
| `Webp.MetadataOverLimit` | Warning | A metadata chunk is over the metadata limit; it was dropped |
| `Webp.RiffSizeMismatch` | Warning | The RIFF size does not match the file |
| `Webp.RowsMissing` | Warning | The lossless data is damaged; the rows from there on are transparent black |
| `Webp.SecondImage` | Warning | A second image chunk follows the image; it was ignored |
| `Webp.TrailingBytes` | Warning | Bytes after the last chunk are too few for another; they were ignored |
| `Webp.XmpRepeated` | Warning | A second XMP chunk was ignored |
| `WorldFile.Damaged` | Warning | With `ReaderOptions.ReadWorldFile`, the world file beside the image is not six finite numbers; it was skipped |
| `Xmp.Damaged` | Warning | The XMP packet is not well-formed XML; it is kept as bytes |
