using System.Runtime.CompilerServices;
using DMI.Core.Http;
using DMI.Core.Models;

namespace DMI.Core;

public sealed class ObservationClient(HttpClient http, DmiClientOptions? options = null)
{
    private readonly DmiTransport transport = new(http, options);

    public async IAsyncEnumerable<Station> GetStationsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        await foreach (
            var f in transport.Features(
                transport.Url("v2/metObs/collections/station/items", ("limit", "1000")),
                cancellationToken
            )
        )
            yield return Wire.Station(f, StationSource.Observations);
    }

    private static Observation Parse(System.Text.Json.JsonElement f) =>
        Wire.Parse(() =>
        {
            var p = f.GetProperty("properties");
            var time = p.Text("observed");
            return new Observation(
                f.Text("id"),
                p.Text("stationId"),
                p.Text("parameterId"),
                p.Number("value"),
                Wire.Time(time),
                time,
                p.Clone()
            );
        });

    public async Task<Observation?> GetLatestAsync(
        string stationId,
        string parameter = "temp_dry",
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stationId);
        var root = await transport.GetAsync(
            transport.Url(
                "v2/metObs/collections/observation/items",
                ("stationId", stationId),
                ("parameterId", parameter),
                ("sortorder", "observed,DESC"),
                ("limit", "1")
            ),
            cancellationToken
        );
        return Wire.Parse(() =>
            root.GetProperty("features").EnumerateArray().Select(Parse).FirstOrDefault()
        );
    }

    public async IAsyncEnumerable<Observation> GetObservationsAsync(
        string stationId,
        DateTimeOffset from,
        DateTimeOffset to,
        string parameter = "temp_dry",
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stationId);
        if (to < from)
            throw new ArgumentException("End must not precede start.");
        var seen = new HashSet<string>();
        await foreach (
            var f in transport.Features(
                transport.Url(
                    "v2/metObs/collections/observation/items",
                    ("stationId", stationId),
                    ("parameterId", parameter),
                    ("datetime", DmiTransport.Instant(from) + "/" + DmiTransport.Instant(to)),
                    ("limit", "1000")
                ),
                cancellationToken
            )
        )
        {
            var sample = Parse(f);
            if (
                sample.Observed >= from
                && sample.Observed <= to
                && seen.Add(sample.Id + "|" + sample.Metadata.GetRawText())
            )
                yield return sample;
        }
    }
}
