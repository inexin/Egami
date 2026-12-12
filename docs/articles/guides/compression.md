# Deflate compression

`DeflateCompressor` in `Egami.Compression` writes DEFLATE (RFC 1951) data, bare or wrapped as zlib (RFC 1950) or gzip
(RFC 1952), with no native code. It is a port of libdeflate 1.27 and gives the same bytes as libdeflate at every level, from 0
(stored blocks only) through 1 to 9 (faster to smaller) to 10 to 12 (the near-optimal parser, slowest and smallest).
The default, `DeflateCompressor.DefaultLevel`, is 6, as in libdeflate.

[!code-csharp[](../../../tests/Egami.DocSamples/CompressionSamples.cs#deflate-compress)]

A compressor compresses a whole buffer in one call. It holds its own working memory, so create one per thread and reuse it:
calls after the first allocate nothing. `GetMaxCompressedLength` gives a destination size that always fits; `TryCompress`
reports a destination that is too small instead of throwing. `DeflateFormat` picks the framing: `Raw` for ZIP entries, `ZLib`
for PNG and TIFF, `Gzip` for `.gz` files. Any DEFLATE decoder, .NET's `ZLibStream` among them, reads the output.

## Streams

`DeflateWriteStream` is a write-only stream that compresses what is written to it and passes the result to another stream. It
is what Egami's PNG, DICOM and word-dictionary writers use, and what you want when the data does not arrive as one buffer.

[!code-csharp[](../../../tests/Egami.DocSamples/CompressionSamples.cs#deflate-write-stream)]

Dispose the stream (or `await using` it) to compress the last chunk and write the end of the stream and its checksum. The
constructor takes the level, the framing and a chunk size.

The stream collects the data into chunks and compresses each with the 32 KiB before it as history, so matches reach across
chunk edges, and the blocks of one chunk carry on from the bits of the one before, so there is no padding between chunks. This
is the one thing the stream adds to libdeflate, which compresses a whole buffer at a time. The chunk size sets how much is held
at once:

| Chunk size | Memory | Size of the output |
| --- | --- | --- |
| `DeflateWriteStream.DefaultChunkSize`, 1 MiB | about 2 MiB | well under 1% above the whole-stream size |
| `DeflateWriteStream.MinChunkSize`, 64 KiB | about 200 KiB | a little more, since each chunk ends its blocks |
| `DeflateWriteStream.WholeStream` | all the data and its compressed form | exactly libdeflate's, at any size |

A stream of no more than one chunk is byte for byte what `DeflateCompressor.Compress` writes for the same data, and the output
never depends on how the data was cut into writes. `Flush` flushes the output stream only: a block is not ended early, as that
would cost compression.

## Where Egami uses it

PNG, TIFF (strips, tiles and Cloud Optimized GeoTIFF), EXR ZIP, KTX 2 zlib, DNG, DICOM Deflated Transfer Syntax and WOFF 1 are
written with this encoder, not the runtime's zlib. `PngWriterOptions.CompressionLevel` and `TiffWriterOptions.CompressionLevel`
run from 0 to 12 and default to 6 (1-bit TIFF pages: 7); `PngWriterOptions.CompressionChunkSize` sets the PNG stream's chunk size. Decoding stays on
the runtime's `ZLibStream` and `DeflateStream`.
