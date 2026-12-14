using System.Numerics;

using Egami.Drawing;

namespace Egami.Metafiles.Cgm;

/// <summary>A line or an edge as it is stroked.</summary>
internal readonly record struct CgmStroke(
    int Type, float Width, CgmColour Colour, int Cap, int DashCap, int Join, int Continuation, double Offset);

/// <summary>Stroking: the line types, the standard and the file's own, caps, joins, continuation and initial offset.</summary>
internal sealed partial class CgmPlayer
{
    private const int MaximumDefinitions = 1024;
    private const double UnspecifiedMitreLimit = 10;

    private readonly Dictionary<int, (CgmSizeMode Mode, double Cycle, int[] Elements)> _lineTypes = [];
    private readonly CgmPath _pieces = new();
    private readonly CgmPath _caps = new();

    /// <summary>LINE AND EDGE TYPE DEFINITION: a cycle length and the dashes and gaps that share it out.</summary>
    private void DefineLineType()
    {
        int index = _reader.ReadIndex();
        double cycle = ReadSize(_lineMode);
        List<int> elements = [];
        while (_reader.HasMore && elements.Count < 256)
        {
            elements.Add(Math.Max(_reader.ReadInt(), 0));
        }

        if (index >= 0 || elements.Count == 0 || !(cycle > 0))
        {
            NotApplied("a line type needs a negative index, a cycle length and dashes");
        }
        else if (_lineTypes.Count < MaximumDefinitions || _lineTypes.ContainsKey(index))
        {
            _lineTypes[index] = (_lineMode, cycle, [.. elements]);
        }
    }

    /// <summary>The dash and gap lengths of a line type in points, or null for a solid line.</summary>
    private float[]? Dashes(int type, float width)
    {
        float unit = (float)Math.Max(width, LongestSide / 500);
        switch (type)
        {
            case 1:
                return null;
            case 2:
                return [6 * unit, 3 * unit];
            case 3:
                return [unit, 2 * unit];
            case 4:
                return [6 * unit, 3 * unit, unit, 3 * unit];
            case 5:
                return [6 * unit, 3 * unit, unit, 3 * unit, unit, 3 * unit];
        }

        if (!_lineTypes.TryGetValue(type, out (CgmSizeMode Mode, double Cycle, int[] Elements) own))
        {
            NotApplied($"line type {type} is not known and is drawn solid");
            return null;
        }

        // A definition of one element is a solid line.
        long total = 0;
        foreach (int element in own.Elements)
        {
            total += element;
        }

        if (own.Elements.Length < 2 || total == 0)
        {
            return null;
        }

        double cycle = own.Mode switch
        {
            CgmSizeMode.Absolute => own.Cycle * _scale * _matrix.Scale,
            CgmSizeMode.Scaled => own.Cycle * unit,
            CgmSizeMode.Fractional => own.Cycle * _width,
            _ => own.Cycle * 72 / 25.4,
        };
        float[] dashes = new float[own.Elements.Length * (1 + (own.Elements.Length & 1))];
        for (int i = 0; i < dashes.Length; i++)
        {
            float length = (float)Math.Clamp(cycle * own.Elements[i % own.Elements.Length] / total, 0, 1e7);

            // A dash of no length is a dot.
            dashes[i] = (i & 1) == 0 && length <= 0 ? width : length;
        }

        return dashes;
    }

    /// <summary>
    /// A width in the canvas's units that is at least a pixel of a raster canvas: a thinner line would fade into the
    /// background. Vector canvases keep the file's width.
    /// </summary>
    private float AtLeastOnePixel(float width)
    {
        Type canvas = _canvas!.GetType();
        if (!canvas.IsGenericType || canvas.GetGenericTypeDefinition() != typeof(RasterCanvas<>))
        {
            return width;
        }

        Matrix3x2 m = _canvas.Matrix;
        float scale = MathF.Sqrt(MathF.Abs((m.M11 * m.M22) - (m.M12 * m.M21)));
        return scale > 0 && width * scale < 1 ? 1 / scale : width;
    }

    private void StrokeStyled(CgmPath path, in CgmStroke style)
    {
        float width = AtLeastOnePixel(style.Width);
        float[]? dashes = Dashes(style.Type, width);
        double cycle = 0;
        if (dashes is not null)
        {
            foreach (float length in dashes)
            {
                cycle += length;
            }

            // Coordinates far outside the picture ask for dashes without end: past a budget, lines are drawn solid.
            double pairs = path.Length / cycle * (dashes.Length / 2);
            if (cycle > 0.01 && pairs <= _dashBudget)
            {
                _dashBudget -= pairs;
            }
            else
            {
                NotApplied("lines too long to dash are drawn solid");
                dashes = null;
            }
        }

        bool triangles = style.Cap == 5;
        LineCap cap = style.Cap switch { 3 => LineCap.Round, 4 => LineCap.Square, _ => LineCap.Butt };
        Stroke stroke = new Stroke(width) with
        {
            // Dashes end as their own cap says: like the line's ends only when it asks for that.
            Cap = dashes is not null && style.DashCap != 3 ? LineCap.Butt : cap,
            Join = style.Join switch { 3 => LineJoin.Round, 4 => LineJoin.Bevel, _ => LineJoin.Miter },
            // A join the file does not choose is the interpreter's: mitred, but never with the spike that the default limit
            // of 32767 allows where a line turns back on itself.
            MiterLimit = (float)Math.Clamp(_a.MitreLimit, 1, style.Join == 1 ? UnspecifiedMitreLimit : 1e4),
        };

        CgmPath drawn = path;
        if (dashes is not null)
        {
            if (style.Continuation == 3)
            {
                drawn = _pieces.Reset();
                drawn.AppendPieces(path);
            }

            if (!_a.Transparent)
            {
                _canvas!.StrokePath(path.ToPath(), stroke, Paint(_a.Auxiliary));
            }

            float phase = (float)(Math.Clamp(style.Offset, 0, 1) * cycle);
            if (style.Continuation == 4)
            {
                StrokeAdapted(path, stroke, dashes, cycle, Paint(style.Colour));
            }
            else
            {
                stroke = stroke with { Dash = new DashPattern(dashes, phase) };
                _canvas!.StrokePath(drawn.ToPath(), stroke, Paint(style.Colour));
            }
        }
        else
        {
            _canvas!.StrokePath(drawn.ToPath(), stroke, Paint(style.Colour));
        }
        if (triangles)
        {
            CgmPath caps = _caps.Reset();
            caps.AppendTriangleCaps(path, width);
            if (!caps.IsEmpty)
            {
                _canvas!.FillPath(caps.ToPath(), Paint(style.Colour));
            }
        }
    }

    /// <summary>
    /// Adaptive dash continuation: the dashes of each straight or curved piece are stretched or shrunk so that it holds whole
    /// cycles and ends, as it begins, with the first dash. A piece shorter than that dash is solid.
    /// </summary>
    private void StrokeAdapted(CgmPath path, Stroke stroke, float[] dashes, double cycle, SolidPaint paint)
    {
        CgmPath piece = _pieces;
        for (int index = 0; CgmPath.NextPiece(path, ref index, piece);)
        {
            double length = piece.Length, first = dashes[0];
            if (length <= first || !(cycle > 0))
            {
                _canvas!.StrokePath(piece.ToPath(), stroke, paint);
                continue;
            }

            float factor = (float)(length / ((Math.Round((length - first) / cycle) * cycle) + first));
            float[] adapted = new float[dashes.Length];
            for (int i = 0; i < adapted.Length; i++)
            {
                adapted[i] = dashes[i] * factor;
            }

            _canvas!.StrokePath(piece.ToPath(), stroke with { Dash = new DashPattern(adapted, 0) }, paint);
        }
    }
}
