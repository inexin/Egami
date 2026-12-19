using Egami.Formats.Extended.Sixel;
using Egami.Pixels;

namespace Egami.Formats.Extended.Tests.Sixel;

/// <summary>
/// Allocation budgets for a 1920 × 1080 picture, one thread. The band buffers come from the shared pool, so a second decode
/// allocates little beside the raster and a second encode little beside the index plane and the quantizer.
/// </summary>
public sealed class SixelAllocationTests
{
    [Fact]
    [Trait("Category", "Allocation")]
    public void StaysWithinBudget()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("EGAMI_ALLOCATION_TESTS") == "1", "Allocation budgets run on demand: set EGAMI_ALLOCATION_TESTS=1.");
        EgamiContext context = EgamiContext.Default.WithSixel() with { MaxParallelism = 1 };
        using Raster<Rgb8> picture = Raster.Create<Rgb8>(1920, 1080, context);
        for (int y = 0; y < picture.Height; y++)
        {
            Span<Rgb8> row = picture.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                // Gradients with flat bands, so there are runs and dithered noise.
                row[x] = (x / 64 % 4) == 0 ? new Rgb8(200, 200, 200) : new Rgb8((byte)x, (byte)(y >> 2), (byte)(x ^ y));
            }
        }

        using MemoryStream output = new(8 << 20);
        picture.Save(output, SixelFormat.Info);
        byte[] file = output.ToArray();

        long encode = Fewest(() =>
        {
            output.SetLength(0);
            picture.Save(output, SixelFormat.Info);
        });
        long decode = Fewest(() => Raster.Load(file, context).Dispose());
        TestContext.Current.TestOutputHelper?.WriteLine($"encode {encode:N0} B, decode {decode:N0} B, file {file.Length:N0} B");

        Assert.True(encode < 1024 * 1024, $"Encode: {encode:N0} B");
        Assert.True(decode < 1024 * 1024, $"Decode: {decode:N0} B");
    }

    private static long Fewest(Action action)
    {
        long fewest = long.MaxValue;
        for (int i = 0; i < 4; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return fewest;
    }
}
