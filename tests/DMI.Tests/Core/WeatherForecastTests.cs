using System.Net;
using System.Text.Json.Nodes;
using DMI.Core;
using DMI.Core.Models;
using DMI.Core.Weather;

namespace DMI.Tests.Core;

public class WeatherForecastTests
{
    private static ForecastWeather Source(DateOnly day, bool duplicate = false, bool calm = false)
    {
        var start = WeatherDates.Midnight(day);
        var end = WeatherDates.Midnight(day.AddDays(1));
        var count = (int)(end - start).TotalHours;
        var samples = Enumerable
            .Range(0, count + 1)
            .Select(i => new ForecastSample(
                start.AddHours(i),
                1,
                0,
                2,
                start.AddHours(i).ToString("O"),
                FakeHttp.Element(
                    $"{{\"wind-speed-10m\":{(calm ? 0 : i)},\"wind-dir-10m\":{(i % 2 == 0 ? 359 : 1)},\"relative-humidity-2m\":{50 + i}}}"
                )
            ))
            .ToList();
        if (duplicate)
            samples.Add(samples[0]);
        return new(
            new(
                "run",
                start.AddHours(-2),
                end,
                samples.Select(x => x.Time).ToArray(),
                FakeHttp.Element()
            ),
            new(55, 12),
            new(55, 12),
            samples,
            ForecastClient.EvaluateDay(day, samples, start.AddHours(-2)),
            start,
            []
        );
    }

    [Theory]
    [InlineData("2025-03-30", 23)]
    [InlineData("2025-10-26", 25)]
    [InlineData("2025-01-04", 24)]
    public void SampleCoverageIsDstAwareAndExcludesFinalMidnight(string date, int hours)
    {
        var day = DateOnly.Parse(date);
        var result = ForecastClient.AggregateWeather(
            Source(day),
            day,
            WeatherMetrics.Temperature | WeatherMetrics.Humidity
        );
        Assert.Equal(hours, result.Daily["humidity_mean_pct"].Coverage.Expected);
        Assert.Equal(hours, result.Daily["humidity_mean_pct"].Coverage.Usable);
        Assert.Equal(50 + (hours - 1) / 2.0, result.Daily["humidity_mean_pct"].Value);
        Assert.Equal(50 + hours - 1, result.Daily["humidity_sampled_max_pct"].Value);
        Assert.Equal(hours, result.Daily["temperature_min_c"].Coverage.Usable);
        Assert.True(result.Complete);
        Assert.Contains(
            "not continuous",
            result.Daily["humidity_sampled_max_pct"].Definition.Method
        );
    }

    [Fact]
    public void DuplicateSamplesAndCalmDirectionDoNotClaimComplete()
    {
        var day = new DateOnly(2025, 1, 4);
        var result = ForecastClient.AggregateWeather(
            Source(day, duplicate: true),
            day,
            WeatherMetrics.Humidity
        );
        Assert.Equal(WeatherFieldStatus.Partial, result.Daily["humidity_mean_pct"].Status);
        Assert.Equal(23, result.Daily["humidity_mean_pct"].Coverage.Usable);
        result = ForecastClient.AggregateWeather(Source(day, calm: true), day, WeatherMetrics.Wind);
        Assert.Null(result.Daily["wind_direction_deg"].Value);
        Assert.All(result.Samples, x => Assert.Null(x.Fields["wind_direction_deg"].Value));
        Assert.Equal(0, result.Daily["wind_mean_ms"].Value);
    }

    [Fact]
    public void UnverifiedFieldsRemainUnsupportedAndNeverBecomeZeros()
    {
        var day = new DateOnly(2025, 1, 4);
        var result = ForecastClient.AggregateWeather(Source(day), day, WeatherMetrics.All);
        foreach (var name in new[] { "precipitation_mm", "wind_gust_ms", "sunshine_hours" })
        {
            Assert.Equal(WeatherFieldStatus.Unsupported, result.Daily[name].Status);
            Assert.Null(result.Daily[name].Value);
            Assert.Equal(24, result.Daily[name].Coverage.Expected);
            Assert.NotNull(result.Daily[name].Reason);
        }
        Assert.False(result.Complete);
        Assert.True(result.Usable);
        Assert.DoesNotContain(ForecastClient.ForecastFields, x =>
            x.Parameter.Contains("radiation")
        );
    }

    [Fact]
    public async Task ActualForecastFixtureValidatesMetadataAndPinnedPointWithoutTemperature()
    {
        using var handler = new FakeHttp(
            (r, _) =>
            {
                var path = r.RequestUri!.AbsolutePath;
                if (path.EndsWith("/instances"))
                    return FakeHttp.Json(FakeHttp.Fixture("forecast-instances"));
                if (!path.EndsWith("/position"))
                    return FakeHttp.Json(FakeHttp.Fixture("weather/forecast-instance"));
                var root = JsonNode.Parse(FakeHttp.Fixture("weather/forecast-weather"))!;
                var start = WeatherDates.Midnight(new(2026, 12, 14));
                var end = WeatherDates.Midnight(new(2026, 12, 15));
                root["features"] = new JsonArray(
                    root["features"]!
                        .AsArray()
                        .Where(x =>
                            DateTimeOffset.Parse(x!["properties"]!["step"]!.GetValue<string>())
                                >= start
                            && DateTimeOffset.Parse(x!["properties"]!["step"]!.GetValue<string>())
                                <= end
                        )
                        .Select(x => x!.DeepClone())
                        .ToArray()
                );
                return FakeHttp.Json(root.ToJsonString());
            }
        );
        using var http = new HttpClient(handler);
        var result = await new ForecastClient(http).GetWeatherAsync(
            new(55.6761, 12.5683),
            new(2026, 12, 14),
            WeatherMetrics.Humidity | WeatherMetrics.Wind
        );
        Assert.Equal(24, result.Daily["humidity_mean_pct"].Coverage.Usable);
        Assert.True(result.Daily["humidity_mean_pct"].Coverage.Complete);
        Assert.Null(result.Daily["wind_direction_deg"].Value);
        Assert.Equal(new Coordinate(55.68035305486726, 12.562736751058935), result.GridCoordinate);
        var query = Uri.UnescapeDataString(
            handler.Uris.Single(x => x.AbsolutePath.EndsWith("/position")).Query
        );
        Assert.DoesNotContain("temperature-2m", query);
        Assert.DoesNotContain("total-precipitation", query);
        Assert.DoesNotContain("gust-wind-speed", query);
        Assert.Contains("wind-speed-10m,wind-dir-10m,relative-humidity-2m", query);
    }

    [Fact]
    public async Task FractionMetadataIsRejectedNotSilentlyConverted()
    {
        using var handler = new FakeHttp(
            (r, _) =>
            {
                if (r.RequestUri!.AbsolutePath.EndsWith("/instances"))
                    return FakeHttp.Json(FakeHttp.Fixture("forecast-instances"));
                var node = JsonNode.Parse(FakeHttp.Fixture("weather/forecast-instance"))!;
                node["parameter_names"]!["relative-humidity-2m"]!["unit"]!["symbol"]!["value"] =
                    "0-1";
                return FakeHttp.Json(node.ToJsonString());
            }
        );
        using var http = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<DmiApiException>(() =>
            new ForecastClient(http).GetWeatherAsync(
                new(55, 12),
                new(2026, 12, 14),
                WeatherMetrics.Humidity
            )
        );
        Assert.Contains("0-100", error.Message);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task ExpiredExpandedRunRestartsAllSelectedParameters()
    {
        var points = 0;
        using var handler = new FakeHttp(
            (r, _) =>
            {
                var path = r.RequestUri!.AbsolutePath;
                if (path.EndsWith("/instances"))
                    return FakeHttp.Json(FakeHttp.Fixture("forecast-instances"));
                if (!path.EndsWith("/position"))
                    return FakeHttp.Json(FakeHttp.Fixture("weather/forecast-instance"));
                if (++points == 1)
                    return FakeHttp.Json("{}", HttpStatusCode.Gone);
                return FakeHttp.Json("{\"features\":[]}");
            }
        );
        using var http = new HttpClient(handler);
        var result = await new ForecastClient(http).GetWeatherAsync(
            new(55, 12),
            new(2026, 12, 14),
            WeatherMetrics.Wind | WeatherMetrics.Humidity
        );
        var queries = handler.Uris.Where(x => x.AbsolutePath.EndsWith("/position")).ToArray();
        Assert.Equal(2, queries.Length);
        Assert.Equal(queries[0].Query, queries[1].Query);
        Assert.Equal(2, handler.Uris.Count(x => x.AbsolutePath.EndsWith("/instances")));
        Assert.False(result.Usable);
    }

    [Fact]
    public async Task UnsupportedOnlyRequestDoesNotQueryEmptyParameterSet()
    {
        using var handler = new FakeHttp(
            (r, _) =>
                FakeHttp.Json(
                    FakeHttp.Fixture(
                        r.RequestUri!.AbsolutePath.EndsWith("/instances")
                            ? "forecast-instances"
                            : "weather/forecast-instance"
                    )
                )
        );
        using var http = new HttpClient(handler);
        var result = await new ForecastClient(http).GetWeatherAsync(
            new(55, 12),
            new(2026, 12, 14),
            WeatherMetrics.Sunshine | WeatherMetrics.Precipitation
        );
        Assert.Equal(2, handler.Calls);
        Assert.False(result.Usable);
        Assert.Equal(WeatherFieldStatus.Unsupported, result.Daily["sunshine_hours"].Status);
    }
}
