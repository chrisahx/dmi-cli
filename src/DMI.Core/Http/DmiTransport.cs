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

    internal Task<JsonElement> GetAsync(Uri uri, CancellationToken ct, bool forceRefresh = false) =>
        new JsonTransport(http, Options, "DMI").GetAsync(uri, ct, forceRefresh);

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
