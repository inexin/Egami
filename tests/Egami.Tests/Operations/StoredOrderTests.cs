using Egami.Colors;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Tests.Operations;

/// <summary>Operations that take a color give the same picture whether it is stored red first or blue first.</summary>
public class StoredOrderTests
{
    private static readonly Rgba8 Red = new(255, 0, 0, 255);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> Operations =>
        ["flatten", "flatten-linear", "arithmetic", "blend-linear", "luminosity-linear", "draw-linear", "vignette", "drop-shadow", "kuwahara", "lighting"];

    private static void Run(string name, RasterOps ops, Raster<Rgba8> overlay)
    {
        _ = name switch
        {
            "flatten" => ops.Flatten(Red),
            "flatten-linear" => ops.Flatten(Red, ColorSpace.Linear),
            "arithmetic" => ops.DrawArithmetic(overlay, new Point(3, 3), 0, 1, 0.25f, 0),
            "blend-linear" => ops.BlendColor(Red, BlendMode.SourceOver, 0.5f, ColorSpace.Linear),
            "luminosity-linear" => ops.BlendColor(Red, BlendMode.Luminosity, 1, ColorSpace.Linear),
            "draw-linear" => ops.DrawImage(overlay, new Point(3, 3), BlendMode.SourceOver, 0.75f, ColorSpace.Linear),
            "vignette" => ops.Vignette(0.3f, 0.2f, Red),
            "drop-shadow" => ops.DropShadow(3, 3, 1, Red),
            "kuwahara" => ops.Kuwahara(3),
            _ => ops.Lighting(new DistantLight(30, 45) { Color = Red }, LightingModel.Diffuse()),
        };
    }

    // Opaque noise in the middle of a clear picture, so every operation here has something to work on.
    private static Raster<Rgba8> Source()
    {
        Raster<Rgba8> source = Raster.Create<Rgba8>(24, 24);
        Random random = new(7);
        for (int y = 4; y < 20; y++)
        {
            for (int x = 4; x < 20; x++)
            {
                source.Row(y)[x] = new Rgba8((byte)random.Next(256), (byte)random.Next(64), (byte)random.Next(128, 256), 255);
            }
        }

        return source;
    }

    [Theory]
    [MemberData(nameof(Operations))]
    public void StraightAlpha(string operation) => Compare<Rgba8, Bgra8>(operation);

    [Theory]
    [MemberData(nameof(Operations))]
    public void PremultipliedAlpha(string operation) => Compare<PremulRgba8, PremulBgra8>(operation);

    private static void Compare<TRed, TBlue>(string operation)
        where TRed : unmanaged, IPixelType<TRed>
        where TBlue : unmanaged, IPixelType<TBlue>
    {
        using Raster<Rgba8> source = Source();
        using Raster<Rgba8> overlay = Raster.Create(8, 8, new Rgba8(200, 80, 20, 255));
        using Raster<TRed> redFirst = source.As<TRed>();
        using Raster<TBlue> blueFirst = source.As<TBlue>();
        redFirst.Apply(o => Run(operation, o, overlay), Ct);
        blueFirst.Apply(o => Run(operation, o, overlay), Ct);
        using Raster<Rgba8> expected = redFirst.As<Rgba8>();
        using Raster<Rgba8> actual = blueFirst.As<Rgba8>();
        for (int y = 0; y < expected.Height; y++)
        {
            for (int x = 0; x < expected.Width; x++)
            {
                Rgba8 e = expected.Row(y)[x], a = actual.Row(y)[x];
                int off = Math.Max(Math.Max(Math.Abs(e.R - a.R), Math.Abs(e.G - a.G)), Math.Max(Math.Abs(e.B - a.B), Math.Abs(e.A - a.A)));
                Assert.True(off <= 2, $"{operation} at ({x}, {y}): {a}, expected {e}");
            }
        }
    }

    [Fact]
    public void FloodFillOfAFlatPictureNeedsNoStackToSpeakOf()
    {
        EgamiContext one = EgamiContext.Default with { MaxParallelism = 1 };
        using Raster<Gray8> flat = Raster.Create(1000, 1000, new Gray8(10), one);
        flat.Apply(o => o.FloodFill(new Point(0, 0), Red), Ct);
        flat.Apply(o => o.FloodFill(new Point(0, 0), new Rgba8(10, 10, 10, 255)), Ct);
        long before = GC.GetAllocatedBytesForCurrentThread();
        flat.Apply(o => o.FloodFill(new Point(500, 500), Red), Ct);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 2 << 20, $"{allocated} bytes");
        Assert.Equal(flat.Row(0)[0], flat.Row(999)[999]);
    }
}
