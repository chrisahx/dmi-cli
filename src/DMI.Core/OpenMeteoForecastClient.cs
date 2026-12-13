using System.Globalization;
using System.Text.Json;
using DMI.Core.Http;
using DMI.Core.Models;
using DMI.Core.Weather;

namespace DMI.Core;

public sealed record OpenMeteoForecastRequest(
    Coordinate Coordinate,
    DateOnly From,
    DateOnly To,
    WeatherMetrics Metrics = WeatherMetrics.All,
    bool Hourly = false
);

public sealed record OpenMeteoForecastPeriod(
    DateOnly Date,
    DateTimeOffset? Time,
    int? WeatherCode,
    string Conditions,
    IReadOnlyDictionary<string, WeatherField> Fields,
    DateTimeOffset? Sunrise = null,
    DateTimeOffset? Sunset = null
)
{
    public bool Complete =>
        WeatherCode != null && Fields.Values.All(f => f.Status == WeatherFieldStatus.Complete);
}

public sealed record OpenMeteoForecastResult(
    Coordinate RequestedCoordinate,
    Coordinate GridCoordinate,
    DateOnly From,
    DateOnly To,
    string Timezone,
    DateTimeOffset RetrievedAt,
    IReadOnlyList<OpenMeteoForecastPeriod> Periods,
    IReadOnlyList<string> Warnings
)
{
    public string Provider => "Open-Meteo";
    public string SourceUrl => "https://open-meteo.com/";
    public string License => "CC BY 4.0";
    public bool Complete => Periods.Count > 0 && Periods.All(p => p.Complete);
    public bool Usable =>
        Periods.Any(p => p.WeatherCode != null || p.Fields.Values.Any(f => f.Value != null));
}

/// <summary>Public, keyless, non-commercial Open-Meteo Forecast API. No model run is implied.</summary>
public sealed class OpenMeteoForecastClient(HttpClient http, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById(
        "Europe/Copenhagen"
    );

    private static string Date(DateOnly date) =>
        date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static WeatherFieldDefinition Field(
        string name,
        WeatherMetrics metric,
        string variable,
        string unit,
        string method = "Provider forecast"
    ) => new(name, metric, variable, unit, method, method);

    public static IReadOnlyList<WeatherFieldDefinition> Definitions(bool hourly) =>
        hourly
            ?
            [
                Field("temperature_c", WeatherMetrics.Temperature, "temperature_2m", "°C"),
                Field(
                    "temperature_feels_like_c",
                    WeatherMetrics.Temperature,
                    "apparent_temperature",
                    "°C"
                ),
                Field("precipitation_mm", WeatherMetrics.Precipitation, "precipitation", "mm"),
                Field(
                    "precipitation_probability_pct",
                    WeatherMetrics.Precipitation,
                    "precipitation_probability",
                    "%"
                ),
                Field("wind_speed_ms", WeatherMetrics.Wind, "wind_speed_10m", "m/s"),
                Field("wind_gust_ms", WeatherMetrics.Wind, "wind_gusts_10m", "m/s"),
                Field("wind_direction_deg", WeatherMetrics.Wind, "wind_direction_10m", "°"),
                Field("humidity_pct", WeatherMetrics.Humidity, "relative_humidity_2m", "%"),
                Field(
                    "sunshine_hours",
                    WeatherMetrics.Sunshine,
                    "sunshine_duration",
                    "hours",
                    "Provider sunshine duration, seconds / 3600"
                ),
            ]
            :
            [
                Field("temperature_min_c", WeatherMetrics.Temperature, "temperature_2m_min", "°C"),
                Field("temperature_max_c", WeatherMetrics.Temperature, "temperature_2m_max", "°C"),
                Field(
                    "temperature_feels_like_min_c",
                    WeatherMetrics.Temperature,
                    "apparent_temperature_min",
                    "°C"
                ),
                Field(
                    "temperature_feels_like_max_c",
                    WeatherMetrics.Temperature,
                    "apparent_temperature_max",
                    "°C"
                ),
                Field("precipitation_mm", WeatherMetrics.Precipitation, "precipitation_sum", "mm"),
                Field(
                    "precipitation_probability_max_pct",
                    WeatherMetrics.Precipitation,
                    "precipitation_probability_max",
                    "%",
                    "Maximum hourly precipitation probability, not whole-day event probability"
                ),
                Field("wind_speed_max_ms", WeatherMetrics.Wind, "wind_speed_10m_max", "m/s"),
                Field("wind_gust_max_ms", WeatherMetrics.Wind, "wind_gusts_10m_max", "m/s"),
                Field(
                    "wind_direction_deg",
                    WeatherMetrics.Wind,
                    "wind_direction_10m_dominant",
                    "°"
                ),
                Field(
                    "sunshine_hours",
                    WeatherMetrics.Sunshine,
                    "sunshine_duration",
                    "hours",
                    "Provider sunshine duration, seconds / 3600"
                ),
            ];

    public static Uri BuildUri(OpenMeteoForecastRequest request)
    {
        if (request.To < request.From || request.To.DayNumber - request.From.DayNumber >= 7)
            throw new ArgumentException("Forecast range must contain 1–7 dates.");
        if (request.Metrics == 0 || (request.Metrics & ~WeatherMetrics.All) != 0)
            throw new ArgumentException("Invalid forecast metrics.");
        var variables = Definitions(request.Hourly)
            .Where(f => request.Metrics.HasFlag(f.Metric))
            .Select(f => f.Parameter)
            .Prepend("weather_code")
            .ToList();
        if (!request.Hourly && request.Metrics.HasFlag(WeatherMetrics.Sunshine))
            variables.AddRange(["sunrise", "sunset"]);
        var humidity = !request.Hourly && request.Metrics.HasFlag(WeatherMetrics.Humidity);
        // Provider boundaries use the current fixed offset. Pad hourly requests, then filter by actual local instants.
        var padded = request.Hourly || humidity;
        var query = new Dictionary<string, string>
        {
            ["latitude"] = request.Coordinate.Latitude.ToString("R", CultureInfo.InvariantCulture),
            ["longitude"] = request.Coordinate.Longitude.ToString(
                "R",
                CultureInfo.InvariantCulture
            ),
            ["temperature_unit"] = "celsius",
            ["wind_speed_unit"] = "ms",
            ["precipitation_unit"] = "mm",
            ["timezone"] = "Europe/Copenhagen",
            ["timeformat"] = "unixtime",
            ["start_date"] = Date(request.From.AddDays(padded ? -1 : 0)),
            ["end_date"] = Date(request.To.AddDays(padded ? 1 : 0)),
            [request.Hourly ? "hourly" : "daily"] = string.Join(',', variables),
        };
        if (humidity)
            query["hourly"] = "relative_humidity_2m";
        return new(
            "https://api.open-meteo.com/v1/forecast?"
                + string.Join(
                    '&',
                    query.Select(p =>
                        Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)
                    )
                )
        );
    }

    public async Task<OpenMeteoForecastResult> GetForecastAsync(
        OpenMeteoForecastRequest request,
        CancellationToken ct = default
    )
    {
        var uri = BuildUri(request);
        var root = await new JsonTransport(
            http,
            new DmiClientOptions
            {
                BaseUri = new("https://api.open-meteo.com/"),
                TimeProvider = clock,
            },
            "Open-Meteo",
            true
        )
            .GetAsync(uri, ct)
            .ConfigureAwait(false);
        return Parse(root, request, uri, clock.GetUtcNow());
    }

    // Also used before admitting HTTP responses to the CLI cache.
    public static bool IsValidResponse(string body, Uri uri)
    {
        try
        {
            var q = uri
                .Query.TrimStart('?')
                .Split('&')
                .Select(p => p.Split('=', 2))
                .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1]));
            using var doc = JsonDocument.Parse(body);
            ValidateBlock(doc.RootElement, "daily", q.GetValueOrDefault("daily")?.Split(',') ?? []);
            ValidateBlock(
                doc.RootElement,
                "hourly",
                q.GetValueOrDefault("hourly")?.Split(',') ?? []
            );
            ValidateHeader(doc.RootElement);
            if (q.ContainsKey("daily"))
            {
                var offset = doc.RootElement.GetProperty("utc_offset_seconds").GetInt32();
                foreach (
                    var time in doc
                        .RootElement.GetProperty("daily")
                        .GetProperty("time")
                        .EnumerateArray()
                )
                    if (
                        DateTimeOffset
                            .FromUnixTimeSeconds(time.GetInt64())
                            .AddSeconds(offset)
                            .TimeOfDay != TimeSpan.Zero
                    )
                        return false;
            }
            return true;
        }
        catch (Exception ex)
            when (ex
                    is JsonException
                        or InvalidOperationException
                        or KeyNotFoundException
                        or ArgumentException
                        or FormatException
                        or OverflowException
            )
        {
            return false;
        }
    }

    private static void ValidateHeader(JsonElement root)
    {
        _ = new Coordinate(
            root.GetProperty("latitude").GetDouble(),
            root.GetProperty("longitude").GetDouble()
        );
        if (root.GetProperty("timezone").GetString() != "Europe/Copenhagen")
            throw new JsonException("Unexpected timezone.");
        var offset = root.GetProperty("utc_offset_seconds").GetInt32();
        if (offset is not (3600 or 7200))
            throw new JsonException("Unexpected Copenhagen offset.");
    }

    private static void ValidateBlock(JsonElement root, string name, IEnumerable<string> requested)
    {
        var variables = requested.ToArray();
        if (variables.Length == 0)
            return;
        var block = root.GetProperty(name);
        var units = root.GetProperty(name + "_units");
        if (units.GetProperty("time").GetString() != "unixtime")
            throw new JsonException("Expected Unix time.");
        var times = block.GetProperty("time");
        if (times.ValueKind != JsonValueKind.Array)
            throw new JsonException("Expected time array.");
        long? previous = null;
        foreach (var time in times.EnumerateArray())
        {
            var value = time.GetInt64();
            _ = DateTimeOffset.FromUnixTimeSeconds(value);
            if (previous != null && value <= previous)
                throw new JsonException("Duplicate or unordered timestamps.");
            if (name == "hourly" && value % 3600 != 0)
                throw new JsonException("Non-hourly timestamp.");
            previous = value;
        }
        foreach (var variable in variables)
        {
            var expected = variable switch
            {
                "weather_code" => "wmo code",
                "sunrise" or "sunset" => "unixtime",
                "sunshine_duration" => "s",
                _ when variable.Contains("temperature") => "°C",
                _ when variable.Contains("probability") || variable.Contains("humidity") => "%",
                _ when variable.Contains("direction") => "°",
                _ when variable.Contains("wind") => "m/s",
                _ => "mm",
            };
            if (units.GetProperty(variable).GetString() != expected)
                throw new JsonException($"Unexpected unit for {variable}.");
            var values = block.GetProperty(variable);
            if (
                values.ValueKind != JsonValueKind.Array
                || values.GetArrayLength() != times.GetArrayLength()
            )
                throw new JsonException($"Mismatched {variable} array.");
            foreach (var value in values.EnumerateArray())
            {
                if (value.ValueKind == JsonValueKind.Null)
                    continue;
                if (value.ValueKind != JsonValueKind.Number || !double.IsFinite(value.GetDouble()))
                    throw new JsonException($"Invalid {variable} value.");
                if (variable == "weather_code" && (!value.TryGetInt32(out var code) || code < 0))
                    throw new JsonException("Invalid weather code.");
                if (variable is "sunrise" or "sunset")
                    _ = DateTimeOffset.FromUnixTimeSeconds(value.GetInt64());
            }
        }
    }

    private static OpenMeteoForecastResult Parse(
        JsonElement root,
        OpenMeteoForecastRequest request,
        Uri uri,
        DateTimeOffset retrieved
    )
    {
        try
        {
            if (!IsValidResponse(root.GetRawText(), uri))
                throw new JsonException("Invalid fields, units, timestamps or array lengths.");
            var offset = root.GetProperty("utc_offset_seconds").GetInt32();
            var block = root.GetProperty(request.Hourly ? "hourly" : "daily");
            var times = block.GetProperty("time");
            double? Number(JsonElement b, string key, int index) =>
                b.GetProperty(key)[index] is var value && value.ValueKind != JsonValueKind.Null
                    ? value.GetDouble()
                    : null;
            var byDate = new Dictionary<DateOnly, int>();
            var byTime = new Dictionary<DateTimeOffset, int>();
            for (var i = 0; i < times.GetArrayLength(); i++)
            {
                var instant = DateTimeOffset.FromUnixTimeSeconds(times[i].GetInt64());
                if (request.Hourly)
                    byTime.Add(instant, i);
                else
                {
                    var label = instant.AddSeconds(offset);
                    if (label.TimeOfDay != TimeSpan.Zero)
                        throw new JsonException("Invalid daily timestamp.");
                    byDate.Add(DateOnly.FromDateTime(label.DateTime), i);
                }
            }
            var periods = new List<OpenMeteoForecastPeriod>();
            var warnings = new List<string>();
            for (var day = request.From; day <= request.To; day = day.AddDays(1))
            {
                var start = WeatherDates.Midnight(day);
                var end = WeatherDates.Midnight(day.AddDays(1));
                if (
                    TimeZoneInfo.ConvertTime(start, Zone).Offset
                        != TimeZoneInfo.ConvertTime(end, Zone).Offset
                    || TimeZoneInfo.ConvertTime(start, Zone).Offset.TotalSeconds != offset
                )
                    warnings.Add(
                        "Open-Meteo daily values use provider fixed-offset day boundaries; these may differ from Copenhagen calendar days across DST. Hourly times use DST-aware conversion."
                    );
                var instants = request.Hourly
                    ? Enumerable
                        .Range(0, (int)(end - start).TotalHours)
                        .Select(h => (DateTimeOffset?)start.AddHours(h))
                    : new DateTimeOffset?[] { null };
                foreach (var time in instants)
                {
                    var present = time is { } t
                        ? byTime.TryGetValue(t, out _)
                        : byDate.TryGetValue(day, out _);
                    var index = present ? (time is { } t2 ? byTime[t2] : byDate[day]) : -1;
                    var fields = new Dictionary<string, WeatherField>();
                    foreach (
                        var definition in Definitions(request.Hourly)
                            .Where(f => request.Metrics.HasFlag(f.Metric))
                    )
                    {
                        var value = present ? Number(block, definition.Parameter, index) : null;
                        if (definition.Name == "sunshine_hours")
                            value /= 3600;
                        fields[definition.Name] = new(
                            definition,
                            value,
                            value == null
                                ? WeatherFieldStatus.Missing
                                : WeatherFieldStatus.Complete,
                            new(1, present ? 1 : 0, value == null ? 0 : 1),
                            value == null ? "Provider value unavailable." : null
                        );
                    }
                    if (!request.Hourly && request.Metrics.HasFlag(WeatherMetrics.Humidity))
                    {
                        var hourly = root.GetProperty("hourly");
                        var ht = hourly.GetProperty("time");
                        var values = Enumerable
                            .Range(0, ht.GetArrayLength())
                            .Where(i =>
                            {
                                var instant = DateTimeOffset.FromUnixTimeSeconds(ht[i].GetInt64());
                                return instant >= start && instant < end;
                            })
                            .Select(i => Number(hourly, "relative_humidity_2m", i))
                            .ToArray();
                        var usable = values.OfType<double>().ToArray();
                        var expected = (int)(end - start).TotalHours;
                        foreach (var statistic in new[] { "mean", "min", "max" })
                        {
                            var definition = Field(
                                $"humidity_{statistic}_pct",
                                WeatherMetrics.Humidity,
                                "relative_humidity_2m",
                                "%",
                                $"{statistic} of available hourly samples in Copenhagen calendar day"
                            );
                            double? value =
                                usable.Length == 0 ? null
                                : statistic == "mean" ? usable.Average()
                                : statistic == "min" ? usable.Min()
                                : usable.Max();
                            fields[definition.Name] = new(
                                definition,
                                value,
                                usable.Length == expected ? WeatherFieldStatus.Complete
                                    : usable.Length == 0 ? WeatherFieldStatus.Missing
                                    : WeatherFieldStatus.Partial,
                                new(expected, values.Length, usable.Length),
                                usable.Length == expected
                                    ? null
                                    : "Incomplete hourly humidity samples."
                            );
                        }
                    }
                    var codeValue = present ? Number(block, "weather_code", index) : null;
                    if (codeValue is { } c && (c != Math.Truncate(c) || c < 0 || c > int.MaxValue))
                        throw new JsonException("Invalid weather code.");
                    var code = (int?)codeValue;
                    DateTimeOffset? Sun(string key) =>
                        present
                        && request.Metrics.HasFlag(WeatherMetrics.Sunshine)
                        && !request.Hourly
                        && Number(block, key, index) is { } seconds
                            ? TimeZoneInfo.ConvertTime(
                                DateTimeOffset.FromUnixTimeSeconds(checked((long)seconds)),
                                Zone
                            )
                            : null;
                    periods.Add(
                        new(
                            day,
                            time is { } utc ? TimeZoneInfo.ConvertTime(utc, Zone) : null,
                            code,
                            DescribeWeather(code),
                            fields,
                            Sun("sunrise"),
                            Sun("sunset")
                        )
                    );
                }
            }
            return new(
                request.Coordinate,
                new(
                    root.GetProperty("latitude").GetDouble(),
                    root.GetProperty("longitude").GetDouble()
                ),
                request.From,
                request.To,
                "Europe/Copenhagen",
                retrieved,
                periods,
                warnings.Distinct().ToArray()
            );
        }
        catch (Exception ex)
            when (ex
                    is JsonException
                        or InvalidOperationException
                        or KeyNotFoundException
                        or ArgumentException
                        or OverflowException
            )
        {
            throw new OpenMeteoApiException(
                "Open-Meteo returned a malformed forecast: " + ex.Message,
                requestUri: uri,
                inner: ex
            );
        }
    }

    public static string DescribeWeather(int? code) =>
        code switch
        {
            null => "Unavailable",
            0 => "Clear sky",
            1 => "Mainly clear",
            2 => "Partly cloudy",
            3 => "Overcast",
            45 => "Fog",
            48 => "Depositing rime fog",
            51 => "Light drizzle",
            53 => "Moderate drizzle",
            55 => "Dense drizzle",
            56 => "Light freezing drizzle",
            57 => "Dense freezing drizzle",
            61 => "Slight rain",
            63 => "Moderate rain",
            65 => "Heavy rain",
            66 => "Light freezing rain",
            67 => "Heavy freezing rain",
            71 => "Slight snow",
            73 => "Moderate snow",
            75 => "Heavy snow",
            77 => "Snow grains",
            80 => "Slight rain showers",
            81 => "Moderate rain showers",
            82 => "Violent rain showers",
            85 => "Slight snow showers",
            86 => "Heavy snow showers",
            95 => "Thunderstorm",
            96 => "Thunderstorm with slight hail",
            99 => "Thunderstorm with heavy hail",
            _ => $"Unknown WMO code {code}",
        };
}
