using System.Globalization;

namespace DMI.Core.Weather;

public static class WeatherDates
{
    public static TimeZoneInfo Copenhagen { get; } =
        TimeZoneInfo.FindSystemTimeZoneById("Europe/Copenhagen");

    public static DateOnly LocalDate(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Copenhagen).DateTime);

    public static DateTimeOffset Midnight(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, Copenhagen.GetUtcOffset(local)).ToUniversalTime();
    }

    public static (DateOnly From, DateOnly To) Resolve(
        DateTimeOffset now,
        string? date = null,
        int? year = null,
        bool lastYear = false,
        int? lastDays = null,
        string? from = null,
        string? to = null
    )
    {
        var selectors =
            (date != null ? 1 : 0)
            + (year.HasValue ? 1 : 0)
            + (lastYear ? 1 : 0)
            + (lastDays.HasValue ? 1 : 0)
            + (from != null || to != null ? 1 : 0);
        if (selectors != 1)
            throw new ArgumentException(
                "Choose exactly one of --date, --year, --last-year, --last-days, or --from/--to."
            );
        var today = LocalDate(now);
        DateOnly Parse(string s) =>
            DateOnly.ParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        var range =
            date != null
                ? (
                    date == "yesterday" ? today.AddDays(-1) : Parse(date),
                    date == "yesterday" ? today.AddDays(-1) : Parse(date)
                )
            : year.HasValue ? (new DateOnly(year.Value, 1, 1), new DateOnly(year.Value, 12, 31))
            : lastYear ? (today.AddYears(-1), today.AddDays(-1))
            : lastDays.HasValue
                ? (
                    lastDays > 0
                        ? today.AddDays(-lastDays.Value)
                        : throw new ArgumentException("--last-days must be positive."),
                    today.AddDays(-1)
                )
            : (
                from != null
                    ? Parse(from)
                    : throw new ArgumentException("--from and --to are required together."),
                to != null
                    ? Parse(to)
                    : throw new ArgumentException("--from and --to are required together.")
            );
        if (range.Item2 < range.Item1)
            throw new ArgumentException("End date must not precede start date.");
        if (range.Item2 >= today)
            throw new ArgumentException(
                "Climate days must be completed. Use observations or forecast for today/future dates."
            );
        return range;
    }
}
