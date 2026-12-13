# dmi — DMI weather CLI and SDK

Two independent .NET 10 projects: the **DMI.Core** library and the standalone **dmi**
weather executable. No API key or account is required. Temperature is the initial
vertical slice; rainfall aggregation is intentionally not implemented.

## Install

Download the appropriate archive from
[GitHub Releases](https://github.com/chrisahx/dmi-cli/releases).
These workflows are prepared for releases; this checkout does not imply a release exists.

Linux/macOS: download and inspect the installer before running it:

```sh
curl -fL https://raw.githubusercontent.com/chrisahx/dmi-cli/main/install.sh -o install.sh
less install.sh
bash install.sh                         # latest stable, ~/.local/bin/dmi
bash install.sh --version v1.0.0 --install-dir "$HOME/bin"
```

No sudo or shell-profile changes. Updates verify SHA256SUMS, validate flat regular-file
archive members, stage and smoke-test a versioned bundle, then atomically replace the
command. Failed updates preserve the existing installation and location configuration.
Old bundles are retained for running processes; remove unused bundles manually.
DMI_INSTALL_DIR and DMI_REPOSITORY_URL override installer defaults.

Windows: extract the matching ZIP and optionally add its directory to PATH.
No installed .NET runtime/SDK is needed. Builds target Linux glibc (not Alpine/musl),
macOS and Windows, x64/ARM64. Use OS versions supported by .NET 10, including required OS
libraries. ICU/globalization, Copenhagen timezone data, and writable native-library
extraction space are required. Set DOTNET_BUNDLE_EXTRACT_BASE_DIR when necessary.
Linux runtime-deps:10.0-noble is the no-runtime smoke-test baseline.
Checksums establish download integrity, not publisher authentication; binaries are not
signed/notarized yet, and OS unsigned-binary warnings may occur.

## Commands

```sh
dmi location set home --lat 55.6761 --lon 12.5683
dmi location default home
dmi location list
dmi location remove home

dmi stations --location home --source climate --date 2025-01-04
dmi stations --location home --source observations
dmi history --station 06180 --date 2025-01-04
dmi history --location home --date yesterday
dmi history --location home --year 2025 --format csv --output year.csv
dmi history --location home --last-year --summary --json
dmi history --location home --last-days 365 --json
dmi history --station 06180 --from 2025-01-01 --to 2025-01-31

dmi now --location home
dmi observations --location home --today
dmi observations --station 06180 --last 24h --json
dmi forecast --location home --today --daily
dmi forecast --location home --tomorrow --hourly
dmi cache clear
dmi --version
dmi --help
```

Coordinates can replace --location using --lat/--lon. Station IDs are strings, including
leading zeroes. --station is allowed without coordinates for history/observations.
A station plus location/coordinates explicitly overrides automatic station selection.
Forecasts require coordinates. No free-text geocoding or guessed locations.
Preferred stations can be saved using location set --climate-station/--observation-station;
they are still checked against the appropriate source catalog and interval.

Historical selectors are mutually exclusive and inclusive local dates:
--year is a completed calendar year; --last-year starts one calendar year before today
and ends yesterday; --last-days N is N completed days; --date yesterday is a local day.
February 29 minus a calendar year maps to February 28. Today/current-year ranges are not
silently truncated. Relative dates use Europe/Copenhagen. Observation --last 24h is an
exact instant window; --today is local midnight to now, **observed so far**.
Latest observations warn after 30 minutes by default (--stale-after MINUTES).

Official climate daily minima, maxima and means are separate from sampled observations
and model forecasts. Historical summaries average available DMI daily means; missing is
never zero. A bounded search evaluates at most five nearby capable climate stations,
selecting one based on returned coverage, retaining relocation metadata and never
splicing stations. Forecast daily extrema aggregate preceding-hour 2 m intervals and
require all 23/24/25 local-day hours for a complete claim. Today is often partial.
Forecast defaults to hourly output; --daily and --hourly conflict. No observation blending,
snapshot substitution, week-long prediction promise or forecast rainfall totals.

## Output, state and automation

--format table|json|csv; --json aliases JSON. Contradictory choices are errors.
History defaults to daily rows plus summary; --summary selects summary only.
--output FILE supports JSON and CSV. CSV also writes FILE.meta.json containing metadata
and warnings; stdout CSV repeats source/provenance columns on weather series and sends
warnings only to stderr. Nested source records in CSV are JSON strings, preserving
intervals, QC and sample counts. Missing numeric CSV cells are blank.

JSON schema 1.0: success { "data": ..., "meta": ..., "warnings": [...] }, failure
{ "error": { "code": ..., "message": ... } }. Metadata identifies source/license, Celsius,
Copenhagen timezone, requested range, actual coverage, retrieval/cache age, source identity
and transformations. Machine output has no prompts, ANSI escapes or progress banners.
Exit codes: 0 usable complete or explicitly partial; 1 API/network/local-state failure;
2 invalid arguments; 3 no usable data/coverage; 130 cancellation. --require-complete
returns 3 for partial results while preserving the result. Observation cadence completeness
is unknown, so series cannot satisfy --require-complete.

Versioned JSON config lives in the platform per-user application config directory:
Linux ~/.config/dmi (XDG_CONFIG_HOME respected), macOS ~/Library/Application Support/dmi,
Windows %APPDATA%/dmi. DMI_CONFIG_DIR overrides it.
Cache: Linux $XDG_CACHE_HOME/dmi or ~/.cache/dmi, macOS ~/Library/Caches/dmi,
Windows %LOCALAPPDATA%/dmi/cache; DMI_CACHE_DIR overrides it.
Station/climate TTL 1 day, forecast discovery 3 minutes, pinned forecast 7 days,
observations 1 minute. --refresh bypasses cache reads; --no-cache bypasses reads/writes.
No silent stale substitution: --allow-stale permits explicit fallback for transport/5xx/429
failures, with age/warnings in the result. Config/cache writes use atomic replacement;
config updates are locked; corrupt config is reported without overwriting it, corrupt
cache is ignored. Do not edit the config concurrently with a running command.

## SDK and development

See [DMI.Core usage and semantics](src/DMI.Core/README.md). Core targets .NET 10 and
has no Spectre, database, CLI or mandatory DI dependencies.

```sh
dotnet test -c Release --filter 'Category!=Live'
dotnet tool restore
dotnet csharpier format src tests
python3 -B -m unittest discover -s tests -p 'test_*.py' -v
bash scripts/smoke-core.sh
dotnet publish src/DMI.Cli -c Release -r linux-x64 -p:PublishProfile=Standalone -o artifacts/publish
```

Offline fixtures were captured from DMI on 2026-12-13. See
[verification and release gates](docs/VERIFICATION.md) for what has actually been checked.
Separate vX.Y.Z CLI and core-vX.Y.Z SDK tags drive protected release jobs. Ordinary CI
does not publish. The installer only follows stable CLI releases; Core releases never
change GitHub latest. Six archives and checksums are required. NuGet publication is
disabled until explicitly configured; a GitHub nupkg attachment is not a NuGet.org push.
Do not create tags or publish without maintainer approval.

## Licenses

Software: [MIT](LICENSE). Adapted tooling: [notices](THIRD-PARTY-NOTICES.md).
Data: [DMI Open Data](https://opendataapi.dmi.dk), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
Exports attribute DMI and identify conversions/aggregations. Data licensing is separate
from the software license.
