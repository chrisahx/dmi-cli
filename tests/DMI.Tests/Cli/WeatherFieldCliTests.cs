using System.Text.Json;
using System.Text.Json.Nodes;
using DMI.Cli;

namespace DMI.Tests.Cli;

public class WeatherFieldCliTests
{
    private static FakeHttp ClimateHttp() =>
        new(
            (r, _) =>
            {
                if (r.RequestUri!.AbsolutePath.Contains("/station/items"))
                    return FakeHttp.Json(FakeHttp.Fixture("weather/climate-station"));
                var query = Uri.UnescapeDataString(r.RequestUri.Query);
                var parameter = query
                    .Split('&')
                    .Single(x => x.StartsWith("parameterId="))
                    .Split('=')[1];
                var node = JsonNode.Parse(
                    FakeHttp.Fixture(
                        "weather/climate-"
                            + (parameter == "bright_sunshine" ? "sunshine" : parameter)
                    )
                )!;
                node["links"] = new JsonArray();
                return FakeHttp.Json(node.ToJsonString());
            }
        );

    [Theory]
    [InlineData("history", "rain")]
    [InlineData("history", "temperature,")]
    [InlineData("history", "all,wind")]
    [InlineData("forecast", "all,humidity")]
    [InlineData("stations", ",sunshine")]
    public async Task InvalidMetricsFailBeforeNetwork(string command, string selection)
    {
        using var directory = new TemporaryDirectory();
        using var handler = new FakeHttp((_, _) => throw new Exception("Unexpected network"));
        using var http = new HttpClient(handler);
        using var stdout = new StringWriter();
        var code = await CliApplication.RunAsync(
            [command, "--metrics", selection, "--json"],
            http,
            directory.Path,
            directory.Path,
            stdout,
            TextWriter.Null
        );
        Assert.Equal(2, code);
        Assert.Contains("invalid_arguments", stdout.ToString());
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 3)]
    public async Task WeatherJsonRetainsPartialAndUnsupportedFields(bool requireComplete, int exit)
    {
        using var directory = new TemporaryDirectory();
        using var handler = ClimateHttp();
        using var http = new HttpClient(handler);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var args = new List<string>
        {
            "history",
            "--station",
            "06188",
            "--date",
            "2025-01-04",
            "--metrics",
            "precipitation,humidity,sunshine",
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
            new FixedClock(DateTimeOffset.Parse("2026-12-13T12:00Z"))
        );
        Assert.Equal(exit, code);
        var root = JsonDocument.Parse(stdout.ToString()).RootElement;
        Assert.Equal("2.0", root.GetProperty("meta").GetProperty("schemaVersion").GetString());
        Assert.False(root.GetProperty("meta").TryGetProperty("units", out _));
        var fields = root.GetProperty("data").GetProperty("days")[0].GetProperty("fields");
        Assert.Equal(0, fields.GetProperty("precipitation_mm").GetProperty("value").GetDouble());
        Assert.Equal(
            "hours",
            fields
                .GetProperty("sunshine_hours")
                .GetProperty("definition")
                .GetProperty("unit")
                .GetString()
        );
        Assert.Equal(
            "Unsupported",
            fields.GetProperty("humidity_max_pct").GetProperty("status").GetString()
        );
        Assert.NotEmpty(
            root.GetProperty("data").GetProperty("days")[0].GetProperty("records").EnumerateArray()
        );
        Assert.Equal("", stderr.ToString());
    }

    [Fact]
    public async Task ExpandedCsvHasStableColumnsRawRecordsAndSidecar()
    {
        using var directory = new TemporaryDirectory();
        using var handler = ClimateHttp();
        using var http = new HttpClient(handler);
        using var stdout = new StringWriter();
        var path = Path.Combine(directory.Path, "weather.csv");
        var code = await CliApplication.RunAsync(
            [
                "history",
                "--station",
                "06188",
                "--date",
                "2025-01-04",
                "--metrics",
                "precipitation,sunshine",
                "--format",
                "csv",
                "--output",
                path,
                "--require-complete",
            ],
            http,
            directory.Path,
            directory.Path,
            stdout,
            TextWriter.Null,
            new FixedClock(DateTimeOffset.Parse("2026-12-13T12:00Z"))
        );
        Assert.Equal(0, code);
        Assert.Equal("", stdout.ToString());
        var csv = await File.ReadAllTextAsync(path);
        Assert.StartsWith(
            "date,station_id,station_segments,precipitation_mm,precipitation_mm_status,precipitation_mm_expected,precipitation_mm_reported,precipitation_mm_usable,precipitation_mm_reason,sunshine_hours,",
            csv
        );
        Assert.DoesNotContain("temperature_min_c", csv.Split('\n')[0]);
        Assert.Contains("source_records", csv);
        Assert.Contains("qcStatus", csv);
        Assert.Contains("source_url", csv);
        var meta = JsonDocument.Parse(await File.ReadAllTextAsync(path + ".meta.json")).RootElement;
        Assert.Equal("2.0", meta.GetProperty("meta").GetProperty("schemaVersion").GetString());
        Assert.Equal(
            "mm",
            meta.GetProperty("meta")
                .GetProperty("fields")
                .GetProperty("precipitation_mm")
                .GetProperty("unit")
                .GetString()
        );
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 3)]
    public async Task OpenMeteoForecastPreservesNullAndCompleteness(bool requireComplete, int exit)
    {
        using var directory = new TemporaryDirectory();
        using var handler = new FakeHttp(
            (r, _) =>
            {
                Assert.Equal("api.open-meteo.com", r.RequestUri!.Host);
                return FakeHttp.Json(FakeHttp.Fixture("open-meteo/forecast"));
            }
        );
        using var http = new HttpClient(handler);
        using var stdout = new StringWriter();
        var args = new List<string>
        {
            "forecast",
            "--lat",
            "55",
            "--lon",
            "12",
            "--tomorrow",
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
            TextWriter.Null,
            new FixedClock(DateTimeOffset.Parse("2026-12-13T12:00Z"))
        );
        Assert.Equal(exit, code);
        var root = JsonDocument.Parse(stdout.ToString()).RootElement;
        var period = root.GetProperty("data").GetProperty("periods")[0];
        Assert.Equal(
            JsonValueKind.Null,
            period
                .GetProperty("fields")
                .GetProperty("precipitation_mm")
                .GetProperty("value")
                .ValueKind
        );
        Assert.Equal(
            1,
            period
                .GetProperty("fields")
                .GetProperty("sunshine_hours")
                .GetProperty("value")
                .GetDouble()
        );
        Assert.Equal("3.0", root.GetProperty("meta").GetProperty("schemaVersion").GetString());
        Assert.Equal("Open-Meteo", root.GetProperty("meta").GetProperty("source").GetString());
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HumanTablesUseCompactFooterAndReadableSummary(bool summary)
    {
        using var directory = new TemporaryDirectory();
        using var handler = ClimateHttp();
        using var http = new HttpClient(handler);
        using var stdout = new StringWriter();
        var args = new List<string>
        {
            "history",
            "--station",
            "06188",
            "--date",
            "2025-01-04",
            "--metrics",
            "precipitation,sunshine",
        };
        if (summary)
            args.Add("--summary");
        var code = await CliApplication.RunAsync(
            args.ToArray(),
            http,
            directory.Path,
            directory.Path,
            stdout,
            TextWriter.Null,
            new FixedClock(DateTimeOffset.Parse("2026-12-13T12:00Z"))
        );
        Assert.Equal(0, code);
        Assert.Contains("precipitation", stdout.ToString());
        Assert.Contains("sunshine", stdout.ToString());
        Assert.Contains("DMI Open Data", stdout.ToString());
        Assert.DoesNotContain("Metadata:", stdout.ToString());
        Assert.DoesNotContain("qcStatus", stdout.ToString());
    }

    [Fact]
    public async Task SummaryJsonStillRetainsRawSourceRecords()
    {
        using var directory = new TemporaryDirectory();
        using var handler = ClimateHttp();
        using var http = new HttpClient(handler);
        using var stdout = new StringWriter();
        var code = await CliApplication.RunAsync(
            [
                "history",
                "--station",
                "06188",
                "--date",
                "2025-01-04",
                "--metrics",
                "precipitation",
                "--summary",
                "--json",
            ],
            http,
            directory.Path,
            directory.Path,
            stdout,
            TextWriter.Null,
            new FixedClock(DateTimeOffset.Parse("2026-12-13T12:00Z"))
        );
        Assert.Equal(0, code);
        var data = JsonDocument.Parse(stdout.ToString()).RootElement.GetProperty("data");
        Assert.Single(data.GetProperty("days")[0].GetProperty("records").EnumerateArray());
        Assert.True(
            data.GetProperty("summary")
                .GetProperty("precipitation_mm")
                .GetProperty("coverage")
                .GetProperty("complete")
                .GetBoolean()
        );
    }
}
