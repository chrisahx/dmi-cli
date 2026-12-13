using DMI.Core.Models;

namespace DMI.Core.Weather;

public static class StationSelection
{
    public static IReadOnlyList<StationCandidate> Candidates(
        IEnumerable<Station> stations,
        IEnumerable<string> parameters,
        DateTimeOffset from,
        DateTimeOffset to,
        Coordinate? coordinate = null,
        string? stationId = null,
        int limit = 10
    )
    {
        if (coordinate is null && stationId is null)
            throw new ArgumentException("Supply coordinates or a station ID.");
        return stations
            .Where(s =>
                (stationId == null || s.Id == stationId) && s.Supports(parameters, from, to)
            )
            .GroupBy(s => s.Id)
            .Select(g =>
            {
                var segments = g.OrderBy(s => s.ValidFrom).ToArray();
                return new StationCandidate(
                    g.Key,
                    segments,
                    coordinate == null
                        ? null
                        : segments.Max(s => coordinate.DistanceKm(s.Coordinate)),
                    stationId != null
                        ? "Explicit station; capability and overlapping validity checked."
                        : "Nearby capable station; overlapping validity checked; coverage evaluated from returned values."
                );
            })
            .OrderBy(s => s.DistanceKm)
            .ThenBy(s => s.Id, StringComparer.Ordinal)
            .Take(limit)
            .ToArray();
    }
}
