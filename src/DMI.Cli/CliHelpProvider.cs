using Spectre.Console;
using Spectre.Console.Cli;
using Spectre.Console.Cli.Help;
using Spectre.Console.Rendering;

namespace DMI.Cli;

// Keep summaries, options, and examples in Spectre's command model; add context as plain text.
internal sealed class CliHelpProvider(ICommandAppSettings settings) : HelpProvider(settings)
{
    private const string Location =
        "Select --location NAME, a --lat/--lon pair, or a DMI --station ID; otherwise the saved default is used. Coordinates select nearby capable stations, not measurements at the exact coordinate.\n";

    private static readonly IReadOnlyDictionary<(string? Group, string Command), string> Notes =
        new Dictionary<(string?, string), string>
        {
            [(null, "history")] =
                Location
                + "Choose exactly one date selector: --date, --year, --last-year, --last-days, or --from with --to. Bounds are inclusive Europe/Copenhagen dates and must end before today. --last-year is a rolling year through yesterday, not the previous calendar year.\n"
                + "All metric groups are requested by default. Missing or unsupported fields remain unavailable, never zero. --summary selects range-summary rows for table/CSV; JSON includes daily data and summaries. Use observations for today and forecast for future dates.",
            [(null, "stations")] =
                Location
                + "Defaults to climate stations for today's local date. Use --date yesterday or YYYY-MM-DD to inspect another date, and --metrics to select climate capabilities. --source observations looks for measured temperature support; it does not accept --metrics.\n"
                + "Advertised station capabilities are not proof that every requested value is available. Use a returned station ID with --station to pin subsequent requests.",
            [(null, "now")] =
                Location
                + "Reports measured temperature, not a forecast or an official daily climate statistic. Samples older than --stale-after (default: 30 minutes) produce a warning; --require-complete also returns exit 3 for stale samples. Missing temperature returns exit 3.",
            [(null, "observations")] =
                Location
                + "Choose exactly one of --today or --last 24h. Today runs from Europe/Copenhagen midnight to now; 24h is an exact trailing instant window, including across daylight-saving changes.\n"
                + "Extrema are computed from returned samples, not official daily climate extrema. Sampling completeness is unknown, so --require-complete returns exit 3 even when samples are available.",
            [(null, "forecast")] =
                "Requires --location NAME, a --lat/--lon pair, or a saved default with coordinates; --station is not supported.\n"
                + "Defaults to today's daily outlook and all metric groups. Choose at most one of --today, --tomorrow, or --days 1–7; --days includes today. --daily and --hourly are mutually exclusive. Dates use Europe/Copenhagen.\n"
                + "Forecasts come from Open-Meteo, not DMI observations or official climate records. The free endpoint is non-commercial only; commercial endpoint/key support is not implemented. Missing fields are not estimated or replaced with zero.",
            [("location", "set")] =
                "NAME, --lat, and --lon are required. Replaces the entire saved entry, including station preferences: omitted station options clear previous preferences. Does not select a default automatically; run dmi location default NAME.\n"
                + "Station IDs are optional preferences for history and observations/now respectively. Forecast always uses coordinates. Find station IDs with dmi stations.",
            [("location", "list")] =
                "Reads local configuration without an API request. Accepts no name or coordinate/station options. Use --json to inspect the saved default in meta.sourceIdentity.defaultLocation.",
            [("location", "remove")] =
                "Requires an existing NAME and accepts no coordinate/station options. Removes only local configuration, not cached responses or remote data. Removing the default leaves no default selected.",
            [("location", "default")] =
                "Requires an existing NAME and accepts no coordinate/station options. Save it first with dmi location set. Explicit --location, coordinates, or a standalone --station override the default on weather commands.",
            [("cache", "clear")] =
                "Deletes JSON response files in the cache directory without prompting. Saved locations and exported files are unchanged. DMI_CACHE_DIR overrides the cache directory. Use --refresh on a weather command to bypass cached responses for one request instead.",
        };

    public override IEnumerable<IRenderable> GetHeader(ICommandModel model, ICommandInfo? command)
    {
        if (command is null)
            yield return new Text(
                "Explore DMI historical climate records and measured temperatures, or get Open-Meteo weather forecasts. No API key is required.\n\n"
            );
        foreach (var item in base.GetHeader(model, command))
            yield return item;
    }

    public override IEnumerable<IRenderable> GetFooter(ICommandModel model, ICommandInfo? command)
    {
        foreach (var item in base.GetFooter(model, command))
            yield return item;

        if (command is null)
            yield return new Text(
                "\nUse dmi <command> --help or dmi <group> <command> --help for options, examples, and notes.\n"
                    + "Start with dmi location set home --lat 55.6761 --lon 12.5683, then dmi location default home.\n"
                    + "Use --json for a success/error envelope (help text is in data.text), or --format csv for export. --output FILE requires JSON or CSV; CSV also writes FILE.meta.json.\n"
                    + "Dates use Europe/Copenhagen. Missing values are not zero; inspect coverage and warnings. Exit codes: 0 success, 1 API/network/local error, 2 invalid arguments, 3 unavailable or required-complete data not satisfied, 130 cancelled.\n"
                    + "DMI_CONFIG_DIR and DMI_CACHE_DIR override local storage directories. Open-Meteo's free API is non-commercial only.\n"
            );
        else if (Notes.TryGetValue((command.Parent?.Name, command.Name), out var notes))
            yield return new Text($"\nNOTES:\n{notes}\n");
    }
}
