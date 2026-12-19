using System.Buffers.Binary;

using Egami.Formats.Extended.Raw;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Raw;

public class SonyArw6Tests
{
    private const int Width = 256;
    private const int Height = 96;

    private static EgamiContext Context => TestImages.Context;

    private static readonly RawReaderOptions Mosaic = new() { Output = RawOutput.Mosaic };

    private static readonly RawReaderOptions Strict = new() { Output = RawOutput.Mosaic, Recovery = RecoveryMode.Strict };

    [Fact]
    public void TheCurveIsPinned()
    {
        long sum = 0, weighted = 0;
        for (int code = 0; code < 4096; code++)
        {
            int value = SonyArw6.Curve(code);
            sum += value;
            weighted += (code + 1L) * value;
            Assert.True(code > 1408 || value == code);
            Assert.True(code == 0 || value > SonyArw6.Curve(code - 1));
        }

        Assert.Equal((27776336L, 92792980288L), (sum, weighted));
        (int Code, int Value)[] points = [(1408, 1408), (1536, 1542), (2048, 2457), (3000, 7979), (3500, 16227), (3977, 32767), (4095, 39077), (-5, 0), (5000, 39077)];
        Assert.All(points, p => Assert.Equal(p.Value, SonyArw6.Curve(p.Code)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ALosslessTileRoundTrips(int shift)
    {
        (Arw6Plane[] planes, ushort[] expected) = Scene(Width, Height, shift);
        byte[] file = Arw6Encoder.File(Width, Height, Arw6Encoder.Strip((0, 0, Width, Height, Tile(planes, shift))));

        using Raster<Gray16> mosaic = Raster.Load<Gray16>(file, Context, Strict);

        AssertMosaic(expected, mosaic);
        RawDetails details = (RawDetails)mosaic.Metadata.FormatDetails!;
        Assert.Equal((32766.0, 1024.0, 32766), (details.WhiteLevels[0], details.BlackLevels[0], details.Compression));
        Assert.Equal(new Rect(16, 8, Width - 32, Height - 16), details.CropArea);
    }

    [Fact]
    public void FourTilesRoundTripWithAnyNumberOfThreads()
    {
        const int Columns = 2 * Width, Rows = 2 * Height;
        List<(int X, int Y, int Width, int Height, byte[] Data)> tiles = [];
        ushort[] expected = new ushort[Columns * Rows];
        for (int i = 0; i < 4; i++)
        {
            (Arw6Plane[] planes, ushort[] samples) = Scene(Width, Height, 0, seed: i + 7);
            int x = i % 2 * Width, y = i / 2 * Height;
            tiles.Add((x, y, Width, Height, Tile(planes, 0)));
            for (int row = 0; row < Height; row++)
            {
                samples.AsSpan(row * Width, Width).CopyTo(expected.AsSpan(((y + row) * Columns) + x));
            }
        }

        byte[] file = Arw6Encoder.File(Columns, Rows, Arw6Encoder.Strip([.. tiles]));
        foreach (int threads in new[] { 1, 8 })
        {
            using Raster<Gray16> mosaic = Raster.Load<Gray16>(file, Context with { MaxParallelism = threads }, Strict);
            AssertMosaic(expected, mosaic);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void QuantisedBandsAreDequantised(int shift)
    {
        Arw6Quantisers camera = Arw6Quantisers.Camera;
        Random random = new(11);

        // Random quantised coefficients, and the same ones dequantised: the two files must decode alike.
        Arw6Plane Noise(Arw6Plane like, int span, int from = 0) => new(like.Width, like.Height, [.. like.Values.Select(_ => from + random.Next(-span, span + 1))]);
        static Arw6Plane Dequantised(Arw6Plane plane, int qi) => plane with { Values = [.. plane.Values.Select(v => SonyLlvc.Dequantise(v, qi))] };

        Arw6Plane empty = new(Width / 2, Height / 2);
        Arw6Plane[][] quantised = new Arw6Plane[3][], plain = new Arw6Plane[3][];
        for (int c = 0; c < 3; c++)
        {
            Arw6Plane[] shape = Arw6Encoder.Forward(empty, shift);
            quantised[c] = [.. shape.Select((b, i) => i == 0 ? Noise(b, 40, c == 0 ? 2048 : 0) : Noise(b, 7))];
            int Qi(int band) => band == 0 ? 0 : (band <= 3 ? camera.Level3 : band <= 6 ? camera.Level2 : camera.Level1)[c][(band - 1) % 3];
            plain[c] = [.. quantised[c].Select((b, i) => Dequantised(b, Qi(i)))];
        }

        Arw6Plane residual = Noise(empty, 7);
        byte[] one = Arw6Encoder.File(Width, Height, Arw6Encoder.Strip((0, 0, Width, Height, Arw6Encoder.Tile(new Arw6Bands(quantised, residual), shift, camera))));
        byte[] other = Arw6Encoder.File(Width, Height, Arw6Encoder.Strip(
            (0, 0, Width, Height, Arw6Encoder.Tile(new Arw6Bands(plain, Dequantised(residual, camera.Residual)), shift, Arw6Quantisers.None))));

        using Raster<Gray16> first = Raster.Load<Gray16>(one, Context, Strict);
        using Raster<Gray16> second = Raster.Load<Gray16>(other, Context, Strict);

        for (int y = 0; y < Height; y++)
        {
            Assert.True(first.Row(y).SequenceEqual(second.Row(y)), $"Row {y} differs.");
        }
    }

    [Fact]
    public void WithoutAWhiteLevelTagTheWhiteIsTheFullScale()
    {
        byte[] file = Arw6Encoder.File(Width, Height, Arw6Encoder.Strip((0, 0, Width, Height, Tile(Scene(Width, Height, 0).Planes, 0))), white: false);
        using Raster<Gray16> mosaic = Raster.Load<Gray16>(file, Context, Mosaic);
        Assert.Equal(32766, ((RawDetails)mosaic.Metadata.FormatDetails!).WhiteLevels[0]);
    }

    [Fact]
    public void TheTwelveBitModeIsNotSupportedButProbes()
    {
        byte[] file = Arw6Encoder.File(Width, Height, Arw6Encoder.Strip((0, 0, Width, Height, Tile(Scene(Width, Height, 0).Planes, 0))), bits: 12);

        Assert.Equal((Width - 32, Height - 16), (Raster.Probe(file, Context).Width, Raster.Probe(file, Context).Height));
        NotSupportedException thrown = Assert.Throws<NotSupportedException>(() => Raster.Load<Gray16>(file, Context, Mosaic));
        Assert.Contains("12-bit", thrown.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADamagedTileReadsAsBlackAndTheOthersDecode()
    {
        (Arw6Plane[] planes, ushort[] samples) = Scene(Width, Height, 0);
        byte[] good = Tile(planes, 0), bad = [.. good];
        bad[10] ^= 1;
        byte[] file = Arw6Encoder.File(2 * Width, Height, Arw6Encoder.Strip((0, 0, Width, Height, good), (Width, 0, Width, Height, bad)));

        using Raster<Gray16> mosaic = Raster.Load<Gray16>(file, Context, new RawReaderOptions { Output = RawOutput.Mosaic, Recovery = RecoveryMode.Lenient });

        Assert.Equal(samples[0], mosaic.Row(0)[0].L);
        Assert.Equal(0, mosaic.Row(0)[Width].L);
        Assert.Contains(mosaic.Metadata.Warnings, w => w.Id.EndsWith("DataDamaged", StringComparison.Ordinal));
        Assert.Throws<CorruptDataException>(() => Raster.Load<Gray16>(file, Context, Strict));
    }

    [Theory]
    [InlineData(8, 0u)]
    [InlineData(8, 17u)]
    [InlineData(8 + 16, 250u)]
    [InlineData(8 + 8, 2u)]
    public void ADamagedTileTableIsRejected(int at, uint value)
    {
        // The offset, the tile count, the width and the column of the first tile.
        byte[] strip = Arw6Encoder.Strip((0, 0, Width, Height, Tile(Scene(Width, Height, 0).Planes, 0)));
        BinaryPrimitives.WriteUInt32LittleEndian(strip.AsSpan(at == 8 && value == 17 ? 0 : at), value);

        Assert.Throws<CorruptDataException>(() => Raster.Load<Gray16>(Arw6Encoder.File(Width, Height, strip), Context, Mosaic));
    }

    [Fact]
    public void RandomDamageNeverThrowsAnythingElse()
    {
        byte[] strip = Arw6Encoder.Strip((0, 0, Width, Height, Tile(Scene(Width, Height, 0).Planes, 0)));
        Random random = new(766);
        for (int trial = 0; trial < 400; trial++)
        {
            byte[] damaged = trial % 4 == 0 ? strip[..random.Next(1, strip.Length)] : [.. strip];
            for (int i = random.Next(1, 5); i > 0 && trial % 4 != 0; i--)
            {
                // Mostly the headers and indexes, where a change moves the decoder.
                damaged[random.Next(trial % 2 == 0 ? 2048 : damaged.Length)] ^= (byte)(1 << random.Next(8));
            }

            try
            {
                using Raster<Gray16> mosaic = Raster.Load<Gray16>(Arw6Encoder.File(Width, Height, damaged), Context, Mosaic);
            }
            catch (CorruptDataException)
            {
            }
        }
    }

    private static byte[] Tile(Arw6Plane[] planes, int shift) => Arw6Encoder.Tile(
        new Arw6Bands([.. planes.Take(3).Select(p => Arw6Encoder.Forward(p, shift))], planes[3]), shift, Arw6Quantisers.None);

    /// <summary>A tile's four planes of smooth values and noise, and the mosaic they make.</summary>
    private static (Arw6Plane[] Planes, ushort[] Mosaic) Scene(int width, int height, int shift, int seed = 1)
    {
        int w = width / 2, h = height / 2;
        Random random = new(seed + (100 * shift));
        Arw6Plane Make(int from, int slope, int noise) => new(w, h, [.. Enumerable.Range(0, w * h).Select(i => from + (slope * ((i % w) + (i / w))) + random.Next(-noise, noise + 1))]);
        Arw6Plane mean = Make(600, 16, 60), c1 = Make(-150, 1, 30), c2 = Make(100, -1, 30), residual = Make(0, 0, 25);
        ushort[] mosaic = new ushort[width * height];
        int[] Green(int j) => [.. Enumerable.Range(0, w).Select(x => mean.Values[(j * w) + x] - ((
            residual.Values[(Math.Max(j - 1, 0) * w) + x] + residual.Values[(Math.Max(j - 1, 0) * w) + Math.Min(x + 1, w - 1)]
            + residual.Values[(j * w) + x] + residual.Values[(j * w) + Math.Min(x + 1, w - 1)] + 4) >> 3))];
        for (int j = 0; j < h; j++)
        {
            int[] first = Green(j), next = Green(Math.Min(j + 1, h - 1));
            for (int x = 0; x < w; x++)
            {
                int left = Math.Max(x - 1, 0);
                int second = ((first[left] + first[x] + next[left] + next[x]) >> 2) + residual.Values[(j * w) + x];
                int green = (Math.Clamp(first[x], 0, 4095) + Math.Clamp(second, 0, 4095)) >> 1;
                mosaic[(2 * j * width) + (2 * x)] = SonyArw6.Curve((2 * c1.Values[(j * w) + x]) + green);
                mosaic[(2 * j * width) + (2 * x) + 1] = SonyArw6.Curve(first[x]);
                mosaic[(((2 * j) + 1) * width) + (2 * x)] = SonyArw6.Curve(second);
                mosaic[(((2 * j) + 1) * width) + (2 * x) + 1] = SonyArw6.Curve((2 * c2.Values[(j * w) + x]) + green);
            }
        }

        return ([mean, c1, c2, residual], mosaic);
    }

    private static void AssertMosaic(ushort[] expected, Raster<Gray16> mosaic)
    {
        for (int y = 0; y < mosaic.Height; y++)
        {
            for (int x = 0; x < mosaic.Width; x++)
            {
                int want = expected[(y * mosaic.Width) + x], got = mosaic.Row(y)[x].L;
                Assert.True(want == got, $"({x}, {y}): expected {want}, got {got}.");
            }
        }
    }
}
