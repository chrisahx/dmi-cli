using System.Net;
using System.Text.Json.Nodes;
using DMI.Core;
using DMI.Core.Models;
using DMI.Core.Weather;

namespace DMI.Tests.Core;

public class AdditionalContractTests
{
    [Fact]
    public async Task AnnualIntervalsAreChunkedAndOverlapIsDeduplicatedWithoutDroppingRevisions()
    {
        var root = JsonNode.Parse(FakeHttp.Fixture("climate-values"))!;
        root["links"] = new JsonArray();
        using var handler = new FakeHttp(
            (_, n) =>
            {
                var page = root.DeepClone();
                // The same exact record is repeated on every chunk boundary.
                // A distinct revision on chunk two is not silently discarded.
                if (n == 2)
                    page["features"]![0]!["properties"]!["value"] = -99;
                return FakeHttp.Json(page.ToJsonString());
            }
        );
        using var http = new HttpClient(handler);
        var values = new List<ClimateValue>();
        await foreach (
            var value in new ClimateClient(http).GetDailyValuesAsync(
                "06180",
                "min_temp",
                DateTimeOffset.Parse("2025-01-01T00:00:00Z"),
                DateTimeOffset.Parse("2026-01-01T00:00:00Z")
            )
        )
            values.Add(value);
        Assert.Equal(12, handler.Calls);
        Assert.Equal(3, values.Count);
        Assert.Contains(values, x => x.Value == -99);
    }

    [Fact]
    public void FullLeapYearContainsMissingDaysAndIncludesBoundaries()
    {
        var first = new DateOnly(2024, 1, 1);
        var last = new DateOnly(2024, 12, 31);
        var values = new[] { first, last }.Select(day => new ClimateValue(
            day.ToString(),
            "06180",
            "min_temp",
            -1,
            WeatherDates.Midnight(day).AddMilliseconds(1),
            WeatherDates.Midnight(day.AddDays(1)),
            "raw",
            "raw",
            FakeHttp.Element()
        ));
        var result = TemperatureService.Join(
            new("06180", [], null, "test"),
            first,
            last,
            values,
            DateTimeOffset.UtcNow
        );
        Assert.Equal(366, result.Days.Count);
        Assert.Equal(first, result.Days[0].Date);
        Assert.Equal(last, result.Days[^1].Date);
        Assert.Equal(2, result.Summary.MinimumCoverage.Reported);
        Assert.Equal(366, result.Summary.MeanCoverage.Expected);
        Assert.Null(result.Days[59].Minimum);
    }

    [Fact]
    public void ForecastRejectsOffGridOffsetTimesEvenWhenTheirLocalHourIsWhole()
    {
        var day = new DateOnly(2025, 1, 4);
        var midnight = WeatherDates.Midnight(day);
        var samples = Enumerable
            .Range(1, 24)
            .Select(h => new ForecastSample(
                midnight.AddHours(h).AddMinutes(-30).ToOffset(TimeSpan.FromMinutes(30)),
                1,
                0,
                2
            ));
        Assert.False(ForecastClient.EvaluateDay(day, samples, midnight.AddDays(-1)).Complete);
    }

    [Fact]
    public async Task UnsortedRunsAreSelectedByInitializationNotOrdering()
    {
        var instances = JsonNode.Parse(FakeHttp.Fixture("forecast-instances"))!;
        var runs = instances["instances"]!.AsArray();
        var newest = runs[0]!.DeepClone();
        var older = newest.DeepClone();
        older["id"] = "2026-12-12T030000Z";
        runs.Clear();
        runs.Add(older);
        runs.Add(newest);
        using var handler = new FakeHttp(
            (r, _) =>
                FakeHttp.Json(
                    r.RequestUri!.AbsolutePath.EndsWith("/instances") ? instances.ToJsonString()
                    : r.RequestUri.AbsolutePath.EndsWith("/position") ? """{"features":[]}"""
                    : FakeHttp.Fixture("forecast-collection")
                )
        );
        using var http = new HttpClient(handler);
        var result = await new ForecastClient(http).GetTemperatureAsync(
            new(55, 12),
            new(2026, 12, 14)
        );
        Assert.Equal("2026-12-13T030000Z", result.Run.Id);
        Assert.Null(result.GridCoordinate);
        Assert.False(result.Day.Complete);
    }

    [Fact]
    public async Task ExpirationAfterValuesWereRequestedRestartsTheWholePinnedOperation()
    {
        var expired = false;
        using var handler = new FakeHttp(
            (r, _) =>
            {
                var path = r.RequestUri!.AbsolutePath;
                if (path.EndsWith("/instances"))
                    return FakeHttp.Json(FakeHttp.Fixture("forecast-instances"));
                if (path.EndsWith("/position"))
                {
                    if (!expired)
                    {
                        expired = true;
                        return FakeHttp.Json("{}", HttpStatusCode.Gone);
                    }
                    return FakeHttp.Json("""{"features":[]}""");
                }
                return FakeHttp.Json(FakeHttp.Fixture("forecast-collection"));
            }
        );
        using var http = new HttpClient(handler);
        await new ForecastClient(http).GetTemperatureAsync(new(55, 12), new(2026, 12, 14));
        Assert.Equal(6, handler.Calls);
        Assert.Equal(2, handler.Uris.Count(u => u.AbsolutePath.EndsWith("/instances")));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"instances":[{"id":"invalid","extent":{"temporal":{"values":[]}}}]}""")]
    public async Task MalformedDiscoveryIsNotAnEmptyForecast(string json)
    {
        using var handler = new FakeHttp((_, _) => FakeHttp.Json(json));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<DmiApiException>(() =>
            new ForecastClient(http).GetInstancesAsync()
        );
    }
}
