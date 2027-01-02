using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

using Egami.ContentCredentials;

namespace Egami.Tests.Credentials;

/// <summary>A key that signs, for certificates and for the structures C2PA signs.</summary>
internal abstract class TestKey
{
    /// <summary>Gets the COSE number of the algorithm the key signs claims with by default.</summary>
    internal abstract int CoseAlgorithm { get; }

    internal abstract PublicKey Public { get; }

    /// <summary>Signs as COSE has it.</summary>
    internal abstract byte[] Sign(byte[] data, int algorithm);

    /// <summary>Gets the .NET key object that holds the private key, or <see langword="null"/> for a key .NET has no type for.</summary>
    internal virtual AsymmetricAlgorithm? Native => null;

    /// <summary>Signs a certificate with RSA PKCS #1, which only an RSA key can.</summary>
    internal virtual byte[] SignCertificate(byte[] data) => throw new NotSupportedException();

    internal static TestKey Ec(ECCurve curve) => new EcKey(curve);

    internal static TestKey Ec() => new EcKey(ECCurve.NamedCurves.nistP256);

    /// <summary>
    /// A public key on brainpoolP256r1, a curve C2PA does not allow, for a certificate that only has to name it: macOS can
    /// neither make nor load such a key. The point is the curve's base point (RFC 5639, 3.4), and it signs nothing real.
    /// </summary>
    internal static TestKey OnBrainpool() => new BrainpoolKey();

    internal static TestKey Rsa(int bits = 2048) => new RsaKey(bits);

    internal static TestKey Edwards(byte[] seed) => new EdKey(seed);

    private sealed class EcKey : TestKey
    {
        private readonly ECDsa _key;

        internal EcKey(ECCurve curve) => _key = ECDsa.Create(curve);

        internal override int CoseAlgorithm => _key.KeySize == 256 ? -7 : _key.KeySize == 384 ? -35 : -36;

        internal override PublicKey Public => new(_key);

        internal override AsymmetricAlgorithm Native => _key;

        internal override byte[] Sign(byte[] data, int algorithm) =>
            _key.SignData(data, HashOf(algorithm), DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    private sealed class BrainpoolKey : TestKey
    {
        // The DER of the object identifier 1.3.36.3.3.2.8.1.1.7, and the uncompressed base point.
        private static readonly byte[] Curve = Convert.FromHexString("06092B2403030208010107");
        private static readonly byte[] Point = Convert.FromHexString(
            "04"
            + "8BD2AEB9CB7E57CB2C4B482FFC81B7AFB9DE27E1E3BD23C23A4453BD9ACE3262"
            + "547EF835C3DAC4FD97F8461A14611DC9C27745132DED8E545C1D54C72F046997");

        internal override int CoseAlgorithm => -7;

        internal override PublicKey Public => new(new Oid("1.2.840.10045.2.1"), new AsnEncodedData(Curve), new AsnEncodedData(Point));

        internal override byte[] Sign(byte[] data, int algorithm) => new byte[64];
    }

    private sealed class RsaKey : TestKey
    {
        private readonly RSA _key;

        internal RsaKey(int bits) => _key = RSA.Create(bits);

        internal override int CoseAlgorithm => -37;

        internal override PublicKey Public => new(_key);

        internal override AsymmetricAlgorithm Native => _key;

        internal override byte[] Sign(byte[] data, int algorithm) => _key.SignData(data, HashOf(algorithm), RSASignaturePadding.Pss);

        internal override byte[] SignCertificate(byte[] data) => _key.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    // RFC 8032, 5.1.5 and 5.1.6, written for clarity: .NET has no Ed25519.
    private sealed class EdKey : TestKey
    {
        private static readonly BigInteger P = (BigInteger.One << 255) - 19;
        private static readonly BigInteger L = (BigInteger.One << 252) + BigInteger.Parse("27742317777372353535851937790883648493", System.Globalization.CultureInfo.InvariantCulture);
        private static readonly BigInteger D = P - (121665 * Invert(121666) % P);
        private static readonly (BigInteger X, BigInteger Y) Base = (
            BigInteger.Parse("15112221349535400772501151409588531511454012693041857206046113283949847762202", System.Globalization.CultureInfo.InvariantCulture),
            BigInteger.Parse("46316835694926478169428394003475163141307993866256225615783033603165251855960", System.Globalization.CultureInfo.InvariantCulture));

        private readonly BigInteger _scalar;
        private readonly byte[] _prefix;
        private readonly byte[] _public;

        internal EdKey(byte[] seed)
        {
            byte[] hash = SHA512.HashData(seed);
            hash[0] &= 248;
            hash[31] &= 127;
            hash[31] |= 64;
            _scalar = new BigInteger(hash.AsSpan(0, 32), isUnsigned: true);
            _prefix = hash[32..];
            _public = Encode(Multiply(_scalar));
        }

        internal override int CoseAlgorithm => -8;

        internal override PublicKey Public => new(new Oid("1.3.101.112"), null!, new AsnEncodedData(_public));

        internal override byte[] Sign(byte[] data, int algorithm)
        {
            BigInteger r = new BigInteger(SHA512.HashData([.. _prefix, .. data]), isUnsigned: true) % L;
            byte[] encoded = Encode(Multiply(r));
            BigInteger k = new BigInteger(SHA512.HashData([.. encoded, .. _public, .. data]), isUnsigned: true) % L;
            return [.. encoded, .. Bytes((r + (k * _scalar)) % L)];
        }

        private static BigInteger Invert(BigInteger value) => BigInteger.ModPow(value, P - 2, P);

        private static (BigInteger X, BigInteger Y) Add((BigInteger X, BigInteger Y) a, (BigInteger X, BigInteger Y) b)
        {
            BigInteger product = D * a.X % P * b.X % P * a.Y % P * b.Y % P;
            BigInteger x = ((a.X * b.Y) + (b.X * a.Y)) % P * Invert((1 + product) % P) % P;
            BigInteger y = ((a.Y * b.Y) + (a.X * b.X)) % P * Invert((1 - product + P) % P) % P;
            return (x, y);
        }

        private static (BigInteger X, BigInteger Y) Multiply(BigInteger scalar)
        {
            (BigInteger X, BigInteger Y) result = (0, 1);
            for (int bit = 255; bit >= 0; bit--)
            {
                result = Add(result, result);
                if (!(scalar >> bit).IsEven)
                {
                    result = Add(result, Base);
                }
            }

            return result;
        }

        private static byte[] Bytes(BigInteger value)
        {
            byte[] bytes = new byte[32];
            value.TryWriteBytes(bytes, out _, isUnsigned: true);
            return bytes;
        }

        private static byte[] Encode((BigInteger X, BigInteger Y) point)
        {
            byte[] bytes = Bytes(point.Y);
            bytes[31] |= (byte)((int)(point.X & 1) << 7);
            return bytes;
        }
    }

    internal static HashAlgorithmName HashOf(int algorithm) => algorithm switch
    {
        -35 or -51 or -38 => HashAlgorithmName.SHA384,
        -36 or -52 or -39 => HashAlgorithmName.SHA512,
        _ => HashAlgorithmName.SHA256,
    };
}

/// <summary>A certificate and its key.</summary>
internal sealed record TestCertificate(byte[] Data, X500DistinguishedName Name, byte[] KeyIdentifier, TestKey Key)
{
    internal BigInteger Serial => Certificate.TryRead(Data)!.SerialNumber;
}

/// <summary>What a test certificate holds; the defaults are a claim signing certificate that meets the profile.</summary>
internal sealed record CertificateShape
{
    internal X500DistinguishedName? Subject { get; init; }

    internal bool Authority { get; init; }

    internal int? PathLength { get; init; }

    internal X509KeyUsageFlags? Usage { get; init; } = X509KeyUsageFlags.DigitalSignature;

    internal string[] Purposes { get; init; } = [ContentCredentialsOptions.ClaimSigningPurpose];

    internal DateTimeOffset NotBefore { get; init; } = TestPki.Start;

    internal DateTimeOffset NotAfter { get; init; } = TestPki.End;

    internal string? OcspUrl { get; init; }

    internal bool KeyIdentifiers { get; init; } = true;

    internal X509Extension? Extra { get; init; }

    internal static CertificateShape Ca => new()
    {
        Authority = true,
        Usage = X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign,
        Purposes = [],
        NotBefore = TestPki.Start.AddYears(-1),
        NotAfter = TestPki.End.AddYears(1),
    };
}

/// <summary>Certificates, COSE signatures, RFC 3161 time stamps and OCSP responses made for tests.</summary>
internal static class TestPki
{
    internal static readonly DateTimeOffset Start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    internal static readonly DateTimeOffset End = new(2048, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The time the tests validate at.</summary>
    internal static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static int s_serial = 100;

    internal static TestCertificate Issue(string name, TestCertificate? issuer, CertificateShape shape, TestKey? key = null)
    {
        key ??= TestKey.Ec();
        X500DistinguishedName subject = shape.Subject ?? new("CN=" + name + ", O=Egami Tests");
        CertificateRequest request = new(subject, key.Public, HashAlgorithmName.SHA256);
        if (shape.Authority || shape.PathLength is not null)
        {
            request.CertificateExtensions.Add(
                new X509BasicConstraintsExtension(shape.Authority, shape.PathLength is not null, shape.PathLength ?? 0, true));
        }

        if (shape.Usage is X509KeyUsageFlags usage)
        {
            request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, true));
        }

        if (shape.Purposes.Length > 0)
        {
            OidCollection purposes = [];
            foreach (string purpose in shape.Purposes)
            {
                purposes.Add(new Oid(purpose));
            }

            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(purposes, false));
        }

        X509SubjectKeyIdentifierExtension identifier = new(request.PublicKey, false);
        if (shape.KeyIdentifiers)
        {
            request.CertificateExtensions.Add(identifier);
            request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromSubjectKeyIdentifier(
                issuer is null ? Convert.FromHexString(identifier.SubjectKeyIdentifier!) : issuer.KeyIdentifier));
        }

        if (shape.OcspUrl is string url)
        {
            request.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension([url], null));
        }

        if (shape.Extra is not null)
        {
            request.CertificateExtensions.Add(shape.Extra);
        }

        int serial = Interlocked.Increment(ref s_serial);
        using X509Certificate2 certificate = request.Create(
            issuer?.Name ?? subject, new Signer(issuer?.Key ?? key), shape.NotBefore, shape.NotAfter, [(byte)(serial >> 8), (byte)serial]);
        return new TestCertificate(certificate.RawData, subject, Convert.FromHexString(identifier.SubjectKeyIdentifier!), key);
    }

    /// <summary>
    /// A COSE_Sign1_Tagged over a detached payload. <paramref name="headers"/> and <paramref name="unprotected"/> are CBOR
    /// map entries.
    /// </summary>
    internal static byte[] Sign(
        byte[] payload, TestKey key, (object, object)[] headers, Func<byte[], (object, object)[]>? unprotected = null, int? algorithm = null)
    {
        byte[] guarded = Map(headers);
        byte[] signature = key.Sign(SigStructure("Signature1", guarded, payload), algorithm ?? key.CoseAlgorithm);
        byte[] encoded = C2paBuilder.Cbor(signature);
        return
        [
            .. C2paBuilder.Head(6, 18), .. C2paBuilder.Head(4, 4), .. C2paBuilder.Cbor(guarded),
            .. Map(unprotected?.Invoke(encoded) ?? []), 0xF6, .. encoded,
        ];
    }

    internal static byte[] SigStructure(string context, byte[] guarded, byte[] payload) =>
        C2paBuilder.Cbor(new object[] { context, guarded, Array.Empty<byte>(), payload });

    internal static byte[] Map(params (object Key, object Value)[] entries)
    {
        List<byte> bytes = [.. C2paBuilder.Head(5, (ulong)entries.Length)];
        foreach ((object key, object value) in entries)
        {
            bytes.AddRange(C2paBuilder.Cbor(key));
            bytes.AddRange(value is Encoded ready ? ready.Bytes : C2paBuilder.Cbor(value));
        }

        return [.. bytes];
    }

    internal static object Chain(params TestCertificate[] certificates) =>
        certificates.Length == 1 ? certificates[0].Data : certificates.Select(c => (object)c.Data).ToArray();

    internal static object Tokens(params byte[][] tokens) => new Dictionary<string, object>
    {
        ["tstTokens"] = tokens.Select(t => (object)new Dictionary<string, object> { ["val"] = t }).ToArray(),
    };

    /// <summary>A TimeStampToken (RFC 3161) over data, signed by the authority with ECDSA.</summary>
    internal static byte[] TimeStamp(
        byte[] data, TestCertificate authority, DateTimeOffset time, TestCertificate[]? others = null,
        bool wrongDigest = false, bool wrongSigningCertificate = false, byte[]? imprint = null, BigInteger? nonce = null,
        string hashOid = "2.16.840.1.101.3.4.2.1")
    {
        AsnWriter info = new(AsnEncodingRules.DER);
        using (info.PushSequence())
        {
            info.WriteInteger(1);
            info.WriteObjectIdentifier("1.2.3.4");
            using (info.PushSequence())
            {
                using (info.PushSequence())
                {
                    info.WriteObjectIdentifier(hashOid);
                }

                info.WriteOctetString(imprint ?? SHA256.HashData(data));
            }

            info.WriteInteger(7);
            info.WriteGeneralizedTime(time, omitFractionalSeconds: true);
            if (nonce is BigInteger echoed)
            {
                info.WriteInteger(echoed);
            }
        }

        byte[] content = info.Encode();
        byte[] digest = SHA256.HashData(content);
        digest[0] ^= (byte)(wrongDigest ? 1 : 0);
        byte[] certificateHash = SHA256.HashData(authority.Data);
        certificateHash[0] ^= (byte)(wrongSigningCertificate ? 1 : 0);
        AsnWriter attributes = new(AsnEncodingRules.DER);
        using (attributes.PushSetOf())
        {
            Attribute(attributes, "1.2.840.113549.1.9.3", w => w.WriteObjectIdentifier("1.2.840.113549.1.9.16.1.4"));
            Attribute(attributes, "1.2.840.113549.1.9.4", w => w.WriteOctetString(digest));
            Attribute(attributes, "1.2.840.113549.1.9.16.2.47", w =>
            {
                using (w.PushSequence())
                using (w.PushSequence())
                using (w.PushSequence())
                {
                    w.WriteOctetString(certificateHash);
                }
            });
        }

        byte[] signed = attributes.Encode();
        byte[] signature = authority.Key.Sign(signed, -7);
        signed[0] = 0xA0;
        Certificate parsed = Certificate.TryRead(authority.Data)!;

        AsnWriter token = new(AsnEncodingRules.DER);
        Asn1Tag first = new(TagClass.ContextSpecific, 0, true);
        using (token.PushSequence())
        {
            token.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (token.PushSequence(first))
            using (token.PushSequence())
            {
                token.WriteInteger(3);
                using (token.PushSetOf())
                {
                    AlgorithmOf(token, "2.16.840.1.101.3.4.2.1");
                }

                using (token.PushSequence())
                {
                    token.WriteObjectIdentifier("1.2.840.113549.1.9.16.1.4");
                    using (token.PushSequence(first))
                    {
                        token.WriteOctetString(content);
                    }
                }

                using (token.PushSetOf(first))
                {
                    foreach (TestCertificate certificate in (TestCertificate[])[authority, .. others ?? []])
                    {
                        token.WriteEncodedValue(certificate.Data);
                    }
                }

                using (token.PushSetOf())
                using (token.PushSequence())
                {
                    token.WriteInteger(1);
                    using (token.PushSequence())
                    {
                        token.WriteEncodedValue(parsed.IssuerData.Span);
                        token.WriteInteger(parsed.SerialNumber);
                    }

                    AlgorithmOf(token, "2.16.840.1.101.3.4.2.1");
                    token.WriteEncodedValue(signed);
                    AlgorithmOf(token, "1.2.840.10045.4.3.2");
                    token.WriteOctetString(Der(signature));
                }
            }
        }

        return token.Encode();
    }

    /// <summary>The TimeStampResp of a token, as sigTst holds.</summary>
    internal static byte[] Response(byte[] token, int status = 0)
    {
        AsnWriter writer = new(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteInteger(status);
            }

            writer.WriteEncodedValue(token);
        }

        return writer.Encode();
    }

    /// <summary>A basic OCSP response about one certificate, signed with ECDSA by the responder.</summary>
    internal static byte[] Ocsp(
        TestCertificate certificate, TestCertificate issuer, TestCertificate responder, int status, DateTimeOffset thisUpdate,
        DateTimeOffset? nextUpdate = null, DateTimeOffset? revoked = null, int? reason = null, DateTimeOffset? producedAt = null)
    {
        Certificate subject = Certificate.TryRead(certificate.Data)!;
        Certificate authority = Certificate.TryRead(issuer.Data)!;
        Asn1Tag first = new(TagClass.ContextSpecific, 0, true);
        AsnWriter data = new(AsnEncodingRules.DER);
        using (data.PushSequence())
        {
            using (data.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true)))
            {
                data.WriteEncodedValue(responder.Name.RawData);
            }

            data.WriteGeneralizedTime(producedAt ?? thisUpdate, omitFractionalSeconds: true);
            using (data.PushSequence())
            using (data.PushSequence())
            {
                using (data.PushSequence())
                {
                    AlgorithmOf(data, "1.3.14.3.2.26");
#pragma warning disable CA5350 // OCSP names certificates by SHA-1.
                    data.WriteOctetString(SHA1.HashData(subject.IssuerData.Span));
                    data.WriteOctetString(SHA1.HashData(authority.PublicKey.Span));
#pragma warning restore CA5350
                    data.WriteInteger(subject.SerialNumber);
                }

                if (status == 1)
                {
                    using (data.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true)))
                    {
                        data.WriteGeneralizedTime(revoked!.Value, omitFractionalSeconds: true);
                        if (reason is int code)
                        {
                            using (data.PushSequence(first))
                            {
                                data.WriteEncodedValue([0x0A, 1, (byte)code]);
                            }
                        }
                    }
                }
                else
                {
                    data.WriteNull(new Asn1Tag(TagClass.ContextSpecific, status));
                }

                data.WriteGeneralizedTime(thisUpdate, omitFractionalSeconds: true);
                if (nextUpdate is DateTimeOffset next)
                {
                    using (data.PushSequence(first))
                    {
                        data.WriteGeneralizedTime(next, omitFractionalSeconds: true);
                    }
                }
            }
        }

        byte[] tbs = data.Encode();
        AsnWriter basic = new(AsnEncodingRules.DER);
        using (basic.PushSequence())
        {
            basic.WriteEncodedValue(tbs);
            AlgorithmOf(basic, "1.2.840.10045.4.3.2");
            basic.WriteBitString(Der(responder.Key.Sign(tbs, -7)));
            if (responder != issuer)
            {
                using (basic.PushSequence(first))
                using (basic.PushSequence())
                {
                    basic.WriteEncodedValue(responder.Data);
                }
            }
        }

        AsnWriter response = new(AsnEncodingRules.DER);
        using (response.PushSequence())
        {
            response.WriteEncodedValue([0x0A, 1, 0]);
            using (response.PushSequence(first))
            using (response.PushSequence())
            {
                response.WriteObjectIdentifier("1.3.6.1.5.5.7.48.1.1");
                response.WriteOctetString(basic.Encode());
            }
        }

        return response.Encode();
    }

    private static void Attribute(AsnWriter writer, string oid, Action<AsnWriter> value)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
            using (writer.PushSetOf())
            {
                value(writer);
            }
        }
    }

    private static void AlgorithmOf(AsnWriter writer, string oid)
    {
        using (writer.PushSequence())
        {
            writer.WriteObjectIdentifier(oid);
        }
    }

    // The DER form of an ECDSA signature given as r and s of equal length.
    private static byte[] Der(byte[] signature)
    {
        AsnWriter writer = new(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(new BigInteger(signature.AsSpan(0, signature.Length / 2), isUnsigned: true, isBigEndian: true));
            writer.WriteInteger(new BigInteger(signature.AsSpan(signature.Length / 2), isUnsigned: true, isBigEndian: true));
        }

        return writer.Encode();
    }

    /// <summary>A map value that is CBOR already.</summary>
    internal sealed record Encoded(byte[] Bytes);

    // Issues certificates with a test key, ECDSA with SHA-256 or RSA PKCS #1.
    private sealed class Signer(TestKey key) : X509SignatureGenerator
    {
        public override byte[] GetSignatureAlgorithmIdentifier(HashAlgorithmName hashAlgorithm)
        {
            AsnWriter writer = new(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(key.CoseAlgorithm == -8 ? "1.3.101.112" : key.CoseAlgorithm == -37
                    ? "1.2.840.113549.1.1.11" : "1.2.840.10045.4.3.2");
            }

            return writer.Encode();
        }

        public override byte[] SignData(byte[] data, HashAlgorithmName hashAlgorithm) => key.CoseAlgorithm switch
        {
            -8 => key.Sign(data, -8),
            -37 => key.SignCertificate(data),
            _ => Der(key.Sign(data, -7)),
        };

        protected override PublicKey BuildPublicKey() => key.Public;
    }
}
