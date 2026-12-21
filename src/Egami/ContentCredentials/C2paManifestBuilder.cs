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
