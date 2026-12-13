using System.Reflection;
using DMI.Cli.Caching;
using DMI.Cli.Commands;
using DMI.Cli.Configuration;
using DMI.Cli.Output;
using DMI.Core;
using Microsoft.Extensions.DependencyInjection;
using Spectre.Console;
using Spectre.Console.Cli;

namespace DMI.Cli;

public static class CliApplication
{
    public static async Task<int> RunAsync(
        string[] args,
        HttpClient http,
        string configDirectory,
        string cacheDirectory,
        TextWriter stdout,
        TextWriter stderr,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default,
        ResponseCache? cache = null
    )
    {
        var clock = timeProvider ?? TimeProvider.System;
        var json =
            args.Contains("--json")
            || args.Contains("--format=json")
            || args.Zip(args.Skip(1)).Any(x => x.First == "--format" && x.Second == "json");
        var machine = json || args.Any(x => x is "--format=csv" or "csv");
        using var buffer = new StringWriter();
        var console = AnsiConsole.Create(
            new AnsiConsoleSettings
            {
                Ansi = machine ? AnsiSupport.No : AnsiSupport.Detect,
                // CI enrichers can re-enable ANSI even when it was explicitly disabled.
                Enrichment = new ProfileEnrichment { UseDefaultEnrichers = !machine },
                Interactive = InteractionSupport.No,
                Out = new AnsiConsoleOutput(machine ? buffer : stdout),
            }
        );
        var output = new CommandOutput(stdout, stderr, console)
        {
            Format = json ? "json" : "table",
        };
        var runtime = new CliRuntime(
            http,
            new LocalStore(configDirectory),
            cacheDirectory,
            output,
            clock,
            cache
        );
        var app = new CommandApp(new Registrar(runtime));
        app.Configure(c =>
        {
            c.SetApplicationName("dmi");
            c.SetApplicationCulture(System.Globalization.CultureInfo.InvariantCulture);
            c.SetApplicationVersion(
                typeof(CliApplication)
                    .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
                    .InformationalVersion.Split('+')[0]
            );
            c.ConfigureConsole(console);
            c.SetHelpProvider(new CliHelpProvider(c.Settings));
            c.Settings.MaximumIndirectExamples = 0;
            c.Settings.ValidateExamples = true;
            c.AddExample("location", "set", "home", "--lat", "55.6761", "--lon", "12.5683");
            c.AddExample("history", "--location", "home", "--date", "yesterday");
            c.AddExample("forecast", "--location", "home", "--days", "5");
            c.PropagateExceptions();
            c.AddCommand<HistoryCommand>("history")
                .WithDescription(
                    "Read official DMI daily climate records for completed dates, with optional range summaries."
                )
                .WithExample("history", "--location", "home", "--date", "yesterday")
                .WithExample(
                    "history",
                    "--station",
                    "06180",
                    "--last-days",
                    "7",
                    "--metrics",
                    "temperature,precipitation",
                    "--summary"
                )
                .WithExample(
                    "history",
                    "--location",
                    "home",
                    "--from",
                    "2025-01-01",
                    "--to",
                    "2025-01-31",
                    "--format",
                    "csv",
                    "--output",
                    "january.csv"
                );
            c.AddCommand<StationsCommand>("stations")
                .WithDescription(
                    "Find DMI stations by location, date, and advertised climate metrics or temperature observations."
                )
                .WithExample(
                    "stations",
                    "--lat",
                    "55.6761",
                    "--lon",
                    "12.5683",
                    "--date",
                    "yesterday",
                    "--metrics",
                    "temperature,precipitation"
                )
                .WithExample(
                    "stations",
                    "--location",
                    "home",
                    "--source",
                    "observations",
                    "--json"
                );
            c.AddCommand<NowCommand>("now")
                .WithDescription(
                    "Show the latest measured DMI station temperature, observation time, and age; warn if stale."
                )
                .WithExample("now", "--location", "home")
                .WithExample(
                    "now",
                    "--station",
                    "06180",
                    "--stale-after",
                    "15",
                    "--require-complete",
                    "--json"
                );
            c.AddCommand<ObservationsCommand>("observations")
                .WithDescription(
                    "Read measured DMI temperature samples and sampled extrema for today so far or the trailing 24 hours."
                )
                .WithExample("observations", "--location", "home", "--today")
                .WithExample("observations", "--station", "06180", "--last", "24h", "--json");
            c.AddCommand<ForecastCommand>("forecast")
                .WithDescription(
                    "Get an Open-Meteo daily outlook or hourly weather forecast for coordinates; free API is non-commercial only."
                )
                .WithExample("forecast", "--location", "home", "--days", "5")
                .WithExample(
                    "forecast",
                    "--lat",
                    "55.6761",
                    "--lon",
                    "12.5683",
                    "--tomorrow",
                    "--hourly",
                    "--metrics",
                    "temperature,wind",
                    "--json"
                );
            c.AddBranch("location", l =>
            {
                l.SetDescription(
                    "Save named coordinates and optional DMI station preferences; choose a default for weather commands."
                );
                l.AddExample("location", "list");
                l.AddExample("location", "default", "home");
                l.AddCommand<LocationSet>("set")
                    .WithDescription(
                        "Create or replace a saved location with coordinates and optional climate/observation station IDs."
                    )
                    .WithExample("location", "set", "home", "--lat", "55.6761", "--lon", "12.5683")
                    .WithExample(
                        "location",
                        "set",
                        "home",
                        "--lat",
                        "55.6761",
                        "--lon",
                        "12.5683",
                        "--climate-station",
                        "06180",
                        "--observation-station",
                        "06180"
                    );
                l.AddCommand<LocationList>("list")
                    .WithDescription(
                        "List saved locations, coordinates, and station preferences; JSON metadata identifies the default."
                    )
                    .WithExample("location", "list")
                    .WithExample("location", "list", "--json");
                l.AddCommand<LocationRemove>("remove")
                    .WithDescription(
                        "Delete a saved location; also clear the default if it points to that location."
                    )
                    .WithExample("location", "remove", "home");
                l.AddCommand<LocationDefault>("default")
                    .WithDescription(
                        "Use an existing saved location when weather commands omit an explicit location or station."
                    )
                    .WithExample("location", "default", "home");
            });
            c.AddBranch("cache", l =>
            {
                l.SetDescription(
                    "Manage locally cached API responses without changing saved locations."
                );
                l.AddExample("cache", "clear");
                l.AddCommand<CacheClear>("clear")
                    .WithDescription(
                        "Delete cached JSON responses so subsequent weather requests fetch fresh data."
                    )
                    .WithExample("cache", "clear")
                    .WithExample("cache", "clear", "--json");
            });
        });
        try
        {
            var code = await app.RunAsync(args, cancellationToken);
            if (!output.Written && code != 0)
                return output.Failure(
                    2,
                    "invalid_arguments",
                    "Invalid command or arguments. See dmi --help."
                );
            if (!output.Written && machine)
                return await output.DataAsync(
                    new { text = buffer.ToString() },
                    new { schemaVersion = "1.0" },
                    [],
                    ct: cancellationToken
                );
            return code;
        }
        catch (OperationCanceledException)
        {
            return output.Failure(130, "cancelled", "Operation cancelled.");
        }
        catch (Exception ex)
            when (ex
                    is CommandRuntimeException
                        or ArgumentException
                        or FormatException
                        or OverflowException
            )
        {
            return output.Failure(2, "invalid_arguments", ex.Message);
        }
        catch (OpenMeteoApiException ex)
        {
            return output.Failure(1, "api_error", ex.Message);
        }
        catch (DmiApiException ex)
        {
            return output.Failure(1, "api_error", ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return output.Failure(3, "no_data", ex.Message);
        }
        catch (Exception ex)
            when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            return output.Failure(1, "local_or_network_error", ex.Message);
        }
    }

    private sealed class Registrar(CliRuntime runtime) : ITypeRegistrar
    {
        private readonly ServiceCollection services = new();

        public void Register(Type service, Type implementation) =>
            services.AddSingleton(service, implementation);

        public void RegisterInstance(Type service, object implementation) =>
            services.AddSingleton(service, implementation);

        public void RegisterLazy(Type service, Func<object> factory) =>
            services.AddSingleton(service, _ => factory());

        public ITypeResolver Build()
        {
            services.AddSingleton(runtime);
            return new Resolver(services.BuildServiceProvider());
        }
    }

    private sealed class Resolver(ServiceProvider provider) : ITypeResolver, IDisposable
    {
        public object? Resolve(Type? type) => type == null ? null : provider.GetService(type);

        public void Dispose() => provider.Dispose();
    }
}
