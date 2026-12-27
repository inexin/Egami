using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Pict;

/// <summary>A picture's decode allocates per picture, in proportion to its canvas, never per pixel drawn or per drawing command.</summary>
public class PictAllocationTests
{
    private static readonly EgamiContext Context = EgamiContext.Default.WithPict();

    private static string Golden(string name) => Path.Combine(AppContext.BaseDirectory, "images", "pict", "golden", name);

    private static long Allocated(byte[] data, out int canvasBytes)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        using Raster<Rgba8> raster = Raster.Load<Rgba8>(data, Context);
        long used = GC.GetAllocatedBytesForCurrentThread() - before;
        canvasBytes = raster.Width * raster.Height * 4;
        return used;
    }

    [Theory]
    [InlineData("shapes.pict", 5)]
    [InlineData("modes.pict", 3)]
    [InlineData("copybitsColor.pict", 4)]
    [InlineData("text.pict", 3)]
    [InlineData("lines.pict", 12)]
    public void LoadAllocatesALowMultipleOfTheCanvas(string name, int times)
    {
        byte[] data = File.ReadAllBytes(Golden(name));
        Allocated(data, out int canvas); // warm up: JIT and static tables
        long used = Cheapest(data);
        Assert.InRange(used, 1, (long)times * canvas);
    }

    // One load can allocate more than the next for reasons of the process's: the shared array pool drops its buffers at a
    // full collection, and the runtime recompiles methods, which then allocate less, while other tests run. So loads are
    // measured by the cheapest of a few, and compared set by set until two agree; loads that keep growing never do.
    [Fact]
    public void RepeatedLoadsAllocateTheSame()
    {
        byte[] data = File.ReadAllBytes(Golden("shapes.pict"));
        Allocated(data, out _);
        long previous = Cheapest(data);
        for (int set = 0; set < 20; set++)
        {
            long next = Cheapest(data);
            if (next == previous)
            {
                return;
            }

            previous = next;
        }

        Assert.Fail($"No two sets of loads allocated the same; the last one {previous} bytes.");
    }

    private static long Cheapest(byte[] data)
    {
        long least = long.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            least = Math.Min(least, Allocated(data, out _));
        }

        return least;
    }
}
