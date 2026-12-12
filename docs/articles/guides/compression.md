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
