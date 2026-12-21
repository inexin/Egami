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
        Allocated(data, out _); // warm up: JIT and static tables
        long used = Allocated(data, out int canvas);
        Assert.InRange(used, 1, (long)times * canvas);
    }

    [Fact]
    public void RepeatedLoadsAllocateTheSame()
    {
        byte[] data = File.ReadAllBytes(Golden("shapes.pict"));
        Allocated(data, out _);
        long first = Allocated(data, out _);
        long second = Allocated(data, out _);
        Assert.Equal(first, second);
    }
}
