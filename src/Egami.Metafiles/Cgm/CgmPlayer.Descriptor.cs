using System.Text;

namespace Egami.Metafiles.Cgm;

/// <summary>The metafile descriptor (class 1), picture descriptor (class 2) and control elements (class 3).</summary>
internal sealed partial class CgmPlayer
{
    private readonly List<string> _fonts = [];
    private readonly List<(int Type, string Tail)> _characterSets = [];
    private Encoding _stringEncoding = Encoding.Latin1;
    private bool _directColour;
    private bool _metric;
    private double _metricFactor = 1;
    private CgmSizeMode _lineMode = CgmSizeMode.Scaled;
    private CgmSizeMode _markerMode = CgmSizeMode.Scaled;
    private CgmSizeMode _edgeMode = CgmSizeMode.Scaled;
    private CgmSizeMode _interiorMode = CgmSizeMode.Absolute;
    private (CgmPoint A, CgmPoint B)? _extent;
    private CgmColour? _background;
    private bool _realVdc;
    private int _version = 1;

    private void ReadMetafileName()
    {
        ReadOnlySpan<byte> name = _reader.HasMore ? _reader.ReadString() : default;
        _stringEncoding = UnicodeEscape(name, out _) ?? Encoding.Latin1;
    }

    /// <summary>
    /// The escape sequence that switches a string to Unicode: ESC 2/5 4/7 or ESC 2/5 2/15 4/7 to 4/9 for UTF-8, ESC 2/5 2/15
    /// with 4/0, 4/3, 4/5 or 4/10 to 4/12 for UTF-16; null when the string does not start with one.
    /// </summary>
    private static Encoding? UnicodeEscape(ReadOnlySpan<byte> text, out int length)
    {
        length = 0;
        if (text.StartsWith("\u001b%G"u8))
        {
            length = 3;
            return Encoding.UTF8;
        }

        if (text.Length < 4 || !text.StartsWith("\u001b%/"u8))
        {
            return null;
        }

        length = 4;
        return UnicodeTail(((char)text[3]).ToString());
    }

    /// <summary>The encoding a complete code's designation tail names (with or without its "/"), or null.</summary>
    private static Encoding? UnicodeTail(string tail) => tail.TrimStart('/') switch
    {
        "G" or "H" or "I" => Encoding.UTF8,
        "@" or "C" or "E" or "J" or "K" or "L" => Encoding.BigEndianUnicode,
        _ => null,
    };

    /// <summary>A string outside graphical text (SF): Latin-1, or Unicode where the file says so.</summary>
    private string ReadName() => Decode(_reader.ReadString());

    private string Decode(ReadOnlySpan<byte> bytes)
    {
        return UnicodeEscape(bytes, out int skip) is Encoding escaped
            ? escaped.GetString(bytes[skip..])
            : _stringEncoding.GetString(bytes);
    }

    private void MetafileDescriptor(CgmElement element)
    {
        switch (element.Id)
        {
            case 1: // METAFILE VERSION
                _version = _reader.ReadInt();
                break;
            case 7: // COLOUR PRECISION and COLOUR INDEX PRECISION: clear text gives the largest value, which tiles need
            case 8:
                if (_reader is CgmTextReader)
                {
                    int bits = Math.Max(32 - int.LeadingZeroCount(Math.Max(_reader.ReadInt(), 1)), 1);
                    (_textColourBits, _textIndexBits) = element.Id == 7 ? (bits, _textIndexBits) : (_textColourBits, bits);
                }

                break;
            case 4: // the precisions: applied by the reader
            case 5:
            case 6:
            case 16:
            case 9: // MAXIMUM COLOUR INDEX
            case 11: // METAFILE ELEMENT LIST
            case 15: // CHARACTER CODING ANNOUNCER
            case 17: // MAXIMUM VDC EXTENT
            case 23: // SYMBOL LIBRARY LIST
            case 24: // PICTURE DIRECTORY
                break;
            case 2: // METAFILE DESCRIPTION
                Description = ReadName();

                // Versions 1 and 2 cannot name a RESTRICTED TEXT TYPE; the WebCGM profile gives them boxed-cap.
                if (_version < 3 && Description.Contains("ProfileId:WebCGM", StringComparison.Ordinal))
                {
                    _a.RestrictedTextType = 2;
                }

                break;
            case 3: // VDC TYPE
                _realVdc = _reader.ReadEnum(["INTEGER", "REAL"]) == 1;
                break;
            case 18: // SEGMENT PRIORITY EXTENT
                _minimumPriority = _reader.ReadInt();
                break;
            case 10:
                _space.ReadExtent(_reader);
                break;
            case 12: // METAFILE DEFAULTS REPLACEMENT
                ReplaceDefaults();
                break;
            case 13: // FONT LIST
                _fonts.Clear();
                while (_reader.HasMore)
                {
                    _fonts.Add(ReadName());
                }

                break;
            case 14: // CHARACTER SET LIST
                _characterSets.Clear();
                while (_reader.HasMore)
                {
                    int type = _reader.ReadEnum(["STD94", "STD96", "STD94MULTIBYTE", "STD96MULTIBYTE", "COMPLETECODE"]);
                    _characterSets.Add((type, ReadName()));
                }

                break;
            case 19: // COLOUR MODEL
                {
                    int model = _reader.ReadIndex();
                    if (model is >= CgmColourSpace.Rgb and <= CgmColourSpace.RgbRelated)
                    {
                        _space.Model = model;
                    }
                    else
                    {
                        NotApplied($"colour model {model} is not known; RGB is used");
                    }

                    break;
                }

            case 20: // COLOUR CALIBRATION
            case 21: // FONT PROPERTIES
            case 22: // GLYPH MAPPING
                NotDrawn(element);
                break;
            default:
                Unknown(element);
                break;
        }
    }

    private void ReplaceDefaults()
    {
        CgmReader outer = _reader;
        _reader = outer.OpenNested();
        try
        {
            while (_reader.MoveNext())
            {
                // A replacement cannot hold another one.
                if (_reader.Element.Code != ((1 << 7) | 12) && _reader.Element.Class is 2 or 3 or 5 or 6 or 7 or 8)
                {
                    Step();
                }
            }
        }
        finally
        {
            _reader = outer;
        }
    }

    private void PictureDescriptor(CgmElement element)
    {
        switch (element.Id)
        {
            case 1: // SCALING MODE
                {
                    _metric = _reader.ReadEnum(["ABSTRACT", "METRIC"]) == 1;
                    double factor = _reader.HasMore ? _reader.ReadScaleFactor() : 1;
                    _metricFactor = factor > 0 ? factor : 1;
                    if (_metric && !(factor > 0))
                    {
                        NotApplied("a metric scale factor of zero or less is taken as 1 millimetre");
                    }

                    break;
                }

            case 2: // COLOUR SELECTION MODE
                bool direct = _reader.ReadEnum(["INDEXED", "DIRECT"]) == 1;
                if (direct != _directColour)
                {
                    _directColour = direct;
                    _a.SwapColourModes();
                }

                break;
            case 3:
                _lineMode = ReadSizeMode();
                break;
            case 4:
                _markerMode = ReadSizeMode();
                break;
            case 5:
                _edgeMode = ReadSizeMode();
                break;
            case 6: // VDC EXTENT
                {
                    CgmPoint a = _reader.ReadPoint(), b = _reader.ReadPoint();
                    if (a.X != b.X && a.Y != b.Y)
                    {
                        _extent = (a, b);
                    }
                    else
                    {
                        NotApplied("an empty extent is ignored");
                    }

                    break;
                }

            case 7: // BACKGROUND COLOUR
                {
                    Pixels.RgbaF32 colour = _space.Read(_reader);
                    _background = new CgmColour(0, colour);
                    _colours[0] = colour;
                    break;
                }

            case 8:
            case 9:
            case 10:
                Warn("Metafile.CgmElementNotDrawn", element, "", $"{element} is not applied; the VDC extent gives the picture's size.");
                break;
            case 11: // LINE REPRESENTATION
                {
                    int index = _reader.ReadIndex(), type = _reader.ReadIndex();
                    double width = ReadSize(_lineMode);
                    _lineBundles[index] = new CgmLineBundle(type, width, _lineMode, ReadColour());
                    break;
                }

            case 12: // MARKER REPRESENTATION
                {
                    int index = _reader.ReadIndex(), type = _reader.ReadIndex();
                    double size = ReadSize(_markerMode);
                    _markerBundles[index] = new CgmMarkerBundle(type, size, _markerMode, ReadColour());
                    break;
                }

            case 13: // TEXT REPRESENTATION
                {
                    int index = _reader.ReadIndex(), font = _reader.ReadIndex(), precision = _reader.ReadEnum(["STRING", "CHAR", "STROKE"]);
                    double spacing = _reader.ReadReal(), expansion = _reader.ReadReal();
                    _textBundles[index] = new CgmTextBundle(font, precision, spacing, expansion, ReadColour());
                    break;
                }

            case 14: // FILL REPRESENTATION
                {
                    int index = _reader.ReadIndex(), style = ReadInteriorStyle();
                    CgmColour colour = ReadColour();
                    int hatch = _reader.ReadIndex(), pattern = _reader.ReadIndex();
                    _fillBundles[index] = new CgmFillBundle(style, colour, hatch, pattern);
                    break;
                }

            case 15: // EDGE REPRESENTATION
                {
                    int index = _reader.ReadIndex(), type = _reader.ReadIndex();
                    double width = ReadSize(_edgeMode);
                    _edgeBundles[index] = new CgmLineBundle(type, width, _edgeMode, ReadColour());
                    break;
                }

            case 16:
                _interiorMode = ReadSizeMode();
                break;
            case 17:
                DefineLineType();
                break;
            case 18:
                DefineHatch();
                break;
            case 19:
                DefineGeometricPattern();
                break;
            case 20: // APPLICATION STRUCTURE DIRECTORY: offsets this reader does not need
                break;
            default:
                Unknown(element);
                break;
        }
    }

    /// <summary>A clipping mode. Locus then shape comes to the same as shape here.</summary>
    private int ReadClipMode() => Math.Clamp(_reader.ReadEnum(["LOCUS", "SHAPE", "LOCUSTHENSHAPE"]), 0, 2);

    private CgmSizeMode ReadSizeMode()
    {
        int mode = _reader.ReadEnum(["ABS", "SCALED", "FRACTIONAL", "MM"]);
        return mode is >= 0 and <= 3 ? (CgmSizeMode)mode : CgmSizeMode.Scaled;
    }

    /// <summary>A size specification (SS): a VDC in absolute mode, a real otherwise.</summary>
    private double ReadSize(CgmSizeMode mode) => mode == CgmSizeMode.Absolute ? _reader.ReadVdc() : _reader.ReadReal();

    /// <summary>A colour (CO): an index or a direct colour, as COLOUR SELECTION MODE says.</summary>
    private CgmColour ReadColour() => _directColour
        ? new CgmColour(-1, _space.Read(_reader))
        : new CgmColour(_reader.ReadColourIndex(), null);

    private void Control(CgmElement element)
    {
        switch (element.Id)
        {
            case 1: // VDC precisions: applied by the reader
            case 2:
                break;
            case 20: // TRANSPARENT CELL COLOUR
                {
                    bool on = _reader.ReadEnum(["OFF", "ON"]) == 1;
                    CgmColour colour = ReadColour();
                    _a.TransparentCell = on ? colour : null;
                    break;
                }

            case 3:
                _a.Auxiliary = ReadColour();
                break;
            case 4:
                _a.Transparent = _reader.ReadEnum(["OFF", "ON"]) == 1;
                break;
            case 5:
                (CgmPoint, CgmPoint) rectangle = (_reader.ReadPoint(), _reader.ReadPoint());
                if (_a.ClipRectangle != rectangle)
                {
                    _a.ClipRectangle = rectangle;
                    ClipChanged();
                }

                break;
            case 6:
                bool clipOn = _reader.ReadEnum(["OFF", "ON"]) == 1;
                if (_a.ClipOn != clipOn)
                {
                    _a.ClipOn = clipOn;
                    ClipChanged();
                }

                break;
            case 7:
                _a.LineClipMode = ReadClipMode();
                break;
            case 8:
                _a.MarkerClipMode = ReadClipMode();
                break;
            case 9:
                _a.EdgeClipMode = ReadClipMode();
                break;
            case 10:
                CloseRegion();
                break;
            case 17: // PROTECTION REGION INDICATOR: 1 off, 2 clip, 3 shield
                {
                    int index = _reader.ReadIndex(), indicator = _reader.ReadInt();
                    (int Index, int Indicator)[] others = [.. _a.Protection.Where(p => p.Index != index)];
                    _a.Protection = indicator is 2 or 3 && others.Length < MaximumRegions ? [.. others, (index, indicator)] : others;
                    ClipChanged();
                    break;
                }

            case 11: // SAVE PRIMITIVE CONTEXT
                {
                    int name = _reader.ReadName();
                    if (_saved.Count < 1024 || _saved.ContainsKey(name))
                    {
                        _saved[name] = _a with { };
                    }

                    break;
                }

            case 12: // RESTORE PRIMITIVE CONTEXT
                if (_saved.TryGetValue(_reader.ReadName(), out CgmAttributes? kept))
                {
                    _a = kept with { };
                    ClipChanged();
                }
                else
                {
                    NotApplied("no context of that name was saved");
                }

                break;
            case 18: // GENERALIZED TEXT PATH MODE
                _a.TextPathMode = Math.Clamp(_reader.ReadEnum(["OFF", "NONAXIS", "AXIS"]), 0, 2);
                break;
            case 19:
                _a.MitreLimit = Math.Max(_reader.ReadReal(), 1);
                break;
            default:
                Unknown(element);
                break;
        }
    }
}
