using System.Globalization;
using System.Xml;

namespace Egami.Formats.Extended.Krita;

/// <summary>How a layer's channels are stored.</summary>
internal enum KritaDepth
{
    U8,
    U16,
    F16,
    F32,
}

/// <summary>The color model and depth a <c>colorspacename</c> names. <see cref="IsSupported"/> is false for CMYK, Lab, XYZ and YCbCr.</summary>
internal readonly record struct KritaColorSpace(bool IsSupported, bool IsGray, KritaDepth Depth)
{
    public static KritaColorSpace Parse(string name)
    {
        bool gray = name.StartsWith("GRAY", StringComparison.Ordinal);
        KritaDepth depth = name.Contains("F32", StringComparison.Ordinal) ? KritaDepth.F32
            : name.Contains("F16", StringComparison.Ordinal) ? KritaDepth.F16
            : name.Contains("16", StringComparison.Ordinal) ? KritaDepth.U16
            : KritaDepth.U8;
        return new KritaColorSpace(gray || name.StartsWith("RGB", StringComparison.Ordinal), gray, depth);
    }

    /// <summary>Gets the bytes of a stored channel.</summary>
    public int ChannelBytes => Depth switch { KritaDepth.U8 => 1, KritaDepth.F32 => 4, _ => 2 };

    /// <summary>Gets the bytes of a stored pixel, alpha included.</summary>
    public int PixelSize => ChannelBytes * (IsGray ? 2 : 4);

    /// <summary>Gets the bits a channel a flattening of this gives.</summary>
    public int OutputDepth => Depth switch { KritaDepth.U8 => 8, KritaDepth.U16 => 16, _ => 32 };
}

/// <summary>A <c>layer</c> or <c>mask</c> element of <c>maindoc.xml</c>.</summary>
internal sealed class KritaNode
{
    public string Type { get; init; } = "paintlayer";

    public string Name { get; init; } = "";

    public string FileName { get; init; } = "";

    public string CompositeOp { get; init; } = "normal";

    public string ColorSpace { get; init; } = "";

    public float Opacity { get; init; } = 1;

    public bool IsVisible { get; init; } = true;

    public int X { get; init; }

    public int Y { get; init; }

    public bool IsPassThrough { get; init; }

    public bool InheritsAlpha { get; init; }

    public string FilterName { get; init; } = "";

    public string FilterVersion { get; init; } = "";

    public string Keyframes { get; init; } = "";

    /// <summary>Gets a group's layers, top first.</summary>
    public List<KritaNode> Children { get; } = [];

    public List<KritaNode> Masks { get; } = [];
}

/// <summary><c>maindoc.xml</c>: the image and its layer tree.</summary>
internal sealed class KritaDocument
{
    private const int MaxDepth = 64, MaxNodes = 10_000, MaxCoordinate = 1 << 24;

    public string Name { get; private set; } = "";

    public int Width { get; private set; }

    public int Height { get; private set; }

    public string ColorSpaceName { get; private set; } = "RGBA";

    public KritaColorSpace ColorSpace => KritaColorSpace.Parse(ColorSpaceName);

    /// <summary>Gets the pixels per inch, or 0 when the file names none.</summary>
    public double XResolution { get; private set; }

    public double YResolution { get; private set; }

    /// <summary>Gets the top level's layers, top first.</summary>
    public List<KritaNode> Layers { get; } = [];

    /// <summary>Gets the deepest nesting of groups.</summary>
    public int Depth { get; private set; }

    public static XmlReaderSettings XmlSettings => new()
    {
        // Krita writes a DOCTYPE; it is never fetched or expanded.
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true,
    };

    public static KritaDocument Parse(byte[] xml, EgamiContext context)
    {
        KritaDocument document = new();
        try
        {
            using XmlReader reader = XmlReader.Create(new MemoryStream(xml, writable: false), XmlSettings);
            document.Read(reader, context);
        }
        catch (XmlException e)
        {
            throw Corrupt($"maindoc.xml is not well-formed XML. {e.Message}");
        }

        return document;
    }

    public static CorruptDataException Corrupt(string message) => new("Krita", -1, message);

    private void Read(XmlReader reader, EgamiContext context)
    {
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "DOC")
        {
            throw Corrupt("maindoc.xml does not start with a DOC element.");
        }

        // The layers open at the reader, outermost first, each with its element's depth. No recursion.
        List<(KritaNode Node, int Depth)> open = [];
        bool image = false;
        int count = 0;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }

            while (open.Count > 0 && open[^1].Depth >= reader.Depth)
            {
                open.RemoveAt(open.Count - 1);
            }

            switch (reader.LocalName)
            {
                case "IMAGE" when !image:
                    image = true;
                    Name = reader.GetAttribute("name") ?? "";
                    Width = Size(reader, "width");
                    Height = Size(reader, "height");
                    context.Limits.CheckFrameSize(Width, Height);
                    ColorSpaceName = reader.GetAttribute("colorspacename") ?? "RGBA";
                    XResolution = Number(reader, "x-res");
                    YResolution = Number(reader, "y-res");
                    break;
                case "layer" or "mask" when image:
                    if (++count > MaxNodes)
                    {
                        throw Corrupt($"maindoc.xml has more than {MaxNodes} layers and masks.");
                    }

                    KritaNode node = Node(reader);
                    if (reader.LocalName == "mask")
                    {
                        if (open.Count > 0)
                        {
                            open[^1].Node.Masks.Add(node);
                        }

                        break;
                    }

                    (open.Count > 0 ? open[^1].Node.Children : Layers).Add(node);
                    if (!reader.IsEmptyElement)
                    {
                        open.Add((node, reader.Depth));
                        if (open.Count > MaxDepth)
                        {
                            throw Corrupt($"maindoc.xml nests layers more than {MaxDepth} deep.");
                        }

                        Depth = Math.Max(Depth, open.Count);
                    }

                    break;
            }
        }

        if (!image)
        {
            throw Corrupt("maindoc.xml has no IMAGE element.");
        }
    }

    private static KritaNode Node(XmlReader reader)
    {
        // Krita 2 named the node type "layertype".
        string type = reader.GetAttribute("nodetype") ?? reader.GetAttribute("layertype") ?? "paintlayer";
        string flags = reader.GetAttribute("channelflags") ?? "";
        return new KritaNode
        {
            Type = type,
            Name = reader.GetAttribute("name") ?? "",
            FileName = reader.GetAttribute("filename") ?? "",
            CompositeOp = reader.GetAttribute("compositeop") ?? "normal",
            ColorSpace = reader.GetAttribute("colorspacename") ?? "",
            Opacity = int.TryParse(reader.GetAttribute("opacity"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int opacity) ? Math.Clamp(opacity, 0, 255) / 255f : 1,
            IsVisible = reader.GetAttribute("visible") != "0",
            X = Coordinate(reader, "x"),
            Y = Coordinate(reader, "y"),
            IsPassThrough = reader.GetAttribute("passthrough") == "1",
            // One flag a channel, alpha last: a layer that does not write alpha inherits it from below.
            InheritsAlpha = flags.Length > 1 && flags[^1] == '0',
            FilterName = reader.GetAttribute("filtername") ?? reader.GetAttribute("generatorname") ?? "",
            FilterVersion = reader.GetAttribute("filterversion") ?? "",
            Keyframes = reader.GetAttribute("keyframes") ?? "",
        };
    }

    public static int Coordinate(XmlReader reader, string name) =>
        int.TryParse(reader.GetAttribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? Math.Clamp(value, -MaxCoordinate, MaxCoordinate) : 0;

    private static int Size(XmlReader reader, string name) =>
        int.TryParse(reader.GetAttribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value > 0
            ? value
            : throw Corrupt($"the image has no {name}.");

    private static double Number(XmlReader reader, string name) =>
        double.TryParse(reader.GetAttribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && value is > 0 and < 1e6 ? value : 0;
}
