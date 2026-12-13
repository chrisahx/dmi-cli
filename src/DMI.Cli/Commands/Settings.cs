using System.ComponentModel;
using Spectre.Console.Cli;

namespace DMI.Cli.Commands;

public class OutputSettings : CommandSettings
{
    [
        CommandOption("--format <FORMAT>"),
        Description("Output format: table (default), json success/error envelope, or csv rows.")
    ]
    public string? Format { get; set; }

    [
        CommandOption("--json"),
        Description(
            "Emit a JSON success/error envelope without ANSI; alias for --format json. Help text is in data.text."
        )
    ]
    public bool Json { get; set; }

    [
        CommandOption("--output <FILE>"),
        Description(
            "Write JSON/CSV to FILE instead of stdout; requires JSON or CSV format. CSV also writes FILE.meta.json."
        )
    ]
    public string? Output { get; set; }
}

// The shared request shape keeps execution separate from command-specific parser surfaces.
// Only overridden options carry attributes on commands where they are meaningful.
public class WeatherSettings : OutputSettings
{
    [
        CommandOption("--location <NAME>"),
        Description(
            "Saved name from dmi location list; conflicts with --lat/--lon. Otherwise uses the saved default."
        )
    ]
    public string? Location { get; set; }

    [
        CommandOption("--lat <LATITUDE>"),
        Description(
            "Latitude in decimal degrees, -90 to 90; requires --lon. Required for location set."
        )
    ]
    public double? Latitude { get; set; }

    [
        CommandOption("--lon <LONGITUDE>"),
        Description(
            "Longitude in decimal degrees, -180 to 180; requires --lat. Required for location set."
        )
    ]
    public double? Longitude { get; set; }

    [
        CommandOption("--station <ID>"),
        Description(
            "Pin a DMI station ID from dmi stations, preserving leading zeros. Overrides saved station preferences; not valid for forecast."
        )
    ]
    public string? Station { get; set; }

    [
        CommandOption("--require-complete"),
        Description(
            "Return exit 3 for partial/unknown coverage, unavailable requested fields, or stale now samples."
        )
    ]
    public bool RequireComplete { get; set; }

    [
        CommandOption("--refresh"),
        Description(
            "Fetch fresh responses instead of reading cache; still writes cache. Conflicts with --no-cache."
        )
    ]
    public bool Refresh { get; set; }

    [
        CommandOption("--no-cache"),
        Description(
            "Disable cache reads and writes for this request; conflicts with --refresh and --allow-stale."
        )
    ]
    public bool NoCache { get; set; }

    [
        CommandOption("--allow-stale"),
        Description(
            "Allow expired cached responses on network/server failure, with warnings; conflicts with --no-cache."
        )
    ]
    public bool AllowStale { get; set; }
    public virtual string? Metrics { get; set; }
    public virtual string? Date { get; set; }
    public virtual int? Year { get; set; }
    public virtual bool LastYear { get; set; }
    public virtual int? LastDays { get; set; }
    public virtual string? From { get; set; }
    public virtual string? To { get; set; }
    public virtual bool Today { get; set; }
    public virtual bool Tomorrow { get; set; }
    public virtual int? Days { get; set; }
    public virtual string? Last { get; set; }
    public virtual bool Summary { get; set; }
    public virtual bool Daily { get; set; }
    public virtual bool Hourly { get; set; }
    public virtual string? Source { get; set; }
    public virtual int StaleAfter { get; set; } = 30;
}

public sealed class HistorySettings : WeatherSettings
{
    [
        CommandOption("--metrics <METRICS>"),
        Description(
            "Comma-separated groups: temperature,precipitation,wind,humidity,sunshine; or all (default). For stations, climate source only."
        )
    ]
    public override string? Metrics { get; set; }

    [
        CommandOption("--date <DATE>"),
        Description(
            "One completed Europe/Copenhagen date: YYYY-MM-DD or yesterday. Excludes other date selectors."
        )
    ]
    public override string? Date { get; set; }

    [
        CommandOption("--year <YEAR>"),
        Description(
            "Full completed calendar year, e.g. 2025; cannot include today or combine with other date selectors."
        )
    ]
    public override int? Year { get; set; }

    [
        CommandOption("--last-year"),
        Description(
            "Rolling year through yesterday, not the previous calendar year; excludes other date selectors."
        )
    ]
    public override bool LastYear { get; set; }

    [
        CommandOption("--last-days <DAYS>"),
        Description(
            "Previous N completed Europe/Copenhagen dates through yesterday; N must be positive. Excludes other date selectors."
        )
    ]
    public override int? LastDays { get; set; }

    [
        CommandOption("--from <DATE>"),
        Description(
            "Inclusive start date, YYYY-MM-DD; requires --to. Excludes other date selectors."
        )
    ]
    public override string? From { get; set; }

    [
        CommandOption("--to <DATE>"),
        Description(
            "Inclusive end date, YYYY-MM-DD; requires --from, must not precede it, and must be before today."
        )
    ]
    public override string? To { get; set; }

    [
        CommandOption("--summary"),
        Description(
            "Show range-summary rows instead of daily rows in table/CSV; JSON includes both daily data and summaries."
        )
    ]
    public override bool Summary { get; set; }
}

public sealed class StationsSettings : WeatherSettings
{
    [
        CommandOption("--metrics <METRICS>"),
        Description(
            "Comma-separated groups: temperature,precipitation,wind,humidity,sunshine; or all (default). For stations, climate source only."
        )
    ]
    public override string? Metrics { get; set; }

    [
        CommandOption("--date <DATE>"),
        Description(
            "Station capability/validity date: YYYY-MM-DD or yesterday; defaults to today in Europe/Copenhagen."
        )
    ]
    public override string? Date { get; set; }

    [
        CommandOption("--source <SOURCE>"),
        Description(
            "Station catalog: climate (default) for daily metric capabilities, or observations for measured temperature."
        )
    ]
    public override string? Source { get; set; }
}

public sealed class NowSettings : WeatherSettings
{
    [
        CommandOption("--stale-after <MINUTES>"),
        DefaultValue(30),
        Description(
            "Positive observation-age threshold in minutes (default: 30); older samples warn, or return exit 3 with --require-complete."
        )
    ]
    public override int StaleAfter { get; set; } = 30;
}

public sealed class ObservationsSettings : WeatherSettings
{
    [
        CommandOption("--today"),
        Description(
            "Read samples from Europe/Copenhagen midnight to now; required unless --last 24h is used."
        )
    ]
    public override bool Today { get; set; }

    [
        CommandOption("--last <DURATION>"),
        Description(
            "Only supported value: 24h, an exact trailing 24-hour window; excludes --today."
        )
    ]
    public override string? Last { get; set; }
}

public sealed class ForecastSettings : WeatherSettings
{
    [
        CommandOption("--metrics <METRICS>"),
        Description(
            "Comma-separated groups: temperature,precipitation,wind,humidity,sunshine; or all (default). For stations, climate source only."
        )
    ]
    public override string? Metrics { get; set; }

    [
        CommandOption("--today"),
        Description(
            "Forecast for today in Europe/Copenhagen (default); excludes --tomorrow and --days."
        )
    ]
    public override bool Today { get; set; }

    [
        CommandOption("--tomorrow"),
        Description("Forecast for tomorrow in Europe/Copenhagen; excludes --today and --days.")
    ]
    public override bool Tomorrow { get; set; }

    [
        CommandOption("--days <DAYS>"),
        Description(
            "Forecast for 1–7 local dates including today; excludes --today and --tomorrow. Default: today only."
        )
    ]
    public override int? Days { get; set; }

    [
        CommandOption("--daily"),
        Description("Daily forecast outlook (default); mutually exclusive with --hourly.")
    ]
    public override bool Daily { get; set; }

    [
        CommandOption("--hourly"),
        Description(
            "Hourly forecast detail for selected local dates; mutually exclusive with --daily."
        )
    ]
    public override bool Hourly { get; set; }
}

public class LocationSettings : OutputSettings
{
    [
        CommandArgument(0, "[NAME]"),
        Description(
            "Saved location name: required for set, remove, and default; not accepted by list."
        )
    ]
    public string? Name { get; set; }

    [
        CommandOption("--lat <LATITUDE>"),
        Description(
            "Latitude in decimal degrees, -90 to 90; requires --lon. Required for location set."
        )
    ]
    public double? Latitude { get; set; }

    [
        CommandOption("--lon <LONGITUDE>"),
        Description(
            "Longitude in decimal degrees, -180 to 180; requires --lat. Required for location set."
        )
    ]
    public double? Longitude { get; set; }

    [
        CommandOption("--climate-station <ID>"),
        Description(
            "Optional climate station preference for history; location set only. Find IDs with dmi stations."
        )
    ]
    public string? ClimateStation { get; set; }

    [
        CommandOption("--observation-station <ID>"),
        Description(
            "Optional station preference for now/observations; location set only. Find IDs with dmi stations --source observations."
        )
    ]
    public string? ObservationStation { get; set; }
}
