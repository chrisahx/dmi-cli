# DMI SDK and standalone weather CLI implementation plan

> CLI forecast sections (including run discovery, hourly default, cache policy and
> forecast release gates) are superseded by [OPEN-METEO-FORECAST-PLAN.md](docs/OPEN-METEO-FORECAST-PLAN.md).
> Legacy Core DMI ForecastClient remains supported. Historical/observation plans are unchanged.

## 1. Goals and scope

Build two independently usable deliverables:

- **`DMI.Core`**: a standalone NuGet library for DMI station discovery, historical climate data, recent observations, and short-range forecasts. Usable without CLI configuration, Spectre, a database, or a DI container.
- **`DMI.Cli`**: a standalone executable named **`dmi`** (`dmi.exe` on Windows), downloadable from GitHub Releases. No installed .NET SDK/runtime required. Use `Spectre.Console.Cli` for command registration, argument parsing, and help, and `Spectre.Console` for human-readable output. Both dependencies belong in `DMI.Cli` only.

Initial user journeys:

1. Get weather for a specified historical date, including its official daily low/high temperatures.
2. Get daily weather and a summary for a calendar year, the last year, or an explicit date range.
3. Get yesterday's completed climate day, the last 24 hours of observations, or today's observations so far.
4. Get today's and tomorrow's forecast, with daily lows/highs and hourly detail where available.
5. Save a named location and export results as JSON or CSV.

Start with temperature as the required vertical slice: historical daily minimum, maximum, and mean; measured temperature; forecast temperature and daily extremes. Add historical daily precipitation after its day-definition/aggregation contract is verified. Other weather fields should be incremental additions, not blockers.

Defaults proposed by this plan: .NET 10 (matching both existing projects), executable `dmi`, Denmark / `Europe/Copenhagen`, Celsius, and named locations or explicit coordinates rather than free-text geocoding. These are implementation defaults, not additional user prerequisites.

## 2. Findings from this repository and Monta

### Current DMI repository

- Both projects target `net10.0` and contain only Hello World programs.
- `DMI.Cli` already references `DMI.Core`.
- `DMI.Core` is currently an executable: convert it to a class library and remove its `Program.cs`.
- No tests, SDK pin, packaging configuration, installer, or GitHub workflows exist yet.
- The repository already has an MIT license and remote `chrisahx/dmi-cli`.

### Follow Monta's implemented architecture, not its superseded tool plan

Inspected the actual files under `../monta-cli/src`, `.github/workflows`, `scripts`, and its installer. Its original `PLAN.md` describes a .NET tool, but the current implementation and `RELEASE-PLAN.md` instead distribute standalone binaries.

Reuse these patterns:

| Monta implementation | DMI adaptation |
|---|---|
| `Monta.Core`: injected `HttpClient`, typed models, transport/errors | Independent typed DMI clients with a shared HTTP transport |
| `CliApplication.cs`: Spectre commands, DI registrar, injectable streams/clock | Thin weather commands and a testable CLI composition root |
| `Output/CommandOutput.cs` | Shared table/JSON/CSV rendering and stable errors/exit codes |
| CLI `IsPackable=false`, executable assembly name | `DMI.Cli` is non-packable, assembly name `dmi` |
| `Properties/PublishProfiles/Standalone.pubxml` | Self-contained, single-file, no trimming or Native AOT initially |
| `ci.yml` and reusable `build-standalone.yml` | Cross-platform tests, six native architecture builds and archive smoke tests |
| Separate `release-cli.yml` / `release-core.yml` | Independent CLI and SDK versions/releases |
| `scripts/release.py`, `smoke-core.sh`, `smoke-no-dotnet.sh` | Version validation, notices, archives, checksums, isolated-consumer and no-runtime tests |
| `install.sh` | Checksum-verified, staged, user-local Linux/macOS install/update |

Do **not** copy Monta's token providers, credential stores, EF Core, SQLite, or charging-action machinery. DMI requires no API key according to the supplied research; its local state needs are much simpler.

Workflow inspection establishes the design to follow, not that Monta's remote workflow runs or published artifacts have been independently verified here. Check current runner/action availability when implementing.

## 3. DMI services and non-negotiable semantics

Use the supplied `dmi-weather-cli-research.md` as the contract inventory, then verify official documentation and representative responses during implementation.

| Feature | DMI service | Source identity |
|---|---|---|
| Official historical daily statistics | `/v2/climateData` | Station + metadata validity interval |
| Latest/recent measured weather | `/v2/metObs` | Observation station + timestamp |
| Today/tomorrow forecast | `/v1/forecastedr`, `harmonie_dini_sf` | Pinned model run + returned grid point |

Rules:

- No API-key/login setup. Default host: `https://opendataapi.dmi.dk`.
- Do not conflate station measurements, climate daily statistics, and model forecasts.
- DINI extends approximately 60 hours **from model initialization**, not 60 hours from request time. Discover actual run coverage; do not promise a week of forecasts.
- Station IDs are strings, including leading zeroes. Climate and observation station capabilities must be checked separately.
- Station metadata can have multiple historical versions; select by validity and requested interval, not the first returned feature.
- Preserve missing values, QC flags, retrieval timestamps, source intervals, and partial coverage. Missing is never zero.
- Attribute exported data to DMI Open Data under CC BY 4.0, link its license/source, and identify conversions/aggregations. This is separate from the software's MIT license.

## 4. Project layout and dependency boundary

```text
src/
  DMI.Core/
    ClimateClient.cs
    ObservationClient.cs
    ForecastClient.cs
    DmiApiException.cs
    Http/                       # Shared transport, query encoding, pagination, retries
    Models/                     # Station, climate, observation, forecast, coverage
    Weather/                    # Station selection, date handling, daily series/summaries
    README.md                   # NuGet usage and API/data semantics
  DMI.Cli/
    Program.cs                  # Process startup and Ctrl+C
    CliApplication.cs           # Composition root and command registration
    Commands/                   # Location, station, history, observations, forecast, cache
    Configuration/              # Named locations and defaults
    Caching/                    # File-backed HTTP response cache
    Output/                     # Table, JSON, CSV, error and exit-code handling
    Properties/PublishProfiles/Standalone.pubxml
tests/
  DMI.Tests/
    Core/
    Cli/
    Fixtures/
  test_release.py
  test_install_script.py
scripts/
  release.py
  smoke-core.sh
  smoke-no-dotnet.sh
.github/workflows/
  ci.yml
  build-standalone.yml
  release-cli.yml
  release-core.yml
```

Keep two production projects and one .NET test project. Create files only as needed; avoid a mediator, repository layer, plugin system, or interface for every class.

**Core owns** DMI requests, parsing, units, station capability/validity logic, timezone-aware day calculations, coverage evaluation, and reusable weather summaries. Those behaviors must be available to NuGet consumers too.

**CLI owns** argument interpretation, named locations, filesystem persistence/cache policy, presentation, process exit codes, and installer behavior. All DMI traffic goes through Core.

## 5. Standalone `DMI.Core` SDK

### Public API

Use typed clients accepting an injected `HttpClient`, async methods, and `CancellationToken` throughout. Use `System.Text.Json`, `DateOnly` for local calendar-day labels and `DateTimeOffset` for instants/source boundaries. Preserve source timestamp precision if the response exceeds .NET timestamp precision.

Provide a small, explicit API surface:

- `ClimateClient`: station metadata, paged daily station values, asynchronous traversal of all pages.
- `ObservationClient`: its own station metadata, latest observation, paged observations over an instant range.
- `ForecastClient`: collection capabilities, instances, instance metadata, pinned point series in GeoJSON.
- Reusable weather helpers/services: resolve a station for requested parameters/dates, join historical daily series, aggregate observations, evaluate forecast daily extrema/coverage, summarize a historical range.

Public request/result records should hide accidental wire-format quirks without hiding provenance. Keep advanced raw parameter queries available through typed options where useful; friendly temperature operations should not require consumers to know `max_temp_w_date`.

Avoid a mandatory DI integration package initially. Document direct construction and optional host-side `AddHttpClient` registration. The caller owns `HttpClient` lifetime.

### Transport and errors

- Correctly encode date offsets, WKT coordinates, and query values. Forecast WKT is `POINT(longitude latitude)` with CRS84.
- Follow `rel=next` links until absent, including short pages. Support relative links, reject unexpected external origins, and guard against pagination loops.
- Bound request concurrency and split large historical intervals into manageable chunks. Deduplicate overlapping/padded records without arbitrarily discarding conflicting revisions.
- Retry idempotent GETs for 429, transient network failures, and selected 5xx statuses. Honor `Retry-After`, use bounded backoff with jitter and a total time budget. Make retry settings explicit/configurable so hosts can disable them and avoid stacked retries.
- Cancellation must interrupt pagination, response reads and retry delays. Use `TimeProvider` for time-sensitive behavior/tests.
- Do not retry validation errors. Handle 413 by splitting a supported query with bounded recursion, or return an actionable error.
- Surface `DmiApiException` with HTTP status, safe DMI details, request URL/identifier where available, and retry guidance; distinguish malformed responses from genuinely empty data.
- For an expired forecast run, rediscover once and restart the entire logical forecast operation, or fail clearly. Never combine values from multiple runs silently.

Core has no required disk cache. The CLI can supply a caching `HttpMessageHandler` beneath the clients; an ordinary external consumer can use Core without it.

### Packaging

Configure `PackageId=DMI.Core`, SemVer, description, repository metadata, MIT license, package README, XML documentation, and Source Link/deterministic build metadata as appropriate. Retain `net10.0` for v1 and clearly document that minimum; widening compatibility is a separate decision.

Verify the `.nupkg` from a temporary project using only the local feed and an isolated NuGet package directory. The consumer must compile and execute a fixture-backed API request without referencing this solution or CLI assemblies.

## 6. Historical weather and date/range semantics

### CLI range contract

All historical day ranges are inclusive local dates. Resolve relative dates using the injected clock in `Europe/Copenhagen`.

| Input | Meaning |
|---|---|
| `--date YYYY-MM-DD` | That completed local climate day |
| `--date yesterday` | Previous local calendar day |
| `--year 2025` | January 1–December 31, 2025 |
| `--last-year` | From today's local date minus one calendar year through yesterday |
| `--last-days 365` | Previous 365 completed local days |
| `--from DATE --to DATE` | Explicit inclusive local-day range |
| `observations --last 24h` | Exact trailing 24-hour instant window, not yesterday's climate day |

Document calendar subtraction on leap day (February 29 maps to February 28 in the previous year). These selectors are mutually exclusive. Reject future/incomplete climate days and direct users to observations/forecasts. A current calendar-year request must not silently truncate: require a completed explicit range instead.

### Climate data processing

1. Resolve an explicit station, or select a suitable nearby climate station using coordinates, requested parameters, historical validity and returned data coverage.
2. Request `min_temp`, `max_temp_w_date`, and `mean_temp` separately with `timeResolution=day`.
3. Pad request boundaries as recommended in the research, then convert each record's `from` to Copenhagen time and filter by local date. Do not equate UTC dates with Danish day labels.
4. Preserve actual `from`/`to`, QC and sample-count metadata. Join by station and local date, retaining missing fields and missing days explicitly.
5. Return daily rows and a range summary: lowest daily minimum, highest daily maximum, dates of tied extremes, average of available daily means, expected/reported counts and coverage per metric.
6. Describe the mean precisely as the average of available DMI daily means; do not synthesize it from `(low + high) / 2` or call an incomplete series a complete annual statistic.

Default to one station per historical result. No silent day-by-day station splicing or nearest-station switching. If coverage is poor, report it and suggest alternatives. Display the chosen station and distance; allow an explicit override. For station relocations, retain the applicable metadata segment and show its coordinates/distance rather than inventing one location for the entire range.

Use a bounded, deterministic search for nearby candidates, including closed stations that were valid historically. Record why a station was selected. A saved station is a preference, not proof it supports every historical interval/parameter.

## 7. Recent weather and forecasts

### Observations

- `now`: query `temp_dry` ordered newest first, show timestamp, station, age, retrieval time, and stale-data warning according to a documented configurable threshold.
- `observations --today`: local midnight to now.
- `observations --last 24h`: now minus 24 hours to now.
- Aggregate min/max only as **sampled observed extrema**, not official DMI daily extrema. Today's results are **observed so far**.
- Report sample count and first/last timestamps; do not claim complete sampling without an established expected station cadence.

### Forecasts

- Discover collection parameters, units, instances and temporal extents. Select by timestamps/coverage rather than response ordering.
- Pin all requests for a logical result to one discovered complete run. Preserve run ID, model initialization, forecast valid times, requested coordinate and returned grid coordinate.
- `forecast --today` defaults to the latest complete run and explicitly shows remaining/partial-day coverage if earlier hours are absent. Do not silently blend observations into it.
- `forecast --tomorrow` evaluates tomorrow's local day against the actual selected run. Return partial/unavailable status instead of inventing missing hours.
- Convert temperature from Kelvin to Celsius based on verified metadata. Request 2 m air temperature, not surface temperature.
- For daily lows/highs use `temperature-2m-minimum` / `temperature-2m-maximum`, each representing the preceding hour. Construct consecutive local midnights independently, convert to UTC, and include endpoints strictly after the start and at or before the end. Include the next midnight endpoint for the last hour.
- Validate expected 23/24/25 hourly intervals, duplicates, nulls and initialization-boundary semantics before claiming full-day extrema.
- If hourly extreme parameters cannot be used, explicitly label a snapshot-based alternative as hourly-sample extrema. Never silently present it as equivalent.
- Hourly min/max data requests still need end-to-end verification: research confirmed metadata but received 429 for those values. This is an early implementation gate.

Do not implement forecast rainfall totals until accumulation/reset/reference-time semantics are verified. No historical forecast archive is promised by this release.

## 8. CLI commands and output contract

Proposed commands:

```sh
dmi location set home --lat 55.6761 --lon 12.5683
dmi location list
dmi location remove home
dmi location default home

dmi stations --location home --source climate --date 2025-01-04
dmi stations --location home --source observations

dmi history --location home --date 2025-01-04
dmi history --location home --station 06180 --date yesterday
dmi history --location home --year 2025 --format csv
dmi history --location home --last-year --summary
dmi history --location home --last-days 365 --json
dmi history --location home --from 2025-01-01 --to 2025-01-31

dmi now --location home
dmi observations --location home --today
dmi observations --location home --last 24h --json

dmi forecast --location home --today --daily
dmi forecast --location home --tomorrow --daily
dmi forecast --location home --tomorrow --hourly

dmi cache clear
dmi --version
dmi --help
```

Support direct `--lat/--lon` instead of `--location`, and explicit `--station` for history/observations without requiring coordinates. Forecast requires coordinates or a named location. Reject conflicting location selectors and out-of-range coordinates. Use a configured default location only when no explicit selector is provided; never guess an unsaved location.

- Use `Spectre.Console` tables for human output. Centralize formatting and use invariant numeric values for machine formats.
- `--format table|json|csv`; `--json` is an alias for JSON. Reject contradictory format options.
- JSON success: `{ "data": ..., "meta": ..., "warnings": [...] }`; failure: `{ "error": { "code": ..., "message": ... } }`.
- Metadata includes schema version, source/attribution, units, timezone, requested range, actual coverage, source identity, retrieval/cache age, and transformation method.
- CSV daily/series output uses stable columns and blank missing values. Include provenance/coverage columns; on `--output FILE`, also write a documented metadata sidecar. For stdout CSV, repeat essential provenance columns and send warnings to stderr without contaminating CSV.
- No prompts, ANSI escapes, progress output or banners in machine mode. Errors in JSON mode use the JSON envelope on stdout; diagnostics go to stderr.
- Exit codes: `0` usable complete or explicitly partial data; `1` API/network/local-state failure; `2` invalid arguments; `3` no usable data/coverage; `130` cancellation. Add `--require-complete` to make partial coverage exit `3` while preserving result metadata.
- History defaults to daily rows plus human-readable summary; `--summary` selects summary-only output. Forecast defaults to hourly if neither `--daily` nor `--hourly` is set; reject both together.

## 9. Local configuration and caching

Use a versioned JSON configuration file, not a database. Store named coordinates, default location, optional preferred climate/observation stations, and display preferences in the platform's per-user config directory. Provide `DMI_CONFIG_DIR` and `DMI_CACHE_DIR` overrides for automation/tests.

Cache HTTP responses in the platform's per-user cache directory, keyed by canonical endpoint/query/representation, including run IDs. Write config and cache files atomically, isolate concurrent writes, and recover safely from corrupt cache entries.

Initial configurable policy:

- Station catalogs: about one day.
- Forecast collection/run discovery: a few minutes.
- Pinned forecast values: reusable for that run, retaining retrieval age.
- Historical climate: bounded TTL (for example one day), because QC/corrections can revise data.
- Latest observations: short TTL (for example one minute).

Support `--refresh` to bypass cached values and `--no-cache` to avoid reads/writes. Do not silently substitute stale data on network failure; allow an explicit `--allow-stale`, with cache age and warnings. Do not cache failures or convert malformed data into an empty success.

## 10. CI/CD and distribution

### Build and verification

Add `global.json` pinning a supported .NET 10 SDK and a local formatting tool manifest. Adapt Monta's workflows/scripts, preserving applicable MIT notices.

`ci.yml` on branches and pull requests:

1. Restore/build/test Release on Linux, Windows and macOS; exclude opt-in `Live` tests.
2. Check C# formatting and run Python installer/release tests.
3. Pack Core and verify an isolated fixture-backed consumer; upload the `.nupkg` as a CI artifact.
4. Call reusable `build-standalone.yml` with a CI prerelease version. Publish/test six archives.
5. No public release or NuGet push from ordinary CI; default token permission is `contents: read`.

### Standalone executable

Set `DMI.Cli` to `IsPackable=false`, `AssemblyName=dmi`. Publish with:

- `SelfContained=true`
- `PublishSingleFile=true`
- `IncludeNativeLibrariesForSelfExtract=true`
- `PublishTrimmed=false`, `PublishAot=false`
- Embedded debug information; version from the release tag.

Target native runners for `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`, `win-x64`, `win-arm64`, following Monta's matrix. Verify runner availability/access before committing labels; cross-compilation alone is not equivalent to executing the architecture's smoke tests.

Archives:

```text
dmi-v1.0.0-linux-x64.tar.gz
dmi-v1.0.0-linux-arm64.tar.gz
dmi-v1.0.0-osx-x64.tar.gz
dmi-v1.0.0-osx-arm64.tar.gz
dmi-v1.0.0-win-x64.zip
dmi-v1.0.0-win-arm64.zip
SHA256SUMS
```

Each archive contains the executable, MIT license and third-party notices, with no undeclared runtime sidecars. Smoke-test after extraction outside the checkout: version, help, location set/list with isolated configuration, JSON validation failure, and a fixture-backed weather query where practical. Run Linux x64 in a `runtime-deps` container with no `dotnet` host and network disabled for offline smoke checks.

Self-contained does not mean statically linked: document OS prerequisites, supported OS versions, writable native-extraction space and timezone/globalization dependencies. Initial Linux builds target glibc, not Alpine/musl. Verify Copenhagen timezone behavior in the shipped executables, especially on Windows and minimal Linux images.

### Separate releases

- **CLI tags:** `vX.Y.Z` (optional SemVer prerelease). Validate tag/version, run tests, reuse standalone builds, collect exactly six expected archives, generate checksums and create the release. Stable CLI releases become GitHub `latest`; prereleases do not.
- **Core tags:** `core-vX.Y.Z`. Validate, test, pack only Core, verify isolated consumer, attach `.nupkg` and checksums to a Core GitHub Release marked `--latest=false`. Core releases must not change what the CLI installer downloads.
- Independently version Core and CLI; a CLI embeds the source-project Core build from that commit and does not require Core to be published first.
- Add an explicitly configured NuGet.org publishing job for Core, gated by a protected environment and package ownership/trusted publishing setup. A GitHub `.nupkg` attachment alone is not publication to NuGet.org. Confirm `DMI.Core` package ID availability before the first public package.
- Grant release write permission only to publishing jobs. Do not create tags or publish as part of implementation without explicit approval.

### Installer

Adapt Monta's installer for `chrisahx/dmi-cli` and `DMI_*` environment variables:

- Linux/macOS OS/architecture detection; latest stable or `--version vX.Y.Z`; optional `--install-dir`.
- Download archive and checksums over HTTPS; validate checksum, exact allowed members and regular-file types before extraction.
- Stage a private versioned bundle under `~/.local/bin/.dmi-bundles`, run offline version/help checks, atomically switch `~/.local/bin/dmi`.
- Failed updates leave the working installation and location configuration intact. No sudo or silent shell-profile changes.
- Windows users initially download/extract the matching ZIP and optionally add its directory to PATH.
- Document checksum integrity versus signing, OS unsigned-binary warnings, and download-and-inspect installation instructions. Signing/notarization can follow later.

## 11. Test strategy and release gates

Use xUnit and a fake `HttpMessageHandler`, representative sanitized JSON fixtures, injected `TimeProvider`, and temporary real files for config/cache tests. No DMI availability dependency in normal CI.

Required tests:

- Exact endpoint/query encoding, WKT lon/lat order, paging through short pages, relative next links and loop protection.
- String station IDs, metadata versions, historical closed stations, independent source capabilities, insufficient coverage and deterministic selection.
- Historical year boundaries, padded results, leap day, duplicate records, missing one side of low/high pairs, QC flags and source precision.
- Both DST transitions: local-date filtering and 23/25-hour forecast days.
- Calendar-year versus rolling-year versus 365 days; yesterday versus trailing 24 hours; relative selectors around local midnight.
- Kelvin conversion, pinned-run consistency, expired-run restart, partial forecasts, final-hour inclusion, initialization-boundary intervals, sample versus interval extrema.
- Null/malformed values, empty data, partial summaries, 429/Retry-After, retry exhaustion, 413, cancellation and timeout budgets.
- Config/cache atomic behavior, refresh/no-cache/stale policy and corrupted-entry recovery.
- CLI parser conflicts, default location, JSON success/errors, CSV escaping/provenance, noninteractive output, stable exit codes and `--require-complete`.
- NuGet consumer independence; archive contents/version/checksums; matching-architecture executable smoke tests.
- Installer latest/pinned selection, custom paths, checksum failures, traversal/links/duplicates, failed staged smoke, and preservation of previous installs.

Opt-in read-only live checks before first release:

1. Historical day and full-year min **and** max queries for a known station; verify filtering/counts without assuming universal completeness.
2. Latest observations and a bounded recent interval.
3. Discover/pin a forecast run and verify real hourly minimum/maximum payloads and coverage semantics.
4. Compare a historical day, yearly extremes and forecast daily aggregation against source responses, not just nonempty output.

## 12. Delivery sequence and acceptance checks

### Phase 1 — Contract validation and foundations

- Capture fixtures and verify unresolved hourly forecast-extreme semantics early.
- Convert Core to a library; add package metadata, a test project, an SDK pin, and a formatter.
- Add `Spectre.Console` and `Spectre.Console.Cli` package references to `DMI.Cli`.
- Establish date/range, provenance, coverage and error models.
- Add shared HTTP transport with paging, bounded retries and cancellation.

**Done when:** both projects build; offline tests run; Core packs and an external consumer can use it without CLI dependencies.

### Phase 2 — Historical weather vertical slice

- Implement climate stations, validity-aware selection, daily temperature retrieval and joined daily rows.
- Implement exact date/year/range selectors, missing-day reporting and summary statistics.
- Add location configuration, history/stations commands, table and JSON output.

**Done when:** a past day's official low/high and a complete year's daily series/summary work, including year-boundary/DST/missing-data tests and explicit station provenance.

### Phase 3 — Recent observations

- Implement observation catalog, latest temperature, today-so-far and trailing-24-hour series.
- Add age/staleness and sampled-extrema labeling.

**Done when:** yesterday's official climate result and trailing-24-hour observed result are visibly and correctly different products.

### Phase 4 — Today/tomorrow forecasts

- Implement capability/run discovery, pinned GeoJSON series, conversions and interval-aware daily aggregation.
- Add forecast commands and partial/unavailable coverage behavior.

**Done when:** today and tomorrow work within actual run coverage; all full-day extrema claims pass interval-coverage checks; no mixed runs or unlabeled sample extrema.

### Phase 5 — Exports, cache and hardening

- Add CSV/metadata exports, file cache, refresh/no-cache/explicit stale fallback and cache clearing.
- Finish machine-output schema documentation, validation and cross-platform filesystem/timezone tests.

**Done when:** annual export retains missingness/provenance, network failures do not silently become stale successes, and automation sees deterministic output/exit codes.

### Phase 6 — Release pipeline and documentation

- Adapt Monta's standalone workflow, release helper, installer and packaging tests.
- Add separate Core release and authorized NuGet publishing path.
- Document standalone installation, SDK usage, command examples, data definitions, attribution, forecast limitations and OS prerequisites.

**Done when:** six downloadable archives execute on matching architectures; no-runtime smoke succeeds; installer failures are safe; Core restores independently; protected release jobs are ready. Public release/tagging still requires approval.

## Deferred

Free-text address/town geocoding, municipality/grid/country history, bulk ZIP ingestion, GRIB/STAC parsing, long-range forecasts, forecast archives, rainfall accumulation derivation, background polling, SQLite, interactive dashboards, automatic multi-station blending, and Native AOT. None is needed for the requested initial CLI.
