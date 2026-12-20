namespace Egami.ContentCredentials;

/// <summary>What a certificate is used for (C2PA 13.5.1.2).</summary>
internal enum CertificatePurpose
{
    ClaimSigning,
    TimeStamping,
    OcspSigning,
}

/// <summary>The certificate profile of C2PA 13.5.1.1. Certificates in the private credential store are not held to it.</summary>
internal static class CertificateProfile
{
    private static readonly string[] IssuerSignatureAlgorithms =
    [
        "1.2.840.10045.4.3.2", "1.2.840.10045.4.3.3", "1.2.840.10045.4.3.4",
        "1.2.840.113549.1.1.11", "1.2.840.113549.1.1.12", "1.2.840.113549.1.1.13", SignatureAlgorithms.RsaPss,
        SignatureAlgorithms.Ed25519, SignatureAlgorithms.MlDsa44, SignatureAlgorithms.MlDsa65, SignatureAlgorithms.MlDsa87,
    ];

    /// <summary>Returns what is wrong with an end entity certificate for a purpose, or <see langword="null"/>.</summary>
    internal static string? CheckEndEntity(Certificate certificate, CertificatePurpose purpose)
    {
        // The requirements on algorithms and keys are for claim signing certificates only.
        if (purpose == CertificatePurpose.ClaimSigning && CheckAlgorithms(certificate) is string algorithm)
        {
            return algorithm;
        }

        if (CheckAll(certificate) is string common)
        {
            return common;
        }

        if (certificate.IsAuthority)
        {
            return "It is a certification authority's certificate.";
        }

        if (certificate.KeyUsage is not X509KeyUsage usage)
        {
            return "It has no key usage extension.";
        }

        if ((usage & X509KeyUsage.KeyCertSign) != 0)
        {
            return "It may sign certificates but is not a certification authority.";
        }

        // Time stamps and OCSP responses are signatures too: nonRepudiation alone does for them (RFC 3161, 6960).
        X509KeyUsage needed = purpose == CertificatePurpose.ClaimSigning
            ? X509KeyUsage.DigitalSignature
            : X509KeyUsage.DigitalSignature | X509KeyUsage.NonRepudiation;
        if ((usage & needed) == 0)
        {
            return "Its key usage does not allow digital signatures.";
        }

        if (certificate.ExtendedKeyUsage is not { Count: > 0 } purposes)
        {
            return "It has no extended key usage.";
        }

        if (purposes.Contains(Certificate.AnyExtendedKeyUsage))
        {
            return "It has the anyExtendedKeyUsage purpose.";
        }

        bool stamping = purposes.Contains(Certificate.TimeStampingPurpose);
        bool ocsp = purposes.Contains(Certificate.OcspSigningPurpose);
        return purpose switch
        {
            CertificatePurpose.ClaimSigning when stamping || ocsp => "It is for time stamping or OCSP signing, not for claims.",
            CertificatePurpose.TimeStamping when !stamping => "It is not for time stamping.",
            CertificatePurpose.OcspSigning when !ocsp => "It is not for OCSP signing.",
            CertificatePurpose.TimeStamping or CertificatePurpose.OcspSigning when purposes.Count != 1 =>
                "It has a purpose beside the one it must have alone.",
            _ => null,
        };
    }

    /// <summary>Returns what is wrong with a certification authority's certificate, or <see langword="null"/>.</summary>
    internal static string? CheckAuthority(Certificate certificate)
    {
        if (CheckAll(certificate) is string common)
        {
            return common;
        }

        if (!certificate.IsAuthority)
        {
            return "It issued a certificate without being a certification authority.";
        }

        if (certificate.SubjectKeyIdentifier.IsEmpty)
        {
            return "It has no subject key identifier.";
        }

        return certificate.KeyUsage is X509KeyUsage usage && (usage & X509KeyUsage.KeyCertSign) != 0
            ? null
            : "Its key usage does not allow signing certificates.";
    }

    private static string? CheckAll(Certificate certificate)
    {
        if (certificate.Version != 3)
        {
            return "It is not a version 3 certificate.";
        }

        if (certificate.HasUniqueIds)
        {
            return "It has a unique identifier field.";
        }

        if (!certificate.HasAuthorityKeyIdentifier && !certificate.IsSelfIssued)
        {
            return "It has no authority key identifier.";
        }

        return certificate.HasUnknownCriticalExtension ? "It has a critical extension that is not supported." : null;
    }

    private static string? CheckAlgorithms(Certificate certificate)
    {
        if (!IssuerSignatureAlgorithms.Contains(certificate.SignatureAlgorithm.Oid)
            || (certificate.SignatureAlgorithm.Oid == SignatureAlgorithms.RsaPss
                && SignatureAlgorithms.PssHash(certificate.SignatureAlgorithm.Parameters) is null))
        {
            return "It was signed with an algorithm that is not allowed.";
        }

        if (certificate.SignatureAlgorithm.Oid.StartsWith("2.16.840.1.101.3.4.3.", StringComparison.Ordinal)
            && !certificate.SignatureAlgorithm.Parameters.IsEmpty)
        {
            return "Its ML-DSA signature algorithm has parameters.";
        }

        switch (certificate.PublicKeyAlgorithm.Oid)
        {
            case SignatureAlgorithms.EcPublicKey:
                return SignatureAlgorithms.NamedCurve(certificate) is null ? "Its key is not on P-256, P-384 or P-521." : null;
            case SignatureAlgorithms.RsaEncryption or SignatureAlgorithms.RsaPss:
                return SignatureAlgorithms.RsaBits(certificate) < 2048 ? "Its RSA key is shorter than 2048 bits." : null;
            case SignatureAlgorithms.MlDsa44 or SignatureAlgorithms.MlDsa65 or SignatureAlgorithms.MlDsa87:
                return certificate.PublicKeyAlgorithm.Parameters.IsEmpty ? null : "Its ML-DSA key has parameters.";
            default:
                return null;
        }
    }
}
