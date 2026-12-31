using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;

using Egami.Formats.Webp;
using Egami.Pixels;

namespace Egami.Tests.Formats.Webp;

/// <summary>The public VP8 stream decoder: its frames, hidden frames, broken data with and without concealment, memory and limits.</summary>
public class Vp8StreamDecoderTests
{
    private static List<byte[]> Packets(string clip) => Vp8VideoCorpus.ReadIvf(Path.Combine(Vp8VideoCorpus.Clips, clip + ".ivf"));

    private static string Md5(YuvRaster<byte> raster)
    {
        using MemoryStream packed = new();
        foreach (YuvPlane<byte> plane in new[] { raster.Y, raster.U!, raster.V! })
        {
            for (int y = 0; y < plane.Height; y++)
            {
                packed.Write(plane.Row(y));
            }
        }

#pragma warning disable CA5351 // vpxdec's frame hashes are MD5; nothing here is security
        return Convert.ToHexStringLower(MD5.HashData(packed.ToArray()));
#pragma warning restore CA5351
    }

    [Theory]
    [InlineData("v0-altref")]
    [InlineData("v0-odd-97x61")]
    [InlineData("v3-pan")]
    public void CopiedFramesMatchLibvpx(string clip)
    {
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Vp8VideoCorpus.ClipReferences, clip + ".json")));
        string[] md5 = [.. json.RootElement.GetProperty("md5").EnumerateArray().Select(e => e.GetString()!)];
        using Vp8StreamDecoder decoder = new();
        YuvRaster<byte>? frame = null;
        int shown = 0, hidden = 0;
        foreach (byte[] packet in Packets(clip))
        {
            Vp8FrameInfo info = decoder.Decode(packet);
            Assert.False(info.IsConcealed);
            if (!info.IsShown)
            {
                hidden++;
                Assert.Throws<InvalidOperationException>(() => decoder.CopyFrameTo(frame!));
                continue;
            }

            frame ??= YuvRaster.Create(info.Width, info.Height, ChromaFormat.Yuv420, YuvColor.Bt601Limited);
            decoder.CopyFrameTo(frame);
            Assert.Equal(md5[shown++], Md5(frame));
        }

        Assert.Equal(md5.Length, shown);
        Assert.Equal(clip != "v3-pan", hidden > 0);
        frame?.Dispose();
    }

    [Fact]
    public void TheDestinationMustBe420AtTheFrameSize()
    {
        using Vp8StreamDecoder decoder = new();
        Vp8FrameInfo info = decoder.Decode(Packets("v0-pan")[0]);
        using YuvRaster<byte> small = YuvRaster.Create(info.Width - 1, info.Height, ChromaFormat.Yuv420, YuvColor.Bt601Limited);
        using YuvRaster<byte> full = YuvRaster.Create(info.Width, info.Height, ChromaFormat.Yuv444, YuvColor.Bt601Limited);
        Assert.Throws<ArgumentException>(() => decoder.CopyFrameTo(small));
        Assert.Throws<ArgumentException>(() => decoder.CopyFrameTo(full));
    }

    [Fact]
    public void AStreamStartsAtAKeyFrame()
    {
        List<byte[]> packets = Packets("v0-pan");
        using Vp8StreamDecoder decoder = new();
        Assert.Throws<CorruptDataException>(() => decoder.Decode(packets[1]));
        Assert.True(decoder.Decode(packets[0]).IsKeyFrame);
        Assert.False(decoder.Decode(packets[1]).IsKeyFrame);

        // After a reset, an inter frame has nothing to predict from again.
        decoder.Reset();
        Assert.Throws<CorruptDataException>(() => decoder.Decode(packets[2]));
    }

    [Fact]
    public void TruncatedFramesThrowOrAreConcealed()
    {
        List<byte[]> packets = Packets("v0-pan");
        byte[] cut = packets[3][..(packets[3].Length / 2)];
        using Vp8StreamDecoder strict = new();
        strict.Decode(packets[0]);
        strict.Decode(packets[1]);
        strict.Decode(packets[2]);
        Assert.Throws<CorruptDataException>(() => strict.Decode(cut));

        using Vp8StreamDecoder lenient = new() { ConcealErrors = true };
        lenient.Decode(packets[0]);
        lenient.Decode(packets[1]);
        lenient.Decode(packets[2]);
        Vp8FrameInfo info = lenient.Decode(cut);
        Assert.True(info.IsConcealed);
        Assert.True(info.IsShown);
        using YuvRaster<byte> frame = YuvRaster.Create(info.Width, info.Height, ChromaFormat.Yuv420, YuvColor.Bt601Limited);
        lenient.CopyFrameTo(frame);

        // Unreadable data shows the previous frame again; the stream goes on.
        Assert.True(lenient.Decode([0x01, 0x02]).IsConcealed);
        Assert.False(lenient.Decode(packets[4]).IsConcealed);
    }

    [Fact]
    public void ConcealmentStartsAnInterFrameFromGray()
    {
        List<byte[]> packets = Packets("v0-pan");
        using Vp8StreamDecoder decoder = new() { ConcealErrors = true };

        // No key frame has given the size yet: nothing to show.
        Vp8FrameInfo first = decoder.Decode(packets[1]);
        Assert.True(first.IsConcealed);
        Assert.False(first.IsShown);

        decoder.Decode(packets[0]);
        decoder.Reset();
        Vp8FrameInfo info = decoder.Decode(packets[1]);
        Assert.True(info.IsConcealed);
        Assert.True(info.IsShown);
    }

    [Fact]
    public void ConcealsANewSizesDamagedKeyFrameWithGray()
    {
        using Vp8StreamDecoder decoder = new() { ConcealErrors = true };
        decoder.Decode(KeyFrame(64, 64));
        byte[] large = KeyFrame(128, 128);

        Vp8FrameInfo info = decoder.Decode(large.AsSpan(0, large.Length / 2));

        Assert.True(info.IsConcealed);
        using YuvRaster<byte> picture = YuvRaster.Create(128, 128, ChromaFormat.Yuv420, YuvColor.Bt601Limited);
        decoder.CopyFrameTo(picture);
        Assert.Equal(128, picture.Y.Row(127)[127]);
        Assert.Equal(128, picture.U!.Row(63)[63]);
        Assert.Equal(128, picture.V!.Row(63)[63]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADamagedKeyFrameOfANewSizeHandsOutNoFreedPicture(bool frameThreads)
    {
        byte[] small = KeyFrame(64, 64);
        byte[] large = KeyFrame(128, 128, partitions: 4);
        int first = (large[0] | (large[1] << 8) | (large[2] << 16)) >> 5;
        using Vp8StreamDecoder decoder = new(EgamiContext.Default with { MaxParallelism = frameThreads ? 4 : 1 }, new Vp8DecoderOptions { FrameThreads = frameThreads }) { ConcealErrors = true };

        // Cut at several places past the header, among the sizes of the token partitions and in the partitions themselves.
        foreach (int extra in (int[])[3, 9, 20])
        {
            decoder.Reset();
            decoder.Send(small);
            decoder.Flush();
            using (YuvRaster<byte> taken = YuvRaster.Create(64, 64, ChromaFormat.Yuv420, YuvColor.Bt601Limited))
            {
                Assert.True(decoder.TryReceiveFrame(taken, out _));
            }

            try
            {
                decoder.Send(large.AsSpan(0, 10 + first + extra));
            }
            catch (CorruptDataException)
            {
            }

            decoder.Flush();
            while (decoder.NextFrame is { } next)
            {
                using YuvRaster<byte> picture = YuvRaster.Create(next.Width, next.Height, ChromaFormat.Yuv420, YuvColor.Bt601Limited);
                Assert.True(decoder.TryReceiveFrame(picture, out _));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConcealsAnInterFrameThatCopiesFromNoKnownBuffer(bool frameThreads)
    {
        List<byte[]> packets = Packets("v0-pan");
        byte[] broken = CopyingFromNoBuffer(packets);
        using Vp8StreamDecoder decoder = new(EgamiContext.Default with { MaxParallelism = frameThreads ? 4 : 1 }, new Vp8DecoderOptions { FrameThreads = frameThreads }) { ConcealErrors = true };
        using YuvRaster<byte> picture = YuvRaster.Create(176, 144, ChromaFormat.Yuv420, YuvColor.Bt601Limited);

        bool concealed;
        if (frameThreads)
        {
            decoder.Send(packets[0]);
            decoder.Send(broken);
            decoder.Flush();
            Assert.True(decoder.TryReceiveFrame(picture, out _));
            Assert.True(decoder.TryReceiveFrame(picture, out Vp8FrameInfo info));
            concealed = info.IsConcealed;
        }
        else
        {
            decoder.Decode(packets[0]);
            concealed = decoder.Decode(broken).IsConcealed;
        }

        Assert.True(concealed);
    }

    // The second packet with header bytes changed until it asks for a copy from buffer 3.
    private static byte[] CopyingFromNoBuffer(List<byte[]> packets)
    {
        Random random = new(1);
        for (int attempt = 0; attempt < 4000; attempt++)
        {
            byte[] changed = [.. packets[1]];
            for (int i = 0; i < 3; i++)
            {
                changed[3 + random.Next(8)] = (byte)random.Next(256);
            }

            using Vp8StreamDecoder decoder = new();
            decoder.Decode(packets[0]);
            try
            {
                decoder.Decode(changed);
            }
            catch (CorruptDataException e) when (e.Message.Contains("unknown buffer", StringComparison.Ordinal))
            {
                return changed;
            }
            catch (CorruptDataException)
            {
            }
        }

        throw new InvalidOperationException("No change to the header makes the frame copy from buffer 3.");
    }

    private static byte[] KeyFrame(int width, int height, int partitions = 1)
    {
        using YuvRaster<byte> picture = YuvRaster<byte>.Create(width, height, ChromaFormat.Yuv420, YuvColor.Bt601Limited);
        Random random = new(width);
        foreach (YuvPlane<byte> plane in (YuvPlane<byte>[])[picture.Y, picture.U!, picture.V!])
        {
            for (int y = 0; y < plane.Height; y++)
            {
                random.NextBytes(plane.Row(y));
            }
        }

        using Vp8StreamEncoder encoder = new(width, height);
        return encoder.Encode(picture, new Vp8FramePlan { KeyFrame = true, Quantizer = 20, Partitions = partitions }).Data.ToArray();
    }

    [Fact]
    public void FrameBuffersComeFromTheContextsMemoryAndGoBack()
    {
        CountingSource memory = new();
        EgamiContext context = EgamiContext.Default with { Memory = memory };
        using (Vp8StreamDecoder decoder = new(context))
        {
            foreach (byte[] packet in Packets("v0-altref"))
            {
                decoder.Decode(packet);
            }

            // Four frame buffers of three planes each, however long the stream.
            Assert.Equal(12, memory.Live);
        }

        Assert.Equal(0, memory.Live);
    }

    [Fact]
    public void TheFrameSizeIsChecked()
    {
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxPixels = 1000 } };
        using Vp8StreamDecoder decoder = new(context);
        Assert.Throws<LimitExceededException>(() => decoder.Decode(Packets("v0-pan")[0]));
    }

    private sealed class CountingSource : IPixelMemorySource
    {
        private int _live;

        public int Live => _live;

        public int MaxBlockBytes => int.MaxValue;

        public IMemoryOwner<byte> Allocate(int byteLength, ClearMode clear)
        {
            Interlocked.Increment(ref _live);
            return new Block(this, byteLength);
        }

        private sealed class Block(CountingSource source, int length) : IMemoryOwner<byte>
        {
            private byte[]? _array = new byte[length];

            public Memory<byte> Memory => _array ?? throw new ObjectDisposedException(nameof(Block));

            public void Dispose()
            {
                if (_array is not null)
                {
                    _array = null;
                    Interlocked.Decrement(ref source._live);
                }
            }
        }
    }
}
