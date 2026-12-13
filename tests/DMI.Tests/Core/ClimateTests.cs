using DMI.Core;
using DMI.Core.Models;
using DMI.Core.Weather;

namespace DMI.Tests.Core;

public class ClimateTests
{
    private static readonly DateOnly Day = new(2025, 1, 4);

    private static Station Station(string id, DateTimeOffset? end = null) =>
        new(
            id,
            "Test",
            new(55, 12),
            null,
            end,
            null,
            end,
            ["min_temp", "max_temp_w_date", "mean_temp"],
            StationSource.Climate,
            FakeHttp.Element()
        );

    private static ClimateValue Value(
        string id,
        string parameter,
        double? value,
        string date = "2025-01-04T00:00:00.001+01:00"
    ) =>
        new(
            id,
            "06180",
            parameter,
            value,
            DateTimeOffset.Parse(date),
            DateTimeOffset.Parse(date).AddDays(1),
            date,
            date,
            FakeHttp.Element("""{"qcStatus":"manual","noValuesInCalculation":24}""")
        );

    [Fact]
    public void MissingDaysFieldsAndConflictingRevisionsAreExplicit()
    {
        var candidate = new StationCandidate("06180", [Station("06180")], 1, "test");
        var low = Value("low", "min_temp", -4);
        var result = TemperatureService.Join(
            candidate,
            Day,
            Day.AddDays(1),
            [low, low, Value("max", "max_temp_w_date", 3), Value("mean", "mean_temp", 1)],
            DateTimeOffset.UtcNow
        );
        Assert.Equal(2, result.Days.Count);
        Assert.Null(result.Days[1].Minimum);
        Assert.Equal(1, result.Summary.MinimumCoverage.Reported);
        Assert.Equal(2, result.Summary.MinimumCoverage.Expected);
        Assert.Equal(1, result.Summary.AverageOfAvailableDailyMeans);
        Assert.False(result.Summary.Complete);
        Assert.Equal(3, result.Days[0].Records.Count);
        var conflict = TemperatureService.Join(
            candidate,
            Day,
            Day,
            [low, Value("revision", "min_temp", -3)],
            DateTimeOffset.UtcNow
        );
        Assert.Null(conflict.Days[0].Minimum);
        Assert.Equal(2, conflict.Days[0].Records.Count);
        Assert.NotEmpty(conflict.Warnings);
    }

    [Fact]
    public void TiedExtremesAndNoInventedMean()
    {
        var result = TemperatureService.Join(
            new("06180", [], null, "test"),
            Day,
            Day.AddDays(1),
            [
                Value("low", "min_temp", -2),
                Value("low2", "min_temp", -2, "2025-01-05T00:00:00.001+01:00"),
                Value("max", "max_temp_w_date", 10),
            ],
            DateTimeOffset.UtcNow
        );
        Assert.Equal(2, result.Summary.LowestDates.Count);
        Assert.Null(result.Summary.AverageOfAvailableDailyMeans);
    }

    [Fact]
    public void HistoricalClosedStationsAndMetadataSegmentsAreIncludedDeterministically()
    {
        var end = DateTimeOffset.Parse("2025-02-01T00:00:00Z");
        var candidates = StationSelection.Candidates(
            [
                Station("06180", end),
                Station("06180") with
                {
                    ValidFrom = end,
                },
                Station("06181", end),
            ],
            ["min_temp"],
            WeatherDates.Midnight(Day),
            WeatherDates.Midnight(Day.AddDays(1)),
            new(55, 12)
        );
        Assert.Equal("06180", candidates[0].Id);
        Assert.Single(candidates[0].Segments);
        Assert.Empty(
            StationSelection.Candidates(
                [Station("06180") with { Parameters = ["temp_dry"] }],
                ["min_temp"],
                WeatherDates.Midnight(Day),
                WeatherDates.Midnight(Day.AddDays(1)),
                new(55, 12)
            )
        );
    }

    [Fact]
    public async Task RealClimateFixturePreservesRawTimestampAndQc()
    {
        var root = System.Text.Json.Nodes.JsonNode.Parse(FakeHttp.Fixture("climate-values"))!;
        root["links"] = new System.Text.Json.Nodes.JsonArray();
        using var handler = new FakeHttp((_, _) => FakeHttp.Json(root.ToJsonString()));
        using var http = new HttpClient(handler);
        var values = new List<ClimateValue>();
        await foreach (
            var value in new ClimateClient(http).GetDailyValuesAsync(
                "06180",
                "min_temp",
                WeatherDates.Midnight(Day),
                WeatherDates.Midnight(Day.AddDays(3))
            )
        )
            values.Add(value);
        Assert.Equal(2, values.Count);
        Assert.Contains(".001000+01:00", values[0].SourceFrom);
        Assert.Equal("manual", values[0].Metadata.GetProperty("qcStatus").GetString());
        Assert.Equal("06180", values[0].StationId);
    }

    [Fact]
    public void SampledObservationExtremaAreNotClimateDays()
    {
        var now = DateTimeOffset.Parse("2025-03-30T12:00:00Z");
        var observation = new Observation(
            "a",
            "06180",
            "temp_dry",
            2,
            now.AddHours(-2),
            "raw",
            FakeHttp.Element()
        );
        var result = TemperatureService.AggregateObservations(
            "06180",
            now.AddHours(-24),
            now,
            [observation],
            now
        );
        Assert.Single(result.Samples);
        Assert.Equal(2, result.SampledMinimum);
        Assert.Contains("Sampling completeness", result.Warnings[0]);
    }
}
