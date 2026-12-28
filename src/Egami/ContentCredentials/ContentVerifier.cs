namespace Egami.ContentCredentials;

/// <summary>Puts the validation of a store together: signatures, manifests, ingredients and the content.</summary>
internal static class ContentVerifier
{
    /// <summary>Verifies a store whose signatures are already checked against the asset it came with.</summary>
    /// <param name="store">The store.</param>
    /// <param name="signatures">One result for each manifest.</param>
    /// <param name="stream">The file, seekable and at its start: the asset, or the store itself for a sidecar.</param>
    /// <param name="found">Where the asset carries the store.</param>
    /// <param name="directory">The folder of the asset, for the files of a collection.</param>
    /// <param name="limits">The limits for reading the asset.</param>
    /// <param name="time">The time of validation.</param>
    internal static C2paVerification Verify(
        C2paManifestStore store, IReadOnlyList<C2paSignatureVerification> signatures, Stream stream,
        ContentCredentialsLocator.Found? found, string? directory, SafetyLimits limits, DateTimeOffset time)
    {
        ContentValidator.Manifests result = ContentValidator.Validate(store, [.. signatures]);
        List<C2paStatus> status = result.Status;
        if (store.ActiveManifest is C2paManifest active)
        {
            CheckContent(result.Content, active, new AssetReader(stream, limits), found, directory, status);
        }

        return new C2paVerification(
            store, time, status, result.Deltas, signatures, result.Checked, State(store, status, result.NewIngredientStructureFailure));
    }

    private static void CheckContent(
        ContentValidator.BoundContent content, C2paManifest active, AssetReader asset, ContentCredentialsLocator.Found? found, string? directory,
        List<C2paStatus> status)
    {
        (C2paManifest? bound, bool updated, bool signed, IReadOnlySet<string> redacted) = content;
        C2paAssertion? binding = bound?.Claim is C2paClaim claim
            ? ManifestValidator.Referenced(bound, claim.CreatedAssertions).FirstOrDefault(ContentBinding.IsHardBinding)
            : null;
        // A binding counts only when it matches its claim, was not redacted and, under update manifests, signatures lead to it.
        string? unusable = binding is null ? "There is no hard binding the signer created."
            : !signed ? "The hard binding is in a manifest that no signature vouches for."
            : redacted.Contains("self#jumbf=/c2pa/" + bound!.Label + "/c2pa.assertions/" + binding.Label) ? "The hard binding was redacted."
            : !ContentBinding.IsHeld(bound, binding) ? "The hard binding does not match the hash the claim holds of it."
            : null;
        if (unusable is not null)
        {
            string uri = "self#jumbf=/c2pa/" + active.Label;
            if (!status.Any(s => s.Code == "claim.hardBindings.missing" && s.Uri == uri))
            {
                status.Add(new C2paStatus("claim.hardBindings.missing", uri, unusable));
            }

            return;
        }

        // A sidecar given as the file is not the content it speaks of; only a collection names its files.
        if (found is not { Sidecar: true } || binding!.Type == "c2pa.hash.collection.data")
        {
            new ContentBinding(bound!, asset, found, updated, directory, status).Check(binding!);
        }
    }

    // 13.3.
    private static C2paValidationState State(C2paManifestStore store, List<C2paStatus> status, bool ingredientFailure)
    {
        bool Has(string code) => status.Any(s => s.Code == code);
        if (store.ActiveManifest?.Claim is null || ingredientFailure || status.Any(ContentValidator.IsStructureFailure))
        {
            return C2paValidationState.Invalid;
        }

        if (!Has("claimSignature.validated") || !Has("claimSignature.insideValidity") || Has("signingCredential.ocsp.revoked"))
        {
            return C2paValidationState.WellFormed;
        }

        return Has("signingCredential.trusted") ? C2paValidationState.Trusted : C2paValidationState.Valid;
    }
}
