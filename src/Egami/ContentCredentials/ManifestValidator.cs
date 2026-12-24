using System.Security.Cryptography;
using System.Text.Json;

namespace Egami.ContentCredentials;

/// <summary>
/// Validates one manifest's claim and assertions (C2PA 14.6 and 14.10, and the rules of ingredient assertions, 14.11.3.2):
/// hashed URIs, redaction, what a manifest of its kind must and must not hold, actions and references.
/// </summary>
internal sealed class ManifestValidator
{
    private const string Assertions = "c2pa.assertions/";

    // The redaction content box's user type (14.10.3).
    private static readonly Guid Redaction = new("caa98eee-9d4d-f80e-86ad-4dffca263973");

    private readonly C2paManifestStore _store;
    private readonly C2paManifest _manifest;
    private readonly IReadOnlySet<string> _redacted;
    private readonly List<C2paStatus> _status;
    private readonly string _uri;
    private readonly BoxHashes _hashes;
    private readonly HashSet<C2paStatus> _seen;
    private HashSet<C2paAssertion>? _created;
    private List<C2paAssertion>? _firstActions;
    private bool? _hasSoftBinding;

    internal ManifestValidator(
        C2paManifestStore store, C2paManifest manifest, IReadOnlySet<string> redacted, List<C2paStatus> status, BoxHashes hashes)
    {
        _hashes = hashes;
        _seen = [.. status];
        _store = store;
        _manifest = manifest;
        _redacted = redacted;
        _status = status;
        _uri = "self#jumbf=/c2pa/" + manifest.Label;
    }

    /// <summary>Writes a URI that may be relative to a manifest as one from the store.</summary>
    internal static string Absolute(C2paManifest from, string url)
    {
        const string prefix = "self#jumbf=";
        return url.StartsWith(prefix, StringComparison.Ordinal) && !url.StartsWith(prefix + "/", StringComparison.Ordinal)
            ? prefix + "/c2pa/" + from.Label + "/" + url[prefix.Length..]
            : url;
    }

    internal static HashAlgorithmName? Hash(string? name) => name switch
    {
        "sha256" => HashAlgorithmName.SHA256,
        "sha384" => HashAlgorithmName.SHA384,
        "sha512" => HashAlgorithmName.SHA512,
        _ => null,
    };

    /// <summary>Returns the assertions a claim's references name, in their order.</summary>
    internal static IEnumerable<C2paAssertion> Referenced(C2paManifest manifest, IReadOnlyList<C2paHashedUri> references)
    {
        string prefix = "self#jumbf=/c2pa/" + manifest.Label + "/" + Assertions;
        foreach (C2paHashedUri reference in references)
        {
            string url = Absolute(manifest, reference.Url);
            if (url.StartsWith(prefix, StringComparison.Ordinal) && manifest.FindAssertion(url[prefix.Length..]) is { } assertion)
            {
                yield return assertion;
            }
        }
    }

    internal void Validate()
    {
        if (_manifest.Claim is not C2paClaim claim)
        {
            return;
        }

        CheckReferences(claim);
        CheckRedactions(claim);

        // 14.6.2: the icon of the claim generator is a reference like any other.
        foreach (C2paGenerator generator in claim.GeneratorInfo)
        {
            if (generator.Icon is C2paHashedUri icon && icon.Url.StartsWith("self#jumbf=", StringComparison.Ordinal))
            {
                CheckHashedUri(Absolute(_manifest, icon.Url), icon.Hash.ToArray(), icon.Algorithm ?? claim.Algorithm);
            }
        }

        foreach (C2paAssertion assertion in _manifest.Assertions)
        {
            if (!_redacted.Contains(UriOf(assertion)) && assertion.Value.ValueKind == JsonValueKind.Object)
            {
                CheckAssertion(claim, assertion);
            }
        }

        if (_manifest.Kind == C2paManifestKind.Update)
        {
            CheckUpdateManifest();
        }
        else
        {
            CheckStandardManifest(claim);
        }

        CheckAlternativeContent();
    }

    private string UriOf(C2paAssertion assertion) => _uri + "/" + Assertions + assertion.Label;

    private void Add(string code, string uri, string explanation)
    {
        C2paStatus added = new(code, uri, explanation);
        if (_seen.Add(added))
        {
            _status.Add(added);
        }
    }

    // 14.10.4.1: every reference of the claim, and every assertion of the store.
    private void CheckReferences(C2paClaim claim)
    {
        HashSet<string> referenced = new(StringComparer.Ordinal);
        string mine = _uri + "/" + Assertions;
        foreach (C2paHashedUri reference in claim.CreatedAssertions.Concat(claim.GatheredAssertions))
        {
            string url = Absolute(_manifest, reference.Url);
            bool inside = url.StartsWith(mine, StringComparison.Ordinal);
            string? label = inside ? url[mine.Length..] : null;
            if (label is not null)
            {
                referenced.Add(label);
            }

            if (_redacted.Contains(url))
            {
                if (label is not null && (label.StartsWith("c2pa.actions", StringComparison.Ordinal)))
                {
                    Add("assertion.action.redacted", url, "An actions assertion was redacted.");
                }

                continue;
            }

            if (!inside)
            {
                Add("assertion.outsideManifest", url, "A claim refers to an assertion outside its manifest.");
                continue;
            }

            if (_manifest.FindAssertion(label!) is not C2paAssertion assertion)
            {
                Add("assertion.missing", url, "An assertion the claim refers to is not there.");
                continue;
            }

            if (Hash(reference.Algorithm ?? claim.Algorithm) is not HashAlgorithmName algorithm)
            {
                Add("algorithm.unsupported", url, "No hash algorithm that C2PA allows is named.");
            }
            else if (_hashes.Matches(algorithm, assertion.BoxData, reference.Hash))
            {
                Add("assertion.hashedURI.match", url, "The assertion matches its hash.");
            }
            else
            {
                Add("assertion.hashedURI.mismatch", url, "The assertion does not match its hash.");
            }
        }

        foreach (C2paAssertion assertion in _manifest.Assertions)
        {
            if (!referenced.Contains(assertion.Label))
            {
                Add("assertion.undeclared", UriOf(assertion), "The claim does not refer to the assertion.");
            }
        }
    }

    private void CheckRedactions(C2paClaim claim)
    {
        foreach (string redacted in claim.RedactedAssertions)
        {
            if (Absolute(_manifest, redacted).StartsWith(_uri + "/", StringComparison.Ordinal))
            {
                Add("assertion.selfRedacted", Absolute(_manifest, redacted), "A claim redacts an assertion of its own.");
            }
        }
    }

    private void CheckAssertion(C2paClaim claim, C2paAssertion assertion)
    {
        string uri = UriOf(assertion);
        JsonElement value = assertion.Value;
        if (value.TryGetProperty("metadata", out JsonElement metadata) && Time(metadata, "processStart") is DateTimeOffset start
            && Time(metadata, "processEnd") is DateTimeOffset end && start > end)
        {
            Add("assertion.metadata.malformed", uri, "processStart is after processEnd.");
        }

        // Other assertions have no fields this specification gives a meaning to.
        if (!assertion.Type.StartsWith("c2pa.", StringComparison.Ordinal))
        {
            return;
        }

        CheckHashedUris(claim, assertion);
        switch (assertion.Type)
        {
            case "c2pa.actions":
                CheckActions(claim, assertion);
                break;
            case "c2pa.ingredient":
                CheckIngredient(assertion);
                break;
            case "c2pa.cloud-data":
                CheckCloudData(assertion);
                break;
            case "c2pa.external-reference":
                CheckExternalReference(assertion);
                break;
            case "c2pa.linked-resource-integrity":
                CheckLinkedResources(claim, assertion);
                break;
        }
    }

    // 14.10.4.3: every hashed URI in a standard assertion that points into the store.
    private void CheckHashedUris(C2paClaim claim, C2paAssertion assertion)
    {
        bool alternative = assertion.Type == "c2pa.alternative-content-representation";

        void Walk(JsonElement value, string? algorithm, string? name)
        {
            if (value.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in value.EnumerateArray())
                {
                    Walk(item, algorithm, name);
                }

                return;
            }

            if (value.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            string? url = AssertionDecoder.Text(value, "url");
            algorithm = AssertionDecoder.Text(value, "alg") ?? algorithm;
            if (url is not null && url.StartsWith("self#jumbf=", StringComparison.Ordinal))
            {
                CheckHashedUri(Absolute(_manifest, url), ReferenceHash(value), algorithm ?? claim.Algorithm);
                return;
            }

            if (url is null && name is "thumbnail" or "icon" or "activeManifest" && value.TryGetProperty("hash", out _))
            {
                Add("hashedURI.missing", UriOf(assertion), "A reference has no URI.");
                return;
            }

            foreach (JsonProperty property in value.EnumerateObject())
            {
                if (property.Name is "activeManifest" or "c2pa_manifest" or "claimSignature" or "validationResults" or "validationStatus"
                    or "externalResources" || (alternative && property.Name == "embeddedOriginalPreservationImage"))
                {
                    continue;
                }

                Walk(property.Value, algorithm, property.Name);
            }
        }

        Walk(assertion.Value, null, null);
    }

    // The hash is a byte string; early claim generators wrote it as an array of its bytes, which is read the same way.
    private static byte[]? ReferenceHash(JsonElement reference)
    {
        if (!reference.TryGetProperty("hash", out JsonElement hash) || hash.ValueKind != JsonValueKind.Array)
        {
            return HashFields.Bytes(reference, "hash");
        }

        byte[] bytes = new byte[hash.GetArrayLength()];
        int i = 0;
        foreach (JsonElement item in hash.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetByte(out bytes[i++]))
            {
                return null;
            }
        }

        return bytes;
    }

    private void CheckHashedUri(string url, byte[]? hash, string? algorithm)
    {
        if (_redacted.Contains(url))
        {
            return;
        }

        if (Target(url) is not ReadOnlyMemory<byte> box)
        {
            Add("hashedURI.missing", url, "A reference does not lead to anything in the store.");
        }
        else if (Hash(algorithm) is not HashAlgorithmName name)
        {
            Add("algorithm.unsupported", url, "No hash algorithm that C2PA allows is named.");
        }
        else if (hash is null || !_hashes.Matches(name, box, hash))
        {
            Add("hashedURI.mismatch", url, "A reference's hash does not match what it refers to.");
        }
    }

    // The content of the box a URI names: an assertion, a manifest, a signature or an old data box.
    private ReadOnlyMemory<byte>? Target(string url)
    {
        if (_store.Resolve(_manifest, url) switch
        {
            C2paAssertion assertion => assertion.BoxData,
            C2paManifest manifest => manifest.Data,
            _ => (ReadOnlyMemory<byte>?)null,
        } is { } found)
        {
            return found;
        }

        const string prefix = "self#jumbf=/c2pa/";
        if (!url.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        string[] parts = url[prefix.Length..].Split('/');
        if (parts.Length < 2 || _store.FindManifest(parts[0]) is not C2paManifest owner)
        {
            return null;
        }

        // Not a switch or conditional expression: there a null is taken for an empty ReadOnlyMemory, not for none.
        if (parts is [_, "c2pa.signature"] && !owner.SignatureData.IsEmpty)
        {
            return owner.SignatureBoxData;
        }

        if (parts is [_, "c2pa.databoxes", var label] && owner.DataBoxes.TryGetValue(label, out ReadOnlyMemory<byte> box))
        {
            return box;
        }

        return null;
    }

    private static DateTimeOffset? Time(JsonElement value, string name) =>
        AssertionDecoder.Text(value, name) is string text
        && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset time)
            ? time
            : null;

    private HashSet<C2paAssertion> Created(C2paClaim claim) => _created ??= [.. Referenced(_manifest, claim.CreatedAssertions)];

    // 14.10.4.2.4.
    private void CheckActions(C2paClaim claim, C2paAssertion assertion)
    {
        string uri = UriOf(assertion);
        void Malformed(string explanation) => Add("assertion.action.malformed", uri, explanation);
        if (!assertion.Value.TryGetProperty("actions", out JsonElement actions) || actions.ValueKind != JsonValueKind.Array)
        {
            Malformed("The assertion has no list of actions.");
            return;
        }

        bool second = assertion.Version >= 2;
        List<C2paAssertion> firsts = _firstActions ??=
        [
            .. new[]
            {
                Referenced(_manifest, claim.CreatedAssertions).FirstOrDefault(a => a.Type == "c2pa.actions"),
                claim.Version >= 2 ? Referenced(_manifest, claim.GatheredAssertions).FirstOrDefault(a => a.Type == "c2pa.actions") : null,
            }.OfType<C2paAssertion>(),
        ];
        int index = 0;
        foreach (JsonElement action in actions.EnumerateArray())
        {
            bool start = index++ == 0 && firsts.Contains(assertion);
            string? name = AssertionDecoder.Text(action, "action");
            bool when = action.ValueKind == JsonValueKind.Object && action.TryGetProperty("when", out _);
            bool range = action.ValueKind == JsonValueKind.Object
                && (action.TryGetProperty("whenStart", out _) || action.TryGetProperty("whenEnd", out _));
            if (second && when && range)
            {
                Malformed("An action has both when and a time range.");
            }

            if (second && Time(action, "whenStart") is DateTimeOffset from && Time(action, "whenEnd") is DateTimeOffset to && from > to)
            {
                Malformed("An action's whenStart is after its whenEnd.");
            }

            if (name is "c2pa.created" or "c2pa.opened" && !start)
            {
                Malformed("c2pa.created or c2pa.opened is not the first action of the first actions assertion.");
            }

            JsonElement parameters = default;
            if (action.ValueKind == JsonValueKind.Object)
            {
                action.TryGetProperty("parameters", out parameters);
            }

            CheckActionIngredients(claim, assertion, name, parameters, uri);
            if (name == "c2pa.redacted")
            {
                string? redacted = AssertionDecoder.Text(parameters, "redacted");
                if (redacted is null || (!_redacted.Contains(Absolute(_manifest, redacted))
                    && _store.Resolve(_manifest, Absolute(_manifest, redacted)) is not C2paAssertion))
                {
                    Add("assertion.action.redactionMismatch", uri, "A redaction action does not name an assertion.");
                }
            }

            if (parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("relatedAssertions", out JsonElement related))
            {
                CheckRelated(related, uri, "assertion.action.malformed", ingredientLabel: false);
            }

            if (name is "c2pa.watermarked" or "c2pa.watermarked.bound"
                && !(_hasSoftBinding ??= _manifest.Assertions.Any(a => a.Type == "c2pa.soft-binding")))
            {
                Add("assertion.action.softBindingMissing", uri, "A watermarking action has no soft binding assertion.");
            }
        }
    }

    private void CheckActionIngredients(
        C2paClaim claim, C2paAssertion assertion, string? name, JsonElement parameters, string uri)
    {
        bool required = name is "c2pa.opened" or "c2pa.placed" or "c2pa.removed";
        if (!required && name is not ("c2pa.deleted" or "c2pa.transcoded" or "c2pa.repackaged"))
        {
            return;
        }

        void Mismatch(string explanation) => Add("assertion.action.ingredientMismatch", uri, explanation);
        List<JsonElement> references = [];
        if (parameters.ValueKind == JsonValueKind.Object)
        {
            if (parameters.TryGetProperty("ingredients", out JsonElement list))
            {
                if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
                {
                    Mismatch("The ingredients of an action are not a list with an entry.");
                    return;
                }

                references.AddRange(list.EnumerateArray());
            }
            else if (assertion.Version < 2 && parameters.TryGetProperty("ingredient", out JsonElement one))
            {
                references.Add(one);
            }
        }

        if (references.Count == 0)
        {
            if (required)
            {
                Mismatch("The action names no ingredient.");
            }

            return;
        }

        if (name == "c2pa.opened" && references.Count != 1)
        {
            Mismatch("c2pa.opened names other than one ingredient.");
            return;
        }

        bool elsewhere = name is "c2pa.removed" or "c2pa.deleted";
        string relationship = name is "c2pa.placed" or "c2pa.removed" or "c2pa.deleted" ? "componentOf" : "parentOf";
        foreach (JsonElement reference in references)
        {
            string url = Absolute(_manifest, AssertionDecoder.Text(reference, "url") ?? string.Empty);
            bool here = url.StartsWith(_uri + "/", StringComparison.Ordinal);
            if (here == elsewhere)
            {
                Mismatch(elsewhere ? "The removed ingredient is of this manifest." : "The ingredient is not of this manifest.");
                continue;
            }

            if (_redacted.Contains(url))
            {
                continue;
            }

            if (_store.Resolve(_manifest, url) is not C2paIngredientAssertion ingredient || ingredient.Relationship != relationship)
            {
                Mismatch($"The action's ingredient is not a {relationship} ingredient.");
                continue;
            }

            if (claim.Version >= 2 && name is "c2pa.opened" or "c2pa.placed"
                && Created(claim).Contains(assertion) != Created(claim).Contains(ingredient))
            {
                Add("assertion.action.ingredientLocationMismatch", uri, "The action and its ingredient are not in the same list of the claim.");
            }
        }
    }

    // The relatedAssertions of an action (14.10.4.2.4) or of an ingredient (14.11.3.2).
    private void CheckRelated(JsonElement related, string uri, string malformed, bool ingredientLabel)
    {
        if (related.ValueKind != JsonValueKind.Array || related.GetArrayLength() == 0)
        {
            Add(malformed, uri, "relatedAssertions is not a list with an entry.");
            return;
        }

        foreach (JsonElement reference in related.EnumerateArray())
        {
            string url = Absolute(_manifest, AssertionDecoder.Text(reference, "url") ?? string.Empty);
            string mine = _uri + "/" + Assertions;
            string label = url.StartsWith(mine, StringComparison.Ordinal) ? url[mine.Length..] : string.Empty;
            bool redacted = _redacted.Contains(url);
            if (label.Length == 0 || (!redacted && _manifest.FindAssertion(label) is null))
            {
                Add(malformed, uri, "A related assertion is not in this manifest.");
                continue;
            }

            int instance = label.LastIndexOf("__", StringComparison.Ordinal);
            string bare = instance > 0 ? label[..instance] : label;
            if (label.StartsWith("c2pa.ingredient", StringComparison.Ordinal) || label.StartsWith("c2pa.actions", StringComparison.Ordinal)
                || (ingredientLabel && !bare.EndsWith(".ingredient", StringComparison.Ordinal)))
            {
                Add(malformed, uri, $"{label} may not be a related assertion.");
            }

            if (redacted)
            {
                Add("assertion.redacted", url, "A related assertion was redacted.");
            }
        }
    }

    // 14.11.3.2.
    private void CheckIngredient(C2paAssertion assertion)
    {
        string uri = UriOf(assertion);
        void Malformed(string explanation) => Add("assertion.ingredient.malformed", uri, explanation);
        JsonElement value = assertion.Value;
        if (AssertionDecoder.Text(value, "relationship") is not ("parentOf" or "inputTo" or "componentOf"))
        {
            Malformed("The ingredient has no relationship that the specification knows.");
        }

        if (value.TryGetProperty("activeManifest", out _) && value.TryGetProperty("digitalSourceType", out _))
        {
            Malformed("The ingredient has both a manifest and a digital source type.");
        }

        if (value.TryGetProperty("relatedAssertions", out JsonElement related))
        {
            CheckRelated(related, uri, "assertion.ingredient.malformed", ingredientLabel: true);
        }
    }

    // 14.10.4.2.1.
    private void CheckCloudData(C2paAssertion assertion)
    {
        string uri = UriOf(assertion);
        JsonElement value = assertion.Value;
        string? label = AssertionDecoder.Text(value, "label");
        if (label is null || !value.TryGetProperty("size", out _) || !value.TryGetProperty("location", out JsonElement location))
        {
            Add("assertion.cloud-data.malformed", uri, "The cloud data assertion lacks a label, size or location.");
            return;
        }

        if (label.StartsWith("c2pa.hash.", StringComparison.Ordinal))
        {
            Add("assertion.cloud-data.hardBinding", uri, "A hard binding may not be cloud data.");
        }
        else if (_manifest.Kind == C2paManifestKind.Update && label is "c2pa.actions" or "c2pa.actions.v2")
        {
            Add("assertion.cloud-data.actions", uri, "An update manifest may not keep its actions elsewhere.");
        }
        else if (label is "c2pa.actions" or "c2pa.actions.v2" or "c2pa.cloud-data" or "c2pa.ingredient" or "c2pa.ingredient.v2"
            or "c2pa.ingredient.v3")
        {
            Add("assertion.cloud-data.malformed", uri, $"{label} may not be cloud data.");
        }

        // 14.10.5.2: the location is a hashed external URI, which is not fetched.
        if (AssertionDecoder.Text(location, "url") is null || HashFields.Bytes(location, "hash") is null
            || Hash(AssertionDecoder.Text(location, "alg")) is null)
        {
            Add("assertion.cloud-data.malformed", uri, "The location lacks a URI, a hash or an allowed algorithm.");
        }
    }

    // 14.10.4.2.2.
    private void CheckExternalReference(C2paAssertion assertion)
    {
        string uri = UriOf(assertion);
        JsonElement value = assertion.Value;
        void Malformed(string explanation) => Add("assertion.external-reference.malformed", uri, explanation);
        if (!value.TryGetProperty("location", out JsonElement location) || AssertionDecoder.Text(location, "url") is null)
        {
            Malformed("The external reference has no location with a URI.");
            return;
        }

        if (location.TryGetProperty("alg", out _) != location.TryGetProperty("hash", out _))
        {
            Malformed("The location has one of an algorithm and a hash, not both.");
        }

        if (AssertionDecoder.Text(value, "label") is string label
            && (label.StartsWith("c2pa.hash.", StringComparison.Ordinal) || label is "c2pa.actions" or "c2pa.actions.v2"
                or "c2pa.cloud-data" or "c2pa.external-reference" or "c2pa.ingredient" or "c2pa.ingredient.v2" or "c2pa.ingredient.v3"))
        {
            Malformed($"{label} may not be an external reference.");
        }
    }

    // 14.10.4.2.3: nothing is fetched, so every well-formed entry is reported as skipped.
    private void CheckLinkedResources(C2paClaim claim, C2paAssertion assertion)
    {
        string uri = UriOf(assertion);
        void Malformed(string explanation) => Add("assertion.linkedResourceIntegrity.malformed", uri, explanation);
        if (!Created(claim).Contains(assertion))
        {
            Add("assertion.linkedResourceIntegrity.notCreated", uri, "The assertion is not one the signer created.");
        }

        if (!assertion.Value.TryGetProperty("resources", out JsonElement resources) || resources.ValueKind != JsonValueKind.Object)
        {
            Malformed("The assertion lists no resources.");
            return;
        }

        JsonElement[] external = AssertionDecoder.Array(resources, "externalResources");
        JsonElement[] relative = AssertionDecoder.Array(resources, "relativeResources");
        string? algorithm = AssertionDecoder.Text(resources, "alg");
        if (external.Length == 0 && (relative.Length == 0 || algorithm is null))
        {
            Malformed("The assertion lists no resources.");
            return;
        }

        void Skipped(string resource)
        {
            C2paStatus status = new("assertion.linkedResourceIntegrity.skipped", null, "The resource was not fetched.")
            {
                ResourceUrl = resource,
            };
            _status.Add(status);
        }

        foreach (JsonElement entry in external)
        {
            if (AssertionDecoder.Text(entry, "url") is not string url || AssertionDecoder.Text(entry, "alg") is null
                || HashFields.Bytes(entry, "hash") is null)
            {
                Malformed("An external resource lacks a URL, an algorithm or a hash.");
                continue;
            }

            Skipped(url);
        }

        if (relative.Length > 0 && Hash(algorithm) is null)
        {
            Add("algorithm.unsupported", uri, "No hash algorithm that C2PA allows is named.");
        }

        foreach (JsonElement entry in relative)
        {
            if (AssertionDecoder.Text(entry, "uri") is not string url || HashFields.Bytes(entry, "hash") is null)
            {
                Malformed("A relative resource lacks a URI or a hash.");
                continue;
            }

            if (Uri.UnescapeDataString(url).Split('/').Contains(".."))
            {
                Add("assertion.linkedResourceIntegrity.invalidURI", uri, "A resource's URI leaves its folder.");
                continue;
            }

            Skipped(url);
        }
    }

    // 14.10.1.2.
    private void CheckStandardManifest(C2paClaim claim)
    {
        int bindings = _manifest.Assertions.Count(ContentBinding.IsHardBinding);
        if (bindings == 0)
        {
            Add("claim.hardBindings.missing", _uri, "The manifest has no hard binding.");
        }
        else if (bindings > 1)
        {
            Add("assertion.multipleHardBindings", _uri, "The manifest has more than one hard binding.");
        }

        if (_manifest.Assertions.OfType<C2paIngredientAssertion>().Count(i => i.Relationship == "parentOf") > 1)
        {
            Add("manifest.multipleParents", _uri, "The manifest has more than one parent.");
        }

        List<C2paAssertion> created = [.. Referenced(_manifest, claim.CreatedAssertions).Where(a => a.Type == "c2pa.actions")];
        List<C2paAssertion> gathered = [.. Referenced(_manifest, claim.GatheredAssertions).Where(a => a.Type == "c2pa.actions")];
        if (created.Count == 0 && gathered.Count == 0)
        {
            Add("claim.actions.missing", _uri, "The manifest has no actions assertion.");
            return;
        }

        // A redacted actions assertion has its own code and no actions to read.
        int starts = created.Take(1).Concat(gathered.Take(1)).Count(a => AssertionDecoder.Array(a.Value, "actions")
            .Any(x => AssertionDecoder.Text(x, "action") is "c2pa.created" or "c2pa.opened"));
        if (starts != 1)
        {
            Add("assertion.action.malformed", _uri, "One first actions assertion, and only one, must say that the asset was created or opened.");
        }
    }

    // 14.10.1.3.
    private void CheckUpdateManifest()
    {
        C2paIngredientAssertion[] ingredients = [.. _manifest.Assertions.OfType<C2paIngredientAssertion>()];
        if (ingredients is not [{ Relationship: "parentOf" }])
        {
            Add("manifest.update.wrongParents", _uri, "An update manifest has exactly one ingredient, its parent.");
        }

        if (_manifest.Assertions.Any(a => ContentBinding.IsHardBinding(a) || a.Type == "c2pa.hash.multi-asset"
            || a.Type.StartsWith("c2pa.thumbnail", StringComparison.Ordinal)))
        {
            Add("manifest.update.invalid", _uri, "An update manifest holds an assertion it may not.");
        }

        if (_manifest.Assertions.Where(a => a.Type == "c2pa.actions").SelectMany(a => AssertionDecoder.Array(a.Value, "actions"))
            .Any(a => AssertionDecoder.Text(a, "action") is not ("c2pa.edited.metadata" or "c2pa.opened" or "c2pa.published" or "c2pa.redacted")))
        {
            Add("manifest.update.invalid", _uri, "An update manifest has an action it may not.");
        }
    }

    // 14.10.4.2.8.
    private void CheckAlternativeContent()
    {
        C2paAlternativeContentAssertion[] all =
        [
            .. _manifest.Assertions.OfType<C2paAlternativeContentAssertion>()
                .Where(a => a.Representation == "exif.originalPreservationImage"),
        ];
        for (int i = 0; i < all.Length; i++)
        {
            C2paAlternativeContentAssertion assertion = all[i];
            string uri = UriOf(assertion);
            void Malformed(string explanation) => Add("assertion.alternativeContentRepresentation.malformed", uri, explanation);
            if (i > 0)
            {
                Malformed("The manifest has more than one original preservation image.");
                continue;
            }

            assertion.Value.TryGetProperty("parameters", out JsonElement parameters);
            bool hasIndex = parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("multiAssetPartIndex", out _);
            bool hasImage = parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("embeddedOriginalPreservationImage", out _);
            if (hasIndex == hasImage)
            {
                Malformed("It names a part or an embedded image, one and only one of them.");
                continue;
            }

            if (hasIndex)
            {
                C2paAssertion? parts = _manifest.Assertions.FirstOrDefault(a => a.Type == "c2pa.hash.multi-asset");
                if (parts is null || assertion.MultiAssetPartIndex is not int index || index < 0
                    || index >= AssertionDecoder.Array(parts.Value, "parts").Length)
                {
                    Malformed("It names a part that no multi-asset hash has.");
                    continue;
                }
            }
            else
            {
                C2paHashedUri? image = assertion.EmbeddedImage;
                if (image is null || image.Hash.IsEmpty)
                {
                    Malformed("The reference to the embedded image has no URI or hash.");
                    continue;
                }

                if (Target(Absolute(_manifest, image.Url)) is not ReadOnlyMemory<byte> box
                    || Hash(image.Algorithm ?? _manifest.Claim!.Algorithm) is not HashAlgorithmName algorithm
                    || !_hashes.Matches(algorithm, box, image.Hash))
                {
                    Add("assertion.alternativeContentRepresentation.hashMismatch", uri, "The embedded image does not match its hash.");
                    continue;
                }
            }

            if (!_status.Any(s => s.Uri == uri && s.Kind == C2paStatusKind.Failure))
            {
                Add("assertion.alternativeContentRepresentation.match", uri, "The alternative representation is as described.");
            }
        }
    }

    /// <summary>Returns whether an assertion's content boxes hold only zeros, or are those of a redaction.</summary>
    internal static bool IsBlank(C2paAssertion assertion)
    {
        ReadOnlySpan<byte> box = assertion.BoxData.Span;
        int position = 0;
        bool first = true;
        while (Jumbf.TryReadBox(box, position, box.Length, out Box child))
        {
            position = child.End;
            if (first)
            {
                // The description box.
                first = false;
                continue;
            }

            ReadOnlySpan<byte> payload = box[child.PayloadStart..child.End];
            if (child.Type == Jumbf.UuidContent && payload.Length >= 16 && new Guid(payload[..16], bigEndian: true) == Redaction)
            {
                payload = payload[16..];
            }

            if (payload.ContainsAnyExcept((byte)0))
            {
                return false;
            }
        }

        return true;
    }
}
