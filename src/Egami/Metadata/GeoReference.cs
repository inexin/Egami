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

    /// <summary>
    /// Gets GDAL's metadata items (GDAL_METADATA), in file order. Saving them as TIFF throws <see cref="ArgumentException"/> when a
    /// name, value, role or domain holds a character XML cannot hold: a control character other than tab, line feed and carriage
    /// return, U+FFFE, U+FFFF or a surrogate that is not in a pair.
    /// </summary>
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
    /// Gets whether the CRS is one Egami converts to and from latitude and longitude itself: WGS 84 (EPSG:4326), Web Mercator
    /// (EPSG:3857), WGS 84 UTM (EPSG:32601–32660 and 32701–32760) or ETRS89 UTM (EPSG:25828–25838), in metres or degrees.
    /// </summary>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-latlong"/>
    /// </example>
    public bool SupportsLatLong => GeoProjection.For(this) is not null;

    /// <summary>
    /// Returns the model position of a pixel position. Pixel coordinates count from the image's top-left corner, so pixel
    /// (i, j) covers (i, j) to (i + 1, j + 1) and its centre is (i + 0.5, j + 0.5), as GDAL counts them; for a PixelIsPoint
    /// raster the half pixel between that and raster space is applied. With no <see cref="Transform"/>, three or more ground
    /// control points that are not on one line give a least-squares affine fit (exact for three), which is approximate
    /// between them.
    /// </summary>
    /// <param name="x">The pixel X, from the left edge.</param>
    /// <param name="y">The pixel Y, from the top edge.</param>
    /// <returns>The model position, or <see langword="null"/> when there is no transform and too few ground control points.</returns>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-coordinates"/>
    /// </example>
    public GeoPoint? PixelToModel(double x, double y)
    {
        if (EffectiveTransform() is not GeoTransform t)
        {
            return null;
        }

        double shift = PixelShift;
        return t.Apply(x + shift, y + shift);
    }

    /// <summary>
    /// Returns the pixel position of a model position, the inverse of <see cref="PixelToModel"/>: pixel (i, j)'s centre is at
    /// (i + 0.5, j + 0.5). A position outside the image gives pixel coordinates outside it.
    /// </summary>
    /// <param name="x">Model X: easting, or longitude.</param>
    /// <param name="y">Model Y: northing, or latitude.</param>
    /// <returns>
    /// The pixel position, or <see langword="null"/> when there is no transform (and too few ground control points) or the
    /// transform cannot be inverted.
    /// </returns>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-coordinates"/>
    /// </example>
    public GeoPoint? ModelToPixel(double x, double y)
    {
        if (EffectiveTransform()?.Invert() is not GeoTransform inverse)
        {
            return null;
        }

        GeoPoint raster = inverse.Apply(x, y);
        double shift = PixelShift;
        return new GeoPoint(raster.X - shift, raster.Y - shift);
    }

    /// <summary>Returns the model rectangle that holds a raster of <paramref name="width"/> × <paramref name="height"/> pixels: the least and greatest X and Y of its four outer corners.</summary>
    /// <param name="width">The raster's width in pixels.</param>
    /// <param name="height">The raster's height in pixels.</param>
    /// <returns>The bounds, or <see langword="null"/> when there is no transform and too few ground control points.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is negative.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-coordinates"/>
    /// </example>
    public GeoBounds? ModelBounds(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(width);
        ArgumentOutOfRangeException.ThrowIfNegative(height);
        if (PixelToModel(0, 0) is not GeoPoint a)
        {
            return null;
        }

        GeoPoint b = PixelToModel(width, 0)!.Value, c = PixelToModel(0, height)!.Value, d = PixelToModel(width, height)!.Value;
        return new GeoBounds(
            Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)),
            Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)),
            Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)),
            Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)));
    }

    /// <summary>
    /// Returns the latitude and longitude of a model position, when the CRS is built in (see <see cref="SupportsLatLong"/>).
    /// UTM uses Krüger's series to sixth order (Karney 2011), accurate to well under a millimetre in the zone; ETRS89 is taken
    /// as WGS 84, which it is to under a metre in Europe: no datum shift is made.
    /// </summary>
    /// <param name="model">The model position, as <see cref="PixelToModel"/> gives it.</param>
    /// <returns>The latitude and longitude in degrees, or <see langword="null"/> when the CRS is not built in.</returns>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-latlong"/>
    /// </example>
    public GeoLatLong? ToLatLong(GeoPoint model) => GeoProjection.For(this)?.Inverse(model.X, model.Y);

    /// <summary>
    /// Returns the model position of a latitude and longitude, when the CRS is built in (see <see cref="SupportsLatLong"/>). Web
    /// Mercator clamps latitudes to ±85.0511° (where its map is square); UTM accepts points outside the zone, less accurately
    /// the farther they are.
    /// </summary>
    /// <param name="latitude">Degrees north, −90 to 90.</param>
    /// <param name="longitude">Degrees east.</param>
    /// <returns>The model position, or <see langword="null"/> when the CRS is not built in.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="latitude"/> is outside −90 to 90, or either value is not finite.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="geotiff-latlong"/>
    /// </example>
    public GeoPoint? FromLatLong(double latitude, double longitude)
    {
        if (!double.IsFinite(latitude) || latitude is < -90 or > 90)
        {
            throw new ArgumentOutOfRangeException(nameof(latitude), latitude, "The latitude must be between -90 and 90 degrees.");
        }

        if (!double.IsFinite(longitude))
        {
            throw new ArgumentOutOfRangeException(nameof(longitude), longitude, "The longitude must be finite.");
        }

        return GeoProjection.For(this)?.Forward(latitude, longitude);
    }

    /// <summary>
    /// Returns a reference placed by a world file: its transform, with PixelIsArea raster space and no CRS, since a world file
    /// carries none (set <see cref="Crs"/> if you know it).
    /// </summary>
    /// <param name="worldFile">The world file.</param>
    /// <returns>The reference.</returns>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/Tiff.cs" region="world-files"/>
    /// </example>
    public static GeoReference FromWorldFile(WorldFile worldFile)
    {
        ArgumentNullException.ThrowIfNull(worldFile);
        GeoReference reference = new() { Transform = worldFile.ToGeoTransform() };
        reference.RasterSpace = GeoRasterSpace.PixelIsArea;
        return reference;
    }

    // Pixel coordinates (top-left corner at 0) to raster space: PixelIsPoint puts the first pixel's centre at 0.
    private double PixelShift => RasterSpace == GeoRasterSpace.PixelIsPoint ? -0.5 : 0;

    /// <summary>The transform, or one fitted to three or more ground control points by least squares; null when there is neither.</summary>
    internal GeoTransform? EffectiveTransform()
    {
        if (Transform is GeoTransform t)
        {
            return t;
        }

        int count = TiePoints.Count;
        if (count < 3)
        {
            return null;
        }

        // Model X and Y are each an affine function of (I, J); centring on the means keeps the normal equations well conditioned.
        double mi = 0, mj = 0, mx = 0, my = 0;
        foreach (GeoTiePoint p in TiePoints)
        {
            mi += p.I;
            mj += p.J;
            mx += p.X;
            my += p.Y;
        }

        mi /= count;
        mj /= count;
        mx /= count;
        my /= count;
        double sii = 0, sij = 0, sjj = 0, six = 0, sjx = 0, siy = 0, sjy = 0;
        foreach (GeoTiePoint p in TiePoints)
        {
            double di = p.I - mi, dj = p.J - mj, dx = p.X - mx, dy = p.Y - my;
            sii += di * di;
            sij += di * dj;
            sjj += dj * dj;
            six += di * dx;
            sjx += dj * dx;
            siy += di * dy;
            sjy += dj * dy;
        }

        double det = (sii * sjj) - (sij * sij);
        if (!(Math.Abs(det) > 1e-12 * Math.Max(1, sii * sjj)))
        {
            // The points lie on one line (or on one point): no plane fits them.
            return null;
        }

        double pixelWidth = ((six * sjj) - (sjx * sij)) / det, rowRotation = ((sjx * sii) - (six * sij)) / det;
        double columnRotation = ((siy * sjj) - (sjy * sij)) / det, pixelHeight = ((sjy * sii) - (siy * sij)) / det;
        GeoTransform fit = new(mx - (pixelWidth * mi) - (rowRotation * mj), my - (columnRotation * mi) - (pixelHeight * mj), pixelWidth, pixelHeight, rowRotation, columnRotation);
        return fit.IsFinite ? fit : null;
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
