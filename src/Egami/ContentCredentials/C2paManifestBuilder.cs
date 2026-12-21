using System.Text;
using System.Text.Json;

namespace Egami.ContentCredentials;

/// <summary>How an ingredient relates to the asset that uses it (C2PA 16.5.3).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign-ingredient"/>
/// </example>
public enum C2paRelationship
{
    /// <summary>The asset is a component of the new asset: it was placed into it.</summary>
    ComponentOf,

    /// <summary>The asset was input to a process, such as a model, that led to the new asset.</summary>
    InputTo,
}

/// <summary>
/// An asset used to make the one being signed besides the file itself, such as a photo placed in a composition. Its Content
/// Credentials are checked, its manifests are copied into the new manifest store and the new manifest records what the check
/// found (C2PA 16.5.13). The file being signed is the parent ingredient and needs no <see cref="C2paIngredient"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign-ingredient"/>
/// </example>
public sealed class C2paIngredient
{
    private C2paIngredient(string? path, ReadOnlyMemory<byte> data, C2paRelationship relationship, string? title)
    {
        Path = path;
        Data = data;
        Relationship = relationship;
        Title = title;
    }

    /// <summary>Gets the ingredient's relationship to the new asset.</summary>
    public C2paRelationship Relationship { get; }

    /// <summary>Gets or sets the ingredient's name, recorded as its <c>dc:title</c>. A file's name is the default.</summary>
    public string? Title { get; set; }

    internal string? Path { get; }

    internal ReadOnlyMemory<byte> Data { get; }

    /// <summary>Describes an ingredient that is a file. The file is read when the manifest is signed.</summary>
    /// <param name="path">The file's path.</param>
    /// <param name="relationship">How the file relates to the new asset.</param>
    /// <returns>The ingredient.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    public static C2paIngredient FromFile(string path, C2paRelationship relationship = C2paRelationship.ComponentOf)
    {
        ArgumentNullException.ThrowIfNull(path);
        return new C2paIngredient(path, default, relationship, System.IO.Path.GetFileName(path));
    }

    /// <summary>Describes an ingredient that is a file in memory.</summary>
    /// <param name="data">The file. It is not copied, so don't change it before the manifest is signed.</param>
    /// <param name="relationship">How the file relates to the new asset.</param>
    /// <param name="title">The ingredient's name, or <see langword="null"/> for none.</param>
    /// <returns>The ingredient.</returns>
    public static C2paIngredient FromData(ReadOnlyMemory<byte> data, C2paRelationship relationship = C2paRelationship.ComponentOf, string? title = null) =>
        new(null, data, relationship, title);
}

/// <summary>
/// One action of the <c>c2pa.actions.v2</c> assertion (C2PA 16.4.1): what was done to the asset, and when, with what and why.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign"/>
/// </example>
public sealed class C2paActionEntry
{
    /// <summary>Creates an action.</summary>
    /// <param name="action">Its name: one of <see cref="C2paActionName"/> or an entity-specific name such as <c>com.fabrikam.gaussianBlur</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="action"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    public C2paActionEntry(string action)
    {
        ArgumentException.ThrowIfNullOrEmpty(action);
        Action = action;
    }

    /// <summary>Gets the action's name.</summary>
    public string Action { get; }

    /// <summary>Gets when the action took place, or <see langword="null"/> for unknown. It is the claim generator's own statement, not a trusted time.</summary>
    public DateTimeOffset? When { get; init; }

    /// <summary>Gets the software or hardware that did the action, when it is not the claim generator itself.</summary>
    public C2paGenerator? SoftwareAgent { get; init; }

    /// <summary>Gets a sentence about what the action did, most useful for custom actions.</summary>
    public string? Description { get; init; }

    /// <summary>Gets the action's <c>digitalSourceType</c>, one of <see cref="C2paDigitalSourceType"/>.</summary>
    public string? DigitalSourceType { get; init; }

    /// <summary>Gets why the action was done, such as <c>c2pa.PII.present</c> for a redaction.</summary>
    public string? Reason { get; init; }

    /// <summary>
    /// Gets the action's parameters: text, numbers, <see cref="bool"/>, bytes, <see cref="DateTimeOffset"/>, and nested
    /// dictionaries with text keys and sequences of those. Custom keys need a namespace such as <c>com.litware.someField</c>.
    /// </summary>
    public IDictionary<string, object?>? Parameters { get; init; }

    /// <summary>Gets the component ingredients the action places, as <see cref="C2paManifestBuilder.Ingredients"/> holds them.</summary>
    public IList<C2paIngredient> Ingredients { get; } = [];
}

/// <summary>
/// What goes into the manifest a signature makes: the actions taken, the ingredients, any other assertions and the claim
/// generator. The manifest's other assertions (the actions that open or create the asset, the parent ingredient, the hard
/// binding to the file) are written by Egami.
/// </summary>
/// <remarks>
/// A file that holds Content Credentials is the parent of the new manifest: its active manifest becomes a
/// <c>c2pa.ingredient.v3</c> assertion with the validation result, its manifests are kept in the new store, and the actions
/// begin with <c>c2pa.opened</c>. A file with none becomes a parent without a manifest. To declare a file a new creation
/// instead, set <see cref="DigitalSourceType"/>.
/// </remarks>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="sign"/>
/// </example>
public sealed class C2paManifestBuilder
{
    private readonly List<(string Label, bool IsJson, byte[] Data)> _assertions = [];

    /// <summary>Gets or sets the new asset's name, recorded as the claim's <c>dc:title</c>.</summary>
    public string? Title { get; set; }

    /// <summary>Gets or sets the parent's name, recorded as its ingredient's <c>dc:title</c>. A file path's name is the default.</summary>
    public string? ParentTitle { get; set; }

    /// <summary>
    /// Gets or sets the claim generator, the software that signs: your application. When it is <see langword="null"/> the
    /// generator is Egami and its version. The specification version is added when you leave it out.
    /// </summary>
    public C2paGenerator? Generator { get; set; }

    /// <summary>
    /// Gets or sets the source type to declare the file a new creation (<c>c2pa.created</c>, C2PA 16.4.1.2) with one of
    /// <see cref="C2paDigitalSourceType"/>, instead of the opening of an existing asset. The file must hold no Content Credentials.
    /// </summary>
    public string? DigitalSourceType { get; set; }

    /// <summary>
    /// Gets or sets whether <see cref="Actions"/> lists everything done to the asset (<c>allActionsIncluded</c>, C2PA
    /// 16.4.1.3). An empty list is always taken to be complete: the file was opened and saved again, nothing else.
    /// </summary>
    public bool AllActionsIncluded { get; set; }

    /// <summary>Gets the actions to record after the one that opens or creates the asset, which Egami adds.</summary>
    public IList<C2paActionEntry> Actions { get; } = [];

    /// <summary>Gets the other assets used, besides the parent.</summary>
    public IList<C2paIngredient> Ingredients { get; } = [];

    internal IReadOnlyList<(string Label, bool IsJson, byte[] Data)> CustomAssertions => _assertions;

    /// <summary>A copy that can be added to without changing the caller's builder: same title, actions, ingredients and assertions.</summary>
    internal C2paManifestBuilder Clone()
    {
        C2paManifestBuilder copy = new()
        {
            Title = Title,
            ParentTitle = ParentTitle,
            Generator = Generator,
            DigitalSourceType = DigitalSourceType,
            AllActionsIncluded = AllActionsIncluded,
        };
        foreach (C2paActionEntry action in Actions)
        {
            copy.Actions.Add(action);
        }

        foreach (C2paIngredient ingredient in Ingredients)
        {
            copy.Ingredients.Add(ingredient);
        }

        copy._assertions.AddRange(_assertions);
        return copy;
    }

    /// <summary>The ingredients of the builder and of its actions, each once, the builder's own first.</summary>
    internal IReadOnlyList<C2paIngredient> AllIngredients()
    {
        List<C2paIngredient> all = [];
        foreach (C2paIngredient ingredient in Ingredients.Concat(Actions.SelectMany(a => a.Ingredients)))
        {
            if (!all.Contains(ingredient))
            {
                all.Add(ingredient);
            }
        }

        return all;
    }

    /// <summary>Adds an assertion of your own with CBOR you have encoded.</summary>
    /// <param name="label">The assertion's label, such as <c>com.fabrikam.review</c>. A label used twice gets the suffix <c>__1</c> and so on.</param>
    /// <param name="cbor">One CBOR data item.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentException">The label cannot be a JUMBF label or belongs to an assertion Egami writes (actions, ingredients, hard bindings), or the bytes are not one well-formed CBOR item.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="label"/> is <see langword="null"/>.</exception>
    public C2paManifestBuilder AddAssertion(string label, ReadOnlyMemory<byte> cbor)
    {
        CheckLabel(label);
        bool good;
        try
        {
            good = Cbor.IsWellFormed(cbor.Span);
        }
        catch (CorruptDataException)
        {
            good = false;
        }

        if (!good)
        {
            throw new ArgumentException("The bytes are not one well-formed CBOR data item.", nameof(cbor));
        }

        _assertions.Add((label, false, cbor.ToArray()));
        return this;
    }

    /// <summary>Adds an assertion of your own from values written as CBOR in the core deterministic form.</summary>
    /// <param name="label">The assertion's label, such as <c>com.fabrikam.review</c>. A label used twice gets the suffix <c>__1</c> and so on.</param>
    /// <param name="value">The assertion's map: text keys with text, numbers, <see cref="bool"/>, bytes, <see cref="DateTimeOffset"/>, nested dictionaries or sequences as values.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentException">The label cannot be a JUMBF label or belongs to an assertion Egami writes, or a value is of a type that has no CBOR form.</exception>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public C2paManifestBuilder AddAssertion(string label, IDictionary<string, object?> value)
    {
        CheckLabel(label);
        ArgumentNullException.ThrowIfNull(value);
        _assertions.Add((label, false, CborWriter.Encode(value)));
        return this;
    }

    /// <summary>Adds an assertion of your own whose data is JSON, stored in a JSON content box.</summary>
    /// <param name="label">The assertion's label. A label used twice gets the suffix <c>__1</c> and so on.</param>
    /// <param name="json">The JSON text.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentException">The label cannot be a JUMBF label or belongs to an assertion Egami writes, or the text is not JSON.</exception>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public C2paManifestBuilder AddJsonAssertion(string label, string json)
    {
        CheckLabel(label);
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
        }
        catch (JsonException e)
        {
            throw new ArgumentException("The text is not JSON.", nameof(json), e);
        }

        _assertions.Add((label, true, new UTF8Encoding(false).GetBytes(json)));
        return this;
    }

    /// <summary>
    /// Adds an AI disclosure assertion (<c>c2pa.ai-disclosure</c>, C2PA 16.8.2): which model was used and how much a person
    /// oversaw its output.
    /// </summary>
    /// <param name="modelType">The type of model, a value of C2PA table 8 such as <c>c2pa.types.model.pytorch</c>.</param>
    /// <param name="modelName">The model's human-readable name, or <see langword="null"/>.</param>
    /// <param name="modelIdentifier">The model's unique identifier, such as a package URL, or <see langword="null"/>.</param>
    /// <param name="humanOversightLevel">One of <see cref="C2paOversightLevel"/>, or <see langword="null"/> to leave it out.</param>
    /// <param name="scientificDomains">arXiv categories such as <c>cs.AI</c> or <c>physics.optics</c>, or <see langword="null"/>.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentException">A value is empty or is not one the specification allows.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="modelType"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="assertion-builders"/>
    /// </example>
    public C2paManifestBuilder AddAiDisclosure(
        string modelType, string? modelName = null, string? modelIdentifier = null, string? humanOversightLevel = null,
        IEnumerable<string>? scientificDomains = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(modelType);
        CborMap map = new();
        map.Add("modelType", modelType);
        if (modelName is not null)
        {
            ArgumentException.ThrowIfNullOrEmpty(modelName);
            map.Add("modelName", modelName);
        }

        if (modelIdentifier is not null)
        {
            ArgumentException.ThrowIfNullOrEmpty(modelIdentifier);
            map.Add("modelIdentifier", modelIdentifier);
        }

        if (humanOversightLevel is not null)
        {
            if (humanOversightLevel is not (C2paOversightLevel.FullyAutonomous or C2paOversightLevel.PromptGuided or C2paOversightLevel.HumanValidated))
            {
                throw new ArgumentException($"\"{humanOversightLevel}\" is not a human oversight level of C2PA 16.8.2.4: use one of C2paOversightLevel.", nameof(humanOversightLevel));
            }

            CborMap profile = new();
            profile.Add("humanOversightLevel", humanOversightLevel);
            map.Add("contentProfile", profile);
        }

        if (scientificDomains is not null)
        {
            string[] domains = [.. scientificDomains];
            foreach (string domain in domains)
            {
                if (!ScientificDomain.IsMatch(domain))
                {
                    throw new ArgumentException($"\"{domain}\" is not an arXiv category such as \"cs.AI\".", nameof(scientificDomains));
                }
            }

            if (domains.Length > 0)
            {
                map.Add("scientificDomain", domains.Select(d => (object)d).ToArray());
            }
        }

        _assertions.Add(("c2pa.ai-disclosure", false, CborWriter.Encode(map)));
        return this;
    }

    /// <summary>
    /// Adds a training and data mining assertion (<c>cawg.training-mining</c> of the CAWG Training and Data Mining Assertion
    /// specification 1.1, which took over from C2PA 1.x's <c>c2pa.training-mining</c>): what the owner allows done with the
    /// asset. Readers, Egami's included, understand both labels.
    /// </summary>
    /// <param name="entries">
    /// One entry for each use you say something about: its <see cref="C2paTrainingMiningEntry.Name"/> (one of the four in
    /// <see cref="C2paTrainingUse"/>, or a custom use named in your own namespace, such as <c>com.example.summaries</c>),
    /// whether it is allowed, and what the constraint is. A constrained use counts as not allowed to a reader that does not know
    /// better.
    /// </param>
    /// <param name="legacyLabel">
    /// Whether to write the label <c>c2pa.training-mining</c> of C2PA 1.x for readers that know only that, with entry names of the
    /// <c>c2pa.</c> prefix (<c>c2pa.ai_training</c>) in place of the <c>cawg.</c> ones.
    /// </param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentException">There are no entries, a name is repeated, is not a label, or begins with a prefix that is reserved (<c>cawg.</c> but for the four uses, and <c>c2pa.</c> unless <paramref name="legacyLabel"/> is set), a use is not one of <see cref="C2paTrainingUse"/>, or a constraint is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="entries"/> is <see langword="null"/>.</exception>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="assertion-builders"/>
    /// </example>
    public C2paManifestBuilder AddTrainingMining(IEnumerable<C2paTrainingMiningEntry> entries, bool legacyLabel = false)
    {
        ArgumentNullException.ThrowIfNull(entries);
        CborMap all = new();
        HashSet<string> names = new(StringComparer.Ordinal);
        foreach (C2paTrainingMiningEntry entry in entries)
        {
            ArgumentNullException.ThrowIfNull(entry, nameof(entries));
            ArgumentException.ThrowIfNullOrEmpty(entry.Name);
            CheckTrainingName(entry.Name, legacyLabel);
            if (!names.Add(entry.Name))
            {
                throw new ArgumentException($"\"{entry.Name}\" is named twice.", nameof(entries));
            }

            if (entry.Use is not (C2paTrainingUse.Allowed or C2paTrainingUse.NotAllowed or C2paTrainingUse.Constrained))
            {
                throw new ArgumentException($"The use of \"{entry.Name}\" is \"{entry.Use}\": say allowed, notAllowed or constrained (C2paTrainingUse).", nameof(entries));
            }

            if (entry.ConstraintInfo is { Length: 0 })
            {
                throw new ArgumentException($"The constraint of \"{entry.Name}\" is empty: leave it out, or say what it is.", nameof(entries));
            }

            CborMap value = new();
            value.Add("use", entry.Use);
            if (entry.ConstraintInfo is not null)
            {
                value.Add("constraint_info", entry.ConstraintInfo);
            }

            all.Add(entry.Name, value);
        }

        if (names.Count == 0)
        {
            throw new ArgumentException("A training and data mining assertion has an entry for at least one use.", nameof(entries));
        }

        CborMap map = new();
        map.Add("entries", all);
        _assertions.Add((legacyLabel ? "c2pa.training-mining" : "cawg.training-mining", false, CborWriter.Encode(map)));
        return this;
    }

    // CAWG training and data mining 1.1, 3.1: the four uses, and custom ones that follow the label syntax of the C2PA specification;
    // the prefix cawg. is reserved for later versions of that specification, and c2pa. belongs to the C2PA's own (1.x) uses.
    private static void CheckTrainingName(string name, bool legacy)
    {
        bool known = name is C2paTrainingUse.AiGenerativeTraining or C2paTrainingUse.AiInference or C2paTrainingUse.AiTraining or C2paTrainingUse.DataMining;
        if (!UseName.IsMatch(name))
        {
            throw new ArgumentException($"\"{name}\" cannot be the name of a use: it is words of letters, digits, \"-\" and \"_\" joined by dots, as in com.example.summaries.", nameof(name));
        }

        if (name.StartsWith("cawg.", StringComparison.Ordinal) && !known)
        {
            throw new ArgumentException($"\"{name}\" is not one of the four uses of the specification, and the prefix cawg. is reserved for it. Name a custom use in your own namespace.", nameof(name));
        }

        if (known && legacy)
        {
            throw new ArgumentException($"\"{name}\" is a name of the current label: the c2pa.training-mining of C2PA 1.x names its uses c2pa.ai_training, c2pa.data_mining and so on.", nameof(name));
        }

        if (name.StartsWith("c2pa.", StringComparison.Ordinal) && !legacy)
        {
            throw new ArgumentException($"\"{name}\" is a use of C2PA 1.x, written with legacyLabel. Use the cawg. names or one in your own namespace.", nameof(name));
        }
    }

    /// <summary>
    /// Adds a metadata assertion (<c>c2pa.metadata</c>, C2PA 16.6.8.3), in the JSON-LD form of XMP that Appendix C describes:
    /// values of the common XMP, Dublin Core, IPTC, Exif and Photoshop schemas that the signer vouches for.
    /// </summary>
    /// <param name="fields">The values by their prefixed XMP names, such as <c>dc:creator</c> or <c>exif:ExposureTime</c>, with text, numbers, <see cref="bool"/>, or lists of those. The <c>@context</c> is written from the prefixes used.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentException">There are no fields, a name has no prefix or one outside the schemas of Appendix C, or a value has no JSON form.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="fields"/> is <see langword="null"/>.</exception>
    /// <remarks>Which fields of each schema Appendix C allows is not checked: a field it leaves out is accepted here.</remarks>
    /// <example>
    /// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentialsSigning.cs" region="assertion-builders"/>
    /// </example>
    public C2paManifestBuilder AddMetadata(IReadOnlyDictionary<string, object?> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (fields.Count == 0)
        {
            throw new ArgumentException("A metadata assertion has at least one field.", nameof(fields));
        }

        SortedDictionary<string, string> context = new(StringComparer.Ordinal);
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            foreach ((string name, object? value) in fields)
            {
                int colon = name.IndexOf(':', StringComparison.Ordinal);
                if (colon <= 0 || colon == name.Length - 1 || !MetadataSchemas.TryGetValue(name[..colon], out string? ns))
                {
                    throw new ArgumentException($"\"{name}\" is not a field of a schema of C2PA Appendix C, written prefix:Name (such as dc:title).", nameof(fields));
                }

                context[name[..colon]] = ns;
                writer.WritePropertyName(name);
                WriteJson(writer, value, name);
            }

            writer.WriteEndObject();
        }

        using MemoryStream document = new();
        using (Utf8JsonWriter writer = new(document))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("@context");
            foreach ((string prefix, string ns) in context)
            {
                writer.WriteString(prefix, ns);
            }

            writer.WriteEndObject();
            using JsonDocument body = JsonDocument.Parse(buffer.ToArray());
            foreach (JsonProperty property in body.RootElement.EnumerateObject())
            {
                property.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        _assertions.Add(("c2pa.metadata", true, document.ToArray()));
        return this;
    }

    private static void WriteJson(Utf8JsonWriter writer, object? value, string name)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case int or long or short or byte or sbyte or ushort or uint:
                writer.WriteNumberValue(Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case ulong big:
                writer.WriteNumberValue(big);
                break;
            case float or double or decimal:
                writer.WriteNumberValue(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case DateTimeOffset moment:
                writer.WriteStringValue(moment.ToString("yyyy-MM-dd'T'HH:mm:sszzz", System.Globalization.CultureInfo.InvariantCulture));
                break;
            case System.Collections.IEnumerable list:
                writer.WriteStartObject();
                writer.WriteStartArray("@list");
                foreach (object? item in list)
                {
                    WriteJson(writer, item, name);
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
                break;
            default:
                throw new ArgumentException($"The value of \"{name}\" is a {value.GetType().Name}, which has no JSON form here.", nameof(value));
        }
    }

    private static readonly System.Text.RegularExpressions.Regex UseName =
        new("^[A-Za-z0-9_-]+(\\.[A-Za-z0-9_-]+)+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static readonly System.Text.RegularExpressions.Regex ScientificDomain =
        new("^[A-Za-z0-9-]+(\\.[A-Za-z0-9-]+)+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // The schemas of C2PA Appendix C tables 14 and 15, by the prefix XMP gives them.
    private static readonly Dictionary<string, string> MetadataSchemas = new(StringComparer.Ordinal)
    {
        ["xmp"] = "http://ns.adobe.com/xap/1.0/",
        ["xmpMM"] = "http://ns.adobe.com/xap/1.0/mm/",
        ["xmpTPg"] = "http://ns.adobe.com/xap/1.0/t/pg/",
        ["crs"] = "http://ns.adobe.com/camera-raw-settings/1.0/",
        ["pdf"] = "http://ns.adobe.com/pdf/1.3/",
        ["dc"] = "http://purl.org/dc/elements/1.1/",
        ["Iptc4xmpCore"] = "http://iptc.org/std/Iptc4xmpCore/1.0/xmlns/",
        ["Iptc4xmpExt"] = "http://iptc.org/std/Iptc4xmpExt/2008-02-29/",
        ["exif"] = "http://ns.adobe.com/exif/1.0/",
        ["exifEX"] = "http://cipa.jp/exif/1.0/",
        ["photoshop"] = "http://ns.adobe.com/photoshop/1.0/",
        ["tiff"] = "http://ns.adobe.com/tiff/1.0/",
        ["xmpDM"] = "http://ns.adobe.com/xmp/1.0/DynamicMedia/",
        ["plus"] = "http://ns.useplus.org/ldf/xmp/1.0/",
    };

    private static void CheckLabel(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        if (!JumbfWriter.IsValidLabel(label))
        {
            throw new ArgumentException($"\"{label}\" cannot be a JUMBF label.", nameof(label));
        }

        // Egami writes these itself, so the claim holds exactly one of each kind (16.4.1.2, 12.2.1).
        if (label.StartsWith("c2pa.actions", StringComparison.Ordinal) || label.StartsWith("c2pa.ingredient", StringComparison.Ordinal)
            || label.StartsWith("c2pa.hash.", StringComparison.Ordinal))
        {
            throw new ArgumentException($"\"{label}\" is an assertion Egami writes: use the builder's actions and ingredients.", nameof(label));
        }
    }
}
