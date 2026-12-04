using Egami.Formats;
using Egami.Formats.Png;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Tests.Formats.Tiff;

/// <summary>
/// GeoTIFF stage C: pixel and model coordinates, latitude and longitude for the built-in systems (Karney 2011's transverse
/// Mercator, Snyder's Mercator), and world files.
/// </summary>
public class GeoCoordinateTests
{
    private const double Wgs84F = 1 / 298.257223563;

    private static GeoReference Utm(int code, GeoTransform? transform = null) =>
        GeoReference.FromTransform(transform ?? new GeoTransform(500000, 6600000, 30, -30), GeoCrs.Projected(code));

    [Fact]
    public void PixelCoordinatesCountFromTheImageCorner()
    {
        GeoReference area = Utm(32633);
        Assert.Equal(new GeoPoint(500000, 6600000), area.PixelToModel(0, 0));
        Assert.Equal(new GeoPoint(500015, 6599985), area.PixelToModel(0.5, 0.5));
        Assert.Equal(new GeoPoint(2.5, 1.5), area.ModelToPixel(500075, 6599955));

        // PixelIsPoint: the transform's origin is the first pixel's centre, which is pixel position (0.5, 0.5).
        GeoReference point = Utm(32633);
        point.RasterSpace = GeoRasterSpace.PixelIsPoint;
        Assert.Equal(new GeoPoint(500000, 6600000), point.PixelToModel(0.5, 0.5));
        Assert.Equal(new GeoPoint(499985, 6600015), point.PixelToModel(0, 0));
        Assert.Equal(new GeoPoint(0.5, 0.5), point.ModelToPixel(500000, 6600000));
    }

    [Fact]
    public void RotatedTransformsInvert()
    {
        GeoTransform t = new(431250.5, 7012345.25, 25.5, -24.75, 7.25, -6.5);
        GeoReference geo = Utm(32633, t);
        foreach ((double x, double y) in ((double, double)[])[(0, 0), (3.25, 7.5), (-10, 1000)])
        {
            GeoPoint model = geo.PixelToModel(x, y)!.Value;
            GeoPoint back = geo.ModelToPixel(model.X, model.Y)!.Value;
            Assert.Equal(x, back.X, 1e-9);
            Assert.Equal(y, back.Y, 1e-9);
        }

        GeoTransform inverse = t.Invert()!.Value;
        GeoPoint p = inverse.Apply(t.Apply(4, 9).X, t.Apply(4, 9).Y);
        Assert.Equal(4, p.X, 1e-9);
        Assert.Equal(9, p.Y, 1e-9);
        Assert.Null(new GeoTransform(0, 0, 1, 4, 2, 2).Invert());
        Assert.Null(Utm(32633, new GeoTransform(0, 0, 0, 0)).ModelToPixel(1, 1));
        GeoBounds bounds = geo.ModelBounds(20, 10)!.Value;
        GeoPoint[] corners = [t.Apply(0, 0), t.Apply(20, 0), t.Apply(0, 10), t.Apply(20, 10)];
        Assert.Equal(new GeoBounds(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y)), bounds);
    }

    [Fact]
    public void BoundsHoldTheFourCorners()
    {
        Assert.Equal(new GeoBounds(500000, 6600000 - (30 * 6), 500000 + (30 * 8), 6600000), Utm(32633).ModelBounds(8, 6));
        Assert.Null(new GeoReference().ModelBounds(8, 6));
    }

    [Fact]
    public void GroundControlPointsAreFitted()
    {
        GeoReference exact = new();
        foreach ((double i, double j) in ((double, double)[])[(0, 0), (10, 0), (0, 5)])
        {
            exact.TiePoints.Add(new GeoTiePoint(i, j, 0, 1000 + (2 * i) + (0.5 * j), 2000 - (0.25 * i) - (3 * j), 0));
        }

        Assert.Equal(1000 + 7 + 1.25, exact.PixelToModel(3.5, 2.5)!.Value.X, 1e-9);
        Assert.Equal(2000 - 0.875 - 7.5, exact.PixelToModel(3.5, 2.5)!.Value.Y, 1e-9);

        // Four points that do not lie on one plane: the least-squares fit passes between them.
        GeoReference fitted = new();
        fitted.TiePoints.Add(new GeoTiePoint(0, 0, 0, 0, 0, 0));
        fitted.TiePoints.Add(new GeoTiePoint(1, 0, 0, 1, 0, 0));
        fitted.TiePoints.Add(new GeoTiePoint(0, 1, 0, 0, 1, 0));
        fitted.TiePoints.Add(new GeoTiePoint(1, 1, 0, 1.2, 1, 0));
        GeoPoint centre = fitted.PixelToModel(0.5, 0.5)!.Value;
        Assert.Equal(0.55, centre.X, 1e-12);
        Assert.Equal(0.5, centre.Y, 1e-12);

        GeoReference line = new();
        line.TiePoints.Add(new GeoTiePoint(0, 0, 0, 0, 0, 0));
        line.TiePoints.Add(new GeoTiePoint(1, 1, 0, 1, 1, 0));
        line.TiePoints.Add(new GeoTiePoint(2, 2, 0, 2, 2, 0));
        Assert.Null(line.PixelToModel(0, 0));
        line.TiePoints.RemoveAt(2);
        Assert.Null(line.ModelToPixel(0, 0));
    }

    [Theory]
    [InlineData(32633, true)]
    [InlineData(32601, true)]
    [InlineData(32760, true)]
    [InlineData(25832, true)]
    [InlineData(3857, true)]
    [InlineData(32661, false)]
    [InlineData(25839, false)]
    [InlineData(27700, false)]
    [InlineData(32767, false)]
    public void OnlyBuiltInSystemsConvert(int code, bool builtIn)
    {
        GeoReference geo = Utm(code);
        Assert.Equal(builtIn, geo.SupportsLatLong);
        Assert.Equal(builtIn, geo.ToLatLong(new GeoPoint(500000, 0)) is not null);
        Assert.Equal(builtIn, geo.FromLatLong(10, 10) is not null);
    }

    [Fact]
    public void UnitsOtherThanMetresAndDegreesAreNotBuiltIn()
    {
        GeoReference feet = Utm(32633);
        feet.Crs = feet.Crs with { LinearUnits = 9002 };
        Assert.False(feet.SupportsLatLong);
        GeoReference metres = Utm(32633);
        metres.Crs = metres.Crs with { LinearUnits = 9001 };
        Assert.True(metres.SupportsLatLong);
    }

    [Fact]
    public void Wgs84GeographicIsLongitudeAndLatitude()
    {
        GeoReference geo = GeoReference.FromTransform(new GeoTransform(10, 60, 0.001, -0.001), GeoCrs.Geographic(4326));
        Assert.True(geo.SupportsLatLong);
        Assert.Equal(new GeoLatLong(59.5, 10.25), geo.ToLatLong(new GeoPoint(10.25, 59.5)));
        Assert.Equal(new GeoPoint(10.25, 59.5), geo.FromLatLong(59.5, 10.25));
        Assert.False(GeoReference.FromTransform(new GeoTransform(0, 0, 1, -1), GeoCrs.Geographic(4258)).SupportsLatLong);
    }

    [Fact]
    public void UtmMatchesKnownValues()
    {
        // At the central meridian on the equator a point is at the false origin; the pole is k0 times WGS 84's quarter meridian
        // (10,001,965.7293 m).
        GeoReference zone32 = Utm(32632);
        AssertPoint(new GeoPoint(500000, 0), zone32.FromLatLong(0, 9)!.Value, 1e-9);
        AssertPoint(new GeoPoint(500000, 0.9996 * 10001965.7293127), zone32.FromLatLong(90, 9)!.Value, 1e-3);
        AssertPoint(new GeoPoint(500000, 10000000), Utm(32732).FromLatLong(0, 9)!.Value, 1e-9);
        AssertPoint(new GeoPoint(500000, 10000000 - (0.9996 * 10001965.7293127)), Utm(32732).FromLatLong(-90, 9)!.Value, 1e-3);

        // Snyder, Map Projections: A Working Manual (USGS PP 1395), the transverse Mercator example on the Clarke 1866 ellipsoid:
        // 40°30′N 73°30′W with central meridian 75°W and k0 0.9996 is x = 127,106.5 m, y = 4,484,124.4 m, which Snyder's own
        // series gives to the decimetre.
        GeoProjection.TransverseMercator clarke = new(6378206.4, 1 - Math.Sqrt(1 - 0.00676866), 0.9996, -75, 0, 0);
        AssertPoint(new GeoPoint(127106.5, 4484124.4), clarke.Forward(40.5, -73.5), 0.1);
    }

    [Theory]
    [InlineData(32633, false)]
    [InlineData(32733, false)]
    [InlineData(25833, false)]
    [InlineData(32601, false)]
    [InlineData(32660, false)]
    [InlineData(32633, true)]
    public void UtmRoundTripsToAMicrometre(int code, bool wide)
    {
        GeoReference geo = Utm(code);
        bool south = code is >= 32701 and <= 32760;
        int zone = code % 100;
        double centre = (6 * zone) - 183;
        double reach = wide ? 15 : 3.5;
        double worst = 0;
        for (double lat = south ? -80 : 0; lat <= (south ? 0 : 84); lat += 2.75)
        {
            for (double dl = -reach; dl <= reach; dl += reach / 7)
            {
                GeoPoint model = geo.FromLatLong(lat, centre + dl)!.Value;
                GeoLatLong back = geo.ToLatLong(model)!.Value;
                double dLat = (back.Latitude - lat) * 111320;
                double dLon = Wrap(back.Longitude - (centre + dl)) * 111320 * Math.Cos(lat * Math.PI / 180);
                worst = Math.Max(worst, Math.Max(Math.Abs(dLat), Math.Abs(dLon)));
                GeoPoint again = geo.FromLatLong(back.Latitude, back.Longitude)!.Value;
                worst = Math.Max(worst, Math.Max(Math.Abs(again.X - model.X), Math.Abs(again.Y - model.Y)));
            }
        }

        Assert.True(worst < 1e-6, $"worst round trip {worst * 1e9:F3} nm");
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(45, 2)]
    [InlineData(60, -3)]
    [InlineData(-33, 3.4)]
    [InlineData(80, 1.5)]
    public void UtmIsConformal(double lat, double dl)
    {
        // A conformal map stretches equally in every direction: the scale along the meridian (per metre of meridian arc, M dφ)
        // equals the scale along the parallel (per metre of parallel, N cos φ dλ), and the two directions stay at right angles.
        // An error in Krüger's forward coefficients breaks this.
        GeoProjection.TransverseMercator tm = GeoProjection.Utm(Wgs84F, 31, south: lat < 0);
        double h = 1e-5;
        double phi = lat * Math.PI / 180;
        double e2 = Wgs84F * (2 - Wgs84F);
        double w = Math.Sqrt(1 - (e2 * Math.Sin(phi) * Math.Sin(phi)));
        double n = 6378137 / w, m = 6378137 * (1 - e2) / (w * w * w);
        GeoPoint north = Difference(tm.Forward(lat + h, 3 + dl), tm.Forward(lat - h, 3 + dl));
        GeoPoint east = Difference(tm.Forward(lat, 3 + dl + h), tm.Forward(lat, 3 + dl - h));
        double radians = 2 * h * Math.PI / 180;
        double kNorth = Math.Sqrt((north.X * north.X) + (north.Y * north.Y)) / (m * radians);
        double kEast = Math.Sqrt((east.X * east.X) + (east.Y * east.Y)) / (n * Math.Cos(phi) * radians);
        Assert.Equal(kNorth, kEast, 1e-8);
        Assert.Equal(0, ((north.X * east.X) + (north.Y * east.Y)) / (Math.Sqrt((north.X * north.X) + (north.Y * north.Y)) * Math.Sqrt((east.X * east.X) + (east.Y * east.Y))), 1e-8);

        // On the central meridian the scale is k0.
        if (dl == 0)
        {
            Assert.Equal(0.9996, kEast, 1e-8);
        }
    }

    [Fact]
    public void WebMercatorFollowsSnyder()
    {
        // Snyder's Mercator sphere example: 35°N, 105° east of the central meridian is x = 1.8325957 R, y = 0.6528366 R.
        GeoReference geo = Utm(3857);
        const double R = 6378137;
        AssertPoint(new GeoPoint(1.8325957 * R, 0.6528366 * R), geo.FromLatLong(35, 105)!.Value, 1e-7 * R);

        // The map is square: ±85.0511° is ±π R, and latitudes beyond are clamped there.
        AssertPoint(new GeoPoint(0, Math.PI * R), geo.FromLatLong(85.051128779806592, 0)!.Value, 1e-6);
        Assert.Equal(geo.FromLatLong(85.051128779806592, 10), geo.FromLatLong(89.9, 10));
        Assert.Equal(geo.FromLatLong(-85.051128779806592, 10), geo.FromLatLong(-90, 10));
        GeoLatLong corner = geo.ToLatLong(new GeoPoint(Math.PI * R, Math.PI * R))!.Value;
        Assert.Equal(85.051128779806592, corner.Latitude, 1e-12);
        Assert.Equal(180, corner.Longitude, 1e-12);
        GeoLatLong oslo = geo.ToLatLong(geo.FromLatLong(59.9139, 10.7522)!.Value)!.Value;
        Assert.Equal(59.9139, oslo.Latitude, 1e-12);
        Assert.Equal(10.7522, oslo.Longitude, 1e-12);
    }

    [Fact]
    public void LatitudesOutsideTheGlobeAreRejected()
    {
        GeoReference geo = Utm(32633);
        Assert.Throws<ArgumentOutOfRangeException>(() => geo.FromLatLong(90.5, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => geo.FromLatLong(double.NaN, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => geo.FromLatLong(0, double.PositiveInfinity));
    }

    [Fact]
    public void WorldFilesRoundTrip()
    {
        GeoTransform t = new(431250.5, 7012345.25, 25.5, -24.75, 7.25, -6.5);
        WorldFile world = WorldFile.FromGeoTransform(t);
        Assert.Equal(25.5, world.A);
        Assert.Equal(-6.5, world.D);
        Assert.Equal(7.25, world.B);
        Assert.Equal(-24.75, world.E);
        Assert.Equal(t.Apply(0.5, 0.5), new GeoPoint(world.C, world.F));
        AssertTransform(t, world.ToGeoTransform());
        Assert.Equal(world, WorldFile.Parse(world.ToString()));
        Assert.Equal("25.5\n-6.5\n7.25\n-24.75\n", world.ToString()[..22]);

        // A PixelIsPoint reference's origin is already the first pixel's centre.
        GeoReference point = Utm(32633);
        point.RasterSpace = GeoRasterSpace.PixelIsPoint;
        WorldFile fromPoint = WorldFile.FromGeoReference(point)!;
        Assert.Equal((500000.0, 6600000.0), (fromPoint.C, fromPoint.F));
        Assert.Equal(point.PixelToModel(3, 4), GeoReference.FromWorldFile(fromPoint).PixelToModel(3, 4));
        Assert.Null(WorldFile.FromGeoReference(new GeoReference()));
    }

    [Theory]
    [InlineData("1\n0\n0\n-1\n100\n200\n")]
    [InlineData("  1.0e0 \r\n0\r\n\r\n0\r\n-1\t\r\n100\r\n200")]
    [InlineData("﻿1\n0\n0\n-1\n100\n200\n\n\n")]
    public void WorldFilesTolerateSpacing(string text)
    {
        Assert.Equal(new WorldFile(1, 0, 0, -1, 100, 200), WorldFile.Parse(text));
    }

    [Theory]
    [InlineData("1\n0\n0\n-1\n100\n", "5 values")]
    [InlineData("1\n0\n0\n-1\n100\n200\n7\n", "more than six")]
    [InlineData("1\n0\n0\n-1\n100\nabc\n", "\"abc\"")]
    [InlineData("1\n0\n0\n-1\n1,5\n200\n", "\"1,5\"")]
    [InlineData("1\n0\n0\n-1\nNaN\n200\n", "not a finite number")]
    [InlineData("1\n0\n0\n-1\n1e999\n200\n", "not a finite number")]
    [InlineData("", "0 values")]
    public void DamagedWorldFilesAreRejected(string text, string problem)
    {
        CorruptDataException e = Assert.Throws<CorruptDataException>(() => WorldFile.Parse(text));
        Assert.Contains(problem, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WorldFilesRespectTheMetadataLimit()
    {
        byte[] big = new byte[5000];
        Array.Fill(big, (byte)' ');
        Assert.Throws<LimitExceededException>(() => WorldFile.Read(new MemoryStream(big), SafetyLimits.Default with { MaxMetadataBytes = 4096 }));
        Assert.Throws<CorruptDataException>(() => WorldFile.Read(new MemoryStream(big)));
    }

    [Theory]
    [InlineData("a/scan.tif", "a/scan.tfw", "a/scan.tifw")]
    [InlineData("a/scan.tiff", "a/scan.tfw", "a/scan.tiffw")]
    [InlineData("photo.jpg", "photo.jgw", "photo.jpgw")]
    [InlineData("photo.jpeg", "photo.jgw", "photo.jpegw")]
    [InlineData("map.png", "map.pgw", "map.pngw")]
    [InlineData("map.gif", "map.gfw", "map.gifw")]
    [InlineData("map.bmp", "map.bpw", "map.bmpw")]
    public void SidecarNamesFollowTheExtension(string image, string first, string second)
    {
        Assert.Equal([first, second, Path.ChangeExtension(image, ".wld")], WorldFile.SidecarPaths(image));
        Assert.Equal(first, WorldFile.SidecarPath(image));
    }

    [Fact]
    public void LoadAndSaveUseWorldFilesOnlyWhenAsked()
    {
        using TempFolder folder = new();
        string png = Path.Combine(folder.Path, "map.png");
        using (Raster<Rgb8> raster = Raster.Create<Rgb8>(8, 6))
        {
            raster.Metadata.GeoReference = Utm(32633);
            raster.Save(png);
            Assert.False(File.Exists(Path.Combine(folder.Path, "map.pgw")));
            raster.Save(png, new PngWriterOptions { WriteWorldFile = true });
        }

        Assert.Equal("30\n0\n0\n-30\n500015\n6599985\n", File.ReadAllText(Path.Combine(folder.Path, "map.pgw")));
        using (Raster plain = Raster.Load(png))
        {
            Assert.Null(plain.Metadata.GeoReference);
        }

        ReaderOptions read = new() { ReadWorldFile = true };
        using (Raster placed = Raster.Load(png, options: read))
        {
            Assert.Equal(new GeoTransform(500000, 6600000, 30, -30), placed.Metadata.GeoReference!.Transform);
            Assert.Equal(GeoModelType.Unknown, placed.Metadata.GeoReference.Crs.ModelType);
        }

        Assert.Equal(new GeoTransform(500000, 6600000, 30, -30), Raster.Probe(png, options: read).GeoReference!.Transform);
        using (Raster<Rgba8> typed = Raster.Load<Rgba8>(png, options: read))
        {
            Assert.NotNull(typed.Metadata.GeoReference);
        }

        using (RasterList all = Raster.LoadAll(png, options: read))
        {
            Assert.NotNull(all[0].Metadata.GeoReference);
        }

        // A .wld is found when the short name is absent.
        File.Move(Path.Combine(folder.Path, "map.pgw"), Path.Combine(folder.Path, "map.wld"));
        using (Raster fromWld = Raster.Load(png, options: read))
        {
            Assert.NotNull(fromWld.Metadata.GeoReference);
        }
    }

    [Fact]
    public async Task AsyncPathsUseWorldFilesToo()
    {
        using TempFolder folder = new();
        string jpg = Path.Combine(folder.Path, "photo.jpg");
        using (Raster<Rgb8> raster = Raster.Create<Rgb8>(8, 6))
        {
            raster.Metadata.GeoReference = Utm(32633);
            await raster.SaveAsync(jpg, new WriterOptions { WriteWorldFile = true }, TestContext.Current.CancellationToken);
        }

        Assert.True(File.Exists(Path.Combine(folder.Path, "photo.jgw")));
        ReaderOptions read = new() { ReadWorldFile = true };
        using Raster loaded = await Raster.LoadAsync(jpg, options: read, cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(loaded.Metadata.GeoReference);
        Assert.NotNull((await Raster.ProbeAsync(jpg, options: read, cancellationToken: TestContext.Current.CancellationToken)).GeoReference);
    }

    [Fact]
    public void AGeoTiffsOwnReferenceWinsOverAWorldFile()
    {
        using TempFolder folder = new();
        string tif = Path.Combine(folder.Path, "dem.tif");
        using (Raster<Gray8> raster = Raster.Create<Gray8>(8, 6))
        {
            raster.Metadata.GeoReference = Utm(32633);
            raster.Save(tif);
        }

        new WorldFile(1, 0, 0, -1, 0.5, -0.5).Write(WorldFile.SidecarPath(tif));
        using Raster loaded = Raster.Load(tif, options: new ReaderOptions { ReadWorldFile = true });
        Assert.Equal(new GeoTransform(500000, 6600000, 30, -30), loaded.Metadata.GeoReference!.Transform);
        Assert.Equal(32633, loaded.Metadata.GeoReference.Crs.ProjectedCrs);
    }

    [Fact]
    public void ADamagedWorldFileIsAWarningOrAnError()
    {
        using TempFolder folder = new();
        string png = Path.Combine(folder.Path, "map.png");
        using (Raster<Rgb8> raster = Raster.Create<Rgb8>(4, 4))
        {
            raster.Save(png);
        }

        File.WriteAllText(Path.Combine(folder.Path, "map.pgw"), "1\n0\n0\n");
        List<EgamiDiagnostic> seen = [];
        using (Raster loaded = Raster.Load(png, new EgamiContext { Diagnostics = seen.Add }, new ReaderOptions { ReadWorldFile = true }))
        {
            Assert.Null(loaded.Metadata.GeoReference);
            Assert.Contains(loaded.Metadata.Warnings, w => w.Id == "WorldFile.Damaged");
        }

        Assert.Contains(seen, d => d.Id == "WorldFile.Damaged" && d.Level == DiagnosticLevel.Warning);
        Assert.Throws<CorruptDataException>(() => Raster.Load(png, options: new ReaderOptions { ReadWorldFile = true, Recovery = RecoveryMode.Strict }));
    }

    [Fact]
    public void StrippedSavesWriteNoWorldFile()
    {
        using TempFolder folder = new();
        string png = Path.Combine(folder.Path, "map.png");
        using Raster<Rgb8> raster = Raster.Create<Rgb8>(4, 4);
        raster.Metadata.GeoReference = Utm(32633);
        raster.Save(png, new WriterOptions { WriteWorldFile = true, StripMetadata = true });
        Assert.Null(WorldFile.FindSidecar(png));
    }

    private static GeoPoint Difference(GeoPoint a, GeoPoint b) => new(a.X - b.X, a.Y - b.Y);

    private static double Wrap(double degrees) => Math.IEEERemainder(degrees, 360);

    private static void AssertPoint(GeoPoint expected, GeoPoint actual, double tolerance)
    {
        Assert.Equal(expected.X, actual.X, tolerance);
        Assert.Equal(expected.Y, actual.Y, tolerance);
    }

    private static void AssertTransform(GeoTransform expected, GeoTransform actual)
    {
        Assert.Equal(expected.OriginX, actual.OriginX, 1e-9);
        Assert.Equal(expected.OriginY, actual.OriginY, 1e-9);
        Assert.Equal(expected.PixelWidth, actual.PixelWidth);
        Assert.Equal(expected.PixelHeight, actual.PixelHeight);
        Assert.Equal(expected.RowRotation, actual.RowRotation);
        Assert.Equal(expected.ColumnRotation, actual.ColumnRotation);
    }

    private sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "egami-geo-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
