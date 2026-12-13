# DMI.Core

Independent .NET 10 SDK for DMI Open Data and Open-Meteo forecasts. No API key, CLI, configuration files,
database or dependency-injection container required. The caller owns HttpClient.

```csharp
using DMI.Core;
using DMI.Core.Models;
using DMI.Core.Weather;

using var http = new HttpClient();
var climate = new ClimateClient(http);
var weather = await new TemperatureService(climate).GetHistoryAsync(
    new DateOnly(2025, 1, 4), new DateOnly(2025, 1, 4), stationId: "06180");
Console.WriteLine(weather.Days[0].Minimum);

// Expanded weather API; the temperature-only API above stays compatible.
var expanded = await new HistoricalWeatherService(climate).GetHistoryAsync(
    new DateOnly(2025, 1, 4), new DateOnly(2025, 1, 4),
    WeatherMetrics.Precipitation | WeatherMetrics.Sunshine, stationId: "06188");
var precipitation = expanded.Days[0].Fields["precipitation_mm"];
Console.WriteLine($"{precipitation.Value} {precipitation.Definition.Unit}: {precipitation.Status}");

var tomorrow = WeatherDates.LocalDate(DateTimeOffset.UtcNow).AddDays(1);
var outlook = await new OpenMeteoForecastClient(http).GetForecastAsync(
    new(new Coordinate(55.6761, 12.5683), tomorrow, tomorrow.AddDays(4)));
Console.WriteLine(outlook.Periods[0].Conditions);
Console.WriteLine(outlook.Periods[0].Fields["temperature_max_c"].Value);

var latest = await new ObservationClient(http).GetLatestAsync("06180");
// Legacy DMI forecast API remains supported for existing SDK consumers.
var forecast = await new ForecastClient(http).GetTemperatureAsync(
    new Coordinate(55.6761, 12.5683), WeatherDates.LocalDate(DateTimeOffset.UtcNow).AddDays(1));
```

All methods accept CancellationToken. Hosts may register typed clients with their own
AddHttpClient configuration; no DI package is required by Core.
DmiClientOptions controls the base URI, retry count, total per-request retry budget,
initial backoff and TimeProvider. Set MaxRetries=0 when a host already retries.
Network timeouts and exhausted budgets surface as DmiApiException; caller cancellation
remains OperationCanceledException. HTTP 413 asks the caller to reduce the interval.

ClimateClient and ObservationClient enumerate all pages, including short pages.
Relative next links are supported; cross-origin links and pagination loops are rejected.
Climate values are fetched in sequential 31-day chunks. Exact duplicate records are
deduplicated; conflicting revisions remain available and their joined metric is null.
Metadata and raw timestamp strings preserve QC, sample counts, revisions and precision.

## Open-Meteo forecasts

`OpenMeteoForecastClient` uses HTTPS api.open-meteo.com/v1/forecast, default model selection,
Celsius, m/s and mm. It accepts inclusive 1–7-date requests, metric flags and an hourly
selector. It requires no API key for the supported **free non-commercial** endpoint;
commercial subscriptions/key support are not included. Terms checked 2026-12-13:
fewer than 10,000 calls/day, 5,000/hour and 600/minute. Attribute
[Open-Meteo](https://open-meteo.com/) under CC BY 4.0; see
[terms](https://open-meteo.com/en/terms) and [variable documentation](https://open-meteo.com/en/docs).

Results retain requested/grid coordinates, retrieval time, timezone, date range and
explicit coverage, without invented initialization/run IDs. Daily values are provider
summaries; daily humidity is mean/min/max of available hourly samples. Precipitation
probability is the maximum hourly probability. Sunshine duration is seconds / 3600.
Missing values are nullable, never zero; absent dates/hours remain explicit periods.
Hourly Unix timestamps use Europe/Copenhagen DST rules (23/25-hour dates). Provider
daily boundaries use its current fixed UTC offset and can differ across DST: warnings
disclose that limitation. Requests pad hourly ranges then filter real local instants.
Daily temperature-only completeness does not depend on hourly data.

`OpenMeteoApiException` reports provider errors; caller cancellation remains
`OperationCanceledException`. The client shares the bounded retry/Retry-After transport
with DMI (three retries, 45-second budget); do not add another retry loop. Core has no
filesystem/config/cache dependency. Inject HttpClient and optionally TimeProvider.
The public `ForecastClient` is the **legacy DMI** API, not the CLI forecast backend;
its existing models and methods remain compatible.

## Data definitions

* Historical ranges are inclusive completed Copenhagen local dates. Official min_temp,
  max_temp_w_date and mean_temp are queried separately with daily resolution and padded
  boundaries. Daily rows retain missing days and fields. The range mean is the average
  of available DMI daily means, never (min+max)/2.
* One climate station is used for a result. Nearby selection evaluates at most five
  candidates, ranks returned metric coverage (nearest wins ties), and retains applicable
  validity segments including historically closed stations. Capability catalogs for
  observations and climate are independent. Coverage is not inferred from station status.
* Observation min/max are **sampled observed extrema**, not official daily statistics.
  No complete sampling claim is made without an established expected cadence.
* **Legacy DMI ForecastClient** forecasts pin a consecutive advertised run, retain initialization/grid/valid times,
  and restart discovery once if a run expires. Temperature conversion requires Kelvin
  metadata. Daily extrema use preceding-hour interval parameters with endpoints strictly
  after local midnight and at or before the next independently constructed midnight.
  Duplicate, null, misaligned and initialization-boundary intervals cannot establish a
  complete 23/24/25-hour day. Partial extrema are explicitly partial.
* Legacy DMI forecast run coverage is approximately 60 hours from initialization, not from now.
  Forecast precipitation aggregation and gust intervals are blocked pending verification;
  sunshine duration is unsupported, with no radiation/cloud proxy. Wind/humidity are
  timestamped samples, not continuous daily extrema; their day is [midnight, next midnight).
  No long-range forecasts or historical forecast archive.
* Expanded history preserves explicit per-field states (NotRequested, Unsupported, Missing,
  Partial, Complete), definitions, coverage and raw records. Trace precipitation (-0.1) is
  preserved but excluded from exact sums; validity=false is excluded, unknown QC codes
  are not guessed. Sunshine daily units are hours, not the hourly product's minutes.
  Range means are means of daily means; range wind direction is not calculated.
* Expanded station selection equally weights requested groups, with usable temperature
  as anchor when requested; distance and ordinal station ID break ties. Explicit stations
  are authoritative even with unsupported fields. TemperatureService retains its existing
  stricter temperature-capability station selection.

See [verified/blocked source contracts and exact schemas](../../docs/WEATHER-FIELD-CONTRACTS.md).
`WeatherFields.ParseMetrics` accepts the CLI-style selector; SDK flags reject zero/unknown
bits. Raw parameter queries remain available for investigating blocked products.

Data: [DMI Open Data](https://opendataapi.dmi.dk), licensed
[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
Retain attribution and identify conversions/aggregations in derived exports.
The SDK software is MIT-licensed, independently of the data license.
