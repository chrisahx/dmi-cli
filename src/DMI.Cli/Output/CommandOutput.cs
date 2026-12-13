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
