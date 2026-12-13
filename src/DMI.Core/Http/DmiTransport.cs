using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DMI.Core.Http;

public sealed record DmiClientOptions
{
    public Uri BaseUri { get; init; } = new("https://opendataapi.dmi.dk/");
    public int MaxRetries { get; init; } = 3;
    public TimeSpan RetryBudget { get; init; } = TimeSpan.FromSeconds(45);
    public TimeSpan InitialDelay { get; init; } = TimeSpan.FromMilliseconds(500);
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

internal sealed class DmiTransport(HttpClient http, DmiClientOptions? options)
{
    internal DmiClientOptions Options { get; } = options ?? new();

    internal Uri Url(string path, params (string Key, string? Value)[] query) =>
        new(
            Options.BaseUri,
            path
                + (
                    query.Length == 0
                        ? ""
                        : "?"
                            + string.Join(
                                "&",
                                query
                                    .Where(x => x.Value != null)
                                    .Select(x =>
                                        Uri.EscapeDataString(x.Key)
                                        + "="
                                        + Uri.EscapeDataString(x.Value!)
                                    )
                            )
                )
        );

    internal static string Instant(DateTimeOffset value) =>
        value.ToString("O", CultureInfo.InvariantCulture);

    private void ValidateOrigin(Uri uri)
    {
        if (
            uri.Scheme != Options.BaseUri.Scheme
            || uri.Authority != Options.BaseUri.Authority
            || !string.IsNullOrEmpty(uri.UserInfo)
        )
            throw new DmiApiException(
                "Refusing a DMI link to an unexpected origin.",
                requestUri: uri
            );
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
                            throw new DmiApiException(
                                "DMI returned malformed JSON.",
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
                        throw new DmiApiException(
                            response.StatusCode == HttpStatusCode.RequestEntityTooLarge
                                ? "DMI rejected the query as too large (413). Request a smaller interval."
                                : $"DMI returned HTTP {(int)response.StatusCode}. "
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
                        throw new DmiApiException(
                            "DMI network request failed.",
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
            throw new DmiApiException(
                "DMI request timed out or exhausted its retry budget.",
                requestUri: uri,
                retryable: true,
                inner: ex
            );
        }
    }

    internal async IAsyncEnumerable<JsonElement> Features(
        Uri uri,
        [EnumeratorCancellation] CancellationToken ct
    )
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var page = 0; ; page++)
        {
            ct.ThrowIfCancellationRequested();
            if (page >= 10000 || !visited.Add(uri.AbsoluteUri))
                throw new DmiApiException(
                    "DMI pagination loop or page limit reached.",
                    requestUri: uri
                );
            var root = await GetAsync(uri, ct).ConfigureAwait(false);
            if (
                !root.TryGetProperty("features", out var features)
                || features.ValueKind != JsonValueKind.Array
            )
                throw new DmiApiException(
                    "DMI response is missing its feature array.",
                    requestUri: uri
                );
            foreach (var feature in features.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                yield return feature;
            }
            var next = Wire.Parse(() =>
                root.TryGetProperty("links", out var links)
                    ? links
                        .EnumerateArray()
                        .Where(x => x.GetProperty("rel").GetString() == "next")
                        .Select(x => x.GetProperty("href").GetString())
                        .SingleOrDefault()
                    : null
            );
            if (next is null)
                yield break;
            uri = new Uri(uri, next);
            ValidateOrigin(uri);
        }
    }
}
