using System.Buffers.Binary;
using System.Numerics;

using Egami.Colors;
using Egami.Drawing;
using Egami.Pixels;
using Egami.VectorFormats.Odg;

namespace Egami.VectorFormats.Cdr;

/// <summary>
/// Reads a CorelDRAW drawing (CorelDRAW 3 to 2025; docs/research/coreldraw/cdr-format-note.md and cdr-v3-v6-note.md) into pages of resolved shapes,
/// the same model OpenDocument drawings read into: a first pass collects the fills, outlines, arrowheads, images, patterns,
/// palette and styles scattered over the file, a second builds pages, layers, groups and objects. Objects are stored front
/// to back, so each list is reversed to paint back to front. What it cannot draw becomes a warning with a <c>Cdr.*</c> id.
/// </summary>
internal sealed partial class CdrReader
{
    /// <summary>The deepest groups may nest.</summary>
    private const int MaxDepth = 64;

    /// <summary>The deepest vector patterns may use one another.</summary>
    private const int MaxPatternDepth = 8;

    /// <summary>The most shapes of the patterns it uses that one tile of a vector pattern may draw.</summary>
    private const int MaxNestedShapes = 10_000;

    private const long CacheEntryBytes = CdrBudget.CacheEntryBytes;

    /// <summary>A US Letter page, CorelDRAW's default, when the file gives no page size.</summary>
    private static readonly Vector2 DefaultPage = new(8.5f, 11f);

    private readonly CdrFile? _file;
    private readonly OdgReport _report;
    private readonly EgamiContext _context;
    private readonly CdrColors _colors;
    private readonly Dictionary<uint, CdrFill> _fills = [];
    private readonly Dictionary<uint, CdrOutline> _outlines = [];
    private readonly Dictionary<uint, Path> _arrows = [];
    private readonly Dictionary<uint, CdrImage> _images = [];
    private readonly Dictionary<uint, (int Width, int Height, byte[] Bits)> _patterns = [];
    private readonly Dictionary<uint, CdrNode> _vectors = [];
    private readonly Dictionary<uint, OdgPicture?> _vectorPictures = [];
    private readonly Dictionary<(uint Pattern, Rgba8 Fore, Rgba8 Back), OdgPicture> _patternPictures = [];
    private readonly CdrBudget _budget;

    // What objects share of an outline or a fill: made once for each size it is drawn at, and counted then.
    private readonly Dictionary<(uint Id, double Unit), OdgMarker> _markers = [];
    private readonly Dictionary<(ushort[] Dashes, float Unit), DashPattern?> _dashPatterns = [];
    private readonly Dictionary<CdrFountain, GradientStop[]> _fountainStops = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<uint, long> _vectorCosts = [];
    private readonly Dictionary<uint, int> _vectorHeights = [];
    private int _patternDepth;

    // How many levels of patterns the one being read uses.
    private int _nestedHeight;
    private long _nestedShapes;
    private CdrStyles _styles = new();
    private int _version;
    private Raster<Rgba8>? _thumbnail;

    private CdrReader(CdrFile file, OdgReport report, EgamiContext context)
    {
        _file = file;
        _budget = file.Budget;
        _report = report;
        _context = context;
        _colors = new CdrColors(report, context);
        _version = file.Version;
    }

    /// <summary>
    /// A reader with no CorelDRAW file behind it, for a CMX drawing (<see cref="CmxReader"/>): it keeps the drawing's colours,
    /// images and bitmap patterns, and makes the fill and outline looks CDR and CMX share.
    /// </summary>
    internal CdrReader(OdgReport report, EgamiContext context, int version, CdrBudget budget)
    {
        _budget = budget;
        _report = report;
        _context = context;
        _colors = new CdrColors(report, context);
        _version = version;
    }

    /// <summary>Gets the colours, which convert CorelDRAW colour values to sRGB.</summary>
    internal CdrColors Colors => _colors;

    /// <summary>Gets the images by id.</summary>
    internal Dictionary<uint, CdrImage> Images => _images;

    /// <summary>Gets the two-colour pattern bits by id: one byte a pixel, top row first, 1 for a set bit.</summary>
    internal Dictionary<uint, (int Width, int Height, byte[] Bits)> Patterns => _patterns;

    /// <summary>Gets the CorelDRAW file; a CMX reader's looks have none.</summary>
    private CdrFile File => _file ?? throw new InvalidOperationException("A CMX drawing has no CorelDRAW file.");

    /// <summary>Reads a CorelDRAW drawing.</summary>
    /// <exception cref="CorruptDataException">The data is no CorelDRAW drawing, or is broken.</exception>
    /// <exception cref="UnsupportedFormatException">The drawing is from a version this package does not read.</exception>
    /// <exception cref="LimitExceededException">The drawing is past a limit.</exception>
    public static OdgDocument Read(byte[] data, EgamiContext context, OdgReport report)
    {
        CdrFile file = CdrFile.Read(data, context.Limits, report);
        CdrReader reader = new(file, report, context);
        return reader.ReadDocument();
    }

    /// <summary>Returns whether bytes start a CorelDRAW drawing this package recognises (any version, so old ones fail clearly).</summary>
    public static bool Matches(ReadOnlySpan<byte> head) => CdrFile.IsRiff(head) || CdrFile.IsZipDrawing(head) || (CdrFile.IsWl(head) && head.Length > 4);

    private OdgDocument ReadDocument()
    {
        if (File.Root.Records("vrsn", "sytr").FirstOrDefault() is { } vrsn && vrsn.Data.Length >= 2)
        {
            int version = BinaryPrimitives.ReadUInt16LittleEndian(vrsn.Data.Span);
            if (version is >= 700 and < 4000)
            {
                _version = version;
            }
        }

        ReadProfiles();
        Collect(File.Root, 0);
        OdgDocument document = new() { Kind = VectorDrawingKind.Cdr, Thumbnail = _thumbnail ?? ZipThumbnail() };
        Vector2 size = DefaultSize();
        bool first = true;
        Dictionary<uint, CdrNode> masterLayers = [];
        foreach (CdrNode page in Lists(File.Root, "page"))
        {
            uint flags = Flags(page);
            bool master = first && (flags & 0x00FF0000) != 0;
            first = false;
            if (master)
            {
                masterLayers = MasterLayers(page);
            }

            if ((flags & 0x00FF0000) != 0)
            {
                if (!master)
                {
                    _report.Warn("Cdr.PageSkipped", "A page marked as special (not the master page) is left out.");
                }

                continue;
            }

            if (document.Pages.Count >= _context.Limits.MaxFrames)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxFrames), _context.Limits.MaxFrames, document.Pages.Count + 1);
            }

            _report.Page = document.Pages.Count;
            document.Pages.Add(ReadPage(page, size, masterLayers));
        }

        _report.Page = null;
        if (document.Pages.Count == 0)
        {
            throw CdrFile.Corrupt("the drawing has no pages.");
        }

        return document;
    }

    /// <summary>The lists of a type in the tree, depth first, not looking inside them or inside pattern and symbol lists.</summary>
    private static IEnumerable<CdrNode> Lists(CdrNode root, string type)
    {
        Stack<CdrNode> stack = new();
        for (int i = root.Children.Count - 1; i >= 0; i--)
        {
            stack.Push(root.Children[i]);
        }

        while (stack.Count > 0)
        {
            CdrNode node = stack.Pop();
            if (node.ListType is null || node.ListType is "vect" or "clpt" or "sytr")
            {
                continue;
            }

            if (node.ListType == type)
            {
                yield return node;
                continue;
            }

            for (int i = node.Children.Count - 1; i >= 0; i--)
            {
                stack.Push(node.Children[i]);
            }
        }
    }

    /// <summary>The document's default page size in inches (<c>mcfg</c>, 3.2).</summary>
    private Vector2 DefaultSize()
    {
        // Version 3 keeps it inside the first page (cdr-v3-v6-note.md, 3).
        CdrNode? holder = _version < 400 ? Lists(File.Root, "page").FirstOrDefault() : File.Root;
        if (holder?.Records("mcfg", "page", "sytr").FirstOrDefault() is not { } mcfg)
        {
            return DefaultPage;
        }

        try
        {
            CdrData data = new(mcfg.Data.Span, _version);
            int v = _version;
            Vector2 size;
            if (v < 400)
            {
                data.Skip(2);
                double x0 = data.Coord(), y0 = data.Coord(), x1 = data.Coord(), y1 = data.Coord();
                size = new Vector2((float)Math.Abs(x1 - x0), (float)Math.Abs(y1 - y0));
                return Usable(size) ? size : DefaultPage;
            }

            data.Skip(v >= 1300 ? 12 : v >= 900 ? 4 : v >= 700 ? 0 : v >= 600 ? 0x1C : 0);
            size = new((float)data.Coord(), (float)data.Coord());
            return Usable(size) ? size : DefaultPage;
        }
        catch (CdrTruncatedException)
        {
            return DefaultPage;
        }
    }

    private static bool Usable(Vector2 size) => size.X > 0.01f && size.Y > 0.01f && size.X < 2000 && size.Y < 2000;

    /// <summary>A list's first <c>flgs</c> value, or 0.</summary>
    private static uint Flags(CdrNode list) =>
        list.Record("flgs") is { } f && f.Data.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(f.Data.Span) : 0;

    /// <summary>
    /// The master page's content layers by their flags. Master layers carry a bit of 0x00FF0000; the guides, grid and desktop
    /// layers also carry 0x08 or 0x0A, and the desktop 0x100 (seen in files of versions 6 to X7). A page shows a content layer
    /// where it lists an empty layer with the same flags.
    /// </summary>
    private static Dictionary<uint, CdrNode> MasterLayers(CdrNode master)
    {
        Dictionary<uint, CdrNode> layers = [];
        foreach (CdrNode layer in Lists(master, "layr"))
        {
            uint flags = Flags(layer);
            if ((flags & 0x00FF0000) != 0 && (flags & 0x10F) == 0)
            {
                layers.TryAdd(flags, layer);
            }
        }

        return layers;
    }

    private OdgPage ReadPage(CdrNode page, Vector2 size, Dictionary<uint, CdrNode> masterLayers)
    {
        foreach (CdrNode loda in page.Records("loda", "layr", "obj ", "grp ", "lnkg"))
        {
            if (Arguments(loda.Data.Span).FirstOrDefault(a => a.Type == 0x4ABA) is { Length: > 0 } arg)
            {
                CdrData data = new(loda.Data.Span[arg.Offset..], _version);
                try
                {
                    Vector2 own = new((float)Math.Abs(data.Coord()), (float)Math.Abs(data.Coord()));
                    if (Usable(own))
                    {
                        size = own;
                    }
                }
                catch (CdrTruncatedException)
                {
                }

                break;
            }
        }

        // Page space: inches, y up, the origin at the page's centre; the page drawn in points, y down (3.2).
        Matrix3x2 place = Matrix3x2.CreateScale(72, -72) * Matrix3x2.CreateTranslation(size.X * 36, size.Y * 36);
        OdgPage result = new() { Size = size * 72 };
        List<List<OdgItem>> layers = [];
        HashSet<CdrNode> mastered = [];
        foreach (CdrNode layer in Lists(page, "layr"))
        {
            uint flags = Flags(layer);
            if ((flags & 0x00FF0000) == 0 && (flags & 0x100) != 0)
            {
                continue;
            }

            // A master layer: the master page holds its objects (2.3).
            CdrNode source = (flags & 0x00FF0000) != 0 && masterLayers.TryGetValue(flags, out CdrNode? shared) ? shared : layer;

            // A page shows a master layer once, however many empty layers name it.
            if (source != layer && !mastered.Add(source))
            {
                continue;
            }

            List<OdgItem> items = [];
            ReadItems(source, place, items, 0);
            layers.Add(items);
        }

        for (int i = layers.Count - 1; i >= 0; i--)
        {
            result.Items.AddRange(layers[i]);
        }

        return result;
    }

    /// <summary>Reads the objects and groups under a list, back to front.</summary>
    private void ReadItems(CdrNode list, Matrix3x2 place, List<OdgItem> items, int depth)
    {
        if (depth > MaxDepth)
        {
            _report.Warn("Cdr.TooDeep", $"Groups nested deeper than {MaxDepth} levels are left out.");
            return;
        }

        List<OdgItem> mine = [];
        foreach (CdrNode child in list.Children)
        {
            switch (child.ListType)
            {
                case null or "vect" or "clpt" or "sytr" or "stlt":
                    break;
                case "obj ":
                    if (ReadObject(child, place) is { } read)
                    {
                        mine.Add(read);
                    }

                    break;
                case "grp " or "lnkg":
                    {
                        OdgGroup group = new();
                        ReadItems(child, place, group.Items, depth + 1);
                        if (group.Items.Count > 0)
                        {
                            mine.Add(group);
                        }

                        break;
                    }

                default:
                    {
                        // Lists that only hold others (lgob, cmpr and the like) are looked through.
                        List<OdgItem> inner = [];
                        ReadItems(child, place, inner, depth + 1);
                        foreach (OdgItem item in Enumerable.Reverse(inner))
                        {
                            mine.Add(item);
                        }

                        break;
                    }
            }
        }

        // The first object stored is the topmost (2.5).
        for (int i = mine.Count - 1; i >= 0; i--)
        {
            items.Add(mine[i]);
        }
    }

    /// <summary>An object list's records of one id, not looking into nested objects or groups.</summary>
    private static IEnumerable<CdrNode> Own(CdrNode obj, string id) => obj.Records(id, "obj ", "grp ", "lnkg", "vect", "clpt");

    /// <summary>An argument list's arguments (2.4): each one's type and its data's offset in the record.</summary>
    private List<(uint Type, int Offset, int Length)> Arguments(ReadOnlySpan<byte> record, bool types = true)
    {
        List<(uint, int, int)> result = [];
        try
        {
            CdrData data = new(record, _version);
            data.Word();
            uint count = data.Word();
            uint offsets = data.Word();
            uint typeTable = types ? data.Word() : 0;
            int word = data.Wide ? 4 : 2;
            if (count > 4096 || offsets > record.Length || typeTable > record.Length)
            {
                return result;
            }

            for (int i = 0; i < count; i++)
            {
                data.Position = (int)offsets + (i * word);
                int offset = (int)data.Word();
                uint type = 0;
                if (types)
                {
                    data.Position = (int)typeTable + (((int)count - 1 - i) * word);
                    type = data.Word();
                }

                if (offset >= 0 && offset < record.Length)
                {
                    result.Add((type, offset, record.Length - offset));
                }
            }
        }
        catch (CdrTruncatedException)
        {
        }

        return result;
    }

    /// <summary>An object's transform (<c>trfd</c>, 3.3): its matrices composed in stored order, in inches.</summary>
    private Matrix3x2 Transform(CdrNode obj)
    {
        Matrix3x2 total = Matrix3x2.Identity;
        foreach (CdrNode trfd in Own(obj, "trfd"))
        {
            ReadOnlySpan<byte> record = trfd.Data.Span;
            foreach ((_, int offset, _) in Arguments(record, types: false))
            {
                try
                {
                    CdrData data = new(record[offset..], _version);
                    if (_version >= 1300)
                    {
                        data.Skip(8);
                    }

                    if (data.U16() != 0x08)
                    {
                        _report.Warn("Cdr.Envelope", "Envelopes, perspective and distortion are not applied: such shapes are drawn undistorted, and an enveloped paragraph frame is laid out as its rectangle.");
                        continue;
                    }

                    double a, b, tx, c, d, ty;
                    if (_version >= 500)
                    {
                        if (_version >= 600)
                        {
                            data.Skip(6);
                        }

                        double unit = _version >= 600 ? 254000 : 1000;
                        (a, b, tx, c, d, ty) = (data.F64(), data.F64(), data.F64() / unit, data.F64(), data.F64(), data.F64() / unit);
                    }
                    else
                    {
                        (a, b, tx, c, d, ty) = (data.Fixed(), data.Fixed(), data.S32() / 1000.0, data.Fixed(), data.Fixed(), data.S32() / 1000.0);
                    }

                    Matrix3x2 m = new((float)a, (float)c, (float)b, (float)d, (float)tx, (float)ty);
                    total *= m;
                }
                catch (CdrTruncatedException)
                {
                    _report.Warn("Cdr.RecordSkipped", "A transform record ends early; its matrix is left out.");
                }
            }

            break;
        }

        return total;
    }

    /// <summary>
    /// Reads the CMYK profile (an <c>iccd</c> record, else the ZIP's color/profiles/cmyk entry) before any object or bitmap
    /// converts a CMYK colour.
    /// </summary>
    private void ReadProfiles()
    {
        if (File.Root.Records("iccd", "sytr").FirstOrDefault() is { } iccd)
        {
            _colors.CmykProfile = Profile(iccd.Data.Span, ColorModel.Cmyk);
        }

        foreach ((string name, byte[] bytes) in File.ZipFiles)
        {
            if (name.StartsWith("color/profiles/cmyk/", StringComparison.Ordinal) && _colors.CmykProfile is null)
            {
                _colors.CmykProfile = Profile(bytes, ColorModel.Cmyk);
            }
        }
    }

    private ColorProfile? Profile(ReadOnlySpan<byte> bytes, ColorModel model)
    {
        try
        {
            ColorProfile profile = ColorProfile.FromIcc(bytes);
            return profile.Model == model ? profile : null;
        }
        catch (Exception e) when (e is EgamiException or ArgumentException)
        {
            _report.Warn("Cdr.ColorProfile", "The file's colour profile could not be read, so FOGRA39 converts CMYK: " + e.Message);
            return null;
        }
    }

    private Raster<Rgba8>? ZipThumbnail()
    {
        if (!File.ZipFiles.TryGetValue("metadata/thumbnails/thumbnail.png", out byte[]? png))
        {
            return null;
        }

        try
        {
            return Raster.Load<Rgba8>(png, _context with { Diagnostics = null });
        }
        catch (EgamiException e)
        {
            _report.Warn("Cdr.ThumbnailSkipped", "The thumbnail could not be read: " + e.Message);
            return null;
        }
    }
}
