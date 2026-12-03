using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

using Egami.Formats;
using Egami.Formats.Png;
using Egami.Pixels;

namespace Egami.Tests;

/// <summary>
/// The outermost Egami call records its duration, bytes and images on the <see cref="EgamiTracing.MeterName"/> meter. A
/// <see cref="MeterListener"/> hears every thread, so these tests run alone.
/// </summary>
[Collection(MetricsGroup.Name)]
public sealed class MetricsTests : IDisposable
{
    private readonly ConcurrentQueue<Measurement> _measurements = new();
    private readonly MeterListener _listener;

    public MetricsTests()
    {
        _listener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == EgamiTracing.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        _listener.SetMeasurementEventCallback<double>((i, v, tags, _) => _measurements.Enqueue(new(i.Name, v, tags.ToArray())));
        _listener.SetMeasurementEventCallback<long>((i, v, tags, _) => _measurements.Enqueue(new(i.Name, v, tags.ToArray())));
        _listener.Start();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _listener.Dispose();

    [Fact]
    public void LoadRecordsDurationBytesAndOneImage()
    {
        byte[] png = Png(6, 4);
        using Raster raster = Raster.Load(png);

        Measurement duration = Assert.Single(Of("egami.operation.duration"));
        Assert.Equal("load", duration.Tag("egami.operation"));
        Assert.Equal("PNG", duration.Tag("egami.format"));
        Assert.Null(duration.Tag("error.type"));
        Assert.InRange(duration.Value, 0, 60);

        Measurement bytes = Assert.Single(Of("egami.io.bytes"));
        Assert.Equal(png.Length, bytes.Value);
        Assert.Equal("read", bytes.Tag("egami.direction"));

        Measurement images = Assert.Single(Of("egami.io.images"));
        Assert.Equal(1, images.Value);
        Assert.Equal("load", images.Tag("egami.operation"));
    }

    [Fact]
    public void ALoadOfAPathIsMeasuredOnce()
    {
        string path = Path.Combine(Path.GetTempPath(), $"egami-metrics-{Guid.NewGuid():N}.png");
        File.WriteAllBytes(path, Png(3, 3));
        try
        {
            using Raster raster = Raster.Load(path);
        }
        finally
        {
            File.Delete(path);
        }

        Assert.Equal("load", Assert.Single(Of("egami.operation.duration")).Tag("egami.operation"));
        Assert.Single(Of("egami.io.images"));
    }

    [Fact]
    public async Task SaveAndProbeAreMeasured()
    {
        using MemoryStream output = new();
        using (Raster<Rgba8> raster = Raster.Create<Rgba8>(5, 5))
        {
            await raster.SaveAsync(output, PngFormat.Info, cancellationToken: Ct);
        }

        RasterInfo info = Raster.Probe(output.ToArray());
        Assert.Equal(5, info.Width);

        Assert.Equal(["save", "probe"], Of("egami.operation.duration").Select(m => m.Tag("egami.operation")));
        Measurement written = Assert.Single(Of("egami.io.bytes"), m => (string?)m.Tag("egami.operation") == "save");
        Assert.Equal(output.Length, written.Value);
        Assert.Equal("written", written.Tag("egami.direction"));
        Assert.Equal("save", Assert.Single(Of("egami.io.images")).Tag("egami.operation"));
    }

    [Fact]
    public void TranscodeIsOneCall()
    {
        using MemoryStream output = new();
        Raster.Transcode(new MemoryStream(Png(8, 8)), output, PngFormat.Info, ops => ops.Resize(4, 4));

        Assert.Equal("transcode", Assert.Single(Of("egami.operation.duration")).Tag("egami.operation"));
        Assert.Single(Of("egami.io.images"));
    }

    [Fact]
    public void AFailureTagsTheErrorAndCountsNoImage()
    {
        byte[] truncated = Png(8, 8)[..40];
        Exception e = Assert.ThrowsAny<Exception>(() => Raster.Load(truncated));

        Measurement duration = Assert.Single(Of("egami.operation.duration"));
        Assert.Equal(e.GetType().FullName, duration.Tag("error.type"));
        Assert.Empty(Of("egami.io.images"));
    }

    [Fact]
    public void DecoderAndEncoderSessionsAreMeasuredAtDispose()
    {
        byte[] png = Png(7, 3);
        using (RasterDecoder decoder = RasterDecoder.Open(png))
        {
            using Raster<Rgba8>? frame = decoder.ReadFrame<Rgba8>();
            Assert.Empty(Of("egami.operation.duration"));
        }

        using MemoryStream output = new();
        using (RasterEncoder<Rgba8> encoder = RasterEncoder.Create<Rgba8>(output, PngFormat.Info, 7, 3))
        {
            using Raster<Rgba8> frame = Raster.Create<Rgba8>(7, 3);
            encoder.WriteFrame(frame);
            encoder.Complete();
        }

        Assert.Equal(["decode", "encode"], Of("egami.operation.duration").Select(m => m.Tag("egami.operation")));
        Assert.Equal(["PNG", "PNG"], Of("egami.operation.duration").Select(m => m.Tag("egami.format")));
        Assert.Equal([1d, 1d], Of("egami.io.images").Select(m => m.Value));
        Assert.Equal([(double)png.Length, output.Length], Of("egami.io.bytes").Select(m => m.Value));
        Assert.Equal(["read", "written"], Of("egami.io.bytes").Select(m => m.Tag("egami.direction")));
    }

    [Fact]
    public void ChainsAreMeasuredWithoutImagesOrBytes()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(8, 8);
        raster.Apply(x => x.Invert(), Ct);
        using Raster<Rgba8> smaller = raster.Derive(x => x.Resize(4, 4), Ct);

        Assert.Equal(["apply", "derive"], Of("egami.operation.duration").Select(m => m.Tag("egami.operation")));
        Assert.Empty(Of("egami.io.images"));
        Assert.Empty(Of("egami.io.bytes"));
    }

    [Fact]
    public void PixelMemoryIsObserved()
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(64, 64);
        _listener.RecordObservableInstruments();

        Measurement live = Assert.Single(Of("egami.memory.pixels"));
        Assert.True(live.Value >= 64 * 64 * 4);
    }

    [Fact]
    public void NobodyListeningAllocatesNothing()
    {
        _listener.Dispose();
        Assert.False(Tracer.Measuring);

        using (Tracer.Start(Tracer.Load))
        {
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            using TraceSpan span = Tracer.Start(Tracer.Load);
            Assert.Null(TraceSession.Start(Tracer.Decode, null));
        }

        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }

    private List<Measurement> Of(string name) => [.. _measurements.Where(m => m.Name == name)];

    /// <summary>Encodes a test input before anything listens, or without being measured.</summary>
    private static byte[] Png(int width, int height)
    {
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(width, height);
        using MemoryStream stream = new();
        using (RasterEncoder<Rgba8> encoder = RasterEncoder.Create<Rgba8>(stream, PngFormat.Info, width, height, null, null, null, traced: false))
        {
            encoder.WriteFrame(raster);
            encoder.Complete();
        }

        return stream.ToArray();
    }

    private sealed record Measurement(string Name, double Value, KeyValuePair<string, object?>[] Tags)
    {
        public object? Tag(string key) => Tags.FirstOrDefault(t => t.Key == key).Value;
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MetricsGroup
{
    public const string Name = "Metrics";
}
