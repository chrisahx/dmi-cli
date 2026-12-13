using DMI.Core.Models;

namespace DMI.Core.Weather;

public sealed class TemperatureService(ClimateClient climate, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    public static IReadOnlyList<string> ClimateParameters { get; } =
    ["min_temp", "max_temp_w_date", "mean_temp"];

    public async Task<HistoricalWeather> GetHistoryAsync(
        DateOnly from,
        DateOnly to,
        Coordinate? coordinate = null,
        string? stationId = null,
        CancellationToken cancellationToken = default
    )
    {
        if (to < from || to >= WeatherDates.LocalDate(clock.GetUtcNow()))
            throw new ArgumentException("Request an ordered range of completed climate days.");
        var stations = new List<Station>();
        await foreach (var station in climate.GetStationsAsync(cancellationToken))
            stations.Add(station);
        var candidates = StationSelection.Candidates(
            stations,
            ClimateParameters,
            WeatherDates.Midnight(from),
            WeatherDates.Midnight(to.AddDays(1)),
            coordinate,
            stationId,
            stationId == null ? 5 : 1
        );
        if (candidates.Count == 0)
            throw new InvalidOperationException("No station supports these parameters and dates.");
        HistoricalWeather? best = null;
        var evaluated = 0;
        foreach (var candidate in candidates)
        {
            evaluated++;
            var records = new List<ClimateValue>();
            foreach (var parameter in ClimateParameters)
            await foreach (
                var value in climate.GetDailyValuesAsync(
                    candidate.Id,
                    parameter,
                    WeatherDates.Midnight(from).AddDays(-1),
                    WeatherDates.Midnight(to.AddDays(1)).AddDays(1),
                    cancellationToken
                )
            )
                if (
                    value.StationId == candidate.Id
                    && value.Parameter == parameter
                    && WeatherDates.LocalDate(value.From) >= from
                    && WeatherDates.LocalDate(value.From) <= to
                )
                    records.Add(value);
            var result = Join(candidate, from, to, records, clock.GetUtcNow());
            if (best == null || Score(result) > Score(best))
                best = result;
            if (result.Summary.Complete || stationId != null)
                break;
        }
        return best! with
        {
            Station = best!.Station with
            {
                Reason =
                    stationId != null
                        ? best.Station.Reason
                        : $"Highest returned metric coverage among {evaluated} nearby capable candidates evaluated (nearest breaks ties); no station splicing.",
            },
        };
    }

    private static int Score(HistoricalWeather value) =>
        value.Summary.MinimumCoverage.Reported
        + value.Summary.MaximumCoverage.Reported
        + value.Summary.MeanCoverage.Reported;

    public static HistoricalWeather Join(
        StationCandidate station,
        DateOnly from,
        DateOnly to,
        IEnumerable<ClimateValue> values,
        DateTimeOffset retrievedAt
    )
    {
        var records = values
            .DistinctBy(v => v.Id + "|" + v.Metadata.GetRawText())
            .Where(v => v.StationId == station.Id)
            .GroupBy(v => WeatherDates.LocalDate(v.From))
            .ToDictionary(g => g.Key, g => g.ToArray());
        var days = new List<DailyTemperature>();
        var warnings = new HashSet<string>();
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            var rows = records.GetValueOrDefault(date) ?? [];
            double? Metric(string parameter)
            {
                var matching = rows.Where(r => r.Parameter == parameter).ToArray();
                var distinct = matching.Select(r => r.Value).Distinct().ToArray();
                if (distinct.Length > 1)
                {
                    warnings.Add(
                        "Conflicting climate revisions retained; affected daily metrics are missing."
                    );
                    return null;
                }
                return distinct.SingleOrDefault();
            }
            days.Add(
                new(
                    date,
                    station.Id,
                    Metric("min_temp"),
                    Metric("max_temp_w_date"),
                    Metric("mean_temp"),
                    rows,
                    station
                        .Segments.Where(s =>
                            s.Supports(
                                [],
                                WeatherDates.Midnight(date),
                                WeatherDates.Midnight(date.AddDays(1)).AddTicks(-1)
                            )
                        )
                        .ToArray()
                )
            );
        }
        var summary = Summarize(days);
        if (!summary.Complete)
            warnings.Add(
                "Partial climate coverage; missing values are not zero. Consider an alternative station."
            );
        return new(station, from, to, days, summary, retrievedAt, warnings.ToArray());
    }

    public static TemperatureSummary Summarize(IReadOnlyList<DailyTemperature> days)
    {
        var low = days.Min(d => d.Minimum);
        var high = days.Max(d => d.Maximum);
        return new(
            low,
            days.Where(d => low != null && d.Minimum == low).Select(d => d.Date).ToArray(),
            high,
            days.Where(d => high != null && d.Maximum == high).Select(d => d.Date).ToArray(),
            days.Average(d => d.Mean),
            new(days.Count, days.Count(d => d.Minimum != null)),
            new(days.Count, days.Count(d => d.Maximum != null)),
            new(days.Count, days.Count(d => d.Mean != null))
        );
    }

    public static ObservedWeather AggregateObservations(
        string stationId,
        DateTimeOffset from,
        DateTimeOffset to,
        IEnumerable<Observation> observations,
        DateTimeOffset retrievedAt
    )
    {
        var samples = observations
            .Where(x => x.StationId == stationId && x.Observed >= from && x.Observed <= to)
            .OrderBy(x => x.Observed)
            .ToArray();
        return new(
            stationId,
            from,
            to,
            samples,
            samples.Select(x => x.Value).DefaultIfEmpty().Min(),
            samples.Select(x => x.Value).DefaultIfEmpty().Max(),
            samples.FirstOrDefault()?.Observed,
            samples.LastOrDefault()?.Observed,
            retrievedAt,
            [
                "Sampled observed extrema, not official climate extrema. Sampling completeness is unknown.",
            ]
        );
    }
}
