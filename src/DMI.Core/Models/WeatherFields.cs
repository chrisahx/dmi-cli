using System.Text.Json.Serialization;

namespace DMI.Core.Models;

[Flags]
public enum WeatherMetrics
{
    Temperature = 1,
    Precipitation = 2,
    Wind = 4,
    Humidity = 8,
    Sunshine = 16,
    All = Temperature | Precipitation | Wind | Humidity | Sunshine,
}

[JsonConverter(typeof(JsonStringEnumConverter<WeatherFieldStatus>))]
public enum WeatherFieldStatus
{
    NotRequested,
    Unsupported,
    Missing,
    Partial,
    Complete,
}

public sealed record WeatherFieldDefinition(
    string Name,
    WeatherMetrics Metric,
    string Parameter,
    string Unit,
    string Method,
    string SummaryMethod,
    double? HeightMetres = null,
    string? UnavailableReason = null
);

public sealed record WeatherCoverage(int Expected, int Reported, int Usable)
{
    public bool Complete => Expected > 0 && Usable == Expected;
}

public sealed record WeatherField(
    WeatherFieldDefinition Definition,
    double? Value,
    WeatherFieldStatus Status,
    WeatherCoverage Coverage,
    string? Reason = null
);

public sealed record WeatherFieldSummary(
    WeatherFieldDefinition Definition,
    double? Value,
    double? Lowest,
    IReadOnlyList<DateOnly> LowestDates,
    double? Highest,
    IReadOnlyList<DateOnly> HighestDates,
    WeatherFieldStatus Status,
    WeatherCoverage Coverage,
    string? Reason
);

public sealed record DailyWeather(
    DateOnly Date,
    string StationId,
    IReadOnlyDictionary<string, WeatherField> Fields,
    IReadOnlyList<ClimateValue> Records,
    IReadOnlyList<Station> StationSegments
);

public sealed record HistoricalWeatherResult(
    StationCandidate Station,
    DateOnly From,
    DateOnly To,
    WeatherMetrics Metrics,
    IReadOnlyList<DailyWeather> Days,
    IReadOnlyDictionary<string, WeatherFieldSummary> Summary,
    DateTimeOffset RetrievedAt,
    IReadOnlyList<string> Warnings
)
{
    public bool Complete =>
        Summary.Values.All(x =>
            x.Status is WeatherFieldStatus.NotRequested or WeatherFieldStatus.Complete
        );
    public bool Usable => Summary.Values.Any(x => x.Coverage.Usable > 0);
    public bool TemperatureAnchorRequired { get; init; }
    public bool AnchorSatisfied =>
        !TemperatureAnchorRequired
        || Summary.Values.Any(x =>
            x.Definition.Metric == WeatherMetrics.Temperature && x.Coverage.Usable > 0
        );
    public double SelectionScore => Weather.HistoricalWeatherService.Score(this);
}

public sealed record WeatherForecastSample(
    ForecastSample Source,
    IReadOnlyDictionary<string, WeatherField> Fields
);

public sealed record ForecastWeatherResult(
    ForecastRun Run,
    Coordinate RequestedCoordinate,
    Coordinate? GridCoordinate,
    DateOnly Date,
    WeatherMetrics Metrics,
    IReadOnlyList<WeatherForecastSample> Samples,
    IReadOnlyDictionary<string, WeatherField> Daily,
    DateTimeOffset RetrievedAt,
    IReadOnlyList<string> Warnings
)
{
    public bool Complete =>
        Daily.Values.All(x =>
            x.Status is WeatherFieldStatus.NotRequested or WeatherFieldStatus.Complete
        );
    public bool Usable => Daily.Values.Any(x => x.Coverage.Usable > 0);
}
