using System.Text.Json;

namespace Egami.ContentCredentials;

/// <summary>How an assertion's content is stored.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public enum C2paContentType
{
    /// <summary>A CBOR content box.</summary>
    Cbor,

    /// <summary>A JSON content box.</summary>
    Json,

    /// <summary>An embedded file: a description box and a binary data box.</summary>
    EmbeddedFile,

    /// <summary>A UUID content box, holding a custom format.</summary>
    Uuid,

    /// <summary>Anything else.</summary>
    Other,
}

/// <summary>
/// One assertion of a manifest: a labelled statement about the asset. The standard assertions of the C2PA specification have
/// their own classes, such as <see cref="C2paActionsAssertion"/>; every other keeps its <see cref="Value"/> or <see cref="Data"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public class C2paAssertion
{
    internal C2paAssertion(C2paAssertionContent content)
    {
        Label = content.Label;
        ContentType = content.ContentType;
        Data = content.Data;
        BoxData = content.BoxData;
        Value = content.Value;
        (Type, Version, Instance) = SplitLabel(content.Label);
    }

    /// <summary>Gets the label, such as <c>c2pa.ingredient.v3__1</c>.</summary>
    public string Label { get; }

    /// <summary>Gets the label without its version and instance number, such as <c>c2pa.ingredient</c>.</summary>
    public string Type { get; }

    /// <summary>Gets the version the label names, 1 when it names none.</summary>
    public int Version { get; }

    /// <summary>Gets the instance number the label ends with (<c>__1</c>), 0 for the first.</summary>
    public int Instance { get; }

    /// <summary>Gets how the content is stored.</summary>
    public C2paContentType ContentType { get; }

    /// <summary>Gets the content box's bytes: CBOR, JSON or an embedded file's bytes.</summary>
    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>Gets the assertion's superbox content, which hashed URIs hash.</summary>
    public ReadOnlyMemory<byte> BoxData { get; }

    /// <summary>
    /// Gets CBOR or JSON content as JSON, with CBOR byte strings as Base64 text and tags as their content; undefined for other
    /// content and for content that is not well-formed.
    /// </summary>
    public JsonElement Value { get; }

    private static (string Type, int Version, int Instance) SplitLabel(string label)
    {
        int instance = 0;
        int mark = label.LastIndexOf("__", StringComparison.Ordinal);
        if (mark > 0)
        {
            string tail = label[(mark + 2)..];
            int dot = tail.IndexOf('.', StringComparison.Ordinal);
            if (int.TryParse(dot < 0 ? tail : tail[..dot], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n))
            {
                instance = n;
                label = dot < 0 ? label[..mark] : string.Concat(label.AsSpan(0, mark), tail.AsSpan(dot));
            }
        }

        int version = 1;
        int lastDot = label.LastIndexOf('.');
        if (lastDot > 0 && label.Length > lastDot + 2 && label[lastDot + 1] == 'v'
            && int.TryParse(label.AsSpan(lastDot + 2), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int v))
        {
            version = v;
            label = label[..lastDot];
        }

        return (label, version, instance);
    }
}

/// <summary>The parts an assertion is built from.</summary>
internal readonly record struct C2paAssertionContent(
    string Label, C2paContentType ContentType, ReadOnlyMemory<byte> Data, ReadOnlyMemory<byte> BoxData, JsonElement Value);

/// <summary>A region of an asset (C2PA specification 16.9.2), made of one or more ranges.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paRegion
{
    /// <summary>Gets the ranges.</summary>
    public IReadOnlyList<C2paRange> Ranges { get; init; } = [];

    /// <summary>Gets the name for people.</summary>
    public string? Name { get; init; }

    /// <summary>Gets the identifier for software.</summary>
    public string? Identifier { get; init; }

    /// <summary>Gets the type of region.</summary>
    public string? Type { get; init; }

    /// <summary>Gets the description.</summary>
    public string? Description { get; init; }
}

/// <summary>One range of a region: <c>spatial</c>, <c>temporal</c>, <c>frame</c>, <c>textual</c> or <c>identified</c>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paRange
{
    /// <summary>Gets the kind of range.</summary>
    public string? Type { get; init; }

    /// <summary>Gets the shape of a spatial range.</summary>
    public C2paShape? Shape { get; init; }

    /// <summary>Gets the whole range, for the parts that have no property here.</summary>
    public JsonElement Value { get; init; }
}

/// <summary>The shape of a spatial range: <c>rectangle</c>, <c>circle</c> or <c>polygon</c>.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paShape
{
    /// <summary>Gets the kind of shape.</summary>
    public string? Type { get; init; }

    /// <summary>Gets the unit of the coordinates, <c>pixel</c> or <c>percent</c>.</summary>
    public string? Unit { get; init; }

    /// <summary>Gets the starting point.</summary>
    public (double X, double Y)? Origin { get; init; }

    /// <summary>Gets the width of a rectangle or the diameter of a circle.</summary>
    public double? Width { get; init; }

    /// <summary>Gets the height of a rectangle.</summary>
    public double? Height { get; init; }

    /// <summary>Gets whether the region is the inside of the shape; the default is inside.</summary>
    public bool Inside { get; init; } = true;

    /// <summary>Gets the other points of a polygon.</summary>
    public IReadOnlyList<(double X, double Y)> Vertices { get; init; } = [];
}

/// <summary>One action of an actions assertion (C2PA specification 16.4.1), with its template's values merged in.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paAction
{
    /// <summary>Gets the action's name, such as <c>c2pa.created</c>.</summary>
    public string? Action { get; init; }

    /// <summary>Gets when the action happened, when it names one time.</summary>
    public DateTimeOffset? When { get; init; }

    /// <summary>Gets when the action started, or the lower bound of that time; <see cref="When"/> when the action names only that.</summary>
    public DateTimeOffset? WhenStart { get; init; }

    /// <summary>Gets when the action ended, or the upper bound of that time; <see cref="When"/> when the action names only that.</summary>
    public DateTimeOffset? WhenEnd { get; init; }

    /// <summary>Gets the software or hardware that did it, from the action or from the assertion's list.</summary>
    public C2paGenerator? SoftwareAgent { get; init; }

    /// <summary>Gets the description.</summary>
    public string? Description { get; init; }

    /// <summary>Gets the digital source type, an IPTC or C2PA URI.</summary>
    public string? DigitalSourceType { get; init; }

    /// <summary>Gets why the action was done; redactions have one.</summary>
    public string? Reason { get; init; }

    /// <summary>Gets the ingredient assertions the action acted on.</summary>
    public IReadOnlyList<C2paHashedUri> Ingredients { get; init; } = [];

    /// <summary>Gets the parameters, custom ones included; undefined when there are none.</summary>
    public JsonElement Parameters { get; init; }

    /// <summary>Gets the regions the action changed.</summary>
    public IReadOnlyList<C2paRegion> Changes { get; init; } = [];
}

/// <summary>An actions assertion (<c>c2pa.actions</c>, deprecated, or <c>c2pa.actions.v2</c>).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paActionsAssertion : C2paAssertion
{
    internal C2paActionsAssertion(C2paAssertionContent content)
        : base(content)
    {
    }

    /// <summary>Gets the actions in order.</summary>
    public IReadOnlyList<C2paAction> Actions { get; internal init; } = [];

    /// <summary>Gets whether the generator says these are all the actions.</summary>
    public bool? AllActionsIncluded { get; internal init; }
}

/// <summary>An ingredient assertion: a file the asset was made from (C2PA specification 16.5).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paIngredientAssertion : C2paAssertion
{
    internal C2paIngredientAssertion(C2paAssertionContent content)
        : base(content)
    {
    }

    /// <summary>Gets the title (<c>dc:title</c>).</summary>
    public string? Title { get; internal init; }

    /// <summary>Gets the media type (<c>dc:format</c>).</summary>
    public string? Format { get; internal init; }

    /// <summary>Gets <c>parentOf</c>, <c>componentOf</c> or <c>inputTo</c>.</summary>
    public string? Relationship { get; internal init; }

    /// <summary>Gets the identifier of the ingredient.</summary>
    public string? InstanceId { get; internal init; }

    /// <summary>Gets the XMP document identifier (versions 1 and 2).</summary>
    public string? DocumentId { get; internal init; }

    /// <summary>Gets the reference to the ingredient's manifest (<c>activeManifest</c>, or <c>c2pa_manifest</c> before version 3).</summary>
    public C2paHashedUri? ActiveManifest { get; internal init; }

    /// <summary>Gets the reference to the ingredient's claim signature.</summary>
    public C2paHashedUri? ClaimSignature { get; internal init; }

    /// <summary>Gets the reference to the thumbnail.</summary>
    public C2paHashedUri? Thumbnail { get; internal init; }

    /// <summary>Gets the reference to the ingredient's data.</summary>
    public C2paHashedUri? DataReference { get; internal init; }

    /// <summary>Gets the digital source type of an ingredient without a manifest.</summary>
    public string? DigitalSourceType { get; internal init; }

    /// <summary>Gets the description.</summary>
    public string? Description { get; internal init; }

    /// <summary>Gets the URI of a page about the ingredient.</summary>
    public string? InformationalUri { get; internal init; }

    /// <summary>Gets the manifest of this store that <see cref="ActiveManifest"/> points at, or <see langword="null"/>.</summary>
    public C2paManifest? Manifest { get; internal set; }
}

/// <summary>
/// A metadata assertion (<c>c2pa.metadata</c>, a label ending in <c>.metadata</c>, or the deprecated <c>stds.exif</c>,
/// <c>stds.iptc</c> and <c>stds.schema-org</c> ones): JSON-LD in <see cref="C2paAssertion.Value"/>.
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paMetadataAssertion : C2paAssertion
{
    internal C2paMetadataAssertion(C2paAssertionContent content)
        : base(content)
    {
    }

    /// <summary>Gets a property, such as <c>exif:DateTimeOriginal</c>.</summary>
    /// <param name="name">The property's name with its prefix.</param>
    /// <param name="value">The value.</param>
    /// <returns>Whether the assertion has it.</returns>
    public bool TryGetProperty(string name, out JsonElement value)
    {
        value = default;
        return Value.ValueKind == JsonValueKind.Object && Value.TryGetProperty(name, out value);
    }
}

/// <summary>A thumbnail, icon or other embedded file assertion.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paEmbeddedDataAssertion : C2paAssertion
{
    internal C2paEmbeddedDataAssertion(C2paAssertionContent content)
        : base(content)
    {
    }

    /// <summary>Gets the media type, such as <c>image/jpeg</c>.</summary>
    public string? MediaType { get; internal init; }

    /// <summary>Gets the file name.</summary>
    public string? FileName { get; internal init; }

    /// <summary>Gets whether this is a thumbnail of the asset or of an ingredient.</summary>
    public bool IsThumbnail => Type.StartsWith("c2pa.thumbnail.", StringComparison.Ordinal);
}

/// <summary>An alternative content representation assertion (16.6.2), such as an original preservation image.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paAlternativeContentAssertion : C2paAssertion
{
    internal C2paAlternativeContentAssertion(C2paAssertionContent content)
        : base(content)
    {
    }

    /// <summary>Gets the kind of representation, such as <c>exif.originalPreservationImage</c>.</summary>
    public string? Representation { get; internal init; }

    /// <summary>Gets the index of the part of a multi-asset hash that holds it.</summary>
    public int? MultiAssetPartIndex { get; internal init; }

    /// <summary>Gets the reference to the embedded copy.</summary>
    public C2paHashedUri? EmbeddedImage { get; internal init; }
}

/// <summary>One block of a soft binding: a watermark or fingerprint value and where it applies.</summary>
/// <param name="Value">The value, in the algorithm's format.</param>
/// <param name="Region">The region it was computed over, or <see langword="null"/> for the whole asset.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed record C2paSoftBindingBlock(ReadOnlyMemory<byte> Value, C2paRegion? Region);

/// <summary>A soft binding assertion (<c>c2pa.soft-binding</c>): invisible watermarks or fingerprints.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paSoftBindingAssertion : C2paAssertion
{
    internal C2paSoftBindingAssertion(C2paAssertionContent content)
        : base(content)
    {
    }

    /// <summary>Gets the algorithm's name.</summary>
    public string? Algorithm { get; internal init; }

    /// <summary>Gets the blocks.</summary>
    public IReadOnlyList<C2paSoftBindingBlock> Blocks { get; internal init; } = [];
}

/// <summary>A time stamp assertion (<c>c2pa.time-stamp</c>): time stamp tokens (RFC 3161) for manifests of the store.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paTimeStampAssertion : C2paAssertion
{
    internal C2paTimeStampAssertion(C2paAssertionContent content)
        : base(content)
    {
    }

    /// <summary>Gets each token by the label of the manifest it stamps. They are not checked.</summary>
    public IReadOnlyDictionary<string, ReadOnlyMemory<byte>> Tokens { get; internal init; } = new Dictionary<string, ReadOnlyMemory<byte>>();
}

/// <summary>A certificate status assertion (<c>c2pa.certificate-status</c>): stored OCSP responses.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paCertificateStatusAssertion : C2paAssertion
{
    internal C2paCertificateStatusAssertion(C2paAssertionContent content)
        : base(content)
    {
    }

    /// <summary>Gets the responses (RFC 6960). They are not checked.</summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> OcspResponses { get; internal init; } = [];
}

/// <summary>An AI disclosure assertion (<c>c2pa.ai-disclosure</c>).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paAiDisclosureAssertion : C2paAssertion
{
    internal C2paAiDisclosureAssertion(C2paAssertionContent content)
        : base(content)
    {
    }

    /// <summary>Gets the type of model, such as <c>c2pa.types.model.pytorch</c>.</summary>
    public string? ModelType { get; internal init; }

    /// <summary>Gets the model's name.</summary>
    public string? ModelName { get; internal init; }

    /// <summary>Gets the model's identifier.</summary>
    public string? ModelIdentifier { get; internal init; }

    /// <summary>Gets how much a person was involved, such as <c>human_validated</c>.</summary>
    public string? HumanOversightLevel { get; internal init; }

    /// <summary>Gets the scientific domains, arXiv categories.</summary>
    public IReadOnlyList<string> ScientificDomains { get; internal init; } = [];
}

/// <summary>One entry of a training and data mining assertion.</summary>
/// <param name="Name">The use it is about, such as <c>c2pa.ai_training</c>.</param>
/// <param name="Use"><c>allowed</c>, <c>notAllowed</c> or <c>constrained</c>.</param>
/// <param name="ConstraintInfo">What the constraint is.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed record C2paTrainingMiningEntry(string Name, string? Use, string? ConstraintInfo);

/// <summary>
/// A training and data mining assertion (<c>c2pa.training-mining</c> of earlier versions of the specification, or
/// <c>cawg.training-mining</c>).
/// </summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paTrainingMiningAssertion : C2paAssertion
{
    internal C2paTrainingMiningAssertion(C2paAssertionContent content)
        : base(content)
    {
    }

    /// <summary>Gets the entries.</summary>
    public IReadOnlyList<C2paTrainingMiningEntry> Entries { get; internal init; } = [];
}

/// <summary>A type of an asset.</summary>
/// <param name="Type">The type, such as <c>c2pa.types.dataset</c>.</param>
/// <param name="Version">Its version.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed record C2paAssetType(string? Type, string? Version);

/// <summary>An asset type assertion (<c>c2pa.asset-type.v2</c>, or the deprecated <c>c2pa.asset-type</c>).</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paAssetTypeAssertion : C2paAssertion
{
    internal C2paAssetTypeAssertion(C2paAssertionContent content)
        : base(content)
    {
    }

    /// <summary>Gets the media type (<c>dc:format</c>).</summary>
    public string? Format { get; internal init; }

    /// <summary>Gets the types.</summary>
    public IReadOnlyList<C2paAssetType> Types { get; internal init; } = [];
}
