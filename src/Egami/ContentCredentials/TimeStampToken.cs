using System.Formats.Asn1;
using System.Security.Cryptography;

namespace Egami.ContentCredentials;

/// <summary>
/// An RFC 3161 time stamp token: a CMS SignedData (RFC 5652) over a TSTInfo. Parsed with <see cref="AsnReader"/>; only what
/// validation needs is kept.
/// </summary>
internal sealed class TimeStampToken
{
    private const string SignedDataType = "1.2.840.113549.1.7.2";
    private const string TstInfoType = "1.2.840.113549.1.9.16.1.4";
    private const string ContentTypeAttribute = "1.2.840.113549.1.9.3";
    private const string MessageDigestAttribute = "1.2.840.113549.1.9.4";
    private const string SigningCertificateAttribute = "1.2.840.113549.1.9.16.2.12";
    private const string SigningCertificateV2Attribute = "1.2.840.113549.1.9.16.2.47";
    private const int MaxCertificates = 32;

    private readonly Dictionary<string, ReadOnlyMemory<byte>> _attributes = new(StringComparer.Ordinal);
    private ReadOnlyMemory<byte> _content;
    private ReadOnlyMemory<byte> _signedAttributes;
    private ReadOnlyMemory<byte> _issuer;
    private System.Numerics.BigInteger? _serial;
    private ReadOnlyMemory<byte> _keyIdentifier;
    private AlgorithmId _signatureAlgorithm;
    private ReadOnlyMemory<byte> _signature;

    private TimeStampToken()
    {
    }

    internal List<Certificate> Certificates { get; } = [];

    /// <summary>Gets the OID of the hash of the message imprint.</summary>
    internal string ImprintAlgorithm { get; private set; } = "";

    internal ReadOnlyMemory<byte> Imprint { get; private set; }

    /// <summary>Gets the attested time, genTime.</summary>
    internal DateTimeOffset Time { get; private set; }

    /// <summary>Gets the nonce of the request the token answers, or <see langword="null"/> when the token has none.</summary>
    internal System.Numerics.BigInteger? Nonce { get; private set; }

    /// <summary>Gets the OID of the digest the signed attributes hold of the content.</summary>
    internal string DigestAlgorithm { get; private set; } = "";

    /// <summary>Returns the token of a TimeStampToken's bytes, or <see langword="null"/> when they are not one.</summary>
    internal static TimeStampToken? TryRead(ReadOnlyMemory<byte> data)
    {
        try
        {
            AsnReader outer = new(data, AsnEncodingRules.BER);
            TimeStampToken token = Read(outer.ReadSequence());
            outer.ThrowIfNotEmpty();
            return token;
        }
        catch (Exception exception) when (exception is AsnContentException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns the token of a TimeStampResp (the form of <c>sigTst</c>), or <see langword="null"/> when the bytes are not one
    /// or its status is neither granted nor grantedWithMods.
    /// </summary>
    internal static TimeStampToken? TryReadResponse(ReadOnlyMemory<byte> data)
    {
        try
        {
            AsnReader outer = new(data, AsnEncodingRules.BER);
            AsnReader response = outer.ReadSequence();
            outer.ThrowIfNotEmpty();
            System.Numerics.BigInteger status = response.ReadSequence().ReadInteger();
            if (status != 0 && status != 1)
            {
                return null;
            }

            TimeStampToken token = Read(response.ReadSequence());
            response.ThrowIfNotEmpty();
            return token;
        }
        catch (Exception exception) when (exception is AsnContentException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>Returns the certificate the SignerInfo names, or <see langword="null"/>.</summary>
    internal Certificate? Signer() => Certificates.Find(c => _serial is null
        ? c.SubjectKeyIdentifier.Span.SequenceEqual(_keyIdentifier.Span)
        : c.SerialNumber == _serial && Certificate.SameName(c.IssuerData, _issuer));

    /// <summary>
    /// Gets whether the signature algorithm is allowed: those of 12.3.1, and RSA PKCS #1 v1.5 with SHA-2, which time stamping
    /// authorities commonly use.
    /// </summary>
    internal bool HasAllowedAlgorithm => SignatureAlgorithms.Hash(DigestAlgorithm) is not null && Algorithm.Oid is
        "1.2.840.10045.4.3.2" or "1.2.840.10045.4.3.3" or "1.2.840.10045.4.3.4"
        or "1.2.840.113549.1.1.11" or "1.2.840.113549.1.1.12" or "1.2.840.113549.1.1.13" or SignatureAlgorithms.RsaPss
        or SignatureAlgorithms.Ed25519 or SignatureAlgorithms.MlDsa44 or SignatureAlgorithms.MlDsa65 or SignatureAlgorithms.MlDsa87;

    // A SignerInfo may name the key's algorithm only; the digest then says which hash.
    private AlgorithmId Algorithm => _signatureAlgorithm.Oid != SignatureAlgorithms.RsaEncryption ? _signatureAlgorithm : DigestAlgorithm switch
    {
        SignatureAlgorithms.Sha256 => new AlgorithmId("1.2.840.113549.1.1.11", default),
        SignatureAlgorithms.Sha384 => new AlgorithmId("1.2.840.113549.1.1.12", default),
        SignatureAlgorithms.Sha512 => new AlgorithmId("1.2.840.113549.1.1.13", default),
        _ => _signatureAlgorithm,
    };

    /// <summary>Validates the signature of the signed data (RFC 5652, 5.4 to 5.6) with the signer's certificate.</summary>
    internal bool VerifySignature(Certificate signer)
    {
        if (SignatureAlgorithms.Hash(DigestAlgorithm) is not HashAlgorithmName hash
            || _signedAttributes.IsEmpty
            || !_attributes.TryGetValue(ContentTypeAttribute, out ReadOnlyMemory<byte> type)
            || !_attributes.TryGetValue(MessageDigestAttribute, out ReadOnlyMemory<byte> digest))
        {
            return false;
        }

        try
        {
            if (AsnDecoder.ReadObjectIdentifier(type.Span, AsnEncodingRules.BER, out _) != TstInfoType
                || !CryptographicOperations.HashData(hash, _content.Span).AsSpan().SequenceEqual(
                    AsnDecoder.ReadOctetString(digest.Span, AsnEncodingRules.BER, out _))
                || !NamesSigner(signer))
            {
                return false;
            }
        }
        catch (AsnContentException)
        {
            return false;
        }

        // The signature is over the attributes as a SET OF, not as the [0] they are stored with.
        byte[] signed = _signedAttributes.ToArray();
        signed[0] = 0x31;
        return SignatureAlgorithms.Verify(signer, Algorithm, signed, _signature.Span);
    }

    // RFC 3161, 2.4.2 and RFC 5816: the signing certificate attribute, when there, holds the signer's hash first.
    private bool NamesSigner(Certificate signer)
    {
        bool second = _attributes.TryGetValue(SigningCertificateV2Attribute, out ReadOnlyMemory<byte> value);
        if (!second && !_attributes.TryGetValue(SigningCertificateAttribute, out value))
        {
            return true;
        }

        AsnReader first = new AsnReader(value, AsnEncodingRules.BER).ReadSequence().ReadSequence().ReadSequence();
        HashAlgorithmName? hash = HashAlgorithmName.SHA1;
        if (second)
        {
            hash = first.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence)
                ? SignatureAlgorithms.Hash(AlgorithmId.Read(first).Oid)
                : HashAlgorithmName.SHA256;
        }

        return hash is HashAlgorithmName name
            && first.ReadOctetString().AsSpan().SequenceEqual(CryptographicOperations.HashData(name, signer.Data.Span));
    }

    private static TimeStampToken Read(AsnReader contentInfo)
    {
        TimeStampToken token = new();
        if (contentInfo.ReadObjectIdentifier() != SignedDataType)
        {
            throw new AsnContentException("Not signed data.");
        }

        Asn1Tag first = new(TagClass.ContextSpecific, 0, isConstructed: true);
        AsnReader signed = contentInfo.ReadSequence(first).ReadSequence();
        signed.ReadInteger();
        signed.ReadSetOf(skipSortOrderValidation: true);
        AsnReader encapsulated = signed.ReadSequence();
        if (encapsulated.ReadObjectIdentifier() != TstInfoType)
        {
            throw new AsnContentException("The signed content is not a TSTInfo.");
        }

        token._content = encapsulated.ReadSequence(first).ReadOctetString();
        if (signed.PeekTag().HasSameClassAndValue(first))
        {
            AsnReader certificates = signed.ReadSetOf(skipSortOrderValidation: true, first);
            while (certificates.HasData)
            {
                bool plain = certificates.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence);
                ReadOnlyMemory<byte> encoded = certificates.ReadEncodedValue();
                if (plain && token.Certificates.Count < MaxCertificates && Certificate.TryRead(encoded) is Certificate certificate)
                {
                    token.Certificates.Add(certificate);
                }
            }
        }

        if (signed.PeekTag() is { TagClass: TagClass.ContextSpecific, TagValue: 1 })
        {
            signed.ReadEncodedValue();
        }

        // RFC 3161, 2.4.2: the token holds the TSA's signature and no other.
        AsnReader signers = signed.ReadSetOf(skipSortOrderValidation: true);
        token.ReadSigner(signers.ReadSequence());
        signers.ThrowIfNotEmpty();
        token.ReadInfo();
        return token;
    }

    private void ReadSigner(AsnReader signer)
    {
        signer.ReadInteger();
        if (signer.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
        {
            AsnReader named = signer.ReadSequence();
            _issuer = named.ReadEncodedValue();
            _serial = named.ReadInteger();
        }
        else
        {
            _keyIdentifier = signer.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0));
        }

        DigestAlgorithm = AlgorithmId.Read(signer).Oid;
        if (signer.PeekTag() is { TagClass: TagClass.ContextSpecific, TagValue: 0 })
        {
            _signedAttributes = signer.PeekEncodedValue();
            AsnReader attributes = signer.ReadSetOf(skipSortOrderValidation: true, new Asn1Tag(TagClass.ContextSpecific, 0, true));
            while (attributes.HasData)
            {
                AsnReader attribute = attributes.ReadSequence();
                string type = attribute.ReadObjectIdentifier();
                AsnReader values = attribute.ReadSetOf(skipSortOrderValidation: true);
                if (!_attributes.TryAdd(type, values.ReadEncodedValue()))
                {
                    throw new AsnContentException("A signed attribute appears twice.");
                }
            }
        }

        _signatureAlgorithm = AlgorithmId.Read(signer);
        _signature = signer.ReadOctetString();
    }

    private void ReadInfo()
    {
        AsnReader info = new AsnReader(_content, AsnEncodingRules.BER).ReadSequence();
        info.ReadInteger();
        info.ReadObjectIdentifier();
        AsnReader imprint = info.ReadSequence();
        ImprintAlgorithm = AlgorithmId.Read(imprint).Oid;
        Imprint = imprint.ReadOctetString();
        info.ReadInteger();
        Time = info.ReadGeneralizedTime();

        // RFC 3161, 2.4.2: accuracy, ordering and then the nonce, each optional.
        if (info.HasData && info.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
        {
            info.ReadEncodedValue();
        }

        if (info.HasData && info.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean))
        {
            info.ReadBoolean();
        }

        if (info.HasData && info.PeekTag().HasSameClassAndValue(Asn1Tag.Integer))
        {
            Nonce = info.ReadInteger();
        }
    }
}
