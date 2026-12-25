using System.Globalization;

using Egami.Drawing;
using Egami.Metafiles.Reading;
using Egami.Pixels;

namespace Egami.Metafiles.Cgm;

/// <summary>
/// Interprets one picture of a CGM: the metafile descriptor, then the picture's elements, applied to state and drawn onto a
/// canvas whose coordinates are the frame's points. Without a canvas it only reads, to check the picture and gather warnings
/// and size. Every element is drawn, applied, or named in a warning once.
/// </summary>
internal sealed partial class CgmPlayer
{
    private const int AlphaEscape = 45, TransparentCellEscape = 22;

    private readonly ReadOnlyMemory<byte> _data;
    private readonly MetafileReport _report;
    private Canvas? _canvas;
    private readonly MetafileRenderOptions? _options;
    private readonly HashSet<(string, int, string)> _warned = [];
    private readonly Dictionary<int, RgbaF32> _colours = [];
    private readonly CgmColourSpace _space = new();
    private readonly Dictionary<int, CgmAttributes> _saved = [];
    private CgmAttributes _a = new();
    private CgmReader _reader;
    private bool _inPicture;
    private bool _inBody;
    private bool _bodyStarted;
    private readonly EgamiContext? _context;
    private readonly bool _drawing;

    private CgmPlayer(ReadOnlyMemory<byte> data, MetafileReport report, Canvas? canvas, MetafileRenderOptions? options, EgamiContext? context)
    {
        _context = context;
        _data = data;
        _report = report;
        _canvas = canvas;
        _drawing = canvas is not null;
        _options = options;
        _reader = CgmReader.Create(data);
        _replayBytes = ReplayBytes + (2L * data.Length);
    }

    /// <summary>Gets the metafile's description, or null.</summary>
    public string? Description { get; private set; }

    /// <summary>
    /// Plays the picture whose BEGIN PICTURE starts at <paramref name="start"/>.
    /// </summary>
    public static CgmPlayer Play(
        ReadOnlyMemory<byte> data, int start, MetafileReport report, Canvas? canvas = null, MetafileRenderOptions? options = null,
        EgamiContext? context = null, IReadOnlyDictionary<string, bool>? visibility = null)
    {
        CgmPlayer player = new(data, report, canvas, options, context) { _visibility = visibility };
        player.Run(start);
        return player;
    }

    private void Run(int start)
    {
        CgmReader reader = _reader;

        // The metafile descriptor, up to the first picture: nothing there draws, so it has no canvas.
        Canvas? surface = _canvas;
        _canvas = null;
        while (reader.Position < start && reader.MoveNext())
        {
            if (reader.Element.Code == 3)
            {
                break;
            }

            Step();
        }

        // A group the descriptor leaves open ends here, not in the picture.
        EndSegment();
        EndGroups();
        EndStructures();
        _canvas = surface;

        reader.Seek(start);
        int saved = _canvas?.Save() ?? 0;
        try
        {
            while (reader.MoveNext())
            {
                // END PICTURE; without it the next BEGIN PICTURE or END METAFILE ends this one.
                if (reader.Element.Code is 2 or 5 || (reader.Element.Code == 3 && reader.Offset != start))
                {
                    break;
                }

                Step();
            }

            // Here too for a picture the file ends inside of.
            EndSegment();
            EndGroups();
            FlushText();
            EndStructures();
            BeginBody();
            DrawDeferred();
        }
        finally
        {
            _canvas?.RestoreToCount(saved);
        }
    }

    /// <summary>Handles the reader's element; a broken one is left out with a warning.</summary>
    private void Step()
    {
        try
        {
            Handle(_reader.Element);
        }
        catch (Exception e) when (e is CorruptDataException or ArgumentException)
        {
            // An ArgumentException is a value the drawing backend does not take.
            Warn("Metafile.CgmCorruptElement", _reader.Element, "broken", $"{_reader.Element} is broken and is left out: {e.Message}");
        }
    }

    private void Handle(CgmElement element)
    {
        if (_reader.UnknownName is string unknown)
        {
            Warn("Metafile.CgmUnknownElement", element, unknown, $"'{unknown}' names no element; it is left out.");
            return;
        }

        // What a copied segment takes from the current state it does not set for itself.
        if (_ignored is not null && _ignored.Contains(element.Code))
        {
            return;
        }

        // Elements between the parts of a string: only text attributes may stand there, so anything else ends it.
        // An application structure may wrap a part of the string.
        if (_pending is not null && (element.Class == 4 ? element.Id != 6 : element.Class == 0 && element.Id is < 21 or > 23))
        {
            FlushText();
        }

        switch (element.Class)
        {
            case 0:
                Delimiter(element);
                break;
            case 1:
                MetafileDescriptor(element);
                break;
            case 2:
                PictureDescriptor(element);
                break;
            case 3:
                Control(element);
                break;
            case 4:
                BeginBody();
                Primitive(element);
                break;
            case 5:
                Attribute(element);
                break;
            case 6:
                Escape(element);
                break;
            case 7:
                External(element);
                break;
            case 8:
                SegmentElement(element);
                break;
            case 9 when element.Id == 1:
                StructureAttribute();
                break;
            default:
                NotDrawn(element);
                break;
        }
    }

    /// <summary>ESCAPE: private to a device or a registry; the two WebCGM uses are applied, transparent cell colour and alpha.</summary>
    private void Escape(CgmElement element)
    {
        if (element.Id != 1)
        {
            Unknown(element);
            return;
        }

        int id = _reader.ReadInt();
        if (id == AlphaEscape)
        {
            SetAlpha();
            return;
        }

        if (id == TransparentCellEscape)
        {
            SetTransparentCell();
            return;
        }

        Warn("Metafile.CgmEscape", element, id.ToString(CultureInfo.InvariantCulture), $"ESCAPE {id} is not applied.");
    }

    /// <summary>
    /// The registered ESCAPE 45, which WebCGM uses: an alpha from 0, transparent, to 1 for what is drawn after it. Its data
    /// record holds one real (data type 12).
    /// </summary>
    private void SetAlpha()
    {
        CgmReader record = _reader.OpenRecord(_reader.ReadString());
        if (record.ReadIndex() != 12 || record.ReadInt() != 1)
        {
            NotApplied("an alpha that is not one real number is ignored");
            return;
        }

        double alpha = record.ReadReal();
        float applied = (float)Math.Clamp(double.IsFinite(alpha) ? alpha : 1, 0, 1);
        if (applied != _a.Alpha)
        {
            _a.Alpha = applied;
            _colourChanges++;
        }
    }

    /// <summary>
    /// The registered ESCAPE 22, TRANSPARENT CELL COLOUR for versions 1 and 2. Its data record holds the indicator, an
    /// enumerated value (data type 5), and the colour (data type 2, an index, or 3, direct).
    /// </summary>
    private void SetTransparentCell()
    {
        CgmReader record = _reader.OpenRecord(_reader.ReadString());
        if (record.ReadIndex() == 5 && record.ReadInt() == 1)
        {
            bool on = record.ReadEnum(["OFF", "ON"]) == 1;
            int type = record.ReadIndex();
            if (type is 2 or 3 && record.ReadInt() == 1)
            {
                CgmColour colour = type == 3
                    ? new CgmColour(-1, _space.Read(record))
                    : new CgmColour(record.ReadColourIndex(), null);
                _a.TransparentCell = on ? colour : null;
                return;
            }
        }

        NotApplied("a transparent cell colour that is not an indicator and a colour is ignored");
    }

    /// <summary>MESSAGE and APPLICATION DATA: nothing to draw, but reported.</summary>
    private void External(CgmElement element)
    {
        switch (element.Id)
        {
            case 1:
                {
                    _reader.ReadEnum(["NOACTION", "ACTION"]);
                    string message = ReadName();
                    message = message.Length > 500 ? message[..500] : message;
                    Warn("Metafile.CgmMessage", element, message, $"The file's message: {message}");
                    break;
                }

            case 2:
                Warn("Metafile.CgmApplicationData", element, "", "The file holds application data, which draws nothing.");
                break;
            default:
                Unknown(element);
                break;
        }
    }

    private void Delimiter(CgmElement element)
    {
        switch (element.Id)
        {
            case 0: // no-op
            case 2: // END METAFILE
                break;
            case 1: // BEGIN METAFILE
                ReadMetafileName();
                break;
            case 3: // BEGIN PICTURE
                _inPicture = true;
                break;
            case 4: // BEGIN PICTURE BODY
                _inBody = true;
                BeginBody();
                break;
            case 6:
                BeginSegment();
                break;
            case 7:
                EndSegment();
                break;
            case 8: // BEGIN FIGURE
                BeginFigure(protection: 0);
                break;
            case 9:
                EndFigure();
                break;
            case 13: // BEGIN PROTECTION REGION
                {
                    int index = _reader.ReadIndex();
                    if (index > 0)
                    {
                        BeginBody();
                        BeginFigure(index);
                    }
                    else
                    {
                        NotApplied("a protection region needs a positive index");
                        SkipTo(14);
                    }

                    break;
                }

            case 14:
                EndFigure();
                break;
            case 15:
                BeginBody();
                BeginCompoundLine();
                break;
            case 16:
                EndCompoundLine();
                break;
            case 17: // BEGIN COMPOUND TEXT PATH
                BeginBody();
                BeginCompoundTextPath();
                break;
            case 18:
                EndCompoundLine();
                break;
            case 19:
                BeginBody();
                BeginTileArray();
                break;
            case 20:
                EndTileArray();
                break;
            case 21: // BEGIN APPLICATION STRUCTURE
                BeginStructure();
                break;
            case 22: // BEGIN APPLICATION STRUCTURE BODY: the attributes are over
                break;
            case 23: // END APPLICATION STRUCTURE
                EndStructure();
                break;
            default:
                Unknown(element);
                break;
        }
    }

    /// <summary>
    /// Passes over the elements up to the delimiter that closes this group. A group left open stops before what ends the
    /// picture, which is left for <see cref="Run"/>.
    /// </summary>
    private void SkipTo(int endId)
    {
        CgmReader reader = _reader;
        for (int at = reader.Position; reader.MoveNext(); at = reader.Position)
        {
            if (reader.Element.Class == 0 && reader.Element.Id == endId)
            {
                return;
            }

            if (reader.Element.Code is 2 or 3 or 5)
            {
                reader.Seek(at);
                return;
            }
        }
    }

    private void Warn(string id, CgmElement element, string what, string message)
    {
        // A file cannot fill the report with names, messages or numbers of its own.
        if (_warned.Count < 256 && _warned.Add((id, element.Code, what)))
        {
            _report.Warn(id, message, _reader.Offset);
        }
    }

    private void NotDrawn(CgmElement element) =>
        Warn("Metafile.CgmElementNotDrawn", element, "", $"{element} is not drawn or applied by this version.");

    private void NotApplied(string what) =>
        Warn("Metafile.CgmValueNotApplied", _reader.Element, what, $"{_reader.Element}: {what}.");

    private void Unknown(CgmElement element) =>
        Warn("Metafile.CgmUnknownElement", element, "", $"Class {element.Class} has no element {element.Id}; it is left out.");
}
