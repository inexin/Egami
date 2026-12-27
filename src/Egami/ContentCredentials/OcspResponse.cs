using System.Formats.Asn1;
using System.Security.Cryptography;

namespace Egami.ContentCredentials;

internal enum OcspCertificateStatus
{
    Good,
    Revoked,
    Unknown,
}

/// <summary>One SingleResponse of an OCSP response about the certificate asked about.</summary>
internal sealed record OcspSingle(
    OcspCertificateStatus Status, DateTimeOffset ThisUpdate, DateTimeOffset? NextUpdate, DateTimeOffset? RevocationTime, int? Reason)
{
    internal const int RemoveFromCrl = 8;

    /// <summary>Gets when the response was produced.</summary>
    internal DateTimeOffset ProducedAt { get; init; }

    /// <summary>Gets the end of the time it speaks for: nextUpdate, or a day after it was produced (14.9.1).</summary>
    internal DateTimeOffset End => NextUpdate
        ?? (ProducedAt <= DateTimeOffset.MaxValue.AddHours(-24) ? ProducedAt.AddHours(24) : DateTimeOffset.MaxValue);
}

/// <summary>An OCSP response (RFC 6960), and the request for one.</summary>
internal sealed class OcspResponse
{
    private const string BasicResponseType = "1.3.6.1.5.5.7.48.1.1";
    private const string Sha1 = "1.3.14.3.2.26";
    private const int MaxResponses = 64;
    private const int MaxCertificates = 8;

    private readonly List<(string Hash, byte[] Name, byte[] Key, System.Numerics.BigInteger Serial, OcspSingle Single)> _responses = [];
    private readonly List<Certificate> _certificates = [];
    private ReadOnlyMemory<byte> _toBeSigned;
    private AlgorithmId _algorithm;
    private ReadOnlyMemory<byte> _signature;
    private ReadOnlyMemory<byte> _responderName;
    private byte[]? _responderKey;

    private OcspResponse()
    {
    }

    /// <summary>Returns a successful basic response, or <see langword="null"/>.</summary>
    internal static OcspResponse? TryRead(ReadOnlyMemory<byte> data)
    {
        try
        {
            return Read(data);
        }
        catch (Exception exception) when (exception is AsnContentException or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns what the response says about a certificate, when it names it and an authorized responder signed it (RFC 6960,
    /// 3.2, requirements 1 to 4, and 4.2.2.2): the issuer itself, or a certificate the issuer gave the OCSP signing purpose.
    /// </summary>
    internal OcspSingle? About(Certificate certificate, Certificate issuer)
    {
        foreach ((string hash, byte[] name, byte[] key, System.Numerics.BigInteger serial, OcspSingle single) in _responses)
        {
            if (serial == certificate.SerialNumber && HashOf(hash, certificate.IssuerData.Span) is byte[] expected
                && expected.AsSpan().SequenceEqual(name)
                && HashOf(hash, issuer.PublicKey.Span)!.AsSpan().SequenceEqual(key))
            {
                return IsSignedFor(issuer, single.ProducedAt) ? single : null;
            }
        }

        return null;
    }

    /// <summary>Returns an OCSPRequest for a certificate, naming it by the SHA-1 hashes responders index by.</summary>
    internal static byte[] Request(Certificate certificate, Certificate issuer)
    {
        AsnWriter writer = new(AsnEncodingRules.DER);
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(Sha1);
                writer.WriteNull();
            }

            writer.WriteOctetString(HashOf(Sha1, certificate.IssuerData.Span));
            writer.WriteOctetString(HashOf(Sha1, issuer.PublicKey.Span));
            writer.WriteInteger(certificate.SerialNumber);
        }

        return writer.Encode();
    }

    // SHA-1 only names keys and certificates here; no signature rests on it.
#pragma warning disable CA5350
    private static byte[]? HashOf(string algorithm, ReadOnlySpan<byte> data) =>
        algorithm == Sha1 ? SHA1.HashData(data)
        : SignatureAlgorithms.Hash(algorithm) is HashAlgorithmName name ? CryptographicOperations.HashData(name, data)
        : null;
#pragma warning restore CA5350

    private bool IsSignedFor(Certificate issuer, DateTimeOffset producedAt)
    {
        if (Matches(issuer) && SignatureAlgorithms.Verify(issuer, _algorithm, _toBeSigned.Span, _signature.Span))
        {
            return true;
        }

        return _certificates.Exists(responder =>
            Matches(responder)
            && CertificateProfile.CheckEndEntity(responder, CertificatePurpose.OcspSigning) is null
            && producedAt >= responder.NotBefore && producedAt <= responder.NotAfter
            && Certificate.SameName(responder.IssuerData, issuer.SubjectData)
            && SignatureAlgorithms.Verify(issuer, responder.SignatureAlgorithm, responder.ToBeSigned.Span, responder.Signature.Span)
            && SignatureAlgorithms.Verify(responder, _algorithm, _toBeSigned.Span, _signature.Span));
    }

    private bool Matches(Certificate certificate) => _responderKey is null
        ? Certificate.SameName(certificate.SubjectData, _responderName)
        : HashOf(Sha1, certificate.PublicKey.Span)!.AsSpan().SequenceEqual(_responderKey);

    private static OcspResponse? Read(ReadOnlyMemory<byte> data)
    {
        AsnReader outer = new(data, AsnEncodingRules.DER);
        AsnReader response = outer.ReadSequence();
        outer.ThrowIfNotEmpty();
        if (response.ReadEnumeratedBytes().Span is not [0])
        {
            return null;
        }

        Asn1Tag first = new(TagClass.ContextSpecific, 0, isConstructed: true);
        AsnReader bytes = response.ReadSequence(first).ReadSequence();
        if (bytes.ReadObjectIdentifier() != BasicResponseType)
        {
            return null;
        }

        AsnReader basic = new AsnReader(bytes.ReadOctetString(), AsnEncodingRules.DER).ReadSequence();
        OcspResponse result = new() { _toBeSigned = basic.PeekEncodedValue() };
        AsnReader signed = basic.ReadSequence();
        result._algorithm = AlgorithmId.Read(basic);
        result._signature = basic.ReadBitString(out _);
        if (basic.HasData)
        {
            AsnReader certificates = basic.ReadSequence(first).ReadSequence();
            while (certificates.HasData)
            {
                ReadOnlyMemory<byte> encoded = certificates.ReadEncodedValue();
                if (result._certificates.Count < MaxCertificates && Certificate.TryRead(encoded) is Certificate certificate)
                {
                    result._certificates.Add(certificate);
                }
            }
        }

        if (signed.PeekTag().HasSameClassAndValue(first))
        {
            signed.ReadEncodedValue();
        }

        Asn1Tag responder = signed.PeekTag();
        AsnReader id = signed.ReadSequence(responder);
        if (responder.TagValue == 1)
        {
            result._responderName = id.ReadEncodedValue();
        }
        else
        {
            result._responderKey = id.ReadOctetString();
        }

        DateTimeOffset producedAt = signed.ReadGeneralizedTime();
        AsnReader responses = signed.ReadSequence();
        while (responses.HasData && result._responses.Count < MaxResponses)
        {
            AsnReader single = responses.ReadSequence();
            AsnReader certificate = single.ReadSequence();
            string hash = AlgorithmId.Read(certificate).Oid;
            byte[] name = certificate.ReadOctetString();
            byte[] key = certificate.ReadOctetString();
            System.Numerics.BigInteger serial = certificate.ReadInteger();

            Asn1Tag status = single.PeekTag();
            OcspCertificateStatus state = OcspCertificateStatus.Unknown;
            DateTimeOffset? revoked = null;
            int? reason = null;
            if (status.TagValue == 1)
            {
                state = OcspCertificateStatus.Revoked;
                AsnReader revocation = single.ReadSequence(status);
                revoked = revocation.ReadGeneralizedTime();
                if (revocation.HasData)
                {
                    reason = revocation.ReadSequence(first).ReadEnumeratedBytes().Span[^1];
                }
            }
            else
            {
                state = status.TagValue == 0 ? OcspCertificateStatus.Good : OcspCertificateStatus.Unknown;
                single.ReadEncodedValue();
            }

            DateTimeOffset thisUpdate = single.ReadGeneralizedTime();
            DateTimeOffset? nextUpdate = single.HasData && single.PeekTag().HasSameClassAndValue(first)
                ? single.ReadSequence(first).ReadGeneralizedTime()
                : null;
            result._responses.Add((hash, name, key, serial,
                new OcspSingle(state, thisUpdate, nextUpdate, revoked, reason) { ProducedAt = producedAt }));
        }

        return result;
    }
}
