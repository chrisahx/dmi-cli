using System.Text.Json;
using DMI.Cli;
using DMI.Cli.Caching;

namespace DMI.Tests.Cli;

public class OpenMeteoCliTests
{
    private static readonly FixedClock Clock = new(DateTimeOffset.Parse("2026-12-31T23:30:00Z"));

    [Fact]
    public async Task SavedAndDefaultHomeWorkWithoutStationRequestsAndExportsHaveProvenance()
    {
        using var directory = new TemporaryDirectory();
        using var handler = new FakeHttp(
            (r, _) =>
            {
                Assert.Equal("api.open-meteo.com", r.RequestUri!.Host);
                Assert.Equal("/v1/forecast", r.RequestUri.AbsolutePath);
                return FakeHttp.Json(OpenMeteoFixtures.ForUri(r.RequestUri));
            }
        );
        using var http = new HttpClient(handler);
        async Task<(int Code, string Text)> Run(params string[] args)
        {
            using var output = new StringWriter();
            var code = await CliApplication.RunAsync(
                args,
                http,
                directory.Path,
                directory.Path,
                output,
                TextWriter.Null,
                Clock
            );
            return (code, output.ToString());
        }
        Assert.Equal(
            0,
            (
                await Run(
                    "location",
                    "set",
                    "home",
                    "--lat",
                    "55.6761",
                    "--lon",
                    "12.5683",
                    "--climate-station",
                    "06180",
                    "--observation-station",
                    "06181",
                    "--json"
                )
            ).Code
        );
        Assert.Equal(0, (await Run("forecast", "--location", "home", "--json")).Code);
        Assert.Equal(0, (await Run("location", "default", "home", "--json")).Code);
        var forecast = await Run("forecast", "--days", "5", "--json");
        Assert.Equal(0, forecast.Code);
        var root = JsonDocument.Parse(forecast.Text).RootElement;
        var periods = root.GetProperty("data").GetProperty("periods");
        Assert.Equal(5, periods.GetArrayLength());
        Assert.Equal("2027-01-01", periods[0].GetProperty("date").GetString());
        Assert.Equal("2027-01-05", periods[4].GetProperty("date").GetString());
        Assert.Equal("daily", root.GetProperty("meta").GetProperty("view").GetString());
        Assert.DoesNotContain("modelInitialization", forecast.Text);
        var tomorrow = await Run(
            "forecast",
            "--tomorrow",
            "--hourly",
            "--metrics",
            "wind",
            "--json"
        );
        Assert.Equal(0, tomorrow.Code);
        var hourly = JsonDocument
            .Parse(tomorrow.Text)
            .RootElement.GetProperty("data")
            .GetProperty("periods");
        Assert.Equal(24, hourly.GetArrayLength());
        Assert.Equal("2027-01-02", hourly[0].GetProperty("date").GetString());
        Assert.DoesNotContain("temperature_c", tomorrow.Text);
        var table = await Run(
            "forecast",
            "--days",
            "5",
            "--metrics",
            "temperature,wind,precipitation"
        );
        Assert.Equal(0, table.Code);
        Assert.Contains("Open-Meteo", table.Text);
        Assert.Contains("SW", table.Text);
        Assert.DoesNotContain("DMI", table.Text);
        Assert.DoesNotContain("Metadata:", table.Text);
        var path = Path.Combine(directory.Path, "out.csv");
        Assert.Equal(0, (await Run("forecast", "--format", "csv", "--output", path)).Code);
        var csv = await File.ReadAllTextAsync(path);
        Assert.Contains("Open-Meteo", csv);
        Assert.Contains("source_url", csv);
        Assert.Contains("temperature_min_c_unit", csv);
        Assert.DoesNotContain("DMI", csv);
        var sidecar = await File.ReadAllTextAsync(path + ".meta.json");
        Assert.Contains("CC BY 4.0", sidecar);
        Assert.Contains("3.0", sidecar);
    }

    [Theory]
    [InlineData("--today --tomorrow")]
    [InlineData("--days 5 --tomorrow")]
    [InlineData("--days 1 --today")]
    [InlineData("--days 0")]
    [InlineData("--days 8")]
    [InlineData("--daily --hourly")]
    [InlineData("--location missing")]
    public async Task InvalidArgumentsNeverReachProvider(string options)
    {
        using var directory = new TemporaryDirectory();
        using var handler = new FakeHttp((_, _) => throw new Exception("Unexpected network"));
        using var http = new HttpClient(handler);
        using var output = new StringWriter();
        var args = new[] { "forecast", "--json" }.Concat(options.Split(' '));
        if (!options.Contains("--location"))
            args = args.Concat(["--lat", "55", "--lon", "12"]);
        Assert.Equal(
            2,
            await CliApplication.RunAsync(
                args.ToArray(),
                http,
                directory.Path,
                directory.Path,
                output,
                TextWriter.Null,
                Clock
            )
        );
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task CacheExpiresAfterFifteenMinutesAndKeepsOriginalRetrievalTime()
    {
        using var directory = new TemporaryDirectory();
        var now = DateTimeOffset.Parse("2026-12-13T12:00Z");
        using var firstHandler = new FakeHttp(
            (r, _) => FakeHttp.Json(OpenMeteoFixtures.ForUri(r.RequestUri!))
        );
        using var firstCache = new ResponseCache(directory.Path, firstHandler, new FixedClock(now));
        using var firstHttp = new HttpClient(firstCache);
        async Task<string> Run(
            HttpClient http,
            ResponseCache cache,
            DateTimeOffset time,
            string[]? flags = null
        )
        {
            using var output = new StringWriter();
            Assert.Equal(
                0,
                await CliApplication.RunAsync(
                    [
                        "forecast",
                        "--lat",
                        "55",
                        "--lon",
                        "12",
                        "--metrics",
                        "temperature",
                        "--json",
                        .. flags ?? [],
                    ],
                    http,
                    directory.Path,
                    directory.Path,
                    output,
                    TextWriter.Null,
                    new FixedClock(time),
                    cache: cache
                )
            );
            return output.ToString();
        }
        await Run(firstHttp, firstCache, now);
        using var secondHandler = new FakeHttp(
            (r, _) => FakeHttp.Json(OpenMeteoFixtures.ForUri(r.RequestUri!))
        );
        using var secondCache = new ResponseCache(
            directory.Path,
            secondHandler,
            new FixedClock(now.AddMinutes(14))
        );
        using var secondHttp = new HttpClient(secondCache);
        var cached = await Run(secondHttp, secondCache, now.AddMinutes(14));
        Assert.Equal(0, secondHandler.Calls);
        Assert.Equal(
            now,
            JsonDocument
                .Parse(cached)
                .RootElement.GetProperty("meta")
                .GetProperty("retrievedAt")
                .GetDateTimeOffset()
        );
        using var thirdHandler = new FakeHttp(
            (r, _) => FakeHttp.Json(OpenMeteoFixtures.ForUri(r.RequestUri!))
        );
        using var thirdCache = new ResponseCache(
            directory.Path,
            thirdHandler,
            new FixedClock(now.AddMinutes(16))
        );
        using var thirdHttp = new HttpClient(thirdCache);
        await Run(thirdHttp, thirdCache, now.AddMinutes(16));
        Assert.Equal(1, thirdHandler.Calls);
        await Run(thirdHttp, thirdCache, now.AddMinutes(16), ["--refresh"]);
        Assert.Equal(2, thirdHandler.Calls);
        await Run(thirdHttp, thirdCache, now.AddMinutes(16), ["--no-cache"]);
        Assert.Equal(3, thirdHandler.Calls);
    }

    [Fact]
    public async Task StaleFallbackIsExplicitAndVisible()
    {
        using var directory = new TemporaryDirectory();
        var now = DateTimeOffset.Parse("2026-12-13T12:00Z");
        var request = new DMI.Core.OpenMeteoForecastRequest(
            new(55, 12),
            new(2026, 12, 13),
            new(2026, 12, 13),
            DMI.Core.Models.WeatherMetrics.Temperature
        );
        using var originalHandler = new FakeHttp(
            (r, _) => FakeHttp.Json(OpenMeteoFixtures.ForUri(r.RequestUri!))
        );
        using var originalCache = new ResponseCache(
            directory.Path,
            originalHandler,
            new FixedClock(now)
        );
        using var originalHttp = new HttpClient(originalCache);
        await new DMI.Core.OpenMeteoForecastClient(originalHttp).GetForecastAsync(request);
        using var failedHandler = new FakeHttp(
            (_, _) => new(System.Net.HttpStatusCode.ServiceUnavailable)
        );
        using var staleCache = new ResponseCache(
            directory.Path,
            failedHandler,
            new FixedClock(now.AddHours(1))
        );
        using var staleHttp = new HttpClient(staleCache);
        using var stdout = new StringWriter();
        var exit = await CliApplication.RunAsync(
            [
                "forecast",
                "--lat",
                "55",
                "--lon",
                "12",
                "--metrics",
                "temperature",
                "--allow-stale",
                "--json",
            ],
            staleHttp,
            directory.Path,
            directory.Path,
            stdout,
            TextWriter.Null,
            new FixedClock(now.AddHours(1)),
            cache: staleCache
        );
        Assert.Equal(0, exit);
        Assert.Contains("Explicit stale cache fallback", stdout.ToString());
        Assert.True(Assert.Single(staleCache.Uses).Stale);
        Assert.Equal(now, staleCache.Uses[0].RetrievedAt);
        staleCache.Policy = new();
        using var response = await staleHttp.GetAsync(
            DMI.Core.OpenMeteoForecastClient.BuildUri(request)
        );
        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task InvalidPayloadsAreNeverCachedAndSelectionsHaveIndependentKeys()
    {
        using var directory = new TemporaryDirectory();
        var now = DateTimeOffset.Parse("2026-12-13T12:00Z");
        var request = new DMI.Core.OpenMeteoForecastRequest(
            new(55, 12),
            new(2026, 12, 13),
            new(2026, 12, 13),
            DMI.Core.Models.WeatherMetrics.Temperature
        );
        using var handler = new FakeHttp(
            (r, n) =>
                n == 1
                    ? FakeHttp.Json("{\"error\":true}")
                    : FakeHttp.Json(OpenMeteoFixtures.ForUri(r.RequestUri!))
        );
        using var cache = new ResponseCache(directory.Path, handler, new FixedClock(now));
        using var http = new HttpClient(cache);
        var client = new DMI.Core.OpenMeteoForecastClient(http);
        await Assert.ThrowsAsync<DMI.Core.OpenMeteoApiException>(() =>
            client.GetForecastAsync(request)
        );
        Assert.Empty(Directory.GetFiles(directory.Path));
        await client.GetForecastAsync(request);
        await client.GetForecastAsync(request);
        Assert.Equal(2, handler.Calls);
        await client.GetForecastAsync(request with { Coordinate = new(56, 12) });
        await client.GetForecastAsync(
            request with
            {
                Metrics = DMI.Core.Models.WeatherMetrics.Wind,
            }
        );
        await client.GetForecastAsync(request with { Hourly = true });
        await client.GetForecastAsync(request with { To = new(2026, 12, 14) });
        Assert.Equal(6, handler.Calls);
        Assert.Equal(5, Directory.GetFiles(directory.Path).Length);
    }
}
