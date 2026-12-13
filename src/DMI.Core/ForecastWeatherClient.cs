using System.Text.Json;
using DMI.Core.Models;
using DMI.Core.Weather;

namespace DMI.Core;

public sealed partial class ForecastClient
{
    public static IReadOnlyList<WeatherFieldDefinition> ForecastFields { get; } =
        Array.AsReadOnly(
            new[]
            {
                new WeatherFieldDefinition(
                    "temperature_c",
                    WeatherMetrics.Temperature,
                    "temperature-2m",
                    "°C",
                    "2 m timestamped sample; Kelvin minus 273.15",
                    "mean of available samples",
                    2
                ),
                new WeatherFieldDefinition(
                    "temperature_min_c",
                    WeatherMetrics.Temperature,
                    "temperature-2m-minimum",
                    "°C",
                    "2 m preceding-hour minimum; endpoints (start, end]",
                    "minimum",
                    2
                ),
                new WeatherFieldDefinition(
                    "temperature_max_c",
                    WeatherMetrics.Temperature,
                    "temperature-2m-maximum",
                    "°C",
                    "2 m preceding-hour maximum; endpoints (start, end]",
                    "maximum",
                    2
                ),
                new WeatherFieldDefinition(
                    "precipitation_mm",
                    WeatherMetrics.Precipitation,
                    "total-precipitation",
                    "mm",
                    "Blocked accumulation contract",
                    "total",
                    null,
                    "Accumulation reference/reset/interval semantics not verified; no totals or zero baseline assumed."
                ),
                new WeatherFieldDefinition(
                    "wind_mean_ms",
                    WeatherMetrics.Wind,
                    "wind-speed-10m",
                    "m/s",
                    "10 m timestamped samples; daily mean of available samples in [start, end), not time weighted",
                    "mean of available samples",
                    10
                ),
                new WeatherFieldDefinition(
                    "wind_sampled_max_ms",
                    WeatherMetrics.Wind,
                    "wind-speed-10m",
                    "m/s",
                    "Highest available 10 m timestamped speed sample in [start, end); not continuous daily maximum or gust",
                    "maximum",
                    10
                ),
                new WeatherFieldDefinition(
                    "wind_direction_deg",
                    WeatherMetrics.Wind,
                    "wind-dir-10m",
                    "degrees true",
                    "10 m direction from true north at timestamp; calm undefined; no arithmetic daily average",
                    "no daily direction summary",
                    10
                ),
                new WeatherFieldDefinition(
                    "wind_gust_ms",
                    WeatherMetrics.Wind,
                    "gust-wind-speed-10m",
                    "m/s",
                    "Blocked gust interval contract",
                    "maximum",
                    10,
                    "Gust averaging period and interval endpoints not verified; cannot claim daily coverage."
                ),
                new WeatherFieldDefinition(
                    "humidity_mean_pct",
                    WeatherMetrics.Humidity,
                    "relative-humidity-2m",
                    "%",
                    "2 m timestamped samples; daily mean of samples in [start, end), not continuous humidity",
                    "mean of available samples",
                    2
                ),
                new WeatherFieldDefinition(
                    "humidity_sampled_min_pct",
                    WeatherMetrics.Humidity,
                    "relative-humidity-2m",
                    "%",
                    "Lowest available hourly humidity sample in [start, end); not continuous daily minimum",
                    "minimum",
                    2
                ),
                new WeatherFieldDefinition(
                    "humidity_sampled_max_pct",
                    WeatherMetrics.Humidity,
                    "relative-humidity-2m",
                    "%",
                    "Highest available hourly humidity sample in [start, end); not continuous daily maximum",
                    "maximum",
                    2
                ),
                new WeatherFieldDefinition(
                    "sunshine_hours",
                    WeatherMetrics.Sunshine,
                    "",
                    "hours",
                    "No verified duration product",
                    "total",
                    null,
                    "No direct sunshine-duration parameter advertised in harmonie_dini_sf; radiation and cloud cover are not sunshine hours."
                ),
            }
        );

    private static string ForecastUnit(string parameter) =>
        parameter switch
        {
            "wind-speed-10m" => "m s**-1",
            "wind-dir-10m" => "degrees",
            "relative-humidity-2m" => "0-100",
            _ => "K",
        };

    public async Task<ForecastWeatherResult> GetWeatherAsync(
        Coordinate coordinate,
        DateOnly day,
        WeatherMetrics metrics = WeatherMetrics.All,
        CancellationToken cancellationToken = default
    )
    {
        WeatherFields.Validate(metrics);
        var source = await GetPinnedAsync(coordinate, day, metrics, cancellationToken);
        return AggregateWeather(source, day, metrics);
    }

    public static ForecastWeatherResult AggregateWeather(
        ForecastWeather source,
        DateOnly day,
        WeatherMetrics metrics
    )
    {
        WeatherFields.Validate(metrics);
        var start = WeatherDates.Midnight(day);
        var end = WeatherDates.Midnight(day.AddDays(1));
        var expected = (int)(end - start).TotalHours;
        var samples = source
            .Samples.Select(sample =>
            {
                var fields = new Dictionary<string, WeatherField>();
                foreach (var definition in ForecastFields)
                {
                    var requested = metrics.HasFlag(definition.Metric);
                    var blocked = definition.UnavailableReason is not null;
                    double? value = null;
                    var reported = false;
                    if (requested && !blocked)
                    {
                        value = definition.Name switch
                        {
                            "temperature_c" => sample.Temperature,
                            "temperature_min_c" => sample.Minimum,
                            "temperature_max_c" => sample.Maximum,
                            _ => Number(sample.SourceMetadata, definition.Parameter),
                        };
                        reported = value.HasValue;
                        if (
                            value is { } number
                            && (
                                !double.IsFinite(number)
                                || definition.Metric == WeatherMetrics.Humidity
                                    && number is < 0 or > 100
                                || definition.Metric == WeatherMetrics.Wind
                                    && definition.Name != "wind_direction_deg"
                                    && number < 0
                                || definition.Name == "wind_direction_deg"
                                    && (
                                        number is < 0 or > 360
                                        || Number(sample.SourceMetadata, "wind-speed-10m") == 0
                                    )
                            )
                        )
                            value = null;
                    }
                    fields.Add(
                        definition.Name,
                        new(
                            definition,
                            value,
                            !requested ? WeatherFieldStatus.NotRequested
                                : blocked ? WeatherFieldStatus.Unsupported
                                : value.HasValue ? WeatherFieldStatus.Complete
                                : WeatherFieldStatus.Missing,
                            new(requested ? 1 : 0, reported ? 1 : 0, value.HasValue ? 1 : 0),
                            requested ? definition.UnavailableReason : null
                        )
                    );
                }
                return new WeatherForecastSample(sample, fields);
            })
            .ToArray();
        var daily = new Dictionary<string, WeatherField>();
        foreach (var definition in ForecastFields)
        {
            var requested = metrics.HasFlag(definition.Metric);
            var interval = definition.Name is "temperature_min_c" or "temperature_max_c";
            var groups = samples
                .Where(x =>
                    interval
                        ? x.Source.Time > start
                            && x.Source.Time <= end
                            && x.Source.Time > source.Run.Initialization
                        : x.Source.Time >= start && x.Source.Time < end
                )
                .GroupBy(x => x.Source.Time)
                .ToArray();
            var reported = groups.Count(g =>
                g.Any(x => x.Fields[definition.Name].Coverage.Reported > 0)
            );
            var selected = groups
                .Where(g => g.Count() == 1 && g.Key.UtcTicks % TimeSpan.TicksPerHour == 0)
                .Select(g => g.Single().Fields[definition.Name])
                .ToArray();
            var values = selected
                .Where(x => x.Value.HasValue)
                .Select(x => x.Value!.Value)
                .ToArray();
            var coverage = new WeatherCoverage(requested ? expected : 0, reported, values.Length);
            double? value =
                values.Length == 0
                    ? null
                    : definition.SummaryMethod switch
                    {
                        "minimum" => values.Min(),
                        "maximum" => values.Max(),
                        "mean of available samples" => values.Average(),
                        _ => null,
                    };
            // Preserve the established paired-extrema/duplicate validation contract.
            if (interval)
            {
                value =
                    definition.Name == "temperature_min_c"
                        ? source.Day.Minimum
                        : source.Day.Maximum;
                coverage = new(
                    requested ? expected : 0,
                    reported,
                    requested ? source.Day.ReportedIntervals : 0
                );
            }
            var status =
                !requested ? WeatherFieldStatus.NotRequested
                : definition.UnavailableReason is not null ? WeatherFieldStatus.Unsupported
                : interval && !source.Day.Complete && coverage.Usable > 0
                    ? WeatherFieldStatus.Partial
                : WeatherFields.Status(coverage);
            daily.Add(
                definition.Name,
                new(
                    definition,
                    value,
                    status,
                    coverage,
                    requested
                        ? definition.UnavailableReason
                            ?? (
                                status == WeatherFieldStatus.Complete
                                    ? null
                                    : "Partial hourly coverage; sampled statistics are not continuous extrema."
                            )
                        : null
                )
            );
        }
        var warnings = source.Warnings.ToList();
        if (
            daily.Values.Any(x =>
                x.Status is WeatherFieldStatus.Partial or WeatherFieldStatus.Missing
            )
        )
            warnings.Add(
                "Partial/missing forecast coverage; means and extrema describe available samples or verified intervals only. No observation backfill."
            );
        warnings.AddRange(
            daily
                .Values.Where(x => x.Status == WeatherFieldStatus.Unsupported)
                .Select(x => $"{x.Definition.Name}: {x.Reason}")
        );
        return new(
            source.Run,
            source.RequestedCoordinate,
            source.GridCoordinate,
            day,
            metrics,
            samples,
            daily,
            source.RetrievedAt,
            warnings.Distinct().ToArray()
        );
    }

    private static double? Number(JsonElement? metadata, string name) =>
        metadata is { } root
        && root.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;
}
