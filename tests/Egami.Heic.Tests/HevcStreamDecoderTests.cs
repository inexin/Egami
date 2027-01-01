using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

using Egami.Heic.Hevc;
using Egami.Nal;
using Egami.Pixels;

namespace Egami.Heic.Tests;

/// <summary>
/// Phase 2.9.10 task 23: <see cref="HevcStreamDecoder"/>, through its public API only, decodes Kvazaar's coding of a moving
/// pattern (P and B pictures, reordered) to HM's frames, however the stream is cut, and again after a reset.
/// </summary>
public class HevcStreamDecoderTests
{
    private static readonly string Stream = Path.Combine(AppContext.BaseDirectory, "images", "heic", "video", "hevc-inter-kvazaar.h265");

    private static readonly string[] Expected = [.. JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "reference", "heic", "hevc-inter-kvazaar.json")))
        .RootElement.GetProperty("frames").EnumerateArray().Select(e => e.GetString()!)];

    [Fact]
    public void DecodesAWholeStreamToHmFrames()
    {
        using HevcStreamDecoder decoder = new();
        List<string> frames = [];
        decoder.Send(File.ReadAllBytes(Stream));
        Receive(decoder, frames);
        decoder.Flush();
        Receive(decoder, frames);
        Assert.Equal(Expected, frames);
    }

    [Fact]
    public void DecodesNalUnitByNalUnitAndAfterAReset()
    {
        using HevcStreamDecoder decoder = new(new HevcDecoderOptions { CheckPictureHashes = true });
        for (int pass = 0; pass < 2; pass++)
        {
            List<string> frames = [];
            foreach (byte[] unit in Units(File.ReadAllBytes(Stream)))
            {
                decoder.Send(unit);
                Receive(decoder, frames);
            }

            decoder.Flush();
            Receive(decoder, frames);
            Assert.Equal(Expected, frames);
            decoder.Reset();
        }
    }

    [Fact]
    public void FrameThreadsGiveHmFrames()
    {
        // V10 stage B: the opt-in frame threads, unit by unit with the hashes checked, then again after a reset.
        using HevcStreamDecoder decoder = new(new HevcDecoderOptions { CheckPictureHashes = true, FrameThreads = true }, EgamiContext.Default with { MaxParallelism = 8 });
        for (int pass = 0; pass < 2; pass++)
        {
            List<string> frames = [];
            foreach (byte[] unit in Units(File.ReadAllBytes(Stream)))
            {
                decoder.Send(unit);
                Receive(decoder, frames);
            }

            decoder.Flush();
            Receive(decoder, frames);
            Assert.Equal(Expected, frames);
            decoder.Reset();
        }
    }

    [Fact]
    public void MaxFramesInFlightCapsThePicturesAndKeepsThem()
    {
        // With at most 2 or 5 pictures in flight on 8 threads, never more decode at once, and the frames are HM's. With 4 or
        // fewer this wavefront stream decodes its pictures one at a time, rows on several threads; with 5, on frame workers.
        // How many of those overlap is up to the scheduler: on a busy machine a worker can finish before the next Send.
        foreach (int max in new[] { 2, 5 })
        {
            using HevcStreamDecoder decoder = new(new HevcDecoderOptions { CheckPictureHashes = true, FrameThreads = true, MaxFramesInFlight = max }, EgamiContext.Default with { MaxParallelism = 8 });
            List<string> frames = [];
            foreach (byte[] unit in Units(File.ReadAllBytes(Stream)))
            {
                decoder.Send(unit);
                Receive(decoder, frames);
            }

            decoder.Flush();
            Receive(decoder, frames);
            Assert.Equal(Expected, frames);
            Assert.InRange(decoder.PeakInFlight, max > 4 ? 1 : 0, max);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => new HevcDecoderOptions { MaxFramesInFlight = 0 });
    }

    [Fact]
    public void DefaultOptionsKeepWhenFramesComeOutAndWhereErrorsThrow()
    {
        // Without FrameThreads, many threads give each frame on the same Send as one thread does, and damaged slice data
        // throws from the same Send.
        byte[][] units = [.. Units(File.ReadAllBytes(Stream))];
        int[] slices = [.. Enumerable.Range(0, units.Length).Where(i => ((units[i][3] >> 1) & 63) < 32 && units[i].Length > 40)];
        int broken = slices[3];
        units[broken] = units[broken][..((units[broken].Length / 2) + 4)];
        Assert.Equal(Timing(units, 1), Timing(units, 8));

        static List<string> Timing(byte[][] units, int threads)
        {
            using HevcStreamDecoder decoder = new(null, EgamiContext.Default with { MaxParallelism = threads });
            List<string> events = [];
            for (int i = 0; i < units.Length; i++)
            {
                try
                {
                    decoder.Send(units[i]);
                }
                catch (CorruptDataException)
                {
                    events.Add($"throw at {i}");
                    break;
                }

                List<string> frames = [];
                Receive(decoder, frames);
                events.AddRange(frames.Select(f => $"{i}: {f}"));
            }

            Assert.Contains(events, e => e.StartsWith("throw", StringComparison.Ordinal));
            return events;
        }
    }

    [Fact]
    public void GivesTheFramesInfo()
    {
        using HevcStreamDecoder decoder = new();
        decoder.Send(File.ReadAllBytes(Stream));
        decoder.Flush();
        HevcFrameInfo? next = decoder.NextFrame;
        Assert.NotNull(next);
        Assert.Equal(96, next.Value.Width);
        Assert.Equal(64, next.Value.Height);
        Assert.Equal(8, next.Value.BitDepth);
        Assert.Equal(ChromaFormat.Yuv420, next.Value.Chroma);
        Assert.Equal(HevcPictureKind.Idr, next.Value.Kind);
        Assert.True(next.Value.IsIrap);
        Assert.Equal(0, next.Value.Poc);
        YuvRaster<byte> wrong = YuvRaster.Create(64, 64, ChromaFormat.Yuv420, YuvColor.Bt709Limited);
        Assert.Throws<ArgumentException>(() => decoder.TryReceiveFrame(wrong, out _));
    }

    [Theory]
    [InlineData("main10", "b", false)]
    [InlineData("main10", "b", true)]
    [InlineData("b", "main10", false)]
    [InlineData("b", "main10", true)]
    public void AChangeOfBitDepthAtTheSameSizeDecodesAsEachStreamAlone(string first, string second, bool frameThreads)
    {
        // Both clips are 176 x 144 4:2:0 with the same block sizes, so a picture of one could be taken again for the other,
        // and 8-bit pictures hold bytes where 10-bit ones hold ushorts.
        byte[] one = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "video", "corpus", "hevc", first + ".h265"));
        byte[] two = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "video", "corpus", "hevc", second + ".h265"));
        HevcDecoderOptions options = new() { FrameThreads = frameThreads };
        EgamiContext context = EgamiContext.Default with { MaxParallelism = frameThreads ? 8 : 1 };

        Assert.Equal([.. Alone(one), .. Alone(two)], Alone([.. one, .. two]));

        List<string> Alone(byte[] stream)
        {
            using HevcStreamDecoder decoder = new(options, context);
            List<string> frames = [];
            foreach (byte[] unit in Units(stream))
            {
                decoder.Send(unit);
                ReceiveAnyDepth(decoder, frames);
            }

            decoder.Flush();
            ReceiveAnyDepth(decoder, frames);
            Assert.NotEmpty(frames);
            return frames;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AStreamCutBeforeAnIrapPictureStartsAtTheNextOne(bool frameThreads)
    {
        byte[][] units = [.. Units(Corpus("open-gop.h265"))];
        int firstSlice = Array.FindIndex(units, u => Type(u) < 32);
        int cra = Array.FindIndex(units, u => Type(u) == 21);
        int sets = Array.FindLastIndex(units, cra, u => Type(u) == 32);

        // The parameter sets, then the trailing pictures that follow the first IDR picture.
        List<string> cut = Decode([.. units[..firstSlice], .. units[(firstSlice + 1)..]], frameThreads);

        Assert.NotEmpty(cut);
        Assert.Equal(Decode(units[sets..], frameThreads), cut);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnitsBetweenTheSliceSegmentsOfAPictureDoNotEndIt(bool frameThreads)
    {
        byte[][] units = [.. Units(Corpus("slices.h265"))];
        byte[] pps = units.First(u => Type(u) == 34);
        byte[] sei = [0, 0, 1, 39 << 1, 1, 5, 1, 0xAA, 0x80];
        List<byte[]> between = [];
        for (int i = 0; i < units.Length; i++)
        {
            between.Add(units[i]);
            if (Type(units[i]) < 32 && i + 1 < units.Length && Type(units[i + 1]) < 32 && (units[i + 1][5] & 0x80) == 0)
            {
                between.Add(sei);
                between.Add(pps);
            }
        }

        Assert.True(between.Count > units.Length + 10);
        Assert.Equal(Decode(units, frameThreads), Decode([.. between], frameThreads));

        // The still decoder, which takes the first picture alone.
        HevcPicture still = HevcDecoder.Decode(Nals(units), SafetyLimits.Default, out _, cancellationToken: TestContext.Current.CancellationToken);
        HevcPicture split = HevcDecoder.Decode(Nals(between), SafetyLimits.Default, out _, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(HevcDecodeTests.Md5(still), HevcDecodeTests.Md5(split));

        static List<HevcNal> Nals(IEnumerable<byte[]> units) => [.. units.Select(u => HevcNal.Parse(u.AsSpan(3)))];
    }

    // The first and the last of the stream's decoded picture hashes; at Flush several pictures come out at once.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APictureThatDoesNotMatchItsHashIsDroppedOnce(bool last)
    {
        byte[][] units = [.. Units(File.ReadAllBytes(Stream))];
        int hash = last ? Array.FindLastIndex(units, u => Type(u) == 40) : Array.FindIndex(units, u => Type(u) == 40);
        units[hash] = [.. units[hash]];
        units[hash][8] ^= 1; // The first byte of the MD5: after the start code, the unit and message headers and hash_type.

        using HevcStreamDecoder decoder = new(new HevcDecoderOptions { CheckPictureHashes = true });
        List<string> frames = [];
        int errors = 0;
        foreach (Action step in units.Select<byte[], Action>(u => () => decoder.Send(u)).Append(decoder.Flush).Append(decoder.Flush))
        {
            try
            {
                step();
            }
            catch (CorruptDataException)
            {
                errors++;
            }

            Receive(decoder, frames);
        }

        Assert.Equal(1, errors);
        Assert.Equal(Expected.Length - 1, frames.Count);
        string missing = Assert.Single(Expected, f => !frames.Contains(f));
        Assert.Equal(Expected.Where(f => f != missing), frames);
    }

    [Theory]
    [InlineData(8, 10)]
    [InlineData(10, 8)]
    public void AComponentOfFewerBitsIsShiftedUpToTheFramesDepth(int lumaDepth, int chromaDepth)
    {
        HevcEncoderSettings settings = new() { Width = 64, Height = 64, Lossless = true };
        (ushort[][] planes, int[] strides) = HevcEncoderTests.Synthetic(settings, 1);
        HevcEncodedPicture encoded = HevcEncoder.Encode(settings, planes, strides, TestContext.Current.CancellationToken);
        byte[] sps = HevcBits.WithBitDepths(encoded.Sps, lumaDepth, chromaDepth);
        HevcPicture picture = HevcDecoder.Decode([HevcNal.Parse(encoded.Vps), HevcNal.Parse(sps), HevcNal.Parse(encoded.Pps), HevcNal.Parse(encoded.Slice)],
            SafetyLimits.Default, out _, 1, TestContext.Current.CancellationToken);

        using HevcStreamDecoder decoder = new();
        decoder.Send(HevcBits.AnnexB(encoded.Vps, sps, encoded.Pps, encoded.Slice));
        decoder.Flush();
        Assert.Equal(10, decoder.NextFrame!.Value.BitDepth);
        YuvRaster<ushort> frame = YuvRaster.Create(64, 64, ChromaFormat.Yuv420, 10, YuvColor.Bt709Limited);
        Assert.True(decoder.TryReceiveFrame(frame, out _));
        YuvPlane<ushort>[] output = [frame.Y, frame.U!, frame.V!];
        for (int c = 0; c < 3; c++)
        {
            int shift = 10 - (c == 0 ? lumaDepth : chromaDepth);
            ushort[] expected = picture.Copy(c);
            for (int y = 0; y < output[c].Height; y++)
            {
                Assert.Equal(expected.AsSpan(y * picture.Widths[c], output[c].Width).ToArray().Select(v => (ushort)(v << shift)), output[c].Row(y).ToArray());
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFrameCarriesTheTagOfTheDataThatStartedItsPicture(bool frameThreads)
    {
        // B-frames: the pictures come out in another order than they go in, some calls later.
        List<ReadOnlyMemory<byte>> units = NalFraming.SplitAnnexB(Corpus("b.h265"));
        using HevcStreamDecoder decoder = new(new HevcDecoderOptions { FrameThreads = frameThreads }, EgamiContext.Default with { MaxParallelism = frameThreads ? 8 : 1 });
        List<(long Tag, int Poc)> frames = [];
        List<long> sent = [];
        foreach (ReadOnlyMemory<byte> unit in units)
        {
            byte[] data = [0, 0, 0, 1, .. unit.Span];
            long tag = 100 + sent.Count;
            decoder.Send(data, tag);
            if (HevcNal.Parse(unit.Span) is { IsSlice: true } nal && (nal.Rbsp[2] & 0x80) != 0)
            {
                sent.Add(tag);
            }

            Receive();
        }

        decoder.Flush();
        Receive();

        Assert.Equal(sent, frames.Select(f => f.Tag).Order());
        Assert.NotEqual(sent, frames.Select(f => f.Tag));

        void Receive()
        {
            while (decoder.NextFrame is { } info)
            {
                YuvRaster<byte> raster = YuvRaster.Create(info.Width, info.Height, info.Chroma, YuvColor.Bt709Limited);
                Assert.True(decoder.TryReceiveFrame(raster, out HevcFrameInfo received));
                Assert.Equal(info, received);
                frames.Add((received.Tag, received.Poc));
            }
        }
    }

    private static int Type(byte[] unit) => (unit[3] >> 1) & 63;

    private static byte[] Corpus(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "video", "corpus", "hevc", name));

    private static List<string> Decode(byte[][] units, bool frameThreads)
    {
        using HevcStreamDecoder decoder = new(new HevcDecoderOptions { FrameThreads = frameThreads }, EgamiContext.Default with { MaxParallelism = frameThreads ? 8 : 1 });
        List<string> frames = [];
        foreach (byte[] unit in units)
        {
            decoder.Send(unit);
            ReceiveAnyDepth(decoder, frames);
        }

        decoder.Flush();
        ReceiveAnyDepth(decoder, frames);
        return frames;
    }

    private static void ReceiveAnyDepth(HevcStreamDecoder decoder, List<string> frames)
    {
        while (decoder.NextFrame is { } info)
        {
            if (info.BitDepth == 8)
            {
                YuvRaster<byte> bytes = YuvRaster.Create(info.Width, info.Height, info.Chroma, YuvColor.Bt709Limited);
                Assert.True(decoder.TryReceiveFrame(bytes, out _));
                frames.Add(Hash(bytes.Y, bytes.U, bytes.V));
            }
            else
            {
                YuvRaster<ushort> words = YuvRaster.Create(info.Width, info.Height, info.Chroma, info.BitDepth, YuvColor.Bt709Limited);
                Assert.True(decoder.TryReceiveFrame(words, out _));
                frames.Add(Hash(words.Y, words.U, words.V));
            }
        }
    }

    private static string Hash<T>(params YuvPlane<T>?[] planes)
        where T : unmanaged
    {
        using IncrementalHash md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        foreach (YuvPlane<T>? plane in planes)
        {
            for (int y = 0; plane is not null && y < plane.Height; y++)
            {
                md5.AppendData(MemoryMarshal.AsBytes(plane.Row(y)));
            }
        }

        return Convert.ToHexString(md5.GetHashAndReset());
    }

    private static void Receive(HevcStreamDecoder decoder, List<string> frames)
    {
        while (decoder.NextFrame is { } info)
        {
            YuvRaster<byte> raster = YuvRaster.Create(info.Width, info.Height, info.Chroma, YuvColor.Bt709Limited);
            Assert.True(decoder.TryReceiveFrame(raster, out _));
            using IncrementalHash md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            foreach (YuvPlane<byte>? plane in new[] { raster.Y, raster.U, raster.V })
            {
                for (int y = 0; plane is not null && y < plane.Height; y++)
                {
                    md5.AppendData(plane.Row(y));
                }
            }

#pragma warning disable CA1308 // MD5s are written in lower case
            frames.Add(Convert.ToHexString(md5.GetHashAndReset()).ToLowerInvariant());
#pragma warning restore CA1308
        }
    }

    [Fact]
    public void LeavesOutAPictureWhoseParameterSetsComeOnlyWithTheFirstIrapPicture()
    {
        // A stream cut out of a longer one: a trailing picture's slice, then the parameter sets and the stream from its start.
        byte[] stream = File.ReadAllBytes(Stream);
        byte[] trailing = Units(stream).First(unit => ((unit[3] >> 1) & 63) is 0 or 1);
        using HevcStreamDecoder decoder = new();
        List<string> frames = [];
        decoder.Send([.. trailing, .. stream]);
        Receive(decoder, frames);
        decoder.Flush();
        Receive(decoder, frames);
        Assert.Equal(Expected, frames);
    }

    /// <summary>The stream's NAL units, each with its start code.</summary>
    internal static IEnumerable<byte[]> Units(byte[] stream)
    {
        List<int> starts = [];
        for (int i = 0; i + 3 <= stream.Length; i++)
        {
            if (stream[i] == 0 && stream[i + 1] == 0 && stream[i + 2] == 1)
            {
                starts.Add(i);
                i += 2;
            }
        }

        for (int k = 0; k < starts.Count; k++)
        {
            int end = k + 1 < starts.Count ? starts[k + 1] : stream.Length;
            yield return stream[starts[k]..end];
        }
    }
}

/// <summary>Phase 2.9.10 task 25: what decoding allocates once the decoder runs (EGAMI_ALLOCATION_TESTS=1).</summary>
public class HevcAllocationTests
{
    [Trait("Category", "Allocation")]
    [Fact]
    public void SteadyStateAllocations()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        byte[] stream = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "heic", "video", "hevc-inter-kvazaar.h265"));
        using HevcStreamDecoder decoder = new();
        Egami.YuvRaster<byte> raster = Egami.YuvRaster.Create(96, 64, Egami.Pixels.ChromaFormat.Yuv420, Egami.Pixels.YuvColor.Bt709Limited);
        List<byte[]> units = [.. HevcStreamDecoderTests.Units(stream)];
        void Run()
        {
            // The stream again and again: each pass starts at an IDR picture, as a player's stream would at a key frame.
            foreach (byte[] unit in units)
            {
                decoder.Send(unit);
                while (decoder.TryReceiveFrame(raster, out _))
                {
                }
            }
        }

        Run();
        Run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        Run();
        long perFrame = (GC.GetAllocatedBytesForCurrentThread() - before) / 12;
        TestContext.Current.TestOutputHelper?.WriteLine($"{perFrame} bytes a frame");
        // Pictures, their maps and the SAO copy are used again; what is left (about 6 KB) is per NAL unit and slice: each unit's
        // RBSP, its slice header and lists, whatever the picture size.
        Assert.True(perFrame < 8192, $"{perFrame} bytes a frame");
    }
}

/// <summary>Inputs the hevcstream fuzz target found: each must fail as broken data, never crash.</summary>
public class HevcFuzzRegressionTests
{
    public static TheoryData<string> Files() => [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "images", "fuzz", "hevc-regressions")).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)];

    /// <summary>entry-point-past-data: a slice's entry point past its data started the CABAC engine outside the array.</summary>
    [Theory]
    [MemberData(nameof(Files))]
    public void DamagedStreamsFailCleanly(string file)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "images", "fuzz", "hevc-regressions", file));
        using HevcStreamDecoder decoder = new();
        try
        {
            decoder.Send(data);
            decoder.Flush();
        }
        catch (EgamiException)
        {
        }
    }
}
