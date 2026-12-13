using DMI.Core.Models;

namespace DMI.Core.Weather;

internal static class ClimateRecords
{
    // Raw metadata participates in identity: differing QC/revision payloads must survive.
    internal static Dictionary<DateOnly, ClimateValue[]> ByDate(
        string stationId,
        IEnumerable<ClimateValue> values
    ) =>
        values
            .DistinctBy(v => v.Id + "|" + v.Metadata.GetRawText())
            .Where(v => v.StationId == stationId)
            .GroupBy(v => WeatherDates.LocalDate(v.From))
            .ToDictionary(g => g.Key, g => g.ToArray());
}
