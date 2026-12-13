using Egami.Pixels;

namespace Egami.Metafiles.Cgm;

/// <summary>
/// Direct colour (ISO/IEC 8632-1 6.7.6, annex G) as RGB: the colour model and COLOUR VALUE EXTENT of the metafile descriptor.
/// Without COLOUR CALIBRATION, CIELAB and CIELUV are taken against D50 and CMYK is complemented.
/// </summary>
internal sealed class CgmColourSpace
{
    public const int Rgb = 1;
    public const int CieLab = 2;
    public const int CieLuv = 3;
    public const int Cmyk = 4;
    public const int RgbRelated = 5;

    private const double WhiteX = 0.96422;
    private const double WhiteZ = 0.82521;

    private readonly double[] _minimum = [0, 0, 0, 0];
    private readonly double[] _maximum = [255, 255, 255, 255];
    private readonly double[] _scale = [1, 1, 1];
    private readonly double[] _offset = [0, 0, 0];

    public int Model { get; set; } = Rgb;

    public int Components => Model == Cmyk ? 4 : 3;

    /// <summary>Reads COLOUR VALUE EXTENT: two direct colours for RGB and CMYK, three scale and offset pairs otherwise.</summary>
    public void ReadExtent(CgmReader reader)
    {
        if (Model is Rgb or Cmyk)
        {
            for (int i = 0; i < Components; i++)
            {
                _minimum[i] = reader.ReadColourComponent();
            }

            for (int i = 0; i < Components; i++)
            {
                _maximum[i] = reader.ReadColourComponent();
            }
        }
        else
        {
            for (int i = 0; i < 3; i++)
            {
                _scale[i] = reader.ReadReal();
                _offset[i] = reader.ReadReal();
            }
        }
    }

    /// <summary>Reads one direct colour (CD).</summary>
    public RgbaF32 Read(CgmReader reader)
    {
        Span<uint> components = stackalloc uint[4];
        for (int i = 0; i < Components; i++)
        {
            components[i] = reader.ReadColourComponent();
        }

        return Convert(components);
    }

    /// <summary>
    /// A direct colour from its components. Where a local precision cannot hold the colour value extent (its largest value
    /// is <paramref name="largest"/>), the components run from 0 to that instead.
    /// </summary>
    public RgbaF32 Convert(ReadOnlySpan<uint> components, int largest = 0)
    {
        uint first = components[0], second = components[1], third = components[2];
        double N(uint value, int component) => largest > 0 && largest < _maximum[component]
            ? Unit(value / (double)largest)
            : Normalise(value, component);
        switch (Model)
        {
            case Cmyk:
                {
                    double black = 1 - N(components[3], 3);
                    return Make((1 - N(first, 0)) * black, (1 - N(second, 1)) * black, (1 - N(third, 2)) * black);
                }

            case CieLab:
            case CieLuv:
                {
                    double l = (_scale[0] * first) + _offset[0];
                    double a = (_scale[1] * second) + _offset[1];
                    double b = (_scale[2] * third) + _offset[2];
                    return Model == CieLab ? FromLab(l, a, b) : FromLuv(l, a, b);
                }

            case RgbRelated:
                return Make((_scale[0] * first) + _offset[0], (_scale[1] * second) + _offset[1], (_scale[2] * third) + _offset[2]);
            default:
                return Make(N(first, 0), N(second, 1), N(third, 2));
        }
    }

    private static RgbaF32 Make(double r, double g, double b) =>
        new((float)Unit(r), (float)Unit(g), (float)Unit(b), 1);

    private static double Unit(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

    private static RgbaF32 FromLab(double l, double a, double b)
    {
        double fy = (l + 16) / 116, fx = fy + (a / 500), fz = fy - (b / 200);
        static double Cube(double f) => f * f * f > 0.008856 ? f * f * f : (f - (16.0 / 116)) / 7.787;
        return FromXyz(WhiteX * Cube(fx), Cube(fy), WhiteZ * Cube(fz));
    }

    private static RgbaF32 FromLuv(double l, double u, double v)
    {
        if (l <= 0)
        {
            return Make(0, 0, 0);
        }

        const double Divisor = WhiteX + 15 + (3 * WhiteZ);
        double up = (u / (13 * l)) + (4 * WhiteX / Divisor), vp = (v / (13 * l)) + (9 / Divisor);
        double y = l > 8 ? Math.Pow((l + 16) / 116, 3) : l / 903.3;
        double denominator = (6 * up) - (16 * vp) + 12;
        double cx = 9 * up / denominator, cy = 4 * vp / denominator;
        return FromXyz(cx * y / cy, y, (1 - cx - cy) * y / cy);
    }

    /// <summary>XYZ under D50 to sRGB, adapted to D65 by the Bradford transform's matrix for sRGB.</summary>
    private static RgbaF32 FromXyz(double x, double y, double z)
    {
        static double Encode(double v) => v <= 0.0031308 ? 12.92 * v : (1.055 * Math.Pow(v, 1 / 2.4)) - 0.055;
        return Make(
            Encode((3.1338561 * x) - (1.6168667 * y) - (0.4906146 * z)),
            Encode((-0.9787684 * x) + (1.9161415 * y) + (0.0334540 * z)),
            Encode((0.0719453 * x) - (0.2289914 * y) + (1.4052427 * z)));
    }

    private double Normalise(uint value, int component)
    {
        double span = _maximum[component] - _minimum[component];
        return span > 0 ? Unit((value - _minimum[component]) / span) : 0;
    }
}
