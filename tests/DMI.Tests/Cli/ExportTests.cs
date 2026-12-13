using System.Text.Json;
using System.Text.Json.Nodes;
using DMI.Cli;
using DMI.Cli.Caching;

namespace DMI.Tests.Cli;

public class ExportTests
{
    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 3)]
    public async Task PartialHistoryRetainsMetadataAndHonorsRequireComplete(
        bool requireComplete,
        int expected
    )
    {
        using var directory = new TemporaryDirectory();
        using var handler = new FakeHttp(
            (r, _) =>
            {
                var station = r.RequestUri!.AbsolutePath.Contains("/station/items");
                var root = JsonNode.Parse(
                    FakeHttp.Fixture(station ? "climate-station" : "climate-values")
                )!;
                root["links"] = new JsonArray();
                if (station)
                {
                    root["features"]![0]!["properties"]!["stationId"] = "06180";
                    root["features"]![0]!["properties"]!["validTo"] = null;
                }
                return FakeHttp.Json(root.ToJsonString());
            }
        );
        using var http = new HttpClient(handler);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var args = new List<string>
        {
            "history",
            "--station",
            "06180",
            "--from",
            "2025-01-04",
            "--to",
            "2025-01-06",
            "--json",
        };
        if (requireComplete)
            args.Add("--require-complete");
        var code = await CliApplication.RunAsync(
            args.ToArray(),
            http,
            directory.Path,
            directory.Path,
            stdout,
            stderr,
            new FixedClock(DateTimeOffset.Parse("2026-12-13T12:00:00Z"))
        );
        var json = JsonSerializer.Deserialize<JsonElement>(stdout.ToString());
        Assert.Equal(expected, code);
        Assert.False(json.GetProperty("data").GetProperty("complete").GetBoolean());
        Assert.NotEmpty(json.GetProperty("warnings").EnumerateArray());
        Assert.Equal("", stderr.ToString());
        Assert.Equal(
            JsonValueKind.Null,
            json.GetProperty("data")
                .GetProperty("days")[0]
                .GetProperty("fields")
                .GetProperty("temperature_min_c")
                .GetProperty("value")
                .ValueKind
        );
    }

    [Fact]
    public async Task CsvExportWritesMetadataSidecarAndProvenance()
    {
        using var directory = new TemporaryDirectory();
        using var handler = new FakeHttp(
            (r, _) =>
            {
                var station = r.RequestUri!.AbsolutePath.Contains("/station/items");
                return FakeHttp.Json(
                    station
                        ? """{"features":[{"geometry":{"coordinates":[12,55]},"properties":{"stationId":"06180","name":"Fixture","parameterId":["temp_dry"]}}]}"""
                        : FakeHttp.Fixture("observation")
                );
            }
        );
        using var http = new HttpClient(handler);
        using var stdout = new StringWriter();
        var path = Path.Combine(directory.Path, "weather.csv");
        var code = await CliApplication.RunAsync(
            ["now", "--station", "06180", "--format", "csv", "--output", path],
            http,
            directory.Path,
            directory.Path,
            stdout,
            TextWriter.Null,
            new FixedClock(DateTimeOffset.Parse("2026-12-13T05:45:00Z"))
        );
        Assert.Equal(0, code);
        Assert.Equal("", stdout.ToString());
        var csv = await File.ReadAllTextAsync(path);
        Assert.Contains("source_url", csv);
        Assert.Contains(
            "https://creativecommons.org/licenses/by/4.0/",
            await File.ReadAllTextAsync(path + ".meta.json"),
            StringComparison.OrdinalIgnoreCase
        );
        var metadata = JsonSerializer.Deserialize<JsonElement>(
            await File.ReadAllTextAsync(path + ".meta.json")
        );
        Assert.Equal("1.0", metadata.GetProperty("meta").GetProperty("schemaVersion").GetString());
    }

    [Fact]
    public async Task MalformedFeaturesAreNotCached()
    {
        using var directory = new TemporaryDirectory();
        using var inner = new FakeHttp(
            (_, _) =>
                FakeHttp.Json(
                    """{"features":[{"properties":{"stationId":"06180","value":"invalid"}}]}"""
                )
        );
        using var cache = new ResponseCache(directory.Path, inner);
        using var http = new HttpClient(cache);
        using var response = await http.GetAsync(
            "https://opendataapi.dmi.dk/v2/metObs/collections/observation/items"
        );
        Assert.Empty(Directory.GetFiles(directory.Path, "*.json"));
    }
}
