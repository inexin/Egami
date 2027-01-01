using System.Numerics;

using Egami.Drawing;

namespace Egami.Metafiles.Cgm;

/// <summary>
/// Segments (ISO/IEC 8632-1 6.10): kept as the place in the file where they stand, and read again where they are copied,
/// with the attributes bound when they were defined unless the inheritance filter says otherwise. Segments with a display
/// priority above the lowest are drawn after the rest of the picture.
/// </summary>
internal sealed partial class CgmPlayer
{
    private const int MaximumSegments = 4096;
    private const int MaximumNesting = 16;

    /// <summary>The bytes of elements copies may read again, beyond twice the file's own.</summary>
    private const long ReplayBytes = 32 << 20;

    /// <summary>
    /// The device pixels a picture's geometric patterns may be rendered at, in all sizes together, the least one size counts,
    /// and the sizes a picture keeps rendered.
    /// </summary>
    private const long MaximumPatternPixels = 32 << 20, SmallestPatternCost = 1 << 16;

    private const int KeptPatternSizes = 8;
    private const int ElementClipRectangle = (3 << 7) | 5;
    private const int ElementClipIndicator = (3 << 7) | 6;

    private static readonly string[] s_filterWords =
    [
        "LINEINDEX", "LINETYPE", "LINEWIDTH", "LINECOLR", "LINECLIPMODE", "MARKERINDEX", "MARKERTYPE", "MARKERSIZE", "MARKERCOLR",
        "MARKERCLIPMODE", "TEXTINDEX", "TEXTFONTINDEX", "TEXTPREC", "CHAREXPAN", "CHARSPACE", "TEXTCOLR", "CHARHEIGHT", "CHARORI",
        "TEXTPATH", "TEXTALIGN", "FILLINDEX", "INTSTYLE", "FILLCOLR", "HATCHINDEX", "PATINDEX", "EDGEINDEX", "EDGETYPE",
        "EDGEWIDTH", "EDGECOLR", "EDGEVIS", "EDGECLIPMODE", "FILLREFPT", "PATSIZE", "AUXCOLR", "TRANSPARENCY", "LINEATTR",
        "MARKERATTR", "TEXPRESANDPLACEMATTR", "TEXTPLACEMANDORIATTR", "FILLATTR", "EDGEATTR", "PATATTR", "OUTPUTCTRL", "PICKID",
        "ALLATTRCTRL", "ALLINH", "LINETYPEASF", "LINEWIDTHASF", "LINECOLRASF", "MARKERTYPEASF", "MARKERSIZEASF", "MARKERCOLRASF",
        "TEXTFONTINDEXASF", "TEXTPRECASF", "CHAREXPANASF", "CHARSPACEASF", "TEXTCOLRASF", "INTSTYLEASF", "FILLCOLRASF",
        "HATCHINDEXASF", "PATINDEXASF", "EDGETYPEASF", "EDGEWIDTHASF", "EDGECOLRASF", "ALLLINE", "ALLMARKER", "ALLTEXT",
        "ALLFILL", "ALLEDGE", "ALL", "MITRELIMIT", "LINECAP", "LINEJOIN", "LINETYPECONT", "LINETYPEINITOFFSET", "TEXTSCORETYPE",
        "RESTRTEXTTYPE", "INTERPOLATEDINTERIOR", "EDGECAP", "EDGEJOIN", "EDGETYPECONT", "EDGETYPEINITOFFSET", "SYMBOLLIBINDEX",
        "SYMBOLCOLR", "SYMBOLSIZE", "SYMBOLORI", "SYMBOLATTR", "STLIST", "SEG",
    ];

    private readonly Dictionary<int, Segment> _segments = [];
    private readonly Dictionary<int, (int Segment, CgmPoint A, CgmPoint B)> _geometricPatterns = [];
    private readonly Dictionary<int, (int Colours, Picture Picture)> _patternPictures = [];
    private readonly Dictionary<int, HashSet<(int, int)>> _patternSizes = [];
    private readonly List<Segment> _deferred = [];
    private long _patternPixels;

    /// <summary>The element codes a copied segment takes from the current state, and the aspect source flags.</summary>
    private readonly HashSet<int> _inherited = [];
    private int _inheritedAspects;
    private bool _intersectClips;

    private Segment? _open;
    private Canvas? _hidden;
    private int _minimumPriority;
    private int _nesting;
    private int _replayBudget = 250_000;
    private long _replayBytes;

    /// <summary>The codes and aspects the segment being copied must not set for itself; null outside a copy.</summary>
    private HashSet<int>? _ignored;
    private int _ignoredAspects;

    private void BeginSegment()
    {
        // Segments do not nest. One still open ends here: hiding the canvas a second time would lose it.
        if (_open is not null)
        {
            NotApplied("a segment begun inside another ends the one before");
            EndSegment();
        }

        // A segment with no identifier is still read as one: its contents must not be drawn where they only stand.
        int name = _reader.HasMore ? _reader.ReadName() : 0;
        Segment segment = new(_reader.Fork(), _a with { }, Modes) { Priority = _minimumPriority };

        // The segment's own attributes stand first.
        CgmReader reader = _reader, peek = _reader.Fork();
        while (peek.MoveNext() && peek.Element.Class == 8 && peek.Element.Id is >= 4 and <= 7)
        {
            _reader = peek;
            try
            {
                SegmentAttribute(segment, peek.Element);
            }
            finally
            {
                _reader = reader;
            }
        }

        if (_segments.Count < MaximumSegments || _segments.ContainsKey(name))
        {
            _segments[name] = segment;
        }
        else
        {
            NotApplied("segments beyond 4096 are not kept");
        }

        if (!_inBody)
        {
            // A global or picture descriptor segment is drawn only where it is copied.
            SkipTo(7);
            return;
        }

        EndGroups();
        FlushText();
        _open = segment;
        _matrix = segment.Transform;
        if (segment.Priority > _minimumPriority && _veiled is null)
        {
            // Read now for what it leaves behind, drawn after the rest.
            _deferred.Add(segment);
            (_hidden, _canvas) = (_canvas, null);
        }
    }

    private void EndSegment()
    {
        if (_open is null)
        {
            return;
        }

        EndGroups();
        FlushText();
        _open = null;
        _matrix = CgmMatrix.Identity;
        if (_hidden is not null)
        {
            (_canvas, _hidden) = (_hidden, null);
        }
    }

    /// <summary>Draws the segments held back for their display priority, the higher over the lower, else in file order.</summary>
    private void DrawDeferred()
    {
        foreach (Segment segment in _deferred.OrderBy(s => s.Priority))
        {
            CgmAttributes now = _a;
            _a = segment.Attributes with { ClipOn = _a.ClipOn, ClipRectangle = _a.ClipRectangle, Protection = _a.Protection };
            Replay(segment, segment.Transform, ignored: null, aspects: 0, segment.Modes);
            _a = now;
        }
    }

    /// <summary>Reads a segment's elements again, under a transformation.</summary>
    private void Replay(Segment segment, CgmMatrix matrix, HashSet<int>? ignored, int aspects, DrawingModes replayed)
    {
        if (_nesting >= MaximumNesting || segment.Active)
        {
            NotApplied("a segment copied into itself, or nested too deep, is left out");
            return;
        }

        CgmReader reader = _reader;
        CgmMatrix outer = _matrix;
        (HashSet<int>? Codes, int Aspects) held = (_ignored, _ignoredAspects);
        Figure? figure = _figure;
        (CgmPath, CgmStroke, bool)? compound = _compound;
        TileArray? tiles = _tiles;
        PendingText? pending = _pending;
        DrawingModes modes = Modes;
        (_figure, _compound, _pending, _tiles) = (null, null, null, null);
        (_ignored, _ignoredAspects) = (ignored, aspects);
        Modes = replayed;
        _matrix = matrix;
        _reader = segment.Start.Fork();
        segment.Active = true;
        _nesting++;
        ClipChanged();
        try
        {
            // A segment also ends where the next begins, or where the picture or the file does.
            for (int at = _reader.Position; _reader.MoveNext() && _reader.Element.Code is not (2 or 3 or 5 or 6 or 7); at = _reader.Position)
            {
                // By count and by size: one element may hold thousands of points.
                _replayBytes -= _reader.Position - at;
                if (--_replayBudget < 0 || _replayBytes < 0)
                {
                    NotApplied("segments copied this often are left out");
                    break;
                }

                Step();
            }

            EndGroups();
            FlushText();
        }
        finally
        {
            _nesting--;
            segment.Active = false;
            _reader = reader;
            _matrix = outer;
            (_ignored, _ignoredAspects) = held;
            (_figure, _compound, _pending, _tiles) = (figure, compound, pending, tiles);
            Modes = modes;
            ClipChanged();
        }
    }

    /// <summary>COPY SEGMENT.</summary>
    private void CopySegment()
    {
        int name = _reader.ReadName();
        CgmMatrix copy = ReadMatrix();
        bool own = _reader.ReadEnum(["NO", "YES"]) == 1;
        if (!_segments.TryGetValue(name, out Segment? segment))
        {
            NotApplied("a segment that is not defined is not copied");
            return;
        }

        if (_replayBudget <= 0 || _replayBytes <= 0)
        {
            NotApplied("segments copied this often are left out");
            return;
        }

        CgmMatrix placed = _matrix.After(copy);
        CgmMatrix drawn = own ? placed.After(segment.Transform) : placed;
        if (!placed.IsUsable || !drawn.IsUsable)
        {
            NotApplied("a segment whose transformation grows past every number is not copied");
            return;
        }

        CgmAttributes current = _a;
        CgmAttributes bound = segment.Attributes with { };
        foreach (int code in _inherited)
        {
            Inherit(code, bound, current);
        }

        // A size that is inherited is read in the mode in force now, not the segment's.
        DrawingModes replayed = segment.Modes;
        foreach (int code in _inherited)
        {
            replayed = code switch
            {
                (5 << 7) | 3 => replayed with { Line = _lineMode },
                (5 << 7) | 7 => replayed with { Marker = _markerMode },
                (5 << 7) | 28 => replayed with { Edge = _edgeMode },
                (5 << 7) | 33 => replayed with { Interior = _interiorMode },
                _ => replayed,
            };
        }

        bound.Bundled = (bound.Bundled & ~_inheritedAspects) | (current.Bundled & _inheritedAspects);
        HashSet<int> ignored = [.. _inherited];

        // The copy stays within the clipping now in force; the segment's own clipping is added only when asked for.
        if (!_intersectClips)
        {
            bound.ClipOn = false;
            ignored.Add(ElementClipRectangle);
            ignored.Add(ElementClipIndicator);
        }

        bound.Protection = current.Protection;
        int outer = _outerClips.Count;
        if (ClipQuad() is Drawing.Path clip)
        {
            _outerClips.Add(clip);
        }

        CgmMatrix clipMatrix = _clipMatrix;
        _clipMatrix = placed;
        _a = bound;
        try
        {
            Replay(segment, drawn, ignored, _inheritedAspects, replayed);
        }
        finally
        {
            _a = current;
            _clipMatrix = clipMatrix;
            _outerClips.RemoveRange(outer, _outerClips.Count - outer);
            ClipChanged();
        }
    }

    private CgmMatrix ReadMatrix()
    {
        double a11 = _reader.ReadReal(), a12 = _reader.ReadReal(), a21 = _reader.ReadReal(), a22 = _reader.ReadReal();
        double a13 = _reader.ReadVdc(), a23 = _reader.ReadVdc();
        return new CgmMatrix(a11, a12, a21, a22, a13, a23);
    }

    /// <summary>The segment control and segment attribute elements (class 8).</summary>
    private void SegmentElement(CgmElement element)
    {
        switch (element.Id)
        {
            case 1:
                CopySegment();
                break;
            case 2: // INHERITANCE FILTER: designators, then the setting
                {
                    List<int> values = [];
                    while (_reader.HasMore && values.Count < 256)
                    {
                        values.Add(_reader.ReadEnum(s_filterWords));
                    }

                    if (values.Count < 2)
                    {
                        break;
                    }

                    // Clear text gives the words their places after the 87 designators; binary gives 0 or 1.
                    int setting = values[^1] >= 87 ? values[^1] - 87 : values[^1];
                    for (int i = 0; i < values.Count - 1; i++)
                    {
                        Filter(values[i], stateList: setting == 0);
                    }

                    break;
                }

            case 3:
                _intersectClips = _reader.ReadEnum(["STLIST", "INTERSECTION"]) == 1;
                break;
            case 4:
            case 5:
            case 6:
            case 7: // the segment attributes, read where the segment begins
                break;
            default:
                Unknown(element);
                break;
        }
    }

    private void SegmentAttribute(Segment segment, CgmElement element)
    {
        try
        {
            _reader.ReadName();
            switch (element.Id)
            {
                case 4:
                    segment.Transform = ReadMatrix();
                    break;
                case 5:
                    if (_reader.ReadEnum(["NORMAL", "HIGHL"]) == 1)
                    {
                        NotApplied("highlighted segments are drawn normally");
                    }

                    break;
                case 6:
                    segment.Priority = _reader.ReadInt();
                    break;
                default: // pick priority: no effect on the picture
                    break;
            }
        }
        catch (CorruptDataException e)
        {
            Warn("Metafile.CgmCorruptElement", element, "broken", $"{element} is broken and is left out: {e.Message}");
        }
    }

    private void Filter(int designator, bool stateList)
    {
        switch (designator)
        {
            case >= 0 and <= 3:
                Set(5, designator + 1);
                break;
            case 4:
                Set(3, 7);
                break;
            case >= 5 and <= 8:
                Set(5, designator);
                break;
            case 9:
                Set(3, 8);
                break;
            case >= 10 and <= 19:
                Set(5, designator - 1);
                break;
            case >= 20 and <= 29:
                Set(5, designator + 1);
                break;
            case 30:
                Set(3, 9);
                break;
            case 31:
                Set(5, 31);
                break;
            case 32:
                Set(5, 33);
                break;
            case 33:
                Set(3, 3);
                break;
            case 34:
                Set(3, 4);
                break;
            case 35: // line
                Group(0, 4);
                Group(71, 74);
                break;
            case 36: // marker
                Group(5, 9);
                break;
            case 37: // text presentation and placement
                Group(10, 16);
                Group(75, 76);
                break;
            case 38: // text placement and orientation
                Group(17, 19);
                break;
            case 39: // fill
                Group(20, 24);
                Filter(77, stateList);
                break;
            case 40: // edge
                Group(25, 30);
                Group(78, 81);
                break;
            case 41: // pattern
                Group(31, 32);
                break;
            case 42: // output control
                Group(33, 34);
                Filter(70, stateList);
                break;
            case 43:
                Set(5, 36);
                break;
            case 44: // all attributes and control
            case 45: // and the aspect source flags with them
                Group(0, 34);
                Filter(43, stateList);
                Group(70, 85);
                if (designator == 45)
                {
                    Aspects(0, 18);
                }

                break;
            case >= 46 and <= 63:
                Aspects(designator - 46, 1);
                break;
            case 64:
                Aspects(0, 3);
                break;
            case 65:
                Aspects(3, 3);
                break;
            case 66:
                Aspects(6, 5);
                break;
            case 67:
                Aspects(11, 4);
                break;
            case 68:
                Aspects(15, 3);
                break;
            case 69:
                Aspects(0, 18);
                break;
            case 70:
                Set(3, 19);
                break;
            case >= 71 and <= 85: // caps, joins and the rest, in element order
                Set(5, designator - 34);
                break;
            case 86:
                Group(82, 85);
                break;
        }

        void Set(int cls, int id)
        {
            if (stateList)
            {
                _inherited.Add((cls << 7) | id);
            }
            else
            {
                _inherited.Remove((cls << 7) | id);
            }
        }

        void Group(int first, int last)
        {
            for (int i = first; i <= last; i++)
            {
                Filter(i, stateList);
            }
        }

        void Aspects(int first, int count)
        {
            int bits = ((1 << count) - 1) << first;
            _inheritedAspects = stateList ? _inheritedAspects | bits : _inheritedAspects & ~bits;
        }
    }

    /// <summary>Takes one attribute or control value from the current state.</summary>
    private static void Inherit(int code, CgmAttributes to, CgmAttributes from)
    {
        switch (code)
        {
            case (3 << 7) | 3: to.Auxiliary = from.Auxiliary; break;
            case (3 << 7) | 4: to.Transparent = from.Transparent; break;
            case (3 << 7) | 7: to.LineClipMode = from.LineClipMode; break;
            case (3 << 7) | 8: to.MarkerClipMode = from.MarkerClipMode; break;
            case (3 << 7) | 9: to.EdgeClipMode = from.EdgeClipMode; break;
            case (3 << 7) | 19: to.MitreLimit = from.MitreLimit; break;
            case (5 << 7) | 1: to.LineBundle = from.LineBundle; break;
            case (5 << 7) | 2: to.LineType = from.LineType; break;
            case (5 << 7) | 3: to.LineWidth = from.LineWidth; break;
            case (5 << 7) | 4: to.LineColour = from.LineColour; break;
            case (5 << 7) | 5: to.MarkerBundle = from.MarkerBundle; break;
            case (5 << 7) | 6: to.MarkerType = from.MarkerType; break;
            case (5 << 7) | 7: to.MarkerSize = from.MarkerSize; break;
            case (5 << 7) | 8: to.MarkerColour = from.MarkerColour; break;
            case (5 << 7) | 9: to.TextBundle = from.TextBundle; break;
            case (5 << 7) | 10: to.TextFont = from.TextFont; break;
            case (5 << 7) | 11: to.TextPrecision = from.TextPrecision; break;
            case (5 << 7) | 12: to.Expansion = from.Expansion; break;
            case (5 << 7) | 13: to.Spacing = from.Spacing; break;
            case (5 << 7) | 14: to.TextColour = from.TextColour; break;
            case (5 << 7) | 15: to.CharacterHeight = from.CharacterHeight; break;
            case (5 << 7) | 16: (to.Up, to.Base) = (from.Up, from.Base); break;
            case (5 << 7) | 17: to.TextPath = from.TextPath; break;
            case (5 << 7) | 18: (to.AlignH, to.AlignV, to.ContinuousH, to.ContinuousV) = (from.AlignH, from.AlignV, from.ContinuousH, from.ContinuousV); break;
            case (5 << 7) | 21: to.FillBundle = from.FillBundle; break;
            case (5 << 7) | 22: to.InteriorStyle = from.InteriorStyle; break;
            case (5 << 7) | 23: to.FillColour = from.FillColour; break;
            case (5 << 7) | 24: to.Hatch = from.Hatch; break;
            case (5 << 7) | 25: to.Pattern = from.Pattern; break;
            case (5 << 7) | 26: to.EdgeBundle = from.EdgeBundle; break;
            case (5 << 7) | 27: to.EdgeType = from.EdgeType; break;
            case (5 << 7) | 28: to.EdgeWidth = from.EdgeWidth; break;
            case (5 << 7) | 29: to.EdgeColour = from.EdgeColour; break;
            case (5 << 7) | 30: to.EdgeVisible = from.EdgeVisible; break;
            case (5 << 7) | 31: to.FillReference = from.FillReference; break;
            case (5 << 7) | 33: to.PatternSize = from.PatternSize; break;
            case (5 << 7) | 37: (to.LineCap, to.LineDashCap) = (from.LineCap, from.LineDashCap); break;
            case (5 << 7) | 38: to.LineJoin = from.LineJoin; break;
            case (5 << 7) | 39: to.LineContinuation = from.LineContinuation; break;
            case (5 << 7) | 40: to.LineOffset = from.LineOffset; break;
            case (5 << 7) | 41: to.Score = from.Score; break;
            case (5 << 7) | 42: to.RestrictedTextType = from.RestrictedTextType; break;
            case (5 << 7) | 43: to.Gradient = from.Gradient; break;
            case (5 << 7) | 44: (to.EdgeCap, to.EdgeDashCap) = (from.EdgeCap, from.EdgeDashCap); break;
            case (5 << 7) | 45: to.EdgeJoin = from.EdgeJoin; break;
            case (5 << 7) | 46: to.EdgeContinuation = from.EdgeContinuation; break;
            case (5 << 7) | 47: to.EdgeOffset = from.EdgeOffset; break;
        }
    }

    /// <summary>GEOMETRIC PATTERN DEFINITION: a segment, clipped to an extent, as a pattern.</summary>
    private void DefineGeometricPattern()
    {
        int index = _reader.ReadIndex(), segment = _reader.ReadName();
        CgmPoint a = _reader.ReadPoint(), b = _reader.ReadPoint();
        if (a.X == b.X || a.Y == b.Y)
        {
            NotApplied("a geometric pattern with an empty extent is left out");
        }
        else if (_geometricPatterns.Count < MaximumDefinitions || _geometricPatterns.ContainsKey(index))
        {
            _geometricPatterns[index] = (segment, a, b);
            _patternPictures.Remove(index);
            _patternSizes.Remove(index);
        }
    }

    private bool GeometricFill(CgmPath area, int index)
    {
        if (!_geometricPatterns.TryGetValue(index, out (int Segment, CgmPoint A, CgmPoint B) pattern)
            || !_segments.TryGetValue(pattern.Segment, out Segment? segment) || segment.Active || _nesting >= MaximumNesting)
        {
            return false;
        }

        // The extent's corners as the picture is seen: lower left, lower right, upper left.
        double left = _signX < 0 ? Math.Max(pattern.A.X, pattern.B.X) : Math.Min(pattern.A.X, pattern.B.X);
        double right = pattern.A.X + pattern.B.X - left;
        double bottom = _signY < 0 ? Math.Max(pattern.A.Y, pattern.B.Y) : Math.Min(pattern.A.Y, pattern.B.Y);
        double top = pattern.A.Y + pattern.B.Y - bottom;
        Vector2 lowerLeft = MapPlain(new CgmPoint(left, bottom));
        Vector2 lowerRight = MapPlain(new CgmPoint(right, bottom));
        Vector2 upperLeft = MapPlain(new CgmPoint(left, top));
        RectF tile = new(
            Math.Min(lowerLeft.X, lowerRight.X), Math.Min(lowerLeft.Y, upperLeft.Y),
            Math.Abs(lowerRight.X - lowerLeft.X), Math.Abs(upperLeft.Y - lowerLeft.Y));
        // An extent far below a printed dot cannot be scaled to the pattern box in the backend's numbers.
        if (!(tile.Width >= 1e-4f && tile.Height >= 1e-4f))
        {
            return false;
        }

        (CgmPoint origin, CgmPoint width, CgmPoint height) = PatternBox();
        Vector2 corner = Map(origin), across = Map(origin + width) - corner, up = Map(origin + height) - corner;
        Vector2 ex = lowerRight - lowerLeft, ey = upperLeft - lowerLeft;
        Matrix3x2 from = new(ex.X, ex.Y, ey.X, ey.Y, lowerLeft.X, lowerLeft.Y);
        Matrix3x2 to = new(across.X, across.Y, up.X, up.Y, corner.X, corner.Y);
        if (!Matrix3x2.Invert(from, out Matrix3x2 inverse) || !(Math.Abs(to.GetDeterminant()) > 1e-6f))
        {
            return false;
        }

        Matrix3x2 local = inverse * to;
        if (!IsFinite(local))
        {
            return false;
        }

        // Taken before the segment is drawn: the area is in a path the segment's primitives would reuse.
        Drawing.Path outline = area.ToPath(FillRule.EvenOdd);

        // Recorded again after a colour changes, while segments may still be copied and the new tile can be afforded. A new
        // recording is rendered anew at every size, so none of its sizes has been paid for.
        bool made = _patternPictures.TryGetValue(index, out (int Colours, Picture Picture) cached);
        bool stale = made && cached.Colours != _colourChanges && _replayBudget > 0 && _replayBytes > 0;
        if (stale && PatternCost(PatternSize(tile, local)) > MaximumPatternPixels - _patternPixels)
        {
            NotApplied("a geometric pattern whose colours change this often keeps the ones it has");
            stale = false;
        }

        if (!made || stale)
        {
            cached = (_colourChanges, RecordSegment(segment, tile));
            _patternPictures[index] = cached;
            _patternSizes.Remove(index);
        }

        if (!ChargePattern(index, PatternSize(tile, local)))
        {
            return false;
        }

        Picture picture = cached.Picture;
        EnsureClip();
        if (!_a.Transparent)
        {
            _canvas!.FillPath(outline, Paint(_a.Auxiliary));
        }

        PicturePaint paint = new(picture, TileMode.Repeat, TileMode.Repeat, tile)
        {
            LocalMatrix = local,
            Antialias = _options?.Antialias ?? true,
        };
        _canvas!.FillPath(outline, paint);
        return true;
    }

    /// <summary>The size a raster backend renders a pattern's tile at under the canvas's transform.</summary>
    private (int Width, int Height) PatternSize(RectF tile, Matrix3x2 local)
    {
        Matrix3x2 device = local * _canvas!.Matrix;
        return (Side(tile.Width, device.M11, device.M12), Side(tile.Height, device.M21, device.M22));

        static int Side(float length, float x, float y) =>
            (int)Math.Clamp(Math.Ceiling(length * (double)new Vector2(x, y).Length()), 1, 4096);
    }

    private static long PatternCost((int Width, int Height) size) => Math.Max((long)size.Width * size.Height, SmallestPatternCost);

    /// <summary>Counts the pixels a raster backend renders a pattern's tile at, once for each size it has to make.</summary>
    private bool ChargePattern(int index, (int, int) size)
    {
        if (!_patternSizes.TryGetValue(index, out HashSet<(int, int)>? sizes))
        {
            _patternSizes[index] = sizes = [];
        }

        if (sizes.Contains(size))
        {
            return true;
        }

        long cost = PatternCost(size);
        if (cost > MaximumPatternPixels - _patternPixels)
        {
            NotApplied("geometric patterns drawn at this many sizes are left out");
            return false;
        }

        _patternPixels += cost;
        if (sizes.Count >= KeptPatternSizes)
        {
            sizes.Clear();
        }

        sizes.Add(size);
        return true;
    }

    /// <summary>Draws a segment on its own, clipped to <paramref name="tile"/>, into a picture.</summary>
    private Picture RecordSegment(Segment segment, RectF tile)
    {
        PictureRecorder recorder = new(tile);

        // The segment draws with paths of its own: the area being filled, and its edges, are still in these.
        (CgmPath path, CgmPath edges) = (_path, _edges);
        (_path, _edges) = (new CgmPath(), new CgmPath());
        Canvas? canvas = _canvas;
        CgmAttributes current = _a;
        CgmMatrix clipMatrix = _clipMatrix;
        Drawing.Path[] clips = [.. _outerClips];
        (int save, float inflate, RegionLayer? layer) = (_clipSave, _clipInflate, _regionLayer);
        _outerClips.Clear();
        _canvas = recorder;
        _clipMatrix = CgmMatrix.Identity;
        _clipSave = recorder.Save();
        _regionLayer = null;
        _a = segment.Attributes with { ClipOn = false, Protection = [] };
        try
        {
            Replay(segment, CgmMatrix.Identity, ignored: null, aspects: 0, segment.Modes);
        }
        finally
        {
            _canvas = canvas;
            (_path, _edges) = (path, edges);
            _a = current;
            _clipMatrix = clipMatrix;
            (_clipSave, _clipInflate, _regionLayer) = (save, inflate, layer);
            _outerClips.AddRange(clips);
            ClipChanged();
        }

        return recorder.Finish();
    }

    /// <summary>The modes that say how sizes and colours are given, which each segment keeps.</summary>
    private DrawingModes Modes
    {
        get => new(_directColour, _lineMode, _markerMode, _edgeMode, _interiorMode);
        set => (_directColour, _lineMode, _markerMode, _edgeMode, _interiorMode) = value;
    }

    private readonly record struct DrawingModes(
        bool DirectColour, CgmSizeMode Line, CgmSizeMode Marker, CgmSizeMode Edge, CgmSizeMode Interior);

    private sealed class Segment(CgmReader start, CgmAttributes attributes, DrawingModes modes)
    {
        public CgmReader Start { get; } = start;

        public CgmAttributes Attributes { get; } = attributes;

        public DrawingModes Modes { get; } = modes;

        public CgmMatrix Transform { get; set; } = CgmMatrix.Identity;

        public int Priority { get; set; }

        public bool Active { get; set; }
    }
}
