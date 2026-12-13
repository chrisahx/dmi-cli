# Historical and forecast weather fields — implementation plan

Implementation evidence and exact schema: [WEATHER-FIELD-CONTRACTS.md](WEATHER-FIELD-CONTRACTS.md).
Verified historical fields and forecast sampled wind/humidity are implemented, including
selectors, explicit field states, schema 2.0 and compatible temperature SDK APIs.
Forecast precipitation/gust intervals and daily maximum humidity remain blocked by the
verification gates; forecast sunshine is explicitly unsupported. See
[VERIFICATION.md](VERIFICATION.md) for completed local checks and remaining live/native
release acceptance. The phases below are not a claim that those remaining gates passed.

## 1. Objective and scope

Extend both `history` and `forecast` beyond temperature with:

- Precipitation.
- Wind speed, wind direction, and gusts where available.
- Relative humidity.
- Sunshine duration where supported by a verified source contract.

This is a follow-up to `PLAN.md`, based on the implemented SDK and CLI. It supersedes
that plan's temperature-only scope and its deferral of forecast rainfall **only after
the verification gates below pass**. This document does not implement these features.

Keep the two production projects and existing dependency boundary: all DMI requests,
units, temporal interpretation, joining and summaries belong in `DMI.Core`; selectors,
configuration, caching, presentation and export policy belong in `DMI.Cli`.
No database, geocoding, station splicing, observation/forecast blending, new forecast
model, historical forecast archive, or observation-command expansion in this change.

## 2. Current implementation and constraints

- `ClimateClient.GetDailyValuesAsync` already accepts a raw parameter ID, uses daily
  resolution, traverses pages and splits intervals into sequential 31-day chunks.
- `TemperatureService` hardcodes three climate parameters, station selection, daily
  joins and temperature summaries. Reuse its behavior without breaking its public API.
- `ForecastClient.GetTemperatureAsync` discovers and pins a run, validates Kelvin
  metadata, retrieves GeoJSON and checks preceding-hour temperature extrema coverage.
- Public result records and CLI rendering currently assume temperature and a single
  `units = Celsius` metadata value. Mixed weather fields require per-field units.
- Existing history station selection requires every temperature parameter. Requiring
  every new parameter on every station could eliminate otherwise useful stations.
- Existing forecasts are approximately 60 hours from model initialization. New fields
  must not change that limit or silently combine different model runs/grid points.

## 3. Contract verification — first implementation gate

Treat the following IDs as investigation candidates, not promises of available daily
values or proven aggregation semantics. Record official documentation URLs, access
dates, representative response fixtures, units and actual source boundaries in a
field-contract document before enabling each field.

### Historical climate fields

| Group | Proposed daily values | Candidate DMI parameters | Required verification |
|---|---|---|---|
| Temperature | Existing daily min/max/mean, °C | `min_temp`, `max_temp_w_date`, `mean_temp` | Preserve existing contract |
| Precipitation | Daily total, mm water equivalent | `acc_precip` | Daily support; exact accumulation window/day label; zero/trace/missing conventions; rain versus all precipitation |
| Wind | Daily mean speed and highest 10-minute mean, m/s; daily mean direction, degrees true | `mean_wind_speed`, `max_wind_speed_10min`, `mean_wind_dir` | Measurement height, averaging/window definitions, direction convention and calm handling |
| Humidity | Daily mean/min/max relative humidity, % | `mean_relative_hum`, `min_relative_hum`, `max_relative_hum` | Daily availability, units, day definition and QC |
| Sunshine | Daily bright-sunshine duration, hours | Discover from climate parameter metadata and capable station catalogs | Actual parameter ID, duration definition, units, day boundaries and station/date availability |

The committed climate station fixture advertises precipitation, wind and humidity IDs
above, but is one station version and does not establish universal support. It does
not advertise sunshine; do not conclude sunshine is globally unavailable from that.
Do not call `max_wind_speed_10min` a gust. Historical gusts are optional only if a
separate daily gust statistic is found and verified.

### Forecast fields

The committed `harmonie_dini_sf` collection fixture advertises these candidates:

| Group | Candidate parameters | Required verification |
|---|---|---|
| Precipitation | `total-precipitation`; optionally rain/solid precipitation parameters | Accumulation since initialization versus per interval; resets; reference time; timestep widths; liquid-water-equivalent units; rain versus total |
| Wind | `wind-speed-10m`, `wind-dir-10m`, `gust-wind-speed-10m` | m/s and degrees true; instantaneous versus interval values; gust averaging period and endpoints |
| Humidity | `relative-humidity-2m` | Percent versus fraction, valid ranges, sampling/interval semantics |
| Sunshine | Discover a direct sunshine-duration parameter first | Whether a true duration forecast exists and how it is defined |
| Optional solar alternative | `direct-solar-exposure`, `global-radiation-flux`, or related parameters | Accumulated energy versus flux, reference time, sampling/interval semantics and units |

The current fixture includes radiation parameters but no explicit sunshine-duration
parameter. Radiation (W/m² or J/m²), cloud cover and sunshine duration (hours) are
**not interchangeable**. If direct sunshine duration is unavailable:

1. Return sunshine as unsupported, with an explicit reason.
2. Do not invent sunshine hours, infer them from cloud cover, or reuse radiation as
   a column named sunshine.
3. An optional later `solar` metric may expose verified radiation under its own name
   and units. It is not a prerequisite for this change and does not satisfy sunshine.

Verify representative hourly forecast payloads, not metadata alone. Capture at least
two successive accumulation steps, initialization, the last local-midnight endpoint,
and an instance with partial-day coverage. Respect 429/Retry-After; no live dependency
in ordinary tests. A blocked field remains explicitly unavailable; unrelated verified
fields can ship independently.

## 4. Data and aggregation contracts

### Shared rules

- Preserve missing/null values, raw timestamp strings, source intervals, QC, sample
  counts, invalidity indicators and conflicting revisions. Missing is never zero.
- Define how explicit source invalidity affects usability; retain the raw record and
  exclude values documented as unusable from complete-data claims. Do not guess the
  meaning of unknown QC codes.
- Retain each field's source parameter, unit, height, method, source identity and
  coverage. Different fields on the same row may have different coverage/windows.
- Use Copenhagen local dates, independent consecutive local midnights and existing
  inclusive historical selectors. Do not force a precipitation measurement window
  into a midnight-to-midnight definition if DMI defines it differently.
- Cross-field summaries must disclose incompatible source day definitions. Preserve
  DMI's documented climate-day label and actual window rather than fabricating a
  common interval or splitting official daily totals proportionally.
- Track expected/reported/usable values, unsupported fields and partial intervals
  separately. A value of zero is a report; an unsupported field is not a dry/calm day.

### Historical summaries

- Temperature: keep current extrema, tied dates and average of available daily means.
- Precipitation: sum available verified daily totals; show reported/expected days,
  largest reported daily total and tied dates. Label incomplete sums as partial totals,
  never complete annual totals. Defer wet-day counts until a threshold/trace contract
  is explicitly documented.
- Wind: average available DMI daily mean speeds; highest reported daily maximum
  10-minute mean and tied dates. Keep gusts separate if available. Do not present an
  average of daily means as a sample-weighted source-period mean.
- Direction: expose DMI's daily mean direction. Do not arithmetically average degrees
  across the requested range. Defer a range prevailing direction unless a documented
  circular/vector method and weighting are implemented; treat calm/undefined direction
  as missing and report an undefined resultant rather than choosing an arbitrary angle.
- Humidity: average available DMI daily means; lowest daily minimum and highest daily
  maximum with tied dates; per-statistic coverage.
- Sunshine: sum available verified daily durations in hours; largest reported daily
  duration and tied dates; label incomplete range totals as partial.

### Forecast daily aggregation

All fields in one logical result must use the same pinned run and returned grid point.
If the run expires, rediscover once and restart **all** parameter requests; never keep
some fields from the expired run. Validate metadata units for every field.

- Temperature: retain existing preceding-hour extrema rules and 23/24/25-hour checks.
- Precipitation: if cumulative from initialization, subtract verified consecutive
  boundary accumulations from the same run. Daily total requires both local-day
  boundaries and complete supported intervals. If per-interval, sum only verified
  nonoverlapping intervals belonging to that day. Never sum cumulative snapshots.
  Never assume a missing baseline is zero, bridge an unexplained reset, or use a
  different run's baseline. Document numeric tolerance before treating a tiny negative
  difference as roundoff; unexplained negative deltas are unusable, not silently clipped.
  A kg/m² to mm conversion applies to verified water-equivalent precipitation, not
  snow depth. A rate is not a total unless its integration semantics are verified.
- Wind: label extrema of instantaneous values as sampled forecast extrema, not
  continuous daily extrema. Use time-weighted daily means only when interval support
  is established; otherwise label a mean of available samples precisely. Gust maxima
  require the documented gust interval coverage before a complete-day claim.
- Direction: show hourly direction; do not average degrees. Any daily vector-derived
  direction must specify meteorological convention, calm handling and weighting;
  otherwise omit the daily direction summary while retaining hourly values.
- Humidity: distinguish sampled daily min/max and mean of samples from interval-based
  daily statistics. Report expected cadence, valid timestamps and sampling coverage;
  complete sample coverage is not a claim of continuous extrema.
- Sunshine: aggregate only a verified duration/interval product. If unavailable, keep
  the explicit unsupported state. Never substitute unlabelled solar proxies.

For interval products, include the final midnight endpoint when its preceding interval
belongs to the requested day. For instantaneous series, define the day's sample set
separately, normally [start, end); do not blindly reuse temperature-extrema endpoints.
Today stays forecast-only and often partial. Do not fill earlier hours with observations.

## 5. SDK design and compatibility

Add a small fixed field-definition catalog and typed models, not a plugin framework:

- `WeatherMetrics` / typed request options for temperature, precipitation, wind,
  humidity and sunshine.
- A field definition records parameter IDs, units, temporal semantics, validation,
  conversion, coverage requirements and availability status.
- Add `HistoricalWeatherService` and typed daily weather/range-summary results.
  Extract reusable station selection, fetching and joining from `TemperatureService`.
- Add a general `ForecastClient.GetWeatherAsync` with typed hourly/daily results.
  Reuse run discovery, point querying and transport rather than duplicating them.
- Represent metric states explicitly: not requested, unsupported, missing, partial,
  complete. Include reasons and field-level provenance/coverage. Do not conflate an
  unsupported product with a supported product that returned no data.
- Preserve the existing temperature-only public records and methods as compatible
  wrappers/projections, including current temperature station-selection behavior.
- Keep raw parameter queries available through the existing client.

Retain bounded candidate search and sequential/bounded request concurrency. Batch
forecast parameters only where verified safe; split large requests with the existing
retry/budget/cancellation behavior. Cache identity must include the complete parameter
selection and pinned run; never satisfy a broad request from a temperature-only entry.

## 6. Station selection and partial coverage

Default to one historical station for the entire result, including new fields.
Never secretly select a different station for each field or date.

- Discover per-parameter capability and metadata validity, including closed stations
  and relocations. Catalog capability is not proof of actual returned daily coverage.
- An explicit station is authoritative: return supported fields plus explicit gaps and
  unsupported reasons. Do not replace it automatically.
- Automatic selection considers a bounded nearby candidate set. For the expanded
  default request, keep usable temperature as the anchor, then rank candidates by
  returned normalized coverage across requested groups, with equal group weights so
  three humidity statistics do not outweigh one precipitation statistic merely by count.
  Specify distance and station-ID tie breaks and test the scoring deterministically.
- A request excluding temperature must not require temperature capability. Require at
  least one usable requested metric for a successful result.
- Do not require every optional parameter during catalog filtering: that could remove
  all nearby stations because sunshine is sparse. Report the fields a station lacks.
- When no candidate supports a requested group, return its unsupported/missing status
  and suggest inspecting stations; no unlimited geographic expansion.
- Extend `stations` with the same metric selector and show per-group support. Include
  selection score/reason, distance and applicable metadata segments in provenance.

## 7. CLI and output contract

Recommended behavior: expand `history` and `forecast` defaults to all five metric groups,
so the user's existing commands show the added weather without extra flags. Treat this
as an intentional documented output change, not a silent backwards-compatible promise.

Add the same explicit selector to history, forecast and climate station discovery:

```sh
dmi history --date yesterday
dmi history --year 2025 --summary
dmi history --date yesterday --metrics temperature,precipitation,wind,humidity,sunshine
dmi history --date yesterday --metrics temperature
dmi history --year 2025 --metrics precipitation,sunshine --format csv --output weather.csv

dmi stations --source climate --date 2025-01-04 --metrics precipitation,sunshine

dmi forecast --tomorrow --daily
dmi forecast --tomorrow --hourly --metrics precipitation,wind,humidity
dmi forecast --today --daily --metrics all --require-complete
```

Reject unknown/empty metric names and `all` combined with individual groups. Deduplicate
repeated group names deterministically. Keep existing location/date selectors and cache
flags; do not add a separate command for each field.

### Human output

- Daily tables show compact, unit-labelled temperature, precipitation, wind, humidity
  and sunshine columns. Distinguish wind gusts from maximum 10-minute means.
- Distinguish unsupported, missing and partial values with a legend; never print zero
  for any of these states. Show partial aggregates as partial.
- Forecast hourly and daily views label sampled versus interval-derived statistics.
- Replace the large normal-output metadata JSON dump with a concise station/model,
  distance/grid, coverage and warning footer plus a readable summary. Full provenance
  remains in JSON/CSV metadata. Split wide groups into readable tables if necessary.

### JSON and CSV

- Introduce a documented schema version 2.0 for expanded history/forecast output,
  retaining the success/error envelopes. Other command schemas need not change.
- Use per-field units and methods; the existing global `units: Celsius` cannot describe
  mixed fields. Preserve raw records and all source identities/intervals.
- Publish exact JSON field names, nullable types, status values, CSV column order and
  provenance/coverage columns before implementation tests are finalized.
- CSV uses explicit names such as `precipitation_mm`, `wind_mean_ms`,
  `wind_max_10min_ms`, `wind_gust_ms`, `humidity_mean_pct`, `sunshine_hours`, plus
  field status/coverage. Only expose verified statistics; blanks are not zero.
- Preserve the metadata sidecar and stdout provenance/attribution. Existing temperature
  SDK wrappers stay compatible, but document changed CLI JSON/CSV schemas and defaults.

Exit semantics remain: 0 usable complete or explicitly partial data; 1 service/state
failure; 2 invalid arguments; 3 no usable requested data or failed `--require-complete`;
130 cancellation. Completeness is evaluated over all explicitly/default-requested groups
and each group's declared statistic contract. Unsupported sunshine therefore prevents
`--require-complete` for `--metrics all`; users can narrow the selector. Retain the
result and reasons when returning 3. Do not silently drop unsupported groups from the
completeness denominator.

## 8. Implementation sequence and acceptance checks

### Phase 1 — Verify contracts and capture fixtures

Discover historical sunshine capabilities; verify daily climate parameter support,
units and day definitions. Verify forecast precipitation accumulations, wind/gust and
humidity payloads, and investigate direct forecast sunshine duration. Commit a contract
matrix recording verified, unsupported and unresolved fields with evidence.

**Done when:** every proposed displayed statistic has a documented source/window/unit
contract or an explicit blocked/unsupported status. Unverified totals are not enabled.

### Phase 2 — Shared typed field model and compatible SDK extraction

Add metric selection, per-field status/provenance/coverage and typed weather results.
Extract shared historical orchestration without changing temperature wrappers. Add the
general pinned forecast operation and deterministic station selection policy.

**Done when:** existing tests and isolated temperature-only NuGet consumer still pass;
new APIs operate against fixtures without CLI dependencies.

### Phase 3 — Historical precipitation, wind and humidity

Implement verified daily queries, joins, per-field coverage and range summaries. Update
station discovery and selection; preserve conflicting records and missing days.

**Done when:** a past day and a full-year fixture produce correct values and partial
summaries for every requested field, with no station splicing or mislabeled wind.

### Phase 4 — Forecast precipitation, wind and humidity

Implement verified accumulation differencing/integration, hourly values and daily
summaries, pinned-run consistency and metric-specific temporal coverage.

**Done when:** today/tomorrow respect actual run coverage; rain totals require valid
boundaries; sampled statistics are labelled; expired runs restart every field together.

### Phase 5 — Sunshine and explicit unsupported behavior

Implement historical sunshine if its daily duration contract is verified. Implement
forecast duration only if a suitable parameter exists. Otherwise ship an explicit,
documented unsupported state; do not block independently verified groups or invent a
proxy. Any optional solar alternative requires a separately named contract and tests.

**Done when:** sunshine hours are source-backed, or unavailable with an actionable reason.

### Phase 6 — CLI, exports, documentation and release verification

Add selectors, expanded tables, compact human footers, schema 2.0 and CSV sidecars.
Update SDK examples, data definitions, attribution, compatibility notes and smoke tests.
Run existing installer/package/no-runtime checks and native CI jobs before release.

**Done when:** single-day, annual, hourly and daily outputs retain units, missingness,
coverage and provenance; temperature-only use remains available; no publishing without
maintainer approval.

## 9. Required tests

Normal tests remain offline, using sanitized fixtures, fake HTTP, injected clocks and
real temporary files. Extend the existing single .NET test project.

- Exact parameter queries, unit conversion, batching/chunking, cache key separation,
  short-page pagination, cancellation, 429/retries, malformed data and actionable 413.
- Station capabilities by metric and validity segment; sparse sunshine; explicit station
  overrides; unequal group parameter counts; deterministic selection; no field splicing.
- Missing versus zero precipitation/sunshine; trace conventions; null/invalid/QC values;
  revisions/conflicts; per-field missing dates and incompatible source day windows.
- Full year, leap year, source year boundaries and both DST transitions.
- Partial totals versus complete totals; tied extremes; mean-of-daily-means labelling;
  wind maximum versus gust; circular 359°/1° cases, calm and undefined direction.
- Forecast cumulative versus interval data; baseline missing at midnight; reset/negative
  deltas; irregular/missing intervals; next-midnight endpoint; 23/24/25-hour days;
  initialization boundaries; partially covered today; no mixed runs or grid points.
- Forecast percent versus fraction metadata; sampled versus interval statistics;
  unsupported sunshine; radiation never mislabeled as hours of sunshine.
- Metric selector validation, default selection, concise tables, schema version and
  per-field units, stable CSV/sidecars, no machine-output contamination, exit 3 with
  preserved partial results and `--require-complete` including unsupported fields.
- Existing temperature API compatibility and isolated expanded SDK consumer; standalone
  archive/no-runtime smoke queries exercising a non-temperature metric from fixtures.

Opt-in read-only live acceptance: compare a historical day and a year for every enabled
metric against source records; test an explicitly incomplete station; pin a forecast
run and independently recompute one complete local day's precipitation and other daily
statistics from raw responses. Verify each supported sunshine path or its unsupported
status. Keep API availability and live DMI rate limits out of normal CI.
