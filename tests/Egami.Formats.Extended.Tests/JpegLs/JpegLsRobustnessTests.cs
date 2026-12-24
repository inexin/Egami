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
}
