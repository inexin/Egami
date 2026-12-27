using System.Buffers.Binary;
using System.Text;

using Egami.Formats.Extended.Layers;

namespace Egami.Formats.Extended.Xcf;

/// <summary>What the pixels of an XCF image are.</summary>
internal enum XcfBaseType
{
    Rgb,
    Gray,
    Indexed,
}

/// <summary>How one channel value is stored: its bytes, whether it is floating point, and whether it is linear light.</summary>
internal readonly record struct XcfPrecision(int Bytes, bool IsFloat, bool IsLinear)
{
    /// <summary>Gets the bits a channel of the rasters this precision decodes to: 8, 16 or 32 (floating point).</summary>
    public int Depth => IsFloat || Bytes > 2 ? 32 : Bytes * 8;
}

/// <summary>A layer or group's header, as the file has it.</summary>
internal sealed class XcfLayer
{
    public required string Name { get; init; }

    public required long Offset { get; init; }

    public int Width { get; set; }

    public int Height { get; set; }

    /// <summary>The layer type: RGB 0, RGBA 1, gray 2, gray with alpha 3, indexed 4, indexed with alpha 5.</summary>
    public int Type { get; set; }

    public int X { get; set; }

    public int Y { get; set; }

    public float Opacity { get; set; } = 1;

    public int Mode { get; set; }

    public bool IsVisible { get; set; } = true;

    public bool ApplyMask { get; set; } = true;

    public bool IsGroup { get; set; }

    public bool IsFloating { get; set; }

    public bool IsText { get; set; }

    public bool IsVector { get; set; }

    public bool IsLink { get; set; }

    /// <summary>The position in the layer tree, the index at each level from the top, or <see langword="null"/>.</summary>
    public int[]? Path { get; set; }

    /// <summary>The composite mode, 1 to 4, or 0 when the file does not say.</summary>
    public int CompositeMode { get; set; }

    /// <summary>The composite space, 1 to 4, or 0 when the file does not say.</summary>
    public int CompositeSpace { get; set; }

    /// <summary>The blend space, 1 to 4, or 0 when the file does not say.</summary>
    public int BlendSpace { get; set; }

    public long Hierarchy { get; set; }

    public long Mask { get; set; }

    public List<LayeredFilter> Filters { get; } = [];

    /// <summary>The layers inside a group, top to bottom.</summary>
    public List<XcfLayer> Children { get; } = [];
}

/// <summary>The headers of an XCF file: the image's properties and its layers, without their pixels.</summary>
internal sealed class XcfDocument
{
    private const int MaxDepth = 64;
    private const int MaxVersion = 26;

    private readonly XcfSource _source;
    private readonly EgamiContext _context;
    private long _metadataBytes;
    private int _filterCount;
    private bool _indexedAsGray;

    private XcfDocument(XcfSource source, EgamiContext context, CancellationToken cancellationToken)
    {
        (_source, _context) = (source, context);
        Decoded = LayerWork.Decoding(context.Limits, cancellationToken);
    }

    /// <summary>Gets the count of the pixels decoded from this file's layers, masks and selections.</summary>
    public LayerWork Decoded { get; }

    public int Version { get; private set; }

    public int Width { get; private set; }

    public int Height { get; private set; }

    public XcfBaseType BaseType { get; private set; }

    public XcfPrecision Precision { get; private set; } = new(1, false, false);

    /// <summary>How tiles are compressed: not at all 0, RLE 1, zlib 2.</summary>
    public int Compression { get; private set; } = 1;

    /// <summary>The palette of an indexed image, three bytes a color.</summary>
    public byte[] ColorMap { get; private set; } = [];

    public ReadOnlyMemory<byte> IccProfile { get; private set; }

    /// <summary>The pixels per inch, or 0 when the file does not say.</summary>
    public float XResolution { get; private set; }

    public float YResolution { get; private set; }

    /// <summary>Gets the top level's layers, top to bottom.</summary>
    public List<XcfLayer> Layers { get; } = [];

    /// <summary>How deeply groups are nested.</summary>
    public int Depth { get; private set; }

    /// <summary>Whether the file has channels besides the layers' masks, which are not read.</summary>
    public bool HasChannels { get; private set; }

    /// <summary>Things the headers hold that are not read, one message each with its warning id.</summary>
    public List<(string Id, string Message)> Skipped { get; } = [];

    /// <summary>How many layers and groups the image lists.</summary>
    public int LayerCount { get; private set; }

    private int PointerSize => Version >= 11 ? 8 : 4;

    /// <summary>Reads the headers.</summary>
    /// <param name="source">The file's bytes.</param>
    /// <param name="context">The context whose limits apply.</param>
    /// <param name="lenient">Whether a layer that cannot be read is left out, and a newer version tried.</param>
    /// <param name="layers">Whether to read the layers' own headers; without them only the image's are read.</param>
    /// <param name="cancellationToken">Stops the reading of pixels.</param>
    public static XcfDocument Read(XcfSource source, EgamiContext context, bool lenient, bool layers = true, CancellationToken cancellationToken = default)
    {
        XcfDocument document = new(source, context, cancellationToken);
        document.Read(lenient, layers);
        return document;
    }

    private static CorruptDataException Corrupt(long offset, string problem) => new("XCF", offset, problem);

    private void Read(bool lenient, bool layers)
    {
        ReadOnlySpan<byte> header = _source.Bytes(0, 14);
        if (!header.StartsWith(XcfFormat.Magic) || header[13] != 0)
        {
            throw Corrupt(0, "the data does not start with an XCF header.");
        }

        ReadOnlySpan<byte> tag = header.Slice(9, 4);
        if (tag.SequenceEqual("file"u8))
        {
            Version = 0;
        }
        else if (tag[0] == (byte)'v' && int.TryParse(Encoding.ASCII.GetString(tag[1..]), out int version) && version >= 0)
        {
            Version = version;
        }
        else
        {
            throw Corrupt(9, "the version is not a number.");
        }

        if (Version > MaxVersion)
        {
            if (!lenient)
            {
                throw new UnsupportedFormatException($"XCF version {Version} is newer than {MaxVersion}, the newest Egami reads. A lenient load tries it.");
            }

            Skipped.Add(("Xcf.NewerVersion", $"The file is XCF version {Version}; Egami reads up to {MaxVersion}, so parts of it may be wrong."));
        }

        long at = 14;
        Width = Size(ref at);
        Height = Size(ref at);
        _context.Limits.CheckFrameSize(Width, Height);
        uint baseType = UInt32(ref at);
        BaseType = baseType <= 2 ? (XcfBaseType)baseType : throw Corrupt(at - 4, $"the base type {baseType} is unknown.");
        if (Version >= 4)
        {
            Precision = PrecisionOf(UInt32(ref at), at - 4);
        }

        ImageProperties(ref at);
        if (BaseType == XcfBaseType.Indexed)
        {
            if (Version == 0)
            {
                // Version 0 could not store a palette usefully: GIMP reads such pixels as gray.
                BaseType = XcfBaseType.Gray;
                _indexedAsGray = true;
            }
            else if (ColorMap.Length == 0 || Precision is not { Bytes: 1, IsFloat: false })
            {
                throw Corrupt(at, "an indexed image needs a color map and 8 bits a channel.");
            }
        }

        List<long> offsets = Pointers(ref at, _context.Limits.CheckFrameCount);
        LayerCount = offsets.Count;
        if (layers)
        {
            HasChannels = _source.Bytes(at, PointerSize).IndexOfAnyExcept((byte)0) >= 0;
            Tree(offsets, lenient);
        }
    }

    private XcfPrecision PrecisionOf(uint code, long offset)
    {
        int c = (int)Math.Min(code, int.MaxValue);
        XcfPrecision? precision = Version switch
        {
            4 => c switch
            {
                0 => new(1, false, false),
                1 => new(2, false, false),
                2 => new(4, false, true),
                3 => new(2, true, true),
                4 => new(4, true, true),
                _ => null,
            },
            // GIMP 3 also writes …75, its perceptual encoding, which is sRGB's: the same here as the gamma encoding.
            _ => (Version >= 7 && c % 100 == 75 ? c - 25 : c, Version >= 7) switch
            {
                (100 or 150, _) => new(1, false, c == 100),
                (200 or 250, _) => new(2, false, c == 200),
                (300 or 350, _) => new(4, false, c == 300),
                (400 or 450, false) => new(2, true, c == 400),
                (500 or 550, false) => new(4, true, c == 500),
                (500 or 550, true) => new(2, true, c == 500),
                (600 or 650, true) => new(4, true, c == 600),
                (700 or 750, true) => new(8, true, c == 700),
                _ => null,
            },
        };
        return precision ?? throw Corrupt(offset, $"the precision {code} is unknown.");
    }

    private void ImageProperties(ref long at)
    {
        while (true)
        {
            uint type = UInt32(ref at);
            int length = Length(ref at);
            switch (type)
            {
                case 0:
                    return;
                case 1:
                    // The length of this one has been written wrong by some versions: the count inside says.
                    uint colors = UInt32(ref at);
                    if (colors > 256)
                    {
                        throw Corrupt(at - 4, $"the color map has {colors} colors; 256 is the most.");
                    }

                    ColorMap = _source.Bytes(at, (int)colors * 3).ToArray();
                    at += colors * 3;
                    continue;
                case 17:
                    Compression = _source.Bytes(at, 1)[0];
                    if (Compression > 2)
                    {
                        throw new UnsupportedFormatException($"XCF tile compression {Compression} is not read (none, RLE and zlib are).");
                    }

                    break;
                case 19 when length >= 8:
                    XResolution = Single(at);
                    YResolution = Single(at + 4);
                    break;
                case 21:
                    foreach ((string name, int start, int size) in Parasites(at, length))
                    {
                        if (name == "icc-profile")
                        {
                            Metadata(size);
                            IccProfile = _source.Bytes(start, size).ToArray();
                        }
                    }

                    break;
                case 24:
                    // A user unit: its length has been written wrong too, so its fields are walked.
                    at += 8;
                    for (int i = Version >= 21 ? 3 : 5; i > 0; i--)
                    {
                        String(ref at);
                    }

                    continue;
                default:
                    break;
            }

            at += length;
        }
    }

    /// <summary>Reads the layers at <paramref name="offsets"/> and puts each in its group.</summary>
    private void Tree(List<long> offsets, bool lenient)
    {
        Dictionary<string, XcfLayer> groups = [];
        int top = 0; // The layers read so far that are in no group.
        HashSet<long> seen = [];
        foreach (long offset in offsets)
        {
            Decoded.Add(0); // Stops a cancelled load.
            XcfLayer layer;
            try
            {
                // Each layer has its own place in the file.
                layer = seen.Add(offset) ? Layer(offset) : throw Corrupt(offset, "a layer is listed twice.");
            }
            catch (Exception e) when (lenient && e is CorruptDataException or UnsupportedFormatException)
            {
                Skipped.Add(("Xcf.LayerSkipped", $"A layer cannot be read. {e.Message}"));

                // It still has its place among the layers in no group, which the paths of later layers count.
                top += InGroup(offset) ? 0 : 1;
                continue;
            }

            if (layer.IsFloating)
            {
                Skipped.Add(("Xcf.FloatingSelectionSkipped", $"The floating selection '{layer.Name}' is not drawn: anchor it in GIMP to keep it."));
                top += layer.Path is { Length: > 1 } ? 0 : 1;
                continue;
            }

            List<XcfLayer> siblings = Layers;
            if (layer.Path is { Length: > 1 } path)
            {
                if (path.Length - 1 > MaxDepth)
                {
                    throw Corrupt(offset, $"groups are nested more than {MaxDepth} deep.");
                }

                if (groups.TryGetValue(string.Join('/', path[..^1]), out XcfLayer? group))
                {
                    siblings = group.Children;
                    Depth = Math.Max(Depth, path.Length - 1);
                }
                else if (!lenient)
                {
                    throw Corrupt(offset, $"the layer '{layer.Name}' is in a group the file does not have.");
                }
            }

            siblings.Add(layer);
            int place = layer.Path is null or { Length: <= 1 } ? top++ : 0;
            if (layer.IsGroup)
            {
                // GIMP gives a group that is in no group no path: its path is its place among those.
                int[] own = layer.Path ?? [place];
                Depth = Math.Max(Depth, own.Length);
                groups[string.Join('/', own)] = layer;
            }
        }
    }

    /// <summary>Returns whether a layer that could not be read says it is in a group.</summary>
    private bool InGroup(long offset)
    {
        try
        {
            long at = offset + 12; // Past the width, height and type.
            int name = Length(ref at);
            at += name;
            for (int i = 0; i < 100; i++)
            {
                uint property = UInt32(ref at);
                int length = Length(ref at);
                if (property == 0)
                {
                    break;
                }

                if (property == 30)
                {
                    return length > 4;
                }

                at += property == 5 ? PointerSize : length;
            }
        }
        catch (CorruptDataException)
        {
            // Too damaged to say: taken as in no group, as most layers are.
        }

        return false;
    }

    private XcfLayer Layer(long offset)
    {
        long at = offset;
        int width = Size(ref at);
        int height = Size(ref at);
        uint type = UInt32(ref at);
        string name = String(ref at);
        XcfLayer layer = new() { Name = name, Offset = offset, Width = width, Height = height, Type = (int)Math.Min(type, int.MaxValue) };
        if (type > 5)
        {
            throw Corrupt(offset, $"the layer '{name}' has the unknown type {type}.");
        }

        if (_indexedAsGray && type >= 4)
        {
            layer.Type -= 2;
        }

        while (true)
        {
            uint property = UInt32(ref at);
            int length = Length(ref at);
            if (property == 0)
            {
                break;
            }

            if (property == 5)
            {
                // A pointer, 4 or 8 bytes by the version.
                layer.IsFloating = true;
                at += PointerSize;
                continue;
            }

            switch (property)
            {
                case 6:
                    layer.Opacity = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(_source.Bytes(at, 4)), 255) / 255f;
                    break;
                case 7:
                    layer.Mode = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(_source.Bytes(at, 4)), int.MaxValue);
                    break;
                case 8:
                    layer.IsVisible = Flag(at);
                    break;
                case 11:
                    layer.ApplyMask = Flag(at);
                    break;
                case 15:
                    layer.X = Int32(at);
                    layer.Y = Int32(at + 4);
                    break;
                case 21:
                    foreach ((string parasite, _, _) in Parasites(at, length))
                    {
                        layer.IsText |= parasite == "gimp-text-layer";
                    }

                    break;
                case 29:
                    layer.IsGroup = true;
                    break;
                case 30:
                    if (length % 4 != 0 || length > (MaxDepth + 1) * 4)
                    {
                        throw Corrupt(at, $"groups are nested more than {MaxDepth} deep.");
                    }

                    int[] path = new int[length / 4];
                    for (int i = 0; i < path.Length; i++)
                    {
                        path[i] = Int32(at + (4 * i));
                    }

                    layer.Path = path;
                    break;
                case 33:
                    float opacity = Single(at);
                    layer.Opacity = float.IsNaN(opacity) ? layer.Opacity : Math.Clamp(opacity, 0, 1);
                    break;
                case 35:
                    layer.CompositeMode = Choice(at);
                    break;
                case 36:
                    layer.CompositeSpace = Choice(at);
                    break;
                case 37:
                    layer.BlendSpace = Choice(at);
                    break;
                case 47:
                    layer.IsVector = true;
                    break;
                case 48:
                    // The link layer and the older transform property share a number; a transform's payload is 48 bytes.
                    layer.IsLink |= length != 48;
                    break;
                default:
                    break;
            }

            at += length;
        }

        layer.Hierarchy = Pointer(ref at);
        layer.Mask = Pointer(ref at);
        if (Version >= 20)
        {
            // The filters of all layers count together.
            foreach (long effect in Pointers(ref at, count => _context.Limits.CheckFrameCount(_filterCount + count)))
            {
                _filterCount++;
                layer.Filters.Add(Filter(effect));
            }

            // The file has the filter applied last first.
            layer.Filters.Reverse();
        }

        return layer;
    }

    private LayeredFilter Filter(long at)
    {
        string name = String(ref at);
        String(ref at); // The icon.
        string operation = String(ref at);
        string version = Version >= 22 ? String(ref at) : "";
        float opacity = 1;
        bool visible = true, blended = false;
        Dictionary<string, object> settings = new(StringComparer.Ordinal);
        while (true)
        {
            uint property = UInt32(ref at);
            int length = Length(ref at);
            if (property == 0)
            {
                break;
            }

            switch (property)
            {
                case 7:
                    // 62 is GIMP's "replace", what a filter does unless it is given another mode.
                    blended = BinaryPrimitives.ReadUInt32BigEndian(_source.Bytes(at, 4)) != 62;
                    break;
                case 8:
                    visible = Flag(at);
                    break;
                case 33:
                    float value = Single(at);
                    opacity = float.IsNaN(value) ? 1 : Math.Clamp(value, 0, 1);
                    break;
                case 45:
                    Metadata(length);
                    long inside = at;
                    string key = String(ref inside);
                    uint type = UInt32(ref inside);
                    int rest = (int)Math.Max(at + length - inside, 0);
                    settings[key] = type switch
                    {
                        1 or 5 when rest >= 4 => Int32(inside),
                        2 when rest >= 4 => Flag(inside),
                        3 when rest >= 4 => Single(inside),
                        4 => String(ref inside),
                        7 when rest >= 4 => BinaryPrimitives.ReadUInt32BigEndian(_source.Bytes(inside, 4)),
                        _ => _source.Bytes(inside, rest).ToArray(),
                    };
                    break;
                default:
                    break;
            }

            at += length;
        }

        // After its properties a filter has its selection, a channel.
        long region = Pointer(ref at);
        return new LayeredFilter(operation, name) { OperationVersion = version, IsVisible = visible, Opacity = opacity, Settings = settings, IsBlended = blended, RegionAt = region };
    }

    private List<(string Name, int Start, int Size)> Parasites(long at, int length)
    {
        List<(string, int, int)> result = [];
        long end = at + length;
        while (at < end)
        {
            string name = String(ref at);
            at += 4; // Flags.
            int size = Length(ref at);
            if (size > end - at)
            {
                throw Corrupt(at, $"the parasite '{name}' runs past its property.");
            }

            result.Add((name, (int)at, size));
            at += size;
        }

        return result;
    }

    private List<long> Pointers(ref long at, Action<long> check)
    {
        List<long> result = [];
        while (true)
        {
            long pointer = Pointer(ref at);
            if (pointer == 0)
            {
                return result;
            }

            result.Add(pointer);
            check(result.Count);
        }
    }

    private void Metadata(int bytes)
    {
        _metadataBytes += bytes;
        _context.Limits.CheckMetadataBytes(_metadataBytes);
    }

    private long Pointer(ref long at)
    {
        ReadOnlySpan<byte> bytes = _source.Bytes(at, PointerSize);
        long value = PointerSize == 8 ? BinaryPrimitives.ReadInt64BigEndian(bytes) : BinaryPrimitives.ReadUInt32BigEndian(bytes);
        if (value < 0)
        {
            throw Corrupt(at, "a pointer is out of range.");
        }

        at += PointerSize;
        return value;
    }

    private uint UInt32(ref long at)
    {
        uint value = BinaryPrimitives.ReadUInt32BigEndian(_source.Bytes(at, 4));
        at += 4;
        return value;
    }

    private int Int32(long at) => BinaryPrimitives.ReadInt32BigEndian(_source.Bytes(at, 4));

    private float Single(long at) => BinaryPrimitives.ReadSingleBigEndian(_source.Bytes(at, 4));

    private bool Flag(long at) => BinaryPrimitives.ReadUInt32BigEndian(_source.Bytes(at, 4)) != 0;

    /// <summary>A space or composite mode; GIMP writes its automatic choice negated.</summary>
    private int Choice(long at) => (int)Math.Min(Math.Abs((long)Int32(at)), 5);

    private int Size(ref long at)
    {
        uint value = UInt32(ref at);
        return value is > 0 and <= int.MaxValue ? (int)value : throw Corrupt(at - 4, $"a width or height of {value} is out of range.");
    }

    private int Length(ref long at)
    {
        uint value = UInt32(ref at);
        return value <= int.MaxValue / 2 ? (int)value : throw Corrupt(at - 4, $"a length of {value} is out of range.");
    }

    private string String(ref long at)
    {
        int length = Length(ref at);
        if (length == 0)
        {
            return "";
        }

        Metadata(length);
        ReadOnlySpan<byte> bytes = _source.Bytes(at, length);
        at += length;
        return Encoding.UTF8.GetString(bytes[..^1]);
    }
}
