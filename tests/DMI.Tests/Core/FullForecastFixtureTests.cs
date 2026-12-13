using DMI.Core;

namespace DMI.Tests.Core;

public class FullForecastFixtureTests
{
    [Fact]
    public async Task ActualFullDayFixtureIncludesTheFinalMidnightAndMatchesRawKelvinExtremes()
    {
        using var handler = new FakeHttp(
            (r, _) =>
                FakeHttp.Json(
                    r.RequestUri!.AbsolutePath.EndsWith("/instances")
                        ? FakeHttp.Fixture("forecast-instances")
                    : r.RequestUri.AbsolutePath.EndsWith("/position")
                        ? FakeHttp.Fixture("forecast-day")
                    : FakeHttp.Fixture("forecast-collection")
                )
        );
        using var http = new HttpClient(handler);
        var result = await new ForecastClient(http).GetTemperatureAsync(
            new(55.6761, 12.5683),
            new(2026, 12, 14)
        );
        Assert.True(result.Day.Complete);
        Assert.Equal(24, result.Day.ReportedIntervals);
        Assert.Equal(-1.81953, result.Day.Minimum!.Value, 5);
        Assert.Equal(2.57177, result.Day.Maximum!.Value, 5);
        Assert.Equal(DateTimeOffset.Parse("2026-12-14T23:00:00Z"), result.Samples[^1].Time);
        Assert.NotNull(result.Samples[^1].SourceMetadata);
        Assert.NotNull(result.Samples[^1].SourceTime);
    }
}
