using System.Net;
using DMI.Cli.Caching;

namespace DMI.Tests.Cli;

public class CacheTests
{
    [Fact]
    public async Task FreshRefreshNoCacheAndExplicitStalePolicy()
    {
        using var directory = new TemporaryDirectory();
        var fail = false;
        using var handler = new FakeHttp(
            (_, _) =>
                fail
                    ? FakeHttp.Json("error", HttpStatusCode.ServiceUnavailable)
                    : FakeHttp.Json("""{"features":[]}""")
        );
        using var cache = new ResponseCache(directory.Path, handler);
        using var http = new HttpClient(cache);
        const string url =
            "https://opendataapi.dmi.dk/v2/metObs/collections/observation/items?limit=1";
        using var first = await http.GetAsync(url);
        using var second = await http.GetAsync(url);
        Assert.Equal(1, handler.Calls);
        Assert.True(cache.Uses[^1].Cached);
        cache.Policy = new(Refresh: true);
        using var refreshed = await http.GetAsync(url);
        Assert.Equal(2, handler.Calls);
        cache.Policy = new(NoCache: true);
        using var uncached = await http.GetAsync(url);
        Assert.Equal(3, handler.Calls);
        fail = true;
        cache.Policy = new(Refresh: true);
        using var failure = await http.GetAsync(url);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failure.StatusCode);
        cache.Policy = new(Refresh: true, AllowStale: true);
        using var stale = await http.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, stale.StatusCode);
        Assert.True(cache.Uses[^1].Stale);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2026-12-13T00:00:00Z");

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task ExpirationRequiresNetworkAndForceRefreshHeadersBypassFreshDiscovery()
    {
        using var directory = new TemporaryDirectory();
        var clock = new Clock();
        var fail = false;
        using var inner = new FakeHttp(
            (_, _) =>
                fail
                    ? FakeHttp.Json("{}", HttpStatusCode.ServiceUnavailable)
                    : FakeHttp.Json("""{"features":[]}""")
        );
        using var cache = new ResponseCache(directory.Path, inner, clock);
        using var http = new HttpClient(cache);
        const string url = "https://opendataapi.dmi.dk/v2/metObs/collections/observation/items";
        using var first = await http.GetAsync(url);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.CacheControl = new() { NoCache = true };
        using var refreshed = await http.SendAsync(request);
        Assert.Equal(2, inner.Calls);
        fail = true;
        clock.Now = clock.Now.AddMinutes(2);
        using var failed = await http.GetAsync(url);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        cache.Policy = new(AllowStale: true);
        using var stale = await http.GetAsync(url);
        Assert.True(cache.Uses[^1].Stale);
        Assert.Equal(120, cache.Uses[^1].AgeSeconds);
    }

    [Fact]
    public async Task CorruptAndMalformedCacheRecoverWithoutCachingErrors()
    {
        using var directory = new TemporaryDirectory();
        using var handler = new FakeHttp((_, _) => FakeHttp.Json("""{"features":[]}"""));
        using var cache = new ResponseCache(directory.Path, handler);
        using var http = new HttpClient(cache);
        const string url = "https://opendataapi.dmi.dk/v2/metObs/collections/station/items";
        using var first = await http.GetAsync(url);
        await File.WriteAllTextAsync(
            Directory.GetFiles(directory.Path, "*.json").Single(),
            "broken"
        );
        using var recovered = await http.GetAsync(url);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task ExpandedForecastDoesNotReuseTemperatureOnlyPointCache()
    {
        using var directory = new TemporaryDirectory();
        using var handler = new FakeHttp(
            (r, _) =>
                FakeHttp.Json(
                    r.RequestUri!.AbsolutePath.EndsWith("/instances")
                        ? FakeHttp.Fixture("forecast-instances")
                    : r.RequestUri.AbsolutePath.EndsWith("/position") ? "{\"features\":[]}"
                    : FakeHttp.Fixture("weather/forecast-instance")
                )
        );
        using var cache = new ResponseCache(directory.Path, handler);
        using var http = new HttpClient(cache);
        var client = new DMI.Core.ForecastClient(http);
        await client.GetTemperatureAsync(new(55, 12), new(2026, 12, 14));
        await client.GetWeatherAsync(
            new(55, 12),
            new(2026, 12, 14),
            DMI.Core.Models.WeatherMetrics.Temperature | DMI.Core.Models.WeatherMetrics.Humidity
        );
        await client.GetWeatherAsync(
            new(55, 12),
            new(2026, 12, 14),
            DMI.Core.Models.WeatherMetrics.Temperature | DMI.Core.Models.WeatherMetrics.Humidity
        );
        var points = handler.Uris.Where(x => x.AbsolutePath.EndsWith("/position")).ToArray();
        Assert.Equal(2, points.Length);
        Assert.NotEqual(points[0].Query, points[1].Query);
        Assert.Contains("relative-humidity-2m", Uri.UnescapeDataString(points[1].Query));
        Assert.All(points, x => Assert.Contains("2026-12-13T030000Z", x.AbsolutePath));
    }
}
