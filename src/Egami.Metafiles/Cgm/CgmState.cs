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

    public bool ClipOn { get; set; } = true;

    public (CgmPoint A, CgmPoint B)? ClipRectangle { get; set; }

    public double MitreLimit { get; set; } = 32767;
}
