using System.Globalization;

namespace Egami.Metadata;

/// <summary>What kind of values a <see cref="GeoKey"/> holds, which decides where GeoTIFF stores it.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-read"/>
/// </example>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "These are GeoTIFF's value kinds.")]
public enum GeoKeyType
{
    /// <summary>16-bit unsigned integers: codes, such as an EPSG code or a unit code.</summary>
    Short,

    /// <summary>Double-precision numbers, such as a projection parameter.</summary>
    Double,

    /// <summary>Text, such as a citation.</summary>
    Ascii,
}

/// <summary>
/// One GeoKey of a geo-referenced raster: its id (see <see cref="GeoKeyIds"/>) and its values, which are codes, numbers or text.
/// Keys Egami does not name, private keys included, are kept as read so a save writes them back.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-read"/>
/// </example>
public sealed class GeoKey : IEquatable<GeoKey>
{
    private readonly ushort[] _shorts;
    private readonly double[] _doubles;

    private GeoKey(int id, GeoKeyType type, ushort[] shorts, double[] doubles, string? text)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(id, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(id, ushort.MaxValue);
        Id = id;
        Type = type;
        _shorts = shorts;
        _doubles = doubles;
        Text = text;
    }

    /// <summary>Gets the key's id, from 1 to 65535.</summary>
    public int Id { get; }

    /// <summary>Gets what kind of values the key holds.</summary>
    public GeoKeyType Type { get; }

    /// <summary>Gets the codes of a <see cref="GeoKeyType.Short"/> key; empty for other kinds.</summary>
    public IReadOnlyList<ushort> Shorts => _shorts;

    /// <summary>Gets the numbers of a <see cref="GeoKeyType.Double"/> key; empty for other kinds.</summary>
    public IReadOnlyList<double> Doubles => _doubles;

    /// <summary>Gets the text of an <see cref="GeoKeyType.Ascii"/> key, without GeoTIFF's '|' terminator; <see langword="null"/> for other kinds.</summary>
    public string? Text { get; }

    /// <summary>Gets the first code of a <see cref="GeoKeyType.Short"/> key, or <see langword="null"/>.</summary>
    public int? Code => Type == GeoKeyType.Short && _shorts.Length > 0 ? _shorts[0] : null;

    /// <summary>Gets the first number of a <see cref="GeoKeyType.Double"/> key, or <see langword="null"/>.</summary>
    public double? Number => Type == GeoKeyType.Double && _doubles.Length > 0 ? _doubles[0] : null;

    /// <summary>Returns a key that holds one code.</summary>
    /// <param name="id">The key's id.</param>
    /// <param name="value">The code.</param>
    /// <returns>The key.</returns>
    public static GeoKey FromShort(int id, ushort value) => new(id, GeoKeyType.Short, [value], [], null);

    /// <summary>Returns a key that holds codes.</summary>
    /// <param name="id">The key's id.</param>
    /// <param name="values">The codes, at least one.</param>
    /// <returns>The key.</returns>
    public static GeoKey FromShorts(int id, params ReadOnlySpan<ushort> values)
    {
        if (values.IsEmpty)
        {
            throw new ArgumentException("A key holds at least one value.", nameof(values));
        }

        return new(id, GeoKeyType.Short, values.ToArray(), [], null);
    }

    /// <summary>Returns a key that holds numbers.</summary>
    /// <param name="id">The key's id.</param>
    /// <param name="values">The numbers, at least one.</param>
    /// <returns>The key.</returns>
    public static GeoKey FromDoubles(int id, params ReadOnlySpan<double> values)
    {
        if (values.IsEmpty)
        {
            throw new ArgumentException("A key holds at least one value.", nameof(values));
        }

        return new(id, GeoKeyType.Double, [], values.ToArray(), null);
    }

    /// <summary>Returns a key that holds text.</summary>
    /// <param name="id">The key's id.</param>
    /// <param name="text">The text: Latin-1 characters with no NUL.</param>
    /// <returns>The key.</returns>
    public static GeoKey FromText(int id, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (char c in text)
        {
            if (c is '\0' or > 'ÿ')
            {
                throw new ArgumentException("GeoKey text is Latin-1 with no NUL character.", nameof(text));
            }
        }

        return new(id, GeoKeyType.Ascii, [], [], text);
    }

    /// <inheritdoc/>
    public bool Equals(GeoKey? other)
    {
        return other is not null && Id == other.Id && Type == other.Type && _shorts.AsSpan().SequenceEqual(other._shorts)
            && Same(_doubles, other._doubles) && Text == other.Text;

        // Bit for bit, so NaN equals NaN and a key compares equal to its copy.
        static bool Same(double[] a, double[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Length; i++)
            {
                if (BitConverter.DoubleToInt64Bits(a[i]) != BitConverter.DoubleToInt64Bits(b[i]))
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as GeoKey);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Id, Type, _shorts.Length > 0 ? _shorts[0] : 0, _doubles.Length > 0 ? _doubles[0] : 0, Text);

    /// <summary>Returns the key's id and values, such as "3072 = 32633".</summary>
    /// <returns>The text.</returns>
    public override string ToString() => Type switch
    {
        GeoKeyType.Short => $"{Id} = {string.Join(", ", _shorts)}",
        GeoKeyType.Double => $"{Id} = {string.Join(", ", _doubles.Select(d => d.ToString("R", CultureInfo.InvariantCulture)))}",
        _ => $"{Id} = \"{Text}\"",
    };
}

/// <summary>
/// The ids of the GeoKeys OGC GeoTIFF 1.1 (OGC 19-008r4) defines, named as 1.1 names them; the 1.0 name follows where it differs.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-read"/>
/// </example>
public static class GeoKeyIds
{
    /// <summary>GTModelTypeGeoKey: the kind of model space, see <see cref="GeoModelType"/>.</summary>
    public const int ModelType = 1024;

    /// <summary>GTRasterTypeGeoKey: whether a pixel is an area or a point, see <see cref="GeoRasterSpace"/>.</summary>
    public const int RasterType = 1025;

    /// <summary>GTCitationGeoKey: text describing the whole reference.</summary>
    public const int Citation = 1026;

    /// <summary>GeodeticCRSGeoKey (1.0: GeographicTypeGeoKey): the geodetic CRS's EPSG code, or 32767 for user-defined.</summary>
    public const int GeodeticCrs = 2048;

    /// <summary>GeodeticCitationGeoKey (1.0: GeogCitationGeoKey).</summary>
    public const int GeodeticCitation = 2049;

    /// <summary>GeodeticDatumGeoKey (1.0: GeogGeodeticDatumGeoKey).</summary>
    public const int GeodeticDatum = 2050;

    /// <summary>PrimeMeridianGeoKey (1.0: GeogPrimeMeridianGeoKey).</summary>
    public const int PrimeMeridian = 2051;

    /// <summary>GeogLinearUnitsGeoKey.</summary>
    public const int GeogLinearUnits = 2052;

    /// <summary>GeogLinearUnitSizeGeoKey: a user-defined linear unit in meters.</summary>
    public const int GeogLinearUnitSize = 2053;

    /// <summary>GeogAngularUnitsGeoKey.</summary>
    public const int GeogAngularUnits = 2054;

    /// <summary>GeogAngularUnitSizeGeoKey: a user-defined angular unit in radians.</summary>
    public const int GeogAngularUnitSize = 2055;

    /// <summary>EllipsoidGeoKey (1.0: GeogEllipsoidGeoKey).</summary>
    public const int Ellipsoid = 2056;

    /// <summary>EllipsoidSemiMajorAxisGeoKey (1.0: GeogSemiMajorAxisGeoKey).</summary>
    public const int EllipsoidSemiMajorAxis = 2057;

    /// <summary>EllipsoidSemiMinorAxisGeoKey (1.0: GeogSemiMinorAxisGeoKey).</summary>
    public const int EllipsoidSemiMinorAxis = 2058;

    /// <summary>EllipsoidInvFlatteningGeoKey (1.0: GeogInvFlatteningGeoKey).</summary>
    public const int EllipsoidInvFlattening = 2059;

    /// <summary>GeogAzimuthUnitsGeoKey.</summary>
    public const int GeogAzimuthUnits = 2060;

    /// <summary>PrimeMeridianLongitudeGeoKey (1.0: GeogPrimeMeridianLongGeoKey).</summary>
    public const int PrimeMeridianLongitude = 2061;

    /// <summary>ProjectedCRSGeoKey (1.0: ProjectedCSTypeGeoKey): the projected CRS's EPSG code, or 32767 for user-defined.</summary>
    public const int ProjectedCrs = 3072;

    /// <summary>ProjectedCitationGeoKey (1.0: PCSCitationGeoKey).</summary>
    public const int ProjectedCitation = 3073;

    /// <summary>ProjectionGeoKey.</summary>
    public const int Projection = 3074;

    /// <summary>ProjMethodGeoKey (1.0: ProjCoordTransGeoKey).</summary>
    public const int ProjMethod = 3075;

    /// <summary>ProjLinearUnitsGeoKey.</summary>
    public const int ProjLinearUnits = 3076;

    /// <summary>ProjLinearUnitSizeGeoKey: a user-defined linear unit in meters.</summary>
    public const int ProjLinearUnitSize = 3077;

    /// <summary>ProjStdParallel1GeoKey (1.0: ProjStdParallelGeoKey).</summary>
    public const int ProjStdParallel1 = 3078;

    /// <summary>ProjStdParallel2GeoKey.</summary>
    public const int ProjStdParallel2 = 3079;

    /// <summary>ProjNatOriginLongGeoKey (1.0: ProjOriginLongGeoKey).</summary>
    public const int ProjNatOriginLong = 3080;

    /// <summary>ProjNatOriginLatGeoKey (1.0: ProjOriginLatGeoKey).</summary>
    public const int ProjNatOriginLat = 3081;

    /// <summary>ProjFalseEastingGeoKey.</summary>
    public const int ProjFalseEasting = 3082;

    /// <summary>ProjFalseNorthingGeoKey.</summary>
    public const int ProjFalseNorthing = 3083;

    /// <summary>ProjFalseOriginLongGeoKey.</summary>
    public const int ProjFalseOriginLong = 3084;

    /// <summary>ProjFalseOriginLatGeoKey.</summary>
    public const int ProjFalseOriginLat = 3085;

    /// <summary>ProjFalseOriginEastingGeoKey.</summary>
    public const int ProjFalseOriginEasting = 3086;

    /// <summary>ProjFalseOriginNorthingGeoKey.</summary>
    public const int ProjFalseOriginNorthing = 3087;

    /// <summary>ProjCenterLongGeoKey.</summary>
    public const int ProjCenterLong = 3088;

    /// <summary>ProjCenterLatGeoKey.</summary>
    public const int ProjCenterLat = 3089;

    /// <summary>ProjCenterEastingGeoKey.</summary>
    public const int ProjCenterEasting = 3090;

    /// <summary>ProjCenterNorthingGeoKey.</summary>
    public const int ProjCenterNorthing = 3091;

    /// <summary>ProjScaleAtNatOriginGeoKey (1.0: ProjScaleAtOriginGeoKey).</summary>
    public const int ProjScaleAtNatOrigin = 3092;

    /// <summary>ProjScaleAtCenterGeoKey.</summary>
    public const int ProjScaleAtCenter = 3093;

    /// <summary>ProjAzimuthAngleGeoKey.</summary>
    public const int ProjAzimuthAngle = 3094;

    /// <summary>ProjStraightVertPoleLongGeoKey.</summary>
    public const int ProjStraightVertPoleLong = 3095;

    /// <summary>VerticalGeoKey (1.0: VerticalCSTypeGeoKey): the vertical CRS's EPSG code, or 32767 for user-defined.</summary>
    public const int VerticalCrs = 4096;

    /// <summary>VerticalCitationGeoKey.</summary>
    public const int VerticalCitation = 4097;

    /// <summary>VerticalDatumGeoKey.</summary>
    public const int VerticalDatum = 4098;

    /// <summary>VerticalUnitsGeoKey.</summary>
    public const int VerticalUnits = 4099;
}
