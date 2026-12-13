using System.Globalization;
using System.Text.Json;
using DMI.Core.Models;

namespace DMI.Core.Http;

internal static class Wire
{
    internal static string Text(this JsonElement e, string key) =>
        e.GetProperty(key).GetString() ?? throw new JsonException($"Null {key}.");

    internal static DateTimeOffset Time(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);

    internal static DateTimeOffset? OptionalTime(this JsonElement e, string key) =>
        e.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null
            ? Time(value.GetString()!)
            : null;

    internal static double? Number(this JsonElement e, string key) =>
        e.GetProperty(key).ValueKind == JsonValueKind.Null ? null : e.GetProperty(key).GetDouble();

    internal static T Parse<T>(Func<T> parse)
    {
        try
        {
            return parse();
        }
        catch (Exception ex)
            when (ex
                    is JsonException
                        or InvalidOperationException
                        or FormatException
                        or KeyNotFoundException
                        or ArgumentException
            )
        {
            throw new DmiApiException(
                "DMI response does not match the expected data contract.",
                inner: ex
            );
        }
    }

    internal static Station Station(JsonElement feature, StationSource source) =>
        Parse(() =>
        {
            var p = feature.GetProperty("properties");
            var c = feature.GetProperty("geometry").GetProperty("coordinates");
            return new Station(
                p.Text("stationId"),
                p.Text("name"),
                new Coordinate(c[1].GetDouble(), c[0].GetDouble()),
                p.OptionalTime("validFrom"),
                p.OptionalTime("validTo"),
                p.OptionalTime("operationFrom"),
                p.OptionalTime("operationTo"),
                p.GetProperty("parameterId").EnumerateArray().Select(x => x.GetString()!).ToArray(),
                source,
                p.Clone()
            );
        });
}
