using DMI.Core.Models;

namespace DMI.Core.Weather;

/// <summary>Fixed, evidence-gated contracts. See docs/WEATHER-FIELD-CONTRACTS.md.</summary>
public static class WeatherFields
{
    public static WeatherMetrics ParseMetrics(string? selection)
    {
        if (selection is null)
            return WeatherMetrics.All;
        var names = selection.Split(',').Select(x => x.Trim().ToLowerInvariant()).ToArray();
        if (names.Length == 1 && names[0] == "all")
            return WeatherMetrics.All;
        WeatherMetrics result = 0;
        foreach (var name in names)
            result |= name switch
            {
                "temperature" => WeatherMetrics.Temperature,
                "precipitation" => WeatherMetrics.Precipitation,
                "wind" => WeatherMetrics.Wind,
                "humidity" => WeatherMetrics.Humidity,
                "sunshine" => WeatherMetrics.Sunshine,
                _ => throw new ArgumentException(
                    "Metrics must be temperature, precipitation, wind, humidity, sunshine, or all alone; empty names are invalid."
                ),
            };
        return result;
    }

    public static void Validate(WeatherMetrics metrics)
    {
        if (metrics == 0 || (metrics & ~WeatherMetrics.All) != 0)
            throw new ArgumentException("Select at least one known weather metric.");
    }

    public static IReadOnlyList<WeatherFieldDefinition> Historical { get; } =
        Array.AsReadOnly(
            new[]
            {
                new WeatherFieldDefinition(
                    "temperature_min_c",
                    WeatherMetrics.Temperature,
                    "min_temp",
                    "°C",
                    "DMI daily minimum",
                    "minimum",
                    2
                ),
                new WeatherFieldDefinition(
                    "temperature_max_c",
                    WeatherMetrics.Temperature,
                    "max_temp_w_date",
                    "°C",
                    "DMI daily maximum",
                    "maximum",
                    2
                ),
                new WeatherFieldDefinition(
                    "temperature_mean_c",
                    WeatherMetrics.Temperature,
                    "mean_temp",
                    "°C",
                    "DMI daily mean",
                    "mean of available daily means",
                    2
                ),
                new WeatherFieldDefinition(
                    "precipitation_mm",
                    WeatherMetrics.Precipitation,
                    "acc_precip",
                    "mm",
                    "DMI accumulated total precipitation; source from/to defines the day; -0.1 is trace, not an exact total",
                    "sum of available exact daily totals"
                ),
                new WeatherFieldDefinition(
                    "wind_mean_ms",
                    WeatherMetrics.Wind,
                    "mean_wind_speed",
                    "m/s",
                    "DMI average of hourly mean speeds",
                    "mean of available daily means",
                    10
                ),
                new WeatherFieldDefinition(
                    "wind_max_10min_ms",
                    WeatherMetrics.Wind,
                    "max_wind_speed_10min",
                    "m/s",
                    "DMI highest 10-minute mean; not a gust",
                    "maximum",
                    10
                ),
                new WeatherFieldDefinition(
                    "wind_direction_deg",
                    WeatherMetrics.Wind,
                    "mean_wind_dir",
                    "degrees true",
                    "DMI mean of components; direction from; 360 north, 0 calm",
                    "no range direction summary",
                    10
                ),
                new WeatherFieldDefinition(
                    "humidity_mean_pct",
                    WeatherMetrics.Humidity,
                    "mean_relative_hum",
                    "%",
                    "DMI average of hourly relative humidity",
                    "mean of available daily means",
                    2
                ),
                new WeatherFieldDefinition(
                    "humidity_min_pct",
                    WeatherMetrics.Humidity,
                    "min_relative_hum",
                    "%",
                    "DMI lowest hourly mean relative humidity",
                    "minimum",
                    2
                ),
                new WeatherFieldDefinition(
                    "humidity_max_pct",
                    WeatherMetrics.Humidity,
                    "max_relative_hum",
                    "%",
                    "Unresolved daily product",
                    "maximum",
                    2,
                    "DMI daily availability table says unavailable despite a daily calculation description; contract clarification required."
                ),
                new WeatherFieldDefinition(
                    "sunshine_hours",
                    WeatherMetrics.Sunshine,
                    "bright_sunshine",
                    "hours",
                    "DMI bright sunshine duration; daily hours, not hourly minutes; algorithm changed week 11 2026",
                    "sum of available exact daily totals"
                ),
            }
        );

    public static WeatherFieldStatus Status(WeatherCoverage coverage) =>
        coverage.Complete ? WeatherFieldStatus.Complete
        : coverage.Usable > 0 ? WeatherFieldStatus.Partial
        : WeatherFieldStatus.Missing;

    public static bool ValidNumber(WeatherFieldDefinition field, double value) =>
        double.IsFinite(value)
        && (
            field.Metric switch
            {
                WeatherMetrics.Precipitation => value >= 0,
                WeatherMetrics.Sunshine => value is >= 0 and <= 25,
                WeatherMetrics.Humidity => value is >= 0 and <= 100,
                WeatherMetrics.Wind when field.Name.Contains("direction") => value
                    is > 0
                        and <= 360,
                WeatherMetrics.Wind => value >= 0,
                _ => true,
            }
        );
}
