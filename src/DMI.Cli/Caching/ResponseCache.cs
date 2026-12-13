using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DMI.Cli.Configuration;

namespace DMI.Cli.Caching;

public sealed record CachePolicy(
    bool Refresh = false,
    bool NoCache = false,
    bool AllowStale = false
);

public sealed record CacheDurations
{
    public TimeSpan Stations { get; init; } = TimeSpan.FromDays(1);
    public TimeSpan Climate { get; init; } = TimeSpan.FromDays(1);
    public TimeSpan ForecastDiscovery { get; init; } = TimeSpan.FromMinutes(3);
    public TimeSpan PinnedForecast { get; init; } = TimeSpan.FromDays(7);
    public TimeSpan OpenMeteoForecast { get; init; } = TimeSpan.FromMinutes(15);
    public TimeSpan Observations { get; init; } = TimeSpan.FromMinutes(1);
}

public sealed record CacheUse(
    string Url,
    DateTimeOffset RetrievedAt,
    double AgeSeconds,
    bool Cached,
    bool Stale
);

public sealed class ResponseCache(
    string directory,
    HttpMessageHandler inner,
    TimeProvider? timeProvider = null,
    CacheDurations? durations = null
) : DelegatingHandler(inner)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    public CachePolicy Policy { get; set; } = new();
    public List<CacheUse> Uses { get; } = [];

    private sealed record Entry(
        string Url,
        DateTimeOffset RetrievedAt,
        string Body,
        string ContentType
    );

    private readonly CacheDurations ttl = durations ?? new();

    private TimeSpan Ttl(Uri uri) =>
        uri.Host == "api.open-meteo.com" && uri.AbsolutePath == "/v1/forecast"
            ? ttl.OpenMeteoForecast
        : uri.AbsolutePath.Contains("/station/items") ? ttl.Stations
        : uri.AbsolutePath.Contains("climateData") ? ttl.Climate
        : uri.AbsolutePath.Contains("/position") ? ttl.PinnedForecast
        : uri.AbsolutePath.Contains("forecastedr") ? ttl.ForecastDiscovery
        : ttl.Observations;

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        if (Policy.NoCache || request.Method != HttpMethod.Get)
            return await base.SendAsync(request, cancellationToken);
        var uri = request.RequestUri!;
        var canonical =
            uri.GetLeftPart(UriPartial.Path)
            + "?"
            + string.Join("&", uri.Query.TrimStart('?').Split('&').Order(StringComparer.Ordinal));
        var path = Path.Combine(
            directory,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical + "|json")))
                + ".json"
        );
        Entry? entry = null;
        try
        {
            if (File.Exists(path))
            {
                entry = JsonSerializer.Deserialize<Entry>(
                    await File.ReadAllTextAsync(path, cancellationToken)
                );
                if (
                    entry?.Url != canonical
                    || !System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(
                        entry.ContentType,
                        out _
                    )
                    || !ValidJson(entry.Body, uri)
                )
                    entry = null;
            }
        }
        catch (Exception ex)
            when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            entry = null;
        }
        var age = entry == null ? TimeSpan.Zero : clock.GetUtcNow() - entry.RetrievedAt;
        HttpResponseMessage Cached(bool stale)
        {
            Uses.Add(
                new(uri.ToString(), entry!.RetrievedAt, Math.Max(0, age.TotalSeconds), true, stale)
            );
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(entry.Body, Encoding.UTF8, entry.ContentType),
                RequestMessage = request,
            };
        }
        if (
            !Policy.Refresh
            && request.Headers.CacheControl?.NoCache != true
            && entry != null
            && age >= TimeSpan.Zero
            && age < Ttl(uri)
        )
            return Cached(false);
        HttpResponseMessage response;
        try
        {
            response = await base.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException) when (Policy.AllowStale && entry != null)
        {
            return Cached(true);
        }
        if (
            Policy.AllowStale
            && entry != null
            && (
                (int)response.StatusCode >= 500
                || response.StatusCode == HttpStatusCode.TooManyRequests
            )
        )
        {
            response.Dispose();
            return Cached(true);
        }
        if (!response.IsSuccessStatusCode)
            return response;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var retrieved = clock.GetUtcNow();
        Uses.Add(new(uri.ToString(), retrieved, 0, false, false));
        if (ValidJson(body, uri))
        {
            var contentType = response.Content.Headers.ContentType?.MediaType ?? "application/json";
            await LocalStore.AtomicWriteAsync(
                path,
                JsonSerializer.Serialize(new Entry(canonical, retrieved, body, contentType)),
                cancellationToken
            );
        }
        return response;
    }

    private static bool ValidJson(string body, Uri uri)
    {
        if (uri.Host == "api.open-meteo.com" && uri.AbsolutePath == "/v1/forecast")
            return DMI.Core.OpenMeteoForecastClient.IsValidResponse(body, uri);
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (uri.AbsolutePath.EndsWith("/items") || uri.AbsolutePath.EndsWith("/position"))
            {
                if (
                    !root.TryGetProperty("features", out var features)
                    || features.ValueKind != JsonValueKind.Array
                )
                    return false;
                foreach (var feature in features.EnumerateArray())
                {
                    if (
                        !feature.TryGetProperty("properties", out var p)
                        || p.ValueKind != JsonValueKind.Object
                    )
                        return false;
                    bool Text(string key) =>
                        p.TryGetProperty(key, out var value)
                        && value.ValueKind == JsonValueKind.String;
                    bool Time(string key) =>
                        Text(key) && DateTimeOffset.TryParse(p.GetProperty(key).GetString(), out _);
                    bool Number(string key) =>
                        p.TryGetProperty(key, out var value)
                        && value.ValueKind is JsonValueKind.Number or JsonValueKind.Null;
                    if (uri.AbsolutePath.Contains("/station/items"))
                    {
                        if (
                            !Text("stationId")
                            || !Text("name")
                            || !p.TryGetProperty("parameterId", out var parameters)
                            || parameters.ValueKind != JsonValueKind.Array
                        )
                            return false;
                        var coordinates = feature
                            .GetProperty("geometry")
                            .GetProperty("coordinates");
                        if (
                            coordinates.ValueKind != JsonValueKind.Array
                            || coordinates.GetArrayLength() < 2
                        )
                            return false;
                        _ = new DMI.Core.Models.Coordinate(
                            coordinates[1].GetDouble(),
                            coordinates[0].GetDouble()
                        );
                    }
                    else if (uri.AbsolutePath.EndsWith("/position"))
                    {
                        if (!Time("step"))
                            return false;
                        foreach (var property in p.EnumerateObject().Where(x => x.Name != "step"))
                            if (
                                property.Value.ValueKind
                                is not (JsonValueKind.Number or JsonValueKind.Null)
                            )
                                return false;
                    }
                    else if (
                        !Text("stationId")
                        || !Text("parameterId")
                        || !Number("value")
                        || !(
                            uri.AbsolutePath.Contains("climateData")
                                ? Time("from") && Time("to")
                                : Time("observed")
                        )
                    )
                        return false;
                }
                return true;
            }
            if (uri.AbsolutePath.EndsWith("/instances"))
                return root.TryGetProperty("instances", out var instances)
                    && instances.ValueKind == JsonValueKind.Array;
            return root.TryGetProperty("parameter_names", out _);
        }
        catch (Exception ex)
            when (ex
                    is JsonException
                        or InvalidOperationException
                        or KeyNotFoundException
                        or ArgumentException
            )
        {
            return false;
        }
    }
}
