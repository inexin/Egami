using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace Egami.Colors;

/// <summary>
/// The adaptive HDR metadata of SMPTE ST 2094-50 (its ICC form is called a headroom adaptive gain curve): the picture's HDR
/// reference white and, if its maker gave one, the curve that says how to show it on screens with other headrooms.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ColorManagement.cs" region="adaptive-tone-map"/>
/// </example>
public sealed class AdaptiveToneMap : IEquatable<AdaptiveToneMap>
{
    private const double DefaultWhite = 203;

    /// <summary>Creates the metadata.</summary>
    /// <param name="curve">The tone mapping curve, or <see langword="null"/> to leave tone mapping to whoever shows the picture.</param>
    /// <param name="referenceWhite">
    /// The luminance of HDR reference white in cd/m², above 0 and at most 10,000. It is stored in steps of 0.2, from 0.2.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">The reference white is out of range.</exception>
    public AdaptiveToneMap(HeadroomCurve? curve = null, double referenceWhite = DefaultWhite)
    {
        if (!(referenceWhite > 0 && referenceWhite <= 10000))
        {
            throw new ArgumentOutOfRangeException(nameof(referenceWhite), referenceWhite, "Reference white is above 0 and at most 10,000 cd/m².");
        }

        Curve = curve;
        ReferenceWhite = referenceWhite;
    }

    /// <summary>Gets the luminance of HDR reference white in cd/m².</summary>
    public double ReferenceWhite { get; }

    /// <summary>Gets the tone mapping curve, or <see langword="null"/>.</summary>
    public HeadroomCurve? Curve { get; }

    /// <summary>
    /// Reads the metadata from its bytes (SMPTE ST 2094-50 Annex C). Bytes after the structure are ignored, as the standard
    /// asks.
    /// </summary>
    /// <param name="data">The bytes, without any container or T.35 header.</param>
    /// <param name="toneMap">The metadata, or <see langword="null"/>.</param>
    /// <returns>
    /// <see langword="false"/> for bytes that are cut short, that need a newer version of the standard, or whose curve breaks
    /// one of its rules. Such metadata is to be ignored.
    /// </returns>
    public static bool TryParse(ReadOnlySpan<byte> data, [NotNullWhen(true)] out AdaptiveToneMap? toneMap)
    {
        var reader = new Reader(data);
        toneMap = Read(ref reader);
        return toneMap is not null;
    }

    /// <summary>
    /// Writes the metadata to its bytes (SMPTE ST 2094-50 Annex C), rounding values to the precision the standard stores.
    /// </summary>
    /// <returns>The bytes.</returns>
    /// <exception cref="InvalidOperationException">
    /// Two control points of a curve are closer in X than the 0.001 the bytes hold, with different Y.
    /// </exception>
    public ReadOnlyMemory<byte> ToBytes()
    {
        var bytes = new List<byte>(16);
        int white = (int)Math.Clamp(Math.Round(ReferenceWhite * 5), 1, 50000);
        bool customWhite = white != (int)(DefaultWhite * 5);

        bytes.Add(0); // application_version and minimum_application_version are both 0.
        bytes.Add((byte)((customWhite ? 0x80 : 0) | (Curve is not null ? 0x40 : 0)));
        if (customWhite)
        {
            Add(bytes, white);
        }

        if (Curve is HeadroomCurve curve)
        {
            Write(bytes, curve);
        }

        return bytes.ToArray();
    }

    /// <inheritdoc/>
    public bool Equals(AdaptiveToneMap? other) =>
        other is not null && ReferenceWhite == other.ReferenceWhite && Equals(Curve, other.Curve);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as AdaptiveToneMap);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(ReferenceWhite, Curve);

    private static AdaptiveToneMap? Read(ref Reader r)
    {
        // Table C.1: application_version u(3), minimum_application_version u(3), reserved u(2). Reserved bits are not checked,
        // so that a later version may use them without raising the minimum version.
        if (((r.Byte() >> 2) & 7) != 0)
        {
            return null;
        }

        // Table C.2.
        int flags = r.Byte();
        double white = (flags & 0x80) != 0 ? Math.Clamp(r.UInt16(), 1, 50000) / 5.0 : DefaultWhite;
        HeadroomCurve? curve = null;
        if ((flags & 0x40) != 0)
        {
            curve = ReadCurve(ref r);
            if (curve is null)
            {
                return null;
            }
        }

        return r.Truncated ? null : new AdaptiveToneMap(curve, white);
    }

    // Tables C.3 to C.5.
    private static HeadroomCurve? ReadCurve(ref Reader r)
    {
        int baselineRaw = r.UInt16();
        double baseline = Math.Min(baselineRaw, 60000) / 10000.0;
        int flags = r.Byte();
        if ((flags & 0x80) != 0)
        {
            return r.Truncated ? null : HeadroomCurve.Standard(baseline);
        }

        int count = Math.Min((flags >> 4) & 7, 4);
        int mode = (flags >> 2) & 3;
        bool commonMix = (flags & 2) != 0, commonCurve = (flags & 1) != 0;

        ColorPrimaries primaries = mode switch
        {
            0 => ColorPrimaries.Rec709,
            1 => ColorPrimaries.DisplayP3,
            2 => ColorPrimaries.Rec2020,
            _ => new ColorPrimaries(Point(ref r), Point(ref r), Point(ref r), Point(ref r)),
        };

        var alternates = new HeadroomAlternate[count];
        ComponentMix mix = default;
        Span<double> x = stackalloc double[32];
        int points = 0;
        bool automatic = false;
        for (int a = 0; a < count; a++)
        {
            int headroomRaw = r.UInt16();
            if (a == 0 || !commonMix)
            {
                mix = ReadMix(ref r);
            }

            if (a == 0 || !commonCurve)
            {
                int header = r.Byte();
                points = (header >> 3) + 1;
                automatic = (header & 4) != 0;
                for (int c = 0; c < points; c++)
                {
                    x[c] = Math.Min(r.UInt16(), 64000) / 1000.0;
                }
            }

            // C.3.7: the bytes hold the size of each Y; its sign follows from the two headrooms.
            double sign = baselineRaw < headroomRaw ? 1 : -1;
            var curve = new GainCurvePoint[points];
            for (int c = 0; c < points; c++)
            {
                int y = Math.Min(r.UInt16(), 60000);
                curve[c] = new GainCurvePoint(x[c], y == 0 ? 0 : sign * y / 10000.0, 0);
            }

            if (!automatic)
            {
                for (int c = 0; c < points; c++)
                {
                    int theta = Math.Clamp(r.UInt16(), 1, 35999);
                    curve[c] = curve[c] with { Slope = Math.Tan((theta - 18000) * (Math.PI / 36000)) };
                }
            }

            if (r.Truncated || !mix.IsValid || GainCurve.Problem(curve) is not null)
            {
                return null;
            }

            GainCurve gain;
            if (automatic)
            {
                var plain = new (double X, double Y)[points];
                for (int c = 0; c < points; c++)
                {
                    plain[c] = (curve[c].X, curve[c].Y);
                }

                gain = GainCurve.WithAutomaticSlopes(plain);
            }
            else
            {
                gain = new GainCurve(curve);
            }

            alternates[a] = new HeadroomAlternate(Math.Min(headroomRaw, 60000) / 10000.0, gain, mix);
        }

        return r.Truncated || HeadroomCurve.Problem(baseline, alternates, primaries) is not null
            ? null
            : new HeadroomCurve(baseline, alternates, primaries);

        static Chromaticity Point(ref Reader r) => new(Math.Min(r.UInt16(), 50000) / 50000.0, Math.Min(r.UInt16(), 50000) / 50000.0);
    }

    // Table C.4 and C.3.6.
    private static ComponentMix ReadMix(ref Reader r)
    {
        int header = r.Byte();
        switch (header >> 6)
        {
            case 0:
                return ComponentMix.Largest;
            case 1:
                return ComponentMix.PerChannel;
            case 2:
                return ComponentMix.Balanced;
        }

        Span<double> k = stackalloc double[6];
        k.Clear();
        for (int i = 0; i < 6; i++)
        {
            if ((header & (0x20 >> i)) != 0)
            {
                k[i] = Math.Min(r.UInt16(), 50000) / 50000.0;
            }
        }

        return new ComponentMix(k[0], k[1], k[2], k[3], k[4], k[5]);
    }

    private static void Write(List<byte> bytes, HeadroomCurve curve)
    {
        Add(bytes, (int)Math.Round(curve.BaselineHeadroom * 10000));
        if (curve.IsStandard)
        {
            bytes.Add(0x80);
            return;
        }

        int count = curve.Alternates.Count;
        ColorPrimaries primaries = curve.Primaries;
        int mode = primaries == ColorPrimaries.Rec709 ? 0
            : primaries == ColorPrimaries.DisplayP3 ? 1
            : primaries == ColorPrimaries.Rec2020 ? 2
            : 3;

        var mixes = new byte[count][];
        var headers = new byte[count][];
        for (int a = 0; a < count; a++)
        {
            mixes[a] = MixBytes(curve.Alternates[a].Mix);
            headers[a] = HeaderBytes(curve.Alternates[a].Gain);
        }

        bool commonMix = count > 1 && Array.TrueForAll(mixes, m => m.AsSpan().SequenceEqual(mixes[0]));
        bool commonCurve = count > 1 && Array.TrueForAll(headers, h => h.AsSpan().SequenceEqual(headers[0]));
        bytes.Add((byte)((count << 4) | (mode << 2) | (commonMix ? 2 : 0) | (commonCurve ? 1 : 0)));
        if (mode == 3)
        {
            foreach (Chromaticity c in (ReadOnlySpan<Chromaticity>)[primaries.Red, primaries.Green, primaries.Blue, primaries.White])
            {
                Add(bytes, (int)Math.Round(c.X * 50000));
                Add(bytes, (int)Math.Round(c.Y * 50000));
            }
        }

        for (int a = 0; a < count; a++)
        {
            HeadroomAlternate alternate = curve.Alternates[a];
            Add(bytes, (int)Math.Round(alternate.Headroom * 10000));
            if (a == 0 || !commonMix)
            {
                bytes.AddRange(mixes[a]);
            }

            if (a == 0 || !commonCurve)
            {
                bytes.AddRange(headers[a]);
            }

            IReadOnlyList<GainCurvePoint> points = alternate.Gain.Points;
            for (int c = 0; c < points.Count; c++)
            {
                int y = StoredY(points[c]);
                if (c > 0 && Math.Round(points[c].X * 1000) == Math.Round(points[c - 1].X * 1000) && y != StoredY(points[c - 1]))
                {
                    throw new InvalidOperationException("Control points closer than 0.001 in X with different Y cannot be written.");
                }

                Add(bytes, y);
            }

            if (!alternate.Gain.HasAutomaticSlopes)
            {
                foreach (GainCurvePoint point in points)
                {
                    double theta = Math.Round((Math.Atan(point.Slope) * (36000 / Math.PI)) + 18000);
                    Add(bytes, (int)Math.Clamp(theta, 1, 35999));
                }
            }
        }

        static int StoredY(GainCurvePoint point) => (int)Math.Abs(Math.Round(point.Y * 10000));
    }

    // component_mixing_type and, for type 3, the weights that are not 0.
    private static byte[] MixBytes(ComponentMix mix)
    {
        if (mix == ComponentMix.Largest)
        {
            return [0];
        }

        if (mix == ComponentMix.PerChannel)
        {
            return [0x40];
        }

        if (mix == ComponentMix.Balanced)
        {
            return [0x80];
        }

        ReadOnlySpan<double> k = [mix.Red, mix.Green, mix.Blue, mix.Max, mix.Min, mix.Component];
        double largest = Math.Max(Math.Max(Math.Max(k[0], k[1]), Math.Max(k[2], k[3])), Math.Max(k[4], k[5]));

        // Only the weights' ratios count, so weights that would all round to 0 are scaled up.
        double scale = Math.Round(largest * 50000) == 0 ? 1 / largest : 1;
        var bytes = new List<byte>(13) { 0xC0 };
        for (int i = 0; i < 6; i++)
        {
            int raw = (int)Math.Round(k[i] * scale * 50000);
            if (raw != 0)
            {
                bytes[0] |= (byte)(0x20 >> i);
                Add(bytes, raw);
            }
        }

        return [.. bytes];
    }

    // The gain curve's header byte and X values, which curves can share.
    private static byte[] HeaderBytes(GainCurve curve)
    {
        IReadOnlyList<GainCurvePoint> points = curve.Points;
        var bytes = new List<byte>(1 + (points.Count * 2))
        {
            (byte)(((points.Count - 1) << 3) | (curve.HasAutomaticSlopes ? 4 : 0)),
        };
        foreach (GainCurvePoint point in points)
        {
            Add(bytes, (int)Math.Round(point.X * 1000));
        }

        return [.. bytes];
    }

    private static void Add(List<byte> bytes, int value)
    {
        Span<byte> two = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(two, (ushort)value);
        bytes.Add(two[0]);
        bytes.Add(two[1]);
    }

    // Reads past the end give 0 and set Truncated.
    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public bool Truncated { get; private set; }

        public int Byte()
        {
            if (_position >= _data.Length)
            {
                Truncated = true;
                return 0;
            }

            return _data[_position++];
        }

        public int UInt16() => (Byte() << 8) | Byte();
    }
}
