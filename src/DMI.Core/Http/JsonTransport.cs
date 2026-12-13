using System.Net;
using System.Text.Json;

namespace DMI.Core.Http;

// One retry boundary shared by provider clients; each retains its own origin and error type.
internal sealed class JsonTransport(
    HttpClient http,
    DmiClientOptions options,
    string provider,
    bool openMeteo = false
)
{
    private DmiClientOptions Options => options;

    private Exception Error(
        string message,
        HttpStatusCode? statusCode = null,
        Uri? requestUri = null,
        bool retryable = false,
        Exception? inner = null
    ) =>
        openMeteo
            ? new OpenMeteoApiException(message, statusCode, requestUri, retryable, inner)
            : new DmiApiException(message, statusCode, requestUri, retryable, inner);

    private void ValidateOrigin(Uri uri)
    {
        if (
            uri.Scheme != Options.BaseUri.Scheme
            || uri.Authority != Options.BaseUri.Authority
            || !string.IsNullOrEmpty(uri.UserInfo)
        )
            throw Error($"Refusing a {provider} link to an unexpected origin.", requestUri: uri);
    }

    internal async Task<JsonElement> GetAsync(
        Uri uri,
        CancellationToken ct,
        bool forceRefresh = false
    )
    {
        ValidateOrigin(uri);
        if (
            Options.MaxRetries < 0
            || Options.RetryBudget <= TimeSpan.Zero
            || Options.InitialDelay < TimeSpan.Zero
        )
            throw new ArgumentException("Invalid retry settings.");
        using var budget = new CancellationTokenSource(Options.RetryBudget, Options.TimeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, budget.Token);
        var token = linked.Token;
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                TimeSpan? wait = null;
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                    request.Headers.Accept.ParseAdd("application/json, application/geo+json");
                    if (forceRefresh)
                        request.Headers.CacheControl = new() { NoCache = true };
                    using var response = await http.SendAsync(
                            request,
                            HttpCompletionOption.ResponseHeadersRead,
                            token
                        )
                        .ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                    {
                        try
                        {
                            using var stream = await response
                                .Content.ReadAsStreamAsync(token)
                                .ConfigureAwait(false);
                            using var doc = await JsonDocument
                                .ParseAsync(stream, cancellationToken: token)
                                .ConfigureAwait(false);
                            return doc.RootElement.Clone();
                        }
                        catch (JsonException ex)
                        {
                            throw Error(
                                $"{provider} returned malformed JSON.",
                                response.StatusCode,
                                uri,
                                inner: ex
                            );
                        }
                    }
                    var retry =
                        response.StatusCode
                        is HttpStatusCode.TooManyRequests
                            or HttpStatusCode.RequestTimeout
                            or HttpStatusCode.InternalServerError
                            or HttpStatusCode.BadGateway
                            or HttpStatusCode.ServiceUnavailable
                            or HttpStatusCode.GatewayTimeout;
                    if (!retry || attempt >= Options.MaxRetries)
                        throw Error(
                            response.StatusCode == HttpStatusCode.RequestEntityTooLarge
                                ? $"{provider} rejected the query as too large (413). Request a smaller interval."
                                : $"{provider} returned HTTP {(int)response.StatusCode}. "
                                    + (
                                        retry
                                            ? "Try again later or reduce request frequency."
                                            : "Check the query."
                                    ),
                            response.StatusCode,
                            uri,
                            retry
                        );
                    var after = response.Headers.RetryAfter;
                    wait = after?.Delta
                        ?? (
                            after?.Date is { } date ? date - Options.TimeProvider.GetUtcNow() : null
                        );
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException)
                {
                    if (attempt >= Options.MaxRetries)
                        throw Error(
                            $"{provider} network request failed.",
                            requestUri: uri,
                            retryable: true,
                            inner: ex
                        );
                }
                var delay = wait
                    ?? TimeSpan.FromMilliseconds(
                        Math.Min(
                            8000,
                            Options.InitialDelay.TotalMilliseconds * Math.Pow(2, attempt)
                        ) + Random.Shared.Next(100)
                    );
                await Task.Delay(
                        delay < TimeSpan.Zero ? TimeSpan.Zero : delay,
                        Options.TimeProvider,
                        token
                    )
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw Error(
                $"{provider} request timed out or exhausted its retry budget.",
                requestUri: uri,
                retryable: true,
                inner: ex
            );
        }
    }
}
