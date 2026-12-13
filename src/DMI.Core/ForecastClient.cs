using System.Globalization;
using System.Net;
using System.Text.Json;
using DMI.Core.Http;
using DMI.Core.Models;
using DMI.Core.Weather;

namespace DMI.Core;

/// <summary>Legacy DMI run-based forecast client, retained for SDK compatibility.
/// The CLI uses <see cref="OpenMeteoForecastClient"/> instead.</summary>
public sealed partial class ForecastClient(HttpClient http, DmiClientOptions? options = null)
{
    private const string Collection = "v1/forecastedr/collections/harmonie_dini_sf";
    private readonly DmiTransport transport = new(http, options);

    public Task<JsonElement> GetCollectionAsync(CancellationToken cancellationToken = default) =>
        transport.GetAsync(transport.Url(Collection), cancellationToken);

    public Task<JsonElement> GetInstanceAsync(
        string id,
        CancellationToken cancellationToken = default
    ) =>
        transport.GetAsync(
            transport.Url(Collection + "/instances/" + Uri.EscapeDataString(id)),
            cancellationToken
        );

    public Task<IReadOnlyList<ForecastRun>> GetInstancesAsync(
        CancellationToken cancellationToken = default
    ) => GetInstancesAsync(cancellationToken, false);

    private async Task<IReadOnlyList<ForecastRun>> GetInstancesAsync(
        CancellationToken cancellationToken,
        bool forceRefresh
    )
    {
        var root = await transport.GetAsync(
            transport.Url(Collection + "/instances"),
            cancellationToken,
            forceRefresh
        );
        return Wire.Parse(() =>
            root.GetProperty("instances")
                .EnumerateArray()
                .Select(i =>
                {
                    var times = i.GetProperty("extent")
                        .GetProperty("temporal")
                        .GetProperty("values")
                        .EnumerateArray()
                        .Select(x => Wire.Time(x.GetString()!))
                        .Order()
                        .ToArray();
                    if (times.Length == 0)
                        throw new JsonException("Missing forecast valid times.");
                    var id = i.Text("id");
                    var initialization = DateTimeOffset.ParseExact(
                        id,
                        "yyyy-MM-dd'T'HHmmss'Z'",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal
                    );
                    return new ForecastRun(id, initialization, times[^1], times, i.Clone());
                })
                .OrderByDescending(i => i.Initialization)
                .ToArray()
        );
    }

    public Task<ForecastWeather> GetTemperatureAsync(
        Coordinate coordinate,
        DateOnly day,
        CancellationToken cancellationToken = default
    ) => GetPinnedAsync(coordinate, day, WeatherMetrics.Temperature, cancellationToken);

    private async Task<ForecastWeather> GetPinnedAsync(
        Coordinate coordinate,
        DateOnly day,
        WeatherMetrics metrics,
        CancellationToken cancellationToken
    )
    {
        // An expired run restarts the entire operation, never only one parameter.
        for (var restart = 0; ; restart++)
        {
            try
            {
                var runs = await GetInstancesAsync(cancellationToken, restart > 0);
                var run = runs.FirstOrDefault(r =>
                    r.End > r.Initialization
                    && r.Times.Distinct().Count() == r.Times.Count
                    && r.Times[0] == r.Initialization
                    && r.Times.Zip(r.Times.Skip(1))
                        .All(p => p.Second - p.First == TimeSpan.FromHours(1))
                );
                if (run == null)
                    throw new DmiApiException(
                        "No complete, consecutive forecast run is advertised."
                    );
                var metadata = await GetInstanceAsync(run.Id, cancellationToken);
                var parameters = Wire.Parse(() => metadata.GetProperty("parameter_names"));
                var names = ForecastFields
                    .Where(f => metrics.HasFlag(f.Metric) && f.UnavailableReason is null)
                    .Select(f => f.Parameter)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                foreach (var name in names)
                    if (
                        !Wire.Parse(() =>
                            parameters.TryGetProperty(name, out var p)
                            && p.GetProperty("unit").GetProperty("symbol").Text("value")
                                == ForecastUnit(name)
                        )
                    )
                        throw new DmiApiException(
                            $"Forecast parameter {name} with verified units {ForecastUnit(name)} is unavailable."
                        );
                if (names.Length == 0)
                    return new(
                        run,
                        coordinate,
                        null,
                        [],
                        EvaluateDay(day, [], run.Initialization),
                        transport.Options.TimeProvider.GetUtcNow(),
                        [
                            "Requested products are blocked by source-contract verification; no point query issued.",
                        ]
                    );
                var start = WeatherDates.Midnight(day);
                var end = WeatherDates.Midnight(day.AddDays(1));
                var requestStart = start > run.Initialization ? start : run.Initialization;
                var requestEnd = end < run.End ? end : run.End;
                if (requestStart > requestEnd)
                    return new(
                        run,
                        coordinate,
                        null,
                        [],
                        EvaluateDay(day, [], run.Initialization),
                        transport.Options.TimeProvider.GetUtcNow(),
                        [
                            "Requested day is outside this run's actual coverage; returned grid point is unavailable.",
                        ]
                    );
                var root = await GetPointAsync(
                    run.Id,
                    coordinate,
                    requestStart,
                    requestEnd,
                    names,
                    cancellationToken
                );
                return Wire.Parse(() =>
                {
                    Coordinate? grid = null;
                    var samples = new List<ForecastSample>();
                    foreach (var f in root.GetProperty("features").EnumerateArray())
                    {
                        var c = f.GetProperty("geometry").GetProperty("coordinates");
                        var point = new Coordinate(c[1].GetDouble(), c[0].GetDouble());
                        if (grid != null && grid != point)
                            throw new JsonException("Grid point changed within a pinned forecast.");
                        grid = point;
                        var p = f.GetProperty("properties");
                        double? Celsius(string name) => p.Number(name) is { } k ? k - 273.15 : null;
                        var sourceTime = p.Text("step");
                        var instant = Wire.Time(sourceTime);
                        if (
                            instant < requestStart
                            || instant > requestEnd
                            || !run.Times.Contains(instant)
                        )
                            throw new JsonException(
                                "Forecast returned a valid time outside the pinned run/request."
                            );
                        samples.Add(
                            new(
                                instant,
                                metrics.HasFlag(WeatherMetrics.Temperature)
                                    ? Celsius("temperature-2m")
                                    : null,
                                metrics.HasFlag(WeatherMetrics.Temperature)
                                    ? Celsius("temperature-2m-minimum")
                                    : null,
                                metrics.HasFlag(WeatherMetrics.Temperature)
                                    ? Celsius("temperature-2m-maximum")
                                    : null,
                                sourceTime,
                                p.Clone()
                            )
                        );
                    }
                    var result = EvaluateDay(day, samples, run.Initialization);
                    return new ForecastWeather(
                        run,
                        coordinate,
                        grid,
                        samples.OrderBy(x => x.Time).ToArray(),
                        result,
                        transport.Options.TimeProvider.GetUtcNow(),
                        !metrics.HasFlag(WeatherMetrics.Temperature) || result.Complete
                            ? []
                            :
                            [
                                "Partial/unavailable forecast day: extrema cover only returned preceding-hour intervals, not a complete day.",
                            ]
                    );
                });
            }
            catch (DmiApiException ex)
                when (restart == 0
                    && ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone
                ) { }
        }
    }

    public Task<JsonElement> GetPointAsync(
        string runId,
        Coordinate coordinate,
        DateTimeOffset from,
        DateTimeOffset to,
        IEnumerable<string> parameters,
        CancellationToken cancellationToken = default
    ) =>
        transport.GetAsync(
            transport.Url(
                Collection + "/instances/" + Uri.EscapeDataString(runId) + "/position",
                (
                    "coords",
                    FormattableString.Invariant(
                        $"POINT({coordinate.Longitude} {coordinate.Latitude})"
                    )
                ),
                ("crs", "crs84"),
                ("f", "GeoJSON"),
                ("parameter-name", string.Join(",", parameters)),
                ("datetime", DmiTransport.Instant(from) + "/" + DmiTransport.Instant(to))
            ),
            cancellationToken
        );

    public static ForecastDay EvaluateDay(
        DateOnly day,
        IEnumerable<ForecastSample> samples,
        DateTimeOffset initialization
    )
    {
        var start = WeatherDates.Midnight(day);
        var end = WeatherDates.Midnight(day.AddDays(1));
        var expected = (int)(end - start).TotalHours;
        var rows = samples
            .Where(x => x.Time > start && x.Time <= end && x.Time > initialization)
            .ToArray();
        var groups = rows.GroupBy(x => x.Time).ToArray();
        var usable = groups
            .Where(g => g.Count() == 1 && g.Key.UtcTicks % TimeSpan.TicksPerHour == 0)
            .Select(g => g.Single())
            .Where(x => x.Minimum != null && x.Maximum != null && x.Minimum <= x.Maximum)
            .ToArray();
        var complete =
            usable.Length == expected && groups.Length == expected && rows.Length == expected;
        return new(
            day,
            usable.Select(x => x.Minimum).DefaultIfEmpty().Min(),
            usable.Select(x => x.Maximum).DefaultIfEmpty().Max(),
            expected,
            usable.Length,
            complete,
            "Preceding-hour 2 m interval extrema; Kelvin minus 273.15; endpoints (local midnight, next midnight]."
        );
    }
}
