using System.Text.Json;

namespace Egami.ContentCredentials;

/// <summary>The kind of a manifest.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public enum C2paManifestKind
{
    /// <summary>A standard manifest (<c>c2ma</c>, or the deprecated <c>c2md</c>), which binds itself to the file's content.</summary>
    Standard,

    /// <summary>An update manifest (<c>c2um</c>), which adds to an earlier manifest without changing the content.</summary>
    Update,
}

/// <summary>One manifest of a store: a set of assertions, the claim that lists them and the claim's signature.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paManifest
{
    internal C2paManifest(
        string label, C2paManifestKind kind, bool compressed, C2paClaim? claim, IReadOnlyList<C2paAssertion> assertions,
        ReadOnlyMemory<byte> signature, ReadOnlyMemory<byte> data, IReadOnlyList<C2paStatus> status)
    {
        Label = label;
        Kind = kind;
        IsCompressed = compressed;
        Claim = claim;
        Assertions = assertions;
        SignatureData = signature;
        Data = data;
        Status = status;
    }

    /// <summary>Gets the label, which names the manifest in URIs.</summary>
    public string Label { get; }

    /// <summary>Gets whether this is a standard or an update manifest.</summary>
    public C2paManifestKind Kind { get; }

    /// <summary>Gets whether the store holds the manifest Brotli-compressed.</summary>
    public bool IsCompressed { get; }

    /// <summary>Gets the claim, or <see langword="null"/> when it is missing or unreadable (the <see cref="Status"/> says which).</summary>
    public C2paClaim? Claim { get; }

    /// <summary>Gets the assertions of the assertion store, in order.</summary>
    public IReadOnlyList<C2paAssertion> Assertions { get; }

    /// <summary>Gets the claim signature, the CBOR of a COSE_Sign1 structure, as stored. It is not checked.</summary>
    public ReadOnlyMemory<byte> SignatureData { get; }

    /// <summary>The signature box's content, which a claim signature reference hashes.</summary>
    internal ReadOnlyMemory<byte> SignatureBoxData { get; init; }

    /// <summary>The content of each box of the deprecated data box store, by label, which older hashed URIs name.</summary>
    internal IReadOnlyDictionary<string, ReadOnlyMemory<byte>> DataBoxes { get; init; } =
        new Dictionary<string, ReadOnlyMemory<byte>>();

    /// <summary>Gets the manifest's superbox content as the store holds it, compressed when <see cref="IsCompressed"/>.</summary>
    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>Gets what was wrong with this manifest, such as <c>claim.malformed</c>.</summary>
    public IReadOnlyList<C2paStatus> Status { get; }

    private Dictionary<string, C2paAssertion?>? _byLabel;

    /// <summary>Gets the assertion with a label, or <see langword="null"/> when there is none, or more than one.</summary>
    /// <param name="label">The label, such as <c>c2pa.actions.v2</c> or <c>c2pa.ingredient.v3__1</c>.</param>
    /// <returns>The assertion.</returns>
    public C2paAssertion? FindAssertion(string label)
    {
        ArgumentNullException.ThrowIfNull(label);
        if (_byLabel is not { } index)
        {
            index = new Dictionary<string, C2paAssertion?>(StringComparer.Ordinal);
            foreach (C2paAssertion assertion in Assertions)
            {
                // A label that occurs twice names nothing.
                index[assertion.Label] = index.ContainsKey(assertion.Label) ? null : assertion;
            }

            _byLabel = index;
        }

        return index.GetValueOrDefault(label);
    }
}

/// <summary>A reference to part of the manifest store, or to external data, with a hash of it.</summary>
/// <param name="Url">The URI, such as <c>self#jumbf=c2pa.assertions/c2pa.actions</c>.</param>
/// <param name="Algorithm">The hash algorithm, such as <c>sha256</c>, or <see langword="null"/> to take the claim's.</param>
/// <param name="Hash">The hash.</param>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed record C2paHashedUri(string Url, string? Algorithm, ReadOnlyMemory<byte> Hash);

/// <summary>The software or hardware that made a claim or did an action.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paGenerator
{
    /// <summary>Gets the name, or <see langword="null"/> when the data has none.</summary>
    public string? Name { get; init; }

    /// <summary>Gets the version.</summary>
    public string? Version { get; init; }

    /// <summary>Gets the operating system it ran on.</summary>
    public string? OperatingSystem { get; init; }

    /// <summary>Gets the C2PA specification version the generator says it followed.</summary>
    public string? SpecVersion { get; init; }

    /// <summary>Gets the reference to its icon.</summary>
    public C2paHashedUri? Icon { get; init; }

    /// <summary>Gets all of it, custom fields included.</summary>
    public JsonElement Value { get; init; }
}

/// <summary>The claim of a manifest (C2PA specification, clause 10): the assertions, the generator and the signature's place.</summary>
/// <example>
/// <code language="csharp" source="../../../tests/Egami.DocSamples/ContentCredentials.cs" region="assertions"/>
/// </example>
public sealed class C2paClaim
{
    internal C2paClaim(int version, JsonElement value, ReadOnlyMemory<byte> data)
    {
        Version = version;
        Value = value;
        Data = data;
    }

    /// <summary>Gets 2 for a <c>c2pa.claim.v2</c>, or 1 for the deprecated <c>c2pa.claim</c>.</summary>
    public int Version { get; }

    /// <summary>Gets the whole claim, unknown fields included.</summary>
    public JsonElement Value { get; }

    /// <summary>Gets the claim's CBOR as stored.</summary>
    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>Gets the identifier of this version of the asset (<c>instanceID</c>).</summary>
    public string? InstanceId { get; internal init; }

    /// <summary>Gets the asset's title (<c>dc:title</c>).</summary>
    public string? Title { get; internal init; }

    /// <summary>Gets the asset's media type (<c>dc:format</c>), which only version 1 claims have.</summary>
    public string? Format { get; internal init; }

    /// <summary>Gets the User-Agent style generator string of a version 1 claim (<c>claim_generator</c>).</summary>
    public string? ClaimGenerator { get; internal init; }

    /// <summary>Gets the generator details (<c>claim_generator_info</c>): one for version 2, any number for version 1.</summary>
    public IReadOnlyList<C2paGenerator> GeneratorInfo { get; internal init; } = [];

    /// <summary>Gets the URI of the claim signature.</summary>
    public string? SignatureUri { get; internal init; }

    /// <summary>Gets the hash algorithm the claim's references use unless they name their own.</summary>
    public string? Algorithm { get; internal init; }

    /// <summary>Gets the soft binding algorithm (<c>alg_soft</c>).</summary>
    public string? SoftBindingAlgorithm { get; internal init; }

    /// <summary>Gets the assertions the signer made itself (<c>created_assertions</c>), or a version 1 claim's <c>assertions</c>.</summary>
    public IReadOnlyList<C2paHashedUri> CreatedAssertions { get; internal init; } = [];

    /// <summary>Gets the assertions given to the generator by others (<c>gathered_assertions</c>).</summary>
    public IReadOnlyList<C2paHashedUri> GatheredAssertions { get; internal init; } = [];

    /// <summary>Gets the URIs of the assertions this claim says were redacted.</summary>
    public IReadOnlyList<string> RedactedAssertions { get; internal init; } = [];
}
