using System.Formats.Asn1;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace Egami.ContentCredentials;

/// <summary>An AlgorithmIdentifier: the OID and its DER encoded parameters, empty when absent.</summary>
internal readonly record struct AlgorithmId(string Oid, ReadOnlyMemory<byte> Parameters)
{
    internal static AlgorithmId Read(AsnReader reader)
    {
        AsnReader sequence = reader.ReadSequence();
        string oid = sequence.ReadObjectIdentifier();
        ReadOnlyMemory<byte> parameters = sequence.HasData ? sequence.ReadEncodedValue() : default;
        sequence.ThrowIfNotEmpty();
        return new AlgorithmId(oid, parameters);
    }
}

/// <summary>
/// An X.509 certificate (RFC 5280) read from its DER bytes with <see cref="AsnReader"/>, so no operating system store or
/// download takes part, and keys .NET has no class for (Ed25519, ML-DSA) can be read.
/// </summary>
internal sealed class Certificate
{
    internal const string AnyExtendedKeyUsage = "2.5.29.37.0";
    internal const string TimeStampingPurpose = "1.3.6.1.5.5.7.3.8";
    internal const string OcspSigningPurpose = "1.3.6.1.5.5.7.3.9";

    private const string SubjectKeyIdentifierOid = "2.5.29.14";
    private const string KeyUsageOid = "2.5.29.15";
    private const string SubjectAlternativeNameOid = "2.5.29.17";
    private const string BasicConstraintsOid = "2.5.29.19";
    private const string NameConstraintsOid = "2.5.29.30";
    private const string CertificatePoliciesOid = "2.5.29.32";
    private const string PolicyMappingsOid = "2.5.29.33";
    private const string AuthorityKeyIdentifierOid = "2.5.29.35";
    private const string PolicyConstraintsOid = "2.5.29.36";
    private const string ExtendedKeyUsageOid = "2.5.29.37";
    private const string InhibitAnyPolicyOid = "2.5.29.54";
    private const string AuthorityInformationAccessOid = "1.3.6.1.5.5.7.1.1";
    private const string OcspAccessMethod = "1.3.6.1.5.5.7.48.1";

    // Extensions this reader understands or may safely ignore when they are critical.
    private static readonly HashSet<string> Known =
    [
        SubjectKeyIdentifierOid, KeyUsageOid, SubjectAlternativeNameOid, BasicConstraintsOid, NameConstraintsOid,
        CertificatePoliciesOid, PolicyMappingsOid, AuthorityKeyIdentifierOid, PolicyConstraintsOid, ExtendedKeyUsageOid,
        InhibitAnyPolicyOid, AuthorityInformationAccessOid, "1.3.6.1.5.5.7.48.1.5", "2.5.29.31",
    ];

    private Certificate()
    {
    }

    internal ReadOnlyMemory<byte> Data { get; private init; }

    internal ReadOnlyMemory<byte> ToBeSigned { get; private set; }

    internal AlgorithmId SignatureAlgorithm { get; private set; }

    internal ReadOnlyMemory<byte> Signature { get; private set; }

    internal int Version { get; private set; } = 1;

    internal BigInteger SerialNumber { get; private set; }

    internal ReadOnlyMemory<byte> IssuerData { get; private set; }

    internal ReadOnlyMemory<byte> SubjectData { get; private set; }

    internal string Issuer { get; private set; } = "";

    internal string Subject { get; private set; } = "";

    internal DateTimeOffset NotBefore { get; private set; }

    internal DateTimeOffset NotAfter { get; private set; }

    internal ReadOnlyMemory<byte> PublicKeyInfo { get; private set; }

    internal AlgorithmId PublicKeyAlgorithm { get; private set; }

    internal ReadOnlyMemory<byte> PublicKey { get; private set; }

    internal bool HasUniqueIds { get; private set; }

    internal bool HasBasicConstraints { get; private set; }

    internal bool IsAuthority { get; private set; }

    internal int? PathLength { get; private set; }

    internal X509KeyUsage? KeyUsage { get; private set; }

    internal IReadOnlyList<string>? ExtendedKeyUsage { get; private set; }

    internal ReadOnlyMemory<byte> SubjectKeyIdentifier { get; private set; }

    private const int MaxSerialBytes = 64;

    internal bool HasAuthorityKeyIdentifier { get; private set; }

    internal NameConstraints? Constraints { get; private set; }

    internal bool RequiresExplicitPolicy { get; private set; }

    internal bool HasPolicies { get; private set; }

    internal bool HasUnknownCriticalExtension { get; private set; }

    internal IReadOnlyList<GeneralName> AlternativeNames { get; private set; } = [];

    internal IReadOnlyList<string> OcspUrls { get; private set; } = [];

    internal bool IsSelfIssued => SameName(IssuerData, SubjectData);

    /// <summary>Returns the certificate, or <see langword="null"/> when the bytes are not one.</summary>
    internal static Certificate? TryRead(ReadOnlyMemory<byte> data)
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

    /// <summary>Returns whether two DER encoded names are the same (RFC 5280, 7.1).</summary>
    internal static bool SameName(ReadOnlyMemory<byte> first, ReadOnlyMemory<byte> second) =>
        first.Span.SequenceEqual(second.Span)
        || (Canonical(first) is string one && string.Equals(one, Canonical(second), StringComparison.Ordinal));

    /// <summary>
    /// Returns a name's attributes in a form that two equal names share, one relative name to a line, or
    /// <see langword="null"/> when the bytes are not a name: names also come from OCSP responses, time stamps and
    /// constraints, which are not read as closely as a certificate's own.
    /// </summary>
    internal static string? Canonical(ReadOnlyMemory<byte> name)
    {
        try
        {
            StringBuilder canonical = new();
            foreach (List<(string Oid, string Value)> relative in Relatives(name))
            {
                canonical.AppendJoin('+', relative.Select(a => a.Oid + "=" + Fold(a.Value)).Order(StringComparer.Ordinal)).Append('\n');
            }

            return canonical.ToString();
        }
        catch (Exception exception) when (exception is AsnContentException or ArgumentException)
        {
            return null;
        }
    }

    // A value's case and spacing do not count. The characters that separate attributes and relative names are escaped, so that
    // no value reads as more than one.
    private static string Fold(string value) =>
        string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant()
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("+", "\\+", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);

    private static List<List<(string Oid, string Value)>> Relatives(ReadOnlyMemory<byte> name)
    {
        List<List<(string, string)>> relatives = [];
        AsnReader sequence = new AsnReader(name, AsnEncodingRules.DER).ReadSequence();
        while (sequence.HasData)
        {
            AsnReader set = sequence.ReadSetOf(skipSortOrderValidation: true);
            List<(string, string)> relative = [];
            while (set.HasData)
            {
                AsnReader attribute = set.ReadSequence();
                string oid = attribute.ReadObjectIdentifier();
                Asn1Tag tag = attribute.PeekTag();
                string value = tag.TagClass == TagClass.Universal && (UniversalTagNumber)tag.TagValue
                    is UniversalTagNumber.UTF8String or UniversalTagNumber.PrintableString or UniversalTagNumber.IA5String
                    or UniversalTagNumber.BMPString or UniversalTagNumber.T61String or UniversalTagNumber.VisibleString
                    ? ReadText(attribute, (UniversalTagNumber)tag.TagValue)
                    : Convert.ToHexString(attribute.ReadEncodedValue().Span);
                relative.Add((oid, value));
            }

            relatives.Add(relative);
        }

        return relatives;
    }

    // AsnReader decodes no TeletexString: its bytes are taken as Latin-1, as other libraries take them.
    internal static string ReadText(AsnReader reader, UniversalTagNumber type)
    {
        if (type != UniversalTagNumber.T61String)
        {
            return reader.ReadCharacterString(type);
        }

        ReadOnlySpan<byte> encoded = reader.ReadEncodedValue().Span;
        AsnDecoder.ReadEncodedValue(encoded, AsnEncodingRules.DER, out int offset, out int length, out _);
        return Encoding.Latin1.GetString(encoded.Slice(offset, length));
    }

    // The attributes people know a name by, the most specific first, as in RFC 4514.
    private static string Display(ReadOnlyMemory<byte> name)
    {
        List<string> parts = [];
        foreach ((string oid, string value) in Relatives(name).AsEnumerable().Reverse().SelectMany(r => r))
        {
            string type = oid switch
            {
                "2.5.4.3" => "CN",
                "2.5.4.6" => "C",
                "2.5.4.7" => "L",
                "2.5.4.8" => "ST",
                "2.5.4.10" => "O",
                "2.5.4.11" => "OU",
                "1.2.840.113549.1.9.1" => "E",
                _ => oid,
            };
            parts.Add(type + "=" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(",", "\\,", StringComparison.Ordinal));
        }

        return string.Join(", ", parts);
    }

    private static Certificate Read(ReadOnlyMemory<byte> data)
    {
        AsnReader outer = new(data, AsnEncodingRules.DER);
        AsnReader certificate = outer.ReadSequence();
        outer.ThrowIfNotEmpty();
        Certificate result = new() { Data = data, ToBeSigned = certificate.PeekEncodedValue() };
        AsnReader tbs = certificate.ReadSequence();
        result.SignatureAlgorithm = AlgorithmId.Read(certificate);
        result.Signature = certificate.ReadBitString(out _);
        certificate.ThrowIfNotEmpty();

        Asn1Tag versionTag = new(TagClass.ContextSpecific, 0);
        if (tbs.PeekTag().HasSameClassAndValue(versionTag))
        {
            result.Version = (int)tbs.ReadSequence(versionTag).ReadInteger() + 1;
        }

        // RFC 5280 allows 20 bytes. Some issuers write more; past this a number is only work to print.
        ReadOnlyMemory<byte> serial = tbs.ReadIntegerBytes();
        if (serial.Length > MaxSerialBytes)
        {
            throw new AsnContentException("The serial number is too long.");
        }

        result.SerialNumber = new BigInteger(serial.Span, isUnsigned: false, isBigEndian: true);
        AlgorithmId inner = AlgorithmId.Read(tbs);
        if (inner.Oid != result.SignatureAlgorithm.Oid || !inner.Parameters.Span.SequenceEqual(result.SignatureAlgorithm.Parameters.Span))
        {
            throw new AsnContentException("The signature algorithm differs inside and outside the signed part.");
        }

        result.IssuerData = tbs.ReadEncodedValue();
        AsnReader validity = tbs.ReadSequence();
        result.NotBefore = ReadTime(validity);
        result.NotAfter = ReadTime(validity);
        result.SubjectData = tbs.ReadEncodedValue();
        result.Issuer = Display(result.IssuerData);
        result.Subject = Display(result.SubjectData);
        result.PublicKeyInfo = tbs.PeekEncodedValue();
        AsnReader key = tbs.ReadSequence();
        result.PublicKeyAlgorithm = AlgorithmId.Read(key);
        result.PublicKey = key.ReadBitString(out _);

        while (tbs.HasData)
        {
            Asn1Tag tag = tbs.PeekTag();
            if (tag.TagClass == TagClass.ContextSpecific && tag.TagValue is 1 or 2)
            {
                result.HasUniqueIds = true;
                tbs.ReadEncodedValue();
                continue;
            }

            AsnReader list = tbs.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 3)).ReadSequence();
            HashSet<string> seen = [];
            while (list.HasData)
            {
                AsnReader extension = list.ReadSequence();
                string oid = extension.ReadObjectIdentifier();
                bool critical = extension.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean) && extension.ReadBoolean();
                byte[] value = extension.ReadOctetString();
                if (!seen.Add(oid))
                {
                    throw new AsnContentException("An extension appears twice.");
                }

                result.HasUnknownCriticalExtension |= critical && !Known.Contains(oid);
                result.ReadExtension(oid, value);
            }
        }

        return result;
    }

    private static DateTimeOffset ReadTime(AsnReader reader) =>
        reader.PeekTag().HasSameClassAndValue(Asn1Tag.UtcTime) ? reader.ReadUtcTime() : reader.ReadGeneralizedTime();

    private void ReadExtension(string oid, byte[] value)
    {
        AsnReader reader = new(value, AsnEncodingRules.DER);
        switch (oid)
        {
            case BasicConstraintsOid:
                AsnReader constraints = reader.ReadSequence();
                HasBasicConstraints = true;
                IsAuthority = constraints.HasData && constraints.PeekTag().HasSameClassAndValue(Asn1Tag.Boolean) && constraints.ReadBoolean();
                if (constraints.HasData)
                {
                    PathLength = (int)BigInteger.Min(constraints.ReadInteger(), int.MaxValue);
                }

                break;
            case KeyUsageOid:
                KeyUsage = reader.ReadNamedBitListValue<X509KeyUsage>();
                break;
            case ExtendedKeyUsageOid:
                AsnReader purposes = reader.ReadSequence();
                List<string> list = [];
                while (purposes.HasData)
                {
                    list.Add(purposes.ReadObjectIdentifier());
                }

                ExtendedKeyUsage = list;
                break;
            case SubjectKeyIdentifierOid:
                SubjectKeyIdentifier = reader.ReadOctetString();
                break;
            case AuthorityKeyIdentifierOid:
                HasAuthorityKeyIdentifier = true;
                break;
            case NameConstraintsOid:
                Constraints = NameConstraints.Read(reader);
                break;
            case SubjectAlternativeNameOid:
                AsnReader names = reader.ReadSequence();
                List<GeneralName> alternatives = [];
                while (names.HasData)
                {
                    alternatives.Add(GeneralName.Read(names));
                }

                AlternativeNames = alternatives;
                break;
            case PolicyConstraintsOid:
                AsnReader policy = reader.ReadSequence();
                RequiresExplicitPolicy = policy.HasData && policy.PeekTag().TagValue == 0;
                break;
            case CertificatePoliciesOid:
                HasPolicies = true;
                break;
            case AuthorityInformationAccessOid:
                AsnReader access = reader.ReadSequence();
                List<string> urls = [];
                while (access.HasData)
                {
                    AsnReader description = access.ReadSequence();
                    string method = description.ReadObjectIdentifier();
                    GeneralName location = GeneralName.Read(description);
                    if (method == OcspAccessMethod && location.Type == GeneralName.Uri)
                    {
                        urls.Add(Encoding.ASCII.GetString(location.Value.Span));
                    }
                }

                OcspUrls = urls;
                break;
            default:
                break;
        }
    }

    /// <summary>Returns a short text of the certificate, for explanations.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Subject} ({SerialNumber})");
}

/// <summary>A GeneralName (RFC 5280, 4.2.1.6): its choice number and content.</summary>
internal readonly record struct GeneralName(int Type, ReadOnlyMemory<byte> Value)
{
    internal const int Email = 1;
    internal const int Dns = 2;
    internal const int Directory = 4;
    internal const int Uri = 6;
    internal const int Address = 7;

    internal static GeneralName Read(AsnReader reader)
    {
        Asn1Tag tag = reader.PeekTag();
        ReadOnlyMemory<byte> encoded = reader.ReadEncodedValue();
        AsnDecoder.ReadEncodedValue(encoded.Span, AsnEncodingRules.DER, out int offset, out int length, out _);
        return new GeneralName(tag.TagValue, encoded.Slice(offset, length));
    }
}

/// <summary>The permitted and excluded subtrees of a certification authority (RFC 5280, 4.2.1.10).</summary>
internal sealed class NameConstraints
{
    private readonly List<GeneralName> _permitted = [];
    private readonly List<GeneralName> _excluded = [];

    internal static NameConstraints Read(AsnReader reader)
    {
        NameConstraints result = new();
        AsnReader sequence = reader.ReadSequence();
        while (sequence.HasData)
        {
            Asn1Tag tag = sequence.PeekTag();
            AsnReader subtrees = sequence.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, tag.TagValue, isConstructed: true));
            while (subtrees.HasData)
            {
                AsnReader subtree = subtrees.ReadSequence();
                (tag.TagValue == 0 ? result._permitted : result._excluded).Add(GeneralName.Read(subtree));
            }
        }

        return result;
    }

    /// <summary>Returns whether every name of a certificate lies inside the permitted subtrees and outside the excluded.</summary>
    internal bool Allows(Certificate certificate)
    {
        List<GeneralName> names = [.. certificate.AlternativeNames];
        AsnReader subject = new AsnReader(certificate.SubjectData, AsnEncodingRules.DER).ReadSequence();
        if (subject.HasData)
        {
            // A directory name's content is the whole Name: the tag of [4] is explicit.
            names.Add(new GeneralName(GeneralName.Directory, certificate.SubjectData));
        }

        // 4.2.1.10: without a subjectAltName, a mail constraint applies to the subject's emailAddress attributes.
        if (certificate.AlternativeNames.Count == 0)
        {
            AddSubjectMail(certificate.SubjectData, names);
        }

        foreach (GeneralName name in names)
        {
            bool constrained = false;
            bool permitted = false;
            foreach (GeneralName subtree in _permitted.Where(s => s.Type == name.Type))
            {
                constrained = true;
                permitted |= Within(name, subtree) == true;
            }

            if ((constrained && !permitted) || _excluded.Any(s => s.Type == name.Type && Within(name, s) != false))
            {
                return false;
            }
        }

        return true;
    }

    private static void AddSubjectMail(ReadOnlyMemory<byte> subjectData, List<GeneralName> names)
    {
        AsnReader sequence = new AsnReader(subjectData, AsnEncodingRules.DER).ReadSequence();
        while (sequence.HasData)
        {
            AsnReader set = sequence.ReadSetOf(skipSortOrderValidation: true);
            while (set.HasData)
            {
                AsnReader attribute = set.ReadSequence();
                if (attribute.ReadObjectIdentifier() == "1.2.840.113549.1.9.1")
                {
                    names.Add(new GeneralName(GeneralName.Email, MailAddress(attribute)));
                }
            }
        }
    }

    // The address in ASCII, as the constraints have theirs; empty when it is no string that can be read as that.
    private static ReadOnlyMemory<byte> MailAddress(AsnReader attribute)
    {
        Asn1Tag tag = attribute.PeekTag();
        if (tag.TagClass != TagClass.Universal || (UniversalTagNumber)tag.TagValue
            is not (UniversalTagNumber.IA5String or UniversalTagNumber.UTF8String or UniversalTagNumber.PrintableString
            or UniversalTagNumber.BMPString or UniversalTagNumber.T61String or UniversalTagNumber.VisibleString))
        {
            return default;
        }

        try
        {
            string address = Certificate.ReadText(attribute, (UniversalTagNumber)tag.TagValue);
            return Ascii.IsValid(address) ? Encoding.ASCII.GetBytes(address) : default;
        }
        catch (AsnContentException)
        {
            return default;
        }
    }

    // Null when this form of name is not compared, which counts as outside the permitted and inside the excluded.
    private static bool? Within(GeneralName name, GeneralName subtree)
    {
        switch (name.Type)
        {
            case GeneralName.Email when name.Value.IsEmpty:
                return null;
            case GeneralName.Directory:
                return Certificate.Canonical(name.Value) is string full && Certificate.Canonical(subtree.Value) is string prefix
                    ? full.StartsWith(prefix, StringComparison.Ordinal)
                    : null;
            case GeneralName.Address:
                ReadOnlySpan<byte> address = name.Value.Span;
                ReadOnlySpan<byte> range = subtree.Value.Span;
                if (range.Length != 2 * address.Length)
                {
                    return false;
                }

                for (int i = 0; i < address.Length; i++)
                {
                    if ((address[i] & range[address.Length + i]) != (range[i] & range[address.Length + i]))
                    {
                        return false;
                    }
                }

                return true;
            case GeneralName.Dns:
            case GeneralName.Email:
            case GeneralName.Uri:
                string value = Encoding.ASCII.GetString(name.Value.Span);
                string limit = Encoding.ASCII.GetString(subtree.Value.Span);
                if (name.Type == GeneralName.Uri)
                {
                    // A URI that gives no host cannot be shown to lie outside an excluded subtree.
                    if (!System.Uri.TryCreate(value, UriKind.Absolute, out System.Uri? uri) || uri.Host.Length == 0)
                    {
                        return null;
                    }

                    value = uri.Host;
                }

                if (name.Type == GeneralName.Email && !limit.Contains('@', StringComparison.Ordinal))
                {
                    value = value[(value.IndexOf('@', StringComparison.Ordinal) + 1)..];
                }

                if (limit.Length == 0)
                {
                    return true;
                }

                // A leading period takes subdomains only; a host name also takes them for DNS names.
                return limit[0] == '.'
                    ? value.EndsWith(limit, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(value, limit, StringComparison.OrdinalIgnoreCase)
                        || (name.Type == GeneralName.Dns && value.EndsWith("." + limit, StringComparison.OrdinalIgnoreCase));
            default:
                return null;
        }
    }
}

/// <summary>The bits of the key usage extension (RFC 5280, 4.2.1.3), the first bit lowest.</summary>
[Flags]
internal enum X509KeyUsage
{
    None = 0,
    DigitalSignature = 1,
    NonRepudiation = 2,
    KeyEncipherment = 4,
    DataEncipherment = 8,
    KeyAgreement = 16,
    KeyCertSign = 32,
    CrlSign = 64,
    EncipherOnly = 128,
    DecipherOnly = 256,
}
