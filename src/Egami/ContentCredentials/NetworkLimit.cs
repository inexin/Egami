namespace Egami.ContentCredentials;

/// <summary>How long signing and validation wait for a time stamping authority or an OCSP responder.</summary>
internal static class NetworkLimit
{
    // HttpClient's own default: a client that was told to wait for ever still does not make a signing wait for ever.
    private static readonly TimeSpan Default = TimeSpan.FromSeconds(100);

    /// <summary>Returns the longest an exchange (the request, the headers and the body) may take with <paramref name="client"/>.</summary>
    internal static TimeSpan Of(HttpClient client) => client.Timeout == Timeout.InfiniteTimeSpan ? Default : client.Timeout;

    /// <summary>
    /// Starts the clock on one exchange. <see cref="HttpClient.Timeout"/> ends at the response headers when the body is read
    /// afterwards, so the whole exchange is held to <see cref="Of"/> here, and a token that is canceled or a clock that runs out
    /// ends it, with <paramref name="cancellationToken"/> as well.
    /// </summary>
    internal static CancellationTokenSource Start(HttpClient client, CancellationToken cancellationToken)
    {
        CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Of(client));
        return limit;
    }

    /// <summary>
    /// Disposes <paramref name="response"/> when <paramref name="token"/> is canceled: that is what ends a blocked synchronous
    /// read of its body, which a token cannot.
    /// </summary>
    internal static CancellationTokenRegistration Guard(HttpResponseMessage response, CancellationToken token) =>
        token.Register(static state => ((HttpResponseMessage)state!).Dispose(), response);
}
