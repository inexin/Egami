using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Egami.ContentCredentials;

/// <summary>
/// What decoding one store may still produce: a few bytes of CBOR make one typed entry, and a template repeats its values in
/// every action, so neither is bounded by the store's own size.
/// </summary>
internal sealed class DecodeBudget(long maxBytes)
{
    /// <summary>The most typed entries one store's claims and assertions are decoded into.</summary>
    internal const int MaxEntries = 100_000;

    private int _entries;
    private long _merged;

    internal void Take(int count)
    {
        if (count > MaxEntries - _entries)
        {
            throw new CorruptDataException("C2PA", 0, $"The store holds more than {MaxEntries} claim and assertion entries.");
        }

        _entries += count;
    }

    /// <summary>Counts bytes of template values that actions repeat, against the metadata limit.</summary>
    internal void Merge(long bytes)
    {
        _merged += bytes;
        if (_merged > maxBytes)
        {
            throw new LimitExceededException(nameof(SafetyLimits.MaxMetadataBytes), maxBytes, _merged);
        }
    }
}

/// <summary>
/// Fills the typed assertion classes from their JSON form. It reads what is there and leaves the rest unset: validators do not
/// check assertions against the schemas (C2PA specification 8.5).
/// </summary>
internal static class AssertionDecoder
{
    internal static C2paAssertion Decode(C2paAssertionContent content, DecodeBudget budget)
    {
        JsonElement value = content.Value;
        C2paAssertion plain = new(content);
        string type = plain.Type;

        if (content.ContentType == C2paContentType.EmbeddedFile)
        {
            return plain;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return plain;
        }

        return type switch
        {
            "c2pa.actions" => Actions(content, value, budget),
            "c2pa.ingredient" => Ingredient(content, value),
            "c2pa.alternative-content-representation" => Alternative(content, value),
            "c2pa.soft-binding" => SoftBinding(content, value, budget),
            "c2pa.time-stamp" => TimeStamps(content, value, budget),
            "c2pa.certificate-status" => new C2paCertificateStatusAssertion(content) { OcspResponses = Bytes(value, "ocspVals", budget) },
            "c2pa.ai-disclosure" => AiDisclosure(content, value, budget),
            "c2pa.training-mining" or "cawg.training-mining" => TrainingMining(content, value, budget),
            "c2pa.asset-type" => AssetType(content, value, budget),
            "stds.exif" or "stds.iptc" or "stds.iptc.photo-metadata" or "stds.schema-org" or "stds.schema-org.CreativeWork" =>
                new C2paMetadataAssertion(content),
            _ when type.EndsWith(".metadata", StringComparison.Ordinal) || type.EndsWith(".metadata.ingredient", StringComparison.Ordinal) =>
                new C2paMetadataAssertion(content),
            _ => plain,
        };
    }

    private static C2paActionsAssertion Actions(C2paAssertionContent content, JsonElement value, DecodeBudget budget)
    {
        List<C2paAction> actions = [];
        Templates templates = new(List(value, "templates", budget), budget);
        JsonElement[] agents = List(value, "softwareAgents", budget);
        C2paGenerator?[] generators = new C2paGenerator?[agents.Length];
        C2paGenerator Agent(int at) => generators[at] ??= Generator(agents[at]);
        foreach (JsonElement item in List(value, "actions", budget))
        {
            actions.Add(Action(Merge(item, templates, budget), agents.Length, Agent, budget));
        }

        return new C2paActionsAssertion(content) { Actions = actions, AllActionsIncluded = Bool(value, "allActionsIncluded") };
    }

    // 16.4.1.6.1: a consumer takes the template's values and overlays the action's own, and treats templateParameters as
    // parameters. A template for "*" applies to every action, and one for the action's name after it.
    private static Dictionary<string, JsonElement> Merge(JsonElement action, Templates templates, DecodeBudget budget)
    {
        (Dictionary<string, JsonElement> fields, long bytes) = templates.For(Text(action, "action"));
        budget.Merge(bytes);
        Dictionary<string, JsonElement> merged = new(fields, StringComparer.Ordinal);
        Overlay(merged, action, budget);
        return merged;
    }

    // The templates of one assertion, merged once for each name they are for.
    private sealed class Templates
    {
        // Real assertions have a template or two for each kind of action they hold.
        private const int MaxTemplates = 100;
        private const int MaxFields = 1_000;

        private readonly Dictionary<string, List<JsonElement>> _byName = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (Dictionary<string, JsonElement> Fields, long Bytes)> _merged = new(StringComparer.Ordinal);
        private readonly DecodeBudget _budget;

        internal Templates(JsonElement[] templates, DecodeBudget budget)
        {
            _budget = budget;
            if (templates.Length > MaxTemplates)
            {
                throw new CorruptDataException("C2PA", 0, $"An actions assertion holds more than {MaxTemplates} templates.");
            }

            int fields = 0;
            foreach (JsonElement template in templates)
            {
                if (Text(template, "action") is not string name)
                {
                    continue;
                }

                foreach (JsonProperty property in template.EnumerateObject())
                {
                    fields += 1 + (property.Name is "parameters" or "templateParameters" && property.Value.ValueKind == JsonValueKind.Object
                        ? property.Value.GetPropertyCount()
                        : 0);
                }

                if (fields > MaxFields)
                {
                    throw new CorruptDataException("C2PA", 0, $"The templates of an actions assertion hold more than {MaxFields} fields.");
                }

                if (!_byName.TryGetValue(name, out List<JsonElement>? list))
                {
                    _byName[name] = list = [];
                }

                list.Add(template);
            }
        }

        internal (Dictionary<string, JsonElement> Fields, long Bytes) For(string? name)
        {
            string key = name is not null && _byName.ContainsKey(name) ? name : "*";
            if (_merged.TryGetValue(key, out (Dictionary<string, JsonElement> Fields, long Bytes) done))
            {
                return done;
            }

            Dictionary<string, JsonElement> fields = new(StringComparer.Ordinal);
            foreach (string match in key == "*" ? (string[])["*"] : ["*", key])
            {
                foreach (JsonElement template in _byName.GetValueOrDefault(match) ?? [])
                {
                    Overlay(fields, template, _budget);
                }
            }

            long bytes = 0;
            foreach (JsonElement field in fields.Values)
            {
                bytes += JsonMarshal.GetRawUtf8Value(field).Length;
            }

            return _merged[key] = (fields, bytes);
        }
    }

    private static void Overlay(Dictionary<string, JsonElement> merged, JsonElement source, DecodeBudget budget)
    {
        if (source.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (JsonProperty property in source.EnumerateObject())
        {
            string name = property.Name == "templateParameters" ? "parameters" : property.Name;
            merged[name] = name == "parameters" && merged.TryGetValue(name, out JsonElement old) && old.ValueKind == JsonValueKind.Object
                && property.Value.ValueKind == JsonValueKind.Object
                    ? MergeObjects(old, property.Value, budget)
                    : property.Value;
        }
    }

    private static JsonElement MergeObjects(JsonElement under, JsonElement over, DecodeBudget budget)
    {
        if (over.GetPropertyCount() == 0)
        {
            return under;
        }

        Dictionary<string, JsonElement> all = new(StringComparer.Ordinal);
        foreach (JsonProperty property in under.EnumerateObject())
        {
            all[property.Name] = property.Value;
        }

        foreach (JsonProperty property in over.EnumerateObject())
        {
            all[property.Name] = property.Value;
        }

        System.Buffers.ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            foreach ((string name, JsonElement element) in all)
            {
                writer.WritePropertyName(name);
                element.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        budget.Merge(buffer.WrittenCount);
        Utf8JsonReader reader = new(buffer.WrittenSpan, new JsonReaderOptions { MaxDepth = Cbor.MaxDepth + 8 });
        return JsonElement.ParseValue(ref reader);
    }

    private static C2paAction Action(
        Dictionary<string, JsonElement> fields, int agents, Func<int, C2paGenerator> shared, DecodeBudget budget)
    {
        fields.TryGetValue("parameters", out JsonElement parameters);
        C2paGenerator? agent = null;
        if (fields.TryGetValue("softwareAgent", out JsonElement own))
        {
            // Version 1 names the agent with a string.
            agent = own.ValueKind == JsonValueKind.String ? new C2paGenerator { Name = own.GetString(), Value = own } : Generator(own);
        }
        else if (fields.TryGetValue("softwareAgentIndex", out JsonElement index) && index.ValueKind == JsonValueKind.Number
            && index.TryGetInt32(out int at) && at >= 0 && at < agents)
        {
            agent = shared(at);
        }

        List<C2paHashedUri> ingredients = [];
        if (parameters.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonElement reference in List(parameters, "ingredients", budget))
            {
                Add(ingredients, reference);
            }

            if (parameters.TryGetProperty("ingredient", out JsonElement single))
            {
                Add(ingredients, single);
            }
        }

        List<C2paRegion> changes = [];
        if (fields.TryGetValue("changes", out JsonElement regions) && regions.ValueKind == JsonValueKind.Array)
        {
            budget.Take(regions.GetArrayLength());
            foreach (JsonElement region in regions.EnumerateArray())
            {
                changes.Add(Region(region, budget));
            }
        }

        return new C2paAction
        {
            Action = Field(fields, "action"),
            // 16.4.1.4.3: "when" stands for a start and an end at the same time.
            When = Time(fields, "when"),
            WhenStart = Time(fields, "whenStart") ?? Time(fields, "when"),
            WhenEnd = Time(fields, "whenEnd") ?? Time(fields, "when"),
            SoftwareAgent = agent,
            Description = Field(fields, "description") ?? Text(parameters, "description"),
            DigitalSourceType = Field(fields, "digitalSourceType"),
            Reason = Field(fields, "reason"),
            Ingredients = ingredients,
            Parameters = parameters,
            Changes = changes,
        };
    }

    private static C2paIngredientAssertion Ingredient(C2paAssertionContent content, JsonElement value) =>
        new(content)
        {
            Title = Text(value, "dc:title"),
            Format = Text(value, "dc:format"),
            Relationship = Text(value, "relationship"),
            InstanceId = Text(value, "instanceID"),
            DocumentId = Text(value, "documentID"),
            ActiveManifest = HashedUri(value, "activeManifest") ?? HashedUri(value, "c2pa_manifest"),
            ClaimSignature = HashedUri(value, "claimSignature"),
            Thumbnail = HashedUri(value, "thumbnail"),
            DataReference = HashedUri(value, "data"),
            DigitalSourceType = Text(value, "digitalSourceType"),
            Description = Text(value, "description"),
            InformationalUri = Text(value, "informationalURI") ?? Text(value, "informational_URI"),
        };

    private static C2paAlternativeContentAssertion Alternative(C2paAssertionContent content, JsonElement value)
    {
        value.TryGetProperty("parameters", out JsonElement parameters);
        int? part = parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("multiAssetPartIndex", out JsonElement index)
            && index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out int n)
                ? n
                : null;
        return new C2paAlternativeContentAssertion(content)
        {
            Representation = Text(value, "type"),
            MultiAssetPartIndex = part,
            EmbeddedImage = HashedUri(parameters, "embeddedOriginalPreservationImage"),
        };
    }

    private static C2paSoftBindingAssertion SoftBinding(C2paAssertionContent content, JsonElement value, DecodeBudget budget)
    {
        List<C2paSoftBindingBlock> blocks = [];
        foreach (JsonElement block in List(value, "blocks", budget))
        {
            C2paRegion? region = block.ValueKind == JsonValueKind.Object && block.TryGetProperty("scope", out JsonElement scope)
                && scope.ValueKind == JsonValueKind.Object && scope.TryGetProperty("region", out JsonElement r)
                    ? Region(r, budget)
                    : null;
            blocks.Add(new C2paSoftBindingBlock(Base64(block, "value"), region));
        }

        return new C2paSoftBindingAssertion(content) { Algorithm = Text(value, "alg"), Blocks = blocks };
    }

    private static C2paTimeStampAssertion TimeStamps(C2paAssertionContent content, JsonElement value, DecodeBudget budget)
    {
        budget.Take(value.GetPropertyCount());
        Dictionary<string, ReadOnlyMemory<byte>> tokens = new(StringComparer.Ordinal);
        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String && property.Value.TryGetBytesFromBase64(out byte[]? token))
            {
                tokens[property.Name] = token;
            }
        }

        return new C2paTimeStampAssertion(content) { Tokens = tokens };
    }

    private static C2paAiDisclosureAssertion AiDisclosure(C2paAssertionContent content, JsonElement value, DecodeBudget budget)
    {
        value.TryGetProperty("contentProfile", out JsonElement profile);
        List<string> domains = [];
        foreach (JsonElement domain in List(value, "scientificDomain", budget))
        {
            if (domain.ValueKind == JsonValueKind.String)
            {
                domains.Add(domain.GetString()!);
            }
        }

        return new C2paAiDisclosureAssertion(content)
        {
            ModelType = Text(value, "modelType"),
            ModelName = Text(value, "modelName"),
            ModelIdentifier = Text(value, "modelIdentifier"),
            HumanOversightLevel = Text(profile, "humanOversightLevel"),
            ScientificDomains = domains,
        };
    }

    private static C2paTrainingMiningAssertion TrainingMining(C2paAssertionContent content, JsonElement value, DecodeBudget budget)
    {
        JsonElement entries = value.TryGetProperty("entries", out JsonElement inner) && inner.ValueKind == JsonValueKind.Object ? inner : value;
        List<C2paTrainingMiningEntry> list = [];
        budget.Take(entries.GetPropertyCount());
        foreach (JsonProperty property in entries.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Object && property.Value.TryGetProperty("use", out _))
            {
                list.Add(new C2paTrainingMiningEntry(property.Name, Text(property.Value, "use"), Text(property.Value, "constraint_info")));
            }
        }

        return new C2paTrainingMiningAssertion(content) { Entries = list };
    }

    private static C2paAssetTypeAssertion AssetType(C2paAssertionContent content, JsonElement value, DecodeBudget budget)
    {
        List<C2paAssetType> types = [];
        foreach (JsonElement type in List(value, "types", budget))
        {
            types.Add(new C2paAssetType(Text(type, "type"), Text(type, "version")));
        }

        return new C2paAssetTypeAssertion(content) { Format = Text(value, "dc:format"), Types = types };
    }

    private static C2paRegion Region(JsonElement value, DecodeBudget budget)
    {
        List<C2paRange> ranges = [];
        foreach (JsonElement range in List(value, "region", budget))
        {
            C2paShape? shape = range.ValueKind == JsonValueKind.Object && range.TryGetProperty("shape", out JsonElement s)
                && s.ValueKind == JsonValueKind.Object
                    ? Shape(s, budget)
                    : null;
            ranges.Add(new C2paRange { Type = Text(range, "type"), Shape = shape, Value = range });
        }

        return new C2paRegion
        {
            Ranges = ranges,
            Name = Text(value, "name"),
            Identifier = Text(value, "identifier"),
            Type = Text(value, "type"),
            Description = Text(value, "description"),
        };
    }

    private static C2paShape Shape(JsonElement value, DecodeBudget budget)
    {
        List<(double, double)> vertices = [];
        foreach (JsonElement point in List(value, "vertices", budget))
        {
            if (Point(point) is { } p)
            {
                vertices.Add(p);
            }
        }

        value.TryGetProperty("origin", out JsonElement origin);
        return new C2paShape
        {
            Type = Text(value, "type"),
            Unit = Text(value, "unit"),
            Origin = Point(origin),
            Width = Number(value, "width"),
            Height = Number(value, "height"),
            Inside = Bool(value, "inside") ?? true,
            Vertices = vertices,
        };
    }

    private static (double X, double Y)? Point(JsonElement value) =>
        Number(value, "x") is double x && Number(value, "y") is double y ? (x, y) : null;

    internal static C2paGenerator Generator(JsonElement value) =>
        new()
        {
            Name = Text(value, "name"),
            Version = Text(value, "version"),
            OperatingSystem = Text(value, "operating_system"),
            SpecVersion = Text(value, "specVersion"),
            Icon = HashedUri(value, "icon"),
            Value = value,
        };

    internal static C2paHashedUri? HashedUri(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement reference) ? HashedUri(reference) : null;

    internal static C2paHashedUri? HashedUri(JsonElement value) =>
        Text(value, "url") is string url ? new C2paHashedUri(url, Text(value, "alg"), Base64(value, "hash")) : null;

    private static void Add(List<C2paHashedUri> list, JsonElement reference)
    {
        if (HashedUri(reference) is C2paHashedUri uri)
        {
            list.Add(uri);
        }
    }

    internal static JsonElement[] Array(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out JsonElement array) || array.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        JsonElement[] items = new JsonElement[array.GetArrayLength()];
        int i = 0;
        foreach (JsonElement item in array.EnumerateArray())
        {
            items[i++] = item;
        }

        return items;
    }

    // Array for entries that are decoded into objects: they are counted before anything is made of them.
    internal static JsonElement[] List(JsonElement value, string name, DecodeBudget budget)
    {
        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement array) && array.ValueKind == JsonValueKind.Array)
        {
            budget.Take(array.GetArrayLength());
        }

        return Array(value, name);
    }

    internal static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement text) && text.ValueKind == JsonValueKind.String
            ? text.GetString()
            : null;

    private static string? Field(Dictionary<string, JsonElement> fields, string name) =>
        fields.TryGetValue(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool? Bool(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement flag)
            && flag.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? flag.GetBoolean()
                : null;

    private static double? Number(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement number)
            && number.ValueKind == JsonValueKind.Number && number.TryGetDouble(out double d)
                ? d
                : null;

    private static ReadOnlyMemory<byte> Base64(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out JsonElement text)
            && text.ValueKind == JsonValueKind.String && text.TryGetBytesFromBase64(out byte[]? bytes)
                ? bytes
                : default;

    private static ReadOnlyMemory<byte>[] Bytes(JsonElement value, string name, DecodeBudget budget)
    {
        List<ReadOnlyMemory<byte>> list = [];
        foreach (JsonElement item in List(value, name, budget))
        {
            if (item.ValueKind == JsonValueKind.String && item.TryGetBytesFromBase64(out byte[]? bytes))
            {
                list.Add(bytes);
            }
        }

        return [.. list];
    }

    // A time is a date/time string (CBOR tag 0), or a map with a value and a time stamp type (8.9).
    private static DateTimeOffset? Time(Dictionary<string, JsonElement> fields, string name)
    {
        if (!fields.TryGetValue(name, out JsonElement value))
        {
            return null;
        }

        string? text = value.ValueKind == JsonValueKind.String ? value.GetString() : Text(value, "value");
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset time) ? time : null;
    }
}
