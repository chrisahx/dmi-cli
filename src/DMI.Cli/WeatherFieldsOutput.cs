using System.Text.Json;
using DMI.Cli.Commands;
using DMI.Cli.Output;
using DMI.Core;
using DMI.Core.Http;
using DMI.Core.Models;
using DMI.Core.Weather;

namespace DMI.Cli;

public sealed partial class CliRuntime
{
    private object WeatherMeta(
        string product,
        WeatherMetrics metrics,
        object identity,
        object range,
        object coverage,
        IEnumerable<WeatherFieldDefinition> definitions,
        DateTimeOffset retrievedAt
    ) =>
        new
        {
            schemaVersion = "2.0",
            product,
            source = Attribution.Source,
            sourceUrl = Attribution.SourceUrl,
            license = Attribution.License,
            timezone = "Europe/Copenhagen",
            metrics = MetricNames(metrics),
            fields = definitions.Where(x => metrics.HasFlag(x.Metric)).ToDictionary(x => x.Name),
            sourceIdentity = identity,
            requestedRange = range,
            coverage,
            retrievedAt,
            cache = cache?.Uses.ToArray() ?? [],
        };

    private static string[] MetricNames(WeatherMetrics metrics) =>
        Enum.GetValues<WeatherMetrics>()
            .Where(x => x != WeatherMetrics.All && metrics.HasFlag(x))
            .Select(x => x.ToString().ToLowerInvariant())
            .ToArray();

    private IReadOnlyDictionary<string, object?> WeatherRow(
        Dictionary<string, object?> row,
        IEnumerable<WeatherField> fields,
        string product,
        string identity,
        DateTimeOffset retrievedAt,
        object? records = null
    )
    {
        foreach (var field in fields.Where(x => x.Status != WeatherFieldStatus.NotRequested))
        {
            var name = field.Definition.Name;
            row[name] = field.Value;
            row[name + "_status"] = field.Status.ToString();
            row[name + "_expected"] = field.Coverage.Expected;
            row[name + "_reported"] = field.Coverage.Reported;
            row[name + "_usable"] = field.Coverage.Usable;
            row[name + "_reason"] = field.Reason;
        }
        row["source"] = Attribution.Source;
        row["source_url"] = Attribution.SourceUrl;
        row["license"] = Attribution.License;
        row["product"] = product;
        row["source_identity"] = identity;
        row["timezone"] = "Europe/Copenhagen";
        row["retrieved_at"] = retrievedAt;
        row["cache_age_seconds"] = cache?.Uses.Select(x => x.AgeSeconds).DefaultIfEmpty().Max()
            ?? 0;
        row["stale_cache"] = cache?.Uses.Any(x => x.Stale) ?? false;
        row.TryAdd(
            "field_metadata",
            JsonSerializer.Serialize(
                fields
                    .Where(x => x.Status != WeatherFieldStatus.NotRequested)
                    .Select(x => x.Definition)
                    .Distinct(),
                CommandOutput.JsonOptions
            )
        );
        row["source_records"] = JsonSerializer.Serialize(records, CommandOutput.JsonOptions);
        return row;
    }

    private async Task<int> ExpandedWeatherAsync(
        string command,
        WeatherSettings s,
        ClimateClient climate,
        DmiClientOptions options,
        (Coordinate? Coordinate, string? Station) location,
        DateTimeOffset now,
        DateOnly today,
        CancellationToken ct
    )
    {
        var metrics = WeatherFields.ParseMetrics(s.Metrics);
        if (command == "history")
        {
            var range = WeatherDates.Resolve(
                now,
                s.Date,
                s.Year,
                s.LastYear,
                s.LastDays,
                s.From,
                s.To
            );
            var result = await new HistoricalWeatherService(climate, clock).GetHistoryAsync(
                range.From,
                range.To,
                metrics,
                location.Coordinate,
                location.Station,
                ct
            );
            var rows = s.Summary
                ? result
                    .Summary.Values.Where(x => x.Status != WeatherFieldStatus.NotRequested)
                    .Select(x =>
                        WeatherRow(
                            new()
                            {
                                ["field"] = x.Definition.Name,
                                ["value"] = x.Value,
                                ["unit"] = x.Definition.Unit,
                                ["status"] = x.Status.ToString(),
                                ["expected"] = x.Coverage.Expected,
                                ["reported"] = x.Coverage.Reported,
                                ["usable"] = x.Coverage.Usable,
                                ["lowest"] = x.Lowest,
                                ["lowest_dates"] = string.Join(";", x.LowestDates),
                                ["highest"] = x.Highest,
                                ["highest_dates"] = string.Join(";", x.HighestDates),
                                ["method"] = x.Definition.SummaryMethod,
                                ["reason"] = x.Reason,
                                ["station_id"] = result.Station.Id,
                                ["field_metadata"] = JsonSerializer.Serialize(
                                    new[] { x.Definition },
                                    CommandOutput.JsonOptions
                                ),
                            },
                            [],
                            "climate",
                            result.Station.Id,
                            result.RetrievedAt,
                            result
                                .Days.SelectMany(d => d.Records)
                                .Where(r => r.Parameter == x.Definition.Parameter)
                        )
                    )
                : result.Days.Select(d =>
                    WeatherRow(
                        new()
                        {
                            ["date"] = d.Date,
                            ["station_id"] = d.StationId,
                            ["station_segments"] = JsonSerializer.Serialize(
                                d.StationSegments,
                                CommandOutput.JsonOptions
                            ),
                        },
                        d.Fields.Values,
                        "climate",
                        d.StationId,
                        result.RetrievedAt,
                        d.Records
                    )
                );
            return await output.DataAsync(
                result,
                WeatherMeta(
                    "climate",
                    metrics,
                    result.Station,
                    new { range.From, range.To },
                    result.Summary,
                    WeatherFields.Historical,
                    result.RetrievedAt
                ),
                result.Warnings.Concat(CacheWarnings()),
                rows,
                !result.Usable || !result.AnchorSatisfied || s.RequireComplete && !result.Complete
                    ? 3
                    : 0,
                ct
            );
        }
        throw new ArgumentException("Unsupported historical command.");
    }
}
