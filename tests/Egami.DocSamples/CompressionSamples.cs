using System.IO.Compression;

using Egami.Compression;

namespace Egami.DocSamples;

[Collection("Samples")]
public class CompressionSamples
{
    [Fact]
    public void DeflateCompress()
    {
        byte[] data = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Egami compresses this line. ", 500)));

        #region deflate-compress
        // One compressor per thread, reused for every input: level 9 here, zlib framing as PNG and TIFF use.
        var compressor = new DeflateCompressor(9);
        byte[] packed = new byte[DeflateCompressor.GetMaxCompressedLength(data.Length, DeflateFormat.ZLib)];
        int size = compressor.Compress(data, packed, DeflateFormat.ZLib);

        // Any zlib decoder reads it back.
        using var decoder = new ZLibStream(new MemoryStream(packed, 0, size), CompressionMode.Decompress);
        #endregion

        using var back = new MemoryStream();
        decoder.CopyTo(back);
        Assert.Equal(data, back.ToArray());
        Assert.True(size < 200);
    }

    [Fact]
    public void DeflateWriteStreamCompresses()
    {
        byte[] data = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Egami streams this line. ", 5000)));
        using var file = new MemoryStream();

        #region deflate-write-stream
        // Level 6 (the default), a gzip file, chunks of 1 MiB; the data may arrive in any pieces.
        using (var gzip = new DeflateWriteStream(file, level: 6, DeflateFormat.Gzip, DeflateWriteStream.DefaultChunkSize, leaveOpen: true))
        {
            gzip.Write(data.AsSpan(0, 1000));
            gzip.Write(data.AsSpan(1000));
        }

        // Any gzip decoder reads it back.
        file.Position = 0;
        using var decoder = new GZipStream(file, CompressionMode.Decompress);
        #endregion

        using var back = new MemoryStream();
        decoder.CopyTo(back);
        Assert.Equal(data, back.ToArray());
    }
}
