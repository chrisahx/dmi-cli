using DMI.Core;
using DMI.Core.Models;
using DMI.Core.Weather;

namespace DMI.Tests.Core;

public class DateTests
{
    [Theory]
    [InlineData(2025, 3, 30, 23)]
    [InlineData(2025, 10, 26, 25)]
    [InlineData(2025, 1, 4, 24)]
    public void ForecastDayUsesLocalMidnightsAndFinalEndpoint(int y, int m, int d, int hours)
    {
        var day = new DateOnly(y, m, d);
        var start = WeatherDates.Midnight(day);
        var samples = Enumerable
            .Range(1, hours)
            .Select(h => new ForecastSample(start.AddHours(h), 2, 1, 3))
            .ToArray();
        var result = ForecastClient.EvaluateDay(day, samples, start.AddDays(-1));
        Assert.True(result.Complete);
        Assert.Equal(hours, result.ReportedIntervals);
        Assert.False(ForecastClient.EvaluateDay(day, samples[..^1], start.AddDays(-1)).Complete);
        Assert.False(
            ForecastClient.EvaluateDay(day, samples.Append(samples[0]), start.AddDays(-1)).Complete
        );
        Assert.False(ForecastClient.EvaluateDay(day, samples, start.AddHours(1)).Complete);
        Assert.False(
            ForecastClient
                .EvaluateDay(day, samples.Select(x => x with { Minimum = null }), start.AddDays(-1))
                .Complete
        );
    }

    [Fact]
    public void LocalDateIsNotUtcDate()
    {
        Assert.Equal(
            new DateOnly(2025, 1, 4),
            WeatherDates.LocalDate(DateTimeOffset.Parse("2025-01-03T23:00:00.001Z"))
        );
        Assert.Equal(
            new DateOnly(2025, 7, 4),
            WeatherDates.LocalDate(DateTimeOffset.Parse("2025-07-03T22:00:00.001Z"))
        );
    }

    [Fact]
    public void RollingCalendarYearAnd365DaysDifferAcrossLeapDay()
    {
        var now = DateTimeOffset.Parse("2024-12-01T12:00:00Z");
        var rolling = WeatherDates.Resolve(now, lastYear: true);
        var days = WeatherDates.Resolve(now, lastDays: 365);
        Assert.Equal(new DateOnly(2023, 12, 1), rolling.From);
        Assert.Equal(366, rolling.To.DayNumber - rolling.From.DayNumber + 1);
        Assert.Equal(365, days.To.DayNumber - days.From.DayNumber + 1);
        Assert.Equal(
            new DateOnly(2023, 2, 28),
            WeatherDates.Resolve(DateTimeOffset.Parse("2024-02-29T12:00:00Z"), lastYear: true).From
        );
    }

    [Fact]
    public void RelativeDatesUseCopenhagenAndSelectorsAreExclusive()
    {
        var now = DateTimeOffset.Parse("2026-01-01T23:01:00Z");
        Assert.Equal(new DateOnly(2026, 1, 1), WeatherDates.Resolve(now, date: "yesterday").From);
        Assert.Throws<ArgumentException>(() => WeatherDates.Resolve(now));
        Assert.Throws<ArgumentException>(() =>
            WeatherDates.Resolve(now, date: "yesterday", year: 2025)
        );
        Assert.Throws<ArgumentException>(() => WeatherDates.Resolve(now, year: 2026));
        Assert.Throws<ArgumentException>(() => WeatherDates.Resolve(now, from: "2025-01-01"));
        Assert.Throws<ArgumentException>(() => WeatherDates.Resolve(now, lastDays: 0));
        Assert.Throws<ArgumentException>(() =>
            WeatherDates.Resolve(now, from: "2025-02-01", to: "2025-01-01")
        );
    }

    [Theory]
    [InlineData(91, 0)]
    [InlineData(0, 181)]
    [InlineData(double.NaN, 0)]
    [InlineData(0, double.PositiveInfinity)]
    public void CoordinatesRejectInvalidValues(double lat, double lon) =>
        Assert.Throws<ArgumentException>(() => new Coordinate(lat, lon));
}
