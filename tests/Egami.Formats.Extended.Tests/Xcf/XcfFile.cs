using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Egami.Formats.Extended.Tests.Xcf;

/// <summary>A layer, group or floating selection to write; pixels are big-endian values, row by row.</summary>
internal sealed class XcfEntry
{
    public string Name { get; set; } = "layer";

    public int Width { get; set; }

    public int Height { get; set; }

    public int Type { get; set; } = 1;

    public byte[]? Pixels { get; set; }

    public int X { get; set; }

    public int Y { get; set; }

    public float Opacity { get; set; } = 1;

    public int Mode { get; set; } = 28;

    public bool Visible { get; set; } = true;

    public bool Group { get; set; }

    public int[]? Path { get; set; }

    public int? CompositeMode { get; set; }

    public int? CompositeSpace { get; set; }

    public int? BlendSpace { get; set; }

    public byte[]? Mask { get; set; }

    public bool ApplyMask { get; set; } = true;

    public bool Floating { get; set; }

    public List<(uint Type, byte[] Payload)> Properties { get; } = [];

    public List<XcfEffect> Effects { get; } = [];
}

/// <summary>A non-destructive filter to write.</summary>
internal sealed record XcfEffect(string Name, string Operation, bool Visible = true, params (string Key, uint Type, byte[] Value)[] Arguments)
{
    public float Opacity { get; init; } = 0.5f;

    /// <summary>The mode the filter blends by; GIMP's "replace" is 62.</summary>
    public uint? Mode { get; init; }

    /// <summary>The filter's selection over the image, a value a pixel as the file stores it.</summary>
    public (int Width, int Height, byte[] Values)? Selection { get; init; }
}

/// <summary>
/// Writes XCF files for tests, straight from the XCF specification (header, property lists, layers, channels, hierarchies,
/// levels and tiles), independently of the reader.
/// </summary>
internal sealed class XcfFile(int width, int height)
{
    public int Version { get; set; } = 11;

    public int BaseType { get; set; }

    public int Precision { get; set; } = 150;

    public byte Compression { get; set; } = 1;

    public byte[] ColorMap { get; set; } = [];

    /// <summary>The layers, top to bottom, as the file lists them.</summary>
    public List<XcfEntry> Layers { get; } = [];

    public List<(uint Type, byte[] Payload)> Properties { get; } = [];

    /// <summary>Whether to list one channel that is no layer's mask.</summary>
    public bool Channel { get; set; }

    /// <summary>How many more times the layer table lists the first layer.</summary>
    public int Repeats { get; set; }

    /// <summary>Gets the bytes of one channel value.</summary>
    public int ValueBytes => Version < 4 ? 1 : Version == 4 ? (Precision == 0 ? 1 : Precision is 1 or 3 ? 2 : 4)
        : Precision < 200 ? 1 : Precision < 300 ? 2 : Precision < 400 ? 4
        : Version < 7 ? (Precision < 500 ? 2 : 4) : Precision < 600 ? 2 : Precision < 700 ? 4 : 8;

    public byte[] Build()
    {
        MemoryStream file = new();
        file.Write("gimp xcf "u8);
        file.Write(Encoding.ASCII.GetBytes(Version == 0 ? "file" : $"v{Version:000}"));
        file.WriteByte(0);
        U32(file, (uint)width);
        U32(file, (uint)height);
        U32(file, (uint)BaseType);
        if (Version >= 4)
        {
            U32(file, (uint)Precision);
        }

        Property(file, 17, [Compression]);
        if (BaseType == 2)
        {
            Property(file, 1, [.. Be((uint)(ColorMap.Length / 3)), .. ColorMap]);
        }

        foreach ((uint type, byte[] payload) in Properties)
        {
            Property(file, type, payload);
        }

        Property(file, 0, []);

        long layerTable = file.Position;
        for (int i = 0; i <= Layers.Count + Repeats; i++)
        {
            Pointer(file, 0);
        }

        long channelTable = file.Position;
        Pointer(file, 0);
        if (Channel)
        {
            Pointer(file, 0);
        }

        List<long> offsets = [];
        foreach (XcfEntry entry in Layers)
        {
            offsets.Add(Layer(file, entry));
        }

        if (Channel)
        {
            long channel = Mask(file, new XcfEntry { Width = width, Height = height, Mask = new byte[width * height * ValueBytes] });
            Patch(file, channelTable, channel);
        }

        for (int i = 0; i < offsets.Count; i++)
        {
            Patch(file, layerTable + (i * PointerSize), offsets[i]);
        }

        for (int i = 0; i < Repeats; i++)
        {
            Patch(file, layerTable + ((offsets.Count + i) * PointerSize), offsets[0]);
        }

        return file.ToArray();
    }

    public static byte[] Be(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    public static byte[] Be(float value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteSingleBigEndian(bytes, value);
        return bytes;
    }

    public static byte[] Text(string value)
    {
        if (value.Length == 0)
        {
            return Be(0u);
        }

        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        return [.. Be((uint)utf8.Length + 1), .. utf8, 0];
    }

    public static byte[] Parasite(string name, byte[] data) => [.. Text(name), .. Be(0u), .. Be((uint)data.Length), .. data];

    private int PointerSize => Version >= 11 ? 8 : 4;

    private static void U32(Stream file, uint value) => file.Write(Be(value));

    private static void Property(Stream file, uint type, byte[] payload)
    {
        U32(file, type);
        U32(file, (uint)payload.Length);
        file.Write(payload);
    }

    private void Pointer(Stream file, long value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        file.Write(bytes[(8 - PointerSize)..]);
    }

    private void Patch(MemoryStream file, long at, long value)
    {
        long end = file.Position;
        file.Position = at;
        Pointer(file, value);
        file.Position = end;
    }

    private long Layer(MemoryStream file, XcfEntry entry)
    {
        long start = file.Position;
        U32(file, (uint)entry.Width);
        U32(file, (uint)entry.Height);
        U32(file, (uint)entry.Type);
        file.Write(Text(entry.Name));
        if (entry.Floating)
        {
            U32(file, 5);
            U32(file, (uint)PointerSize);
            Pointer(file, 1);
        }

        Property(file, 8, Be(entry.Visible ? 1u : 0u));
        Property(file, 33, Be(entry.Opacity));
        Property(file, 7, Be((uint)entry.Mode));
        Property(file, 15, [.. Be((uint)entry.X), .. Be((uint)entry.Y)]);
        if (entry.Mask is not null)
        {
            Property(file, 11, Be(entry.ApplyMask ? 1u : 0u));
        }

        if (entry.Group)
        {
            Property(file, 29, []);
        }

        if (entry.Path is not null)
        {
            Property(file, 30, [.. entry.Path.SelectMany(i => Be((uint)i))]);
        }

        if (entry.CompositeMode is int composite)
        {
            Property(file, 35, Be((uint)composite));
        }

        if (entry.CompositeSpace is int compositeSpace)
        {
            Property(file, 36, Be((uint)compositeSpace));
        }

        if (entry.BlendSpace is int blendSpace)
        {
            Property(file, 37, Be((uint)blendSpace));
        }

        foreach ((uint type, byte[] payload) in entry.Properties)
        {
            Property(file, type, payload);
        }

        Property(file, 0, []);

        long pointers = file.Position;
        Pointer(file, 0);
        Pointer(file, 0);
        long effects = file.Position;
        if (Version >= 20)
        {
            for (int i = 0; i <= entry.Effects.Count; i++)
            {
                Pointer(file, 0);
            }
        }

        // A group's pixels are a rendering of its children, which readers may ignore; write zeros.
        int channels = entry.Type switch { 0 => 3, 1 => 4, 2 => 1, 3 => 2, 4 => 1, _ => 2 };
        int stored = channels * (entry.Type >= 4 ? 1 : ValueBytes);
        Patch(file, pointers, Hierarchy(file, entry.Width, entry.Height, stored, entry.Pixels ?? new byte[entry.Width * entry.Height * stored]));
        if (entry.Mask is not null)
        {
            Patch(file, pointers + PointerSize, Mask(file, entry));
        }

        for (int i = 0; i < entry.Effects.Count; i++)
        {
            Patch(file, effects + (i * PointerSize), Effect(file, entry.Effects[i]));
        }

        return start;
    }

    private long Effect(MemoryStream file, XcfEffect effect)
    {
        long start = file.Position;
        file.Write(Text(effect.Name));
        file.Write(Text("gimp-gegl"));
        file.Write(Text(effect.Operation));
        if (Version >= 22)
        {
            file.Write(Text("1.0"));
        }

        Property(file, 8, Be(effect.Visible ? 1u : 0u));
        Property(file, 33, Be(effect.Opacity));
        if (effect.Mode is uint mode)
        {
            Property(file, 7, Be(mode));
        }

        foreach ((string key, uint type, byte[] value) in effect.Arguments)
        {
            Property(file, 45, [.. Text(key), .. Be(type), .. value]);
        }

        Property(file, 0, []);
        long selection = file.Position;
        Pointer(file, 0);
        if (effect.Selection is (int width, int height, byte[] values))
        {
            Patch(file, selection, Mask(file, new XcfEntry { Width = width, Height = height, Mask = values }));
        }

        return start;
    }

    private long Mask(MemoryStream file, XcfEntry entry)
    {
        long start = file.Position;
        U32(file, (uint)entry.Width);
        U32(file, (uint)entry.Height);
        file.Write(Text("mask"));
        Property(file, 8, Be(1u));
        Property(file, 0, []);
        long pointer = file.Position;
        Pointer(file, 0);
        Patch(file, pointer, Hierarchy(file, entry.Width, entry.Height, ValueBytes, entry.Mask!));
        return start;
    }

    private long Hierarchy(MemoryStream file, int w, int h, int stored, byte[] pixels)
    {
        // Before version 12 the values are in the writing machine's byte order: little-endian here.
        if (Version <= 11 && ValueBytes > 1)
        {
            pixels = [.. pixels];
            for (int i = 0; i + ValueBytes <= pixels.Length; i += ValueBytes)
            {
                pixels.AsSpan(i, ValueBytes).Reverse();
            }
        }

        long start = file.Position;
        U32(file, (uint)w);
        U32(file, (uint)h);
        U32(file, (uint)stored);
        long levelPointer = file.Position;
        Pointer(file, 0);
        Pointer(file, 0);

        long level = file.Position;
        U32(file, (uint)w);
        U32(file, (uint)h);
        Patch(file, levelPointer, level);
        int across = (w + 63) / 64, down = (h + 63) / 64;
        long table = file.Position;
        for (int i = 0; i <= across * down; i++)
        {
            Pointer(file, 0);
        }

        for (int ty = 0; ty < down; ty++)
        {
            for (int tx = 0; tx < across; tx++)
            {
                int tw = Math.Min(64, w - (tx * 64)), th = Math.Min(64, h - (ty * 64));
                byte[] tile = new byte[tw * th * stored];
                for (int y = 0; y < th; y++)
                {
                    Array.Copy(pixels, ((((ty * 64) + y) * w) + (tx * 64)) * stored, tile, y * tw * stored, tw * stored);
                }

                Patch(file, table + (((ty * across) + tx) * PointerSize), file.Position);
                file.Write(Compressed(tile, stored));
            }
        }

        return start;
    }

    private byte[] Compressed(byte[] tile, int stored)
    {
        if (Compression == 0)
        {
            return tile;
        }

        if (Compression == 2)
        {
            MemoryStream packed = new();
            using (ZLibStream deflate = new(packed, CompressionLevel.Optimal, leaveOpen: true))
            {
                deflate.Write(tile);
            }

            return packed.ToArray();
        }

        List<byte> runs = [];
        int count = tile.Length / stored;
        for (int stream = 0; stream < stored; stream++)
        {
            int at = 0;
            while (at < count)
            {
                byte value = tile[(at * stored) + stream];
                int run = 1;
                while (at + run < count && tile[((at + run) * stored) + stream] == value)
                {
                    run++;
                }

                if (run >= 3)
                {
                    if (run <= 127)
                    {
                        runs.Add((byte)(run - 1));
                    }
                    else
                    {
                        runs.AddRange([127, (byte)(run >> 8), (byte)run]);
                    }

                    runs.Add(value);
                    at += run;
                    continue;
                }

                int end = at + 1;
                while (end < count && !(end + 2 < count && tile[(end * stored) + stream] == tile[((end + 1) * stored) + stream]
                    && tile[(end * stored) + stream] == tile[((end + 2) * stored) + stream]))
                {
                    end++;
                }

                int length = end - at;
                if (length <= 127)
                {
                    runs.Add((byte)(256 - length));
                }
                else
                {
                    runs.AddRange([128, (byte)(length >> 8), (byte)length]);
                }

                for (; at < end; at++)
                {
                    runs.Add(tile[(at * stored) + stream]);
                }
            }
        }

        return [.. runs];
    }
}
