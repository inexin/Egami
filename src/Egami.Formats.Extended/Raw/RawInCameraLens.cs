using System.Buffers.Binary;

namespace Egami.Formats.Extended.Raw;

/// <summary>
/// The lens corrections a camera records in every raw file, expressed as the DNG opcodes a develop and a DNG writer already
/// handle: Fujifilm's distortion (tag 0xF00B) and vignetting (0xF010) tables of the raw IFD, and Panasonic's distortion words
/// (tag 0x0119); Sony's distortion table (0x7037) and Nikon Z's
/// (0xC7D5). The table layouts, fits and limits are craft-raw's (see THIRD-PARTY-NOTICES.md).
/// <para>
/// Radii are measured about the centre of the recorded image (Fujifilm's crop, Panasonic's sensor borders), which the active
/// area may extend past; DNG normalises them by the distance from that centre to the farthest corner of the active area.
/// </para>
/// </summary>
internal static class RawInCameraLens
{
    private const int FujifilmDistortion = 0xF00B;
    private const int FujifilmVignetting = 0xF010;
    private const int PanasonicDistortion = 0x0119;
    private const int Samples = 1024;

    // Largest deviation of the fitted warp from Fujifilm's table, in half diagonals (about 1 px at 1440 px), and of the fitted
    // gain from the vignetting table, relative.
    private const double MaxWarpError = 0.0008;
    private const double MaxGainError = 0.025;

    private const int SonyDistortionSetting = 0x7036;
    private const int SonyDistortion = 0x7037;
    private const int NikonNefInfo = 0xC7D5;

    /// <summary>The Nikon bodies whose files were checked; the tags alone do not give another body's image area.</summary>
    private static readonly HashSet<string> NikonModels = new(StringComparer.Ordinal) { "NIKON Z 6", "NIKON Z 7", "NIKON Z 6_2", "NIKON Z 8", "NIKON Z f" };

    /// <summary>The bodies whose tables were checked against the camera's own JPEG; others stay uncorrected.</summary>
    private static readonly HashSet<string> FujifilmModels = new(StringComparer.Ordinal)
    {
        "FinePix F770EXR", "FinePix HS30EXR", "FinePix HS33EXR", "FinePix HS50EXR", "FinePix X100", "GFX 100", "GFX 50R", "GFX 50S",
        "GFX100 II", "GFX100RF", "GFX100S", "GFX100S II", "GFX50S II", "X-A1", "X-A10", "X-A2", "X-A3", "X-A7", "X-E1",
        "X-E2", "X-E2S", "X-E3", "X-E4", "X-E5", "X-H1", "X-H2", "X-H2S", "X-M1", "X-M5", "X-Pro1", "X-Pro2", "X-Pro3", "X-S1",
        "X-S10", "X-S20", "X-T1", "X-T10", "X-T100", "X-T2", "X-T20", "X-T200", "X-T3", "X-T30", "X-T30 II", "X-T30 III", "X-T4",
        "X-T5", "X-T50", "X100F", "X100S", "X100T", "X100V", "X100VI", "X20", "X30", "X70", "XF10", "XQ2",
    };

    /// <summary>
    /// Adds a Fujifilm file's distortion and vignetting corrections. <paramref name="recorded"/> is the file's own crop in
    /// sensor coordinates, which the tables are centred on.
    /// </summary>
    public static void Fujifilm(RawFrame frame, RawIfd raw, Rect recorded)
    {
        if (frame.Opcodes3 is not null || !FujifilmModels.Contains(frame.Model.Trim()) || recorded.Width < 2 || recorded.Height < 2)
        {
            return;
        }

        Geometry geometry = new(frame.Active, recorded.X + (recorded.Width / 2.0), recorded.Y + (recorded.Height / 2.0));
        double half = Hypot(recorded.Width, recorded.Height) / 2;

        // The radius unit of the DNG opcodes, in half diagonals of the recorded image (1 when the two areas are one).
        double reach = geometry.Far / half;
        double[]? gain = null, warp = null;
        bool skipped = false;

        // Vignetting first: the table gives the illumination where the light fell, on the sensor, before the warp moves it.
        if (raw.Has(FujifilmVignetting))
        {
            if (Table(raw, FujifilmVignetting, frame.Model, half, recorded) is { } table && table.Values.All(v => v is >= 10 and <= 130))
            {
                double Gain(double u) => 100 / table.At(u * reach, 100);
                if (Enumerable.Range(0, Samples + 1).Any(i => Math.Abs(Gain(i / (double)Samples) - 1) >= 1e-4))
                {
                    gain = Vignette(Gain);
                    skipped |= gain is null;
                }
            }
            else
            {
                skipped = true;
            }
        }

        if (raw.Has(FujifilmDistortion))
        {
            // Percent: anything beyond a third is not distortion; an all-zero table has nothing to correct.
            if (Table(raw, FujifilmDistortion, frame.Model, half, recorded) is { } table && table.Values.All(v => Math.Abs(v) <= 30))
            {
                if (table.Values.Any(v => v != 0))
                {
                    double nearest = Math.Min(recorded.Width - 1, recorded.Height - 1) / Hypot(recorded.Width - 1, recorded.Height - 1);
                    warp = Zoom(table, nearest) is double zoom ? Warp(u => Source(table, zoom, u * reach) / reach) : null;
                    skipped |= warp is null;
                }
            }
            else
            {
                skipped = true;
            }
        }

        Set(frame, "Fujifilm", geometry, gain, warp, skipped);
    }

    /// <summary>
    /// Adds a Panasonic file's distortion correction, when the camera recorded it as on. <paramref name="recorded"/> is the
    /// sensor borders in sensor coordinates.
    /// </summary>
    public static void Panasonic(RawFrame frame, RawIfd ifd, Rect recorded)
    {
        const double One = 32768;
        ReadOnlySpan<byte> words = ifd.Bytes(PanasonicDistortion);
        if (frame.Opcodes3 is not null || words.Length < 26 || recorded.Width < 2 || recorded.Height < 2)
        {
            return;
        }

        // Word 7's low four bits say whether the camera corrects; 8, 4 and 11 are k2, k4 and k6; 5 is the zoom; 12 the radius.
        if ((BinaryPrimitives.ReadUInt16LittleEndian(words[14..]) & 0x000F) != 1)
        {
            return;
        }

        double k2 = BinaryPrimitives.ReadInt16LittleEndian(words[16..]) / One, k4 = BinaryPrimitives.ReadInt16LittleEndian(words[8..]) / One;
        double k6 = BinaryPrimitives.ReadInt16LittleEndian(words[22..]) / One, zoom = 1 + (BinaryPrimitives.ReadInt16LittleEndian(words[10..]) / One);
        double radius = BinaryPrimitives.ReadUInt16LittleEndian(words[24..]);
        if (k2 == 0 && k4 == 0 && k6 == 0 && zoom == 1)
        {
            return;
        }

        Geometry geometry = new(frame.Active, recorded.X + (recorded.Width / 2.0), recorded.Y + (recorded.Height / 2.0));
        double half = Hypot(recorded.Width, recorded.Height) / 2;
        double[]? warp = null;
        if (radius >= 0.5 * half && radius <= 2 * half && zoom is >= 0.75 and <= 1.25)
        {
            // A sensor point at radius r (in units of the recorded radius) appears at r (1 + k2 r² + k4 r⁴ + k6 r⁶), and the
            // camera then crops by the zoom. The warp is that map's inverse.
            double scale = radius / geometry.Far;
            double Corrected(double s)
            {
                double r = s / scale, r2 = r * r;
                return r * (1 + (r2 * (k2 + (r2 * (k4 + (r2 * k6)))))) * scale;
            }

            warp = Invert(Corrected, zoom);
        }

        Set(frame, "Panasonic", geometry, null, warp, warp is null);
    }

    /// <summary>
    /// Adds a Sony ARW's distortion correction, on the checked bodies, when the camera recorded it as on. Sony's tables follow
    /// three conventions, by body: the ILCE-7RM4A's and 7M3's are read at the output radius; the others' at the corrected
    /// radius, with knots and unit of their own.
    /// </summary>
    public static void Sony(RawFrame frame, RawIfd raw)
    {
        string model = frame.Model.Trim();
        bool output = model is "ILCE-7RM4A" or "ILCE-7M3";
        if (frame.Opcodes3 is not null || frame.Cfa is null || !(output || model is "ILCE-7CR" or "ILCE-7RM6" or "ILCE-6700" or "ZV-E10")
            || raw.Ints(SonyDistortionSetting, 1) is not [1 or 17])
        {
            return;
        }

        // The count of knots (16, or 11 in APS-C), then the knots, the rest padding.
        if (raw.Ints(SonyDistortion, 17) is not { Length: 17 } words || words[0] is not (11 or 16))
        {
            return;
        }

        double[] table = [.. words.Skip(1).Take((int)words[0]).Select(v => (double)v)];
        if (table.All(v => v == 0))
        {
            return;
        }

        Rect? image = Pair(raw, 0x74C7, 0x74C8), framed = Pair(raw, RawTags.DefaultCropOrigin, RawTags.DefaultCropSize) ?? image;
        if (framed is not Rect crop || !Is32(crop) || (image is Rect other && !Is32(other)))
        {
            return; // only the native 3:2 framing was checked
        }

        double cw = crop.Width, ch = crop.Height;
        Geometry geometry = new(frame.Active, crop.X + (cw / 2), crop.Y + (ch / 2));
        double half = Hypot(cw, ch) / 2;
        double[]? warp = null;
        if (table.All(v => Math.Abs(v) <= 4096))
        {
            if (output)
            {
                warp = table.Length == 16 ? AtOutputRadius(table, cw, ch, geometry.Far / half) : null;
            }
            else
            {
                (double spacing, double unit, double gate) = model switch
                {
                    "ILCE-7CR" => (Hypot(9504, 6336) / 30, 15559.300457825264, 0.25),
                    "ILCE-7RM6" => (Hypot(9984, 6656) / 30, 15000, 0.25),
                    "ILCE-6700" when frame.LensModel?.Trim() == "10-18mm F2.8 DC DN | Contemporary 023" && frame.FocalLength is > 0 and <= 10.5 => (416.0, 14250, 0.5),
                    "ILCE-6700" => (half / (table.Length - 1), 15000, 0.5),
                    _ => (half / (table.Length - 1), 16384.0, 0.5),
                };
                if (model != "ILCE-7CR" || (crop.Width == 9504 && crop.Height == 6336 && table.Length == 16))
                {
                    warp = AtCorrectedRadius(table, spacing, unit, cw, ch, geometry.Far, gate);
                }
                else
                {
                    return; // the A7CR was checked in its full frame only
                }
            }
        }

        Set(frame, "Sony", geometry, null, warp, warp is null);
    }

    /// <summary>
    /// Adds a Nikon Z NEF's distortion correction, on the checked bodies in their full 3:2 image area, when the camera
    /// recorded it as on: the source radius is r (1 + k3 r² + k2 r⁴ + k1 r⁶) / (1 + zoom), r in half diagonals of the image
    /// area, about a centre the camera may have moved with its stabilised sensor.
    /// </summary>
    public static void Nikon(RawFrame frame, RawIfd raw, RawIfd? note)
    {
        Rect active = frame.Active;
        (double x, double y, double cw, double ch) = frame.Crop;

        // The image area the camera records (maker note CropArea), which the stored values are measured on; the frame's own
        // crop may be the whole sensor.
        if (note?.Doubles(0x0045, 4) is [>= 0 and var left, >= 0 and var top, >= 2 and var width, >= 2 and var height]
            && left + width <= active.Width && top + height <= active.Height)
        {
            (x, y, cw, ch) = (left, top, width, height);
        }

        if (frame.Opcodes3 is not null || !NikonModels.Contains(frame.Model.Trim()) || cw < 2 || ch < 2
            || Math.Abs((cw / ch) - 1.5) > 0.005 || cw < active.Width * 0.95)
        {
            return; // the stored radius is the full-frame half diagonal: not for a DX or other crop
        }

        // "Nikon\0", a 4-byte version, then a little TIFF of its own.
        ReadOnlySpan<byte> blob = raw.Bytes(NikonNefInfo);
        if (blob.Length < 18 || !blob.StartsWith("Nikon\0"u8) || !RawTiff.TryHeader(blob[10..], out bool bigEndian, out _, out uint first))
        {
            return;
        }

        byte[] tiff = blob[10..].ToArray();
        using RawSource source = new(tiff, tiff.Length);
        if (new RawTiff(source, bigEndian).ReadIfd(first) is not RawIfd info)
        {
            return;
        }

        // DistortionInfo: "0100", the mode (1 or 3 on), the radius in mm at 8, the term count at 16, k1 to k3 at 20, the zoom
        // at 64, each a signed rational.
        ReadOnlySpan<byte> d = info.Bytes(0x0005);
        if (d.Length < 72 || !d.StartsWith("0100"u8) || d[4] is not (1 or 3))
        {
            return;
        }

        Geometry geometry;
        double[]? warp = null;
        double offsetX = 0, offsetY = 0;
        ReadOnlySpan<byte> centre = info.Bytes(0x0008);
        if (centre.Length >= 20 && centre.StartsWith("0100"u8)
            && Rational(centre, 4, bigEndian) is double ox && Rational(centre, 12, bigEndian) is double oy)
        {
            (offsetX, offsetY) = (ox, oy);
        }

        geometry = new(active, active.X + x + (cw / 2) + offsetX, active.Y + y + (ch / 2) + offsetY);
        int terms = bigEndian ? BinaryPrimitives.ReadInt32BigEndian(d[16..]) : BinaryPrimitives.ReadInt32LittleEndian(d[16..]);
        if (Rational(d, 8, bigEndian) is double radius && Math.Abs(radius - 21.6) <= 0.05 && terms == 4
            && Rational(d, 20, bigEndian) is double k1 && Rational(d, 28, bigEndian) is double k2 && Rational(d, 36, bigEndian) is double k3
            && Rational(d, 64, bigEndian) is double zoom && Math.Abs(k1) < 1 && Math.Abs(k2) < 1 && Math.Abs(k3) < 1 && Math.Abs(zoom) < 0.5
            && Math.Abs(offsetX) <= cw * 0.05 && Math.Abs(offsetY) <= ch * 0.05)
        {
            // A source radius is r (1 + k3 r² + k2 r³ + k1 r⁴) / (1 + zoom), r in half diagonals of the image area: powers
            // that reproduce the warps Adobe DNG Converter writes for these files (craft-raw's r², r⁴, r⁶ are up to 1.4 px off
            // them at 1440 px). DNG has even powers only, so the curve is fitted, with 1 at the farthest corner of the active
            // area.
            double reach = geometry.Far / (Hypot(cw, ch) / 2), s = 1 / (1 + zoom);
            double Source(double u)
            {
                double r = reach * u;
                return u * s * (1 + (r * r * (k3 + (r * (k2 + (r * k1))))));
            }

            warp = Folds(Source) ? null : LeastSquares(Source, Samples, 0.0002, 1);
        }

        Set(frame, "Nikon", geometry, null, warp, warp is null);
    }

    private static double? Rational(ReadOnlySpan<byte> bytes, int at, bool bigEndian)
    {
        int n = bigEndian ? BinaryPrimitives.ReadInt32BigEndian(bytes[at..]) : BinaryPrimitives.ReadInt32LittleEndian(bytes[at..]);
        int d = bigEndian ? BinaryPrimitives.ReadInt32BigEndian(bytes[(at + 4)..]) : BinaryPrimitives.ReadInt32LittleEndian(bytes[(at + 4)..]);
        return d > 0 ? n / (double)d : null;
    }

    private static Rect? Pair(RawIfd raw, int origin, int size) =>
        raw.Doubles(origin, 2) is [>= 0 and < 1 << 20, >= 0 and < 1 << 20] o && raw.Doubles(size, 2) is [>= 1 and < 1 << 20, >= 1 and < 1 << 20] s
            ? new Rect((int)o[0], (int)o[1], (int)s[0], (int)s[1])
            : null;

    private static bool Is32(Rect r) => Math.Abs((r.Width / (double)r.Height) - 1.5) <= 0.005;

    /// <summary>A table linear between knots <paramref name="spacing"/> apart, its last segment extended.</summary>
    private static double Linear(double[] table, double spacing, double r)
    {
        double t = r / spacing;
        int i = t > 0 ? (int)Math.Min(t, table.Length - 2) : 0;
        return table[i] + ((table[i + 1] - table[i]) * (t - i));
    }

    /// <summary>
    /// The ILCE-7RM4A's convention: 16 scales at even steps of the output radius to the crop's corner, and the zoom that keeps
    /// the output inside the source. <paramref name="reach"/> is the DNG radius unit in half diagonals of the crop.
    /// </summary>
    private static double[]? AtOutputRadius(double[] table, double cw, double ch, double reach)
    {
        double Scale(double r) => 1 + (Linear(table, 1.0 / 15, Math.Clamp(r, 0, 1)) / 16384);
        double nearest = Math.Min(cw - 1, ch - 1) / Hypot(cw - 1, ch - 1);
        double largest = Scale(nearest);
        for (int i = 0; i < 16; i++)
        {
            if (i / 15.0 >= nearest)
            {
                largest = Math.Max(largest, Scale(i / 15.0));
            }
        }

        double Source(double r) => r * Scale(r) / largest;
        if (Folds(Source) || LeastSquares(Source, Samples, 0.0005, 1) is not double[] c || Folds(u => u * (c[0] + (u * u * (c[1] + (u * u * (c[2] + (u * u * c[3]))))))))
        {
            return null;
        }

        for (int i = 1; i < 4; i++)
        {
            c[i] *= Math.Pow(reach, 2 * i);
        }

        return c;
    }

    /// <summary>
    /// The other Sony bodies' convention: a corrected radius r (pixels) reads the source radius r (1 + v(r) / unit), v from
    /// knots <paramref name="spacing"/> apart, and the camera zooms so the largest source to output ratio over the crop's
    /// border is 1. <paramref name="far"/> is the DNG radius unit in pixels; the fit may miss by <paramref name="gate"/>
    /// pixels at 1440.
    /// </summary>
    private static double[]? AtCorrectedRadius(double[] table, double spacing, double unit, double cw, double ch, double far, double gate)
    {
        double Source(double r) => r * (1 + (Linear(table, spacing, r) / unit));
        double near = Math.Min(cw, ch) / 2, corner = Hypot(cw, ch) / 2;
        bool Overshoots(double zoom)
        {
            for (int k = 0; k <= 4096; k++)
            {
                double border = near + ((corner - near) * k / 4096);
                if (Source(border / zoom) > border)
                {
                    return true;
                }
            }

            return false;
        }

        double low = 0.5, high = 2;
        if (!Overshoots(low) || Overshoots(high))
        {
            return null;
        }

        for (int i = 0; i < 60; i++)
        {
            double middle = 0.5 * (low + high);
            if (Overshoots(middle))
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        double z = 0.5 * (low + high);
        double Map(double u) => Source(u * far / z) / far;
        double[]? c = Folds(Map) ? null : LeastSquares(Map, 64, gate * (Math.Max(cw, ch) / 1440) / far, corner / far);
        return c is null || Folds(u => u * (c[0] + (u * u * (c[1] + (u * u * (c[2] + (u * u * c[3]))))))) ? null : c;
    }

    /// <summary>Whether a radial map fails to grow with the radius from 0 to 1.</summary>
    private static bool Folds(Func<double, double> map)
    {
        double previous = -1;
        for (int i = 0; i <= Samples; i++)
        {
            double value = map(i / (double)Samples);
            if (!(value > previous))
            {
                return true;
            }

            previous = value;
        }

        return false;
    }

    private static void Set(RawFrame frame, string maker, Geometry geometry, double[]? gain, double[]? warp, bool skipped)
    {
        if (skipped)
        {
            frame.InCameraLensSkipped = $"{maker}'s lens correction data in this file is not plausible or not in a layout Egami reads; it is not applied.";
        }

        int count = (gain is null ? 0 : 1) + (warp is null ? 0 : 1);
        if (count == 0)
        {
            return;
        }

        List<byte> list = [];
        Big(list, count);
        if (gain is not null)
        {
            Opcode(list, DngOpcodes.FixVignetteRadial, [.. gain, geometry.X, geometry.Y], null);
        }

        if (warp is not null)
        {
            // One plane (no lateral chromatic aberration), radial terms only.
            Opcode(list, DngOpcodes.WarpRectilinear, [.. warp, 0, 0, geometry.X, geometry.Y], 1);
        }

        frame.Opcodes3 = [.. list];
        string what = (warp, gain) switch
        {
            (not null, not null) => "distortion, vignetting",
            (not null, null) => "distortion",
            _ => "vignetting",
        };
        frame.InCameraLens = $"{maker} in-camera: {what}";
    }

    private static void Opcode(List<byte> list, int id, ReadOnlySpan<double> values, int? planes)
    {
        Big(list, id);
        Big(list, 0x01030000); // DNG 1.3.0.0
        Big(list, 1); // optional
        Big(list, (planes is null ? 0 : 4) + (values.Length * 8));
        if (planes is int n)
        {
            Big(list, n);
        }

        Span<byte> bytes = stackalloc byte[8];
        foreach (double value in values)
        {
            BinaryPrimitives.WriteDoubleBigEndian(bytes, value);
            list.AddRange(bytes);
        }
    }

    private static void Big(List<byte> list, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        list.AddRange(bytes);
    }

    /// <summary>
    /// Reads a Fujifilm table: a scale, n knot radii in half diagonals and n values, where scale × n is the recorded image's
    /// half diagonal in pixels. Returns <see langword="null"/> for another layout or scale.
    /// </summary>
    private static FujifilmTable? Table(RawIfd raw, int tag, string model, double half, Rect recorded)
    {
        if (raw.Doubles(tag, 81) is not double[] v || v.Length < 7 || v.Length % 2 != 1 || !v.All(double.IsFinite))
        {
            return null;
        }

        int n = (v.Length - 1) / 2;
        double scaled = v[0] * n;
        bool matches = Math.Abs((scaled / half) - 1) <= 0.005
            // The X-S20 writes the 40 MP bodies' half diagonal on its own uncropped 26 MP frame.
            || (model.Trim() == "X-S20" && recorded.Width == 6240 && recorded.Height == 4160 && Math.Abs((scaled / 4643) - 1) <= 0.005);
        double[] knots = v[1..(1 + n)];
        if (!(v[0] > 0) || !matches || knots[0] < 0 || knots[n - 1] is < 0.5 or > 2 || Enumerable.Range(1, n - 1).Any(i => knots[i] <= knots[i - 1]))
        {
            return null;
        }

        return new FujifilmTable(knots, v[(1 + n)..]);
    }

    /// <summary>The source radius of an output radius (half diagonals) under a distortion table and zoom.</summary>
    private static double Source(FujifilmTable table, double zoom, double r)
    {
        double s = zoom * r;
        for (int i = 0; i < 24; i++)
        {
            s = zoom * r * (1 + (table.At(s, 0) / 100));
        }

        return s;
    }

    /// <summary>The largest scale at which every border point of the output samples inside the source.</summary>
    private static double? Zoom(FujifilmTable table, double nearest)
    {
        double zoom = 1;
        for (int pass = 0; pass < 8; pass++)
        {
            double largest = double.MinValue;
            for (int i = 0; i <= 512; i++)
            {
                double r = nearest + ((1 - nearest) * i / 512);
                largest = Math.Max(largest, 1 + (table.At(Source(table, zoom, r), 0) / 100));
            }

            if (!(largest is >= 0.5 and < 2))
            {
                return null;
            }

            zoom = 1 / largest;
        }

        return zoom;
    }

    /// <summary>
    /// Fits <c>source(u) = u (k0 + k1 u² + k2 u⁴ + k3 u⁶)</c> on 0 to 1, or returns <see langword="null"/> when the map folds
    /// or the polynomial strays from it.
    /// </summary>
    private static double[]? Warp(Func<double, double> source)
    {
        double previous = -1;
        for (int i = 0; i <= Samples; i++)
        {
            double s = source(i / (double)Samples);
            if (!double.IsFinite(s) || s <= previous)
            {
                return null;
            }

            previous = s;
        }

        if (Fit(4, static (r, k) => k == 0 ? r : Math.Pow(r, (2 * k) + 1), source) is not (double[] c, double error) || error > MaxWarpError)
        {
            return null;
        }

        for (int i = 0; i <= Samples; i++)
        {
            double r2 = Math.Pow(i / (double)Samples, 2);
            if (c[0] + (r2 * ((3 * c[1]) + (r2 * ((5 * c[2]) + (r2 * 7 * c[3]))))) <= 0)
            {
                return null;
            }
        }

        return c;
    }

    /// <summary>Fits <c>gain(u) = 1 + k0 u² + … + k4 u¹⁰</c> on 0 to 1, or returns <see langword="null"/> when it strays.</summary>
    private static double[]? Vignette(Func<double, double> gain)
    {
        static double Basis(double r, int k) => Math.Pow(r, 2 * (k + 1));
        if (Fit(5, Basis, u => gain(u) - 1) is not (double[] c, double error) || error > MaxGainError)
        {
            return null;
        }

        for (int i = 0; i <= Samples; i++)
        {
            double sum = 1;
            for (int k = 0; k < c.Length; k++)
            {
                sum += c[k] * Basis(i / (double)Samples, k);
            }

            if (sum < 0.5)
            {
                return null;
            }
        }

        return c;
    }

    /// <summary>
    /// The radial warp that undoes a forward map (source radius to corrected radius) cropped by <paramref name="reach"/>:
    /// least squares over 65 output radii, accepted within 0.001 of the radius. <see langword="null"/> when the map folds.
    /// </summary>
    private static double[]? Invert(Func<double, double> corrected, double reach)
    {
        double top = 0, previous = 0;
        for (int i = 1; i <= 4096 && top == 0; i++)
        {
            double r = 3 * reach * i / 4096, v = corrected(r);
            if (double.IsNaN(v) || v <= previous)
            {
                return null;
            }

            previous = v;
            if (v >= reach)
            {
                top = r;
            }
        }

        if (top == 0)
        {
            return null;
        }

        double Source(double u)
        {
            double low = 0, high = top, target = u * reach;
            for (int i = 0; i < 60; i++)
            {
                double middle = 0.5 * (low + high);
                if (corrected(middle) < target)
                {
                    low = middle;
                }
                else
                {
                    high = middle;
                }
            }

            return 0.5 * (low + high);
        }

        return LeastSquares(Source, 64, 1e-3, 1);
    }

    /// <summary>
    /// Least squares for <c>source(u) = u (k0 + k1 u² + k2 u⁴ + k3 u⁶)</c> over <paramref name="points"/> steps of u from 0
    /// to 1; <see langword="null"/> when it strays further than <paramref name="maxError"/> at a sample up to
    /// <paramref name="shown"/>, the radii the image shows.
    /// </summary>
    private static double[]? LeastSquares(Func<double, double> source, int points, double maxError, double shown)
    {
        double[,] a = new double[4, 4];
        double[] b = new double[4], terms = new double[4], samples = new double[points + 1];
        for (int i = 0; i <= points; i++)
        {
            double u = i / (double)points;
            samples[i] = source(u);
            if (!double.IsFinite(samples[i]))
            {
                return null;
            }

            for (int k = 0; k < 4; k++)
            {
                terms[k] = Math.Pow(u, (2 * k) + 1);
            }

            for (int j = 0; j < 4; j++)
            {
                b[j] += terms[j] * samples[i];
                for (int k = 0; k < 4; k++)
                {
                    a[j, k] += terms[j] * terms[k];
                }
            }
        }

        if (Solve(a, b) is not double[] c)
        {
            return null;
        }

        double last = Math.Min(Math.Ceiling(shown * points), points);
        for (int i = 0; i <= last; i++)
        {
            double u = i / (double)points, u2 = u * u;
            if (!(Math.Abs((u * (c[0] + (u2 * (c[1] + (u2 * (c[2] + (u2 * c[3]))))))) - samples[i]) <= maxError))
            {
                return null;
            }
        }

        return c;
    }

    /// <summary>
    /// Fits <c>target(r) ≈ Σ c_k basis(r, k)</c> on 0 to 1 with the smallest largest deviation (iteratively reweighted least
    /// squares), returning the coefficients and that deviation.
    /// </summary>
    private static (double[] Coefficients, double Error)? Fit(int count, Func<double, int, double> basis, Func<double, double> target)
    {
        double[,] rows = new double[Samples + 1, count];
        double[] y = new double[Samples + 1], weight = new double[Samples + 1], errors = new double[Samples + 1];
        for (int i = 0; i <= Samples; i++)
        {
            double r = i / (double)Samples;
            for (int k = 0; k < count; k++)
            {
                rows[i, k] = basis(r, k);
            }

            y[i] = target(r);
            weight[i] = 1;
        }

        (double[] Coefficients, double Error)? best = null;
        double[,] a = new double[count, count];
        for (int round = 0; round < 40; round++)
        {
            double[] b = new double[count];
            Array.Clear(a);
            for (int i = 0; i <= Samples; i++)
            {
                for (int j = 0; j < count; j++)
                {
                    b[j] += weight[i] * rows[i, j] * y[i];
                    for (int k = 0; k < count; k++)
                    {
                        a[j, k] += weight[i] * rows[i, j] * rows[i, k];
                    }
                }
            }

            if (Solve(a, b) is not double[] c)
            {
                return null;
            }

            double worst = 0;
            for (int i = 0; i <= Samples; i++)
            {
                double fit = 0;
                for (int k = 0; k < count; k++)
                {
                    fit += rows[i, k] * c[k];
                }

                errors[i] = Math.Abs(fit - y[i]);
                worst = Math.Max(worst, errors[i]);
            }

            if (best is null || worst < best.Value.Error)
            {
                best = (c, worst);
            }

            double mean = weight.Average();
            for (int i = 0; i <= Samples; i++)
            {
                weight[i] *= (0.3 + (errors[i] / Math.Max(worst, 1e-15))) / mean;
            }
        }

        return best;
    }

    /// <summary>Gaussian elimination with partial pivoting, on the caller's matrix and vector.</summary>
    private static double[]? Solve(double[,] a, double[] b)
    {
        int n = b.Length;
        for (int column = 0; column < n; column++)
        {
            int pivot = column;
            for (int row = column + 1; row < n; row++)
            {
                if (Math.Abs(a[row, column]) > Math.Abs(a[pivot, column]))
                {
                    pivot = row;
                }
            }

            if (!double.IsFinite(a[pivot, column]) || Math.Abs(a[pivot, column]) < 1e-12)
            {
                return null;
            }

            for (int k = 0; k < n; k++)
            {
                (a[column, k], a[pivot, k]) = (a[pivot, k], a[column, k]);
            }

            (b[column], b[pivot]) = (b[pivot], b[column]);
            for (int row = column + 1; row < n; row++)
            {
                double factor = a[row, column] / a[column, column];
                for (int k = column; k < n; k++)
                {
                    a[row, k] -= factor * a[column, k];
                }

                b[row] -= factor * b[column];
            }
        }

        double[] x = new double[n];
        for (int i = n - 1; i >= 0; i--)
        {
            double sum = b[i];
            for (int j = i + 1; j < n; j++)
            {
                sum -= a[i, j] * x[j];
            }

            x[i] = sum / a[i, i];
        }

        return x.All(double.IsFinite) ? x : null;
    }

    private static double Hypot(double x, double y) => Math.Sqrt((x * x) + (y * y));

    /// <summary>The optical centre as DNG gives it (fractions of the active area) and the radius that is 1 in an opcode.</summary>
    private readonly struct Geometry
    {
        public Geometry(Rect active, double centreX, double centreY)
        {
            double x = centreX - active.X, y = centreY - active.Y;
            X = x / active.Width;
            Y = y / active.Height;
            Far = Hypot(Math.Max(x, active.Width - x), Math.Max(y, active.Height - y));
        }

        public double X { get; }

        public double Y { get; }

        public double Far { get; }
    }

    private sealed record FujifilmTable(double[] Knots, double[] Values)
    {
        /// <summary>The value at a radius: linear between knots, flat outside, running to <paramref name="axis"/> at 0.</summary>
        public double At(double r, double axis)
        {
            if (Knots[0] > 0 && r < Knots[0])
            {
                return axis + ((Values[0] - axis) * Math.Max(r / Knots[0], 0));
            }

            if (r <= Knots[0])
            {
                return Values[0];
            }

            for (int i = 1; i < Knots.Length; i++)
            {
                if (Knots[i] >= r)
                {
                    return Values[i - 1] + ((Values[i] - Values[i - 1]) * (r - Knots[i - 1]) / (Knots[i] - Knots[i - 1]));
                }
            }

            return Values[^1];
        }
    }
}
