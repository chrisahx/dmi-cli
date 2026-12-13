# DMI CLI data reference

Use this reference for interpreting `dmi --json` results. It describes the CLI, not every feature of the underlying SDK or provider APIs. Verify the installed version's help and returned schema before relying on field paths.

## Envelopes and metadata

Success: `{ "data": ..., "meta": ..., "warnings": [...] }`.
Failure: `{ "error": { "code": ..., "message": ... } }`.

Properties are camelCase; field dictionary keys use snake_case. Dates/times are ISO strings, numeric values are nullable. Exit 3 can retain a success-shaped envelope; always preserve the process exit code. Exit 0 does not prove complete coverage.

| Product | `meta.schemaVersion` | Main data |
| --- | --- | --- |
| History | `2.0` | `station`, `from`, `to`, `days`, `summary`, `complete`, `usable` |
| Forecast (Open-Meteo) | `3.0` | `requestedCoordinate`, `gridCoordinate`, `from`, `to`, `periods`, `complete`, `usable` |
| Stations, now, observations, locations | `1.0` | Command-specific objects/arrays below |

Weather metadata identifies `product`, `source`, `sourceUrl`, `license`, `timezone`, `sourceIdentity`, `requestedRange`, `coverage`, `retrievedAt`, and `cache`. History/forecast also include requested `metrics` and field `fields` definitions. Forecast adds `view`, a per-field `units` map and `transformation`. There is no single global unit for a weather result. Cache entries retain retrieval/age information; retrieval time is not the time weather was observed.

Do not interpret the legacy SDK's DMI run-based forecast schema 2.0 as the CLI forecast contract. CLI forecasts use Open-Meteo schema 3.0 with no model-run ID.

## Shared weather field shape (history and forecast)

A field has:

- `definition`: `name`, numeric metric flag, `parameter`, `unit`, `method`, `summaryMethod`, nullable `heightMetres` and `unavailableReason`.
- `value`: nullable number in the definition's unit.
- `status`: exactly `NotRequested`, `Unsupported`, `Missing`, `Partial`, or `Complete`.
- `coverage`: integer `expected`, `reported`, `usable` and boolean `complete`.
- `reason`: nullable explanation of a limitation.

Read status, coverage and reason together. Reported records need not be usable. Zero is a real numeric value, not a missing-value marker. NotRequested entries can remain in history JSON dictionaries; forecast omits unrequested fields. Do not equate advertised station capability with returned usable values.

## Official DMI history — schema 2.0

`data` includes:

- `station`: selected candidate with `id`, relocation `segments`, distance and selection reason.
- `from`, `to`: inclusive requested date range.
- `days[]`: `date`, `stationId`, `fields`, raw `records`, `stationSegments`.
- `summary`: dictionary keyed by field name. Each entry has `definition`, nullable `value`, `lowest`, `highest`, tied `lowestDates`/`highestDates`, `status`, `coverage`, `reason`.
- `retrievedAt`, `warnings`, `complete`, `usable`, `temperatureAnchorRequired`, `anchorSatisfied`, `selectionScore`.

| Field key | Unit | Interpretation |
| --- | --- | --- |
| `temperature_min_c` | °C | Official daily minimum |
| `temperature_max_c` | °C | Official daily maximum |
| `temperature_mean_c` | °C | Official daily mean |
| `precipitation_mm` | mm | Source-day total precipitation, not rain-only |
| `wind_mean_ms` | m/s | 10 m daily mean of hourly means |
| `wind_max_10min_ms` | m/s | Highest 10-minute mean, **not gust** |
| `wind_direction_deg` | degrees true | Source component-based mean, direction from; no range direction average |
| `humidity_mean_pct` | % | 2 m daily mean of hourly relative humidity |
| `humidity_min_pct` | % | Lowest hourly mean; documented support does not guarantee records |
| `humidity_max_pct` | % | Unsupported pending contradictory DMI daily-support documentation |
| `sunshine_hours` | hours | Source sunshine minutes divided by 60 |

### Aggregation and quality

- Range precipitation/sunshine sums use available exact values. If coverage is incomplete, call them partial totals, not definitive period totals.
- Range mean temperature, wind speed and humidity average available daily means, not all underlying samples weighted together. Different fields can cover different subsets of dates.
- Direction has no range scalar/extrema; never average degree values arithmetically. Source 360 means north; source 0 is calm with undefined direction, not north.
- Precipitation raw code **-0.1** means traces below 0.1 kg/m². It is retained in source records, excluded from exact totals and complete coverage. Do not sum it as negative precipitation, map it to zero or use it to count wet days.
- Sunshine zero is a report. Missing sunshine is unknown, not zero. The source sunshine algorithm changed in week 11 of 2026; consider this for long-term comparisons.
- `validity=false` excludes a record from usable coverage but retains it. Unknown QC codes remain uninterpreted; QC alone does not establish annual quality control. Conflicting values/windows are unusable.
- Greenland pre-2024 daily mean wind values are excluded as documented unreliable, while raw records remain available.
- Automatic history selection containing temperature requires a usable temperature anchor. If it is unsatisfied, the CLI can return exit 3 even when another metric has data. Explicit station requests and requests without temperature do not require this anchor.

### Source intervals and station identity

Raw records preserve `stationId`, `parameter`, `value`, `from`, `to`, original `sourceFrom`/`sourceTo` and metadata including QC/counts/revisions. Use them to audit provenance, not to bypass unusable statuses.

Danish climate fields usually use consecutive local midnights. Greenland/Faroe days can be 06–06 UTC; manual Greenland precipitation can be 12–12 UTC. Source intervals are authoritative. The joined date is the Copenhagen date of source `from`, not a claim that different windows were converted to a common day. Heed incompatible-window warnings; do not proportionally split or relabel source-day totals.

History uses one station for all dates/fields, retaining relocation segments, not a synthetic splice. Nearby source-station interpolation may already be part of DMI's own QC; the CLI does not perform it.

## Open-Meteo forecasts — schema 3.0

`data` contains requested and returned grid coordinates, inclusive `from`/`to`, `timezone`, `retrievedAt`, `periods`, `warnings`, `provider`, `sourceUrl`, `license`, `complete`, `usable`.

Each `periods[]` entry has `date`, nullable `time` (offset ISO instant for hourly; null for daily), nullable integer `weatherCode`, `conditions`, `fields`, nullable `sunrise`/`sunset`, and `complete`. Unknown integer WMO codes retain the code and an unknown-code description. Daylight times can be absent, including polar night; do not manufacture them.

### Daily field keys

| Group | Keys | Units and meaning |
| --- | --- | --- |
| Temperature | `temperature_min_c`, `temperature_max_c`, `temperature_feels_like_min_c`, `temperature_feels_like_max_c` | °C; provider daily temperature/apparent-temperature extrema |
| Precipitation | `precipitation_mm`, `precipitation_probability_max_pct` | mm total including snow water equivalent; % **maximum hourly probability**, not whole-day event probability |
| Wind | `wind_speed_max_ms`, `wind_gust_max_ms`, `wind_direction_deg` | m/s maxima and degrees dominant direction from |
| Sunshine | `sunshine_hours` | Provider sunshine-duration seconds divided by 3600 |
| Humidity | `humidity_mean_pct`, `humidity_min_pct`, `humidity_max_pct` | % mean/min/max of available hourly samples in the actual Copenhagen date |

Daily humidity statistics are sampled, not continuous extrema. Other daily values are provider summaries, not reconstructed from hourly samples or blended with DMI observations. Forecast gusts are supported; the historical 10-minute wind maximum is still not a gust.

### Hourly field keys

- Temperature (°C): `temperature_c`, `temperature_feels_like_c`.
- Precipitation: `precipitation_mm` (mm), `precipitation_probability_pct` (%).
- Wind: `wind_speed_ms`, `wind_gust_ms` (m/s), `wind_direction_deg` (degrees).
- Humidity: `humidity_pct` (%).
- Sunshine: `sunshine_hours` (hours).

Read each field's method for its temporal meaning; do not treat every hourly field as an instantaneous sample. Sunshine is a direct duration conversion, never inferred from cloud cover or radiation.

### Time and completeness

All forecast calendar selections use Europe/Copenhagen regardless of coordinate. Hourly Unix instants are converted using DST-aware timezone rules and filtered to [local midnight, next midnight); missing hours become explicit missing rows. Expected local-day length can be 23, 24 or 25 hours. Preserve offsets to distinguish repeated hours.

Open-Meteo daily summaries use fixed-offset provider boundaries resolved at request time, ignoring DST transitions within the range. Affected daily forecasts carry a warning. Preserve these values and warnings; do not claim exact local-day alignment or silently rebuild them from hourly data. Forecast completeness is for the requested fields/view, not proof of forecast accuracy.

## Stations, observations and locations — schema 1.0

- `stations`: `.data` is a candidate array with `id`, `segments`, `distanceKm`, `reason`. Climate results additionally include group `support` with advertised parameters and unavailable field reasons. Segments carry name, coordinate, validity/operation windows, parameters and raw metadata. Retain string IDs and relocation context.
- `now`: `.data` is an observation with `id`, `stationId`, `parameter`, nullable `value`, `observed`, `sourceObserved`, `metadata`; absent samples can instead contain only `stationId` and null `value`. `.meta.sourceIdentity` contains the selected `station` and `ageMinutes`. Temperature is measured `temp_dry` in °C. Missing value means unavailable, not zero.
- `observations`: `.data` has `stationId`, `from`, `to`, `samples`, nullable `sampledMinimum`/`sampledMaximum`, `firstTimestamp`, `lastTimestamp`, `retrievedAt`, `warnings`. Each sample uses the observation shape above. Cadence completeness is unknown; extrema describe available samples only, not official climate extrema.
- `location list`: `.data` is saved-location entries with `name`, `coordinate`, nullable `climateStation` and `observationStation`. `.meta.sourceIdentity.defaultLocation` identifies the configured default (possibly null). The label `home` has no special default semantics.

## Exports and provenance

JSON retains richer raw data than tables. History `--summary` does not remove daily/raw JSON. Tables round values; do calculations with JSON numbers, not parsed table text.

CSV has field value/status/coverage/reason columns plus source provenance; forecast includes per-field unit/method columns. Nested records and metadata are JSON strings, not extra CSV rows. Parse with a CSV library, not string splitting. Null numeric cells are blank. `--output FILE` also creates `FILE.meta.json`; preserve metadata/warnings with the CSV. Stdout CSV includes provenance columns, with warnings on stderr.

Attribute historical/observed data to DMI (https://opendataapi.dmi.dk), and forecast data to Open-Meteo (https://open-meteo.com/), under CC BY 4.0. Identify conversions/aggregations in reports and preserve provider-specific access restrictions separately from data/software licensing.
