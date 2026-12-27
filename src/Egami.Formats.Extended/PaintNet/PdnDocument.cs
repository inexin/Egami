using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Xml;

using Egami.Formats.Layers;
using Egami.Operations;
using Egami.Pixels;

namespace Egami.Formats.Extended.PaintNet;

/// <summary>A layer's deferred pixel data: where each of its chunks lies in the file.</summary>
/// <param name="Compressed">Whether each chunk is a gzip stream.</param>
/// <param name="ChunkSize">The bytes each chunk but the last holds, decompressed.</param>
/// <param name="Chunks">Each chunk's place and stored length, in the order of the pixels.</param>
internal sealed record PdnBlock(bool Compressed, int ChunkSize, (int Offset, int Length)[] Chunks);

/// <summary>A layer of a .pdn file.</summary>
/// <param name="Name">The name.</param>
/// <param name="Opacity">The opacity, 0 to 255.</param>
/// <param name="IsVisible">Whether it is shown.</param>
/// <param name="ModeName">The blend mode as Paint.NET names it.</param>
/// <param name="BlendMode">Egami's mode of the same formula, if it has one.</param>
/// <param name="Compositing">How the layer composites, for a mode Egami has no <see cref="Operations.BlendMode"/> for.</param>
internal sealed record PdnLayer(string Name, byte Opacity, bool IsVisible, string ModeName, BlendMode? BlendMode, LayerCompositing? Compositing)
{
    /// <summary>Gets or sets the layer's pixel data, or <see langword="null"/> when it cannot be read.</summary>
    public PdnBlock? Block { get; set; }

    /// <summary>Gets or sets why the pixel data cannot be read.</summary>
    public string? Problem { get; set; }

    /// <summary>Returns the settings the flattener draws the layer with.</summary>
    public StackLayer Settings() => new(Name, Opacity / 255f, BlendMode, IsVisible, ModeName: ModeName, Compositing: Compositing);
}

/// <summary>
/// The structure of a .pdn file: the XML header, the serialized document, and the layers' pixels after it. The layout follows
/// pypdn's reader (MIT) and [MS-NRBF]; Paint.NET publishes no specification.
/// </summary>
internal sealed class PdnDocument
{
    private const int HeaderStart = 7;

    /// <summary>The blend modes by their number in the file, which newer versions store; older ones name a blend operation.</summary>
    private static readonly (string Name, BlendMode? Egami, LayerMode Own)[] Modes =
    [
        ("Normal", Operations.BlendMode.SourceOver, default),
        ("Multiply", Operations.BlendMode.Multiply, default),
        ("Additive", Operations.BlendMode.Add, default),
        ("ColorBurn", Operations.BlendMode.ColorBurn, default),
        ("ColorDodge", Operations.BlendMode.ColorDodge, default),
        ("Reflect", null, LayerMode.Reflect),
        ("Glow", null, LayerMode.Glow),
        ("Overlay", Operations.BlendMode.Overlay, default),
        ("Difference", Operations.BlendMode.Difference, default),
        ("Negation", null, LayerMode.Negation),
        ("Lighten", Operations.BlendMode.Lighten, default),
        ("Darken", Operations.BlendMode.Darken, default),
        ("Screen", Operations.BlendMode.Screen, default),
        ("Xor", null, LayerMode.Xor),
    ];

    private PdnDocument(int width, int height, List<PdnLayer> layers) => (Width, Height, Layers) = (width, height, layers);

    public int Width { get; }

    public int Height { get; }

    /// <summary>Gets the layers, bottom to top.</summary>
    public List<PdnLayer> Layers { get; }

    /// <summary>Returns the canvas size the XML header gives.</summary>
    public static (int Width, int Height, int? Layers) ReadSize(ReadOnlyMemory<byte> data, EgamiContext context)
    {
        (int width, int height, int? layers, _) = Header(data);
        context.Limits.CheckFrameSize(width, height);
        return (width, height, layers);
    }

    /// <summary>Reads the document and finds each layer's pixel data, without decompressing it.</summary>
    public static PdnDocument Read(ReadOnlyMemory<byte> data, EgamiContext context, bool lenient)
    {
        (int width, int height, _, int at) = Header(data);
        context.Limits.CheckFrameSize(width, height);
        ReadOnlySpan<byte> bytes = data.Span;
        if (bytes.Length - at < 2)
        {
            throw Corrupt(at, "the file ends after its header.");
        }

        if (bytes[at] != 0 || bytes[at + 1] != 1)
        {
            throw bytes[at] == 0x1F && bytes[at + 1] == 0x8B
                ? new UnsupportedFormatException("A Paint.NET file with compressed document data is not read.")
                : Corrupt(at, "the header is not followed by document data.");
        }

        at += 2;
        NrbfGraph graph = NrbfReader.Read(bytes[at..]);
        at += graph.End;

        NrbfObject root = Object(graph, graph.Root, "the document");
        if (Number(graph, root, "width") != width || Number(graph, root, "height") != height)
        {
            throw Corrupt(at, "the document and the header give different sizes.");
        }

        NrbfObject list = Object(graph, Member(graph, root, "layers"), "the layer list");
        long size = Number(graph, list, "ArrayList+_size");
        if (Member(graph, list, "ArrayList+_items") is not object?[] items || size < 0 || size > items.Length)
        {
            throw Corrupt(at, "the layer list is damaged.");
        }

        context.Limits.CheckFrameCount((int)size);
        List<PdnLayer> layers = [];
        long length = 4L * width * height;
        bool lost = false;
        for (int i = 0; i < size; i++)
        {
            NrbfObject record = Object(graph, items[i], "a layer");
            PdnLayer layer = Layer(graph, record);
            layers.Add(layer);
            NrbfObject surface = Object(graph, Member(graph, record, "surface"), "a layer's surface");
            NrbfObject block = Object(graph, Member(graph, surface, "scan0"), "a layer's memory");
            bool deferred = Member(graph, block, "deferred") is true && Member(graph, block, "hasParent") is false;
            if (!deferred)
            {
                layer.Problem = "Its pixels are not stored the way Egami reads.";
                continue;
            }

            if (lost)
            {
                layer.Problem = "Its pixels follow damaged data.";
                continue;
            }

            try
            {
                if (Number(graph, surface, "width") != width || Number(graph, surface, "height") != height
                    || Number(graph, surface, "stride") != 4L * width || Number(graph, block, "length64") != length)
                {
                    throw Corrupt(at, "a layer is not a 32-bit surface of the canvas's size.");
                }

                layer.Block = Block(bytes, ref at, length);
            }
            catch (CorruptDataException e) when (lenient)
            {
                // Where the next layer's data starts is unknown after this.
                layer.Problem = e.Message;
                lost = true;
            }
        }

        return new PdnDocument(width, height, layers);
    }

    /// <summary>Writes a layer's pixels into <paramref name="raster"/>, which has the canvas's size.</summary>
    public static void Decode(ReadOnlyMemory<byte> data, PdnBlock block, Raster<Rgba8> raster, CancellationToken cancellationToken = default)
    {
        if (!MemoryMarshal.TryGetArray(data, out ArraySegment<byte> array))
        {
            array = data.ToArray();
        }

        int stride = raster.Width * 4;
        long length = (long)stride * raster.Height;
        for (int i = 0; i < block.Chunks.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (int offset, int stored) = block.Chunks[i];
            long at = (long)i * block.ChunkSize;
            int expected = (int)Math.Min(block.ChunkSize, length - at);
            if (!block.Compressed && stored != expected)
            {
                throw Corrupt(offset, "a chunk has the wrong length.");
            }

            using MemoryStream source = new(array.Array!, array.Offset + offset, stored, writable: false);
            using Stream chunk = block.Compressed ? new GZipStream(source, CompressionMode.Decompress) : source;
            try
            {
                // A chunk is a run of bytes, so it may start and end inside a row.
                for (int done = 0; done < expected;)
                {
                    int y = (int)((at + done) / stride), x = (int)((at + done) % stride);
                    Span<byte> row = MemoryMarshal.AsBytes(raster.Row(y))[x..];
                    row = row[..Math.Min(row.Length, expected - done)];
                    chunk.ReadExactly(row);
                    done += row.Length;
                }
            }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
            {
                throw new CorruptDataException(NrbfReader.Format, offset, "a chunk of pixels cannot be decompressed.", e);
            }
        }

        // The file stores blue, green, red, alpha.
        for (int y = 0; y < raster.Height; y++)
        {
            foreach (ref Rgba8 pixel in raster.Row(y))
            {
                pixel = new Rgba8(pixel.B, pixel.G, pixel.R, pixel.A);
            }
        }
    }

    /// <summary>Reads the XML header and returns the canvas size and where the header ends.</summary>
    private static (int Width, int Height, int? Layers, int End) Header(ReadOnlyMemory<byte> data)
    {
        ReadOnlySpan<byte> bytes = data.Span;
        if (bytes.Length < HeaderStart || !PdnFormat.Matches(bytes))
        {
            throw Corrupt(0, "it is not a .pdn file.");
        }

        int length = bytes[4] | (bytes[5] << 8) | (bytes[6] << 16);
        if (length > bytes.Length - HeaderStart)
        {
            throw Corrupt(4, "the file ends inside its header.");
        }

        try
        {
            using MemoryStream xml = new(data.Slice(HeaderStart, length).ToArray(), writable: false);
            using XmlReader reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            if (reader.MoveToContent() != XmlNodeType.Element || reader.Name != "pdnImage"
                || !int.TryParse(reader.GetAttribute("width"), NumberStyles.None, CultureInfo.InvariantCulture, out int width) || width <= 0
                || !int.TryParse(reader.GetAttribute("height"), NumberStyles.None, CultureInfo.InvariantCulture, out int height) || height <= 0)
            {
                throw Corrupt(HeaderStart, "the header does not give the image's size.");
            }

            int? layers = int.TryParse(reader.GetAttribute("layers"), NumberStyles.None, CultureInfo.InvariantCulture, out int count) ? count : null;
            return (width, height, layers, HeaderStart + length);
        }
        catch (XmlException e)
        {
            throw new CorruptDataException(NrbfReader.Format, HeaderStart, "the XML header cannot be read.", e);
        }
    }

    private static PdnLayer Layer(NrbfGraph graph, NrbfObject record)
    {
        NrbfObject properties = Object(graph, Member(graph, record, "Layer+properties"), "a layer's properties");
        string name = Member(graph, properties, "name") as string ?? "";
        long opacity = Number(graph, properties, "opacity");
        bool visible = Member(graph, properties, "visible") is not false;

        // Newer files store the mode's number; older ones only the class that blends, such as ...UserBlendOps+GlowBlendOp.
        int mode = -1;
        string modeName = "Normal";
        if (properties.MemberNames.Contains("blendMode"))
        {
            long number = Number(graph, Object(graph, Member(graph, properties, "blendMode"), "a blend mode"), "value__");
            mode = number is >= 0 and < int.MaxValue && number < Modes.Length ? (int)number : -1;
            modeName = mode < 0 ? string.Create(CultureInfo.InvariantCulture, $"mode {number}") : Modes[mode].Name;
        }
        else
        {
            NrbfObject layerProperties = Object(graph, Member(graph, record, "properties"), "a layer's blend operation");
            string operation = Object(graph, Member(graph, layerProperties, "blendOp"), "a layer's blend operation").ClassName;
            operation = operation[(operation.LastIndexOf('+') + 1)..];
            modeName = operation.EndsWith("BlendOp", StringComparison.Ordinal) ? operation[..^7] : operation;
            mode = Array.FindIndex(Modes, m => m.Name == modeName);
        }

        BlendMode? egami = mode < 0 ? null : Modes[mode].Egami;
        LayerCompositing? compositing = mode >= 0 && egami is null
            ? new LayerCompositing(Modes[mode].Own, CompositeMode.Union, BlendSpace.Stored, BlendSpace.Stored)
            : null;
        return new PdnLayer(name, (byte)Math.Clamp(opacity, 0, 255), visible, modeName, egami, compositing);
    }

    /// <summary>Reads where a layer's chunks lie: a format byte, the chunk size, then each chunk's number, length and data.</summary>
    private static PdnBlock Block(ReadOnlySpan<byte> data, ref int at, long length)
    {
        if (data.Length - at < 5)
        {
            throw Corrupt(at, "the file ends before a layer's pixels.");
        }

        byte version = data[at];
        uint chunkSize = BinaryPrimitives.ReadUInt32BigEndian(data[(at + 1)..]);
        if (version > 1 || chunkSize is 0 or > int.MaxValue)
        {
            throw Corrupt(at, "a layer's pixels are stored in an unknown way.");
        }

        at += 5;
        long count = (length + chunkSize - 1) / chunkSize;
        if (count > (data.Length - at) / 8)
        {
            throw Corrupt(at, "the file ends inside a layer's pixels.");
        }

        (int Offset, int Length)[] chunks = new (int, int)[count];
        for (int i = 0; i < count; i++)
        {
            if (data.Length - at < 8)
            {
                throw Corrupt(at, "the file ends inside a layer's pixels.");
            }

            uint number = BinaryPrimitives.ReadUInt32BigEndian(data[at..]);
            uint stored = BinaryPrimitives.ReadUInt32BigEndian(data[(at + 4)..]);
            at += 8;

            // Chunks may come in any order. A chunk of no length would look like one not yet seen.
            if (number >= count || chunks[number].Offset != 0 || stored == 0 || stored > data.Length - at)
            {
                throw Corrupt(at - 8, "a layer's chunk is damaged.");
            }

            chunks[number] = (at, (int)stored);
            at += (int)stored;
        }

        return new PdnBlock(version == 0, (int)chunkSize, chunks);
    }

    private static object? Member(NrbfGraph graph, NrbfObject value, string name)
    {
        int index = Array.IndexOf(value.MemberNames, name);
        return index >= 0 ? graph.Resolve(value.Values[index]) : throw Corrupt(-1, $"{value.ClassName} has no {name}.");
    }

    private static NrbfObject Object(NrbfGraph graph, object? value, string what) =>
        graph.Resolve(value) as NrbfObject ?? throw Corrupt(-1, $"{what} is missing.");

    private static long Number(NrbfGraph graph, NrbfObject value, string name) => Member(graph, value, name) switch
    {
        byte number => number,
        int number => number,
        long number => number,
        _ => throw Corrupt(-1, $"{value.ClassName}'s {name} is not a whole number."),
    };

    private static CorruptDataException Corrupt(long offset, string problem) => new(NrbfReader.Format, offset, problem);
}
