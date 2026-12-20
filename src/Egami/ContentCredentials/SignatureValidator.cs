using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace Egami.ContentCredentials;

/// <summary>An OCSP request to send.</summary>
internal sealed record OcspQuery(string Url, byte[] Request);

/// <summary>
/// Checks claim signatures as C2PA 2.5 sets out (12.3, 13, 14.7 to 14.9). It does no input or output of its own: an online
/// OCSP query it has no answer for is collected in <see cref="Wanted"/>, and the caller fetches it and validates again.
/// </summary>
internal sealed class SignatureValidator(
    C2paManifestStore store, ContentCredentialsOptions options, IReadOnlyDictionary<string, OcspResponse?> answers)
{
    private const int MaxQueries = 32;
    private const int MaxStored = 32;

    private readonly DateTimeOffset _now = options.Time ?? DateTimeOffset.UtcNow;
    private readonly List<OcspResponse> _asserted = StatusAssertions(store);

    /// <summary>Gets the queries that had no answer.</summary>
    internal List<OcspQuery> Wanted { get; } = [];

    internal static string Key(OcspQuery query) => query.Url + " " + Convert.ToHexString(query.Request);

    internal List<C2paSignatureVerification> Validate() => [.. store.Manifests.Select(Validate)];

    private static List<OcspResponse> StatusAssertions(C2paManifestStore store) =>
    [
        .. store.Manifests.SelectMany(m => m.Assertions).OfType<C2paCertificateStatusAssertion>().SelectMany(a => a.OcspResponses)
            .Take(MaxStored).Select(OcspResponse.TryRead).OfType<OcspResponse>(),
    ];

    private static IEnumerable<OcspResponse> Stapled(CoseSignature cose) =>
        cose.Header("rVals")?["ocspVals"] is { Major: CborItem.Array } values
            ? values.Items.Take(MaxStored).Where(v => v.Major == CborItem.Bytes).Select(v => OcspResponse.TryRead(v.Content))
                .OfType<OcspResponse>()
            : [];

    // 14.10.4.2.7.
    private static void CheckTimeStampAssertions(C2paManifest manifest, List<C2paStatus> status)
    {
        foreach (C2paAssertion assertion in manifest.Assertions)
        {
            if (assertion.Type == "c2pa.time-stamp"
                && (assertion.ContentType != C2paContentType.Cbor || assertion.Value.ValueKind != JsonValueKind.Object
                    || !assertion.Value.EnumerateObject().Any()))
            {
                status.Add(new C2paStatus(
                    "assertion.timestamp.malformed",
                    "self#jumbf=/c2pa/" + manifest.Label + "/c2pa.assertions/" + assertion.Label,
                    "The time stamp assertion is not a CBOR map with an entry."));
            }
        }
    }

    private C2paSignatureVerification Validate(C2paManifest manifest)
    {
        string uri = "self#jumbf=/c2pa/" + manifest.Label + "/c2pa.signature";
        List<C2paStatus> status = [];
        CheckTimeStampAssertions(manifest, status);
        if (manifest.Claim is not C2paClaim claim)
        {
            return new C2paSignatureVerification(manifest, status);
        }

        void Add(string code, string explanation) => status.Add(new C2paStatus(code, uri, explanation));

        // The claim's signature field must name the signature box of this very manifest (14.7).
        if ((claim.SignatureUri != uri && claim.SignatureUri != "self#jumbf=c2pa.signature")
            || manifest.SignatureData.IsEmpty || store.FindManifest(manifest.Label) != manifest)
        {
            Add("claimSignature.missing", "The claim's signature field does not lead to a signature in its manifest.");
            return new C2paSignatureVerification(manifest, status);
        }

        if (CoseSignature.TryRead(manifest.SignatureData, out Rejection rejection) is not CoseSignature cose)
        {
            Add(rejection.Code, rejection.Explanation);
            return new C2paSignatureVerification(manifest, status);
        }

        List<ReadOnlyMemory<byte>>? chain = cose.Chain(out rejection);
        CoseAlgorithm? algorithm = cose.Algorithm;
        Certificate? signer = chain is null ? null : Certificate.TryRead(chain[0]);
        bool isPrivate = signer is not null && options.PrivateCredentials.Any(p => p.Span.SequenceEqual(signer.Data.Span));
        string? unacceptable = chain is null ? rejection.Explanation
            : signer is null ? "The first certificate of x5chain cannot be read."
            : isPrivate ? null
            : CertificateProfile.CheckEndEntity(signer, CertificatePurpose.ClaimSigning) is string fault
                ? "The signing certificate does not meet the profile. " + fault
                : null;
        if (unacceptable is not null)
        {
            Add("signingCredential.invalid", unacceptable);
        }

        if (algorithm is null)
        {
            Add("algorithm.unsupported", "The protected header names no signature algorithm that C2PA allows.");
        }

        if (chain is null || signer is null || algorithm is null || unacceptable is not null)
        {
            return new C2paSignatureVerification(manifest, status)
            {
                Algorithm = algorithm?.Name,
                SignerSubject = signer?.Subject,
                SignerIssuer = signer?.Issuer,
                Certificates = chain ?? [],
            };
        }

        List<Certificate> others = [.. chain.Skip(1).Select(Certificate.TryRead).OfType<Certificate>()];
        (DateTimeOffset Time, Certificate Authority)? stamp = TimeStamp(cose, manifest, claim, Add);
        DateTimeOffset? stamped = stamp?.Time;

        // Trust (13.4, 13.5.1.2): the private store, or a path to an anchor of a purpose the certificate has.
        List<Certificate>? path = isPrivate ? null : CertificatePath.Build(signer, others, Anchors(signer), stamped ?? _now);
        bool trusted = isPrivate || path is not null;
        List<Certificate> certificates = path ?? [signer, .. others];
        if (!isPrivate && !CheckRevocation(certificates, path is not null, cose, stamped, Add))
        {
            trusted = false;
        }

        if (trusted)
        {
            Add("signingCredential.trusted", "The signing credential is trusted.");
        }
        else
        {
            Add("signingCredential.untrusted", "The signing credential does not lead to a trust anchor, or an authority on the way was revoked.");
        }

        bool signed = algorithm.Verify(signer, cose.ToBeSigned("Signature1", claim.Data.Span), cose.Signature.Span);
        if (signed)
        {
            Add("claimSignature.validated", "The claim signature is valid.");
        }
        else
        {
            Add("claimSignature.mismatch", "The claim signature does not match the claim and the signing certificate.");
        }

        // The attested time when there is a trusted time stamp, else now (14.8.2). A claim that was not signed was signed at
        // no time.
        if (!CertificatePath.ValidAt(certificates, stamped ?? _now))
        {
            Add("claimSignature.outsideValidity", "A certificate of the signing credential was not valid at the time.");
        }
        else if (signed)
        {
            Add("claimSignature.insideValidity", "The claim was signed while its certificates were valid.");
        }

        DateTimeOffset? claimed = cose.ClaimedSigningTime;
        if (claimed is DateTimeOffset when)
        {
            bool inside = CertificatePath.ValidAt(certificates, when) && !(when > stamped);
            Add(inside ? "timeOfSigning.insideValidity" : "timeOfSigning.outsideValidity", "The claimed time of signing was checked.");
        }

        return new C2paSignatureVerification(manifest, status)
        {
            Algorithm = algorithm.Name,
            SignerSubject = signer.Subject,
            SignerIssuer = signer.Issuer,
            SignerSerialNumber = signer.SerialNumber.ToString(CultureInfo.InvariantCulture),
            Certificates = chain,
            TimeStamp = stamped,
            TimeStampAuthority = stamp?.Authority.Subject,
            TimeStampCertificate = stamp?.Authority.Data ?? default,
            ClaimedSigningTime = claimed,
        };
    }

    // The anchors of the purposes the certificate has, and no others (13.5.1.2).
    private List<Anchor> Anchors(Certificate signer)
    {
        List<Anchor> anchors = [];
        foreach (string purpose in signer.ExtendedKeyUsage ?? [])
        {
            IEnumerable<C2paTrustAnchor> configured = purpose == ContentCredentialsOptions.ClaimSigningPurpose ? options.TrustAnchors : [];
            if (options.PurposeTrustAnchors.TryGetValue(purpose, out IList<C2paTrustAnchor>? more))
            {
                configured = configured.Concat(more);
            }

            anchors.AddRange(configured.Select(a => new Anchor(a.Parsed, a.NotBefore, a.NotAfter)));
        }

        return anchors;
    }

    // The header's time stamp, or else one that a time stamp assertion holds for this manifest (14.8.1).
    private (DateTimeOffset, Certificate)? TimeStamp(CoseSignature cose, C2paManifest manifest, C2paClaim claim, Action<string, string> add)
    {
        CborItem? first = cose.Header("sigTst");
        CborItem? second = cose.Header("sigTst2");
        if (first is not null && second is not null)
        {
            add("timeStamp.malformed", "The claim signature has both sigTst and sigTst2.");
        }
        else if ((second ?? first) is CborItem header)
        {
            if (header["tstTokens"] is not { Major: CborItem.Array, Items: [var only] }
                || only["val"] is not { Major: CborItem.Bytes } value)
            {
                add("timeStamp.malformed", "The time stamp header does not hold exactly one token.");
            }
            else
            {
                // A v1 stamp is over the claim, a v2 stamp over the signature field (10.3.2.5.2).
                TimeStampToken? token = second is null
                    ? TimeStampToken.TryReadResponse(value.Content)
                    : TimeStampToken.TryRead(value.Content);
                ReadOnlyMemory<byte> payload = second is null ? claim.Data : cose.EncodedSignature;
                if (CheckTimeStamp(token, cose.ToBeSigned("CounterSignature", payload.Span), add) is { } stamp)
                {
                    return stamp;
                }
            }
        }

        foreach (C2paTimeStampAssertion assertion in store.Manifests.SelectMany(m => m.Assertions).OfType<C2paTimeStampAssertion>().Take(MaxStored))
        {
            if (assertion.Tokens.TryGetValue(manifest.Label, out ReadOnlyMemory<byte> data)
                && CheckTimeStamp(
                    TimeStampToken.TryRead(data), cose.ToBeSigned("CounterSignature", cose.EncodedSignature.Span), add) is { } stamp)
            {
                return stamp;
            }
        }

        return null;
    }

    // 14.8.2, in its order. A time stamp that fails is ignored, with an informational code saying why.
    private (DateTimeOffset, Certificate)? CheckTimeStamp(TimeStampToken? token, byte[] stamped, Action<string, string> add)
    {
        (DateTimeOffset, Certificate)? Ignore(string code, string explanation)
        {
            add(code, explanation);
            return null;
        }

        if (token is null)
        {
            return Ignore("timeStamp.malformed", "The time stamp is not an RFC 3161 time stamp.");
        }

        if (!token.HasAllowedAlgorithm)
        {
            return Ignore("timeStamp.untrusted", "The time stamp's signature algorithm is not allowed.");
        }

        if (token.Signer() is not Certificate authority)
        {
            return Ignore("timeStamp.untrusted", "The time stamp does not hold its authority's certificate.");
        }

        if (!token.VerifySignature(authority))
        {
            return Ignore("timeStamp.mismatch", "The time stamp's signature is not valid.");
        }

        if (SignatureAlgorithms.Hash(token.ImprintAlgorithm) is not HashAlgorithmName hash)
        {
            return Ignore("timeStamp.untrusted", "The time stamp's imprint hash algorithm is not allowed.");
        }

        if (!CryptographicOperations.HashData(hash, stamped).AsSpan().SequenceEqual(token.Imprint.Span))
        {
            return Ignore("timeStamp.mismatch", "The time stamp is not of this claim signature.");
        }

        if (CertificateProfile.CheckEndEntity(authority, CertificatePurpose.TimeStamping) is string fault)
        {
            add("timeStamp.credentialInvalid", "The time stamping certificate does not meet the profile. " + fault);
            return Ignore("timeStamp.untrusted", "The time stamping authority is not trusted.");
        }

        List<Anchor> anchors = [.. options.TimeStampTrustAnchors.Select(a => new Anchor(a.Parsed, a.NotBefore, a.NotAfter))];
        if (CertificatePath.Build(authority, token.Certificates, anchors, token.Time) is not List<Certificate> path)
        {
            return Ignore("timeStamp.untrusted", "The time stamping authority does not lead to a time stamp trust anchor.");
        }

        if (!CertificatePath.ValidAt(path, token.Time))
        {
            return Ignore("timeStamp.outsideValidity", "The time stamp was made outside its certificates' validity.");
        }

        add("timeStamp.trusted", "The time stamping authority is trusted.");
        add("timeStamp.validated", "The time stamp is valid.");
        return (token.Time, authority);
    }

    // Revocation of the signer and of every authority below the anchor (14.9). Returns false when an authority was revoked,
    // which makes the credential untrusted.
    private bool CheckRevocation(
        List<Certificate> certificates, bool trusted, CoseSignature cose, DateTimeOffset? stamped, Action<string, string> add)
    {
        List<OcspResponse> stored = [.. Stapled(cose), .. _asserted];
        for (int i = 0; i < certificates.Count; i++)
        {
            Certificate certificate = certificates[i];
            Certificate? issuer = certificates.Skip(i + 1).FirstOrDefault(c => Certificate.SameName(c.SubjectData, certificate.IssuerData));
            if (issuer is null)
            {
                if (i == 0 && certificate.OcspUrls.Count > 0)
                {
                    add("signingCredential.ocsp.skipped", "No online revocation check was made: the issuer's certificate is not known.");
                }

                continue;
            }

            (bool good, bool bad) = Stored(stored, certificate, issuer, i == 0, stamped);
            if (i > 0)
            {
                if (bad || (trusted && AuthorityRevokedOnline(certificate, issuer, stamped ?? _now)))
                {
                    return false;
                }
            }
            else if (good)
            {
                add("signingCredential.ocsp.notRevoked", "A stored OCSP response says the signing certificate was not revoked.");
            }
            else if (bad)
            {
                add("signingCredential.ocsp.revoked", "A stored OCSP response says the signing certificate was revoked.");
            }
            else if (certificate.OcspUrls.Count > 0)
            {
                // A certificate that leads to no anchor is not asked about: its URL is whatever its maker chose.
                if (options.Http is null || !trusted)
                {
                    add("signingCredential.ocsp.skipped", "No online revocation check was made.");
                }
                else
                {
                    CheckOnline(certificate, issuer, stamped, add);
                }
            }
        }

        return true;
    }

    // What stored responses show (14.9.1): a good one that covers the attested time, or a revocation.
    private (bool Good, bool Bad) Stored(
        List<OcspResponse> responses, Certificate certificate, Certificate issuer, bool isSigner, DateTimeOffset? stamped)
    {
        bool good = false;
        bool bad = false;
        foreach (OcspResponse response in responses)
        {
            if (response.About(certificate, issuer) is not OcspSingle single || _now < single.ThisUpdate
                || single.Status == OcspCertificateStatus.Unknown || single.Reason == OcspSingle.RemoveFromCrl)
            {
                continue;
            }

            bool revoked = single.Status == OcspCertificateStatus.Revoked;
            if (!isSigner)
            {
                // An authority counts as revoked from its revocation on.
                bad |= revoked && single.RevocationTime <= (stamped ?? _now);
            }
            else if (stamped is DateTimeOffset time && time <= single.End)
            {
                good |= !revoked;
                bad |= revoked;
            }
            else if (stamped is null)
            {
                // Without a time stamp there is nothing to show it was signed before: a revoked certificate is revoked.
                bad |= revoked;
            }
        }

        return (good, bad);
    }

    private bool AuthorityRevokedOnline(Certificate certificate, Certificate issuer, DateTimeOffset at) =>
        options.Http is not null && certificate.OcspUrls.Count > 0
        && Online(certificate, issuer) is { Status: OcspCertificateStatus.Revoked } single
        && single.Reason != OcspSingle.RemoveFromCrl && single.RevocationTime <= at;

    private OcspSingle? Online(Certificate certificate, Certificate issuer)
    {
        if (!Uri.TryCreate(certificate.OcspUrls[0], UriKind.Absolute, out Uri? url)
            || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        OcspQuery query = new(url.AbsoluteUri, OcspResponse.Request(certificate, issuer));
        if (answers.TryGetValue(Key(query), out OcspResponse? response))
        {
            return response?.About(certificate, issuer);
        }

        if (Wanted.Count < MaxQueries && !Wanted.Exists(w => Key(w) == Key(query)))
        {
            Wanted.Add(query);
        }

        return null;
    }

    // 14.9.2 for the signer's certificate.
    private void CheckOnline(Certificate certificate, Certificate issuer, DateTimeOffset? stamped, Action<string, string> add)
    {
        if (Online(certificate, issuer) is not OcspSingle single)
        {
            add("signingCredential.ocsp.inaccessible", "The OCSP responder gave no response that could be accepted.");
            return;
        }

        DateTimeOffset time = stamped ?? _now;

        // A response made now speaks for an earlier attested time too: the certificate was not revoked then.
        bool covers = (time >= single.ThisUpdate && time <= single.End) || stamped < single.ThisUpdate;
        bool good = single.Status == OcspCertificateStatus.Good || single.Reason == OcspSingle.RemoveFromCrl;
        if (single.Status == OcspCertificateStatus.Unknown)
        {
            add("signingCredential.ocsp.unknown", "The OCSP responder does not know the signing certificate.");
        }
        else if (good ? covers : covers && stamped < single.RevocationTime)
        {
            add("signingCredential.ocsp.notRevoked", "The OCSP responder says the signing certificate was not revoked.");
        }
        else if (good)
        {
            add("signingCredential.ocsp.inaccessible", "The OCSP response is out of date.");
        }
        else
        {
            add("signingCredential.ocsp.revoked", "The OCSP responder says the signing certificate was revoked.");
        }
    }
}
