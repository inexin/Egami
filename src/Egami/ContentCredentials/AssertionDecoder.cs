using System.Globalization;
using System.Text.Json;

namespace Egami.ContentCredentials;

/// <summary>
/// Fills the typed assertion classes from their JSON form. It reads what is there and leaves the rest unset: validators do not
/// check assertions against the schemas (C2PA specification 8.5).
/// </summary>
internal static class AssertionDecoder
{
    internal static C2paAssertion Decode(C2paAssertionContent content)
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
            "c2pa.actions" => Actions(content, value),
            "c2pa.ingredient" => Ingredient(content, value),
            "c2pa.alternative-content-representation" => Alternative(content, value),
            "c2pa.soft-binding" => SoftBinding(content, value),
            "c2pa.time-stamp" => TimeStamps(content, value),
            "c2pa.certificate-status" => new C2paCertificateStatusAssertion(content) { OcspResponses = Bytes(value, "ocspVals") },
            "c2pa.ai-disclosure" => AiDisclosure(content, value),
            "c2pa.training-mining" or "cawg.training-mining" => TrainingMining(content, value),
            "c2pa.asset-type" => AssetType(content, value),
            "stds.exif" or "stds.iptc" or "stds.iptc.photo-metadata" or "stds.schema-org" or "stds.schema-org.CreativeWork" =>
                new C2paMetadataAssertion(content),
            _ when type.EndsWith(".metadata", StringComparison.Ordinal) || type.EndsWith(".metadata.ingredient", StringComparison.Ordinal) =>
                new C2paMetadataAssertion(content),
            _ => plain,
        };
    }

    private static C2paActionsAssertion Actions(C2paAssertionContent content, JsonElement value)
    {
        List<C2paAction> actions = [];
        JsonElement[] templates = Array(value, "templates");
        JsonElement[] agents = Array(value, "softwareAgents");
        foreach (JsonElement item in Array(value, "actions"))
        {
            actions.Add(Action(Merge(item, templates), agents));
        }

        return new C2paActionsAssertion(content) { Actions = actions, AllActionsIncluded = Bool(value, "allActionsIncluded") };
    }

    // 16.4.1.6.1: a consumer takes the template's values and overlays the action's own, and treats templateParameters as
    // parameters. A template for "*" applies to every action, and one for the action's name after it.
    private static Dictionary<string, JsonElement> Merge(JsonElement action, JsonElement[] templates)
    {
        Dictionary<string, JsonElement> merged = new(StringComparer.Ordinal);
        string? name = Text(action, "action");
        if (templates.Length > 0)
        {
            foreach (string? match in (string?[])["*", name])
            {
                foreach (JsonElement template in templates)
                {
                    if (match is not null && Text(template, "action") == match)
                    {
                        Overlay(merged, template);
                    }
                }
            }
        }

        Overlay(merged, action);
        return merged;
    }

    private static void Overlay(Dictionary<string, JsonElement> merged, JsonElement source)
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
                    ? MergeObjects(old, property.Value)
                    : property.Value;
        }
    }

    private static JsonElement MergeObjects(JsonElement under, JsonElement over)
    {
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

        Utf8JsonReader reader = new(buffer.WrittenSpan, new JsonReaderOptions { MaxDepth = Cbor.MaxDepth + 8 });
        return JsonElement.ParseValue(ref reader);
    }

    private static C2paAction Action(Dictionary<string, JsonElement> fields, JsonElement[] agents)
    {
        fields.TryGetValue("parameters", out JsonElement parameters);
        C2paGenerator? agent = null;
        if (fields.TryGetValue("softwareAgent", out JsonElement own))
        {
            // Version 1 names the agent with a string.
            agent = own.ValueKind == JsonValueKind.String ? new C2paGenerator { Name = own.GetString(), Value = own } : Generator(own);
        }
        else if (fields.TryGetValue("softwareAgentIndex", out JsonElement index) && index.ValueKind == JsonValueKind.Number
            && index.TryGetInt32(out int at) && at >= 0 && at < agents.Length)
        {
            agent = Generator(agents[at]);
        }

        List<C2paHashedUri> ingredients = [];
        if (parameters.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonElement reference in Array(parameters, "ingredients"))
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
            foreach (JsonElement region in regions.EnumerateArray())
            {
                changes.Add(Region(region));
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

    private static C2paSoftBindingAssertion SoftBinding(C2paAssertionContent content, JsonElement value)
    {
        List<C2paSoftBindingBlock> blocks = [];
        foreach (JsonElement block in Array(value, "blocks"))
        {
            C2paRegion? region = block.ValueKind == JsonValueKind.Object && block.TryGetProperty("scope", out JsonElement scope)
                && scope.ValueKind == JsonValueKind.Object && scope.TryGetProperty("region", out JsonElement r)
                    ? Region(r)
                    : null;
            blocks.Add(new C2paSoftBindingBlock(Base64(block, "value"), region));
        }

        return new C2paSoftBindingAssertion(content) { Algorithm = Text(value, "alg"), Blocks = blocks };
    }

    private static C2paTimeStampAssertion TimeStamps(C2paAssertionContent content, JsonElement value)
    {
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

    private static C2paAiDisclosureAssertion AiDisclosure(C2paAssertionContent content, JsonElement value)
    {
        value.TryGetProperty("contentProfile", out JsonElement profile);
        List<string> domains = [];
        foreach (JsonElement domain in Array(value, "scientificDomain"))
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

    private static C2paTrainingMiningAssertion TrainingMining(C2paAssertionContent content, JsonElement value)
    {
        JsonElement entries = value.TryGetProperty("entries", out JsonElement inner) && inner.ValueKind == JsonValueKind.Object ? inner : value;
        List<C2paTrainingMiningEntry> list = [];
        foreach (JsonProperty property in entries.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.Object && property.Value.TryGetProperty("use", out _))
            {
                list.Add(new C2paTrainingMiningEntry(property.Name, Text(property.Value, "use"), Text(property.Value, "constraint_info")));
            }
        }

        return new C2paTrainingMiningAssertion(content) { Entries = list };
    }

    private static C2paAssetTypeAssertion AssetType(C2paAssertionContent content, JsonElement value)
    {
        List<C2paAssetType> types = [];
        foreach (JsonElement type in Array(value, "types"))
        {
            types.Add(new C2paAssetType(Text(type, "type"), Text(type, "version")));
        }

        return new C2paAssetTypeAssertion(content) { Format = Text(value, "dc:format"), Types = types };
    }

    internal static C2paRegion Region(JsonElement value)
    {
        List<C2paRange> ranges = [];
        foreach (JsonElement range in Array(value, "region"))
        {
            C2paShape? shape = range.ValueKind == JsonValueKind.Object && range.TryGetProperty("shape", out JsonElement s)
                && s.ValueKind == JsonValueKind.Object
                    ? Shape(s)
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

    private static C2paShape Shape(JsonElement value)
    {
        List<(double, double)> vertices = [];
        foreach (JsonElement point in Array(value, "vertices"))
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

    private static ReadOnlyMemory<byte>[] Bytes(JsonElement value, string name)
    {
        List<ReadOnlyMemory<byte>> list = [];
        foreach (JsonElement item in Array(value, name))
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
