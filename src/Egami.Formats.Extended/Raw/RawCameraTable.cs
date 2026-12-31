using System.Globalization;

namespace Egami.Formats.Extended.Raw;

/// <summary>
/// The camera colour table: per camera, the colour matrices Adobe DNG Converter writes for it, measured as a black box by
/// tools/make-raw-camera-table.py and embedded as RawCameras.txt (decision Q6). Maker formats, which carry no colour matrices of
/// their own, take theirs from here by the file's Make and Model; a DNG without a ColorMatrix1 does too. A camera whose files come in
/// several raw sizes (full size, crop modes, reduced sizes) has a line for each size, and a line records the bit depth of the file it
/// was measured on where the levels follow it.
/// </summary>
internal static class RawCameraTable
{
    private static readonly Lazy<Dictionary<string, RawCameraEntry>> Cameras = new(() => Parse(Load()));

    /// <summary>Gets the number of cameras in the table.</summary>
    public static int Count => Cameras.Value.Count;

    /// <summary>Returns the camera with this Make and Model (case and surrounding spaces ignored), or <see langword="null"/>.</summary>
    public static RawCameraEntry? Find(string make, string model)
    {
        if (Cameras.Value.TryGetValue(Key(make, model), out RawCameraEntry? camera))
        {
            return camera;
        }

        if (!make.Trim().Equals("Hasselblad", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // A back's model may name its shutter mode after a slash ("CFV 100C/Electronic Shutter"), in the file or in the table's
        // line; the back is the same in every mode.
        int slash = model.IndexOf('/', StringComparison.Ordinal);
        string key = Key(make, slash < 0 ? model : model[..slash]);
        if (Cameras.Value.TryGetValue(key, out camera))
        {
            return camera;
        }

        string modes = key + "/";
        return Cameras.Value.FirstOrDefault(c => c.Key.StartsWith(modes, StringComparison.Ordinal)).Value;
    }

    /// <summary>Parses the table's lines; comment lines start with <c>#</c>, and a line that does not parse is skipped.</summary>
    internal static Dictionary<string, RawCameraEntry> Parse(string text)
    {
        Dictionary<string, List<RawCameraEntry>> rows = new(StringComparer.Ordinal);
        foreach (string line in text.Split('\n'))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] f = line.TrimEnd('\r').Split('\t');
            if (f.Length < 10 || Matrix(f[4]) is not double[] cm1)
            {
                continue;
            }

            RawProfile profile = new()
            {
                Name = f[2].Length > 0 ? f[2] : null,
                Illuminant1 = Int(f[3]),
                ColorMatrix1 = cm1,
                Illuminant2 = Int(f[5]),
                ColorMatrix2 = Matrix(f[6]),
                ForwardMatrix1 = Matrix(f[7]),
                ForwardMatrix2 = Matrix(f[8]),
                BaselineExposure = double.TryParse(f[9], NumberStyles.Float, CultureInfo.InvariantCulture, out double b) ? b : 0,
            };
            RawCameraEntry camera = new(profile);
            if (f.Length >= 16)
            {
                int[]? size = Ints(f[10]);
                camera = camera with
                {
                    Width = size is { Length: 2 } ? size[0] : 0,
                    Height = size is { Length: 2 } ? size[1] : 0,
                    ActiveArea = Ints(f[11]) is { Length: 4 } a ? new Rect(a[1], a[0], a[3] - a[1], a[2] - a[0]) : null,
                    DefaultCrop = Ints(f[12]) is { Length: 4 } c ? new Rect(c[0], c[1], c[2], c[3]) : null,
                    BlackRepeat = Ints(f[13]) is { Length: 2 } r ? (r[0], r[1]) : (1, 1),
                    Black = Numbers(f[14]) ?? [0],
                    White = Int(f[15]),
                    ExposureBias = f.Length >= 17 && Numbers(f[16]) is { Length: 1 } bias ? bias[0] : null,
                    ReducedWhite = f.Length >= 18 && Numbers(f[17]) is { Length: 1 } reduced ? reduced[0] : null,
                    ReducedExposure = f.Length >= 19 && Numbers(f[18]) is { Length: 1 } exposure ? exposure[0] : null,
                    Bits = f.Length >= 20 ? Int(f[19]) : 0,
                };
            }

            if (!rows.TryGetValue(Key(f[0], f[1]), out List<RawCameraEntry>? list))
            {
                rows[Key(f[0], f[1])] = list = [];
            }

            list.Add(camera);
        }

        // The entry of a camera is its full-size line (the largest; the first of equals), which knows the others.
        Dictionary<string, RawCameraEntry> cameras = new(StringComparer.Ordinal);
        foreach ((string key, List<RawCameraEntry> list) in rows)
        {
            RawCameraEntry full = list.Select((entry, index) => (entry, index)).OrderByDescending(p => (long)p.entry.Width * p.entry.Height).ThenBy(p => p.index).First().entry;
            cameras[key] = full with { Sizes = list };
        }

        return cameras;
    }

    private static string Load()
    {
        using Stream? stream = typeof(RawCameraTable).Assembly.GetManifestResourceStream("Egami.Formats.Extended.Raw.RawCameras.txt");
        if (stream is null)
        {
            return "";
        }

        using StreamReader reader = new(stream);
        return reader.ReadToEnd();
    }

    private static string Key(string make, string model)
    {
        make = make.Trim();
        model = model.Trim();
        if (make.Equals("Hasselblad", StringComparison.OrdinalIgnoreCase))
        {
            // Hasselblad's bodies spell one model with and without the make ("Hasselblad X2D 100C", "X2D 100C").
            model = model.StartsWith("Hasselblad ", StringComparison.OrdinalIgnoreCase) ? model[11..].TrimStart() : model;
        }

        return $"{make.ToUpperInvariant()}\u0001{model.ToUpperInvariant()}";
    }

    private static int Int(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

    private static int[]? Ints(string s) => Numbers(s) is double[] v ? [.. v.Select(x => (int)Math.Round(x))] : null;

    private static double[]? Numbers(string s)
    {
        if (s == "-")
        {
            return null;
        }

        string[] parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double[] values = new double[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]))
            {
                return null;
            }
        }

        return values.Length > 0 ? values : null;
    }

    private static double[]? Matrix(string s)
    {
        if (s == "-")
        {
            return null;
        }

        string[] parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 9)
        {
            return null;
        }

        double[] m = new double[9];
        for (int i = 0; i < 9; i++)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out m[i]))
            {
                return null;
            }
        }

        return m;
    }
}

/// <summary>
/// One camera of the table: its colour profile and, as Adobe DNG Converter measured them, the sensor size, active area, default
/// crop, black levels (in the order DNG's BlackLevel gives them over the repeat pattern) and white level. A maker format uses the
/// levels and geometry only where its own file gives none.
/// </summary>
internal sealed record RawCameraEntry(RawProfile Profile)
{
    public int Width { get; init; }

    public int Height { get; init; }

    public Rect? ActiveArea { get; init; }

    public Rect? DefaultCrop { get; init; }

    public (int Rows, int Columns) BlackRepeat { get; init; } = (1, 1);

    public double[] Black { get; init; } = [0];

    public int White { get; init; }

    /// <summary>Gets, for a RAF camera, the exposure bias of the file the profile's baseline exposure was measured on, or <see langword="null"/>.</summary>
    public double? ExposureBias { get; init; }

    /// <summary>Gets, for a Canon body, the white level of its sRAW and mRAW data as Adobe stores it, or <see langword="null"/>.</summary>
    public double? ReducedWhite { get; init; }

    /// <summary>
    /// Gets, for a Canon body, the baseline exposure Adobe gives its sRAW and mRAW data with <see cref="ReducedWhite"/>, or
    /// <see langword="null"/>. Adobe picks that white level by the file's ISO and moves the baseline exposure with it, so the
    /// pair gives the same brightness at every ISO; it differs from the camera's full-resolution one.
    /// </summary>
    public double? ReducedExposure { get; init; }

    /// <summary>
    /// Gets the bit depth of the file this line was measured on, or 0 where the table does not say: the levels of a file of
    /// another depth follow it by powers of two.
    /// </summary>
    public int Bits { get; init; }

    /// <summary>Gets every line of the camera, one per measured raw size (this one among them), or just this one.</summary>
    public IReadOnlyList<RawCameraEntry> Sizes { get; init; } = [];

    /// <summary>
    /// Returns the line for a raw of this size: the one measured on the same size, or up to 64 pixels smaller (an
    /// NEF's padding at the right and bottom is not in Adobe's DNG), the nearest if several; and whether one was found. When none
    /// was, the full-size line comes back, whose margins a size of its own takes (see <see cref="MarginsFor"/>).
    /// </summary>
    /// <param name="width">The raw array's width in the file.</param>
    /// <param name="height">The raw array's height in the file.</param>
    /// <summary>
    /// The colour for a sensor of the given size: that of the line the size fits, since lines under one name can be different
    /// backs (the H3D's), and else the full-size line's.
    /// </summary>
    public RawProfile ProfileFor(int width, int height)
    {
        (RawCameraEntry row, bool fits) = ForSize(width, height);
        return fits ? row.Profile : Profile;
    }

    public (RawCameraEntry Row, bool Fits) ForSize(int width, int height)
    {
        RawCameraEntry? best = null;
        int distance = int.MaxValue;
        IEnumerable<RawCameraEntry> rows = Sizes.Count == 0 ? new[] { this } : Sizes;
        foreach (RawCameraEntry row in rows)
        {
            if (row.Width > 0 && row.Width <= width && row.Height <= height && width - row.Width <= 64 && height - row.Height <= 64
                && (width - row.Width) + (height - row.Height) is int d && d < distance)
            {
                best = row;
                distance = d;
            }
        }

        return best is null ? (this, false) : (best, true);
    }

    /// <summary>
    /// Returns the active area and default crop this full-size line's margins give a raw of another size (the sizes between a
    /// camera's modes keep the sensor's border and the crop's margin): an area as wide as the raw less the line's border at the
    /// right and bottom, and a crop that keeps the line's margin on each side. <see langword="null"/> when the line has no area,
    /// or its margins are not those of a masked border (over 64 pixels), or the raw is too small for them.
    /// </summary>
    /// <param name="width">The raw array's width in the file.</param>
    /// <param name="height">The raw array's height in the file.</param>
    public (Rect Active, Rect Crop)? MarginsFor(int width, int height)
    {
        if (ActiveArea is not Rect a || DefaultCrop is not Rect c || Width <= 0)
        {
            return null;
        }

        int rightBorder = Width - a.Right, bottomBorder = Height - a.Bottom;
        int rightMargin = a.Width - c.X - c.Width, bottomMargin = a.Height - c.Y - c.Height;
        if (a.X < 0 || a.Y < 0 || rightBorder < 0 || bottomBorder < 0 || c.X < 0 || c.Y < 0 || rightMargin < 0 || bottomMargin < 0
            || Math.Max(Math.Max(a.X + rightBorder, a.Y + bottomBorder), Math.Max(c.X + rightMargin, c.Y + bottomMargin)) > 64)
        {
            return null;
        }

        Rect active = new(a.X, a.Y, width - a.X - rightBorder, height - a.Y - bottomBorder);
        Rect crop = new(c.X, c.Y, active.Width - c.X - rightMargin, active.Height - c.Y - bottomMargin);
        return crop.Width > 0 && crop.Height > 0 ? (active, crop) : null;
    }
}
