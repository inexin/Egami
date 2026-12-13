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
    private readonly ReadOnlyMemory<byte> _data;
    private readonly MetafileReport _report;
    private readonly Canvas? _canvas;
    private readonly MetafileRenderOptions? _options;
    private readonly HashSet<(string, int, string)> _warned = [];
    private readonly Dictionary<int, RgbaF32> _colours = [];
    private readonly CgmColourSpace _space = new();
    private readonly Stack<CgmAttributes?> _structures = new();
    private readonly Dictionary<int, CgmAttributes> _saved = [];
    private CgmAttributes _a = new();
    private CgmReader _reader;
    private bool _inPicture;
    private bool _inBody;
    private bool _bodyStarted;

    private CgmPlayer(ReadOnlyMemory<byte> data, MetafileReport report, Canvas? canvas, MetafileRenderOptions? options)
    {
        _data = data;
        _report = report;
        _canvas = canvas;
        _options = options;
        _reader = new CgmBinaryReader(data, new CgmPrecisions());
    }

    /// <summary>Gets the metafile's description, or null.</summary>
    public string? Description { get; private set; }

    /// <summary>
    /// Plays the picture whose BEGIN PICTURE starts at <paramref name="start"/>.
    /// </summary>
    public static CgmPlayer Play(ReadOnlyMemory<byte> data, int start, MetafileReport report, Canvas? canvas = null, MetafileRenderOptions? options = null)
    {
        CgmPlayer player = new(data, report, canvas, options);
        player.Run(start);
        return player;
    }

    private void Run(int start)
    {
        CgmBinaryReader reader = (CgmBinaryReader)_reader;

        // The metafile descriptor, up to the first picture.
        while (reader.Position < start && reader.MoveNext())
        {
            if (reader.Element.Code == 3)
            {
                break;
            }

            Step();
        }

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
            FlushText();
            BeginBody();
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
        catch (CorruptDataException e)
        {
            Warn("Metafile.CgmCorruptElement", _reader.Element, "broken", $"{_reader.Element} is broken and is left out: {e.Message}");
        }
    }

    private void Handle(CgmElement element)
    {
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
            default:
                NotDrawn(element);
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
            case 6: // BEGIN SEGMENT
                NotDrawn(element);
                if (!_inBody)
                {
                    // A global or picture descriptor segment is drawn only where it is copied.
                    SkipTo(7);
                }

                break;
            case 7:
            case 9:
            case 16:
                break;
            case 8: // BEGIN FIGURE
            case 15: // BEGIN COMPOUND LINE
                Warn("Metafile.CgmElementNotDrawn", element, "", $"{element} is not applied; its parts are drawn one by one.");
                break;
            case 13: // BEGIN PROTECTION REGION
                NotDrawn(element);
                SkipTo(14);
                break;
            case 17: // BEGIN COMPOUND TEXT PATH
                NotDrawn(element);
                SkipTo(18);
                break;
            case 19: // BEGIN TILE ARRAY
                NotDrawn(element);
                SkipTo(20);
                break;
            case 21: // BEGIN APPLICATION STRUCTURE
                {
                    _reader.ReadString();
                    _reader.ReadString();
                    bool restore = _reader.HasMore && _reader.ReadEnum(["STLIST", "APS"]) == 1;
                    _structures.Push(restore ? _a with { } : null);
                    break;
                }

            case 22:
                break;
            case 23: // END APPLICATION STRUCTURE
                if (_structures.TryPop(out CgmAttributes? before) && before is not null)
                {
                    _a = before;
                    ClipChanged();
                }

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
        CgmBinaryReader reader = (CgmBinaryReader)_reader;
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
        if (_warned.Add((id, element.Code, what)))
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
