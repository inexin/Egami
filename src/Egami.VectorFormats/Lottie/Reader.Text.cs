using System.Numerics;
using System.Text.Json;

using Egami.Fonts;

namespace Egami.VectorFormats.Lottie;

// Text layers, which the specification (1.0.1) stops short of: as After Effects exports them.
internal sealed partial class Reader
{
    private const int MaxPackagedFonts = 32;

    // The file's fonts and the character outlines it holds.
    private void ReadTextSources(JsonElement root)
    {
        if (root.TryGetProperty("fonts", out JsonElement fonts))
        {
            foreach (JsonElement font in Items(fonts, "list"))
            {
                if (Text(font, "fName") is string name)
                {
                    int weight = int.TryParse(Text(font, "fWeight"), out int w) && w is > 0 and <= 1000 ? w : 0;
                    _text.Fonts[name] = new LottieFont(Text(font, "fFamily") ?? name, Text(font, "fStyle") ?? "", weight, Number(font, "ascent", 75));
                }
            }
        }

        _absoluteTangents = TangentsAreAbsolute(root);
        foreach (JsonElement item in Items(root, "chars"))
        {
            if (Text(item, "ch") is not string character || !item.TryGetProperty("data", out JsonElement data))
            {
                continue;
            }

            if (Number(item, "t") == 1)
            {
                _report.Warn("Lottie.Unsupported", "Characters drawn from pictures or compositions are left out.");
                continue;
            }

            ShapeItem[] shapes = [.. Outlines(item).Where(group => !Flag(group, "hd")).Select(group => ReadShape(group, 0)).OfType<ShapeItem>()];
            _text.Glyphs[(character, Text(item, "fFamily") ?? "", Text(item, "style") ?? "")] = new LottieGlyph(Number(item, "w"), shapes);
        }

        _absoluteTangents = false;
    }

    // The top groups of a character's shapes. Exporters before Bodymovin 4.7 wrote each outline a second time, moved along by
    // the character's width; a group that starts past the width is such a copy when another does not.
    private static List<JsonElement> Outlines(JsonElement character)
    {
        if (!character.TryGetProperty("data", out JsonElement data))
        {
            return [];
        }

        List<JsonElement> groups = [.. Items(data, "shapes")];
        float width = Number(character, "w");
        bool Past(JsonElement group) => width > 0 && Paths(group, 0).All(path => path.Vertices.All(v => v.X >= width));
        return groups.Count > 1 && !groups.TrueForAll(Past) ? [.. groups.Where(group => !Past(group))] : groups;
    }

    // The vertices and in-tangents of the fixed paths at or under an item.
    private static IEnumerable<(Vector2[] Vertices, Vector2[] In)> Paths(JsonElement item, int depth)
    {
        if (item.TryGetProperty("ks", out JsonElement ks) && ks.ValueKind == JsonValueKind.Object
            && ks.TryGetProperty("k", out JsonElement k) && k.ValueKind == JsonValueKind.Object)
        {
            yield return (Points(k, "v"), Points(k, "i"));
        }

        if (depth < MaxDepth)
        {
            foreach (JsonElement child in Items(item, "it"))
            {
                foreach ((Vector2[] Vertices, Vector2[] In) path in Paths(child, depth + 1))
                {
                    yield return path;
                }
            }
        }
    }

    // Some exporters wrote the tangents of characters as points rather than relative to their vertices. A sharp corner tells
    // the two apart: its tangents are the vertex itself in the one, zero in the other.
    private static bool TangentsAreAbsolute(JsonElement root)
    {
        int absolute = 0, relative = 0;
        void Look(JsonElement items, int depth)
        {
            foreach ((Vector2[] v, Vector2[] i) in Paths(items, depth))
            {
                for (int n = 0; n < Math.Min(v.Length, i.Length) && absolute + relative <= 1000; n++)
                {
                    if (v[n].LengthSquared() > 1)
                    {
                        absolute += i[n] == v[n] ? 1 : 0;
                        relative += i[n] == default ? 1 : 0;
                    }
                }
            }
        }

        foreach (JsonElement item in Items(root, "chars"))
        {
            foreach (JsonElement group in Outlines(item))
            {
                Look(group, 0);
            }
        }

        return absolute > relative;
    }

    // The fonts a package brings.
    private void ReadPackagedFonts()
    {
        if (_package is null)
        {
            return;
        }

        foreach ((string name, byte[] data) in _package.Fonts(MaxPackagedFonts))
        {
            try
            {
                Typeface face = Typeface.FromMemory(data);
                _text.Packaged.Add(face);
                _text.PackagedByName.TryAdd(name, face);
            }
            catch (Exception e) when (e is CorruptDataException or UnsupportedFormatException or ArgumentException)
            {
                _report.Warn("Lottie.Unsupported", "A font of the package cannot be read and was left out.");
            }
        }
    }

    private TextData? ReadText(JsonElement layer)
    {
        if (!layer.TryGetProperty("t", out JsonElement text) || text.ValueKind != JsonValueKind.Object || !text.TryGetProperty("d", out JsonElement d))
        {
            return null;
        }

        // Layers of one text slot share its documents, read and set once.
        string? sid = Text(d, "sid") is string named && _slots.TryGetValue(named, out JsonElement slot) && KindOfSlot(named, slot) == SlotKind.Text ? named : null;
        if (sid is null || !_slotText.TryGetValue(sid, out TextDocument[]? documents))
        {
            // Text does not loop; any other expression is warned of as the property is read.
            if (LoopOf(d) is not null)
            {
                _report.Warn("Lottie.Expression", "A loop of a layer's text is not played; the text keeps its keyframes.");
            }

            documents = [.. Documents(d).Select(entry => ReadTextDocument(entry.Document, entry.Time))];
            if (sid is not null)
            {
                _slotText[sid] = documents;
            }
        }

        List<TextAnimator> animators = [];
        foreach (JsonElement animator in Items(text, "a").Take(64))
        {
            animators.Add(ReadTextAnimator(animator));
        }

        int grouping = 1;
        Animatable alignment = new(0, 0);
        if (text.TryGetProperty("m", out JsonElement more) && more.ValueKind == JsonValueKind.Object)
        {
            grouping = (int)Number(more, "g", 1);
            alignment = more.TryGetProperty("a", out JsonElement a) ? ReadProperty(a, 0, 0) : alignment;
        }

        if (text.TryGetProperty("p", out JsonElement path) && path.ValueKind == JsonValueKind.Object && path.TryGetProperty("m", out _))
        {
            _report.Warn("Lottie.Unsupported", "Text on a path is drawn straight.");
        }

        return new TextData { Documents = documents, Animators = [.. animators], Sources = _text, Grouping = grouping, Alignment = alignment };
    }

    private TextDocument ReadTextDocument(JsonElement item, float time)
    {
        float size = Math.Max(0, Number(item, "s", 10));
        Vector2? Pair(string name) => item.TryGetProperty(name, out JsonElement value) && Numbers(value) is { Length: >= 2 } pair ? new Vector2(pair[0], pair[1]) : null;
        Vector3? Rgb(string name)
        {
            if (!item.TryGetProperty(name, out JsonElement value) || Numbers(value) is not { Length: >= 3 } c)
            {
                return null;
            }

            float unit = _byteColors ? 255 : 1;
            return Vector3.Clamp(new Vector3(c[0], c[1], c[2]) / unit, Vector3.Zero, Vector3.One);
        }

        return new TextDocument
        {
            Time = time,
            Text = Text(item, "t") ?? "",
            FontName = Text(item, "f") ?? "",
            Size = size,
            Justify = (int)Number(item, "j") switch { 1 or 4 => 1, 2 or 5 => 2, _ => 0 },
            Tracking = Number(item, "tr") * size / 1000,
            LineHeight = Number(item, "lh", size * 1.2f),
            BaselineShift = Number(item, "ls"),
            Fill = Rgb("fc"),
            Stroke = Rgb("sc"),
            StrokeWidth = Number(item, "sw"),
            StrokeOverFill = Flag(item, "of"),
            BoxSize = Pair("sz"),
            BoxPosition = Pair("ps") ?? default,
            AllCaps = Number(item, "ca") == 1,
        };
    }

    private TextAnimator ReadTextAnimator(JsonElement item)
    {
        JsonElement s = item.TryGetProperty("s", out JsonElement selector) && selector.ValueKind == JsonValueKind.Object ? selector : default;
        JsonElement a = item.TryGetProperty("a", out JsonElement properties) && properties.ValueKind == JsonValueKind.Object ? properties : default;
        Animatable? Optional(JsonElement from, string name, params float[] fallback)
            => from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out JsonElement value) ? ReadProperty(value, fallback) : null;

        if (Optional(a, "rx", 0f) is not null || Optional(a, "ry", 0f) is not null)
        {
            _report.Warn("Lottie.ThreeD", "3D turns of letters are left out.");
        }

        return new TextAnimator
        {
            Selector = new TextSelector
            {
                Start = Optional(s, "s", 0f) ?? new Animatable(0f),
                End = Optional(s, "e", 100f),
                Offset = Optional(s, "o", 0f) ?? new Animatable(0f),
                ByIndex = Number(s, "r", 1) == 2,
                Based = (int)Number(s, "b", 1),
                Shape = (int)Number(s, "sh", 1),
                Amount = Optional(s, "a", 100f) ?? new Animatable(100f),
                EaseHigh = Optional(s, "xe", 0f) ?? new Animatable(0f),
                EaseLow = Optional(s, "ne", 0f) ?? new Animatable(0f),
                Smoothness = Optional(s, "sm", 100f) ?? new Animatable(100f),
                Random = Flag(s, "rn"),
            },
            Anchor = Optional(a, "a", 0, 0),
            Position = Optional(a, "p", 0, 0),
            Scale = Optional(a, "s", 100, 100),
            Skew = Optional(a, "sk", 0f),
            SkewAxis = Optional(a, "sa", 0f),
            Rotation = Optional(a, "r", 0f),
            Opacity = Optional(a, "o", 100f),
            Fill = Optional(a, "fc", 0, 0, 0),
            Stroke = Optional(a, "sc", 0, 0, 0),
            StrokeWidth = Optional(a, "sw", 0f),
            Tracking = Optional(a, "t", 0f),
            Hue = Optional(a, "fh", 0f),
            Saturation = Optional(a, "fs", 0f),
            Brightness = Optional(a, "fb", 0f),
        };
    }
}
