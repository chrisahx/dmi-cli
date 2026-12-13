using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using DMI.Cli;
using DMI.Cli.Configuration;
using DMI.Cli.Output;

namespace DMI.Tests.Cli;

public class CliTests
{
    private static async Task<(int Code, JsonElement Json, string Error)> Run(
        string[] args,
        HttpClient http,
        string path
    )
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await CliApplication.RunAsync(
            args,
            http,
            path,
            path + "/cache",
            stdout,
            stderr,
            new FixedClock(DateTimeOffset.Parse("2026-12-13T12:00:00Z"))
        );
        return (
            code,
            JsonSerializer.Deserialize<JsonElement>(stdout.ToString()),
            stderr.ToString()
        );
    }

    [Theory]
    [InlineData("history --station 06180 --date yesterday --year 2025 --json")]
    [InlineData("history --station 06180 --year 2026 --json")]
    [InlineData("history --lat 91 --lon 12 --date yesterday --json")]
    [InlineData("forecast --station 06180 --tomorrow --json")]
    [InlineData("now --location home --lat 55 --lon 12 --json")]
    [InlineData("now --station 06180 --json --format csv")]
    [InlineData("forecast --lat 55 --lon 12 --today --daily --hourly --json")]
    [InlineData("history --station 06180 --date yesterday --no-cache --refresh --json")]
    [InlineData("unknown --json")]
    [InlineData("history --unknown --json")]
    [InlineData("now --json")]
    public async Task InvalidArgumentsHaveStableEnvelopeAndNoNetwork(string command)
    {
        using var directory = new TemporaryDirectory();
        using var handler = new FakeHttp((_, _) => throw new Exception("Unexpected network"));
        using var http = new HttpClient(handler);
        var result = await Run(command.Split(' '), http, directory.Path);
        Assert.Equal(2, result.Code);
        Assert.Equal(
            "invalid_arguments",
            result.Json.GetProperty("error").GetProperty("code").GetString()
        );
        Assert.DoesNotContain("\u001b", result.Json.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task LocationsDefaultAndHistoricalJsonWorkWithFixtures()
    {
        using var directory = new TemporaryDirectory();
        using var handler = new FakeHttp(
            (r, _) =>
            {
                var root = JsonNode.Parse(
                    FakeHttp.Fixture(
                        r.RequestUri!.AbsolutePath.Contains("/station/items")
                            ? "climate-station"
                            : "climate-values"
                    )
                )!;
                root["links"] = new JsonArray();
                if (r.RequestUri.AbsolutePath.Contains("/station/items"))
                {
                    root["features"]![0]!["properties"]!["stationId"] = "06180";
                    root["features"]![0]!["properties"]!["validTo"] = null;
                }
                else
                {
                    var query = Uri.UnescapeDataString(r.RequestUri.Query);
                    var parameter =
                        query.Contains("max_temp_w_date") ? "max_temp_w_date"
                        : query.Contains("mean_temp") ? "mean_temp"
                        : "min_temp";
                    root["features"]![0]!["properties"]!["parameterId"] = parameter;
                    root["features"]![0]!["properties"]!["from"] =
                        "2025-01-04T00:00:00.001000+01:00";
                    root["features"]![0]!["properties"]!["to"] = "2025-01-05T00:00:00+01:00";
                    root["features"]!.AsArray().RemoveAt(1);
                }
                return FakeHttp.Json(root.ToJsonString());
            }
        );
        using var http = new HttpClient(handler);
        Assert.Equal(
            0,
            (
                await Run(
                    ["location", "set", "home", "--lat", "55", "--lon", "12", "--json"],
                    http,
                    directory.Path
                )
            ).Code
        );
        Assert.Equal(
            0,
            (await Run(["location", "default", "home", "--json"], http, directory.Path)).Code
        );
        var history = await Run(
            [
                "history",
                "--date",
                "2025-01-04",
                "--metrics",
                "temperature",
                "--json",
                "--require-complete",
            ],
            http,
            directory.Path
        );
        Assert.Equal(0, history.Code);
        Assert.True(history.Json.GetProperty("data").GetProperty("complete").GetBoolean());
        Assert.Equal(
            "DMI Open Data",
            history.Json.GetProperty("meta").GetProperty("source").GetString()
        );
        Assert.Equal("", history.Error);
    }

    [Fact]
    public async Task CorruptConfigIsNotReplacedAndUpdatesAreAtomic()
    {
        using var directory = new TemporaryDirectory();
        var store = new LocalStore(directory.Path);
        await Task.WhenAll(
            Enumerable
                .Range(0, 10)
                .Select(n =>
                    store.UpdateAsync(
                        c => c.Locations[n.ToString()] = new(n.ToString(), new(55, 12)),
                        default
                    )
                )
        );
        Assert.Equal(10, store.Read().Locations.Count);
        var path = Path.Combine(directory.Path, "config.json");
        await File.WriteAllTextAsync(path, "broken");
        Assert.Throws<IOException>(() => store.Read());
        Assert.Equal("broken", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public void CsvEscapesAndMissingIsBlank()
    {
        var csv = CommandOutput.Csv([
            CommandOutput.Row(("name", "a,\"b\"\nc"), ("value", null), ("number", 1.5)),
        ]);
        Assert.Contains("\"a,\"\"b\"\"\nc\",,1.5", csv);
    }

    [Fact]
    public async Task CancellationReturns130()
    {
        using var directory = new TemporaryDirectory();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using var http = new HttpClient(new FakeHttp((_, _) => throw new Exception()));
        using var stdout = new StringWriter();
        var code = await CliApplication.RunAsync(
            ["stations", "--station", "06180", "--json"],
            http,
            directory.Path,
            directory.Path,
            stdout,
            TextWriter.Null,
            cancellationToken: cts.Token
        );
        Assert.Equal(130, code);
    }
}
