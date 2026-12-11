using Egami.Analysis;
using Egami.Formats.Jxl;
using Egami.Pixels;

namespace Egami.Tests.Formats.Jxl;

/// <summary>
/// JPEG XL extras round 2, stage C: from effort 8 the lossy encoder finds thin curves (Steger's ridge detector on Y), lays
/// splines through them (K.4), and takes them out of the image before VarDCT when the blocks they cover save more than the
/// splines cost. The splines it writes read back as written, and line art comes out smaller than without them.
/// </summary>
public class JxlSplineEncodeTests
{
    [Fact]
    public void CurvesBecomeSplinesThatReadBack()
    {
        // Three dark curves, Gaussian across, on a flat background.
        int w = 192, h = 128;
        float[][] xyb = [new float[w * h], new float[w * h], new float[w * h]];
        Array.Fill(xyb[1], 0.7f);
        Array.Fill(xyb[2], 0.7f);
        for (int i = 0; i < 3; i++)
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float center = 25 + (i * 38) + (8 * MathF.Sin((x / 23f) + i));
                    float d = y - center;
                    float ink = 0.45f * MathF.Exp(-d * d / 0.8f);
                    xyb[1][(y * w) + x] -= ink;
                    xyb[2][(y * w) + x] -= ink;
                }
            }
        }

        float[] field = new float[(w / 8) * (h / 8)];
        Array.Fill(field, 1f);
        JxlSplines? found = JxlSplineSearch.Find(xyb, w, w, h, field, [1f, 1f, 1f], new ParallelOptions { MaxDegreeOfParallelism = 1 });
        Assert.NotNull(found);
        Assert.InRange(found.Splines.Length, 3, 12);
        Assert.All(found.Splines, s => Assert.True(s.Xyb[1][0] < 0, "the curves are darker than the background"));

        JxlBitWriter writer = new();
        JxlSplineSearch.Write(writer, found);
        writer.ZeroPadToByte();
        byte[] bytes = writer.ToArray();
        JxlSplines read = JxlFeatures.ReadSplines(new JxlBitReader(bytes, 0, bytes.Length), new JxlFrameHeader { Width = w, Height = h });
        Assert.Equal(found.QuantAdjust, read.QuantAdjust);
        Assert.Equal(found.Splines.Length, read.Splines.Length);
        for (int s = 0; s < read.Splines.Length; s++)
        {
            Assert.Equal(found.Splines[s].Points, read.Splines[s].Points);
            Assert.Equal(found.Splines[s].Manhattan, read.Splines[s].Manhattan);
            Assert.Equal(found.Splines[s].Sigma, read.Splines[s].Sigma);
            for (int c = 0; c < 3; c++)
            {
                Assert.Equal(found.Splines[s].Xyb[c], read.Splines[s].Xyb[c]);
            }
        }

        JxlFeatures.CheckSplineArea(read, 0, 1, (long)w * h);
    }

    [Fact]
    public void FlatImagesHaveNoSplines()
    {
        int w = 64, h = 64;
        float[][] xyb = [new float[w * h], new float[w * h], new float[w * h]];
        Array.Fill(xyb[1], 0.5f);
        Array.Fill(xyb[2], 0.5f);
        float[] field = new float[64];
        Array.Fill(field, 1f);
        Assert.Null(JxlSplineSearch.Find(xyb, w, w, h, field, [1f, 1f, 1f], new ParallelOptions { MaxDegreeOfParallelism = 1 }));
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(3f)]
    [Trait("Category", "Slow")]
    public void LineArtIsSmallerWithSplines(float distance)
    {
        using Raster<Rgb8> source = LineArt(320, 240);
        (byte[] with, double withDistance) = Encode(source, distance, splines: true);
        (byte[] without, double withoutDistance) = Encode(source, distance, splines: false);
        Assert.True(with.Length < without.Length * 0.95, $"{with.Length} bytes with splines, {without.Length} without");
        Assert.True(withDistance < withoutDistance * 1.15, $"Butteraugli 3-norm {withDistance:F3} with splines, {withoutDistance:F3} without");
    }

    [Fact]
    public void LowerEffortsLookForNoSplines()
    {
        using Raster<Rgb8> source = LineArt(320, 240);
        (byte[] on, _) = Encode(source, 1, splines: true, effort: 7);
        (byte[] off, _) = Encode(source, 1, splines: false, effort: 7);
        Assert.Equal(off, on);
    }

    /// <summary>Encodes as a bare codestream with the spline search on or off; gives the file and the decoded image's Butteraugli 3-norm.</summary>
    private static (byte[] File, double Norm) Encode(Raster<Rgb8> source, float distance, bool splines, int effort = 8)
    {
        int w = source.Width, h = source.Height;
        float[][] linear = [new float[w * h], new float[w * h], new float[w * h]];
        int[][] codes = [new int[w * h], new int[w * h], new int[w * h]];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                Rgb8 p = source.Row(y)[x];
                int i = (y * w) + x;
                (codes[0][i], codes[1][i], codes[2][i]) = (p.R, p.G, p.B);
                linear[0][i] = Linear(p.R);
                linear[1][i] = Linear(p.G);
                linear[2][i] = Linear(p.B);
            }
        }

        JxlEncodeInput header = new() { Width = w, Height = h, Color = codes };
        JxlLossySettings settings = new() { Distance = distance, Effort = effort, Parallelism = 2, Splines = splines };
        byte[] file = JxlVarDctEncoder.Encode(new JxlLinearImage(w, h, linear, false, null), header, settings);
        using Raster<Rgb8> back = Raster.Load<Rgb8>(file);
        return (file, Raster.Compare(source, back, new CompareOptions { Butteraugli = true }).Butteraugli3Norm);
    }

    private static float Linear(byte v)
    {
        double s = v / 255.0;
        return (float)(s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4));
    }

    /// <summary>Dark anti-aliased curves, one to two pixels wide, on off-white paper.</summary>
    private static Raster<Rgb8> LineArt(int w, int h)
    {
        Raster<Rgb8> raster = Raster.Create<Rgb8>(w, h);
        float[] ink = new float[w * h];
        Random random = new(7);
        for (int i = 0; i < 14; i++)
        {
            bool vertical = i % 2 == 1;
            float y0 = random.Next(10, (vertical ? w : h) - 10), amplitude = random.Next(5, 40), period = random.Next(20, 80), phase = (float)random.NextDouble() * 6;
            float width = 1 + (float)random.NextDouble();
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    // The distance to the curve across it, from the vertical distance and the slope.
                    (float u, float v) = vertical ? (y, x) : (x, y);
                    float f = y0 + (amplitude * MathF.Sin((u / period) + phase));
                    float slope = amplitude / period * MathF.Cos((u / period) + phase);
                    float d = MathF.Abs(v - f) / MathF.Sqrt(1 + (slope * slope));
                    float coverage = Math.Clamp((width / 2) + 0.5f - d, 0, 1);
                    ink[(y * w) + x] = MathF.Max(ink[(y * w) + x], coverage);
                }
            }
        }

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float a = ink[(y * w) + x];
                raster.Row(y)[x] = new Rgb8((byte)(240 - (210 * a)), (byte)(236 - (206 * a)), (byte)(226 - (190 * a)));
            }
        }

        return raster;
    }
}
