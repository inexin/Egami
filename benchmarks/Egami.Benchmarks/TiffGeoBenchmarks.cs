using System.Text;

using BenchmarkDotNet.Attributes;

using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Benchmarks;

/// <summary>
/// Probe and Load of a 512 × 512 gray TIFF with and without GeoTIFF tags (GeoTIFF stage A): tie point, pixel scale, a GeoKey
/// directory of five keys with an ASCII citation, GDAL_NODATA and GDAL_METADATA; and a crop then resize of the loaded raster,
/// which moves the reference (stage B); and the latitude and longitude of the four corners, as <c>egami info</c> shows them (stage D). The files are made from raw tags, so the benchmark runs the same on a build without
/// GeoTIFF support.
/// </summary>
[MemoryDiagnoser]
public class TiffGeoBenchmarks
{
    private byte[] _file = [];
    private Raster _loaded = null!;

    [Params(false, true)]
    public bool Geo { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        using Raster<Gray8> raster = Raster.Create<Gray8>(512, 512);
        raster.Metadata.FormatDetails = new TiffDetails();
        if (Geo)
        {
            IList<TiffTag> tags = ((TiffDetails)raster.Metadata.FormatDetails).OtherTags;
            tags.Add(Doubles(33550, 30, 30, 0));
            tags.Add(Doubles(33922, 0, 0, 0, 500000, 6600000, 0));
            ushort[] keys = [1, 1, 0, 5, 1024, 0, 1, 1, 1025, 0, 1, 1, 1026, 34737, 22, 0, 3072, 0, 1, 32633, 3076, 0, 1, 9001];
            tags.Add(new TiffTag(34735, ExifType.Short, keys.Length, keys.SelectMany(BitConverter.GetBytes).ToArray()));
            tags.Add(Ascii(34737, "WGS 84 / UTM zone 33N|"));
            tags.Add(Ascii(42112, "<GDALMetadata>\n  <Item name=\"STATISTICS_MEAN\" sample=\"0\">12.5</Item>\n</GDALMetadata>\n"));
            tags.Add(Ascii(42113, "-9999"));
        }

        using MemoryStream file = new();
        raster.Save(file, TiffFormat.Info);
        _file = file.ToArray();
        _loaded = Raster.Load(_file);
    }

    [GlobalCleanup]
    public void Cleanup() => _loaded.Dispose();

    [Benchmark]
    public int Probe() => Raster.Probe(_file).Width;

    [Benchmark]
    public int Load()
    {
        using Raster raster = Raster.Load(_file);
        return raster.Width;
    }

    [Benchmark]
    public double CornersLatLong()
    {
        GeoReference? geo = _loaded.Metadata.GeoReference;
        double sum = 0;
        if (geo is not null)
        {
            foreach ((double x, double y) in (ReadOnlySpan<(double, double)>)[(0, 0), (512, 0), (0, 512), (512, 512)])
            {
                sum += geo.ToLatLong(geo.PixelToModel(x, y)!.Value)!.Value.Latitude;
            }
        }

        return sum;
    }

    [Benchmark]
    public int CropResize()
    {
        using Raster derived = _loaded.Derive(x => x.Crop(64, 32, 384, 384).Resize(192, 192));
        return derived.Width;
    }

    [Benchmark]
    public int FlipRotate()
    {
        using Raster derived = _loaded.Derive(x => x.FlipHorizontal().Rotate(90));
        return derived.Width;
    }

    private static TiffTag Doubles(int id, params double[] values) =>
        new(id, ExifType.Double, values.Length, values.SelectMany(BitConverter.GetBytes).ToArray());

    private static TiffTag Ascii(int id, string text) => new(id, ExifType.Ascii, text.Length + 1, Encoding.ASCII.GetBytes(text + "\0"));
}
