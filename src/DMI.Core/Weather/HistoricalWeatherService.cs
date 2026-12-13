using System.Text.Json;
using DMI.Core.Models;

namespace DMI.Core.Weather;

public sealed class HistoricalWeatherService(
    ClimateClient climate,
    TimeProvider? timeProvider = null
)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    public async Task<HistoricalWeatherResult> GetHistoryAsync(
        DateOnly from,
        DateOnly to,
        WeatherMetrics metrics = WeatherMetrics.All,
        Coordinate? coordinate = null,
        string? stationId = null,
        CancellationToken cancellationToken = default
    )
    {
        WeatherFields.Validate(metrics);
        if (to < from || to >= WeatherDates.LocalDate(clock.GetUtcNow()))
            throw new ArgumentException("Request an ordered range of completed climate days.");
        var stations = new List<Station>();
        await foreach (var station in climate.GetStationsAsync(cancellationToken))
            stations.Add(station);
        var candidates = Candidates(
            stations,
            metrics,
            from,
            to,
            coordinate,
            stationId,
            stationId is null ? 5 : 1
        );
        if (candidates.Count == 0)
            throw new InvalidOperationException(
                "No matching station metadata. Inspect stations for the requested metrics and dates."
            );
        HistoricalWeatherResult? best = null;
        double bestScore = -1;
        foreach (var candidate in candidates)
        {
            var parameters = WeatherFields
                .Historical.Where(x =>
                    metrics.HasFlag(x.Metric)
                    && x.UnavailableReason is null
                    && candidate.Segments.Any(s =>
                        s.Supports(
                            [x.Parameter],
                            WeatherDates.Midnight(from),
                            WeatherDates.Midnight(to.AddDays(1)).AddTicks(-1)
                        )
                    )
                )
                .Select(x => x.Parameter);
            var records = await climate.GetDailyRecordsAsync(
                candidate.Id,
                parameters,
                from,
                to,
                cancellationToken
            );
            var result = Join(candidate, from, to, metrics, records, clock.GetUtcNow());
            // Temperature is an anchor only when requested. An explicit station is never replaced.
            var anchored =
                !metrics.HasFlag(WeatherMetrics.Temperature)
                || result.Summary.Values.Any(x =>
                    x.Definition.Metric == WeatherMetrics.Temperature && x.Coverage.Usable > 0
                );
            var score = Score(result) + (anchored ? 2 : 0);
            if (score > bestScore)
            {
                best = result;
                bestScore = score;
            }
        }
        var selected = best! with
        {
            TemperatureAnchorRequired =
                stationId is null && metrics.HasFlag(WeatherMetrics.Temperature),
        };
        if (!selected.AnchorSatisfied)
            selected = selected with
            {
                Warnings = selected
                    .Warnings.Append(
                        "No usable temperature anchor in the bounded candidate set; inspect stations, specify a station explicitly, or exclude temperature."
                    )
                    .ToArray(),
            };
        return selected with
        {
            Station = selected.Station with
            {
                Reason = stationId is not null
                    ? "Explicit station; returned gaps retained; no replacement or field splicing."
                    : $"Temperature anchor when requested; highest equal-group normalized usable coverage among {candidates.Count} nearby candidates; distance then ordinal station ID break ties; no splicing. Score {Score(selected):F4}.",
            },
        };
    }

    public static double Score(HistoricalWeatherResult result) =>
        result
            .Summary.Values.GroupBy(x => x.Definition.Metric)
            .Where(g => result.Metrics.HasFlag(g.Key))
            .Select(g =>
                g.Average(x =>
                    x.Coverage.Expected == 0 ? 0 : (double)x.Coverage.Usable / x.Coverage.Expected
                )
            )
            .DefaultIfEmpty()
            .Average();

    public static IReadOnlyList<StationCandidate> Candidates(
        IEnumerable<Station> stations,
        WeatherMetrics metrics,
        DateOnly from,
        DateOnly to,
        Coordinate? coordinate = null,
        string? stationId = null,
        int limit = 10
    )
    {
        WeatherFields.Validate(metrics);
        if (coordinate is null && stationId is null)
            throw new ArgumentException("Supply coordinates or a station ID.");
        var parameters = WeatherFields
            .Historical.Where(f => metrics.HasFlag(f.Metric))
            .Select(f => f.Parameter)
            .ToHashSet();
        var eligible = stations
            .Where(s =>
                (stationId is null || stationId == s.Id)
                && (
                    stationId is not null
                    || s.Supports(
                        [],
                        WeatherDates.Midnight(from),
                        WeatherDates.Midnight(to.AddDays(1)).AddTicks(-1)
                    )
                )
            )
            .GroupBy(s => s.Id)
            .ToArray();
        var capable = eligible
            .Where(g => g.Any(s => s.Parameters.Any(parameters.Contains)))
            .ToArray();
        // If no group is advertised nearby, retain explicit unsupported reasons at a bounded nearest station.
        return (stationId is not null || capable.Length == 0 ? eligible : capable)
            .Select(g => new StationCandidate(
                g.Key,
                g.OrderBy(s => s.ValidFrom).ToArray(),
                coordinate is null ? null : g.Max(s => coordinate.DistanceKm(s.Coordinate)),
                "Catalog capability only; returned daily coverage not yet evaluated."
            ))
            .OrderBy(x => x.DistanceKm)
            .ThenBy(x => x.Id, StringComparer.Ordinal)
            .Take(limit)
            .ToArray();
    }

    public static HistoricalWeatherResult Join(
        StationCandidate station,
        DateOnly from,
        DateOnly to,
        WeatherMetrics metrics,
        IEnumerable<ClimateValue> values,
        DateTimeOffset retrievedAt
    )
    {
        WeatherFields.Validate(metrics);
        if (to < from)
            throw new ArgumentException("End must not precede start.");
        var records = ClimateRecords.ByDate(station.Id, values);
        var days = new List<DailyWeather>();
        var warnings = new HashSet<string>();
        for (var date = from; date <= to; date = date.AddDays(1))
        {
            var rows = records.GetValueOrDefault(date) ?? [];
            var segments = station
                .Segments.Where(s =>
                    s.Supports(
                        [],
                        WeatherDates.Midnight(date),
                        WeatherDates.Midnight(date.AddDays(1)).AddTicks(-1)
                    )
                )
                .ToArray();
            var fields = new Dictionary<string, WeatherField>();
            foreach (var definition in WeatherFields.Historical)
            {
                var matching = rows.Where(x => x.Parameter == definition.Parameter).ToArray();
                string? reason = definition.UnavailableReason;
                var requested = metrics.HasFlag(definition.Metric);
                var capable = segments.Any(s => s.Parameters.Contains(definition.Parameter));
                var status =
                    !requested ? WeatherFieldStatus.NotRequested
                    : reason is not null || !capable ? WeatherFieldStatus.Unsupported
                    : WeatherFieldStatus.Missing;
                double? value = null;
                if (requested && status != WeatherFieldStatus.Unsupported)
                {
                    var distinct = matching
                        .Select(x => (x.Value, x.SourceFrom, x.SourceTo))
                        .Distinct()
                        .ToArray();
                    if (
                        definition.Parameter == "mean_wind_speed"
                        && date.Year < 2024
                        && segments.Any(s =>
                            s.Metadata.TryGetProperty("country", out var country)
                            && country.GetString() == "GRL"
                        )
                    )
                        reason =
                            "DMI documents incorrect Greenland mean wind speed before 2024; value excluded.";
                    else if (distinct.Length > 1)
                        reason = "Conflicting revisions/windows retained; value unusable.";
                    else if (
                        matching.Any(x =>
                            x.Metadata.TryGetProperty("validity", out var v)
                            && v.ValueKind == JsonValueKind.False
                        )
                    )
                        reason = "Source validity=false; excluded, raw records retained.";
                    else if (matching.FirstOrDefault()?.Value is { } number)
                    {
                        if (WeatherFields.ValidNumber(definition, number))
                            value = number;
                        else
                            reason =
                                definition.Parameter == "acc_precip" && number == -0.1
                                    ? "Trace precipitation (<0.1 mm); exact total unknown, not zero."
                                : definition.Parameter == "mean_wind_dir" && number == 0
                                    ? "Calm; direction undefined."
                                : "Value outside verified physical range.";
                    }
                    status = value.HasValue
                        ? WeatherFieldStatus.Complete
                        : WeatherFieldStatus.Missing;
                    if (
                        matching.Any(x =>
                            x.From != WeatherDates.Midnight(date).AddMilliseconds(1)
                            || x.To != WeatherDates.Midnight(date.AddDays(1))
                        )
                    )
                        warnings.Add(
                            "Source daily windows may differ from Copenhagen midnight boundaries; raw from/to and day labels are retained. Do not compare incompatible source days as common intervals."
                        );
                }
                if (requested && !capable && reason is null)
                    reason =
                        "Station metadata segment does not advertise this parameter; inspect stations.";
                fields.Add(
                    definition.Name,
                    new(
                        definition,
                        value,
                        status,
                        new(
                            requested ? 1 : 0,
                            requested && matching.Length > 0 ? 1 : 0,
                            value.HasValue ? 1 : 0
                        ),
                        reason
                    )
                );
            }
            days.Add(new(date, station.Id, fields, rows, segments));
        }
        var summary = new Dictionary<string, WeatherFieldSummary>();
        foreach (var definition in WeatherFields.Historical)
        {
            var fields = days.Select(d => d.Fields[definition.Name]).ToArray();
            var usable = fields.Where(x => x.Value.HasValue).ToArray();
            var coverage = new WeatherCoverage(
                fields.Sum(x => x.Coverage.Expected),
                fields.Sum(x => x.Coverage.Reported),
                fields.Sum(x => x.Coverage.Usable)
            );
            var direction = definition.Parameter == "mean_wind_dir";
            double? low = direction ? null : usable.Select(x => x.Value).DefaultIfEmpty().Min();
            double? high = direction ? null : usable.Select(x => x.Value).DefaultIfEmpty().Max();
            double? value =
                usable.Length == 0 || direction
                    ? null
                    : definition.SummaryMethod switch
                    {
                        "sum of available exact daily totals" => usable.Sum(x => x.Value),
                        "minimum" => low,
                        "maximum" => high,
                        _ => usable.Average(x => x.Value),
                    };
            var status =
                !metrics.HasFlag(definition.Metric) ? WeatherFieldStatus.NotRequested
                : fields.All(x => x.Status == WeatherFieldStatus.Unsupported)
                    ? WeatherFieldStatus.Unsupported
                : WeatherFields.Status(coverage);
            summary.Add(
                definition.Name,
                new(
                    definition,
                    value,
                    low,
                    days.Where(d => low.HasValue && d.Fields[definition.Name].Value == low)
                        .Select(d => d.Date)
                        .ToArray(),
                    high,
                    days.Where(d => high.HasValue && d.Fields[definition.Name].Value == high)
                        .Select(d => d.Date)
                        .ToArray(),
                    status,
                    coverage,
                    string.Join(
                        " ",
                        fields.Select(x => x.Reason).Where(x => x is not null).Distinct()
                    )
                )
            );
        }
        if (
            summary.Values.Any(x =>
                x.Status is not (WeatherFieldStatus.Complete or WeatherFieldStatus.NotRequested)
            )
        )
            warnings.Add(
                "Incomplete weather coverage: totals are partial totals; missing, trace and unsupported values are never zero. Inspect field reasons and station metadata."
            );
        return new(station, from, to, metrics, days, summary, retrievedAt, warnings.ToArray());
    }
}
