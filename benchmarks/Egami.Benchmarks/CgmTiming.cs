using Egami.Fonts;
using Egami.Metafiles;
using Egami.Metafiles.Tests;
using Egami.Pixels;

namespace Egami.Benchmarks;

/// <summary>
/// The CGM scenarios of --time-image (roadmap 2.3.9): load and rasterize of a large drawing built here (binary CGM), and of
/// every *.cgm put in .cache/cgm-bench/, such as files of the WebCGM test suite. Counted with
/// <c>python tools/video/count-instructions.py --mode time-image --full-opts cgm-load-large</c>.
/// </summary>
internal static class CgmTiming
{
    internal static void Add(Dictionary<string, Func<EgamiContext, Action>> scenarios)
    {
        Add(scenarios, "large", Large);
        if (Root() is { } root && Directory.Exists(Path.Combine(root, ".cache", "cgm-bench")))
        {
            foreach (string path in Directory.EnumerateFiles(Path.Combine(root, ".cache", "cgm-bench"), "*.cgm").Order(StringComparer.Ordinal))
            {
                Add(scenarios, Path.GetFileNameWithoutExtension(path), () => File.ReadAllBytes(path));
            }
        }
    }

    private static void Add(Dictionary<string, Func<EgamiContext, Action>> scenarios, string name, Func<byte[]> read)
    {
        scenarios[$"cgm-load-{name}"] = context =>
        {
            byte[] file = read();
            MetafileLoadOptions options = new() { Context = context };
            return () => Metafile.Load(file, options);
        };
        scenarios[$"cgm-draw-{name}"] = context =>
        {
            Metafile metafile = Metafile.Load(read(), new MetafileLoadOptions { Context = context });
            FontCollection fonts = new();
            fonts.Add(Typeface.FromFile(Path.Combine(Root() ?? ".", "tests", "fonts", "NotoSans-Regular.ttf")));
            MetafileRenderOptions options = new() { Context = context, Fonts = fonts, Background = new RgbaF32(1, 1, 1, 1) };
            return () => metafile.Rasterize<Rgba8>(options).Dispose();
        };
    }

    /// <summary>50 000 elements: polylines, filled polygons and circles of seeded random places and colours.</summary>
    private static byte[] Large()
    {
        const int Side = 2000;
        Random random = new(1);
        CgmBytes file = new CgmBytes().Begin().BeginPicture(Side);
        for (int i = 0; i < 10_000; i++)
        {
            int x = random.Next(Side - 100);
            int y = random.Next(Side - 100);

            // LINE COLOUR, POLYLINE, INTERIOR STYLE solid, FILL COLOUR, POLYGON, CIRCLE.
            file.Rgb(random.Next(256), random.Next(256), random.Next(256)).Command(5, 4);
            for (int point = 0; point < 10; point++)
            {
                file.P(x + random.Next(100), y + random.Next(100));
            }

            file.Command(4, 1).E(1).Command(5, 22).Rgb(random.Next(256), random.Next(256), random.Next(256)).Command(5, 23);
            file.P(x, y).P(x + 40, y + 5).P(x + 30, y + 45).P(x + 5, y + 35).Command(4, 7);
            file.P(x + 60, y + 60).V(20).Command(4, 12);
        }

        return file.EndPicture().End();
    }

    private static string? Root()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "Egami.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        return directory;
    }
}
