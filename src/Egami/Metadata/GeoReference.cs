namespace Egami.Metadata;

/// <summary>
/// Where a raster lies on the Earth: the map from pixels to model coordinates, the coordinate reference system, and the GeoKeys
/// and GDAL tags that came with it. TIFF reads and writes it as GeoTIFF; formats without geo support report it as lost on save.
/// <see cref="Keys"/> holds every GeoKey; <see cref="RasterSpace"/> and <see cref="Crs"/> read and write their keys there, so the
/// keys are the one record a save writes.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-read"/>
/// </example>
public sealed class GeoReference
{
    /// <summary>Gets or sets the map from raster space to model space, or <see langword="null"/> when there is none, as with ground control points only.</summary>
    public GeoTransform? Transform { get; set; }

    /// <summary>
    /// Gets the tie points as read. With a <see cref="Transform"/>, a save writes the transform and keeps only the first tie point's
    /// raster position; without one, every tie point is written as a ground control point.
    /// </summary>
    public IList<GeoTiePoint> TiePoints { get; } = [];

    /// <summary>Gets every GeoKey, private and unknown keys included. A save writes them sorted by id.</summary>
    public IList<GeoKey> Keys { get; } = [];

    /// <summary>
    /// Gets or sets the GeoKey version, as GeoTIFF's KeyRevision and MinorRevision: 1.0 or 1.1. A loaded file keeps its own;
    /// <see langword="null"/> writes 1.0, or 1.1 when there is a vertical CRS.
    /// </summary>
    public Version? Version { get; set; }

    /// <summary>Gets or sets the value that marks pixels with no data (GDAL_NODATA), NaN and infinities included, or <see langword="null"/>.</summary>
    public double? NoData { get; set; }

    /// <summary>Gets GDAL's metadata items (GDAL_METADATA), in file order.</summary>
    public IList<GdalMetadataItem> GdalMetadata { get; } = [];

    /// <summary>Gets or sets whether a pixel is an area or a point, from GTRasterTypeGeoKey; <see cref="GeoRasterSpace.PixelIsArea"/> when the key is missing.</summary>
    public GeoRasterSpace RasterSpace
    {
        get => Find(GeoKeyIds.RasterType)?.Code == 2 ? GeoRasterSpace.PixelIsPoint : GeoRasterSpace.PixelIsArea;
        set => SetKey(GeoKey.FromShort(GeoKeyIds.RasterType, (ushort)(value == GeoRasterSpace.PixelIsPoint ? 2 : 1)));
    }

    /// <summary>
    /// Gets or sets the coordinate reference system, read from <see cref="Keys"/>. Setting it changes only the keys whose value
    /// differs; a new projected, geodetic or vertical CRS code also drops the keys that defined the old one (projection
    /// parameters, datum, ellipsoid, prime meridian), while other keys stay.
    /// </summary>
    public GeoCrs Crs
    {
        get => new((GeoModelType)(Find(GeoKeyIds.ModelType)?.Code ?? 0))
        {
            ProjectedCrs = Find(GeoKeyIds.ProjectedCrs)?.Code,
            GeodeticCrs = Find(GeoKeyIds.GeodeticCrs)?.Code,
            VerticalCrs = Find(GeoKeyIds.VerticalCrs)?.Code,
            Citation = Find(GeoKeyIds.Citation)?.Text,
            GeodeticCitation = Find(GeoKeyIds.GeodeticCitation)?.Text,
            ProjectedCitation = Find(GeoKeyIds.ProjectedCitation)?.Text,
            VerticalCitation = Find(GeoKeyIds.VerticalCitation)?.Text,
            LinearUnits = Find(GeoKeyIds.ProjLinearUnits)?.Code,
            AngularUnits = Find(GeoKeyIds.GeogAngularUnits)?.Code,
            VerticalUnits = Find(GeoKeyIds.VerticalUnits)?.Code,
        };

        set
        {
            ArgumentNullException.ThrowIfNull(value);
            GeoCrs old = Crs;
            if (value.ProjectedCrs != old.ProjectedCrs)
            {
                RemoveKeys(id => id is >= GeoKeyIds.Projection and <= 3199 and not GeoKeyIds.ProjLinearUnits);
            }

            if (value.GeodeticCrs != old.GeodeticCrs)
            {
                RemoveKeys(id => id is >= GeoKeyIds.GeodeticDatum and <= 2199 and not GeoKeyIds.GeogAngularUnits);
            }

            if (value.VerticalCrs != old.VerticalCrs)
            {
                RemoveKeys(id => id == GeoKeyIds.VerticalDatum);
            }

            Short(GeoKeyIds.ModelType, value.ModelType == GeoModelType.Unknown ? null : (int)value.ModelType, old.ModelType == GeoModelType.Unknown ? null : (int)old.ModelType);
            Short(GeoKeyIds.ProjectedCrs, value.ProjectedCrs, old.ProjectedCrs);
            Short(GeoKeyIds.GeodeticCrs, value.GeodeticCrs, old.GeodeticCrs);
            Short(GeoKeyIds.VerticalCrs, value.VerticalCrs, old.VerticalCrs);
            Short(GeoKeyIds.ProjLinearUnits, value.LinearUnits, old.LinearUnits);
            Short(GeoKeyIds.GeogAngularUnits, value.AngularUnits, old.AngularUnits);
            Short(GeoKeyIds.VerticalUnits, value.VerticalUnits, old.VerticalUnits);
            Text(GeoKeyIds.Citation, value.Citation, old.Citation);
            Text(GeoKeyIds.GeodeticCitation, value.GeodeticCitation, old.GeodeticCitation);
            Text(GeoKeyIds.ProjectedCitation, value.ProjectedCitation, old.ProjectedCitation);
            Text(GeoKeyIds.VerticalCitation, value.VerticalCitation, old.VerticalCitation);

            void Short(int id, int? now, int? was)
            {
                if (now != was)
                {
                    if (now is int code)
                    {
                        ArgumentOutOfRangeException.ThrowIfLessThan(code, 0);
                        ArgumentOutOfRangeException.ThrowIfGreaterThan(code, ushort.MaxValue);
                        SetKey(GeoKey.FromShort(id, (ushort)code));
                    }
                    else
                    {
                        RemoveKeys(k => k == id);
                    }
                }
            }

            void Text(int id, string? now, string? was)
            {
                if (now != was)
                {
                    if (now is not null)
                    {
                        SetKey(GeoKey.FromText(id, now));
                    }
                    else
                    {
                        RemoveKeys(k => k == id);
                    }
                }
            }
        }
    }

    /// <summary>Gets the pixel scale as read (ModelPixelScale), so a save writes it back unchanged while the transform is.</summary>
    internal double[]? StoredScale { get; set; }

    /// <summary>Gets the matrix as read (ModelTransformation), so a save writes it back unchanged while the transform is.</summary>
    internal double[]? StoredMatrix { get; set; }

    /// <summary>Gets the GDAL_NODATA text as read, written back while <see cref="NoData"/> still reads from it.</summary>
    internal string? NoDataText { get; set; }

    /// <summary>Gets the GDAL_METADATA XML as read, written back while <see cref="GdalMetadata"/> still holds <see cref="GdalItemsRead"/>.</summary>
    internal string? GdalXml { get; set; }

    /// <summary>Gets the items <see cref="GdalXml"/> gave.</summary>
    internal GdalMetadataItem[]? GdalItemsRead { get; set; }

    /// <summary>Returns a reference for a new file: a transform, a CRS and <see cref="GeoRasterSpace.PixelIsArea"/>.</summary>
    /// <param name="transform">The map from pixels to model coordinates.</param>
    /// <param name="crs">The coordinate reference system, such as <c>GeoCrs.FromEpsg(32633)</c>.</param>
    /// <returns>The reference.</returns>
    public static GeoReference FromTransform(GeoTransform transform, GeoCrs crs)
    {
        GeoReference reference = new() { Transform = transform };
        reference.Crs = crs;
        reference.RasterSpace = GeoRasterSpace.PixelIsArea;
        return reference;
    }

    /// <summary>Returns the key with an id, or <see langword="null"/>.</summary>
    /// <param name="id">The key's id, such as <see cref="GeoKeyIds.ProjectedCrs"/>.</param>
    /// <returns>The key.</returns>
    public GeoKey? Find(int id)
    {
        foreach (GeoKey key in Keys)
        {
            if (key.Id == id)
            {
                return key;
            }
        }

        return null;
    }

    /// <summary>Puts a key in place of the one with its id, or adds it in id order.</summary>
    /// <param name="key">The key.</param>
    public void SetKey(GeoKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        int at = 0;
        for (int i = 0; i < Keys.Count; i++)
        {
            if (Keys[i].Id == key.Id)
            {
                Keys[i] = key;
                return;
            }

            if (Keys[i].Id < key.Id)
            {
                at = i + 1;
            }
        }

        Keys.Insert(at, key);
    }

    private void RemoveKeys(Func<int, bool> which)
    {
        for (int i = Keys.Count - 1; i >= 0; i--)
        {
            if (which(Keys[i].Id))
            {
                Keys.RemoveAt(i);
            }
        }
    }

    /// <summary>Returns a deep copy.</summary>
    /// <returns>The copy.</returns>
    public GeoReference Copy()
    {
        GeoReference copy = new()
        {
            Transform = Transform,
            Version = Version,
            NoData = NoData,
            StoredScale = StoredScale,
            StoredMatrix = StoredMatrix,
            NoDataText = NoDataText,
            GdalXml = GdalXml,
            GdalItemsRead = GdalItemsRead,
        };
        foreach (GeoTiePoint point in TiePoints)
        {
            copy.TiePoints.Add(point);
        }

        foreach (GeoKey key in Keys)
        {
            copy.Keys.Add(key);
        }

        foreach (GdalMetadataItem item in GdalMetadata)
        {
            copy.GdalMetadata.Add(item);
        }

        return copy;
    }

    /// <summary>
    /// Returns the reference of a raster that covers the same ground with each pixel <paramref name="scaleX"/> by
    /// <paramref name="scaleY"/> of this one's, as a reduced-resolution page does.
    /// </summary>
    internal GeoReference Scaled(double scaleX, double scaleY)
    {
        GeoReference scaled = Copy();
        scaled.StoredScale = null;
        scaled.StoredMatrix = null;
        bool point = RasterSpace == GeoRasterSpace.PixelIsPoint;

        // A point raster's first sample is the centre of the block of source pixels it stands for.
        double shiftX = point ? (scaleX - 1) / 2 : 0;
        double shiftY = point ? (scaleY - 1) / 2 : 0;
        if (Transform is GeoTransform t)
        {
            (double x, double y) = t.Map(shiftX, shiftY);
            scaled.Transform = new GeoTransform(x, y, t.PixelWidth * scaleX, t.PixelHeight * scaleY, t.RowRotation * scaleY, t.ColumnRotation * scaleX);
        }

        scaled.TiePoints.Clear();
        foreach (GeoTiePoint p in TiePoints)
        {
            scaled.TiePoints.Add(p with { I = (p.I - shiftX) / scaleX, J = (p.J - shiftY) / scaleY });
        }

        return scaled;
    }
}
