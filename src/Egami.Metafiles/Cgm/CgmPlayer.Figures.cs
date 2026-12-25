using System.Numerics;

using Egami.Drawing;

namespace Egami.Metafiles.Cgm;

/// <summary>
/// Closed figures, protection regions and compound lines (ISO/IEC 8632-1 6.6.11): line and filled area primitives gathered
/// into one object.
/// </summary>
internal sealed partial class CgmPlayer
{
    private const int MaximumRegions = 256;

    private readonly Dictionary<int, Drawing.Path> _regions = [];
    private Figure? _figure;
    private (CgmPath Path, CgmStroke Style, bool Text)? _compound;
    private CgmPath? _textPath;

    /// <summary>Ends whatever group of primitives is open, drawing it: at its END element, or where the file leaves it open.</summary>
    private void EndGroups()
    {
        EndFigure();
        EndCompoundLine();
        EndTileArray();
    }

    private void BeginFigure(int protection)
    {
        EndGroups();
        _figure = new Figure(protection);
    }

    private void EndFigure()
    {
        if (_figure is not Figure figure)
        {
            return;
        }

        CloseRegion();
        _figure = null;
        if (figure.Protection != 0)
        {
            if (_regions.Count < MaximumRegions || _regions.ContainsKey(figure.Protection))
            {
                _regions[figure.Protection] = figure.Area.ToPath(FillRule.EvenOdd);
                _regionVersion++;
                ClipChanged();
            }

            return;
        }

        if (_canvas is null || figure.Area.IsEmpty)
        {
            return;
        }

        EnsureClip();
        FillInterior(figure.Area);
        foreach ((CgmPath path, CgmStroke style) in figure.Edges)
        {
            EnsureClip(_a.EdgeClipMode == 0 ? style.Width / 2 : 0);
            StrokeStyled(path, style);
        }
    }

    /// <summary>Closes the figure's open region back to its closure point; NEW REGION does this.</summary>
    private void CloseRegion()
    {
        if (_figure is not { Open: true } figure)
        {
            return;
        }

        // A pending CONNECTING EDGE makes the closing line an edge; else it is only a boundary.
        if (figure.Connect && figure.Area.Last != figure.Closure)
        {
            AddEdge(figure, figure.Area.Last, figure.Closure);
        }

        figure.Area.Close();
        figure.Open = figure.Connect = false;
    }

    private void ConnectEdge()
    {
        if (_figure is { Open: true } figure)
        {
            figure.Connect = true;
        }
    }

    /// <summary>A line primitive inside a figure: more of the region's boundary, and an edge where edges are visible.</summary>
    private void FigureLine(Figure figure, CgmPath piece)
    {
        if (!figure.Open)
        {
            figure.Open = true;
            figure.Connect = false;
            figure.Closure = piece.First;
            figure.Area.MoveTo(piece.First);
        }
        else if (figure.Connect && figure.Area.Last != piece.First)
        {
            AddEdge(figure, figure.Area.Last, piece.First);
        }

        figure.Connect = false;
        figure.Area.Append(piece, join: true);
        AddEdges(figure, piece);
    }

    /// <summary>A filled area primitive inside a figure: a whole region of its own.</summary>
    private void FigureArea(Figure figure, CgmPath area, CgmPath edges)
    {
        CloseRegion();
        figure.Area.Append(area, join: false);
        AddEdges(figure, edges);
    }

    private void AddEdges(Figure figure, CgmPath edges)
    {
        if (_a.EdgeVisible && edges.Length > 0 && figure.Protection == 0)
        {
            CgmPath copy = new();
            copy.Append(edges, join: false);
            figure.Edges.Add((copy, LineStyle(edge: true)));
        }
    }

    private void AddEdge(Figure figure, Vector2 from, Vector2 to)
    {
        if (_a.EdgeVisible && figure.Protection == 0)
        {
            CgmPath edge = new();
            edge.MoveTo(from);
            edge.LineTo(to);
            figure.Edges.Add((edge, LineStyle(edge: true)));
        }
    }

    private void BeginCompoundLine()
    {
        EndGroups();
        _compound = (new CgmPath(), LineStyle(edge: false), false);
    }

    /// <summary>A compound text path is gathered as a compound line is, but kept for text to follow instead of drawn.</summary>
    private void BeginCompoundTextPath()
    {
        EndGroups();
        _textPath = null;
        _compound = (new CgmPath(), default, true);
    }

    /// <summary>END COMPOUND LINE and END COMPOUND TEXT PATH.</summary>
    private void EndCompoundLine()
    {
        if (_compound is not (CgmPath path, CgmStroke style, bool text))
        {
            return;
        }

        _compound = null;
        if (text)
        {
            _textPath = path;
            return;
        }

        if (_canvas is not null && path.Length > 0)
        {
            EnsureClip(_a.LineClipMode == 0 ? style.Width / 2 : 0);
            StrokeStyled(path, style);
        }
    }

    private sealed class Figure(int protection)
    {
        /// <summary>The protection region's index, or 0 for a closed figure.</summary>
        public int Protection { get; } = protection;

        public CgmPath Area { get; } = new();

        public List<(CgmPath Path, CgmStroke Style)> Edges { get; } = [];

        public bool Open { get; set; }

        public bool Connect { get; set; }

        public Vector2 Closure { get; set; }
    }
}
