# Verification and remaining release gates

Implementation defaults follow PLAN.md, with CLI forecasts superseded by
OPEN-METEO-FORECAST-PLAN.md. The referenced dmi-weather-cli-research.md was
not present in this checkout; endpoint contracts were checked against actual DMI JSON
and linked official metadata instead. Representative public responses are committed as
fixtures, not fetched by ordinary tests.

## Contract evidence (2026-12-13)

* Climate station/stationValue queries and observation station/observation queries
  succeeded without keys. A real climate day at station 06180 (2025-01-04) returned
  minimum -7.7 C, maximum 2.4 C and mean -1.2 C through the CLI.
* Instance/collection metadata advertises temperature-2m and hourly minimum/maximum
  in Kelvin, described as extrema in the preceding hour.
* Initial combined forecast requests returned 429. Subsequent pinned run
  2026-12-13T030000Z point requests returned temperature and real hourly extremes;
  raw fixtures include step timestamps and returned grid coordinates. A full tomorrow
  request subsequently returned 24/24 valid preceding-hour intervals, including the final
  2026-12-14T23:00:00Z midnight endpoint. Independent raw-Kelvin aggregation matched
  -1.81953 C / 2.57177 C. This does not verify every initialization-boundary behavior.
* The full calendar year 2025 at station 06180 returned 365/365 min/max/mean values.
  Independent raw-record extrema matched -10.8 C (February 17) and 30.1 C (August 15).
  A trailing 24-hour observation query returned 144 samples, with sampled extrema
  -7.8 C / 1.2 C; these are not official daily statistics.
* Offline .NET tests, Python release/installer tests, isolated local-feed NuGet consumer,
  native Linux x64 publishing/extraction, fixture-backed executable smoke, actual-archive
  installer/update tests and the network-disabled runtime-deps container smoke passed.
  Other native architectures/OSes have not been executed locally.
* GitHub hosted-runner documentation lists ubuntu-24.04-arm, macos-15-intel and
  windows-11-arm. Runner access and executable smoke tests on those hosts still require
  an actual workflow run. Actions download-artifact v7 tag was reachable.
* NuGet's DMI.Core flat-container index returned 404. This is not a guarantee of
  package-name ownership/availability: confirm with NuGet before first publication.

## Expanded weather fields (2026-12-13)

See [field contracts and schema 2.0](WEATHER-FIELD-CONTRACTS.md) for official URLs,
response fixtures, exact enabled/blocked statistics and remaining verification gates.
Historical precipitation, 10-minute maximum/mean wind, direction, humidity mean/minimum
and sunshine have evidence-gated contracts. Daily maximum humidity remains blocked by
contradictory DMI availability/calculation documentation. Forecast wind and humidity are
sampled products; precipitation accumulation and gust intervals remain blocked, and no
forecast sunshine-duration product was found. No solar proxy is used.

Expanded offline tests cover codes/invalidity/conflicts, equal-group station scoring,
explicit overrides/no splicing, annual/leap-year summaries, DST sample sets, pinned
requests/restarts, metadata unit validation, cache selection separation, schema/CSV,
human output and preserved exit-3 results. Release .NET tests pass (108 tests).
Python installer/release tests pass (19 tests), including the opt-in actual Linux
archive install/update test against a locally packaged v0.1.0 bundle.
The isolated local-feed NuGet consumer passes both legacy temperature and expanded
precipitation/sunshine APIs. Linux x64 standalone publishing, fixture-seeded executable
smoke (including precipitation), and network-disabled no-.NET runtime-deps container
smoke pass. These are local results, not evidence of remote native CI execution.

Historical representative live checks were limited to station 06188 / Jan 4–6 2025.
The captured minimum-humidity response is empty and is not a successful live value
verification. Forecast live capture includes initialization, successive accumulation
steps and local-day boundaries but does not establish a precipitation/gust contract.
Full-year expanded live acceptance, regional legacy-day checks and native CI remain
release gates. No public artifacts, tags or releases were published.

## Open-Meteo forecast replacement (2026-12-13)

The CLI now exclusively uses Open-Meteo forecasts; earlier DMI forecast evidence and
blocked fields above apply only to the retained legacy Core ForecastClient.
Documentation/terms were read from https://open-meteo.com/en/docs and /en/terms.
A public read-only forecast probe confirmed Unix timestamps, Copenhagen timezone,
weather-code units, Celsius, sunshine seconds and sunrise/sunset Unix times.
Docs explicitly state fixed-offset daily boundaries ignore DST transitions:
hourly output uses DST-aware conversion; daily output warns about that limitation.
A live DST-transition request was not performed (transition dates outside today's
forecast horizon); synthetic fixtures exercise documented fixed-offset behavior.

New offline tests cover exact URL/coordinates/units/variables, no key, saved/default
home and station-preference isolation, today/tomorrow/five days/year/local midnight,
23/25-hour instants and daily humidity, null/absent dates, malformed payloads/units,
WMO descriptions, sunshine conversion, schema 3.0, tables/CSV/sidecars, fifteen-minute
cache expiry/original retrieval time, refresh/no-cache, Retry-After and cancellation.
Existing DMI history/observation and legacy Core forecast regressions are retained.
See the schema 3.0 section in WEATHER-FIELD-CONTRACTS.md for exact contracts.
Executed locally for this replacement:
- Release offline .NET suite: 136 passed; CSharpier check passed.
- Python installer/release suite: 18 passed, one opt-in archive test skipped.
- Isolated local-feed NuGet consumer: passed, including Open-Meteo and DMI APIs.
- Linux x64 standalone publish and network-disabled no-dotnet runtime-deps smoke:
  passed with cached Open-Meteo forecast and DMI history fixtures.
- Optional live CLI five-day query: five daily periods, Open-Meteo attribution and
  complete requested fields. This is not a guarantee of future provider availability.
Native Windows/macOS/ARM64 verification still requires CI. No public tags, packages
or releases were published by these checks.

## Before first public release

Repeat the recorded read-only live checks against fresh data before release, including
source-value/count comparisons. Investigate legacy DMI initialization-boundary intervals
separately. DMI forecast precipitation remains blocked in the legacy SDK; CLI forecast
precipitation uses documented Open-Meteo provider values, not DMI accumulations.

Execute the six native-runner jobs and extraction smoke tests; local Linux execution
cannot verify Windows/macOS/ARM64. Verify Copenhagen timezone behavior and installed OS
prerequisites on each. Run the runtime-deps container smoke with network disabled.
Review dependency notices, installer/update behavior and checksums.

Configure protected GitHub environments github-release and nuget. For NuGet publishing,
set repository variable PUBLISH_CORE_TO_NUGET=true only after package ID ownership is
confirmed, and supply environment secret NUGET_API_KEY with package-scoped push rights.
The job uses the protected environment; leave the variable unset to attach packages to
GitHub only. Trusted publishing may replace the API key after explicit NuGet setup.
Public tags/releases/pushes require maintainer approval.

The checked-in workflows are configuration, not evidence that remote builds/releases
have succeeded. No public tags, releases or packages are created by implementation.
