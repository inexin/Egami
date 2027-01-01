using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Egami.Formats.Extended.Layers.Filters;

/// <summary>
/// GIMP 3's filters, as its own files and exports behave. The settings are the properties an XCF keeps for a filter; several
/// filters keep theirs as text of nested <c>(name value…)</c> lists in a <c>config</c> property.
/// </summary>
internal static class GimpFilters
{
    private static readonly string[] Channels = ["value", "red", "green", "blue", "alpha"];
    private static readonly string[] Ranges = ["all", "red", "yellow", "green", "cyan", "blue", "magenta"];

    // The disc rows Grow takes a pixel through in about the time of one pixel's color map.
    private const int GrowRowsPerPixel = 2;

    /// <summary>Returns the filter, or <see langword="null"/> when Egami has none for it or for its settings.</summary>
    /// <param name="filter">The filter as the file has it.</param>
    /// <param name="linear">Whether the image stores linear light.</param>
    /// <param name="floating">Whether its values reach past 0 and 1.</param>
    public static LayerFilter? Create(LayeredFilter filter, bool linear, bool floating)
    {
        LayerFilter? made = filter.Operation switch
        {
            "gegl:gaussian-blur" => GaussianBlur(filter, linear),
            "gegl:dropshadow" => DropShadow(filter, linear),
            "gimp:levels" => Levels(filter, linear),
            "gimp:curves" => Curves(filter, linear),
            "gimp:hue-saturation" => HueSaturation(filter, linear),
            "gimp:brightness-contrast" => BrightnessContrast(filter, linear),
            "gegl:invert-linear" => Colors(linear, linearSpace: true, static c => Vector3.One - c),
            "gegl:invert-gamma" => Colors(linear, linearSpace: false, static c => Vector3.One - c),
            "gimp:desaturate" => Desaturate(filter, linear),
            _ => null,
        };
        if (made is null)
        {
            return null;
        }

        Action<FilterPixels> run = made.Run;
        return made with
        {
            Run = floating ? run : pixels =>
            {
                run(pixels);
                pixels.Clamp();
            },
            Opacity = filter.Opacity,
            MixLinear = !linear,
        };
    }

    /// <summary>A filter of colors that works in linear light or on the encoded (sRGB) values, whatever the image stores.</summary>
    private static LayerFilter Colors(bool linearImage, bool linearSpace, Func<Vector3, Vector3> map) => new(pixels =>
    {
        if (linearImage != linearSpace)
        {
            pixels.Convert(toLinear: linearSpace);
        }

        pixels.MapColors(map);
        if (linearImage != linearSpace)
        {
            pixels.Convert(toLinear: linearImage);
        }
    });

    private static LayerFilter? GaussianBlur(LayeredFilter filter, bool linear)
    {
        float x = Number(filter, "std-dev-x", 1.5f), y = Number(filter, "std-dev-y", 1.5f);
        int abyss = Integer(filter, "abyss-policy", 1);
        bool clip = !filter.Settings.TryGetValue("clip-extent", out object? value) || value is not false;
        if (!(x >= 0 && x <= 1500 && y >= 0 && y <= 1500) || abyss is not (0 or 1))
        {
            return null;
        }

        return new LayerFilter(pixels =>
        {
            // GIMP blurs premultiplied linear light.
            if (!linear)
            {
                pixels.Convert(toLinear: true);
            }

            pixels.Blur(x, y, abyss == 1);
            if (!linear)
            {
                pixels.Convert(toLinear: false);
            }
        })
        {
            Reach = clip ? 0 : (int)MathF.Ceiling(3 * Math.Max(x, y)),
        };
    }

    private static LayerFilter? DropShadow(LayeredFilter filter, bool linear)
    {
        float dx = Number(filter, "x", 20), dy = Number(filter, "y", 20), sigma = Number(filter, "radius", 10), grow = Number(filter, "grow-radius", 0), opacity = Number(filter, "opacity", 0.5f);
        Vector4? color = filter.Settings.TryGetValue("color", out object? value) ? Color(value) : new Vector4(0, 0, 0, 1);
        if (color is Vector4 c && !float.IsFinite(c.X + c.Y + c.Z + c.W))
        {
            return null;
        }
        if (color is not Vector4 shade || !(MathF.Abs(dx) <= 4096 && MathF.Abs(dy) <= 4096 && sigma >= 0 && sigma <= 1500 && grow >= 0 && grow <= 100 && opacity >= 0 && opacity <= 2)
            || (grow > 0 && Integer(filter, "grow-shape", 1) != 1))
        {
            return null;
        }

        return new LayerFilter(pixels =>
        {
            if (!linear)
            {
                pixels.Convert(toLinear: true);
            }

            Shadow(pixels, dx, dy, sigma, grow, shade with { W = shade.W * opacity });
            if (!linear)
            {
                pixels.Convert(toLinear: false);
            }
        })
        {
            Reach = (int)MathF.Ceiling((3 * sigma) + grow + Math.Max(MathF.Abs(dx), MathF.Abs(dy))) + 1,
            ScratchPerPixel = grow > 0 ? 20 : 16, // The shadow, and the plane it grows from.
        };
    }

    /// <summary>Draws the pixels' shape, moved, grown, blurred and colored, under them.</summary>
    private static void Shadow(FilterPixels pixels, float dx, float dy, float sigma, float grow, Vector4 color)
    {
        int width = pixels.Width, height = pixels.Height;
        float[] data = pixels.Data;
        FilterPixels shadow = new(new float[pixels.Length], width, height) { Work = pixels.Work };

        // The alpha moved by (dx, dy), between pixels by both neighbours.
        int x0 = (int)MathF.Floor(dx), y0 = (int)MathF.Floor(dy);
        float fx = dx - x0, fy = dy - y0;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float top = (At(x - x0, y - y0) * (1 - fx)) + (At(x - x0 - 1, y - y0) * fx);
                float below = (At(x - x0, y - y0 - 1) * (1 - fx)) + (At(x - x0 - 1, y - y0 - 1) * fx);
                shadow.Data[(4 * ((y * width) + x)) + 3] = (top * (1 - fy)) + (below * fy);
            }
        }

        if (grow > 0)
        {
            Grow(shadow, grow);
        }

        shadow.Blur(sigma, sigma, clamp: false);
        Vector3 tint = new(color.X, color.Y, color.Z);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            float under = Math.Clamp(shadow.Data[i + 3] * color.W, 0, 1) * (1 - data[i + 3]);
            data[i] += tint.X * under;
            data[i + 1] += tint.Y * under;
            data[i + 2] += tint.Z * under;
            data[i + 3] += under;
        }

        float At(int x, int y) => x >= 0 && x < width && y >= 0 && y < height ? data[(4 * ((y * width) + x)) + 3] : 0;
    }

    /// <summary>Gives each pixel the most alpha within a disc of the radius.</summary>
    private static void Grow(FilterPixels pixels, float radius)
    {
        int width = pixels.Width, height = pixels.Height, reach = (int)MathF.Floor(radius + 0.5f);
        float[] data = pixels.Data;
        float[] source = new float[width * height];
        for (int i = 0; i < source.Length; i++)
        {
            source[i] = data[(4 * i) + 3];
        }

        // The disc is a stack of runs; each row of it takes the most of a sliding window, so the cost does not grow with its width.
        float[] forward = new float[width], backward = new float[width];
        for (int dy = -reach; dy <= reach; dy++)
        {
            int span = (int)MathF.Floor(MathF.Sqrt(Math.Max(((radius + 0.5f) * (radius + 0.5f)) - (dy * dy), 0)));
            int window = (2 * span) + 1;

            // Every disc row goes over most of the pixels again.
            pixels.Work?.Add((((long)Math.Max(0, height - Math.Abs(dy)) * width) + 1) / GrowRowsPerPixel);
            for (int y = Math.Max(0, -dy); y < Math.Min(height, height - dy); y++)
            {
                ReadOnlySpan<float> row = source.AsSpan((y + dy) * width, width);
                for (int x = 0; x < width; x++)
                {
                    forward[x] = x % window == 0 ? row[x] : Math.Max(forward[x - 1], row[x]);
                }

                for (int x = width - 1; x >= 0; x--)
                {
                    backward[x] = x == width - 1 || (x + 1) % window == 0 ? row[x] : Math.Max(backward[x + 1], row[x]);
                }

                for (int x = 0; x < width; x++)
                {
                    int from = Math.Max(0, x - span), to = Math.Min(width - 1, x + span), at = (4 * ((y * width) + x)) + 3;
                    float most = from / window == to / window
                        ? (from % window == 0 ? forward[to] : backward[from])
                        : Math.Max(backward[from], forward[to]);
                    data[at] = Math.Max(data[at], most);
                }
            }
        }
    }

    private static LayerFilter? Levels(LayeredFilter filter, bool linear)
    {
        if (Config(filter) is not List<Node> config)
        {
            return null;
        }

        // Settings before the first (channel …) are not used: every channel's follow its own.
        float[][] channels = [[0, 1, 1, 0, 1], [0, 1, 1, 0, 1], [0, 1, 1, 0, 1], [0, 1, 1, 0, 1], [0, 1, 1, 0, 1]];
        string[] names = ["low-input", "high-input", "gamma", "low-output", "high-output"];
        bool clampInput = false, clampOutput = false;
        int channel = 0;
        foreach (Node node in config)
        {
            switch (node.Name)
            {
                case "clamp-input":
                    clampInput = node.Word == "yes";
                    break;
                case "clamp-output":
                    clampOutput = node.Word == "yes";
                    break;
                case "channel":
                    channel = Array.IndexOf(Channels, node.Word);
                    if (channel < 0)
                    {
                        return null;
                    }

                    break;
                default:
                    int at = Array.IndexOf(names, node.Name);
                    if (at >= 0 && node.Number is float number)
                    {
                        // Far past what GIMP allows, and a gamma's power stays a number.
                        channels[channel][at] = at == 2 && number > 0 ? Math.Clamp(number, 0.01f, 100) : Math.Clamp(number, -100, 100);
                    }

                    break;
            }
        }

        if (channels.Any(c => c[2] <= 0))
        {
            return null;
        }

        float Level(float[] l, float v)
        {
            if (l is [0, 1, 1, 0, 1])
            {
                return v;
            }

            float t = l[1] != l[0] ? (v - l[0]) / (l[1] - l[0]) : v - l[0];
            if (clampInput)
            {
                t = Math.Clamp(t, 0, 1);
            }

            if (t > 0 && l[2] != 1)
            {
                t = MathF.Pow(t, 1 / l[2]);
            }

            t = l[3] + (t * (l[4] - l[3]));
            return clampOutput ? Math.Clamp(t, 0, 1) : t;
        }

        return WithAlpha(
            Colors(linear, TrcIsLinear(filter, config), c => new Vector3(
                Level(channels[0], Level(channels[1], c.X)),
                Level(channels[0], Level(channels[2], c.Y)),
                Level(channels[0], Level(channels[3], c.Z)))),
            channels[4] is [0, 1, 1, 0, 1] ? null : a => Level(channels[4], a));
    }

    private static LayerFilter? Curves(LayeredFilter filter, bool linear)
    {
        if (Config(filter) is not List<Node> config)
        {
            return null;
        }

        // Each curve comes with the samples GIMP made of it, evenly over 0..1.
        float[]?[] curves = new float[]?[5];
        int channel = 0;
        foreach (Node node in config)
        {
            if (node.Name == "channel")
            {
                channel = Array.IndexOf(Channels, node.Word);
                if (channel < 0)
                {
                    return null;
                }
            }
            else if (node.Name == "curve")
            {
                Node? samples = node.Children.Find(n => n.Name == "samples");
                if (samples is null || samples.Words.Count < 3)
                {
                    return null;
                }

                float[] table = new float[samples.Words.Count - 1];
                for (int i = 0; i < table.Length; i++)
                {
                    if (!float.TryParse(samples.Words[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out table[i]) || !float.IsFinite(table[i]))
                    {
                        return null;
                    }
                }

                curves[channel] = table;
            }
        }

        static float Look(float[]? table, float v)
        {
            if (table is null)
            {
                return v;
            }

            float at = Math.Clamp(v, 0, 1) * (table.Length - 1);
            int i = Math.Min((int)at, table.Length - 2);
            return table[i] + ((table[i + 1] - table[i]) * (at - i));
        }

        // A curve that changes nothing is none: looking it up would stop values at 0 and 1.
        for (int i = 0; i < curves.Length; i++)
        {
            if (curves[i] is float[] table && IsIdentity(table))
            {
                curves[i] = null;
            }
        }

        float[]? alpha = curves[4];
        return WithAlpha(
            Colors(linear, TrcIsLinear(filter, config), c => new Vector3(
                Look(curves[0], Look(curves[1], c.X)),
                Look(curves[0], Look(curves[2], c.Y)),
                Look(curves[0], Look(curves[3], c.Z)))),
            alpha is null ? null : a => Look(alpha, a));

        static bool IsIdentity(float[] table) => table.Select((v, i) => MathF.Abs(v - (i / (float)(table.Length - 1)))).Max() < 1e-4f;
    }

    private static LayerFilter WithAlpha(LayerFilter colors, Func<float, float>? alpha) => alpha is null ? colors : new LayerFilter(pixels =>
    {
        colors.Run(pixels);
        pixels.MapAlpha(alpha);
    });

    /// <summary>Levels and curves work in linear light, or on the encoded values for "non-linear" and "perceptual".</summary>
    private static bool TrcIsLinear(LayeredFilter filter, List<Node> config) =>
        config.Find(n => n.Name == "trc") is { } node ? node.Word == "linear" : Integer(filter, "trc", 0) == 0;

    private static LayerFilter? HueSaturation(LayeredFilter filter, bool linear)
    {
        if (Config(filter) is not List<Node> config)
        {
            return null;
        }

        // Hue, saturation and lightness for all colors and for six ranges of hue, −1 to 1.
        Vector3[] settings = new Vector3[Ranges.Length];
        float overlap = 0;
        int range = 0;
        foreach (Node node in config)
        {
            if (node.Name == "range")
            {
                range = Array.IndexOf(Ranges, node.Word);
                if (range < 0)
                {
                    return null;
                }
            }
            else if (node.Number is float value)
            {
                float number = Math.Clamp(value, -1, 1);
                switch (node.Name)
                {
                    case "hue":
                        settings[range].X = number;
                        break;
                    case "saturation":
                        settings[range].Y = number;
                        break;
                    case "lightness":
                        settings[range].Z = number;
                        break;
                    case "overlap":
                        overlap = Math.Clamp(number, 0, 1);
                        break;
                    default:
                        break;
                }
            }
        }

        Vector3 Change(Vector3 c)
        {
            (float h, float s, float l) = Hsl.From(c);

            // The ranges are 60° wide around red, yellow, …; within the overlap of a border the two results mix, by distance.
            // Gray has no hue, so only the settings for all colors touch it.
            Vector3 mine = default, other = default;
            float share = 0;
            if (s > 0)
            {
                float sector = (h + 30) / 60;
                int own = (int)sector % 6;
                float within = sector - MathF.Floor(sector), half = overlap / 2;
                mine = settings[1 + own];
                if (half > 0 && within < half)
                {
                    (other, share) = (settings[1 + ((own + 5) % 6)], 0.5f - (within / (2 * half)));
                }
                else if (half > 0 && within > 1 - half)
                {
                    (other, share) = (settings[1 + ((own + 1) % 6)], 0.5f - ((1 - within) / (2 * half)));
                }
            }

            (float shift, float saturation, float level) = Adjust(settings[0] + mine, s, l);
            if (share > 0)
            {
                (float shift2, float saturation2, float level2) = Adjust(settings[0] + other, s, l);
                (shift, saturation, level) = (float.Lerp(shift, shift2, share), float.Lerp(saturation, saturation2, share), float.Lerp(level, level2, share));
            }

            return Hsl.To((h + shift + 720) % 360, saturation, level);

            static (float, float, float) Adjust(Vector3 by, float s, float l) =>
                (by.X * 180, Math.Clamp(s * (1 + by.Y), 0, 1), Math.Clamp(by.Z < 0 ? l * (1 + by.Z) : l + ((1 - l) * by.Z), 0, 1));
        }

        return Colors(linear, linearSpace: false, Change);
    }

    private static LayerFilter? BrightnessContrast(LayeredFilter filter, bool linear)
    {
        if (Config(filter) is not List<Node> config)
        {
            return null;
        }

        float brightness = Math.Clamp(config.Find(n => n.Name == "brightness")?.Number ?? 0, -1, 1);
        float contrast = Math.Clamp(config.Find(n => n.Name == "contrast")?.Number ?? 0, -1, 1);
        float slope = (float)Math.Tan((Math.Min(contrast, 0.9999f) + 1) * Math.PI / 4);
        float Change(float v)
        {
            v = brightness < 0 ? v * (1 + (brightness / 2)) : v + ((1 - v) * brightness / 2);
            return ((v - 0.5f) * slope) + 0.5f;
        }

        return Colors(linear, linearSpace: true, c => new Vector3(Change(c.X), Change(c.Y), Change(c.Z)));
    }

    private static LayerFilter? Desaturate(LayeredFilter filter, bool linear)
    {
        Vector3 weights = new(0.22248840f, 0.71690369f, 0.06060791f);
        return Integer(filter, "mode", 3) switch
        {
            0 => Gray(false, c => (Math.Max(c.X, Math.Max(c.Y, c.Z)) + Math.Min(c.X, Math.Min(c.Y, c.Z))) / 2),
            1 => Gray(false, c => Vector3.Dot(c, weights)),
            2 => Gray(false, static c => (c.X + c.Y + c.Z) / 3),
            3 => Gray(true, c => Vector3.Dot(c, weights)),
            4 => Gray(false, static c => Math.Max(c.X, Math.Max(c.Y, c.Z))),
            _ => null,
        };

        LayerFilter Gray(bool linearSpace, Func<Vector3, float> value) => Colors(linear, linearSpace, c => new Vector3(value(c)));
    }

    private static float Number(LayeredFilter filter, string name, float fallback) =>
        filter.Settings.TryGetValue(name, out object? value) && value is float number && float.IsFinite(number) ? number : fallback;

    private static int Integer(LayeredFilter filter, string name, int fallback) => filter.Settings.TryGetValue(name, out object? value)
        ? value switch { int i => i, uint u => (int)Math.Min(u, int.MaxValue), _ => fallback }
        : fallback;

    /// <summary>
    /// Reads a color property: the pixel format's name, the value's bytes and a profile, each after its length. Returns the
    /// color in linear light, or <see langword="null"/> for a format Egami does not read.
    /// </summary>
    private static Vector4? Color(object value)
    {
        if (value is not byte[] bytes || bytes.Length < 4)
        {
            return null;
        }

        int name = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(bytes), 64);
        if (bytes.Length < 8 + name || name < 1 || BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(4 + name)) != 16 || bytes.Length < 24 + name)
        {
            return null;
        }

        string format = Encoding.ASCII.GetString(bytes, 4, name - 1);
        ReadOnlySpan<byte> data = bytes.AsSpan(8 + name, 16);
        Vector4 color = new(BinaryPrimitives.ReadSingleLittleEndian(data), BinaryPrimitives.ReadSingleLittleEndian(data[4..]),
            BinaryPrimitives.ReadSingleLittleEndian(data[8..]), BinaryPrimitives.ReadSingleLittleEndian(data[12..]));
        return format switch
        {
            "RGBA float" => color,
            "R'G'B'A float" => new Vector4(FilterPixels.Decode(color.X), FilterPixels.Decode(color.Y), FilterPixels.Decode(color.Z), color.W),
            _ => null,
        };
    }

    /// <summary>One <c>(name value… (child…))</c> list of a config.</summary>
    private sealed class Node
    {
        public string Name { get; set; } = "";

        public List<string> Words { get; } = [];

        public List<Node> Children { get; } = [];

        public string Word => Words.Count > 0 ? Words[0] : "";

        public float? Number => float.TryParse(Word, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) ? v : null;
    }

    /// <summary>Parses the <c>config</c> property: a length, then text.</summary>
    private static List<Node>? Config(LayeredFilter filter)
    {
        if (!filter.Settings.TryGetValue("config", out object? value) || value is not byte[] bytes || bytes.Length is < 4 or > 1 << 20)
        {
            return null;
        }

        string text = Encoding.UTF8.GetString(bytes, 4, bytes.Length - 4);
        Node root = new();
        Stack<Node> open = new();
        open.Push(root);
        bool named = true;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '(')
            {
                if (open.Count > 16)
                {
                    return null;
                }

                Node node = new();
                open.Peek().Children.Add(node);
                open.Push(node);
                named = false;
            }
            else if (c == ')')
            {
                if (open.Count == 1)
                {
                    return null;
                }

                open.Pop();
                named = true;
            }
            else if (!char.IsWhiteSpace(c) && c != '\0')
            {
                int start = i;
                while (i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && text[i + 1] is not ('(' or ')' or '\0'))
                {
                    i++;
                }

                string word = text[start..(i + 1)];
                if (named)
                {
                    open.Peek().Words.Add(word);
                }
                else
                {
                    open.Peek().Name = word;
                    named = true;
                }
            }
        }

        return root.Children;
    }
}
