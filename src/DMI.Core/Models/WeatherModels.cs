using System.Text.Json;

namespace DMI.Core.Models;

public sealed record Coordinate
{
    public double Latitude { get; }
    public double Longitude { get; }

    public Coordinate(double latitude, double longitude)
    {
        if (
            !double.IsFinite(latitude)
            || !double.IsFinite(longitude)
            || latitude is < -90 or > 90
            || longitude is < -180 or > 180
        )
            throw new ArgumentException(
                "Coordinates must be finite: latitude -90..90, longitude -180..180."
            );
        Latitude = latitude;
        Longitude = longitude;
    }

    public double DistanceKm(Coordinate other)
    {
        const double r = Math.PI / 180;
        var a =
            Math.Pow(Math.Sin((other.Latitude - Latitude) * r / 2), 2)
            + Math.Cos(Latitude * r)
                * Math.Cos(other.Latitude * r)
                * Math.Pow(Math.Sin((other.Longitude - Longitude) * r / 2), 2);
        return 6371 * 2 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }
}

public enum StationSource
{
    Climate,
    Observations,
}

public sealed record Station(
    string Id,
    string Name,
    Coordinate Coordinate,
    DateTimeOffset? ValidFrom,
    DateTimeOffset? ValidTo,
    DateTimeOffset? OperationFrom,
    DateTimeOffset? OperationTo,
    IReadOnlyList<string> Parameters,
    StationSource Source,
    JsonElement Metadata
)
{
    public bool Supports(IEnumerable<string> parameters, DateTimeOffset from, DateTimeOffset to) =>
        parameters.All(Parameters.Contains)
        && (ValidFrom is null || ValidFrom <= to)
        && (ValidTo is null || ValidTo > from)
        && (OperationFrom is null || OperationFrom <= to)
        && (OperationTo is null || OperationTo > from);
}

public sealed record StationCandidate(
    string Id,
    IReadOnlyList<Station> Segments,
    double? DistanceKm,
    string Reason
);

public sealed record ClimateValue(
    string Id,
    string StationId,
    string Parameter,
    double? Value,
    DateTimeOffset From,
    DateTimeOffset To,
    string SourceFrom,
    string SourceTo,
    JsonElement Metadata
);

public sealed record Observation(
    string Id,
    string StationId,
    string Parameter,
    double? Value,
    DateTimeOffset Observed,
    string SourceObserved,
    JsonElement Metadata
);

public sealed record DailyTemperature(
    DateOnly Date,
    string StationId,
    double? Minimum,
    double? Maximum,
    double? Mean,
    IReadOnlyList<ClimateValue> Records,
    IReadOnlyList<Station> StationSegments
);

public sealed record MetricCoverage(int Expected, int Reported)
{
    public bool Complete => Expected == Reported;
}

public sealed record TemperatureSummary(
    double? Lowest,
    IReadOnlyList<DateOnly> LowestDates,
    double? Highest,
    IReadOnlyList<DateOnly> HighestDates,
    double? AverageOfAvailableDailyMeans,
    MetricCoverage MinimumCoverage,
    MetricCoverage MaximumCoverage,
    MetricCoverage MeanCoverage
)
{
    public bool Complete =>
        MinimumCoverage.Complete && MaximumCoverage.Complete && MeanCoverage.Complete;
}

public sealed record HistoricalWeather(
    StationCandidate Station,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<DailyTemperature> Days,
    TemperatureSummary Summary,
    DateTimeOffset RetrievedAt,
    IReadOnlyList<string> Warnings
);

public sealed record ObservedWeather(
    string StationId,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<Observation> Samples,
    double? SampledMinimum,
    double? SampledMaximum,
    DateTimeOffset? FirstTimestamp,
    DateTimeOffset? LastTimestamp,
    DateTimeOffset RetrievedAt,
    IReadOnlyList<string> Warnings
);

public sealed record ForecastRun(
    string Id,
    DateTimeOffset Initialization,
    DateTimeOffset End,
    IReadOnlyList<DateTimeOffset> Times,
    JsonElement Metadata
);

public sealed record ForecastSample(
    DateTimeOffset Time,
    double? Temperature,
    double? Minimum,
    double? Maximum,
    string? SourceTime = null,
    JsonElement? SourceMetadata = null
);

public sealed record ForecastDay(
    DateOnly Date,
    double? Minimum,
    double? Maximum,
    int ExpectedIntervals,
    int ReportedIntervals,
    bool Complete,
    string Method
);

public sealed record ForecastWeather(
    ForecastRun Run,
    Coordinate RequestedCoordinate,
    Coordinate? GridCoordinate,
    IReadOnlyList<ForecastSample> Samples,
    ForecastDay Day,
    DateTimeOffset RetrievedAt,
    IReadOnlyList<string> Warnings
);

public static class Attribution
{
    public const string Source = "DMI Open Data";
    public const string SourceUrl = "https://opendataapi.dmi.dk";
    public const string License = "https://creativecommons.org/licenses/by/4.0/";
}
