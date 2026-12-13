using System.Net;
using System.Text.Json.Nodes;
using DMI.Core;
using DMI.Core.Models;

namespace DMI.Tests.Core;

public class OpenMeteoTests
{
    [Fact]
    public async Task DailyFixtureHasUnitsNullsAttributionAndNoDmiRun()
    {
        using var handler = new FakeHttp(
            (r, _) =>
            {
                Assert.Equal(
                    "https://api.open-meteo.com/v1/forecast",
                    r.RequestUri!.GetLeftPart(UriPartial.Path)
                );
                var query = Uri.UnescapeDataString(r.RequestUri.Query);
                Assert.Contains("latitude=55.6761&longitude=12.5683", query);
                Assert.Contains("temperature_unit=celsius", query);
                Assert.Contains("wind_speed_unit=ms", query);
                Assert.Contains("precipitation_unit=mm", query);
                Assert.Contains("timezone=Europe/Copenhagen", query);
                Assert.Contains("timeformat=unixtime", query);
                Assert.Contains("hourly=relative_humidity_2m", query);
                Assert.DoesNotContain("apikey", query);
                return FakeHttp.Json(FakeHttp.Fixture("open-meteo/forecast"));
            }
        );
        using var http = new HttpClient(handler);
        var result = await new OpenMeteoForecastClient(http).GetForecastAsync(
            new(new(55.6761, 12.5683), new(2026, 12, 14), new(2026, 12, 14))
        );
        var period = Assert.Single(result.Periods);
        Assert.Null(period.Fields["precipitation_mm"].Value);
        Assert.Equal(WeatherFieldStatus.Missing, period.Fields["precipitation_mm"].Status);
        Assert.Equal(1, period.Fields["sunshine_hours"].Value);
        Assert.Equal(80, period.Fields["humidity_mean_pct"].Value);
        Assert.Contains(
            "Maximum hourly",
            period.Fields["precipitation_probability_max_pct"].Definition.Method
        );
        Assert.Equal("Open-Meteo", result.Provider);
        Assert.Equal("CC BY 4.0", result.License);
        Assert.NotEqual(result.RequestedCoordinate, result.GridCoordinate);
        Assert.False(result.Complete);
        Assert.Single(handler.Uris);
    }

    [Theory]
    [InlineData("2026-03-29", 23)]
    [InlineData("2026-10-25", 25)]
    [InlineData("2026-12-31", 24)]
    public async Task HourlyUsesActualCopenhagenInstants(string date, int count)
    {
        var day = DateOnly.Parse(date);
        using var handler = new FakeHttp(
            (r, _) => FakeHttp.Json(OpenMeteoFixtures.ForUri(r.RequestUri!))
        );
        using var http = new HttpClient(handler);
        var result = await new OpenMeteoForecastClient(http).GetForecastAsync(
            new(new(55, 12), day, day, WeatherMetrics.All, true)
        );
        Assert.Equal(count, result.Periods.Count);
        Assert.True(result.Complete);
        Assert.All(result.Periods, p => Assert.Equal(day, p.Date));
        Assert.Equal(count, result.Periods.Select(p => p.Time).Distinct().Count());
        if (count == 25)
        {
            var repeated = result.Periods.Where(p => p.Time!.Value.Hour == 2).ToArray();
            Assert.Equal(2, repeated.Length);
            Assert.NotEqual(repeated[0].Time!.Value.Offset, repeated[1].Time!.Value.Offset);
        }
        if (count != 24)
            Assert.NotEmpty(result.Warnings);
    }

    [Theory]
    [InlineData("2026-03-29", 23)]
    [InlineData("2026-10-25", 25)]
    public async Task DailyHumidityUsesAvailableLocalHourlySamples(string date, int expected)
    {
        var day = DateOnly.Parse(date);
        using var handler = new FakeHttp(
            (r, _) => FakeHttp.Json(OpenMeteoFixtures.ForUri(r.RequestUri!))
        );
        using var http = new HttpClient(handler);
        var result = await new OpenMeteoForecastClient(http).GetForecastAsync(
            new(new(55, 12), day, day, WeatherMetrics.Humidity)
        );
        var field = Assert.Single(result.Periods).Fields["humidity_mean_pct"];
        Assert.Equal(expected, field.Coverage.Expected);
        Assert.True(field.Coverage.Complete);
    }

    [Theory]
    [InlineData("unit")]
    [InlineData("length")]
    [InlineData("duplicate")]
    [InlineData("nulltime")]
    [InlineData("timezone")]
    [InlineData("fractionalcode")]
    public async Task MalformedPayloadIsProviderErrorAndNotCacheable(string fault)
    {
        using var handler = new FakeHttp(
            (r, _) =>
            {
                var root = JsonNode.Parse(OpenMeteoFixtures.ForUri(r.RequestUri!))!;
                switch (fault)
                {
                    case "unit":
                        root["daily_units"]!["temperature_2m_min"] = "K";
                        break;
                    case "length":
                        root["daily"]!["weather_code"] = new JsonArray();
                        break;
                    case "duplicate":
                        root["daily"]!["time"]![1] = root["daily"]!["time"]![0]!.DeepClone();
                        break;
                    case "nulltime":
                        root["daily"]!["time"]![0] = null;
                        break;
                    case "timezone":
                        root["timezone"] = "UTC";
                        break;
                    case "fractionalcode":
                        root["daily"]!["weather_code"]![0] = 2.5;
                        break;
                }
                var body = root.ToJsonString();
                Assert.False(OpenMeteoForecastClient.IsValidResponse(body, r.RequestUri!));
                return FakeHttp.Json(body);
            }
        );
        using var http = new HttpClient(handler);
        var ex = await Assert.ThrowsAsync<OpenMeteoApiException>(() =>
            new OpenMeteoForecastClient(http).GetForecastAsync(
                new(new(55, 12), new(2026, 12, 13), new(2026, 12, 14), WeatherMetrics.Temperature)
            )
        );
        Assert.Contains("Open-Meteo", ex.Message);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task AbsentDatesAreExplicitNotTruncated()
    {
        using var handler = new FakeHttp(
            (_, _) => FakeHttp.Json(FakeHttp.Fixture("open-meteo/forecast"))
        );
        using var http = new HttpClient(handler);
        var result = await new OpenMeteoForecastClient(http).GetForecastAsync(
            new(new(55, 12), new(2026, 12, 13), new(2026, 12, 17), WeatherMetrics.Temperature)
        );
        Assert.Equal(5, result.Periods.Count);
        Assert.False(result.Complete);
        Assert.Equal("Unavailable", result.Periods[^1].Conditions);
        Assert.All(result.Periods[^1].Fields.Values, f => Assert.Null(f.Value));
    }

    [Fact]
    public async Task RetriesRateLimitsAndPreservesCancellation()
    {
        using var handler = new FakeHttp(
            (r, n) =>
                n == 1
                    ? new(HttpStatusCode.TooManyRequests)
                    {
                        Headers = { RetryAfter = new(TimeSpan.Zero) },
                    }
                    : FakeHttp.Json(OpenMeteoFixtures.ForUri(r.RequestUri!))
        );
        using var http = new HttpClient(handler);
        var client = new OpenMeteoForecastClient(http);
        var request = new OpenMeteoForecastRequest(
            new(55, 12),
            new(2026, 12, 13),
            new(2026, 12, 13),
            WeatherMetrics.Wind
        );
        Assert.True((await client.GetForecastAsync(request)).Complete);
        Assert.Equal(2, handler.Calls);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.GetForecastAsync(request, cancelled.Token)
        );
    }

    [Theory]
    [InlineData(0, "Clear sky")]
    [InlineData(95, "Thunderstorm")]
    [InlineData(123, "Unknown WMO code 123")]
    public void WeatherDescriptions(int code, string description) =>
        Assert.Equal(description, OpenMeteoForecastClient.DescribeWeather(code));
}
