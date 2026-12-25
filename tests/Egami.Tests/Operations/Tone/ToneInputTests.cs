using System.Numerics;
using System.Text;

using Egami.Operations;
using Egami.Pixels;
using Egami.Quantization;

namespace Egami.Tests.Operations.Tone;

/// <summary>A 3D table's input range, white balance's tint, local contrast's edges and dithering long thin pictures.</summary>
public class ToneInputTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void ACubeFileWithOnlyA3DTableKeepsItsInputRange()
    {
        const string Text = "LUT_3D_SIZE 2\nLUT_3D_INPUT_RANGE 0 2\n0 0 0\n1 0 0\n0 1 0\n1 1 0\n0 0 1\n1 0 1\n0 1 1\n1 1 1\n";
        Lut3D lut = CubeFile.Read(new MemoryStream(Encoding.ASCII.GetBytes(Text)));
        Assert.Equal(new Vector3(2), lut.DomainMax);
        Assert.Equal(new Vector3(0.5f), lut.Evaluate(Vector3.One));
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.3f)]
    public void APositiveTintTurnsGrayMagenta(float tint)
    {
        Rgba8[] gray = [new(128, 128, 128, 255)];
        ColorFilter.WhiteBalance(6500, tint).Apply(gray.AsSpan());
        Assert.True(gray[0].R > gray[0].G && gray[0].B > gray[0].G, gray[0].ToString());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(9)]
    public void LocalContrastBlursEveryColumnFromTheOriginalValues(int w)
    {
        const int Count = 40;
        Random random = new(3);
        double[] source = [.. Enumerable.Range(0, Count).Select(_ => (double)random.Next(256))];
        double[] line = [.. source];
        Egami.Operations.Tone.LocalContrastOperation.Triangle(line, w, new double[Count + (2 * w) + 2], mirror: true);
        for (int i = 0; i < Count; i++)
        {
            // Weights w + 1 - |k| for k from -w to w - 1, over (w + 1) squared, mirrored past the ends.
            double sum = 0;
            for (int k = -w; k < w; k++)
            {
                int at = Math.Abs(i + k);
                sum += (w + 1 - Math.Abs(k)) * source[at < Count ? at : (2 * Count) - 2 - at];
            }

            Assert.Equal(sum / ((w + 1.0) * (w + 1.0)), line[i], 9);
        }
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task RiemersmaPosterizeOfALongThinPictureWalksOnlyThePicture()
    {
        using Raster<Gray8> line = Raster.Create(200_000, 1, new Gray8(100));
        await Task.Run(() => line.Apply(o => o.Posterize(2, DitherMode.Riemersma), Ct), Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.True(line.Row(0).Contains(new Gray8(255)));
    }

    [Fact]
    [Trait("Category", "Timing")]
    public async Task RiemersmaPaletteDitheringOfALongThinPictureWalksOnlyThePicture()
    {
        using Raster<Rgb8> line = Raster.Create(1, 200_000, new Rgb8(100, 150, 200));
        for (int i = 0; i < 16; i++)
        {
            line.Row(i)[0] = new Rgb8((byte)(i * 16), (byte)(255 - (i * 16)), 0);
        }

        PaletteOptions options = new() { MaxColors = 2, Dither = DitherMode.Riemersma, ExactMatching = false };
        await Task.Run(() => line.Apply(o => o.Quantize(options), Ct), Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);
    }
}
