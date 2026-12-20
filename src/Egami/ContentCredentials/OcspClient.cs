using System.Net.Http.Headers;

namespace Egami.ContentCredentials;

/// <summary>Sends OCSP requests over HTTP (RFC 6960, appendix A). Any failure is no response.</summary>
internal static class OcspClient
{
    // A response with its responder's certificates takes a few kilobytes.
    private const int MaxResponseBytes = 64 * 1024;

    internal static OcspResponse? Send(HttpClient client, OcspQuery query)
    {
        try
        {
            using HttpRequestMessage request = Message(query);
            using HttpResponseMessage response = client.Send(request, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using Stream body = response.Content.ReadAsStream();
            byte[] buffer = new byte[MaxResponseBytes + 1];
            int length = body.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            return length <= MaxResponseBytes ? OcspResponse.TryRead(buffer.AsMemory(0, length)) : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static async Task<OcspResponse?> SendAsync(HttpClient client, OcspQuery query, CancellationToken cancellationToken)
    {
        try
        {
            using HttpRequestMessage request = Message(query);
            using HttpResponseMessage response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            Stream body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (body.ConfigureAwait(false))
            {
                byte[] buffer = new byte[MaxResponseBytes + 1];
                int length = await body
                    .ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                return length <= MaxResponseBytes ? OcspResponse.TryRead(buffer.AsMemory(0, length)) : null;
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested
            && exception is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException)
        {
            return null;
        }
    }

    private static HttpRequestMessage Message(OcspQuery query)
    {
        ByteArrayContent content = new(query.Request);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/ocsp-request");
        return new HttpRequestMessage(HttpMethod.Post, query.Url) { Content = content };
    }
}
