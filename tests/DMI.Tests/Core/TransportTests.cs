using System.Net;
using DMI.Core;
using DMI.Core.Http;
using DMI.Core.Models;

namespace DMI.Tests.Core;

public class TransportTests
{
    [Fact]
    public async Task ShortPagesRelativeNextAndLeadingZeroesArePreserved()
    {
        var fixture = FakeHttp.Fixture("climate-station");
        var first = System.Text.Json.Nodes.JsonNode.Parse(fixture)!;
        first["links"] = System.Text.Json.Nodes.JsonNode.Parse(
            """[{"rel":"next","href":"?offset=1"}]"""
        );
        using var handler = new FakeHttp(
            (r, n) =>
                FakeHttp.Json(n == 1 ? first.ToJsonString() : """{"features":[],"links":[]}""")
        );
        using var http = new HttpClient(handler);
        var stations = new List<Station>();
        await foreach (var station in new ClimateClient(http).GetStationsAsync())
            stations.Add(station);
        Assert.Single(stations);
        Assert.Equal("04202", stations[0].Id);
        Assert.Equal(2, handler.Calls);
        Assert.Contains("offset=1", handler.Uris[1].Query);
    }

    [Theory]
    [InlineData("?limit=1000")]
    [InlineData("https://evil.example/steal")]
    public async Task LoopsAndExternalOriginsAreRejected(string next)
    {
        using var handler = new FakeHttp(
            (_, _) =>
                FakeHttp.Json($$"""{"features":[],"links":[{"rel":"next","href":"{{next}}"}]}""")
        );
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<DmiApiException>(async () =>
        {
            await foreach (var _ in new ClimateClient(http).GetStationsAsync()) { }
        });
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task QueriesEncodeOffsetsAndWktLongitudeFirst()
    {
        using var handler = new FakeHttp((_, _) => FakeHttp.Json("""{"features":[]}"""));
        using var http = new HttpClient(handler);
        await foreach (
            var _ in new ClimateClient(http).GetDailyValuesAsync(
                "06180",
                "min_temp",
                DateTimeOffset.Parse("2025-01-01T00:00:00+01:00"),
                DateTimeOffset.Parse("2025-01-02T00:00:00+01:00")
            )
        ) { }
        Assert.Contains("%2B01%3A00", handler.Uris[0].Query);
        await new ForecastClient(http).GetPointAsync(
            "run",
            new(55, 12),
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            ["temperature-2m"]
        );
        Assert.Contains("POINT%2812%2055%29", handler.Uris[1].Query);
        Assert.Contains("crs=crs84", handler.Uris[1].Query);
    }

    [Fact]
    public async Task RetryAfterIsHonoredAndFailuresAreNotRetriedIndefinitely()
    {
        using var handler = new FakeHttp(
            (_, n) =>
            {
                var response = FakeHttp.Json(
                    n == 1 ? "{}" : """{"features":[]}""",
                    n == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.OK
                );
                response.Headers.RetryAfter = new(System.TimeSpan.Zero);
                return response;
            }
        );
        using var http = new HttpClient(handler);
        await new ObservationClient(http).GetLatestAsync("06180");
        Assert.Equal(2, handler.Calls);
    }

    [Theory]
    [InlineData(400, 1)]
    [InlineData(413, 1)]
    [InlineData(503, 3)]
    [InlineData(429, 3)]
    public async Task StatusAndRetryGuidanceAreTyped(int status, int calls)
    {
        using var handler = new FakeHttp(
            (_, _) =>
            {
                var r = FakeHttp.Json("{}", (HttpStatusCode)status);
                r.Headers.RetryAfter = new(TimeSpan.Zero);
                return r;
            }
        );
        using var http = new HttpClient(handler);
        var ex = await Assert.ThrowsAsync<DmiApiException>(() =>
            new ObservationClient(http, new() { MaxRetries = 2 }).GetLatestAsync("06180")
        );
        Assert.Equal((HttpStatusCode)status, ex.StatusCode);
        Assert.Equal(calls, handler.Calls);
        Assert.NotNull(ex.RequestUri);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"features":null}""")]
    public async Task MalformedIsNotEmpty(string content)
    {
        using var handler = new FakeHttp((_, _) => FakeHttp.Json(content));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<DmiApiException>(async () =>
        {
            await foreach (var _ in new ClimateClient(http).GetStationsAsync()) { }
        });
    }

    [Fact]
    public async Task CancellationInterruptsRetryDelay()
    {
        using var handler = new FakeHttp(
            (_, _) =>
            {
                var r = FakeHttp.Json("{}", HttpStatusCode.TooManyRequests);
                r.Headers.RetryAfter = new(TimeSpan.FromMinutes(2));
                return r;
            }
        );
        using var http = new HttpClient(handler);
        using var cts = new CancellationTokenSource(30);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ObservationClient(http).GetLatestAsync("06180", cancellationToken: cts.Token)
        );
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task RetryBudgetProducesActionableTimeout()
    {
        using var handler = new FakeHttp(
            (_, _) =>
            {
                var r = FakeHttp.Json("{}", HttpStatusCode.ServiceUnavailable);
                r.Headers.RetryAfter = new(TimeSpan.FromSeconds(10));
                return r;
            }
        );
        using var http = new HttpClient(handler);
        var ex = await Assert.ThrowsAsync<DmiApiException>(() =>
            new ObservationClient(
                http,
                new() { RetryBudget = TimeSpan.FromMilliseconds(20) }
            ).GetLatestAsync("06180")
        );
        Assert.True(ex.Retryable);
    }
}
