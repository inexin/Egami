using System.Globalization;
using System.Xml;

using Egami.Formats.Extended.Krita;
using Egami.Formats.Extended.Layers;
using Egami.Operations;

namespace Egami.Formats.Extended.OpenRaster;

/// <summary>A layer or stack of <c>stack.xml</c>, its children in the file's order, top first.</summary>
internal sealed class OraElement
{
    public required LayeredLayerKind Kind { get; init; }

    public string Name { get; init; } = "";

    public string? Source { get; init; }

    public int X { get; init; }

    public int Y { get; init; }

    public float Opacity { get; init; } = 1;

    public bool IsVisible { get; init; } = true;

    public string CompositeOp { get; init; } = "svg:src-over";

    public bool IsPassThrough { get; init; }

    public List<OraElement> Children { get; } = [];
}

/// <summary>
/// <c>stack.xml</c> (OpenRaster layer stack specification 0.0.6): the canvas size, the resolution and the root stack's contents.
/// </summary>
internal sealed class OraStack
{
    /// <summary>The most stacks within stacks, and the most layers and stacks in all.</summary>
    private const int MaxDepth = 64, MaxElements = 10_000;

    public int Width { get; private set; }

    public int Height { get; private set; }

    /// <summary>Gets the pixels per inch, 72 when the file names none.</summary>
    public double XResolution { get; private set; } = 72;

    public double YResolution { get; private set; } = 72;

    /// <summary>Gets the root stack's contents, top first.</summary>
    public List<OraElement> Layers { get; } = [];

    /// <summary>Gets the elements left out because they are not part of the baseline specification.</summary>
    public List<string> Skipped { get; } = [];

    /// <summary>Gets the deepest nesting of stacks below the root.</summary>
    public int Depth { get; private set; }

    public static OraStack Parse(byte[] xml, EgamiContext context)
    {
        OraStack stack = new();
        XmlReaderSettings settings = new()
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
        };
        try
        {
            using XmlReader reader = XmlReader.Create(new MemoryStream(xml, writable: false), settings);
            stack.Read(reader, context);
        }
        catch (XmlException e)
        {
            throw new CorruptDataException("OpenRaster", -1, $"stack.xml is not well-formed XML. {e.Message}");
        }

        return stack;
    }

    private void Read(XmlReader reader, EgamiContext context)
    {
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "image")
        {
            throw new CorruptDataException("OpenRaster", -1, $"stack.xml does not start with an image element.");
        }

        Width = Size(reader, "w");
        Height = Size(reader, "h");
        context.Limits.CheckFrameSize(Width, Height);
        XResolution = Resolution(reader, "xres");
        YResolution = Resolution(reader, "yres");

        // The stacks open at the reader, the root first. Elements are read without recursion, so depth cannot overflow.
        List<List<OraElement>> open = [];
        int count = 0;
        bool root = false;
        bool more = reader.Read();
        while (more)
        {
            if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (open.Count > 0 && reader.LocalName == "stack")
                {
                    open.RemoveAt(open.Count - 1);
                }

                more = reader.Read();
                continue;
            }

            if (reader.NodeType != XmlNodeType.Element)
            {
                more = reader.Read();
                continue;
            }

            string name = reader.LocalName;
            if (open.Count == 0)
            {
                if (name != "stack" || root)
                {
                    Skipped.Add(name);
                    reader.Skip();
                    more = !reader.EOF;
                    continue;
                }

                root = true;
                if (!reader.IsEmptyElement)
                {
                    open.Add(Layers);
                }

                more = reader.Read();
                continue;
            }

            if (name is not ("stack" or "layer" or "text" or "filter"))
            {
                Skipped.Add(name);
                reader.Skip();
                more = !reader.EOF;
                continue;
            }

            if (++count > MaxElements)
            {
                throw new LimitExceededException(nameof(SafetyLimits.MaxFrames), MaxElements, count);
            }

            context.Limits.CheckFrameCount(count);
            OraElement element = Element(reader, name);
            open[^1].Add(element);
            if (name == "stack")
            {
                if (!reader.IsEmptyElement)
                {
                    if (open.Count > MaxDepth)
                    {
                        throw new CorruptDataException("OpenRaster", -1, $"stacks are nested more than {MaxDepth} deep.");
                    }

                    open.Add(element.Children);
                    Depth = Math.Max(Depth, open.Count - 1);
                }

                more = reader.Read();
            }
            else
            {
                // A layer's own children are not part of the baseline.
                reader.Skip();
                more = !reader.EOF;
            }
        }

        if (!root)
        {
            throw new CorruptDataException("OpenRaster", -1, $"stack.xml has no root stack.");
        }
    }

    private static OraElement Element(XmlReader reader, string name)
    {
        string? source = reader.GetAttribute("src");
        LayeredLayerKind kind = name switch
        {
            "stack" => LayeredLayerKind.Group,
            "text" => LayeredLayerKind.Text,
            "filter" => LayeredLayerKind.Filter,
            _ => source is not null && source.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? LayeredLayerKind.Vector : LayeredLayerKind.Layer,
        };
        bool opacityRead = float.TryParse(reader.GetAttribute("opacity"), NumberStyles.Float, CultureInfo.InvariantCulture, out float opacity);
        return new OraElement
        {
            Kind = kind,
            Name = reader.GetAttribute("name") ?? "",
            Source = source,
            X = name == "stack" ? 0 : Offset(reader, "x"),
            Y = name == "stack" ? 0 : Offset(reader, "y"),
            Opacity = opacityRead && !float.IsNaN(opacity) ? Math.Clamp(opacity, 0, 1) : 1,
            IsVisible = reader.GetAttribute("visibility") != "hidden",
            CompositeOp = reader.GetAttribute("composite-op") ?? "svg:src-over",
            IsPassThrough = name == "stack" && reader.GetAttribute("isolation") == "auto",
        };
    }

    /// <summary>Returns the blend mode or Porter-Duff operator of a <c>composite-op</c>, or <see langword="null"/> when it is unknown.</summary>
    public static BlendMode? ModeOf(string compositeOp) => compositeOp switch
    {
        "svg:src-over" => BlendMode.SourceOver,
        "svg:multiply" => BlendMode.Multiply,
        "svg:screen" => BlendMode.Screen,
        "svg:overlay" => BlendMode.Overlay,
        "svg:darken" => BlendMode.Darken,
        "svg:lighten" => BlendMode.Lighten,
        "svg:color-dodge" => BlendMode.ColorDodge,
        "svg:color-burn" => BlendMode.ColorBurn,
        "svg:hard-light" => BlendMode.HardLight,
        "svg:soft-light" => BlendMode.SoftLight,
        "svg:difference" => BlendMode.Difference,
        "svg:exclusion" => BlendMode.Exclusion,
        "svg:hue" => BlendMode.Hue,
        "svg:saturation" => BlendMode.Saturation,
        "svg:color" => BlendMode.Color,
        "svg:luminosity" => BlendMode.Luminosity,
        "svg:plus" or "svg:plus-lighter" => BlendMode.Plus,
        "svg:dst-in" => BlendMode.DestinationIn,
        "svg:dst-out" => BlendMode.DestinationOut,
        "svg:src-atop" => BlendMode.SourceAtop,
        "svg:dst-atop" => BlendMode.DestinationAtop,
        _ => Krita(compositeOp).Mode,
    };

    /// <summary>Returns the formula of one of Krita's own modes that Egami has no <see cref="BlendMode"/> for, else <see langword="null"/>.</summary>
    public static Func<float, float, float>? FormulaOf(string compositeOp) => Krita(compositeOp).Formula;

    /// <summary>Returns whether a mode is one of Krita's that weighs colors as video does.</summary>
    public static bool UsesVideoLuma(string compositeOp) =>
        compositeOp.StartsWith("krita:", StringComparison.Ordinal) && KritaModes.UsesVideoLuma(compositeOp["krita:".Length..]);

    // Krita writes the modes SVG has no name for as "krita:" and its own name.
    private static (BlendMode? Mode, Func<float, float, float>? Formula) Krita(string compositeOp) =>
        compositeOp.StartsWith("krita:", StringComparison.Ordinal) ? KritaModes.Of(compositeOp["krita:".Length..]) : default;

    private static int Size(XmlReader reader, string name) =>
        int.TryParse(reader.GetAttribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value > 0
            ? value
            : throw new CorruptDataException("OpenRaster", -1, $"the image's {name} is not a positive integer.");

    private static double Resolution(XmlReader reader, string name) =>
        int.TryParse(reader.GetAttribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value > 0 ? value : 72;

    private static int Offset(XmlReader reader, string name) =>
        long.TryParse(reader.GetAttribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value)
            ? (int)Math.Clamp(value, -(1 << 30), 1 << 30)
            : 0;
}
