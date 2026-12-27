using Egami.Colors;
using Egami.Pixels;
using Egami.VectorFormats.Odg;

namespace Egami.VectorFormats.Cdr;

/// <summary>A colour as a CorelDRAW file stores it: a colour model, a palette id and a 32-bit value (cdr-format-note.md, 7).</summary>
internal readonly record struct CdrColor(ushort Model, ushort Palette, uint Value)
{
    /// <summary>Black, what a colour that cannot be read becomes.</summary>
    public static CdrColor Black { get; } = new(9, 0, 0);

    /// <summary>A text fill of no colour, as X6 and later name it in a run; no file colour has this model.</summary>
    public static CdrColor NoFill { get; } = new(0xFFFF, 0xFFFF, 0);

    /// <summary>
    /// A colour string of X6 and later's text styles (7.6): <c>MODEL,PALETTE,values…,GUID</c>, then perhaps <c>,~,</c>, a name, a
    /// number and fallback colours, of which the first is taken. Null when the string is not one.
    /// </summary>
    public static CdrColor? Parse(string text)
    {
        string[] fields = text.Split(',');

        // Each "~" starts a further fallback: the last that is a colour wins. A loop, since a file may hold any number.
        List<int> starts = [0];
        for (int tilde; (tilde = Array.IndexOf(fields, "~", starts[^1])) >= 0 && tilde + 3 < fields.Length;)
        {
            starts.Add(tilde + 3);
        }

        for (int i = starts.Count - 1; i >= 0; i--)
        {
            if (ParseAt(fields.AsSpan(starts[i])) is { } color)
            {
                return color;
            }
        }

        return null;
    }

    /// <summary>The colour that fields start, or null.</summary>
    private static CdrColor? ParseAt(ReadOnlySpan<string> fields)
    {
        if (fields.Length < 3)
        {
            return null;
        }

        ushort? model = fields[0].Trim() switch
        {
            "CMYK" or "CMYK100" => 2,
            "CMYK255" => 3,
            "RGB255" => 5,
            "HSB" => 6,
            "HLS" => 7,
            "GRAY255" => 9,
            "YIQ255" => 11,
            "LAB" => 12,
            "PANTONEHX" => 14,
            "LAB255" => 18,
            "REGCOLOR" => 20,
            "SPOT" => 25,
            _ => null,
        };
        if (model is not ushort m)
        {
            return null;
        }

        ushort palette = fields[1].Trim() switch
        {
            "USER" => 5,
            "FOCTONE" => 8,
            "DUPONT" => 9,
            "TOYO" => 10,
            "DIC" => 11,
            "PAN_HEX" => 12,
            "HKS" => 0x17,
            "HKS_K" => 0x1A,
            "HKS_N" => 0x1B,
            "HKS_Z" => 0x1C,
            "HKS_E" => 0x1D,
            _ => 0,
        };
        List<uint> values = [];
        for (int i = 2; i < fields.Length && values.Count < 5; i++)
        {
            if (!double.TryParse(fields[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
            {
                break;
            }

            values.Add((uint)Math.Clamp(Math.Round(v), 0, ushort.MaxValue));
        }

        static uint B(uint v) => Math.Min(v, 255);
        uint value = values.Count switch
        {
            >= 5 => B(values[0]) | (B(values[1]) << 8) | (B(values[2]) << 16) | (B(values[3]) << 24),
            4 when m == 5 => (B(values[0]) << 16) | (B(values[1]) << 8) | B(values[2]),
            4 when m is 6 or 7 => values[0] | (B(values[1]) << 16) | (B(values[2]) << 24),
            4 => B(values[0]) | (B(values[1]) << 8) | (B(values[2]) << 16),
            2 when m is 25 or 14 => values[0] | (values[1] << 16),
            >= 1 => values[0],
            _ => 0,
        };
        return values.Count == 0 ? null : new CdrColor(m, palette, value);
    }

    /// <summary>
    /// Reads a colour: 12 bytes, or 6 for the model 0x1E that CorelDRAW X7 wrote by mistake (7.1); 5 bytes in version 3 and
    /// 12 with 16-bit components in version 4 (cdr-v3-v6-note.md, 7).
    /// </summary>
    public static CdrColor Read(ref CdrData data)
    {
        if (data.Version < 400)
        {
            byte model3 = data.U8();
            return new CdrColor(model3, 0, data.U32());
        }

        if (data.Version < 500)
        {
            // Only the low byte of each u16 component counts, packed C | M << 8 | Y << 16 | K << 24. An old Pantone colour (model
            // 0) is a palette index and a tint, packed as in later versions: index | tint << 16.
            ushort model4 = data.U16();
            Span<ushort> parts = stackalloc ushort[4];
            for (int i = 0; i < 4; i++)
            {
                parts[i] = data.U16();
            }

            data.Skip(2);
            uint packed = model4 == 0
                ? parts[0] | ((uint)parts[1] << 16)
                : (uint)(parts[0] & 0xFF) | ((uint)(parts[1] & 0xFF) << 8) | ((uint)(parts[2] & 0xFF) << 16) | ((uint)(parts[3] & 0xFF) << 24);
            return new CdrColor(model4, 0, packed);
        }

        ushort model = data.U16();
        if (model == 0x1E)
        {
            return new CdrColor(0x19, 0x1E, data.U32());
        }

        if (data.Version >= 1300 && model == 0x01)
        {
            model = 0x19;
        }

        ushort palette = data.U16();
        data.Skip(4);
        return new CdrColor(model, palette, data.U32());
    }
}

/// <summary>
/// Turns CorelDRAW colours into sRGB: CMYK through the file's CMYK profile, or FOGRA39 when it has none; RGB, grey, HSB, HLS,
/// YIQ and Lab by their formulas (cdr-format-note.md, 7.2); palette colours through the document's palette (7.4). Corel's
/// palette tables (Pantone and the rest) are not shipped: a palette colour the document does not store is drawn black, with a
/// warning.
/// </summary>
internal sealed class CdrColors
{
    private readonly Dictionary<CdrColor, RgbaF32> _cache = [];
    private readonly OdgReport _report;
    private readonly EgamiContext _context;
    private ColorTransform? _cmyk;

    public CdrColors(OdgReport report, EgamiContext context)
    {
        _report = report;
        _context = context;
    }

    /// <summary>Gets the document's palette (<c>uidr</c> records): colour index to colour.</summary>
    public Dictionary<uint, CdrColor> Palette { get; } = [];

    /// <summary>
    /// Gets or sets the CMYK profile the file embeds, or null for FOGRA39. Setting it drops the transform and the colours
    /// converted so far, so none keeps the profile it was converted with.
    /// </summary>
    public ColorProfile? CmykProfile
    {
        get;
        set
        {
            if (!ReferenceEquals(field, value))
            {
                field = value;
                _cmyk = null;
                _cache.Clear();
            }
        }
    }

    /// <summary>Gets or sets the RGB profile the file embeds, or null for sRGB.</summary>
    public ColorProfile? RgbProfile { get; set; }

    /// <summary>Gets the number of colours kept converted.</summary>
    internal int CachedCount => _cache.Count;

    /// <summary>The colour in sRGB, opaque.</summary>
    public RgbaF32 ToRgb(CdrColor color) => ToRgb(color, 0);

    /// <summary>
    /// The colour of an image pixel in sRGB, without keeping it: an image may hold a different value in every pixel, and keeps
    /// its own small cache.
    /// </summary>
    public RgbaF32 ToRgbOnce(CdrColor color) => Convert(color, 0);

    /// <summary>A CMYK colour, each ink 0 to 1, in sRGB.</summary>
    public RgbaF32 Cmyk(float c, float m, float y, float k)
    {
        try
        {
            _cmyk ??= ColorTransform.Create(CmykProfile ?? ColorProfile.Fogra39, ColorProfile.Srgb, null, _context);
            Span<float> output = stackalloc float[3];
            _cmyk.Apply([Math.Clamp(c, 0, 1), Math.Clamp(m, 0, 1), Math.Clamp(y, 0, 1), Math.Clamp(k, 0, 1)], output);
            return new RgbaF32(Math.Clamp(output[0], 0, 1), Math.Clamp(output[1], 0, 1), Math.Clamp(output[2], 0, 1), 1);
        }
        catch (EgamiException e)
        {
            _report.Warn("Cdr.ColorProfile", "The CMYK profile could not convert colours, so CMYK is converted by the plain formula: " + e.Message);
            CmykProfile = null;
            _cmyk = null;
            return new RgbaF32((1 - c) * (1 - k), (1 - m) * (1 - k), (1 - y) * (1 - k), 1);
        }
    }

    private RgbaF32 ToRgb(CdrColor color, int depth)
    {
        if (_cache.TryGetValue(color, out RgbaF32 cached))
        {
            return cached;
        }

        RgbaF32 rgb = Convert(color, depth);
        _cache[color] = rgb;
        return rgb;
    }

    private RgbaF32 Convert(CdrColor color, int depth)
    {
        uint v = color.Value;
        byte b0 = (byte)v, b1 = (byte)(v >> 8), b2 = (byte)(v >> 16), b3 = (byte)(v >> 24);
        switch (color.Model)
        {
            case 0x01 or 0x02 or 0x15:
                return Cmyk(b0 / 100f, b1 / 100f, b2 / 100f, b3 / 100f);
            case 0x03 or 0x11:
                return Cmyk(b0 / 255f, b1 / 255f, b2 / 255f, b3 / 255f);
            case 0x04:
                return Rgb(255 - b0, 255 - b1, 255 - b2);
            case 0x05:
                return Rgb(b2, b1, b0);
            case 0x06:
                return Hsv((b0 | (b1 << 8)) % 360, b2 / 255f, b3 / 255f);
            case 0x07:
                return Hsl((b0 | (b1 << 8)) % 360, b3 / 255f, b2 / 255f);
            case 0x08:
                return b0 != 0 ? new RgbaF32(0, 0, 0, 1) : new RgbaF32(1, 1, 1, 1);
            case 0x09:
                return Rgb(b0, b0, b0);
            case 0x0B:
                return Yiq(b0, b1, b2);
            case 0x0C:
                return Lab(b0 * 100f / 255, (sbyte)b1, (sbyte)b2);
            case 0x12:
                return Lab(b0 * 100f / 255, b1 - 128, b2 - 128);
            case 0x14:
                // The registration colour prints on every plate: black on screen.
                return new RgbaF32(0, 0, 0, 1);
            case 0x19 or 0x0E or 0x00:
                if (color.Model == 0x00 && v >> 16 == 0)
                {
                    // An old Pantone colour at 0 % saturation is white: no table is needed.
                    return new RgbaF32(1, 1, 1, 1);
                }

                if (depth < 4 && Palette.TryGetValue(v & 0xFFFF, out CdrColor stored) && stored != color)
                {
                    return ToRgb(stored, depth + 1);
                }

                _report.Warn("Cdr.PaletteColor", $"A colour from a CorelDRAW palette (palette 0x{color.Palette:X2}) that the file does not store is drawn black; Corel's palette tables are not shipped.");
                return new RgbaF32(0, 0, 0, 1);
            default:
                _report.Warn("Cdr.ColorModel", $"Colours of the unknown model 0x{color.Model:X2} are drawn black.");
                return new RgbaF32(0, 0, 0, 1);
        }
    }

    private static RgbaF32 Rgb(int r, int g, int b) => new(r / 255f, g / 255f, b / 255f, 1);

    private static RgbaF32 Hsv(float hue, float s, float v)
    {
        float c = v * s;
        float x = c * (1 - Math.Abs((hue / 60 % 2) - 1));
        (float r, float g, float b) = Sector(hue, c, x);
        float m = v - c;
        return new RgbaF32(r + m, g + m, b + m, 1);
    }

    private static RgbaF32 Hsl(float hue, float s, float l)
    {
        float c = (1 - Math.Abs((2 * l) - 1)) * s;
        float x = c * (1 - Math.Abs((hue / 60 % 2) - 1));
        (float r, float g, float b) = Sector(hue, c, x);
        float m = l - (c / 2);
        return new RgbaF32(r + m, g + m, b + m, 1);
    }

    private static (float R, float G, float B) Sector(float hue, float c, float x) => (int)(hue / 60) switch
    {
        0 => (c, x, 0),
        1 => (x, c, 0),
        2 => (0, c, x),
        3 => (0, x, c),
        4 => (x, 0, c),
        _ => (c, 0, x),
    };

    private static RgbaF32 Yiq(byte y, byte i, byte q)
    {
        static float Centred(byte value)
        {
            float d = value - 100f;
            return d < 0 ? d / 100 : d / 155;
        }

        float luma = 0.5f + (0.5f * Centred(y)), inphase = 0.5957f * Centred(i), quadrature = 0.5226f * Centred(q);
        return new RgbaF32(
            Math.Clamp(luma + (0.9563f * inphase) + (0.6210f * quadrature), 0, 1),
            Math.Clamp(luma - (0.2127f * inphase) - (0.6474f * quadrature), 0, 1),
            Math.Clamp(luma - (1.1070f * inphase) + (1.7046f * quadrature), 0, 1),
            1);
    }

    private static RgbaF32 Lab(float l, float a, float b)
    {
        RgbaF32 rgb = new LabColor(l, a, b).ToRgbaF32();
        return new RgbaF32(Math.Clamp(rgb.R, 0, 1), Math.Clamp(rgb.G, 0, 1), Math.Clamp(rgb.B, 0, 1), 1);
    }
}
