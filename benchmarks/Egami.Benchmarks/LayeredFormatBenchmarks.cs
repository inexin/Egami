using System.IO.Compression;
using System.Text;

using BenchmarkDotNet.Attributes;

using Egami.Formats.Extended;
using Egami.Formats.Extended.Layers;
using Egami.Formats.Png;
using Egami.Pixels;

namespace Egami.Benchmarks;

/// <summary>
/// Flattening a layered file, one thread: three 2000 × 1500 OpenRaster layers (Normal, Multiply and a pass-through group with
/// Overlay), probed, read and flattened. The file is made in memory from fixed formulas.
/// </summary>
[MemoryDiagnoser]
public class LayeredFormatBenchmarks
{
    private readonly EgamiContext _context = EgamiContext.Default.WithExtendedFormats() with { MaxParallelism = 1 };
    private byte[] _file = [];

    [GlobalSetup]
    public void Setup()
    {
        using Raster<Rgba8> picture = Raster.Create<Rgba8>(2000, 1500, _context);
        for (int y = 0; y < picture.Height; y++)
        {
            Span<Rgba8> row = picture.Row(y);
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = new Rgba8((byte)x, (byte)(y >> 3), (byte)((x / 64) * 32), (byte)(y % 200));
            }
        }

        using MemoryStream png = new();
        picture.Save(png, PngFormat.Info);
        using MemoryStream file = new();
        using (ZipArchive zip = new(file, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "mimetype", "image/openraster"u8.ToArray(), CompressionLevel.NoCompression);
            Add(zip, "stack.xml", Encoding.UTF8.GetBytes("""
                <image w="2000" h="1500"><stack>
                  <stack isolation="auto" opacity="0.5"><layer src="a.png" composite-op="svg:overlay"/></stack>
                  <layer src="a.png" composite-op="svg:multiply" x="100" y="100"/>
                  <layer src="a.png"/>
                </stack></image>
                """), CompressionLevel.Fastest);
            Add(zip, "a.png", png.ToArray(), CompressionLevel.NoCompression);
        }

        _file = file.ToArray();

        static void Add(ZipArchive zip, string name, byte[] data, CompressionLevel level)
        {
            using Stream stream = zip.CreateEntry(name, level).Open();
            stream.Write(data);
        }
    }

    [Benchmark]
    public int? Probe() => Raster.Probe(new MemoryStream(_file), _context).LayerCount;

    [Benchmark]
    public int ReadAndFlatten()
    {
        using LayeredDocument document = LayeredImage.ReadLayers(new MemoryStream(_file), null, _context);
        using Raster flat = document.Flatten();
        return flat.Width;
    }
}
