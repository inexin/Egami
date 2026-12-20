using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;

namespace Egami.Formats.Extended.Tests.Krita;

/// <summary>
/// Writes .kra files for tests from the format's descriptions: the ZIP, <c>maindoc.xml</c> and version 2 tile data with LZF.
/// Pixels are given as the file stores them: BGRA or gray and alpha for integers, RGBA or gray and alpha for floats.
/// </summary>
internal static class KraFile
{
    public const string ImageName = "Unnamed";

    public static byte[] Create(int width, int height, string layers, IEnumerable<(string Name, byte[] Data)> entries, string space = "RGBA", string mimetype = "application/x-krita")
    {
        string xml = $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE DOC PUBLIC '-//KDE//DTD krita 2.0//EN' 'http://www.calligra.org/DTD/krita-2.0.dtd'>
            <DOC xmlns="http://www.calligra.org/DTD/krita" editor="Krita" syntaxVersion="2.0">
             <IMAGE mime="application/x-kra" name="{ImageName}" width="{width}" height="{height}" colorspacename="{space}" x-res="300" y-res="300">
              <layers>{layers}</layers>
             </IMAGE>
            </DOC>
            """;
        MemoryStream stream = new();
        using (ZipArchive archive = new(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add("mimetype", Encoding.ASCII.GetBytes(mimetype), CompressionLevel.NoCompression);
            Add("maindoc.xml", Encoding.UTF8.GetBytes(xml), CompressionLevel.Fastest);
            foreach ((string name, byte[] data) in entries)
            {
                Add(name, data, CompressionLevel.Fastest);
            }

            void Add(string name, byte[] data, CompressionLevel level)
            {
                using Stream entry = archive.CreateEntry(name, level).Open();
                entry.Write(data);
            }
        }

        return stream.ToArray();
    }

    /// <summary>A <c>layer</c> element; <paramref name="content"/> holds a group's layers or a layer's masks.</summary>
    public static string Layer(string file, string type = "paintlayer", string attributes = "", string content = "", string space = "") =>
        $"""<layer filename="{file}" name="{file}" nodetype="{type}"{(space.Length > 0 ? $" colorspacename=\"{space}\"" : "")} {attributes}>{content}</layer>""";

    public static string Group(string layers, string attributes = "", string name = "group") => Layer(name, "grouplayer", attributes, $"<layers>{layers}</layers>");

    public static string Masks(params string[] masks) => $"<masks>{string.Concat(masks)}</masks>";

    public static string Mask(string file, string type, string attributes = "") => $"""<mask filename="{file}" name="{file}" nodetype="{type}" {attributes}/>""";

    public static string Path(string file) => $"{ImageName}/layers/{file}";

    /// <summary>The entries of a layer: its tiles, covering a <paramref name="width"/>×<paramref name="height"/> area at the origin, and default pixel.</summary>
    public static (string Name, byte[] Data)[] Paint(string file, int width, int height, int pixelSize, Func<int, int, byte[]> pixel, byte[]? blank = null, bool compress = true)
    {
        List<(int X, int Y, byte[] Pixels)> tiles = [];
        for (int ty = 0; ty < height; ty += 64)
        {
            for (int tx = 0; tx < width; tx += 64)
            {
                byte[] data = new byte[64 * 64 * pixelSize];
                for (int y = 0; y < 64; y++)
                {
                    for (int x = 0; x < 64; x++)
                    {
                        byte[] value = tx + x < width && ty + y < height ? pixel(tx + x, ty + y) : blank ?? new byte[pixelSize];
                        value.CopyTo(data, ((y * 64) + x) * pixelSize);
                    }
                }

                tiles.Add((tx, ty, data));
            }
        }

        return [(Path(file), Tiles(pixelSize, tiles, compress)), (Path(file) + ".defaultpixel", blank ?? new byte[pixelSize])];
    }

    /// <summary>Version 2 tile data: compressed tiles are split into byte planes and LZF compressed, else kept as they are.</summary>
    public static byte[] Tiles(int pixelSize, IReadOnlyList<(int X, int Y, byte[] Pixels)> tiles, bool compress = true)
    {
        MemoryStream stream = new();
        Text($"VERSION 2\nTILEWIDTH 64\nTILEHEIGHT 64\nPIXELSIZE {pixelSize}\nDATA {tiles.Count}\n");
        foreach ((int x, int y, byte[] pixels) in tiles)
        {
            byte[] stored = pixels;
            if (compress)
            {
                byte[] planar = new byte[pixels.Length];
                int count = pixels.Length / pixelSize;
                for (int i = 0; i < count; i++)
                {
                    for (int b = 0; b < pixelSize; b++)
                    {
                        planar[(b * count) + i] = pixels[(i * pixelSize) + b];
                    }
                }

                stored = Lzf(planar);
            }

            Text($"{x},{y},LZF,{stored.Length + 1}\n");
            stream.WriteByte(compress ? (byte)1 : (byte)0);
            stream.Write(stored);
        }

        return stream.ToArray();

        void Text(string text) => stream.Write(Encoding.ASCII.GetBytes(text));
    }

    /// <summary>A small LZF compressor: the longest of the last few matches, else literals.</summary>
    public static byte[] Lzf(ReadOnlySpan<byte> input)
    {
        MemoryStream output = new();
        Dictionary<int, int> last = [];
        int at = 0, literal = 0;
        while (at < input.Length)
        {
            int length = 0, back = 0;
            if (at + 2 < input.Length)
            {
                int key = input[at] | (input[at + 1] << 8) | (input[at + 2] << 16);
                if (last.TryGetValue(key, out int from) && at - from <= 8192)
                {
                    back = at - from;
                    while (length < 264 && at + length < input.Length && input[from + length] == input[at + length])
                    {
                        length++;
                    }
                }

                last[key] = at;
            }

            if (length < 3)
            {
                at++;
                continue;
            }

            Literals(input[literal..at]);
            int code = length - 2, offset = back - 1;
            if (code < 7)
            {
                output.WriteByte((byte)((code << 5) | (offset >> 8)));
            }
            else
            {
                output.WriteByte((byte)(0xE0 | (offset >> 8)));
                output.WriteByte((byte)(code - 7));
            }

            output.WriteByte((byte)offset);
            at += length;
            literal = at;
        }

        Literals(input[literal..]);
        return output.ToArray();

        void Literals(ReadOnlySpan<byte> bytes)
        {
            while (bytes.Length > 0)
            {
                int run = Math.Min(bytes.Length, 32);
                output.WriteByte((byte)(run - 1));
                output.Write(bytes[..run]);
                bytes = bytes[run..];
            }
        }
    }

    /// <summary>Returns the stored bytes of channels, 8-bit integers.</summary>
    public static byte[] Bytes(params byte[] channels) => channels;

    public static byte[] Words(params ushort[] channels) => MemoryMarshal.AsBytes(channels.AsSpan()).ToArray();

    public static byte[] Halves(params float[] channels) => MemoryMarshal.AsBytes(channels.Select(c => (Half)c).ToArray().AsSpan()).ToArray();

    public static byte[] Floats(params float[] channels) => MemoryMarshal.AsBytes(channels.AsSpan()).ToArray();
}
