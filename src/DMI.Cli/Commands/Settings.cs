using System.ComponentModel;
using Spectre.Console.Cli;

namespace DMI.Cli.Commands;

public class OutputSettings : CommandSettings
{
    [CommandOption("--format <FORMAT>"), Description("table, json or csv")]
    public string? Format { get; set; }

    [CommandOption("--json"), Description("JSON output (alias for --format json)")]
    public bool Json { get; set; }

    [
        CommandOption("--output <FILE>"),
        Description("Write JSON/CSV to a file; CSV includes a metadata sidecar")
    ]
    public string? Output { get; set; }
}

// The shared request shape keeps execution separate from command-specific parser surfaces.
// Only overridden options carry attributes on commands where they are meaningful.
public class WeatherSettings : OutputSettings
{
    [CommandOption("--location <NAME>")]
    public string? Location { get; set; }

    [CommandOption("--lat <LATITUDE>")]
    public double? Latitude { get; set; }

    [CommandOption("--lon <LONGITUDE>")]
    public double? Longitude { get; set; }

    [CommandOption("--station <ID>")]
    public string? Station { get; set; }

    [CommandOption("--require-complete"), Description("Return exit 3 for partial/unknown coverage")]
    public bool RequireComplete { get; set; }

    [CommandOption("--refresh"), Description("Bypass cached responses")]
    public bool Refresh { get; set; }

    [CommandOption("--no-cache"), Description("Disable cache reads and writes")]
    public bool NoCache { get; set; }

    [
        CommandOption("--allow-stale"),
        Description("Allow explicit stale fallback on network/server failure")
    ]
    public bool AllowStale { get; set; }
    public virtual string? Date { get; set; }
    public virtual int? Year { get; set; }
    public virtual bool LastYear { get; set; }
    public virtual int? LastDays { get; set; }
    public virtual string? From { get; set; }
    public virtual string? To { get; set; }
    public virtual bool Today { get; set; }
    public virtual bool Tomorrow { get; set; }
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
        CommandOption("--date <DATE>"),
        Description("YYYY-MM-DD or yesterday (completed local climate day)")
    ]
    public override string? Date { get; set; }

    [CommandOption("--year <YEAR>"), Description("Completed calendar year")]
    public override int? Year { get; set; }

    [CommandOption("--last-year"), Description("One calendar year ago through yesterday")]
    public override bool LastYear { get; set; }

    [CommandOption("--last-days <DAYS>"), Description("Previous N completed local days")]
    public override int? LastDays { get; set; }

    [CommandOption("--from <DATE>")]
    public override string? From { get; set; }

    [CommandOption("--to <DATE>")]
    public override string? To { get; set; }

    [CommandOption("--summary")]
    public override bool Summary { get; set; }
}

public sealed class StationsSettings : WeatherSettings
{
    [CommandOption("--date <DATE>")]
    public override string? Date { get; set; }

    [CommandOption("--source <SOURCE>"), Description("climate (default) or observations")]
    public override string? Source { get; set; }
}

public sealed class NowSettings : WeatherSettings
{
    [CommandOption("--stale-after <MINUTES>"), DefaultValue(30)]
    public override int StaleAfter { get; set; } = 30;
}

public sealed class ObservationsSettings : WeatherSettings
{
    [CommandOption("--today"), Description("Observed so far, local midnight to now")]
    public override bool Today { get; set; }

    [CommandOption("--last <DURATION>"), Description("24h: exact trailing 24-hour window")]
    public override string? Last { get; set; }
}

public sealed class ForecastSettings : WeatherSettings
{
    [CommandOption("--today")]
    public override bool Today { get; set; }

    [CommandOption("--tomorrow")]
    public override bool Tomorrow { get; set; }

    [CommandOption("--daily")]
    public override bool Daily { get; set; }

    [CommandOption("--hourly"), Description("Hourly detail (default)")]
    public override bool Hourly { get; set; }
}

public class LocationSettings : OutputSettings
{
    [CommandArgument(0, "[NAME]")]
    public string? Name { get; set; }

    [CommandOption("--lat <LATITUDE>")]
    public double? Latitude { get; set; }

    [CommandOption("--lon <LONGITUDE>")]
    public double? Longitude { get; set; }

    [CommandOption("--climate-station <ID>")]
    public string? ClimateStation { get; set; }

    [CommandOption("--observation-station <ID>")]
    public string? ObservationStation { get; set; }
}
