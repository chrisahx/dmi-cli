using System.Text.Json;
using DMI.Core;
using DMI.Core.Models;
using DMI.Core.Weather;

namespace DMI.Tests.Core;

public class WeatherFieldTests
{
    private static readonly DateOnly Day = new(2025, 1, 4);
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-13T12:00:00Z");

    private static StationCandidate Station(params string[] parameters) =>
        new(
            "06188",
            [
                new(
                    "06188",
                    "fixture",
                    new(55, 12),
                    null,
                    null,
                    null,
                    null,
                    parameters,
                    StationSource.Climate,
                    FakeHttp.Element()
                ),
            ],
            1,
            "fixture"
        );

    private static ClimateValue Value(
        string parameter,
        double? value,
        DateOnly? date = null,
        string id = "",
        string metadata = "{}"
    )
    {
        var start = WeatherDates.Midnight(date ?? Day).AddMilliseconds(1);
        var end = WeatherDates.Midnight((date ?? Day).AddDays(1));
        return new(
            id.Length == 0 ? parameter : id,
            "06188",
            parameter,
            value,
            start,
            end,
            start.ToString("O"),
            end.ToString("O"),
            FakeHttp.Element(metadata)
        );
    }

    private static HistoricalWeatherResult Join(
        WeatherMetrics metrics,
        params ClimateValue[] values
    ) =>
        HistoricalWeatherService.Join(
            Station(WeatherFields.Historical.Select(x => x.Parameter).ToArray()),
            Day,
            Day,
            metrics,
            values,
            Now
        );

    [Theory]
    [InlineData("")]
    [InlineData("all,temperature")]
    [InlineData("temperature,")]
    [InlineData(",wind")]
    [InlineData("rain")]
    [InlineData("3")]
    public void InvalidSelectors(string selection) =>
        Assert.Throws<ArgumentException>(() => WeatherFields.ParseMetrics(selection));

    [Fact]
    public void MetricsDefaultAndDeduplication()
    {
        Assert.Equal(WeatherMetrics.All, WeatherFields.ParseMetrics(null));
        Assert.Equal(WeatherMetrics.All, WeatherFields.ParseMetrics(" all "));
        Assert.Equal(
            WeatherMetrics.Wind | WeatherMetrics.Humidity,
            WeatherFields.ParseMetrics(" wind,humidity,WIND ")
        );
    }

    [Theory]
    [InlineData(0, WeatherFieldStatus.Complete, 0)]
    [InlineData(2.5, WeatherFieldStatus.Complete, 1)]
    [InlineData(-0.1, WeatherFieldStatus.Missing, 0)]
    [InlineData(-2, WeatherFieldStatus.Missing, 0)]
    public void PrecipitationCodesAreNotZero(double value, WeatherFieldStatus status, int positive)
    {
        var result = Join(WeatherMetrics.Precipitation, Value("acc_precip", value));
        var field = result.Days[0].Fields["precipitation_mm"];
        Assert.Equal(status, field.Status);
        Assert.Equal(1, field.Coverage.Reported);
        Assert.Equal(
            positive > 0 ? 2.5
                : value == 0 ? 0
                : (double?)null,
            field.Value
        );
        if (value == -0.1)
            Assert.Contains("Trace", field.Reason);
    }

    [Fact]
    public void MissingUnsupportedAndNotRequestedAreDistinct()
    {
        var result = HistoricalWeatherService.Join(
            Station("acc_precip"),
            Day,
            Day,
            WeatherMetrics.Precipitation | WeatherMetrics.Sunshine,
            [],
            Now
        );
        Assert.Equal(WeatherFieldStatus.Missing, result.Days[0].Fields["precipitation_mm"].Status);
        Assert.Equal(
            WeatherFieldStatus.Unsupported,
            result.Days[0].Fields["sunshine_hours"].Status
        );
        Assert.Equal(WeatherFieldStatus.NotRequested, result.Days[0].Fields["wind_mean_ms"].Status);
        Assert.False(result.Usable);
        Assert.False(result.Complete);
    }

    [Fact]
    public void InvalidityExcludedButUnknownQcKept()
    {
        var excluded = Join(
            WeatherMetrics.Precipitation,
            Value("acc_precip", 3, metadata: "{\"validity\":false,\"qcStatus\":\"unknown\"}")
        );
        Assert.Null(excluded.Days[0].Fields["precipitation_mm"].Value);
        Assert.Single(excluded.Days[0].Records);
        Assert.Equal(1, excluded.Summary["precipitation_mm"].Coverage.Reported);
        var unknown = Join(
            WeatherMetrics.Precipitation,
            Value(
                "acc_precip",
                3,
                metadata: "{\"qcStatus\":\"future-code\",\"noValuesInCalculation\":23}"
            )
        );
        Assert.Equal(3, unknown.Summary["precipitation_mm"].Value);
        Assert.Equal(
            "future-code",
            unknown.Days[0].Records[0].Metadata.GetProperty("qcStatus").GetString()
        );
    }

    [Fact]
    public void ConflictingRevisionsAndIntervalsAreRetained()
    {
        var value = Value("acc_precip", 1);
        var result = Join(
            WeatherMetrics.Precipitation,
            value,
            value with
            {
                Value = 2,
                Metadata = FakeHttp.Element("{\"revision\":2}"),
            }
        );
        Assert.Equal(2, result.Days[0].Records.Count);
        Assert.Null(result.Summary["precipitation_mm"].Value);
        result = Join(
            WeatherMetrics.Precipitation,
            value,
            value with
            {
                To = value.To.AddHours(1),
                SourceTo = value.To.AddHours(1).ToString("O"),
                Metadata = FakeHttp.Element("{\"revision\":3}"),
            }
        );
        Assert.Null(result.Summary["precipitation_mm"].Value);
    }

    [Fact]
    public void DirectionNeverAveragesDegreesAndCalmIsUndefined()
    {
        var result = HistoricalWeatherService.Join(
            Station("mean_wind_dir"),
            Day,
            Day.AddDays(1),
            WeatherMetrics.Wind,
            [Value("mean_wind_dir", 359), Value("mean_wind_dir", 1, Day.AddDays(1), "second")],
            Now
        );
        Assert.Equal(359, result.Days[0].Fields["wind_direction_deg"].Value);
        Assert.Null(result.Summary["wind_direction_deg"].Value);
        Assert.Null(result.Summary["wind_direction_deg"].Lowest);
        Assert.Empty(result.Summary["wind_direction_deg"].LowestDates);
        Assert.Null(
            Join(WeatherMetrics.Wind, Value("mean_wind_dir", 0))
                .Days[0]
                .Fields["wind_direction_deg"]
                .Value
        );
    }

    [Theory]
    [InlineData(2024, 366)]
    [InlineData(2025, 365)]
    public void FullYearSummariesRetainZerosMissingDatesAndTies(int year, int days)
    {
        var from = new DateOnly(year, 1, 1);
        var rows = Enumerable
            .Range(0, days - 1)
            .Select(i => Value("acc_precip", i % 2, from.AddDays(i), i.ToString()))
            .ToArray();
        var result = HistoricalWeatherService.Join(
            Station("acc_precip"),
            from,
            new(year, 12, 31),
            WeatherMetrics.Precipitation,
            rows,
            Now
        );
        var summary = result.Summary["precipitation_mm"];
        Assert.Equal(days, summary.Coverage.Expected);
        Assert.Equal(days - 1, summary.Coverage.Usable);
        Assert.Equal(rows.Sum(x => x.Value), summary.Value);
        Assert.Equal(WeatherFieldStatus.Partial, summary.Status);
        Assert.Equal(rows.Count(x => x.Value == 1), summary.HighestDates.Count);
        Assert.Null(result.Days[^1].Fields["precipitation_mm"].Value);
    }

    [Fact]
    public void GroupWeightsAreEqualDespiteDifferentParameterCounts()
    {
        var result = Join(
            WeatherMetrics.Temperature | WeatherMetrics.Precipitation,
            Value("min_temp", 1),
            Value("max_temp_w_date", 2),
            Value("mean_temp", 1.5)
        );
        Assert.Equal(.5, HistoricalWeatherService.Score(result), 8);
        var unanchored = Join(
            WeatherMetrics.Temperature | WeatherMetrics.Precipitation,
            Value("acc_precip", 1)
        ) with
        {
            TemperatureAnchorRequired = true,
        };
        Assert.True(unanchored.Usable);
        Assert.False(unanchored.AnchorSatisfied);
        Assert.True((unanchored with { TemperatureAnchorRequired = false }).AnchorSatisfied);
    }

    [Fact]
    public void CandidateSearchDoesNotRequireTemperatureOrSparseSunshine()
    {
        var s = Station("acc_precip").Segments[0];
        var candidates = HistoricalWeatherService.Candidates(
            [s with { Id = "b" }, s with { Id = "a" }],
            WeatherMetrics.Precipitation | WeatherMetrics.Sunshine,
            Day,
            Day,
            new(55, 12)
        );
        Assert.Equal(new[] { "a", "b" }, candidates.Select(x => x.Id));
        Assert.Single(
            HistoricalWeatherService.Candidates(
                [s],
                WeatherMetrics.Sunshine,
                Day,
                Day,
                stationId: s.Id
            )
        );
        Assert.Single(
            HistoricalWeatherService.Candidates([s], WeatherMetrics.Sunshine, Day, Day, new(55, 12))
        );
        var closed = s with { ValidTo = WeatherDates.Midnight(Day).AddDays(-1) };
        Assert.Single(
            HistoricalWeatherService.Candidates(
                [closed],
                WeatherMetrics.Precipitation,
                Day,
                Day,
                stationId: closed.Id
            )
        );
        var missing = HistoricalWeatherService.Join(
            new(closed.Id, [closed], null, "explicit"),
            Day,
            Day,
            WeatherMetrics.Precipitation,
            [],
            Now
        );
        Assert.False(missing.Usable);
        Assert.Equal(WeatherFieldStatus.Unsupported, missing.Summary["precipitation_mm"].Status);
    }

    [Fact]
    public async Task ActualClimateFixturesVerifyNonTemperatureQueriesAndMissingHumidity()
    {
        using var handler = new FakeHttp(
            (r, _) =>
            {
                var path = r.RequestUri!.AbsolutePath;
                if (path.Contains("/station/items"))
                    return FakeHttp.Json(FakeHttp.Fixture("weather/climate-station"));
                var query = Uri.UnescapeDataString(r.RequestUri.Query);
                var parameter = query
                    .Split('&')
                    .Single(x => x.StartsWith("parameterId="))
                    .Split('=')[1];
                var name = parameter == "bright_sunshine" ? "sunshine" : parameter;
                var node = System.Text.Json.Nodes.JsonNode.Parse(
                    FakeHttp.Fixture("weather/climate-" + name)
                )!;
                node["links"] = new System.Text.Json.Nodes.JsonArray();
                return FakeHttp.Json(node.ToJsonString());
            }
        );
        using var http = new HttpClient(handler);
        var result = await new HistoricalWeatherService(
            new ClimateClient(http),
            new FixedClock(Now)
        ).GetHistoryAsync(
            Day,
            Day.AddDays(2),
            WeatherMetrics.Precipitation
                | WeatherMetrics.Wind
                | WeatherMetrics.Humidity
                | WeatherMetrics.Sunshine,
            stationId: "06188"
        );
        Assert.Equal(19.6, result.Summary["precipitation_mm"].Value);
        Assert.Equal(11.2, result.Summary["wind_max_10min_ms"].Value);
        Assert.Equal(3, result.Summary["sunshine_hours"].Coverage.Usable);
        Assert.Equal(WeatherFieldStatus.Missing, result.Summary["humidity_min_pct"].Status);
        Assert.Equal(WeatherFieldStatus.Unsupported, result.Summary["humidity_max_pct"].Status);
        Assert.DoesNotContain(handler.Uris, u => u.Query.Contains("max_relative_hum"));
        Assert.DoesNotContain(handler.Uris, u => u.Query.Contains("min_temp"));
        Assert.All(result.Days.SelectMany(x => x.Records), x => Assert.Equal("06188", x.StationId));
    }

    [Theory]
    [InlineData(null, "B")]
    [InlineData("A", "A")]
    public async Task SelectionUsesEqualGroupsAndNeverSplicesFields(
        string? explicitStation,
        string expectedStation
    )
    {
        using var handler = new FakeHttp(
            (r, _) =>
            {
                if (r.RequestUri!.AbsolutePath.Contains("/station/items"))
                    return FakeHttp.Json(
                        """
                        {"features":[
                          {"geometry":{"coordinates":[12,55]},"properties":{"stationId":"A","name":"Two humidity statistics","parameterId":["acc_precip","mean_relative_hum","min_relative_hum"]}},
                          {"geometry":{"coordinates":[12,55]},"properties":{"stationId":"B","name":"One precipitation statistic","parameterId":["acc_precip","mean_relative_hum","min_relative_hum"]}}
                        ]}
                        """
                    );
                var query = Uri.UnescapeDataString(r.RequestUri.Query);
                string Get(string name) =>
                    query
                        .TrimStart('?')
                        .Split('&')
                        .Single(x => x.StartsWith(name + "="))
                        .Split('=')[1];
                var station = Get("stationId");
                var parameter = Get("parameterId");
                var usable =
                    station == "A" ? parameter.Contains("relative_hum") : parameter == "acc_precip";
                return FakeHttp.Json(
                    usable
                        ? JsonSerializer.Serialize(
                            new
                            {
                                features = new[]
                                {
                                    new
                                    {
                                        id = station + parameter,
                                        properties = new
                                        {
                                            stationId = station,
                                            parameterId = parameter,
                                            value = 2,
                                            from = "2025-01-04T00:00:00.001+01:00",
                                            to = "2025-01-05T00:00:00+01:00",
                                        },
                                    },
                                },
                            }
                        )
                        : "{\"features\":[]}"
                );
            }
        );
        using var http = new HttpClient(handler);
        var result = await new HistoricalWeatherService(
            new ClimateClient(http),
            new FixedClock(Now)
        ).GetHistoryAsync(
            Day,
            Day,
            WeatherMetrics.Precipitation | WeatherMetrics.Humidity,
            new(55, 12),
            explicitStation
        );
        Assert.Equal(expectedStation, result.Station.Id);
        Assert.All(result.Days.SelectMany(x => x.Records), x =>
            Assert.Equal(expectedStation, x.StationId)
        );
        Assert.Null(
            result
                .Days[0]
                .Fields[expectedStation == "A" ? "precipitation_mm" : "humidity_mean_pct"]
                .Value
        );
    }

    [Fact]
    public void DocumentedInvalidRegionalWindIsRetainedButExcluded()
    {
        var date = new DateOnly(2023, 1, 4);
        var station = Station("mean_wind_speed");
        station = station with
        {
            Segments =
            [
                station.Segments[0] with
                {
                    Metadata = FakeHttp.Element("{\"country\":\"GRL\"}"),
                },
            ],
        };
        var result = HistoricalWeatherService.Join(
            station,
            date,
            date,
            WeatherMetrics.Wind,
            [Value("mean_wind_speed", 5, date)],
            Now
        );
        Assert.Null(result.Summary["wind_mean_ms"].Value);
        Assert.Single(result.Days[0].Records);
        Assert.Contains("before 2024", result.Summary["wind_mean_ms"].Reason);
    }
}
