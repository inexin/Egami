using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;

namespace Egami.ContentCredentials;

/// <summary>Checks signatures with the public keys of certificates, for COSE, X.509, CMS and OCSP alike.</summary>
internal static class SignatureAlgorithms
{
    internal const string Sha256 = "2.16.840.1.101.3.4.2.1";
    internal const string Sha384 = "2.16.840.1.101.3.4.2.2";
    internal const string Sha512 = "2.16.840.1.101.3.4.2.3";
    internal const string EcPublicKey = "1.2.840.10045.2.1";
    internal const string RsaEncryption = "1.2.840.113549.1.1.1";
    internal const string RsaPss = "1.2.840.113549.1.1.10";
    internal const string Ed25519 = "1.3.101.112";
    internal const string MlDsa44 = "2.16.840.1.101.3.4.3.17";
    internal const string MlDsa65 = "2.16.840.1.101.3.4.3.18";
    internal const string MlDsa87 = "2.16.840.1.101.3.4.3.19";

    private const string Mgf1 = "1.2.840.113549.1.1.8";
    private const string Sha256WithRsa = "1.2.840.113549.1.1.11";
    private const string Sha384WithRsa = "1.2.840.113549.1.1.12";
    private const string Sha512WithRsa = "1.2.840.113549.1.1.13";
    private const string EcdsaSha256 = "1.2.840.10045.4.3.2";
    private const string EcdsaSha384 = "1.2.840.10045.4.3.3";
    private const string EcdsaSha512 = "1.2.840.10045.4.3.4";

    private const int MaxRsaBits = 16384;

    /// <summary>Gets the hash of an OID on the allowed list of 12.1, or <see langword="null"/>.</summary>
    internal static HashAlgorithmName? Hash(string oid) => oid switch
    {
        Sha256 => HashAlgorithmName.SHA256,
        Sha384 => HashAlgorithmName.SHA384,
        Sha512 => HashAlgorithmName.SHA512,
        _ => null,
    };

    /// <summary>Gets whether a key is on a curve C2PA allows: P-256, P-384 or P-521.</summary>
    internal static string? NamedCurve(Certificate certificate)
    {
        if (certificate.PublicKeyAlgorithm.Oid != EcPublicKey || certificate.PublicKeyAlgorithm.Parameters.IsEmpty)
        {
            return null;
        }

        try
        {
            string curve = AsnDecoder.ReadObjectIdentifier(certificate.PublicKeyAlgorithm.Parameters.Span, AsnEncodingRules.DER, out _);
            return curve is "1.2.840.10045.3.1.7" or "1.3.132.0.34" or "1.3.132.0.35" ? curve : null;
        }
        catch (AsnContentException)
        {
            return null;
        }
    }

    /// <summary>Gets the size of an RSA key in bits, or 0 when the key is not an RSA key.</summary>
    internal static int RsaBits(Certificate certificate)
    {
        if (certificate.PublicKeyAlgorithm.Oid is not (RsaEncryption or RsaPss))
        {
            return 0;
        }

        try
        {
            AsnReader key = new AsnReader(certificate.PublicKey, AsnEncodingRules.DER).ReadSequence();
            BigInteger modulus = key.ReadInteger();
            return modulus.Sign > 0 ? (int)modulus.GetBitLength() : 0;
        }
        catch (AsnContentException)
        {
            return 0;
        }
    }

    /// <summary>
    /// Returns whether <paramref name="signature"/>, made with an algorithm an X.509 or CMS AlgorithmIdentifier names, is the
    /// signature of <paramref name="data"/> by the key of <paramref name="signer"/>.
    /// </summary>
    internal static bool Verify(Certificate signer, AlgorithmId algorithm, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        switch (algorithm.Oid)
        {
            case EcdsaSha256:
                return VerifyEcdsa(signer, HashAlgorithmName.SHA256, data, signature, DSASignatureFormat.Rfc3279DerSequence);
            case EcdsaSha384:
                return VerifyEcdsa(signer, HashAlgorithmName.SHA384, data, signature, DSASignatureFormat.Rfc3279DerSequence);
            case EcdsaSha512:
                return VerifyEcdsa(signer, HashAlgorithmName.SHA512, data, signature, DSASignatureFormat.Rfc3279DerSequence);
            case Sha256WithRsa:
                return VerifyRsa(signer, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, data, signature);
            case Sha384WithRsa:
                return VerifyRsa(signer, HashAlgorithmName.SHA384, RSASignaturePadding.Pkcs1, data, signature);
            case Sha512WithRsa:
                return VerifyRsa(signer, HashAlgorithmName.SHA512, RSASignaturePadding.Pkcs1, data, signature);
            case RsaPss:
                return PssHash(algorithm.Parameters) is HashAlgorithmName hash
                    && VerifyRsa(signer, hash, RSASignaturePadding.Pss, data, signature);
            case Ed25519:
                return VerifyEd25519(signer, data, signature);
            case MlDsa44:
            case MlDsa65:
            case MlDsa87:
                return VerifyMlDsa(signer, algorithm.Oid, data, signature);
            default:
                return false;
        }
    }

    internal static bool VerifyEcdsa(
        Certificate signer, HashAlgorithmName hash, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature, DSASignatureFormat format)
    {
        if (NamedCurve(signer) is null)
        {
            return false;
        }

        try
        {
            using ECDsa key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(signer.PublicKeyInfo.Span, out _);
            return key.VerifyData(data, signature, hash, format);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    // The salt must be as long as the hash, as C2PA's PS algorithms and RFC 8230 have it.
    internal static bool VerifyRsa(
        Certificate signer, HashAlgorithmName hash, RSASignaturePadding padding, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        int bits = RsaBits(signer);
        if (bits < 2048 || bits > MaxRsaBits)
        {
            return false;
        }

        try
        {
            using RSA key = RSA.Create();
            key.ImportRSAPublicKey(signer.PublicKey.Span, out _);
            return key.VerifyData(data, signature, hash, padding);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    internal static bool VerifyEd25519(Certificate signer, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature) =>
        signer.PublicKeyAlgorithm.Oid == Ed25519 && Ed25519Verifier.Verify(signer.PublicKey.Span, data, signature);

    internal static bool VerifyMlDsa(Certificate signer, string algorithm, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature) =>
        signer.PublicKeyAlgorithm.Oid == algorithm
        && MlDsaVerifier.Verify(algorithm == MlDsa44 ? 44 : algorithm == MlDsa65 ? 65 : 87, signer.PublicKey.Span, data, signature);

    /// <summary>
    /// Gets the hash of RSASSA-PSS parameters (RFC 4055) that C2PA's certificate profile accepts: a hash of the allowed list,
    /// MGF1 with the same hash, and a salt as long as the hash.
    /// </summary>
    internal static HashAlgorithmName? PssHash(ReadOnlyMemory<byte> parameters)
    {
        if (parameters.IsEmpty)
        {
            return null;
        }

        try
        {
            AsnReader reader = new AsnReader(parameters, AsnEncodingRules.DER).ReadSequence();
            string? hash = null;
            string? mask = null;
            int salt = 20;
            while (reader.HasData)
            {
                Asn1Tag tag = reader.PeekTag();
                AsnReader field = reader.ReadSequence(tag);
                switch (tag.TagValue)
                {
                    case 0:
                        hash = AlgorithmId.Read(field).Oid;
                        break;
                    case 1:
                        AlgorithmId function = AlgorithmId.Read(field);
                        if (function.Oid != Mgf1 || function.Parameters.IsEmpty)
                        {
                            return null;
                        }

                        mask = AlgorithmId.Read(new AsnReader(function.Parameters, AsnEncodingRules.DER)).Oid;
                        break;
                    case 2:
                        BigInteger stated = field.ReadInteger();
                        salt = stated >= 0 && stated <= int.MaxValue ? (int)stated : -1;
                        break;
                    default:
                        if (field.ReadInteger() != 1)
                        {
                            return null;
                        }

                        break;
                }
            }

            int length = hash switch { Sha256 => 32, Sha384 => 48, Sha512 => 64, _ => 0 };
            return length != 0 && mask == hash && salt == length ? Hash(hash!) : null;
        }
        catch (Exception e) when (e is AsnContentException or ArgumentException or OverflowException)
        {
            return null;
        }
    }
}
