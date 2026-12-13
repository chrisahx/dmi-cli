using System.Globalization;
using System.Text.Json;
using DMI.Cli.Caching;
using DMI.Cli.Commands;
using DMI.Cli.Configuration;
using DMI.Cli.Output;
using DMI.Core;
using DMI.Core.Models;
using DMI.Core.Weather;

namespace DMI.Cli;

public sealed class CliRuntime(
    HttpClient http,
    LocalStore store,
    string cacheDirectory,
    CommandOutput output,
    TimeProvider clock,
    ResponseCache? cache = null
)
{
    internal CommandOutput Output => output;

    private void Configure(OutputSettings settings)
    {
        if (settings.Json && settings.Format is not null && settings.Format != "json")
            throw new ArgumentException("--json conflicts with --format.");
        var format = settings.Json ? "json" : settings.Format ?? "table";
        if (format is not ("json" or "csv" or "table"))
            throw new ArgumentException("--format must be table, json or csv.");
        if (settings.Output != null && format == "table")
            throw new ArgumentException("--output requires JSON or CSV.");
        output.Format = format;
        output.OutputPath = settings.Output;
    }

    private object Meta(
        string product,
        object? identity = null,
        object? range = null,
        object? coverage = null,
        string? method = null
    ) =>
        new
        {
            schemaVersion = "1.0",
            product,
            source = Attribution.Source,
            sourceUrl = Attribution.SourceUrl,
            license = Attribution.License,
            units = "Celsius",
            timezone = "Europe/Copenhagen",
            requestedRange = range,
            coverage,
            sourceIdentity = identity,
            retrievedAt = clock.GetUtcNow(),
            cache = cache?.Uses.ToArray() ?? [],
            transformation = method,
        };

    private IReadOnlyDictionary<string, object?> ProvenanceRow(
        IReadOnlyDictionary<string, object?> row,
        string product,
        string identity,
        string method,
        DateTimeOffset retrievedAt,
        string coverage
    ) =>
        row.Concat(
                CommandOutput.Row(
                    ("source", Attribution.Source),
                    ("source_url", Attribution.SourceUrl),
                    ("license", Attribution.License),
                    ("product", product),
                    ("source_identity", identity),
                    ("units", "Celsius"),
                    ("timezone", "Europe/Copenhagen"),
                    ("retrieved_at", retrievedAt),
                    (
                        "cache_age_seconds",
                        cache?.Uses.Select(x => x.AgeSeconds).DefaultIfEmpty().Max() ?? 0
                    ),
                    ("stale_cache", cache?.Uses.Any(x => x.Stale) ?? false),
                    ("coverage", coverage),
                    ("method", method)
                )
            )
            .ToDictionary(x => x.Key, x => x.Value);

    private IEnumerable<string> CacheWarnings() =>
        cache
            ?.Uses.Where(u => u.Stale)
            .Select(u => $"Explicit stale cache fallback: {u.Url}; age {u.AgeSeconds:F0} seconds.")
        ?? [];

    public async Task<int> LocationAsync(
        string action,
        LocationSettings settings,
        CancellationToken ct
    )
    {
        Configure(settings);
        if (action == "list")
        {
            if (
                settings.Name != null
                || settings.Latitude != null
                || settings.Longitude != null
                || settings.ClimateStation != null
                || settings.ObservationStation != null
            )
                throw new ArgumentException(
                    "location list accepts no name or coordinate/station options."
                );
            var config = store.Read();
            return await output.DataAsync(
                config.Locations.Values.OrderBy(l => l.Name),
                Meta("locations", new { config.DefaultLocation }),
                [],
                ct: ct
            );
        }
        if (string.IsNullOrWhiteSpace(settings.Name))
            throw new ArgumentException("A location name is required.");
        if (
            action != "set"
            && (
                settings.Latitude != null
                || settings.Longitude != null
                || settings.ClimateStation != null
                || settings.ObservationStation != null
            )
        )
            throw new ArgumentException(
                "Coordinate/station options are only supported by location set."
            );
        var result = await store.UpdateAsync(
            config =>
            {
                if (action == "set")
                {
                    if (settings.Latitude is null || settings.Longitude is null)
                        throw new ArgumentException("--lat and --lon are required.");
                    config.Locations[settings.Name] = new(
                        settings.Name,
                        new(settings.Latitude.Value, settings.Longitude.Value),
                        settings.ClimateStation,
                        settings.ObservationStation
                    );
                }
                else
                {
                    if (!config.Locations.ContainsKey(settings.Name))
                        throw new ArgumentException("Unknown saved location.");
                    if (action == "default")
                        config.DefaultLocation = settings.Name;
                    else
                    {
                        config.Locations.Remove(settings.Name);
                        if (config.DefaultLocation == settings.Name)
                            config.DefaultLocation = null;
                    }
                }
            },
            ct
        );
        return await output.DataAsync(result, Meta("locations"), [], ct: ct);
    }

    public async Task<int> ClearCacheAsync(OutputSettings settings, CancellationToken ct)
    {
        Configure(settings);
        if (Directory.Exists(cacheDirectory))
            foreach (var file in Directory.EnumerateFiles(cacheDirectory, "*.json"))
            {
                ct.ThrowIfCancellationRequested();
                File.Delete(file);
            }
        return await output.DataAsync(new { cleared = true }, Meta("cache"), [], ct: ct);
    }

    private (Coordinate? Coordinate, string? Station) ResolveLocation(
        WeatherSettings s,
        bool forecast,
        bool climate
    )
    {
        if ((s.Latitude != null || s.Longitude != null) && s.Location != null)
            throw new ArgumentException("--location conflicts with coordinates.");
        if (s.Latitude.HasValue != s.Longitude.HasValue)
            throw new ArgumentException("--lat and --lon are required together.");
        if (forecast && s.Station != null)
            throw new ArgumentException("Forecast requires coordinates, not --station.");
        if (s.Latitude is { } lat && s.Longitude is { } lon)
            return (new(lat, lon), s.Station);
        if (s.Location == null && s.Station != null)
            return (null, s.Station);
        var config = store.Read();
        var name = s.Location ?? config.DefaultLocation;
        if (name == null || !config.Locations.TryGetValue(name, out var saved))
            throw new ArgumentException(
                "Supply --location, --lat/--lon, or --station, or configure a default location."
            );
        return (
            saved.Coordinate,
            s.Station
                ?? (
                    forecast ? null
                    : climate ? saved.ClimateStation
                    : saved.ObservationStation
                )
        );
    }

    private static void ValidateWeather(string command, WeatherSettings s)
    {
        if (s.Refresh && s.NoCache || s.NoCache && s.AllowStale)
            throw new ArgumentException("--no-cache conflicts with --refresh/--allow-stale.");
        if (s.Station != null && string.IsNullOrWhiteSpace(s.Station))
            throw new ArgumentException("--station must not be blank.");
        if (s.StaleAfter <= 0)
            throw new ArgumentException("--stale-after must be positive.");
        if (s.Daily && s.Hourly)
            throw new ArgumentException("--daily and --hourly are mutually exclusive.");
        if (command != "forecast" && (s.Daily || s.Hourly || s.Tomorrow))
            throw new ArgumentException("Forecast options are not valid for this command.");
        if (
            command != "history"
            && (
                s.Year != null
                || s.LastYear
                || s.LastDays != null
                || s.From != null
                || s.To != null
                || s.Summary
            )
        )
            throw new ArgumentException("Historical range/summary options require history.");
        if (s.Date != null && command is not ("history" or "stations"))
            throw new ArgumentException("--date is valid only for history/stations.");
        if (s.Source != null && command != "stations")
            throw new ArgumentException("--source requires stations.");
        if (command is not ("observations" or "forecast") && s.Today)
            throw new ArgumentException("--today requires observations/forecast.");
        if (command != "observations" && s.Last != null)
            throw new ArgumentException("--last requires observations.");
        if (command == "history" && (s.Today || s.Tomorrow))
            throw new ArgumentException("Use observations/forecast for today/tomorrow.");
    }

    public async Task<int> WeatherAsync(string command, WeatherSettings s, CancellationToken ct)
    {
        Configure(s);
        ValidateWeather(command, s);
        if (cache != null)
        {
            cache.Policy = new(s.Refresh, s.NoCache, s.AllowStale);
            cache.Uses.Clear();
        }
        var climateSource =
            command == "history" || command == "stations" && (s.Source ?? "climate") == "climate";
        if (command == "stations" && s.Source is not (null or "climate" or "observations"))
            throw new ArgumentException("--source must be climate or observations.");
        var location = ResolveLocation(s, command == "forecast", climateSource);
        var now = clock.GetUtcNow();
        var today = WeatherDates.LocalDate(now);
        var clientOptions = new DMI.Core.Http.DmiClientOptions { TimeProvider = clock };
        var climate = new ClimateClient(http, clientOptions);
        var observations = new ObservationClient(http, clientOptions);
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
            var result = await new TemperatureService(climate, clock).GetHistoryAsync(
                range.From,
                range.To,
                location.Coordinate,
                location.Station,
                ct
            );
            const string method =
                "Official DMI daily min/max/mean joined by Copenhagen local date; average of available DMI daily means.";
            var usable =
                result.Summary.MinimumCoverage.Reported
                    + result.Summary.MaximumCoverage.Reported
                    + result.Summary.MeanCoverage.Reported
                > 0;
            var rows = s.Summary
                ? null
                : result.Days.Select(d =>
                    ProvenanceRow(
                        CommandOutput.Row(
                            ("date", d.Date),
                            ("station_id", d.StationId),
                            ("minimum", d.Minimum),
                            ("maximum", d.Maximum),
                            ("mean", d.Mean),
                            (
                                "source_records",
                                JsonSerializer.Serialize(d.Records, CommandOutput.JsonOptions)
                            ),
                            (
                                "station_segments",
                                JsonSerializer.Serialize(
                                    d.StationSegments,
                                    CommandOutput.JsonOptions
                                )
                            )
                        ),
                        "climate",
                        d.StationId,
                        method,
                        result.RetrievedAt,
                        result.Summary.Complete ? "complete" : "partial"
                    )
                );
            return await output.DataAsync(
                s.Summary ? (object)result.Summary : result,
                Meta(
                    "climate",
                    result.Station,
                    range: new { range.From, range.To },
                    coverage: result.Summary,
                    method: method
                ),
                result.Warnings.Concat(CacheWarnings()),
                rows,
                !usable || s.RequireComplete && !result.Summary.Complete ? 3 : 0,
                ct
            );
        }
        if (command == "forecast")
        {
            if (s.Today == s.Tomorrow)
                throw new ArgumentException("Choose exactly one of --today or --tomorrow.");
            var day = s.Today ? today : today.AddDays(1);
            var result = await new ForecastClient(http, clientOptions).GetTemperatureAsync(
                location.Coordinate!,
                day,
                ct
            );
            var rows = s.Daily
                ? new[]
                {
                    ProvenanceRow(
                        CommandOutput.Row(
                            ("date", day),
                            ("minimum", result.Day.Minimum),
                            ("maximum", result.Day.Maximum),
                            ("expected_intervals", result.Day.ExpectedIntervals),
                            ("reported_intervals", result.Day.ReportedIntervals),
                            ("model_initialization", result.Run.Initialization),
                            ("requested_latitude", result.RequestedCoordinate.Latitude),
                            ("requested_longitude", result.RequestedCoordinate.Longitude),
                            ("grid_latitude", result.GridCoordinate?.Latitude),
                            ("grid_longitude", result.GridCoordinate?.Longitude)
                        ),
                        "forecast",
                        result.Run.Id,
                        result.Day.Method,
                        result.RetrievedAt,
                        result.Day.Complete ? "complete" : "partial"
                    ),
                }
                : result
                    .Samples.Select(x =>
                        ProvenanceRow(
                            CommandOutput.Row(
                                ("valid_time", x.Time),
                                ("temperature", x.Temperature),
                                ("preceding_hour_minimum", x.Minimum),
                                ("preceding_hour_maximum", x.Maximum),
                                ("model_initialization", result.Run.Initialization),
                                ("requested_latitude", result.RequestedCoordinate.Latitude),
                                ("requested_longitude", result.RequestedCoordinate.Longitude),
                                ("grid_latitude", result.GridCoordinate?.Latitude),
                                ("grid_longitude", result.GridCoordinate?.Longitude)
                            ),
                            "forecast",
                            result.Run.Id,
                            result.Day.Method,
                            result.RetrievedAt,
                            result.Day.Complete ? "complete" : "partial"
                        )
                    )
                    .ToArray();
            return await output.DataAsync(
                result,
                Meta(
                    "forecast",
                    new
                    {
                        result.Run,
                        result.RequestedCoordinate,
                        result.GridCoordinate,
                    },
                    new { date = day },
                    result.Day,
                    result.Day.Method
                ),
                result.Warnings.Concat(CacheWarnings()),
                rows,
                result.Samples.All(x =>
                    x.Temperature == null && x.Minimum == null && x.Maximum == null
                )
                || s.RequireComplete && !result.Day.Complete
                    ? 3
                    : 0,
                ct
            );
        }
        DateTimeOffset from = now,
            to = now;
        if (command == "stations")
        {
            var date =
                s.Date == "yesterday" ? today.AddDays(-1)
                : s.Date == null ? today
                : DateOnly.ParseExact(s.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            from = WeatherDates.Midnight(date);
            to = WeatherDates.Midnight(date.AddDays(1)).AddTicks(-1);
        }
        if (command == "observations")
        {
            if (s.Today == (s.Last != null) || s.Last is not (null or "24h"))
                throw new ArgumentException("Choose --today or --last 24h.");
            from = s.Today ? WeatherDates.Midnight(today) : now.AddHours(-24);
        }
        var catalog = new List<Station>();
        if (climateSource)
        {
            await foreach (var station in climate.GetStationsAsync(ct))
                catalog.Add(station);
        }
        else
        {
            await foreach (var station in observations.GetStationsAsync(ct))
                catalog.Add(station);
        }
        var candidates = StationSelection.Candidates(
            catalog,
            climateSource ? TemperatureService.ClimateParameters : ["temp_dry"],
            from,
            to,
            location.Coordinate,
            location.Station
        );
        if (command == "stations")
            return await output.DataAsync(
                candidates,
                Meta("stations", range: new { from, to }),
                CacheWarnings(),
                exitCode: candidates.Count == 0 ? 3 : 0,
                ct: ct
            );
        var chosen = candidates.FirstOrDefault()
            ?? throw new InvalidOperationException("No suitable observation station found.");
        if (command == "now")
        {
            var sample = await observations.GetLatestAsync(chosen.Id, cancellationToken: ct);
            var latestRetrievedAt = clock.GetUtcNow();
            var age =
                sample == null ? (double?)null : (latestRetrievedAt - sample.Observed).TotalMinutes;
            var warnings =
                age > s.StaleAfter
                    ? new[]
                    {
                        $"Stale observation: age {age:F0} minutes exceeds {s.StaleAfter} minutes.",
                    }
                    : Array.Empty<string>();
            return await output.DataAsync(
                sample ?? (object)new { stationId = chosen.Id, value = (double?)null },
                Meta(
                    "latest observation",
                    new { station = chosen, ageMinutes = age },
                    method: "Measured temp_dry; not a climate daily statistic."
                ),
                warnings.Concat(CacheWarnings()),
                [
                    ProvenanceRow(
                        CommandOutput.Row(
                            ("observed", sample?.SourceObserved),
                            ("station_id", chosen.Id),
                            ("temperature", sample?.Value),
                            ("age_minutes", age),
                            ("source_metadata", sample?.Metadata.GetRawText())
                        ),
                        "latest observation",
                        chosen.Id,
                        "Measured temp_dry, not a climate daily statistic.",
                        latestRetrievedAt,
                        sample?.Value == null ? "unavailable"
                            : age > s.StaleAfter ? "stale"
                            : "latest sample"
                    ),
                ],
                exitCode: sample?.Value == null || s.RequireComplete && age > s.StaleAfter ? 3 : 0,
                ct: ct
            );
        }
        var samples = new List<Observation>();
        await foreach (
            var sample in observations.GetObservationsAsync(
                chosen.Id,
                from,
                to,
                cancellationToken: ct
            )
        )
            samples.Add(sample);
        var observed = TemperatureService.AggregateObservations(
            chosen.Id,
            from,
            to,
            samples,
            clock.GetUtcNow()
        );
        var observationRows = observed.Samples.Select(x =>
            ProvenanceRow(
                CommandOutput.Row(
                    ("observed", x.SourceObserved),
                    ("station_id", x.StationId),
                    ("temperature", x.Value),
                    ("source_metadata", x.Metadata.GetRawText())
                ),
                "observations",
                chosen.Id,
                s.Today
                    ? "Sampled observed extrema; observed so far today."
                    : "Sampled observed extrema; exact trailing 24-hour instant window.",
                observed.RetrievedAt,
                "sampling completeness unknown"
            )
        );
        return await output.DataAsync(
            observed,
            Meta(
                "observations",
                chosen,
                new { from, to },
                new
                {
                    count = samples.Count,
                    observed.FirstTimestamp,
                    observed.LastTimestamp,
                },
                "Sampled observed extrema, not official climate extrema."
            ),
            observed.Warnings.Concat(CacheWarnings()),
            observationRows,
            samples.All(x => x.Value == null) || s.RequireComplete ? 3 : 0,
            ct
        );
    }
}
