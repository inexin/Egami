using System.Text;

using Egami.Formats;
using Egami.Pixels;

namespace Egami.Tests.Formats.Pnm;

/// <summary>Comments at the end of the header and in number, and alpha that a save cannot keep.</summary>
public class PnmHeaderUseTests
{
    [Fact]
    public void ACommentMayFollowTheLastNumber()
    {
        byte[] data = [.. "P5\n1 1\n255# c\n"u8, 7];

        using Raster<Gray8> raster = Raster.Load<Gray8>(data);

        Assert.Equal(new Gray8(7), raster.Row(0)[0]);
    }

    [Fact]
    public void EmptyCommentsCountAgainstTheMetadataLimit()
    {
        byte[] data = [.. Encoding.ASCII.GetBytes("P5\n" + string.Concat(Enumerable.Repeat("#\n", 200)) + "1 1\n255\n"), 7];
        EgamiContext context = EgamiContext.Default with { Limits = SafetyLimits.Default with { MaxMetadataBytes = 1000 } };

        Assert.Throws<LimitExceededException>(() => Raster.Load(data, context).Dispose());
    }

    [Theory]
    [InlineData(".ppm")]
    [InlineData(".pgm")]
    [InlineData(".pbm")]
    [InlineData(".pfm")]
    public void DroppedAlphaIsReported(string extension)
    {
        List<string> seen = [];
        using Raster<Rgba8> raster = Raster.Create<Rgba8>(2, 2, new EgamiContext { Diagnostics = d => seen.Add(d.Id) });
        raster.Row(0)[0] = new Rgba8(10, 20, 30, 77);
        string path = Path.Combine(Path.GetTempPath(), $"egami-{Guid.NewGuid():N}{extension}");
        try
        {
            raster.Save(path);
        }
        finally
        {
            File.Delete(path);
        }

        Assert.Contains("Save.AlphaDropped", seen);
    }
}
