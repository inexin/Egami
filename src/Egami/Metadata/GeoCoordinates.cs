namespace Egami.Metadata;

/// <summary>A position in model space: projected easting and northing, or longitude (X) and latitude (Y) in degrees for a geographic CRS.</summary>
/// <param name="X">Model X: easting, or longitude.</param>
/// <param name="Y">Model Y: northing, or latitude.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-coordinates"/>
/// </example>
public readonly record struct GeoPoint(double X, double Y);

/// <summary>A latitude and longitude in degrees, north and east positive.</summary>
/// <param name="Latitude">Degrees north of the equator, −90 to 90.</param>
/// <param name="Longitude">Degrees east of Greenwich.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-coordinates"/>
/// </example>
public readonly record struct GeoLatLong(double Latitude, double Longitude);

/// <summary>The smallest model-space rectangle that holds a raster: its four corners' least and greatest X and Y.</summary>
/// <param name="MinX">The least model X.</param>
/// <param name="MinY">The least model Y.</param>
/// <param name="MaxX">The greatest model X.</param>
/// <param name="MaxY">The greatest model Y.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-coordinates"/>
/// </example>
public readonly record struct GeoBounds(double MinX, double MinY, double MaxX, double MaxY);
