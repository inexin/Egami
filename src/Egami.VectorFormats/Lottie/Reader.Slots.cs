using System.Buffers;
using System.Text.Json;

using Egami.Pixels;

namespace Egami.VectorFormats.Lottie;

// The values slots are given from outside the animation: a package's theme, then the app's own.
internal sealed partial class Reader
{
    /// <summary>A theme with more rules than this keeps the first.</summary>
    private const int MaxRules = 1000;

    private const int MaxRuleKeys = 10_000;

    /// <summary>The most text documents a theme's or the app's values are merged into, and the most characters those take.</summary>
    private const int MaxMerges = 10_000;

    private const long MaxMergedLength = 16 << 20;

    // A slot is read once, however many properties name it: what it holds is kept, also when that is nothing, so that no
    // property looks through the slot again.
    private readonly Dictionary<(string Id, SlotRoute Route), PropertyValue> _slotValues = [];
    private readonly Dictionary<string, GradientSource?> _slotGradients = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Id, SlotRoute Route), GradientColors> _slotColors = [];
    private readonly Dictionary<(string Id, bool? Closed, bool Absolute), (AnimatablePath Path, string? Script)> _slotPaths = [];
    private readonly Dictionary<string, TextDocument[]> _slotText = new(StringComparer.Ordinal);

    // What the layers ask of a slot beside its values: its kind, and of a picture the box it names and the picture it gives.
    private readonly Dictionary<string, SlotKind> _slotKinds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (float Width, float Height)> _slotBoxes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Raster<Rgba8>?> _slotImages = new(StringComparer.Ordinal);
    private readonly HashSet<IReadOnlyList<Keyframe>> _scaled = [];
    private int _merges;
    private long _mergedLength;

    // What a theme or the app says about the text of a slot's layers, and pictures the app gives.
    private readonly Dictionary<string, JsonElement> _textValues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ReadOnlyMemory<byte>> _pictures = new(StringComparer.Ordinal);
    // The app's slots whose value is of another kind than the file's.
    private readonly HashSet<string> _refused = new(StringComparer.Ordinal);

    // Which part of a slot is read: the value a property takes whole, or the colours of a gradient named on the gradient
    // itself or on its colours.
    private enum SlotRoute
    {
        Property,
        Gradient,
        GradientColors,
    }

    // What a property holds: keyframes, fixed numbers or neither, and the script that may loop its keyframes.
    private readonly record struct PropertyValue(Keyframe[]? Keys, float[]? Numbers, string? Script);

    // A gradient's own entries: how many stops, its colours, and the slot its colours name.
    private readonly record struct GradientSource(float Stops, JsonElement Colors, string? Named);

    // A gradient's colours with their wrapper taken off: the stops the wrapper names, and the slot they came from.
    private readonly record struct GradientColors(float? Stops, JsonElement Colors, (string Id, SlotRoute Route)? Slot);

    // What a slot's value holds. One of another kind would take away what the layer draws.
    private enum SlotKind
    {
        Numbers,
        Text,
        Gradient,
        Picture,
    }

    // The slots something took: a property's value, a text, a picture.
    private readonly HashSet<string> _taken = new(StringComparer.Ordinal);
    private readonly HashSet<string> _takenText = new(StringComparer.Ordinal);
    private readonly HashSet<string> _takenPictures = new(StringComparer.Ordinal);

    private void ApplyTheme(JsonElement theme, string animation)
    {
        foreach (JsonElement rule in Items(theme, "rules").Take(MaxRules))
        {
            if (Text(rule, "id") is not string id || Text(rule, "type") is not string type)
            {
                continue;
            }

            if (rule.TryGetProperty("animations", out JsonElement only) && only.ValueKind == JsonValueKind.Array
                && !only.EnumerateArray().Any(a => a.ValueKind == JsonValueKind.String && String(a) == animation))
            {
                continue;
            }

            if (rule.TryGetProperty("expression", out _))
            {
                _report.Warn("Lottie.Expression", "A theme's expressions are not run.");
            }

            JsonElement[] keys = [.. Items(rule, "keyframes").Take(MaxRuleKeys)];
            bool hasValue = rule.TryGetProperty("value", out JsonElement value);
            if (keys.Length == 0 && !hasValue)
            {
                continue;
            }

            switch (type)
            {
                case "Color":
                    GiveByTheme(id, Property(keys, value, _byteColors ? 255 : 1));
                    break;
                case "Scalar" or "Vector" or "Position":
                    GiveByTheme(id, Property(keys, value, 1));
                    break;
                case "Gradient":
                    GiveByTheme(id, GradientProperty(keys, value));
                    break;
                case "Image" when value.ValueKind == JsonValueKind.Object && Text(value, "src") is string source:
                    GiveByTheme(id, Json(writer =>
                    {
                        writer.WriteStartObject();
                        writer.WriteString("p", source);
                        foreach ((string from, string to) in (ReadOnlySpan<(string, string)>)[("width", "w"), ("height", "h")])
                        {
                            if (value.TryGetProperty(from, out JsonElement side) && side.ValueKind == JsonValueKind.Number)
                            {
                                writer.WritePropertyName(to);
                                side.WriteTo(writer);
                            }
                        }

                        writer.WriteEndObject();
                    }));
                    break;
                case "Text" when keys.Length > 0 || value.ValueKind == JsonValueKind.Object:
                    // Keyframes hold documents of their own; a single value stands for every document of the file.
                    _textValues[id] = keys.Length > 0 ? rule.GetProperty("keyframes") : value;
                    break;
                default:
                    _report.Warn("Lottie.Theme", "A theme rule of an unknown kind or without what its kind needs was left out.");
                    break;
            }
        }
    }

    private void ApplySlots(IReadOnlyDictionary<string, LottieSlotValue> values)
    {
        foreach ((string id, LottieSlotValue value) in values)
        {
            if (value.ColorValue is Pixels.RgbaF32 color)
            {
                float unit = _byteColors ? 255 : 1;
                GiveByApp(id, Fixed([color.R * unit, color.G * unit, color.B * unit]));
            }
            else if (value.NumberValue is float number)
            {
                GiveByApp(id, Fixed([number]));
            }
            else if (value.VectorValue is System.Numerics.Vector2 pair)
            {
                GiveByApp(id, Fixed([pair.X, pair.Y]));
            }
            else if (value.TextValue is string text)
            {
                _textValues[id] = Json(writer =>
                {
                    writer.WriteStartObject();
                    writer.WriteString("text", text);
                    writer.WriteEndObject();
                });
            }
            else if (value.ImageValue is ReadOnlyMemory<byte> picture)
            {
                _pictures[id] = picture;
            }
        }
    }

    private static SlotKind KindOf(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return SlotKind.Numbers;
        }

        if (!value.TryGetProperty("k", out JsonElement k))
        {
            // That it names a picture is enough: the name, which may hold the picture itself, is read where it is loaded.
            return value.TryGetProperty("p", out JsonElement p) && p.ValueKind == JsonValueKind.String ? SlotKind.Picture : SlotKind.Numbers;
        }

        if (k.ValueKind == JsonValueKind.Object)
        {
            return SlotKind.Gradient;
        }

        return k.ValueKind == JsonValueKind.Array && k.GetArrayLength() > 0 && k[0].ValueKind == JsonValueKind.Object
            && k[0].TryGetProperty("s", out JsonElement s) && s.ValueKind == JsonValueKind.Object ? SlotKind.Text : SlotKind.Numbers;
    }

    // The kind of a slot's value, looked for once.
    private SlotKind KindOfSlot(string id, JsonElement value)
    {
        if (!_slotKinds.TryGetValue(id, out SlotKind kind))
        {
            _slotKinds[id] = kind = KindOf(value);
        }

        return kind;
    }

    // Sets a slot's value unless the file's holds something else: text, a gradient or a picture. A slot of numbers takes a
    // gradient too, as a gradient's colours are numbers.
    private bool Give(string id, JsonElement value)
    {
        if (_slots.TryGetValue(id, out JsonElement own) && KindOfSlot(id, own) is SlotKind kind && kind != SlotKind.Numbers && kind != KindOf(value))
        {
            return false;
        }

        _slots[id] = value;
        _slotKinds.Remove(id);
        return true;
    }

    private void GiveByTheme(string id, JsonElement value)
    {
        if (!Give(id, value))
        {
            _report.Warn("Lottie.Theme", "A theme rule of another kind than its slot was left out.");
        }
    }

    private void GiveByApp(string id, JsonElement value)
    {
        if (!Give(id, value))
        {
            _refused.Add(id);
        }
    }

    // The app's values no property took: a name the file has no slot of, or a value of another kind.
    private void WarnOfUnusedSlots()
    {
        if (_options.Slots is null)
        {
            return;
        }

        foreach ((string id, LottieSlotValue value) in _options.Slots.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            HashSet<string> taken = value.TextValue is not null ? _takenText : value.ImageValue is not null ? _takenPictures : _taken;
            if (taken.Contains(id) && !_refused.Contains(id))
            {
                continue;
            }

            _report.Warn("Lottie.Slot", $"Nothing in the animation takes a value for the slot \"{(id.Length > 100 ? id[..100] : id)}\".");
        }
    }

    private static JsonElement Json(Action<Utf8JsonWriter> write)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            write(writer);
        }

        using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory, new JsonDocumentOptions { MaxDepth = 256 });
        return document.RootElement.Clone();
    }

    private static void WriteNumbers(Utf8JsonWriter writer, string name, IEnumerable<float> numbers)
    {
        writer.WriteStartArray(name);
        foreach (float number in numbers)
        {
            writer.WriteNumberValue(float.IsFinite(number) ? number : 0);
        }

        writer.WriteEndArray();
    }

    private static JsonElement Fixed(float[] value) => Json(writer =>
    {
        writer.WriteStartObject();
        writer.WriteNumber("a", 0);
        WriteNumbers(writer, "k", value);
        writer.WriteEndObject();
    });

    // A theme's value or keyframes as a Lottie property.
    private static JsonElement Property(JsonElement[] keys, JsonElement value, float unit)
    {
        float[] Scaled(JsonElement from) => [.. (Numbers(from) ?? []).Take(16).Select(x => x * unit)];
        return keys.Length == 0 ? Fixed(Scaled(value)) : Keyframed(keys, Scaled);
    }

    private static JsonElement Keyframed(JsonElement[] keys, Func<JsonElement, float[]> values) => Json(writer => WriteKeyframed(writer, keys, values));

    private static void WriteKeyframed(Utf8JsonWriter writer, JsonElement[] keys, Func<JsonElement, float[]> values)
    {
        writer.WriteStartObject();
        writer.WriteNumber("a", 1);
        writer.WriteStartArray("k");
        foreach (JsonElement key in keys)
        {
            writer.WriteStartObject();
            writer.WriteNumber("t", Number(key, "frame"));
            WriteNumbers(writer, "s", key.TryGetProperty("value", out JsonElement value) ? values(value) : []);
            if (Flag(key, "hold") || (key.TryGetProperty("hold", out JsonElement hold) && hold.ValueKind == JsonValueKind.True))
            {
                writer.WriteNumber("h", 1);
            }

            // The easing handles, and for positions the path's.
            foreach ((string from, string to) in (ReadOnlySpan<(string, string)>)[("outTangent", "o"), ("inTangent", "i"), ("valueOutTangent", "to"), ("valueInTangent", "ti")])
            {
                if (key.TryGetProperty(from, out JsonElement handle) && handle.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    writer.WritePropertyName(to);
                    handle.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    // A theme's stops as Lottie's gradient: offset and colour for each, then offset and alpha where one is not opaque.
    private static JsonElement GradientProperty(JsonElement[] keys, JsonElement value)
    {
        static (float Offset, float[] Color)[] Stops(JsonElement from) => from.ValueKind == JsonValueKind.Array
            ? [.. from.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object).Take(1000)
                .Select(s => (Number(s, "offset"), s.TryGetProperty("color", out JsonElement c) && Numbers(c) is { Length: >= 3 } color ? color : [0f, 0f, 0f]))]
            : [];

        JsonElement[] all = keys.Length > 0 ? [.. keys.Select(k => k.TryGetProperty("value", out JsonElement v) ? v : default)] : [value];
        bool alpha = all.Any(v => Stops(v).Any(s => s.Color.Length > 3 && s.Color[3] < 1));
        int count = Stops(all[0]).Length;
        float[] Flat(JsonElement from)
        {
            (float Offset, float[] Color)[] stops = Stops(from);
            IEnumerable<float> flat = stops.SelectMany(s => (float[])[s.Offset, s.Color[0], s.Color[1], s.Color[2]]);
            return [.. alpha ? flat.Concat(stops.SelectMany(s => (float[])[s.Offset, s.Color.Length > 3 ? s.Color[3] : 1])) : flat];
        }

        return Json(writer =>
        {
            writer.WriteStartObject();
            writer.WriteNumber("p", count);
            writer.WritePropertyName("k");
            if (keys.Length > 0)
            {
                WriteKeyframed(writer, keys, Flat);
            }
            else
            {
                writer.WriteStartObject();
                writer.WriteNumber("a", 0);
                WriteNumbers(writer, "k", Flat(value));
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        });
    }

    // A text document of the file with what a theme or the app says about it.
    private JsonElement Merge(JsonElement document, JsonElement value) => Json(writer =>
    {
        float size = value.TryGetProperty("fontSize", out JsonElement s) && s.ValueKind == JsonValueKind.Number ? Number(value, "fontSize") : Number(document, "s", 10);
        Dictionary<string, Action> set = new(StringComparer.Ordinal);
        void Copy(string from, string to)
        {
            if (value.TryGetProperty(from, out JsonElement given) && given.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.Array)
            {
                set[to] = () => given.WriteTo(writer);
            }
        }

        void Color(string from, string to)
        {
            if (value.TryGetProperty(from, out JsonElement given) && Numbers(given) is { Length: >= 3 } c)
            {
                float unit = _byteColors ? 255 : 1;
                set[to] = () =>
                {
                    writer.WriteStartArray();
                    for (int i = 0; i < 3; i++)
                    {
                        writer.WriteNumberValue(float.IsFinite(c[i] * unit) ? c[i] * unit : 0);
                    }

                    writer.WriteEndArray();
                };
            }
        }

        void Word(string from, string to, ReadOnlySpan<string> words)
        {
            int at = Text(value, from) is string word ? words.IndexOf(word) : -1;
            if (at >= 0)
            {
                set[to] = () => writer.WriteNumberValue(at);
            }
        }

        Copy("text", "t");
        Copy("fontName", "f");
        Copy("fontSize", "s");
        Copy("strokeWidth", "sw");
        Copy("tracking", "tr");
        Copy("baselineShift", "ls");
        Copy("wrapSize", "sz");
        Copy("wrapPosition", "ps");
        Color("fillColor", "fc");
        Color("strokeColor", "sc");
        Word("justify", "j", ["Left", "Right", "Center", "JustifyLastLeft", "JustifyLastRight", "JustifyLastCenter", "JustifyLastFull"]);
        Word("textCaps", "ca", ["Regular", "AllCaps", "SmallCaps"]);
        if (value.TryGetProperty("strokeOverFill", out JsonElement over) && over.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            set["of"] = () => writer.WriteNumberValue(over.ValueKind == JsonValueKind.True ? 1 : 0);
        }

        // A theme gives the line's height as a multiple of the size, Lottie in units.
        if (value.TryGetProperty("lineHeight", out JsonElement line) && line.ValueKind == JsonValueKind.Number)
        {
            float height = Number(value, "lineHeight") * size;
            set["lh"] = () => writer.WriteNumberValue(float.IsFinite(height) ? height : 0);
        }

        writer.WriteStartObject();
        if (document.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in document.EnumerateObject())
            {
                if (!set.ContainsKey(property.Name))
                {
                    property.WriteTo(writer);
                }
            }
        }

        foreach ((string name, Action write) in set)
        {
            writer.WritePropertyName(name);
            write();
        }

        writer.WriteEndObject();
    });

    // The documents of a text layer, its moments and what each says, after a theme's or the app's values.
    private List<(float Time, JsonElement Document)> Documents(JsonElement data)
    {
        string? id = Text(data, "sid");
        List<(float Time, JsonElement Document)> documents = [];
        // A slot no file declares may have been given numbers: the text stays the layer's own.
        bool other = id is not null && _slots.TryGetValue(id, out JsonElement slot) && KindOfSlot(id, slot) != SlotKind.Text;
        foreach (JsonElement key in Items(other ? data : Resolve(data), "k"))
        {
            if (key.TryGetProperty("s", out JsonElement s) && s.ValueKind == JsonValueKind.Object)
            {
                documents.Add((Number(key, "t"), s));
            }
        }

        if (id is null || documents.Count == 0 || !_textValues.TryGetValue(id, out JsonElement value))
        {
            return documents;
        }

        _takenText.Add(id);
        List<(float Time, JsonElement Document)> merged = [];
        bool Add(float time, JsonElement document, JsonElement says)
        {
            // Many layers of one slot and a long value would otherwise grow without bound.
            if (_merges >= MaxMerges || _mergedLength >= MaxMergedLength)
            {
                _report.Warn("Lottie.Theme", "Text past what a theme's or slot's values may be merged into keeps the file's.");
                return false;
            }

            JsonElement result = Merge(document, says);
            _merges++;
            _mergedLength += result.GetRawText().Length;
            merged.Add((time, result));
            return true;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            foreach ((float time, JsonElement document) in documents)
            {
                if (!Add(time, document, value))
                {
                    return documents;
                }
            }
        }
        else
        {
            foreach (JsonElement key in value.EnumerateArray().Take(MaxRuleKeys))
            {
                if (key.ValueKind == JsonValueKind.Object && key.TryGetProperty("value", out JsonElement says) && says.ValueKind == JsonValueKind.Object
                    && !Add(Number(key, "frame"), documents[0].Document, says))
                {
                    return documents;
                }
            }
        }

        return merged.Count > 0 ? merged : documents;
    }
}
