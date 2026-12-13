# Weather field contracts: history schema 2.0, forecast schema 3.0

CLI forecast contracts below referring to DMI/run-based schema 2.0 are legacy
SDK reference only, superseded by the Open-Meteo schema 3.0 section below.
DMI historical and observation contracts remain unchanged.

Checked 2026-12-13 using read-only public DMI endpoints. Ordinary tests are offline.
This is the enabling matrix for WEATHER-FIELDS-PLAN.md, not a claim that every gate
in that plan passed. Blocked statistics stay explicitly Unsupported.

## Official evidence

- https://www.dmi.dk/friedata/dokumentation/climate-data
  (day definitions, QC, validity, special codes, calculation methods).
- https://www.dmi.dk/friedata/dokumentation/climate-data/parameters-for-station-value
  (units, daily availability, geography, sunshine algorithm change).
- https://www.dmi.dk/friedata/dokumentation/meteorological-observations-data
  (underlying wind measurement at 10 m; temperature/humidity at 2 m).
- https://opendataapi.dmi.dk/v2/climateData/collections/station/items?limit=1000
  (capability segments; sunshine found at e.g. 06188, not inferred absent globally).
- https://opendataapi.dmi.dk/v1/forecastedr/collections/harmonie_dini_sf
- https://opendataapi.dmi.dk/v1/forecastedr/collections/harmonie_dini_sf/instances/2026-12-13T030000Z
  (units and parameter descriptions).

All accessed on the date above. The former opendatadocs.dmi.govcloud.dk URLs and
climate `/parameter/items` and `/queryables` probes returned 404; these are not evidence
of unavailable weather parameters. The current official documentation lives on dmi.dk.

### Representative responses

`tests/DMI.Tests/Fixtures/weather/` contains actual response bodies:

- `climate-station.json`: extracted 06188 segments from the first catalog page;
  not a complete global station catalog.
- `climate-acc_precip.json`, `climate-mean_wind_speed.json`,
  `climate-max_wind_speed_10min.json`, `climate-mean_wind_dir.json`,
  `climate-mean_relative_hum.json`, `climate-min_relative_hum.json`,
  `climate-sunshine.json`: station 06188, daily, query interval
  `2025-01-03T00:00:00Z/2025-01-06T00:00:00Z`, limit 5.
  The minimum-humidity query returned **no records**: documented support is not
  evidence of returned station/date coverage. Other responses contain Jan 4–6.
- `forecast-instance.json`, `forecast-weather.json`: pinned run above, requested
  POINT(12.5683 55.6761), returned point (12.562736751058935, 55.68035305486726),
  61 consecutive steps from initialization through +60 h. Includes two successive
  precipitation steps, initialization, both local-midnight endpoints of Dec 14,
  and partial Dec 13. Request parameters: total-precipitation, wind-speed-10m,
  wind-dir-10m, gust-wind-speed-10m, relative-humidity-2m. No inference about
  accumulation/reset semantics is made from the observed numeric sequence alone.

## Historical matrix

Source `from`/`to`, raw values, QC, validity, counts and revisions remain in `records`.
DMI Danish daily fields use consecutive local midnights, usually encoded from
00:00:00.001 to the following midnight. Greenland/Faroe climate days can be
06–06 UTC; manual Greenland precipitation can be 12–12 UTC. Source intervals
are authoritative, not reconstructed or proportionally split. The joined date is
the Copenhagen date of source `from` (the existing temperature labeling behavior).
A warning discloses nonstandard/incompatible windows. Do not interpret that label
as a converted common interval. Danish QC may itself interpolate nearby source
stations; this SDK never performs station splicing.

| Output statistic | Parameter | Unit | Enabled contract |
|---|---|---|---|
| temperature_min_c / max / mean | existing IDs | °C | Existing daily contract preserved |
| precipitation_mm | acc_precip | mm | Sum of source hourly precipitation over source day; all precipitation, not rain-only |
| wind_mean_ms | mean_wind_speed | m/s | 10 m; mean of hourly means, daily mean |
| wind_max_10min_ms | max_wind_speed_10min | m/s | 10 m; highest 10-minute mean, **not gust** |
| wind_direction_deg | mean_wind_dir | degrees true | 10 m; source mean of components, direction from; 360 north, 0 calm |
| humidity_mean_pct | mean_relative_hum | % | 2 m; daily mean of hourly relative humidity |
| humidity_min_pct | min_relative_hum | % | 2 m; lowest hourly mean; documented daily support, representative station data missing |
| humidity_max_pct | max_relative_hum | % | **Blocked**: availability table says no daily support, calculation section describes daily maximum; clarification required |
| sunshine_hours | bright_sunshine | hours | Sum of hourly sunshine minutes divided by 60; Danish local day; source algorithm changed week 11 2026 |

Historical optional gusts are not enabled: `max_wind_speed_3sec` has documented
fallback estimates, and is not needed to expose verified 10-minute wind maxima.
DMI notes Greenland mean wind speed is not calculated correctly before 2024;
the expanded service excludes those values while retaining raw records.

Precipitation code -0.1 means traces <0.1 kg/m². Preserve the code; exclude it
from exact totals and complete coverage, with an explicit reason. Do not map it
to zero, count wet days, or sum negative rainfall. Calm direction is undefined,
not north. Sunshine zero is a report. `validity=false` excludes a record from
usable coverage but retains it. Unknown QC codes are retained, not interpreted;
QC alone cannot prove annual quality control. Conflicting values **or windows**
are unusable. Raw record count and reported day count are distinct.

Range summaries sum available exact precipitation/sunshine (partial when incomplete),
average available daily mean speeds/humidity/temperature (not sample weighted),
and retain tied extrema dates. Direction has **no range average or extrema**.

## Forecast matrix

| Statistic | Unit metadata | Enabled contract |
|---|---|---|
| temperature sample / preceding-hour min/max | K | Existing Kelvin conversion and paired hourly extrema contract |
| wind speed | m s**-1 | 10 m timestamped samples; arithmetic mean of available samples and sampled maximum |
| wind direction | degrees | 10 m from true north; hourly only; no daily direction scalar; zero speed means undefined direction |
| relative humidity | 0-100 | 2 m percent samples; mean, sampled min/max (not continuous extrema) |
| precipitation | Kg * m**-2 | **Blocked**: initialization reference, reset/interval semantics not established; no differencing/integration enabled |
| gust | m s**-1 | **Blocked**: advertised speed but averaging period/interval endpoints unverified |
| sunshine | none | **Unsupported**: no direct duration parameter advertised; radiation never substituted |

Samples are not claimed to have interval support. Daily sample set is [local
midnight, next midnight), expected one sample per hour, including DST 23/25-hour
days. Temperature interval endpoints remain (midnight, next midnight]. Hourly
raw rows include that last endpoint for temperature; sampled daily statistics
exclude it. Complete sample coverage does not claim continuous extrema.
All enabled parameters are fetched in one pinned run/point query. Run expiry
restarts discovery and the entire query once. Metadata units must match exactly;
a percent/fraction mismatch fails rather than silently multiplying by 100.
No observation blending, horizon extension, solar proxy or cross-run baseline.

## Public SDK

`WeatherMetrics` is a flags enum; `WeatherFields.ParseMetrics(null)` means all.
Empty/unknown names and `all` mixed with names are rejected. Duplicates collapse.
`HistoricalWeatherService.GetHistoryAsync` and `ForecastClient.GetWeatherAsync`
return typed expanded results. The legacy temperature API/records remain unchanged.
Raw climate parameter queries and raw forecast point queries remain available.

History selection evaluates at most five nearby stations sequentially, allows
optional parameter gaps, and uses one station for all dates/fields. A usable
temperature group anchors automatic requests containing temperature. Otherwise
at least one requested usable field is necessary for CLI success. Scoring averages
usable/expected within each requested group, then equally across groups; unsupported
statistics contribute zero. Distance (maximum across overlapping segments), then
ordinal station ID break ties. Explicit stations are authoritative even if every
requested statistic is unsupported. Metadata capability is never called returned
coverage. Automatic results without the required usable temperature anchor retain
all fields/reasons but return CLI exit 3; explicit stations and requests excluding
temperature do not require an anchor. Explicit closed stations retain their metadata
and unsupported-date gaps without replacement. Legacy TemperatureService selection
is intentionally unchanged. Fetching and raw daily joins are shared.

## JSON schema 2.0

History retains this schema; the former CLI forecast schema is superseded below.
Success envelope stays `{data, meta, warnings}`;
error envelope stays `{error:{code,message}}`. Properties use camelCase. Numbers
below are nullable doubles; dates/times are ISO strings, never locale formatted.
Status strings are exactly `NotRequested`, `Unsupported`, `Missing`, `Partial`,
`Complete`. NotRequested entries remain in SDK/JSON dictionaries, but not CSV/table.

- `meta`: schemaVersion=`2.0`, product, source, sourceUrl, license, timezone,
  metrics (ordered string array), fields (requested definition dictionary),
  sourceIdentity, requestedRange, coverage, retrievedAt, cache. No global units.
- Definition: name, metric (numeric SDK flag), parameter, unit, method,
  summaryMethod, heightMetres (nullable), unavailableReason (nullable string).
- Field: definition, value (nullable double), status, coverage, reason (nullable).
- Coverage: expected, reported, usable (integer counts), complete (boolean).
- Historical `data`: station, from, to, metrics (flags), days, summary,
  retrievedAt, warnings, complete, usable, temperatureAnchorRequired, anchorSatisfied,
  selectionScore. Day: date, stationId, fields,
  records (unchanged ClimateValue records, including raw metadata), stationSegments.
- Historical summary dictionary: definition, value, lowest, lowestDates, highest,
  highestDates, status, coverage, reason. `--summary` changes table/CSV presentation only;
  JSON retains the full result and raw records. Direction summary scalar/extrema are null.
- Forecast `data`: run (including raw metadata), requestedCoordinate, gridCoordinate
  (nullable), date, metrics, samples, daily, retrievedAt, warnings, complete, usable.
  Sample: source (legacy ForecastSample including sourceTime/sourceMetadata), fields.
  Daily is a field dictionary. Direction's daily value is null with sample coverage.
  `--daily` affects table/CSV presentation, not JSON retention of raw samples.

Exact dictionary/CSV field order:

History: temperature_min_c, temperature_max_c, temperature_mean_c,
precipitation_mm, wind_mean_ms, wind_max_10min_ms, wind_direction_deg,
humidity_mean_pct, humidity_min_pct, humidity_max_pct, sunshine_hours.

Forecast: temperature_c, temperature_min_c, temperature_max_c, precipitation_mm,
wind_mean_ms, wind_sampled_max_ms, wind_direction_deg, wind_gust_ms,
humidity_mean_pct, humidity_sampled_min_pct, humidity_sampled_max_pct, sunshine_hours.

## CSV order and provenance

Daily history starts `date,station_id,station_segments`. Daily forecast starts
`date`; hourly forecast starts `valid_time,source_time`. Both forecast views next include
model_initialization,requested_latitude,requested_longitude,grid_latitude,grid_longitude.
For each requested field
in catalog order append `NAME,NAME_status,NAME_expected,NAME_reported,NAME_usable,
NAME_reason`. Numeric nulls are blank, not zero. Then append source, source_url,
license, product, source_identity, timezone, retrieved_at, cache_age_seconds,
stale_cache, field_metadata, source_records. CSV metadata envelope may append coverage/method when applicable;
full structured metadata is in the `.meta.json` sidecar, or retained provenance
columns for stdout. `field_metadata` includes parameter, per-field unit, height
and method; source_records retains raw timestamps/intervals and QC.
Summary rows use field,value,unit,status,expected,reported,usable,lowest,lowest_dates,
highest,highest_dates,method,reason,station_id,field_metadata,source,source_url,license,
product,source_identity,timezone,retrieved_at,cache_age_seconds,stale_cache,source_records. Every summary row retains
its parameter's source records. Forecast daily rows retain all source samples.

CLI defaults intentionally expand to all groups. Exit 3 retains the full result
for no usable data, an unsatisfied automatic temperature anchor, or failed
`--require-complete`, including unsupported fields
in the denominator. Because maximum humidity, forecast rainfall/gusts/sunshine
remain blocked, narrow `--metrics temperature` for a potentially complete request.
No publication, tags or releases were performed as part of implementation.

## Remaining verification/release work

Forecast precipitation and gust interval contracts must be resolved before those
statistics are enabled. Clarify daily maximum humidity. Confirm historical
minimum humidity on a capable station/date with records, regional legacy day
labeling (especially Greenland manual precipitation), Greenland pre-2024 wind,
source sunshine definition changes, and expanded full-year live acceptance.
Local isolated expanded/legacy NuGet consumers, Linux x64 standalone expanded-metric
smoke and network-disabled no-runtime container smoke passed; see VERIFICATION.md.
The opt-in actual Linux archive installer/update test also passed locally. Native CI
on the other target OSes/architectures still requires execution. This matrix is not
evidence that remaining acceptance checks passed.

## Open-Meteo CLI forecast schema 3.0

Checked 2026-12-13 against https://open-meteo.com/en/docs and
https://open-meteo.com/en/terms, plus a read-only public Forecast API probe.
The committed `Fixtures/open-meteo/forecast.json` is a sanitized synthetic fixture
with verified wire units/timestamps, not a verbatim observed forecast. No live CI dependency.

- Endpoint: HTTPS api.open-meteo.com/v1/forecast, default model selection, no key.
  Free access is non-commercial only; fewer than 10,000 calls/day, 5,000/hour and
  600/minute. Commercial subscription support is outside scope.
- Attribution: Open-Meteo, https://open-meteo.com/, CC BY 4.0.
- Requests explicitly select Celsius, m/s, mm, Europe/Copenhagen and Unix time.
  Selectors today/tomorrow/days (1–7 inclusive dates, days includes today) conflict.
  No selector means today; daily is default; hourly/daily conflict.
- Daily provider fields: WMO weather_code (most severe daily condition),
  temperature_2m_min/max, apparent_temperature_min/max, precipitation_sum,
  precipitation_probability_max, wind_speed_10m_max, wind_gusts_10m_max,
  wind_direction_10m_dominant, sunshine_duration, sunrise/sunset.
- Daily probability is maximum hourly precipitation probability, **not** whole-day
  event probability. Precipitation includes rain/showers/snow water equivalent.
  Sunshine is duration seconds / 3600, not cloud cover or radiation.
- Hourly: weather_code, temperature_2m, apparent_temperature, precipitation,
  precipitation_probability, wind_speed_10m, wind_gusts_10m, wind_direction_10m,
  relative_humidity_2m, sunshine_duration. Conditions are always requested;
  other variables follow selected metric groups.
- Daily humidity is explicitly mean/min/max of available hourly samples in the
  actual Copenhagen calendar day. It alone needs hourly values for daily completeness.
- Unix hourly instants are converted using Copenhagen timezone rules, never one fixed
  returned offset. Padded requests cover both ends, then filter [local midnight,
  next midnight), creating explicit missing rows for absent hours (23/24/25).
  Daily wire labels use provider fixed-offset midnight, not inferred instant labels.
  **Provider daily boundaries ignore DST changes** and can differ from actual local
  days: the CLI discloses a warning, preserving the provider summaries unchanged.
- Malformed arrays, units, duplicate/unordered times and invalid values are API errors.
  Null means Missing, never zero; missing dates are explicit unavailable periods.
  Unknown integer WMO codes retain the number and an unknown-code description.

Success/error envelopes are unchanged. `meta.schemaVersion="3.0"`, product=forecast,
source/sourceUrl/license, timezone, view, metrics, fields, units (per-field map),
sourceIdentity (requestedCoordinate/gridCoordinate), requestedRange (from/to),
coverage (complete/usable), retrievedAt, cache, transformation. No model run ID.

`data`: requestedCoordinate, gridCoordinate, from, to, timezone, retrievedAt,
periods, warnings, provider, sourceUrl, license, complete, usable.
Period: date, time (nullable ISO offset instant; null for daily), weatherCode
(nullable integer), conditions, fields, sunrise/sunset (nullable offset instants),
complete. Fields use the schema 2.0 WeatherField definition/value/status/coverage/reason
shape; unrequested fields are omitted. Daylight is optional and nullable (including polar night).

Daily field order: temperature_min_c, temperature_max_c, temperature_feels_like_min_c,
temperature_feels_like_max_c, precipitation_mm, precipitation_probability_max_pct,
wind_speed_max_ms, wind_gust_max_ms, wind_direction_deg, sunshine_hours; then
humidity_mean_pct, humidity_min_pct, humidity_max_pct when requested.
Hourly: temperature_c, temperature_feels_like_c, precipitation_mm,
precipitation_probability_pct, wind_speed_ms, wind_gust_ms, wind_direction_deg,
humidity_pct, sunshine_hours. Units °C, mm, %, m/s, °, hours are validated before conversion.

CSV starts date, optional local_time, weather_code, conditions, complete, product; then each
selected field's NAME, NAME_status, NAME_unit, NAME_method, NAME_expected,
NAME_reported, NAME_usable, NAME_reason; optional daily sunrise/sunset;
requested_latitude/longitude, grid_latitude/longitude, cache_age_seconds, stale_cache.
The shared exporter appends source, source_url, license, units, timezone, retrieved_at,
source_identity, coverage, method. Numeric precision is retained; nulls are blank.
`--output FILE` writes the existing metadata/warnings sidecar. Table output rounds
numbers, uses compass directions and retains offsets for repeated hours.
Secondary humidity/sunshine details are grouped; other detail is available in exports.

The cache validates selected wire arrays/units before admission, uses a provider-specific
15-minute TTL and URL/query identity, retains original retrieval time and honors
refresh/no-cache/explicit stale fallback. No DMI requests occur on the CLI forecast path.
Legacy Core ForecastClient methods and fixtures remain supported.

