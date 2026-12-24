using System.Text;

using Egami.Pixels;

namespace Egami.Tests.Formats.Pnm;

/// <summary>A PAM header that spreads its tuple type over very many lines.</summary>
public class PnmBoundsTests
{
    [Fact]
    public void ManyTupleTypeLinesAreJoinedInLinearMemory()
    {
        byte[] data = Pam(20_000);

        long before = GC.GetAllocatedBytesForCurrentThread();
        using Raster raster = Raster.Load(data);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(1, raster.Width);
        Assert.True(allocated < 16 << 20, $"{allocated:N0} bytes allocated");
    }

    [Fact]
    public void TheTupleTypeCountsAgainstTheMetadataLimit()
    {
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 1000 } };

        LimitExceededException e = Assert.Throws<LimitExceededException>(() => Raster.Load(Pam(2000), context));
        Assert.Equal(nameof(SafetyLimits.MaxMetadataBytes), e.LimitName);
    }

    private static byte[] Pam(int lines)
    {
        StringBuilder text = new("P7\nWIDTH 1\nHEIGHT 1\nDEPTH 1\nMAXVAL 255\n");
        for (int i = 0; i < lines; i++)
        {
            text.Append("TUPLTYPE x\n");
        }

        text.Append("ENDHDR\n\0");
        return Encoding.ASCII.GetBytes(text.ToString());
    }
}
