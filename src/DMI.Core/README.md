# DMI.Core

Independent .NET 10 SDK for DMI Open Data. No API key, CLI, configuration files,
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

var latest = await new ObservationClient(http).GetLatestAsync("06180");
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
* Forecasts pin a consecutive advertised run, retain initialization/grid/valid times,
  and restart discovery once if a run expires. Temperature conversion requires Kelvin
  metadata. Daily extrema use preceding-hour interval parameters with endpoints strictly
  after local midnight and at or before the next independently constructed midnight.
  Duplicate, null, misaligned and initialization-boundary intervals cannot establish a
  complete 23/24/25-hour day. Partial extrema are explicitly partial.
* Forecast run coverage is approximately 60 hours from initialization, not from now.
  No precipitation aggregation, long-range forecasts or historical forecast archive.

Data: [DMI Open Data](https://opendataapi.dmi.dk), licensed
[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
Retain attribution and identify conversions/aggregations in derived exports.
The SDK software is MIT-licensed, independently of the data license.
