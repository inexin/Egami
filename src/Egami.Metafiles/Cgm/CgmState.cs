using Egami.Pixels;

namespace Egami.Metafiles.Cgm;

/// <summary>How a size is given (ISO/IEC 8632-1 7.1): LINE, MARKER, EDGE and INTERIOR specification modes.</summary>
internal enum CgmSizeMode
{
    Absolute,
    Scaled,
    Fractional,
    Millimetres,
}

/// <summary>A size attribute: each specification mode keeps its own value; null is the default.</summary>
internal readonly record struct CgmSize(double? Absolute, double? Scaled, double? Fractional, double? Millimetres)
{
    public double? this[CgmSizeMode mode] => mode switch
    {
        CgmSizeMode.Absolute => Absolute,
        CgmSizeMode.Scaled => Scaled,
        CgmSizeMode.Fractional => Fractional,
        _ => Millimetres,
    };

    public CgmSize With(CgmSizeMode mode, double value) => mode switch
    {
        CgmSizeMode.Absolute => this with { Absolute = value },
        CgmSizeMode.Scaled => this with { Scaled = value },
        CgmSizeMode.Fractional => this with { Fractional = value },
        _ => this with { Millimetres = value },
    };
}

/// <summary>A colour as given: an index into the colour table, or a direct colour already turned into RGB.</summary>
internal readonly record struct CgmColour(int Index, RgbaF32? Direct)
{
    /// <summary>Index 1, the default of every foreground colour.</summary>
    public static CgmColour Foreground => new(1, null);

    /// <summary>Index 0, the default auxiliary colour.</summary>
    public static CgmColour Background => new(0, null);
}

/// <summary>An entry of a line or edge bundle table, with the specification mode in force when it was made.</summary>
internal readonly record struct CgmLineBundle(int Type, double Width, CgmSizeMode Mode, CgmColour Colour);

/// <summary>An entry of the marker bundle table.</summary>
internal readonly record struct CgmMarkerBundle(int Type, double Size, CgmSizeMode Mode, CgmColour Colour);

/// <summary>An entry of the text bundle table.</summary>
internal readonly record struct CgmTextBundle(int Font, int Precision, double Spacing, double Expansion, CgmColour Colour);

/// <summary>An entry of the fill bundle table.</summary>
internal readonly record struct CgmFillBundle(int Style, CgmColour Colour, int Hatch, int Pattern);

/// <summary>
/// The attributes SAVE PRIMITIVE CONTEXT keeps and an application structure may restore: the individual values, the bundle
/// indexes, the aspect source flags, the control state.
/// </summary>
internal sealed record class CgmAttributes
{
    /// <summary>One bit per ASPECT SOURCE FLAGS aspect, set for bundled.</summary>
    public int Bundled { get; set; }

    public int LineBundle { get; set; } = 1;

    public int LineType { get; set; } = 1;

    public CgmSize LineWidth { get; set; }

    public CgmColour LineColour { get; set; } = CgmColour.Foreground;

    /// <summary>
    /// The colours last given in the other COLOUR SELECTION MODE: each mode keeps its own current colours, and those of
    /// the mode in force are used (ISO/IEC 8632-1).
    /// </summary>
    public (CgmColour Line, CgmColour Marker, CgmColour Text, CgmColour Fill, CgmColour Edge, CgmColour Auxiliary) OtherModeColours
    { get; private set; } = (CgmColour.Foreground, CgmColour.Foreground, CgmColour.Foreground, CgmColour.Foreground,
        CgmColour.Foreground, CgmColour.Background);

    /// <summary>Changes to the colours of the other selection mode, and keeps those in use for the way back.</summary>
    public void SwapColourModes()
    {
        var next = OtherModeColours;
        OtherModeColours = (LineColour, MarkerColour, TextColour, FillColour, EdgeColour, Auxiliary);
        (LineColour, MarkerColour, TextColour, FillColour, EdgeColour, Auxiliary) = next;
    }

    public int LineCap { get; set; } = 1;

    public int LineJoin { get; set; } = 1;

    public int MarkerBundle { get; set; } = 1;

    public int MarkerType { get; set; } = 3;

    public CgmSize MarkerSize { get; set; }

    public CgmColour MarkerColour { get; set; } = CgmColour.Foreground;

    public int TextBundle { get; set; } = 1;

    public int TextFont { get; set; } = 1;

    public int TextPrecision { get; set; }

    public double Expansion { get; set; } = 1;

    public double Spacing { get; set; }

    public CgmColour TextColour { get; set; } = CgmColour.Foreground;

    public double? CharacterHeight { get; set; }

    public CgmPoint? Up { get; set; }

    public CgmPoint? Base { get; set; }

    public int TextPath { get; set; }

    public int AlignH { get; set; }

    public int AlignV { get; set; }

    public double ContinuousH { get; set; }

    public double ContinuousV { get; set; }

    public int CharacterSet { get; set; } = 1;

    public int Score { get; set; }

    public int RestrictedTextType { get; set; } = 1;

    public int FillBundle { get; set; } = 1;

    public int InteriorStyle { get; set; }

    public CgmColour FillColour { get; set; } = CgmColour.Foreground;

    public int Hatch { get; set; } = 1;

    public int Pattern { get; set; } = 1;

    public int EdgeBundle { get; set; } = 1;

    public int EdgeType { get; set; } = 1;

    public CgmSize EdgeWidth { get; set; }

    public CgmColour EdgeColour { get; set; } = CgmColour.Foreground;

    public bool EdgeVisible { get; set; }

    public int EdgeCap { get; set; } = 1;

    public int EdgeJoin { get; set; } = 1;

    public CgmColour Auxiliary { get; set; } = CgmColour.Background;

    public bool Transparent { get; set; } = true;

    /// <summary>Gets or sets the opacity ESCAPE 45 sets.</summary>
    public float Alpha { get; set; } = 1;

    public bool ClipOn { get; set; } = true;

    public (CgmPoint A, CgmPoint B)? ClipRectangle { get; set; }

    public double MitreLimit { get; set; } = 32767;

    public int LineDashCap { get; set; } = 1;

    public int EdgeDashCap { get; set; } = 1;

    public int LineContinuation { get; set; } = 1;

    public int EdgeContinuation { get; set; } = 1;

    public double LineOffset { get; set; }

    public double EdgeOffset { get; set; }

    /// <summary>LINE, MARKER and EDGE CLIPPING MODE: 0 locus, 1 shape, 2 locus then shape.</summary>
    public int LineClipMode { get; set; } = 1;

    public int MarkerClipMode { get; set; } = 1;

    public int EdgeClipMode { get; set; } = 1;

    public CgmPoint? FillReference { get; set; }

    /// <summary>PATTERN SIZE: the height vector, then the width vector; null is the default.</summary>
    public (CgmPoint Height, CgmPoint Width)? PatternSize { get; set; }

    public CgmGradient? Gradient { get; set; }

    /// <summary>TRANSPARENT CELL COLOUR when on: the cells of this colour are not drawn.</summary>
    public CgmColour? TransparentCell { get; set; }

    /// <summary>GENERALIZED TEXT PATH MODE: 0 off, 1 non-tangential, 2 axis-tangential.</summary>
    public int TextPathMode { get; set; }

    /// <summary>The protection regions that are on: their index and whether they clip (2) or shield (3).</summary>
    public (int Index, int Indicator)[] Protection { get; set; } = [];
}

/// <summary>INTERPOLATED INTERIOR: the style, the reference geometry from the fill reference point, the stages and colours.</summary>
internal sealed record CgmGradient(int Style, double[] Geometry, CgmSizeMode Mode, double[] Stages, CgmColour[] Colours);

/// <summary>An affine map of virtual device coordinates: x' = A x + B y + E, y' = C x + D y + F.</summary>
internal readonly record struct CgmMatrix(double A, double B, double C, double D, double E, double F)
{
    public static CgmMatrix Identity => new(1, 0, 0, 1, 0, 0);

    /// <summary>Gets how much lengths grow, taken as the square root of the area's growth.</summary>
    public double Scale => Math.Sqrt(Math.Abs((A * D) - (B * C)));

    /// <summary>Gets a value indicating whether the map's numbers, and its growth, are finite.</summary>
    public bool IsUsable =>
        double.IsFinite(A) && double.IsFinite(B) && double.IsFinite(C) && double.IsFinite(D)
        && double.IsFinite(E) && double.IsFinite(F) && double.IsFinite(Scale);

    public CgmPoint Apply(CgmPoint p) => new((A * p.X) + (B * p.Y) + E, (C * p.X) + (D * p.Y) + F);

    /// <summary>The map of a direction or a distance, which does not move.</summary>
    public CgmPoint ApplyVector(CgmPoint v) => new((A * v.X) + (B * v.Y), (C * v.X) + (D * v.Y));

    /// <summary>This map after <paramref name="first"/>.</summary>
    public CgmMatrix After(CgmMatrix first) => new(
        (A * first.A) + (B * first.C),
        (A * first.B) + (B * first.D),
        (C * first.A) + (D * first.C),
        (C * first.B) + (D * first.D),
        (A * first.E) + (B * first.F) + E,
        (C * first.E) + (D * first.F) + F);
}
