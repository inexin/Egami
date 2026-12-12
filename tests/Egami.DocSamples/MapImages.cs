using Egami.Formats;
using Egami.Formats.Tiff;
using Egami.Metadata;
using Egami.Pixels;
using Egami.Streaming;

namespace Egami.DocSamples;

/// <summary>The samples of the map images guide (docs/articles/guides/map-images.md).</summary>
[Collection("Samples")]
public class MapImages
{
    [Fact]
    public void ValueAtAPlace()
    {
        using SampleFiles files = new();
        MakeDem();

        #region map-value-at-place
        // The elevation under a GPS position: latitude and longitude to model coordinates, then to the pixel that holds them.
        using Raster<Gray16> dem = Raster.Load<Gray16>("dem.tif");
        GeoReference geo = dem.Metadata.GeoReference!;
        GeoPoint model = geo.FromLatLong(59.5, 15.05)!.Value;
        GeoPoint pixel = geo.ModelToPixel(model.X, model.Y)!.Value;
        int x = (int)Math.Floor(pixel.X), y = (int)Math.Floor(pixel.Y);
        if (x >= 0 && y >= 0 && x < dem.Width && y < dem.Height)
        {
            Console.WriteLine($"pixel ({x}, {y}) holds {dem.GetPixel(x, y).L} m");
        }
        #endregion

        Assert.InRange(x, 0, 255);
        Assert.InRange(y, 0, 255);
    }

    [Fact]
    public void Corners()
    {
        using SampleFiles files = new();
        MakeDem();

        #region map-corners
        // Where the image's corners lie, from the header alone: Probe decodes no pixels.
        RasterInfo info = Raster.Probe("dem.tif");
        GeoReference geo = info.GeoReference!;
        foreach ((string name, double x, double y) in (ReadOnlySpan<(string, double, double)>)[("upper-left", 0, 0), ("lower-right", info.Width, info.Height)])
        {
            GeoPoint corner = geo.PixelToModel(x, y)!.Value;
            string where = geo.ToLatLong(corner) is GeoLatLong latLong ? $"{latLong.Latitude:F5}, {latLong.Longitude:F5}" : "(not a built-in CRS)";
            Console.WriteLine($"{name}: {corner.X}, {corner.Y} = {where}");
        }
        #endregion

        Assert.True(geo.SupportsLatLong);
    }

    [Fact]
    public void CutOutAnArea()
    {
        using SampleFiles files = new();
        MakeDem();

        #region map-cut-area
        // Cut out a rectangle given in map coordinates: the pixels between its corners, which keep their place on the map.
        using Raster dem = Raster.Load("dem.tif");
        GeoReference geo = dem.Metadata.GeoReference!;
        GeoPoint topLeft = geo.ModelToPixel(500900, 6599100)!.Value, bottomRight = geo.ModelToPixel(503000, 6597000)!.Value;
        int left = (int)Math.Round(topLeft.X), top = (int)Math.Round(topLeft.Y);
        int right = (int)Math.Round(bottomRight.X), bottom = (int)Math.Round(bottomRight.Y);
        using Raster area = dem.Derive(ops => ops.Crop(left, top, right - left, bottom - top));
        area.Save("area.tif");
        #endregion

        GeoBounds bounds = Raster.Probe("area.tif").GeoReference!.ModelBounds(area.Width, area.Height)!.Value;
        Assert.Equal(500900, bounds.MinX, 1e-6);
        Assert.Equal(6597000, bounds.MinY, 1e-6);
        Assert.Equal(503000, bounds.MaxX, 1e-6);
    }

    [Fact]
    public void WebPreview()
    {
        using SampleFiles files = new();
        MakeDem();

        #region map-web-preview
        // A small PNG for a web map, with a world file (dem-small.pgw) so a GIS still places it: PNG has no geo tags of its own.
        using Raster dem = Raster.Load("dem.tif", options: new ReaderOptions { MinimumSize = new Size(64, 64) });
        using Raster preview = dem.Derive(ops => ops.Resize(64, 64));
        preview.Save("dem-small.png", new WriterOptions { WriteWorldFile = true });
        #endregion

        WorldFile world = WorldFile.Read("dem-small.pgw");
        Assert.Equal(120, world.A, 1e-9);
        Assert.Equal(500060, world.C, 1e-9);
    }

    [Fact]
    public void ScanWithAWorldFile()
    {
        using SampleFiles files = new();
        using (Raster<Rgb8> blank = Raster.Create<Rgb8>(100, 80))
        {
            blank.Save("scan.jpg");
        }

        new WorldFile(0.5, 0, 0, -0.5, 262000.25, 6650999.75).Write("scan.jgw");

        #region map-scan-world-file
        // A scanned map that a world file places: load it with the sidecar, name the CRS the world file cannot carry, and save a
        // GeoTIFF that holds both.
        using Raster scan = Raster.Load("scan.jpg", options: new ReaderOptions { ReadWorldFile = true });
        GeoReference geo = scan.Metadata.GeoReference!;
        geo.Crs = GeoCrs.Projected(25833);
        scan.Save("scan.tif");
        #endregion

        GeoReference saved = Raster.Probe("scan.tif").GeoReference!;
        Assert.Equal(25833, saved.Crs.ProjectedCrs);
        Assert.Equal(new GeoPoint(262000.25, 6650999.75), saved.PixelToModel(0.5, 0.5));
    }

    [Fact]
    public void CloudOptimizedGeoTiff()
    {
        using SampleFiles files = new();
        MakeDem();

        #region map-cog
        // A GeoTIFF that web maps and map servers read over HTTP: tiled, with overviews, in GDAL's COG layout.
        using Raster dem = Raster.Load("dem.tif");
        dem.Save("dem-cog.tif", new TiffWriterOptions { CloudOptimized = true, Compression = TiffCompression.Zstd });

        CloudOptimizedCheck check = TiffImage.CheckCloudOptimized("dem-cog.tif");
        Console.WriteLine(check.IsCloudOptimized ? "A valid COG" : string.Join(Environment.NewLine, check.Errors));
        #endregion

        Assert.True(check.IsCloudOptimized);
        using Raster cog = Raster.Load("dem-cog.tif");
        Assert.True(((TiffDetails)cog.Metadata.FormatDetails!).IsCloudOptimized);
        Assert.Equal(dem.Metadata.GeoReference!.Transform, cog.Metadata.GeoReference!.Transform);
    }

    [Fact]
    public async Task RemoteWindow()
    {
        using SampleFiles files = new();
        MakeLargeDem();
        RangeServer server = new(File.ReadAllBytes("dem-cog.tif"));

        #region map-remote-window
        // A 512 × 512 window of a COG on a web server, read with HTTP range requests: the header and the tiles under the window,
        // not the whole file. The client is optional; give one for headers, a proxy or timeouts (here its handler answers from
        // memory instead of a server).
        HttpClient client = new(server) { Timeout = TimeSpan.FromSeconds(30) };
        await using HttpRangeStream remote = await HttpRangeStream.OpenAsync(new Uri("https://maps.example/dem-cog.tif"), client);
        ReaderOptions window = new() { Region = new Rect(1024, 1024, 512, 512) };
        using Raster<Gray16> area = await Raster.LoadAsync<Gray16>(remote, options: window);
        Console.WriteLine($"{remote.RequestCount} requests, {remote.BytesReceived:N0} of {remote.Length:N0} bytes");

        // MinimumSize picks the smallest overview at least that large, and reads only its tiles.
        using Raster<Gray16> preview = await Raster.LoadAsync<Gray16>(remote, options: new ReaderOptions { MinimumSize = new Size(400, 400) });
        #endregion

        Assert.Equal(512, area.Width);
        Assert.InRange(remote.RequestCount, 2, 5);
        Assert.True(remote.BytesReceived < remote.Length, $"Read {remote.BytesReceived} of {remote.Length} bytes.");
        Assert.Equal(512, preview.Width);
    }

    [Fact]
    public void CheckACog()
    {
        using SampleFiles files = new();
        MakeDem();
        using (Raster dem = Raster.Load("dem.tif"))
        {
            dem.Save("dem-cog.tif", new TiffWriterOptions { CloudOptimized = true });
        }

        #region map-cog-check
        // Whether a file is a Cloud Optimized GeoTIFF, as GDAL's validator checks it, and the sizes of its overviews.
        CloudOptimizedCheck check = TiffImage.CheckCloudOptimized("dem-cog.tif");
        Console.WriteLine(check.IsCloudOptimized ? "A COG" : "Not a COG");
        foreach (string error in check.Errors)
        {
            Console.WriteLine($"error: {error}");
        }

        foreach (string warning in check.Warnings)
        {
            Console.WriteLine($"warning: {warning}");
        }

        Console.WriteLine($"overviews: {string.Join(", ", check.Overviews.Select(o => $"{o.Width} × {o.Height}"))}");
        #endregion

        Assert.True(check.IsCloudOptimized);
        Assert.Empty(check.Overviews);
    }

    // 2048 × 2048 pixels of 30 m, saved as a COG with 512-pixel tiles and two overviews.
    private static void MakeLargeDem()
    {
        using Raster<Gray16> elevation = Raster.Create<Gray16>(2048, 2048);
        Random random = new(1);
        for (int y = 0; y < 2048; y++)
        {
            Span<Gray16> row = elevation.Row(y);
            for (int x = 0; x < 2048; x++)
            {
                row[x] = new Gray16((ushort)(1000 + (x / 3) + ((y * 7) % 500) + random.Next(8)));
            }
        }

        elevation.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6600000, 30, -30), GeoCrs.FromEpsg(32633));
        elevation.Save("dem-cog.tif", new TiffWriterOptions { CloudOptimized = true });
    }

    /// <summary>Answers range requests for one file from memory, as a web server does.</summary>
    private sealed class RangeServer(byte[] file) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            System.Net.Http.Headers.RangeItemHeaderValue range = request.Headers.Range!.Ranges.Single();
            long from = range.From!.Value, to = Math.Min(range.To!.Value, file.Length - 1);
            HttpResponseMessage response = new(System.Net.HttpStatusCode.PartialContent) { Content = new ByteArrayContent(file, (int)from, (int)(to - from + 1)) };
            response.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from, to, file.Length);
            return Task.FromResult(response);
        }
    }

    // 256 × 256 pixels of 30 m in WGS 84 / UTM zone 33N, as the TIFF guide's elevation model.
    private static void MakeDem()
    {
        using Raster<Gray16> elevation = Raster.Create<Gray16>(256, 256, new Gray16(1200));
        elevation.Metadata.GeoReference = GeoReference.FromTransform(new GeoTransform(500000, 6600000, 30, -30), GeoCrs.FromEpsg(32633));
        elevation.Save("dem.tif");
    }
}
