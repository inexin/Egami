# Sixel

Sixel is DEC's bitmap graphics, drawn by terminals such as xterm, mlterm, foot, WezTerm and Windows Terminal: a device control
string of characters, each a column of six pixels, with color registers. Egami reads and writes it through the
Egami.Formats.Extended package: register it with `WithSixel()` or `WithExtendedFormats()` ([Extended formats](extended.md)).

| | |
| --- | --- |
| Reads | `DCS P1;P2;P3 q ... ST`, 7 or 8-bit; repeats, raster attributes, RGB and HLS color definitions, any register number; text and other escape sequences around the string; several strings as frames |
| Writes | Up to 256 color registers, transparent pixels left undrawn, run-length coded |
| Natural pixel type | `Rgba8` |
| `FormatInfo` | `SixelFormat.Info`: name `Sixel`, extensions `.six` and `.sixel`, MIME type `image/x-sixel` |

[!code-csharp[](../../../tests/Egami.DocSamples/FormatsExtended.cs#sixel)]

## Reading

The pixels are the sixel grid. Sixel pixels are often not square: the ratio is in `SixelDetails.PixelAspectRatio`, width over
height (0.5 when a file says nothing), and `SixelReaderOptions.ApplyAspectRatio` stretches tall pixels on request. Pixels no
sixel sets are transparent when the string's background parameter (P2) is 1, and otherwise take register 0's color or
`SixelReaderOptions.Background`. The size is the larger of the size the raster attributes declare and what is drawn.

`Raster.Load` gives the first string and `LoadAll` every one. `IndexedImage.Load` keeps the file's register numbers when the
image draws with at most 256 colors and no register is redefined after it was drawn with.

A string that ends early keeps what it drew, with the warning `Sixel.CutOff`; a strict read throws. Repeat counts and raster
sizes are bounded by the context's [safety limits](../guides/untrusted-input.md), before memory is taken for them.

The signature is found after up to 4 KB of white space and other escape sequences, so captured terminal output loads.

## Writing

The writer chooses the registers with `SixelWriterOptions.Palette` (at most 256 colors, Floyd-Steinberg dithering), rounds
each to Sixel's steps of one percent, and writes `DCS 0;1;0 q`, the raster attributes, the registers and the bands of six rows.
A pixel below the palette's alpha threshold is not drawn. An `IndexedImage` saves its indices and palette as they are.
`SixelWriterOptions.EightBitControls` writes the single bytes 0x90 and 0x9C around the string. Streamed encodes gather all
rows before writing, since the registers come first.

## In a terminal

[`egami show`](../cli/index.md#pictures-in-the-terminal) draws any picture Egami reads in the terminal, as Sixel where the
terminal can.
