using BenchmarkDotNet.Attributes;

using Egami.Pixels;

namespace Egami.Benchmarks;

/// <summary>Raster to tensor and back: a classifier's 224 × 224 input and a 1080p frame.</summary>
[MemoryDiagnoser]
public class TensorBenchmarks
{
    private Raster<Rgb8> _small = null!;
    private Raster<Rgba8> _large = null!;
    private float[] _smallTensor = null!;
    private float[] _largeTensor = null!;

    [Params(TensorLayout.Chw, TensorLayout.Hwc)]
    public TensorLayout Layout { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _small = Raster.Create(224, 224, new Rgb8(10, 100, 200));
        _large = Raster.Create(1920, 1080, new Rgba8(10, 100, 200, 255));
        _smallTensor = new float[3 * 224 * 224];
        _largeTensor = new float[3 * 1920 * 1080];
    }

    [Benchmark]
    public void Classifier() => _small.CopyToTensor(_smallTensor, TensorOptions.ImageNet with { Layout = Layout });

    [Benchmark]
    public void Frame() => _large.CopyToTensor(_largeTensor, TensorOptions.ImageNet with { Layout = Layout });

    [Benchmark]
    public void Back() => Raster.FromTensor<Rgb8>(_smallTensor, 224, 224, TensorOptions.ImageNet with { Layout = Layout }).Dispose();

    [GlobalCleanup]
    public void Cleanup()
    {
        _small.Dispose();
        _large.Dispose();
    }
}
