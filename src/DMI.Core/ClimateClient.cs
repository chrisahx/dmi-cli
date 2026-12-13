using System.Runtime.CompilerServices;
using DMI.Core.Http;
using DMI.Core.Models;

namespace DMI.Core;

public sealed class ClimateClient(HttpClient http, DmiClientOptions? options = null)
{
    private readonly DmiTransport transport = new(http, options);

    // Shared temperature/expanded orchestration: sequential parameter requests, padded source
    // windows and the existing Copenhagen source-day label. Public raw queries stay unchanged.
    internal async Task<IReadOnlyList<ClimateValue>> GetDailyRecordsAsync(
        string stationId,
        IEnumerable<string> parameters,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken
    )
    {
        var records = new List<ClimateValue>();
        foreach (var parameter in parameters.Distinct(StringComparer.Ordinal))
        await foreach (
            var row in GetDailyValuesAsync(
                stationId,
                parameter,
                Weather.WeatherDates.Midnight(from).AddDays(-1),
                Weather.WeatherDates.Midnight(to.AddDays(1)).AddDays(1),
                cancellationToken
            )
        )
            if (
                row.StationId == stationId
                && row.Parameter == parameter
                && Weather.WeatherDates.LocalDate(row.From) >= from
                && Weather.WeatherDates.LocalDate(row.From) <= to
            )
                records.Add(row);
        return records;
    }

    public async IAsyncEnumerable<Station> GetStationsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        await foreach (
            var f in transport.Features(
                transport.Url("v2/climateData/collections/station/items", ("limit", "1000")),
                cancellationToken
            )
        )
            yield return Wire.Station(f, StationSource.Climate);
    }

    public async IAsyncEnumerable<ClimateValue> GetDailyValuesAsync(
        string stationId,
        string parameter,
        DateTimeOffset from,
        DateTimeOffset to,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(parameter);
        if (to < from)
            throw new ArgumentException("End must not precede start.");
        var seen = new HashSet<string>();
        // Sequential monthly chunks bound service load and memory. Conflicting revisions are retained.
        for (var start = from; start <= to; )
        {
            var end = start.AddDays(31) < to ? start.AddDays(31) : to;
            var url = transport.Url(
                "v2/climateData/collections/stationValue/items",
                ("stationId", stationId),
                ("parameterId", parameter),
                ("timeResolution", "day"),
                ("datetime", DmiTransport.Instant(start) + "/" + DmiTransport.Instant(end)),
                ("limit", "1000")
            );
            await foreach (var f in transport.Features(url, cancellationToken))
            {
                var value = Wire.Parse(() =>
                {
                    var p = f.GetProperty("properties");
                    var a = p.Text("from");
                    var b = p.Text("to");
                    return new ClimateValue(
                        f.Text("id"),
                        p.Text("stationId"),
                        p.Text("parameterId"),
                        p.Number("value"),
                        Wire.Time(a),
                        Wire.Time(b),
                        a,
                        b,
                        p.Clone()
                    );
                });
                if (seen.Add(value.Id + "|" + value.Metadata.GetRawText()))
                    yield return value;
            }
            if (end == to)
                break;
            start = end;
        }
    }
}
