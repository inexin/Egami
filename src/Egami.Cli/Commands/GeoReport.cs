using System.Globalization;
using System.Text.Json;

using Egami.Cli.Host;
using Egami.Metadata;

namespace Egami.Cli.Commands;

/// <summary>
/// Writes where a map image lies, as text and as JSON, for <c>info</c> and <c>metadata show</c>: its CRS codes and model type, raster
/// space, transform or tie points, model bounds, the latitude and longitude of its corners when the CRS is built in, no-data, the
/// GDAL metadata items and the GeoKey version.
/// </summary>
internal static class GeoReport
{
    /// <summary>The corners (and centre) whose latitude and longitude are shown, in pixel coordinates as fractions of the size.</summary>
    private static readonly (string Json, string Text, double X, double Y)[] Corners =
    [
        ("upperLeft", "upper-left", 0, 0),
        ("upperRight", "upper-right", 1, 0),
        ("lowerLeft", "lower-left", 0, 1),
        ("lowerRight", "lower-right", 1, 1),
        ("center", "centre", 0.5, 0.5),
    ];

    /// <summary>Writes the geo-reference as indented text lines.</summary>
    public static void WriteText(TextWriter output, GeoReference geo, int width, int height, bool everything)
    {
        GeoCrs crs = geo.Crs;
        string version = geo.Version is { } v ? $", GeoTIFF {v.Major}.{v.Minor}" : string.Empty;
        output.WriteLine($"  geo            {Crs(crs)}, {(geo.RasterSpace == GeoRasterSpace.PixelIsPoint ? "pixel is point" : "pixel is area")}{version}, {geo.Keys.Count} keys");
        if (geo.Transform is { } t)
        {
            string rotation = t.IsNorthUp ? string.Empty : $"; rotation {N(t.RowRotation)}, {N(t.ColumnRotation)}";
            output.WriteLine($"  geo transform  origin {N(t.OriginX)}, {N(t.OriginY)}; pixel {N(t.PixelWidth)} x {N(t.PixelHeight)}{rotation}");
        }
        else if (geo.TiePoints.Count > 0)
        {
            string fit = geo.TiePoints.Count >= 3 && geo.ModelBounds(width, height) is not null ? ", fitted by least squares" : string.Empty;
            output.WriteLine($"  geo points     {geo.TiePoints.Count} ground control point{(geo.TiePoints.Count == 1 ? string.Empty : "s")}{fit}");
            if (everything)
            {
                foreach (GeoTiePoint p in geo.TiePoints)
                {
                    output.WriteLine($"    ({N(p.I)}, {N(p.J)}) -> {N(p.X)}, {N(p.Y)}{(p.Z != 0 ? $", {N(p.Z)}" : string.Empty)}");
                }
            }
        }

        if (geo.ModelBounds(width, height) is { } bounds)
        {
            output.WriteLine($"  geo bounds     x {N(bounds.MinX)} to {N(bounds.MaxX)}, y {N(bounds.MinY)} to {N(bounds.MaxY)}");
        }

        if (LatLong(geo, width, height, 0, 0) is { } upperLeft && LatLong(geo, width, height, 1, 1) is { } lowerRight)
        {
            output.WriteLine($"  lat/long       upper-left {Degrees(upperLeft)}, lower-right {Degrees(lowerRight)}");
            if (everything)
            {
                foreach ((_, string name, double x, double y) in Corners)
                {
                    output.WriteLine($"    {name,-12} {Degrees(LatLong(geo, width, height, x, y)!.Value)}");
                }
            }
        }

        if (geo.NoData is { } noData)
        {
            output.WriteLine($"  no data        {N(noData)}");
        }

        if (geo.GdalMetadata.Count > 0)
        {
            output.WriteLine($"  gdal metadata  {geo.GdalMetadata.Count} item{(geo.GdalMetadata.Count == 1 ? string.Empty : "s")}");
            if (everything)
            {
                foreach (GdalMetadataItem item in geo.GdalMetadata)
                {
                    output.WriteLine($"    {CredentialsCommands.Safe(ItemName(item)),-28} {CredentialsCommands.Safe(item.Value.ReplaceLineEndings(" "))}");
                }
            }
        }

        if (everything)
        {
            foreach (GeoKey key in geo.Keys)
            {
                output.WriteLine($"    key {CredentialsCommands.Safe($"{key}".ReplaceLineEndings(" "))}");
            }
        }
    }

    /// <summary>Writes the geo-reference as a JSON object property named <c>geo</c>, or null when there is none.</summary>
    public static void WriteJson(Utf8JsonWriter json, GeoReference? geo, int width, int height, bool everything)
    {
        if (geo is null)
        {
            json.WriteNull("geo");
            return;
        }

        GeoCrs crs = geo.Crs;
        json.WriteStartObject("geo");
        json.Text("version", geo.Version is { } v ? $"{v.Major}.{v.Minor}" : null);
        json.WriteString("modelType", Steps.ValueParsers.Kebab(crs.ModelType.ToString()));
        json.WriteString("rasterSpace", Steps.ValueParsers.Kebab(geo.RasterSpace.ToString()));
        json.WriteStartObject("crs");
        json.Number("projected", crs.ProjectedCrs);
        json.Number("geodetic", crs.GeodeticCrs);
        json.Number("vertical", crs.VerticalCrs);
        json.Text("citation", crs.Citation);
        json.Text("projectedCitation", crs.ProjectedCitation);
        json.Text("geodeticCitation", crs.GeodeticCitation);
        json.Text("verticalCitation", crs.VerticalCitation);
        json.Number("linearUnits", crs.LinearUnits);
        json.Number("angularUnits", crs.AngularUnits);
        json.Number("verticalUnits", crs.VerticalUnits);
        json.WriteEndObject();
        if (geo.Transform is { } t)
        {
            json.WriteStartObject("transform");
            json.Number("originX", t.OriginX);
            json.Number("originY", t.OriginY);
            json.Number("pixelWidth", t.PixelWidth);
            json.Number("pixelHeight", t.PixelHeight);
            json.Number("rowRotation", t.RowRotation);
            json.Number("columnRotation", t.ColumnRotation);
            json.WriteEndObject();

            // GDAL's six numbers in its order, from the image's top-left corner whatever the raster space, as gdalinfo shows them.
            GeoPoint origin = geo.PixelToModel(0, 0)!.Value;
            json.WriteStartArray("geoTransform");
            foreach (double value in (ReadOnlySpan<double>)[origin.X, t.PixelWidth, t.RowRotation, origin.Y, t.ColumnRotation, t.PixelHeight])
            {
                Value(json, value);
            }

            json.WriteEndArray();
        }
        else
        {
            json.WriteNull("transform");
            json.WriteNull("geoTransform");
        }

        json.WriteBoolean("fitted", geo.Transform is null && geo.ModelBounds(width, height) is not null);
        json.WriteStartArray("tiePoints");
        foreach (GeoTiePoint p in geo.TiePoints)
        {
            json.WriteStartObject();
            json.Number("i", p.I);
            json.Number("j", p.J);
            json.Number("k", p.K);
            json.Number("x", p.X);
            json.Number("y", p.Y);
            json.Number("z", p.Z);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        if (geo.ModelBounds(width, height) is { } bounds)
        {
            json.WriteStartObject("bounds");
            json.Number("minX", bounds.MinX);
            json.Number("minY", bounds.MinY);
            json.Number("maxX", bounds.MaxX);
            json.Number("maxY", bounds.MaxY);
            json.WriteEndObject();
        }
        else
        {
            json.WriteNull("bounds");
        }

        if (LatLong(geo, width, height, 0, 0) is not null)
        {
            json.WriteStartObject("corners");
            foreach ((string name, _, double x, double y) in Corners)
            {
                GeoLatLong point = LatLong(geo, width, height, x, y)!.Value;
                json.WriteStartObject(name);
                json.Number("latitude", point.Latitude);
                json.Number("longitude", point.Longitude);
                json.WriteEndObject();
            }

            json.WriteEndObject();
        }
        else
        {
            json.WriteNull("corners");
        }

        if (geo.NoData is { } noData)
        {
            if (double.IsFinite(noData))
            {
                json.WriteNumber("noData", noData);
            }
            else
            {
                json.WriteString("noData", double.IsNaN(noData) ? "nan" : noData > 0 ? "inf" : "-inf");
            }
        }
        else
        {
            json.WriteNull("noData");
        }

        json.WriteNumber("keyCount", geo.Keys.Count);
        json.WriteNumber("gdalMetadataCount", geo.GdalMetadata.Count);
        if (everything)
        {
            json.WriteStartArray("keys");
            foreach (GeoKey key in geo.Keys)
            {
                json.WriteStartObject();
                json.WriteNumber("id", key.Id);
                json.WriteString("type", Steps.ValueParsers.Kebab(key.Type.ToString()));
                if (key.Type == GeoKeyType.Ascii)
                {
                    json.WriteString("value", key.Text);
                }
                else
                {
                    json.WriteStartArray("values");
                    if (key.Type == GeoKeyType.Short)
                    {
                        foreach (ushort value in key.Shorts)
                        {
                            json.WriteNumberValue(value);
                        }
                    }
                    else
                    {
                        foreach (double value in key.Doubles)
                        {
                            Value(json, value);
                        }
                    }

                    json.WriteEndArray();
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteStartArray("gdalMetadata");
            foreach (GdalMetadataItem item in geo.GdalMetadata)
            {
                json.WriteStartObject();
                json.WriteString("name", item.Name);
                json.WriteString("value", item.Value);
                json.Number("band", item.Band);
                json.Text("role", item.Role);
                json.Text("domain", item.Domain);
                json.WriteEndObject();
            }

            json.WriteEndArray();
        }

        json.WriteEndObject();
    }

    /// <summary>The CRS in words: <c>projected EPSG:32633 "WGS 84 / UTM zone 33N"</c>.</summary>
    private static string Crs(GeoCrs crs)
    {
        List<string> parts = [Steps.ValueParsers.Kebab(crs.ModelType.ToString())];
        if (crs.ProjectedCrs is { } projected)
        {
            parts.Add(Code("projected", projected));
        }

        if (crs.GeodeticCrs is { } geodetic && (crs.ProjectedCrs is null || crs.ModelType == GeoModelType.Geographic))
        {
            parts.Add(Code("geodetic", geodetic));
        }

        if (crs.VerticalCrs is { } vertical)
        {
            parts.Add(Code("vertical", vertical));
        }

        if ((crs.ProjectedCitation ?? crs.Citation ?? crs.GeodeticCitation) is { } citation)
        {
            parts.Add($"\"{CredentialsCommands.Safe(Shorten(citation, 60))}\"");
        }

        return string.Join(' ', parts);
    }

    private static string Code(string kind, int code) => code == 32767 ? $"user-defined {kind}" : $"EPSG:{code.ToString(CultureInfo.InvariantCulture)}";

    // JSON has no NaN or infinity, which a file may hold.
    private static void Value(Utf8JsonWriter json, double value)
    {
        if (double.IsFinite(value))
        {
            json.WriteNumberValue(value);
        }
        else
        {
            json.WriteNullValue();
        }
    }

    private static GeoLatLong? LatLong(GeoReference geo, int width, int height, double x, double y) =>
        geo.PixelToModel(x * width, y * height) is { } model ? geo.ToLatLong(model) : null;

    private static string Degrees(GeoLatLong point) =>
        $"({point.Latitude.ToString("0.000000", CultureInfo.InvariantCulture)}, {point.Longitude.ToString("0.000000", CultureInfo.InvariantCulture)})";

    private static string ItemName(GdalMetadataItem item)
    {
        List<string> where = [];
        if (item.Band is { } band)
        {
            where.Add($"band {band.ToString(CultureInfo.InvariantCulture)}");
        }

        if (item.Role is { } role)
        {
            where.Add(role);
        }

        if (item.Domain is { Length: > 0 } domain)
        {
            where.Add(domain);
        }

        return where.Count == 0 ? item.Name : $"{item.Name} ({string.Join(", ", where)})";
    }

    /// <summary>A number in invariant culture, to 12 significant digits so 30.000000000000004 shows as 30.</summary>
    private static string N(double value) => value.ToString("G12", CultureInfo.InvariantCulture);

    private static string Shorten(string text, int length)
    {
        string line = text.ReplaceLineEndings(" ");
        return line.Length <= length ? line : line[..length] + "...";
    }
}
