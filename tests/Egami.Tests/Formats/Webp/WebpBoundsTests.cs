using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Webp;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Webp;

/// <summary>Sizes a WebP claims but does not have, chunks that are too short, and incremental lossy decoding.</summary>
public class WebpBoundsTests
{
    /// <summary>More than an array can hold, within the default memory budget.</summary>
    private const uint Claimed = 2_147_483_600;

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void SeveralTokenPartitionsDecodeTheSameFedInPieces(int partitions)
    {
        using Raster<Rgba8> raster = WebpTestImages.Get("egret");
        Vp8Planes planes = WebpRgbToYuv.Convert(WebpTestImages.Argb(raster), raster.Width, raster.Height);
        byte[] frame = new Vp8Encoder(planes, new Vp8EncoderOptions { Partitions = partitions }).Encode();
        using MemoryStream file = new();
        WebpContainer.WriteSimple(file, WebpContainer.Vp8, frame);
        byte[] data = file.ToArray();
        using Raster<Rgba8> expected = Raster.Load<Rgba8>(data);

        using RasterDecoder decoder = RasterDecoder.OpenIncremental();
        using Raster<Rgba8> actual = Raster.Create<Rgba8>(expected.Width, expected.Height);
        using Raster<Rgba8> rows = Raster.Create<Rgba8>(expected.Width, 8);
        int y = 0;
        for (int at = 0; y < expected.Height; at += 512)
        {
            if (at < data.Length)
            {
                decoder.Append(data.AsSpan(at, Math.Min(512, data.Length - at)));
            }
            else
            {
                decoder.EndOfInput();
            }

            int got;
            while ((got = decoder.ReadRows(rows)) > 0)
            {
                for (int r = 0; r < got; r++)
                {
                    rows.Row(r).CopyTo(actual.Row(y++));
                }
            }
        }

        for (int r = 0; r < expected.Height; r++)
        {
            Assert.True(expected.Row(r).SequenceEqual(actual.Row(r)), $"row {r}");
        }
    }

    [Fact]
    public void PrefixCodeTablesAreNotBuiltPastTheMemoryBudget()
    {
        byte[] data = ManyCodeGroups();
        EgamiContext context = EgamiContext.Default with { MaxParallelism = 1, Limits = SafetyLimits.Default with { MaxTotalBytes = 8 << 20 } };
        using (Raster whole = Raster.Load(data))
        {
            Assert.Equal(256, whole.Width);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(data, context));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(nameof(SafetyLimits.MaxTotalBytes), e.LimitName);
        Assert.True(allocated < 8 << 20, $"{allocated:N0} bytes allocated");
    }

    [Fact]
    public void AnEmptyAlphaChunkInAFrameIsReadAsOpaque()
    {
        byte[] data = Animation(Frame(Chunk("ALPH", []), Chunk("VP8 ", Lossy())));

        using Raster<Rgba8> raster = Raster.Load<Rgba8>(data);

        Assert.Contains(raster.Metadata.Warnings, w => w.Id == "Webp.AlphaEmpty");
        Assert.Equal(255, raster.Row(0)[0].A);
        Assert.Throws<CorruptDataException>(() => Raster.Load(data, options: new ReaderOptions { Recovery = RecoveryMode.Strict }));
    }

    [Fact]
    public void ShortFrameChunksDoNotDeepenTheStack()
    {
        // No deeper with hundreds of short frames than with none.
        int without = Depth(0);

        Assert.InRange(Depth(600), 1, without + 40);
    }

    private static int Depth(int shortFrames)
    {
        // A large chunk first, so the reader refills its buffer a few hundred short frames into the run of them.
        List<byte[]> chunks = [Chunk("free", new byte[(64 * 1024) - 2048])];
        chunks.AddRange(Enumerable.Repeat(Chunk("ANMF", []), shortFrames));
        chunks.Add(Frame(Chunk("VP8 ", Lossy())));
        CountingStream stream = new(Animation([.. chunks]));

        using Raster raster = Raster.Load(stream);

        Assert.Equal(1, raster.FrameCount);
        return stream.Depth;
    }

    [Theory]
    [InlineData("ANMF")]
    [InlineData("ALPH")]
    public void AChunkThatClaimsMoreThanTheFileHoldsIsCut(string type)
    {
        byte[] data = Riff(uint.MaxValue - 8, Chunk("VP8X", Canvas(type == "ANMF" ? (byte)0x02 : (byte)0x10)), Header(type, Claimed));

        Assert.ThrowsAny<CorruptDataException>(() => Raster.Load(data).Dispose());
        Assert.ThrowsAny<CorruptDataException>(() => Raster.Load(new Streaming.SimpleStreamingTests.NonSeekableStream(data)).Dispose());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALossyChunkThatClaimsMoreThanTheFileHoldsIsNotAllocated(bool seekable)
    {
        byte[] payload = Lossy();
        byte[] data = Riff(uint.MaxValue - 8, Header("VP8 ", Claimed), payload);
        using Stream stream = seekable ? new MemoryStream(data) : new Streaming.SimpleStreamingTests.NonSeekableStream(data);

        long before = GC.GetTotalAllocatedBytes();
        using (Raster raster = Raster.Load(stream))
        {
            Assert.Equal(16, raster.Width);
        }

        using (RasterDecoder decoder = RasterDecoder.Open(data))
        using (Raster<Rgba8>? frame = decoder.ReadFrame<Rgba8>())
        {
            Assert.NotNull(frame);
        }

        Assert.InRange(GC.GetTotalAllocatedBytes() - before, 0, 256 << 20);
    }

    [Fact]
    public void AHugeChunkBeforeTheImageIsNotAnArgumentError()
    {
        byte[] data = Riff(100, Header("ICCP", uint.MaxValue), new byte[8]);

        Exception? e = Record.Exception(() => Raster.Load(new MemoryStream(data)).Dispose());

        Assert.True(e is null or CorruptDataException, e?.ToString());
    }

    [Fact]
    public void PlainWriterOptionsStripMetadata()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(8, 8);
        raster.Metadata.SetCopyright("Ada");
        raster.Metadata.Xmp = "<x/>"u8.ToArray();

        using MemoryStream file = new();
        raster.Save(file, WebpFormat.Info, new WriterOptions { StripMetadata = true });
        file.Position = 0;
        using Raster back = Raster.Load(file);

        Assert.Null(back.Metadata.Exif);
        Assert.True(back.Metadata.Xmp.IsEmpty);
    }

    private static byte[] Lossy()
    {
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(16, 16);
        using MemoryStream file = new();
        raster.Save(file, WebpFormat.Info, new WebpWriterOptions { Lossless = false });
        byte[] data = file.ToArray();
        return data.AsSpan(20, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16))).ToArray();
    }

    private static byte[] Header(string type, uint size)
    {
        byte[] header = new byte[8];
        System.Text.Encoding.ASCII.GetBytes(type, header);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), size);
        return header;
    }

    private static byte[] Chunk(string type, byte[] data) => [.. Header(type, (uint)data.Length), .. data, .. new byte[data.Length & 1]];

    private static byte[] Riff(uint? size, params byte[][] chunks)
    {
        byte[] body = [.. "WEBP"u8, .. chunks.SelectMany(c => c)];
        return [.. Header("RIFF", size ?? (uint)body.Length), .. body];
    }

    private static byte[] Canvas(byte flags)
    {
        byte[] canvas = new byte[10];
        canvas[0] = flags;
        canvas[4] = canvas[7] = 15;
        return canvas;
    }

    private static byte[] Animation(params byte[][] frames) =>
        Riff(null, [Chunk("VP8X", Canvas(0x02)), Chunk("ANIM", new byte[6]), .. frames]);

    private static byte[] Frame(params byte[][] chunks)
    {
        byte[] header = new byte[16];
        header[6] = header[9] = 15;
        header[12] = 10;
        return Chunk("ANMF", [.. header, .. chunks.SelectMany(c => c)]);
    }

    /// <summary>A 256×256 VP8L image with a prefix code group for each of its 4096 tiles of 4×4 pixels.</summary>
    private static byte[] ManyCodeGroups()
    {
        using Vp8lBitWriter bits = new();
        bits.Write(0x2F, 8);
        bits.Write(255, 14);
        bits.Write(255, 14);
        bits.Write(0, 4); // no alpha hint, version 0
        bits.Write(0, 1); // no transform
        bits.Write(0, 1); // no color cache
        bits.Write(1, 1); // meta prefix codes
        bits.Write(0, 3); // 4×4 tiles
        bits.Write(0, 1); // the entropy image's color cache
        Bytes(bits, 280); // green: the group's low byte
        Bytes(bits, 256); // red: its high byte
        Single(bits);
        Single(bits);
        Single(bits);
        for (int group = 0; group < 4096; group++)
        {
            Reversed(bits, group & 0xFF);
            Reversed(bits, group >> 8);
        }

        for (int code = 0; code < 4096 * 5; code++)
        {
            Single(bits);
        }

        byte[] stream = bits.Finish().ToArray();
        return Riff(null, Chunk("VP8L", stream));

        static void Single(Vp8lBitWriter bits) => bits.Write(1, 4); // a simple code of the one symbol 0

        static void Reversed(Vp8lBitWriter bits, int value)
        {
            for (int i = 7; i >= 0; i--)
            {
                bits.Write((uint)(value >> i) & 1, 1);
            }
        }

        // A normal code of 8 bits for each of the first 256 symbols and none for the rest.
        static void Bytes(Vp8lBitWriter bits, int alphabet)
        {
            bits.Write(0, 1);
            bits.Write(8, 4); // 12 code length code lengths: 17, 18, 0, 1, 2, 3, 4, 5, 16, 6, 7, 8
            for (int i = 0; i < 12; i++)
            {
                bits.Write(i is 2 or 11 ? 1u : 0u, 3);
            }

            bits.Write(0, 1); // every symbol is listed
            for (int symbol = 0; symbol < alphabet; symbol++)
            {
                bits.Write(symbol < 256 ? 1u : 0u, 1);
            }
        }
    }
}
