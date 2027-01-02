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
    /// Returns the CRS of an EPSG code, telling geographic from projected by EPSG's numbering without a database: codes 4001 to
    /// 4999 are taken as geographic, except the projected CRSs EPSG numbers among them (such as 4647, a UTM zone), and every
    /// other code as projected. Use <see cref="Geographic(int)"/> or <see cref="Projected(int)"/> for a code outside that rule,
    /// such as a geographic CRS numbered below 4000.
    /// </summary>
    /// <param name="epsg">The EPSG code, from 1 to 65535.</param>
    /// <returns>The CRS.</returns>
    public static GeoCrs FromEpsg(int epsg) =>
        epsg is >= 4001 and <= 4999 && !IsProjectedAmongGeographic(epsg) ? Geographic(epsg) : Projected(epsg);

    // The projected CRSs numbered 4001 to 4999, deprecated ones included: the codes the EPSG registry (apps.epsg.org) gave as
    // "projected" when each code of the range was looked up on 2027-01-02.
    private static bool IsProjectedAmongGeographic(int epsg) => epsg is
        4026 or (>= 4037 and <= 4038) or (>= 4048 and <= 4051) or (>= 4056 and <= 4063) or 4071
        or (>= 4082 and <= 4083) or (>= 4087 and <= 4088) or (>= 4093 and <= 4096) or 4217 or (>= 4390 and <= 4415)
        or (>= 4417 and <= 4434) or (>= 4437 and <= 4439) or (>= 4455 and <= 4457) or 4462 or 4467 or 4471 or 4474
        or (>= 4484 and <= 4489) or (>= 4491 and <= 4554) or 4559 or (>= 4568 and <= 4589) or 4647
        or (>= 4652 and <= 4656) or (>= 4766 and <= 4800) or 4812 or 4822 or 4826 or 4839 or (>= 4855 and <= 4880);

    private static int Check(int epsg)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(epsg, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(epsg, ushort.MaxValue);
        return epsg;
    }
}
