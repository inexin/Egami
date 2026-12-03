namespace Egami.Metadata;

/// <summary>
/// The affine map from raster space (column, row) to model space (X, Y), in the six numbers GDAL uses: model X is
/// <c>OriginX + column * PixelWidth + row * RowRotation</c> and model Y is <c>OriginY + column * ColumnRotation + row * PixelHeight</c>.
/// A north-up raster has no rotation and a negative <see cref="PixelHeight"/>. Raster space is as the file defines it: with
/// <see cref="GeoRasterSpace.PixelIsPoint"/>, (0, 0) is the first pixel's centre.
/// </summary>
/// <param name="OriginX">Model X of raster position (0, 0).</param>
/// <param name="OriginY">Model Y of raster position (0, 0).</param>
/// <param name="PixelWidth">Model X per column.</param>
/// <param name="PixelHeight">Model Y per row; negative when north is up.</param>
/// <param name="RowRotation">Model X per row; 0 when north is up.</param>
/// <param name="ColumnRotation">Model Y per column; 0 when north is up.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-write"/>
/// </example>
public readonly record struct GeoTransform(double OriginX, double OriginY, double PixelWidth, double PixelHeight, double RowRotation = 0, double ColumnRotation = 0)
{
    /// <summary>
    /// Gets whether the map has no rotation, so GeoTIFF stores it as a tie point and a pixel scale (when it is not also mirrored:
    /// a positive <see cref="PixelWidth"/> and a negative <see cref="PixelHeight"/>).
    /// </summary>
    public bool IsNorthUp => RowRotation == 0 && ColumnRotation == 0;

    /// <summary>Gets whether every number is finite.</summary>
    internal bool IsFinite => double.IsFinite(OriginX) && double.IsFinite(OriginY) && double.IsFinite(PixelWidth) && double.IsFinite(PixelHeight)
        && double.IsFinite(RowRotation) && double.IsFinite(ColumnRotation);

    /// <summary>Returns the model position of a raster position.</summary>
    internal (double X, double Y) Map(double column, double row) =>
        (OriginX + (column * PixelWidth) + (row * RowRotation), OriginY + (column * ColumnRotation) + (row * PixelHeight));
}

/// <summary>
/// A GeoTIFF tie point: raster position (I, J, K) is model position (X, Y, Z). One tie point and a pixel scale give a transform;
/// several without a scale are ground control points.
/// </summary>
/// <param name="I">The raster column.</param>
/// <param name="J">The raster row.</param>
/// <param name="K">The raster height, usually 0.</param>
/// <param name="X">Model X.</param>
/// <param name="Y">Model Y.</param>
/// <param name="Z">Model Z, usually 0.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-read"/>
/// </example>
public readonly record struct GeoTiePoint(double I, double J, double K, double X, double Y, double Z);

/// <summary>One item of GDAL's metadata (the GDAL_METADATA TIFF tag), such as a band's statistics, scale or offset.</summary>
/// <param name="Name">The item's name, such as "STATISTICS_MEAN".</param>
/// <param name="Value">The value, as text.</param>
/// <param name="Band">The zero-based band it belongs to (GDAL's sample attribute), or <see langword="null"/> for the whole dataset.</param>
/// <param name="Role">GDAL's role, such as "scale", "offset" or "description", or <see langword="null"/>.</param>
/// <param name="Domain">GDAL's metadata domain, or <see langword="null"/> for the default one.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-read"/>
/// </example>
public sealed record GdalMetadataItem(string Name, string Value, int? Band = null, string? Role = null, string? Domain = null);
