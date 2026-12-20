using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Egami.Formats.Extended.Tests.PaintNet;

/// <summary>A layer of a <see cref="PdnFile"/>.</summary>
internal sealed class PdnEntry
{
    public string Name { get; init; } = "Layer";

    public byte Opacity { get; init; } = 255;

    /// <summary>Gets the blend mode's number; older files name the blend operation instead.</summary>
    public int Mode { get; init; }

    public string? Operation { get; init; }

    /// <summary>Gets the pixels as the file stores them: blue, green, red, alpha.</summary>
    public required byte[] Pixels { get; init; }
}

/// <summary>Writes .pdn files as pypdn reads them, for tests.</summary>
internal sealed class PdnFile(int width, int height)
{
    public List<PdnEntry> Layers { get; } = [];

    public int ChunkSize { get; init; } = 1 << 18;

    public bool Compressed { get; init; } = true;

    /// <summary>Gets whether the chunks are written last first.</summary>
    public bool Reversed { get; init; }

    public byte[] Build()
    {
        byte[] xml = Encoding.UTF8.GetBytes($"<pdnImage width=\"{width}\" height=\"{height}\" layers=\"{Layers.Count}\"></pdnImage>");
        List<byte> file = [.. "PDN3"u8, (byte)xml.Length, (byte)(xml.Length >> 8), 0, .. xml, 0, 1, .. Document()];
        foreach (PdnEntry layer in Layers)
        {
            file.Add(Compressed ? (byte)0 : (byte)1);
            Big(file, ChunkSize);
            int count = (layer.Pixels.Length + ChunkSize - 1) / ChunkSize;
            for (int i = 0; i < count; i++)
            {
                int number = Reversed ? count - 1 - i : i;
                ReadOnlySpan<byte> part = layer.Pixels.AsSpan(number * ChunkSize, Math.Min(ChunkSize, layer.Pixels.Length - (number * ChunkSize)));
                byte[] stored = Compressed ? Gzip(part) : part.ToArray();
                Big(file, number);
                Big(file, stored.Length);
                file.AddRange(stored);
            }
        }

        return [.. file];
    }

    private static void Big(List<byte> file, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        file.AddRange(bytes);
    }

    private static byte[] Gzip(ReadOnlySpan<byte> data)
    {
        using MemoryStream output = new();
        using (GZipStream gzip = new(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return output.ToArray();
    }

    private byte[] Document()
    {
        NrbfWriter writer = new();
        int id = 100;

        // Members are all written as objects: each value is a record of its own.
        void Object(int of, string name, params string[] members)
        {
            writer.Byte(4).Int(of).Text(name).Int(members.Length).Text(members);
            writer.Byte([.. members.Select(_ => (byte)2)]);
        }

        void Int32(int value) => writer.Byte(8, 8).Int(value);
        void Int64(long value) => writer.Byte(8, 9).Int((int)value, (int)(value >> 32));
        void Boolean(bool value) => writer.Byte(8, 1, value ? (byte)1 : (byte)0);
        void Text(string value) => writer.Byte(6).Int(id++).Text(value);

        Object(1, "PaintDotNet.Document", "width", "height", "layers");
        Int32(width);
        Int32(height);
        Object(2, "PaintDotNet.LayerList", "ArrayList+_items", "ArrayList+_size");
        writer.Byte(16).Int(id++, Layers.Count);
        foreach (PdnEntry layer in Layers)
        {
            Object(id++, "PaintDotNet.BitmapLayer", "properties", "surface", "Layer+properties");
            Object(id++, "PaintDotNet.BitmapLayer+BitmapLayerProperties", "blendOp");
            Object(id++, "PaintDotNet.UserBlendOps+" + (layer.Operation ?? "Normal") + "BlendOp");
            Object(id++, "PaintDotNet.Surface", "width", "height", "stride", "scan0");
            Int32(width);
            Int32(height);
            Int32(width * 4);
            Object(id++, "PaintDotNet.MemoryBlock", "length64", "hasParent", "deferred");
            Int64(layer.Pixels.Length);
            Boolean(false);
            Boolean(true);
            string[] members = ["name", "visible", "opacity"];
            Object(id++, "PaintDotNet.Layer+LayerProperties", layer.Operation is null ? [.. members, "blendMode"] : members);
            Text(layer.Name);
            Boolean(true);
            writer.Byte(8, 2, layer.Opacity);
            if (layer.Operation is null)
            {
                Object(id++, "PaintDotNet.LayerBlendMode", "value__");
                Int32(layer.Mode);
            }
        }

        Int32(Layers.Count);
        return writer.End();
    }
}
