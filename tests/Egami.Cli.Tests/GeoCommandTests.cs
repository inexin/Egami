using System.Text.Json;

using Egami.Metadata;
using Egami.Pixels;

namespace Egami.Cli.Tests;

/// <summary>GeoTIFF stage D: <c>info</c> and <c>metadata show</c> say where a map image lies, as text and as JSON.</summary>
public sealed class GeoCommandTests : IDisposable
{
    private readonly Tool _tool = new();

    public void Dispose() => _tool.Dispose();

    [Fact]
    public void InfoShowsWhereAUtmImageLies()
    {
        GeoReference geo = Utm(GeoRasterSpace.PixelIsArea);
        string name = Save("dem.tif", geo, 200, 100);

        ToolRun text = _tool.Run("info", name);
        Assert.Equal(0, text.Code);
        GeoLatLong upperLeft = geo.ToLatLong(new GeoPoint(500000, 6650000))!.Value, lowerRight = geo.ToLatLong(new GeoPoint(506000, 6647000))!.Value;
        Assert.Equal(
            "dem.tif: TIFF 200x100, gray 16-bit, metadata\n"
            + "  geo            projected EPSG:32633 \"WGS 84 / UTM zone 33N\", pixel is area, GeoTIFF 1.0, 4 keys\n"
            + "  geo transform  origin 500000, 6650000; pixel 30 x -30\n"
            + "  geo bounds     x 500000 to 506000, y 6647000 to 6650000\n"
            + $"  lat/long       upper-left {Degrees(upperLeft)}, lower-right {Degrees(lowerRight)}\n"
            + "  no data        -9999\n"
            + "  gdal metadata  2 items\n",
            text.Text.Lines());

        JsonElement json = Geo(_tool.Run("info", name, "--json"));
        Assert.Equal("projected", json.GetProperty("modelType").GetString());
        Assert.Equal("pixel-is-area", json.GetProperty("rasterSpace").GetString());
        Assert.Equal("1.0", json.GetProperty("version").GetString());
        Assert.Equal(32633, json.GetProperty("crs").GetProperty("projected").GetInt32());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("crs").GetProperty("geodetic").ValueKind);
        Assert.Equal([500000, 30, 0, 6650000, 0, -30], json.GetProperty("geoTransform").EnumerateArray().Select(e => e.GetDouble()));
        Assert.Equal(-30, json.GetProperty("transform").GetProperty("pixelHeight").GetDouble());
        Assert.False(json.GetProperty("fitted").GetBoolean());
        Assert.Equal(6647000, json.GetProperty("bounds").GetProperty("minY").GetDouble());
        JsonElement corner = json.GetProperty("corners").GetProperty("lowerRight");
        Assert.Equal(lowerRight.Latitude, corner.GetProperty("latitude").GetDouble(), 12);
        Assert.Equal(lowerRight.Longitude, corner.GetProperty("longitude").GetDouble(), 12);
        Assert.Equal(-9999, json.GetProperty("noData").GetDouble());
        Assert.Equal(2, json.GetProperty("gdalMetadataCount").GetInt32());
        Assert.Equal(4, json.GetProperty("keyCount").GetInt32());

        // info --json lists no keys or items; --all adds the "geo" block name.
        Assert.False(json.TryGetProperty("keys", out _));
        JsonElement all = FileOf(_tool.Run("info", name, "--json", "--all"));
        Assert.Contains("geo", all.GetProperty("metadata").GetProperty("blocks").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void PixelIsPointShiftsGdalsTransformByHalfAPixel()
    {
        // GDAL's six numbers count from the image's top-left corner, so a PixelIsPoint origin moves half a pixel up and left.
        string name = Save("point.tif", Utm(GeoRasterSpace.PixelIsPoint), 20, 10);
        JsonElement json = Geo(_tool.Run("info", name, "--json"));
        Assert.Equal("pixel-is-point", json.GetProperty("rasterSpace").GetString());
        Assert.Equal(500000, json.GetProperty("transform").GetProperty("originX").GetDouble());
        Assert.Equal([499985, 30, 0, 6650015, 0, -30], json.GetProperty("geoTransform").EnumerateArray().Select(e => e.GetDouble()));
        Assert.Contains("pixel is point", _tool.Run("info", name).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void GroundControlPointsAreListedAndFitted()
    {
        GeoReference geo = new();
        geo.Crs = GeoCrs.Geographic(4326);
        foreach ((double i, double j, double x, double y) in (ReadOnlySpan<(double, double, double, double)>)[(0, 0, 10, 60), (40, 0, 10.4, 60), (0, 20, 10, 59.8), (40, 20, 10.4, 59.8)])
        {
            geo.TiePoints.Add(new GeoTiePoint(i, j, 0, x, y, 0));
        }

        string name = Save("gcps.tif", geo, 40, 20);
        ToolRun text = _tool.Run("info", name);
        Assert.Contains("  geo            geographic EPSG:4326, pixel is area", text.Text, StringComparison.Ordinal);
        Assert.Contains("  geo points     4 ground control points, fitted by least squares\n", text.Text.Lines(), StringComparison.Ordinal);
        Assert.Contains("  lat/long       upper-left (60.000000, 10.000000), lower-right (59.800000, 10.400000)\n", text.Text.Lines(), StringComparison.Ordinal);

        JsonElement json = Geo(_tool.Run("info", name, "--json"));
        Assert.Equal(JsonValueKind.Null, json.GetProperty("transform").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("geoTransform").ValueKind);
        Assert.True(json.GetProperty("fitted").GetBoolean());
        Assert.Equal(4, json.GetProperty("tiePoints").GetArrayLength());
        Assert.Equal(10.4, json.GetProperty("tiePoints")[3].GetProperty("x").GetDouble());
        Assert.Equal(59.8, json.GetProperty("corners").GetProperty("lowerRight").GetProperty("latitude").GetDouble(), 9);

        // metadata show lists each point.
        Assert.Contains("    (40, 20) -> 10.4, 59.8\n", _tool.Run("metadata", "show", name).Text.Lines(), StringComparison.Ordinal);
    }

    [Fact]
    public void ACrsEgamiDoesNotConvertHasNoCorners()
    {
        GeoReference geo = GeoReference.FromTransform(new GeoTransform(100000, 200000, 5, -5), GeoCrs.Projected(2154));
        string name = Save("lambert.tif", geo, 10, 10);
        ToolRun text = _tool.Run("info", name);
        Assert.Contains("projected EPSG:2154", text.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("lat/long", text.Text, StringComparison.Ordinal);
        JsonElement json = Geo(_tool.Run("info", name, "--json"));
        Assert.Equal(JsonValueKind.Null, json.GetProperty("corners").ValueKind);
        Assert.Equal(JsonValueKind.Object, json.GetProperty("bounds").ValueKind);
    }

    [Fact]
    public void NoDataThatIsNotANumberIsAString()
    {
        GeoReference geo = Utm(GeoRasterSpace.PixelIsArea);
        geo.NoData = double.NaN;
        string name = Save("nan.tif", geo, 4, 4);
        Assert.Equal("nan", Geo(_tool.Run("info", name, "--json")).GetProperty("noData").GetString());
        Assert.Contains("  no data        NaN\n", _tool.Run("info", name).Text.Lines(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnImageWithoutGeoTagsHasGeoNull()
    {
        string png = _tool.Copy("pngsuite/basn6a08.png");
        Assert.Equal(JsonValueKind.Null, FileOf(_tool.Run("info", png, "--json")).GetProperty("geo").ValueKind);
        Assert.DoesNotContain("geo", _tool.Run("info", png).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void MetadataShowListsKeysAndGdalItems()
    {
        string name = Save("dem.tif", Utm(GeoRasterSpace.PixelIsArea), 200, 100);
        string text = _tool.Run("metadata", "show", name).Text.Lines();
        Assert.Contains("  geo            projected EPSG:32633", text, StringComparison.Ordinal);
        Assert.Contains("    key 3072 = 32633\n", text, StringComparison.Ordinal);
        Assert.Contains("    STATISTICS_MAXIMUM (band 1)", text, StringComparison.Ordinal);
        Assert.Contains("    centre       ", text, StringComparison.Ordinal);

        ToolRun run = _tool.Run("metadata", "show", name, "--json");
        Assert.Equal(0, run.Code);
        using JsonDocument document = JsonDocument.Parse(run.Text);
        JsonElement geo = document.RootElement.GetProperty("files")[0].GetProperty("geo");
        JsonElement projected = geo.GetProperty("keys").EnumerateArray().Single(k => k.GetProperty("id").GetInt32() == GeoKeyIds.ProjectedCrs);
        Assert.Equal(32633, projected.GetProperty("values")[0].GetInt32());
        JsonElement citation = geo.GetProperty("keys").EnumerateArray().Single(k => k.GetProperty("id").GetInt32() == GeoKeyIds.Citation);
        Assert.Equal("WGS 84 / UTM zone 33N", citation.GetProperty("value").GetString());
        JsonElement item = geo.GetProperty("gdalMetadata").EnumerateArray().Single(i => i.GetProperty("name").GetString() == "STATISTICS_MAXIMUM");
        Assert.Equal(1, item.GetProperty("band").GetInt32());
        Assert.Equal("4000", item.GetProperty("value").GetString());
        Assert.Equal(200 * 30, geo.GetProperty("bounds").GetProperty("maxX").GetDouble() - geo.GetProperty("bounds").GetProperty("minX").GetDouble());
    }

    private static GeoReference Utm(GeoRasterSpace space)
    {
        GeoReference geo = GeoReference.FromTransform(new GeoTransform(500000, 6650000, 30, -30), GeoCrs.Projected(32633) with { Citation = "WGS 84 / UTM zone 33N" });
        geo.RasterSpace = space;
        geo.NoData = -9999;
        geo.GdalMetadata.Add(new GdalMetadataItem("STATISTICS_MINIMUM", "0", Band: 1));
        geo.GdalMetadata.Add(new GdalMetadataItem("STATISTICS_MAXIMUM", "4000", Band: 1));
        return geo;
    }

    private static string Degrees(GeoLatLong point) =>
        $"({point.Latitude.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)}, {point.Longitude.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)})";

    private static JsonElement FileOf(ToolRun run)
    {
        Assert.True(run.Code == 0, run.Error);
        using JsonDocument document = JsonDocument.Parse(run.Text);
        return document.RootElement.GetProperty("files")[0].Clone();
    }

    private static JsonElement Geo(ToolRun run) => FileOf(run).GetProperty("geo");

    private string Save(string name, GeoReference geo, int width, int height)
    {
        using Raster<Gray16> raster = Raster.Create<Gray16>(width, height);
        raster.Metadata.GeoReference = geo;
        raster.Save(_tool.PathOf(name));
        return name;
    }
}
