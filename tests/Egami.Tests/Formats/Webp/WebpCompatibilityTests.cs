using System.Buffers;
using System.Buffers.Binary;

using Egami.Formats;
using Egami.Formats.Webp;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.Tests.Formats.Webp;

/// <summary>Color cache, alpha, limits and memory as WebP's specifications and Egami's limits have them.</summary>
public class WebpCompatibilityTests
{
    [Fact]
    public void ACacheHitPutsItsColorInTheCache()
    {
        using Vp8lBitWriter bits = new();
        bits.Write(0x2F, 8);
        bits.Write(2, 14); // 3 × 1
        bits.Write(0, 14);
        bits.Write(0, 4); // no alpha hint, version 0
        bits.Write(0, 1); // no transform
        bits.Write(1, 1); // a color cache
        bits.Write(1, 4); // of two slots
        bits.Write(0, 1); // one prefix code group
        bits.Write(0, 1); // green: a normal code for the literal 0 and the cache's two slots, 280 and 281
        bits.Write(1, 4); // 5 code length code lengths: 17, 18, 0, 1, 2
        foreach (uint length in new uint[] { 0, 0, 1, 2, 2 })
        {
            bits.Write(length, 3);
        }

        bits.Write(0, 1); // every symbol is listed
        for (int symbol = 0; symbol < 282; symbol++)
        {
            if (symbol == 0)
            {
                bits.Write(1, 2); // length 1, code "10"
            }
            else if (symbol >= 280)
            {
                bits.Write(3, 2); // length 2, code "11"
            }
            else
            {
                bits.Write(0, 1); // length 0, code "0"
            }
        }

        bits.Write(1, 4); // red: the one symbol 0
        bits.Write(9, 4); // blue: the one symbol 1
        bits.Write(1, 4); // alpha: 0
        bits.Write(1, 4); // distance: 0
        bits.Write(0, 1); // the literal 0x00000001, which belongs in slot 0
        bits.Write(3, 2); // slot 1, never written: 0, which also belongs in slot 0
        bits.Write(1, 2); // slot 0
        byte[] file = Riff(Chunk("VP8L", bits.Finish().ToArray()));

        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(file);

        Assert.Equal(1, loaded.Row(0)[0].B);
        Assert.Equal(0, loaded.Row(0)[2].B);
    }

    [Fact]
    public void ReservedAlphaHeaderBitsAreIgnored()
    {
        byte[] file = LossyWithAlpha(32, 32);
        using Raster<Rgba8> expected = Raster.Load<Rgba8>(file);
        int at = file.AsSpan().IndexOf("ALPH"u8) + 8;
        file[at] |= 0xC0;

        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(file);

        for (int y = 0; y < 32; y++)
        {
            Assert.True(loaded.Row(y).SequenceEqual(expected.Row(y)), $"row {y}");
        }
    }

    [Fact]
    public void AlphaRowsAfterDamageStayTransparent()
    {
        byte[] file = LossyWithAlpha(64, 64);
        int at = file.AsSpan().IndexOf("ALPH"u8);
        int size = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at + 4));
        byte[] alpha = file.AsSpan(at + 8, size / 2).ToArray();
        Assert.Equal(1, alpha[0] & 3); // Compressed, so the cut is in the middle of the coded pixels.
        alpha[0] = (byte)((alpha[0] & ~0x0C) | (2 << 2)); // the vertical filter
        byte[] cut = Riff(file[12..at], Chunk("ALPH", alpha), file[(at + 8 + size + (size & 1))..]);

        using Raster<Rgba8> loaded = Raster.Load<Rgba8>(cut, options: new ReaderOptions { Recovery = RecoveryMode.Lenient });

        Assert.Contains(loaded.Metadata.Warnings, w => w.Id == "Webp.AlphaDamaged");
        Assert.All(loaded.Row(63).ToArray(), p => Assert.Equal(0, p.A));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AProbeAllowsMorePixelsThanADecodeDoes(bool animated)
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(200, 100);
        if (animated)
        {
            raster.Frames.Add(raster.Frames[0]);
        }

        byte[] file = Save(raster, new WebpWriterOptions { Lossless = true });
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = 1000 } };

        Assert.Equal(200, Raster.Probe(file, context: context).Width);
        Assert.Throws<LimitExceededException>(() => Raster.Load(file, context: context));
        Assert.Throws<LimitExceededException>(() =>
        {
            using RasterDecoder decoder = RasterDecoder.Open(file, WebpFormat.Info, context: context);
            using Raster all = decoder.ReadAll();
        });
    }

    [Fact]
    public void APlanarDecodeHasThePixelLimit()
    {
        byte[] file = LossyWithAlpha(64, 64);
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = 1000 } };

        Assert.Throws<LimitExceededException>(() => YuvRaster.Load(new MemoryStream(file), context: context));
        Assert.Throws<LimitExceededException>(() => RasterDecoder.Open(file, WebpFormat.Info, context: context));
    }

    [Fact]
    public void ADroppedChunkDoesNotUseUpTheMetadataLimit()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(4, 4);
        raster.Metadata.Exif = new ExifData();
        raster.Metadata.Exif.Orientation = ImageOrientation.Rotate90;
        byte[] file = Save(raster, new WebpWriterOptions { Lossless = true });
        int image = file.AsSpan().IndexOf("VP8L"u8);
        byte[] large = Riff(file[12..image], Chunk("abcd", new byte[2000]), file[image..]);
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 1000 } };

        using Raster loaded = Raster.Load(large, context: context);

        Assert.Contains(loaded.Metadata.Warnings, w => w.Id == "Webp.MetadataOverLimit");
        Assert.NotNull(loaded.Metadata.Exif);
    }

    [Fact]
    public void ADecoderThatCannotOpenGivesBackItsArrays()
    {
        byte[] file = LossyWithAlpha(16000, 2);
        file[file.AsSpan().IndexOf("ALPH"u8) + 8] = 3; // no such compression
        Assert.Throws<CorruptDataException>(() => RasterDecoder.Open(file, WebpFormat.Info));

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++)
        {
            Assert.Throws<CorruptDataException>(() => RasterDecoder.Open(file, WebpFormat.Info));
        }

        // The two arrays of the color converter alone would be 128 KB a time.
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1_200_000);
    }

    [Theory]
    [InlineData(2)] // the first buffer's second plane
    [InlineData(3)]
    [InlineData(5)] // the second buffer
    public void AFrameBufferThatCannotBeAllocatedLeavesNothingBehind(int failing)
    {
        using YuvRaster<byte> picture = YuvRaster.Create(32, 32, ChromaFormat.Yuv420, YuvColor.Bt601Limited);
        using Vp8StreamEncoder encoder = new(32, 32);
        byte[] key = encoder.Encode(picture, new Vp8FramePlan { KeyFrame = true }).Data.ToArray();
        FailingSource memory = new(failing);
        using (Vp8StreamDecoder decoder = new(EgamiContext.Default with { Memory = memory }))
        {
            Assert.Throws<InsufficientMemoryException>(() => decoder.Decode(key));
            Assert.Equal(0, memory.Live);

            decoder.Decode(key);
        }

        Assert.Equal(0, memory.Live);
    }

    private static byte[] LossyWithAlpha(int width, int height)
    {
        using Raster<Rgba8> raster = WebpTestImages.Make(width, height, (x, y) => new Rgba8((byte)x, (byte)y, 90, (byte)(64 + (((x * 7) + (y * 13)) % 24 * 8))));
        return Save(raster, new WebpWriterOptions { Lossless = false });
    }

    private static byte[] Save(Raster raster, WebpWriterOptions options)
    {
        using MemoryStream output = new();
        raster.Save(output, WebpFormat.Info, options);
        return output.ToArray();
    }

    private static byte[] Chunk(string type, byte[] data)
    {
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, data.Length);
        return [.. System.Text.Encoding.ASCII.GetBytes(type), .. length, .. data, .. new byte[data.Length & 1]];
    }

    private static byte[] Riff(params byte[][] parts)
    {
        byte[] body = [.. "WEBP"u8, .. parts.SelectMany(p => p)];
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, body.Length);
        return [.. "RIFF"u8, .. length, .. body];
    }

    private sealed class FailingSource(int failing) : IPixelMemorySource
    {
        private int _calls;

        public int Live { get; private set; }

        public int MaxBlockBytes => int.MaxValue;

        public IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
        {
            if (++_calls == failing)
            {
                throw new InsufficientMemoryException();
            }

            Live++;
            return new Block(this, byteLength);
        }

        private sealed class Block(FailingSource source, int length) : IMemoryOwner<byte>
        {
            private byte[]? _array = new byte[length];

            public Memory<byte> Memory => _array ?? throw new ObjectDisposedException(nameof(Block));

            public void Dispose()
            {
                if (_array is not null)
                {
                    _array = null;
                    source.Live--;
                }
            }
        }
    }
}
