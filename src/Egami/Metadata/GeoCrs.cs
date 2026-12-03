namespace Egami.Metadata;

/// <summary>The kind of model space a geo-referenced raster maps to (GeoTIFF's GTModelTypeGeoKey).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-read"/>
/// </example>
public enum GeoModelType
{
    /// <summary>The file does not say (0, or no key).</summary>
    Unknown = 0,

    /// <summary>A projected CRS: easting and northing in a linear unit (1).</summary>
    Projected = 1,

    /// <summary>A geographic CRS: longitude and latitude (2).</summary>
    Geographic = 2,

    /// <summary>A geocentric CRS: X, Y and Z from the Earth's centre (3).</summary>
    Geocentric = 3,

    /// <summary>A model space the file defines itself (32767).</summary>
    UserDefined = 32767,
}

/// <summary>
/// What a pixel is in a geo-referenced raster (GeoTIFF's GTRasterTypeGeoKey): an area, so raster position (0, 0) is the outer
/// corner of the first pixel, or a point, so (0, 0) is the first pixel's centre.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-read"/>
/// </example>
public enum GeoRasterSpace
{
    /// <summary>Each pixel covers an area; the default when the file does not say (1).</summary>
    PixelIsArea = 1,

    /// <summary>Each pixel is a sample at a point, as elevation models often are (2).</summary>
    PixelIsPoint = 2,
}

/// <summary>
/// The coordinate reference system of a geo-referenced raster, as its GeoKeys give it: the model type, the EPSG codes of the
/// projected, geodetic and vertical CRS, their citations and units. A code of 32767 means the CRS is user-defined by further keys,
/// which stay in <see cref="GeoReference.Keys"/>. Egami has no EPSG database: codes are kept and written as they are.
/// </summary>
/// <param name="ModelType">The kind of model space.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-write"/>
/// </example>
public sealed record GeoCrs(GeoModelType ModelType)
{
    /// <summary>Gets the projected CRS's EPSG code (ProjectedCRSGeoKey), or <see langword="null"/>.</summary>
    public int? ProjectedCrs { get; init; }

    /// <summary>Gets the geodetic (geographic) CRS's EPSG code (GeodeticCRSGeoKey), or <see langword="null"/>.</summary>
    public int? GeodeticCrs { get; init; }

    /// <summary>Gets the vertical CRS's EPSG code (VerticalGeoKey), or <see langword="null"/>.</summary>
    public int? VerticalCrs { get; init; }

    /// <summary>Gets the text describing the whole reference (GTCitationGeoKey), or <see langword="null"/>.</summary>
    public string? Citation { get; init; }

    /// <summary>Gets the geodetic CRS's citation (GeodeticCitationGeoKey), or <see langword="null"/>.</summary>
    public string? GeodeticCitation { get; init; }

    /// <summary>Gets the projected CRS's citation (ProjectedCitationGeoKey), or <see langword="null"/>.</summary>
    public string? ProjectedCitation { get; init; }

    /// <summary>Gets the vertical CRS's citation (VerticalCitationGeoKey), or <see langword="null"/>.</summary>
    public string? VerticalCitation { get; init; }

    /// <summary>Gets the projected CRS's linear unit code (ProjLinearUnitsGeoKey, 9001 for meters), or <see langword="null"/>.</summary>
    public int? LinearUnits { get; init; }

    /// <summary>Gets the geodetic CRS's angular unit code (GeogAngularUnitsGeoKey, 9102 for degrees), or <see langword="null"/>.</summary>
    public int? AngularUnits { get; init; }

    /// <summary>Gets the vertical CRS's unit code (VerticalUnitsGeoKey), or <see langword="null"/>.</summary>
    public int? VerticalUnits { get; init; }

    /// <summary>Returns a projected CRS given by its EPSG code, such as 32633 for WGS 84 / UTM zone 33N.</summary>
    /// <param name="epsg">The EPSG code, from 1 to 65535.</param>
    /// <returns>The CRS.</returns>
    public static GeoCrs Projected(int epsg) => new(GeoModelType.Projected) { ProjectedCrs = Check(epsg) };

    /// <summary>Returns a geographic CRS given by its EPSG code, such as 4326 for WGS 84.</summary>
    /// <param name="epsg">The EPSG code, from 1 to 65535.</param>
    /// <returns>The CRS.</returns>
    public static GeoCrs Geographic(int epsg) => new(GeoModelType.Geographic) { GeodeticCrs = Check(epsg) };

    /// <summary>
    /// Returns the CRS of an EPSG code, telling geographic from projected by EPSG's ranges without a database: codes 4001 to 4999
    /// are taken as geographic, every other code as projected. Use <see cref="Geographic(int)"/> or <see cref="Projected(int)"/>
    /// for a code outside that rule, such as a geographic CRS numbered below 4000.
    /// </summary>
    /// <param name="epsg">The EPSG code, from 1 to 65535.</param>
    /// <returns>The CRS.</returns>
    public static GeoCrs FromEpsg(int epsg) => epsg is >= 4001 and <= 4999 ? Geographic(epsg) : Projected(epsg);

    private static int Check(int epsg)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(epsg, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(epsg, ushort.MaxValue);
        return epsg;
    }
}
