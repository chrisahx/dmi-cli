# Verification and remaining release gates

Implementation defaults follow PLAN.md. The referenced dmi-weather-cli-research.md was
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

## Before first public release

Repeat the recorded read-only live checks against fresh data before release, including
source-value/count comparisons. Investigate initialization-boundary intervals separately. No precipitation features should be enabled without
a separately verified aggregation/day contract.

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
