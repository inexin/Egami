using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using Egami.ContentCredentials;

using Pki = Egami.Tests.Credentials.TestPki;

namespace Egami.Tests.Credentials;

/// <summary>Claim signatures, certificates, time stamps and revocation (C2PA 2.5, clauses 12, 13, 14.7 to 14.9).</summary>
public class SignatureValidationTests
{
    private const string Label = "urn:c2pa:test";
    private const string OcspUrl = "http://ocsp.example/";

    private static readonly TestCertificate Root = Pki.Issue("Root", null, CertificateShape.Ca);
    private static readonly TestCertificate Authority = Pki.Issue("Issuer", Root, CertificateShape.Ca with { PathLength = 0 });
    private static readonly TestCertificate Leaf = Pki.Issue("Signer", Authority, new CertificateShape());
    private static readonly TestCertificate TsaRoot = Pki.Issue("TSA Root", null, CertificateShape.Ca);
    private static readonly TestCertificate Tsa = Pki.Issue("TSA", TsaRoot, Stamping());

    private static readonly DateTimeOffset Stamped = Pki.Now.AddDays(-30);

    private static CertificateShape Stamping() => new() { Purposes = ["1.3.6.1.5.5.7.3.8"] };

    private static ContentCredentialsOptions Options(TestCertificate? root = null) => new()
    {
        TrustAnchors = { new C2paTrustAnchor((root ?? Root).Data) },
        TimeStampTrustAnchors = { new C2paTrustAnchor(TsaRoot.Data) },
        Time = Pki.Now,
    };

    // A store with one signed manifest; the claim is the payload.
    private static byte[] Signed(
        Func<byte[], byte[]> sign, string? signatureUri = null, params byte[][] assertions)
    {
        Dictionary<string, object> claim = C2paBuilder.ClaimV2("c2pa.actions.v2");
        if (signatureUri is not null)
        {
            claim["signature"] = signatureUri;
        }

        byte[] signature = sign(C2paBuilder.Cbor(claim));
        return C2paBuilder.Store(C2paBuilder.Super(
            "c2ma",
            Label,
            C2paBuilder.Assertions([C2paBuilder.Assertion("c2pa.actions.v2", C2paBuilder.Actions("c2pa.created")), .. assertions]),
            C2paBuilder.Claim(claim),
            C2paBuilder.Super("c2cs", "c2pa.signature", C2paBuilder.Box("cbor", signature))));
    }

    // Signed by a certificate whose chain is in the protected header, with what goes beside it.
    private static byte[] ByLeaf(
        TestCertificate? leaf = null, Func<byte[], byte[], (object, object)[]>? unprotected = null,
        (object, object)[]? more = null, params TestCertificate[] chain)
    {
        leaf ??= Leaf;
        chain = chain.Length == 0 ? [leaf, Authority] : chain;
        return Signed(claim => Pki.Sign(
            claim, leaf.Key, [(1, leaf.Key.CoseAlgorithm), (33, Pki.Chain(chain)), .. more ?? []],
            signature => unprotected?.Invoke(claim, signature) ?? []));
    }

    // The bytes a time stamp of this signature stamps.
    private static byte[] Countersigned(byte[] payload, TestCertificate leaf) =>
        Pki.SigStructure("CounterSignature", Pki.Map((1, leaf.Key.CoseAlgorithm), (33, Pki.Chain(leaf, Authority))), payload);

    private static (object, object) SigTst2(byte[] signature, DateTimeOffset time, TestCertificate? leaf = null, TestCertificate? tsa = null) =>
        ("sigTst2", Pki.Tokens(Pki.TimeStamp(Countersigned(signature, leaf ?? Leaf), tsa ?? Tsa, time)));

    private static C2paSignatureVerification Verify(byte[] store, ContentCredentialsOptions? options = null) =>
        Assert.Single(C2paManifestStore.Parse(store).VerifySignatures(options ?? Options()));

    private static string[] Codes(C2paSignatureVerification result) => [.. result.Status.Select(s => s.Code)];

    private static string[] Verified(byte[] store, ContentCredentialsOptions? options = null) => Codes(Verify(store, options));

    [Fact]
    public void ASignerThatChainsToAnAnchorIsTrusted()
    {
        C2paSignatureVerification result = Verify(ByLeaf());
        Assert.Equal(["signingCredential.trusted", "claimSignature.validated", "claimSignature.insideValidity"], Codes(result));
        Assert.True(result.IsSignatureValid);
        Assert.True(result.IsSignerTrusted);
        Assert.True(result.HasNoFailure);
        Assert.Equal("ES256", result.Algorithm);
        Assert.Equal("CN=Signer, O=Egami Tests", result.SignerSubject);
        Assert.Equal("CN=Issuer, O=Egami Tests", result.SignerIssuer);
        Assert.Equal(Leaf.Serial.ToString(System.Globalization.CultureInfo.InvariantCulture), result.SignerSerialNumber);
        Assert.Equal(2, result.Certificates.Count);
        Assert.Null(result.TimeStamp);
        Assert.All(result.Status, s => Assert.Equal("self#jumbf=/c2pa/urn:c2pa:test/c2pa.signature", s.Uri));
        Assert.All(result.Status, s => Assert.Equal(C2paStatusKind.Success, s.Kind));
    }

    [Fact]
    public void NothingIsTrustedByDefault()
    {
        C2paSignatureVerification result = Assert.Single(C2paManifestStore.Parse(ByLeaf()).VerifySignatures());
        Assert.Equal("signingCredential.untrusted", result.Status[0].Code);
        Assert.Equal(C2paStatusKind.Failure, result.Status[0].Kind);
        Assert.True(result.IsSignatureValid);
        Assert.False(result.IsSignerTrusted);
        Assert.False(result.HasNoFailure);
    }

    [Theory]
    [InlineData(-7, 256)]
    [InlineData(-9, 256)]
    [InlineData(-35, 384)]
    [InlineData(-51, 384)]
    [InlineData(-36, 521)]
    [InlineData(-52, 521)]
    [InlineData(-37, 0)]
    [InlineData(-38, 0)]
    [InlineData(-39, 0)]
    [InlineData(-8, -1)]
    public void EveryAllowedAlgorithmVerifies(int algorithm, int curve)
    {
        TestKey key = curve switch
        {
            0 => TestKey.Rsa(),
            -1 => TestKey.Edwards(SHA256.HashData([1, 2, 3])),
            256 => TestKey.Ec(ECCurve.NamedCurves.nistP256),
            384 => TestKey.Ec(ECCurve.NamedCurves.nistP384),
            _ => TestKey.Ec(ECCurve.NamedCurves.nistP521),
        };
        TestCertificate leaf = Pki.Issue("Signer", Authority, new CertificateShape(), key);
        byte[] store = Signed(claim => Pki.Sign(claim, key, [(1, algorithm), (33, Pki.Chain(leaf, Authority))], algorithm: algorithm));
        Assert.Equal(["signingCredential.trusted", "claimSignature.validated", "claimSignature.insideValidity"], Verified(store));

        byte[] changed = [.. store];
        changed[changed.AsSpan().IndexOf("xmp:iid:1"u8)] ^= 1;
        Assert.Contains("claimSignature.mismatch", Verified(changed));
        Assert.DoesNotContain("claimSignature.insideValidity", Verified(changed));
    }

    [Fact]
    public void AKeyThatDoesNotSuitTheAlgorithmVerifiesNothing()
    {
        // ES384 with a P-256 key.
        byte[] store = Signed(claim => Pki.Sign(claim, Leaf.Key, [(1, -35), (33, Pki.Chain(Leaf, Authority))], algorithm: -35));
        Assert.Contains("claimSignature.mismatch", Verified(store));

        byte[] wrong = Signed(claim => Pki.Sign(claim, Leaf.Key, [(1, -37), (33, Pki.Chain(Leaf, Authority))], algorithm: -7));
        Assert.Contains("claimSignature.mismatch", Verified(wrong));
    }

    [Theory]
    [InlineData(-19)]
    [InlineData(-47)]
    [InlineData(-257)]
    [InlineData(0)]
    public void OtherAlgorithmsAreUnsupported(int algorithm)
    {
        byte[] store = Signed(claim => Pki.Sign(claim, Leaf.Key, [(1, algorithm), (33, Pki.Chain(Leaf, Authority))]));
        Assert.Equal(["algorithm.unsupported"], Verified(store));
    }

    [Fact]
    public void TheAlgorithmMustBeInTheProtectedHeader()
    {
        byte[] store = Signed(claim => Pki.Sign(claim, Leaf.Key, [(33, Pki.Chain(Leaf, Authority))], _ => [(1, -7)]));
        Assert.Equal(["algorithm.unsupported"], Verified(store));
    }

    [Fact]
    public void TheSignatureFieldMustNameTheManifestsOwnSignature()
    {
        static byte[] Store(string uri) => Signed(
            claim => Pki.Sign(claim, Leaf.Key, [(1, -7), (33, Pki.Chain(Leaf, Authority))]), uri);

        Assert.Contains("claimSignature.validated", Verified(Store("self#jumbf=/c2pa/urn:c2pa:test/c2pa.signature")));
        Assert.Equal(["claimSignature.missing"], Verified(Store("self#jumbf=/c2pa/urn:c2pa:other/c2pa.signature")));
        Assert.Equal(["claimSignature.missing"], Verified(Store("self#jumbf=c2pa.claim.v2")));
    }

    [Fact]
    public void MalformedSignaturesAreMismatches()
    {
        byte[] good = Pki.Sign([1], Leaf.Key, [(1, -7), (33, Pki.Chain(Leaf, Authority))]);
        byte[][] bad =
        [
            C2paBuilder.Cbor(new byte[] { 1, 2, 3 }),
            good[1..],
            [0xD2, 0x83, 0x40, 0xA0, 0xF6],
            [0xD2, 0x84, 0x40, 0xA0, 0xF6, 0x40],
            [0xD2, 0x84, 0x41, 0x01, 0xA0, 0xF6, 0x40],
        ];
        foreach (byte[] signature in bad)
        {
            Assert.Equal(["claimSignature.mismatch"], Verified(Signed(_ => signature)));
        }
    }

    [Fact]
    public void ThePayloadMustBeNil()
    {
        byte[] store = Signed(claim =>
        {
            byte[] cose = Pki.Sign(claim, Leaf.Key, [(1, -7), (33, Pki.Chain(Leaf, Authority))]);
            // The empty unprotected map, then nil, then the signature's byte string.
            int nil = cose.AsSpan().IndexOf(new byte[] { 0xA0, 0xF6, 0x58, 0x40 }) + 1;
            return [.. cose[..nil], 0x40, .. cose[(nil + 1)..]];
        });
        Assert.Equal(["claimSignature.mismatch"], Verified(store));
    }

    [Fact]
    public void CriticalHeadersMustBeUnderstood()
    {
        Assert.Equal(["claimSignature.mismatch"], Verified(ByLeaf(more: [(2, new object[] { "other" }), ("other", 1)])));
        Assert.Contains("claimSignature.validated", Verified(ByLeaf(more: [(2, new object[] { 33 })])));
        Assert.Equal(["claimSignature.mismatch"], Verified(ByLeaf(unprotected: (_, _) => [(2, new object[] { 33 })])));
    }

    [Fact]
    public void ExactlyOneCredential()
    {
        object chain = Pki.Chain(Leaf, Authority);
        static byte[] With((object, object)[] guarded, (object, object)[] open) =>
            Signed(claim => Pki.Sign(claim, Leaf.Key, [(1, -7), .. guarded], _ => open));

        Assert.Equal(["signingCredential.invalid"], Verified(With([], [])));
        Assert.Equal(["signingCredential.invalid"], Verified(With([(33, chain)], [(33, chain)])));
        Assert.Equal(["signingCredential.invalid"], Verified(With([("x5chain", chain)], [("x5chain", chain)])));
        Assert.Equal(["signingCredential.invalid"], Verified(With([(33, "text")], [])));
        Assert.Equal(["signingCredential.invalid"], Verified(With([(33, Array.Empty<object>())], [])));
        Assert.Equal(["signingCredential.invalid"], Verified(With([(33, new byte[] { 1, 2 })], [])));

        // Either label, either bucket; 33 counts over "x5chain".
        Assert.Contains("claimSignature.validated", Verified(With([("x5chain", chain)], [])));
        Assert.Contains("claimSignature.validated", Verified(With([], [(33, chain)])));
        Assert.Contains("claimSignature.validated", Verified(With([], [("x5chain", chain)])));
        Assert.Contains("claimSignature.validated", Verified(With([(33, chain)], [("x5chain", new byte[] { 1 })])));
    }

    public static TheoryData<string> ProfileFaults => new(
        "ca", "keyCertSign", "noUsage", "noDigitalSignature", "noPurpose", "anyPurpose", "timeStamping", "ocspSigning",
        "noKeyIdentifier", "shortRsa", "curve", "critical");

    [Theory]
    [MemberData(nameof(ProfileFaults))]
    public void ACertificateOutsideTheProfileIsInvalid(string fault)
    {
        CertificateShape shape = new();
        CertificateShape faulty = fault switch
        {
            "ca" => shape with { Authority = true },
            "keyCertSign" => shape with { Usage = X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyCertSign },
            "noUsage" => shape with { Usage = null },
            "noDigitalSignature" => shape with { Usage = X509KeyUsageFlags.NonRepudiation },
            "noPurpose" => shape with { Purposes = [] },
            "anyPurpose" => shape with { Purposes = [ContentCredentialsOptions.ClaimSigningPurpose, "2.5.29.37.0"] },
            "timeStamping" => shape with { Purposes = [ContentCredentialsOptions.ClaimSigningPurpose, "1.3.6.1.5.5.7.3.8"] },
            "ocspSigning" => shape with { Purposes = [ContentCredentialsOptions.ClaimSigningPurpose, "1.3.6.1.5.5.7.3.9"] },
            "noKeyIdentifier" => shape with { KeyIdentifiers = false },
            "critical" => shape with { Extra = new X509Extension("1.2.3.4.5", [5, 0], true) },
            _ => shape,
        };
        TestKey? key = fault == "shortRsa" ? TestKey.Rsa(1024)
            : fault == "curve" ? TestKey.OnBrainpool() : null;
        TestCertificate leaf = Pki.Issue("Faulty", Authority, faulty, key);
        byte[] store = Signed(claim => Pki.Sign(claim, leaf.Key, [(1, leaf.Key.CoseAlgorithm), (33, Pki.Chain(leaf, Authority))]));
        C2paSignatureVerification result = Verify(store);
        Assert.Equal(["signingCredential.invalid"], Codes(result));
        Assert.Equal("CN=Faulty, O=Egami Tests", result.SignerSubject);

        // The private store takes a certificate as it is (13.5.1.2).
        ContentCredentialsOptions options = Options();
        options.PrivateCredentials.Add(leaf.Data);
        if (fault is not ("shortRsa" or "curve"))
        {
            Assert.Equal(
                ["signingCredential.trusted", "claimSignature.validated", "claimSignature.insideValidity"], Verified(store, options));
        }
    }

    [Fact]
    public void AnAnchorServesOnlyItsPurposes()
    {
        TestCertificate mail = Pki.Issue("Mail", Authority, new CertificateShape { Purposes = ["1.3.6.1.5.5.7.3.4"] });
        byte[] store = ByLeaf(mail, chain: [mail, Authority]);
        Assert.Contains("signingCredential.untrusted", Verified(store));

        ContentCredentialsOptions options = Options();
        options.PurposeTrustAnchors["1.3.6.1.5.5.7.3.4"] = [new C2paTrustAnchor(Root.Data)];
        Assert.Contains("signingCredential.trusted", Verified(store, options));

        // The list of another purpose does not help.
        ContentCredentialsOptions other = Options(TsaRoot);
        other.PurposeTrustAnchors["1.3.6.1.5.5.7.3.4"] = [new C2paTrustAnchor(Root.Data)];
        Assert.Contains("signingCredential.untrusted", Verified(ByLeaf(), other));
    }

    [Fact]
    public void AnAnchorHasAPeriod()
    {
        static ContentCredentialsOptions Window(DateTimeOffset? from, DateTimeOffset? to) => new()
        {
            TrustAnchors = { new C2paTrustAnchor(Root.Data) { NotBefore = from, NotAfter = to } },
            Time = Pki.Now,
        };

        Assert.Contains("signingCredential.trusted", Verified(ByLeaf(), Window(Pki.Now.AddDays(-1), Pki.Now.AddDays(1))));
        Assert.Contains("signingCredential.untrusted", Verified(ByLeaf(), Window(Pki.Now.AddDays(1), null)));
        Assert.Contains("signingCredential.untrusted", Verified(ByLeaf(), Window(null, Pki.Now.AddDays(-1))));
    }

    [Fact]
    public void PathLengthAndNameConstraintsHold()
    {
        TestCertificate second = Pki.Issue("Second", Authority, CertificateShape.Ca);
        TestCertificate deep = Pki.Issue("Deep", second, new CertificateShape());
        Assert.Contains("signingCredential.untrusted", Verified(ByLeaf(deep, chain: [deep, second, Authority])));

        TestCertificate free = Pki.Issue("Free", Root, CertificateShape.Ca);
        TestCertificate under = Pki.Issue("Free second", free, CertificateShape.Ca);
        TestCertificate leaf = Pki.Issue("Under", under, new CertificateShape());
        Assert.Contains("signingCredential.trusted", Verified(ByLeaf(leaf, chain: [leaf, under, free])));

        // Without the authority between, or with a certificate that is no authority, there is no path.
        Assert.Contains("signingCredential.untrusted", Verified(ByLeaf(leaf, chain: [leaf, under])));
        TestCertificate notCa = Pki.Issue("Not an authority", Root, new CertificateShape());
        TestCertificate child = Pki.Issue("Child", notCa, new CertificateShape());
        Assert.Contains("signingCredential.untrusted", Verified(ByLeaf(child, chain: [child, notCa])));

        // Permitted directory names that the signer is not under.
        System.Formats.Asn1.AsnWriter writer = new(System.Formats.Asn1.AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence(new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 0, true)))
        using (writer.PushSequence())
        using (writer.PushSequence(new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 4, true)))
        {
            writer.WriteEncodedValue(new X500DistinguishedName("O=Other").RawData);
        }

        TestCertificate narrow = Pki.Issue(
            "Narrow", Root, CertificateShape.Ca with { Extra = new X509Extension("2.5.29.30", writer.Encode(), true) });
        TestCertificate outside = Pki.Issue("Outside", narrow, new CertificateShape());
        Assert.Contains("signingCredential.untrusted", Verified(ByLeaf(outside, chain: [outside, narrow])));
    }

    [Fact]
    public void AManifestWithNoClaimIsNotWithoutFailure()
    {
        byte[] store = C2paBuilder.Store(C2paBuilder.Super(
            "c2ma",
            Label,
            C2paBuilder.Assertions([C2paBuilder.Assertion("c2pa.actions.v2", C2paBuilder.Actions("c2pa.created"))]),
            C2paBuilder.Signature()));

        Assert.False(Verify(store).HasNoFailure);
    }

    // RFC 5280, 4.2.1.10: a mail constraint takes in the subject's emailAddress where there is no alternative name, and a URI
    // that gives no host lies inside what is excluded.
    [Theory]
    [InlineData(1, "bad.com", "Mail, OID.1.2.840.113549.1.9.1=a@bad.com", null, false)]
    [InlineData(1, "bad.com", "Mail, OID.1.2.840.113549.1.9.1=a@good.com", null, true)]
    [InlineData(6, "bad.com", "Web", "http://bad.com:99999/", false)]
    [InlineData(6, "bad.com", "Web", "urn:example:name", false)]
    [InlineData(6, "bad.com", "Web", "http://good.com/", true)]
    public void AnExcludedNameIsKeptOutInEveryForm(int form, string excluded, string subject, string? uri, bool trusted)
    {
        System.Formats.Asn1.AsnWriter writer = new(System.Formats.Asn1.AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence(new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 1, true)))
        using (writer.PushSequence())
        {
            writer.WriteCharacterString(
                System.Formats.Asn1.UniversalTagNumber.IA5String, excluded,
                new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, form));
        }

        X509Extension? names = null;
        if (uri is not null)
        {
            System.Formats.Asn1.AsnWriter alternative = new(System.Formats.Asn1.AsnEncodingRules.DER);
            using (alternative.PushSequence())
            {
                alternative.WriteCharacterString(
                    System.Formats.Asn1.UniversalTagNumber.IA5String, uri,
                    new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 6));
            }

            names = new X509Extension("2.5.29.17", alternative.Encode(), false);
        }

        TestCertificate authority = Pki.Issue(
            "Constrained", Root, CertificateShape.Ca with { Extra = new X509Extension("2.5.29.30", writer.Encode(), true) });
        TestCertificate leaf = Pki.Issue(subject, authority, new CertificateShape { Extra = names });

        Assert.Contains(
            trusted ? "signingCredential.trusted" : "signingCredential.untrusted", Verified(ByLeaf(leaf, chain: [leaf, authority])));
    }

    [Theory]
    [InlineData("a@bad.com", false)]
    [InlineData("a@good.com", true)]
    [InlineData("\u00e9@good.com", false)]
    public void ASubjectMailAddressIsReadByItsStringType(string address, bool trusted)
    {
        System.Formats.Asn1.AsnWriter constraints = new(System.Formats.Asn1.AsnEncodingRules.DER);
        using (constraints.PushSequence())
        using (constraints.PushSequence(new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 1, true)))
        using (constraints.PushSequence())
        {
            constraints.WriteCharacterString(
                System.Formats.Asn1.UniversalTagNumber.IA5String, "bad.com",
                new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 1));
        }

        System.Formats.Asn1.AsnWriter subject = new(System.Formats.Asn1.AsnEncodingRules.DER);
        using (subject.PushSequence())
        {
            foreach ((string oid, System.Formats.Asn1.UniversalTagNumber type, string value) in new[]
            {
                ("2.5.4.3", System.Formats.Asn1.UniversalTagNumber.UTF8String, "Mail"),
                ("2.5.4.10", System.Formats.Asn1.UniversalTagNumber.UTF8String, "Egami Tests"),
                ("1.2.840.113549.1.9.1", System.Formats.Asn1.UniversalTagNumber.BMPString, address),
            })
            {
                using (subject.PushSetOf())
                using (subject.PushSequence())
                {
                    subject.WriteObjectIdentifier(oid);
                    subject.WriteCharacterString(type, value);
                }
            }
        }

        TestCertificate authority = Pki.Issue(
            "Constrained", Root, CertificateShape.Ca with { Extra = new X509Extension("2.5.29.30", constraints.Encode(), true) });
        TestCertificate leaf = Pki.Issue("Mail", authority, new CertificateShape { Subject = new X500DistinguishedName(subject.Encode()) });

        Assert.Contains(
            trusted ? "signingCredential.trusted" : "signingCredential.untrusted", Verified(ByLeaf(leaf, chain: [leaf, authority])));
    }

    [Fact]
    public void WithoutATimeStampTheCertificateMustBeValidNow()
    {
        TestCertificate old = Pki.Issue("Old", Authority, new CertificateShape { NotAfter = Pki.Now.AddDays(-10) });
        Assert.Equal(
            ["signingCredential.trusted", "claimSignature.validated", "claimSignature.outsideValidity"],
            Verified(ByLeaf(old)));
    }

    [Fact]
    public void ATimeStampKeepsAnExpiredCertificateValid()
    {
        TestCertificate old = Pki.Issue("Old", Authority, new CertificateShape { NotAfter = Pki.Now.AddDays(-10) });
        C2paSignatureVerification result = Verify(ByLeaf(old, (_, signature) => [SigTst2(signature, Stamped, old)]));
        Assert.Equal(
            ["timeStamp.trusted", "timeStamp.validated", "signingCredential.trusted", "claimSignature.validated",
                "claimSignature.insideValidity"],
            Codes(result));
        Assert.Equal(Stamped, result.TimeStamp);
        Assert.Equal("CN=TSA, O=Egami Tests", result.TimeStampAuthority);

        // Stamped after the certificate expired.
        Assert.Contains(
            "claimSignature.outsideValidity",
            Verified(ByLeaf(old, (_, signature) => [SigTst2(signature, Pki.Now.AddDays(-5), old)])));
    }

    [Fact]
    public void AVersionOneTimeStampIsOverTheClaim()
    {
        byte[] store = ByLeaf(unprotected: (claim, _) =>
            [("sigTst", Pki.Tokens(Pki.Response(Pki.TimeStamp(Countersigned(claim, Leaf), Tsa, Stamped))))]);
        Assert.Equal(Stamped, Verify(store).TimeStamp);

        byte[] refused = ByLeaf(unprotected: (claim, _) =>
            [("sigTst", Pki.Tokens(Pki.Response(Pki.TimeStamp(Countersigned(claim, Leaf), Tsa, Stamped), status: 2)))]);
        Assert.Contains("timeStamp.malformed", Verified(refused));

        // A v2 stamp over the claim does not fit.
        byte[] mixed = ByLeaf(unprotected: (claim, _) =>
            [("sigTst2", Pki.Tokens(Pki.TimeStamp(Countersigned(claim, Leaf), Tsa, Stamped)))]);
        Assert.Contains("timeStamp.mismatch", Verified(mixed));
    }

    [Fact]
    public void TimeStampsThatFailAreIgnored()
    {
        void Expect(string code, Func<byte[], (object, object)[]> headers, ContentCredentialsOptions? options = null)
        {
            C2paSignatureVerification result = Verify(ByLeaf(unprotected: (_, signature) => headers(signature)), options);
            Assert.Contains(code, Codes(result));
            Assert.DoesNotContain("timeStamp.validated", Codes(result));
            Assert.Null(result.TimeStamp);

            // The signature itself still counts, with the current time.
            Assert.Contains("claimSignature.insideValidity", Codes(result));
            Assert.Equal(C2paStatusKind.Informational, result.Status.First(s => s.Code == code).Kind);
        }

        byte[] Token(byte[] signature, TestCertificate? tsa = null, DateTimeOffset? time = null, bool digest = false, bool certificate = false) =>
            Pki.TimeStamp(Countersigned(signature, Leaf), tsa ?? Tsa, time ?? Stamped, null, digest, certificate);

        Expect("timeStamp.malformed", s => [("sigTst2", Pki.Tokens(Token(s), Token(s)))]);
        Expect("timeStamp.malformed", _ => [("sigTst2", Pki.Tokens([1, 2, 3]))]);
        Expect("timeStamp.malformed", _ => [("sigTst2", 5)]);
        Expect("timeStamp.malformed", s => [("sigTst2", Pki.Tokens(Token(s))), ("sigTst", Pki.Tokens(Token(s)))]);
        Expect("timeStamp.mismatch", _ => [("sigTst2", Pki.Tokens(Token([0x41, 0])))]);
        Expect("timeStamp.mismatch", s => [("sigTst2", Pki.Tokens(Token(s, digest: true)))]);
        Expect("timeStamp.mismatch", s => [("sigTst2", Pki.Tokens(Token(s, certificate: true)))]);
        Expect("timeStamp.untrusted", s => [("sigTst2", Pki.Tokens(Token(s)))], new ContentCredentialsOptions
        {
            TrustAnchors = { new C2paTrustAnchor(Root.Data) },
            TimeStampTrustAnchors = { new C2paTrustAnchor(Root.Data) },
            Time = Pki.Now,
        });

        TestCertificate wrong = Pki.Issue("Not a TSA", TsaRoot, new CertificateShape());
        Expect("timeStamp.credentialInvalid", s => [("sigTst2", Pki.Tokens(Token(s, wrong)))]);
        Expect("timeStamp.untrusted", s => [("sigTst2", Pki.Tokens(Token(s, wrong)))]);

        TestCertificate brief = Pki.Issue("Brief TSA", TsaRoot, Stamping() with { NotAfter = Stamped.AddDays(-1) });
        Expect("timeStamp.outsideValidity", s => [("sigTst2", Pki.Tokens(Token(s, brief)))]);
    }

    [Fact]
    public void ATimeStampAssertionStandsInForAHeader()
    {
        TestCertificate old = Pki.Issue("Old", Authority, new CertificateShape { NotAfter = Pki.Now.AddDays(-10) });

        // The signature does not depend on the assertion: it is stamped, then added.
        byte[] claim = C2paBuilder.Cbor(C2paBuilder.ClaimV2("c2pa.actions.v2"));
        byte[] cose = Pki.Sign(claim, old.Key, [(1, -7), (33, Pki.Chain(old, Authority))]);
        byte[] signature = cose[cose.AsSpan().LastIndexOf(new byte[] { 0xF6, 0x58, 0x40 })..][1..];
        byte[] token = Pki.TimeStamp(Countersigned(signature, old), Tsa, Stamped);
        byte[] bad = Pki.TimeStamp([1], Tsa, Stamped);

        byte[] Store(object assertion) => Signed(_ => cose, null, C2paBuilder.Assertion("c2pa.time-stamp", assertion));

        byte[] store = Store(new Dictionary<string, object> { [Label] = token });
        C2paSignatureVerification result = Verify(store);
        Assert.Equal(Stamped, result.TimeStamp);
        Assert.Contains("claimSignature.insideValidity", Codes(result));

        Assert.Contains("timeStamp.mismatch", Verified(Store(new Dictionary<string, object> { [Label] = bad })));
        Assert.Null(Verify(Store(new Dictionary<string, object> { ["urn:c2pa:other"] = token })).TimeStamp);
        foreach (object malformed in new object[] { new Dictionary<string, object>(), new object[] { token } })
        {
            C2paStatus status = Assert.Single(
                Verify(Store(malformed)).Status, s => s.Code == "assertion.timestamp.malformed");
            Assert.Equal("self#jumbf=/c2pa/urn:c2pa:test/c2pa.assertions/c2pa.time-stamp", status.Uri);
        }
    }

    [Fact]
    public void TheClaimedTimeOfSigningIsReported()
    {
        static (object, object)[] At(DateTimeOffset time) => [("iat", (int)time.ToUnixTimeSeconds())];

        C2paSignatureVerification inside = Verify(ByLeaf(more: At(Stamped)));
        Assert.Contains("timeOfSigning.insideValidity", Codes(inside));
        Assert.Equal(Stamped, inside.ClaimedSigningTime);
        Assert.Contains("timeOfSigning.outsideValidity", Verified(ByLeaf(more: At(Pki.Start.AddDays(-1)))));
        Assert.Contains(
            "timeOfSigning.insideValidity", Verified(ByLeaf(more: [("iat", new C2paBuilder.Tagged(1, (double)Stamped.ToUnixTimeSeconds()))])));

        // Later than the time stamp.
        byte[] claim = C2paBuilder.Cbor(C2paBuilder.ClaimV2("c2pa.actions.v2"));
        (object, object)[] headers = [(1, -7), (33, Pki.Chain(Leaf, Authority)), .. At(Stamped.AddDays(1))];
        byte[] store = Signed(_ => Pki.Sign(claim, Leaf.Key, headers, signature =>
            [("sigTst2", Pki.Tokens(Pki.TimeStamp(
                Pki.SigStructure("CounterSignature", Pki.Map(headers), signature), Tsa, Stamped)))]));
        string[] codes = Verified(store);
        Assert.Contains("timeStamp.validated", codes);
        Assert.Contains("timeOfSigning.outsideValidity", codes);
    }

    [Fact]
    public void TheSignaturesOfTheFixturesVerify()
    {
        // Made by c2patool with its ES256 and PS256 test certificates.
        string folder = Path.Combine(AppContext.BaseDirectory, "images", "c2pa");
        foreach (string name in new[] { "signed.jpg", "chain.jpg", "update.jpg", "v1.jpg", "signed.png", "signed.avif" })
        {
            C2paManifestStore store = Raster.ReadContentCredentials(Path.Combine(folder, name))!;
            foreach (C2paSignatureVerification result in store.VerifySignatures())
            {
                Assert.True(result.IsSignatureValid, name + ": " + string.Join(", ", Codes(result)));
                Assert.DoesNotContain("signingCredential.invalid", Codes(result));
            }
        }
    }

    [Fact]
    public void TrustListsAreReadFromPem()
    {
        string pem = "Subject\tsomething\n-----BEGIN CERTIFICATE-----\n" + Convert.ToBase64String(Root.Data, Base64FormattingOptions.InsertLineBreaks)
            + "\n-----END CERTIFICATE-----\ntrailing\n-----BEGIN CERTIFICATE-----\r\n" + Convert.ToBase64String(TsaRoot.Data)
            + "\r\n-----END CERTIFICATE-----\n-----BEGIN CERTIFICATE-----\nunfinished";
        IReadOnlyList<C2paTrustAnchor> anchors = C2paTrustAnchor.ReadPem(pem);
        Assert.Equal(2, anchors.Count);
        Assert.Equal(Root.Data, anchors[0].Certificate.ToArray());
        Assert.Empty(C2paTrustAnchor.ReadPem("nothing"));
        Assert.Throws<ArgumentException>(() => new C2paTrustAnchor(new byte[] { 1, 2 }));
    }

    private static TestCertificate Revocable(TestCertificate? issuer = null) =>
        Pki.Issue("Revocable", issuer ?? Authority, new CertificateShape { OcspUrl = OcspUrl });

    private static byte[] Stapled(TestCertificate leaf, DateTimeOffset? stamp, params byte[][] responses) =>
        ByLeaf(leaf, (_, signature) =>
        [
            ("rVals", new Dictionary<string, object> { ["ocspVals"] = responses.Cast<object>().ToArray() }),
            .. stamp is DateTimeOffset time ? [SigTst2(signature, time, leaf)] : Array.Empty<(object, object)>(),
        ]);

    [Fact]
    public void StapledResponsesSayWhetherTheSignerWasRevoked()
    {
        TestCertificate leaf = Revocable();
        TestCertificate responder = Pki.Issue("Responder", Authority, new CertificateShape { Purposes = ["1.3.6.1.5.5.7.3.9"] });
        byte[] good = Pki.Ocsp(leaf, Authority, responder, 0, Stamped.AddDays(-1), Stamped.AddDays(1));
        byte[] later = Pki.Ocsp(leaf, Authority, Authority, 0, Stamped.AddDays(10));
        byte[] old = Pki.Ocsp(leaf, Authority, Authority, 0, Stamped.AddDays(-10), Stamped.AddDays(-9));
        byte[] revoked = Pki.Ocsp(leaf, Authority, responder, 1, Stamped.AddDays(-1), Stamped.AddDays(1), Stamped.AddDays(-2), 1);

        Assert.Contains("signingCredential.ocsp.notRevoked", Verified(Stapled(leaf, Stamped, good)));
        Assert.Contains("signingCredential.ocsp.notRevoked", Verified(Stapled(leaf, Stamped, later)));
        Assert.Contains("signingCredential.ocsp.skipped", Verified(Stapled(leaf, Stamped, old)));
        Assert.Contains("signingCredential.ocsp.revoked", Verified(Stapled(leaf, Stamped, revoked)));
        Assert.Contains("signingCredential.ocsp.notRevoked", Verified(Stapled(leaf, Stamped, revoked, good)));

        // A good response proves nothing without a time stamp; a revocation does.
        Assert.Contains("signingCredential.ocsp.skipped", Verified(Stapled(leaf, null, good)));
        Assert.Contains("signingCredential.ocsp.revoked", Verified(Stapled(leaf, null, revoked)));

        // Signed by another who may not speak for the issuer.
        TestCertificate stranger = Pki.Issue("Stranger", Root, new CertificateShape { Purposes = ["1.3.6.1.5.5.7.3.9"] });
        TestCertificate unfit = Pki.Issue("Unfit", Authority, new CertificateShape());
        foreach (TestCertificate other in new[] { stranger, unfit })
        {
            byte[] forged = Pki.Ocsp(leaf, Authority, other, 1, Stamped.AddDays(-1), Stamped.AddDays(1), Stamped.AddDays(-2));
            Assert.Contains("signingCredential.ocsp.skipped", Verified(Stapled(leaf, Stamped, forged)));
        }

        // About another certificate, or not a response at all.
        byte[] other2 = Pki.Ocsp(Leaf, Authority, Authority, 1, Stamped.AddDays(-1), null, Stamped.AddDays(-2));
        Assert.Contains("signingCredential.ocsp.skipped", Verified(Stapled(leaf, Stamped, other2, [1, 2, 3])));
    }

    [Fact]
    public void ACertificateStatusAssertionHoldsResponsesToo()
    {
        TestCertificate leaf = Revocable();
        byte[] good = Pki.Ocsp(leaf, Authority, Authority, 0, Stamped.AddDays(-1), Stamped.AddDays(1));
        byte[] store = Signed(
            claim => Pki.Sign(claim, leaf.Key, [(1, -7), (33, Pki.Chain(leaf, Authority))], signature =>
                [("sigTst2", Pki.Tokens(Pki.TimeStamp(Countersigned(signature, leaf), Tsa, Stamped)))]),
            null,
            C2paBuilder.Assertion("c2pa.certificate-status", new Dictionary<string, object> { ["ocspVals"] = new object[] { good } }));
        Assert.Contains("signingCredential.ocsp.notRevoked", Verified(store));
    }

    [Fact]
    public void ARevokedAuthorityMakesTheSignerUntrusted()
    {
        byte[] revoked = Pki.Ocsp(Authority, Root, Root, 1, Stamped.AddDays(-1), null, Stamped.AddDays(-2));
        byte[] afterwards = Pki.Ocsp(Authority, Root, Root, 1, Pki.Now.AddDays(-1), null, Pki.Now.AddDays(-2));
        TestCertificate leaf = Revocable();
        byte[] Store(byte[] response) => ByLeaf(
            leaf, (_, signature) =>
            [
                ("rVals", new Dictionary<string, object> { ["ocspVals"] = new object[] { response } }),
                SigTst2(signature, Stamped, leaf),
            ]);

        string[] codes = Verified(Store(revoked));
        Assert.Contains("signingCredential.untrusted", codes);
        Assert.DoesNotContain("signingCredential.trusted", codes);

        // Revoked after the time stamp: still good then.
        Assert.Contains("signingCredential.trusted", Verified(Store(afterwards)));
    }

    private sealed class Responder(Func<byte[]?> answer) : HttpMessageHandler
    {
        internal int Requests { get; private set; }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(OcspUrl, request.RequestUri!.AbsoluteUri);
            Assert.Equal("application/ocsp-request", request.Content!.Headers.ContentType!.MediaType);
            return answer() is byte[] body
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }

    [Theory]
    [InlineData(0, null, false, "signingCredential.ocsp.notRevoked")]
    [InlineData(2, null, false, "signingCredential.ocsp.unknown")]
    [InlineData(1, 1, false, "signingCredential.ocsp.revoked")]
    [InlineData(1, 8, false, "signingCredential.ocsp.notRevoked")]
    [InlineData(1, 1, true, "signingCredential.ocsp.notRevoked")]
    [InlineData(0, null, true, "signingCredential.ocsp.notRevoked")]
    public async Task AnOnlineResponseSaysWhetherTheSignerIsRevoked(int status, int? reason, bool stamped, string code)
    {
        TestCertificate leaf = Revocable();

        // A response made now; a revocation dates from after the time stamp.
        byte[] response = Pki.Ocsp(
            leaf, Authority, Authority, status, Pki.Now.AddHours(-1), Pki.Now.AddHours(1), Pki.Now.AddDays(-1), reason);
        using Responder handler = new(() => response);
        using HttpClient client = new(handler);
        ContentCredentialsOptions options = Options();
        options.Http = client;
        C2paManifestStore store = C2paManifestStore.Parse(Stapled(leaf, stamped ? Stamped : null));
        Assert.Contains(code, Codes(Assert.Single(store.VerifySignatures(options))));
        Assert.Contains(code, Codes(Assert.Single(await store.VerifySignaturesAsync(options, TestContext.Current.CancellationToken))));
        Assert.True(handler.Requests >= 2);
    }

    [Fact]
    public void AResponseProducedAtTheEndOfTimeIsRead()
    {
        TestCertificate leaf = Revocable();
        DateTimeOffset last = new(9999, 12, 31, 12, 0, 0, TimeSpan.Zero);
        byte[] response = Pki.Ocsp(leaf, Authority, Authority, 0, Stamped.AddDays(-1), producedAt: last);
        C2paManifestStore store = C2paManifestStore.Parse(Stapled(leaf, Stamped, response));
        Assert.NotEmpty(Codes(Assert.Single(store.VerifySignatures(Options()))));
    }

    [Fact]
    public async Task WithoutAnAnswerTheResponderIsInaccessible()
    {
        TestCertificate leaf = Revocable();
        byte[] stale = Pki.Ocsp(leaf, Authority, Authority, 0, Pki.Now.AddDays(-9), Pki.Now.AddDays(-8));
        foreach (byte[]? answer in new[] { null, new byte[] { 1, 2 }, stale, new byte[70000] })
        {
            using Responder handler = new(() => answer);
            using HttpClient client = new(handler);
            ContentCredentialsOptions options = Options();
            options.Http = client;
            C2paManifestStore store = C2paManifestStore.Parse(Stapled(leaf, null));
            Assert.Contains("signingCredential.ocsp.inaccessible", Codes(Assert.Single(store.VerifySignatures(options))));
            Assert.Contains(
                "signingCredential.ocsp.inaccessible",
                Codes(Assert.Single(await store.VerifySignaturesAsync(options, TestContext.Current.CancellationToken))));
        }
    }

    [Fact]
    public async Task NothingIsFetchedForAnUntrustedSignerOrACancelledCall()
    {
        TestCertificate leaf = Revocable();
        using Responder handler = new(() => null);
        using HttpClient client = new(handler);
        C2paManifestStore store = C2paManifestStore.Parse(Stapled(leaf, null));
        Assert.Contains("signingCredential.ocsp.skipped", Codes(Assert.Single(store.VerifySignatures(new() { Http = client }))));
        Assert.Contains("signingCredential.ocsp.skipped", Verified(Stapled(leaf, null)));
        Assert.Equal(0, handler.Requests);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.VerifySignaturesAsync(cancellationToken: new CancellationToken(canceled: true)));
    }

    // The padding a claim generator leaves in the signature box must be passed over, not copied.
    [Fact]
    public void CheckingASignatureDoesNotCopyItsPadding()
    {
        C2paManifestStore store = C2paManifestStore.Parse(ByLeaf(unprotected: (_, _) => [("pad", new byte[4 << 20])]));
        ContentCredentialsOptions options = Options();
        long allocated = 0;
        for (int i = 0; i < 3; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Assert.True(store.VerifySignatures(options)[0].IsSignatureValid);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Assert.True(allocated < 128 * 1024, $"{allocated:N0} bytes allocated; the budget is 131,072");
    }

    // Found by fuzzing: the responder's name in a response is compared, not read with a certificate.
    [Theory]
    [InlineData(new byte[] { 0x30, 0x03, 0x41, 0x01, 0x00 })]
    [InlineData(new byte[] { 0x30, 0x05, 0x31, 0x7F })]
    [InlineData(new byte[] { 0x30, 0x0C, 0x31, 0x0A, 0x30, 0x08, 0x06, 0x03, 0x55, 0x04, 0x03, 0x13, 0x01, 0x24 })]
    [InlineData(new byte[0])]
    public void ANameThatCannotBeReadIsNobodys(byte[] name)
    {
        Assert.Null(Certificate.Canonical(name));
        Assert.False(Certificate.SameName(name, new byte[] { 0x30, 0x00 }));
    }
}
