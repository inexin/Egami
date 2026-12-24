using System.IO.Compression;

using Egami.Formats;
using Egami.Formats.Jpeg;
using Egami.Formats.Jxl;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jxl;

/// <summary>What JPEG reconstruction checks in a jbrd box and its frame before it writes from them.</summary>
public class JxlJbrdCheckTests
{
    private const byte App2 = 0xE2;
    private const byte Comment = 0xFE;
    private const byte Scan = 0xDA;

    [Fact]
    public void SegmentLengthsAreSummedPastWhatAnIntHolds()
    {
        byte[] box = Jbrd([.. Enumerable.Repeat(Comment, 32_768)], commentLength: 65_536);

        Assert.Throws<LimitExceededException>(() => JxlJbrd.Parse(box, SafetyLimits.Default));
    }

    [Fact]
    public void ADataSectionThatEndsEarlyIsDamagedData()
    {
        byte[] data = [.. Enumerable.Range(0, 100).Select(i => (byte)(i * 37))];
        using MemoryStream packed = new();
        using (BrotliStream brotli = new(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            brotli.Write(data);
        }

        byte[] box = Jbrd([Comment], commentLength: 100, data: packed.ToArray()[..^8]);

        Assert.Throws<CorruptDataException>(() => JxlJbrd.Parse(box, SafetyLimits.Default));
    }

    [Fact]
    public void ScansPastTheJpegReadersCountAreRefused()
    {
        byte[] box = Jbrd([.. Enumerable.Repeat(Scan, 1001)]);

        CorruptDataException e = Assert.Throws<CorruptDataException>(() => JxlJbrd.Parse(box, SafetyLimits.Default));

        Assert.Contains("scans", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 16)]
    [InlineData(2, 8)]
    [InlineData(3, 31)]
    public void AnAppSegmentShorterThanItsHeaderIsDamagedData(int type, int length)
    {
        byte[] box = Jbrd([App2], app: ((uint)type, length));

        Assert.Throws<CorruptDataException>(() => JxlJbrd.Parse(box, SafetyLimits.Default));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 3)]
    [InlineData(false, 4)]
    [InlineData(false, 2)]
    public void TheComponentCountMatchesGrayOrColor(bool gray, int components)
    {
        byte[] box = Jbrd([], gray: gray, components: components);

        Assert.Throws<CorruptDataException>(() => JxlJbrd.Parse(box, SafetyLimits.Default));
    }

    [Fact]
    public void AnUpsampledFrameIsNotRebuilt()
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(16, 16, new Gray8(90));
        using MemoryStream jpeg = new();
        raster.Save(jpeg, JpegFormat.Info);
        using MemoryStream jxl = new();
        jpeg.Position = 0;
        JxlImage.RecompressJpeg(jpeg, jxl);
        byte[] file = jxl.ToArray();

        // Double the image header's size and set the frame's upsampling to 2: the coded size, and so every section, stays.
        int codestream = file.AsSpan().IndexOf("jxlc"u8) + 4;
        byte[] small = ImageHeader(16);
        byte[] large = ImageHeader(32);
        Assert.Equal(small, file.AsSpan(codestream, small.Length).ToArray());
        byte[] frames = file[(codestream + small.Length)..];
        JxlBitWriter prefix = new();
        prefix.WriteBool(false); // not all default
        prefix.Write(0, 2); // regular frame
        prefix.Write(0, 1); // VarDCT
        prefix.WriteU64(128);
        prefix.WriteBool(true); // YCbCr
        prefix.Write(0, 6); // no chroma subsampling
        int bit = (int)prefix.BitLength;
        frames[bit / 8] |= (byte)(1 << (bit % 8)); // upsampling selector 1: two times
        byte[] payload = [.. large, .. frames];
        int size = payload.Length + 8;
        byte[] patched = [.. file.AsSpan(0, codestream - 8), (byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size, .. "jxlc"u8, .. payload];

        Assert.Throws<UnsupportedFormatException>(() => JxlImage.ReconstructJpeg(new MemoryStream(patched), new MemoryStream()));
    }

    private static byte[] ImageHeader(int size)
    {
        JxlBitWriter w = new();
        JxlLosslessEncoder.WriteImageHeader(w, new JxlEncodeInput { Width = size, Height = size, Color = [[]], Orientation = 1 });
        w.ZeroPadToByte();
        return w.ToArray();
    }

    /// <summary>Writes a jbrd box up to the end of its header, then <paramref name="data"/>.</summary>
    private static byte[] Jbrd(byte[] markers, bool gray = true, int components = 1, int commentLength = 0, (uint Type, int Length)? app = null, byte[]? data = null)
    {
        JxlBitWriter w = new();
        w.WriteBool(gray);
        foreach (byte m in markers.Append((byte)0xD9))
        {
            w.Write((ulong)(m - 0xC0), 6);
        }

        if (app is (uint type, int length))
        {
            w.WriteU32(new JxlU32(0, 0, 1, 0, 2, 1, 4, 2), type);
            w.Write((ulong)(length - 1), 16);
        }

        for (int i = 0; i < markers.Count(m => m == Comment); i++)
        {
            w.Write((ulong)(commentLength - 1), 16);
        }

        w.Write(0, 2); // one quantization table
        w.Write(0b1000, 4); // 8 bits, table 0, the last
        w.Write(3, 2); // component ids given
        w.Write((ulong)(components - 1), 2);
        for (int i = 0; i < components; i++)
        {
            w.Write((ulong)(i + 1), 8);
        }

        for (int i = 0; i < components; i++)
        {
            w.Write(0, 2);
        }

        w.WriteU32(new JxlU32(4, 0, 2, 3, 10, 4, 26, 6), 2);
        for (int table = 0; table < 2; table++)
        {
            w.WriteBool(table == 1); // AC
            w.Write(0, 2);
            w.WriteBool(true);
            for (int i = 0; i < 17; i++)
            {
                w.WriteU32(new JxlU32(0, 0, 1, 0, 2, 3, 0, 8), i == 1 ? 1u : 0u);
            }

            w.WriteU32(new JxlU32(0, 2, 4, 2, 8, 4, 1, 8), 0);
        }

        w.WriteU32(new JxlU32(0, 0, 1, 8, 257, 16, 65793, 22), 0); // no tail
        w.WriteBool(false); // no padding bits
        w.ZeroPadToByte();
        return [.. w.ToArray(), .. data ?? []];
    }
}
