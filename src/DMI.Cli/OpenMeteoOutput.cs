using System.Text.Json;
using DMI.Cli.Commands;
using DMI.Core;
using DMI.Core.Models;

namespace DMI.Cli;

public sealed partial class CliRuntime
{
    private async Task<int> OpenMeteoAsync(
        WeatherSettings settings,
        Coordinate coordinate,
        DateOnly today,
        CancellationToken ct
    )
    {
        var from = settings.Tomorrow ? today.AddDays(1) : today;
        var request = new OpenMeteoForecastRequest(
            coordinate,
            from,
            from.AddDays((settings.Days ?? 1) - 1),
            DMI.Core.Weather.WeatherFields.ParseMetrics(settings.Metrics),
            settings.Hourly
        );
        var result = await new OpenMeteoForecastClient(http, clock).GetForecastAsync(request, ct);
        // Cache provenance retains the original acquisition instant, not the time of this invocation.
        if (cache?.Uses.LastOrDefault() is { } use)
            result = result with { RetrievedAt = use.RetrievedAt };
        var rows = result.Periods.Select(period =>
        {
            var row = new Dictionary<string, object?> { ["date"] = period.Date };
            if (period.Time != null)
                row["local_time"] = period.Time;
            row["weather_code"] = period.WeatherCode;
            row["conditions"] = period.Conditions;
            row["complete"] = period.Complete;
            row["product"] = "forecast";
            foreach (var field in period.Fields.Values)
            {
                row[field.Definition.Name] = field.Value;
                row[field.Definition.Name + "_status"] = field.Status.ToString();
                row[field.Definition.Name + "_unit"] = field.Definition.Unit;
                row[field.Definition.Name + "_method"] = field.Definition.Method;
                row[field.Definition.Name + "_expected"] = field.Coverage.Expected;
                row[field.Definition.Name + "_reported"] = field.Coverage.Reported;
                row[field.Definition.Name + "_usable"] = field.Coverage.Usable;
                row[field.Definition.Name + "_reason"] = field.Reason;
            }
            if (!settings.Hourly && request.Metrics.HasFlag(WeatherMetrics.Sunshine))
            {
                row["sunrise"] = period.Sunrise;
                row["sunset"] = period.Sunset;
            }
            row["requested_latitude"] = result.RequestedCoordinate.Latitude;
            row["requested_longitude"] = result.RequestedCoordinate.Longitude;
            row["grid_latitude"] = result.GridCoordinate.Latitude;
            row["grid_longitude"] = result.GridCoordinate.Longitude;
            row["cache_age_seconds"] = cache?.Uses.Select(x => x.AgeSeconds).DefaultIfEmpty().Max()
                ?? 0;
            row["stale_cache"] = cache?.Uses.Any(x => x.Stale) ?? false;
            return (IReadOnlyDictionary<string, object?>)row;
        });
        var definitions = result
            .Periods.SelectMany(p => p.Fields.Values)
            .Select(f => f.Definition)
            .Distinct()
            .ToDictionary(f => f.Name);
        return await output.DataAsync(
            result,
            new
            {
                schemaVersion = "3.0",
                product = "forecast",
                source = result.Provider,
                result.SourceUrl,
                result.License,
                result.Timezone,
                view = settings.Hourly ? "hourly" : "daily",
                metrics = MetricNames(request.Metrics),
                fields = definitions,
                units = definitions.ToDictionary(p => p.Key, p => p.Value.Unit),
                sourceIdentity = new { result.RequestedCoordinate, result.GridCoordinate },
                requestedRange = new { result.From, result.To },
                coverage = new { result.Complete, result.Usable },
                result.RetrievedAt,
                cache = cache?.Uses.ToArray() ?? [],
                transformation = "Provider forecast for the full day, not observed weather so far. Maximum hourly precipitation probability is not whole-day event probability.",
            },
            result
                .Warnings.Concat(CacheWarnings())
                .Concat(
                    result.Complete
                        ? []
                        : new[]
                        {
                            "Forecast coverage is incomplete; unavailable values are not zero.",
                        }
                ),
            rows,
            !result.Usable || settings.RequireComplete && !result.Complete ? 3 : 0,
            ct
        );
    }
}
