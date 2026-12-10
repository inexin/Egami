namespace Egami.Metadata;

/// <summary>
/// The coordinate systems Egami converts to and from latitude and longitude without an EPSG database: WGS 84 geographic
/// (EPSG:4326), Web Mercator (EPSG:3857), WGS 84 UTM (EPSG:32601–32660 north, 32701–32760 south) and ETRS89 UTM
/// (EPSG:25828–25838). No datum shift is made: WGS 84 and ETRS89 are taken as the same, which they are to under a metre in Europe.
/// </summary>
internal abstract class GeoProjection
{
    private const double Wgs84A = 6378137;
    private const double Wgs84F = 1 / 298.257223563;
    private const double Grs80F = 1 / 298.257222101;

    /// <summary>Returns the model position of a latitude and longitude in degrees.</summary>
    public abstract GeoPoint Forward(double latitude, double longitude);

    /// <summary>Returns the latitude and longitude in degrees of a model position.</summary>
    public abstract GeoLatLong Inverse(double x, double y);

    /// <summary>Returns the built-in projection the reference's CRS names, or null when it is not one Egami knows.</summary>
    public static GeoProjection? For(GeoReference geo)
    {
        GeoCrs crs = geo.Crs;
        if (crs.ProjectedCrs is int code && crs.ModelType != GeoModelType.Geographic)
        {
            if (crs.LinearUnits is int units && units != 9001)
            {
                return null;
            }

            return code switch
            {
                3857 => WebMercator.Instance,
                >= 32601 and <= 32660 => Utm(Wgs84F, code - 32600, south: false),
                >= 32701 and <= 32760 => Utm(Wgs84F, code - 32700, south: true),
                >= 25828 and <= 25838 => Utm(Grs80F, code - 25800, south: false),
                _ => null,
            };
        }

        if (crs.ModelType == GeoModelType.Geographic && crs.ProjectedCrs is null && crs.GeodeticCrs == 4326
            && crs.AngularUnits is null or 9102)
        {
            return Geographic.Instance;
        }

        return null;
    }

    /// <summary>Returns UTM zone <paramref name="zone"/> on an ellipsoid of the WGS 84 semi-major axis and flattening <paramref name="flattening"/>.</summary>
    internal static TransverseMercator Utm(double flattening, int zone, bool south) =>
        new(Wgs84A, flattening, 0.9996, (6 * zone) - 183, 500000, south ? 10000000 : 0);

    private static double Radians(double degrees) => degrees * (Math.PI / 180);

    private static double Degrees(double radians) => radians * (180 / Math.PI);

    /// <summary>Returns <paramref name="degrees"/> brought into −180 to 180.</summary>
    private static double Wrap(double degrees)
    {
        double wrapped = Math.IEEERemainder(degrees, 360);
        return wrapped == -180 ? 180 : wrapped;
    }

    /// <summary>Longitude as X and latitude as Y, in degrees, as GeoTIFF's geographic model space holds them.</summary>
    private sealed class Geographic : GeoProjection
    {
        public static Geographic Instance { get; } = new();

        public override GeoPoint Forward(double latitude, double longitude) => new(longitude, latitude);

        public override GeoLatLong Inverse(double x, double y) => new(y, x);
    }

    /// <summary>
    /// Web Mercator: the spherical Mercator projection (Snyder, Map Projections: A Working Manual, USGS PP 1395, equations 7-1,
    /// 7-2, 7-4 and 7-5) on a sphere of WGS 84's semi-major axis, with WGS 84 latitudes taken as they are. Latitudes beyond
    /// ±85.051128779807° (where the map is square) are clamped there.
    /// </summary>
    private sealed class WebMercator : GeoProjection
    {
        public const double MaxLatitude = 85.051128779806592;

        public static WebMercator Instance { get; } = new();

        public override GeoPoint Forward(double latitude, double longitude)
        {
            double phi = Radians(Math.Clamp(latitude, -MaxLatitude, MaxLatitude));
            return new(Wgs84A * Radians(longitude), Wgs84A * Math.Log(Math.Tan((Math.PI / 4) + (phi / 2))));
        }

        public override GeoLatLong Inverse(double x, double y) =>
            new(Degrees(Math.Atan(Math.Sinh(y / Wgs84A))), Degrees(x / Wgs84A));
    }

    /// <summary>
    /// The ellipsoidal transverse Mercator projection by Krüger's series to sixth order in the third flattening n, in the form of
    /// Karney, "Transverse Mercator with an accuracy of a few nanometers" (J. Geodesy 85, 2011): conformal latitude through τ′
    /// (equations 7–9), the series of equations 11 and 35 forward and 15 and 36 back, and Newton's method for τ (equations
    /// 19–21). Accurate to a few nanometres within 4000 km of the central meridian.
    /// </summary>
    internal sealed class TransverseMercator : GeoProjection
    {
        private readonly double _e;
        private readonly double _e2m;
        private readonly double _scale;
        private readonly double _centralMeridian;
        private readonly double _falseEasting;
        private readonly double _falseNorthing;
        private readonly double[] _alpha;
        private readonly double[] _beta;

        public TransverseMercator(double a, double f, double k0, double centralMeridian, double falseEasting, double falseNorthing)
        {
            double n = f / (2 - f);
            double n2 = n * n, n3 = n2 * n, n4 = n3 * n, n5 = n4 * n, n6 = n5 * n;
            double e2 = f * (2 - f);
            _e = Math.Sqrt(e2);
            _e2m = 1 - e2;
            _scale = k0 * a / (1 + n) * (1 + (n2 / 4) + (n4 / 64) + (n6 / 256));
            _centralMeridian = centralMeridian;
            _falseEasting = falseEasting;
            _falseNorthing = falseNorthing;
            _alpha =
            [
                (n / 2) - (2 * n2 / 3) + (5 * n3 / 16) + (41 * n4 / 180) - (127 * n5 / 288) + (7891 * n6 / 37800),
                (13 * n2 / 48) - (3 * n3 / 5) + (557 * n4 / 1440) + (281 * n5 / 630) - (1983433 * n6 / 1935360),
                (61 * n3 / 240) - (103 * n4 / 140) + (15061 * n5 / 26880) + (167603 * n6 / 181440),
                (49561 * n4 / 161280) - (179 * n5 / 168) + (6601661 * n6 / 7257600),
                (34729 * n5 / 80640) - (3418889 * n6 / 1995840),
                212378941 * n6 / 319334400,
            ];
            _beta =
            [
                (n / 2) - (2 * n2 / 3) + (37 * n3 / 96) - (n4 / 360) - (81 * n5 / 512) + (96199 * n6 / 604800),
                (n2 / 48) + (n3 / 15) - (437 * n4 / 1440) + (46 * n5 / 105) - (1118711 * n6 / 3870720),
                (17 * n3 / 480) - (37 * n4 / 840) - (209 * n5 / 4480) + (5569 * n6 / 90720),
                (4397 * n4 / 161280) - (11 * n5 / 504) - (830251 * n6 / 7257600),
                (4583 * n5 / 161280) - (108847 * n6 / 3991680),
                20648693 * n6 / 638668800,
            ];
        }

        public override GeoPoint Forward(double latitude, double longitude)
        {
            double lambda = Radians(Wrap(longitude - _centralMeridian));
            double phi = Radians(latitude);
            double tau = Math.Abs(latitude) == 90 ? Math.CopySign(double.MaxValue, latitude) : Math.Tan(phi);
            double tauP = ConformalTau(tau);
            double cosL = Math.Cos(lambda);
            double xiP = Math.Atan2(tauP, cosL);
            double etaP = Math.Asinh(Math.Sin(lambda) / Hypot(tauP, cosL));
            double xi = xiP, eta = etaP;
            for (int j = 1; j <= 6; j++)
            {
                double a = _alpha[j - 1];
                xi += a * Math.Sin(2 * j * xiP) * Math.Cosh(2 * j * etaP);
                eta += a * Math.Cos(2 * j * xiP) * Math.Sinh(2 * j * etaP);
            }

            return new((_scale * eta) + _falseEasting, (_scale * xi) + _falseNorthing);
        }

        public override GeoLatLong Inverse(double x, double y)
        {
            double xi = (y - _falseNorthing) / _scale, eta = (x - _falseEasting) / _scale;
            double xiP = xi, etaP = eta;
            for (int j = 1; j <= 6; j++)
            {
                double b = _beta[j - 1];
                xiP -= b * Math.Sin(2 * j * xi) * Math.Cosh(2 * j * eta);
                etaP -= b * Math.Cos(2 * j * xi) * Math.Sinh(2 * j * eta);
            }

            double sinhEta = Math.Sinh(etaP), cosXi = Math.Cos(xiP);
            double tauP = Math.Sin(xiP) / Hypot(sinhEta, cosXi);
            double lambda = Math.Atan2(sinhEta, cosXi);
            double tau = Tau(tauP);
            return new(Degrees(Math.Atan(tau)), Wrap(Degrees(lambda) + _centralMeridian));
        }

        // τ′ = τ √(1 + σ²) − σ √(1 + τ²), σ = sinh(e atanh(e τ / √(1 + τ²))): the tangent of the conformal latitude (equations 7–9).
        private double ConformalTau(double tau)
        {
            double root = Hypot(1, tau);
            double sigma = Math.Sinh(_e * Math.Atanh(_e * tau / root));
            return (tau * Hypot(1, sigma)) - (sigma * root);
        }

        // The τ whose τ′ is the given one, by Newton's method from τ = τ′ (equations 19–21); two or three steps reach full precision.
        private double Tau(double tauP)
        {
            if (double.IsInfinity(tauP))
            {
                return tauP;
            }

            double tau = tauP;
            for (int i = 0; i < 8; i++)
            {
                double tauPi = ConformalTau(tau);
                double step = (tauP - tauPi) / Hypot(1, tauPi) * (1 + (_e2m * tau * tau)) / (_e2m * Hypot(1, tau));
                tau += step;
                if (!(Math.Abs(step) > 1e-15 * Math.Max(1, Math.Abs(tau))))
                {
                    break;
                }
            }

            return tau;
        }

        private static double Hypot(double a, double b)
        {
            a = Math.Abs(a);
            b = Math.Abs(b);
            double big = Math.Max(a, b), small = Math.Min(a, b);
            if (big == 0 || double.IsInfinity(big))
            {
                return big;
            }

            double r = small / big;
            return big * Math.Sqrt(1 + (r * r));
        }
    }
}
