using Spectre.Console.Cli;

namespace DMI.Cli.Commands;

public sealed class HistoryCommand(CliRuntime runtime) : AsyncCommand<HistorySettings>
{
    public override Task<int> ExecuteAsync(
        CommandContext context,
        HistorySettings settings,
        CancellationToken cancellationToken
    ) => runtime.WeatherAsync("history", settings, cancellationToken);
}

public sealed class StationsCommand(CliRuntime runtime) : AsyncCommand<StationsSettings>
{
    public override Task<int> ExecuteAsync(
        CommandContext context,
        StationsSettings settings,
        CancellationToken cancellationToken
    ) => runtime.WeatherAsync("stations", settings, cancellationToken);
}

public sealed class NowCommand(CliRuntime runtime) : AsyncCommand<NowSettings>
{
    public override Task<int> ExecuteAsync(
        CommandContext context,
        NowSettings settings,
        CancellationToken cancellationToken
    ) => runtime.WeatherAsync("now", settings, cancellationToken);
}

public sealed class ObservationsCommand(CliRuntime runtime) : AsyncCommand<ObservationsSettings>
{
    public override Task<int> ExecuteAsync(
        CommandContext context,
        ObservationsSettings settings,
        CancellationToken cancellationToken
    ) => runtime.WeatherAsync("observations", settings, cancellationToken);
}

public sealed class ForecastCommand(CliRuntime runtime) : AsyncCommand<ForecastSettings>
{
    public override Task<int> ExecuteAsync(
        CommandContext context,
        ForecastSettings settings,
        CancellationToken cancellationToken
    ) => runtime.WeatherAsync("forecast", settings, cancellationToken);
}

public sealed class LocationSet(CliRuntime runtime) : AsyncCommand<LocationSettings>
{
    public override Task<int> ExecuteAsync(
        CommandContext context,
        LocationSettings settings,
        CancellationToken cancellationToken
    ) => runtime.LocationAsync("set", settings, cancellationToken);
}

public sealed class LocationList(CliRuntime runtime) : AsyncCommand<LocationSettings>
{
    public override Task<int> ExecuteAsync(
        CommandContext context,
        LocationSettings settings,
        CancellationToken cancellationToken
    ) => runtime.LocationAsync("list", settings, cancellationToken);
}

public sealed class LocationRemove(CliRuntime runtime) : AsyncCommand<LocationSettings>
{
    public override Task<int> ExecuteAsync(
        CommandContext context,
        LocationSettings settings,
        CancellationToken cancellationToken
    ) => runtime.LocationAsync("remove", settings, cancellationToken);
}

public sealed class LocationDefault(CliRuntime runtime) : AsyncCommand<LocationSettings>
{
    public override Task<int> ExecuteAsync(
        CommandContext context,
        LocationSettings settings,
        CancellationToken cancellationToken
    ) => runtime.LocationAsync("default", settings, cancellationToken);
}

public sealed class CacheClear(CliRuntime runtime) : AsyncCommand<OutputSettings>
{
    public override Task<int> ExecuteAsync(
        CommandContext context,
        OutputSettings settings,
        CancellationToken cancellationToken
    ) => runtime.ClearCacheAsync(settings, cancellationToken);
}
