using Egami.Formats.Extended.JpegLs;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.JpegLs;

/// <summary>Unusual and damaged JPEG-LS streams.</summary>
public sealed class JpegLsRobustnessTests
{
    [Fact]
    public void KeepsOnlyDefaultQuantizersBetweenScans()
    {
        Assert.Same(JpegLsParameters.Create(16, 0).Quantizer, JpegLsParameters.Create(16, 0).Quantizer);
        Assert.NotSame(JpegLsParameters.Create(16, 0, 0, 100, 200, 300).Quantizer, JpegLsParameters.Create(16, 0, 0, 100, 200, 300).Quantizer);
        Assert.NotSame(JpegLsParameters.Create(16, 0, 60_000).Quantizer, JpegLsParameters.Create(16, 0, 60_000).Quantizer);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void RunInterruptionParameterEndsForAHugeContext()
    {
        int k = 0;
        Thread worker = new(() => k = JpegLsState.RunK(new JpegLsRunContext { A = 1_944_181_760, N = 9 }, 0)) { IsBackground = true };
        worker.Start();

        Assert.True(worker.Join(TimeSpan.FromSeconds(5)), "RunK did not return.");
        Assert.Equal(28, k);
    }

    [Fact]
    public void IgnoresASecondDnlOnceTheHeightIsKnown()
    {
        using Raster<Gray8> line = Raster.Create<Gray8>(4, 1, TestImages.Context);
        byte[] coded = TestImages.Save(line, "JPEG-LS");
        int frame = coded.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xFF, 0xF7]);
        coded[frame + 5] = 0;
        coded[frame + 6] = 0;
        byte[] file = [.. coded[..^2], 0xFF, 0xDC, 0, 4, 0, 1, 0xFF, 0xDC, 0, 4, 0, 2, 0xFF, 0xD9];
        using EgamiInput input = new(Stream.Null, TestImages.Context, default);

        (int width, int height, int components, int[] samples) = JpegLsStoredSamples.Decode(file, input, false, static (_, _) => { });

        Assert.Equal((4, 1, 1, 4), (width, height, components, samples.Length));
    }

    [Fact]
    public void DecodesAComponentAgainOnlyAsOftenAsTheFrameHasComponents()
    {
        using Raster<Rgb8> raster = Noise(16, 8);
        byte[] coded = TestImages.Save(raster, "JPEG-LS", new JpegLsWriterOptions { Interleave = JpegLsInterleave.None });
        int first = Scan(coded, 0), second = Scan(coded, 1);
        byte[] With(int repeats) => [.. coded[..first], .. Enumerable.Repeat(coded[first..second], repeats + 1).SelectMany(s => s), .. coded[second..]];
        ReaderOptions strict = new() { Recovery = RecoveryMode.Strict };

        // Three repeats in a frame of three components decode, warned of once.
        using (Raster<Rgb8> few = Raster.Load<Rgb8>(With(3), TestImages.Context, strict))
        {
            TestImages.AssertEqual(raster, few);
            Assert.Single(few.Metadata.Warnings, w => w.Id == "JpegLs.ScanRepeated");
        }

        // Any more are not decoded: refused when strict, skipped otherwise, the other scans still read.
        Assert.Throws<CorruptDataException>(() => Raster.Load(With(40), TestImages.Context, strict));
        using Raster<Rgb8> many = Raster.Load<Rgb8>(With(40), TestImages.Context);
        TestImages.AssertEqual(raster, many);
        Assert.Equal(2, many.Metadata.Warnings.Count(w => w.Id == "JpegLs.ScanRepeated"));
    }

    [Fact]
    public void SkipsARepeatedScanWithRestartMarkers()
    {
        using Raster<Rgb8> raster = Noise(16, 8);
        byte[] coded = TestImages.Save(raster, "JPEG-LS", new JpegLsWriterOptions { Interleave = JpegLsInterleave.None, RestartInterval = 1 });
        int first = Scan(coded, 0), second = Scan(coded, 1);
        byte[] file = [.. coded[..first], .. Enumerable.Repeat(coded[first..second], 9).SelectMany(s => s), .. coded[second..]];

        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(file, TestImages.Context);

        TestImages.AssertEqual(raster, loaded);
    }

    [Fact]
    public void StopsDecodingScansWhenCancelled()
    {
        using Raster<Rgb8> raster = Noise(16, 8);
        byte[] coded = TestImages.Save(raster, "JPEG-LS", new JpegLsWriterOptions { Interleave = JpegLsInterleave.None });
        using CancellationTokenSource source = new();
        JpegLsDecoder decoder = new(coded, coded.Length, static (_, _) => { });
        CancelOnFirstLine sink = new(source);

        Assert.ThrowsAny<OperationCanceledException>(() => decoder.DecodeAll(sink, true, source.Token));

        Assert.Equal(1, sink.Lines);
    }

    private sealed class CancelOnFirstLine(CancellationTokenSource source) : JpegLsLineSink
    {
        public int Lines { get; private set; }

        public override void Line(int component, int y, ReadOnlySpan<int> samples)
        {
            Lines++;
            source.Cancel();
        }
    }

    [Fact]
    public void KeepsTheRowsDecodedBeforeDamageToAFileOfOneScanPerComponent()
    {
        using Raster<Rgb8> raster = Noise(32, 32);
        byte[] coded = TestImages.Save(raster, "JPEG-LS", new JpegLsWriterOptions { Interleave = JpegLsInterleave.None });
        byte[] cut = coded[..(Scan(coded, 2) + ((coded.Length - Scan(coded, 2)) / 2))];

        using Raster<Rgb8> loaded = Raster.Load<Rgb8>(cut, TestImages.Context, new ReaderOptions { Recovery = RecoveryMode.Lenient });

        Assert.Contains(loaded.Metadata.Warnings, w => w.Id == "JpegLs.Damaged");
        for (int y = 0; y < 32; y++)
        {
            for (int x = 0; x < 32; x++)
            {
                Assert.Equal((raster.Row(y)[x].R, raster.Row(y)[x].G), (loaded.Row(y)[x].R, loaded.Row(y)[x].G));
            }
        }

        Assert.Equal(raster.Row(0)[0].B, loaded.Row(0)[0].B);
    }

    [Fact]
    public void JoinsAContinuedMappingTableWithoutCopyingItForEverySegment()
    {
        // A table of 260 KB continued by 1,000 segments of one entry each.
        List<byte> file = [0xFF, 0xD8, .. Segment(0xF7, [8, 0, 1, 0, 1, 1, 1, 0x11, 0])];
        for (int i = 0; i < 4; i++)
        {
            file.AddRange(Segment(0xF8, [(byte)(i == 0 ? 2 : 3), 1, 1, .. Enumerable.Repeat((byte)i, 65000)]));
        }

        for (int i = 0; i < 1000; i++)
        {
            file.AddRange(Segment(0xF8, [3, 1, 1, 9]));
        }

        file.AddRange(Segment(0xDA, [1, 1, 1, 0, 0, 0]));
        file.AddRange([0x80, 0, 0, 0, 0xFF, 0xD9]);
        byte[] data = [.. file];
        long before = GC.GetAllocatedBytesForCurrentThread();

        RasterInfo info = Raster.Probe(data, TestImages.Context);

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 16 << 20);
        Assert.Equal((1, 1), (info.Width, info.Height));
        using Raster<Gray8> loaded = Raster.Load<Gray8>(data, TestImages.Context);
        Assert.Equal(0, loaded.Row(0)[0].L);
    }

    private static byte[] Segment(byte marker, byte[] body) => [0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2), .. body];

    [Fact]
    public void RefusesAScanThatNamesAComponentTwice()
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(16, 16, new Gray8(7));
        byte[] coded = TestImages.Save(raster, "JPEG-LS");
        int scan = Scan(coded, 0);
        byte id = coded[scan + 5];

        // The scan header again, for two components, both the frame's one, in lines.
        byte[] file = [.. coded[..scan], 0xFF, 0xDA, 0, 10, 2, id, 0, id, 0, 0, 1, 0, .. coded[(scan + 10)..]];

        CorruptDataException e = Assert.Throws<CorruptDataException>(() => Raster.Load(file, TestImages.Context));
        Assert.Contains("twice", e.Message, StringComparison.Ordinal);
    }

    /// <summary>Returns where the <paramref name="index"/>th scan's SOS marker is.</summary>
    private static int Scan(byte[] coded, int index)
    {
        int at = -1;
        for (int i = 0; i <= index; i++)
        {
            int from = at + 1;
            at = from + coded.AsSpan(from).IndexOf((ReadOnlySpan<byte>)[0xFF, 0xDA]);
        }

        return at;
    }

    private static Raster<Rgb8> Noise(int width, int height)
    {
        Raster<Rgb8> raster = Raster.Create<Rgb8>(width, height);
        Random random = new(1);
        for (int y = 0; y < height; y++)
        {
            Span<Rgb8> row = raster.Row(y);
            for (int x = 0; x < width; x++)
            {
                row[x] = new Rgb8((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
            }
        }

        return raster;
    }
}
