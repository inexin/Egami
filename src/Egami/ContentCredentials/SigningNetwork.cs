using System.Formats.Asn1;
using System.Net.Http.Headers;
using System.Numerics;
using System.Security.Cryptography;

namespace Egami.ContentCredentials;

/// <summary>
/// What signing asks of the network, on the client the application passes and nowhere else: an RFC 3161 time stamp of the claim
/// signature (C2PA 10.3.2.5) and OCSP responses to staple (13.5.2). A failure is a problem to report, never a crash: the caller
/// decides whether it stops the signing.
/// </summary>
internal static class SigningNetwork
{
    // A response with its authority's certificates takes a few kilobytes.
    private const int MaxResponseBytes = 256 * 1024;
    private const int MaxStapled = 8;

    /// <summary>Returns the OID of the hash a time stamp request names, as close to the signature's own as the allowed list gives (10.3.2.5.3).</summary>
    internal static string ImprintHash(C2paSignatureAlgorithm algorithm) => algorithm switch
    {
        C2paSignatureAlgorithm.Es384 or C2paSignatureAlgorithm.Esp384 or C2paSignatureAlgorithm.Ps384 => SignatureAlgorithms.Sha384,
        C2paSignatureAlgorithm.Es512 or C2paSignatureAlgorithm.Esp512 or C2paSignatureAlgorithm.Ps512 => SignatureAlgorithms.Sha512,
        _ => SignatureAlgorithms.Sha256,
    };

    /// <summary>Returns a TimeStampReq (RFC 3161, 2.4.1) for the imprint, asking for the authority's certificates.</summary>
    internal static byte[] TimeStampRequest(string hashOid, byte[] imprint, long nonce)
    {
        AsnWriter writer = new(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(1);
            using (writer.PushSequence())
            {
                using (writer.PushSequence())
                {
                    writer.WriteObjectIdentifier(hashOid);
                    writer.WriteNull();
                }

                writer.WriteOctetString(imprint);
            }

            writer.WriteInteger(nonce);
            writer.WriteBoolean(true);
        }

        return writer.Encode();
    }

    /// <summary>
    /// Asks the authority for a time stamp of <paramref name="toBeStamped"/> and checks what it sends back: granted, the
    /// time stamp of that data, answering this request, signed by a certificate it holds, and trusted when the options name
    /// time stamp anchors. Returns the TimeStampToken, or the problem.
    /// </summary>
    internal static async Task<(byte[]? Token, string? Problem)> TimeStampAsync(
        HttpClient client, Uri url, string hashOid, byte[] toBeStamped, ContentCredentialsOptions? validation, bool sync,
        CancellationToken cancellationToken)
    {
        HashAlgorithmName hash = SignatureAlgorithms.Hash(hashOid)!.Value;
        byte[] imprint = CryptographicOperations.HashData(hash, toBeStamped);
        long nonce = BitConverter.ToInt64(RandomNumberGenerator.GetBytes(8)) & long.MaxValue;
        (byte[]? body, string? problem) = await PostAsync(
            client, url, "application/timestamp-query", "application/timestamp-reply", TimeStampRequest(hashOid, imprint, nonce), sync,
            cancellationToken).ConfigureAwait(false);
        if (body is null)
        {
            return (null, problem);
        }

        byte[]? token = ReadToken(body, out problem);
        return token is null ? (null, problem) : Check(token, hashOid, imprint, nonce, validation) is string fault ? (null, fault) : (token, null);
    }

    /// <summary>Returns the TimeStampToken a TimeStampResp holds, or <see langword="null"/> with why the authority gave none.</summary>
    internal static byte[]? ReadToken(byte[] response, out string? problem)
    {
        problem = null;
        try
        {
            AsnReader outer = new(response, AsnEncodingRules.BER);
            AsnReader reply = outer.ReadSequence();
            outer.ThrowIfNotEmpty();
            BigInteger status = reply.ReadSequence().ReadInteger();
            if (status != 0 && status != 1)
            {
                problem = $"The time stamping authority refused the request (status {status}).";
                return null;
            }

            return reply.ReadEncodedValue().ToArray();
        }
        catch (Exception exception) when (exception is AsnContentException or ArgumentException or OverflowException)
        {
            problem = "The time stamping authority's response is not a TimeStampResp.";
            return null;
        }
    }

    /// <summary>Returns what is wrong with a TimeStampToken as the time stamp of an imprint, or <see langword="null"/> when nothing is.</summary>
    internal static string? Check(byte[] token, string hashOid, byte[] imprint, long nonce, ContentCredentialsOptions? validation)
    {
        if (TimeStampToken.TryRead(token) is not { } stamp)
        {
            return "The time stamp is not an RFC 3161 TimeStampToken.";
        }

        if (!stamp.HasAllowedAlgorithm || stamp.Signer() is not Certificate authority)
        {
            return "The time stamp's signature algorithm is not allowed, or it does not hold its authority's certificate.";
        }

        if (!stamp.VerifySignature(authority))
        {
            return "The time stamp's signature is not valid.";
        }

        if (stamp.ImprintAlgorithm != hashOid || !stamp.Imprint.Span.SequenceEqual(imprint))
        {
            return "The time stamp is not of the claim signature.";
        }

        if (stamp.Nonce != nonce)
        {
            return "The time stamp does not answer this request: its nonce is not the one that was sent.";
        }

        if (validation is { TimeStampTrustAnchors.Count: > 0 })
        {
            if (CertificateProfile.CheckEndEntity(authority, CertificatePurpose.TimeStamping) is string fault)
            {
                return "The time stamping certificate does not meet the profile. " + fault;
            }

            List<Anchor> anchors = [.. validation.TimeStampTrustAnchors.Select(a => new Anchor(a.Parsed, a.NotBefore, a.NotAfter))];
            if (CertificatePath.Build(authority, stamp.Certificates, anchors, stamp.Time) is not List<Certificate> path
                || !CertificatePath.ValidAt(path, stamp.Time))
            {
                return "The time stamping authority is not trusted, or its certificates were not valid when it stamped.";
            }
        }

        return null;
    }

    /// <summary>
    /// Asks the OCSP responder named in each certificate of the chain with an AIA extension, and returns the responses that
    /// are about that certificate and signed by an authorized responder (C2PA 13.5.2). A certificate whose responder does not
    /// answer, or answers with something else, is reported in <paramref name="warnings"/>.
    /// </summary>
    internal static async Task<List<byte[]>> StapleAsync(
        IReadOnlyList<ReadOnlyMemory<byte>> chain, HttpClient client, WarningList warnings, bool sync, CancellationToken cancellationToken)
    {
        List<byte[]> stapled = [];
        List<Certificate> certificates = [.. chain.Select(c => Certificate.TryRead(c.ToArray())!)];
        for (int i = 0; i < certificates.Count && stapled.Count < MaxStapled; i++)
        {
            Certificate certificate = certificates[i];
            if (certificate.OcspUrls.Count == 0)
            {
                continue;
            }

            if (i + 1 >= certificates.Count)
            {
                warnings.Add("Signing.OcspSkipped", $"No OCSP response was fetched for {certificate.Subject}: its issuer's certificate is not in the chain.");
                continue;
            }

            cancellationToken.ThrowIfCancellationRequested();
            Certificate issuer = certificates[i + 1];
            string? problem = null;
            bool got = false;
            foreach (string address in certificate.OcspUrls)
            {
                if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? url) || url.Scheme is not ("http" or "https"))
                {
                    continue;
                }

                (byte[]? body, problem) = await PostAsync(
                    client, url, "application/ocsp-request", "application/ocsp-response", OcspResponse.Request(certificate, issuer), sync,
                    cancellationToken).ConfigureAwait(false);
                if (body is null)
                {
                    continue;
                }

                if (OcspResponse.TryRead(body)?.About(certificate, issuer) is not { } about)
                {
                    problem = "The response is not a successful OCSP response about the certificate from an authorized responder.";
                    continue;
                }

                problem = null;
                if (about.Status == OcspCertificateStatus.Revoked)
                {
                    warnings.Add("Signing.CertificateRevoked", $"The certificate of {certificate.Subject} is revoked, according to its OCSP responder.");
                }
                else if (about.Status == OcspCertificateStatus.Unknown)
                {
                    problem = "The responder does not know the certificate.";
                    continue;
                }

                stapled.Add(body);
                got = true;
                break;
            }

            if (!got)
            {
                warnings.Add("Signing.OcspFailed", $"No OCSP response was stapled for {certificate.Subject}: {problem ?? "it names no responder that can be asked."}");
            }
        }

        return stapled;
    }

    private static async Task<(byte[]? Body, string? Problem)> PostAsync(
        HttpClient client, Uri url, string contentType, string accept, byte[] request, bool sync, CancellationToken cancellationToken)
    {
        // The client's timeout stops at the response headers: the body is held to it here, and a stalled one ends the wait.
        using CancellationTokenSource limit = NetworkLimit.Start(client, cancellationToken);
        CancellationToken token = limit.Token;
        try
        {
            using HttpRequestMessage message = new(HttpMethod.Post, url) { Content = new ByteArrayContent(request) };
            message.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
            using HttpResponseMessage response = sync
                ? client.Send(message, HttpCompletionOption.ResponseHeadersRead, token)
                : await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            using CancellationTokenRegistration guard = NetworkLimit.Guard(response, token);
            if (!response.IsSuccessStatusCode)
            {
                return (null, $"{url.Host} answered {(int)response.StatusCode}.");
            }

            Stream body = sync ? response.Content.ReadAsStream(token) : await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                byte[] buffer = new byte[MaxResponseBytes + 1];
                int length = sync
                    ? body.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)
                    : await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, token).ConfigureAwait(false);
                return length <= MaxResponseBytes ? (buffer.AsSpan(0, length).ToArray(), null) : (null, $"{url.Host} sent more than {MaxResponseBytes} bytes.");
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException or NotSupportedException)
        {
            return (null, limit.IsCancellationRequested
                ? $"{url.Host} did not answer within {NetworkLimit.Of(client).TotalSeconds:0.##} seconds."
                : $"{url.Host} could not be reached: {exception.Message}");
        }
    }
}
