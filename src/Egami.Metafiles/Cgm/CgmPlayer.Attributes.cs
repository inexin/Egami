using Egami.Drawing;
using Egami.Pixels;

namespace Egami.Metafiles.Cgm;

/// <summary>The attribute elements (class 5) and the values in force, individual or bundled.</summary>
internal sealed partial class CgmPlayer
{
    private readonly Dictionary<int, CgmLineBundle> _lineBundles = [];
    private readonly Dictionary<int, CgmMarkerBundle> _markerBundles = [];
    private readonly Dictionary<int, CgmTextBundle> _textBundles = [];
    private readonly Dictionary<int, CgmFillBundle> _fillBundles = [];
    private readonly Dictionary<int, CgmLineBundle> _edgeBundles = [];

    private void Attribute(CgmElement element)
    {
        switch (element.Id)
        {
            case 1:
                _a.LineBundle = _reader.ReadIndex();
                break;
            case 2:
                _a.LineType = _reader.ReadIndex();
                break;
            case 3:
                _a.LineWidth = _a.LineWidth.With(_lineMode, ReadSize(_lineMode));
                break;
            case 4:
                _a.LineColour = ReadColour();
                break;
            case 5:
                _a.MarkerBundle = _reader.ReadIndex();
                break;
            case 6:
                _a.MarkerType = _reader.ReadIndex();
                break;
            case 7:
                _a.MarkerSize = _a.MarkerSize.With(_markerMode, ReadSize(_markerMode));
                break;
            case 8:
                _a.MarkerColour = ReadColour();
                break;
            case 9:
                _a.TextBundle = _reader.ReadIndex();
                break;
            case 10:
                _a.TextFont = _reader.ReadIndex();
                break;
            case 11:
                _a.TextPrecision = _reader.ReadEnum(["STRING", "CHAR", "STROKE"]);
                break;
            case 12:
                _a.Expansion = _reader.ReadReal();
                break;
            case 13:
                _a.Spacing = _reader.ReadReal();
                break;
            case 14:
                _a.TextColour = ReadColour();
                break;
            case 15:
                _a.CharacterHeight = Math.Abs(_reader.ReadVdc());
                break;
            case 16: // CHARACTER ORIENTATION
                {
                    CgmPoint up = _reader.ReadPoint(), @base = _reader.ReadPoint();
                    if (up.Length > 0 && @base.Length > 0 && (up.X * @base.Y) != (up.Y * @base.X))
                    {
                        (_a.Up, _a.Base) = (up, @base);
                    }
                    else
                    {
                        NotApplied("up and base vectors in one line are ignored");
                    }

                    break;
                }

            case 17:
                _a.TextPath = Math.Clamp(_reader.ReadEnum(["RIGHT", "LEFT", "UP", "DOWN"]), 0, 3);
                break;
            case 18: // TEXT ALIGNMENT
                _a.AlignH = _reader.ReadEnum(["NORMHORIZ", "LEFT", "CTR", "RIGHT", "CONTHORIZ"]);
                _a.AlignV = _reader.ReadEnum(["NORMVERT", "TOP", "CAP", "HALF", "BASE", "BOTTOM", "CONTVERT"]);
                _a.ContinuousH = _reader.ReadReal();
                _a.ContinuousV = _reader.ReadReal();
                break;
            case 19:
                _a.CharacterSet = _reader.ReadIndex();
                break;
            case 20: // ALTERNATE CHARACTER SET INDEX: for the upper half of 8-bit codes
                if (_reader.ReadIndex() is var alternate && alternate >= 1 && alternate <= _characterSets.Count
                    && _characterSets[alternate - 1] is not (1, "A"))
                {
                    NotApplied("the upper half of 8-bit text is read as Latin-1");
                }

                break;
            case 21:
                _a.FillBundle = _reader.ReadIndex();
                break;
            case 22:
                _a.InteriorStyle = ReadInteriorStyle();
                break;
            case 23:
                _a.FillColour = ReadColour();
                break;
            case 24:
                _a.Hatch = _reader.ReadIndex();
                break;
            case 25:
                _a.Pattern = _reader.ReadIndex();
                break;
            case 26:
                _a.EdgeBundle = _reader.ReadIndex();
                break;
            case 27:
                _a.EdgeType = _reader.ReadIndex();
                break;
            case 28:
                _a.EdgeWidth = _a.EdgeWidth.With(_edgeMode, ReadSize(_edgeMode));
                break;
            case 29:
                _a.EdgeColour = ReadColour();
                break;
            case 30:
                _a.EdgeVisible = _reader.ReadEnum(["OFF", "ON"]) == 1;
                break;
            case 31: // FILL REFERENCE POINT and PATTERN SIZE: act on hatches and patterns, which are not drawn yet
            case 33:
            case 36: // PICK IDENTIFIER: no picture effect
            case 40: // LINE TYPE INITIAL OFFSET at 0 and the continuation modes are what is drawn
            case 47:
            case 48: // symbol attributes: act on POLYSYMBOL, which is not drawn yet
            case 49:
            case 50:
            case 51:
                break;
            case 32: // PATTERN TABLE
            case 43: // INTERPOLATED INTERIOR
                NotDrawn(element);
                break;
            case 34: // COLOUR TABLE
                {
                    int index = _reader.ReadColourIndex();
                    while (_reader.HasMore && _colours.Count < 65536)
                    {
                        RgbaF32 colour = _space.Read(_reader);
                        _colours[index] = colour;
                        if (index == 0 && !_inBody)
                        {
                            _background = new CgmColour(0, colour);
                        }

                        index++;
                    }

                    break;
                }

            case 35: // ASPECT SOURCE FLAGS
                while (_reader.HasMore)
                {
                    int aspect = _reader.ReadEnum(
                    [
                        "LINETYPE", "LINEWIDTH", "LINECOLR", "MARKERTYPE", "MARKERSIZE", "MARKERCOLR", "TEXTFONTINDEX", "TEXTPREC",
                        "CHAREXPAN", "CHARSPACE", "TEXTCOLR", "INTSTYLE", "FILLCOLR", "HATCHINDEX", "PATINDEX", "EDGETYPE",
                        "EDGEWIDTH", "EDGECOLR",
                    ]);
                    bool bundled = _reader.ReadEnum(["INDIV", "BUNDLED"]) == 1;
                    if (aspect is >= 0 and < 18)
                    {
                        _a.Bundled = bundled ? _a.Bundled | (1 << aspect) : _a.Bundled & ~(1 << aspect);
                    }
                }

                break;
            case 37: // LINE CAP
                _a.LineCap = _reader.ReadIndex();
                CheckCap(_a.LineCap);
                break;
            case 38:
                _a.LineJoin = _reader.ReadIndex();
                break;
            case 39:
            case 46: // the type continuation modes
                if (_reader.ReadIndex() is 2 or 4)
                {
                    NotApplied("dash patterns restart at each contour");
                }

                break;
            case 41: // TEXT SCORE TYPE
                while (_reader.HasMore)
                {
                    int score = _reader.ReadIndex();
                    bool on = _reader.ReadEnum(["OFF", "ON"]) == 1;
                    if (score is >= 1 and <= 3)
                    {
                        _a.Score = on ? _a.Score | (1 << score) : _a.Score & ~(1 << score);
                    }
                    else if (on)
                    {
                        NotApplied($"score type {score} is not drawn");
                    }
                }

                break;
            case 42:
                _a.RestrictedTextType = _reader.ReadIndex();
                break;
            case 44: // EDGE CAP
                _a.EdgeCap = _reader.ReadIndex();
                CheckCap(_a.EdgeCap);
                break;
            case 45:
                _a.EdgeJoin = _reader.ReadIndex();
                break;
            default:
                Unknown(element);
                break;
        }
    }

    private void CheckCap(int cap)
    {
        if (cap == 5)
        {
            NotApplied("triangle caps are drawn square");
        }
    }

    private int ReadInteriorStyle() => _reader.ReadEnum(["HOLLOW", "SOLID", "PAT", "HATCH", "EMPTY", "GEOPAT", "INTERP"]);

    private bool IsBundled(int aspect) => (_a.Bundled & (1 << aspect)) != 0;

    private RgbaF32 Resolve(CgmColour colour)
    {
        if (colour.Direct is RgbaF32 direct)
        {
            return direct;
        }

        // Index 0 is the background and every index the file has not set is the foreground.
        return _colours.TryGetValue(colour.Index, out RgbaF32 found) ? found
            : colour.Index == 0 ? new RgbaF32(1, 1, 1, 1) : new RgbaF32(0, 0, 0, 1);
    }

    private SolidPaint Paint(CgmColour colour) => new(Resolve(colour)) { Antialias = _options?.Antialias ?? true };

    /// <summary>A size in points from its value in a specification mode, or the default.</summary>
    private float Points(CgmSize size, CgmSizeMode mode, bool marker)
    {
        double? given = size[mode];
        return Points(given, mode, marker);
    }

    private float Points(double? value, CgmSizeMode mode, bool marker)
    {
        double points = mode switch
        {
            // The absolute default is relative to the default VDC extent, not to the picture's.
            CgmSizeMode.Absolute => (value ?? ((_realVdc ? 1 : 32767) / (marker ? 100.0 : 1000.0))) * _scale,
            CgmSizeMode.Scaled => (value ?? 1) * (marker ? LongestSide / 100 : Nominal),
            CgmSizeMode.Fractional => (value ?? (marker ? 0.01 : 0.001)) * _width,
            _ => (value ?? (marker ? 2.5 : 0.35)) * 72 / 25.4,
        };
        return (float)Math.Clamp(points, 0, 1e6);
    }

    /// <summary>A line's type, width in points and colour as LINE or EDGE attributes and bundles give them.</summary>
    private (int Type, float Width, CgmColour Colour) LineStyle(bool edge)
    {
        int first = edge ? 15 : 0;
        CgmLineBundle bundle = default;
        bool found = (_a.Bundled & (7 << first)) != 0
            && (edge ? _edgeBundles : _lineBundles).TryGetValue(edge ? _a.EdgeBundle : _a.LineBundle, out bundle);
        int type = found && IsBundled(first) ? bundle.Type : edge ? _a.EdgeType : _a.LineType;
        float width = found && IsBundled(first + 1)
            ? Points(bundle.Width, bundle.Mode, marker: false)
            : Points(edge ? _a.EdgeWidth : _a.LineWidth, edge ? _edgeMode : _lineMode, marker: false);
        CgmColour colour = found && IsBundled(first + 2) ? bundle.Colour : edge ? _a.EdgeColour : _a.LineColour;
        // A line thinner than half a point all but vanishes on a screen.
        return (type, Math.Max(width, 0.5f), colour);
    }
}
