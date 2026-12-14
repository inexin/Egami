using System.Numerics;

using Egami.Drawing;

namespace Egami.Metafiles.Cgm;

/// <summary>
/// Application structures (ISO/IEC 8632-1 6.13) and the attributes WebCGM 2.1 (3.2) gives them. Reading a picture's facts
/// lists them as objects; drawing uses that list to leave out what is not visible.
/// </summary>
internal sealed partial class CgmPlayer
{
    private const int MaximumStructureDepth = 256;
    private const int MaximumObjects = 65536;
    private const int MaximumValues = 64;

    private readonly Stack<OpenStructure> _structures = new();

    /// <summary>What each identifier's first occurrence said, which its continuations keep.</summary>
    private readonly Dictionary<string, Structure> _identified = new(StringComparer.Ordinal);

    /// <summary>The structures to list, in the order they first occur.</summary>
    private readonly List<Structure> _listed = [];

    /// <summary>The visibility of each object, known while drawing; null when everything is visible.</summary>
    private IReadOnlyDictionary<string, bool>? _visibility;

    /// <summary>The values in force where the picture body began.</summary>
    private CgmAttributes? _bodyValues;

    /// <summary>The canvas while what is read belongs to an object that is not visible.</summary>
    private Canvas? _veiled;
    private int _tooDeep;

    private void BeginStructure()
    {
        string id = ReadName();
        string type = ReadName();
        bool independent = _reader.HasMore && _reader.ReadEnum(["STLIST", "APS"]) == 1;
        if (!CanStandHere())
        {
            return;
        }

        if (_structures.Count >= MaximumStructureDepth)
        {
            _tooDeep++;
            NotApplied("application structures nested deeper than 256 are not listed");
            return;
        }

        BeginBody();
        EndGroups();
        Structure? parent = _structures.TryPeek(out OpenStructure around) ? around.Structure : null;
        if (!_identified.TryGetValue(id, out Structure? structure))
        {
            structure = new Structure(id, type, independent, parent);
            if (_identified.Count < MaximumObjects)
            {
                _identified.Add(id, structure);
                _listed.Add(structure);
            }
            else
            {
                NotApplied("application structures beyond 65536 are not listed");
            }
        }

        CgmAttributes? restore = null;
        if (structure.Independent)
        {
            // The values of the body's start, or where the structure's last part left off; back to these at its end.
            restore = _a;
            _a = (structure.Left ?? _bodyValues ?? _a) with { };
            ClipChanged();
        }

        bool hidden = _visibility is not null && _visibility.TryGetValue(id, out bool visible) ? !visible : around.Hidden;
        _structures.Push(new OpenStructure(structure, restore, hidden));
        Veil(hidden);
    }

    private void EndStructure()
    {
        if (!CanStandHere())
        {
            return;
        }

        if (_tooDeep > 0)
        {
            _tooDeep--;
            return;
        }

        if (!_structures.TryPop(out OpenStructure ended))
        {
            NotApplied("there is no application structure to end");
            return;
        }

        EndGroups();
        if (ended.Restore is CgmAttributes before)
        {
            ended.Structure.Left = _a;
            _a = before;
            ClipChanged();
        }

        Veil(_structures.TryPeek(out OpenStructure around) && around.Hidden);
    }

    /// <summary>A structure may hold whole segments, but a segment holds none; one that does is read as if it did not.</summary>
    private bool CanStandHere()
    {
        if (_open is null && _nesting == 0)
        {
            return true;
        }

        NotApplied("an application structure cannot stand in a segment");
        return false;
    }

    /// <summary>Ends the structures a picture leaves open.</summary>
    private void EndStructures()
    {
        _tooDeep = 0;
        _structures.Clear();
        Veil(false);
    }

    private void Veil(bool hide)
    {
        if (hide)
        {
            if (_canvas is not null)
            {
                (_veiled, _canvas) = (_canvas, null);
            }
        }
        else if (_veiled is not null)
        {
            (_canvas, _veiled) = (_veiled, null);
        }
    }

    /// <summary>APPLICATION STRUCTURE ATTRIBUTE: a type and a structured data record, between BEGIN and BODY.</summary>
    private void StructureAttribute()
    {
        // Drawing needs only the visibility, which the list already holds.
        if (_drawing)
        {
            return;
        }

        if (!_structures.TryPeek(out OpenStructure open) || _tooDeep > 0)
        {
            NotApplied("an attribute outside an application structure is ignored");
            return;
        }

        Structure structure = open.Structure;
        string name = ReadName();
        CgmReader record = _reader.OpenRecord(_reader.ReadString());
        switch (name.ToLowerInvariant())
        {
            case "region":
                structure.Region = ReadRegion(record);
                break;
            case "viewcontext":
                {
                    List<CgmPoint> corners = ReadPoints(record);
                    if (corners.Count == 2)
                    {
                        Vector2 a = Map(corners[0]), b = Map(corners[1]);
                        Vector2 low = Vector2.Min(a, b), size = Vector2.Abs(b - a);
                        structure.View = new RectF(low.X, low.Y, size.X, size.Y);
                    }

                    break;
                }

            case "linkuri":
                {
                    List<string> strings = ReadStrings(record);
                    if (strings.Count > 0 && structure.Links.Count < MaximumValues)
                    {
                        structure.Links.Add(new MetafileLink(strings[0], strings.ElementAtOrDefault(1) ?? "", strings.ElementAtOrDefault(2) ?? ""));
                    }

                    break;
                }

            case "name":
                if (ReadStrings(record) is [string common, ..] && structure.Names.Count < MaximumValues)
                {
                    structure.Names.Add(common);
                }

                break;
            case "layername":
                structure.LayerName = ReadStrings(record).FirstOrDefault() ?? "";
                break;
            case "layerdesc":
                structure.LayerDescription = ReadStrings(record).FirstOrDefault();
                break;
            case "screentip":
                structure.ScreenTip = ReadStrings(record).FirstOrDefault();
                break;
            case "content":
                structure.Content = ReadStrings(record).FirstOrDefault();
                break;
            case "visibility":
                // WebCGM allows none on a grnode, which takes it from around.
                if (!string.Equals(structure.Type, "grnode", StringComparison.OrdinalIgnoreCase))
                {
                    structure.Visible = ReadSwitch(record);
                }

                break;
            case "interactivity":
                structure.Interactive = ReadSwitch(record);
                break;
            default:
                NotApplied($"the attribute '{(name.Length > 80 ? name[..80] : name)}' is not one of WebCGM's and is ignored");
                break;
        }
    }

    private bool? ReadSwitch(CgmReader record) => ReadStrings(record).FirstOrDefault()?.ToLowerInvariant() switch
    {
        "on" => true,
        "off" => false,
        _ => null,
    };

    /// <summary>The strings of a record's members of the string types.</summary>
    private List<string> ReadStrings(CgmReader record)
    {
        List<string> strings = [];
        while (record.HasMore && strings.Count < MaximumValues)
        {
            (int type, int count) = ReadMember(record);
            if (type is not (13 or 14))
            {
                NotApplied("an attribute of another form than WebCGM gives it is ignored");
                break;
            }

            for (int i = 0; i < count && strings.Count < MaximumValues; i++)
            {
                strings.Add(Decode(record.ReadString()));
            }
        }

        return strings;
    }

    /// <summary>A record of one member of VDCs, as pairs.</summary>
    private List<CgmPoint> ReadPoints(CgmReader record)
    {
        List<CgmPoint> points = [];
        (int type, int count) = ReadMember(record);
        if (type != 16 || (count & 1) != 0)
        {
            NotApplied("an attribute of another form than WebCGM gives it is ignored");
            return points;
        }

        for (int i = 0; i < count; i += 2)
        {
            points.Add(new CgmPoint(record.ReadVdc(), record.ReadVdc()));
        }

        return points;
    }

    /// <summary>The data type index and count before a member's values (ISO/IEC 8632-1 annex C.2.2).</summary>
    private static (int Type, int Count) ReadMember(CgmReader record)
    {
        int type = record.ReadIndex(), count = record.ReadInt();
        return (type, Math.Max(count, 0));
    }

    /// <summary>"region": pairs of a shape and its VDCs, which together fill as a closed figure does.</summary>
    private Drawing.Path? ReadRegion(CgmReader record)
    {
        CgmPath area = new();
        while (record.HasMore)
        {
            (int type, int count) = ReadMember(record);
            if (type != 11 || count != 1)
            {
                NotApplied("a region that is not pairs of a shape and its points is ignored");
                return null;
            }

            int shape = record.ReadIndex();
            List<CgmPoint> p = ReadPoints(record);
            switch (shape)
            {
                case 1 when p.Count == 2:
                    area.MoveTo(Map(p[0]));
                    area.LineTo(Map(new CgmPoint(p[1].X, p[0].Y)));
                    area.LineTo(Map(p[1]));
                    area.LineTo(Map(new CgmPoint(p[0].X, p[1].Y)));
                    area.Close();
                    break;
                case 2 when p.Count == 3:
                    AddArc(area, p[0], p[1] - p[0], p[2] - p[0], 0, Math.Tau);
                    area.Close();
                    break;
                case 3 when p.Count >= 3:
                    area.MoveTo(Map(p[0]));
                    for (int i = 1; i < p.Count; i++)
                    {
                        area.LineTo(Map(p[i]));
                    }

                    area.Close();
                    break;
                case 4 when p.Count >= 4 && (p.Count - 1) % 3 == 0:
                    area.MoveTo(Map(p[0]));
                    for (int i = 1; i + 2 < p.Count; i += 3)
                    {
                        area.CubicTo(Map(p[i]), Map(p[i + 1]), Map(p[i + 2]));
                    }

                    area.Close();
                    break;
                default:
                    NotApplied("a region of an unknown shape, or with too few points, is left out");
                    break;
            }
        }

        return area.Length > 0 ? area.ToPath(FillRule.EvenOdd) : null;
    }

    /// <summary>The picture's objects, parents before children, each with what it takes from around it.</summary>
    public IReadOnlyList<MetafileObject> Objects()
    {
        Dictionary<Structure, MetafileObject> made = new(_listed.Count);
        List<MetafileObject> objects = new(_listed.Count);
        foreach (Structure s in _listed)
        {
            MetafileObject? parent = s.Parent is not null && made.TryGetValue(s.Parent, out MetafileObject? p) ? p : null;
            bool visible = s.Visible ?? parent?.IsVisible ?? true;

            // Interactivity is inherited on its own: a visible object in a hidden one can still be clicked.
            s.Clickable = s.Interactive ?? s.Parent?.Clickable ?? true;
            MetafileObject listed = new(s.Id, s.Type)
            {
                Parent = parent,
                Names = s.Names,
                Links = s.Links,
                Region = s.Region,
                ViewContext = s.View,
                ScreenTip = s.ScreenTip,
                Content = s.Content,
                LayerName = s.LayerName ?? parent?.LayerName,
                LayerDescription = s.LayerDescription,
                IsVisible = visible,
                IsInteractive = visible && s.Clickable,
            };
            made.Add(s, listed);
            objects.Add(listed);
        }

        return objects;
    }

    /// <summary>One identifier's structure, gathered over its parts.</summary>
    private sealed class Structure(string id, string type, bool independent, Structure? parent)
    {
        public string Id { get; } = id;

        public string Type { get; } = type;

        public bool Independent { get; } = independent;

        public Structure? Parent { get; } = parent;

        /// <summary>Gets or sets the values where the last part of an independent structure ended.</summary>
        public CgmAttributes? Left { get; set; }

        public List<string> Names { get; } = [];

        public List<MetafileLink> Links { get; } = [];

        public Drawing.Path? Region { get; set; }

        public RectF? View { get; set; }

        public string? ScreenTip { get; set; }

        public string? Content { get; set; }

        public string? LayerName { get; set; }

        public string? LayerDescription { get; set; }

        public bool? Visible { get; set; }

        public bool? Interactive { get; set; }

        /// <summary>Gets or sets the interactivity the structure has, its own or inherited.</summary>
        public bool Clickable { get; set; }
    }

    private readonly record struct OpenStructure(Structure Structure, CgmAttributes? Restore, bool Hidden);
}
