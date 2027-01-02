using Egami.Formats.Extended.Raw;

namespace Egami.Formats.Extended.Tests.Raw;

/// <summary>The temporary planes of a develop count against the load's memory limit.</summary>
public class RawBudgetTests
{
    private const int Side = 64;

    private static EgamiInput Tight() => new(Stream.Null, TestImages.Context with { Limits = SafetyLimits.Default with { MaxTotalBytes = 1024 } }, CancellationToken.None);

    private static float[] Plane(int samples) => new float[Side * Side * samples];

    [Fact]
    public void AWarpsCopyCounts()
    {
        byte[] list = new OpcodeList().Add(1, p => p.U32(1).F64(1, 0, 0, 0, 0, 0, 0.5, 0.5)).Build();
        using EgamiInput input = Tight();

        Assert.Throws<LimitExceededException>(() => DngOpcodes.Apply(list, new RawPlane(Plane(1), Side, Side, 1, null), 3, true, input));
    }

    [Fact]
    public void AutomaticAberrationPlanesCount()
    {
        using EgamiInput input = Tight();

        Assert.Throws<LimitExceededException>(() => RawAutoCa.Apply(Plane(3), Side, Side, new ParallelOptions(), input));
    }

    [Fact]
    public void MosaicDenoisePlanesCount()
    {
        using EgamiInput input = Tight();

        Assert.Throws<LimitExceededException>(() => RawDenoise.Mosaic(Plane(1), Side, Side, new RawCfa(2, 2, [0, 1, 1, 2]), null, 0.5, new ParallelOptions(), input));
    }

    [Fact]
    public void ChromaDenoisePlanesCount()
    {
        // Room for the two chroma planes, not for the four their smoothing takes.
        using EgamiInput input = new(Stream.Null, TestImages.Context with { Limits = SafetyLimits.Default with { MaxTotalBytes = 3L * Side * Side * sizeof(float) } }, CancellationToken.None);

        Assert.Throws<LimitExceededException>(() => RawDenoise.Chroma(Plane(3), Side, Side, 0.5, new ParallelOptions(), input));
    }

    [Fact]
    public void ALensResampleCopyCounts()
    {
        RawLensProfile profile = new(RawLensFormat.Lensfun, "", "Lens");
        profile.Distortion.Add(new RawLensSample(30, 8, 1000, "poly3", [0.1]));
        using EgamiInput input = Tight();

        Assert.Throws<LimitExceededException>(() => RawLens.Apply(Plane(3), Side, Side, new Rect(0, 0, Side, Side), profile, 30, 0, 1000, 1, new ParallelOptions(), input));
    }
}
