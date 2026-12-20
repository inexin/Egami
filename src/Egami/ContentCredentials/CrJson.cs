using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Egami.ContentCredentials;

/// <summary>Writes a validation result as crJSON (Content Credentials JSON, version 2.5).</summary>
internal static class CrJson
{
    private const string Context = "https://c2pa.org/crjson/";
    private const string SpecVersion = "2.5.0";

    private static readonly string[] ClaimFields =
    [
        "claim_generator", "claim_generator_info", "signature", "assertions", "dc:format", "instanceID", "dc:title",
        "redacted_assertions", "alg", "alg_soft", "metadata",
    ];

    private static readonly string[] SecondClaimFields =
    [
        "instanceID", "claim_generator_info", "signature", "created_assertions", "gathered_assertions", "dc:title",
        "redacted_assertions", "alg", "alg_soft", "specVersion", "metadata",
    ];

    // The attributes of a distinguished name that the schema names.
    private static readonly (string Oid, string Name)[] Attributes =
    [
        ("2.5.4.6", "C"), ("2.5.4.8", "ST"), ("2.5.4.7", "L"), ("2.5.4.10", "O"), ("2.5.4.11", "OU"), ("2.5.4.3", "CN"),
        ("1.2.840.113549.1.9.1", "E"), ("2.5.4.97", "2.5.4.97"),
    ];

    internal static string Write(C2paVerification result)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            MaxDepth = Cbor.MaxDepth + 16,
        }))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("@context");
            writer.WriteString("@vocab", Context);
            writer.WriteEndObject();

            // The active manifest comes first.
            writer.WriteStartArray("manifests");
            for (int i = result.Store.Manifests.Count - 1; i >= 0; i--)
            {
                Manifest(writer, result, result.Store.Manifests[i]);
            }

            writer.WriteEndArray();
            writer.WriteStartObject("jsonGenerator");
            Version version = typeof(CrJson).Assembly.GetName().Version ?? new Version(1, 0, 0);
            writer.WriteString("name", "Egami");
            writer.WriteString("version", version.ToString(3));
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Manifest(Utf8JsonWriter writer, C2paVerification result, C2paManifest manifest)
    {
        bool active = manifest == result.Store.ActiveManifest;
        writer.WriteStartObject();
        writer.WriteString("label", manifest.Label);
        writer.WriteBoolean("isUpdateManifest", manifest.Kind == C2paManifestKind.Update);
        writer.WriteBoolean("isCompressedManifest", manifest.IsCompressed);

        writer.WriteStartObject("assertions");
        HashSet<string> written = new(StringComparer.Ordinal);
        foreach (C2paAssertion assertion in manifest.Assertions)
        {
            if (written.Add(assertion.Label))
            {
                writer.WritePropertyName(assertion.Label);
                Assertion(writer, assertion);
            }
        }

        writer.WriteEndObject();
        Claim(writer, manifest.Claim);
        C2paSignatureVerification? signature = result.Signatures.FirstOrDefault(s => s.Manifest == manifest);
        writer.WritePropertyName("signature");
        Signature(writer, signature);

        writer.WriteStartObject("validationResults");
        IReadOnlyList<C2paStatus> status = active ? result.Status
            : result.ManifestStatus.TryGetValue(manifest, out IReadOnlyList<C2paStatus>? computed) ? computed
            : signature?.Status ?? [];
        Codes(writer, status);
        writer.WriteString("specVersion", SpecVersion);
        writer.WriteString("validationTime", Time(result.Time));
        writer.WriteEndObject();

        if (active && result.IngredientDeltas.Count > 0)
        {
            writer.WriteStartArray("ingredientDeltas");
            foreach (C2paIngredientDelta delta in result.IngredientDeltas)
            {
                writer.WriteStartObject();
                writer.WriteString("ingredientAssertionURI", delta.AssertionUri);
                writer.WriteStartObject("validationDeltas");
                Codes(writer, delta.Status);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    private static void Assertion(Utf8JsonWriter writer, C2paAssertion assertion)
    {
        if (assertion.ContentType == C2paContentType.Cbor && assertion.Value.ValueKind == JsonValueKind.Object)
        {
            Cbor.ToJson(assertion.Data.Span, wrapBytes: true).WriteTo(writer);
        }
        else if (assertion.ContentType == C2paContentType.Json && assertion.Value.ValueKind == JsonValueKind.Object)
        {
            assertion.Value.WriteTo(writer);
        }
        else
        {
            writer.WriteStartObject();
            if (assertion is C2paEmbeddedDataAssertion { IsThumbnail: true } thumbnail)
            {
                writer.WriteNumber("thumbnailType", thumbnail.Type.StartsWith("c2pa.thumbnail.claim", StringComparison.Ordinal) ? 0 : 1);
                if (thumbnail.MediaType is string media)
                {
                    writer.WriteString("mimeType", media);
                }
            }

            writer.WriteEndObject();
        }
    }

    private static void Claim(Utf8JsonWriter writer, C2paClaim? claim)
    {
        if (claim is null)
        {
            writer.WriteStartObject("claim.v2");
            writer.WriteEndObject();
            return;
        }

        bool second = claim.Version >= 2;
        writer.WriteStartObject(second ? "claim.v2" : "claim");
        JsonElement value = Cbor.ToJson(claim.Data.Span, wrapBytes: true);
        string[] fields = second ? SecondClaimFields : ClaimFields;
        foreach (JsonProperty property in value.EnumerateObject())
        {
            if (fields.Contains(property.Name))
            {
                property.WriteTo(writer);
            }
        }

        if (second)
        {
            foreach (string list in (string[])["gathered_assertions", "redacted_assertions"])
            {
                if (!value.TryGetProperty(list, out _))
                {
                    writer.WriteStartArray(list);
                    writer.WriteEndArray();
                }
            }
        }

        writer.WriteEndObject();
    }

    private static void Signature(Utf8JsonWriter writer, C2paSignatureVerification? signature)
    {
        writer.WriteStartObject();
        if (signature is { Certificates: [var leaf, ..] } && Certificate.TryRead(leaf) is Certificate signer)
        {
            writer.WriteString("algorithm", signature.Algorithm ?? "Unknown");
            writer.WritePropertyName("certificateInfo");
            CertificateInfo(writer, signer);
            if (signature.TimeStamp is DateTimeOffset stamped && Certificate.TryRead(signature.TimeStampCertificate) is Certificate authority)
            {
                writer.WriteStartObject("timeStampInfo");
                writer.WriteString("timestamp", Time(stamped));
                writer.WritePropertyName("certificateInfo");
                CertificateInfo(writer, authority);
                writer.WriteEndObject();
            }
        }

        writer.WriteEndObject();
    }

    private static void CertificateInfo(Utf8JsonWriter writer, Certificate certificate)
    {
        writer.WriteStartObject();
        writer.WriteString("serialNumber", certificate.SerialNumber.ToString(CultureInfo.InvariantCulture));
        Name(writer, "issuer", certificate.IssuerData);
        Name(writer, "subject", certificate.SubjectData);
        writer.WriteStartObject("validity");
        writer.WriteString("notBefore", Time(certificate.NotBefore));
        writer.WriteString("notAfter", Time(certificate.NotAfter));
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void Name(Utf8JsonWriter writer, string name, ReadOnlyMemory<byte> data)
    {
        writer.WriteStartObject(name);
        HashSet<string> written = new(StringComparer.Ordinal);
        // .NET reads names only here, and refuses some that a certificate can hold; such a name is left empty.
        try
        {
            foreach (X500RelativeDistinguishedName part in new X500DistinguishedName(data.ToArray()).EnumerateRelativeDistinguishedNames(false))
            {
                if (part.HasMultipleElements)
                {
                    continue;
                }

                string? oid = part.GetSingleElementType().Value;
                foreach ((string Oid, string Name) attribute in Attributes)
                {
                    if (attribute.Oid == oid && written.Add(attribute.Name) && part.GetSingleElementValue() is string value)
                    {
                        writer.WriteString(attribute.Name, value);
                    }
                }
            }
        }
        catch (CryptographicException)
        {
        }

        writer.WriteEndObject();
    }

    private static void Codes(Utf8JsonWriter writer, IReadOnlyList<C2paStatus> status)
    {
        foreach ((string name, C2paStatusKind kind) in ((string, C2paStatusKind)[])
            [("success", C2paStatusKind.Success), ("informational", C2paStatusKind.Informational), ("failure", C2paStatusKind.Failure)])
        {
            writer.WriteStartArray(name);
            foreach (C2paStatus entry in status)
            {
                if (entry.Kind != kind)
                {
                    continue;
                }

                writer.WriteStartObject();
                writer.WriteString("code", entry.Code);
                if (entry.Uri is string url)
                {
                    writer.WriteString("url", url);
                }
                else if (entry.ResourceUrl is string resource)
                {
                    writer.WriteString("resourceUrl", resource);
                }

                writer.WriteString("explanation", entry.Explanation);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }
    }

    private static string Time(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
