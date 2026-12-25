

using Egami.Drawing.Tests.Geometry;
using Egami.Drawing.Tracing;
using Egami.Pixels;

namespace Egami.Drawing.Tests.Tracing;

/// <summary>Hard-edged shapes, flat colored ink, two-pixel diagonals and large solid areas.</summary>
public class TraceShapeTests
{
    [Theory]
    [InlineData(255, 0, 0)]
    [InlineData(0, 255, 0)]
    [InlineData(0, 0, 255)]
    [InlineData(29, 29, 29)]
    [InlineData(58, 58, 58)]
    [InlineData(61, 61, 61)]
    public void FlatColoredInkIsInkAtTheAutomaticThreshold(int r, int g, int b)
    {
        using Raster<Rgba8> raster = Raster.Create(40, 40, Rgba8.White);
        Fill(raster, 10, 10, 20, 20, new Rgba8((byte)r, (byte)g, (byte)b, (byte)255));
        TracedShape shape = Assert.Single(raster.Trace(TraceOptions.BlackAndWhite).Shapes);
        Assert.Equal(new RectF(10, 10, 20, 20), shape.Path.Bounds);

        // Pixel types read through a 16-bit copy find the level the same way.
        using Raster<Rgba16> wide = raster.As<Rgba16>();
        using Raster<RgbaF32> floats = raster.As<RgbaF32>();
        Assert.Single(wide.Trace(TraceOptions.BlackAndWhite).Shapes);
        Assert.Single(floats.Trace(TraceOptions.BlackAndWhite).Shapes);
    }

    [Fact]
    public void AnLShapeKeepsItsCorners()
    {
        using Raster<Rgba8> raster = Raster.Create(60, 60, Rgba8.White);
        Fill(raster, 10, 10, 20, 40, Rgba8.Black);
        Fill(raster, 10, 30, 40, 20, Rgba8.Black);
        AssertArea(raster, 1200);
    }

    [Fact]
    public void APlusShapeKeepsItsCorners()
    {
        using Raster<Rgba8> raster = Raster.Create(80, 80, Rgba8.White);
        Fill(raster, 30, 10, 20, 60, Rgba8.Black);
        Fill(raster, 10, 30, 60, 20, Rgba8.Black);
        AssertArea(raster, 2000);
    }

    [Fact]
    public void AFlightOfLargeStepsKeepsItsSteps()
    {
        using Raster<Rgba8> raster = Raster.Create(90, 90, Rgba8.White);
        Fill(raster, 10, 50, 60, 20, Rgba8.Black);
        Fill(raster, 30, 30, 40, 20, Rgba8.Black);
        Fill(raster, 50, 10, 20, 20, Rgba8.Black);
        AssertArea(raster, 2400);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void AnEvenWidthDiagonalKeepsItsLength(int thickness)
    {
        using Raster<Rgba8> raster = Raster.Create(100, 100, Rgba8.White);
        for (int i = 0; i < 80; i++)
        {
            Fill(raster, 10 + i, 10 + i, thickness, 1, Rgba8.Black);
        }

        TracedShape stroke = Assert.Single(raster.Trace(CenterlineTraceTests.Centerline).Shapes);
        Assert.InRange(stroke.Path.Bounds.Width, 74, 86);
        Assert.InRange(stroke.Path.Bounds.Height, 74, 84);
    }

    [Fact]
    [Trait("Category", "Timing")]
    public void ALargeSolidAreaThinsInTimeProportionalToIt()
    {
        const int Side = 1200;
        byte[] ink = new byte[Side * Side];
        ink.AsSpan().Fill(1);
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        byte[] skeleton = Thinning.Skeleton(ink, Side, Side, limit.Token);
        Assert.Contains((byte)1, skeleton);
    }

    [Fact]
    public void ThinningLooksOnlyWhereSomethingChangedAndFindsTheSameSkeleton()
    {
        var random = new Random(11);
        for (int trial = 0; trial < 300; trial++)
        {
            // Random thick bars, diagonals and holes.
            int width = random.Next(8, 48), height = random.Next(8, 48);
            byte[] ink = new byte[width * height];
            for (int shape = random.Next(2, 9); shape > 0; shape--)
            {
                int x = random.Next(width), y = random.Next(height), w = random.Next(1, 16), h = random.Next(1, 16), slant = random.Next(-1, 2);
                byte value = random.Next(5) == 0 ? (byte)0 : (byte)1;
                for (int row = 0; row < h && y + row < height; row++)
                {
                    int left = Math.Clamp(x + (slant * row), 0, width);
                    ink.AsSpan(((y + row) * width) + left, Math.Min(w, width - left)).Fill(value);
                }
            }

            Assert.Equal(EveryPixelEveryTime(ink, width, height), Thinning.Skeleton(ink, width, height, TestContext.Current.CancellationToken));
        }
    }

    /// <summary>Thinning with every ink pixel tested in every sub-iteration.</summary>
    private static byte[] EveryPixelEveryTime(byte[] ink, int width, int height)
    {
        byte[] map = [.. ink];
        bool At(int x, int y) => (uint)x < (uint)width && (uint)y < (uint)height && map[(y * width) + x] != 0;
        int Around(int x, int y) => Enumerable.Range(0, 8).Sum(k => At(x + Thinning.Dx[k], y + Thinning.Dy[k]) ? 1 << k : 0);
        bool Has(int p, int k) => (p & (1 << (k & 7))) != 0;
        for (int pass = 0, idle = 0; idle < 2; pass++)
        {
            List<int> marked = [];
            for (int i = 0; i < map.Length; i++)
            {
                int x = i % width, y = i / width, p = Around(x, y), b = int.PopCount(p);
                if (map[i] == 0 || b < 2 || b > 6 || Enumerable.Range(0, 8).Count(k => !Has(p, k) && Has(p, k + 1)) != 1)
                {
                    continue;
                }

                bool north = Has(p, 0), east = Has(p, 2), south = Has(p, 4), west = Has(p, 6);
                if ((pass & 1) == 0 ? (north && east && south) || (east && south && west) : (north && east && west) || (north && south && west))
                {
                    continue;
                }

                // The end of a diagonal two pixels wide stays.
                int[] set = [.. Enumerable.Range(0, 8).Where(k => Has(p, k))];
                if (set.Length == 2 && set[1] - set[0] is 1 or 7)
                {
                    int side = set[0] % 2 == 0 ? set[0] : set[1], corner = set[0] + set[1] - side;
                    int sx = Thinning.Dx[side], sy = Thinning.Dy[side], cx = Thinning.Dx[corner], cy = Thinning.Dy[corner];
                    if (At(x + sx + cx, y + sy + cy) && At(x + (2 * cx), y + (2 * cy)) && !At(x + (2 * sx), y + (2 * sy)))
                    {
                        continue;
                    }
                }

                marked.Add(i);
            }

            marked.ForEach(i => map[i] = 0);
            idle = marked.Count == 0 ? idle + 1 : 0;
        }

        // The staircase corners, one by one.
        for (int i = 0; i < map.Length; i++)
        {
            int p = map[i] == 0 ? 0 : Around(i % width, i / width);
            bool Corner(int first, int second, int opposite) => Has(p, first) && Has(p, second) && (p & opposite) == 0;
            if (Corner(0, 2, 0b0111_0000) || Corner(2, 4, 0b1100_0001) || Corner(4, 6, 0b0000_0111) || Corner(6, 0, 0b0001_1100))
            {
                map[i] = 0;
            }
        }

        return map;
    }

    private static void AssertArea(Raster<Rgba8> raster, double area)
    {
        TracedShape shape = Assert.Single(raster.Trace(TraceOptions.BlackAndWhite with { IgnoreWhite = true }).Shapes);
        Assert.Equal(area, PathEffectTests.Area(shape.Path), 8.0);
    }

    private static void Fill(Raster<Rgba8> raster, int x, int y, int width, int height, Rgba8 color)
    {
        for (int row = y; row < y + height; row++)
        {
            raster.Row(row).Slice(x, width).Fill(color);
        }
    }
}
