# Replace CLI forecasts with Open-Meteo

Status: implemented. CLI forecasts use Open-Meteo (schema 3.0, daily default).
Provider fixed-offset daily boundaries across DST are disclosed rather than silently
claimed as exact Copenhagen days; hourly output is DST-aware. See VERIFICATION.md
for executed checks and remaining cross-platform release gates.

## Goal and scope

Replace the CLI's DMI forecast integration with Open-Meteo, providing readable forecasts for today, tomorrow and the next five days. Keep DMI for history, stations, current observations and recent observations. Keep the executable named `dmi` and reuse existing saved locations without configuration migration.

Use Open-Meteo's public Forecast API for non-commercial usage, without an API key. Before implementation, verify current usage limits, commercial-use requirements, attribution and variable semantics against https://open-meteo.com/en/docs and its terms. Commercial subscription/key support is outside this initial change; do not imply the free endpoint permits commercial use.

## 1. Lock down the forecast command contract

Proposed commands:

```sh
dmi location set home --lat 55.6761 --lon 12.5683
dmi location default home

dmi forecast --location home --today
dmi forecast --location home --tomorrow
dmi forecast --location home --days 5
dmi forecast --days 5                  # Uses the configured default location
dmi forecast --tomorrow --hourly
dmi forecast --days 5 --json
```

- Reuse `CliRuntime.ResolveLocation`: explicit `--location`, direct `--lat/--lon`, otherwise the configured default. A location called `home` is not automatically the default; `location default home` makes it so.
- Forecasts use saved coordinates, not saved DMI station preferences. Existing location configuration remains valid.
- Add `--days N`, initially limited to 1–7. It includes today: five days means today plus the following four local calendar days.
- Make `--today`, `--tomorrow` and `--days` mutually exclusive. No selector means today.
- Default to a compact daily outlook; retain explicit `--daily` and `--hourly`, rejecting their combination. Document the intentional change from the previous hourly default.
- Keep existing output, cache-control and completeness options. Preserve existing metric-group filters; conditions are part of the forecast outlook, not a new historical metric.
- Use Europe/Copenhagen for relative dates and day boundaries, consistent with the existing application. Do not silently introduce location-dependent timezones in this change.

Acceptance: a previously saved `home` works immediately with `forecast --location home`; setting it as default also makes bare `forecast` work.

## 2. Add a focused Open-Meteo client in Core

Add `OpenMeteoForecastClient` and dedicated forecast request/result types under `src/DMI.Core/`. Keep provider-specific behavior explicit rather than introducing a plugin framework or repurposing DMI run-based result records.

- Inject `HttpClient`, `TimeProvider` where needed, and cancellation tokens; Core remains free of filesystem configuration/cache dependencies.
- Use HTTPS `https://api.open-meteo.com/v1/forecast` with the resolved latitude/longitude and explicit units: Celsius, m/s and millimeters.
- Use the default model selection rather than claiming a particular model or forecast run. Record requested and returned grid coordinates, provider, retrieval time, timezone and requested date range.
- Query a bounded date range and only the variables needed for the selected output/metrics. Prefer one response per logical request.
- Use provider daily values where documented rather than rebuilding daily summaries from hourly samples unnecessarily.
- Validate units, array lengths, timestamps, duplicates and nulls. Missing is not zero; distinguish malformed responses from genuinely absent values.
- Share safe HTTP mechanics where practical, but do not hardcode the Open-Meteo URL into DMI-only endpoint validation or label its errors `DMI` errors. Inspect the existing transport/error boundary before reuse.
- Preserve bounded retry/backoff, Retry-After handling, cancellation and actionable API errors. Do not layer duplicate retry loops.

Initial field mapping, subject to documentation verification:

| View | Open-Meteo variables |
| --- | --- |
| Daily conditions | `weather_code` mapped to WMO descriptions |
| Daily temperature | `temperature_2m_min`, `temperature_2m_max` |
| Daily feels-like | `apparent_temperature_min`, `apparent_temperature_max` |
| Daily precipitation | `precipitation_sum`, `precipitation_probability_max` |
| Daily wind | `wind_speed_10m_max`, `wind_gusts_10m_max`, `wind_direction_10m_dominant` |
| Daily sunshine | `sunshine_duration` converted from seconds to hours |
| Daily daylight | `sunrise`, `sunset` |
| Hourly detail | `weather_code`, `temperature_2m`, `apparent_temperature`, `precipitation`, `precipitation_probability`, `wind_speed_10m`, `wind_direction_10m`, `wind_gusts_10m`, `relative_humidity_2m` |

For daily humidity, use documented daily provider fields if available; otherwise explicitly label mean/min/max as statistics of available hourly samples. Do not substitute cloud cover for sunshine duration. Label daily precipitation probability as the maximum hourly probability if that is the provider's definition, not an independently calculated whole-day event probability.

Acceptance: fixture-backed client returns typed daily and hourly forecasts with correct units, missing-value handling and attribution, without a DMI request or API key.

## 3. Handle dates and coverage correctly

- Keep local calendar-day labels distinct from timestamped instants. Choose a documented wire timestamp strategy that handles DST ambiguity; never apply a single returned UTC offset to every hour across a transition.
- Test Copenhagen midnight boundaries and both 23-hour and 25-hour days. Verify actual provider timestamp behavior rather than assuming a fixed 24 rows per date.
- Today's daily forecast describes a provider forecast for the day, not observed weather so far. Do not mix in DMI observations or imply all returned hours are future hours.
- Define completeness per requested view and requested field. A valid daily forecast need not require hourly data unless a displayed statistic is derived from it.
- Preserve explicit missing/partial states and `--require-complete` behavior. Never manufacture unavailable values or silently truncate the requested days.

Acceptance: five requested local dates yield five daily rows or explicit unavailable states; null rainfall never appears as zero.

## 4. Replace CLI integration and improve presentation

Primary touchpoints: `Commands/Settings.cs`, `CliRuntime.cs`, `WeatherFieldsOutput.cs`, and `Output/CommandOutput.cs`.

- Route only `forecast` through `OpenMeteoForecastClient` and its result models. Leave DMI historical/observation behavior unchanged.
- Daily table: date, conditions, low/high temperature, precipitation amount/probability, wind and gusts. Keep secondary fields in clearly labelled detail groups or machine exports rather than making the default table excessively wide.
- Hourly table: local time, conditions, temperature, feels-like, precipitation/probability and wind. Include offsets when necessary to distinguish repeated local hours.
- Round human-readable temperatures, rainfall and wind appropriately; retain numeric precision in JSON/CSV. Prefer compass directions for human output with degrees retained in machine data.
- Remove irrelevant repeated hourly minimum/maximum columns, DMI run warnings and blocked-accumulation warnings from the new forecast output.
- Make attribution provider-aware. Existing metadata, CSV provenance and table footers currently hardcode DMI in multiple places; update all forecast paths without changing DMI attribution elsewhere.
- Preserve JSON success/error envelopes, clean CSV, metadata sidecars, output-to-file behavior and exit codes. Version/document the changed forecast schema rather than silently presenting it as the old run-based contract.
- Do not invent model initialization or run IDs that the standard Open-Meteo response does not supply.

Acceptance: `forecast --location home --days 5` produces a short, useful outlook labelled Open-Meteo; JSON/CSV identify the correct provider and units.

## 5. Update cache policy and retire the old CLI forecast path

- Add an explicit Open-Meteo host/path cache classification in `Caching/ResponseCache.cs`, with an initial short forecast TTL of 15 minutes. Do not inherit the seven-day pinned-DMI-run TTL.
- Include provider URL, coordinates, range, units, timezone and requested variables in cache identity. Preserve original retrieval time and visible cache age.
- Keep `--refresh`, `--no-cache` and explicit `--allow-stale` behavior. Do not cache failures or invalid payloads as usable forecasts.
- Stop CLI DMI forecast discovery/position requests entirely. Existing cached DMI data cannot satisfy an Open-Meteo forecast request.
- Keep the existing public Core `ForecastClient` available as a documented legacy DMI client for SDK compatibility; CLI replacement does not require breaking existing NuGet consumers. Remove only CLI-specific dead paths and obsolete assumptions. A future SDK removal would require a separately announced breaking change.

Acceptance: forecast requests hit only Open-Meteo, DMI history still hits only DMI, and existing cache controls behave consistently.

## 6. Tests and documentation

Add sanitized Open-Meteo fixtures and offline tests covering:

- Exact endpoint, latitude/longitude order, units, variables and date range; no API key required.
- Existing saved `home`, default `home`, direct coordinates, unknown location and conflicting selectors; station preferences ignored for forecasts.
- Today/tomorrow/five-day requests, local midnight, year boundary and DST transitions.
- WMO weather-code mapping including unknown codes; sunshine conversion; precipitation probability semantics; missing/null/partial data; malformed arrays and unexpected units.
- Human formatting, hourly/daily selection, metric filters, JSON schema, CSV/sidecar provenance and Open-Meteo attribution.
- Provider-specific cache isolation/TTL, stale warnings, retries, rate limits, cancellation and network/API errors.
- No DMI forecast requests from the new CLI path and unchanged history/observation regressions. Retain tests for the supported legacy Core DMI client.

Update `README.md`, `src/DMI.Core/README.md`, `docs/WEATHER-FIELD-CONTRACTS.md`, verification documentation and applicable data notices. Mark the old forecast sections of `PLAN.md` as superseded by this document without rewriting unrelated historical plans. Explain the daily-default/schema changes, location setup, timezone, free non-commercial terms, attribution and lack of an API-key requirement for that endpoint.

Run the full offline .NET test suite, formatting checks and relevant package/standalone smoke checks. An optional live smoke test may verify current provider behavior, but normal CI must not depend on either provider being available.

## Completion criteria

1. Save `home` once and use it for DMI history and Open-Meteo forecasts without duplicate configuration.
2. Today, tomorrow and five-day forecasts show readable conditions, temperatures, precipitation and wind.
3. No API key is needed for supported free non-commercial use.
4. Dates, missing values, attribution, exports and cache behavior are correct and tested.
5. Historical and observation commands remain DMI-backed and pass regression tests.

Implementation order: command/field contracts → Core client and fixtures → date/coverage handling → CLI/output integration → caching/legacy cleanup → regression tests and documentation.
