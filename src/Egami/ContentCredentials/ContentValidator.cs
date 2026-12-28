using System.Text.Json;

namespace Egami.ContentCredentials;

/// <summary>
/// The validation of a manifest store against its asset (C2PA clause 14): the active manifest, every ingredient manifest in
/// its history (14.11.3.3) and the content (14.12). Signatures come from a <see cref="SignatureValidator"/>, which collects
/// the revocation queries the caller must answer before the results are final.
/// </summary>
internal sealed class ContentValidator
{
    private const int MaxIngredients = 10_000;
    private const int MaxRedactingManifests = 1_000;

    // Each ingredient has the codes of the manifest it names, so many ingredients of one manifest repeat them.
    private const int MaxIngredientCodes = 500_000;

    private readonly BoxHashes _hashes = new();
    private readonly Dictionary<C2paAssertion, bool> _blank = [];
    private int _ingredientCodes;

    private readonly C2paManifestStore _store;
    private readonly Dictionary<C2paManifest, C2paSignatureVerification> _signatures;
    private readonly HashSet<string> _redacted = new(StringComparer.Ordinal);
    private readonly Dictionary<C2paManifest, List<string>> _redactedIn = [];

    // The links of the history that signatures vouch for, and the manifests the active one reaches over them.
    private readonly Dictionary<C2paManifest, HashSet<C2paManifest>> _signedLinks = [];
    private readonly HashSet<C2paManifest> _vouched = [];
    private readonly Dictionary<C2paManifest, IReadOnlyList<C2paStatus>> _checked = [];
    private readonly List<Ingredient> _ingredients = [];

    private ContentValidator(C2paManifestStore store, List<C2paSignatureVerification> signatures)
    {
        _store = store;
        _signatures = signatures.ToDictionary(s => s.Manifest);
    }

    private sealed record Ingredient(C2paManifest Parent, C2paIngredientAssertion Assertion, C2paManifest? Target);

    /// <summary>The result of checking the manifests; the content is checked after, once.</summary>
    internal sealed record Manifests(
        List<C2paStatus> Status, List<C2paIngredientDelta> Deltas, Dictionary<C2paManifest, IReadOnlyList<C2paStatus>> Checked,
        bool NewIngredientStructureFailure, BoundContent Content);

    /// <summary>
    /// The manifest whose hard binding the active one rests on: itself, or for an update manifest the first standard manifest
    /// up the chain of parents. <see cref="Signed"/> says that every step of that chain is one a signature vouches for.
    /// </summary>
    internal sealed record BoundContent(C2paManifest? Standard, bool Updated, bool Signed, IReadOnlySet<string> Redacted);

    internal static Manifests Validate(C2paManifestStore store, List<C2paSignatureVerification> signatures) =>
        new ContentValidator(store, signatures).Run();

    private Manifests Run()
    {
        List<C2paStatus> status = [.. _store.Status];
        if (_store.ActiveManifest is not C2paManifest active)
        {
            return new Manifests(status, [], _checked, false, new BoundContent(null, false, false, _redacted));
        }

        Collect(active);
        Vouch(active);
        Redact(active);
        status.AddRange(Check(active));
        List<C2paIngredientDelta> deltas = [];
        bool structure = false;

        // 16.5.13.4.3: an ingredient assertion records, for each ingredient assertion of the history it covers, the results that
        // differ from what that assertion recorded itself. Whoever signed over the history has acknowledged those (16.5.13.4.1),
        // so they are not new findings here.
        Dictionary<string, HashSet<(string, string?)>> acknowledged = new(StringComparer.Ordinal);
        foreach (Ingredient ingredient in _ingredients.Where(i => _vouched.Contains(i.Parent)))
        {
            foreach ((string uri, List<C2paStatus> results) in RecordedDeltas(ingredient.Assertion.Value))
            {
                if (!acknowledged.TryGetValue(uri, out HashSet<(string, string?)>? set))
                {
                    acknowledged[uri] = set = [];
                }

                set.UnionWith(results.Select(Key));
            }
        }

        foreach (Ingredient ingredient in _ingredients)
        {
            (List<C2paStatus> computed, List<C2paStatus> recorded) = CheckIngredient(ingredient, status);
            HashSet<(string, string?)> known = [.. recorded.Select(Key)];
            List<C2paStatus> added = [.. computed.Where(s => !known.Contains(Key(s)))];
            string uri = UriOf(ingredient);
            if (acknowledged.TryGetValue(uri, out HashSet<(string, string?)>? told))
            {
                structure |= added.Any(s => !told.Contains(Key(s)) && IsStructureFailure(s));
            }
            else
            {
                structure |= added.Any(IsStructureFailure);
            }

            deltas.Add(new C2paIngredientDelta(uri, added));
        }

        return new Manifests(status, deltas, _checked, structure, Bound(active));
    }

    // A link is vouched for when the hash the ingredient records leads to the named manifest and that manifest's claim is the
    // one that was signed.
    private bool IsSignedLink(Ingredient ingredient)
    {
        if (ingredient.Target is not C2paManifest target || !_signatures.TryGetValue(target, out C2paSignatureVerification? signature)
            || !signature.IsSignatureValid)
        {
            return false;
        }

        C2paIngredientAssertion assertion = ingredient.Assertion;
        List<C2paStatus> ignored = [];
        return assertion.ClaimSignature is C2paHashedUri claim
            ? ManifestValidator.Absolute(ingredient.Parent, claim.Url) == "self#jumbf=/c2pa/" + target.Label + "/c2pa.signature"
                && !target.SignatureData.IsEmpty && Matches(ingredient.Parent, claim, target.SignatureBoxData, ignored, claim.Url)
            : Matches(ingredient.Parent, assertion.ActiveManifest!, target.Data, ignored, assertion.ActiveManifest!.Url);
    }

    private void Vouch(C2paManifest active)
    {
        foreach (Ingredient ingredient in _ingredients)
        {
            if (IsSignedLink(ingredient))
            {
                if (!_signedLinks.TryGetValue(ingredient.Parent, out HashSet<C2paManifest>? targets))
                {
                    _signedLinks[ingredient.Parent] = targets = [];
                }

                targets.Add(ingredient.Target!);
            }
        }

        _vouched.UnionWith(Below(active));
        _vouched.Add(active);
    }

    // The manifests reached from one over signed links.
    private HashSet<C2paManifest> Below(C2paManifest manifest)
    {
        HashSet<C2paManifest> below = [];
        Stack<C2paManifest> next = new([manifest]);
        while (next.TryPop(out C2paManifest? from))
        {
            if (_signedLinks.TryGetValue(from, out HashSet<C2paManifest>? targets))
            {
                foreach (C2paManifest target in targets)
                {
                    if (below.Add(target))
                    {
                        next.Push(target);
                    }
                }
            }
        }

        return below;
    }

    // 14.11.3.3: a manifest redacts assertions of its own ingredients, never of itself and never of the active manifest. Only
    // the redactions of the active manifest and of manifests vouched for count.
    private void Redact(C2paManifest active)
    {
        int redacting = 0;
        foreach (C2paManifest manifest in _store.Manifests.Where(_vouched.Contains))
        {
            if (manifest.Claim is not { RedactedAssertions.Count: > 0 } claim)
            {
                continue;
            }

            if (++redacting > MaxRedactingManifests)
            {
                throw new CorruptDataException("C2PA", 0, $"More than {MaxRedactingManifests} manifests of the history redact assertions.");
            }

            HashSet<C2paManifest> below = Below(manifest);
            foreach (string redacted in claim.RedactedAssertions)
            {
                const string prefix = "self#jumbf=/c2pa/";
                string url = ManifestValidator.Absolute(manifest, redacted);
                if (url.StartsWith(prefix, StringComparison.Ordinal)
                    && _store.FindManifest(url[prefix.Length..].Split('/')[0]) is C2paManifest target
                    && target != active && target != manifest && below.Contains(target) && _redacted.Add(url))
                {
                    if (!_redactedIn.TryGetValue(target, out List<string>? list))
                    {
                        _redactedIn[target] = list = [];
                    }

                    list.Add(url);
                }
            }
        }
    }

    private static (string, string?) Key(C2paStatus status) => (status.Code, status.Uri);

    private static string UriOf(Ingredient ingredient) =>
        "self#jumbf=/c2pa/" + ingredient.Parent.Label + "/c2pa.assertions/" + ingredient.Assertion.Label;

    /// <summary>
    /// Returns whether a failure means the manifest breaks the specification, as opposed to failures of the signature, the
    /// credential or the content, which the states above well-formed are about (13.3).
    /// </summary>
    internal static bool IsStructureFailure(C2paStatus status) =>
        status.Kind == C2paStatusKind.Failure && !C2paVerification.IsContentCode(status.Code)
        && status.Code is not ("claimSignature.mismatch" or "claimSignature.outsideValidity" or "signingCredential.untrusted"
            or "signingCredential.ocsp.revoked" or "signingCredential.expired")
        || status.Code == "claim.hardBindings.missing";

    // The manifest an ingredient names. Early version 3 ingredients name its claim box; the claim signature reference, which
    // is what is checked then, still ties the ingredient to that manifest.
    private static C2paManifest? Named(C2paManifestStore store, C2paManifest parent, C2paIngredientAssertion ingredient)
    {
        string url = ingredient.ActiveManifest!.Url;
        if (store.Resolve(parent, url) is C2paManifest manifest)
        {
            return manifest;
        }

        const string prefix = "self#jumbf=/c2pa/";
        return ingredient.ClaimSignature is not null && url.StartsWith(prefix, StringComparison.Ordinal)
            ? store.FindManifest(url[prefix.Length..].Split('/')[0])
            : null;
    }

    // Steps 4 to 7 of the recursion of 14.11.3.3: the ingredient manifests of the whole history. A history may be thousands of
    // manifests long, so it is walked with a stack of its own.
    private void Collect(C2paManifest active)
    {
        HashSet<C2paManifest> path = [active];
        HashSet<C2paManifest> named = [];
        Stack<(C2paManifest Manifest, IEnumerator<Ingredient> Next)> open = new();
        open.Push((active, IngredientsOf(active).GetEnumerator()));
        while (open.TryPeek(out (C2paManifest Manifest, IEnumerator<Ingredient> Next) at))
        {
            if (!at.Next.MoveNext())
            {
                open.Pop();
                path.Remove(at.Manifest);
                continue;
            }

            if (_ingredients.Count == MaxIngredients)
            {
                throw new CorruptDataException("C2PA", 0, $"The history holds more than {MaxIngredients} ingredients.");
            }

            Ingredient ingredient = at.Next.Current;
            _ingredients.Add(ingredient);

            // Each manifest's ingredients are collected once, and a manifest in its own history is not followed again.
            if (ingredient.Target is C2paManifest target && named.Add(target) && path.Add(target))
            {
                open.Push((target, IngredientsOf(target).GetEnumerator()));
            }
        }
    }

    private IEnumerable<Ingredient> IngredientsOf(C2paManifest manifest)
    {
        if (manifest.Claim is not C2paClaim claim)
        {
            yield break;
        }

        string prefix = "self#jumbf=/c2pa/" + manifest.Label + "/c2pa.assertions/";
        HashSet<C2paAssertion> given = []; // A claim may name an assertion again; it is one ingredient all the same.
        foreach (C2paHashedUri reference in claim.CreatedAssertions.Concat(claim.GatheredAssertions))
        {
            string url = ManifestValidator.Absolute(manifest, reference.Url);
            if (!url.StartsWith(prefix, StringComparison.Ordinal)
                || manifest.FindAssertion(url[prefix.Length..]) is not C2paIngredientAssertion assertion
                || ManifestValidator.Hash(reference.Algorithm ?? claim.Algorithm) is not { } algorithm
                || !_hashes.Matches(algorithm, assertion.BoxData, reference.Hash)
                || IsBlank(assertion)
                || assertion.ActiveManifest is null
                || (manifest.Kind == C2paManifestKind.Update && assertion.Relationship != "parentOf")
                || !given.Add(assertion))
            {
                continue;
            }

            yield return new Ingredient(manifest, assertion, Named(_store, manifest, assertion));
        }
    }

    private bool IsBlank(C2paAssertion assertion)
    {
        if (!_blank.TryGetValue(assertion, out bool blank))
        {
            _blank[assertion] = blank = ManifestValidator.IsBlank(assertion);
        }

        return blank;
    }

    private IReadOnlyList<C2paStatus> Check(C2paManifest manifest)
    {
        if (_checked.TryGetValue(manifest, out IReadOnlyList<C2paStatus>? done))
        {
            return done;
        }

        List<C2paStatus> status = [.. manifest.Status];
        if (_signatures.TryGetValue(manifest, out C2paSignatureVerification? signature))
        {
            status.AddRange(signature.Status);
        }

        new ManifestValidator(_store, manifest, _redacted, status, _hashes).Validate();
        _checked[manifest] = status;
        return status;
    }

    // 14.11.3.3: the hash of the manifest or of its claim signature, then, by the signature, the whole claim.
    private (List<C2paStatus> Computed, List<C2paStatus> Recorded) CheckIngredient(Ingredient ingredient, List<C2paStatus> active)
    {
        List<C2paStatus> computed = [];
        C2paIngredientAssertion assertion = ingredient.Assertion;
        C2paHashedUri reference = assertion.ActiveManifest!;
        List<C2paStatus> recorded = Recorded(assertion.Value);
        if (assertion.Version >= 3 && assertion.Value.TryGetProperty("activeManifest", out _)
            && !assertion.Value.TryGetProperty("validationResults", out _))
        {
            (ingredient.Parent == _store.ActiveManifest ? active : computed).Add(new C2paStatus(
                "assertion.ingredient.malformed", UriOf(ingredient), "The ingredient records no validation results."));
        }

        string prefix = "self#jumbf=/c2pa/" + ingredient.Target?.Label + "/";
        bool redacted = ingredient.Target is not null && _redactedIn.ContainsKey(ingredient.Target);
        string url = ManifestValidator.Absolute(ingredient.Parent, reference.Url);
        if (assertion.ClaimSignature is C2paHashedUri signature)
        {
            string signatureUrl = ManifestValidator.Absolute(ingredient.Parent, signature.Url);
            if (ingredient.Target is null || signatureUrl != prefix + "c2pa.signature" || ingredient.Target.SignatureData.IsEmpty)
            {
                computed.Add(new C2paStatus("ingredient.claimSignature.missing", signatureUrl, "The claim signature is not there."));
                return (computed, recorded);
            }

            if (!Matches(ingredient.Parent, signature, ingredient.Target.SignatureBoxData, computed, signatureUrl))
            {
                computed.Add(new C2paStatus("ingredient.claimSignature.mismatch", signatureUrl, "The claim signature does not match its hash."));
                return (computed, recorded);
            }

            computed.Add(new C2paStatus("ingredient.claimSignature.validated", signatureUrl, "The claim signature matches its hash."));
        }
        else if (redacted)
        {
            computed.Add(new C2paStatus("ingredient.claimSignature.missing", url, "A redacted manifest needs a claim signature reference."));
            return (computed, recorded);
        }
        else
        {
            if (ingredient.Target is null)
            {
                computed.Add(new C2paStatus("ingredient.manifest.missing", url, "The ingredient's manifest is not in the store."));
            }
            else if (!Matches(ingredient.Parent, reference, ingredient.Target.Data, computed, url))
            {
                computed.Add(new C2paStatus("ingredient.manifest.mismatch", url, "The ingredient's manifest does not match its hash."));
            }
            else
            {
                computed.Add(new C2paStatus("ingredient.manifest.validated", url, "The ingredient's manifest matches its hash."));
            }

            return (computed, recorded);
        }

        IReadOnlyList<C2paStatus> codes = Check(ingredient.Target!);
        List<string> redactedThere = _redactedIn.GetValueOrDefault(ingredient.Target!) ?? [];
        _ingredientCodes += codes.Count + redactedThere.Count;
        if (_ingredientCodes > MaxIngredientCodes)
        {
            throw new CorruptDataException("C2PA", 0, $"The history gives more than {MaxIngredientCodes} status codes for its ingredients.");
        }

        computed.AddRange(codes);
        foreach (string hidden in redactedThere)
        {
            string label = hidden[(hidden.LastIndexOf('/') + 1)..];
            if (ingredient.Target!.FindAssertion(label) is C2paAssertion kept && !IsBlank(kept))
            {
                computed.Add(new C2paStatus("assertion.notRedacted", hidden, "A redacted assertion still has its content."));
            }
        }

        return (computed, recorded);
    }

    private bool Matches(
        C2paManifest parent, C2paHashedUri reference, ReadOnlyMemory<byte> box, List<C2paStatus> status, string url)
    {
        if (ManifestValidator.Hash(reference.Algorithm ?? parent.Claim?.Algorithm) is not { } algorithm)
        {
            status.Add(new C2paStatus("algorithm.unsupported", url, "No hash algorithm that C2PA allows is named."));
            return false;
        }

        return _hashes.Matches(algorithm, box, reference.Hash);
    }

    // The delta results an ingredient assertion records for the ingredient assertions of the history it covers, by their URIs.
    private static List<(string Uri, List<C2paStatus> Results)> RecordedDeltas(JsonElement value)
    {
        List<(string, List<C2paStatus>)> recorded = [];
        if (value.TryGetProperty("validationResults", out JsonElement results) && results.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonElement delta in AssertionDecoder.Array(results, "ingredientDeltas"))
            {
                if (delta.ValueKind != JsonValueKind.Object || AssertionDecoder.Text(delta, "ingredientAssertionURI") is not string uri
                    || !delta.TryGetProperty("validationDeltas", out JsonElement deltas) || deltas.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                List<C2paStatus> statuses = [];
                foreach (JsonProperty list in deltas.EnumerateObject().Where(l => l.Value.ValueKind == JsonValueKind.Array))
                {
                    foreach (JsonElement item in list.Value.EnumerateArray())
                    {
                        if (AssertionDecoder.Text(item, "code") is string code)
                        {
                            statuses.Add(new C2paStatus(code, AssertionDecoder.Text(item, "url"), code));
                        }
                    }
                }

                recorded.Add((uri, statuses));
            }
        }

        return recorded;
    }

    // What the ingredient assertion says was found when the ingredient was added: validationResults, or the older list.
    private static List<C2paStatus> Recorded(JsonElement value)
    {
        List<C2paStatus> recorded = [];

        void Add(JsonElement list)
        {
            if (list.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (JsonElement item in list.EnumerateArray())
            {
                if (AssertionDecoder.Text(item, "code") is string code)
                {
                    recorded.Add(new C2paStatus(code, AssertionDecoder.Text(item, "url"), AssertionDecoder.Text(item, "explanation") ?? code));
                }
            }
        }

        void AddMap(JsonElement map)
        {
            if (map.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (JsonProperty list in map.EnumerateObject())
            {
                Add(list.Value);
            }
        }

        if (value.TryGetProperty("validationResults", out JsonElement results) && results.ValueKind == JsonValueKind.Object
            && results.TryGetProperty("activeManifest", out JsonElement manifest))
        {
            AddMap(manifest);
        }

        if (value.TryGetProperty("validationStatus", out JsonElement old))
        {
            Add(old);
        }

        return recorded;
    }

    private BoundContent Bound(C2paManifest active)
    {
        C2paManifest? manifest = active;
        HashSet<C2paManifest> visited = [];
        bool updated = false;
        bool signed = true;
        while (manifest is { Kind: C2paManifestKind.Update } && visited.Add(manifest))
        {
            updated = true;
            C2paIngredientAssertion? parent = manifest.Assertions.OfType<C2paIngredientAssertion>()
                .FirstOrDefault(i => i.Relationship == "parentOf" && i.ActiveManifest is not null);
            C2paManifest? next = parent is null ? null : Named(_store, manifest, parent);
            signed &= next is not null && _signedLinks.TryGetValue(manifest, out HashSet<C2paManifest>? targets) && targets.Contains(next);
            manifest = next;
        }

        return new BoundContent(manifest is { Kind: C2paManifestKind.Standard } ? manifest : null, updated, signed, _redacted);
    }
}
