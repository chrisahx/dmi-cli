using System.Globalization;
using System.Text.Json;
using DMI.Cli.Configuration;
using DMI.Core.Models;
using Spectre.Console;

namespace DMI.Cli.Output;

public sealed class CommandOutput(TextWriter stdout, TextWriter stderr, IAnsiConsole console)
{
    public static JsonSerializerOptions JsonOptions { get; } =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public string Format { get; set; } = "table";
    public string? OutputPath { get; set; }
    public bool Written { get; private set; }

    public async Task<int> DataAsync(
        object data,
        object meta,
        IEnumerable<string> warnings,
        IEnumerable<IReadOnlyDictionary<string, object?>>? rows = null,
        int exitCode = 0,
        CancellationToken ct = default
    )
    {
        Written = true;
        var notices = warnings.Distinct().ToArray();
        var envelope = new
        {
            data,
            meta,
            warnings = notices,
        };
        var json = JsonSerializer.Serialize(envelope, JsonOptions);
        var items = rows?.ToArray() ?? Flatten(data);
        if (Format == "json")
        {
            if (OutputPath != null)
                await LocalStore.AtomicWriteAsync(OutputPath, json + Environment.NewLine, ct);
            else
                await stdout.WriteLineAsync(json);
        }
        else if (Format == "csv")
        {
            var metadata = JsonSerializer.SerializeToElement(meta, JsonOptions);
            var provenance = new[]
            {
                ("source", "source"),
                ("sourceUrl", "source_url"),
                ("license", "license"),
                ("units", "units"),
                ("timezone", "timezone"),
                ("retrievedAt", "retrieved_at"),
                ("sourceIdentity", "source_identity"),
                ("coverage", "coverage"),
                ("transformation", "method"),
            };
            items = items
                .Select(row =>
                {
                    var result = row.ToDictionary(x => x.Key, x => x.Value);
                    foreach (var (property, column) in provenance)
                        if (metadata.TryGetProperty(property, out var value))
                            result.TryAdd(column, value.ToString());
                    return (IReadOnlyDictionary<string, object?>)result;
                })
                .ToArray();
            var csv = Csv(items);
            if (OutputPath != null)
            {
                await LocalStore.AtomicWriteAsync(OutputPath, csv, ct);
                await LocalStore.AtomicWriteAsync(
                    OutputPath + ".meta.json",
                    JsonSerializer.Serialize(new { meta, warnings = notices }, JsonOptions),
                    ct
                );
            }
            else
                await stdout.WriteAsync(csv);
            foreach (var warning in notices)
                await stderr.WriteLineAsync(warning);
        }
        else if (
            JsonSerializer.SerializeToElement(meta, JsonOptions) is var forecastMeta
            && forecastMeta.TryGetProperty("schemaVersion", out var forecastVersion)
            && forecastVersion.GetString() == "3.0"
        )
        {
            WriteOpenMeteoTable(items, forecastMeta);
            foreach (var warning in notices)
                await stderr.WriteLineAsync(warning);
        }
        else if (
            JsonSerializer.SerializeToElement(meta, JsonOptions) is var weatherMeta
            && weatherMeta.TryGetProperty("schemaVersion", out var version)
            && version.GetString() == "2.0"
        )
        {
            WriteWeatherTables(items, weatherMeta);
            foreach (var warning in notices)
                await stderr.WriteLineAsync(warning);
        }
        else
        {
            var table = new Table().Border(TableBorder.Simple);
            var detailColumns = new HashSet<string>
            {
                "source_records",
                "station_segments",
                "source_metadata",
                "source",
                "source_url",
                "license",
                "product",
                "source_identity",
                "units",
                "timezone",
                "retrieved_at",
                "cache_age_seconds",
                "stale_cache",
                "coverage",
                "method",
                "model_initialization",
                "requested_latitude",
                "requested_longitude",
                "grid_latitude",
                "grid_longitude",
            };
            var columns = items
                .SelectMany(x => x.Keys)
                .Distinct()
                .Where(k => !detailColumns.Contains(k))
                .ToArray();
            foreach (var column in columns)
                table.AddColumn(new TableColumn(new Text(column)));
            foreach (var item in items)
                table.AddRow(
                    columns.Select(c => new Text(Cell(item.GetValueOrDefault(c)))).ToArray()
                );
            if (OutputPath != null)
                throw new ArgumentException("--output requires JSON or CSV.");
            if (columns.Length > 0)
                console.Write(table);
            console.Write(
                new Text(
                    "Metadata: "
                        + CompactMetadata(JsonSerializer.SerializeToElement(meta, JsonOptions))
                            .ToJsonString(new JsonSerializerOptions { WriteIndented = true })
                        + Environment.NewLine
                )
            );
            foreach (var warning in notices)
                await stderr.WriteLineAsync(warning);
        }
        return exitCode;
    }

    private void WriteOpenMeteoTable(IReadOnlyDictionary<string, object?>[] items, JsonElement meta)
    {
        var hourly = meta.GetProperty("view").GetString() == "hourly";
        var fields = meta.GetProperty("fields");
        var table = new Table().Border(TableBorder.Simple);
        table.AddColumn(hourly ? "Local time (offset)" : "Date");
        table.AddColumn("Conditions");
        var temperature = fields.TryGetProperty(
            hourly ? "temperature_c" : "temperature_min_c",
            out _
        );
        var rain = fields.TryGetProperty("precipitation_mm", out _);
        var wind = fields.TryGetProperty("wind_direction_deg", out _);
        if (temperature)
        {
            table.AddColumn(hourly ? "Temp °C" : "Low / high °C");
            if (hourly)
                table.AddColumn("Feels °C");
        }
        if (rain)
            table.AddColumn(hourly ? "Rain mm / %" : "Rain mm / max %");
        if (wind)
            table.AddColumn("Wind / gust m/s");
        foreach (var row in items)
        {
            string Number(string key, string format = "0.0") =>
                row.GetValueOrDefault(key) is double value
                    ? value.ToString(format, CultureInfo.InvariantCulture)
                    : "—";
            var cells = new List<string>
            {
                hourly && row.GetValueOrDefault("local_time") is DateTimeOffset time
                    ? time.ToString("MM-dd HH:mm zzz", CultureInfo.InvariantCulture)
                    : Cell(row.GetValueOrDefault("date")),
                Cell(row.GetValueOrDefault("conditions")),
            };
            if (temperature)
            {
                cells.Add(
                    hourly
                        ? Number("temperature_c")
                        : Number("temperature_min_c") + " / " + Number("temperature_max_c")
                );
                if (hourly)
                    cells.Add(Number("temperature_feels_like_c"));
            }
            if (rain)
                cells.Add(
                    Number("precipitation_mm")
                        + " / "
                        + Number(
                            hourly
                                ? "precipitation_probability_pct"
                                : "precipitation_probability_max_pct",
                            "0"
                        )
                        + "%"
                );
            if (wind)
            {
                var direction = row.GetValueOrDefault("wind_direction_deg") is double degrees
                    ? new[] { "N", "NE", "E", "SE", "S", "SW", "W", "NW" }[
                        (int)Math.Floor(((degrees % 360 + 360) % 360 + 22.5) / 45) % 8
                    ]
                    : "—";
                cells.Add(
                    direction
                        + " "
                        + Number(hourly ? "wind_speed_ms" : "wind_speed_max_ms")
                        + " / "
                        + Number(hourly ? "wind_gust_ms" : "wind_gust_max_ms")
                );
            }
            table.AddRow(cells.Select(x => new Text(x)).ToArray());
        }
        console.Write(table);
        foreach (var group in new[] { "humidity", "sunshine" })
        {
            var secondary = fields
                .EnumerateObject()
                .Where(f => f.Name.StartsWith(group + "_", StringComparison.Ordinal))
                .ToArray();
            if (secondary.Length == 0)
                continue;
            console.Write(
                new Text(
                    group
                        + (
                            group == "humidity" && !hourly
                                ? " detail (statistics of available hourly samples):\n"
                                : " detail:\n"
                        )
                )
            );
            foreach (var row in items)
                console.Write(
                    new Text(
                        Cell(row.GetValueOrDefault(hourly ? "local_time" : "date"))
                            + ": "
                            + string.Join(
                                "; ",
                                secondary.Select(f =>
                                    f.Name
                                    + "="
                                    + (
                                        row.GetValueOrDefault(f.Name) is double n
                                            ? n.ToString("0.0", CultureInfo.InvariantCulture)
                                            : "unavailable"
                                    )
                                    + " "
                                    + f.Value.GetProperty("unit").GetString()
                                )
                            )
                            + "\n"
                    )
                );
        }
        console.Write(
            new Text(
                "Open-Meteo — https://open-meteo.com/ — CC BY 4.0; Europe/Copenhagen.\nProvider forecast, not observations. Rain max % = maximum hourly probability. Full detail/units in JSON/CSV.\n"
            )
        );
    }

    private void WriteWeatherTables(IReadOnlyDictionary<string, object?>[] items, JsonElement meta)
    {
        var definitions = meta.GetProperty("fields").EnumerateObject().ToArray();
        if (items.Any(x => x.ContainsKey("field")))
        {
            foreach (var item in items)
            {
                string Value(string key) => Cell(item.GetValueOrDefault(key));
                console.Write(
                    new Text(
                        $"{Value("field")}: {Value("value")} {Value("unit")} — {Value("status")}; {Value("usable")}/{Value("expected")} usable, {Value("reported")} reported.\n"
                            + $"  {Value("method")}\n"
                    )
                );
                if (item.GetValueOrDefault("lowest") is not null)
                    console.Write(
                        new Text($"  Lowest: {Value("lowest")} ({Value("lowest_dates")})\n")
                    );
                if (item.GetValueOrDefault("highest") is not null)
                    console.Write(
                        new Text($"  Highest: {Value("highest")} ({Value("highest_dates")})\n")
                    );
                if (!string.IsNullOrEmpty(Value("reason")))
                    console.Write(new Text($"  {Value("reason")}\n"));
            }
        }
        foreach (
            var group in items.Any(x => x.ContainsKey("field"))
                ? Array.Empty<string>()
                : new[] { "temperature", "precipitation", "wind", "humidity", "sunshine" }
        )
        {
            var fields = definitions
                .Where(x => x.Name.StartsWith(group + "_", StringComparison.Ordinal))
                .ToArray();
            if (fields.Length == 0)
                continue;
            console.Write(new Text(group + Environment.NewLine));
            var table = new Table().Border(TableBorder.Simple);
            var selectors = new[] { "date", "station_id", "valid_time" }
                .Where(k => items.Any(x => x.ContainsKey(k)))
                .ToArray();
            foreach (var selector in selectors)
                table.AddColumn(new TableColumn(new Text(selector)));
            foreach (var field in fields)
                table.AddColumn(
                    new TableColumn(
                        new Text(
                            field.Name + " (" + field.Value.GetProperty("unit").GetString() + ")"
                        )
                    )
                );
            foreach (var item in items)
            {
                if (
                    item.TryGetValue("field", out var summaryField)
                    && !fields.Any(f => f.Name == summaryField?.ToString())
                )
                    continue;
                var cells = selectors
                    .Select(k => new Text(Cell(item.GetValueOrDefault(k))))
                    .ToList();
                foreach (var field in fields)
                {
                    var status = item.GetValueOrDefault(field.Name + "_status")?.ToString();
                    var value = Cell(item.GetValueOrDefault(field.Name));
                    cells.Add(
                        new Text(
                            status switch
                            {
                                "Unsupported" => "unsupported",
                                "Missing" => "missing",
                                "Partial" => value.Length > 0 ? value + " (partial)" : "partial",
                                _ => value,
                            }
                        )
                    );
                }
                table.AddRow(cells.ToArray());
            }
            console.Write(table);
            foreach (var field in fields)
            {
                console.Write(
                    new Text(
                        field.Name
                            + ": "
                            + field.Value.GetProperty("method").GetString()
                            + Environment.NewLine
                    )
                );
                var detail = meta.GetProperty("coverage")
                    .GetProperty(field.Name)
                    .GetProperty("reason");
                if (
                    detail.ValueKind == JsonValueKind.String
                    && !string.IsNullOrEmpty(detail.GetString())
                )
                    console.Write(new Text("  " + detail.GetString() + Environment.NewLine));
            }
        }
        var identity = meta.GetProperty("sourceIdentity");
        var name =
            identity.TryGetProperty("id", out var id) ? id.GetString()
            : identity.TryGetProperty("run", out var run) ? run.GetProperty("id").GetString()
            : "unknown";
        var distance =
            identity.TryGetProperty("distanceKm", out var km)
            && km.ValueKind == JsonValueKind.Number
                ? $"; {km.GetDouble():F1} km"
                : "";
        var coverage = meta.GetProperty("coverage");
        var requested = definitions.Select(f => coverage.GetProperty(f.Name)).ToArray();
        var usable = requested.Sum(f => f.GetProperty("coverage").GetProperty("usable").GetInt32());
        var reported = requested.Sum(f =>
            f.GetProperty("coverage").GetProperty("reported").GetInt32()
        );
        var expected = requested.Sum(f =>
            f.GetProperty("coverage").GetProperty("expected").GetInt32()
        );
        var complete = requested.Count(f => f.GetProperty("status").GetString() == "Complete");
        var gridText =
            identity.TryGetProperty("gridCoordinate", out var grid)
            && grid.ValueKind == JsonValueKind.Object
                ? $"; grid {grid.GetProperty("latitude").GetDouble():F4},{grid.GetProperty("longitude").GetDouble():F4}"
                : "";
        var selection = identity.TryGetProperty("reason", out var reason)
            ? reason.GetString() + Environment.NewLine
            : "";
        console.Write(
            new Text(
                $"{meta.GetProperty("product").GetString()}: {name}{distance}{gridText}; Europe/Copenhagen.\n"
                    + $"Coverage: {complete}/{requested.Length} complete fields; {usable}/{expected} usable values, {reported} reported.\n"
                    + selection
                    + "Unsupported ≠ missing ≠ zero; partial totals are not complete totals. Full provenance in JSON/CSV.\n"
                    + $"{Attribution.Source} — {Attribution.SourceUrl} — {Attribution.License}\n"
            )
        );
    }

    private static System.Text.Json.Nodes.JsonNode CompactMetadata(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var result = new System.Text.Json.Nodes.JsonObject();
            foreach (var p in element.EnumerateObject())
                if (p.Name is not ("metadata" or "parameters" or "times" or "cache"))
                    result[p.Name] = CompactMetadata(p.Value);
            return result;
        }
        if (element.ValueKind == JsonValueKind.Array)
            return new System.Text.Json.Nodes.JsonArray(
                element.EnumerateArray().Select(CompactMetadata).ToArray()
            );
        return System.Text.Json.Nodes.JsonNode.Parse(element.GetRawText())!;
    }

    public int Failure(int code, string name, string message)
    {
        Written = true;
        if (Format == "json")
            stdout.WriteLine(
                JsonSerializer.Serialize(new { error = new { code = name, message } }, JsonOptions)
            );
        else
            stderr.WriteLine(message);
        return code;
    }

    public static IReadOnlyDictionary<string, object?> Row(
        params (string Key, object? Value)[] values
    ) => values.ToDictionary(x => x.Key, x => x.Value);

    private static string Cell(object? value) =>
        value switch
        {
            null => "",
            double number => number.ToString("G", CultureInfo.InvariantCulture),
            DateTimeOffset time => time.ToString("O", CultureInfo.InvariantCulture),
            DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };

    public static string Csv(IEnumerable<IReadOnlyDictionary<string, object?>> rows)
    {
        var items = rows.ToArray();
        var columns = items.SelectMany(r => r.Keys).Distinct().ToArray();
        string Escape(string value) =>
            value.IndexOfAny([',', '"', '\r', '\n']) >= 0
                ? "\"" + value.Replace("\"", "\"\"") + "\""
                : value;
        return string.Join(",", columns.Select(Escape))
            + "\n"
            + string.Concat(
                items.Select(row =>
                    string.Join(",", columns.Select(c => Escape(Cell(row.GetValueOrDefault(c)))))
                    + "\n"
                )
            );
    }

    private static IReadOnlyDictionary<string, object?>[] Flatten(object data)
    {
        var json = JsonSerializer.SerializeToElement(data, JsonOptions);
        if (json.ValueKind == JsonValueKind.Array)
            return json.EnumerateArray().Select(FlattenObject).ToArray();
        return [FlattenObject(json)];
    }

    private static IReadOnlyDictionary<string, object?> FlattenObject(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object
            ? item.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.ToString())
            : Row(("value", item.ToString()));
}
