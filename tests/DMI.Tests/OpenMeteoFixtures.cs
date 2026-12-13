using System.Globalization;
using System.Text.Json.Nodes;

namespace DMI.Tests;

internal static class OpenMeteoFixtures
{
    // Synthetic, sanitized values; wire units/Unix timestamps verified against the public API.
    internal static string ForUri(Uri uri, int offset = 3600)
    {
        var q = uri
            .Query.TrimStart('?')
            .Split('&')
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0]), p => Uri.UnescapeDataString(p[1]));
        var root = JsonNode.Parse(FakeHttp.Fixture("open-meteo/forecast"))!;
        root["utc_offset_seconds"] = offset;
        var from = DateOnly.ParseExact(q["start_date"], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = DateOnly.ParseExact(q["end_date"], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var start = new DateTimeOffset(
            from.ToDateTime(TimeOnly.MinValue),
            TimeSpan.FromSeconds(offset)
        ).ToUnixTimeSeconds();
        foreach (var name in new[] { "daily", "hourly" })
        {
            var sample = root[name]!.AsObject();
            var units = root[name + "_units"]!.AsObject();
            if (!q.TryGetValue(name, out var selection))
            {
                root.AsObject().Remove(name);
                root.AsObject().Remove(name + "_units");
                continue;
            }
            var variables = selection.Split(',').Prepend("time").ToArray();
            var count = (to.DayNumber - from.DayNumber + 1) * (name == "hourly" ? 24 : 1);
            var block = new JsonObject();
            var newUnits = new JsonObject();
            foreach (var variable in variables)
            {
                newUnits[variable] = units[variable]!.DeepClone();
                var array = new JsonArray();
                for (var i = 0; i < count; i++)
                {
                    var instant = start + i * (name == "hourly" ? 3600L : 86400L);
                    array.Add(
                        variable switch
                        {
                            "time" => JsonValue.Create(instant),
                            "sunrise" => JsonValue.Create(instant + 8 * 3600),
                            "sunset" => JsonValue.Create(instant + 16 * 3600),
                            _ => sample[variable]![0]!.DeepClone(),
                        }
                    );
                }
                block[variable] = array;
            }
            root[name] = block;
            root[name + "_units"] = newUnits;
        }
        return root.ToJsonString();
    }
}
