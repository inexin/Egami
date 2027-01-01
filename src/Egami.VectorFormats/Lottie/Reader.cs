using System.Globalization;
using System.Numerics;
using System.Text.Json;

using Egami.Drawing;
using Egami.Formats;
using Egami.Pixels;

namespace Egami.VectorFormats.Lottie;

/// <summary>What a Lottie file holds.</summary>
internal sealed class Document
{
    public required Composition Root { get; init; }

    public float Width { get; init; }

    public float Height { get; init; }

    public float FrameRate { get; init; }

    public float InPoint { get; init; }

    public float OutPoint { get; init; }

    public string Name { get; init; } = "";

    public int? SpecVersion { get; init; }

    public required LottieMarker[] Markers { get; init; }

    public required string[] Slots { get; init; }
}

/// <summary>Reads Lottie JSON (specification 1.0.1) into the model, noting what it leaves out.</summary>
internal sealed partial class Reader
{
    /// <summary>How deep precompositions and shape groups may nest.</summary>
    public const int MaxDepth = 32;

    /// <summary>How many layers one frame may draw, precompositions counted at each use.</summary>
    public const int MaxExpandedLayers = 100_000;

    /// <summary>The newest specification version the reader knows, 1.0.1.</summary>
    private const int KnownVersion = 10001;

    private const float Limit = 1e7f;

    private readonly LottieLoadOptions _options;
    private readonly EgamiContext _context;
    private readonly LottieReport _report;
    private readonly Dictionary<string, JsonElement> _assets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonElement> _slots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Composition> _compositions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Raster<Rgba8>?> _images = new(StringComparer.Ordinal);
    private readonly HashSet<string> _open = new(StringComparer.Ordinal);
    private long _imageBytes;
    private float _inPoint;
    private float _outPoint;
    private float _rate;

    // Where the layer being read starts and ends, for loops counted from there.
    private float _layerIn;
    private float _layerOut;
    private bool _byteColors;
    private bool _absoluteTangents;
    private readonly TextSources _text;

    private readonly LottiePackage? _package;

    private Reader(LottieLoadOptions options, EgamiContext context, LottieReport report, LottiePackage? package)
    {
        _package = package;
        _options = options;
        _context = context;
        _report = report;
        _text = new TextSources { Collection = options.Fonts };
    }

    /// <summary>
    /// Reads an animation; from a package, its pictures and fonts come along, and <paramref name="theme"/>, a theme's JSON,
    /// gives slots the values it has for the animation <paramref name="animation"/>.
    /// </summary>
    public static Document Read(ReadOnlyMemory<byte> data, LottieLoadOptions options, EgamiContext context, LottieReport report, LottiePackage? package = null, byte[]? theme = null, string animation = "")
    {
        if (data.Span.StartsWith("\uFEFF"u8))
        {
            data = data[3..];
        }

        JsonDocument json;
        try
        {
            json = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 256, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException e)
        {
            throw new CorruptDataException("Lottie", e.BytePositionInLine ?? 0, "The file is not valid JSON.", e);
        }

        using (json)
        {
            try
            {
                using JsonDocument? themed = theme is null ? null : ParseTheme(theme, report);
                return new Reader(options, context, report, package).ReadDocument(json.RootElement, themed?.RootElement, animation);
            }
            catch (InvalidOperationException e)
            {
                // Comparing a key that is not valid text.
                throw new CorruptDataException("Lottie", 0, "A key of the file is not valid text.", e);
            }
        }
    }

    private static JsonDocument? ParseTheme(byte[] theme, LottieReport report)
    {
        try
        {
            return JsonDocument.Parse(theme.AsMemory(theme.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0), new JsonDocumentOptions { MaxDepth = 64, AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException)
        {
            report.Warn("Lottie.Theme", "The theme is not valid JSON and was not applied.");
            return null;
        }
    }

    private Document ReadDocument(JsonElement root, JsonElement? theme, string animation)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("layers", out JsonElement layers) || layers.ValueKind != JsonValueKind.Array)
        {
            throw new CorruptDataException("Lottie", 0, "A Lottie animation is a JSON object with a \"layers\" array.");
        }

        float width = Number(root, "w"), height = Number(root, "h"), rate = Number(root, "fr");
        if (!(width >= 1 && height >= 1 && rate > 0))
        {
            throw new CorruptDataException("Lottie", 0, "A Lottie animation needs a width \"w\", a height \"h\" and a frame rate \"fr\" above 0.");
        }

        _inPoint = Number(root, "ip");
        _outPoint = Number(root, "op");
        _rate = rate;
        int? version = root.TryGetProperty("ver", out JsonElement ver) && ver.ValueKind == JsonValueKind.Number && ver.TryGetInt32(out int number) ? number : null;
        if (version > KnownVersion)
        {
            _report.Warn("Lottie.Version", string.Create(CultureInfo.InvariantCulture, $"The file follows Lottie {version / 10000}.{version / 100 % 100}.{version % 100}, newer than the 1.0.1 this reader knows."));
        }

        // Bodymovin before 4.1.9 wrote colours from 0 to 255.
        _byteColors = Text(root, "v") is string v && Version.TryParse(v, out Version? made) && made < new Version(4, 1, 9);

        if (root.TryGetProperty("slots", out JsonElement slots) && slots.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty slot in slots.EnumerateObject())
            {
                if (slot.Value.ValueKind == JsonValueKind.Object && slot.Value.TryGetProperty("p", out JsonElement value))
                {
                    _slots[slot.Name] = value;
                }
            }
        }

        string[] slotIds = [.. _slots.Keys];
        if (theme is JsonElement themed)
        {
            ApplyTheme(themed, animation);
        }

        if (_options.Slots is not null)
        {
            ApplySlots(_options.Slots);
        }

        foreach (JsonElement asset in Items(root, "assets"))
        {
            if (Text(asset, "id") is string id)
            {
                _assets.TryAdd(id, asset);
            }
        }

        ReadTextSources(root);
        ReadPackagedFonts();

        Composition composition = ReadComposition(layers, 0);
        WarnOfUnusedSlots();
        if (Expanded(composition, []) > MaxExpandedLayers)
        {
            throw new LimitExceededException("MaxLayers", MaxExpandedLayers, Expanded(composition, []));
        }

        List<LottieMarker> markers = [];
        foreach (JsonElement marker in Items(root, "markers"))
        {
            markers.Add(new LottieMarker(Text(marker, "cm") ?? "", Time((Number(marker, "tm") - _inPoint) / rate), Time(Number(marker, "dr") / rate)));
        }

        return new Document
        {
            Root = composition,
            Width = width,
            Height = height,
            FrameRate = rate,
            InPoint = _inPoint,
            OutPoint = _outPoint,
            Name = Text(root, "nm") ?? "",
            SpecVersion = version,
            Markers = [.. markers],
            Slots = slotIds,
        };
    }

    private static TimeSpan Time(double seconds) => TimeSpan.FromSeconds(double.IsFinite(seconds) ? Math.Clamp(seconds, -1e9, 1e9) : 0);

    // How many layers a frame of the composition can draw, precompositions counted at each use.
    private static long Expanded(Composition composition, Dictionary<Composition, long> known)
    {
        if (known.TryGetValue(composition, out long count))
        {
            return count;
        }

        count = composition.Layers.Length;
        foreach (Layer layer in composition.Layers)
        {
            if (layer.Content is Composition content)
            {
                count = Math.Min(count + Expanded(content, known), long.MaxValue / 4);
            }

            // A matte source is drawn again for each layer it shapes.
            int chain = 0;
            for (Layer? matte = layer.Matte; matte is not null && chain < MaxDepth; matte = matte.Matte, chain++)
            {
                count = Math.Min(count + 1 + (matte.Content is Composition inner ? Expanded(inner, known) : 0), long.MaxValue / 4);
            }
        }

        known[composition] = count;
        return count;
    }

    private Composition ReadComposition(JsonElement layers, int depth)
    {
        List<Layer> read = [];
        foreach (JsonElement item in layers.EnumerateArray())
        {
            if (read.Count >= MaxExpandedLayers)
            {
                throw new LimitExceededException("MaxLayers", MaxExpandedLayers, read.Count + 1L);
            }

            if (item.ValueKind == JsonValueKind.Object)
            {
                read.Add(ReadLayer(item, depth));
            }
        }

        Link(read);
        int height = 1;
        foreach (Layer layer in read)
        {
            height = Math.Max(height, 1 + (layer.Content is Composition content ? content.Height : 0));
        }

        return new Composition { Layers = [.. read], Height = height };
    }

    // Ties parents and matte sources to their layers, cutting cycles.
    private void Link(List<Layer> layers)
    {
        Dictionary<int, Layer> byIndex = [];
        foreach (Layer layer in layers)
        {
            if (layer.Index is int index)
            {
                byIndex.TryAdd(index, layer);
            }
        }

        foreach (Layer layer in layers)
        {
            if (layer.ParentIndex is int parent)
            {
                if (!byIndex.TryGetValue(parent, out Layer? found))
                {
                    _report.Warn("Lottie.MissingLayer", "A layer names a parent that is not there.");
                }

                layer.Parent = found;
            }
        }

        for (int i = 0; i < layers.Count; i++)
        {
            Layer layer = layers[i];
            if (layer.MatteMode == MatteMode.None)
            {
                continue;
            }

            Layer? source = layer.MatteIndex is int index ? byIndex.GetValueOrDefault(index) : i > 0 ? layers[i - 1] : null;
            if (source is null || source == layer)
            {
                _report.Warn("Lottie.MissingLayer", "A layer's matte source is not there.");
                continue;
            }

            layer.Matte = source;
            if (layer.MatteIndex is null)
            {
                source.IsMatteSource = true;
            }
        }

        // Walked once per layer: a chain that meets a layer twice is cut where it closes.
        HashSet<Layer> clean = [];
        foreach (Layer layer in layers)
        {
            HashSet<Layer> seen = [];
            for (Layer at = layer; at.Parent is Layer next && !clean.Contains(at); at = next)
            {
                seen.Add(at);
                if (seen.Contains(next))
                {
                    _report.Warn("Lottie.Cycle", "Layers are each other's parents; the cycle was cut.");
                    at.Parent = null;
                    break;
                }
            }

            clean.UnionWith(seen);
        }

        clean.Clear();
        foreach (Layer layer in layers)
        {
            HashSet<Layer> seen = [];
            for (Layer at = layer; at.Matte is Layer next && !clean.Contains(at); at = next)
            {
                seen.Add(at);
                if (seen.Contains(next))
                {
                    _report.Warn("Lottie.Cycle", "Layers are each other's mattes; the cycle was cut.");
                    at.Matte = null;
                    break;
                }
            }

            clean.UnionWith(seen);
        }

        CutMatteChains(layers);
    }

    // A matte is drawn inside the layer it shapes, so a chain of them nests as deep as it is long: one past the limit is cut.
    private void CutMatteChains(List<Layer> layers)
    {
        Dictionary<Layer, int> lengths = [];
        Stack<Layer> chain = [];
        foreach (Layer layer in layers)
        {
            for (Layer? at = layer; at is not null && !lengths.ContainsKey(at); at = at.Matte)
            {
                chain.Push(at);
            }

            while (chain.TryPop(out Layer? at))
            {
                int length = at.Matte is Layer matte ? lengths[matte] + 1 : 0;
                if (length > MaxDepth)
                {
                    _report.Warn("Lottie.TooDeep", "Mattes of mattes go more than 32 deep; the chain was cut.");
                    at.Matte = null;
                    length = 0;
                }

                lengths[at] = length;
            }
        }
    }

    private Layer ReadLayer(JsonElement item, int depth)
    {
        int type = (int)Number(item, "ty", -1);
        LayerKind kind = type is >= 0 and <= 5 ? (LayerKind)type : LayerKind.Other;
        string name = Text(item, "nm") ?? "";
        if (kind == LayerKind.Other)
        {
            _report.Warn("Lottie.Unsupported", "A layer of a kind that is not drawn was left out.");
        }

        if (Flag(item, "ddd"))
        {
            _report.Warn("Lottie.ThreeD", "3D layers are drawn flat.");
        }

        if (Items(item, "sy").Any())
        {
            _report.Warn("Lottie.Unsupported", "Layer styles are not applied.");
        }

        _layerIn = Number(item, "ip", _inPoint);
        _layerOut = Number(item, "op", _outPoint);
        float stretch = Number(item, "sr", 1);
        int matte = (int)Number(item, "tt");
        Transform transform = item.TryGetProperty("ks", out JsonElement ks) ? ReadTransform(ks) : Transform.Identity;
        Effect[] effects = ReadEffects(item);
        Layer layer = new()
        {
            Effects = effects,
            MaskShapes = Array.Exists(effects, e => e.Kind == EffectKind.Stroke) ? ReadMaskShapes(item) : [],
            Kind = kind,
            Name = name,
            Index = item.TryGetProperty("ind", out _) ? (int)Number(item, "ind") : null,
            ParentIndex = item.TryGetProperty("parent", out _) ? (int)Number(item, "parent") : null,
            InPoint = Number(item, "ip", _inPoint),
            OutPoint = Number(item, "op", _outPoint),
            StartTime = Number(item, "st"),
            Stretch = stretch > 0 ? stretch : 1,
            Hidden = Flag(item, "hd"),
            Blend = Blend(item),
            AutoOrient = Flag(item, "ao"),
            Transform = transform,
            MatteMode = matte is >= 1 and <= 4 ? (MatteMode)matte : MatteMode.None,
            MatteIndex = item.TryGetProperty("tp", out _) ? (int)Number(item, "tp") : null,
            IsMatteSource = Flag(item, "td"),
            Masks = ReadMasks(item),
            RefId = Text(item, "refId"),
            Color = kind == LayerKind.Solid ? HexColor(Text(item, "sc")) : default,
            Shapes = kind == LayerKind.Shape && item.TryGetProperty("shapes", out JsonElement shapes) ? ReadShapes(shapes, 0) : [],
            TimeRemap = item.TryGetProperty("tm", out JsonElement tm) ? ReadProperty(tm, 0f) : null,
            Text = kind == LayerKind.Text ? ReadText(item) : null,
        };

        switch (kind)
        {
            case LayerKind.Solid:
                layer.Width = Math.Max(0, Number(item, "sw"));
                layer.Height = Math.Max(0, Number(item, "sh"));
                break;
            case LayerKind.Precomposition:
                layer.Width = Math.Max(0, Number(item, "w"));
                layer.Height = Math.Max(0, Number(item, "h"));
                layer.Content = Precomposition(layer.RefId, depth + 1);
                break;
            case LayerKind.Image:
                ReadImage(layer);
                break;
        }

        return layer;
    }

    private Composition? Precomposition(string? id, int depth)
    {
        if (id is null || !_assets.TryGetValue(id, out JsonElement asset) || !asset.TryGetProperty("layers", out JsonElement layers) || layers.ValueKind != JsonValueKind.Array)
        {
            _report.Warn("Lottie.MissingAsset", "A precomposition layer names an asset that is not there.");
            return null;
        }

        // One read before brings what nests in it along, which must fit from here too.
        bool known = _compositions.TryGetValue(id, out Composition? read);
        if (known && depth + read!.Height - 1 <= MaxDepth)
        {
            return read;
        }

        if (known || depth > MaxDepth)
        {
            _report.Warn("Lottie.TooDeep", "Precompositions nest more than 32 deep; the deeper ones were left out.");
            return null;
        }

        if (!_open.Add(id))
        {
            _report.Warn("Lottie.Cycle", "A precomposition holds itself; the cycle was cut.");
            return null;
        }

        Composition composition = ReadComposition(layers, depth);
        _open.Remove(id);
        _compositions[id] = composition;
        return composition;
    }

    private void ReadImage(Layer layer)
    {
        if (layer.RefId is not string id || !_assets.TryGetValue(id, out JsonElement asset))
        {
            _report.Warn("Lottie.MissingAsset", "An image layer names an asset that is not there.");
            return;
        }

        // A slot gives another picture; the box keeps the asset's size where the slot names none.
        JsonElement source = asset;
        ReadOnlyMemory<byte>? picture = null;
        (float Width, float Height) named = (float.NaN, float.NaN);

        // The slot that gives the picture, which every asset of it then shares.
        string? givenBy = null;
        if (Text(asset, "sid") is string sid)
        {
            if (_slots.TryGetValue(sid, out JsonElement slot) && KindOfSlot(sid, slot) == SlotKind.Picture)
            {
                source = slot;
                givenBy = sid;
                _taken.Add(sid);
                if (!_slotBoxes.TryGetValue(sid, out named))
                {
                    _slotBoxes[sid] = named = (Number(slot, "w", float.NaN), Number(slot, "h", float.NaN));
                }
            }

            if (_pictures.TryGetValue(sid, out ReadOnlyMemory<byte> given))
            {
                picture = given;
                givenBy = sid;
                _takenPictures.Add(sid);
            }
        }

        if (!_images.TryGetValue(id, out Raster<Rgba8>? image))
        {
            if (givenBy is null || !_slotImages.TryGetValue(givenBy, out image))
            {
                image = picture is ReadOnlyMemory<byte> bytes ? Decode(bytes.ToArray()) : LoadImage(source);
                if (givenBy is not null)
                {
                    _slotImages[givenBy] = image;
                }
            }

            _images[id] = image;
        }

        layer.Image = image;
        layer.Width = Math.Max(0, float.IsNaN(named.Width) ? Number(asset, "w", image?.Width ?? 0) : named.Width);
        layer.Height = Math.Max(0, float.IsNaN(named.Height) ? Number(asset, "h", image?.Height ?? 0) : named.Height);
    }

    private Raster<Rgba8>? LoadImage(JsonElement asset)
    {
        string path = Text(asset, "p") ?? "";
        if (path.Length == 0)
        {
            _report.Warn("Lottie.Image", "An image asset names no picture.");
            return null;
        }

        try
        {
            byte[]? bytes;
            if (path.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                int comma = path.IndexOf(',', StringComparison.Ordinal);
                if (comma < 0 || !path.AsSpan(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                {
                    _report.Warn("Lottie.Image", "An embedded picture is not base64 data.");
                    return null;
                }

                bytes = Convert.FromBase64String(path[(comma + 1)..]);
            }
            else
            {
                bytes = _package?.Image((Text(asset, "u") ?? "") + path) ?? _package?.Image(path) ?? Fetch((Text(asset, "u") ?? "") + path);
                if (bytes is null)
                {
                    return null;
                }
            }

            return Decode(bytes);
        }
        catch (FormatException)
        {
            _report.Warn("Lottie.Image", "A picture cannot be read and was left out.");
            return null;
        }
    }

    private Raster<Rgba8>? Decode(byte[] bytes)
    {
        try
        {
            EgamiContext context = _context with { Diagnostics = null };
            Raster<Rgba8> image = Raster.Load<Rgba8>(bytes, context, new ReaderOptions { Frames = ..1 });
            _imageBytes += 4L * image.Width * image.Height;
            if (_imageBytes > _context.Limits.MaxTotalBytes)
            {
                image.Dispose();
                throw new LimitExceededException(nameof(SafetyLimits.MaxTotalBytes), _context.Limits.MaxTotalBytes, _imageBytes);
            }

            return image;
        }
        catch (Exception e) when (e is FormatException or CorruptDataException or UnsupportedFormatException or IOException)
        {
            _report.Warn("Lottie.Image", "A picture cannot be read and was left out.");
            return null;
        }
    }

    // A picture outside the file, only through the app's resolver.
    private byte[]? Fetch(string reference)
    {
        Uri? uri = null;
        bool made = _options.BaseUri is Uri root
            ? Uri.TryCreate(root, reference, out uri)
            : Uri.TryCreate(reference, UriKind.RelativeOrAbsolute, out uri);
        if (_options.Resolver is null || !made)
        {
            _report.Warn("Lottie.Image", "A picture outside the file was not opened; give LottieLoadOptions a Resolver to allow it.");
            return null;
        }

        using Stream? stream = _options.Resolver(uri!);
        if (stream is null)
        {
            _report.Warn("Lottie.Image", "The resolver did not open a picture; it was left out.");
            return null;
        }

        return VectorDrawing.ReadAll(stream, _context.Limits);
    }

    // The "bm" numbers of the specification, in its order.
    private Operations.BlendMode Blend(JsonElement item)
    {
        switch ((int)Number(item, "bm"))
        {
            case 0: return Operations.BlendMode.SourceOver;
            case 1: return Operations.BlendMode.Multiply;
            case 2: return Operations.BlendMode.Screen;
            case 3: return Operations.BlendMode.Overlay;
            case 4: return Operations.BlendMode.Darken;
            case 5: return Operations.BlendMode.Lighten;
            case 6: return Operations.BlendMode.ColorDodge;
            case 7: return Operations.BlendMode.ColorBurn;
            case 8: return Operations.BlendMode.HardLight;
            case 9: return Operations.BlendMode.SoftLight;
            case 10: return Operations.BlendMode.Difference;
            case 11: return Operations.BlendMode.Exclusion;
            case 12: return Operations.BlendMode.Hue;
            case 13: return Operations.BlendMode.Saturation;
            case 14: return Operations.BlendMode.Color;
            case 15: return Operations.BlendMode.Luminosity;
            case 16: return Operations.BlendMode.Plus;
            case 17: return Operations.BlendMode.HardMix;
            default:
                _report.Warn("Lottie.Unsupported", "A blend mode of an unknown kind is drawn as normal.");
                return Operations.BlendMode.SourceOver;
        }
    }

    private Mask[] ReadMasks(JsonElement layer)
    {
        List<Mask> masks = [];
        foreach (JsonElement item in Items(layer, "masksProperties"))
        {
            // Lighten and darken add and intersect where the masks are opaque; a partly opaque one is only near.
            string? kind = Text(item, "mode");
            MaskMode mode = kind switch
            {
                "n" => MaskMode.None,
                "s" => MaskMode.Subtract,
                "i" or "d" or null => MaskMode.Intersect,
                "f" => MaskMode.Difference,
                _ => MaskMode.Add,
            };
            if (kind is not (null or "n" or "a" or "s" or "i" or "f" or "l" or "d"))
            {
                _report.Warn("Lottie.Unsupported", "A mask of an unknown mode is drawn as an add mask.");
            }

            if (mode != MaskMode.None && item.TryGetProperty("pt", out JsonElement shape))
            {
                Animatable Property(string name, params float[] fallback) => item.TryGetProperty(name, out JsonElement value) ? ReadProperty(value, fallback) : new Animatable(fallback);
                masks.Add(new Mask(mode, ReadPath(shape, null), Property("o", 100f), Flag(item, "inv"), Property("x", 0f), Property("f", 0, 0)));
            }
        }

        return [.. masks];
    }

    private Transform ReadTransform(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return Transform.Identity;
        }

        Animatable Property(string name, params float[] fallback) => item.TryGetProperty(name, out JsonElement value) ? ReadProperty(value, fallback) : new Animatable(fallback);

        Animatable? position = null, x = null, y = null;
        if (item.TryGetProperty("p", out JsonElement p) && p.ValueKind == JsonValueKind.Object && Flag(p, "s"))
        {
            x = p.TryGetProperty("x", out JsonElement px) ? ReadProperty(px, 0f) : null;
            y = p.TryGetProperty("y", out JsonElement py) ? ReadProperty(py, 0f) : null;
        }
        else
        {
            position = Property("p", 0, 0);
        }

        // A 3D rotation: its z turn is the flat one.
        Animatable rotation = item.TryGetProperty("r", out _) ? Property("r", 0f) : Property("rz", 0f);
        return new Transform
        {
            Anchor = Property("a", 0, 0),
            Position = position,
            PositionX = x,
            PositionY = y,
            Scale = Property("s", 100, 100),
            Rotation = rotation,
            Opacity = Property("o", 100f),
            Skew = Property("sk", 0f),
            SkewAxis = Property("sa", 0f),
        };
    }

    private ShapeItem[] ReadShapes(JsonElement items, int depth)
    {
        if (items.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        if (depth > MaxDepth)
        {
            _report.Warn("Lottie.TooDeep", "Shape groups nest more than 32 deep; the deeper ones were left out.");
            return [];
        }

        List<ShapeItem> read = [];
        foreach (JsonElement item in items.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && !Flag(item, "hd") && ReadShape(item, depth) is ShapeItem shape)
            {
                read.Add(shape);
            }
        }

        return [.. read];
    }

    private ShapeItem? ReadShape(JsonElement item, int depth)
    {
        Animatable Property(string name, params float[] fallback) => item.TryGetProperty(name, out JsonElement value) ? ReadProperty(value, fallback) : new Animatable(fallback);

        bool reversed = Number(item, "d", 1) == 3;
        switch (Text(item, "ty"))
        {
            case "gr":
                {
                    Transform transform = Transform.Identity;
                    foreach (JsonElement child in Items(item, "it"))
                    {
                        if (Text(child, "ty") == "tr")
                        {
                            transform = ReadTransform(child);
                        }
                    }

                    return new ShapeItem { Kind = ShapeKind.Group, Blend = Blend(item), Transform = transform, Items = item.TryGetProperty("it", out JsonElement it) ? ReadShapes(it, depth + 1) : [] };
                }

            case "tr":
                return null;
            case "el":
                return new ShapeItem { Kind = ShapeKind.Ellipse, Reversed = reversed, Position = Property("p", 0, 0), Size = Property("s", 0, 0) };
            case "rc":
                return new ShapeItem { Kind = ShapeKind.Rectangle, Reversed = reversed, Position = Property("p", 0, 0), Size = Property("s", 0, 0), Roundness = Property("r", 0f) };
            case "sh":
                return item.TryGetProperty("ks", out JsonElement ks)
                    ? new ShapeItem { Kind = ShapeKind.Path, Reversed = reversed, Path = ReadPath(ks, item.TryGetProperty("closed", out JsonElement closed) ? closed.ValueKind == JsonValueKind.True : null) }
                    : null;
            case "sr":
                return new ShapeItem
                {
                    Kind = ShapeKind.PolyStar,
                    Reversed = reversed,
                    Star = Number(item, "sy", 1) == 1,
                    Position = Property("p", 0, 0),
                    Points = Property("pt", 5f),
                    Rotation = Property("r", 0f),
                    OuterRadius = Property("or", 0f),
                    OuterRoundness = Property("os", 0f),
                    InnerRadius = Property("ir", 0f),
                    InnerRoundness = Property("is", 0f),
                };
            case "fl":
                return new ShapeItem { Kind = ShapeKind.Fill, Blend = Blend(item), Color = Color(item), Opacity = Property("o", 100f), FillRule = Rule(item) };
            case "st":
                return Stroked(item, new ShapeItem { Kind = ShapeKind.Stroke, Blend = Blend(item), Color = Color(item), Opacity = Property("o", 100f) });
            case "gf":
                return Gradient(item, ShapeKind.GradientFill, Property("o", 100f), Property);
            case "gs":
                return Gradient(item, ShapeKind.GradientStroke, Property("o", 100f), Property) is ShapeItem stroke ? Stroked(item, stroke) : null;
            case "tm":
                return new ShapeItem { Kind = ShapeKind.Trim, TrimStart = Property("s", 0f), TrimEnd = Property("e", 100f), TrimOffset = Property("o", 0f), Sequential = Number(item, "m", 1) == 2 };
            case "rp":
                {
                    Transform transform = Transform.Identity;
                    Animatable start = new(100f), end = new(100f);
                    if (item.TryGetProperty("tr", out JsonElement tr) && tr.ValueKind == JsonValueKind.Object)
                    {
                        transform = ReadTransform(tr);
                        start = tr.TryGetProperty("so", out JsonElement so) ? ReadProperty(so, 100f) : start;
                        end = tr.TryGetProperty("eo", out JsonElement eo) ? ReadProperty(eo, 100f) : end;
                    }

                    return new ShapeItem
                    {
                        Kind = ShapeKind.Repeater,
                        Transform = transform,
                        StartOpacity = start,
                        EndOpacity = end,
                        Copies = Property("c", 0f),
                        Offset = Property("o", 0f),
                        Above = Number(item, "m", 1) == 2,
                    };
                }

            case "mm":
                return new ShapeItem { Kind = ShapeKind.MergePaths, Mode = (int)Number(item, "mm", 1) };
            case "op":
                return new ShapeItem
                {
                    Kind = ShapeKind.OffsetPaths,
                    Amount = Property("a", 0f),
                    Join = Number(item, "lj", 1) switch { 2 => LineJoin.Round, 3 => LineJoin.Bevel, _ => LineJoin.Miter },
                    MiterLimit = Property("ml", 4f),
                };
            case "zz":
                return new ShapeItem { Kind = ShapeKind.ZigZag, Amount = Property("s", 0f), Ridges = Property("r", 0f), PointType = Property("pt", 1f) };
            case "rd":
                return new ShapeItem { Kind = ShapeKind.RoundCorners, Amount = Property("r", 0f) };
            case "pb":
                return new ShapeItem { Kind = ShapeKind.PuckerBloat, Amount = Property("a", 0f) };
            default:
                _report.Warn("Lottie.Unsupported", Text(item, "ty") switch
                {
                    "tw" => "Twist is not applied.",
                    "no" => "Shape styles without paint are skipped.",
                    _ => "A shape of an unknown kind was left out.",
                });
                return null;
        }
    }

    private static FillRule Rule(JsonElement item) => Number(item, "r", 1) == 2 ? FillRule.EvenOdd : FillRule.NonZero;

    private Animatable Color(JsonElement item)
    {
        Animatable color = item.TryGetProperty("c", out JsonElement c) ? ReadProperty(c, 0, 0, 0) : new Animatable(0, 0, 0);
        if (!_byteColors)
        {
            return color;
        }

        if (!color.IsAnimated)
        {
            float[] value = new float[3];
            color.Evaluate(0, value);
            return new Animatable(value[0] / 255, value[1] / 255, value[2] / 255);
        }

        // Properties that share a slot share its keyframes, which are scaled once.
        if (!_scaled.Add(color.Keys))
        {
            return color;
        }

        foreach (Keyframe key in color.Keys)
        {
            key.Start = [.. key.Start.Select(x => x / 255)];
            key.End = [.. key.End.Select(x => x / 255)];
        }

        return color;
    }

    private ShapeItem? Gradient(JsonElement item, ShapeKind kind, Animatable opacity, Func<string, float[], Animatable> property)
    {
        bool found = item.TryGetProperty("g", out JsonElement g) && g.ValueKind == JsonValueKind.Object;
        string? from = null;
        if (found && Text(g, "sid") is string sid && _slots.TryGetValue(sid, out JsonElement slot) && slot.ValueKind == JsonValueKind.Object)
        {
            g = slot;
            from = sid;
            _taken.Add(sid);
        }

        GradientSource? source = null;
        if (found && (from is null || !_slotGradients.TryGetValue(from, out source)))
        {
            source = SourceOf(g);
            if (from is not null)
            {
                _slotGradients[from] = source;
            }
        }

        if (source is not GradientSource gradient)
        {
            _report.Warn("Lottie.Unsupported", "A gradient without colours was left out.");
            return null;
        }

        GradientColors colors = ColorsOf(gradient.Colors,
            gradient.Named is string named ? (named, SlotRoute.GradientColors) : from is not null ? (from, SlotRoute.Gradient) : null);

        // A slot's gradient brings its own number of stops.
        float stops = colors.Stops ?? gradient.Stops;
        return new ShapeItem
        {
            Kind = kind,
            Blend = Blend(item),
            Opacity = opacity,
            FillRule = Rule(item),
            ColorStops = (int)Math.Clamp(stops, 0, 10_000),
            Gradient = Animated(colors.Colors, colors.Slot, []),
            Radial = Number(item, "t", 1) == 2,
            Start = property("s", [0, 0]),
            End = property("e", [0, 0]),
            HighlightLength = property("h", [0]),
            HighlightAngle = property("a", [0]),
        };
    }

    private GradientSource? SourceOf(JsonElement g)
    {
        if (!g.TryGetProperty("k", out JsonElement k))
        {
            return null;
        }

        JsonElement colors = Resolve(k, out string? named);
        return new GradientSource(Number(g, "p"), colors, named);
    }

    // Colours may come wrapped in an object with their own number of stops; slot is where they came from.
    private GradientColors ColorsOf(JsonElement colors, (string Id, SlotRoute Route)? slot)
    {
        if (slot is { } from && _slotColors.TryGetValue(from, out GradientColors known))
        {
            return known;
        }

        float? stops = null;
        if (colors.ValueKind == JsonValueKind.Object && colors.TryGetProperty("k", out JsonElement inner) && inner.ValueKind == JsonValueKind.Object)
        {
            float count = Number(colors, "p", float.NaN);
            stops = float.IsNaN(count) ? null : count;
            colors = inner;
        }

        colors = Resolve(colors, out string? own);
        GradientColors made = new(stops, colors, own is null ? slot : (own, SlotRoute.Property));
        if (slot is { } key)
        {
            _slotColors[key] = made;
        }

        return made;
    }

    private ShapeItem Stroked(JsonElement item, ShapeItem paint)
    {
        List<Animatable> dashes = [];
        Animatable? offset = null;
        foreach (JsonElement dash in Items(item, "d").Take(64))
        {
            Animatable length = dash.TryGetProperty("v", out JsonElement v) ? ReadProperty(v, 0f) : new Animatable(0f);
            if (Text(dash, "n") == "o")
            {
                offset = length;
            }
            else
            {
                dashes.Add(length);
            }
        }

        // "ml2" is the animatable miter limit, over the fixed "ml".
        Animatable miter = item.TryGetProperty("ml2", out JsonElement ml2) ? ReadProperty(ml2, 4f) : new Animatable(Number(item, "ml", 4));
        return new ShapeItem
        {
            Kind = paint.Kind,
            Blend = paint.Blend,
            Color = paint.Color,
            Opacity = paint.Opacity,
            ColorStops = paint.ColorStops,
            Gradient = paint.Gradient,
            Radial = paint.Radial,
            Start = paint.Start,
            End = paint.End,
            HighlightLength = paint.HighlightLength,
            HighlightAngle = paint.HighlightAngle,
            Width = item.TryGetProperty("w", out JsonElement w) ? ReadProperty(w, 0f) : new Animatable(0f),
            Cap = Number(item, "lc", 2) switch { 1 => LineCap.Butt, 3 => LineCap.Square, _ => LineCap.Round },
            Join = Number(item, "lj", 2) switch { 1 => LineJoin.Miter, 3 => LineJoin.Bevel, _ => LineJoin.Round },
            MiterLimit = miter,
            Dashes = [.. dashes],
            DashOffset = offset,
        };
    }

    // A property object, or its slot's.
    private JsonElement Resolve(JsonElement property) => Resolve(property, out _);

    // The property's own value, or its slot's, whose name is then in slotId.
    private JsonElement Resolve(JsonElement property, out string? slotId)
    {
        slotId = null;
        if (property.ValueKind != JsonValueKind.Object)
        {
            return property;
        }

        // Most files have no slots, and then no property is searched for one.
        if (_slots.Count > 0 && Text(property, "sid") is string sid && _slots.TryGetValue(sid, out JsonElement slot))
        {
            _taken.Add(sid);
            slotId = sid;
            return slot;
        }

        if (property.TryGetProperty("x", out JsonElement expression) && expression.ValueKind == JsonValueKind.String && LoopOf(property) is null)
        {
            _report.Warn("Lottie.Expression", "Only loopIn and loopOut expressions are played; other properties keep their keyframes.");
        }

        return property;
    }

    private Loop? LoopOf(JsonElement property) => LoopOf(ScriptOf(property));

    private Loop? LoopOf(string? script) => script is null ? null : Loop.Parse(script, _rate, _layerIn, _layerOut);

    // The property's expression, where it is short enough to be a loop.
    private static string? ScriptOf(JsonElement property)
        => property.ValueKind == JsonValueKind.Object && property.TryGetProperty("x", out JsonElement x) && x.ValueKind == JsonValueKind.String && String(x) is string script
            && script.Length <= Loop.MaxLength
            ? script
            : null;

    // A shape only repeats its keyframes, so a loop that adds on is said to be left out.
    private Loop? PathLoop(string? script)
    {
        Loop? loop = LoopOf(script);
        if (loop is { Adds: true })
        {
            _report.Warn("Lottie.Expression", "A loop that adds on to its keyframes is not played so on a shape path.");
        }

        return loop;
    }

    /// <summary>Reads an animatable number or vector; a fixed one lacking components takes them from <paramref name="fallback"/>.</summary>
    private Animatable ReadProperty(JsonElement property, params float[] fallback)
    {
        property = Resolve(property, out string? slot);
        return Animated(property, slot is null ? null : (slot, SlotRoute.Property), fallback);
    }

    // The property's value, already resolved; slot says where it came from, and a slot's is read once.
    private Animatable Animated(JsonElement property, (string Id, SlotRoute Route)? slot, float[] fallback)
    {
        PropertyValue value;
        if (slot is not { } key)
        {
            value = ReadValues(property);
        }
        else if (!_slotValues.TryGetValue(key, out value))
        {
            _slotValues[key] = value = ReadValues(property);
        }

        if (value.Keys is Keyframe[] keys)
        {
            return new Animatable(keys) { Loop = LoopOf(value.Script) };
        }

        if (value.Numbers is not float[] numbers)
        {
            return new Animatable(fallback);
        }

        if (numbers.Length < fallback.Length)
        {
            float[] filled = [.. fallback];
            numbers.CopyTo(filled, 0);
            numbers = filled;
        }

        return new Animatable(numbers);
    }

    private static PropertyValue ReadValues(JsonElement property)
    {
        JsonElement k = property;
        if (property.ValueKind == JsonValueKind.Object && !property.TryGetProperty("k", out k))
        {
            return default;
        }

        if (k.ValueKind == JsonValueKind.Array && k.GetArrayLength() > 0 && k[0].ValueKind == JsonValueKind.Object)
        {
            return ReadKeyframes(k) is Keyframe[] keys ? new PropertyValue(keys, null, ScriptOf(property)) : default;
        }

        return new PropertyValue(null, Numbers(k), null);
    }

    private static Keyframe[]? ReadKeyframes(JsonElement k)
    {
        List<(Keyframe Key, float[]? Start, float[]? End, float[]? Out, float[]? In)> read = [];
        foreach (JsonElement item in k.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            Easing[] easing = [];
            if (item.TryGetProperty("o", out JsonElement o) && item.TryGetProperty("i", out JsonElement i) && o.ValueKind == JsonValueKind.Object && i.ValueKind == JsonValueKind.Object)
            {
                float[] ox = Handle(o, "x", 0), oy = Handle(o, "y", 0), ix = Handle(i, "x", 1), iy = Handle(i, "y", 1);
                easing = new Easing[Math.Min(16, Math.Max(Math.Max(ox.Length, oy.Length), Math.Max(ix.Length, iy.Length)))];
                for (int d = 0; d < easing.Length; d++)
                {
                    easing[d] = new Easing(ox[Math.Min(d, ox.Length - 1)], oy[Math.Min(d, oy.Length - 1)], ix[Math.Min(d, ix.Length - 1)], iy[Math.Min(d, iy.Length - 1)]);
                }
            }

            read.Add((
                new Keyframe { Time = Number(item, "t"), Hold = Flag(item, "h"), Easing = easing },
                item.TryGetProperty("s", out JsonElement s) ? Numbers(s) : null,
                item.TryGetProperty("e", out JsonElement e) ? Numbers(e) : null,
                item.TryGetProperty("to", out JsonElement to) ? Numbers(to) : null,
                item.TryGetProperty("ti", out JsonElement ti) ? Numbers(ti) : null));
        }

        // A keyframe without a value takes the one the keyframe before it moved to (the last one of old files).
        float[]? carried = null;
        int kept = 0;
        for (int n = 0; n < read.Count; n++)
        {
            float[]? start = read[n].Start ?? carried;
            if (start is null)
            {
                continue;
            }

            carried = read[n].End ?? start;
            read[kept++] = read[n] with { Start = start };
        }

        read.RemoveRange(kept, read.Count - kept);

        if (read.Count == 0)
        {
            return null;
        }

        var sorted = read.OrderBy(r => r.Key.Time).ToList();
        Keyframe[] keys = new Keyframe[sorted.Count];
        for (int n = 0; n < keys.Length; n++)
        {
            (Keyframe key, float[]? start, float[]? end, float[]? outTangent, float[]? inTangent) = sorted[n];
            key.Start = start!;
            key.End = end ?? (n + 1 < keys.Length ? sorted[n + 1].Start! : start!);
            if (n + 1 < keys.Length && key.Start.Length >= 2 && key.End.Length >= 2 && (Moves(outTangent) || Moves(inTangent)))
            {
                key.Spatial = new SpatialCurve(Point(key.Start), Point(outTangent), Point(inTangent), Point(key.End));
            }

            keys[n] = key;
        }

        return keys;

        static bool Moves(float[]? v) => v is { Length: >= 2 } && (v[0] != 0 || v[1] != 0);
        static Vector2 Point(float[]? v) => v is { Length: >= 2 } ? new Vector2(v[0], v[1]) : default;
    }

    private static float[] Handle(JsonElement handle, string axis, float fallback)
        => handle.TryGetProperty(axis, out JsonElement value) && Numbers(value) is { Length: > 0 } numbers ? numbers : [fallback];

    private AnimatablePath ReadPath(JsonElement property, bool? closed)
    {
        property = Resolve(property, out string? slot);
        if (slot is null)
        {
            return ReadPathValue(property, closed);
        }

        // A slot's path is read once; each layer still counts its own loop from where it starts.
        if (!_slotPaths.TryGetValue((slot, closed, _absoluteTangents), out (AnimatablePath Path, string? Script) shared))
        {
            AnimatablePath path = ReadPathValue(property, closed);
            _slotPaths[(slot, closed, _absoluteTangents)] = shared = (path, path.IsAnimated ? ScriptOf(property) : null);
        }

        return shared.Path.IsAnimated ? shared.Path.WithLoop(PathLoop(shared.Script)) : shared.Path;
    }

    private AnimatablePath ReadPathValue(JsonElement property, bool? closed)
    {
        if (property.ValueKind != JsonValueKind.Object || !property.TryGetProperty("k", out JsonElement k))
        {
            return new AnimatablePath(BezierShape.Empty);
        }

        if (k.ValueKind == JsonValueKind.Object)
        {
            return new AnimatablePath(Bezier(k, closed));
        }

        if (k.ValueKind != JsonValueKind.Array)
        {
            return new AnimatablePath(BezierShape.Empty);
        }

        List<(PathKeyframe Key, BezierShape? Start, BezierShape? End)> read = [];
        foreach (JsonElement item in k.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            Easing easing = Easing.Linear;
            if (item.TryGetProperty("o", out JsonElement o) && item.TryGetProperty("i", out JsonElement i) && o.ValueKind == JsonValueKind.Object && i.ValueKind == JsonValueKind.Object)
            {
                easing = new Easing(Handle(o, "x", 0)[0], Handle(o, "y", 0)[0], Handle(i, "x", 1)[0], Handle(i, "y", 1)[0]);
            }

            read.Add((
                new PathKeyframe { Time = Number(item, "t"), Hold = Flag(item, "h"), Easing = easing },
                item.TryGetProperty("s", out JsonElement s) ? Bezier(s, closed) : null,
                item.TryGetProperty("e", out JsonElement e) ? Bezier(e, closed) : null));
        }

        BezierShape? carried = null;
        int kept = 0;
        for (int n = 0; n < read.Count; n++)
        {
            BezierShape? start = read[n].Start ?? carried;
            if (start is null)
            {
                continue;
            }

            carried = read[n].End ?? start;
            read[kept++] = read[n] with { Start = start };
        }

        read.RemoveRange(kept, read.Count - kept);

        if (read.Count == 0)
        {
            return new AnimatablePath(BezierShape.Empty);
        }

        var sorted = read.OrderBy(r => r.Key.Time).ToList();
        PathKeyframe[] keys = new PathKeyframe[sorted.Count];
        for (int n = 0; n < keys.Length; n++)
        {
            (PathKeyframe key, BezierShape? start, BezierShape? end) = sorted[n];
            key.Start = start!;
            key.End = end ?? (n + 1 < keys.Length ? sorted[n + 1].Start! : start!);
            keys[n] = key;
        }

        return new AnimatablePath(keys) { Loop = PathLoop(ScriptOf(property)) };
    }

    // A Bézier object, or the array of one a keyframe holds.
    private BezierShape Bezier(JsonElement value, bool? closed)
    {
        if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0)
        {
            value = value[0];
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return BezierShape.Empty;
        }

        Vector2[] v = Points(value, "v"), i = Points(value, "i"), o = Points(value, "o");
        if (i.Length != v.Length)
        {
            Array.Resize(ref i, v.Length);
        }

        if (o.Length != v.Length)
        {
            Array.Resize(ref o, v.Length);
        }

        if (_absoluteTangents)
        {
            for (int k = 0; k < v.Length; k++)
            {
                i[k] -= v[k];
                o[k] -= v[k];
            }
        }

        return new BezierShape(v, i, o, value.TryGetProperty("c", out JsonElement c) ? c.ValueKind == JsonValueKind.True : closed ?? false);
    }

    private static Vector2[] Points(JsonElement bezier, string name)
    {
        if (!bezier.TryGetProperty(name, out JsonElement list) || list.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        Vector2[] points = new Vector2[list.GetArrayLength()];
        int n = 0;
        foreach (JsonElement point in list.EnumerateArray())
        {
            if (Numbers(point) is { Length: >= 2 } xy)
            {
                points[n] = new Vector2(xy[0], xy[1]);
            }

            n++;
        }

        return points;
    }

    private static float[]? Numbers(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number)
        {
            return [Clean(value, 0)];
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        float[] numbers = new float[value.GetArrayLength()];
        int n = 0;
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number)
            {
                return null;
            }

            numbers[n++] = Clean(item, 0);
        }

        return numbers;
    }

    // Numbers far out of any drawing's reach are pulled in, so arithmetic on them stays finite.
    private static float Clean(JsonElement number, float fallback)
        => number.TryGetDouble(out double value) && !double.IsNaN(value) ? (float)Math.Clamp(value, -Limit, Limit) : fallback;

    private static float Number(JsonElement item, string name, float fallback = 0)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out JsonElement value))
        {
            return fallback;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => Clean(value, fallback),
            JsonValueKind.True => 1,
            JsonValueKind.False => 0,
            _ => fallback,
        };
    }

    private static bool Flag(JsonElement item, string name) => Number(item, name) != 0;

    private static string? Text(JsonElement item, string name)
        => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? String(value) : null;

    // A string with half a surrogate pair or bytes that are not UTF-8 reads as none.
    private static string? String(JsonElement value)
    {
        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static IEnumerable<JsonElement> Items(JsonElement item, string name)
        => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object)
            : [];

    private static RgbaF32 HexColor(string? text)
    {
        if (text is { Length: >= 7 } && text[0] == '#' && int.TryParse(text.AsSpan(1, 6), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
        {
            return new RgbaF32(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);
        }

        return new RgbaF32(0, 0, 0, 1);
    }
}
