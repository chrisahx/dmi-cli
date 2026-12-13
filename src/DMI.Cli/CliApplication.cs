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
            c.PropagateExceptions();
            c.AddCommand<HistoryCommand>("history")
                .WithDescription("Official daily historical temperature and range summary.");
            c.AddCommand<StationsCommand>("stations")
                .WithDescription("Discover capable climate or observation stations.");
            c.AddCommand<NowCommand>("now")
                .WithDescription(
                    "Latest measured temperature; default stale threshold 30 minutes."
                );
            c.AddCommand<ObservationsCommand>("observations")
                .WithDescription("Today's observations so far or exact trailing 24 hours.");
            c.AddCommand<ForecastCommand>("forecast")
                .WithDescription("Today/tomorrow within one pinned DINI model run.");
            c.AddBranch("location", l =>
            {
                l.AddCommand<LocationSet>("set");
                l.AddCommand<LocationList>("list");
                l.AddCommand<LocationRemove>("remove");
                l.AddCommand<LocationDefault>("default");
            });
            c.AddBranch("cache", l => l.AddCommand<CacheClear>("clear"));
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
